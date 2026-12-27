namespace Companion.Core.Media;

/// <summary>
/// Now Playing (M2.5): the wire limits and codes. Keep in sync with the fixtures' <c>media</c> section (the contract tests
/// check it). What plays is the media session Windows itself shows in its volume flyout; the phone asks only while its Media
/// page is open, so the PC runs no timer of its own for it.
/// </summary>
public static class MediaProtocol
{
    /// <summary>The longest title, artist or album, in UTF-16 units (longer ones are shortened with "…").</summary>
    public const int MaxTextLength = 200;

    /// <summary>Positions and durations above a day are left out (a live stream's clock is no timeline).</summary>
    public const long MaxPositionMs = 86_400_000;

    /// <summary>Artwork is sent as a JPEG of at most this many pixels on its longer side.</summary>
    public const int ArtPixels = 300;

    /// <summary>The longest artwork in <c>media.art</c>, in base64 characters (48 KB of JPEG).</summary>
    public const int MaxArtChars = 65536;

    public static class Statuses
    {
        public const string Playing = "playing";

        public const string Paused = "paused";

        public const string Stopped = "stopped";

        public const string Changing = "changing";

        public static IReadOnlyList<string> All { get; } = [Playing, Paused, Stopped, Changing];
    }

    public static class Actions
    {
        public const string Play = "play";

        public const string Pause = "pause";

        public const string Toggle = "toggle";

        public const string Next = "next";

        public const string Previous = "previous";

        public const string Seek = "seek";

        public static IReadOnlyList<string> All { get; } = [Play, Pause, Toggle, Next, Previous, Seek];
    }

    public static class Errors
    {
        /// <summary>The owner's switch on the PC is off.</summary>
        public const string Disabled = "disabled";

        /// <summary>Windows couldn't say what plays right now.</summary>
        public const string Unavailable = "unavailable";

        public static IReadOnlyList<string> All { get; } = [Disabled, Unavailable];
    }
}

public enum MediaAction
{
    Play,
    Pause,
    Toggle,
    Next,
    Previous,
    Seek,
}

public enum MediaStatus
{
    Playing,
    Paused,
    Stopped,
    Changing,
}

/// <summary>Artwork for what plays: a JPEG the PC made small enough for the phone, and an id that changes with the picture.</summary>
public sealed record MediaArtwork(string Id, byte[] Jpeg)
{
    public override string ToString() => $"MediaArtwork {{ Id = {Id}, {Jpeg.Length} bytes }}";
}

/// <summary>
/// What plays on the PC. <paramref name="PositionMs"/> is where playback is now (the source adds the time since the app last
/// said, while playing); a source leaves positions out when the app gives no timeline. Titles never reach a log.
/// </summary>
public sealed record MediaNowPlaying(
    string Title,
    string? Artist,
    string? Album,
    MediaStatus Status,
    long? PositionMs,
    long? DurationMs,
    bool CanPlay,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    MediaArtwork? Art)
{
    public override string ToString() => $"MediaNowPlaying {{ Status = {Status}, Title = ***, Art = {Art?.Id ?? "none"} }}";
}

/// <summary>The PC's default output: its volume, 0 to 100, and whether it is muted.</summary>
public readonly record struct MediaVolume(int Level, bool Muted);

/// <summary>What a source read: what plays (null: nothing), and the volume (null: no output to control).</summary>
public sealed record MediaReading(MediaNowPlaying? NowPlaying, MediaVolume? Volume, bool Available = true)
{
    public static MediaReading Unavailable { get; } = new(null, null, Available: false);
}

/// <summary>
/// What plays on the PC and its volume: Windows' media sessions and its audio endpoint, or the dry run's stand-in. Every
/// method may be called from any thread, one call at a time per caller, and never throws for Windows' failures.
/// </summary>
public interface IMediaSource
{
    Task<MediaReading> ReadAsync(CancellationToken token);

    /// <summary>Asks the app that plays to do <paramref name="action"/>; false when it can't or Windows refused.</summary>
    Task<bool> ControlAsync(MediaAction action, long? positionMs, CancellationToken token);

    /// <summary>Sets the volume, the mute, or both; false when the PC has no output to control.</summary>
    Task<bool> SetVolumeAsync(int? level, bool? muted, CancellationToken token);
}

/// <summary>Text from an app, made safe to show: displayable, trimmed and at most <see cref="MediaProtocol.MaxTextLength"/>; null when empty.</summary>
public static class MediaText
{
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = DisplayText.Sanitize(text, MediaProtocol.MaxTextLength);
        return cleaned == "?" ? null : cleaned;
    }

    public static string Status(MediaStatus status) => status switch
    {
        MediaStatus.Playing => MediaProtocol.Statuses.Playing,
        MediaStatus.Paused => MediaProtocol.Statuses.Paused,
        MediaStatus.Changing => MediaProtocol.Statuses.Changing,
        _ => MediaProtocol.Statuses.Stopped,
    };
}
