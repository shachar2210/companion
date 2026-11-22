using Companion.Core.Input;
using Companion.Core.Keyboard;

namespace Companion.Core.Tests;

/// <summary>
/// Keyboard input through the input lease (M1.2): held modifiers are tracked exactly like mouse buttons
/// and released on every end path, text is refused while the session holds a modifier, and nothing
/// from a superseded session reaches the PC.
/// </summary>
public sealed class KeyboardDispatchTests
{
    private readonly KeyController _controller = new();
    private readonly InputDispatcher _dispatcher;

    public KeyboardDispatchTests() => _dispatcher = new InputDispatcher(_controller);

    [Fact]
    public void A_held_modifier_is_released_when_the_lease_ends_after_the_buttons_and_masked()
    {
        var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Shift, ButtonState.Down);
        lease.SetButton(MouseButton.Left, ButtonState.Down);

        lease.Dispose();

        Assert.Equal(["mods Shift Down", "button Left Down", "button Left Up", "mods Shift Up masked"], _controller.Log);
        Assert.Equal(Modifiers.None, _dispatcher.HeldModifiers);
        Assert.False(_dispatcher.AnyButtonHeld);
    }

    [Fact]
    public void Every_held_modifier_goes_up_in_one_masked_batch()
    {
        var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Win, ButtonState.Down);
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Down);
        lease.SetModifier(Modifiers.Alt, ButtonState.Down);
        Assert.Equal(Modifiers.Ctrl | Modifiers.Alt | Modifiers.Win, _dispatcher.HeldModifiers);

        lease.Dispose();

        Assert.Equal("mods Ctrl, Alt, Win Up masked", _controller.Log[^1]);
    }

    [Fact]
    public void Duplicate_hold_transitions_are_not_sent_twice()
    {
        using var lease = _dispatcher.Acquire();

        lease.SetModifier(Modifiers.Alt, ButtonState.Down);
        lease.SetModifier(Modifiers.Alt, ButtonState.Down);
        lease.SetModifier(Modifiers.Alt, ButtonState.Up);
        lease.SetModifier(Modifiers.Alt, ButtonState.Up);
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Up);

        Assert.Equal(["mods Alt Down", "mods Alt Up"], _controller.Log);
    }

    [Fact]
    public void The_users_own_release_is_plain_so_a_Win_tap_still_opens_Start()
    {
        using var lease = _dispatcher.Acquire();

        lease.SetModifier(Modifiers.Win, ButtonState.Down);
        lease.SetModifier(Modifiers.Win, ButtonState.Up);

        Assert.Equal(["mods Win Down", "mods Win Up"], _controller.Log); // Not masked.
    }

    [Fact]
    public void Release_all_releases_modifiers_too_and_keeps_the_lease()
    {
        using var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Down);
        lease.SetButton(MouseButton.Right, ButtonState.Down);

        lease.ReleaseHeld();
        lease.SendChords([new KeyChord(Modifiers.None, Key.Enter)]);

        Assert.Equal(["mods Ctrl Down", "button Right Down", "button Right Up", "mods Ctrl Up masked", "chords 1 held None"], _controller.Log);
        Assert.True(lease.IsActive);
    }

    [Fact]
    public void A_new_lease_releases_the_previous_owners_modifiers_and_silences_it()
    {
        var first = _dispatcher.Acquire();
        first.SetModifier(Modifiers.Alt, ButtonState.Down);

        using var second = _dispatcher.Acquire();
        first.SetModifier(Modifiers.Shift, ButtonState.Down);
        first.SetModifier(Modifiers.Alt, ButtonState.Up);
        Assert.Equal(TextInputOutcome.Failed, first.SendChords([new KeyChord(Modifiers.Ctrl, Key.KeyC)]));
        Assert.Equal(TextInputOutcome.Failed, first.Edit(1, 0, "late"));
        first.ReleaseHeld();
        first.Dispose();

        Assert.Equal(["mods Alt Down", "mods Alt Up masked"], _controller.Log);
        Assert.True(second.IsActive);
    }

    [Fact]
    public void Shutdown_releases_whatever_any_lease_held()
    {
        var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Alt, ButtonState.Down);

        _dispatcher.ReleaseAll();
        _dispatcher.ReleaseAll(); // Safe to repeat.

        Assert.Equal(["mods Alt Down", "mods Alt Up masked"], _controller.Log);
    }

    [Fact]
    public void A_release_the_OS_refused_stays_held_and_is_retried_by_the_next_path()
    {
        var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Win, ButtonState.Down);
        _controller.FailNextModifiers = true;

        lease.Dispose();
        Assert.Equal(Modifiers.Win, _dispatcher.HeldModifiers);

        _dispatcher.ReleaseAll();
        Assert.Equal(Modifiers.None, _dispatcher.HeldModifiers);
        Assert.Equal(["mods Win Down", "mods Win Up masked"], _controller.Log);
    }

    [Fact]
    public void A_press_the_OS_refused_is_not_recorded_as_held()
    {
        using var lease = _dispatcher.Acquire();
        _controller.FailNextModifiers = true;

        lease.SetModifier(Modifiers.Ctrl, ButtonState.Down);

        Assert.Equal(Modifiers.None, _dispatcher.HeldModifiers);
    }

    [Fact]
    public void Only_single_modifiers_can_be_held()
    {
        using var lease = _dispatcher.Acquire();

        Assert.Throws<ArgumentOutOfRangeException>(() => lease.SetModifier(Modifiers.Ctrl | Modifiers.Alt, ButtonState.Down));
        Assert.Throws<ArgumentOutOfRangeException>(() => lease.SetModifier(Modifiers.None, ButtonState.Down));
    }

    [Fact]
    public void Chords_learn_which_modifiers_the_session_holds()
    {
        using var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Alt, ButtonState.Down);

        var outcome = lease.SendChords([new KeyChord(Modifiers.None, Key.Tab, 2)]);

        Assert.Equal(TextInputOutcome.Sent, outcome);
        Assert.Equal("chords 1 held Alt", _controller.Log[^1]);
    }

    [Fact]
    public void Text_paste_and_Type_it_are_refused_while_the_session_holds_a_modifier()
    {
        using var lease = _dispatcher.Acquire();
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Down);

        Assert.Equal(TextInputOutcome.ModifierHeld, lease.Edit(1, 0, "abc"));
        Assert.Equal(TextInputOutcome.ModifierHeld, lease.Edit(2, 0, "x"));
        Assert.Equal(TextInputOutcome.ModifierHeld, lease.TypeText("abc"));
        Assert.Equal(TextInputOutcome.ModifierHeld, lease.Paste());
        Assert.Equal(["mods Ctrl Down"], _controller.Log);

        lease.SetModifier(Modifiers.Ctrl, ButtonState.Up);
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(3, 0, "abc"));
    }

    [Fact]
    public void An_edit_goes_out_in_batches_of_64_with_the_backspaces_first()
    {
        using var lease = _dispatcher.Acquire();
        var text = new string('a', 63) + "👋" + new string('b', 100); // The emoji straddles the 64 boundary.
        lease.Edit(1, 0, "seed");
        _controller.Log.Clear();
        _controller.Edits.Clear();

        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 5, text));

        Assert.Equal(["edit 5 63", "edit 0 64", "edit 0 38"], _controller.Log);
        Assert.Equal(text, string.Concat(_controller.Edits));
    }

    [Fact]
    public void Backspaces_alone_are_one_batch()
    {
        using var lease = _dispatcher.Acquire();

        lease.Edit(1, 0, "abc");
        lease.Edit(1, 3, string.Empty);

        Assert.Equal(["edit 0 3", "edit 3 0"], _controller.Log);
    }

    [Fact]
    public void An_edit_stops_at_the_first_batch_Windows_refuses()
    {
        using var lease = _dispatcher.Acquire();
        _controller.RefuseEditsAfter = 1;

        var outcome = lease.Edit(1, 0, new string('x', 200));

        Assert.Equal(TextInputOutcome.ElevatedTarget, outcome);
        Assert.Equal(["edit 0 64", "edit 0 64 refused"], _controller.Log);
    }

    [Fact]
    public void A_new_context_starts_empty_and_only_a_newer_one_can_open()
    {
        using var lease = _dispatcher.Acquire();

        Assert.Equal(TextInputOutcome.Sent, lease.Edit(5, 0, "ab"));
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(5, 1, "c")); // Same context: Backspaces are fine.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(6, 2, "x")); // A new context with Backspaces.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(6, 0, "y")); // ...stays closed.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(4, 0, "z")); // An older context.
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(9, 0, "d"));

        Assert.Equal(["ab", "c", "d"], _controller.Edits);
        Assert.Equal(["edit 0 2", "edit 1 1", "edit 0 1"], _controller.Log);
    }

    public static TheoryData<string> Closers => ["click", "drag", "key", "hold", "release all", "paste", "type it"];

    [Theory]
    [MemberData(nameof(Closers))]
    public void Anything_that_can_move_the_caret_closes_the_context(string closer)
    {
        using var lease = _dispatcher.Acquire();
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 0, "teh"));

        switch (closer)
        {
            case "click":
                lease.SetButton(MouseButton.Left, ButtonState.Down);
                lease.SetButton(MouseButton.Left, ButtonState.Up);
                break;
            case "drag":
                lease.StartDrag(1, 0);
                lease.SetButton(MouseButton.Left, ButtonState.Up);
                break;
            case "key":
                lease.SendChords([new KeyChord(Modifiers.None, Key.ArrowLeft)]);
                break;
            case "hold":
                lease.SetModifier(Modifiers.Shift, ButtonState.Down);
                lease.SetModifier(Modifiers.Shift, ButtonState.Up);
                break;
            case "release all":
                lease.ReleaseHeld();
                break;
            case "paste":
                lease.Paste();
                break;
            case "type it":
                lease.TypeText("pasted");
                break;
        }

        // The autocorrect that would have replaced "teh" must not delete text the click moved to.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(1, 3, "the"));
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(2, 0, "x"));
        Assert.DoesNotContain(_controller.Log, entry => entry.StartsWith("edit 3", StringComparison.Ordinal));
    }

    [Fact]
    public void Pointer_motion_scrolling_and_zoom_keep_the_context()
    {
        using var lease = _dispatcher.Acquire();
        lease.Edit(1, 0, "teh");

        lease.Move(10, 4);
        lease.Scroll(0, 120);
        lease.Zoom(1);

        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 3, "the"));
    }

    [Fact]
    public void A_change_of_focused_window_or_control_on_the_PC_closes_the_context()
    {
        using var lease = _dispatcher.Acquire();
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 0, "teh"));

        _controller.Focus = _controller.Focus with { Control = 202 }; // Another field in the same window.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(1, 3, "the"));
        _controller.Focus = _controller.Focus with { Control = 101 }; // Back: the context stays closed.
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(1, 0, "x"));

        Assert.Equal(TextInputOutcome.Sent, lease.Edit(2, 0, "y"));
        _controller.Focus = new FocusTarget(300, 301); // Another window (Alt+Tab on the PC's own keyboard).
        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(2, 1, string.Empty));
        Assert.Equal(["edit 0 3", "edit 0 1"], _controller.Log);
    }

    [Fact]
    public void A_refused_edit_closes_its_context_so_later_edits_computed_against_it_never_apply()
    {
        using var lease = _dispatcher.Acquire();
        _controller.RefuseEditsAfter = 1;
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 0, "a"));
        Assert.Equal(TextInputOutcome.ElevatedTarget, lease.Edit(1, 0, "b"));
        _controller.RefuseEditsAfter = int.MaxValue;

        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(1, 1, "c"));
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(2, 0, "d"));
    }

    [Fact]
    public void A_modifier_held_refusal_closes_the_context_too()
    {
        using var lease = _dispatcher.Acquire();
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(1, 0, "a"));
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Down);
        Assert.Equal(TextInputOutcome.ModifierHeld, lease.Edit(2, 0, "b"));
        lease.SetModifier(Modifiers.Ctrl, ButtonState.Up);

        Assert.Equal(TextInputOutcome.ContextChanged, lease.Edit(2, 0, "c"));
        Assert.Equal(TextInputOutcome.Sent, lease.Edit(3, 0, "d"));
    }

    [Fact]
    public void Each_lease_starts_without_a_context()
    {
        var first = _dispatcher.Acquire();
        Assert.Equal(TextInputOutcome.Sent, first.Edit(40, 0, "a"));
        first.Dispose();

        using var second = _dispatcher.Acquire(); // A reconnected phone counts from 1 again.
        Assert.Equal(TextInputOutcome.Sent, second.Edit(1, 0, "b"));
        Assert.Equal(TextInputOutcome.Sent, second.Edit(1, 1, "c"));
    }

    /// <summary>Records every keyboard and button call in one ordered log.</summary>
    private sealed class KeyController : IInputController
    {
        public List<string> Log { get; } = [];

        public List<string> Edits { get; } = [];

        public bool FailNextModifiers { get; set; }

        /// <summary>Where keyboard input would go; tests change it to play a window switch on the PC.</summary>
        public FocusTarget Focus { get; set; } = new(100, 101);

        public FocusTarget CurrentFocus() => Focus;

        /// <summary>After this many edits, further edits report an elevated target.</summary>
        public int RefuseEditsAfter { get; set; } = int.MaxValue;

        public bool MoveBy(int dx, int dy) => true;

        public bool MoveTo(int x, int y) => true;

        public bool Scroll(int horizontal, int vertical) => true;

        public bool Zoom(int steps) => true;

        public bool StartDrag(MouseButton button, double directionX, double directionY) => SetButton(button, ButtonState.Down);

        public bool SetButton(MouseButton button, ButtonState state)
        {
            Log.Add($"button {button} {state}");
            return true;
        }

        public TextInputOutcome Paste()
        {
            Log.Add("paste");
            return TextInputOutcome.Sent;
        }

        public TextInputOutcome TypeText(string chunk)
        {
            Log.Add($"type {chunk.Length}");
            return TextInputOutcome.Sent;
        }

        public TextInputOutcome Edit(int back, string chunk)
        {
            if (Edits.Count >= RefuseEditsAfter)
            {
                Log.Add($"edit {back} {chunk.Length} refused");
                return TextInputOutcome.ElevatedTarget;
            }

            Edits.Add(chunk);
            Log.Add($"edit {back} {chunk.Length}");
            return TextInputOutcome.Sent;
        }

        public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held)
        {
            Log.Add($"chords {chords.Count} held {held}");
            return TextInputOutcome.Sent;
        }

        public bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked)
        {
            if (FailNextModifiers)
            {
                FailNextModifiers = false;
                return false;
            }

            Log.Add($"mods {modifiers} {state}{(masked ? " masked" : string.Empty)}");
            return true;
        }
    }
}
