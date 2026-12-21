using System.Buffers.Binary;
using System.Globalization;

namespace Companion.Core.Photos;

/// <summary>
/// Photos from the phone (M2.3): the wire limits and codes. Keep in sync with the fixtures' <c>photos</c> section (the
/// contract tests check it).
/// </summary>
public static class PhotoProtocol
{
    /// <summary>The largest photo the PC takes, in bytes (64 MiB: a 48-megapixel JPEG is about a third of that).</summary>
    public const int MaxPhotoBytes = 64 * 1024 * 1024;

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

    /// <summary>Why a photo wasn't saved (<c>photo.result</c>). Codes only: never a file name, a path or anything of the photo.</summary>
    public static class Errors
    {
        /// <summary>Another photo of this session is still arriving or being saved (the phone sends one at a time).</summary>
        public const string Busy = "busy";

        /// <summary>The id isn't greater than every id before it in this session.</summary>
        public const string Duplicate = "duplicate";

        /// <summary>The owner turned Photos off on the PC (before, or while the photo arrived).</summary>
        public const string Disabled = "disabled";

        /// <summary>Larger than <see cref="MaxPhotoBytes"/>.</summary>
        public const string TooLarge = "too_large";

        /// <summary>The bytes aren't a photo in one of the formats the PC keeps (judged by the content, never by a name).</summary>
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

/// <summary>The photo formats the PC keeps, judged by the bytes themselves (wire names <c>jpeg</c>, <c>png</c>, <c>heic</c>, <c>gif</c>, <c>webp</c>).</summary>
public enum ImageFormat
{
    Jpeg,
    Png,
    Heic,
    Gif,
    WebP,
}

/// <summary>
/// Recognizes a photo by its first bytes (M2.3). The PC never trusts a name or a type the phone gives: a file is kept only
/// when its own bytes are a JPEG, PNG, HEIC, GIF or WebP, and it gets that format's extension, so nothing a phone sends can
/// become a program, a shortcut or a web page on the PC.
/// </summary>
public static class ImageFormats
{
    /// <summary>How many of the first bytes <see cref="Detect"/> needs to decide (fewer only when the whole file is shorter).</summary>
    public const int HeadBytes = 64;

    /// <summary>All formats, in the order of the fixtures' <c>photos.formats</c>.</summary>
    public static IReadOnlyList<ImageFormat> All { get; } = [ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Heic, ImageFormat.Gif, ImageFormat.WebP];

    // ISO base media (HEIF) brands that mean HEVC-coded images: Apple writes 'heic' (and 'mif1', 'heic' as compatible brands).
    private static readonly HashSet<string> HeicBrands = new(StringComparer.Ordinal) { "heic", "heix", "heim", "heis", "hevc", "hevx", "hevm", "hevs" };

    /// <summary>The format of a file starting with <paramref name="head"/>, or null when it isn't a photo the PC keeps.</summary>
    public static ImageFormat? Detect(ReadOnlySpan<byte> head)
    {
        // JPEG: SOI (FF D8), then the first marker (FF and a marker code: APP0 for JFIF, APP1 for Exif, DQT, …).
        if (head.Length >= 4 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF && head[3] >= 0xC0 && head[3] != 0xFF)
        {
            return ImageFormat.Jpeg;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return ImageFormat.Png;
        }

        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
        {
            return ImageFormat.Gif;
        }

        // WebP: a RIFF container of form WEBP whose first chunk is an image (lossy, lossless or extended).
        if (head.Length >= 16 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)
            && (head[12..16].SequenceEqual("VP8 "u8) || head[12..16].SequenceEqual("VP8L"u8) || head[12..16].SequenceEqual("VP8X"u8)))
        {
            return ImageFormat.WebP;
        }

        return IsHeic(head) ? ImageFormat.Heic : null;
    }

    /// <summary>
    /// HEIC: an ISO base media file whose first box is 'ftyp' with an HEVC image brand, as major brand or, for the generic
    /// HEIF brands 'mif1' and 'msf1', among the compatible ones. Videos (QuickTime, MP4) and AVIF share the container but
    /// not these brands.
    /// </summary>
    private static bool IsHeic(ReadOnlySpan<byte> head)
    {
        if (head.Length < 16 || !head[4..8].SequenceEqual("ftyp"u8))
        {
            return false;
        }

        // A box holds its size, 'ftyp', the major brand and a minor version, then compatible brands of four bytes each.
        var size = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (size < 16 || size % 4 != 0)
        {
            return false;
        }

        var major = Brand(head[8..12]);
        if (HeicBrands.Contains(major))
        {
            return true;
        }

        if (major is not ("mif1" or "msf1"))
        {
            return false;
        }

        // The compatible brands within the box, as far as the first bytes go.
        var end = (int)Math.Min(size, (uint)head.Length);
        for (var offset = 16; offset + 4 <= end; offset += 4)
        {
            if (HeicBrands.Contains(Brand(head[offset..(offset + 4)])))
            {
                return true;
            }
        }

        return false;
    }

    private static string Brand(ReadOnlySpan<byte> four) =>
        string.Create(4, four.ToArray(), static (chars, bytes) =>
        {
            for (var i = 0; i < 4; i++)
            {
                chars[i] = bytes[i] is >= 0x20 and < 0x7F ? (char)bytes[i] : '?';
            }
        });

    public static string WireName(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "jpeg",
        ImageFormat.Png => "png",
        ImageFormat.Heic => "heic",
        ImageFormat.Gif => "gif",
        ImageFormat.WebP => "webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The file extension the PC gives a photo of this format (Windows opens each with its photo app).</summary>
    public static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => ".jpg",
        ImageFormat.Png => ".png",
        ImageFormat.Heic => ".heic",
        ImageFormat.Gif => ".gif",
        ImageFormat.WebP => ".webp",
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
/// The names the PC gives received photos: "Photo 2026-12-21 143205.jpg", the PC's local time when it arrived, then
/// " (2)", " (3)" … when that name is taken. Chosen by the PC alone: nothing of the phone's goes into a path.
/// </summary>
public static class PhotoFileNames
{
    /// <summary>More names than this for the same second means something is wrong (the folder is full of them): give up.</summary>
    public const int MaxTries = 1000;

    public static string Base(DateTimeOffset localTime) =>
        "Photo " + localTime.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);

    /// <summary>The <paramref name="attempt"/>th candidate (0 is the plain name), with the format's extension.</summary>
    public static string Candidate(DateTimeOffset localTime, ImageFormat format, int attempt) =>
        Base(localTime) + (attempt == 0 ? string.Empty : $" ({(attempt + 1).ToString(CultureInfo.InvariantCulture)})") + ImageFormats.Extension(format);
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
