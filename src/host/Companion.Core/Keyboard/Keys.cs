using System.Collections.Frozen;

namespace Companion.Core.Keyboard;

/// <summary>
/// The modifier keys, as flags. Wire names: <c>ctrl</c>, <c>alt</c>, <c>shift</c>, <c>win</c>. They are
/// always pressed in this order (Ctrl, Alt, Shift, Win) and released in reverse.
/// </summary>
[Flags]
public enum Modifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// A key the phone may press (never a modifier: those are <see cref="Modifiers"/>). The member names
/// are the W3C UI Events <c>code</c> names used on the wire. On Windows each one is sent as the
/// virtual key printed on it, because shortcuts are defined on virtual keys: <c>KeyC</c> with Ctrl is
/// Copy whatever the PC's layout. Text is never sent as keys (see <c>input.text</c>).
/// </summary>
public enum Key
{
    KeyA, KeyB, KeyC, KeyD, KeyE, KeyF, KeyG, KeyH, KeyI, KeyJ, KeyK, KeyL, KeyM,
    KeyN, KeyO, KeyP, KeyQ, KeyR, KeyS, KeyT, KeyU, KeyV, KeyW, KeyX, KeyY, KeyZ,
    Digit0, Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
    Enter, Tab, Space, Backspace, Delete, Escape, Insert,
    ArrowLeft, ArrowRight, ArrowUp, ArrowDown, Home, End, PageUp, PageDown,
    PrintScreen, ContextMenu,
    Minus, Equal, BracketLeft, BracketRight, Backslash, Semicolon, Quote, Backquote, Comma, Period, Slash,
    MediaPlayPause, MediaTrackNext, MediaTrackPrevious, MediaStop,
    AudioVolumeUp, AudioVolumeDown, AudioVolumeMute,
}

/// <summary>
/// One shortcut: <paramref name="Modifiers"/> held around <paramref name="Key"/>, which is pressed
/// <paramref name="Repeat"/> times. Without a key it is a tap of the modifiers alone (Win opens Start).
/// </summary>
public readonly record struct KeyChord(Modifiers Modifiers, Key? Key, int Repeat = 1)
{
    public override string ToString() => "KeyChord { *** }"; // Key names stay out of logs.
}

/// <summary>Wire names of keys and modifiers, and the limits of keyboard messages. Matches the protocol fixtures.</summary>
public static class KeyTable
{
    /// <summary>Most UTF-16 units of text in one <c>input.text</c>.</summary>
    public const int MaxTextUnits = 256;

    /// <summary>Most Backspace presses in one <c>input.text</c>.</summary>
    public const int MaxBack = 64;

    /// <summary>Most presses of the key in one <c>input.key</c>.</summary>
    public const int MaxRepeat = 32;

    /// <summary>The largest edit context (<c>ctx</c> of <c>input.text</c>); contexts start at 1.</summary>
    public const int MaxContext = int.MaxValue;

    /// <summary>Modifiers in the order they are pressed.</summary>
    public static IReadOnlyList<Modifiers> ModifierOrder { get; } = [Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift, Modifiers.Win];

    /// <summary>Keys by wire name (exact, case-sensitive: <c>keya</c> or <c>5</c> are not keys).</summary>
    public static FrozenDictionary<string, Key> Keys { get; } =
        Enum.GetValues<Key>().ToFrozenDictionary(k => k.ToString(), StringComparer.Ordinal);

    public static FrozenDictionary<string, Modifiers> ModifierNames { get; } = new Dictionary<string, Modifiers>(StringComparer.Ordinal)
    {
        ["ctrl"] = Modifiers.Ctrl,
        ["alt"] = Modifiers.Alt,
        ["shift"] = Modifiers.Shift,
        ["win"] = Modifiers.Win,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static string NameOf(Key key) => key.ToString();

    public static string NameOf(Modifiers modifier) => modifier switch
    {
        Modifiers.Ctrl => "ctrl",
        Modifiers.Alt => "alt",
        Modifiers.Shift => "shift",
        Modifiers.Win => "win",
        _ => throw new ArgumentOutOfRangeException(nameof(modifier), "one modifier expected"),
    };

    /// <summary>The single modifiers in <paramref name="modifiers"/>, in press order.</summary>
    public static IEnumerable<Modifiers> Each(Modifiers modifiers) => ModifierOrder.Where(m => (modifiers & m) != 0);

    /// <summary>
    /// Text the host may type: no C0 control characters except line feed and tab (which press Enter
    /// and Tab), and no DEL. Well-formedness (no lone surrogates) is checked when the JSON is read.
    /// </summary>
    public static bool IsTypeable(string text)
    {
        foreach (var c in text)
        {
            if ((c < ' ' && c is not '\n' and not '\t') || c == '\u007f')
            {
                return false;
            }
        }

        return true;
    }
}
