using System.Buffers.Binary;
using System.Globalization;

namespace Companion.Core.Photos;

/// <summary>
/// Photos and videos from the phone (M2.3; videos and resuming M2.4): the wire limits and codes. Keep in sync with the
/// fixtures' <c>photos</c> section (the contract tests check it).
/// </summary>
public static class PhotoProtocol
{
    /// <summary>The largest photo the PC takes, in bytes (64 MiB: a 48-megapixel JPEG is about a third of that).</summary>
    public const int MaxPhotoBytes = 64 * 1024 * 1024;

    /// <summary>
    /// M2.4: the largest video the PC takes, in bytes (8 GiB: about 20 minutes of the iPhone's 4K HEVC at 30 fps). Also the
    /// largest size an offer may name at all; a file whose bytes turn out to be a photo may still be only
    /// <see cref="MaxPhotoBytes"/>.
    /// </summary>
    public const long MaxVideoBytes = 8L * 1024 * 1024 * 1024;

    /// <summary>A photo travels in binary WebSocket messages of 1 to this many bytes (the largest frame a session reads).</summary>
    public const int PartBytes = 32 * 1024;

    /// <summary>
    /// The phone never has more parts than this sent and not yet acknowledged (256 KB): enough to keep Wi-Fi busy, little
    /// enough that a pointer message never waits long behind a photo. It is also how many parts the PC discards after it
    /// stopped a photo, before the phone has heard so.
    /// </summary>
    public const int MaxInFlight = 8;

    /// <summary>The most photos one send carries (the phone's limit; the PC keeps at most this many per send to show).</summary>
    public const int MaxBatch = 50;

    /// <summary>A photo whose next part (or the phone's next step) doesn't come for this long is abandoned.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// M2.4: how long the PC keeps what arrived of a photo or video whose session ended, so the same device can go on
    /// from there in a new session (the app came back from the background, the Wi-Fi returned).
    /// </summary>
    public static readonly TimeSpan ResumeGrace = TimeSpan.FromMinutes(15);

    /// <summary>M2.4: a resume key's length: 16 random bytes in base64url.</summary>
    public const int ResumeKeyChars = 22;

    /// <summary>Why a photo wasn't saved (<c>photo.result</c>). Codes only: never a file name, a path or anything of the photo.</summary>
    public static class Errors
    {
        /// <summary>Another photo of this session is still arriving or being saved (the phone sends one at a time).</summary>
        public const string Busy = "busy";

        /// <summary>The id isn't greater than every id before it in this session.</summary>
        public const string Duplicate = "duplicate";

        /// <summary>The owner turned Photos off on the PC (before, or while the photo arrived).</summary>
        public const string Disabled = "disabled";

        /// <summary>Larger than <see cref="MaxVideoBytes"/>, or a photo larger than <see cref="MaxPhotoBytes"/>.</summary>
        public const string TooLarge = "too_large";

        /// <summary>The bytes aren't a photo or video in one of the formats the PC keeps (judged by the content, never by a name or type).</summary>
        public const string NotImage = "not_image";

        /// <summary>The drive of the owner's folder hasn't room for it.</summary>
        public const string NoSpace = "no_space";

        /// <summary>The PC couldn't create its folder or write the file.</summary>
        public const string WriteFailed = "write_failed";

        public const string Cancelled = "cancelled";

        /// <summary>No part (or no next step) for <see cref="IdleTimeout"/>.</summary>
        public const string Timeout = "timeout";

        public static IReadOnlyList<string> All { get; } = [Busy, Duplicate, Disabled, TooLarge, NotImage, NoSpace, WriteFailed, Cancelled, Timeout];
    }

    /// <summary>What the PC did once a send was over (<c>photo.done</c> <c>shown</c>).</summary>
    public static class Shown
    {
        /// <summary>The one photo opened in the PC's app for it.</summary>
        public const string Opened = "opened";

        /// <summary>The photos' folder opened, with them selected.</summary>
        public const string Folder = "folder";

        /// <summary>Nothing opened: the owner chose to only save them, nothing was saved, or Windows couldn't show them.</summary>
        public const string None = "none";

        public static IReadOnlyList<string> All { get; } = [Opened, Folder, None];
    }
}

/// <summary>
/// The formats the PC keeps, judged by the bytes themselves: photos (wire names <c>jpeg</c>, <c>png</c>, <c>heic</c>,
/// <c>gif</c>, <c>webp</c>) and, since M2.4, videos (<c>mov</c>, <c>mp4</c>).
/// </summary>
public enum MediaFormat
{
    Jpeg,
    Png,
    Heic,
    Gif,
    WebP,
    Mov,
    Mp4,
}

/// <summary>
/// Recognizes a photo or a video by its first bytes (M2.3, videos M2.4). The PC never trusts a name or a type the phone
/// gives: a file is kept only when its own bytes are a JPEG, PNG, HEIC, GIF or WebP photo, or a QuickTime or MP4 video,
/// and it gets that format's extension, so nothing a phone sends can become a program, a shortcut or a web page on the PC.
/// </summary>
public static class MediaFormats
{
    /// <summary>How many of the first bytes <see cref="Detect"/> needs to decide (fewer only when the whole file is shorter).</summary>
    public const int HeadBytes = 64;

    /// <summary>All formats, in the order of the fixtures' <c>photos.formats</c>.</summary>
    public static IReadOnlyList<MediaFormat> All { get; } = [MediaFormat.Jpeg, MediaFormat.Png, MediaFormat.Heic, MediaFormat.Gif, MediaFormat.WebP, MediaFormat.Mov, MediaFormat.Mp4];

    /// <summary>The video formats, in the order of the fixtures' <c>photos.videoFormats</c>.</summary>
    public static IReadOnlyList<MediaFormat> Videos { get; } = [MediaFormat.Mov, MediaFormat.Mp4];

    // ISO base media (HEIF) brands that mean HEVC-coded images: Apple writes 'heic' (and 'mif1', 'heic' as compatible brands).
    private static readonly HashSet<string> HeicBrands = new(StringComparer.Ordinal) { "heic", "heix", "heim", "heis", "hevc", "hevx", "hevm", "hevs" };

    // ISO base media major brands of MP4 video (ISO/IEC 14496-12 and -14, Apple's M4V). Not audio-only 'M4A ', not 3GPP,
    // not AVIF or other image brands.
    private static readonly HashSet<string> Mp4Brands = new(StringComparer.Ordinal) { "isom", "iso2", "iso3", "iso4", "iso5", "iso6", "mp41", "mp42", "avc1", "M4V ", "M4VH", "M4VP", "mmp4" };

    public static bool IsVideo(MediaFormat format) => format is MediaFormat.Mov or MediaFormat.Mp4;

    /// <summary>The largest file of this format the PC keeps.</summary>
    public static long MaxBytes(MediaFormat format) => IsVideo(format) ? PhotoProtocol.MaxVideoBytes : PhotoProtocol.MaxPhotoBytes;

    /// <summary>The format of a file starting with <paramref name="head"/>, or null when it isn't one the PC keeps.</summary>
    public static MediaFormat? Detect(ReadOnlySpan<byte> head)
    {
        // JPEG: SOI (FF D8), then the first marker (FF and a marker code: APP0 for JFIF, APP1 for Exif, DQT, …).
        if (head.Length >= 4 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF && head[3] >= 0xC0 && head[3] != 0xFF)
        {
            return MediaFormat.Jpeg;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return MediaFormat.Png;
        }

        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
        {
            return MediaFormat.Gif;
        }

        // WebP: a RIFF container of form WEBP whose first chunk is an image (lossy, lossless or extended).
        if (head.Length >= 16 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)
            && (head[12..16].SequenceEqual("VP8 "u8) || head[12..16].SequenceEqual("VP8L"u8) || head[12..16].SequenceEqual("VP8X"u8)))
        {
            return MediaFormat.WebP;
        }

        return IsoMedia(head);
    }

    /// <summary>
    /// The ISO base media formats: a file whose first box is 'ftyp'. HEIC when an HEVC image brand is the major brand or,
    /// for the generic HEIF brands 'mif1' and 'msf1', among the compatible ones; a QuickTime movie for 'qt  ' (what an
    /// iPhone records); MP4 for the MP4 video brands. AVIF, audio and 3GPP share the container but not these brands.
    /// </summary>
    private static MediaFormat? IsoMedia(ReadOnlySpan<byte> head)
    {
        if (head.Length < 16 || !head[4..8].SequenceEqual("ftyp"u8))
        {
            return null;
        }

        // A box holds its size, 'ftyp', the major brand and a minor version, then compatible brands of four bytes each.
        var size = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (size < 16 || size % 4 != 0)
        {
            return null;
        }

        var major = Brand(head[8..12]);
        if (HeicBrands.Contains(major))
        {
            return MediaFormat.Heic;
        }

        if (major is "mif1" or "msf1")
        {
            // The compatible brands within the box, as far as the first bytes go.
            var end = (int)Math.Min(size, (uint)head.Length);
            for (var offset = 16; offset + 4 <= end; offset += 4)
            {
                if (HeicBrands.Contains(Brand(head[offset..(offset + 4)])))
                {
                    return MediaFormat.Heic;
                }
            }

            return null;
        }

        return major == "qt  " ? MediaFormat.Mov : Mp4Brands.Contains(major) ? MediaFormat.Mp4 : null;
    }

    private static string Brand(ReadOnlySpan<byte> four) =>
        string.Create(4, four.ToArray(), static (chars, bytes) =>
        {
            for (var i = 0; i < 4; i++)
            {
                chars[i] = bytes[i] is >= 0x20 and < 0x7F ? (char)bytes[i] : '?';
            }
        });

    public static string WireName(MediaFormat format) => format switch
    {
        MediaFormat.Jpeg => "jpeg",
        MediaFormat.Png => "png",
        MediaFormat.Heic => "heic",
        MediaFormat.Gif => "gif",
        MediaFormat.WebP => "webp",
        MediaFormat.Mov => "mov",
        MediaFormat.Mp4 => "mp4",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The file extension the PC gives a file of this format (Windows opens each with its photo or video app).</summary>
    public static string Extension(MediaFormat format) => format switch
    {
        MediaFormat.Jpeg => ".jpg",
        MediaFormat.Png => ".png",
        MediaFormat.Heic => ".heic",
        MediaFormat.Gif => ".gif",
        MediaFormat.WebP => ".webp",
        MediaFormat.Mov => ".mov",
        MediaFormat.Mp4 => ".mp4",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}

/// <summary>What the PC does once the owner's send is over (Settings › Photos).</summary>
public enum PhotoAfterReceive
{
    /// <summary>One photo opens in its app; several open in their folder, selected (the default).</summary>
    Open,

    /// <summary>Their folder opens with them selected.</summary>
    ShowInFolder,

    /// <summary>Nothing opens: they are only saved (the desktop app says so in a notification).</summary>
    Save,
}

/// <summary>
/// The owner's choices for photos from paired iPhones (M2.3): whether the PC takes them, where they go, and what happens
/// once they arrived. Only the PC changes them; no phone can.
/// </summary>
/// <param name="Folder">A full path; created when the first photo arrives.</param>
public sealed record PhotoSettings(bool Enabled, string Folder, PhotoAfterReceive After)
{
    /// <summary>The default folder: <c>Pictures\Companion</c> of this Windows user (wherever Windows keeps Pictures, OneDrive included).</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Companion");

    /// <summary>The folder as the owner reads it, without a path (the full one is in Settings' technical details).</summary>
    public string FolderDisplay => Describe(Folder);

    /// <summary>"Pictures › Companion" for a folder inside Pictures; elsewhere its name and drive: "“Photos” on drive D:".</summary>
    public static string Describe(string folder)
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (pictures.Length > 0)
        {
            var relative = Path.GetRelativePath(pictures, folder);
            if (relative == ".")
            {
                return "Pictures";
            }

            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return "Pictures › " + relative.Replace(Path.DirectorySeparatorChar.ToString(), " › ", StringComparison.Ordinal);
            }
        }

        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var root = Path.GetPathRoot(trimmed) ?? string.Empty;
        var where = root.Length == 3 && root[1] == ':' ? $"drive {char.ToUpperInvariant(root[0])}:"
            : root.StartsWith(@"\\", StringComparison.Ordinal) ? $"“{root.TrimStart('\\').Split('\\')[0]}”"
            : "this PC";
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? where : $"“{name}” on {where}";
    }
}

/// <summary>
/// The owner's photo settings, shared by the host and the window (M2.3). Changing them takes effect at once: turning
/// Photos off stops a photo on its way, and every connected phone hears it (<c>photo.state</c>).
/// </summary>
public sealed class PhotoAccess(PhotoSettings settings)
{
    private volatile PhotoSettings _settings = settings;

    /// <summary>Raised after <see cref="Settings"/> changes (on the thread that changed it).</summary>
    public event Action? Changed;

    public PhotoSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_settings == value)
            {
                return;
            }

            _settings = value;
            Changed?.Invoke();
        }
    }

    public bool Enabled => _settings.Enabled;
}

/// <summary>
/// The names the PC gives received photos and videos: "Photo 2026-12-21 143205.jpg" or "Video 2026-12-21 143205.mov",
/// the PC's local time when it arrived, then " (2)", " (3)" … when that name is taken. Chosen by the PC alone: nothing of
/// the phone's goes into a path.
/// </summary>
public static class PhotoFileNames
{
    /// <summary>More names than this for the same second means something is wrong (the folder is full of them): give up.</summary>
    public const int MaxTries = 1000;

    public static string Base(DateTimeOffset localTime, bool video = false) =>
        (video ? "Video " : "Photo ") + localTime.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);

    /// <summary>The <paramref name="attempt"/>th candidate (0 is the plain name), with the format's extension.</summary>
    public static string Candidate(DateTimeOffset localTime, MediaFormat format, int attempt) =>
        Base(localTime, MediaFormats.IsVideo(format)) + (attempt == 0 ? string.Empty : $" ({(attempt + 1).ToString(CultureInfo.InvariantCulture)})") + MediaFormats.Extension(format);
}

/// <summary>
/// Shows received photos on the PC (M2.3): Windows' shell, or a recording stand-in for the dry run and tests. Called on a
/// worker thread, never on a session's receive loop. Both return false when Windows couldn't (no app for the format, the
/// folder gone).
/// </summary>
public interface IPhotoShell
{
    /// <summary>Opens one photo in the app Windows uses for its format.</summary>
    bool Open(string path);

    /// <summary>Opens the folder of <paramref name="paths"/> (one folder) with them selected.</summary>
    bool Reveal(IReadOnlyList<string> paths);
}
