namespace Companion.Core.Screen;

/// <summary>One display of the PC, as the phone's display selector shows it: its size in physical pixels.</summary>
/// <param name="Width">Width in physical pixels (DPI scaling doesn't change it).</param>
/// <param name="Height">Height in physical pixels.</param>
/// <param name="Primary">Windows' main display.</param>
public sealed record DisplayInfo(int Width, int Height, bool Primary);

/// <summary>
/// What a picture is for (wire names <c>preview</c>, <c>full</c>): Auto Refresh and a quick look stay light, a
/// picture the owner asked for (Refresh, Save/Share) may be sharper and larger.
/// </summary>
public enum ScreenQuality
{
    Preview,
    Full,
}

/// <summary>How a screen picture is made: the most pixels it may have, and how it is compressed.</summary>
/// <param name="MaxWidth">The picture is scaled down (never up) to fit this width…</param>
/// <param name="MaxHeight">…and this height, keeping the display's aspect ratio.</param>
/// <param name="Quality">JPEG quality, 1 to 100.</param>
/// <param name="MaxBytes">A larger picture is refused (<see cref="ScreenCaptureStatus.TooLarge"/>), never sent.</param>
/// <remarks>
/// Chosen from measurements (docs/screen-preview.md §7, <c>ScreenQualityBenchmark</c>): JPEG takes about 6 ms at 1080p
/// at any quality, so size is the cost; PNG was about 4 times larger than JPEG 90 on a real desktop and 12 times slower,
/// for text that JPEG 90 already renders cleanly.
/// </remarks>
public sealed record ScreenCaptureLimits(int MaxWidth, int MaxHeight, int Quality, int MaxBytes)
{
    /// <summary>Auto Refresh: at most 1920 pixels on the long side, JPEG 80 (about 350 KB for a 1080p desktop).</summary>
    public static ScreenCaptureLimits Preview { get; } = new(1920, 1920, 80, ScreenProtocol.MaxImageBytes);

    /// <summary>A picture the owner asked for (the first one, Refresh, Save/Share): native resolution up to 4K, JPEG 90.</summary>
    public static ScreenCaptureLimits Full { get; } = new(3840, 3840, 90, ScreenProtocol.MaxImageBytes);

    /// <summary>The settings used when nothing else is asked for.</summary>
    public static ScreenCaptureLimits Default => Preview;

    public static ScreenCaptureLimits For(ScreenQuality quality) => quality == ScreenQuality.Full ? Full : Preview;
}

public enum ScreenCaptureStatus
{
    Captured,

    /// <summary>The PC is locked, or Windows shows a secure screen (sign-in, a UAC prompt): nothing is captured.</summary>
    Locked,

    /// <summary>Windows reports no display (e.g. the session is disconnected).</summary>
    NoDisplay,

    /// <summary>The picture would be larger than <see cref="ScreenCaptureLimits.MaxBytes"/>.</summary>
    TooLarge,

    /// <summary>Windows refused the capture for another reason.</summary>
    Failed,
}

/// <summary>
/// One screen picture, or why there is none. The JPEG lives only in memory: it is sent to the phone and dropped,
/// never written to disk, logged or kept.
/// </summary>
/// <param name="Display">The display captured: the one asked for, or the primary one when that display is gone.</param>
/// <param name="Displays">The PC's displays at the time of the capture (primary first).</param>
public sealed record ScreenCaptureResult(ScreenCaptureStatus Status, byte[]? Image, int Width, int Height, int Display, IReadOnlyList<DisplayInfo> Displays)
{
    public static ScreenCaptureResult Of(ScreenCaptureStatus status, IReadOnlyList<DisplayInfo>? displays = null) =>
        new(status, null, 0, 0, 0, displays ?? []);

    public override string ToString() => $"ScreenCapture {{ Status = {Status}, {Width}x{Height}, Display = {Display}, Bytes = {Image?.Length ?? 0} }}";
}

/// <summary>
/// Pictures of the PC's screen for Screen Preview (M2.1): Windows' own desktop, or a test pattern for the dry run and
/// tests. Called on a worker thread, one capture at a time; never on a session's receive loop.
/// </summary>
public interface IScreenCapture
{
    /// <summary>The displays, primary first (at most <see cref="ScreenProtocol.MaxDisplays"/>).</summary>
    IReadOnlyList<DisplayInfo> ListDisplays();

    /// <summary>A picture of display <paramref name="display"/> (an index into <see cref="ListDisplays"/>), within <paramref name="limits"/>.</summary>
    ScreenCaptureResult Capture(int display, ScreenCaptureLimits limits);
}

/// <summary>
/// The owner's Screen Preview switch on the PC (M2.1): off unless the owner turns it on in Companion on the PC. Nothing
/// a phone sends can change it. Changing it takes effect at once: turning it off stops every preview.
/// </summary>
public sealed class ScreenAccess(bool enabled = false)
{
    private volatile bool _enabled = enabled;

    /// <summary>Raised after <see cref="Enabled"/> changes (on the thread that changed it).</summary>
    public event Action? Changed;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            Changed?.Invoke();
        }
    }
}

/// <summary>Screen Preview's wire limits and codes (M2.1). Keep in sync with the fixtures' <c>screen</c> section.</summary>
public static class ScreenProtocol
{
    /// <summary>Largest JPEG the host sends, in bytes (4 MiB).</summary>
    public const int MaxImageBytes = 4 * 1024 * 1024;

    /// <summary>A picture travels in binary WebSocket messages of at most this many bytes, so pongs and answers slip in between.</summary>
    public const int PartBytes = 32 * 1024;

    /// <summary>Most parts in one picture (<see cref="MaxImageBytes"/> / <see cref="PartBytes"/>).</summary>
    public const int MaxParts = MaxImageBytes / PartBytes;

    /// <summary>Most displays the host lists; the phone asks for one by its index.</summary>
    public const int MaxDisplays = 16;

    /// <summary>Capture ids: the phone's own counter, 1 to this.</summary>
    public const int MaxCaptureId = int.MaxValue;

    /// <summary>Why a capture wasn't sent (<c>screen.refused</c>). Codes only, never anything from the screen.</summary>
    public static class Errors
    {
        /// <summary>Screen Preview is off on the PC.</summary>
        public const string Disabled = "disabled";

        /// <summary>The phone asked for a picture without opening the preview first.</summary>
        public const string NotOpen = "not_open";

        /// <summary>A picture for this phone is still being made or sent.</summary>
        public const string Busy = "busy";

        public const string Locked = "locked";

        public const string NoDisplay = "no_display";

        public const string TooLarge = "too_large";

        public const string Failed = "failed";

        /// <summary>The preview was closed (or the PC turned it off) while the picture was on its way: discard the parts.</summary>
        public const string Stopped = "stopped";

        public static IReadOnlyList<string> All { get; } = [Disabled, NotOpen, Busy, Locked, NoDisplay, TooLarge, Failed, Stopped];

        public static string Of(ScreenCaptureStatus status) => status switch
        {
            ScreenCaptureStatus.Locked => Locked,
            ScreenCaptureStatus.NoDisplay => NoDisplay,
            ScreenCaptureStatus.TooLarge => TooLarge,
            _ => Failed,
        };
    }
}
