using Companion.Core.Files;

namespace Companion.Host;

/// <summary>Where an item the owner sends to the phone is (M2.4).</summary>
public enum OutboxState
{
    /// <summary>Waiting for a session of the phone (Companion open on it).</summary>
    Waiting,

    /// <summary>On its way to the phone.</summary>
    Sending,

    /// <summary>The phone has all of it.</summary>
    Delivered,

    /// <summary>It couldn't go: the file changed or couldn't be read, or the phone declined it.</summary>
    Failed,

    /// <summary>The owner cancelled it on the PC, or dismissed it on the phone.</summary>
    Cancelled,

    /// <summary>It waited longer than <see cref="FileProtocol.WaitLimit"/>.</summary>
    Expired,
}

/// <summary>An item as the window shows it (M2.4). The name is for the owner's own window only: never logged.</summary>
public sealed record OutboxItem(int Id, string Name, string Kind, long Bytes, OutboxState State, long Sent, string? Error, string? Device, DateTimeOffset Added);

/// <summary>What became of files the owner added (M2.4): how many wait now, and why the others didn't.</summary>
public sealed record OutboxAddResult(int Added, int Folders, int Empty, int TooLarge, int Unreadable, int OverLimit)
{
    public int Skipped => Folders + Empty + TooLarge + Unreadable + OverLimit;
}

/// <summary>
/// What the owner sends from the PC to the phone (M2.4), from drag and drop onto Companion's window, Explorer's Send to, a
/// file dialog or the console. Kept for the app's lifetime (a host restart keeps it), in memory only: the files stay where
/// they are and are read when they go. Only what the owner chose is ever in it; a phone can't add, ask for or read
/// anything. Items wait at most <see cref="FileProtocol.WaitLimit"/> for a session of the phone.
/// </summary>
public sealed class Outbox(TimeProvider? time = null)
{
    /// <summary>Finished items the window keeps showing (the latest).</summary>
    public const int RecentKept = 20;

    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private int _lastId;
    private volatile bool _notifyPhone = true;
    private int _announcedUpTo;

    public TimeProvider Time { get; } = time ?? TimeProvider.System;

    /// <summary>Something changed (an item added, on its way, finished): the window refreshes. Raised outside any lock.</summary>
    public event Action? Changed;

    /// <summary>New items wait: the session of the phone (if any) takes them, else the phone is notified.</summary>
    internal event Action? Waiting;

    /// <summary>The owner cancelled an item that is on its way: the session sending it stops.</summary>
    internal event Action<int>? CancelRequested;

    /// <summary>The owner's choice (Settings): notify iPhones that turned notifications on when something waits for them.</summary>
    public bool NotifyPhone
    {
        get => _notifyPhone;
        set => _notifyPhone = value;
    }

    /// <summary>Items waiting or on their way, then the latest finished ones.</summary>
    public IReadOnlyList<OutboxItem> Items
    {
        get
        {
            lock (_gate)
            {
                ExpireWaiting();
                return [.. _entries.Where(e => e.IsActive).Concat(_entries.Where(e => !e.IsActive).Reverse()).Select(e => e.View())];
            }
        }
    }

    /// <summary>Items waiting or on their way.</summary>
    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count(e => e.IsActive);
            }
        }
    }

    /// <summary>
    /// Adds files the owner chose: full paths of regular files, 1 byte to <see cref="FileProtocol.MaxFileBytes"/> each, at
    /// most <see cref="FileProtocol.MaxWaiting"/> waiting at once. Folders and anything else are counted, not added.
    /// </summary>
    public OutboxAddResult Add(IEnumerable<string> paths)
    {
        int added = 0, folders = 0, empty = 0, tooLarge = 0, unreadable = 0, overLimit = 0;
        var accepted = new List<Entry>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string path;
            long bytes;
            try
            {
                path = Path.GetFullPath(raw);
                if (Directory.Exists(path))
                {
                    folders++;
                    continue;
                }

                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                {
                    unreadable++;
                    continue;
                }

                bytes = info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                unreadable++;
                continue;
            }

            if (bytes == 0)
            {
                empty++;
                continue;
            }

            if (bytes > FileProtocol.MaxFileBytes)
            {
                tooLarge++;
                continue;
            }

            var (kind, mime) = FileTypes.Of(path);
            accepted.Add(new Entry(0, path, FileTypes.DisplayName(path), kind, mime, bytes, Time.GetUtcNow()));
        }

        lock (_gate)
        {
            ExpireWaiting();
            var room = FileProtocol.MaxWaiting - _entries.Count(e => e.IsActive);
            foreach (var entry in accepted)
            {
                if (room <= 0)
                {
                    overLimit++;
                    continue;
                }

                entry.Id = ++_lastId;
                _entries.Add(entry);
                added++;
                room--;
            }

            Trim();
        }

        if (added > 0)
        {
            Changed?.Invoke();
            Waiting?.Invoke();
        }

        return new OutboxAddResult(added, folders, empty, tooLarge, unreadable, overLimit);
    }

    /// <summary>Cancels an item that waits or is on its way (the session sending it stops).</summary>
    public void Cancel(int id)
    {
        bool wasSending;
        lock (_gate)
        {
            if (_entries.Find(e => e.Id == id && e.IsActive) is not { } entry)
            {
                return;
            }

            wasSending = entry.State == OutboxState.Sending;
            entry.Finish(OutboxState.Cancelled, FileProtocol.CancelErrors.Cancelled, null, Time.GetUtcNow());
            Trim();
        }

        if (wasSending)
        {
            CancelRequested?.Invoke(id);
        }

        Changed?.Invoke();
    }

    /// <summary>Cancels everything waiting or on its way.</summary>
    public void CancelAll()
    {
        List<int> sending;
        lock (_gate)
        {
            var active = _entries.Where(e => e.IsActive).ToList();
            if (active.Count == 0)
            {
                return;
            }

            sending = [.. active.Where(e => e.State == OutboxState.Sending).Select(e => e.Id)];
            foreach (var entry in active)
            {
                entry.Finish(OutboxState.Cancelled, FileProtocol.CancelErrors.Cancelled, null, Time.GetUtcNow());
            }

            Trim();
        }

        foreach (var id in sending)
        {
            CancelRequested?.Invoke(id);
        }

        Changed?.Invoke();
    }

    /// <summary>Forgets the finished items the window lists.</summary>
    public void ClearFinished()
    {
        lock (_gate)
        {
            if (_entries.RemoveAll(e => !e.IsActive) == 0)
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Counts of what waits, by kind, for a notification: photos, videos, other files.</summary>
    internal (int Photos, int Videos, int Files, int HighestId) WaitingSummary()
    {
        lock (_gate)
        {
            ExpireWaiting();
            var waiting = _entries.Where(e => e.State == OutboxState.Waiting).ToList();
            return (
                waiting.Count(e => e.Kind == FileProtocol.Kinds.Photo),
                waiting.Count(e => e.Kind == FileProtocol.Kinds.Video),
                waiting.Count(e => e.Kind == FileProtocol.Kinds.File),
                waiting.Count == 0 ? 0 : waiting.Max(e => e.Id));
        }
    }

    /// <summary>
    /// The first waiting item, now on its way; null when none waits. Raises nothing (its caller holds a lock of its own):
    /// the caller calls <see cref="RaiseChanged"/> afterwards.
    /// </summary>
    internal Entry? TakeNext()
    {
        lock (_gate)
        {
            ExpireWaiting();
            var next = _entries.Find(e => e.State == OutboxState.Waiting);
            if (next is not null)
            {
                next.State = OutboxState.Sending;
                next.Sent = 0;
                next.ShownPercent = -1;
                next.Error = null;
            }

            return next;
        }
    }

    /// <summary>Tells the window something changed.</summary>
    internal void RaiseChanged() => Changed?.Invoke();

    /// <summary>How far an item on its way is (the window shows it); raised at most at every whole percent.</summary>
    internal void Progress(Entry entry, long sent)
    {
        bool raise;
        lock (_gate)
        {
            if (entry.State != OutboxState.Sending)
            {
                return;
            }

            entry.Sent = sent;
            var percent = (int)(sent * 100 / Math.Max(1, entry.Bytes));
            raise = percent != entry.ShownPercent;
            entry.ShownPercent = percent;
        }

        if (raise)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>An item on its way is finished: delivered, failed or cancelled. False when it was finished already (the owner cancelled it).</summary>
    internal bool Finish(Entry entry, OutboxState state, string? error, string? device)
    {
        lock (_gate)
        {
            if (entry.State != OutboxState.Sending)
            {
                return false;
            }

            entry.Finish(state, error, device, Time.GetUtcNow());
            Trim();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>An item on its way waits again (its session ended): the next session offers it again.</summary>
    internal void Requeue(Entry entry)
    {
        lock (_gate)
        {
            if (entry.State != OutboxState.Sending)
            {
                return;
            }

            entry.State = OutboxState.Waiting;
        }

        Changed?.Invoke();
        // It waits again: a session that can take it does, else the phone hears of it (unless it was told already).
        Waiting?.Invoke();
    }

    /// <summary>
    /// Whether the waiting items up to <paramref name="highestId"/> include some the phone wasn't told of yet; if so, they
    /// count as told from now on. Kept with the outbox (the app's lifetime), so a restarted host doesn't repeat them.
    /// </summary>
    internal bool TryAnnounce(int highestId)
    {
        lock (_gate)
        {
            if (highestId <= _announcedUpTo)
            {
                return false;
            }

            _announcedUpTo = highestId;
            return true;
        }
    }

    /// <summary>Items that waited too long are let go (under <see cref="_gate"/>).</summary>
    private void ExpireWaiting()
    {
        var now = Time.GetUtcNow();
        foreach (var entry in _entries.Where(e => e.State == OutboxState.Waiting && now - e.Added > FileProtocol.WaitLimit))
        {
            entry.Finish(OutboxState.Expired, null, null, now);
        }
    }

    /// <summary>Keeps the latest finished items only (under <see cref="_gate"/>).</summary>
    private void Trim()
    {
        var finished = _entries.Where(e => !e.IsActive).OrderBy(e => e.Finished).ToList();
        foreach (var old in finished.Take(Math.Max(0, finished.Count - RecentKept)))
        {
            _entries.Remove(old);
        }
    }

    /// <summary>One item; its state changes only under the outbox's lock.</summary>
    internal sealed class Entry(int id, string path, string name, string kind, string mime, long bytes, DateTimeOffset added)
    {
        public int Id { get; set; } = id;

        public string Path { get; } = path;

        public string Name { get; } = name;

        public string Kind { get; } = kind;

        public string Mime { get; } = mime;

        public long Bytes { get; } = bytes;

        public DateTimeOffset Added { get; } = added;

        public OutboxState State { get; set; } = OutboxState.Waiting;

        public long Sent { get; set; }

        public string? Error { get; set; }

        public string? Device { get; set; }

        public DateTimeOffset Finished { get; set; }

        public int ShownPercent { get; set; } = -1;

        public bool IsActive => State is OutboxState.Waiting or OutboxState.Sending;

        public void Finish(OutboxState state, string? error, string? device, DateTimeOffset at)
        {
            State = state;
            Error = error;
            Device = device;
            Finished = at;
            if (state == OutboxState.Delivered)
            {
                Sent = Bytes;
            }
        }

        public OutboxItem View() => new(Id, Name, Kind, Bytes, State, Sent, Error, Device, Added);
    }
}
