using System.Collections.Frozen;
using Companion.Core.Keyboard;
using static Companion.Windows.Input.NativeMethods;

namespace Companion.Windows.Input;

/// <summary>A Windows virtual key with the scan code a US keyboard sends for it (set 1), and whether it is an extended key.</summary>
/// <param name="LayoutDependent">Its scan code depends on the keyboard layout (letters, digits, punctuation), so it is looked up in the target app's layout.</param>
internal readonly record struct VirtualKey(ushort Code, ushort ScanCode, bool Extended, bool LayoutDependent = false);

/// <summary>
/// Pure builders for keyboard <c>SendInput</c> batches (like <see cref="Win32InputController.BuildZoom"/>):
/// everything one message does goes into one batch, which Windows never interleaves with other input,
/// so no key can stay down between messages. Unit-tested without touching the real keyboard.
/// </summary>
internal static class KeyboardBatch
{
    /// <summary>
    /// An unassigned virtual key (0xE8). Tapping it before releasing a lone Win or Alt stops Windows from
    /// treating the release as "Win pressed alone" (Start) or "Alt pressed alone" (the menu bar), and
    /// Alt+Shift from switching the input language. Apps ignore it.
    /// </summary>
    public const ushort MaskKey = 0xE8;

    private static readonly FrozenDictionary<Modifiers, VirtualKey> ModifierKeys = new Dictionary<Modifiers, VirtualKey>
    {
        [Modifiers.Ctrl] = new(VirtualKeyControl, ScanCodeLeftControl, false),
        [Modifiers.Alt] = new(VirtualKeyAlt, 0x38, false),
        [Modifiers.Shift] = new(VirtualKeyShift, 0x2A, false),
        [Modifiers.Win] = new(VirtualKeyLeftWindows, 0x5B, true),
    }.ToFrozenDictionary();

    /// <summary>Every key in the protocol's key table. Navigation keys are extended keys, or Windows would read them as the numeric keypad.</summary>
    private static readonly FrozenDictionary<Key, VirtualKey> Keys = BuildKeyTable();

    /// <summary>The virtual key for a protocol key.</summary>
    public static VirtualKey Of(Key key) => Keys[key];

    /// <summary>The virtual key for one modifier.</summary>
    public static VirtualKey Of(Modifiers modifier) => ModifierKeys[modifier];

    /// <summary>
    /// Each chord in order: modifiers not already down pressed in order (Ctrl, Alt, Shift, Win), the key
    /// pressed and released <see cref="KeyChord.Repeat"/> times, those modifiers released in reverse
    /// order. Modifiers in <paramref name="alreadyDown"/> (held by the session, or on the PC's own
    /// keyboard) are left alone, so a user's physical Ctrl is never released under them.
    /// </summary>
    /// <param name="scanCodeOf">The scan code of a layout-dependent virtual key in the target app's layout, or 0 if unknown.</param>
    public static NativeInput[] BuildChords(IReadOnlyList<KeyChord> chords, Modifiers alreadyDown, Func<ushort, ushort>? scanCodeOf = null)
    {
        var inputs = new List<NativeInput>();
        foreach (var chord in chords)
        {
            var press = KeyTable.Each(chord.Modifiers & ~alreadyDown).ToList();
            foreach (var modifier in press)
            {
                inputs.Add(Input(Of(modifier), keyUp: false));
            }

            if (chord.Key is { } key)
            {
                var virtualKey = Resolve(Of(key), scanCodeOf);
                for (var i = 0; i < chord.Repeat; i++)
                {
                    inputs.Add(Input(virtualKey, keyUp: false));
                    inputs.Add(Input(virtualKey, keyUp: true));
                }
            }

            for (var i = press.Count - 1; i >= 0; i--)
            {
                inputs.Add(Input(Of(press[i]), keyUp: true));
            }
        }

        return [.. inputs];
    }

    /// <summary>
    /// Modifiers that stay down across calls: pressed in order, or released in reverse order. A masked
    /// release taps <see cref="MaskKey"/> first (see there).
    /// </summary>
    public static NativeInput[] BuildModifiers(Modifiers modifiers, bool down, bool masked)
    {
        var each = KeyTable.Each(modifiers).ToList();
        if (each.Count == 0)
        {
            return [];
        }

        var inputs = new List<NativeInput>(each.Count + 2);
        if (down)
        {
            inputs.AddRange(each.Select(m => Input(Of(m), keyUp: false)));
            return [.. inputs];
        }

        if (masked)
        {
            var mask = new VirtualKey(MaskKey, 0, false);
            inputs.Add(Input(mask, keyUp: false));
            inputs.Add(Input(mask, keyUp: true));
        }

        for (var i = each.Count - 1; i >= 0; i--)
        {
            inputs.Add(Input(Of(each[i]), keyUp: true));
        }

        return [.. inputs];
    }

    /// <summary>Backspace <paramref name="back"/> times, then the chunk exactly as <see cref="Win32InputController.BuildTyping"/> types it.</summary>
    public static NativeInput[] BuildEdit(int back, string chunk)
    {
        var backspace = Of(Key.Backspace);
        var inputs = new List<NativeInput>((back * 2) + (chunk.Length * 2));
        for (var i = 0; i < back; i++)
        {
            inputs.Add(Input(backspace, keyUp: false));
            inputs.Add(Input(backspace, keyUp: true));
        }

        inputs.AddRange(Win32InputController.BuildTyping(chunk));
        return [.. inputs];
    }

    /// <summary>A key event with its virtual key, scan code and extended flag.</summary>
    public static NativeInput Input(VirtualKey key, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = key.Code,
                ScanCode = key.ScanCode,
                Flags = (keyUp ? KeyEventFKeyUp : 0) | (key.Extended ? KeyEventFExtendedKey : 0),
            },
        },
    };

    private static VirtualKey Resolve(VirtualKey key, Func<ushort, ushort>? scanCodeOf)
    {
        if (!key.LayoutDependent || scanCodeOf is null)
        {
            return key;
        }

        var scanCode = scanCodeOf(key.Code);
        return scanCode is > 0 and <= 0xFF ? key with { ScanCode = scanCode } : key;
    }

    private static FrozenDictionary<Key, VirtualKey> BuildKeyTable()
    {
        var table = new Dictionary<Key, VirtualKey>();

        // Letters: VK 'A'..'Z'. US scan codes in alphabetical order.
        ReadOnlySpan<ushort> letters = [0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32, 0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C];
        for (var i = 0; i < 26; i++)
        {
            table[Key.KeyA + i] = new((ushort)('A' + i), letters[i], false, LayoutDependent: true);
        }

        // Digits: VK '0'..'9'; on the keyboard 1..9 then 0 (scan codes 0x02..0x0B).
        for (var i = 0; i < 10; i++)
        {
            table[Key.Digit0 + i] = new((ushort)('0' + i), (ushort)(i == 0 ? 0x0B : 0x01 + i), false, LayoutDependent: true);
        }

        // Function keys: VK_F1 = 0x70.
        ReadOnlySpan<ushort> functions = [0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0x57, 0x58, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x6B, 0x6C, 0x6D, 0x6E, 0x76];
        for (var i = 0; i < 24; i++)
        {
            table[Key.F1 + i] = new((ushort)(0x70 + i), functions[i], false);
        }

        table[Key.Enter] = new(0x0D, 0x1C, false);
        table[Key.Tab] = new(0x09, 0x0F, false);
        table[Key.Space] = new(0x20, 0x39, false);
        table[Key.Backspace] = new(0x08, 0x0E, false);
        table[Key.Escape] = new(0x1B, 0x01, false);
        table[Key.Delete] = new(0x2E, 0x53, true);
        table[Key.Insert] = new(0x2D, 0x52, true);
        table[Key.ArrowLeft] = new(0x25, 0x4B, true);
        table[Key.ArrowUp] = new(0x26, 0x48, true);
        table[Key.ArrowRight] = new(0x27, 0x4D, true);
        table[Key.ArrowDown] = new(0x28, 0x50, true);
        table[Key.Home] = new(0x24, 0x47, true);
        table[Key.End] = new(0x23, 0x4F, true);
        table[Key.PageUp] = new(0x21, 0x49, true);
        table[Key.PageDown] = new(0x22, 0x51, true);
        table[Key.PrintScreen] = new(0x2C, 0x37, true);
        table[Key.ContextMenu] = new(0x5D, 0x5D, true);

        // Punctuation (VK_OEM_*): which character each one types depends on the PC's layout.
        table[Key.Minus] = new(0xBD, 0x0C, false, LayoutDependent: true);
        table[Key.Equal] = new(0xBB, 0x0D, false, LayoutDependent: true);
        table[Key.BracketLeft] = new(0xDB, 0x1A, false, LayoutDependent: true);
        table[Key.BracketRight] = new(0xDD, 0x1B, false, LayoutDependent: true);
        table[Key.Backslash] = new(0xDC, 0x2B, false, LayoutDependent: true);
        table[Key.Semicolon] = new(0xBA, 0x27, false, LayoutDependent: true);
        table[Key.Quote] = new(0xDE, 0x28, false, LayoutDependent: true);
        table[Key.Backquote] = new(0xC0, 0x29, false, LayoutDependent: true);
        table[Key.Comma] = new(0xBC, 0x33, false, LayoutDependent: true);
        table[Key.Period] = new(0xBE, 0x34, false, LayoutDependent: true);
        table[Key.Slash] = new(0xBF, 0x35, false, LayoutDependent: true);

        // Media and volume keys (extended, E0-prefixed scan codes).
        table[Key.MediaPlayPause] = new(0xB3, 0x22, true);
        table[Key.MediaTrackNext] = new(0xB0, 0x19, true);
        table[Key.MediaTrackPrevious] = new(0xB1, 0x10, true);
        table[Key.MediaStop] = new(0xB2, 0x24, true);
        table[Key.AudioVolumeMute] = new(0xAD, 0x20, true);
        table[Key.AudioVolumeDown] = new(0xAE, 0x2E, true);
        table[Key.AudioVolumeUp] = new(0xAF, 0x30, true);

        return table.ToFrozenDictionary();
    }
}
