using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Companion.Core.Photos;
using Companion.Core.Protocol;

namespace Companion.Host;

/// <summary>
/// A finished send of photos and videos (M2.3; videos M2.4), for Activity and the console: how many were saved and what the
/// PC showed. Never a file name, a path of a photo or anything of its content; <paramref name="Folder"/> is the owner's own
/// folder, in words.
/// </summary>
/// <param name="Saved">Photos and videos saved, together.</param>
/// <param name="Videos">How many of <paramref name="Saved"/> are videos.</param>
/// <param name="Shown">A code from <see cref="PhotoProtocol.Shown"/>.</param>
/// <param name="Interrupted">The session ended before the phone said the send was over: nothing was shown.</param>
/// <param name="Heic">At least one saved photo is HEIC, which Windows opens only with Microsoft's HEIF and HEVC extensions.</param>
public sealed record PhotoBatchReport(string? DeviceName, int Saved, int Failed, long Bytes, string Shown, string Folder, bool Interrupted, bool Heic, int Videos = 0);

/// <summary>
/// Photos and videos from paired phones on this PC (M2.3; videos and resuming M2.4), shared by every connection: the owner's
/// settings, where files are written, how they are shown, the report of every send, and the uploads a lost connection
/// interrupted, kept for a while so the same device can go on. Each connection has its own <see cref="PhotoSession"/>.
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
    private readonly Dictionary<string, ParkedUpload> _parked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompletedUpload> _completed = new(StringComparer.Ordinal);
    private ITimer? _expiry;
    private bool _disposed;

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

    /// <summary>Uploads kept for resuming (tests).</summary>
    internal int ParkedCount
    {
        get
        {
            lock (_gate)
            {
                return _parked.Count;
            }
        }
    }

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

    /// <summary>
    /// Keeps what arrived of an upload whose session ended, for <see cref="PhotoProtocol.ResumeGrace"/>, for the same device
    /// only. Its temporary file stays where it is (hidden, never under a real name).
    /// </summary>
    internal void Park(ParkedUpload upload)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                PhotoStore.TryDelete(upload.TemporaryPath);
                return;
            }

            _parked[upload.Key] = upload;
            ScheduleExpiry();
        }

        CollectExpired();
    }

    /// <summary>
    /// The upload <paramref name="key"/> of <paramref name="deviceId"/> with this size, taken out to resume; else null. A
    /// lookup only (no file work): an expired one is left for <see cref="CollectExpired"/>.
    /// </summary>
    internal ParkedUpload? TakeParked(string key, string? deviceId, long bytes)
    {
        lock (_gate)
        {
            if (deviceId is null || !_parked.TryGetValue(key, out var upload) || upload.DeviceId != deviceId || upload.Bytes != bytes
                || Time.GetUtcNow() - upload.ParkedAt >= PhotoProtocol.ResumeGrace)
            {
                return null;
            }

            _parked.Remove(key);
            return upload;
        }
    }

    /// <summary>An upload saved after its session ended: a phone offering it again hears it was saved, nothing is saved twice.</summary>
    internal void Completed(string key, string? deviceId, string path, MediaFormat format, long bytes)
    {
        if (deviceId is null)
        {
            return;
        }

        lock (_gate)
        {
            _completed[key] = new CompletedUpload(deviceId, path, format, bytes, Time.GetUtcNow());
            ScheduleExpiry();
        }
    }

    /// <summary>The saved upload <paramref name="key"/> of <paramref name="deviceId"/> with this size, taken out; else null.</summary>
    internal CompletedUpload? TakeCompleted(string key, string? deviceId, long bytes)
    {
        lock (_gate)
        {
            if (deviceId is null || !_completed.TryGetValue(key, out var done) || done.DeviceId != deviceId || done.Bytes != bytes
                || Time.GetUtcNow() - done.At >= PhotoProtocol.ResumeGrace)
            {
                return null;
            }

            _completed.Remove(key);
            return done;
        }
    }

    /// <summary>Lets go of kept uploads older than the grace and deletes their temporary files (the timer, and every lookup).</summary>
    internal void CollectExpired()
    {
        List<ParkedUpload> expired;
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            expired = [.. _parked.Values.Where(p => now - p.ParkedAt >= PhotoProtocol.ResumeGrace)];
            foreach (var upload in expired)
            {
                _parked.Remove(upload.Key);
            }

            foreach (var key in _completed.Where(c => now - c.Value.At >= PhotoProtocol.ResumeGrace).Select(c => c.Key).ToList())
            {
                _completed.Remove(key);
            }

            ScheduleExpiry();
        }

        foreach (var upload in expired)
        {
            PhotoStore.TryDelete(upload.TemporaryPath);
        }
    }

    /// <summary>One timer, for the next expiry; none while nothing is kept (under <see cref="_gate"/>).</summary>
    private void ScheduleExpiry()
    {
        _expiry?.Dispose();
        _expiry = null;
        if (_disposed || (_parked.Count == 0 && _completed.Count == 0))
        {
            return;
        }

        var next = _parked.Values.Select(p => p.ParkedAt).Concat(_completed.Values.Select(c => c.At)).Min() + PhotoProtocol.ResumeGrace;
        var due = next - Time.GetUtcNow();
        _expiry = Time.CreateTimer(_ => CollectExpired(), null, due < TimeSpan.Zero ? TimeSpan.Zero : due + TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
    }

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

    /// <summary>The host stops: kept uploads can't be resumed any more, so their temporary files go.</summary>
    public void Dispose()
    {
        List<ParkedUpload> parked;
        lock (_gate)
        {
            _disposed = true;
            _expiry?.Dispose();
            _expiry = null;
            parked = [.. _parked.Values];
            _parked.Clear();
            _completed.Clear();
        }

        Access.Changed -= OnAccessChanged;
        foreach (var upload in parked)
        {
            PhotoStore.TryDelete(upload.TemporaryPath);
        }
    }
}

/// <summary>
/// What arrived of an upload whose session ended (M2.4): <paramref name="Written"/> bytes in its temporary file, a multiple
/// of the part size, kept for its device to go on with.
/// </summary>
internal sealed record ParkedUpload(
    string Key, string? DeviceId, long Bytes, long Written, MediaFormat? Format, byte[] Head, int HeadLength, string TemporaryPath, string Folder, DateTimeOffset ParkedAt);

/// <summary>An upload saved after its session ended (M2.4): where it went, so an offer of it again is answered, not repeated.</summary>
internal sealed record CompletedUpload(string DeviceId, string Path, MediaFormat Format, long Bytes, DateTimeOffset At);

/// <summary>
/// Writes received photos and videos into the owner's folder (M2.3; streaming M2.4). What arrives goes into a hidden
/// temporary file in that folder (<c>.companion-….tmp</c>), and only a whole file whose bytes proved to be a photo or a
/// video is renamed: the PC chooses every name (<see cref="PhotoFileNames"/>) and the extension comes from the format, so
/// nothing partial ever carries a real name, and an existing file is never overwritten.
/// </summary>
internal sealed partial class PhotoStore(TimeProvider time, Func<string, long?>? freeSpace = null)
{
    /// <summary>Room left on the drive after a photo, so a full drive never ends up completely full because of Companion.</summary>
    public const long Reserve = 64L * 1024 * 1024;

    /// <summary>The file stream's buffer: writes reach the disk a megabyte at a time.</summary>
    private const int BufferBytes = 1024 * 1024;

    /// <summary>A temporary file older than this in the folder belongs to no upload any more (a crash, a power cut): it goes.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    /// <summary>Whether <paramref name="bytes"/> more can go into <paramref name="folder"/> (creating it): null, or the code why not.</summary>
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

        DeleteStale(folder);
        var free = (freeSpace ?? FreeSpace)(folder);
        return free is { } available && available < bytes + Reserve ? PhotoProtocol.Errors.NoSpace : null;
    }

    /// <summary>A new hidden temporary file in <paramref name="folder"/>, open for writing; or the code why not.</summary>
    public (string? Path, FileStream? Stream, string? Error) Create(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $".companion-{Guid.NewGuid():N}.tmp");
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferBytes, FileOptions.Asynchronous);
            try
            {
                File.SetAttributes(path, FileAttributes.Hidden);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Hidden is a courtesy; the name already says what it is.
            }

            return (path, stream, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, null, IsDiskFull(ex) ? PhotoProtocol.Errors.NoSpace : PhotoProtocol.Errors.WriteFailed);
        }
    }

    /// <summary>A kept temporary file opened again at <paramref name="written"/> bytes (anything after them cut off); or null.</summary>
    public FileStream? Reopen(string path, long written)
    {
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, BufferBytes, FileOptions.Asynchronous);
            if (stream.Length < written)
            {
                stream.Dispose();
                return null;
            }

            stream.SetLength(written);
            stream.Position = written;
            return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives a whole temporary file its real name, chosen by the PC; its full path, or the code why it couldn't. The stream
    /// is flushed and closed first.
    /// </summary>
    public async Task<(string? Path, string? Error)> FinishAsync(string temporary, FileStream stream, string folder, MediaFormat format)
    {
        try
        {
            await using (stream)
            {
                await stream.FlushAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            TryDelete(temporary);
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

                if (await MoveAsync(temporary, path))
                {
                    TryClearHidden(path);
                    return (path, null);
                }

                // Taken a moment ago (another photo in the same second): the next name.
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

    /// <summary>
    /// Renames without overwriting: true when done, false when <paramref name="path"/> is taken. A file another program
    /// holds for a moment (antivirus scanning what was just written) is tried again a few times before giving up.
    /// </summary>
    private static async Task<bool> MoveAsync(string temporary, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                return false;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33 && attempt < 10) // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
            {
                await Task.Delay(100);
            }
        }
    }

    /// <summary>Closes and deletes a temporary file that won't become a photo (cancel, a refusal, the grace over).</summary>
    public static async Task DiscardAsync(string? temporary, FileStream? stream)
    {
        if (stream is not null)
        {
            try
            {
                await stream.DisposeAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
            }
        }

        if (temporary is not null)
        {
            TryDelete(temporary);
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    internal static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 112 or 39; // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    private static void TryClearHidden(string path)
    {
        try
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.Hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes Companion's own temporary files (exactly its name pattern) left over in the folder for over a day.</summary>
    private void DeleteStale(string folder)
    {
        try
        {
            var now = time.GetUtcNow();
            foreach (var path in Directory.EnumerateFiles(folder, ".companion-*.tmp"))
            {
                if (TemporaryName().IsMatch(Path.GetFileName(path)) && now - File.GetLastWriteTimeUtc(path) > StaleAfter)
                {
                    TryDelete(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    [GeneratedRegex("^\\.companion-[0-9a-f]{32}\\.tmp$")]
    private static partial Regex TemporaryName();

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
/// Photos and videos from one connection (M2.3; videos and resuming M2.4): offer, accept, parts, save, and the end of the
/// owner's send. The receive loop calls the <c>On…</c> methods; they only check and copy bytes. Checking the folder, writing
/// the parts, giving the file its name and showing it run in order on a worker (one job after the other), never on the
/// receive loop, so the touchpad and pongs keep flowing.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One upload at a time: a second offer before the first one's result is <c>busy</c>, never queued.</item>
/// <item>What arrives goes into a hidden temporary file; a part is acknowledged once written, so the phone never runs more
/// than <see cref="PhotoProtocol.MaxInFlight"/> parts ahead of the disk. Only a whole file whose first bytes proved to be a
/// photo or a video gets a real name. Cancel, a timeout, a refusal and the owner's switch delete the temporary file.</item>
/// <item>When the session ends with an upload on its way, what was written is kept for its device
/// (<see cref="PhotoService.Park"/>); a new session of that device goes on from there (<c>resume</c>).</item>
/// <item>Photos are shown only when the phone says the owner's send is over (<c>photo.end</c>), never when a session ends.</item>
/// </list>
/// </remarks>
internal sealed class PhotoSession(PhotoService service, IPhotoChannel channel, Func<string?> deviceName, Func<string?>? deviceId = null)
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
    private Upload? _upload;

    // The owner's sends still open (the latest last): a new send may start before the PC finished showing the one
    // before it. Bounded: the oldest is let go (not shown) past MaxOpenBatches.
    private readonly List<Batch> _batches = [];
    private const int MaxOpenBatches = 4;

    private enum Stage
    {
        /// <summary>Offered; the worker checks the folder and room and opens the temporary file before the PC accepts it.</summary>
        Preparing,

        /// <summary>Accepted; its parts arrive and the worker writes them.</summary>
        Receiving,

        /// <summary>All of it arrived; the worker gives it its name.</summary>
        Saving,
    }

    /// <summary>The upload of this session between its offer and its result.</summary>
    private sealed class Upload(int id, long bytes, Batch batch, string folder, string key, long offeredAt)
    {
        public int Id { get; } = id;

        public long Bytes { get; } = bytes;

        public Batch Batch { get; } = batch;

        public string Folder { get; set; } = folder;

        /// <summary>The resume key the phone was given (M2.4).</summary>
        public string Key { get; } = key;

        public Stage Stage { get; set; } = Stage.Preparing;

        /// <summary>Bytes taken from the phone (on the receive loop).</summary>
        public long Received { get; set; }

        /// <summary>Bytes written to the temporary file (on the worker).</summary>
        public long Written { get; set; }

        /// <summary>The next part's number, counted from the start of the file.</summary>
        public int NextPart { get; set; }

        public MediaFormat? Format { get; set; }

        /// <summary>The first bytes, which decide what the file is.</summary>
        public byte[] Head { get; set; } = new byte[MediaFormats.HeadBytes];

        public int HeadLength { get; set; }

        public string? TemporaryPath { get; set; }

        public FileStream? Stream { get; set; }

        /// <summary>A kept upload this one goes on with (M2.4), until the worker opened it again.</summary>
        public ParkedUpload? Resumed { get; set; }

        /// <summary>Let go: the worker writes nothing more and deletes the temporary file.</summary>
        public bool Dropped { get; set; }

        /// <summary>The session ended: once the parts on their way are written, the upload is kept for resuming.</summary>
        public bool Parking { get; set; }

        public long LastActivity { get; set; } = offeredAt;
    }

    /// <summary>One send of the owner's: the photos and videos of it saved so far.</summary>
    private sealed class Batch(int id)
    {
        public int Id { get; } = id;

        public List<string> Saved { get; } = [];

        public long Bytes { get; set; }

        public int Failed { get; set; }

        public int Videos { get; set; }

        public bool Heic { get; set; }
    }

    private string? DeviceName => deviceName();

    private string? DeviceId => deviceId?.Invoke();

    /// <summary>An upload is being prepared, received or saved (for tests).</summary>
    internal bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _upload is not null;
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
        if (offer.Resume is not null)
        {
            service.CollectExpired(); // Outside the lock: deleting a temporary file must never hold up the receive loop.
        }

        var settings = service.Access.Settings;
        string? refusal = null;
        Upload? upload = null;
        CompletedUpload? already = null;
        Batch? batch = null;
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
                refusal = _upload is not null ? PhotoProtocol.Errors.Busy
                    : !settings.Enabled ? PhotoProtocol.Errors.Disabled
                    : offer.Bytes > PhotoProtocol.MaxVideoBytes ? PhotoProtocol.Errors.TooLarge
                    : null;
                if (refusal is null)
                {
                    batch = OpenBatch(offer.Batch);
                    already = offer.Resume is { } done ? service.TakeCompleted(done, DeviceId, offer.Bytes) : null;
                    if (already is not null)
                    {
                        // Saved after its session ended: this send has it too, and it is never saved twice.
                        batch.Saved.Add(already.Path);
                        batch.Bytes += already.Bytes;
                        batch.Videos += MediaFormats.IsVideo(already.Format) ? 1 : 0;
                        batch.Heic |= already.Format == MediaFormat.Heic;
                    }
                    else
                    {
                        var parked = offer.Resume is { } key ? service.TakeParked(key, DeviceId, offer.Bytes) : null;
                        upload = _upload = new Upload(offer.Id, offer.Bytes, batch, parked?.Folder ?? settings.Folder, parked?.Key ?? NewKey(), service.Time.GetTimestamp())
                        {
                            Resumed = parked,
                        };
                    }
                }
                else if (FindBatch(offer.Batch) is { } refusedIn)
                {
                    refusedIn.Failed++;
                }
            }
        }

        if (already is not null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(offer.Id, true, Format: MediaFormats.WireName(already.Format)));
            return;
        }

        if (upload is null)
        {
            await channel.SendResultAsync(new PhotoResultMessage(offer.Id, false, refusal));
            return;
        }

        Enqueue(() => PrepareAsync(upload));
    }

    /// <summary>
    /// A binary message: the next part of the upload, copied at once (the receive buffer is reused) and handed to the worker,
    /// which writes it and then acknowledges it. Its first bytes decide whether it is a photo or a video at all.
    /// </summary>
    public async Task<PhotoBinary> OnBinaryAsync(ReadOnlyMemory<byte> part)
    {
        int id;
        string? stop = null;
        Upload? upload;
        byte[] copy;
        int index;
        bool complete;
        lock (_gate)
        {
            if (_ended)
            {
                return PhotoBinary.Discarded;
            }

            if (_upload is not { Stage: Stage.Receiving } receiving)
            {
                if (_upload is { Stage: Stage.Saving } || part.Length == 0)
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

            upload = receiving;
            if (part.Length == 0 || part.Length > PhotoProtocol.PartBytes || upload.Received + part.Length > upload.Bytes)
            {
                return PhotoBinary.Overflow;
            }

            if (upload.HeadLength < MediaFormats.HeadBytes)
            {
                var take = Math.Min(part.Length, MediaFormats.HeadBytes - upload.HeadLength);
                part.Span[..take].CopyTo(upload.Head.AsSpan(upload.HeadLength));
                upload.HeadLength += take;
            }

            upload.Received += part.Length;
            upload.LastActivity = service.Time.GetTimestamp();
            id = upload.Id;
            index = upload.NextPart++;
            complete = upload.Received == upload.Bytes;
            if (upload.Format is null && (upload.HeadLength >= MediaFormats.HeadBytes || complete))
            {
                upload.Format = MediaFormats.Detect(upload.Head.AsSpan(0, upload.HeadLength));
                stop = upload.Format is not { } format ? PhotoProtocol.Errors.NotImage
                    : upload.Bytes > MediaFormats.MaxBytes(format) ? PhotoProtocol.Errors.TooLarge
                    : null;
                if (stop is not null)
                {
                    // Not one the PC keeps: stopped now, not after the whole of it. Parts already on their way are discarded.
                    Drop(upload);
                    _strays = PhotoProtocol.MaxInFlight;
                }
            }

            if (stop is null && complete)
            {
                upload.Stage = Stage.Saving;
            }

            copy = ArrayPool<byte>.Shared.Rent(part.Length);
            part.Span.CopyTo(copy);
        }

        if (stop is not null)
        {
            ArrayPool<byte>.Shared.Return(copy);
            Answer(new PhotoResultMessage(id, false, stop));
            return PhotoBinary.Taken;
        }

        var length = part.Length;
        Enqueue(() => WriteAsync(upload, copy, length, index, complete));
        return PhotoBinary.Taken;
    }

    public Task OnCancelAsync(PhotoCancelMessage cancel)
    {
        Upload? cancelled = null;
        lock (_gate)
        {
            // An upload being saved already arrived whole: its result says what happened to it.
            if (_upload is { Stage: Stage.Preparing or Stage.Receiving } upload && upload.Id == cancel.Id)
            {
                cancelled = upload;
                Drop(upload);
            }
        }

        if (cancelled is not null)
        {
            Answer(new PhotoResultMessage(cancel.Id, false, PhotoProtocol.Errors.Cancelled));
        }

        return Task.CompletedTask;
    }

    /// <summary>The owner's send is over: after the photos before it are saved, show them as the owner chose.</summary>
    public Task OnEndAsync(PhotoEndMessage end)
    {
        Enqueue(() => FinishAsync(end.Batch));
        return Task.CompletedTask;
    }

    /// <summary>Called for every message the session receives: abandons an upload with nothing new for 30 seconds.</summary>
    public Task CheckTimeoutsAsync()
    {
        Upload? expired = null;
        lock (_gate)
        {
            if (_upload is { Stage: Stage.Preparing or Stage.Receiving } upload
                && service.Time.GetElapsedTime(upload.LastActivity) >= PhotoProtocol.IdleTimeout)
            {
                expired = upload;
                _strays = upload.Stage == Stage.Receiving ? PhotoProtocol.MaxInFlight : 0;
                Drop(upload);
            }
        }

        if (expired is not null)
        {
            Answer(new PhotoResultMessage(expired.Id, false, PhotoProtocol.Errors.Timeout));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The session ended (any reason): an upload on its way is kept for its device to resume (M2.4) once the parts already
    /// here are written (unless <paramref name="keepForResume"/> is false: the session broke the protocol or was revoked),
    /// one being saved finishes, nothing is shown, and a send left unfinished is reported (after the jobs still under way)
    /// so the owner knows where its photos are.
    /// </summary>
    public void Abort(bool keepForResume = true)
    {
        List<Batch> unfinished;
        Upload? parking = null;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            if (keepForResume && _upload is { Stage: Stage.Receiving } receiving && DeviceId is not null)
            {
                receiving.Parking = true;
                parking = receiving;
                _upload = null;
            }
            else if (_upload is { Stage: Stage.Preparing or Stage.Receiving } upload)
            {
                Drop(upload);
            }

            unfinished = [.. _batches];
            _batches.Clear();
        }

        service.Unregister(this);
        if (parking is not null)
        {
            Enqueue(() => ParkAsync(parking));
        }

        foreach (var batch in unfinished)
        {
            Enqueue(() =>
            {
                Report(batch, PhotoProtocol.Shown.None, interrupted: true);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>The owner changed the settings: off stops an upload on its way, and the phone hears the switch at once.</summary>
    internal async Task AccessChangedAsync()
    {
        Upload? stopped = null;
        lock (_gate)
        {
            if (_ended || !_started)
            {
                return;
            }

            if (!service.Access.Enabled && _upload is { Stage: Stage.Preparing or Stage.Receiving } upload)
            {
                stopped = upload;
                _strays = upload.Stage == Stage.Receiving ? PhotoProtocol.MaxInFlight : 0;
                Drop(upload);
            }
        }

        try
        {
            if (stopped is not null)
            {
                Answer(new PhotoResultMessage(stopped.Id, false, PhotoProtocol.Errors.Disabled));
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

            // M2.4: this PC takes videos too.
            await channel.SendStateAsync(new PhotoStateMessage(enabled, Videos: true));
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// On the worker: the folder exists and has room for what is left, and the temporary file is open (a kept one opened
    /// again, M2.4); then the phone may send, from where the PC is.
    /// </summary>
    private async Task PrepareAsync(Upload upload)
    {
        var parked = upload.Resumed;
        var problem = service.Store.Check(upload.Folder, upload.Bytes - (parked?.Written ?? 0));
        string? temporary = null;
        FileStream? stream = null;
        if (problem is null && parked is not null)
        {
            stream = service.Store.Reopen(parked.TemporaryPath, parked.Written);
            if (stream is null)
            {
                PhotoStore.TryDelete(parked.TemporaryPath); // Gone or changed: start over in a new file.
                parked = null;
            }
            else
            {
                temporary = parked.TemporaryPath;
            }
        }

        if (problem is null && stream is null)
        {
            (temporary, stream, problem) = service.Store.Create(upload.Folder);
        }

        var accept = false;
        var refuse = false;
        lock (_gate)
        {
            if (!_ended && ReferenceEquals(_upload, upload) && upload.Stage == Stage.Preparing && !upload.Dropped && problem is null)
            {
                accept = true;
                upload.TemporaryPath = temporary;
                upload.Stream = stream;
                upload.Resumed = null;
                if (parked is not null)
                {
                    upload.Received = upload.Written = parked.Written;
                    upload.NextPart = (int)(parked.Written / PhotoProtocol.PartBytes);
                    upload.Format = parked.Format;
                    upload.Head = parked.Head;
                    upload.HeadLength = parked.HeadLength;
                }

                upload.Stage = Stage.Receiving;
                upload.LastActivity = service.Time.GetTimestamp();
            }
            else if (problem is not null && ReferenceEquals(_upload, upload) && !upload.Dropped)
            {
                Drop(upload);
                refuse = true;
            }
        }

        if (!accept)
        {
            await PhotoStore.DiscardAsync(temporary, stream);
            if (refuse)
            {
                await channel.SendResultAsync(new PhotoResultMessage(upload.Id, false, problem));
            }

            return; // Otherwise cancelled, timed out or turned off meanwhile: its answer went out already.
        }

        await channel.SendAcceptAsync(new PhotoAcceptMessage(upload.Id, upload.Key, parked is { Written: > 0 } ? parked.Written : null));
    }

    /// <summary>On the worker: writes one part, then acknowledges it; after the last one, names the file and answers.</summary>
    private async Task WriteAsync(Upload upload, byte[] buffer, int length, int index, bool last)
    {
        string? error = null;
        try
        {
            if (upload.Dropped || upload.Stream is not { } stream)
            {
                return; // Let go meanwhile: its temporary file is deleted (or about to be).
            }

            try
            {
                await stream.WriteAsync(buffer.AsMemory(0, length));
                upload.Written += length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                error = PhotoStore.IsDiskFull(ex) ? PhotoProtocol.Errors.NoSpace : PhotoProtocol.Errors.WriteFailed;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (error is not null)
        {
            var stop = false;
            lock (_gate)
            {
                if (!upload.Dropped)
                {
                    if (!upload.Parking)
                    {
                        _strays = PhotoProtocol.MaxInFlight;
                        stop = true;
                    }

                    Drop(upload);
                }
            }

            if (stop)
            {
                await channel.SendResultAsync(new PhotoResultMessage(upload.Id, false, error));
            }

            return;
        }

        if (upload.Parking || upload.Dropped)
        {
            return; // The session is gone (ParkAsync keeps what is written), or the upload was let go meanwhile.
        }

        await channel.SendAckAsync(new PhotoAckMessage(upload.Id, index));
        if (last)
        {
            await SaveAsync(upload);
        }
    }

    /// <summary>On the worker: gives the whole file its name (the PC's choice), then answers.</summary>
    private async Task SaveAsync(Upload upload)
    {
        var format = upload.Format!.Value;
        var (path, error) = await service.Store.FinishAsync(upload.TemporaryPath!, upload.Stream!, upload.Folder, format);
        lock (_gate)
        {
            upload.Stream = null;
            if (ReferenceEquals(_upload, upload))
            {
                _upload = null;
            }

            if (path is not null)
            {
                upload.Batch.Saved.Add(path);
                upload.Batch.Bytes += upload.Bytes;
                upload.Batch.Videos += MediaFormats.IsVideo(format) ? 1 : 0;
                upload.Batch.Heic |= format == MediaFormat.Heic;
            }
            else
            {
                upload.Batch.Failed++;
            }
        }

        if (path is not null)
        {
            // The phone may not hear this answer (the connection can drop as it goes out): an offer of it again in a later
            // session, with its key, hears it was saved, and it is never saved twice.
            service.Completed(upload.Key, DeviceId, path, format, upload.Bytes);
        }

        await channel.SendResultAsync(path is not null
            ? new PhotoResultMessage(upload.Id, true, Format: MediaFormats.WireName(format))
            : new PhotoResultMessage(upload.Id, false, error));
    }

    /// <summary>
    /// On the worker, after the parts that were on their way are written: keeps the upload for its device to resume (what
    /// is written, rounded down to whole parts), or deletes it when nothing is.
    /// </summary>
    private async Task ParkAsync(Upload upload)
    {
        if (upload.Dropped || upload.Stream is not { } stream || upload.TemporaryPath is not { } temporary)
        {
            return;
        }

        var keep = upload.Written / PhotoProtocol.PartBytes * PhotoProtocol.PartBytes;
        try
        {
            await stream.FlushAsync();
            stream.SetLength(keep);
            await stream.DisposeAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            await PhotoStore.DiscardAsync(temporary, stream);
            return;
        }

        upload.Stream = null;
        if (keep == 0)
        {
            PhotoStore.TryDelete(temporary);
            return;
        }

        var headLength = (int)Math.Min(upload.HeadLength, keep);
        service.Park(new ParkedUpload(
            upload.Key, DeviceId, upload.Bytes, keep, keep >= MediaFormats.HeadBytes ? upload.Format : null, upload.Head, headLength, temporary, upload.Folder, service.Time.GetUtcNow()));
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
        int videos;
        lock (_gate)
        {
            (saved, failed, bytes, heic, videos) = (batch.Saved.Count, batch.Failed, batch.Bytes, batch.Heic, batch.Videos);
        }

        if (saved + failed > 0)
        {
            service.Raise(new PhotoBatchReport(DeviceName, saved, failed, bytes, shown, PhotoSettings.Describe(service.Access.Settings.Folder), interrupted, heic, videos));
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

    /// <summary>
    /// Lets go of an upload that won't be saved (under <see cref="_gate"/>): its send counts it, and the worker deletes its
    /// temporary file once the jobs before have run.
    /// </summary>
    private void Drop(Upload upload)
    {
        if (upload.Dropped)
        {
            return;
        }

        upload.Dropped = true;
        if (ReferenceEquals(_upload, upload))
        {
            _upload = null;
        }

        upload.Batch.Failed++;
        var resumed = upload.Resumed;
        Enqueue(async () =>
        {
            await PhotoStore.DiscardAsync(upload.TemporaryPath, upload.Stream);
            upload.Stream = null;
            if (resumed is not null)
            {
                PhotoStore.TryDelete(resumed.TemporaryPath); // Taken out to resume, then let go before it was opened.
            }
        });
    }

    /// <summary>
    /// Sends a photo's final answer (cancelled, refused, timed out, turned off) after the jobs before it, so an
    /// acknowledgement of one of its parts never comes after it.
    /// </summary>
    private void Answer(PhotoResultMessage result) => Enqueue(() => channel.SendResultAsync(result));

    /// <summary>A resume key: 16 random bytes, base64url.</summary>
    private static string NewKey() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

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

/// <summary>The owner's words for a finished send (M2.3; videos M2.4): Activity, the console and the tray. Counts and sizes, never names.</summary>
internal static class PhotoWords
{
    public static string Describe(PhotoBatchReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        if (report.Saved == 0)
        {
            return $"Photos: nothing from {device} was saved.";
        }

        var what = What(report.Saved - report.Videos, report.Videos);
        var one = report.Saved == 1;
        var size = Size(report.Bytes);
        var line = report.Interrupted
            ? $"Photos: {device} sent {what} ({size}) before the connection ended; {(one ? "it's" : "they're")} saved in {report.Folder}."
            : report.Shown switch
            {
                PhotoProtocol.Shown.Opened => $"Photos: {device} sent {what} ({size}); it opened on this PC. Saved in {report.Folder}.",
                PhotoProtocol.Shown.Folder => $"Photos: {device} sent {what} ({size}); {(one ? "it's" : "they're")} selected in {report.Folder}.",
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

    /// <summary>"a photo", "3 photos", "a video", "2 photos and a video".</summary>
    public static string What(int photos, int videos)
    {
        var photoWords = photos switch { 0 => null, 1 => "a photo", _ => $"{photos} photos" };
        var videoWords = videos switch { 0 => null, 1 => "a video", _ => $"{videos} videos" };
        return photoWords is not null && videoWords is not null ? $"{photoWords} and {videoWords}" : photoWords ?? videoWords ?? "nothing";
    }

    /// <summary>"820 KB", "2.4 MB", "1.3 GB": invariant, whatever the PC's region.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{Math.Max(1, (bytes + 512) / 1024).ToString(CultureInfo.InvariantCulture)} KB",
        < 1024L * 1024 * 1024 => $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} MB",
        _ => $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} GB",
    };
}
