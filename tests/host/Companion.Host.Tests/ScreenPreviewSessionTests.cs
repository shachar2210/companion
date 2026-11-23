using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1: <see cref="ScreenPreviewSession"/> with a channel whose part sends the test releases one at a time, so the
/// moments between parts are deterministic (on a real socket they race the network).
/// </summary>
public sealed class ScreenPreviewSessionTests
{
    [Theory]
    [InlineData("switch off", "disabled")]
    [InlineData("close", "stopped")]
    [InlineData("session end", null)]
    public async Task A_picture_stops_between_two_parts(string how, string? refusal)
    {
        var access = new ScreenAccess(enabled: true);
        var screen = new FakeScreenCapture { Jpeg = new byte[ScreenProtocol.PartBytes * 5] };
        using var service = new ScreenPreviewService(screen, access);
        var channel = new GatedChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");

        await session.OnOpenAsync();
        await session.OnCaptureAsync(new ScreenCaptureMessage(4, 0));
        channel.Release(2); // The header is out, and two parts.
        await Eventually.TrueAsync(() => channel.Parts == 2 && channel.Waiting, "two parts sent, the third waiting");

        switch (how)
        {
            case "switch off":
                access.Enabled = false;
                break;
            case "close":
                await session.OnCloseAsync();
                break;
            default:
                session.Abort();
                break;
        }

        channel.Release(5);
        await Eventually.TrueAsync(() => !session.Busy, "the capture to finish");
        if (refusal is not null)
        {
            // The refusal goes out just after the capture stops counting as busy: wait for it, not for the flag.
            await Eventually.TrueAsync(() => { lock (channel.Refusals) { return channel.Refusals.Any(r => r.Id == 4); } }, "the refusal");
        }

        Assert.InRange(channel.Parts, 2, 3); // The part already being sent may complete; none after it.
        Assert.Equal(refusal, channel.Refusals.SingleOrDefault(r => r.Id == 4)?.Error);
        Assert.Null(service.Viewer);
    }

    [Fact]
    public async Task An_acknowledgement_never_waits_for_a_slow_stats_send()
    {
        // The receive loop takes the run's lock for every live.ack (and applies the touchpad and keyboard between): the
        // live thread must not hold it while live.stats goes out on a slow connection.
        var clock = new ManualTimeProvider();
        using var service = new ScreenPreviewService(new FakeScreenCapture(), new ScreenAccess(enabled: true), time: clock, live: new FakeLiveVideo());
        var channel = new LiveChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");
        await session.OnOpenAsync();
        await session.OnLiveStartAsync(new LiveStartMessage(0, LiveQuality.Hd720));
        await Eventually.TrueAsync(() => channel.LastSeq > 0, "a first frame");

        clock.Advance(TimeSpan.FromSeconds(3)); // live.stats is due with the next frame.
        session.OnLiveAck(new LiveAckMessage(channel.LastSeq));
        await Eventually.TrueAsync(() => channel.StatsWaiting, "a live.stats send held up by the connection");

        var token = TestContext.Current.CancellationToken;
        var ack = Task.Run(() => session.OnLiveAck(new LiveAckMessage(channel.LastSeq)), token);
        Assert.True(await Task.WhenAny(ack, Task.Delay(TimeSpan.FromSeconds(2), token)) == ack, "an acknowledgement waited for the stats send");
        channel.ReleaseStats();
        session.Abort();
    }

    [Fact]
    public async Task A_new_stream_waits_a_moment_for_the_previous_one_to_be_let_go()
    {
        // A replaced session's thread can hold the PC's one live stream for a few seconds more (its last send to a dead
        // connection): the new phone gets Live once it's free, not "busy".
        using var service = new ScreenPreviewService(new FakeScreenCapture(), new ScreenAccess(enabled: true), live: new FakeLiveVideo());
        var channel = new LiveChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");
        Assert.True(service.LiveLock.Wait(0, TestContext.Current.CancellationToken)); // Still held by the previous stream.
        await session.OnOpenAsync();
        await session.OnLiveStartAsync(new LiveStartMessage(0, LiveQuality.Hd720));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(channel.States);

        service.LiveLock.Release();
        await Eventually.TrueAsync(() => channel.States.Any(s => s.State == "running"), "Live to start once the stream is free");
        Assert.DoesNotContain(channel.States, s => s.State == "stopped");
        session.Abort();
    }

    [Fact]
    public async Task After_busy_asking_again_with_the_same_settings_starts_live()
    {
        // A run that never got the stream must be forgotten: otherwise the same display and quality again would count as
        // "already running" and nothing would start (the phone stuck on "Starting Live…").
        using var service = new ScreenPreviewService(new FakeScreenCapture(), new ScreenAccess(enabled: true), live: new FakeLiveVideo())
        {
            LiveLockWait = TimeSpan.FromMilliseconds(100),
        };
        var channel = new LiveChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");
        Assert.True(service.LiveLock.Wait(0, TestContext.Current.CancellationToken));
        await session.OnOpenAsync();
        await session.OnLiveStartAsync(new LiveStartMessage(0, LiveQuality.Hd720));
        await Eventually.TrueAsync(() => channel.States.Any(s => s is { State: "stopped", Reason: "busy" }), "busy while the stream is taken");

        service.LiveLock.Release();
        await session.OnLiveStartAsync(new LiveStartMessage(0, LiveQuality.Hd720));
        await Eventually.TrueAsync(() => channel.States.Any(s => s.State == "running"), "Live to start when asked again");
        session.Abort();
    }

    [Fact]
    public async Task Stopping_while_waiting_for_the_stream_says_stopped_and_starts_nothing()
    {
        var live = new FakeLiveVideo();
        using var service = new ScreenPreviewService(new FakeScreenCapture(), new ScreenAccess(enabled: true), live: live);
        var channel = new LiveChannel();
        var session = new ScreenPreviewSession(service, channel, () => "Phone");
        Assert.True(service.LiveLock.Wait(0, TestContext.Current.CancellationToken));
        await session.OnOpenAsync();
        await session.OnLiveStartAsync(new LiveStartMessage(0, LiveQuality.Hd720));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await session.OnLiveStopAsync();
        await Eventually.TrueAsync(() => channel.States.Any(s => s is { State: "stopped", Reason: "stopped" }), "stopped");
        service.LiveLock.Release();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(0, live.Opens);
        Assert.Equal(1, service.LiveLock.CurrentCount); // Never taken by the stopped run.
        session.Abort();
    }

    /// <summary>Records Live's messages; a live.stats send can be held up like a slow connection.</summary>
    private sealed class LiveChannel : IScreenChannel
    {
        private readonly ManualResetEventSlim _stats = new(false);
        private int _lastSeq;
        private volatile bool _statsWaiting;

        public int LastSeq => Volatile.Read(ref _lastSeq);

        public bool StatsWaiting => _statsWaiting;

        public List<LiveStateMessage> States
        {
            get
            {
                lock (_states)
                {
                    return [.. _states];
                }
            }
        }

        private readonly List<LiveStateMessage> _states = [];

        public void ReleaseStats() => _stats.Set();

        public Task SendStateAsync(ScreenStateMessage state) => Task.CompletedTask;

        public Task SendFrameAsync(ScreenFrameMessage frame) => Task.CompletedTask;

        public Task SendPartAsync(ReadOnlyMemory<byte> part) => Task.CompletedTask;

        public Task SendRefusedAsync(ScreenRefusedMessage refused) => Task.CompletedTask;

        public Task EnterBinaryAsync() => Task.CompletedTask;

        public void ExitBinary()
        {
        }

        public Task SendLiveStateAsync(LiveStateMessage state)
        {
            lock (_states)
            {
                _states.Add(state);
            }

            return Task.CompletedTask;
        }

        public Task SendLiveFrameAsync(LiveFrameMessage frame)
        {
            Volatile.Write(ref _lastSeq, frame.Seq);
            return Task.CompletedTask;
        }

        public Task SendLiveStatsAsync(LiveStatsMessage stats)
        {
            _statsWaiting = true;
            _stats.Wait(TimeSpan.FromSeconds(10)); // A send stuck behind a slow connection.
            _statsWaiting = false;
            return Task.CompletedTask;
        }
    }

    /// <summary>Records what the session sends; each part waits until the test releases it.</summary>
    private sealed class GatedChannel : IScreenChannel
    {
        private readonly SemaphoreSlim _gate = new(0);
        private int _sent;
        private volatile bool _waiting;

        public int Parts => Volatile.Read(ref _sent);

        public bool Waiting => _waiting;

        public List<ScreenRefusedMessage> Refusals { get; } = [];

        public void Release(int count) => _gate.Release(count);

        public Task SendStateAsync(ScreenStateMessage state) => Task.CompletedTask;

        public Task SendFrameAsync(ScreenFrameMessage frame) => Task.CompletedTask;

        public async Task SendPartAsync(ReadOnlyMemory<byte> part)
        {
            _waiting = true;
            await _gate.WaitAsync(TimeSpan.FromSeconds(10));
            _waiting = false;
            Interlocked.Increment(ref _sent);
        }

        public Task EnterBinaryAsync() => Task.CompletedTask;

        public void ExitBinary()
        {
        }

        public Task SendLiveStateAsync(LiveStateMessage state) => Task.CompletedTask;

        public Task SendLiveFrameAsync(LiveFrameMessage frame) => Task.CompletedTask;

        public Task SendLiveStatsAsync(LiveStatsMessage stats) => Task.CompletedTask;

        public Task SendRefusedAsync(ScreenRefusedMessage refused)
        {
            lock (Refusals)
            {
                Refusals.Add(refused);
            }

            return Task.CompletedTask;
        }
    }
}
