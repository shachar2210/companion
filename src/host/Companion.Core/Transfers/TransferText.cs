using System.Buffers;
using System.Text;
using System.Text.Json;
using Companion.Core.Protocol;

namespace Companion.Core.Transfers;

/// <summary>
/// Error and warning codes in <c>transfer.result</c>. Codes, never free text: nothing the host reports
/// about a transfer can echo the transferred content.
/// </summary>
public static class TransferErrors
{
    /// <summary>Another transfer in the same direction is still running.</summary>
    public const string Busy = "busy";

    /// <summary>The id was already used in this session.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>A part arrived out of sequence, for an unknown transfer, or with different <c>parts</c>/<c>deliver</c>.</summary>
    public const string OutOfOrder = "out_of_order";

    /// <summary>More than 256 KiB of UTF-8 (or, for Type it, more than 2,000 characters).</summary>
    public const string TooLarge = "too_large";

    /// <summary>No part or acknowledgement for 30 seconds.</summary>
    public const string Timeout = "timeout";

    public const string Cancelled = "cancelled";

    /// <summary>The text (or the PC clipboard) is empty.</summary>
    public const string Empty = "empty";

    /// <summary>The PC clipboard holds something other than text.</summary>
    public const string NotText = "not_text";

    /// <summary>The app that copied it marked the PC clipboard content as private.</summary>
    public const string Private = "private";

    /// <summary>Another app kept the PC clipboard open.</summary>
    public const string ClipboardBusy = "clipboard_busy";

    public const string ClipboardFailed = "clipboard_failed";

    /// <summary>Ctrl, Alt or Windows is held down on the PC, so typing could trigger shortcuts.</summary>
    public const string ModifierHeld = "modifier_held";

    /// <summary>The focused PC app runs as administrator; Windows blocks input into it.</summary>
    public const string ElevatedTarget = "elevated_target";

    /// <summary>No app has the keyboard focus on the PC (for example, it is locked).</summary>
    public const string NoTarget = "no_target";

    /// <summary>Windows refused the synthesized input.</summary>
    public const string InputFailed = "input_failed";

    /// <summary>This host doesn't offer what was asked (e.g. a lab recording without <c>--keyboard-lab</c>).</summary>
    public const string NotAvailable = "not_available";

    /// <summary>The content is not what the delivery expects (e.g. a lab recording that isn't one).</summary>
    public const string Invalid = "invalid";

    /// <summary>The PC could not write the file.</summary>
    public const string WriteFailed = "write_failed";

    public static IReadOnlyList<string> All { get; } =
    [
        Busy, Duplicate, OutOfOrder, TooLarge, Timeout, Cancelled, Empty, NotText, Private, ClipboardBusy,
        ClipboardFailed, ModifierHeld, ElevatedTarget, NoTarget, InputFailed, NotAvailable, Invalid, WriteFailed,
    ];

    /// <summary>Warnings on a successful Paste in PC app: the text is on the PC clipboard, but Ctrl+V was not pressed.</summary>
    public static IReadOnlyList<string> Warnings { get; } = [ElevatedTarget, NoTarget, ModifierHeld, InputFailed];
}

/// <summary>
/// Text handling shared by both directions: JSON escaping and splitting into parts (mirroring the
/// phone's <c>JSON.stringify</c>, so both sides agree on part sizes), line-break conversion and repair.
/// </summary>
public static class TransferText
{
    private static readonly byte[] Hex = "0123456789abcdef"u8.ToArray();

    /// <summary>UTF-8 size of well-formed text.</summary>
    public static int Utf8Length(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>Bytes a scalar takes inside a JSON string, escaped exactly as <c>JSON.stringify</c> does.</summary>
    public static int EscapedLength(Rune rune) => rune.Value switch
    {
        '"' or '\\' or '\b' or '\f' or '\n' or '\r' or '\t' => 2,
        < 0x20 => 6,
        _ => rune.Utf8SequenceLength,
    };

    /// <summary>Bytes the whole text takes inside a JSON string (without the quotes).</summary>
    public static int EscapedLength(string text)
    {
        var total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            total += EscapedLength(rune);
        }

        return total;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as a quoted JSON string in UTF-8, escaping only what JSON
    /// requires (quotes, backslashes and C0 controls); everything else, including Hebrew and emoji, is
    /// written as raw UTF-8. Lone surrogates become U+FFFD.
    /// </summary>
    public static void WriteQuoted(IBufferWriter<byte> output, string text)
    {
        output.Write("\""u8);
        Span<byte> scratch = stackalloc byte[6];
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.Value switch
            {
                '"' => ShortEscape(scratch, (byte)'"'),
                '\\' => ShortEscape(scratch, (byte)'\\'),
                '\b' => ShortEscape(scratch, (byte)'b'),
                '\f' => ShortEscape(scratch, (byte)'f'),
                '\n' => ShortEscape(scratch, (byte)'n'),
                '\r' => ShortEscape(scratch, (byte)'r'),
                '\t' => ShortEscape(scratch, (byte)'t'),
                < 0x20 => ControlEscape(scratch, rune.Value),
                _ => rune.EncodeToUtf8(scratch),
            };
            output.Write(scratch[..length]);
        }

        output.Write("\""u8);
    }

    private static int ShortEscape(Span<byte> target, byte escaped)
    {
        target[0] = (byte)'\\';
        target[1] = escaped;
        return 2;
    }

    private static int ControlEscape(Span<byte> target, int value)
    {
        "\\u00"u8.CopyTo(target);
        target[4] = Hex[value >> 4];
        target[5] = Hex[value & 0xF];
        return 6;
    }

    /// <summary>
    /// Splits text into parts whose escaped size is at most <paramref name="maxEscapedBytes"/>, at
    /// scalar boundaries (a surrogate pair is never split). Empty text is one empty part.
    /// </summary>
    public static IReadOnlyList<string> Split(string text, int maxEscapedBytes = ProtocolConstants.PartTextBytes)
    {
        var parts = new List<string>();
        var start = 0;
        var size = 0;
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var cost = EscapedLength(rune);
            if (size + cost > maxEscapedBytes && index > start)
            {
                parts.Add(text[start..index]);
                start = index;
                size = 0;
            }

            size += cost;
            index += rune.Utf16SequenceLength;
        }

        parts.Add(text[start..]);
        return parts;
    }

    /// <summary>Line breaks as Windows expects them on the clipboard: every CR LF, lone CR or lone LF becomes CR LF.</summary>
    public static string ToCrLf(string text) => NormalizeBreaks(text, "\r\n");

    /// <summary>Line breaks as the phone uses them: every CR LF, lone CR or lone LF becomes LF.</summary>
    public static string ToLf(string text) => NormalizeBreaks(text, "\n");

    /// <summary>Replaces lone surrogates (malformed UTF-16, which some apps put on the clipboard) with U+FFFD.</summary>
    public static string Repair(string text)
    {
        if (IsWellFormed(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            builder.Append(rune.ToString()); // EnumerateRunes yields U+FFFD for lone surrogates.
        }

        return builder.ToString();
    }

    public static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>One host-to-phone <c>transfer.text</c> frame (UTF-8 JSON), with the text escaped by <see cref="WriteQuoted"/>.</summary>
    public static byte[] PartMessage(string id, int part, int parts, string text)
    {
        var quoted = new ArrayBufferWriter<byte>(EscapedLength(text) + 2);
        WriteQuoted(quoted, text);

        var buffer = new ArrayBufferWriter<byte>(quoted.WrittenCount + 128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", ProtocolConstants.Version);
            writer.WriteString("type", "transfer.text");
            writer.WriteString("id", id);
            writer.WriteString("source", "clipboard");
            writer.WriteNumber("part", part);
            writer.WriteNumber("parts", parts);
            writer.WritePropertyName("text");
            writer.WriteRawValue(quoted.WrittenSpan, skipInputValidation: false);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string NormalizeBreaks(string text, string lineBreak)
    {
        if (!text.Contains('\r') && (lineBreak == "\n" || !text.Contains('\n')))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\r':
                    builder.Append(lineBreak);
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    break;
                case '\n':
                    builder.Append(lineBreak);
                    break;
                default:
                    builder.Append(text[i]);
                    break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>How "Type it" feeds text to the input layer: short chunks, so no single input call runs long.</summary>
public static class TypingPlan
{
    /// <summary>Most UTF-16 units per chunk (one atomic input batch).</summary>
    public const int MaxChunk = 64;

    /// <summary>
    /// Splits text (line breaks already LF) into chunks of at most <see cref="MaxChunk"/> UTF-16 units,
    /// never splitting a surrogate pair.
    /// </summary>
    public static IReadOnlyList<string> Chunks(string text)
    {
        var chunks = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + MaxChunk, text.Length);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
            {
                end--;
            }

            chunks.Add(text[start..end]);
            start = end;
        }

        return chunks;
    }
}
