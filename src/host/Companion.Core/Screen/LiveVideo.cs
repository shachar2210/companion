namespace Companion.Core.Screen;

/// <summary>Live video's quality (M2.2): the largest picture it sends, keeping the display's shape.</summary>
public enum LiveQuality
{
    /// <summary>Within 1280 × 720 (the default: smooth on any Wi-Fi).</summary>
    Hd720,

    /// <summary>Within 1920 × 1080.</summary>
    Hd1080,
}

/// <summary>Live video's limits and codes (M2.2, docs/screen-preview.md §14). The fixtures' <c>live</c> section mirrors them.</summary>
public static class LiveProtocol
{
    /// <summary>At most this many frames a second.</summary>
    public const int MaxFps = 30;

    /// <summary>
    /// Frames sent but not yet decoded by the phone (its <c>live.ack</c>): past this the PC skips frames rather than queue
    /// them, so what the phone shows is never more than about this many frames behind the desktop.
    /// </summary>
    public const int MaxInFlight = 3;

    /// <summary>
    /// A live frame the desktop has changed since (its content, not only the pointer) stays usable for a click this long:
    /// the newer frame is on its way to the phone, or was just shown while the finger came down.
    /// </summary>
    public static readonly TimeSpan SupersededGrace = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// After the screen stops changing, one more frame (the same picture, a few hundred bytes) follows this late. Some
    /// hardware decoders (seen on an iPad at 720p, M2.2) hand a frame over only when the next one arrives; without this,
    /// the last change (or a still desktop's only key frame) would never show.
    /// </summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(120);

    /// <summary>Live frames a session remembers for pointing: about three seconds at full rate.</summary>
    public const int RememberedFrames = 90;

    /// <summary>The largest picture of each quality (the display's shape is kept inside it).</summary>
    public static (int Width, int Height) Box(LiveQuality quality) => quality == LiveQuality.Hd1080 ? (1920, 1080) : (1280, 720);

    /// <summary>
    /// A nominal bit rate per quality: what a hardware encoder (experimental, CBR) aims at. Windows' software encoder,
    /// what Live uses, codes at constant quality instead (about QP 25: docs/screen-preview.md §17), so its rate follows
    /// the content.
    /// </summary>
    public static int Bitrate(LiveQuality quality) => quality == LiveQuality.Hd1080 ? 8_000_000 : 4_000_000;

    /// <summary>
    /// The picture's size for a display of <paramref name="width"/> × <paramref name="height"/>: the whole display, shape
    /// kept, within the quality's box, never larger than the display, even numbers (H.264's 4:2:0 needs them).
    /// </summary>
    public static (int Width, int Height) SizeFor(int width, int height, LiveQuality quality)
    {
        var (boxW, boxH) = Box(quality);
        var scale = Math.Min(1.0, Math.Min((double)boxW / width, (double)boxH / height));
        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
        return (Even(width * scale), Even(height * scale));
    }

    public static class Wire
    {
        public static string Of(LiveQuality quality) => quality == LiveQuality.Hd1080 ? "1080p" : "720p";
    }

    /// <summary>Why Live stopped or paused (<c>live.state</c> <c>reason</c>).</summary>
    public static class Reasons
    {
        /// <summary>The phone stopped it (or closed the preview).</summary>
        public const string Stopped = "stopped";

        /// <summary>The owner's Screen Preview switch on the PC is off.</summary>
        public const string Disabled = "disabled";

        /// <summary>This PC can't run Live (no H.264 encoder, or no desktop duplication).</summary>
        public const string Unavailable = "unavailable";

        /// <summary>The PC is locked or shows a secure desktop: paused, nothing captured; it resumes by itself.</summary>
        public const string Locked = "locked";

        /// <summary>Something failed; the phone may start it again.</summary>
        public const string Failed = "failed";

        /// <summary>Another session or capture holds the desktop duplication (too many at once).</summary>
        public const string Busy = "busy";

        public static IReadOnlyList<string> All { get; } = [Stopped, Disabled, Unavailable, Locked, Failed, Busy];
    }
}

/// <summary>What one attempt to get the next live frame found.</summary>
public enum LiveFrameStatus
{
    /// <summary>A new frame (the desktop or the pointer changed, or a key frame was asked for).</summary>
    Frame,

    /// <summary>Nothing changed within the wait.</summary>
    NoChange,

    /// <summary>The PC is locked or shows a secure desktop: nothing may be captured.</summary>
    Locked,

    /// <summary>The capture was lost (display mode change, a full-screen app, a desktop switch): open again.</summary>
    Lost,

    Failed,
}

/// <summary>
/// One encoded frame: an H.264 access unit in Annex B form (start codes; a key frame begins with its SPS and PPS). Lives
/// in memory only until sent.
/// </summary>
/// <param name="ContentChanged">The desktop's image changed (not only the pointer): older frames no longer show it.</param>
/// <param name="CaptureMs">From the start of the wait to the frame being ready for the encoder (diagnostics).</param>
/// <param name="EncodeMs">The encoder's time for this frame (diagnostics).</param>
public sealed record LiveFrame(byte[] Data, bool Key, bool ContentChanged, double CaptureMs, double EncodeMs)
{
    public override string ToString() => $"LiveFrame {{ {Data.Length} bytes, Key = {Key}, ContentChanged = {ContentChanged} }}";
}

public readonly record struct LiveNext(LiveFrameStatus Status, LiveFrame? Frame = null)
{
    public static LiveNext Of(LiveFrameStatus status) => new(status);
}

/// <summary>
/// Live video of one display (M2.2): capture and H.264 encoding, used by one thread at a time (the session's live loop),
/// which also disposes it. Nothing runs between calls: no capture, timer or thread of its own.
/// </summary>
public interface ILiveStream : IDisposable
{
    int Display { get; }

    /// <summary>The picture's size (encoded).</summary>
    int Width { get; }

    int Height { get; }

    /// <summary>Where the display sits on the virtual desktop (physical pixels), for pointing from a frame.</summary>
    DisplayArea Area { get; }

    /// <summary>The encoder in use, for diagnostics ("Intel Quick Sync (hardware)", "Windows (software)").</summary>
    string Encoder { get; }

    /// <summary>
    /// Waits up to <paramref name="wait"/> for the desktop or the pointer to change, then captures and encodes one frame
    /// (a key frame when <paramref name="key"/>, also without a change). <paramref name="repeat"/>: encode the picture
    /// again even though nothing changed (the settle frame: <see cref="LiveProtocol.SettleDelay"/>).
    /// </summary>
    LiveNext Next(TimeSpan wait, bool key, bool repeat = false);
}

/// <summary>Where live video comes from: the real desktop, or the dry run's test pattern.</summary>
public interface ILiveVideo
{
    /// <summary>Why Live can't run on this PC (no H.264 encoder, no desktop duplication), or null when it can.</summary>
    string? Unavailable { get; }

    /// <summary>
    /// Starts live video of display <paramref name="display"/> (an index into <see cref="IScreenCapture.ListDisplays"/>;
    /// a display that is gone falls back to the primary one). Called on the thread that will use the stream.
    /// Throws <see cref="LiveVideoException"/> with a <see cref="LiveProtocol.Reasons"/> code.
    /// </summary>
    ILiveStream Open(int display, LiveQuality quality);
}

public sealed class LiveVideoException(string reason, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>A code from <see cref="LiveProtocol.Reasons"/>.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// A top-level window as it was on screen (M2.2, clicking from a picture): its handle and rectangle in physical desktop
/// pixels, in z-order (topmost first). Compared, never shown or logged; no titles or contents.
/// </summary>
public readonly record struct DesktopWindow(long Handle, int Left, int Top, int Right, int Bottom)
{
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    /// <summary>The topmost window containing (x, y), or null (the desktop's own background then).</summary>
    public static DesktopWindow? At(IReadOnlyList<DesktopWindow> windows, int x, int y)
    {
        foreach (var window in windows)
        {
            if (window.Contains(x, y))
            {
                return window;
            }
        }

        return null;
    }
}
