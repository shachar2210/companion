using System.Net.WebSockets;
using System.Text.Json;
using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1 Screen Preview over real WSS sessions: who gets the feature, the owner's switch, open/capture/close, one capture
/// at a time, pictures in binary parts, and everything that stops a picture on its way. The screen is a fake: no test
/// reads this PC's real desktop.
/// </summary>
public sealed class ScreenPreviewTests : IDisposable
{
    private const string Name = "companion.test";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakeScreenCapture _screen = new();
    private readonly ScreenAccess _access = new(enabled: true);

    public ScreenPreviewTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _screen.Release();
        _tls.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task A_secure_session_gets_the_screen_feature_only_from_a_host_that_can_capture()
    {
        await using (var host = await StartAsync())
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.Contains("screen", Features(phone));
        }

        await using (var host = await StartAsync(capture: false))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.DoesNotContain("screen", Features(phone));
            Assert.Null(host.Server.ScreenPreview);

            // Asking anyway closes the session, like any feature it wasn't granted.
            await phone.SendAsync(new { v = 1, type = "screen.open" });
            Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        }
    }

    [Fact]
    public async Task The_development_transport_never_gets_the_screen_even_with_the_switch_on()
    {
        await using var host = await HostHarness.StartAsync(o => o with { ScreenCapture = _screen, ScreenAccess = _access });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Empty(Features(phone));
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Equal(0, _screen.Captures);
    }

    [Fact]
    public async Task With_the_switch_off_the_phone_hears_so_no_capture_is_made_and_nothing_shows_as_viewing()
    {
        _access.Enabled = false;
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendAsync(new { v = 1, type = "screen.open" });
        var state = await phone.ReceiveAsync();
        Assert.Equal("screen.state", state.GetProperty("type").GetString());
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, state.GetProperty("displays").GetArrayLength()); // Not even the displays while it is off.

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        AssertRefused(await phone.ReceiveAsync(), 1, "disabled");
        Assert.Equal(0, _screen.Captures);
        Assert.Null(host.Server.ScreenPreview!.Viewer);
    }

    [Fact]
    public async Task A_capture_needs_the_preview_open_first()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 3 });
        AssertRefused(await phone.ReceiveAsync(), 3, "not_open");
        Assert.Equal(0, _screen.Captures);
    }

    [Fact]
    public async Task A_picture_arrives_as_a_header_then_binary_parts_that_add_up_to_the_jpeg()
    {
        _screen.Jpeg = RandomBytes(100_000); // Four parts: 3 × 32 KB and the rest.
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync("Owner's iPhone");
        await using var _ = phone;

        var state = await OpenAsync(phone);
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(2, state.GetProperty("displays").GetArrayLength());
        Assert.Equal("Owner's iPhone", host.Server.ScreenPreview!.Viewer);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 7, display = 1 });
        var (frame, picture) = await ReceivePictureAsync(phone);
        Assert.Equal(7, frame.GetProperty("id").GetInt32());
        Assert.Equal(1, frame.GetProperty("display").GetInt32());
        Assert.Equal(1, _screen.LastDisplay);
        Assert.Equal("jpeg", frame.GetProperty("format").GetString());
        Assert.Equal((1280, 1024), (frame.GetProperty("width").GetInt32(), frame.GetProperty("height").GetInt32()));
        Assert.Equal(4, frame.GetProperty("parts").GetInt32());
        Assert.Equal(_screen.Jpeg, picture);

        // Closing the preview ends "viewing" on the PC; nothing is answered.
        await phone.SendAsync(new { v = 1, type = "screen.close" });
        await Eventually.TrueAsync(() => host.Server.ScreenPreview.Viewer is null, "the PC no longer shows the phone as viewing");
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Auto_Refresh_pictures_are_light_and_pictures_the_owner_asks_for_are_full_quality()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 }); // No quality: the light one.
        await ReceivePictureAsync(phone);
        Assert.Equal(ScreenCaptureLimits.Preview, _screen.LastLimits);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2, quality = "full" });
        await ReceivePictureAsync(phone);
        Assert.Equal(ScreenCaptureLimits.Full, _screen.LastLimits);
        Assert.Equal((3840, 90), (ScreenCaptureLimits.Full.MaxWidth, ScreenCaptureLimits.Full.Quality));
        Assert.Equal((1920, 80), (ScreenCaptureLimits.Preview.MaxWidth, ScreenCaptureLimits.Preview.Quality));
    }

    [Fact]
    public async Task A_full_picture_too_large_to_send_falls_back_to_the_light_one_once()
    {
        _screen.TooLargeFor = ScreenCaptureLimits.Full;
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1, quality = "full" });
        var (frame, _) = await ReceivePictureAsync(phone);
        Assert.Equal(1, frame.GetProperty("id").GetInt32());
        Assert.Equal(ScreenCaptureLimits.Preview, _screen.LastLimits);
        Assert.Equal(2, _screen.Captures);

        _screen.TooLargeFor = ScreenCaptureLimits.Preview; // Too large even then: said so, not retried again.
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        AssertRefused(await phone.ReceiveAsync(), 2, "too_large");
        Assert.Equal(3, _screen.Captures);
    }

    [Fact]
    public async Task Touchpad_motion_and_clicks_arrive_in_order_while_a_large_picture_is_being_sent()
    {
        _screen.Jpeg = RandomBytes(ScreenProtocol.MaxImageBytes - 1); // 128 parts.
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1, quality = "full" });
        var (frame, _) = await phone.ReceiveAnyAsync();
        Assert.Equal("screen.frame", frame!.Value.GetProperty("type").GetString());

        // The phone keeps moving and clicking while the parts stream in: every message is applied, in order.
        for (var i = 0; i < 20; i++)
        {
            await phone.MoveAsync(3, 1);
        }

        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await phone.PingAsync(7);
        var parts = 0;
        var pong = false;
        while (parts < 128 || !pong)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                parts++;
            }
            else if (message!.Value.GetProperty("type").GetString() == "pong")
            {
                pong = true;
            }
        }

        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up"), "the click arrived");
        var events = host.Input.Events;
        Assert.Equal(20, events.Count(e => e.StartsWith("move", StringComparison.Ordinal)));
        Assert.True(events.ToList().LastIndexOf("left down") < events.ToList().IndexOf("left up"));
    }

    [Fact]
    public async Task A_second_request_while_a_picture_is_on_its_way_is_busy_and_nothing_queues()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        AssertRefused(await phone.ReceiveAsync(), 2, "busy");

        _screen.Release();
        var (frame, _) = await ReceivePictureAsync(phone);
        Assert.Equal(1, frame.GetProperty("id").GetInt32());
        Assert.Equal(1, _screen.Captures);

        // Once answered, the next one is made.
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 3 });
        Assert.Equal(3, (await ReceivePictureAsync(phone)).Frame.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task The_touchpad_and_pongs_keep_working_while_a_picture_is_being_made()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // The capture never runs on the receive loop: input and heartbeats go on meanwhile.
        await phone.MoveAsync(5, 3);
        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await phone.PingAsync(42);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up"), "the click arrived while the capture was held");

        _screen.Release();
        Assert.Equal(1, (await ReceivePictureAsync(phone)).Frame.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Turning_the_switch_off_stops_a_picture_on_its_way_and_the_phone_hears_it_at_once()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 5 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        _access.Enabled = false; // The owner unticks Screen Preview on the PC.
        Assert.Null(host.Server.ScreenPreview!.Viewer);
        var state = await phone.ReceiveAsync();
        Assert.Equal("screen.state", state.GetProperty("type").GetString());
        Assert.False(state.GetProperty("enabled").GetBoolean());

        _screen.Release(); // The capture finishes, but nothing of it is sent.
        AssertRefused(await phone.ReceiveAsync(), 5, "disabled");

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 6 });
        AssertRefused(await phone.ReceiveAsync(), 6, "disabled");

        // Turned on again while the preview is still open: the phone hears it and may capture again.
        _access.Enabled = true;
        Assert.True((await phone.ReceiveAsync()).GetProperty("enabled").GetBoolean());
        Assert.NotNull(host.Server.ScreenPreview.Viewer);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 7 });
        Assert.Equal(7, (await ReceivePictureAsync(phone)).Frame.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Turning_the_switch_off_between_parts_ends_the_picture_with_a_refusal()
    {
        _screen.Jpeg = RandomBytes(ScreenProtocol.PartBytes * 6);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 9 });
        var (frame, _) = await phone.ReceiveAnyAsync();
        Assert.Equal("screen.frame", frame!.Value.GetProperty("type").GetString());
        _access.Enabled = false;

        // On loopback all six parts may already be in the socket when the switch turns off: then the picture is simply
        // complete. Otherwise it ends with a refusal instead of its remaining parts. Either way the phone hears the state,
        // and nothing follows. (ScreenPreviewSessionTests checks the stop between parts deterministically.)
        var parts = 0;
        string? refusal = null;
        var state = false;
        while (!state || (refusal is null && parts < 6))
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                Assert.Null(refusal); // No part after the refusal.
                parts++;
                continue;
            }

            switch (message!.Value.GetProperty("type").GetString())
            {
                case "screen.refused":
                    refusal = message.Value.GetProperty("error").GetString();
                    break;
                case "screen.state":
                    Assert.False(message.Value.GetProperty("enabled").GetBoolean());
                    state = true;
                    break;
            }
        }

        Assert.True(refusal == "disabled" ? parts < 6 : parts == 6, $"{parts} parts, refusal {refusal}");
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Closing_the_preview_stops_a_picture_on_its_way()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 11 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await phone.SendAsync(new { v = 1, type = "screen.close" });
        await Eventually.TrueAsync(() => host.Server.ScreenPreview!.Viewer is null, "closing ends viewing at once");

        _screen.Release();
        AssertRefused(await phone.ReceiveAsync(), 11, "stopped");
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 12 });
        AssertRefused(await phone.ReceiveAsync(), 12, "not_open");
    }

    [Fact]
    public async Task A_phone_that_drops_off_stops_viewing_and_a_new_session_starts_closed()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        await OpenAsync(phone);
        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var viewing = new List<bool>();
        host.Server.ScreenPreview!.ViewingChanged += (_, now) =>
        {
            lock (viewing)
            {
                viewing.Add(now);
            }
        };
        phone.Abort(); // Wi-Fi drops while the picture is being made.
        await Eventually.TrueAsync(() => host.Server.ScreenPreview.Viewer is null, "the PC stops showing the phone as viewing");
        _screen.Release();
        await phone.DisposeAsync();

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        Assert.Null(host.Server.ScreenPreview.Viewer); // A new session never inherits an open preview.
        await again.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        AssertRefused(await again.ReceiveAsync(), 2, "not_open");
        lock (viewing)
        {
            Assert.Equal([false], viewing);
        }
    }

    [Fact]
    public async Task Windows_refusals_reach_the_phone_as_codes()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        var id = 0;
        foreach (var (status, code) in new[] { (ScreenCaptureStatus.Locked, "locked"), (ScreenCaptureStatus.NoDisplay, "no_display"), (ScreenCaptureStatus.TooLarge, "too_large"), (ScreenCaptureStatus.Failed, "failed") })
        {
            _screen.Status = status;
            await phone.SendAsync(new { v = 1, type = "screen.capture", id = ++id });
            AssertRefused(await phone.ReceiveAsync(), id, code);
        }

        _screen.Status = null;
        _screen.Throws = true; // An unexpected error in the capture is a failure, never a lost session.
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = ++id });
        AssertRefused(await phone.ReceiveAsync(), id, "failed");
        Assert.Equal(WebSocketState.Open, phone.State);
    }

    [Fact]
    public async Task Flooding_capture_requests_closes_the_session_and_releases_its_buttons()
    {
        _screen.Hold();
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.ButtonAsync("left", "down");

        // Past the budget's burst (plus screen.open, which drew from it too): the session closes.
        for (var i = 1; i <= RateBudgets.Default.Screen.Burst + 2; i++)
        {
            await phone.SendAsync(new { v = 1, type = "screen.capture", id = i });
        }

        Assert.Equal(CloseCodes.RateLimited, await phone.ReceiveCloseAsync());
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left up"), "the held button is released");
        await Eventually.TrueAsync(() => host.Server.ScreenPreview!.Viewer is null, "the session's end stops viewing");
    }

    // ---- Pointing from the picture (M2.1): screen.point

    [Fact]
    public async Task A_tap_on_a_fresh_picture_puts_the_pointer_there_on_that_display_and_never_clicks()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1, display = 0 });
        await ReceivePictureAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.25 });
        AssertPointed(await phone.ReceiveAsync(), 1);

        // The second display sits left of and above the primary: negative desktop coordinates.
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2, display = 1 });
        await ReceivePictureAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 2, x = 0, y = 0 });
        AssertPointed(await phone.ReceiveAsync(), 2);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 2, x = 0.9999, y = 0.9999 });
        AssertPointed(await phone.ReceiveAsync(), 3);

        Assert.Equal(["moveto 960,270", "moveto -1280,-200", "moveto -1,823"], host.Input.Events);
    }

    [Fact]
    public async Task A_picture_older_than_the_limit_or_never_sent_is_refused_and_nothing_moves()
    {
        var clock = new ManualTimeProvider();
        await using var host = await HostHarness.StartAsync(
            o => o with { Tls = _tls, ScreenCapture = _screen, ScreenAccess = _access, IdleTimeout = TimeSpan.FromSeconds(60) }, time: clock);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 }); // No picture yet.
        AssertPointRefused(await phone.ReceiveAsync(), 1, "stale");

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 7, x = 0.5, y = 0.5 }); // Not a picture it sent.
        AssertPointRefused(await phone.ReceiveAsync(), 2, "stale");

        clock.Advance(ScreenProtocol.MaxPointAge); // Exactly at the limit: still fresh.
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 1, x = 0.5, y = 0.5 });
        AssertPointed(await phone.ReceiveAsync(), 3);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 4, frame = 1, x = 0.1, y = 0.1 });
        AssertPointRefused(await phone.ReceiveAsync(), 4, "stale");
        Assert.Equal(["moveto 960,540"], host.Input.Events);
    }

    [Fact]
    public async Task Only_the_last_few_pictures_can_be_pointed_at()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        for (var id = 1; id <= ScreenProtocol.RememberedPictures + 1; id++)
        {
            await phone.SendAsync(new { v = 1, type = "screen.capture", id });
            await ReceivePictureAsync(phone);
        }

        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 1, "stale");
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 2, x = 0.5, y = 0.5 });
        AssertPointed(await phone.ReceiveAsync(), 2);
    }

    [Fact]
    public async Task A_display_that_moved_or_changed_size_and_a_locked_PC_are_refused()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1, display = 1 });
        await ReceivePictureAsync(phone);

        // The owner rearranged the displays (or changed a resolution) after the picture.
        var original = _screen.Areas;
        _screen.Areas = [original[0], original[1] with { Left = 1920, Top = 0 }];
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 1, "display_changed");
        _screen.Areas = [original[0], original[1] with { Width = 1024, Height = 768 }];
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 2, "display_changed");
        _screen.Areas = [original[0]]; // Unplugged.
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 3, "display_changed");

        _screen.Areas = original;
        _screen.Locked = true;
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 4, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 4, "locked");

        _screen.Locked = false;
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 5, frame = 1, x = 0.5, y = 0.5 });
        AssertPointed(await phone.ReceiveAsync(), 5);
        Assert.Equal(["moveto -640,312"], host.Input.Events);
    }

    [Fact]
    public async Task The_switch_turning_off_or_the_preview_closing_ends_pointing_and_forgets_the_pictures()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);

        _access.Enabled = false;
        Assert.Equal("screen.state", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 1, "disabled");

        // On again: the picture seen before the owner withdrew it doesn't count any more.
        _access.Enabled = true;
        Assert.Equal("screen.state", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 2, "stale");

        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        await ReceivePictureAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.close" });
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 2, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 3, "not_open");

        await OpenAsync(phone); // Reopened: still nothing to point at until a new picture arrives.
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 4, frame = 2, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 4, "stale");
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task A_new_session_cannot_point_at_a_picture_from_before_the_disconnection()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);
        await phone.DisposeAsync();

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        await OpenAsync(again);
        await again.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await again.ReceiveAsync(), 1, "stale");
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Pointing_while_a_button_is_held_is_refused_so_nothing_is_dragged()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);

        await phone.ButtonAsync("left", "down"); // Drag lock on the touchpad.
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 1, "button_held");
        await phone.ButtonAsync("left", "up");
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 1, x = 0.5, y = 0.5 });
        AssertPointed(await phone.ReceiveAsync(), 2);
        Assert.Equal(["left down", "left up", "moveto 960,540"], host.Input.Events);
    }

    [Fact]
    public async Task Pointing_takes_its_place_in_order_with_the_touchpad_even_while_a_picture_is_on_its_way()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);

        // Auto Refresh's next picture is being made (held); the owner points at the one on screen, then clicks.
        _screen.Hold();
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        await _screen.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await phone.MoveAsync(3, 0);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.75, y = 0.5 });
        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        AssertPointed(await phone.ReceiveAsync(), 1); // Answered at once: pointing never waits for a picture.
        await Eventually.TrueAsync(() => host.Input.Events.Count == 4, "the click after the pointing");
        Assert.Equal(["move 3,0", "moveto 1440,540", "left down", "left up"], host.Input.Events);

        _screen.Release();
        Assert.Equal(2, (await ReceivePictureAsync(phone)).Frame.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Windows_refusing_the_move_is_reported_as_failed()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);
        host.Input.NextMoveToSucceeds = false;
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        AssertPointRefused(await phone.ReceiveAsync(), 1, "failed");
    }

    [Theory]
    [InlineData(1.0, 0.5)]
    [InlineData(-0.1, 0.5)]
    [InlineData(0.5, 2)]
    public async Task A_point_outside_the_picture_is_a_protocol_error(double x, double y)
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x, y });
        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Pointing_needs_the_screen_feature()
    {
        await using var host = await HostHarness.StartAsync(o => o with { ScreenCapture = _screen, ScreenAccess = _access }); // Development transport.
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5 });
        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    private static void AssertPointed(JsonElement message, int id)
    {
        Assert.Equal("screen.pointed", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
    }

    private static void AssertPointRefused(JsonElement message, int id, string error)
    {
        Assert.Equal("screen.point_refused", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
        Assert.Equal(error, message.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_binary_message_from_the_phone_still_closes_the_session()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendBinaryAsync([1, 2, 3]);
        Assert.Equal((int)WebSocketCloseStatus.InvalidMessageType, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public void The_dry_run_shows_a_numbered_test_pattern_never_the_real_screen_and_scales_to_the_limits()
    {
        var capture = new DryRunScreenCapture(TimeProvider.System);
        Assert.Equal([new DisplayInfo(1920, 1080, true), new DisplayInfo(2560, 1440, false)], capture.ListDisplays());

        var full = capture.Capture(0, ScreenCaptureLimits.Default);
        Assert.Equal(ScreenCaptureStatus.Captured, full.Status);
        Assert.Equal((1920, 1080, 0), (full.Width, full.Height, full.Display));
        Assert.Equal([0xFF, 0xD8], full.Image![..2]); // A JPEG.

        var scaled = capture.Capture(1, ScreenCaptureLimits.Default with { MaxWidth = 640, MaxHeight = 640 });
        Assert.Equal((640, 360, 1), (scaled.Width, scaled.Height, scaled.Display)); // The aspect ratio is kept.

        // Display 2 is larger than Auto Refresh's limit: a full picture keeps its native size, a preview doesn't.
        Assert.Equal((2560, 1440), (capture.Capture(1, ScreenCaptureLimits.Full).Width, capture.Capture(1, ScreenCaptureLimits.Full).Height));
        Assert.Equal((1920, 1080), (capture.Capture(1, ScreenCaptureLimits.Preview).Width, capture.Capture(1, ScreenCaptureLimits.Preview).Height));

        var gone = capture.Capture(5, ScreenCaptureLimits.Default); // A display that went away: the primary one.
        Assert.Equal(0, gone.Display);
        Assert.NotEqual(full.Image, gone.Image); // Each picture is new (numbered).
        Assert.Equal(ScreenCaptureStatus.TooLarge, capture.Capture(0, ScreenCaptureLimits.Default with { MaxBytes = 100 }).Status);
    }

    private Task<HostHarness> StartAsync(bool capture = true) =>
        HostHarness.StartAsync(o => o with
        {
            Tls = _tls,
            ScreenCapture = capture ? _screen : null,
            ScreenAccess = _access,
        });

    private static async Task<JsonElement> OpenAsync(PhoneClient phone)
    {
        await phone.SendAsync(new { v = 1, type = "screen.open" });
        var state = await phone.ReceiveAsync();
        Assert.Equal("screen.state", state.GetProperty("type").GetString());
        return state;
    }

    /// <summary>A <c>screen.frame</c> and exactly its parts (skipping pongs), joined.</summary>
    private static async Task<(JsonElement Frame, byte[] Picture)> ReceivePictureAsync(PhoneClient phone)
    {
        JsonElement frame;
        while (true)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            Assert.Null(binary); // No part before its header.
            if (message!.Value.GetProperty("type").GetString() == "screen.frame")
            {
                frame = message.Value;
                break;
            }
        }

        using var picture = new MemoryStream();
        for (var received = 0; received < frame.GetProperty("parts").GetInt32();)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is null)
            {
                Assert.NotEqual("screen.refused", message!.Value.GetProperty("type").GetString());
                continue;
            }

            Assert.InRange(binary.Length, 1, ScreenProtocol.PartBytes);
            picture.Write(binary);
            received++;
        }

        Assert.Equal(frame.GetProperty("bytes").GetInt32(), picture.Length);
        return (frame, picture.ToArray());
    }

    private static void AssertRefused(JsonElement message, int id, string error)
    {
        Assert.Equal("screen.refused", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
        Assert.Equal(error, message.GetProperty("error").GetString());
    }

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static IEnumerable<string?> Features(PhoneClient phone) => phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());
}

/// <summary>
/// A screen for tests (M2.1): two pretend displays and a picture of given bytes. <see cref="Hold"/> keeps the next
/// capture waiting until <see cref="Release"/>, like a slow capture, so tests can act while a picture is on its way.
/// </summary>
internal sealed class FakeScreenCapture : IScreenCapture
{
    private static readonly DisplayInfo[] Displays = [new(1920, 1080, true), new(1280, 1024, false)];
    private readonly ManualResetEventSlim _go = new(true);

    /// <summary>Where the displays are now (M2.1, pointing): the second one left of and above the primary.</summary>
    public DisplayArea[] Areas { get; set; } = [new(0, 0, 1920, 1080), new(-1280, -200, 1280, 1024)];

    /// <summary>The PC is locked: no areas, so nothing may point.</summary>
    public bool Locked { get; set; }

    public IReadOnlyList<DisplayArea>? CurrentAreas() => Locked ? null : Areas;

    /// <summary>The windows now (M2.2, clicks): one large window on the primary display by default.</summary>
    public DesktopWindow[] Windows { get; set; } = [new(0x10, 0, 0, 1900, 1000)];

    public IReadOnlyList<DesktopWindow> CurrentWindows() => Windows;
    private int _captures;

    public byte[] Jpeg { get; set; } = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];

    /// <summary>When set, captures report this instead of a picture.</summary>
    public ScreenCaptureStatus? Status { get; set; }

    public bool Throws { get; set; }

    public int Captures => Volatile.Read(ref _captures);

    public int LastDisplay { get; private set; } = -1;

    public ScreenCaptureLimits? LastLimits { get; private set; }

    /// <summary>Captures with exactly these limits report <see cref="ScreenCaptureStatus.TooLarge"/>.</summary>
    public ScreenCaptureLimits? TooLargeFor { get; set; }

    /// <summary>Completed when a held capture has started (and waits).</summary>
    public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Hold()
    {
        Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _go.Reset();
    }

    public void Release() => _go.Set();

    public IReadOnlyList<DisplayInfo> ListDisplays() => Displays;

    public ScreenCaptureResult Capture(int display, ScreenCaptureLimits limits)
    {
        Started.TrySetResult();
        Assert.True(_go.Wait(TimeSpan.FromSeconds(10)), "a held capture was never released");
        Interlocked.Increment(ref _captures);
        LastDisplay = display;
        LastLimits = limits;
        if (limits == TooLargeFor)
        {
            return ScreenCaptureResult.Of(ScreenCaptureStatus.TooLarge, Displays);
        }

        if (Throws)
        {
            throw new InvalidOperationException("the fake screen failed");
        }

        if (Status is { } status)
        {
            return ScreenCaptureResult.Of(status, Displays);
        }

        var index = display < Displays.Length ? display : 0;
        return new ScreenCaptureResult(ScreenCaptureStatus.Captured, Jpeg, Displays[index].Width, Displays[index].Height, index, Displays) { Area = Areas[index], Windows = Windows };
    }
}
