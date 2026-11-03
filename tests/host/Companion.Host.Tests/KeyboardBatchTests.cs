using Companion.Core.Keyboard;
using Companion.Windows.Input;
using static Companion.Windows.Input.NativeMethods;

namespace Companion.Host.Tests;

/// <summary>
/// The M1.2 keyboard <c>SendInput</c> batches, built as pure functions (like zoom and paste): chords
/// release everything they press, held and physical modifiers are left alone, navigation keys are
/// extended keys, and text is typed as Unicode. Nothing here touches the real keyboard.
/// </summary>
public sealed class KeyboardBatchTests
{
    private const ushort Ctrl = VirtualKeyControl;
    private const ushort Alt = VirtualKeyAlt;
    private const ushort Shift = VirtualKeyShift;
    private const ushort Win = VirtualKeyLeftWindows;

    [Fact]
    public void Copy_is_Ctrl_down_C_down_C_up_Ctrl_up()
    {
        var inputs = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Ctrl, Key.KeyC)], Modifiers.None);

        Assert.Equal([D(Ctrl), D('C'), U('C'), U(Ctrl)], Keys(inputs));
        Assert.All(inputs, i => Assert.Equal(InputKeyboard, i.Type));
        Assert.Equal((ushort)0x2E, inputs[1].Data.Keyboard.ScanCode); // C on a US keyboard.
        Assert.Equal(ScanCodeLeftControl, inputs[0].Data.Keyboard.ScanCode);
    }

    [Fact]
    public void Modifiers_go_down_in_a_fixed_order_and_up_in_reverse()
    {
        var inputs = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Win | Modifiers.Shift | Modifiers.Alt | Modifiers.Ctrl, Key.KeyS)], Modifiers.None);

        Assert.Equal([D(Ctrl), D(Alt), D(Shift), D(Win), D('S'), U('S'), U(Win), U(Shift), U(Alt), U(Ctrl)], Keys(inputs));
    }

    [Fact]
    public void A_repeated_key_stays_inside_one_press_of_its_modifiers()
    {
        var inputs = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Shift, Key.ArrowLeft, 3)], Modifiers.None);

        Assert.Equal([D(Shift), D(0x25), U(0x25), D(0x25), U(0x25), D(0x25), U(0x25), U(Shift)], Keys(inputs));
    }

    [Fact]
    public void Modifiers_already_down_are_neither_pressed_nor_released()
    {
        // Alt held by the session (the Alt+Tab switcher): Tab moves the selection, Alt stays down.
        var tab = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Alt, Key.Tab)], alreadyDown: Modifiers.Alt);
        Assert.Equal([D(0x09), U(0x09)], Keys(tab));

        // Ctrl held on the PC's keyboard: Ctrl+Shift+Esc presses only Shift, and never lifts the user's Ctrl.
        var taskManager = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Ctrl | Modifiers.Shift, Key.Escape)], alreadyDown: Modifiers.Ctrl);
        Assert.Equal([D(Shift), D(0x1B), U(0x1B), U(Shift)], Keys(taskManager));
    }

    [Fact]
    public void A_chord_of_modifiers_alone_taps_them()
    {
        var start = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Win, null)], Modifiers.None);
        Assert.Equal([D(Win), U(Win)], Keys(start));

        Assert.Empty(KeyboardBatch.BuildChords([new KeyChord(Modifiers.Win, null)], alreadyDown: Modifiers.Win));
    }

    [Fact]
    public void Several_chords_go_out_in_order_in_one_batch()
    {
        var inputs = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Ctrl, Key.KeyK), new KeyChord(Modifiers.Ctrl, Key.KeyC)], Modifiers.None);

        Assert.Equal([D(Ctrl), D('K'), U('K'), U(Ctrl), D(Ctrl), D('C'), U('C'), U(Ctrl)], Keys(inputs));
    }

    [Fact]
    public void Every_chord_leaves_no_key_down()
    {
        var random = new Random(1234);
        var keys = Enum.GetValues<Key>();
        for (var round = 0; round < 500; round++)
        {
            var chords = Enumerable.Range(0, random.Next(1, 5))
                .Select(_ => new KeyChord((Modifiers)random.Next(0, 16), random.Next(4) == 0 ? null : keys[random.Next(keys.Length)], random.Next(1, 4)))
                .ToList();
            var inputs = KeyboardBatch.BuildChords(chords, alreadyDown: (Modifiers)random.Next(0, 16));

            var down = new HashSet<ushort>();
            foreach (var input in inputs)
            {
                var key = input.Data.Keyboard;
                if ((key.Flags & KeyEventFKeyUp) == 0)
                {
                    Assert.True(down.Add(key.VirtualKey), "a key went down twice without coming up");
                }
                else
                {
                    Assert.True(down.Remove(key.VirtualKey), "a key came up that never went down");
                }
            }

            Assert.Empty(down);
        }
    }

    [Theory]
    [InlineData(Key.ArrowLeft)]
    [InlineData(Key.ArrowRight)]
    [InlineData(Key.ArrowUp)]
    [InlineData(Key.ArrowDown)]
    [InlineData(Key.Home)]
    [InlineData(Key.End)]
    [InlineData(Key.PageUp)]
    [InlineData(Key.PageDown)]
    [InlineData(Key.Insert)]
    [InlineData(Key.Delete)]
    [InlineData(Key.MediaPlayPause)]
    [InlineData(Key.AudioVolumeUp)]
    [InlineData(Key.ContextMenu)]
    public void Navigation_and_media_keys_are_extended_keys_so_they_are_not_read_as_the_numeric_keypad(Key key)
    {
        var inputs = KeyboardBatch.BuildChords([new KeyChord(Modifiers.Shift, key)], Modifiers.None);

        Assert.Equal(KeyEventFExtendedKey, inputs[1].Data.Keyboard.Flags & KeyEventFExtendedKey);
        Assert.Equal(KeyEventFExtendedKey, inputs[2].Data.Keyboard.Flags & KeyEventFExtendedKey);
        Assert.Equal(0u, inputs[0].Data.Keyboard.Flags & KeyEventFExtendedKey); // Left Shift is not.
    }

    [Fact]
    public void Every_key_in_the_protocol_has_a_distinct_virtual_key_and_a_scan_code()
    {
        var all = Enum.GetValues<Key>().Select(KeyboardBatch.Of).ToList();

        Assert.All(all, k => Assert.NotEqual(0, k.Code));
        Assert.All(all, k => Assert.NotEqual(0, k.ScanCode));
        Assert.Equal(all.Count, all.Select(k => k.Code).Distinct().Count());
        Assert.Equal((ushort)'A', KeyboardBatch.Of(Key.KeyA).Code);
        Assert.Equal((ushort)'0', KeyboardBatch.Of(Key.Digit0).Code);
        Assert.Equal((ushort)0x0B, KeyboardBatch.Of(Key.Digit0).ScanCode);
        Assert.Equal((ushort)0x87, KeyboardBatch.Of(Key.F24).Code);
        Assert.Equal((ushort)0x2E, KeyboardBatch.Of(Key.Delete).Code);
        Assert.Equal((ushort)0xB3, KeyboardBatch.Of(Key.MediaPlayPause).Code);
    }

    [Fact]
    public void Letters_and_punctuation_take_the_scan_code_of_the_target_layout_and_other_keys_keep_theirs()
    {
        // An AZERTY-like layout: VK_A sits where Q is on a US keyboard.
        ushort Azerty(ushort virtualKey) => virtualKey switch
        {
            (ushort)'A' => 0x10,
            0xBD => 0x0D,
            _ => 0,
        };

        var inputs = KeyboardBatch.BuildChords(
            [new KeyChord(Modifiers.Ctrl, Key.KeyA), new KeyChord(Modifiers.None, Key.Minus), new KeyChord(Modifiers.None, Key.KeyZ), new KeyChord(Modifiers.None, Key.ArrowUp)],
            Modifiers.None,
            Azerty);

        Assert.Equal((ushort)0x10, inputs[1].Data.Keyboard.ScanCode); // Remapped.
        Assert.Equal((ushort)'A', inputs[1].Data.Keyboard.VirtualKey); // The shortcut's key stays VK_A.
        Assert.Equal((ushort)0x0D, inputs[4].Data.Keyboard.ScanCode);
        Assert.Equal((ushort)0x2C, inputs[6].Data.Keyboard.ScanCode); // Unknown: the US scan code.
        Assert.Equal((ushort)0x48, inputs[8].Data.Keyboard.ScanCode); // Not layout-dependent: never asked.
    }

    [Fact]
    public void Held_modifiers_go_down_in_order_and_up_in_reverse()
    {
        var both = Modifiers.Ctrl | Modifiers.Shift;

        Assert.Equal([D(Ctrl), D(Shift)], Keys(KeyboardBatch.BuildModifiers(both, down: true, masked: false)));
        Assert.Equal([U(Shift), U(Ctrl)], Keys(KeyboardBatch.BuildModifiers(both, down: false, masked: false)));
        Assert.Empty(KeyboardBatch.BuildModifiers(Modifiers.None, down: false, masked: true));
    }

    [Fact]
    public void A_masked_release_taps_the_unassigned_key_first()
    {
        var inputs = KeyboardBatch.BuildModifiers(Modifiers.Win | Modifiers.Alt, down: false, masked: true);

        Assert.Equal([D(KeyboardBatch.MaskKey), U(KeyboardBatch.MaskKey), U(Win), U(Alt)], Keys(inputs));
        Assert.Equal(KeyEventFExtendedKey, inputs[2].Data.Keyboard.Flags & KeyEventFExtendedKey); // Win is extended.
    }

    [Fact]
    public void An_edit_is_Backspaces_then_Unicode_text_with_real_Enter()
    {
        var inputs = KeyboardBatch.BuildEdit(2, "ש\n");

        Assert.Equal(
            [D(0x08), U(0x08), D(0x08), U(0x08)],
            Keys(inputs.Take(4).ToArray()));
        Assert.Equal(['ש', 'ש'], inputs.Skip(4).Take(2).Select(i => (char)i.Data.Keyboard.ScanCode));
        Assert.All(inputs.Skip(4).Take(2), i => Assert.Equal(KeyEventFUnicode, i.Data.Keyboard.Flags & KeyEventFUnicode));
        Assert.Equal([D(VirtualKeyReturn), U(VirtualKeyReturn)], Keys(inputs.Skip(6).ToArray()));
        Assert.Empty(KeyboardBatch.BuildEdit(0, string.Empty));
    }

    [Fact]
    public void The_largest_edit_stays_one_short_batch()
    {
        var inputs = KeyboardBatch.BuildEdit(KeyTable.MaxBack, new string('x', Companion.Core.Transfers.TypingPlan.MaxChunk));

        Assert.Equal(2 * (KeyTable.MaxBack + Companion.Core.Transfers.TypingPlan.MaxChunk), inputs.Length);
    }

    private static (ushort Key, bool Up) D(ushort key) => (key, false);

    private static (ushort Key, bool Up) D(char key) => (key, false);

    private static (ushort Key, bool Up) U(ushort key) => (key, true);

    private static (ushort Key, bool Up) U(char key) => (key, true);

    private static List<(ushort Key, bool Up)> Keys(NativeInput[] inputs) =>
        [.. inputs.Select(i => (i.Data.Keyboard.VirtualKey, (i.Data.Keyboard.Flags & KeyEventFKeyUp) != 0))];
}
