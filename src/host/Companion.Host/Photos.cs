using System.Net.WebSockets;
using Companion.Core.Photos;
using Companion.Core.Protocol;

namespace Companion.Host;

/// <summary>
/// A finished send of photos (M2.3), for Activity and the console: how many were saved and what the PC showed. Never a
/// file name, a path of a photo or anything of its content; <paramref name="Folder"/> is the owner's own folder, in words.
/// </summary>
/// <param name="Shown">A code from <see cref="PhotoProtocol.Shown"/>.</param>
/// <param name="Interrupted">The session ended before the phone said the send was over: nothing was shown.</param>
/// <param name="Heic">At least one saved photo is HEIC, which Windows opens only with Microsoft's HEIF and HEVC extensions.</param>
public sealed record PhotoBatchReport(string? DeviceName, int Saved, int Failed, long Bytes, string Shown, string Folder, bool Interrupted, bool Heic);

/// <summary>
/// Photos from paired phones on this PC (M2.3), shared by every connection: the owner's settings, where photos are written,
/// how they are shown, and the report of every send. Each connection has its own <see cref="PhotoSession"/>.
/// </summary>
/// <remarks>
/// Who may send a photo: a session granted the <c>photos</c> feature (HTTPS, a device paired over HTTPS, an approved
/// network: <see cref="FeaturePolicy"/>), while the owner's switch (<see cref="Access"/>) is on. Turning it off stops a
/// photo on its way, and every connected phone hears it.
/// </remarks>
public sealed class PhotoService : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<PhotoSession> _sessions = [];

    /// <param name="freeSpace">The free bytes on a folder's drive, or null when unknown (tests give their own).</param>
    public PhotoService(PhotoAccess access, IPhotoShell shell, TimeProvider? time = null, Func<string, long?>? freeSpace = null)
    {
        Access = access;
        Shell = shell;
        Time = time ?? TimeProvider.System;
        Store = new PhotoStore(Time, freeSpace);
        Access.Changed += OnAccessChanged;
    }

    /// <summary>A send of photos ended (from a worker thread): counts and what was shown, never names or contents.</summary>
    public event Action<PhotoBatchReport>? BatchFinished;

    /// <summary>The owner's settings on the PC. Only the PC changes them.</summary>
    public PhotoAccess Access { get; }

    public IPhotoShell Shell { get; }

    public TimeProvider Time { get; }

    internal PhotoStore Store { get; }

    internal void Register(PhotoSession session)
    {
        lock (_gate)
        {
            if (!_sessions.Contains(session))
            {
                _sessions.Add(session);
            }
        }
    }

    internal void Unregister(PhotoSession session)
    {
        lock (_gate)
        {
            _sessions.Remove(session);
        }
    }

    internal void Raise(PhotoBatchReport report) => BatchFinished?.Invoke(report);

    private void OnAccessChanged()
    {
        PhotoSession[] sessions;
        lock (_gate)
        {
            sessions = [.. _sessions];
        }

        foreach (var session in sessions)
        {
            _ = session.AccessChangedAsync();
        }
    }

    public void Dispose() => Access.Changed -= OnAccessChanged;
}

/// <summary>
/// Writes received photos into the owner's folder (M2.3). The PC chooses every name (<see cref="PhotoFileNames"/>) and
/// the extension comes from the format the bytes are; a photo is written under a temporary name and renamed when whole,
/// so nothing partial ever carries a photo's name, and an existing file is never overwritten.
/// </summary>
internal sealed class PhotoStore(TimeProvider time, Func<string, long?>? freeSpace = null)
{
    /// <summary>Room left on the drive after a photo, so a full drive never ends up completely full because of Companion.</summary>
    public const long Reserve = 64L * 1024 * 1024;

    /// <summary>Whether a photo of <paramref name="bytes"/> can go into <paramref name="folder"/> (creating it): null, or the code why not.</summary>
    public string? Check(string folder, long bytes)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PhotoProtocol.Errors.WriteFailed;
        }

        var free = (freeSpace ?? FreeSpace)(folder);
        return free is { } available && available < bytes + Reserve ? PhotoProtocol.Errors.NoSpace : null;
    }

    /// <summary>
    /// Writes the photo; its full path, or the code why it couldn't. Asynchronous: a large photo on a slow disk never holds
    /// a thread the sessions' receive loops need.
    /// </summary>
    public async Task<(string? Path, string? Error)> SaveAsync(string folder, ReadOnlyMemory<byte> photo, ImageFormat format)
    {
        string temporary;
        try
        {
            Directory.CreateDirectory(folder);
            temporary = Path.Combine(folder, $".companion-{Guid.NewGuid():N}.tmp");
            await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            await stream.WriteAsync(photo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, IsDiskFull(ex) ? PhotoProtocol.Errors.NoSpace : PhotoProtocol.Errors.WriteFailed);
        }

        try
        {
            var arrived = time.GetLocalNow();
            for (var attempt = 0; attempt < PhotoFileNames.MaxTries; attempt++)
            {
                var path = Path.Combine(folder, PhotoFileNames.Candidate(arrived, format, attempt));
                if (File.Exists(path))
                {
                    continue;
                }

                try
                {
                    File.Move(temporary, path, overwrite: false);
                    return (path, null);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Taken a moment ago (another photo in the same second): the next name.
                }
            }

            return (null, PhotoProtocol.Errors.WriteFailed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, PhotoProtocol.Errors.WriteFailed);
        }
        finally
        {
            TryDelete(temporary); // Only left over when the rename failed.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 112 or 39; // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    private static long? FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // Unknown: the write itself says whether there was room.
        }
    }
}

/// <summary>What a binary message did to a session's photo (M2.3).</summary>
internal enum PhotoBinary
{
    /// <summary>A part of the photo arriving: kept and acknowledged.</summary>
    Taken,

    /// <summary>A part the phone sent before it heard that the PC stopped its photo: discarded.</summary>
    Discarded,

    /// <summary>No photo is arriving: binary messages are for an accepted photo only (close 1003).</summary>
    Unexpected,

    /// <summary>Empty, or more bytes than the photo offered (close 4000).</summary>
    Overflow,
}

/// <summary>How a connection sends photo answers. Each call sends one complete WebSocket message.</summary>
internal interface IPhotoChannel
{
    Task SendStateAsync(PhotoStateMessage state);

    Task SendAcceptAsync(PhotoAcceptMessage accept);

    Task SendAckAsync(PhotoAckMessage ack);

    Task SendResultAsync(PhotoResultMessage result);

    Task SendDoneAsync(PhotoDoneMessage done);
}

/// <summary>
/// Photos from one connection (M2.3): offer, accept, parts, save, and the end of the owner's send. The receive loop calls
/// the <c>On…</c> methods; they only copy bytes and answer. Checking the folder, writing files and showing them run in
/// order on a worker (one job after the other), never on the receive loop, so the touchpad and pongs keep flowing.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One photo at a time: a second offer before the first one's result is <c>busy</c>, never queued.</item>
/// <item>A photo lives in memory until all of it arrived and its bytes proved to be a photo; only then is a file written.
/// Cancel, a timeout, the owner's switch and every end of the session drop it: nothing partial is ever on disk.</item>
/// <item>Photos are shown only when the phone says the owner's send is over (<c>photo.end</c>), never when a session ends.</item>
/// </list>
/// </remarks>
internal sealed class PhotoSession(PhotoService service, IPhotoChannel channel, Func<string?> deviceName)
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private Task _work = Task.CompletedTask;
    private bool _started;
    private bool _ended;
    private bool _stateSent;
    private bool _lastState;
    private int _lastId;
    private int _strays;
    private Photo? _photo;

    // The owner's sends still open (the latest last): a new send may start before the PC finished showing the one
    // before it. Bounded: the oldest is let go (not shown) past MaxOpenBatches.
    private readonly List<Batch> _batches = [];
    private const int MaxOpenBatches = 4;

    private enum Stage
    {
        /// <summary>Offered; the worker checks the folder and room before the PC accepts it.</summary>
        Preparing,

        /// <summary>Accepted; its parts arrive.</summary>
        Receiving,

        /// <summary>All of it arrived; the worker writes it.</summary>
        Saving,
    }

    /// <summary>The photo of this session between its offer and its result. Its bytes are in memory only.</summary>
    private sealed class Photo(int id, int bytes, Batch batch, string folder, long offeredAt)
    {
        public int Id { get; } = id;

        public int Bytes { get; } = bytes;

        public Batch Batch { get; } = batch;

        public string Folder { get; } = folder;

        public Stage Stage { get; set; } = Stage.Preparing;

        public byte[]? Data { get; set; }

        public int Received { get; set; }

        public int Parts { get; set; }

        public ImageFormat? Format { get; set; }

        public long LastActivity { get; set; } = offeredAt;
    }

    /// <summary>One send of the owner's: the photos of it saved so far.</summary>
    private sealed class Batch(int id)
    {
        public int Id { get; } = id;

        public List<string> Saved { get; } = [];

        public long Bytes { get; set; }

        public int Failed { get; set; }

        public bool Heic { get; set; }
    }

    private string? DeviceName => deviceName();

    /// <summary>A photo is being prepared, received or saved (for tests).</summary>
    internal bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _photo is not null;
            }
        }
    }

    /// <summary>The session is active with the <c>photos</c> feature: from now on it hears <c>photo.state</c>.</summary>
    public async Task StartAsync()
    {
        lock (_gate)
        {
            if (_ended || _started)
            {
                return;
            }

            _started = true;
        }

        service.Register(this);
        await PushStateAsync();
    }

    public async Task OnOfferAsync(PhotoOfferMessage offer)
    {
        var settings = service.Access.Settings;
        string? refusal = null;
        Photo? photo = null;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _strays = 0; // Every part of a photo the PC stopped came before this offer: the phone heard the answer first.
            if (offer.Id <= _lastId)
            {
                refusal = PhotoProtocol.Errors.Duplicate;
            }
            else
            {
                _lastId = offer.Id;
                refusal = _photo is not null ? PhotoProtocol.Errors.Busy
                    : !settings.Enabled ? PhotoProtocol.Errors.Disabled
                    : offer.Bytes > PhotoProtocol.MaxPhotoBytes ? PhotoProtocol.Errors.TooLarge
                    : null;
                if (refusal is null)
                {
                    photo = _photo = new Photo(offer.Id, offer.Bytes, OpenBatch(offer.Batch), settings.Folder, service.Time.GetTimestamp());
                }
                else if (FindBatch(offer.Batch) is { } refusedIn)
                {
                    refusedIn.Failed++;
                }
            }
        }

        if (photo is null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(offer.Id, false, refusal));
            return;
        }

        Enqueue(() => PrepareAsync(photo));
    }

    /// <summary>
    /// A binary message: the next part of the photo arriving, copied at once (the receive buffer is reused) and
    /// acknowledged. Its first bytes decide whether it is a photo at all.
    /// </summary>
    public async Task<PhotoBinary> OnBinaryAsync(ReadOnlyMemory<byte> part)
    {
        int id;
        int index = -1;
        string? stop = null;
        Photo? complete = null;
        lock (_gate)
        {
            if (_ended)
            {
                return PhotoBinary.Discarded;
            }

            if (_photo is not { Stage: Stage.Receiving, Data: { } data } photo)
            {
                if (_photo is { Stage: Stage.Saving } || part.Length == 0)
                {
                    return PhotoBinary.Overflow;
                }

                if (_strays > 0)
                {
                    _strays--;
                    return PhotoBinary.Discarded;
                }

                return PhotoBinary.Unexpected;
            }

            if (part.Length == 0 || part.Length > PhotoProtocol.PartBytes || photo.Received + part.Length > photo.Bytes)
            {
                return PhotoBinary.Overflow;
            }

            part.Span.CopyTo(data.AsSpan(photo.Received));
            photo.Received += part.Length;
            photo.LastActivity = service.Time.GetTimestamp();
            id = photo.Id;
            index = photo.Parts++;
            if (photo.Format is null && (photo.Received >= ImageFormats.HeadBytes || photo.Received == photo.Bytes))
            {
                photo.Format = ImageFormats.Detect(data.AsSpan(0, Math.Min(photo.Received, ImageFormats.HeadBytes)));
                if (photo.Format is null)
                {
                    // Not a photo: stopped now, not after the whole of it. Parts already on their way are discarded.
                    stop = PhotoProtocol.Errors.NotImage;
                    Drop(photo);
                    _strays = PhotoProtocol.MaxInFlight;
                }
            }

            if (stop is null && photo.Received == photo.Bytes)
            {
                photo.Stage = Stage.Saving;
                complete = photo;
            }
        }

        if (stop is not null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(id, false, stop));
            return PhotoBinary.Taken;
        }

        await channel.SendAckAsync(new PhotoAckMessage(id, index));
        if (complete is not null)
        {
            Enqueue(() => SaveAsync(complete));
        }

        return PhotoBinary.Taken;
    }

    public async Task OnCancelAsync(PhotoCancelMessage cancel)
    {
        Photo? cancelled = null;
        lock (_gate)
        {
            // A photo being saved already arrived whole: its result says what happened to it.
            if (_photo is { Stage: Stage.Preparing or Stage.Receiving } photo && photo.Id == cancel.Id)
            {
                cancelled = photo;
                Drop(photo);
            }
        }

        if (cancelled is not null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(cancel.Id, false, PhotoProtocol.Errors.Cancelled));
        }
    }

    /// <summary>The owner's send is over: after the photos before it are saved, show them as the owner chose.</summary>
    public Task OnEndAsync(PhotoEndMessage end)
    {
        Enqueue(() => FinishAsync(end.Batch));
        return Task.CompletedTask;
    }

    /// <summary>Called for every message the session receives: abandons a photo with nothing new for 30 seconds.</summary>
    public async Task CheckTimeoutsAsync()
    {
        Photo? expired = null;
        lock (_gate)
        {
            if (_photo is { Stage: Stage.Preparing or Stage.Receiving } photo
                && service.Time.GetElapsedTime(photo.LastActivity) >= PhotoProtocol.IdleTimeout)
            {
                expired = photo;
                _strays = photo.Stage == Stage.Receiving ? PhotoProtocol.MaxInFlight : 0;
                Drop(photo);
            }
        }

        if (expired is not null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(expired.Id, false, PhotoProtocol.Errors.Timeout));
        }
    }

    /// <summary>
    /// The session ended (any reason): a photo arriving is dropped, nothing is shown, and a send left unfinished is
    /// reported (after a save still under way) so the owner knows where its photos are.
    /// </summary>
    public void Abort()
    {
        List<Batch> unfinished;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            if (_photo is { Stage: not Stage.Saving } photo)
            {
                Drop(photo);
            }

            unfinished = [.. _batches];
            _batches.Clear();
        }

        service.Unregister(this);
        foreach (var batch in unfinished)
        {
            Enqueue(() =>
            {
                Report(batch, PhotoProtocol.Shown.None, interrupted: true);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>The owner changed the settings: off stops a photo on its way, and the phone hears the switch at once.</summary>
    internal async Task AccessChangedAsync()
    {
        Photo? stopped = null;
        lock (_gate)
        {
            if (_ended || !_started)
            {
                return;
            }

            if (!service.Access.Enabled && _photo is { Stage: Stage.Preparing or Stage.Receiving } photo)
            {
                stopped = photo;
                _strays = photo.Stage == Stage.Receiving ? PhotoProtocol.MaxInFlight : 0;
                Drop(photo);
            }
        }

        try
        {
            if (stopped is not null)
            {
                await channel.SendResultAsync(new PhotoResultMessage(stopped.Id, false, PhotoProtocol.Errors.Disabled));
            }

            await PushStateAsync();
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            // The connection went away meanwhile; its end path stopped everything.
        }
    }

    /// <summary>Sends <c>photo.state</c> when it differs from the last one sent; serialized, always the latest value.</summary>
    private async Task PushStateAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            bool enabled;
            lock (_gate)
            {
                enabled = service.Access.Enabled;
                if (_ended || !_started || (_stateSent && enabled == _lastState))
                {
                    return;
                }

                _stateSent = true;
                _lastState = enabled;
            }

            await channel.SendStateAsync(new PhotoStateMessage(enabled));
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>On the worker: the folder exists and has room, and memory for the photo; then the phone may send it.</summary>
    private async Task PrepareAsync(Photo photo)
    {
        var problem = service.Store.Check(photo.Folder, photo.Bytes);
        byte[]? data = null;
        if (problem is null)
        {
            try
            {
                data = GC.AllocateUninitializedArray<byte>(photo.Bytes);
            }
            catch (OutOfMemoryException)
            {
                problem = PhotoProtocol.Errors.WriteFailed;
            }
        }

        lock (_gate)
        {
            if (_ended || !ReferenceEquals(_photo, photo) || photo.Stage != Stage.Preparing)
            {
                return; // Cancelled, timed out or turned off meanwhile: its answer went out already.
            }

            if (problem is null)
            {
                photo.Data = data;
                photo.Stage = Stage.Receiving;
                photo.LastActivity = service.Time.GetTimestamp();
            }
            else
            {
                Drop(photo);
            }
        }

        await (problem is null
            ? channel.SendAcceptAsync(new PhotoAcceptMessage(photo.Id))
            : channel.SendResultAsync(new PhotoResultMessage(photo.Id, false, problem)));
    }

    /// <summary>On the worker: writes the whole photo under a name the PC chooses, then answers.</summary>
    private async Task SaveAsync(Photo photo)
    {
        var format = photo.Format!.Value;
        var (path, error) = await service.Store.SaveAsync(photo.Folder, photo.Data, format);
        lock (_gate)
        {
            photo.Data = null;
            if (ReferenceEquals(_photo, photo))
            {
                _photo = null;
            }

            if (path is not null)
            {
                photo.Batch.Saved.Add(path);
                photo.Batch.Bytes += photo.Bytes;
                photo.Batch.Heic |= format == ImageFormat.Heic;
            }
            else
            {
                photo.Batch.Failed++;
            }
        }

        await channel.SendResultAsync(path is not null
            ? new PhotoResultMessage(photo.Id, true, Format: ImageFormats.WireName(format))
            : new PhotoResultMessage(photo.Id, false, error));
    }

    /// <summary>On the worker, after every save before it: shows the send's photos as the owner chose, and answers.</summary>
    private async Task FinishAsync(int batchId)
    {
        Batch? batch;
        List<string> saved;
        lock (_gate)
        {
            batch = FindBatch(batchId);
            if (batch is not null)
            {
                _batches.Remove(batch);
            }

            saved = batch is null ? [] : [.. batch.Saved];
        }

        var shown = saved.Count == 0 ? PhotoProtocol.Shown.None : Show(saved, service.Access.Settings.After);
        if (batch is not null)
        {
            Report(batch, shown, interrupted: false);
        }

        await channel.SendDoneAsync(new PhotoDoneMessage(batchId, saved.Count, shown));
    }

    /// <summary>One photo opens in its app (its folder when that fails); several open in their folder, selected.</summary>
    private string Show(IReadOnlyList<string> saved, PhotoAfterReceive after)
    {
        try
        {
            if (after == PhotoAfterReceive.Save)
            {
                return PhotoProtocol.Shown.None;
            }

            if (after == PhotoAfterReceive.Open && saved.Count == 1 && service.Shell.Open(saved[0]))
            {
                return PhotoProtocol.Shown.Opened;
            }

            // One folder at a time: the last one written to, should the owner have changed it during the send.
            var folder = Path.GetDirectoryName(saved[^1]);
            var inFolder = saved.Where(p => string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase)).TakeLast(PhotoProtocol.MaxBatch).ToList();
            return service.Shell.Reveal(inFolder) ? PhotoProtocol.Shown.Folder : PhotoProtocol.Shown.None;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PhotoProtocol.Shown.None; // The photos are saved; Windows couldn't show them.
        }
    }

    private void Report(Batch batch, string shown, bool interrupted)
    {
        int saved;
        int failed;
        long bytes;
        bool heic;
        lock (_gate)
        {
            (saved, failed, bytes, heic) = (batch.Saved.Count, batch.Failed, batch.Bytes, batch.Heic);
        }

        if (saved + failed > 0)
        {
            service.Raise(new PhotoBatchReport(DeviceName, saved, failed, bytes, shown, PhotoSettings.Describe(service.Access.Settings.Folder), interrupted, heic));
        }
    }

    /// <summary>The open send <paramref name="id"/>, or a new one (under <see cref="_gate"/>).</summary>
    private Batch OpenBatch(int id)
    {
        if (FindBatch(id) is { } open)
        {
            return open;
        }

        var batch = new Batch(id);
        _batches.Add(batch);
        if (_batches.Count > MaxOpenBatches)
        {
            // A send the phone never ended: not shown, but Activity still says where its photos are.
            var abandoned = _batches[0];
            _batches.RemoveAt(0);
            Enqueue(() =>
            {
                Report(abandoned, PhotoProtocol.Shown.None, interrupted: true);
                return Task.CompletedTask;
            });
        }

        return batch;
    }

    private Batch? FindBatch(int id) => _batches.Find(b => b.Id == id);

    /// <summary>Lets go of a photo that won't be saved (under <see cref="_gate"/>): its bytes are dropped, its send counts it.</summary>
    private void Drop(Photo photo)
    {
        photo.Data = null;
        if (ReferenceEquals(_photo, photo))
        {
            _photo = null;
        }

        photo.Batch.Failed++;
    }

    /// <summary>Runs <paramref name="job"/> after every job before it, on the thread pool. Failures end the job, never the host.</summary>
    private void Enqueue(Func<Task> job)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ => RunAsync(job), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
        }
    }

    private static async Task RunAsync(Func<Task> job)
    {
        try
        {
            await job();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection went away (nobody to answer), or something unexpected: the next job still runs.
        }
    }

    private static bool IsConnectionGone(Exception ex) => ex is WebSocketException or ObjectDisposedException or IOException or OperationCanceledException;
}

/// <summary>Stands in when a host has no way to show photos: they are saved, nothing opens.</summary>
internal sealed class NoPhotoShell : IPhotoShell
{
    public static NoPhotoShell Instance { get; } = new();

    public bool Open(string path) => false;

    public bool Reveal(IReadOnlyList<string> paths) => false;
}

/// <summary>The dry run's shell: says what it would show, opens nothing on this PC. Counts only, never names.</summary>
internal sealed class DryRunPhotoShell(Action<string> info) : IPhotoShell
{
    public bool Open(string path)
    {
        info("[dry-run] would open the photo in its app");
        return true;
    }

    public bool Reveal(IReadOnlyList<string> paths)
    {
        info($"[dry-run] would show {paths.Count} photo(s) in their folder");
        return true;
    }
}

/// <summary>The owner's words for a finished send (M2.3): Activity, the console and the tray. Counts and sizes, never names.</summary>
internal static class PhotoWords
{
    public static string Describe(PhotoBatchReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        if (report.Saved == 0)
        {
            return $"Photos: nothing from {device} was saved.";
        }

        var what = report.Saved == 1 ? "a photo" : $"{report.Saved} photos";
        var size = Size(report.Bytes);
        var line = report.Interrupted
            ? $"Photos: {device} sent {what} ({size}) before the connection ended; {(report.Saved == 1 ? "it's" : "they're")} saved in {report.Folder}."
            : report.Shown switch
            {
                PhotoProtocol.Shown.Opened => $"Photos: {device} sent {what} ({size}); it opened on this PC. Saved in {report.Folder}.",
                PhotoProtocol.Shown.Folder => $"Photos: {device} sent {what} ({size}); {(report.Saved == 1 ? "it's" : "they're")} selected in {report.Folder}.",
                _ => $"Photos: {device} sent {what} ({size}), saved in {report.Folder}.",
            };
        if (report.Failed > 0)
        {
            line += report.Failed == 1 ? " One more wasn't saved." : $" {report.Failed} more weren't saved.";
        }

        if (report.Heic)
        {
            line += " HEIC photos need Microsoft's HEIF Image Extensions to open in Windows.";
        }

        return line;
    }

    /// <summary>"820 KB", "2.4 MB": invariant, whatever the PC's region.</summary>
    public static string Size(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Max(1, (bytes + 512) / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture)} KB"
        : $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB";
}
