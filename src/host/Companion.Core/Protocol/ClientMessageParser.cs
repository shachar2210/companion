using System.Globalization;
using System.Text;
using System.Text.Json;
using Companion.Core.Actions;
using Companion.Core.Buttons;
using Companion.Core.Context;
using Companion.Core.Files;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Media;
using Companion.Core.Notifications;
using Companion.Core.Photos;
using Companion.Core.Power;
using Companion.Core.Screen;

namespace Companion.Core.Protocol;

public enum ProtocolError
{
    None,
    Malformed,
    UnsupportedVersion,
    UnknownType,
    InvalidField,
}

public readonly record struct ParseResult(ClientMessage? Message, ProtocolError Error, string? Detail)
{
    public bool IsSuccess => Message is not null;

    public static ParseResult Success(ClientMessage message) => new(message, ProtocolError.None, null);

    public static ParseResult Failure(ProtocolError error, string detail) => new(null, error, detail);
}

/// <summary>
/// Strict, allocation-light parser for client-to-host messages. Every field the host acts on is
/// type- and range-checked; unknown fields are ignored for forward compatibility. Error details
/// never echo client-supplied values, so they are safe to send back in a close reason.
/// </summary>
public static class ClientMessageParser
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 4 };

    private static readonly Dictionary<string, MouseButton> Buttons = new(StringComparer.Ordinal)
    {
        ["left"] = MouseButton.Left,
        ["right"] = MouseButton.Right,
        ["middle"] = MouseButton.Middle,
    };

    private static readonly Dictionary<string, ButtonState> States = new(StringComparer.Ordinal)
    {
        ["down"] = ButtonState.Down,
        ["up"] = ButtonState.Up,
    };

    private static readonly Dictionary<string, ScreenQuality> Qualities = new(StringComparer.Ordinal)
    {
        ["preview"] = ScreenQuality.Preview,
        ["full"] = ScreenQuality.Full,
    };

    private static readonly Dictionary<string, LiveQuality> LiveQualities = new(StringComparer.Ordinal)
    {
        ["720p"] = LiveQuality.Hd720,
        ["1080p"] = LiveQuality.Hd1080,
    };

    private static readonly Dictionary<string, PointAction> PointActions = new(StringComparer.Ordinal)
    {
        ["move"] = PointAction.Move,
        ["click"] = PointAction.Click,
        ["double"] = PointAction.DoubleClick,
    };

    /// <summary>screen.point: exactly one of 'frame' (a still picture) and 'live' (a live frame); 'action' optional.</summary>
    private static ScreenPointMessage ScreenPoint(FieldReader fields)
    {
        if (fields.Has("frame") == fields.Has("live"))
        {
            fields.Reject("exactly one of 'frame' and 'live' is required");
        }

        var id = fields.Integer("id", 1, ScreenProtocol.MaxCaptureId);
        int? frame = fields.Has("frame") ? fields.Integer("frame", 1, ScreenProtocol.MaxCaptureId) : null;
        int? live = fields.Has("live") ? fields.Integer("live", 1, int.MaxValue) : null;
        var x = fields.Fraction("x");
        var y = fields.Fraction("y");
        var action = fields.Has("action") ? fields.Choice("action", PointActions) : PointAction.Move;
        return new ScreenPointMessage(id, frame, live, x, y, action);
    }

    private static readonly Dictionary<string, string> DeclineErrors = FileProtocol.DeclineErrors.All.ToDictionary(e => e, StringComparer.Ordinal);

    private static readonly Dictionary<string, MediaAction> MediaActions = new(StringComparer.Ordinal)
    {
        [MediaProtocol.Actions.Play] = MediaAction.Play,
        [MediaProtocol.Actions.Pause] = MediaAction.Pause,
        [MediaProtocol.Actions.Toggle] = MediaAction.Toggle,
        [MediaProtocol.Actions.Next] = MediaAction.Next,
        [MediaProtocol.Actions.Previous] = MediaAction.Previous,
        [MediaProtocol.Actions.Seek] = MediaAction.Seek,
    };

    private static readonly Dictionary<string, PowerAction> PowerActions =
        Enum.GetValues<PowerAction>().ToDictionary(PowerProtocol.WireName, a => a, StringComparer.Ordinal);

    /// <summary>M2.5: a seek carries where to (0 to a day, in ms); no other action carries a position.</summary>
    private static MediaControlMessage MediaControl(FieldReader fields)
    {
        var action = fields.Choice("action", MediaActions);
        long? position = null;
        if (action == MediaAction.Seek)
        {
            position = fields.Long("positionMs", 0, MediaProtocol.MaxPositionMs);
        }
        else if (fields.Has("positionMs"))
        {
            fields.Reject("only a seek carries 'positionMs'");
        }

        return new MediaControlMessage(action, position);
    }

    /// <summary>M2.5: a volume from 0 to 100, a mute, or both; a change of nothing is invalid.</summary>
    private static MediaVolumeMessage MediaVolume(FieldReader fields)
    {
        int? level = fields.Has("level") ? fields.Integer("level", 0, 100) : null;
        bool? muted = fields.Has("muted") ? fields.Boolean("muted") : null;
        if (level is null && muted is null)
        {
            fields.Reject("'level', 'muted' or both are required");
        }

        return new MediaVolumeMessage(level, muted);
    }

    private static readonly Dictionary<string, TransferDelivery> Deliveries = new(StringComparer.Ordinal)
    {
        ["clipboard"] = TransferDelivery.Clipboard,
        ["paste"] = TransferDelivery.Paste,
        ["type"] = TransferDelivery.Type,
        ["lab"] = TransferDelivery.Lab,
    };

    public static ParseResult Parse(ReadOnlyMemory<byte> utf8Json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json, DocumentOptions);
        }
        catch (JsonException)
        {
            return ParseResult.Failure(ProtocolError.Malformed, "message is not valid JSON");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ParseResult.Failure(ProtocolError.Malformed, "message must be a JSON object");
            }

            if (!root.TryGetProperty("v", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var version))
            {
                return ParseResult.Failure(ProtocolError.InvalidField, "'v' must be an integer");
            }

            if (version != ProtocolConstants.Version)
            {
                return ParseResult.Failure(ProtocolError.UnsupportedVersion, "unsupported protocol version");
            }

            if (!root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String
                || !TryGetString(typeElement, out var type))
            {
                return ParseResult.Failure(ProtocolError.InvalidField, "'type' must be a string");
            }

            var fields = new FieldReader(root);
            ClientMessage? message = type switch
            {
                "pair.request" => PairRequest(fields),
                "auth.request" => new AuthRequestMessage(fields.Token("deviceId", 16, 64), fields.Token("secret", 32, 128)),
                "ping" => new PingMessage(fields.Number("t", double.MaxValue)),
                "input.pointer.move" => new PointerMoveMessage(
                    fields.Seq(), fields.Number("dx", ProtocolConstants.MaxPointerDelta), fields.Number("dy", ProtocolConstants.MaxPointerDelta)),
                "input.button" => new ButtonMessage(fields.Seq(), fields.Choice("button", Buttons), fields.Choice("state", States)),
                "input.scroll" => new ScrollMessage(
                    fields.Seq(), fields.Number("dx", ProtocolConstants.MaxScrollDelta), fields.Number("dy", ProtocolConstants.MaxScrollDelta)),
                "input.zoom" => new ZoomMessage(fields.Seq(), fields.NonZeroInteger("steps", ProtocolConstants.MaxZoomSteps)),
                "input.drag_start" => new DragStartMessage(
                    fields.Seq(), fields.Number("dx", ProtocolConstants.MaxPointerDelta), fields.Number("dy", ProtocolConstants.MaxPointerDelta)),
                "input.release_all" => new ReleaseAllMessage(fields.Seq()),
                "input.text" => TextInput(fields),
                "input.key" => new KeyMessage(
                    fields.Seq(), fields.Choice("key", KeyTable.Keys), fields.ModifierList("mods"), fields.OptionalInteger("repeat", 1, 1, KeyTable.MaxRepeat)),
                "input.key_hold" => new KeyHoldMessage(fields.Seq(), fields.Choice("key", KeyTable.ModifierNames), fields.Choice("state", States)),
                "action.run" => new ActionRunMessage(fields.Seq(), fields.Action("action"), fields.OptionalApp("app")),
                "transfer.text" => TransferText(fields),
                "transfer.ack" => new TransferAckMessage(fields.TransferId(), fields.Integer("part", 0, ProtocolConstants.MaxTransferParts - 1)),
                "transfer.cancel" => new TransferCancelMessage(fields.TransferId()),
                "clipboard.get" => new ClipboardGetMessage(fields.TransferId()),
                "screen.open" => new ScreenOpenMessage(),
                "screen.capture" => new ScreenCaptureMessage(
                    fields.Integer("id", 1, ScreenProtocol.MaxCaptureId),
                    fields.OptionalInteger("display", 0, 0, ScreenProtocol.MaxDisplays - 1),
                    fields.Has("quality") ? fields.Choice("quality", Qualities) : ScreenQuality.Preview),
                "screen.close" => new ScreenCloseMessage(),
                "screen.point" => ScreenPoint(fields),
                "live.start" => new LiveStartMessage(
                    fields.OptionalInteger("display", 0, 0, ScreenProtocol.MaxDisplays - 1),
                    fields.Has("quality") ? fields.Choice("quality", LiveQualities) : LiveQuality.Hd720),
                "live.stop" => new LiveStopMessage(),
                "live.ack" => new LiveAckMessage(fields.Integer("seq", 1, int.MaxValue)),
                "live.key" => new LiveKeyMessage(),
                // M2.3: any positive size up to the largest video parses (M2.4); a photo larger than the PC takes is answered
                // (too_large) once its bytes show it is one, not a protocol error.
                "photo.offer" => new PhotoOfferMessage(
                    fields.Integer("id", 1, int.MaxValue),
                    fields.Integer("batch", 1, int.MaxValue),
                    fields.Long("bytes", 1, PhotoProtocol.MaxVideoBytes),
                    fields.Has("resume") ? fields.Token("resume", PhotoProtocol.ResumeKeyChars, PhotoProtocol.ResumeKeyChars) : null),
                "photo.cancel" => new PhotoCancelMessage(fields.Integer("id", 1, int.MaxValue)),
                "photo.end" => new PhotoEndMessage(fields.Integer("batch", 1, int.MaxValue)),
                "file.accept" => new FileAcceptMessage(fields.Integer("id", 1, int.MaxValue), fields.Long("from", 0, FileProtocol.MaxFileBytes)),
                "file.decline" => new FileDeclineMessage(fields.Integer("id", 1, int.MaxValue), fields.Choice("error", DeclineErrors)),
                "file.ack" => new FileAckMessage(fields.Integer("id", 1, int.MaxValue), fields.Long("offset", 0, FileProtocol.MaxFileBytes)),
                "file.away" => new FileAwayMessage(fields.Boolean("away")),
                "push.subscribe" => new PushSubscribeMessage(fields.PushEndpoint("endpoint"), fields.PushKey("p256dh"), fields.PushAuth("auth")),
                "push.unsubscribe" => new PushUnsubscribeMessage(),
                "push.test" => new PushTestMessage(),
                "buttons.run" => new ButtonsRunMessage(
                    fields.Token("id", ButtonsProtocol.IdChars, ButtonsProtocol.IdChars), fields.Integer("req", 1, int.MaxValue)),
                "media.get" => new MediaGetMessage(),
                "media.control" => MediaControl(fields),
                "media.volume" => MediaVolume(fields),
                "power.run" => new PowerRunMessage(fields.Choice("action", PowerActions)),
                "power.cancel" => new PowerCancelMessage(),
                _ => null,
            };

            if (message is null)
            {
                return ParseResult.Failure(ProtocolError.UnknownType, "unknown message type");
            }

            return fields.Error is null
                ? ParseResult.Success(message)
                : ParseResult.Failure(ProtocolError.InvalidField, fields.Error);
        }
    }

    private static TransferTextMessage TransferText(FieldReader fields)
    {
        var id = fields.TransferId();
        var deliver = fields.Choice("deliver", Deliveries);
        var parts = fields.Integer("parts", 1, ProtocolConstants.MaxTransferParts);
        var part = fields.Integer("part", 0, ProtocolConstants.MaxTransferParts - 1);
        if (fields.Error is null && part >= parts)
        {
            fields.Reject("'part' must be less than 'parts'");
        }

        return new TransferTextMessage(id, deliver, part, parts, fields.TransferText("text"));
    }

    private static PairRequestMessage PairRequest(FieldReader fields)
    {
        var hasToken = fields.Has("token");
        if (hasToken == fields.Has("code"))
        {
            fields.Reject("exactly one of 'token' and 'code' is required");
        }

        var token = hasToken ? fields.Token("token", 16, 64) : null;
        var code = hasToken ? null : fields.PairingCode("code");
        var name = fields.DisplayName("deviceName", 64);
        DeviceProof? replaces = null;
        if (fields.Has("replaces"))
        {
            var proof = fields.Object("replaces");
            if (proof is { } element)
            {
                var inner = new FieldReader(element);
                var deviceId = inner.Token("deviceId", 16, 64);
                var secret = inner.Token("secret", 32, 128);
                if (inner.Error is null)
                {
                    replaces = new DeviceProof(deviceId, secret);
                }
                else
                {
                    fields.Reject($"'replaces': {inner.Error}");
                }
            }
        }

        return new PairRequestMessage(token, code, name, replaces);
    }

    private static TextInputMessage TextInput(FieldReader fields)
    {
        var seq = fields.Seq();
        var ctx = fields.Integer("ctx", 1, KeyTable.MaxContext);
        var back = fields.OptionalInteger("back", 0, 0, KeyTable.MaxBack);
        var text = fields.TypedText("text");
        if (fields.Error is null && back == 0 && text.Length == 0)
        {
            fields.Reject("'text' may be empty only when 'back' deletes something");
        }

        return new TextInputMessage(seq, ctx, back, text);
    }

    /// <summary>
    /// <see cref="JsonElement.GetString"/> throws for strings that are not valid UTF-16 (a lone surrogate
    /// escape such as <c>\ud800</c>) or not valid UTF-8; the parser reports those as invalid fields.
    /// </summary>
    private static bool TryGetString(JsonElement element, out string value)
    {
        try
        {
            value = element.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            value = string.Empty;
            return false;
        }
    }

    /// <summary>Reads typed fields from a message object, remembering the first validation failure.</summary>
    private sealed class FieldReader(JsonElement root)
    {
        public string? Error { get; private set; }

        public long Seq()
        {
            if (root.TryGetProperty("seq", out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt64(out var seq)
                && seq is >= 1 and <= ProtocolConstants.MaxSeq)
            {
                return seq;
            }

            return Fail<long>("'seq' must be an integer between 1 and 2^53-1");
        }

        public double Number(string name, double maxMagnitude)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetDouble(out var value)
                && double.IsFinite(value)
                && Math.Abs(value) <= maxMagnitude)
            {
                return value;
            }

            return Fail<double>($"'{name}' must be a finite number within the allowed range");
        }

        /// <summary>A finite number in [0, 1): a point inside a picture, as a fraction of its width or height.</summary>
        public double Fraction(string name)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetDouble(out var value)
                && double.IsFinite(value)
                && value >= 0
                && value < 1)
            {
                return value;
            }

            return Fail<double>($"'{name}' must be a number from 0 up to (not including) 1");
        }

        public int NonZeroInteger(string name, int maxMagnitude)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt32(out var value)
                && value != 0
                && Math.Abs(value) <= maxMagnitude)
            {
                return value;
            }

            return Fail<int>($"'{name}' must be a non-zero integer within the allowed range");
        }

        /// <summary>An integer in [<paramref name="min"/>, <paramref name="max"/>] that may exceed 32 bits (M2.4: sizes of videos).</summary>
        public long Long(string name, long min, long max)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt64(out var value)
                && value >= min
                && value <= max)
            {
                return value;
            }

            return Fail<long>($"'{name}' must be an integer within the allowed range");
        }

        /// <summary>M2.4: a push subscription's endpoint: an absolute https URL of at most 1024 characters, without spaces or controls.</summary>
        public string PushEndpoint(string name)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var value)
                && value.Length <= PushProtocol.MaxEndpointLength
                && value.All(c => c > ' ' && c < (char)0x7F)
                && Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps)
            {
                return value;
            }

            return Fail<string>($"'{name}' must be an https URL of at most {PushProtocol.MaxEndpointLength.ToString(CultureInfo.InvariantCulture)} characters");
        }

        /// <summary>M2.4: a P-256 public key, uncompressed, in base64url (87 characters, 65 bytes starting with 0x04).</summary>
        public string PushKey(string name) =>
            root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String && TryGetString(element, out var value) && PushKeys.IsPublicKey(value)
                ? value
                : Fail<string>($"'{name}' must be a P-256 public key in base64url");

        /// <summary>M2.4: a subscription's authentication secret in base64url (22 characters, 16 bytes).</summary>
        public string PushAuth(string name) =>
            root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String && TryGetString(element, out var value) && PushKeys.IsAuthSecret(value)
                ? value
                : Fail<string>($"'{name}' must be a 16-byte secret in base64url");

        /// <summary>Like <see cref="Integer"/>, but <paramref name="fallback"/> when the field is absent.</summary>
        public int OptionalInteger(string name, int fallback, int min, int max) =>
            root.TryGetProperty(name, out _) ? Integer(name, min, max) : fallback;

        /// <summary>An integer in [<paramref name="min"/>, <paramref name="max"/>] (no fractions).</summary>
        public int Integer(string name, int min, int max)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt32(out var value)
                && value >= min
                && value <= max)
            {
                return value;
            }

            return Fail<int>($"'{name}' must be an integer within the allowed range");
        }

        public T Choice<T>(string name, IReadOnlyDictionary<string, T> allowed)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var text)
                && allowed.TryGetValue(text, out var value))
            {
                return value;
            }

            return Fail<T>($"'{name}' has an unsupported value");
        }

        /// <summary>
        /// The app an action is meant for (M1.5): absent, or one of <see cref="KnownApps.All"/>. Anything else
        /// (another string, null, a number) is invalid rather than ignored, so a typo never drops the app check.
        /// </summary>
        public string? OptionalApp(string name)
        {
            if (!root.TryGetProperty(name, out var element))
            {
                return null;
            }

            if (element.ValueKind == JsonValueKind.String && TryGetString(element, out var text) && KnownApps.All.Contains(text, StringComparer.Ordinal))
            {
                return text;
            }

            return Fail<string?>($"'{name}' must be a known app");
        }

        /// <summary>Opaque base64url credential (pairing token, device id or secret).</summary>
        public string Token(string name, int minLength, int maxLength)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var value)
                && value.Length >= minLength
                && value.Length <= maxLength
                && value.All(IsBase64UrlChar))
            {
                return value;
            }

            return Fail<string>($"'{name}' must be a base64url string of the expected length");
        }

        public bool Has(string name) => root.TryGetProperty(name, out _);

        /// <summary>M2.5: true or false, nothing else (not 0, 1 or a word).</summary>
        public bool Boolean(string name) =>
            root.TryGetProperty(name, out var element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? element.GetBoolean()
                : Fail<bool>($"'{name}' must be true or false");

        /// <summary>The pairing code typed from the PC screen: exactly <see cref="ProtocolConstants.PairingCodeDigits"/> ASCII digits.</summary>
        public string PairingCode(string name)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var value)
                && value.Length == ProtocolConstants.PairingCodeDigits
                && value.All(char.IsAsciiDigit))
            {
                return value;
            }

            return Fail<string>($"'{name}' must be {ProtocolConstants.PairingCodeDigits} digits");
        }

        /// <summary>A nested object, or null (with the failure recorded) when the field isn't one.</summary>
        public JsonElement? Object(string name)
        {
            if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Object)
            {
                return element;
            }

            Reject($"'{name}' must be an object");
            return null;
        }

        /// <summary>A transfer id chosen by the phone: 1-32 characters of [A-Za-z0-9_-].</summary>
        public string TransferId() => Token("id", 1, ProtocolConstants.MaxTransferIdLength);

        /// <summary>
        /// Transferred text: untrusted data that is only ever placed on the clipboard or typed, never
        /// interpreted. It must be well-formed UTF-16 (no lone surrogates), contain no NUL (which would
        /// end the text early in the Windows clipboard) and fit one part.
        /// </summary>
        public string TransferText(string name)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var value))
            {
                if (!value.Contains('\0') && Encoding.UTF8.GetByteCount(value) <= ProtocolConstants.PartTextBytes)
                {
                    return value;
                }
            }

            return Fail<string>($"'{name}' must be text without NUL, at most {ProtocolConstants.PartTextBytes.ToString(CultureInfo.InvariantCulture)} UTF-8 bytes per part");
        }

        /// <summary>An optional array of distinct modifier names; none when absent.</summary>
        public Modifiers ModifierList(string name)
        {
            if (!root.TryGetProperty(name, out var element))
            {
                return Modifiers.None;
            }

            var modifiers = Modifiers.None;
            if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() <= KeyTable.ModifierOrder.Count)
            {
                foreach (var item in element.EnumerateArray())
                {
                    if (!TryModifier(item, out var modifier) || (modifiers & modifier) != 0)
                    {
                        return Fail<Modifiers>($"'{name}' must list distinct modifiers (ctrl, alt, shift, win)");
                    }

                    modifiers |= modifier;
                }

                return modifiers;
            }

            return Fail<Modifiers>($"'{name}' must list distinct modifiers (ctrl, alt, shift, win)");
        }

        /// <summary>
        /// Text to type: at most <see cref="KeyTable.MaxTextUnits"/> UTF-16 units, well-formed (lone surrogates
        /// fail when read), with no control characters except line feed and tab (<see cref="KeyTable.IsTypeable"/>).
        /// </summary>
        public string TypedText(string name)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var value)
                && value.Length <= KeyTable.MaxTextUnits
                && KeyTable.IsTypeable(value))
            {
                return value;
            }

            return Fail<string>($"'{name}' must be at most {KeyTable.MaxTextUnits.ToString(CultureInfo.InvariantCulture)} UTF-16 units of text without control characters other than line feed and tab");
        }

        /// <summary>
        /// A typed action from the closed set of kinds. Only <c>keys</c> exists: 1-4 chords, each up to four
        /// distinct modifiers followed by at most one key from the key table.
        /// </summary>
        public ActionDefinition Action(string name)
        {
            if (!root.TryGetProperty(name, out var action) || action.ValueKind != JsonValueKind.Object)
            {
                return Fail<ActionDefinition>($"'{name}' must be an action object");
            }

            if (!action.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String || !TryGetString(kind, out var kindName))
            {
                return Fail<ActionDefinition>("the action's 'kind' must be a string");
            }

            return kindName switch
            {
                "keys" => Keys(action),
                _ => Fail<ActionDefinition>("unsupported action kind"),
            };
        }

        private ActionDefinition Keys(JsonElement action)
        {
            const string Rule = "'chords' must hold 1-4 chords of distinct modifiers followed by at most one key";
            if (!action.TryGetProperty("chords", out var chords)
                || chords.ValueKind != JsonValueKind.Array
                || chords.GetArrayLength() is < 1 or > KeysAction.MaxChords)
            {
                return Fail<ActionDefinition>(Rule);
            }

            var list = new List<KeyChord>(chords.GetArrayLength());
            foreach (var chord in chords.EnumerateArray())
            {
                if (chord.ValueKind != JsonValueKind.Array || chord.GetArrayLength() is < 1 or > 5)
                {
                    return Fail<ActionDefinition>(Rule);
                }

                var modifiers = Modifiers.None;
                Key? key = null;
                foreach (var item in chord.EnumerateArray())
                {
                    if (key is not null)
                    {
                        return Fail<ActionDefinition>(Rule); // The key comes last.
                    }

                    if (TryModifier(item, out var modifier))
                    {
                        if ((modifiers & modifier) != 0)
                        {
                            return Fail<ActionDefinition>(Rule);
                        }

                        modifiers |= modifier;
                    }
                    else if (item.ValueKind == JsonValueKind.String && TryGetString(item, out var text) && KeyTable.Keys.TryGetValue(text, out var named))
                    {
                        key = named;
                    }
                    else
                    {
                        return Fail<ActionDefinition>(Rule);
                    }
                }

                list.Add(new KeyChord(modifiers, key));
            }

            return new KeysAction(list);
        }

        private static bool TryModifier(JsonElement item, out Modifiers modifier)
        {
            modifier = Modifiers.None;
            return item.ValueKind == JsonValueKind.String
                && TryGetString(item, out var text)
                && KeyTable.ModifierNames.TryGetValue(text, out modifier);
        }

        /// <summary>Records a cross-field validation failure.</summary>
        public void Reject(string error) => Fail<object>(error);

        /// <summary>
        /// Human-readable text that will be shown in the host console. Control, formatting (bidi
        /// overrides, zero-width) and separator characters are rejected so a client cannot
        /// inject terminal escape sequences or visually spoof the approval prompt.
        /// </summary>
        public string DisplayName(string name, int maxLength)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && TryGetString(element, out var raw))
            {
                var value = raw.Trim();
                if (value.Length >= 1 && value.Length <= maxLength && value.EnumerateRunes().All(DisplayText.IsDisplayable))
                {
                    return value;
                }
            }

            return Fail<string>($"'{name}' must be 1-{maxLength.ToString(CultureInfo.InvariantCulture)} printable characters");
        }

        private T Fail<T>(string error)
        {
            Error ??= error;
            return default!;
        }

        private static bool IsBase64UrlChar(char c) =>
            c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
    }
}
