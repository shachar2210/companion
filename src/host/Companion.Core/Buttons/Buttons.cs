using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;

using System.Text.Json;
using System.Text.Json.Serialization;
using Companion.Core.Actions;
using Companion.Core.Keyboard;
using Companion.Core.Transfers;

namespace Companion.Core.Buttons;

/// <summary>
/// The owner's own buttons (M2.5): the wire limits and codes. Keep in sync with the fixtures' <c>buttons</c> section (the
/// contract tests check it). Buttons are made and kept only on the PC; the phone presses one by its id.
/// </summary>
public static class ButtonsProtocol
{
    /// <summary>The most buttons the owner keeps (a phone's grid of three columns, eight rows).</summary>
    public const int MaxButtons = 24;

    /// <summary>The longest label, in UTF-16 units: two lines under a tile.</summary>
    public const int MaxLabelLength = 32;

    /// <summary>The longest emoji (or short badge text), in UTF-16 units: family and flag sequences fit.</summary>
    public const int MaxEmojiLength = 16;

    /// <summary>The longest shortcut hint for a keys button ("Ctrl+Shift+Esc, Win+D").</summary>
    public const int MaxHintLength = 40;

    /// <summary>A button's id: this many base64url characters, made by the PC (6 random bytes).</summary>
    public const int IdChars = 8;

    /// <summary>An app's, file's or folder's own icon is sent as a PNG this many pixels square.</summary>
    public const int ImagePixels = 96;

    /// <summary>The longest icon in <c>buttons.state</c>, in base64 characters (12 KB of PNG).</summary>
    public const int MaxImageChars = 16384;

    /// <summary>Text a button types: at most this many UTF-16 units (the same as Type it).</summary>
    public const int MaxTextLength = Protocol.ProtocolConstants.MaxTypeChars;

    /// <summary>The longest path or web address a button keeps.</summary>
    public const int MaxTargetLength = 2048;

    public static class Kinds
    {
        public const string App = "app";

        public const string Folder = "folder";

        public const string Website = "website";

        public const string Text = "text";

        public const string Keys = "keys";

        public static IReadOnlyList<string> All { get; } = [App, Folder, Website, Text, Keys];
    }

    public static class Colors
    {
        public const string Blue = "blue";

        public const string Purple = "purple";

        public const string Pink = "pink";

        public const string Red = "red";

        public const string Orange = "orange";

        public const string Yellow = "yellow";

        public const string Green = "green";

        public const string Teal = "teal";

        public const string Gray = "gray";

        public static IReadOnlyList<string> All { get; } = [Blue, Purple, Pink, Red, Orange, Yellow, Green, Teal, Gray];
    }

    /// <summary>Why a press didn't happen (<c>buttons.result</c> <c>error</c>).</summary>
    public static class Errors
    {
        /// <summary>No button with that id (the phone's list was older than the PC's).</summary>
        public const string Unknown = "unknown";

        /// <summary>The app, file or folder is no longer where the button points.</summary>
        public const string Missing = "missing";

        /// <summary>Windows couldn't open it.</summary>
        public const string Failed = "failed";

        /// <summary>A text button is still typing; one at a time.</summary>
        public const string Busy = "busy";

        public static IReadOnlyList<string> All { get; } =
            [Unknown, Missing, Failed, Busy, TransferErrors.ModifierHeld, TransferErrors.ElevatedTarget, TransferErrors.NoTarget, TransferErrors.InputFailed];
    }
}

/// <summary>What a button does.</summary>
public enum ButtonKind
{
    /// <summary>Opens an app or a file with its own program (<see cref="ButtonDefinition.Path"/>).</summary>
    App,

    /// <summary>Opens a folder in File Explorer (<see cref="ButtonDefinition.Path"/>).</summary>
    Folder,

    /// <summary>Opens a web address in the default browser (<see cref="ButtonDefinition.Url"/>, http or https only).</summary>
    Website,

    /// <summary>Types <see cref="ButtonDefinition.Text"/> into the app in front, like Type it.</summary>
    Text,

    /// <summary>Presses <see cref="ButtonDefinition.Chords"/> in the app in front, like an action.</summary>
    Keys,
}

/// <summary>
/// One of the owner's buttons, as the PC keeps it. Only the label, kind, color, emoji, icon and (for keys) the shortcut ever
/// reach a phone; the path, address and text never do, and none of them reach a log (<see cref="ToString"/>).
/// </summary>
public sealed record ButtonDefinition(
    string Id,
    string Label,
    ButtonKind Kind,
    string Color,
    string? Path = null,
    string? Url = null,
    string? Text = null,
    IReadOnlyList<KeyChord>? Chords = null,
    string? Emoji = null)
{
    public bool Equals(ButtonDefinition? other) =>
        other is not null && Id == other.Id && Label == other.Label && Kind == other.Kind && Color == other.Color && Path == other.Path
        && Url == other.Url && Text == other.Text && Emoji == other.Emoji
        && (Chords ?? []).SequenceEqual(other.Chords ?? []);

    public override int GetHashCode() => HashCode.Combine(Id, Label, Kind, Color, Path, Url, Text, Emoji);

    public override string ToString() => $"Button {{ Id = {Id}, Kind = {Kind} }}"; // The owner's words and targets stay out of logs.
}

/// <summary>
/// The rules a button must meet before the PC keeps it: checked when the owner saves one and again when the PC reads its
/// store, so nothing the phone could reach depends on a file being well formed.
/// </summary>
public static class ButtonRules
{
    /// <summary>A new random id (6 bytes, 8 base64url characters).</summary>
    public static string NewId() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(6));

    public static bool IsId(string? id) =>
        id is { Length: ButtonsProtocol.IdChars } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// 1 to <paramref name="maxLength"/> UTF-16 units without surrounding spaces, of displayable characters; joiners and
    /// tags are allowed so emoji sequences (a family, a flag) stay whole.
    /// </summary>
    public static bool IsText(string? text, int maxLength) =>
        text is { Length: >= 1 } && text.Length <= maxLength && text.Trim().Length == text.Length
        && text.EnumerateRunes().All(r => DisplayText.IsDisplayable(r) || r.Value == 0x200D || r.Value is >= 0xE0020 and <= 0xE007F);

    /// <summary>An emoji or a short badge (at most three characters as people see them, e.g. "PS" or "👩‍💻").</summary>
    public static bool IsEmoji(string? emoji) =>
        IsText(emoji, ButtonsProtocol.MaxEmojiLength) && !emoji!.Any(char.IsWhiteSpace) && new StringInfo(emoji!).LengthInTextElements <= 3;

    /// <summary>A full path on this PC (or a network share), without control characters.</summary>
    public static bool IsPath(string? path) =>
        path is { Length: >= 3 } && path.Length <= ButtonsProtocol.MaxTargetLength && !path.Any(char.IsControl)
        && System.IO.Path.IsPathFullyQualified(path) && path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) < 0;

    /// <summary>An absolute http or https address with a host, without spaces or control characters.</summary>
    public static bool IsWebAddress(string? url) =>
        url is { Length: > 0 } && url.Length <= ButtonsProtocol.MaxTargetLength && url.All(c => c > ' ' && c != (char)0x7F)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && uri.Host.Length > 0 && string.IsNullOrEmpty(uri.UserInfo);

    /// <summary>Text to type: 1 to <see cref="ButtonsProtocol.MaxTextLength"/> units, with line breaks and tabs but no other controls.</summary>
    public static bool IsTypedText(string? text) =>
        text is { Length: >= 1 } && text.Length <= ButtonsProtocol.MaxTextLength
        && text.All(c => !char.IsControl(c) || c is '\n' or '\r' or '\t') && text.Trim().Length > 0;

    /// <summary>1 to <see cref="KeysAction.MaxChords"/> chords, each with a key or at least one modifier.</summary>
    public static bool IsChords(IReadOnlyList<KeyChord>? chords) =>
        chords is { Count: >= 1 and <= KeysAction.MaxChords }
        && chords.All(c => (c.Key is not null || c.Modifiers != Modifiers.None) && c.Repeat == 1);

    /// <summary>Why <paramref name="button"/> can't be kept, in the owner's words; null when it can.</summary>
    public static string? Problem(ButtonDefinition button)
    {
        if (!IsId(button.Id))
        {
            return "The button has no valid id.";
        }

        // What it does first: a wrong address or a missing app is what the owner needs to hear about.
        var target = button.Kind switch
        {
            ButtonKind.App when !IsPath(button.Path) => "Choose the app or file to open.",
            ButtonKind.Folder when !IsPath(button.Path) => "Choose the folder to open.",
            ButtonKind.Website when !IsWebAddress(button.Url) => "Enter a web address that starts with https:// (or http://).",
            ButtonKind.Text when !IsTypedText(button.Text) => $"Enter the text to type, up to {ButtonsProtocol.MaxTextLength.ToString(CultureInfo.InvariantCulture)} characters.",
            ButtonKind.Keys when !IsChords(button.Chords) => $"Record the keys to press: up to {KeysAction.MaxChords.ToString(CultureInfo.InvariantCulture)} shortcuts, one after another.",
            _ => null,
        };
        if (target is not null)
        {
            return target;
        }

        if (!IsText(button.Label, ButtonsProtocol.MaxLabelLength))
        {
            return $"Give the button a name of up to {ButtonsProtocol.MaxLabelLength.ToString(CultureInfo.InvariantCulture)} characters.";
        }

        if (!ButtonsProtocol.Colors.All.Contains(button.Color, StringComparer.Ordinal))
        {
            return "Choose a color for the button.";
        }

        return button.Emoji is not null && !IsEmoji(button.Emoji) ? "The icon can be one emoji or up to three letters." : null;
    }

    /// <summary>The kind's wire name.</summary>
    public static string WireKind(ButtonKind kind) => kind switch
    {
        ButtonKind.App => ButtonsProtocol.Kinds.App,
        ButtonKind.Folder => ButtonsProtocol.Kinds.Folder,
        ButtonKind.Website => ButtonsProtocol.Kinds.Website,
        ButtonKind.Text => ButtonsProtocol.Kinds.Text,
        ButtonKind.Keys => ButtonsProtocol.Kinds.Keys,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static ButtonKind? KindOf(string? wire) => wire switch
    {
        ButtonsProtocol.Kinds.App => ButtonKind.App,
        ButtonsProtocol.Kinds.Folder => ButtonKind.Folder,
        ButtonsProtocol.Kinds.Website => ButtonKind.Website,
        ButtonsProtocol.Kinds.Text => ButtonKind.Text,
        ButtonsProtocol.Kinds.Keys => ButtonKind.Keys,
        _ => null,
    };

    /// <summary>The color a new button of <paramref name="kind"/> starts with.</summary>
    public static string DefaultColor(ButtonKind kind) => kind switch
    {
        ButtonKind.App => ButtonsProtocol.Colors.Blue,
        ButtonKind.Folder => ButtonsProtocol.Colors.Yellow,
        ButtonKind.Website => ButtonsProtocol.Colors.Teal,
        ButtonKind.Text => ButtonsProtocol.Colors.Green,
        _ => ButtonsProtocol.Colors.Purple,
    };

    /// <summary>The emoji a button of <paramref name="kind"/> shows when the owner chose none and it has no icon of its own.</summary>
    public static string DefaultEmoji(ButtonKind kind) => kind switch
    {
        ButtonKind.App => "🚀",
        ButtonKind.Folder => "📁",
        ButtonKind.Website => "🌐",
        ButtonKind.Text => "💬",
        _ => "⌨️",
    };
}

/// <summary>How Windows writes keys and shortcuts ("Ctrl+Shift+Esc"), for a keys button's hint on the PC and the phone.</summary>
public static class KeyNames
{
    private static readonly Dictionary<Key, string> Names = new()
    {
        [Key.Enter] = "Enter", [Key.Tab] = "Tab", [Key.Space] = "Space", [Key.Backspace] = "Backspace", [Key.Delete] = "Delete",
        [Key.Escape] = "Esc", [Key.Insert] = "Insert", [Key.ArrowLeft] = "Left", [Key.ArrowRight] = "Right", [Key.ArrowUp] = "Up",
        [Key.ArrowDown] = "Down", [Key.Home] = "Home", [Key.End] = "End", [Key.PageUp] = "Page Up", [Key.PageDown] = "Page Down",
        [Key.PrintScreen] = "Print Screen", [Key.ContextMenu] = "Menu", [Key.Minus] = "-", [Key.Equal] = "=", [Key.BracketLeft] = "[",
        [Key.BracketRight] = "]", [Key.Backslash] = "\\", [Key.Semicolon] = ";", [Key.Quote] = "'", [Key.Backquote] = "`",
        [Key.Comma] = ",", [Key.Period] = ".", [Key.Slash] = "/", [Key.MediaPlayPause] = "Play/Pause", [Key.MediaTrackNext] = "Next track",
        [Key.MediaTrackPrevious] = "Previous track", [Key.MediaStop] = "Stop", [Key.AudioVolumeUp] = "Volume up",
        [Key.AudioVolumeDown] = "Volume down", [Key.AudioVolumeMute] = "Mute",
    };

    public static string Of(Key key)
    {
        var name = KeyTable.NameOf(key);
        return Names.TryGetValue(key, out var written) ? written
            : name.StartsWith("Key", StringComparison.Ordinal) ? name[3..]
            : name.StartsWith("Digit", StringComparison.Ordinal) ? name[5..]
            : name;
    }

    public static string Of(KeyChord chord)
    {
        // As Microsoft writes them: Win first, then Ctrl, Alt, Shift (Win+Shift+S, Ctrl+Shift+Esc).
        var parts = new List<string>(5);
        foreach (var modifier in (Modifiers[])[Modifiers.Win, Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift])
        {
            if ((chord.Modifiers & modifier) != 0)
            {
                parts.Add(modifier.ToString());
            }
        }

        if (chord.Key is { } key)
        {
            parts.Add(Of(key));
        }

        return string.Join('+', parts);
    }

    /// <summary>The chords in order, separated by commas, shortened to <see cref="ButtonsProtocol.MaxHintLength"/>.</summary>
    public static string Of(IReadOnlyList<KeyChord> chords)
    {
        var text = string.Join(", ", chords.Select(Of));
        return text.Length <= ButtonsProtocol.MaxHintLength ? text : text[..(ButtonsProtocol.MaxHintLength - 1)] + "…";
    }
}

/// <summary>Where the PC keeps the owner's buttons (DPAPI on Windows: a text button may hold something personal).</summary>
public interface IButtonStore
{
    /// <summary>The buttons in the owner's order; the ones that break a rule are left out, and <see cref="ButtonStoreRead.Problem"/> says so.</summary>
    ButtonStoreRead Load();

    void Save(IReadOnlyList<ButtonDefinition> buttons);
}

public sealed record ButtonStoreRead(IReadOnlyList<ButtonDefinition> Buttons, string? Problem = null)
{
    public static ButtonStoreRead Empty { get; } = new([]);
}

/// <summary>Buttons kept in memory only: tests, the console host's <c>--buttons</c> file and a PC without a store.</summary>
public sealed class MemoryButtonStore(IReadOnlyList<ButtonDefinition>? buttons = null) : IButtonStore
{
    private IReadOnlyList<ButtonDefinition> _buttons = buttons ?? [];

    public int Saves { get; private set; }

    public ButtonStoreRead Load() => new(_buttons);

    public void Save(IReadOnlyList<ButtonDefinition> buttons)
    {
        _buttons = [.. buttons];
        Saves++;
    }
}

/// <summary>
/// The buttons' file format (version 1): a list in the owner's order. Reading checks every button against
/// <see cref="ButtonRules"/> and drops duplicates, so a damaged or edited file can't produce a button the phone reaches.
/// </summary>
public static class ButtonSetFormat
{
    public const int Version = 1;

    public static byte[] Serialize(IReadOnlyList<ButtonDefinition> buttons) =>
        JsonSerializer.SerializeToUtf8Bytes(new StoredButtons(Version, [.. buttons.Select(Store)]), ButtonsJson.Default.StoredButtons);

    public static ButtonStoreRead Deserialize(ReadOnlySpan<byte> data)
    {
        StoredButtons? stored;
        try
        {
            stored = JsonSerializer.Deserialize(data, ButtonsJson.Default.StoredButtons);
        }
        catch (JsonException)
        {
            return ButtonStoreRead.Empty with { Problem = "it couldn't be read" };
        }

        if (stored is null || stored.Version != Version)
        {
            return ButtonStoreRead.Empty with { Problem = "it has an unknown format" };
        }

        var buttons = new List<ButtonDefinition>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var item in stored.Buttons ?? [])
        {
            if (Read(item) is { } button && ButtonRules.Problem(button) is null && ids.Add(button.Id) && buttons.Count < ButtonsProtocol.MaxButtons)
            {
                buttons.Add(button);
            }
            else
            {
                dropped++;
            }
        }

        return new ButtonStoreRead(buttons, dropped > 0 ? $"{dropped.ToString(CultureInfo.InvariantCulture)} button(s) in it couldn't be used" : null);
    }

    private static StoredButton Store(ButtonDefinition button) => new(
        button.Id, button.Label, ButtonRules.WireKind(button.Kind), button.Color, button.Path, button.Url, button.Text,
        button.Chords?.Select(ChordWords).ToList(), button.Emoji);

    private static List<string> ChordWords(KeyChord chord)
    {
        var words = new List<string>(5);
        foreach (var (name, modifier) in KeyTable.ModifierNames)
        {
            if ((chord.Modifiers & modifier) != 0)
            {
                words.Add(name);
            }
        }

        words.Sort((a, b) => Order(a).CompareTo(Order(b)));
        if (chord.Key is { } key)
        {
            words.Add(KeyTable.NameOf(key));
        }

        return words;

        static int Order(string modifier) => KeyTable.ModifierOrder.ToList().IndexOf(KeyTable.ModifierNames[modifier]);
    }

    private static ButtonDefinition? Read(StoredButton? item)
    {
        if (item is null || ButtonRules.KindOf(item.Kind) is not { } kind || item.Id is null || item.Label is null || item.Color is null)
        {
            return null;
        }

        IReadOnlyList<KeyChord>? chords = null;
        if (item.Chords is { } stored)
        {
            var list = new List<KeyChord>(stored.Count);
            foreach (var words in stored)
            {
                if (ReadChord(words) is not { } chord)
                {
                    return null;
                }

                list.Add(chord);
            }

            chords = list;
        }

        return new ButtonDefinition(item.Id, item.Label, kind, item.Color, item.Path, item.Url, item.Text, chords, item.Emoji);
    }

    /// <summary>Distinct modifiers followed by at most one key, as in <c>action.run</c>.</summary>
    public static KeyChord? ReadChord(IReadOnlyList<string>? words)
    {
        if (words is not { Count: >= 1 and <= 5 })
        {
            return null;
        }

        var modifiers = Modifiers.None;
        Key? key = null;
        foreach (var word in words)
        {
            if (key is not null)
            {
                return null; // The key comes last.
            }

            if (KeyTable.ModifierNames.TryGetValue(word, out var modifier))
            {
                if ((modifiers & modifier) != 0)
                {
                    return null;
                }

                modifiers |= modifier;
            }
            else if (KeyTable.Keys.TryGetValue(word, out var named))
            {
                key = named;
            }
            else
            {
                return null;
            }
        }

        return new KeyChord(modifiers, key);
    }

    internal sealed record StoredButtons(int Version, List<StoredButton?>? Buttons);

    internal sealed record StoredButton(
        string? Id,
        string? Label,
        string? Kind,
        string? Color,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<List<string>>? Chords,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Emoji);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ButtonSetFormat.StoredButtons))]
internal sealed partial class ButtonsJson : JsonSerializerContext;

public enum LaunchOutcome
{
    Opened,

    /// <summary>The file, app or folder isn't where the button points any more.</summary>
    Missing,

    Failed,
}

/// <summary>
/// Opens what a button points to: a file or an app with its own program, a folder in File Explorer, a web address in the
/// default browser. Windows' shell on Windows; the dry run and tests use stand-ins that open nothing.
/// </summary>
public interface IShellLauncher
{
    Task<LaunchOutcome> OpenAsync(ButtonKind kind, string target, CancellationToken token);
}

/// <summary>The shell's own icon for a file, an app or a folder, as a PNG in base64 for the phone; null when there is none.</summary>
public interface IButtonIcons
{
    string? PngBase64(ButtonKind kind, string path);
}

/// <summary>No icons: the phone shows each button's emoji.</summary>
public sealed class NoButtonIcons : IButtonIcons
{
    public static NoButtonIcons Instance { get; } = new();

    public string? PngBase64(ButtonKind kind, string path) => null;
}
