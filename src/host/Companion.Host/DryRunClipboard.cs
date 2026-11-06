using Companion.Core.Clipboard;

namespace Companion.Host;

/// <summary>
/// A clipboard that lives in memory, for <c>--dry-run</c>: the host never touches the PC's real
/// clipboard while testing. "Get PC clipboard" returns what "Copy to PC" last stored (initially
/// nothing). Prints sizes only, never text.
/// </summary>
internal sealed class DryRunClipboard(Action<string> info) : IClipboard
{
    private readonly Lock _gate = new();
    private string? _text;

    public Task<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            info($"[dry-run] PC clipboard read ({_text?.Length ?? 0} characters)");
            return Task.FromResult(string.IsNullOrEmpty(_text)
                ? ClipboardReadResult.Of(ClipboardReadStatus.Empty)
                : new ClipboardReadResult(ClipboardReadStatus.Text, _text));
        }
    }

    public Task<ClipboardWriteStatus> WriteTextAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _text = text;
        }

        info($"[dry-run] PC clipboard set ({text.Length} characters)");
        return Task.FromResult(ClipboardWriteStatus.Written);
    }
}
