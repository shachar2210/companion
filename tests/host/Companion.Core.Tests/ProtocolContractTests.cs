using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Companion.Core.Input;
using Companion.Core.Protocol;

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
        JsonTypeInfo typeInfo = fixture.GetProperty("type").GetString() switch
        {
            "pair.pending" => HostMessageJsonContext.Default.PairPendingMessage,
            "pair.approved" => HostMessageJsonContext.Default.PairApprovedMessage,
            "session.ready" => HostMessageJsonContext.Default.SessionReadyMessage,
            "pong" => HostMessageJsonContext.Default.PongMessage,
            var other => throw new InvalidOperationException($"No C# type for '{other}'"),
        };

        var message = fixture.Deserialize(typeInfo)!;
        var serialized = JsonSerializer.Serialize(message, typeInfo);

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
        Assert.Equal(ProtocolConstants.MaxClientMessageBytes, Fixtures.GetProperty("maxClientMessageBytes").GetInt32());
        Assert.Equal(CloseCodes.ProtocolError, codes.GetProperty("protocolError").GetInt32());
        Assert.Equal(CloseCodes.UnsupportedVersion, codes.GetProperty("unsupportedVersion").GetInt32());
        Assert.Equal(CloseCodes.AuthFailed, codes.GetProperty("authFailed").GetInt32());
        Assert.Equal(CloseCodes.PairingInvalid, codes.GetProperty("pairingInvalid").GetInt32());
        Assert.Equal(CloseCodes.PairingDenied, codes.GetProperty("pairingDenied").GetInt32());
        Assert.Equal(CloseCodes.PairingTimeout, codes.GetProperty("pairingTimeout").GetInt32());
        Assert.Equal(CloseCodes.SessionReplaced, codes.GetProperty("sessionReplaced").GetInt32());
        Assert.Equal(CloseCodes.Revoked, codes.GetProperty("revoked").GetInt32());
        Assert.Equal(CloseCodes.RateLimited, codes.GetProperty("rateLimited").GetInt32());
        Assert.Equal(9, codes.EnumerateObject().Count());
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
