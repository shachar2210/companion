using System.Net.WebSockets;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>End-to-end over a real WebSocket: pairing, authentication, input, and the release guarantees.</summary>
public sealed class SessionTests
{
    [Fact]
    public async Task Approved_pairing_lets_the_phone_move_click_and_scroll()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(12.4, -3.7);
        await phone.MoveAsync(0.6, 0.7);
        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await phone.ScrollAsync(0, 120);

        // 12.4 -> 12 (0.4 carried), -3.7 -> -3 (-0.7 carried); the carried remainders complete the next move.
        await Eventually.TrueAsync(() => host.Input.Events.Count == 5, "all input arrived");
        Assert.Equal(["move 12,-3", "move 1,0", "left down", "left up", "scroll 0,120"], host.Input.Events);
    }

    [Fact]
    public async Task Pinch_zoom_steps_reach_the_controller_after_earlier_motion()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(4, 0);
        await phone.ZoomAsync(2);
        await phone.ZoomAsync(-1);

        await Eventually.TrueAsync(() => host.Input.Events.Count == 3, "the zoom steps arrived");
        Assert.Equal(["move 4,0", "zoom 2", "zoom -1"], host.Input.Events);
    }

    [Fact]
    public async Task A_gesture_drag_presses_moves_and_is_released_by_a_dropped_connection()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();

        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await phone.DragStartAsync(12, 0);
        await phone.MoveAsync(12, 0);
        await Eventually.TrueAsync(() => host.Input.Events.Contains("move 12,0"), "the drag motion arrived");
        phone.Abort();

        await Eventually.TrueAsync(() => host.Input.Events.Count == 5, "the drag was released");
        Assert.Equal(["left down", "left up", "left drag-start", "move 12,0", "left up"], host.Input.Events);
    }

    [Fact]
    public async Task Pongs_carry_host_timing_for_diagnostics()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.PingAsync(1);
        var first = await phone.ReceiveAsync();
        await Task.Delay(120, TestContext.Current.CancellationToken);
        await phone.PingAsync(2);
        var second = await phone.ReceiveAsync();

        Assert.True(first.GetProperty("sentAt").GetDouble() >= first.GetProperty("receivedAt").GetDouble());
        Assert.True(second.GetProperty("receivedAt").GetDouble() - first.GetProperty("receivedAt").GetDouble() >= 100);
        Assert.True(second.GetProperty("maxGapMs").GetDouble() >= 100, "the silence between the two pings is reported");
        Assert.True(second.GetProperty("maxStallMs").GetDouble() >= 0);
        Assert.Equal(0, second.GetProperty("maxInputMs").GetDouble());
    }

    [Fact]
    public async Task Pairing_denied_on_the_PC_closes_with_PairingDenied_and_trusts_nothing()
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = host.Server.Pairing.IssueTicket().Token, deviceName = "Intruder" });
        await phone.ReceiveAsync();

        Assert.Single(host.Server.Pairing.PendingAttempts).Deny();

        Assert.Equal(CloseCodes.PairingDenied, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Server.Devices.List());
    }

    [Fact]
    public async Task Pairing_that_is_not_approved_in_time_closes_with_PairingTimeout()
    {
        await using var host = await HostHarness.StartAsync(o => o with { ApprovalTimeout = TimeSpan.FromMilliseconds(300) });
        await using var phone = await host.ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = host.Server.Pairing.IssueTicket().Token, deviceName = "Phone" });
        await phone.ReceiveAsync();

        Assert.Equal(CloseCodes.PairingTimeout, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_pairing_token_works_only_once()
    {
        await using var host = await HostHarness.StartAsync();
        var token = host.Server.Pairing.IssueTicket().Token;

        await using var first = await host.ConnectAsync();
        await first.SendAsync(new { v = 1, type = "pair.request", token, deviceName = "Phone" });
        await first.ReceiveAsync();

        await using var second = await host.ConnectAsync();
        await second.SendAsync(new { v = 1, type = "pair.request", token, deviceName = "Phone" });
        Assert.Equal(CloseCodes.PairingInvalid, await second.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_paired_phone_reconnects_with_its_credential_but_not_with_a_wrong_secret()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        await phone.DisposeAsync();

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        await again.MoveAsync(5, 0);
        await Eventually.TrueAsync(() => host.Input.Events.Contains("move 5,0"), "the reconnected phone controls input");

        await using var forged = await host.ConnectAsync();
        await forged.SendAsync(new { v = 1, type = "auth.request", deviceId, secret = secret[..^4] + "AAAA" });
        Assert.Equal(CloseCodes.AuthFailed, await forged.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_dropped_connection_releases_held_buttons()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("right", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("right down"), "buttons are held");

        phone.Abort();

        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up") && host.Input.Events.Contains("right up"), "buttons are released");
        Assert.False(host.Server.Input.AnyButtonHeld);
    }

    [Fact]
    public async Task A_silent_connection_is_dropped_after_the_idle_timeout_and_its_buttons_released()
    {
        await using var host = await HostHarness.StartAsync(o => o with { IdleTimeout = TimeSpan.FromMilliseconds(400) });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ButtonAsync("left", "down");

        Assert.Null(await phone.ReceiveCloseAsync()); // Aborted: a dead peer cannot complete a close handshake.
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up"), "the held button is released");
        Assert.Equal(["left down", "left up"], host.Input.Events);
    }

    [Fact]
    public async Task Pings_keep_a_connection_alive_and_echo_the_timestamp()
    {
        await using var host = await HostHarness.StartAsync(o => o with { IdleTimeout = TimeSpan.FromMilliseconds(400) });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        for (var i = 0; i < 6; i++)
        {
            await phone.PingAsync(1000.5 + i);
            var pong = await phone.ReceiveAsync();
            Assert.Equal("pong", pong.GetProperty("type").GetString());
            Assert.Equal(1000.5 + i, pong.GetProperty("t").GetDouble());
            await Task.Delay(150, TestContext.Current.CancellationToken);
        }

        Assert.Equal(WebSocketState.Open, phone.State);
    }

    [Fact]
    public async Task A_new_session_replaces_the_old_one_and_releases_the_old_ones_buttons()
    {
        await using var host = await HostHarness.StartAsync();
        var (first, deviceId, secret) = await host.PairAsync();
        await using var _ = first;
        await first.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the first phone holds the button");

        await using var second = await host.AuthenticateAsync(deviceId, secret);

        Assert.Equal(CloseCodes.SessionReplaced, await first.ReceiveCloseAsync());
        Assert.Equal(["left down", "left up"], host.Input.Events);
        await second.MoveAsync(3, 3);
        await Eventually.TrueAsync(() => host.Input.Events.Contains("move 3,3"), "the new session controls input");
    }

    [Fact]
    public async Task Revoking_all_devices_disconnects_and_invalidates_credentials()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        await using var _ = phone;
        await phone.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the button is held");

        Assert.Single(host.Server.RevokeAllDevices().Removed);

        Assert.Equal(CloseCodes.Revoked, await phone.ReceiveCloseAsync());
        Assert.Contains("left up", host.Input.Events);
        await using var again = await host.ConnectAsync();
        await again.SendAsync(new { v = 1, type = "auth.request", deviceId, secret });
        Assert.Equal(CloseCodes.Revoked, await again.ReceiveCloseAsync()); // M1.4: told "revoked", still refused.
    }

    [Fact]
    public async Task Stopping_the_host_closes_sessions_and_releases_buttons()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ButtonAsync("middle", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("middle down"), "the button is held");

        var closed = phone.ReceiveCloseAsync();
        await host.Server.StopAsync();

        Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await closed);
        Assert.Contains("middle up", host.Input.Events);
    }

    [Fact]
    public async Task Flooded_motion_is_dropped_without_affecting_buttons()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Budgets = RateBudgets.Default with { Motion = new(20, 1) } });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        for (var i = 0; i < 50; i++)
        {
            await phone.MoveAsync(1, 0);
        }

        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await phone.PingAsync(1);

        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString()); // Still connected.
        var events = host.Input.Events;
        Assert.Equal(20, events.Count(e => e.StartsWith("move", StringComparison.Ordinal)));
        Assert.Equal(["left down", "left up"], events.Where(e => !e.StartsWith("move", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Flooded_control_messages_close_the_session_and_release_buttons()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Budgets = RateBudgets.Default with { Control = new(10, 1) } });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        for (var i = 0; i < 50 && phone.State == WebSocketState.Open; i++)
        {
            await phone.ButtonAsync("left", i % 2 == 0 ? "down" : "up");
        }

        Assert.Equal(CloseCodes.RateLimited, await phone.ReceiveCloseAsync());
        await Eventually.TrueAsync(() => !host.Server.Input.AnyButtonHeld, "no button is left held");
    }
}
