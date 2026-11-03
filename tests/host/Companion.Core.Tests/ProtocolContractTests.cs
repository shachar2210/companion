using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Companion.Core.Input;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Core.Tests;

/// <summary>Checks the C# side against the shared contract in src/shared/protocol/fixtures/protocol-v1.json.</summary>
public sealed class ProtocolContractTests
{
    private static readonly JsonElement Fixtures = LoadFixtures();

    public static TheoryData<string> ValidClientMessages => Names("clientToHost", "valid");

    public static TheoryData<string> InvalidClientMessages => Names("clientToHost", "invalid");

    public static TheoryData<string> ValidHostMessages => Names("hostToClient", "valid");

    [Theory]
    [MemberData(nameof(ValidClientMessages))]
    public void Accepts_valid_client_message(string name)
    {
        var message = Case("clientToHost", "valid", name).GetProperty("message");

        var result = ClientMessageParser.Parse(Encoding.UTF8.GetBytes(message.GetRawText()));

        Assert.True(result.IsSuccess, $"{name}: {result.Error} {result.Detail}");
        AssertMatches(message, result.Message!);
    }

    [Theory]
    [MemberData(nameof(InvalidClientMessages))]
    public void Rejects_invalid_client_message(string name)
    {
        var fixture = Case("clientToHost", "invalid", name);
        var expected = fixture.GetProperty("error").GetString() switch
        {
            "malformed" => ProtocolError.Malformed,
            "unsupported_version" => ProtocolError.UnsupportedVersion,
            "unknown_type" => ProtocolError.UnknownType,
            "invalid_field" => ProtocolError.InvalidField,
            var other => throw new InvalidOperationException($"Unknown error kind '{other}'"),
        };

        var result = ClientMessageParser.Parse(Encoding.UTF8.GetBytes(fixture.GetProperty("raw").GetString()!));

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Error);
    }

    [Theory]
    [MemberData(nameof(ValidHostMessages))]
    public void Host_messages_serialize_to_the_contract_shape(string name)
    {
        var fixture = Case("hostToClient", "valid", name).GetProperty("message");
        var type = fixture.GetProperty("type").GetString();
        string serialized;
        if (type == "transfer.text")
        {
            // Written by hand (raw UTF-8, exact escaping) rather than by the serializer.
            serialized = Encoding.UTF8.GetString(TransferText.PartMessage(
                fixture.GetProperty("id").GetString()!,
                fixture.GetProperty("part").GetInt32(),
                fixture.GetProperty("parts").GetInt32(),
                fixture.GetProperty("text").GetString()!));
        }
        else
        {
            JsonTypeInfo typeInfo = type switch
            {
                "pair.pending" => HostMessageJsonContext.Default.PairPendingMessage,
                "pair.approved" => HostMessageJsonContext.Default.PairApprovedMessage,
                "session.ready" => HostMessageJsonContext.Default.SessionReadyMessage,
                "pong" => HostMessageJsonContext.Default.PongMessage,
                "transfer.ack" => HostMessageJsonContext.Default.HostTransferAckMessage,
                "transfer.result" => HostMessageJsonContext.Default.TransferResultMessage,
                var other => throw new InvalidOperationException($"No C# type for '{other}'"),
            };

            serialized = JsonSerializer.Serialize(fixture.Deserialize(typeInfo)!, typeInfo);
        }

        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(fixture.GetRawText()), JsonNode.Parse(serialized)),
            $"expected {fixture.GetRawText()} but serialized {serialized}");
        Assert.StartsWith("{\"v\":1,\"type\":", serialized);
    }

    [Fact]
    public void Close_codes_and_limits_match_the_contract()
    {
        var codes = Fixtures.GetProperty("closeCodes");
        Assert.Equal(ProtocolConstants.Version, Fixtures.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(CloseCodes.ProtocolError, codes.GetProperty("protocolError").GetInt32());
        Assert.Equal(CloseCodes.UnsupportedVersion, codes.GetProperty("unsupportedVersion").GetInt32());
        Assert.Equal(CloseCodes.AuthFailed, codes.GetProperty("authFailed").GetInt32());
        Assert.Equal(CloseCodes.PairingInvalid, codes.GetProperty("pairingInvalid").GetInt32());
        Assert.Equal(CloseCodes.PairingDenied, codes.GetProperty("pairingDenied").GetInt32());
        Assert.Equal(CloseCodes.PairingTimeout, codes.GetProperty("pairingTimeout").GetInt32());
        Assert.Equal(CloseCodes.SessionReplaced, codes.GetProperty("sessionReplaced").GetInt32());
        Assert.Equal(CloseCodes.Revoked, codes.GetProperty("revoked").GetInt32());
        Assert.Equal(CloseCodes.RateLimited, codes.GetProperty("rateLimited").GetInt32());
        Assert.Equal(CloseCodes.FeatureUnavailable, codes.GetProperty("featureUnavailable").GetInt32());
        Assert.Equal(10, codes.EnumerateObject().Count());

        var limits = Fixtures.GetProperty("limits");
        Assert.Equal(ProtocolConstants.PreAuthFrameBytes, limits.GetProperty("preAuthFrameBytes").GetInt32());
        Assert.Equal(ProtocolConstants.MaxFrameBytes, limits.GetProperty("maxFrameBytes").GetInt32());
    }

    [Fact]
    public void Rate_budgets_match_the_contract()
    {
        var budgets = Fixtures.GetProperty("budgets");
        var expected = new Dictionary<string, (BudgetSpec Spec, string WhenExceeded)>
        {
            ["motion"] = (RateBudgets.Default.Motion, "drop"),
            ["control"] = (RateBudgets.Default.Control, "close"),
            ["keyboard"] = (RateBudgets.Default.Keyboard, "close"),
            ["transfer"] = (RateBudgets.Default.Transfer, "close"),
        };

        Assert.Equal(expected.Keys.Order(), budgets.EnumerateObject().Select(p => p.Name).Where(n => n != "$comment").Order());
        foreach (var (name, (spec, whenExceeded)) in expected)
        {
            var budget = budgets.GetProperty(name);
            Assert.Equal(spec, new BudgetSpec(budget.GetProperty("burst").GetDouble(), budget.GetProperty("perSecond").GetDouble()));
            Assert.Equal(whenExceeded, budget.GetProperty("whenExceeded").GetString());
        }
    }

    [Fact]
    public void Every_client_message_type_has_the_rule_the_contract_defines()
    {
        var table = Fixtures.GetProperty("clientMessageTypes").EnumerateObject().Where(p => p.Name != "$comment").ToList();

        Assert.Equal(MessagePolicy.ByType.Keys.Order(), table.Select(p => p.Name).Order());
        foreach (var entry in table)
        {
            var rule = MessagePolicy.ByType[entry.Name];
            Assert.Equal(entry.Value.GetProperty("budget").GetString(), rule.Budget.ToString().ToLowerInvariant());
            Assert.Equal(entry.Value.GetProperty("maxBytes").GetInt32(), rule.MaxBytes);
            var feature = entry.Value.GetProperty("feature");
            Assert.Equal(feature.ValueKind == JsonValueKind.Null ? null : feature.GetString(), rule.Feature is { } f ? FeaturePolicy.WireName(f) : null);
        }
    }

    [Theory]
    [MemberData(nameof(ValidClientMessages))]
    public void Parsed_messages_map_to_their_type_rule_and_motion_is_exactly_the_lossy_input(string name)
    {
        var message = Case("clientToHost", "valid", name).GetProperty("message");
        var parsed = ClientMessageParser.Parse(Encoding.UTF8.GetBytes(message.GetRawText())).Message!;

        Assert.Equal(message.GetProperty("type").GetString(), MessagePolicy.TypeOf(parsed));
        Assert.Equal(parsed is InputMessage { IsLossy: true }, MessagePolicy.For(parsed).Budget == MessageBudget.Motion);
        if (parsed is TransferTextMessage or TransferAckMessage or TransferCancelMessage or ClipboardGetMessage)
        {
            // Every transfer message needs the clipboard feature and draws from the transfer budget.
            Assert.Equal(Feature.Clipboard, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Transfer, MessagePolicy.For(parsed).Budget);
        }
        else
        {
            Assert.Null(MessagePolicy.For(parsed).Feature); // Touchpad input is never gated.
            Assert.NotEqual(MessageBudget.Transfer, MessagePolicy.For(parsed).Budget);
        }
    }

    [Fact]
    public void Features_match_the_contract_and_only_the_clipboard_is_implemented()
    {
        var features = Fixtures.GetProperty("features");

        Assert.Equal(Enum.GetValues<Feature>().Select(FeaturePolicy.WireName), features.GetProperty("known").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(FeaturePolicy.Implemented.Select(FeaturePolicy.WireName), features.GetProperty("implemented").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal([Feature.Clipboard], FeaturePolicy.Implemented);
    }

    [Fact]
    public void Transfer_limits_and_codes_match_the_contract()
    {
        var transfers = Fixtures.GetProperty("transfers");

        Assert.Equal(ProtocolConstants.MaxTransferTextBytes, transfers.GetProperty("maxTextBytes").GetInt32());
        Assert.Equal(ProtocolConstants.PartTextBytes, transfers.GetProperty("partTextBytes").GetInt32());
        Assert.Equal(ProtocolConstants.MaxTransferParts, transfers.GetProperty("maxParts").GetInt32());
        Assert.Equal(ProtocolConstants.MaxTypeChars, transfers.GetProperty("maxTypeChars").GetInt32());
        Assert.Equal(ProtocolConstants.MaxTransferIdLength, transfers.GetProperty("maxIdLength").GetInt32());
        Assert.Equal(ProtocolConstants.TransferIdleTimeoutMs, transfers.GetProperty("idleTimeoutMs").GetInt32());
        Assert.Equal(TransferErrors.All, transfers.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(TransferErrors.Warnings, transfers.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()));

        // A maximal transfer (every part as large as allowed) fits the message rule with room to spare.
        Assert.True(ProtocolConstants.PartTextBytes + 200 < MessagePolicy.ByType["transfer.text"].MaxBytes);
        Assert.True(ProtocolConstants.MaxTransferParts + 2 <= RateBudgets.Default.Transfer.Burst);
    }

    [Fact]
    public void Error_details_never_echo_client_input()
    {
        var result = ClientMessageParser.Parse("{\"v\":1,\"type\":\"<script>alert(1)</script>\"}"u8.ToArray());

        Assert.Equal(ProtocolError.UnknownType, result.Error);
        Assert.DoesNotContain("script", result.Detail);
    }

    [Fact]
    public void Credentials_are_redacted_from_ToString()
    {
        var auth = new AuthRequestMessage("Xk2pQ7vN0aLm4RtY8sWc1g", "super-secret-value-that-must-not-leak");

        Assert.DoesNotContain("super-secret", auth.ToString());
        Assert.DoesNotContain("super-secret", new PairApprovedMessage("id", "super-secret-value").ToString());
        Assert.DoesNotContain("tok", new PairRequestMessage("tok-tok-tok-tok-tok", "iPhone").ToString());
    }

    private static void AssertMatches(JsonElement expected, ClientMessage actual)
    {
        switch (actual)
        {
            case PairRequestMessage pair:
                Assert.Equal(expected.GetProperty("token").GetString(), pair.Token);
                Assert.Equal(expected.GetProperty("deviceName").GetString(), pair.DeviceName);
                break;
            case AuthRequestMessage auth:
                Assert.Equal(expected.GetProperty("deviceId").GetString(), auth.DeviceId);
                Assert.Equal(expected.GetProperty("secret").GetString(), auth.Secret);
                break;
            case PingMessage ping:
                Assert.Equal(expected.GetProperty("t").GetDouble(), ping.T);
                break;
            case PointerMoveMessage move:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), move.Seq);
                Assert.Equal(expected.GetProperty("dx").GetDouble(), move.Dx);
                Assert.Equal(expected.GetProperty("dy").GetDouble(), move.Dy);
                break;
            case ScrollMessage scroll:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), scroll.Seq);
                Assert.Equal(expected.GetProperty("dx").GetDouble(), scroll.Dx);
                Assert.Equal(expected.GetProperty("dy").GetDouble(), scroll.Dy);
                break;
            case ButtonMessage button:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), button.Seq);
                Assert.Equal(expected.GetProperty("button").GetString(), button.Button.ToString().ToLowerInvariant());
                Assert.Equal(expected.GetProperty("state").GetString() == "down" ? ButtonState.Down : ButtonState.Up, button.State);
                break;
            case DragStartMessage drag:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), drag.Seq);
                Assert.Equal(expected.GetProperty("dx").GetDouble(), drag.Dx);
                Assert.Equal(expected.GetProperty("dy").GetDouble(), drag.Dy);
                break;
            case ZoomMessage zoom:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), zoom.Seq);
                Assert.Equal(expected.GetProperty("steps").GetInt32(), zoom.Steps);
                break;
            case ReleaseAllMessage release:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), release.Seq);
                break;
            case TransferTextMessage text:
                Assert.Equal(expected.GetProperty("id").GetString(), text.Id);
                Assert.Equal(expected.GetProperty("deliver").GetString(), text.Deliver.ToString().ToLowerInvariant());
                Assert.Equal(expected.GetProperty("part").GetInt32(), text.Part);
                Assert.Equal(expected.GetProperty("parts").GetInt32(), text.Parts);
                Assert.Equal(expected.GetProperty("text").GetString(), text.Text);
                Assert.DoesNotContain(text.Text.Length > 0 ? text.Text : "\u0001never", text.ToString());
                break;
            case TransferAckMessage ack:
                Assert.Equal(expected.GetProperty("id").GetString(), ack.Id);
                Assert.Equal(expected.GetProperty("part").GetInt32(), ack.Part);
                break;
            case TransferCancelMessage cancel:
                Assert.Equal(expected.GetProperty("id").GetString(), cancel.Id);
                break;
            case ClipboardGetMessage get:
                Assert.Equal(expected.GetProperty("id").GetString(), get.Id);
                break;
            default:
                Assert.Fail($"Unexpected message type {actual.GetType().Name}");
                break;
        }
    }

    private static JsonElement Case(string direction, string validity, string name) =>
        Fixtures.GetProperty(direction).GetProperty(validity).EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == name);

    private static TheoryData<string> Names(string direction, string validity) =>
        [.. Fixtures.GetProperty(direction).GetProperty(validity).EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    private static JsonElement LoadFixtures()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "protocol-v1.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}
