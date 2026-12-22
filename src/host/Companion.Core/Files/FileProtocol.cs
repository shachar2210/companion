using System.Text;

namespace Companion.Core.Files;

/// <summary>
/// Things the owner sends from the PC to the phone (M2.4): the wire limits and codes. Keep in sync with the fixtures'
/// <c>files</c> section (the contract tests check it).
/// </summary>
public static class FileProtocol
{
    /// <summary>
    /// The largest file the PC offers, in bytes (256 MiB). The phone keeps what it receives in memory until the owner saves
    /// it, so this stays well inside what an iPhone's browser holds comfortably.
    /// </summary>
    public const long MaxFileBytes = 256L * 1024 * 1024;

    /// <summary>A binary message carries at most this many bytes (the same as a picture's or a photo's part).</summary>
    public const int PartBytes = 32 * 1024;

    /// <summary>A chunk is at most this many parts after one <c>file.data</c> header; the phone acknowledges each chunk.</summary>
    public const int ChunkParts = 8;

    /// <summary>The largest chunk, in bytes (256 KB).</summary>
    public const int ChunkBytes = PartBytes * ChunkParts;

    /// <summary>The PC never has more chunks than this sent and not yet acknowledged (1 MB).</summary>
    public const int MaxInFlight = 4;

    /// <summary>The longest name the PC sends, in UTF-16 units (the extension is kept when it shortens one).</summary>
    public const int MaxNameLength = 128;

    /// <summary>An item with no acknowledgement (or no answer to its offer) for this long waits for the next session.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The most items waiting at once (not part of the wire contract: the PC's own limit).</summary>
    public const int MaxWaiting = 50;

    /// <summary>How long an item waits for the phone before the PC lets it go (the PC's own limit).</summary>
    public static readonly TimeSpan WaitLimit = TimeSpan.FromHours(24);

    /// <summary>What an item is, for the phone's words and icons (<c>file.offer</c> <c>kind</c>).</summary>
    public static class Kinds
    {
        public const string Photo = "photo";

        public const string Video = "video";

        public const string File = "file";

        public static IReadOnlyList<string> All { get; } = [Photo, Video, File];
    }

    /// <summary>Why the phone didn't take an item (<c>file.decline</c>).</summary>
    public static class DeclineErrors
    {
        /// <summary>Larger than the phone takes.</summary>
        public const string TooLarge = "too_large";

        /// <summary>The phone holds too much already (it keeps what it receives in memory).</summary>
        public const string NoRoom = "no_room";

        /// <summary>The owner dismissed it on the phone.</summary>
        public const string Dismissed = "dismissed";

        public const string Failed = "failed";

        public static IReadOnlyList<string> All { get; } = [TooLarge, NoRoom, Dismissed, Failed];
    }

    /// <summary>Why the PC stopped an item on its way (<c>file.cancel</c>).</summary>
    public static class CancelErrors
    {
        /// <summary>The owner cancelled it on the PC.</summary>
        public const string Cancelled = "cancelled";

        /// <summary>The PC couldn't read the file (moved, deleted, locked).</summary>
        public const string Unreadable = "unreadable";

        /// <summary>The file's size changed since the owner chose it.</summary>
        public const string Changed = "changed";

        public static IReadOnlyList<string> All { get; } = [Cancelled, Unreadable, Changed];
    }
}

/// <summary>
/// What the PC says about a file it sends (M2.4): its kind, the type the phone gives it, and the name the phone shows. All
/// from the file's own name, chosen by the owner on the PC.
/// </summary>
public static class FileTypes
{
    private static readonly Dictionary<string, (string Kind, string Mime)> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = (FileProtocol.Kinds.Photo, "image/jpeg"),
        [".jpeg"] = (FileProtocol.Kinds.Photo, "image/jpeg"),
        [".png"] = (FileProtocol.Kinds.Photo, "image/png"),
        [".gif"] = (FileProtocol.Kinds.Photo, "image/gif"),
        [".webp"] = (FileProtocol.Kinds.Photo, "image/webp"),
        [".heic"] = (FileProtocol.Kinds.Photo, "image/heic"),
        [".heif"] = (FileProtocol.Kinds.Photo, "image/heif"),
        [".tif"] = (FileProtocol.Kinds.Photo, "image/tiff"),
        [".tiff"] = (FileProtocol.Kinds.Photo, "image/tiff"),
        [".bmp"] = (FileProtocol.Kinds.Photo, "image/bmp"),
        [".mov"] = (FileProtocol.Kinds.Video, "video/quicktime"),
        [".mp4"] = (FileProtocol.Kinds.Video, "video/mp4"),
        [".m4v"] = (FileProtocol.Kinds.Video, "video/x-m4v"),
        [".pdf"] = (FileProtocol.Kinds.File, "application/pdf"),
        [".txt"] = (FileProtocol.Kinds.File, "text/plain"),
        [".csv"] = (FileProtocol.Kinds.File, "text/csv"),
        [".zip"] = (FileProtocol.Kinds.File, "application/zip"),
        [".docx"] = (FileProtocol.Kinds.File, "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
        [".xlsx"] = (FileProtocol.Kinds.File, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        [".pptx"] = (FileProtocol.Kinds.File, "application/vnd.openxmlformats-officedocument.presentationml.presentation"),
        [".mp3"] = (FileProtocol.Kinds.File, "audio/mpeg"),
        [".m4a"] = (FileProtocol.Kinds.File, "audio/mp4"),
        [".wav"] = (FileProtocol.Kinds.File, "audio/wav"),
    };

    /// <summary>The kind and type for a file name; anything not listed is a plain file (<c>application/octet-stream</c>).</summary>
    public static (string Kind, string Mime) Of(string fileName) =>
        ByExtension.TryGetValue(Path.GetExtension(fileName), out var known) ? known : (FileProtocol.Kinds.File, "application/octet-stream");

    /// <summary>
    /// The name the phone shows and saves the file under: the file's own name without its folder, every character that
    /// isn't displayable (controls, bidi overrides, zero-width marks) replaced by '_', at most
    /// <see cref="FileProtocol.MaxNameLength"/> UTF-16 units with the extension kept. Never empty, never a path.
    /// </summary>
    public static string DisplayName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        var builder = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            builder.Append(DisplayText.IsDisplayable(rune) && rune.Value is not ('/' or '\\') ? rune.ToString() : "_");
        }

        var clean = builder.ToString().Trim();
        if (clean.Length == 0 || clean.All(c => c is '.' or '_'))
        {
            clean = "file" + SafeExtension(clean);
        }

        if (clean.Length <= FileProtocol.MaxNameLength)
        {
            return clean;
        }

        var extension = SafeExtension(clean);
        var stem = clean[..^extension.Length];
        var room = FileProtocol.MaxNameLength - extension.Length - 1;
        var cut = room;
        if (cut > 0 && char.IsHighSurrogate(stem[cut - 1]))
        {
            cut--; // Never split a surrogate pair.
        }

        return stem[..Math.Max(0, cut)].TrimEnd() + "…" + extension;
    }

    /// <summary>The extension when it is short and plain (".jpg"), else nothing.</summary>
    private static string SafeExtension(string name)
    {
        var extension = Path.GetExtension(name);
        return extension.Length is > 1 and <= 10 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : string.Empty;
    }
}
