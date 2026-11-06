using Companion.Core.Clipboard;
using Companion.Windows.Input;
using static Companion.Windows.Input.NativeMethods;

namespace Companion.Host.Tests;

/// <summary>The SendInput batches for Paste in PC app and Type it, built as pure functions (like zoom).</summary>
public sealed class TextInputTests
{
    [Fact]
    public void Paste_is_one_atomic_Ctrl_V_batch()
    {
        var inputs = Win32InputController.BuildPaste(ctrlAlreadyDown: false, scanCodeV: ScanCodeV);

        Assert.Equal(
            [(VirtualKeyControl, 0u), (VirtualKeyV, 0u), (VirtualKeyV, KeyEventFKeyUp), (VirtualKeyControl, KeyEventFKeyUp)],
            inputs.Select(i => (i.Data.Keyboard.VirtualKey, i.Data.Keyboard.Flags)));
        Assert.All(inputs, i => Assert.Equal(InputKeyboard, i.Type));
        Assert.Equal(ScanCodeV, inputs[1].Data.Keyboard.ScanCode);
    }

    [Fact]
    public void Paste_leaves_a_Ctrl_already_held_alone()
    {
        var inputs = Win32InputController.BuildPaste(ctrlAlreadyDown: true, scanCodeV: 0x2F);

        Assert.Equal([(VirtualKeyV, 0u), (VirtualKeyV, KeyEventFKeyUp)], inputs.Select(i => (i.Data.Keyboard.VirtualKey, i.Data.Keyboard.Flags)));
    }

    [Fact]
    public void Typing_sends_each_character_as_Unicode_down_and_up_whatever_the_layout()
    {
        var inputs = Win32InputController.BuildTyping("aש");

        Assert.Equal(
            [('a', KeyEventFUnicode), ('a', KeyEventFUnicode | KeyEventFKeyUp), ('ש', KeyEventFUnicode), ('ש', KeyEventFUnicode | KeyEventFKeyUp)],
            inputs.Select(i => ((char)i.Data.Keyboard.ScanCode, i.Data.Keyboard.Flags)));
        Assert.All(inputs, i => Assert.Equal(0, i.Data.Keyboard.VirtualKey));
    }

    [Fact]
    public void Emoji_are_typed_as_both_halves_of_the_surrogate_pair()
    {
        var inputs = Win32InputController.BuildTyping("👋");

        Assert.Equal(['\ud83d', '\ud83d', '\udc4b', '\udc4b'], inputs.Select(i => (char)i.Data.Keyboard.ScanCode));
    }

    [Fact]
    public void Line_breaks_and_tabs_press_real_keys_and_other_controls_are_skipped()
    {
        var inputs = Win32InputController.BuildTyping("a\nb\r\tc\u0007");

        Assert.Equal(
            [
                ((ushort)0, (ushort)'a'), ((ushort)0, (ushort)'a'),
                (VirtualKeyReturn, ScanCodeReturn), (VirtualKeyReturn, ScanCodeReturn),
                ((ushort)0, (ushort)'b'), ((ushort)0, (ushort)'b'),
                (VirtualKeyTab, ScanCodeTab), (VirtualKeyTab, ScanCodeTab),
                ((ushort)0, (ushort)'c'), ((ushort)0, (ushort)'c'),
            ],
            inputs.Select(i => (i.Data.Keyboard.VirtualKey, i.Data.Keyboard.ScanCode)));
        Assert.Equal(KeyEventFKeyUp, inputs[3].Data.Keyboard.Flags & KeyEventFKeyUp);
    }

    [Fact]
    public void A_typing_chunk_stays_within_one_short_batch()
    {
        var inputs = Win32InputController.BuildTyping(new string('x', Companion.Core.Transfers.TypingPlan.MaxChunk));

        Assert.Equal(2 * Companion.Core.Transfers.TypingPlan.MaxChunk, inputs.Length);
    }
}

public sealed class ConsoleCommandPauseTests
{
    [Fact]
    public async Task Console_commands_pause_while_text_may_be_landing_in_the_console()
    {
        var ui = new ConsoleUi();
        Assert.True(ui.AcceptsCommands);

        ui.PauseCommands(TimeSpan.FromMilliseconds(150));
        ui.PauseCommands(TimeSpan.FromMilliseconds(10)); // A shorter pause never cuts a longer one short.

        Assert.False(ui.AcceptsCommands);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.True(ui.AcceptsCommands);
    }
}

/// <summary>The dry-run clipboard and input never print transferred text.</summary>
public sealed class DryRunTextTests
{
    [Fact]
    public async Task Dry_run_output_names_sizes_only()
    {
        const string Secret = "CANARY dry-run שלום";
        var lines = new List<string>();
        var ui = new ConsoleUi();
        using var writer = new StringWriter();
        var original = Console.Out;

        // ConsoleUi writes on its own thread; capture by flushing around the calls.
        Console.SetOut(writer);
        try
        {
            var clipboard = new DryRunClipboard(ui.Info);
            await clipboard.WriteTextAsync(Secret, TestContext.Current.CancellationToken);
            var read = await clipboard.ReadTextAsync(TestContext.Current.CancellationToken);
            using var input = new DryRunInputController(ui.Info);
            input.TypeText(Secret);
            input.Paste();
            ui.Flush();
            Assert.Equal((ClipboardReadStatus.Text, Secret), (read.Status, read.Text));
        }
        finally
        {
            Console.SetOut(original);
        }

        lines.AddRange(writer.ToString().Split('\n'));
        Assert.DoesNotContain(lines, l => l.Contains("CANARY", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("[dry-run] PC clipboard set (", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("[dry-run] typed ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("[dry-run] paste (Ctrl+V)", StringComparison.Ordinal));
    }
}
