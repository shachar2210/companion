using System.Net.WebSockets;
using Companion.Core.Files;
using Companion.Core.Protocol;
using Microsoft.Win32.SafeHandles;

namespace Companion.Host;

/// <summary>
/// What reached the phone since the outbox was last empty (M2.4), for Activity and the console: counts by kind and the
/// size, never a name.
/// </summary>
public sealed record SendReport(string? DeviceName, int Photos, int Videos, int Files, int Failed, long Bytes)
{
    public int Delivered => Photos + Videos + Files;
}

/// <summary>
/// Sending to the phone on this PC (M2.4), shared by every connection: the owner's outbox, the session that takes what
/// waits (the one in control), and the notification when nothing takes it. Each connection has its own
/// <see cref="SendSession"/>.
/// </summary>
public sealed class SendService : IDisposable
{
    /// <summary>Items added within this time make one notification, not one each.</summary>
    public static readonly TimeSpan NotifyDelay = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private readonly List<SendSession> _sessions = [];
    private readonly PushService? _push;
    private readonly string _hostName;
    private ITimer? _notify;
    private bool _disposed;
    private (string? Device, int Photos, int Videos, int Files, int Failed, long Bytes) _tally;

    public SendService(Outbox outbox, PushService? push, string hostName)
    {
        Outbox = outbox;
        _push = push;
        _hostName = hostName;
        Outbox.Waiting += OnWaiting;
        Outbox.CancelRequested += OnCancelRequested;
        if (Outbox.WaitingSummary().HighestId > 0)
        {
            // A host that starts again (a network change) while things wait: the phone hears of them, unless it is back first.
            ScheduleNotify();
        }
    }

    /// <summary>How long a change waits before the notification check (<see cref="NotifyDelay"/>; tests shorten it).</summary>
    internal TimeSpan NotifyAfter { get; set; } = NotifyDelay;

    /// <summary>The outbox emptied after things went to the phone (from a worker thread): counts, never names.</summary>
    public event Action<SendReport>? Finished;

    /// <summary>A notification for waiting items went to at least one device, or none could be notified.</summary>
    public event Action<int>? Notified;

    public Outbox Outbox { get; }

    /// <summary>Notifications can go from this host (a push service and the owner's choice aside).</summary>
    public bool CanNotify => _push is not null;

    /// <summary>A session of the phone takes what is sent now: in control, answering, and not holding (M2.6).</summary>
    public bool IsTaken
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Exists(s => s.IsTaking);
            }
        }
    }

    internal void Register(SendSession session)
    {
        lock (_gate)
        {
            if (!_sessions.Contains(session))
            {
                _sessions.Add(session);
            }
        }
    }

    internal void Unregister(SendSession session)
    {
        bool removed;
        lock (_gate)
        {
            removed = _sessions.Remove(session);
        }

        if (removed)
        {
            // The phone left (the app went to the background, the Wi-Fi dropped): what still waits is announced once things
            // settle, unless the phone is back first.
            ScheduleNotify();
        }
    }

    /// <summary>
    /// A session began or stopped holding (M2.6): the window's words change, and what waits is announced once things settle, as
    /// when the phone leaves.
    /// </summary>
    internal void HoldChanged(bool held)
    {
        if (held)
        {
            ScheduleNotify();
        }

        Outbox.RaiseChanged();
    }

    /// <summary>
    /// An item finished on its way: delivered and failed ones are counted (an owner's cancel isn't a failure); once nothing
    /// is active any more, the tally is reported.
    /// </summary>
    internal void ItemFinished(string? device, string kind, long bytes, OutboxState state)
    {
        SendReport? report = null;
        lock (_gate)
        {
            _tally.Device = device ?? _tally.Device;
            if (state == OutboxState.Delivered)
            {
                _tally.Bytes += bytes;
                switch (kind)
                {
                    case FileProtocol.Kinds.Photo:
                        _tally.Photos++;
                        break;
                    case FileProtocol.Kinds.Video:
                        _tally.Videos++;
                        break;
                    default:
                        _tally.Files++;
                        break;
                }
            }
            else if (state == OutboxState.Failed)
            {
                _tally.Failed++;
            }

            if (Outbox.ActiveCount == 0 && _tally.Photos + _tally.Videos + _tally.Files + _tally.Failed > 0)
            {
                report = new SendReport(_tally.Device, _tally.Photos, _tally.Videos, _tally.Files, _tally.Failed, _tally.Bytes);
                _tally = default;
            }
        }

        if (report is not null)
        {
            Finished?.Invoke(report);
        }
    }

    private void OnWaiting()
    {
        SendSession[] sessions;
        lock (_gate)
        {
            sessions = [.. _sessions];
        }

        ScheduleNotify();
        foreach (var session in sessions)
        {
            session.Kick();
        }
    }

    /// <summary>
    /// (Re)starts the wait before the notification check, after items were added or went back in line, or the phone's
    /// session ended: one check once things settle (a drop of ten files is one notification), none while the phone is here.
    /// </summary>
    private void ScheduleNotify()
    {
        lock (_gate)
        {
            if (_push is null || _disposed)
            {
                return;
            }

            _notify?.Dispose();
            _notify = Outbox.Time.CreateTimer(_ => _ = NotifyIfAwayAsync(), null, NotifyAfter, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnCancelRequested(int id)
    {
        SendSession[] sessions;
        lock (_gate)
        {
            sessions = [.. _sessions];
        }

        foreach (var session in sessions)
        {
            _ = session.OwnerCancelledAsync(id);
        }
    }

    /// <summary>
    /// After <see cref="NotifyDelay"/>: when items still wait, no session of the phone is taking them and the owner allows it,
    /// every device with notifications on hears what waits. Items it was told of already aren't announced again.
    /// </summary>
    internal async Task NotifyIfAwayAsync()
    {
        if (_push is null || !Outbox.NotifyPhone)
        {
            return;
        }

        var (photos, videos, files, highest) = Outbox.WaitingSummary();
        lock (_gate)
        {
            if (_disposed || highest == 0 || _sessions.Exists(s => s.IsTaking))
            {
                return;
            }
        }

        if (!Outbox.TryAnnounce(highest))
        {
            return;
        }

        // Urgent: Apple delivers it at once; a "normal" one may wait for the phone's power considerations (Apple's words).
        // A tag of its own (the newest item's number): the phone keeps every notice apart, as iOS does anyway.
        var count = await _push.NotifyAsync(new PushNotice($"From {_hostName}", WaitingWords(photos, videos, files), $"companion-waiting-{highest}", Urgent: true));
        Notified?.Invoke(count);
    }

    /// <summary>"2 photos are waiting. Tap to receive them." Counts and kinds, never names.</summary>
    internal static string WaitingWords(int photos, int videos, int files)
    {
        var what = ItemsWords(photos, videos, files);
        var one = photos + videos + files <= 1;
        return $"{char.ToUpperInvariant(what[0])}{what[1..]} {(one ? "is" : "are")} waiting. Tap to receive {(one ? "it" : "them")}.";
    }

    /// <summary>"a photo", "2 photos and a video", "3 photos, a video and 2 files"; "something" for none.</summary>
    internal static string ItemsWords(int photos, int videos, int files)
    {
        var parts = new List<string>();
        if (photos > 0)
        {
            parts.Add(photos == 1 ? "a photo" : $"{photos} photos");
        }

        if (videos > 0)
        {
            parts.Add(videos == 1 ? "a video" : $"{videos} videos");
        }

        if (files > 0)
        {
            parts.Add(files == 1 ? "a file" : $"{files} files");
        }

        return parts.Count switch
        {
            0 => "something",
            1 => parts[0],
            2 => $"{parts[0]} and {parts[1]}",
            _ => $"{parts[0]}, {parts[1]} and {parts[2]}",
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _notify?.Dispose();
            _notify = null;
        }

        Outbox.Waiting -= OnWaiting;
        Outbox.CancelRequested -= OnCancelRequested;
    }
}

/// <summary>How a connection sends things to the phone. Each call sends one complete WebSocket message.</summary>
internal interface ISendChannel
{
    /// <summary>The session is active (in control) with the <c>files</c> feature.</summary>
    bool CanTake { get; }

    Task SendOfferAsync(FileOfferMessage offer);

    Task SendDataAsync(FileDataMessage data);

    /// <summary>One binary message: a part of the chunk announced by the last <c>file.data</c>.</summary>
    Task SendPartAsync(ReadOnlyMemory<byte> part);

    Task SendCancelAsync(FileCancelMessage cancel);

    /// <summary>The connection's binary sequence: a chunk's parts never interleave with a picture's or a live frame's.</summary>
    Task EnterBinaryAsync();

    void ExitBinary();
}

/// <summary>
/// Sending to the phone on one connection (M2.4): one item at a time, offered, then sent in chunks of up to
/// <see cref="FileProtocol.ChunkBytes"/> after <c>file.data</c> headers, never more than
/// <see cref="FileProtocol.MaxInFlight"/> chunks ahead of the phone's acknowledgements. The file is read from where the
/// owner keeps it, at that moment, and must still be the size it was when chosen. The receive loop calls the
/// <c>On…</c> methods; reading and sending run on a task of their own, so the touchpad and pongs keep flowing.
/// </summary>
internal sealed class SendSession(SendService service, ISendChannel channel, Func<string?> deviceName)
{
    private readonly Lock _gate = new();
    private bool _started;
    private bool _ended;
    private bool _stalled;
    private bool _held;
    private Current? _current;

    /// <summary>The item on its way: where it is, and what the phone acknowledged.</summary>
    private sealed class Current(Outbox.Entry entry, long offeredAt)
    {
        public Outbox.Entry Entry { get; } = entry;

        public bool Accepted { get; set; }

        public long Sent { get; set; }

        public long Acked { get; set; }

        public long LastActivity { get; set; } = offeredAt;

        public CancellationTokenSource Stop { get; } = new();

        public SemaphoreSlim AckArrived { get; } = new(0);
    }

    /// <summary>This session takes what waits now (it is in control with the feature, not stalled, and the phone doesn't hold).</summary>
    public bool IsTaking
    {
        get
        {
            lock (_gate)
            {
                return _started && !_ended && !_stalled && !_held && channel.CanTake;
            }
        }
    }

    /// <summary>The session is active with the <c>files</c> feature: what waits goes now.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _ended)
            {
                return;
            }

            _started = true;
        }

        service.Register(this);
        Kick();
    }

    /// <summary>Offers the next waiting item when nothing is on its way.</summary>
    public void Kick()
    {
        Outbox.Entry? next;
        Current? current;
        lock (_gate)
        {
            if (!_started || _ended || _stalled || _held || _current is not null || !channel.CanTake)
            {
                return;
            }

            next = service.Outbox.TakeNext();
            if (next is null)
            {
                return;
            }

            current = _current = new Current(next, service.Outbox.Time.GetTimestamp());
        }

        service.Outbox.RaiseChanged(); // Outside this session's lock: the window refreshes.
        _ = OfferAsync(current);
    }

    /// <summary>
    /// M2.6 (<c>file.hold</c>): while the phone holds, nothing new is offered, and an offer it hasn't answered goes back in line
    /// (the phone leaves that one unanswered); an item it took finishes. It may come before <see cref="Start"/>: the phone sends it
    /// as soon as it hears that the session is ready.
    /// </summary>
    public void OnHold(FileHoldMessage message)
    {
        Current? offered = null;
        lock (_gate)
        {
            if (_ended || _held == message.Hold)
            {
                return;
            }

            _held = message.Hold;
            if (_held && _current is { Accepted: false } current)
            {
                offered = current;
                _current = null;
            }
        }

        if (offered is not null)
        {
            offered.Stop.Cancel();
            service.Outbox.Requeue(offered.Entry);
        }

        service.HoldChanged(message.Hold);
        Kick();
    }

    public async Task OnAcceptAsync(FileAcceptMessage accept)
    {
        Current? current;
        lock (_gate)
        {
            current = _current;
            if (_ended || current is null || current.Entry.Id != accept.Id || current.Accepted)
            {
                return; // An answer to an item this session no longer sends (cancelled meanwhile): nothing to do.
            }

            current.Accepted = true;
            current.Sent = current.Acked = accept.From <= current.Entry.Bytes ? accept.From : 0;
            current.LastActivity = service.Outbox.Time.GetTimestamp();
        }

        if (current.Sent == current.Entry.Bytes)
        {
            // The phone had all of it already (the acknowledgement was lost with the last session).
            Finish(current, OutboxState.Delivered, null);
            return;
        }

        service.Outbox.Progress(current.Entry, current.Acked);
        await Task.Yield();
        _ = SendAsync(current);
    }

    public Task OnDeclineAsync(FileDeclineMessage decline)
    {
        Current? current;
        lock (_gate)
        {
            current = _current;
            if (_ended || current is null || current.Entry.Id != decline.Id)
            {
                return Task.CompletedTask;
            }
        }

        current.Stop.Cancel();
        Finish(current, decline.Error == FileProtocol.DeclineErrors.Dismissed ? OutboxState.Cancelled : OutboxState.Failed, decline.Error);
        return Task.CompletedTask;
    }

    public Task OnAckAsync(FileAckMessage ack)
    {
        Current? current;
        bool done;
        lock (_gate)
        {
            current = _current;
            if (_ended || current is null || current.Entry.Id != ack.Id || !current.Accepted || ack.Offset <= current.Acked || ack.Offset > current.Sent)
            {
                return Task.CompletedTask; // Stale or out of place: never counted.
            }

            current.Acked = ack.Offset;
            current.LastActivity = service.Outbox.Time.GetTimestamp();
            done = ack.Offset == current.Entry.Bytes;
        }

        current.AckArrived.Release();
        service.Outbox.Progress(current.Entry, ack.Offset);
        if (done)
        {
            Finish(current, OutboxState.Delivered, null);
        }

        return Task.CompletedTask;
    }

    /// <summary>Called for every message the session receives: an item without an answer for 30 seconds waits for the next session.</summary>
    public Task CheckTimeoutsAsync()
    {
        Current? stalled = null;
        lock (_gate)
        {
            if (_current is { } current && service.Outbox.Time.GetElapsedTime(current.LastActivity) >= FileProtocol.IdleTimeout)
            {
                stalled = current;
                _current = null;
                _stalled = true; // This session doesn't take more: the phone isn't answering it.
            }
        }

        if (stalled is not null)
        {
            stalled.Stop.Cancel();
            service.Outbox.Requeue(stalled.Entry);
        }

        return Task.CompletedTask;
    }

    /// <summary>The owner cancelled item <paramref name="id"/> on the PC: if it is this session's, it stops and the phone hears so.</summary>
    public async Task OwnerCancelledAsync(int id)
    {
        Current? current;
        lock (_gate)
        {
            current = _current;
            if (_ended || current is null || current.Entry.Id != id)
            {
                return;
            }

            _current = null;
        }

        current.Stop.Cancel();
        service.ItemFinished(deviceName(), current.Entry.Kind, current.Entry.Bytes, OutboxState.Cancelled);
        try
        {
            await channel.SendCancelAsync(new FileCancelMessage(id, FileProtocol.CancelErrors.Cancelled));
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
        }

        Kick();
    }

    /// <summary>The session ended (any reason): the item on its way waits for the next session, which offers it again.</summary>
    public void Abort()
    {
        Current? current;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            current = _current;
            _current = null;
        }

        service.Unregister(this);
        if (current is not null)
        {
            current.Stop.Cancel();
            service.Outbox.Requeue(current.Entry);
        }
    }

    private async Task OfferAsync(Current current)
    {
        var entry = current.Entry;
        try
        {
            await channel.SendOfferAsync(new FileOfferMessage(entry.Id, entry.Name, entry.Kind, entry.Mime, entry.Bytes));
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            // The session's end path puts it back.
        }
    }

    /// <summary>Reads the file chunk by chunk and sends it, waiting while the phone is <see cref="FileProtocol.MaxInFlight"/> chunks behind.</summary>
    private async Task SendAsync(Current current)
    {
        var entry = current.Entry;
        var token = current.Stop.Token;
        string? problem = null;
        try
        {
            using var handle = Open(entry.Path);
            if (handle is null)
            {
                problem = FileProtocol.CancelErrors.Unreadable;
            }
            else if (RandomAccess.GetLength(handle) != entry.Bytes)
            {
                problem = FileProtocol.CancelErrors.Changed;
            }
            else
            {
                problem = await SendChunksAsync(current, handle, token);
            }
        }
        catch (OperationCanceledException)
        {
            return; // Cancelled, declined, stalled or the session ended: whoever stopped it decided what happens next.
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            return;
        }

        if (problem is null)
        {
            return; // All sent: the phone's last acknowledgement finishes it.
        }

        bool mine;
        lock (_gate)
        {
            mine = ReferenceEquals(_current, current);
        }

        if (!mine)
        {
            return;
        }

        try
        {
            await channel.SendCancelAsync(new FileCancelMessage(entry.Id, problem));
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
        }

        Finish(current, OutboxState.Failed, problem);
    }

    /// <summary>The chunks from where the phone is; null when all went, else the code why it stopped.</summary>
    private async Task<string?> SendChunksAsync(Current current, SafeFileHandle handle, CancellationToken token)
    {
        var entry = current.Entry;
        var buffer = new byte[FileProtocol.ChunkBytes];
        while (true)
        {
            long offset;
            lock (_gate)
            {
                offset = current.Sent;
            }

            if (offset >= entry.Bytes)
            {
                return null;
            }

            // Never more than MaxInFlight chunks ahead of the phone.
            while (true)
            {
                long acked;
                lock (_gate)
                {
                    acked = current.Acked;
                }

                if (offset - acked < (long)FileProtocol.MaxInFlight * FileProtocol.ChunkBytes)
                {
                    break;
                }

                await current.AckArrived.WaitAsync(token);
            }

            var length = (int)Math.Min(FileProtocol.ChunkBytes, entry.Bytes - offset);
            var read = 0;
            while (read < length)
            {
                var n = await RandomAccess.ReadAsync(handle, buffer.AsMemory(read, length - read), offset + read, token);
                if (n == 0)
                {
                    return FileProtocol.CancelErrors.Changed; // Shorter than when the owner chose it.
                }

                read += n;
            }

            var parts = (length + FileProtocol.PartBytes - 1) / FileProtocol.PartBytes;
            token.ThrowIfCancellationRequested();
            await channel.EnterBinaryAsync();
            try
            {
                await channel.SendDataAsync(new FileDataMessage(entry.Id, offset, length, parts));
                for (var part = 0; part < parts; part++)
                {
                    var start = part * FileProtocol.PartBytes;
                    await channel.SendPartAsync(buffer.AsMemory(start, Math.Min(FileProtocol.PartBytes, length - start)));
                }
            }
            finally
            {
                channel.ExitBinary();
            }

            lock (_gate)
            {
                if (!ReferenceEquals(_current, current))
                {
                    return null;
                }

                current.Sent = offset + length;
            }
        }
    }

    /// <summary>Finishes the item on its way (if it still is this session's) and offers the next.</summary>
    private void Finish(Current current, OutboxState state, string? error)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_current, current))
            {
                return;
            }

            _current = null;
        }

        current.Stop.Cancel();
        if (service.Outbox.Finish(current.Entry, state, error, deviceName()))
        {
            service.ItemFinished(deviceName(), current.Entry.Kind, current.Entry.Bytes, state);
        }

        Kick();
    }

    /// <summary>The file, for reading, sharing it with whoever else has it open; null when it can't be opened.</summary>
    private static SafeFileHandle? Open(string path)
    {
        try
        {
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsConnectionGone(Exception ex) => ex is WebSocketException or ObjectDisposedException or IOException or OperationCanceledException;
}

/// <summary>The owner's words for things sent to the phone (M2.4): Activity, the console and the tray. Counts and sizes, never names.</summary>
internal static class SendWords
{
    public static string Describe(SendReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        if (report.Delivered == 0)
        {
            return report.Failed == 1 ? $"Send to iPhone: nothing reached {device}; one item couldn't go." : $"Send to iPhone: nothing reached {device}; {report.Failed} items couldn't go.";
        }

        var line = $"Send to iPhone: {device} received {SendService.ItemsWords(report.Photos, report.Videos, report.Files)} ({PhotoWords.Size(report.Bytes)}).";
        if (report.Failed > 0)
        {
            line += report.Failed == 1 ? " One more couldn't go." : $" {report.Failed} more couldn't go.";
        }

        return line;
    }

    /// <summary>What was added, in the owner's words ("2 photos wait for your iPhone"); null when nothing was skipped and nothing added.</summary>
    public static string Added(OutboxAddResult result, bool phoneConnected)
    {
        var parts = new List<string>();
        if (result.Added > 0)
        {
            var what = result.Added == 1 ? "1 item" : $"{result.Added} items";
            parts.Add(phoneConnected ? $"Sending {what} to your iPhone." : $"{what} {(result.Added == 1 ? "waits" : "wait")} for your iPhone: open Companion on it to receive {(result.Added == 1 ? "it" : "them")}.");
        }

        if (result.Folders > 0)
        {
            parts.Add(result.Folders == 1 ? "A folder was skipped: send the files inside it." : $"{result.Folders} folders were skipped: send the files inside them.");
        }

        if (result.TooLarge > 0)
        {
            parts.Add($"{Count(result.TooLarge)} larger than {FileProtocol.MaxFileBytes / (1024 * 1024)} MB {(result.TooLarge == 1 ? "was" : "were")} skipped.");
        }

        if (result.Empty > 0)
        {
            parts.Add($"{Count(result.Empty)} empty {(result.Empty == 1 ? "was" : "were")} skipped.");
        }

        if (result.Unreadable > 0)
        {
            parts.Add($"{Count(result.Unreadable)} couldn't be read and {(result.Unreadable == 1 ? "was" : "were")} skipped.");
        }

        if (result.OverLimit > 0)
        {
            parts.Add($"{Count(result.OverLimit)} more than {FileProtocol.MaxWaiting} at once {(result.OverLimit == 1 ? "was" : "were")} skipped.");
        }

        return string.Join(" ", parts);

        static string Count(int n) => n == 1 ? "1 file" : $"{n} files";
    }
}
