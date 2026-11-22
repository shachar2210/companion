using Companion.Core.Input;
using Companion.Core.Keyboard;

namespace Companion.Core.Tests;

public sealed class InputDispatcherTests
{
    private readonly FakeController _controller = new();
    private readonly InputDispatcher _dispatcher;

    public InputDispatcherTests() => _dispatcher = new InputDispatcher(_controller);

    [Fact]
    public void Sub_unit_motion_accumulates_instead_of_being_truncated()
    {
        using var lease = _dispatcher.Acquire();

        for (var i = 0; i < 10; i++)
        {
            lease.Move(0.4, -0.25);
        }

        Assert.Equal(4, _controller.Moves.Sum(m => m.Dx));
        Assert.Equal(-2, _controller.Moves.Sum(m => m.Dy));
    }

    [Fact]
    public void Pointing_from_the_picture_places_the_pointer_once_and_never_clicks()
    {
        using var lease = _dispatcher.Acquire();
        lease.Move(0.6, 0.6); // A remainder that must not leak into the next relative move.

        Assert.Equal(PointOutcome.Moved, lease.MoveTo(-2560, -360));
        Assert.Equal([(-2560, -360)], _controller.Placements);
        Assert.Empty(_controller.Buttons);

        lease.Move(0.6, 0.6);
        Assert.Empty(_controller.Moves); // 0.6 + 0.6 would have been 1 without starting over.
    }

    [Fact]
    public void Pointing_is_refused_while_a_button_is_held_so_nothing_is_dragged()
    {
        using var lease = _dispatcher.Acquire();
        lease.SetButton(MouseButton.Left, ButtonState.Down); // Drag lock.

        Assert.Equal(PointOutcome.ButtonHeld, lease.MoveTo(100, 100));
        Assert.Empty(_controller.Placements);

        lease.SetButton(MouseButton.Left, ButtonState.Up);
        Assert.Equal(PointOutcome.Moved, lease.MoveTo(100, 100));
    }

    [Fact]
    public void Pointing_reports_a_refusal_by_Windows_and_does_nothing_for_a_superseded_session()
    {
        var old = _dispatcher.Acquire();
        using var current = _dispatcher.Acquire();
        Assert.Equal(PointOutcome.Failed, old.MoveTo(1, 1));
        Assert.Empty(_controller.Placements);

        _controller.MoveToSucceeds = false;
        Assert.Equal(PointOutcome.Failed, current.MoveTo(1, 1));
    }

    [Fact]
    public void Scroll_accumulates_wheel_units()
    {
        using var lease = _dispatcher.Acquire();

        lease.Scroll(0, 0.6);
        lease.Scroll(0, 0.6);

        Assert.Equal([(0, 1)], _controller.Scrolls);
    }

    [Fact]
    public void Duplicate_button_transitions_are_not_sent_twice()
    {
        using var lease = _dispatcher.Acquire();

        lease.SetButton(MouseButton.Left, ButtonState.Down);
        lease.SetButton(MouseButton.Left, ButtonState.Down);
        lease.SetButton(MouseButton.Left, ButtonState.Up);
        lease.SetButton(MouseButton.Left, ButtonState.Up);
        lease.SetButton(MouseButton.Right, ButtonState.Up);

        Assert.Equal(["Left Down", "Left Up"], _controller.Buttons);
    }

    [Fact]
    public void Disposing_a_lease_releases_its_held_buttons()
    {
        var lease = _dispatcher.Acquire();
        lease.SetButton(MouseButton.Left, ButtonState.Down);
        lease.SetButton(MouseButton.Right, ButtonState.Down);

        lease.Dispose();

        Assert.Equal(["Left Down", "Right Down", "Left Up", "Right Up"], _controller.Buttons);
        Assert.False(_dispatcher.AnyButtonHeld);
        Assert.False(lease.IsActive);
    }

    [Fact]
    public void A_new_lease_releases_the_previous_owners_buttons_and_silences_it()
    {
        var first = _dispatcher.Acquire();
        first.SetButton(MouseButton.Left, ButtonState.Down);

        var second = _dispatcher.Acquire();
        first.Move(10, 10);
        first.SetButton(MouseButton.Right, ButtonState.Down);
        first.Dispose(); // Must not release anything the second lease holds.
        second.SetButton(MouseButton.Left, ButtonState.Down);
        first.ReleaseHeld();

        Assert.Equal(["Left Down", "Left Up", "Left Down"], _controller.Buttons);
        Assert.Empty(_controller.Moves);
        Assert.True(second.IsActive);
        Assert.True(_dispatcher.AnyButtonHeld);
    }

    [Fact]
    public void Release_buttons_keeps_the_lease_active()
    {
        using var lease = _dispatcher.Acquire();
        lease.SetButton(MouseButton.Middle, ButtonState.Down);

        lease.ReleaseHeld();
        lease.Move(1, 0);

        Assert.Equal(["Middle Down", "Middle Up"], _controller.Buttons);
        Assert.Single(_controller.Moves);
    }

    [Fact]
    public void A_release_rejected_by_the_OS_is_retried_later()
    {
        var lease = _dispatcher.Acquire();
        lease.SetButton(MouseButton.Left, ButtonState.Down);
        _controller.FailNextButton = true;

        lease.Dispose();
        Assert.True(_dispatcher.AnyButtonHeld);

        _dispatcher.ReleaseAll();
        Assert.False(_dispatcher.AnyButtonHeld);
        Assert.Equal(["Left Down", "Left Up"], _controller.Buttons);
    }

    [Fact]
    public void A_press_rejected_by_the_OS_is_not_recorded_as_held()
    {
        using var lease = _dispatcher.Acquire();
        _controller.FailNextButton = true;

        lease.SetButton(MouseButton.Left, ButtonState.Down);

        Assert.False(_dispatcher.AnyButtonHeld);
        Assert.Empty(_controller.Buttons);
    }

    [Fact]
    public void A_drag_press_is_tracked_like_any_press_and_released_with_the_lease()
    {
        var lease = _dispatcher.Acquire();

        lease.StartDrag(10, 0);
        lease.StartDrag(10, 0); // Already held: not pressed twice.
        lease.SetButton(MouseButton.Left, ButtonState.Down);
        Assert.True(_dispatcher.AnyButtonHeld);

        lease.Dispose();
        Assert.Equal(["Left DragStart", "Left Up"], _controller.Buttons);
        Assert.False(_dispatcher.AnyButtonHeld);
    }

    [Fact]
    public void A_superseded_lease_cannot_start_a_drag()
    {
        var first = _dispatcher.Acquire();
        using var second = _dispatcher.Acquire();

        first.StartDrag(0, 5);

        Assert.Empty(_controller.Buttons);
    }

    [Fact]
    public void Zoom_is_forwarded_only_for_the_active_lease()
    {
        var first = _dispatcher.Acquire();
        first.Zoom(2);
        var second = _dispatcher.Acquire();
        first.Zoom(5);
        second.Zoom(-1);
        second.Zoom(0);

        Assert.Equal([2, -1], _controller.Zooms);
    }

    [Fact]
    public void The_slowest_input_call_is_measured_and_reported()
    {
        var time = new ManualTimeProvider();
        var controller = new FakeController { OnCall = () => time.Advance(TimeSpan.FromMilliseconds(30)) };
        var dispatcher = new InputDispatcher(controller, time);
        var reported = new List<TimeSpan>();
        dispatcher.SlowCall += reported.Add;
        using var lease = dispatcher.Acquire();

        lease.Move(5, 0);
        controller.OnCall = () => time.Advance(TimeSpan.FromMilliseconds(2));
        lease.SetButton(MouseButton.Left, ButtonState.Down);

        Assert.Equal([TimeSpan.FromMilliseconds(30)], reported);
        Assert.Equal(TimeSpan.FromMilliseconds(30), lease.TakeSlowestCall());
        Assert.Equal(TimeSpan.Zero, lease.TakeSlowestCall());
    }

    private sealed class FakeController : IInputController
    {
        public Action? OnCall { get; set; }

        public List<int> Zooms { get; } = [];

        public List<(int Dx, int Dy)> Moves { get; } = [];

        public List<(int Horizontal, int Vertical)> Scrolls { get; } = [];

        public List<string> Buttons { get; } = [];

        public bool FailNextButton { get; set; }

        public bool MoveBy(int dx, int dy)
        {
            OnCall?.Invoke();
            Moves.Add((dx, dy));
            return true;
        }

        public List<(int X, int Y)> Placements { get; } = [];

        public bool MoveToSucceeds { get; set; } = true;

        public bool MoveTo(int x, int y)
        {
            OnCall?.Invoke();
            Placements.Add((x, y));
            return MoveToSucceeds;
        }

        public bool Scroll(int horizontal, int vertical)
        {
            OnCall?.Invoke();
            Scrolls.Add((horizontal, vertical));
            return true;
        }

        public bool Zoom(int steps)
        {
            OnCall?.Invoke();
            Zooms.Add(steps);
            return true;
        }

        public List<string> Texts { get; } = [];

        public int Pastes { get; private set; }

        public TextInputOutcome Paste()
        {
            OnCall?.Invoke();
            Pastes++;
            return TextInputOutcome.Sent;
        }

        public TextInputOutcome TypeText(string chunk)
        {
            OnCall?.Invoke();
            Texts.Add(chunk);
            return TextInputOutcome.Sent;
        }

        public bool StartDrag(MouseButton button, double directionX, double directionY)
        {
            OnCall?.Invoke();
            Buttons.Add($"{button} DragStart");
            return true;
        }

        public TextInputOutcome Edit(int back, string chunk)
        {
            OnCall?.Invoke();
            Texts.Add(chunk);
            return TextInputOutcome.Sent;
        }

        public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held)
        {
            OnCall?.Invoke();
            return TextInputOutcome.Sent;
        }

        public bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked)
        {
            OnCall?.Invoke();
            return true;
        }

        public bool SetButton(MouseButton button, ButtonState state)
        {
            OnCall?.Invoke();
            if (FailNextButton)
            {
                FailNextButton = false;
                return false;
            }

            Buttons.Add($"{button} {state}");
            return true;
        }
    }
}
