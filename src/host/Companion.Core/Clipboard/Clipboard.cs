namespace Companion.Core.Clipboard;

public enum ClipboardReadStatus
{
    Text,
    Empty,
    NotText,

    /// <summary>The copying app marked the content private (<see cref="ClipboardPrivacy"/>); the text was not read.</summary>
    Private,

    /// <summary>More text than one transfer may carry; it was not copied.</summary>
    TooLarge,

    /// <summary>Another app kept the clipboard open.</summary>
    Busy,

    Failed,
}

/// <param name="Text">The clipboard text, as Windows stores it (CR LF line breaks); only for <see cref="ClipboardReadStatus.Text"/>.</param>
/// <param name="Size">For <see cref="ClipboardReadStatus.TooLarge"/>: a lower bound of the size in UTF-8 bytes.</param>
public sealed record ClipboardReadResult(ClipboardReadStatus Status, string? Text = null, long? Size = null)
{
    public static ClipboardReadResult Of(ClipboardReadStatus status) => new(status);

    public override string ToString() => $"ClipboardReadResult {{ Status = {Status}, Text = {(Text is null ? "null" : $"*** ({Text.Length} chars)")}, Size = {Size} }}";
}

public enum ClipboardWriteStatus
{
    Written,
    Busy,
    Failed,
}

/// <summary>
/// The PC clipboard, text only. Implementations must never log or echo the text. Cancelling the token
/// before the operation reaches the clipboard means it never happens (no stale write after a session
/// ends); an operation that has already started completes.
/// </summary>
public interface IClipboard
{
    Task<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken);

    /// <summary>Replaces the clipboard with <paramref name="text"/> (CR LF line breaks). Never partially.</summary>
    Task<ClipboardWriteStatus> WriteTextAsync(string text, CancellationToken cancellationToken);
}

/// <summary>Privacy markers an app put on the clipboard alongside its content.</summary>
/// <param name="ExcludeFromMonitoring">The <c>ExcludeClipboardContentFromMonitorProcessing</c> format is present.</param>
/// <param name="CanIncludeInHistory">The <c>CanIncludeInClipboardHistory</c> DWORD, if present (0 = keep out of history).</param>
/// <param name="CanUploadToCloud">The <c>CanUploadToCloudClipboard</c> DWORD, if present (0 = don't sync to other devices).</param>
/// <param name="ViewerIgnore">The <c>Clipboard Viewer Ignore</c> format (an older convention some password managers use).</param>
/// <param name="WrittenByCompanion">The content is exactly what Companion itself last wrote (its own marker and the
/// clipboard sequence number match), so Companion's own "keep out of history" markers don't count.</param>
public readonly record struct ClipboardMarkers(
    bool ExcludeFromMonitoring,
    uint? CanIncludeInHistory,
    uint? CanUploadToCloud,
    bool ViewerIgnore,
    bool WrittenByCompanion);

/// <summary>
/// Decides whether clipboard text may leave the PC. Best effort: it honors the markers that Windows
/// defines for clipboard history and cloud sync, plus an older convention. Text from an app that sets
/// none of them cannot be recognized as sensitive, which is why the text only ever leaves the PC on an
/// explicit tap on the phone.
/// </summary>
public static class ClipboardPrivacy
{
    public const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    public const string HistoryFormat = "CanIncludeInClipboardHistory";
    public const string CloudFormat = "CanUploadToCloudClipboard";
    public const string ViewerIgnoreFormat = "Clipboard Viewer Ignore";

    /// <summary>Companion's own marker on text it put on the clipboard.</summary>
    public const string CompanionFormat = "Companion.TransferredText";

    public static bool IsPrivate(ClipboardMarkers markers)
    {
        if (markers.WrittenByCompanion)
        {
            return false; // Text that came from the phone may go back to it.
        }

        return markers.ExcludeFromMonitoring
            || markers.ViewerIgnore
            || markers.CanIncludeInHistory is not null and not 1
            || markers.CanUploadToCloud is not null and not 1;
    }
}
