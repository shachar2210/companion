using System.Globalization;
using System.Text;

namespace Companion.Core;

/// <summary>
/// Text from outside the host (device names from phones, network names from Windows, which come from
/// whoever runs the Wi-Fi network) that the console displays. Control, formatting (bidi overrides,
/// zero-width) and separator characters could inject terminal escape sequences or visually spoof a
/// prompt, so they are rejected or replaced.
/// </summary>
public static class DisplayText
{
    public static bool IsDisplayable(Rune rune) =>
        rune != Rune.ReplacementChar
        && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned);

    /// <summary>True for 1 to <paramref name="maxLength"/> UTF-16 units, all displayable, without surrounding spaces.</summary>
    public static bool IsValid(string? text, int maxLength) =>
        text is not null && text.Length >= 1 && text.Length <= maxLength && text.Trim().Length == text.Length
        && text.EnumerateRunes().All(IsDisplayable);

    /// <summary>Replaces every character that is not displayable with '?' and shortens to <paramref name="maxLength"/>.</summary>
    public static string Sanitize(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "?";
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var rune in text.Trim().EnumerateRunes())
        {
            var shown = IsDisplayable(rune) ? rune : new Rune('?');
            if (builder.Length + shown.Utf16SequenceLength > maxLength)
            {
                builder.Append('…');
                break;
            }

            builder.Append(shown.ToString());
        }

        return builder.ToString();
    }
}
