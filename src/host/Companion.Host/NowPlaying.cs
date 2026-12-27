using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Companion.Core;
using Companion.Core.Media;
using Companion.Core.Protocol;

namespace Companion.Host;

/// <summary>
/// Now Playing (M2.5): what plays on the PC and its volume, for phones with the <c>media</c> feature, while the owner's
/// switch (<see cref="Access"/>) is on. Nothing here runs on its own: every read answers a phone's request.
/// </summary>
public sealed class MediaService(IMediaSource source, OwnerSwitch access)
{
    public OwnerSwitch Access { get; } = access;

    internal IMediaSource Source { get; } = source;
}

/// <summary>What a session's Now Playing needs from its connection.</summary>
internal interface IMediaChannel
{
    Task SendMediaStateAsync(MediaStateMessage state);

    Task SendMediaArtAsync(MediaArtMessage art);
}

/// <summary>
/// One session's Now Playing. Requests are worked off the receive loop, one at a time, in order: every control and the
/// latest volume first, then one read that answers all of them (a volume slider and a page asking every second never pile up
/// work). Artwork goes once per session, before the first state that names it.
/// </summary>
internal sealed class MediaSession(MediaService service, IMediaChannel channel)
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _ended = new();
    private readonly Queue<(MediaAction Action, long? PositionMs)> _controls = new();
    private readonly HashSet<string> _artSent = new(StringComparer.Ordinal);
    private int? _volumeLevel;
    private bool? _volumeMuted;
    private bool _read;
    private bool _running;

    public void OnGet() => Schedule(null, null, null);

    public void OnControl(MediaControlMessage control) => Schedule((control.Action, control.PositionMs), null, null);

    public void OnVolume(MediaVolumeMessage volume) => Schedule(null, volume.Level, volume.Muted);

    private void Schedule((MediaAction, long?)? control, int? level, bool? muted)
    {
        lock (_gate)
        {
            if (_ended.IsCancellationRequested)
            {
                return;
            }

            if (control is { } c)
            {
                _controls.Enqueue(c);
            }

            // Only the latest volume matters: a finger on the slider sends many.
            _volumeLevel = level ?? _volumeLevel;
            _volumeMuted = muted ?? _volumeMuted;
            _read = true;
            if (_running)
            {
                return;
            }

            _running = true;
        }

        _ = Task.Run(WorkAsync);
    }

    private async Task WorkAsync()
    {
        var token = _ended.Token;
        while (true)
        {
            (MediaAction Action, long? PositionMs)? control = null;
            int? level = null;
            bool? muted = null;
            var read = false;
            lock (_gate)
            {
                if (token.IsCancellationRequested)
                {
                    _running = false;
                    return;
                }

                if (_controls.Count > 0)
                {
                    control = _controls.Dequeue();
                }
                else if (_volumeLevel is not null || _volumeMuted is not null)
                {
                    (level, muted) = (_volumeLevel, _volumeMuted);
                    (_volumeLevel, _volumeMuted) = (null, null);
                }
                else if (_read)
                {
                    _read = false;
                    read = true;
                }
                else
                {
                    _running = false;
                    return;
                }
            }

            try
            {
                if (!service.Access.Enabled)
                {
                    if (read)
                    {
                        await channel.SendMediaStateAsync(new MediaStateMessage(null, null, MediaProtocol.Errors.Disabled));
                    }
                }
                else if (control is { } c)
                {
                    await service.Source.ControlAsync(c.Action, c.PositionMs, token);
                }
                else if (level is not null || muted is not null)
                {
                    await service.Source.SetVolumeAsync(level, muted, token);
                }
                else if (read)
                {
                    await SendStateAsync(token);
                }
            }
            catch (OperationCanceledException)
            {
                // The session ended; the loop sees it next time round.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Windows or the connection failed this one; the phone asks again in a second.
            }
        }
    }

    private async Task SendStateAsync(CancellationToken token)
    {
        var reading = await service.Source.ReadAsync(token);
        if (!reading.Available)
        {
            await channel.SendMediaStateAsync(new MediaStateMessage(null, null, MediaProtocol.Errors.Unavailable));
            return;
        }

        MediaSessionInfo? session = null;
        if (reading.NowPlaying is { } playing)
        {
            string? art = null;
            if (playing.Art is { } artwork && artwork.Jpeg.Length > 0)
            {
                var data = Convert.ToBase64String(artwork.Jpeg);
                if (data.Length <= MediaProtocol.MaxArtChars)
                {
                    if (_artSent.Add(artwork.Id))
                    {
                        await channel.SendMediaArtAsync(new MediaArtMessage(artwork.Id, "image/jpeg", data));
                    }

                    art = artwork.Id;
                }
            }

            session = new MediaSessionInfo(
                playing.Title,
                playing.Artist,
                playing.Album,
                MediaText.Status(playing.Status),
                Bounded(playing.PositionMs),
                Bounded(playing.DurationMs),
                playing.CanPlay,
                playing.CanPause,
                playing.CanNext,
                playing.CanPrevious,
                playing.CanSeek && playing.DurationMs is > 0,
                art);
        }

        var volume = reading.Volume is { } v ? new MediaVolumeInfo(Math.Clamp(v.Level, 0, 100), v.Muted) : null;
        await channel.SendMediaStateAsync(new MediaStateMessage(session, volume));
    }

    private static long? Bounded(long? ms) => ms is >= 0 and <= MediaProtocol.MaxPositionMs ? ms : null;

    /// <summary>Every session end path: nothing more is read or sent.</summary>
    public void Abort()
    {
        lock (_gate)
        {
            if (!_ended.IsCancellationRequested)
            {
                _ended.Cancel();
            }
        }
    }
}

/// <summary>
/// The dry run's Now Playing: three sample tracks that play on the host's clock, with artwork drawn here and a volume in
/// memory. It never reads or changes what plays on this PC.
/// </summary>
internal sealed class DryRunMedia(TimeProvider time, Action<string> say) : IMediaSource
{
    private static readonly (string Title, string Artist, string Album, long DurationMs, Color From, Color To)[] Tracks =
    [
        ("Night Drive", "The Example Band", "Late Hours", 200_040, Color.FromArgb(0x5B, 0x3F, 0xD9), Color.FromArgb(0xF2, 0x6D, 0x8B)),
        ("Morning Light", "Sample Strings", "First Takes", 184_500, Color.FromArgb(0xF2, 0xA3, 0x3D), Color.FromArgb(0xF5, 0xD7, 0x6E)),
        ("Blue Hour", "Test Pattern Trio", "Calibration", 241_200, Color.FromArgb(0x1F, 0x7F, 0xC4), Color.FromArgb(0x3F, 0xD9, 0xB2)),
    ];

    private readonly Lock _gate = new();
    private readonly Dictionary<int, MediaArtwork> _art = [];
    private int _track;
    private bool _playing = true;
    private long _positionMs = 61_000;
    private long _since = time.GetTimestamp();
    private int _level = 42;
    private bool _muted;

    public Task<MediaReading> ReadAsync(CancellationToken token)
    {
        lock (_gate)
        {
            var track = Tracks[_track];
            var position = Position();
            if (position >= track.DurationMs)
            {
                Skip(1);
                track = Tracks[_track];
                position = 0;
            }

            var playing = new MediaNowPlaying(
                track.Title, track.Artist, track.Album, _playing ? MediaStatus.Playing : MediaStatus.Paused, position, track.DurationMs,
                CanPlay: !_playing, CanPause: _playing, CanNext: true, CanPrevious: true, CanSeek: true, Art: Artwork(_track));
            return Task.FromResult(new MediaReading(playing, new MediaVolume(_level, _muted)));
        }
    }

    public Task<bool> ControlAsync(MediaAction action, long? positionMs, CancellationToken token)
    {
        lock (_gate)
        {
            _positionMs = Position();
            _since = time.GetTimestamp();
            switch (action)
            {
                case MediaAction.Play:
                    _playing = true;
                    break;
                case MediaAction.Pause:
                    _playing = false;
                    break;
                case MediaAction.Toggle:
                    _playing = !_playing;
                    break;
                case MediaAction.Next:
                    Skip(1);
                    break;
                case MediaAction.Previous:
                    if (_positionMs > 3000)
                    {
                        _positionMs = 0;
                    }
                    else
                    {
                        Skip(-1);
                    }

                    break;
                case MediaAction.Seek:
                    _positionMs = Math.Clamp(positionMs ?? 0, 0, Tracks[_track].DurationMs);
                    break;
            }
        }

        say($"[dry-run] media: {action.ToString().ToLowerInvariant()}");
        return Task.FromResult(true);
    }

    public Task<bool> SetVolumeAsync(int? level, bool? muted, CancellationToken token)
    {
        lock (_gate)
        {
            _level = level ?? _level;
            _muted = muted ?? _muted;
        }

        say("[dry-run] media: volume");
        return Task.FromResult(true);
    }

    private long Position() => _playing ? _positionMs + (long)time.GetElapsedTime(_since).TotalMilliseconds : _positionMs;

    private void Skip(int by)
    {
        _track = (_track + by + Tracks.Length) % Tracks.Length;
        _positionMs = 0;
        _since = time.GetTimestamp();
    }

    private MediaArtwork Artwork(int index)
    {
        if (_art.TryGetValue(index, out var art))
        {
            return art;
        }

        var track = Tracks[index];
        using var bitmap = new Bitmap(MediaProtocol.ArtPixels, MediaProtocol.ArtPixels);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new LinearGradientBrush(new Rectangle(0, 0, bitmap.Width, bitmap.Height), track.From, track.To, 45f);
            g.FillRectangle(fill, 0, 0, bitmap.Width, bitmap.Height);
            using var ring = new Pen(Color.FromArgb(90, Color.White), 18);
            g.DrawEllipse(ring, 60, 60, 180, 180);
            using var dot = new SolidBrush(Color.FromArgb(200, Color.White));
            g.FillEllipse(dot, 132, 132, 36, 36);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Jpeg);
        return _art[index] = new MediaArtwork($"dry{index}", stream.ToArray());
    }
}
