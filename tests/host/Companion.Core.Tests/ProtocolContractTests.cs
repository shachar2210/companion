using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Companion.Core.Actions;
using Companion.Core.Buttons;
using Companion.Core.Context;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Media;
using Companion.Core.Pairing;
using Companion.Core.Files;
using Companion.Core.Notifications;
using Companion.Core.Photos;
using Companion.Core.Power;
using Companion.Core.Protocol;
using Companion.Core.Screen;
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
                "input.refused" => HostMessageJsonContext.Default.InputRefusedMessage,
                "input.ack" => HostMessageJsonContext.Default.InputAckMessage,
                "context.app" => HostMessageJsonContext.Default.ContextAppMessage,
                "screen.state" => HostMessageJsonContext.Default.ScreenStateMessage,
                "screen.frame" => HostMessageJsonContext.Default.ScreenFrameMessage,
                "screen.refused" => HostMessageJsonContext.Default.ScreenRefusedMessage,
                "screen.pointed" => HostMessageJsonContext.Default.ScreenPointedMessage,
                "screen.point_refused" => HostMessageJsonContext.Default.ScreenPointRefusedMessage,
                "live.state" => HostMessageJsonContext.Default.LiveStateMessage,
                "live.frame" => HostMessageJsonContext.Default.LiveFrameMessage,
                "live.stats" => HostMessageJsonContext.Default.LiveStatsMessage,
                "photo.state" => HostMessageJsonContext.Default.PhotoStateMessage,
                "photo.accept" => HostMessageJsonContext.Default.PhotoAcceptMessage,
                "photo.ack" => HostMessageJsonContext.Default.PhotoAckMessage,
                "photo.result" => HostMessageJsonContext.Default.PhotoResultMessage,
                "photo.done" => HostMessageJsonContext.Default.PhotoDoneMessage,
                "file.offer" => HostMessageJsonContext.Default.FileOfferMessage,
                "file.data" => HostMessageJsonContext.Default.FileDataMessage,
                "file.cancel" => HostMessageJsonContext.Default.FileCancelMessage,
                "push.state" => HostMessageJsonContext.Default.PushStateMessage,
                "buttons.state" => HostMessageJsonContext.Default.ButtonsStateMessage,
                "buttons.result" => HostMessageJsonContext.Default.ButtonsResultMessage,
                "media.state" => HostMessageJsonContext.Default.MediaStateMessage,
                "media.art" => HostMessageJsonContext.Default.MediaArtMessage,
                "power.state" => HostMessageJsonContext.Default.PowerStateMessage,
                "power.result" => HostMessageJsonContext.Default.PowerResultMessage,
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
            ["screen"] = (RateBudgets.Default.Screen, "close"),
            ["live"] = (RateBudgets.Default.Live, "close"),
            ["photo"] = (RateBudgets.Default.Photo, "close"),
            ["file"] = (RateBudgets.Default.File, "close"),
            ["buttons"] = (RateBudgets.Default.Buttons, "close"),
            ["media"] = (RateBudgets.Default.Media, "close"),
            ["power"] = (RateBudgets.Default.Power, "close"),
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
        else if (parsed is PhotoOfferMessage or PhotoCancelMessage or PhotoEndMessage)
        {
            // M2.3: every photo message needs the photos feature and draws from its own budget.
            Assert.Equal(Feature.Photos, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Photo, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is FileAcceptMessage or FileDeclineMessage or FileAckMessage or FileHoldMessage)
        {
            // M2.4: the phone's answers to what the PC sends (and, M2.6, its hold) need the files feature and draw from their own budget.
            Assert.Equal(Feature.Files, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.File, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is PushSubscribeMessage or PushUnsubscribeMessage or PushTestMessage)
        {
            // M2.4: notifications need their feature; they are rare, and draw from the control budget.
            Assert.Equal(Feature.Notifications, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Control, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is ButtonsRunMessage)
        {
            // M2.5: a press of the owner's buttons needs their feature and draws from its own budget.
            Assert.Equal(Feature.Buttons, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Buttons, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is MediaGetMessage or MediaControlMessage or MediaVolumeMessage)
        {
            // M2.5: every Now Playing request needs the media feature and draws from its own budget.
            Assert.Equal(Feature.Media, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Media, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is PowerRunMessage or PowerCancelMessage)
        {
            // M2.5: power requests need the power feature and draw from their own small budget.
            Assert.Equal(Feature.Power, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Power, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is LiveAckMessage)
        {
            // M2.2: Live's acknowledgements need the screen feature and have a budget of their own (30 a second).
            Assert.Equal(Feature.Screen, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Live, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is ScreenOpenMessage or ScreenCaptureMessage or ScreenCloseMessage or ScreenPointMessage or LiveStartMessage or LiveStopMessage or LiveKeyMessage)
        {
            // M2.1: every Screen Preview request needs the screen feature and draws from its own budget.
            Assert.Equal(Feature.Screen, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Screen, MessagePolicy.For(parsed).Budget);
        }
        else if (parsed is TextInputMessage or KeyMessage or KeyHoldMessage or ActionRunMessage)
        {
            // Every keyboard message needs the keyboard feature and draws from the keyboard budget.
            Assert.Equal(Feature.Keyboard, MessagePolicy.For(parsed).Feature);
            Assert.Equal(MessageBudget.Keyboard, MessagePolicy.For(parsed).Budget);
            Assert.False(((InputMessage)parsed).IsLossy);
        }
        else
        {
            Assert.Null(MessagePolicy.For(parsed).Feature); // Touchpad input is never gated.
            Assert.NotEqual(MessageBudget.Transfer, MessagePolicy.For(parsed).Budget);
        }
    }

    [Fact]
    public void Features_match_the_contract_and_every_known_feature_is_implemented()
    {
        var features = Fixtures.GetProperty("features");

        Assert.Equal(Enum.GetValues<Feature>().Select(FeaturePolicy.WireName), features.GetProperty("known").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(FeaturePolicy.Implemented.Select(FeaturePolicy.WireName), features.GetProperty("implemented").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(
            [Feature.Keyboard, Feature.Clipboard, Feature.Context, Feature.Screen, Feature.Photos, Feature.Files, Feature.Notifications, Feature.Buttons, Feature.Media, Feature.Power],
            FeaturePolicy.Implemented);
    }

    [Fact]
    public void Button_limits_kinds_colors_and_codes_match_the_contract()
    {
        var buttons = Fixtures.GetProperty("buttons");

        Assert.Equal(ButtonsProtocol.MaxButtons, buttons.GetProperty("maxButtons").GetInt32());
        Assert.Equal(ButtonsProtocol.MaxLabelLength, buttons.GetProperty("maxLabelLength").GetInt32());
        Assert.Equal(ButtonsProtocol.MaxHintLength, buttons.GetProperty("maxHintLength").GetInt32());
        Assert.Equal(ButtonsProtocol.IdChars, buttons.GetProperty("idChars").GetInt32());
        Assert.Equal(ButtonsProtocol.ImagePixels, buttons.GetProperty("imagePixels").GetInt32());
        Assert.Equal(ButtonsProtocol.MaxImageChars, buttons.GetProperty("maxImageChars").GetInt32());
        Assert.Equal(ButtonsProtocol.Kinds.All, buttons.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(ButtonsProtocol.Colors.All, buttons.GetProperty("colors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(ButtonsProtocol.Errors.All, buttons.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(Enum.GetValues<ButtonKind>().Select(ButtonRules.WireKind), ButtonsProtocol.Kinds.All);
        foreach (var entry in buttons.GetProperty("iconDefaults").EnumerateObject())
        {
            Assert.Equal(ButtonIconSet.DefaultFor(ButtonRules.KindOf(entry.Name)!.Value), entry.Value.GetString());
        }
    }

    [Fact]
    public void Media_limits_statuses_actions_and_codes_match_the_contract()
    {
        var media = Fixtures.GetProperty("media");

        Assert.Equal(MediaProtocol.MaxTextLength, media.GetProperty("maxTextLength").GetInt32());
        Assert.Equal(MediaProtocol.MaxPositionMs, media.GetProperty("maxPositionMs").GetInt64());
        Assert.Equal(MediaProtocol.ArtPixels, media.GetProperty("artPixels").GetInt32());
        Assert.Equal(MediaProtocol.MaxArtChars, media.GetProperty("maxArtChars").GetInt32());
        Assert.Equal(MediaProtocol.Statuses.All, media.GetProperty("statuses").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(MediaProtocol.Actions.All, media.GetProperty("actions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(MediaProtocol.Errors.All, media.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(Enum.GetValues<MediaStatus>().Select(MediaText.Status), MediaProtocol.Statuses.All);
    }

    [Fact]
    public void Power_actions_grace_and_codes_match_the_contract()
    {
        var power = Fixtures.GetProperty("power");

        Assert.Equal(PowerProtocol.Actions.All, power.GetProperty("actions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(Enum.GetValues<PowerAction>().Select(PowerProtocol.WireName), PowerProtocol.Actions.All);
        Assert.Equal(PowerProtocol.GraceSeconds, power.GetProperty("graceSeconds").GetInt32());
        Assert.Equal(PowerProtocol.Errors.All, power.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Photo_limits_formats_and_codes_match_the_contract()
    {
        var photos = Fixtures.GetProperty("photos");

        Assert.Equal(PhotoProtocol.MaxPhotoBytes, photos.GetProperty("maxPhotoBytes").GetInt32());
        Assert.Equal(PhotoProtocol.MaxVideoBytes, photos.GetProperty("maxVideoBytes").GetInt64());
        Assert.Equal(PhotoProtocol.ResumeGrace.TotalMilliseconds, photos.GetProperty("resumeGraceMs").GetDouble());
        Assert.Equal(PhotoProtocol.ResumeKeyChars, photos.GetProperty("resumeKeyChars").GetInt32());
        Assert.Equal(MediaFormats.Videos.Select(MediaFormats.WireName), photos.GetProperty("videoFormats").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(PhotoProtocol.PartBytes, photos.GetProperty("partBytes").GetInt32());
        Assert.Equal(PhotoProtocol.MaxInFlight, photos.GetProperty("maxInFlight").GetInt32());
        Assert.Equal(PhotoProtocol.MaxBatch, photos.GetProperty("maxBatch").GetInt32());
        Assert.Equal(PhotoProtocol.IdleTimeout.TotalMilliseconds, photos.GetProperty("idleTimeoutMs").GetDouble());
        Assert.Equal(MediaFormats.All.Select(MediaFormats.WireName), photos.GetProperty("formats").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(PhotoProtocol.Errors.All, photos.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(PhotoProtocol.Shown.All, photos.GetProperty("shown").EnumerateArray().Select(e => e.GetString()));

        // A part is a WebSocket message the session reads whole; a whole send's offers and its end fit the burst.
        Assert.Equal(ProtocolConstants.MaxFrameBytes, PhotoProtocol.PartBytes);
        Assert.True(PhotoProtocol.MaxBatch + 2 <= RateBudgets.Default.Photo.Burst);
        Assert.True(MediaFormats.HeadBytes <= PhotoProtocol.PartBytes);
    }

    [Fact]
    public void File_limits_kinds_and_codes_match_the_contract()
    {
        var files = Fixtures.GetProperty("files");

        Assert.Equal(FileProtocol.MaxFileBytes, files.GetProperty("maxFileBytes").GetInt64());
        Assert.Equal(FileProtocol.PartBytes, files.GetProperty("partBytes").GetInt32());
        Assert.Equal(FileProtocol.ChunkParts, files.GetProperty("chunkParts").GetInt32());
        Assert.Equal(FileProtocol.MaxInFlight, files.GetProperty("maxInFlight").GetInt32());
        Assert.Equal(FileProtocol.MaxNameLength, files.GetProperty("maxNameLength").GetInt32());
        Assert.Equal(FileProtocol.IdleTimeout.TotalMilliseconds, files.GetProperty("idleTimeoutMs").GetDouble());
        Assert.Equal(FileProtocol.Kinds.All, files.GetProperty("kinds").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(FileProtocol.DeclineErrors.All, files.GetProperty("declineErrors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(FileProtocol.CancelErrors.All, files.GetProperty("cancelErrors").EnumerateArray().Select(e => e.GetString()));

        // A part is one WebSocket message the phone reads whole; the acknowledgements of a whole window, and of a fast
        // transfer for a second (25 MB/s), fit the budget.
        Assert.True(FileProtocol.PartBytes <= ProtocolConstants.MaxFrameBytes);
        Assert.Equal(FileProtocol.PartBytes * FileProtocol.ChunkParts, FileProtocol.ChunkBytes);
        Assert.True(FileProtocol.MaxInFlight * 2 <= RateBudgets.Default.File.Burst);
        Assert.True(25 * 1024 * 1024 / FileProtocol.ChunkBytes <= RateBudgets.Default.File.PerSecond);
    }

    [Fact]
    public void Notification_limits_services_and_codes_match_the_contract()
    {
        var notifications = Fixtures.GetProperty("notifications");

        Assert.Equal(PushProtocol.KeyLength, notifications.GetProperty("keyLength").GetInt32());
        Assert.Equal(PushProtocol.AuthLength, notifications.GetProperty("authLength").GetInt32());
        Assert.Equal(PushProtocol.MaxEndpointLength, notifications.GetProperty("maxEndpointLength").GetInt32());
        Assert.Equal(PushProtocol.TestInterval.TotalMilliseconds, notifications.GetProperty("testIntervalMs").GetDouble());
        Assert.Equal(PushProtocol.Services, notifications.GetProperty("services").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(PushProtocol.Errors.All, notifications.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
    }

    public static TheoryData<string, bool> EndpointExamples =>
        [.. Fixtures.GetProperty("notifications").GetProperty("endpointExamples").EnumerateArray().Select(e => (e.GetProperty("endpoint").GetString()!, e.GetProperty("allowed").GetBoolean()))];

    [Theory]
    [MemberData(nameof(EndpointExamples))]
    public void The_PC_posts_only_to_known_push_services_as_the_contract_shows(string endpoint, bool allowed)
    {
        Assert.Equal(allowed, PushEndpoints.IsAllowed(endpoint));
    }

    public static TheoryData<string> FormatExamples =>
        [.. Fixtures.GetProperty("photos").GetProperty("formatExamples").EnumerateArray().Select(e => e.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(FormatExamples))]
    public void Photos_are_recognized_by_their_own_bytes_as_the_contract_shows(string name)
    {
        var example = Fixtures.GetProperty("photos").GetProperty("formatExamples").EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);
        var bytes = Convert.FromHexString(example.GetProperty("hex").GetString()!);
        var expected = example.GetProperty("format");

        var format = MediaFormats.Detect(bytes);

        Assert.Equal(expected.ValueKind == JsonValueKind.Null ? null : expected.GetString(), format is { } f ? MediaFormats.WireName(f) : null);
    }

    [Fact]
    public void Screen_preview_limits_and_codes_match_the_contract()
    {
        var screen = Fixtures.GetProperty("screen");

        Assert.Equal(ScreenProtocol.MaxImageBytes, screen.GetProperty("maxImageBytes").GetInt32());
        Assert.Equal(ScreenProtocol.PartBytes, screen.GetProperty("partBytes").GetInt32());
        Assert.Equal(ScreenProtocol.MaxParts, screen.GetProperty("maxParts").GetInt32());
        Assert.Equal(ScreenProtocol.MaxDisplays, screen.GetProperty("maxDisplays").GetInt32());
        Assert.Equal("jpeg", screen.GetProperty("format").GetString());
        Assert.Equal(ScreenProtocol.Errors.All, screen.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(ScreenProtocol.PointErrors.All, screen.GetProperty("pointErrors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(ScreenProtocol.MaxPointAge.TotalMilliseconds, screen.GetProperty("pointMaxAgeMs").GetDouble());
        Assert.Equal(ScreenProtocol.MaxClickAge.TotalMilliseconds, screen.GetProperty("clickMaxAgeMs").GetDouble());

        // Every action the contract names is understood, and there is no other.
        var actions = screen.GetProperty("pointActions").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal(Enum.GetValues<PointAction>().Length, actions.Count);
        var parsed = actions.Select(a => ClientMessageParser.Parse(Encoding.UTF8.GetBytes(
            $$"""{"v":1,"type":"screen.point","id":1,"frame":1,"x":0.5,"y":0.5,"action":"{{a}}"}"""))).Select(r => Assert.IsType<ScreenPointMessage>(r.Message).Action);
        Assert.Equal(Enum.GetValues<PointAction>(), parsed.Order());

        // M2.2: Live video.
        var live = Fixtures.GetProperty("live");
        Assert.Equal(LiveProtocol.MaxFps, live.GetProperty("maxFps").GetInt32());
        Assert.Equal(LiveProtocol.MaxInFlight, live.GetProperty("maxInFlight").GetInt32());
        Assert.Equal(LiveProtocol.SupersededGrace.TotalMilliseconds, live.GetProperty("supersededGraceMs").GetDouble());
        Assert.Equal(LiveProtocol.Reasons.All, live.GetProperty("reasons").EnumerateArray().Select(e => e.GetString()));
        foreach (var quality in new[] { LiveQuality.Hd720, LiveQuality.Hd1080 })
        {
            var box = live.GetProperty("qualities").GetProperty(LiveProtocol.Wire.Of(quality));
            Assert.Equal(LiveProtocol.Box(quality), (box[0].GetInt32(), box[1].GetInt32()));
        }

        // Acknowledgements at the full frame rate stay well inside their budget.
        Assert.True(RateBudgets.Default.Live.PerSecond >= LiveProtocol.MaxFps * 2);

        // A picture's part is a WebSocket message of its own, never larger than the largest frame the phone sends.
        Assert.True(ScreenProtocol.PartBytes <= ProtocolConstants.MaxFrameBytes);
        Assert.True(ScreenCaptureLimits.Default.MaxBytes <= ScreenProtocol.MaxImageBytes);
    }

    [Fact]
    public void Known_apps_and_the_app_field_rule_match_the_contract()
    {
        var context = Fixtures.GetProperty("context");

        Assert.Equal(KnownApps.All, context.GetProperty("apps").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("context", context.GetProperty("actionRunApp").GetProperty("feature").GetString());
        var run = new ActionRunMessage(1, new KeysAction([new KeyChord(Modifiers.None, Key.Space)]), KnownApps.Ableton);
        Assert.Equal(Feature.Context, MessagePolicy.FieldFeature(run));
        Assert.Null(MessagePolicy.FieldFeature(run with { App = null }));
    }

    public static TheoryData<string, string?, int?> Images =>
        [.. Fixtures.GetProperty("context").GetProperty("images").EnumerateArray().Select(e => (
            e.GetProperty("image").GetString()!,
            e.GetProperty("app").GetString(),
            e.TryGetProperty("version", out var v) ? v.GetInt32() : (int?)null))];

    [Theory]
    [MemberData(nameof(Images))]
    public void Programs_are_identified_by_file_name_as_the_contract_shows(string image, string? app, int? version)
    {
        var identity = KnownApps.Identify(image);

        Assert.Equal(app, identity?.Id);
        Assert.Equal(version, identity?.Version);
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
    public void Keyboard_limits_keys_and_codes_match_the_contract()
    {
        var keyboard = Fixtures.GetProperty("keyboard");

        Assert.Equal(KeyTable.MaxTextUnits, keyboard.GetProperty("maxTextUnits").GetInt32());
        Assert.Equal(KeyTable.MaxBack, keyboard.GetProperty("maxBack").GetInt32());
        Assert.Equal(KeyTable.MaxRepeat, keyboard.GetProperty("maxRepeat").GetInt32());
        Assert.Equal(KeysAction.MaxChords, keyboard.GetProperty("maxChords").GetInt32());
        Assert.Equal(KeyTable.ModifierOrder.Select(KeyTable.NameOf), keyboard.GetProperty("modifiers").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(Enum.GetValues<Key>().Select(KeyTable.NameOf), keyboard.GetProperty("keys").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(KeyTable.MaxContext, keyboard.GetProperty("maxContext").GetInt32());
        Assert.Equal(KeyboardErrors.All, keyboard.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(TransferErrors.ModifierHeld, KeyboardErrors.Code(Companion.Core.Input.TextInputOutcome.ModifierHeld));
        Assert.Equal(KeyboardErrors.ContextChanged, KeyboardErrors.Code(Companion.Core.Input.TextInputOutcome.ContextChanged));
        Assert.Null(KeyboardErrors.Code(Companion.Core.Input.TextInputOutcome.Sent));
    }

    [Fact]
    public void The_largest_keyboard_message_fits_its_1_KB_limit()
    {
        // 256 three-byte characters (the worst case in UTF-8), every Backspace, the largest seq.
        var text = new string('\u4e2d', KeyTable.MaxTextUnits);
        var options = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var json = JsonSerializer.Serialize(new { v = 1, type = "input.text", seq = ProtocolConstants.MaxSeq, ctx = KeyTable.MaxContext, back = KeyTable.MaxBack, text }, options);
        var bytes = Encoding.UTF8.GetByteCount(json);

        Assert.True(bytes <= MessagePolicy.ByType["input.text"].MaxBytes, $"{bytes} bytes");
        Assert.True(ClientMessageParser.Parse(Encoding.UTF8.GetBytes(json)).IsSuccess);
    }

    [Fact]
    public void Key_names_are_exact_and_never_numbers()
    {
        Assert.True(KeyTable.Keys.ContainsKey("KeyA"));
        Assert.False(KeyTable.Keys.ContainsKey("keya"));
        Assert.False(KeyTable.Keys.ContainsKey("0")); // Enum.TryParse would accept numbers.
        Assert.False(KeyTable.Keys.ContainsKey("ctrl"));
        Assert.Equal(4, KeyTable.ModifierNames.Count);
    }

    [Fact]
    public void Keyboard_messages_keep_text_and_keys_out_of_ToString()
    {
        var text = (TextInputMessage)Parse("{\"v\":1,\"type\":\"input.text\",\"seq\":1,\"ctx\":3,\"back\":2,\"text\":\"secret-word\"}");
        var key = (KeyMessage)Parse("{\"v\":1,\"type\":\"input.key\",\"seq\":2,\"key\":\"KeyQ\",\"mods\":[\"ctrl\"]}");
        var hold = (KeyHoldMessage)Parse("{\"v\":1,\"type\":\"input.key_hold\",\"seq\":3,\"key\":\"win\",\"state\":\"down\"}");
        var action = (ActionRunMessage)Parse("{\"v\":1,\"type\":\"action.run\",\"seq\":4,\"action\":{\"kind\":\"keys\",\"chords\":[[\"alt\",\"KeyQ\"]]}}");

        Assert.DoesNotContain("secret", text.ToString());
        Assert.DoesNotContain("KeyQ", key.ToString());
        Assert.DoesNotContain("Ctrl", key.ToString());
        Assert.DoesNotContain("Win", hold.ToString());
        Assert.DoesNotContain("KeyQ", action.ToString());
        Assert.DoesNotContain("Alt", action.ToString());

        static ClientMessage Parse(string json) => ClientMessageParser.Parse(Encoding.UTF8.GetBytes(json)).Message!;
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
        var typed = new PairRequestMessage(null, "48210937", "iPhone", new DeviceProof("Xk2pQ7vN0aLm4RtY8sWc1g", "super-secret-value-that-must-not-leak"));
        Assert.DoesNotContain("48210937", typed.ToString());
        Assert.DoesNotContain("super-secret", typed.ToString());
        Assert.DoesNotContain("super-secret", typed.Replaces!.ToString());
    }

    [Fact]
    public void Pairing_limits_match_the_fixtures()
    {
        var pairing = Fixtures.GetProperty("pairing");

        Assert.Equal(ProtocolConstants.PairingCodeDigits, pairing.GetProperty("codeDigits").GetInt32());
        Assert.Equal(ProtocolConstants.MaxPairingCodeAttempts, pairing.GetProperty("maxCodeAttempts").GetInt32());
    }

    [Fact]
    public void Pairing_refusals_match_the_fixtures_and_fit_a_close_reason()
    {
        var names = Fixtures.GetProperty("pairing").GetProperty("refusals").GetProperty("names").EnumerateArray().Select(n => n.GetString()).ToArray();

        Assert.Equal(names, PairingRefusals.All.Select(PairingRefusals.WireName));
        foreach (var refusal in PairingRefusals.All)
        {
            var reason = PairingRefusals.CloseReason(refusal);
            Assert.StartsWith(PairingRefusals.WireName(refusal) + ": ", reason, StringComparison.Ordinal);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(reason) <= 123, $"close reasons are limited to 123 bytes: {reason}");
        }
    }

    private static void AssertMatches(JsonElement expected, ClientMessage actual)
    {
        switch (actual)
        {
            case PairRequestMessage pair:
                Assert.Equal(expected.TryGetProperty("token", out var token) ? token.GetString() : null, pair.Token);
                Assert.Equal(expected.TryGetProperty("code", out var code) ? code.GetString() : null, pair.Code);
                Assert.Equal(expected.GetProperty("deviceName").GetString(), pair.DeviceName);
                if (expected.TryGetProperty("replaces", out var replaces))
                {
                    Assert.Equal(replaces.GetProperty("deviceId").GetString(), pair.Replaces?.DeviceId);
                    Assert.Equal(replaces.GetProperty("secret").GetString(), pair.Replaces?.Secret);
                }
                else
                {
                    Assert.Null(pair.Replaces);
                }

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
            case ScreenOpenMessage or ScreenCloseMessage:
                break;
            case ScreenCaptureMessage capture:
                Assert.Equal(expected.GetProperty("id").GetInt32(), capture.Id);
                Assert.Equal(expected.TryGetProperty("display", out var display) ? display.GetInt32() : 0, capture.Display);
                Assert.Equal(expected.TryGetProperty("quality", out var quality) && quality.GetString() == "full" ? ScreenQuality.Full : ScreenQuality.Preview, capture.Quality);
                break;
            case ScreenPointMessage point:
                Assert.Equal(expected.GetProperty("id").GetInt32(), point.Id);
                Assert.Equal(expected.TryGetProperty("frame", out var frame) ? frame.GetInt32() : null, point.Frame);
                Assert.Equal(expected.TryGetProperty("live", out var live) ? live.GetInt32() : null, point.Live);
                Assert.Equal(expected.GetProperty("x").GetDouble(), point.X);
                Assert.Equal(expected.GetProperty("y").GetDouble(), point.Y);
                Assert.Equal(
                    (expected.TryGetProperty("action", out var pointAction) ? pointAction.GetString() : null) switch
                    {
                        "click" => PointAction.Click,
                        "double" => PointAction.DoubleClick,
                        _ => PointAction.Move,
                    },
                    point.Action);
                break;
            case LiveStartMessage start:
                Assert.Equal(expected.TryGetProperty("display", out var liveDisplay) ? liveDisplay.GetInt32() : 0, start.Display);
                Assert.Equal(expected.TryGetProperty("quality", out var liveQuality) && liveQuality.GetString() == "1080p" ? LiveQuality.Hd1080 : LiveQuality.Hd720, start.Quality);
                break;
            case LiveAckMessage ack:
                Assert.Equal(expected.GetProperty("seq").GetInt32(), ack.Seq);
                break;
            case LiveStopMessage or LiveKeyMessage:
                break;
            case PhotoOfferMessage offer:
                Assert.Equal(expected.GetProperty("id").GetInt32(), offer.Id);
                Assert.Equal(expected.GetProperty("batch").GetInt32(), offer.Batch);
                Assert.Equal(expected.GetProperty("bytes").GetInt64(), offer.Bytes);
                Assert.Equal(expected.TryGetProperty("resume", out var resume) ? resume.GetString() : null, offer.Resume);
                break;
            case FileAcceptMessage accept:
                Assert.Equal(expected.GetProperty("id").GetInt32(), accept.Id);
                Assert.Equal(expected.GetProperty("from").GetInt64(), accept.From);
                break;
            case FileDeclineMessage decline:
                Assert.Equal(expected.GetProperty("id").GetInt32(), decline.Id);
                Assert.Equal(expected.GetProperty("error").GetString(), decline.Error);
                break;
            case FileAckMessage fileAck:
                Assert.Equal(expected.GetProperty("id").GetInt32(), fileAck.Id);
                Assert.Equal(expected.GetProperty("offset").GetInt64(), fileAck.Offset);
                break;
            case FileHoldMessage hold:
                Assert.Equal(expected.GetProperty("hold").GetBoolean(), hold.Hold);
                break;
            case PushSubscribeMessage subscribe:
                Assert.Equal(expected.GetProperty("endpoint").GetString(), subscribe.Endpoint);
                Assert.Equal(expected.GetProperty("p256dh").GetString(), subscribe.P256dh);
                Assert.Equal(expected.GetProperty("auth").GetString(), subscribe.Auth);
                Assert.DoesNotContain(subscribe.Auth, subscribe.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("web.push", subscribe.ToString(), StringComparison.Ordinal);
                break;
            case PushUnsubscribeMessage or PushTestMessage:
                break;
            case ButtonsRunMessage press:
                Assert.Equal(expected.GetProperty("id").GetString(), press.Id);
                Assert.Equal(expected.GetProperty("req").GetInt32(), press.Req);
                break;
            case MediaGetMessage or PowerCancelMessage:
                break;
            case MediaControlMessage control:
                Assert.Equal(expected.GetProperty("action").GetString(), MediaProtocol.Actions.All[(int)control.Action]);
                Assert.Equal(expected.TryGetProperty("positionMs", out var position) ? position.GetInt64() : null, control.PositionMs);
                break;
            case MediaVolumeMessage volume:
                Assert.Equal(expected.TryGetProperty("level", out var level) ? level.GetInt32() : null, volume.Level);
                Assert.Equal(expected.TryGetProperty("muted", out var muted) ? muted.GetBoolean() : null, volume.Muted);
                break;
            case PowerRunMessage power:
                Assert.Equal(expected.GetProperty("action").GetString(), PowerProtocol.WireName(power.Action));
                break;
            case PhotoCancelMessage cancel:
                Assert.Equal(expected.GetProperty("id").GetInt32(), cancel.Id);
                break;
            case PhotoEndMessage end:
                Assert.Equal(expected.GetProperty("batch").GetInt32(), end.Batch);
                break;
            case TextInputMessage text:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), text.Seq);
                Assert.Equal(expected.TryGetProperty("back", out var back) ? back.GetInt32() : 0, text.Back);
                Assert.Equal(expected.GetProperty("text").GetString(), text.Text);
                break;
            case KeyMessage key:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), key.Seq);
                Assert.Equal(expected.GetProperty("key").GetString(), KeyTable.NameOf(key.Key));
                Assert.Equal(ModifiersOf(expected, "mods"), key.Modifiers);
                Assert.Equal(expected.TryGetProperty("repeat", out var repeat) ? repeat.GetInt32() : 1, key.Repeat);
                break;
            case KeyHoldMessage hold:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), hold.Seq);
                Assert.Equal(expected.GetProperty("key").GetString(), KeyTable.NameOf(hold.Modifier));
                Assert.Equal(expected.GetProperty("state").GetString() == "down" ? ButtonState.Down : ButtonState.Up, hold.State);
                break;
            case ActionRunMessage run:
                Assert.Equal(expected.GetProperty("seq").GetInt64(), run.Seq);
                Assert.Equal(expected.TryGetProperty("app", out var app) ? app.GetString() : null, run.App);
                var action = expected.GetProperty("action");
                Assert.Equal(action.GetProperty("kind").GetString(), run.Action.Kind);
                Assert.Equal(ActionTier.InputEquivalent, run.Action.Tier);
                var chords = Assert.IsType<KeysAction>(run.Action).Chords;
                Assert.Equal(action.GetProperty("chords").GetArrayLength(), chords.Count);
                foreach (var (names, chord) in action.GetProperty("chords").EnumerateArray().Zip(chords))
                {
                    var written = names.EnumerateArray().Select(n => n.GetString()!).ToList();
                    Assert.Equal(written.Where(KeyTable.ModifierNames.ContainsKey).Aggregate(Modifiers.None, (all, n) => all | KeyTable.ModifierNames[n]), chord.Modifiers);
                    Assert.Equal(written.Where(KeyTable.Keys.ContainsKey).Select(n => (Key?)KeyTable.Keys[n]).SingleOrDefault(), chord.Key);
                    Assert.Equal(1, chord.Repeat);
                }

                break;
            default:
                Assert.Fail($"Unexpected message type {actual.GetType().Name}");
                break;
        }
    }

    private static Modifiers ModifiersOf(JsonElement message, string name) =>
        message.TryGetProperty(name, out var list)
            ? list.EnumerateArray().Aggregate(Modifiers.None, (all, m) => all | KeyTable.ModifierNames[m.GetString()!])
            : Modifiers.None;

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
