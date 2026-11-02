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
        using var monitor = new HostStallMonitor(time, start: false);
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

public sealed class NetworkAdviceTests
{
    private static readonly NetworkProfile Public = new("Home", NetworkCategory.Public);
    private static readonly NetworkProfile Private = new("Home", NetworkCategory.Private);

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
