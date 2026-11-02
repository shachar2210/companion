using System.Globalization;
using System.Text;
using System.Text.Json;
using Companion.Core.Input;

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

            if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                return ParseResult.Failure(ProtocolError.InvalidField, "'type' must be a string");
            }

            var fields = new FieldReader(root);
            ClientMessage? message = typeElement.GetString() switch
            {
                "pair.request" => new PairRequestMessage(fields.Token("token", 16, 64), fields.DisplayName("deviceName", 64)),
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

        public T Choice<T>(string name, Dictionary<string, T> allowed)
        {
            if (root.TryGetProperty(name, out var element)
                && element.ValueKind == JsonValueKind.String
                && allowed.TryGetValue(element.GetString()!, out var value))
            {
                return value;
            }

            return Fail<T>($"'{name}' has an unsupported value");
        }

        /// <summary>Opaque base64url credential (pairing token, device id or secret).</summary>
        public string Token(string name, int minLength, int maxLength)
        {
            if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
            {
                var value = element.GetString()!;
                if (value.Length >= minLength && value.Length <= maxLength && value.All(IsBase64UrlChar))
                {
                    return value;
                }
            }

            return Fail<string>($"'{name}' must be a base64url string of the expected length");
        }

        /// <summary>
        /// Human-readable text that will be shown in the host console. Control, formatting (bidi
        /// overrides, zero-width) and separator characters are rejected so a client cannot
        /// inject terminal escape sequences or visually spoof the approval prompt.
        /// </summary>
        public string DisplayName(string name, int maxLength)
        {
            if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
            {
                var value = element.GetString()!.Trim();
                if (value.Length >= 1 && value.Length <= maxLength && value.EnumerateRunes().All(IsDisplayable))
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

        private static bool IsDisplayable(Rune rune) =>
            rune != Rune.ReplacementChar
            && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned);
    }
}
