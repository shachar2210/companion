using Companion.Windows.Input;
using Companion.Windows.Networking;
using static Companion.Windows.Input.NativeMethods;

namespace Companion.Host.Tests;

public sealed class HostStallMonitorTests
{
    [Fact]
    public void Late_timer_ticks_are_recorded_as_stalls()
    {
        var time = new ManualTimeProvider();
        using var monitor = new HostStallMonitor(time, timer: false);
        var reported = new List<TimeSpan>();
        monitor.Stalled += reported.Add;
        var windowStart = time.GetTimestamp();

        time.Advance(HostStallMonitor.Period + TimeSpan.FromMilliseconds(10)); // Timer jitter: ignored.
        monitor.Tick(time.GetTimestamp());
        time.Advance(HostStallMonitor.Period + TimeSpan.FromMilliseconds(40)); // Recorded, below the console threshold.
        monitor.Tick(time.GetTimestamp());
        time.Advance(HostStallMonitor.Period + TimeSpan.FromMilliseconds(180)); // Recorded and reported.
        monitor.Tick(time.GetTimestamp());

        Assert.Equal([TimeSpan.FromMilliseconds(180)], reported);
        Assert.Equal(TimeSpan.FromMilliseconds(180), monitor.LongestStallSince(windowStart));
        Assert.Equal(TimeSpan.Zero, monitor.LongestStallSince(time.GetTimestamp() + 1));
    }

    [Fact]
    public void The_time_it_was_not_watching_never_counts_as_a_stall()
    {
        var time = new ManualTimeProvider();
        using var monitor = new HostStallMonitor(time, timer: false, watching: false);
        var reported = new List<TimeSpan>();
        monitor.Stalled += reported.Add;
        var start = time.GetTimestamp();

        // Nobody connected for an hour; a tick that was already on its way is ignored.
        time.Advance(TimeSpan.FromHours(1));
        monitor.Tick(time.GetTimestamp());
        Assert.Equal(TimeSpan.Zero, monitor.LongestStallSince(start));

        // A phone connects: the measurement starts now, not an hour ago.
        monitor.Watching = true;
        time.Advance(HostStallMonitor.Period);
        monitor.Tick(time.GetTimestamp());
        Assert.Empty(reported);
        Assert.Equal(TimeSpan.Zero, monitor.LongestStallSince(start));

        // A real stall while it watches is still found.
        time.Advance(HostStallMonitor.Period + TimeSpan.FromMilliseconds(150));
        monitor.Tick(time.GetTimestamp());
        Assert.Equal([TimeSpan.FromMilliseconds(150)], reported);

        // The phone leaves, and comes back much later: again no stall from the gap.
        monitor.Watching = false;
        time.Advance(TimeSpan.FromMinutes(10));
        monitor.Watching = true;
        time.Advance(HostStallMonitor.Period);
        monitor.Tick(time.GetTimestamp());
        Assert.Single(reported);
    }
}

public sealed class ZoomInputTests
{
    [Fact]
    public void Zoom_is_one_atomic_batch_of_ctrl_and_wheel_notches()
    {
        var inputs = Win32InputController.BuildZoom(2, ctrlAlreadyDown: false);

        Assert.Equal(4, inputs.Length);
        Assert.Equal((InputKeyboard, VirtualKeyControl, 0u), (inputs[0].Type, inputs[0].Data.Keyboard.VirtualKey, inputs[0].Data.Keyboard.Flags));
        Assert.All(inputs[1..3], i => Assert.Equal((InputMouse, MouseEventFWheel, (uint)WheelDelta), (i.Type, i.Data.Mouse.Flags, i.Data.Mouse.MouseData)));
        Assert.Equal((InputKeyboard, VirtualKeyControl, KeyEventFKeyUp), (inputs[3].Type, inputs[3].Data.Keyboard.VirtualKey, inputs[3].Data.Keyboard.Flags));
    }

    [Fact]
    public void Zooming_out_uses_backward_notches_and_leaves_a_held_ctrl_alone()
    {
        var inputs = Win32InputController.BuildZoom(-3, ctrlAlreadyDown: true);

        Assert.Equal(3, inputs.Length);
        Assert.All(inputs, i => Assert.Equal(unchecked((uint)-WheelDelta), i.Data.Mouse.MouseData));
    }
}

public sealed class DragPressPlannerTests
{
    private static readonly PressRecord Click = new(new ScreenPoint(500, 300), Tick: 10_000);

    private static (ScreenPoint Primary, ScreenPoint Alternate)? Plan(ScreenPoint cursor, long now, double dx, double dy, PressRecord? previous = null) =>
        DragPressPlanner.Plan(cursor, previous ?? Click, now, doubleClickTimeMs: 500, rectWidth: 4, rectHeight: 4, dx, dy);

    [Fact]
    public void A_horizontal_drag_right_after_a_click_presses_just_below_it()
    {
        var plan = Plan(new ScreenPoint(501, 300), now: 10_200, dx: 15, dy: 2);

        Assert.Equal((new ScreenPoint(501, 304), new ScreenPoint(501, 296)), plan);
        Assert.False(DragPressPlanner.IsInsideDoubleClickArea(plan!.Value.Primary, Click.At, 4, 4));
    }

    [Fact]
    public void A_vertical_drag_presses_beside_the_click_on_the_side_the_pointer_is_on()
    {
        Assert.Equal((new ScreenPoint(496, 299), new ScreenPoint(504, 299)), Plan(new ScreenPoint(499, 299), now: 10_100, dx: 1, dy: -20));
    }

    [Fact]
    public void The_users_double_click_time_decides_whether_a_nudge_is_needed()
    {
        // A slow double-click setting (900 ms) still counts a press 800 ms later; the default 500 ms would not.
        Assert.NotNull(DragPressPlanner.Plan(new ScreenPoint(500, 300), Click, 10_800, doubleClickTimeMs: 900, 4, 4, 10, 0));
        Assert.Null(DragPressPlanner.Plan(new ScreenPoint(500, 300), Click, 10_800, doubleClickTimeMs: 500, 4, 4, 10, 0));
        // Just past the setting, Windows may still see a double click (its timestamp lags ours): keep nudging.
        Assert.NotNull(DragPressPlanner.Plan(new ScreenPoint(500, 300), Click, 10_530, doubleClickTimeMs: 500, 4, 4, 10, 0));
    }

    [Fact]
    public void No_nudge_when_the_press_cannot_form_a_double_click()
    {
        Assert.Null(Plan(new ScreenPoint(500, 300), now: 10_551, dx: 10, dy: 0)); // Too late for a double click.
        Assert.Null(Plan(new ScreenPoint(503, 300), now: 10_100, dx: 10, dy: 0)); // Outside the 4 x 4 rectangle.
        Assert.Null(DragPressPlanner.Plan(new ScreenPoint(500, 300), null, 10_100, 500, 4, 4, 10, 0)); // No click before.
    }

    [Fact]
    public void A_larger_double_click_rectangle_gets_a_larger_step()
    {
        var plan = DragPressPlanner.Plan(new ScreenPoint(500, 300), Click, 10_100, 500, rectWidth: 10, rectHeight: 10, 10, 0);

        Assert.Equal(new ScreenPoint(500, 307), plan?.Primary);
    }
}

public sealed class NetworkAdviceTests
{
    private static readonly NetworkProfile Public = new("Home", NetworkCategory.Public, Guid.NewGuid());
    private static readonly NetworkProfile Private = new("Home", NetworkCategory.Private, Guid.NewGuid());

    [Fact]
    public void A_public_network_with_a_public_allow_rule_explains_why_it_works_and_the_exposure()
    {
        var lines = NetworkAdvice.Describe(Public, new FirewallRules(FirewallProfiles.Public, FirewallProfiles.None));

        var text = string.Join(" ", lines.Select(l => l.Text));
        Assert.Contains("allows Companion.Host on Public networks", text);
        Assert.Contains("cafés", text);
        Assert.DoesNotContain("block", text, StringComparison.OrdinalIgnoreCase);
        Assert.All(lines, l => Assert.True(l.IsWarning));
    }

    [Fact]
    public void A_blocking_rule_on_the_current_profile_is_reported_as_blocked()
    {
        var lines = NetworkAdvice.Describe(Public, new FirewallRules(FirewallProfiles.Private, FirewallProfiles.Public));

        Assert.Contains("BLOCKS", lines[0].Text);
    }

    [Fact]
    public void A_private_network_without_a_private_rule_says_windows_will_ask()
    {
        var lines = NetworkAdvice.Describe(Private, new FirewallRules(FirewallProfiles.Public, FirewallProfiles.None));

        Assert.Contains("Public networks only", lines[0].Text);
        Assert.Contains("allow Private", lines[1].Text);
    }

    [Fact]
    public void A_private_network_with_a_private_rule_is_a_plain_note()
    {
        var lines = NetworkAdvice.Describe(Private, new FirewallRules(FirewallProfiles.Private, FirewallProfiles.None));

        Assert.False(Assert.Single(lines).IsWarning);
    }

    [Fact]
    public void Unknown_profile_and_firewall_produce_no_advice()
    {
        Assert.Empty(NetworkAdvice.Describe(null, null));
    }
}
