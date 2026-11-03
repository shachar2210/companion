using Companion.Core.Clipboard;
using Companion.Core.Input;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Host;

public enum TransferDirection
{
    /// <summary>Text from the phone (Copy to PC, Paste in PC app, Type it).</summary>
    ToPc,

    /// <summary>The PC clipboard, on the phone's request.</summary>
    FromPc,
}

/// <summary>What the console shows about a finished transfer: sizes and outcomes, never text.</summary>
/// <param name="Deliver">For <see cref="TransferDirection.ToPc"/>: what was asked for.</param>
/// <param name="Characters">Size of the text in UTF-16 units; 0 when the text never arrived or was never read.</param>
public sealed record TransferReport(
    string? DeviceName, TransferDirection Direction, TransferDelivery? Deliver, int Characters, string? Error, string? Warning);

/// <summary>What a <see cref="TransferSession"/> needs from its connection.</summary>
internal interface ITransferChannel
{
    Task SendAckAsync(string id, int part);

    Task SendResultAsync(TransferResultMessage result);

    Task SendPartAsync(string id, int part, int parts, string text);

    /// <summary>The session's input lease while it is active; null once it is closing.</summary>
    InputLease? Lease { get; }
}

/// <summary>
/// Text transfer for one connection: assembles text from the phone and delivers it (clipboard, paste
/// or typing), and sends the PC clipboard on request. One transfer per direction at a time.
/// <list type="bullet">
/// <item>Called from the connection's receive loop, which it never blocks: clipboard work and typing
/// run on other threads, and pointer input keeps flowing meanwhile.</item>
/// <item>Ends with the session (<see cref="Abort"/>): a pending clipboard write or the rest of a typed
/// text never happens after a disconnect, a replacement or a revocation.</item>
/// <item>Never logs or reports text: <see cref="TransferReport"/> carries sizes and codes only.</item>
/// </list>
/// </summary>
internal sealed class TransferSession
{
    /// <summary>Pause between typed chunks, so the target app keeps up and pointer input interleaves.</summary>
    internal static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(10);

    private readonly IClipboard _clipboard;
    private readonly TimeProvider _time;
    private readonly ITransferChannel _channel;
    private readonly Action<TransferReport>? _report;
    private readonly Action? _injecting;
    private readonly KeyboardLabArchive? _lab;
    private readonly Func<string?> _deviceName;
    private readonly CancellationTokenSource _ended = new();
    private readonly Lock _gate = new();
    private readonly TransferIds _ids = new();
    private readonly InboundTransfers _inbound;
    private OutboundTransfer? _outbound;
    private int _outboundCharacters;
    private string? _reading;
    private string? _cancelDelivery;

    /// <param name="injecting">Called just before Ctrl+V or typing is injected (the console then ignores its keys).</param>
    /// <param name="lab">Where keyboard-lab recordings go (development only); null when the lab is off.</param>
    public TransferSession(
        IClipboard clipboard,
        TimeProvider time,
        ITransferChannel channel,
        Func<string?> deviceName,
        Action<TransferReport>? report,
        Action? injecting = null,
        KeyboardLabArchive? lab = null)
    {
        _lab = lab;
        _clipboard = clipboard;
        _time = time;
        _channel = channel;
        _deviceName = deviceName;
        _report = report;
        _injecting = injecting;
        _inbound = new InboundTransfers(time, _ids);
    }

    public async Task OnTextAsync(TransferTextMessage message)
    {
        InboundOutcome outcome;
        lock (_gate)
        {
            outcome = _inbound.Accept(message);
        }

        switch (outcome.Status)
        {
            case InboundStatus.Acknowledged:
                await _channel.SendAckAsync(outcome.Id, outcome.Part);
                break;
            case InboundStatus.Completed:
                await _channel.SendAckAsync(outcome.Id, outcome.Part);
                Observe(DeliverAsync(outcome.Completed!));
                break;
            case InboundStatus.Rejected:
                await _channel.SendResultAsync(new TransferResultMessage(outcome.Id, false, outcome.Error, Bytes: outcome.Bytes));
                Report(TransferDirection.ToPc, message.Deliver, 0, outcome.Error, null);
                break;
        }
    }

    public async Task OnClipboardGetAsync(ClipboardGetMessage message)
    {
        string? error = null;
        lock (_gate)
        {
            if (_reading is not null || _outbound is not null)
            {
                error = TransferErrors.Busy;
            }
            else if (!_ids.TryUse(message.Id))
            {
                error = TransferErrors.Duplicate;
            }
            else
            {
                _reading = message.Id;
            }
        }

        if (error is not null)
        {
            await _channel.SendResultAsync(new TransferResultMessage(message.Id, false, error));
            return;
        }

        Observe(ReadAndSendAsync(message.Id));
    }

    public async Task OnAckAsync(TransferAckMessage message)
    {
        int? next = null;
        var parts = 0;
        string? text = null;
        var finished = false;
        var characters = 0;
        lock (_gate)
        {
            if (_outbound is not { } outbound || outbound.Id != message.Id)
            {
                return; // Stale (cancelled or timed out): nothing to do.
            }

            next = outbound.Acknowledge(message.Part);
            if (next is { } part)
            {
                parts = outbound.Parts;
                text = outbound.TextOf(part);
            }
            else if (outbound.IsFinished)
            {
                finished = true;
                characters = _outboundCharacters;
                _outbound = null;
            }
        }

        if (next is { } nextPart)
        {
            await _channel.SendPartAsync(message.Id, nextPart, parts, text!);
        }
        else if (finished)
        {
            Report(TransferDirection.FromPc, null, characters, null, null);
        }
    }

    public async Task OnCancelAsync(TransferCancelMessage message)
    {
        bool cancelledArriving;
        lock (_gate)
        {
            cancelledArriving = _inbound.Cancel(message.Id);
            if (_inbound.Delivering == message.Id)
            {
                _cancelDelivery = message.Id; // Stops Type it between chunks; a clipboard write can't be undone.
            }

            if (_outbound?.Id == message.Id)
            {
                _outbound = null;
            }

            if (_reading == message.Id)
            {
                _reading = null;
            }
        }

        if (cancelledArriving)
        {
            await _channel.SendResultAsync(new TransferResultMessage(message.Id, false, TransferErrors.Cancelled));
        }
    }

    /// <summary>Called for every message the session receives: abandons transfers idle for 30 seconds.</summary>
    public async Task CheckTimeoutsAsync()
    {
        string? expired;
        lock (_gate)
        {
            expired = _inbound.ExpireIdle();
            if (_outbound is { IsIdle: true })
            {
                _outbound = null;
            }
        }

        if (expired is not null)
        {
            await _channel.SendResultAsync(new TransferResultMessage(expired, false, TransferErrors.Timeout));
            Report(TransferDirection.ToPc, null, 0, TransferErrors.Timeout, null);
        }
    }

    /// <summary>The session ended: nothing pending may reach the clipboard or the keyboard any more.</summary>
    public void Abort()
    {
        _ended.Cancel();
        lock (_gate)
        {
            _inbound.Reset();
            _outbound = null;
            _reading = null;
        }
    }

    private async Task DeliverAsync(CompletedTransfer transfer)
    {
        var token = _ended.Token;
        string? error = null;
        string? warning = null;
        try
        {
            switch (transfer.Deliver)
            {
                case TransferDelivery.Clipboard:
                    error = await WriteClipboardAsync(transfer.Text, token);
                    break;
                case TransferDelivery.Paste:
                    error = await WriteClipboardAsync(transfer.Text, token);
                    if (error is null)
                    {
                        token.ThrowIfCancellationRequested();
                        _injecting?.Invoke();
                        warning = Code(_channel.Lease?.Paste() ?? TextInputOutcome.Failed);
                    }

                    break;
                case TransferDelivery.Type:
                    error = await TypeAsync(transfer, token);
                    break;
                case TransferDelivery.Lab:
                    // Development only: a file on the PC, never the clipboard or the keyboard. Written on
                    // the thread pool: this method runs on the receive loop until its first real await.
                    var lab = _lab;
                    error = lab is null
                        ? TransferErrors.NotAvailable
                        : await Task.Run(() => lab.Save(transfer.Text, _time.GetUtcNow()).Error, token);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            return; // The session ended: no result, and nothing more reaches the PC.
        }
        finally
        {
            lock (_gate)
            {
                _inbound.Finish(transfer.Id);
                if (_cancelDelivery == transfer.Id)
                {
                    _cancelDelivery = null;
                }
            }
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        await _channel.SendResultAsync(new TransferResultMessage(transfer.Id, error is null, error, warning));
        Report(TransferDirection.ToPc, transfer.Deliver, transfer.Text.Length, error, warning);
    }

    private async Task<string?> WriteClipboardAsync(string text, CancellationToken token)
    {
        if (_channel.Lease is null)
        {
            throw new OperationCanceledException(token); // Closing: deliver nothing.
        }

        return await _clipboard.WriteTextAsync(TransferText.ToCrLf(text), token) switch
        {
            ClipboardWriteStatus.Written => null,
            ClipboardWriteStatus.Busy => TransferErrors.ClipboardBusy,
            _ => TransferErrors.ClipboardFailed,
        };
    }

    /// <summary>Types the text in chunks, stopping at once if the session ends or the phone cancels.</summary>
    private async Task<string?> TypeAsync(CompletedTransfer transfer, CancellationToken token)
    {
        _injecting?.Invoke();
        foreach (var chunk in TypingPlan.Chunks(TransferText.ToLf(transfer.Text)))
        {
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_cancelDelivery == transfer.Id)
                {
                    return TransferErrors.Cancelled;
                }
            }

            var lease = _channel.Lease ?? throw new OperationCanceledException(token);
            if (Code(lease.TypeText(chunk)) is { } failure)
            {
                return failure;
            }

            await Task.Delay(TypingPause, _time, token);
        }

        return null;
    }

    private async Task ReadAndSendAsync(string id)
    {
        ClipboardReadResult read;
        try
        {
            read = await _clipboard.ReadTextAsync(_ended.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        string? error = null;
        long? bytes = null;
        IReadOnlyList<string>? parts = null;
        var characters = 0;
        switch (read.Status)
        {
            case ClipboardReadStatus.Text:
                var text = TransferText.Repair(TransferText.ToLf(read.Text!));
                var size = TransferText.Utf8Length(text);
                if (size > ProtocolConstants.MaxTransferTextBytes)
                {
                    error = TransferErrors.TooLarge;
                    bytes = size;
                }
                else
                {
                    parts = TransferText.Split(text);
                    characters = text.Length;
                }

                break;
            case ClipboardReadStatus.TooLarge:
                error = TransferErrors.TooLarge;
                bytes = read.Size;
                break;
            default:
                error = read.Status switch
                {
                    ClipboardReadStatus.Empty => TransferErrors.Empty,
                    ClipboardReadStatus.NotText => TransferErrors.NotText,
                    ClipboardReadStatus.Private => TransferErrors.Private,
                    ClipboardReadStatus.Busy => TransferErrors.ClipboardBusy,
                    _ => TransferErrors.ClipboardFailed,
                };
                break;
        }

        OutboundTransfer? outbound = null;
        lock (_gate)
        {
            if (_reading != id || _ended.IsCancellationRequested)
            {
                return; // Cancelled by the phone, or the session ended: send nothing.
            }

            _reading = null;
            if (parts is not null)
            {
                outbound = new OutboundTransfer(id, parts, _time);
                _outbound = outbound;
                _outboundCharacters = characters;
            }
        }

        if (outbound is null)
        {
            await _channel.SendResultAsync(new TransferResultMessage(id, false, error, Bytes: bytes));
            Report(TransferDirection.FromPc, null, 0, error, null);
            return;
        }

        await _channel.SendPartAsync(id, 0, outbound.Parts, outbound.TextOf(0));
    }

    /// <summary>The protocol code for an input outcome (also used for <c>input.refused</c>); null when it was sent.</summary>
    internal static string? Code(TextInputOutcome outcome) => outcome switch
    {
        TextInputOutcome.Sent => null,
        TextInputOutcome.ModifierHeld => TransferErrors.ModifierHeld,
        TextInputOutcome.ElevatedTarget => TransferErrors.ElevatedTarget,
        TextInputOutcome.NoTarget => TransferErrors.NoTarget,
        _ => TransferErrors.InputFailed,
    };

    private void Report(TransferDirection direction, TransferDelivery? deliver, int characters, string? error, string? warning) =>
        _report?.Invoke(new TransferReport(_deviceName(), direction, deliver, characters, error, warning));

    /// <summary>
    /// Runs background work tied to the socket without awaiting it. If the connection went away
    /// meanwhile there is nobody to tell; any other failure must not take the host down either (the
    /// phone then times out). Exceptions are dropped unseen: their messages could carry no text, but
    /// nothing here needs them.
    /// </summary>
    private static void Observe(Task task) => _ = task.ContinueWith(
        static t => _ = t.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
}
