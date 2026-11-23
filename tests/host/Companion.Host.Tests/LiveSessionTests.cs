using System.Diagnostics;
using System.Text.Json;
using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.2 Live video over real WSS sessions, with a fake live source (no screen, no encoder): who may start it, flow
/// control (never more than a few frames unacknowledged, no queue), every way it stops (and lets go of the stream), the
/// locked PC, key frames, still pictures and live frames never interleaving, input staying responsive during heavy video,
/// and clicks from live and still pictures with their safety checks.
/// </summary>
public sealed class LiveSessionTests : IDisposable
{
    private const string Name = "companion.test";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakeScreenCapture _screen = new();
    private readonly FakeLiveVideo _live = new();
    private readonly ScreenAccess _access = new(enabled: true);

    public LiveSessionTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _screen.Release();
        _tls.Dispose();
        _files.Dispose();
    }

    private Task<HostHarness> StartAsync(TimeProvider? time = null, bool live = true) =>
        HostHarness.StartAsync(
            o => o with { Tls = _tls, ScreenCapture = _screen, ScreenAccess = _access, LiveVideo = live ? _live : null, IdleTimeout = TimeSpan.FromSeconds(30) },
            time: time);

    [Fact]
    public async Task Live_starts_only_with_the_preview_open_the_switch_on_and_a_live_source()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendAsync(new { v = 1, type = "live.start" });
        AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "not_open");

        await OpenAsync(phone);
        _access.Enabled = false;
        await NextOfTypeAsync(phone, "screen.state");
        await phone.SendAsync(new { v = 1, type = "live.start" });
        AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "disabled");
        _access.Enabled = true;
        await NextOfTypeAsync(phone, "screen.state");

        _live.Unavailable = "no encoder";
        await phone.SendAsync(new { v = 1, type = "live.start" });
        AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "unavailable");
        Assert.Equal(0, _live.Opens);
    }

    [Fact]
    public async Task Frames_flow_one_access_unit_each_and_never_more_than_a_few_wait_unacknowledged()
    {
        _live.FrameBytes = 70_000; // Three parts.
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);

        await phone.SendAsync(new { v = 1, type = "live.start", quality = "1080p", display = 1 });
        var running = await NextOfTypeAsync(phone, "live.state");
        AssertState(running, "running", null);
        Assert.Equal((1280, 720, 1, "1080p"), (running.GetProperty("width").GetInt32(), running.GetProperty("height").GetInt32(), running.GetProperty("display").GetInt32(), running.GetProperty("quality").GetString()));

        // Unacknowledged: exactly MaxInFlight frames, then nothing more however long the phone takes.
        var frames = new List<(JsonElement Header, byte[] Data)>();
        for (var i = 0; i < LiveProtocol.MaxInFlight; i++)
        {
            frames.Add(await ReceiveLiveFrameAsync(phone));
        }

        Assert.True(frames[0].Header.GetProperty("key").GetBoolean(), "the first frame is a key frame");
        Assert.All(frames, f => Assert.Equal(70_000, f.Data.Length));
        Assert.Equal([1, 2, 3], frames.Select(f => f.Header.GetProperty("seq").GetInt32()));
        var opensBefore = _live.NextCalls;
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Equal(opensBefore, _live.NextCalls); // Not even captured: no frame waits anywhere.

        // Acknowledged: the next one comes, fresh.
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = 3 });
        var next = await ReceiveLiveFrameAsync(phone);
        Assert.Equal(4, next.Header.GetProperty("seq").GetInt32());
        Assert.False(next.Header.GetProperty("key").GetBoolean());
    }

    [Fact]
    public async Task On_a_still_desktop_one_settle_frame_follows_the_last_change_then_nothing()
    {
        // Some hardware decoders (an iPad at 720p) hand a frame over only when the next one arrives: a still desktop's
        // only key frame would never show. One small repeat of the picture a moment later pushes it out; no more after.
        _live.Still = true;
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var key = await ReceiveLiveFrameAsync(phone);
        Assert.True(key.Header.GetProperty("key").GetBoolean());
        var watch = Stopwatch.StartNew();
        var settle = await ReceiveLiveFrameAsync(phone); // Even unacknowledged: well within the 3 frames in flight.
        Assert.False(settle.Header.GetProperty("key").GetBoolean());
        Assert.InRange(watch.ElapsedMilliseconds, 50, 1000);
        Assert.Equal(1, _live.Repeats);

        await phone.SendAsync(new { v = 1, type = "live.ack", seq = settle.Header.GetProperty("seq").GetInt32() });
        await Task.Delay(600, TestContext.Current.CancellationToken);
        Assert.Equal(1, _live.Repeats); // Still nothing changing: nothing more is sent.
    }

    [Fact]
    public async Task A_frame_larger_than_the_phone_accepts_is_never_sent_and_a_key_frame_follows()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var first = await ReceiveLiveFrameAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = first.Header.GetProperty("seq").GetInt32() });

        _live.FrameBytes = ScreenProtocol.MaxImageBytes + 1;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        _live.FrameBytes = 2_000;
        // The session survives, nothing oversized arrives, and the stream goes on from a key frame.
        while (true)
        {
            var next = await ReceiveLiveFrameAsync(phone);
            Assert.True(next.Header.GetProperty("bytes").GetInt32() <= ScreenProtocol.MaxImageBytes);
            await phone.SendAsync(new { v = 1, type = "live.ack", seq = next.Header.GetProperty("seq").GetInt32() });
            if (next.Header.GetProperty("key").GetBoolean())
            {
                break;
            }
        }
    }

    [Fact]
    public async Task A_key_frame_comes_when_the_phone_asks_for_one()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var first = await ReceiveLiveFrameAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = first.Header.GetProperty("seq").GetInt32() });
        var second = await ReceiveLiveFrameAsync(phone);
        Assert.False(second.Header.GetProperty("key").GetBoolean());

        await phone.SendAsync(new { v = 1, type = "live.key" });
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = second.Header.GetProperty("seq").GetInt32() });
        (JsonElement Header, byte[] Data) frame;
        do
        {
            frame = await ReceiveLiveFrameAsync(phone);
            await phone.SendAsync(new { v = 1, type = "live.ack", seq = frame.Header.GetProperty("seq").GetInt32() });
        }
        while (!frame.Header.GetProperty("key").GetBoolean() && frame.Header.GetProperty("seq").GetInt32() < 10);

        Assert.True(frame.Header.GetProperty("key").GetBoolean());
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("close")]
    [InlineData("switch")]
    [InlineData("disconnect")]
    [InlineData("revoke")] // The owner forgets the device on the PC.
    [InlineData("replace")] // The same phone connects again (a new session takes control).
    public async Task Every_way_Live_ends_stops_capturing_and_lets_go_of_the_stream(string how)
    {
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        PhoneClient? replacement = null;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        await ReceiveLiveFrameAsync(phone);
        Assert.Equal(1, _live.Opens);

        switch (how)
        {
            case "stop":
                await phone.SendAsync(new { v = 1, type = "live.stop" });
                AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "stopped");
                break;
            case "close":
                await phone.SendAsync(new { v = 1, type = "screen.close" });
                break;
            case "switch":
                _access.Enabled = false;
                break;
            case "disconnect":
                await phone.DisposeAsync();
                break;
            case "revoke":
                host.Server.RevokeDevice(deviceId);
                break;
            case "replace":
                replacement = await host.AuthenticateAsync(deviceId, secret);
                break;
        }

        await Eventually.TrueAsync(() => _live.Disposals == 1, "the stream let go");
        if (how != "stop")
        {
            // Nobody is shown as viewing any more (live.stop alone leaves the preview open: pictures go on).
            await Eventually.TrueAsync(() => host.Server.ScreenPreview!.Viewer is null, "the PC to stop showing the phone as viewing");
        }
        var calls = _live.NextCalls;
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(calls, _live.NextCalls); // Nothing captured any more.
        Assert.Equal(1, _live.Opens);
        if (how == "switch")
        {
            var state = await NextOfTypeAsync(phone, "live.state");
            AssertState(state, "stopped", "disabled");
        }

        if (how != "disconnect")
        {
            await phone.DisposeAsync();
        }

        if (replacement is not null)
        {
            // The new session inherits nothing: Live needs the preview opened again.
            await replacement.SendAsync(new { v = 1, type = "live.start" });
            AssertState(await NextOfTypeAsync(replacement, "live.state"), "stopped", "not_open");
            Assert.Equal(1, _live.Opens);
            await replacement.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_host_stopping_while_Live_streams_ends_it_cleanly_without_bringing_the_app_down()
    {
        // Quit, or a restart after a network change, while a phone watches Live: the loop must end quietly. (It once
        // released a lock the stopped host had already disposed, and that exception on its own thread ended the process.)
        var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var frame = await ReceiveLiveFrameAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = frame.Header.GetProperty("seq").GetInt32() });
        await host.DisposeAsync();
        await Eventually.TrueAsync(() => _live.Disposals == 1, "the stream let go when the host stopped");
        await Task.Delay(500, TestContext.Current.CancellationToken); // Still here: nothing escaped the live thread.
        await phone.DisposeAsync();
    }

    [Fact]
    public async Task A_locked_PC_pauses_Live_without_capturing_and_it_resumes_with_a_key_frame()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var first = await ReceiveLiveFrameAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.ack", seq = first.Header.GetProperty("seq").GetInt32() });

        _screen.Locked = true;
        _live.Locked = true;
        AssertState(await NextOfTypeAsync(phone, "live.state"), "paused", "locked");
        await Eventually.TrueAsync(() => _live.Disposals == 1, "nothing held while locked");

        _screen.Locked = false;
        _live.Locked = false;
        AssertState(await NextOfTypeAsync(phone, "live.state"), "running", null);
        var resumed = await ReceiveLiveFrameAsync(phone);
        Assert.True(resumed.Header.GetProperty("key").GetBoolean());
        Assert.Equal(2, _live.Opens);
    }

    [Fact]
    public async Task A_failure_stops_Live_and_says_so_and_it_can_start_again()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        _live.OpenFailure = LiveProtocol.Reasons.Busy;
        await phone.SendAsync(new { v = 1, type = "live.start" });
        AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "busy");

        _live.OpenFailure = null;
        await phone.SendAsync(new { v = 1, type = "live.start" });
        AssertState(await NextOfTypeAsync(phone, "live.state"), "running", null);
        await ReceiveLiveFrameAsync(phone);
        _live.FailNext = true;
        AssertState(await NextOfTypeAsync(phone, "live.state"), "stopped", "failed");
        await Eventually.TrueAsync(() => _live.Disposals == 1, "the failed stream let go");
    }

    [Fact]
    public async Task A_still_picture_and_live_frames_never_interleave_their_parts()
    {
        _live.FrameBytes = 100_000;
        _screen.Jpeg = new byte[200_000];
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1, quality = "full" });

        // Read everything for a while, acknowledging live frames, and check each header's parts follow it unbroken.
        var expecting = 0;
        string? owner = null;
        var pictures = 0;
        var liveFrames = 0;
        var watch = Stopwatch.StartNew();
        while ((pictures == 0 || liveFrames < 6) && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                Assert.True(expecting > 0, "a binary part without a header before it");
                expecting--;
                if (expecting == 0 && owner == "screen.frame")
                {
                    pictures++;
                }

                continue;
            }

            var type = message!.Value.GetProperty("type").GetString();
            if (type is "screen.frame" or "live.frame")
            {
                Assert.Equal(0, expecting); // A new header only once the previous one's parts are all in.
                owner = type;
                expecting = message.Value.GetProperty("parts").GetInt32();
                if (type == "live.frame")
                {
                    liveFrames++;
                    await phone.SendAsync(new { v = 1, type = "live.ack", seq = message.Value.GetProperty("seq").GetInt32() });
                }
            }
        }

        Assert.Equal(1, pictures);
        Assert.True(liveFrames >= 6);
    }

    [Fact]
    public async Task The_touchpad_and_pings_stay_quick_and_in_order_during_heavy_live_video()
    {
        _live.FrameBytes = 250_000; // About 60 Mbit/s at 30 a second: far more than Wi-Fi would carry.
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");

        // Ack everything as it comes while sending pointer motion and pings.
        var pongs = new List<double>();
        var clock = Stopwatch.StartNew();
        var receiving = Task.Run(
            async () =>
        {
            while (pongs.Count < 20)
            {
                var (message, _) = await phone.ReceiveAnyAsync();
                if (message is not { } m)
                {
                    continue;
                }

                var type = m.GetProperty("type").GetString();
                if (type == "live.frame")
                {
                    await phone.SendAsync(new { v = 1, type = "live.ack", seq = m.GetProperty("seq").GetInt32() });
                }
                else if (type == "pong")
                {
                    pongs.Add(clock.Elapsed.TotalMilliseconds - m.GetProperty("t").GetDouble());
                }
            }
        },
            TestContext.Current.CancellationToken);

        for (var i = 0; i < 20; i++)
        {
            await phone.MoveAsync(1, 0);
            await phone.PingAsync(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        await receiving.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Eventually.TrueAsync(() => host.Input.Events.Count(e => e == "move 1,0") == 20, "every move applied");
        Assert.True(_live.NextCalls >= 5, "frames were flowing");
        // Pongs waited behind at most a part or two of a live frame, never a whole frame or queue (loopback).
        Assert.True(pongs.Order().ElementAt(pongs.Count / 2) < 100, $"median pong {pongs.Order().ElementAt(pongs.Count / 2):F1} ms");
    }

    // ---- Clicking from pictures (M2.2)

    [Fact]
    public async Task A_tap_on_a_live_frame_clicks_exactly_there_on_that_display()
    {
        _screen.Windows = [new(0x20, -1280, -200, 0, 824)];
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        _live.ContentChanges = false; // A still desktop: the frame stays current.
        await phone.SendAsync(new { v = 1, type = "live.start", display = 1 });
        await NextOfTypeAsync(phone, "live.state");
        var frame = await ReceiveLiveFrameAsync(phone);
        var seq = frame.Header.GetProperty("seq").GetInt32();

        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, live = seq, x = 0.5, y = 0.5, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
        Assert.Equal(["moveto -640,312", "left down", "left up"], host.Input.Events);
    }

    [Fact]
    public async Task A_click_is_refused_when_another_window_is_under_the_point_now_or_the_frame_is_long_stale()
    {
        var clock = new ManualTimeProvider();
        await using var host = await StartAsync(clock);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var first = await ReceiveLiveFrameAsync(phone);
        var seq = first.Header.GetProperty("seq").GetInt32();

        // A dialog opened over the spot after the frame: nothing clicked.
        _screen.Windows = [new(0x99, 800, 400, 1200, 700), new(0x10, 0, 0, 1900, 1000)];
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, live = seq, x = 0.5, y = 0.5, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "changed");
        // Pointing (no click) there is still fine: it presses nothing.
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, live = seq, x = 0.5, y = 0.5 });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
        Assert.DoesNotContain(host.Input.Events, e => e.StartsWith("left", StringComparison.Ordinal));

        // The desktop changed (a newer frame) and the grace passed: the old frame no longer counts.
        _screen.Windows = [new(0x10, 0, 0, 1900, 1000)];
        await phone.SendAsync(new { v = 1, type = "live.ack", seq });
        await ReceiveLiveFrameAsync(phone); // ContentChanges: supersedes the first.
        clock.Advance(LiveProtocol.SupersededGrace + TimeSpan.FromMilliseconds(1));
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, live = seq, x = 0.5, y = 0.5, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "stale");
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 4, live = 99_999, x = 0.5, y = 0.5, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "stale");
    }

    [Fact]
    public async Task A_tap_on_a_still_picture_clicks_while_it_is_fresh_enough_and_the_window_is_the_same()
    {
        var clock = new ManualTimeProvider();
        await using var host = await StartAsync(clock, live: false);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.25, y = 0.25, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
        Assert.Equal(["moveto 480,270", "left down", "left up"], host.Input.Events);

        // Older than the click limit (3 s) but within pointing's (5 s): a click is refused, a move isn't.
        clock.Advance(ScreenProtocol.MaxClickAge + TimeSpan.FromMilliseconds(1));
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 1, x = 0.25, y = 0.25, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "stale");
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 1, x = 0.25, y = 0.25 });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
    }

    [Fact]
    public async Task A_double_tap_double_clicks_at_one_spot_with_nothing_in_between_and_has_a_click_s_checks()
    {
        var clock = new ManualTimeProvider();
        await using var host = await StartAsync(clock, live: false);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);

        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.25, y = 0.25, action = "double" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
        Assert.Equal(["moveto 480,270", "left down", "left up", "left down", "left up"], host.Input.Events);

        // Another window there now: nothing pressed.
        _screen.Windows = [new(0x99, 0, 0, 900, 600), new(0x10, 0, 0, 1900, 1000)];
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 2, frame = 1, x = 0.25, y = 0.25, action = "double" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "changed");

        // As old as a click may not be: refused too.
        _screen.Windows = [new(0x10, 0, 0, 1900, 1000)];
        clock.Advance(ScreenProtocol.MaxClickAge + TimeSpan.FromMilliseconds(1));
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 3, frame = 1, x = 0.25, y = 0.25, action = "double" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "stale");

        // And never while a button is held.
        await phone.ButtonAsync("left", "down");
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 2 });
        await ReceivePictureAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 4, frame = 2, x = 0.25, y = 0.25, action = "double" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "button_held");
        Assert.Equal(["moveto 480,270", "left down", "left up", "left down", "left up", "left down"], host.Input.Events);
    }

    [Fact]
    public async Task A_double_tap_on_a_live_frame_double_clicks()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        _live.ContentChanges = false;
        await phone.SendAsync(new { v = 1, type = "live.start" });
        await NextOfTypeAsync(phone, "live.state");
        var frame = await ReceiveLiveFrameAsync(phone);
        var seq = frame.Header.GetProperty("seq").GetInt32();
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, live = seq, x = 0.5, y = 0.5, action = "double" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.pointed", null);
        Assert.Equal(["left down", "left up", "left down", "left up"], host.Input.Events.Skip(1));
    }

    [Fact]
    public async Task A_click_never_happens_while_a_button_is_held()
    {
        await using var host = await StartAsync(live: false);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await OpenAsync(phone);
        await phone.SendAsync(new { v = 1, type = "screen.capture", id = 1 });
        await ReceivePictureAsync(phone);
        await phone.ButtonAsync("left", "down");
        await phone.SendAsync(new { v = 1, type = "screen.point", id = 1, frame = 1, x = 0.5, y = 0.5, action = "click" });
        AssertAnswer(await NextOfTypeAsync(phone, "screen.pointed", "screen.point_refused"), "screen.point_refused", "button_held");
        Assert.Equal(["left down"], host.Input.Events);
    }

    // ---- Helpers

    private static async Task OpenAsync(PhoneClient phone)
    {
        await phone.SendAsync(new { v = 1, type = "screen.open" });
        Assert.Equal("screen.state", (await NextOfTypeAsync(phone, "screen.state")).GetProperty("type").GetString());
    }

    /// <summary>The next text message of one of <paramref name="types"/>; binary parts and other messages are skipped.</summary>
    private static async Task<JsonElement> NextOfTypeAsync(PhoneClient phone, params string[] types)
    {
        while (true)
        {
            var (message, _) = await phone.ReceiveAnyAsync();
            if (message is { } m && types.Contains(m.GetProperty("type").GetString()))
            {
                return m;
            }
        }
    }

    private static async Task<(JsonElement Header, byte[] Data)> ReceiveLiveFrameAsync(PhoneClient phone)
    {
        var header = await NextOfTypeAsync(phone, "live.frame");
        var parts = header.GetProperty("parts").GetInt32();
        using var data = new MemoryStream();
        while (parts > 0)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                Assert.InRange(binary.Length, 1, ScreenProtocol.PartBytes);
                data.Write(binary);
                parts--;
            }
        }

        Assert.Equal(header.GetProperty("bytes").GetInt32(), (int)data.Length);
        return (header, data.ToArray());
    }

    private static async Task ReceivePictureAsync(PhoneClient phone)
    {
        var header = await NextOfTypeAsync(phone, "screen.frame");
        for (var parts = header.GetProperty("parts").GetInt32(); parts > 0;)
        {
            var (_, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                parts--;
            }
        }
    }

    private static void AssertState(JsonElement state, string expected, string? reason)
    {
        Assert.Equal("live.state", state.GetProperty("type").GetString());
        Assert.Equal(expected, state.GetProperty("state").GetString());
        Assert.Equal(reason, state.TryGetProperty("reason", out var r) ? r.GetString() : null);
    }

    private static void AssertAnswer(JsonElement answer, string type, string? error)
    {
        Assert.Equal(type, answer.GetProperty("type").GetString());
        Assert.Equal(error, answer.TryGetProperty("error", out var e) ? e.GetString() : null);
    }
}

/// <summary>A live source for tests (M2.2): fake H.264-shaped frames of a chosen size, scriptable lock and failure.</summary>
internal sealed class FakeLiveVideo : ILiveVideo
{
    private int _opens;
    private int _disposals;
    private int _next;
    private int _repeats;

    /// <summary>A desktop where nothing changes: only key frames and settle frames come.</summary>
    public volatile bool Still;

    public int Repeats => Volatile.Read(ref _repeats);

    public string? Unavailable { get; set; }

    public int FrameBytes { get; set; } = 2_000;

    /// <summary>Each frame changes the desktop's image (false: only the first does; a still desktop).</summary>
    public bool ContentChanges { get; set; } = true;

    public volatile bool Locked;

    public volatile bool FailNext;

    public string? OpenFailure { get; set; }

    public int Opens => Volatile.Read(ref _opens);

    public int Disposals => Volatile.Read(ref _disposals);

    public int NextCalls => Volatile.Read(ref _next);

    public ILiveStream Open(int display, LiveQuality quality)
    {
        if (OpenFailure is { } reason)
        {
            throw new LiveVideoException(reason, "fake failure");
        }

        if (Locked)
        {
            throw new LiveVideoException(LiveProtocol.Reasons.Locked, "locked");
        }

        Interlocked.Increment(ref _opens);
        DisplayArea[] areas = [new(0, 0, 1920, 1080), new(-1280, -200, 1280, 1024)];
        var index = display is >= 0 and < 2 ? display : 0;
        return new Stream(this, index, areas[index]);
    }

    private sealed class Stream(FakeLiveVideo owner, int display, DisplayArea area) : ILiveStream
    {
        private bool _first = true;

        public int Display => display;

        public int Width => 1280;

        public int Height => 720;

        public DisplayArea Area => area;

        public string Encoder => "fake";

        public LiveNext Next(TimeSpan wait, bool key, bool repeat = false)
        {
            Interlocked.Increment(ref owner._next);
            if (repeat)
            {
                Interlocked.Increment(ref owner._repeats);
            }

            if (owner.Still && !key && !repeat && !_first)
            {
                Thread.Sleep(Math.Min(50, (int)wait.TotalMilliseconds)); // A still desktop: nothing to send.
                return LiveNext.Of(LiveFrameStatus.NoChange);
            }

            Thread.Sleep(5);
            if (owner.Locked)
            {
                return LiveNext.Of(LiveFrameStatus.Locked);
            }

            if (owner.FailNext)
            {
                owner.FailNext = false;
                return LiveNext.Of(LiveFrameStatus.Failed);
            }

            var data = new byte[owner.FrameBytes];
            data[2] = 1;
            data[3] = (byte)(key ? 0x65 : 0x41); // An IDR or a non-IDR slice's NAL header, for the shape.
            var changed = _first || owner.ContentChanges;
            _first = false;
            return new LiveNext(LiveFrameStatus.Frame, new LiveFrame(data, key, changed, 1, 1));
        }

        public void Dispose() => Interlocked.Increment(ref owner._disposals);
    }
}
