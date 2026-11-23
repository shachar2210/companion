using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host;

/// <summary>
/// Live video for one connection (M2.2, docs/screen-preview.md §14): one capture-and-encode loop on a thread of its own,
/// started by <c>live.start</c> while the preview is open and the owner allows it, stopped by <c>live.stop</c>, closing
/// the preview, the switch turning off, or the session ending. Nothing runs while Live is off.
/// <list type="bullet">
/// <item><b>Never a queue:</b> at most <see cref="LiveProtocol.MaxInFlight"/> frames are sent and not yet decoded on the
/// phone (<c>live.ack</c>); past that the loop doesn't capture at all, so the next frame is a fresh one.</item>
/// <item><b>Input first:</b> frames go out in parts of at most 32 KB from this thread, never the receive loop, so the
/// touchpad, the keyboard and pongs pass between them.</item>
/// <item><b>Locked:</b> nothing is captured; the phone hears <c>paused</c>, and Live resumes with a key frame once the PC
/// is unlocked (checked twice a second only while paused).</item>
/// <item><b>Clicks:</b> each frame's display, place and windows are remembered (the last few seconds' worth), so a tap on a
/// frame can be checked against what it showed.</item>
/// </list>
/// </summary>
internal sealed partial class ScreenPreviewSession
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromSeconds(1.0 / LiveProtocol.MaxFps);
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(3);

    private LiveRun? _live;
    private int _liveSeq;
    private readonly List<LiveFrameRecord> _liveFrames = [];

    /// <summary>A live frame as the phone may show it: which display, where it was, its windows, and when it went stale.</summary>
    private sealed class LiveFrameRecord(int seq, int display, DisplayArea area, IReadOnlyList<DesktopWindow> windows)
    {
        public int Seq { get; } = seq;

        public int Display { get; } = display;

        public DisplayArea Area { get; } = area;

        public IReadOnlyList<DesktopWindow> Windows { get; } = windows;

        /// <summary>When the desktop's image changed after this frame (0: it still shows the desktop as it is).</summary>
        public long SupersededAt { get; set; }
    }

    private sealed class LiveRun(int display, LiveQuality quality)
    {
        public int Display { get; } = display;

        public LiveQuality Quality { get; } = quality;

        public CancellationTokenSource Stop { get; } = new();

        public AutoResetEvent AckSignal { get; } = new(false);

        public Thread? Thread { get; set; }

        /// <summary>Why it ends, told to the phone (null: tell nothing, the session is gone).</summary>
        public string? StopReason { get; set; } = LiveProtocol.Reasons.Stopped;

        public volatile bool KeyWanted = true;
        public int Sent;
        public int Acked;
        public readonly Lock Gate = new();
        public readonly Dictionary<int, long> SentAt = [];
        public readonly List<double> Rtts = [];
    }

    /// <summary>True while a live loop runs for this session (tests).</summary>
    internal bool LiveRunning
    {
        get
        {
            lock (_gate)
            {
                return _live?.Thread?.IsAlive == true;
            }
        }
    }

    public Task OnLiveStartAsync(LiveStartMessage start)
    {
        string? refusal = null;
        LiveRun? previous;
        LiveRun run;
        lock (_gate)
        {
            if (_ended)
            {
                return Task.CompletedTask;
            }

            if (!_open)
            {
                refusal = ScreenProtocol.Errors.NotOpen;
            }
            else if (!service.Access.Enabled)
            {
                refusal = LiveProtocol.Reasons.Disabled;
            }
            else if (service.Live is null || service.Live.Unavailable is not null)
            {
                refusal = LiveProtocol.Reasons.Unavailable;
            }

            previous = _live;
            if (refusal is null && previous is { } same && same.Display == start.Display && same.Quality == start.Quality && !same.Stop.IsCancellationRequested)
            {
                same.KeyWanted = true; // Already running as asked: a key frame, so the phone can (re)start decoding.
                return Task.CompletedTask;
            }

            if (refusal is not null)
            {
                return SafeSendAsync(channel.SendLiveStateAsync(new LiveStateMessage("stopped", start.Display, 0, 0, LiveProtocol.Wire.Of(start.Quality), refusal)));
            }

            if (previous is not null)
            {
                previous.StopReason = null; // Replaced, not stopped: the new run speaks for it.
                previous.Stop.Cancel();
            }

            run = _live = new LiveRun(start.Display, start.Quality);
        }

        run.Thread = new Thread(() => RunLiveSafely(run, previous?.Thread)) { IsBackground = true, Name = "Companion live video" };
        run.Thread.Start();
        return Task.CompletedTask;
    }

    public Task OnLiveStopAsync()
    {
        StopLive(LiveProtocol.Reasons.Stopped);
        return Task.CompletedTask;
    }

    public void OnLiveAck(LiveAckMessage ack)
    {
        LiveRun? run;
        lock (_gate)
        {
            run = _live;
        }

        if (run is null)
        {
            return;
        }

        lock (run.Gate)
        {
            if (ack.Seq <= run.Acked || ack.Seq > run.Sent)
            {
                return; // Old or from another run: never counts.
            }

            run.Acked = ack.Seq;
            if (run.SentAt.Remove(ack.Seq, out var sentAt))
            {
                run.Rtts.Add(service.Time.GetElapsedTime(sentAt).TotalMilliseconds);
            }

            foreach (var seq in run.SentAt.Keys.Where(s => s < ack.Seq).ToList())
            {
                run.SentAt.Remove(seq);
            }
        }

        run.AckSignal.Set();
    }

    public void OnLiveKey()
    {
        lock (_gate)
        {
            if (_live is { } run)
            {
                run.KeyWanted = true;
            }
        }
    }

    /// <summary>Stops the live loop (if any). <paramref name="reason"/>: what the phone hears; null when the session is gone.</summary>
    private void StopLive(string? reason)
    {
        LiveRun? run;
        lock (_gate)
        {
            run = _live;
            _live = null;
            _liveFrames.Clear();
        }

        if (run is not null)
        {
            run.StopReason = reason;
            run.Stop.Cancel();
            run.AckSignal.Set();
        }
    }

    /// <summary>
    /// The thread's body: nothing may escape it (an exception on a thread of its own would end the whole app), including
    /// while the host itself is shutting down around it.
    /// </summary>
    private void RunLiveSafely(LiveRun run, Thread? previous)
    {
        try
        {
            RunLive(run, previous);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The host is stopping (its service disposed) or the connection is gone: nothing left to tell anyone.
        }
    }

    private void RunLive(LiveRun run, Thread? previous)
    {
        previous?.Join(TimeSpan.FromSeconds(5)); // Its stream and duplication are let go first.
        var token = run.Stop.Token;
        var quality = LiveProtocol.Wire.Of(run.Quality);
        if (!WaitForLiveLock(token))
        {
            // Never started: forget the run, or asking again with the same display and quality would count as "already
            // running" and start nothing. Stopped meanwhile: its reason; still taken: busy.
            lock (_gate)
            {
                if (ReferenceEquals(_live, run))
                {
                    _live = null;
                }
            }

            var why = token.IsCancellationRequested ? run.StopReason : LiveProtocol.Reasons.Busy;
            if (why is not null && !Ended)
            {
                SendLiveState(new LiveStateMessage("stopped", run.Display, 0, 0, quality, why), run, always: true);
            }

            return;
        }

        ILiveStream? stream = null;
        string? failure = null;
        try
        {
            stream = OpenLive(run, quality, token);
            var nextDue = 0L; // Frames on a 30-a-second schedule: a slot every 33 ms, never two at once, no catching up in bursts.
            var lastSentAt = 0L;
            var settlePending = false;
            var interval = (long)(FrameInterval.TotalSeconds * service.Time.TimestampFrequency);
            var lastAckProgress = service.Time.GetTimestamp();
            var lastAcked = 0;
            IReadOnlyList<DesktopWindow> windows = [];
            var stats = new LiveStats(service.Time);
            while (stream is not null && !token.IsCancellationRequested)
            {
                // Flow control: not more than a few frames ahead of the phone's decoder.
                int inFlight;
                lock (run.Gate)
                {
                    inFlight = run.Sent - run.Acked;
                    if (run.Acked != lastAcked)
                    {
                        lastAcked = run.Acked;
                        lastAckProgress = service.Time.GetTimestamp();
                    }
                }

                if (inFlight >= LiveProtocol.MaxInFlight)
                {
                    stats.Skipped++;
                    if (!run.AckSignal.WaitOne(100) && service.Time.GetElapsedTime(lastAckProgress) > AckTimeout)
                    {
                        // The phone stopped answering (its page was suspended, acks lost): start over from a key frame.
                        lock (run.Gate)
                        {
                            run.Acked = run.Sent;
                            run.SentAt.Clear();
                        }

                        run.KeyWanted = true;
                    }

                    continue;
                }

                // At most 30 frames a second.
                var wait = -service.Time.GetElapsedTime(nextDue);
                if (nextDue != 0 && wait > TimeSpan.Zero && token.WaitHandle.WaitOne(wait))
                {
                    break;
                }

                var before = service.Time.GetTimestamp();
                var key = run.KeyWanted;
                // The settle frame: once the screen has been still for SettleDelay after a frame, the same picture once more.
                var settleIn = settlePending ? LiveProtocol.SettleDelay - service.Time.GetElapsedTime(lastSentAt) : TimeSpan.MaxValue;
                var settle = settlePending && settleIn <= TimeSpan.Zero;
                var next = stream.Next(settle ? TimeSpan.Zero : settleIn < TimeSpan.FromMilliseconds(100) ? settleIn : TimeSpan.FromMilliseconds(100), key, settle);
                if (next is { Status: LiveFrameStatus.Frame, Frame.Data.Length: > ScreenProtocol.MaxImageBytes })
                {
                    // Larger than the phone accepts (it would end the connection over it): never sent. The frames after it
                    // would miss their reference, so the next one is a key frame. (At QP 25 even a 1080p frame of noise
                    // stays well under 4 MiB; a guard, not a path.)
                    run.KeyWanted = true;
                    continue;
                }

                switch (next.Status)
                {
                    case LiveFrameStatus.Frame when next.Frame is { } frame:
                        nextDue = Math.Max(nextDue + interval, service.Time.GetTimestamp());
                        lastSentAt = service.Time.GetTimestamp();
                        settlePending = !settle; // After a change, one settle frame; after the settle frame, none until the next change.
                        if (frame.Key)
                        {
                            run.KeyWanted = false;
                        }

                        if (frame.ContentChanged || windows.Count == 0)
                        {
                            windows = SafeWindows();
                        }

                        var seq = Interlocked.Increment(ref _liveSeq);
                        Remember(new LiveFrameRecord(seq, stream.Display, stream.Area, windows), frame.ContentChanged, before);
                        lock (run.Gate)
                        {
                            run.Sent = seq;
                            run.SentAt[seq] = service.Time.GetTimestamp();
                        }

                        SendLiveFrame(seq, frame, run);
                        stats.Add(frame);
                        break;
                    case LiveFrameStatus.Locked:
                        stream.Dispose();
                        stream = null;
                        ForgetLiveFrames();
                        SendLiveState(new LiveStateMessage("paused", run.Display, 0, 0, quality, LiveProtocol.Reasons.Locked), run);
                        while (!token.WaitHandle.WaitOne(500) && SafeAreas() is null)
                        {
                        }

                        stream = token.IsCancellationRequested ? null : OpenLive(run, quality, token);
                        run.KeyWanted = true;
                        break;
                    case LiveFrameStatus.Lost:
                        // A display mode change or a desktop switch: duplicate again (perhaps at a new size).
                        stream.Dispose();
                        stream = null;
                        ForgetLiveFrames();
                        stream = OpenLive(run, quality, token);
                        run.KeyWanted = true;
                        break;
                    case LiveFrameStatus.Failed:
                        failure = LiveProtocol.Reasons.Failed;
                        stream.Dispose();
                        stream = null;
                        break;
                }

                if (stats.Due())
                {
                    // Taken under the lock, sent outside it: the receive loop takes this lock for every acknowledgement,
                    // and must never wait for a send on a slow connection (it also applies the touchpad and keyboard).
                    LiveStatsMessage message;
                    lock (run.Gate)
                    {
                        message = stats.Take(run.Rtts);
                        run.Rtts.Clear();
                    }

                    SafeSend(channel.SendLiveStatsAsync(message));
                }
            }
        }
        catch (LiveVideoException ex)
        {
            failure = ex.Reason;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = LiveProtocol.Reasons.Failed;
        }
        finally
        {
            stream?.Dispose();
            try
            {
                service.LiveLock.Release();
            }
            catch (ObjectDisposedException)
            {
                // The host stopped while Live ran: the lock went with it.
            }

            lock (_gate)
            {
                if (ReferenceEquals(_live, run))
                {
                    _live = null;
                    _liveFrames.Clear();
                }
            }

            var reason = failure ?? run.StopReason;
            if (reason is not null && !Ended)
            {
                SendLiveState(new LiveStateMessage("stopped", run.Display, 0, 0, quality, reason), run, always: true);
            }

            // run.Stop and run.AckSignal stay undisposed: a late acknowledgement or stop may still touch them.
        }
    }

    /// <summary>
    /// The PC's one live stream, waited for a moment (<see cref="ScreenPreviewService.LiveLockWait"/>); false when it stayed
    /// taken or Live stopped meanwhile.
    /// </summary>
    private bool WaitForLiveLock(CancellationToken token)
    {
        try
        {
            return service.LiveLock.Wait(service.LiveLockWait, token);
        }
        catch (OperationCanceledException)
        {
            return false; // Stopped or replaced while waiting: SendLiveState says nothing for a cancelled run.
        }
    }

    /// <summary>Opens the stream on this thread and tells the phone its size; while locked, waits (paused) until unlocked.</summary>
    private ILiveStream? OpenLive(LiveRun run, string quality, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var stream = service.Live!.Open(run.Display, run.Quality);
                SendLiveState(new LiveStateMessage("running", stream.Display, stream.Width, stream.Height, quality, Encoder: stream.Encoder), run);
                return stream;
            }
            catch (LiveVideoException ex) when (ex.Reason == LiveProtocol.Reasons.Locked)
            {
                SendLiveState(new LiveStateMessage("paused", run.Display, 0, 0, quality, LiveProtocol.Reasons.Locked), run);
                token.WaitHandle.WaitOne(500);
            }
        }

        return null;
    }

    /// <summary>The frame's header, then its parts, as one uninterrupted binary sequence (no still picture's parts between).</summary>
    private void SendLiveFrame(int seq, LiveFrame frame, LiveRun run)
    {
        var data = frame.Data;
        var parts = (data.Length + ScreenProtocol.PartBytes - 1) / ScreenProtocol.PartBytes;
        channel.EnterBinaryAsync().GetAwaiter().GetResult();
        try
        {
            if (run.Stop.IsCancellationRequested || Ended)
            {
                return;
            }

            channel.SendLiveFrameAsync(new LiveFrameMessage(seq, frame.Key, data.Length, parts)).GetAwaiter().GetResult();
            for (var part = 0; part < parts; part++)
            {
                // Never stopped half way: the phone's decoder needs whole access units.
                var offset = part * ScreenProtocol.PartBytes;
                channel.SendPartAsync(data.AsMemory(offset, Math.Min(ScreenProtocol.PartBytes, data.Length - offset))).GetAwaiter().GetResult();
            }
        }
        finally
        {
            channel.ExitBinary();
        }
    }

    private void Remember(LiveFrameRecord record, bool contentChanged, long changedBy)
    {
        lock (_gate)
        {
            if (contentChanged)
            {
                foreach (var older in _liveFrames.Where(f => f.SupersededAt == 0))
                {
                    older.SupersededAt = changedBy;
                }
            }

            _liveFrames.Add(record);
            if (_liveFrames.Count > LiveProtocol.RememberedFrames)
            {
                _liveFrames.RemoveAt(0);
            }
        }
    }

    private void ForgetLiveFrames()
    {
        lock (_gate)
        {
            _liveFrames.Clear();
        }
    }

    private LiveFrameRecord? FindLiveFrame(int seq)
    {
        lock (_gate)
        {
            return _live is null ? null : _liveFrames.LastOrDefault(f => f.Seq == seq);
        }
    }

    private IReadOnlyList<DesktopWindow> SafeWindows()
    {
        try
        {
            return service.Capture.CurrentWindows();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private IReadOnlyList<DisplayArea>? SafeAreas()
    {
        try
        {
            return service.Capture.CurrentAreas();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void SendLiveState(LiveStateMessage state, LiveRun run, bool always = false)
    {
        if (!always && run.Stop.IsCancellationRequested)
        {
            return;
        }

        SafeSend(channel.SendLiveStateAsync(state));
    }

    private static void SafeSend(Task send)
    {
        try
        {
            send.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            // The session's end stops the loop.
        }
    }

    private static async Task SafeSendAsync(Task send)
    {
        try
        {
            await send;
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
        }
    }

    /// <summary>Numbers for <c>live.stats</c>, every two seconds while frames flow.</summary>
    private sealed class LiveStats(TimeProvider time)
    {
        private long _since = time.GetTimestamp();
        private int _frames;
        private long _bytes;
        private readonly List<double> _capture = [];
        private readonly List<double> _encode = [];

        public int Skipped { get; set; }

        public void Add(LiveFrame frame)
        {
            _frames++;
            _bytes += frame.Data.Length;
            _capture.Add(frame.CaptureMs);
            _encode.Add(frame.EncodeMs);
        }

        public bool Due() => time.GetElapsedTime(_since) >= TimeSpan.FromSeconds(2) && _frames > 0;

        public LiveStatsMessage Take(List<double> rtts)
        {
            var seconds = Math.Max(0.001, time.GetElapsedTime(_since).TotalSeconds);
            var message = new LiveStatsMessage(
                Math.Round(_frames / seconds, 1),
                (int)(_bytes * 8 / seconds / 1000),
                Math.Round(Median(_capture), 1),
                Math.Round(Median(_encode), 1),
                Math.Round(Median(rtts), 1),
                Skipped);
            _since = time.GetTimestamp();
            _frames = 0;
            _bytes = 0;
            _capture.Clear();
            _encode.Clear();
            Skipped = 0;
            return message;
        }

        private static double Median(List<double> values) => values.Count == 0 ? 0 : values.Order().ElementAt(values.Count / 2);
    }
}
