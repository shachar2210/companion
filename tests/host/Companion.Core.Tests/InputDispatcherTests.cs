using Companion.Core.Input;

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
        first.ReleaseButtons();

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

        lease.ReleaseButtons();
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

    private sealed class FakeController : IInputController
    {
        public List<(int Dx, int Dy)> Moves { get; } = [];

        public List<(int Horizontal, int Vertical)> Scrolls { get; } = [];

        public List<string> Buttons { get; } = [];

        public bool FailNextButton { get; set; }

        public bool MoveBy(int dx, int dy)
        {
            Moves.Add((dx, dy));
            return true;
        }

        public bool Scroll(int horizontal, int vertical)
        {
            Scrolls.Add((horizontal, vertical));
            return true;
        }

        public bool SetButton(MouseButton button, ButtonState state)
        {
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
