using System.Text;
using Companion.Core.Protocol;

namespace Companion.Core.Transfers;

/// <summary>Text from the phone that has fully arrived and passed every limit. Never logged: the text is redacted.</summary>
public sealed record CompletedTransfer(string Id, TransferDelivery Deliver, string Text)
{
    public override string ToString() => $"CompletedTransfer {{ Id = {Id}, Deliver = {Deliver}, Text = *** ({Text.Length} chars) }}";
}

public enum InboundStatus
{
    /// <summary>The part was stored; acknowledge it so the phone sends the next one.</summary>
    Acknowledged,

    /// <summary>The last part arrived: acknowledge it and deliver <see cref="InboundOutcome.Completed"/>.</summary>
    Completed,

    /// <summary>The part was refused; report <see cref="InboundOutcome.Error"/> for <see cref="InboundOutcome.Id"/>.</summary>
    Rejected,
}

public sealed record InboundOutcome(InboundStatus Status, string Id, int Part, string? Error = null, long? Bytes = null, CompletedTransfer? Completed = null);

/// <summary>
/// Ids already used in one session, so a repeated id is refused instead of being confused with an
/// earlier transfer. Bounded: the oldest ids are forgotten first.
/// </summary>
public sealed class TransferIds
{
    private const int Capacity = 256;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    /// <summary>Records the id; false if it was used before.</summary>
    public bool TryUse(string id)
    {
        if (!_seen.Add(id))
        {
            return false;
        }

        _order.Enqueue(id);
        if (_order.Count > Capacity)
        {
            _seen.Remove(_order.Dequeue());
        }

        return true;
    }
}

/// <summary>
/// Assembles text from the phone, one transfer at a time per session. Pure state, no I/O; not
/// thread-safe (the session serializes calls).
/// <list type="bullet">
/// <item>Parts must arrive in order with the same <c>parts</c> and <c>deliver</c>; anything else abandons the transfer.</item>
/// <item>Limits: 256 KiB of UTF-8 in total (2,000 UTF-16 units for Type it), checked as parts arrive, so
/// memory stays bounded.</item>
/// <item>A transfer stays active until its delivery has finished (<see cref="Finish"/>), so a second
/// one is refused as <c>busy</c> rather than overtaking it.</item>
/// <item>Nothing is delivered until every part has arrived: an abandoned transfer leaves no trace.</item>
/// </list>
/// </summary>
public sealed class InboundTransfers(TimeProvider time, TransferIds ids)
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMilliseconds(ProtocolConstants.TransferIdleTimeoutMs);

    private Receiving? _receiving;
    private string? _delivering;

    /// <summary>True while a transfer is being received or delivered.</summary>
    public bool IsBusy => _receiving is not null || _delivering is not null;

    /// <summary>The transfer whose text is being delivered (written to the clipboard, pasted or typed), if any.</summary>
    public string? Delivering => _delivering;

    public InboundOutcome Accept(TransferTextMessage part)
    {
        if (_receiving is { } active && active.Id == part.Id)
        {
            return Continue(active, part);
        }

        if (part.Part != 0)
        {
            // A part of a transfer that is not running (abandoned, timed out or never started).
            return Reject(part, TransferErrors.OutOfOrder);
        }

        if (IsBusy)
        {
            return Reject(part, TransferErrors.Busy);
        }

        if (!ids.TryUse(part.Id))
        {
            return Reject(part, TransferErrors.Duplicate);
        }

        var receiving = new Receiving(part.Id, part.Deliver, part.Parts, time.GetTimestamp());
        _receiving = receiving;
        return Continue(receiving, part);
    }

    /// <summary>Abandons a transfer that is still arriving. False if <paramref name="id"/> is not arriving (unknown, or already delivering).</summary>
    public bool Cancel(string id)
    {
        if (_receiving?.Id != id)
        {
            return false;
        }

        Abandon();
        return true;
    }

    /// <summary>Abandons the arriving transfer if no part came for 30 seconds; returns its id.</summary>
    public string? ExpireIdle()
    {
        if (_receiving is not { } active || time.GetElapsedTime(active.LastActivity) < IdleTimeout)
        {
            return null;
        }

        Abandon();
        return active.Id;
    }

    /// <summary>Delivery of <paramref name="id"/> has finished (or was given up): the next transfer may start.</summary>
    public void Finish(string id)
    {
        if (_delivering == id)
        {
            _delivering = null;
        }
    }

    /// <summary>The session ended: forget everything.</summary>
    public void Reset()
    {
        Abandon();
        _delivering = null;
    }

    private InboundOutcome Continue(Receiving active, TransferTextMessage part)
    {
        if (part.Part != active.Next || part.Parts != active.Parts || part.Deliver != active.Deliver)
        {
            Abandon();
            return Reject(part, TransferErrors.OutOfOrder);
        }

        active.Bytes += TransferText.Utf8Length(part.Text);
        if (active.Bytes > ProtocolConstants.MaxTransferTextBytes)
        {
            var bytes = active.Bytes;
            Abandon();
            return Reject(part, TransferErrors.TooLarge, bytes);
        }

        active.Text.Append(part.Text);
        if (active.Deliver == TransferDelivery.Type && active.Text.Length > ProtocolConstants.MaxTypeChars)
        {
            Abandon();
            return Reject(part, TransferErrors.TooLarge);
        }

        active.Next++;
        active.LastActivity = time.GetTimestamp();
        if (active.Next < active.Parts)
        {
            return new InboundOutcome(InboundStatus.Acknowledged, part.Id, part.Part);
        }

        var text = active.Text.ToString();
        _receiving = null;
        if (text.Length == 0)
        {
            return Reject(part, TransferErrors.Empty);
        }

        _delivering = active.Id;
        return new InboundOutcome(InboundStatus.Completed, part.Id, part.Part, Completed: new CompletedTransfer(active.Id, active.Deliver, text));
    }

    private void Abandon()
    {
        _receiving?.Text.Clear();
        _receiving = null;
    }

    private static InboundOutcome Reject(TransferTextMessage part, string error, long? bytes = null) =>
        new(InboundStatus.Rejected, part.Id, part.Part, error, bytes);

    private sealed class Receiving(string id, TransferDelivery deliver, int parts, long started)
    {
        public string Id { get; } = id;

        public TransferDelivery Deliver { get; } = deliver;

        public int Parts { get; } = parts;

        public StringBuilder Text { get; } = new();

        public int Next { get; set; }

        public long Bytes { get; set; }

        public long LastActivity { get; set; } = started;
    }
}

/// <summary>
/// Text going to the phone (the PC clipboard), sent one part at a time: the next part goes out only
/// after the phone acknowledged the previous one, so at most one part is ever queued ahead of the
/// host's other messages. Pure state; not thread-safe.
/// </summary>
public sealed class OutboundTransfer
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMilliseconds(ProtocolConstants.TransferIdleTimeoutMs);

    private readonly TimeProvider _time;
    private readonly IReadOnlyList<string> _parts;
    private long _lastActivity;

    public OutboundTransfer(string id, IReadOnlyList<string> parts, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfZero(parts.Count);
        Id = id;
        _parts = parts;
        _time = time;
        _lastActivity = time.GetTimestamp();
    }

    public string Id { get; }

    public int Parts => _parts.Count;

    /// <summary>The part that is (or is about to be) on its way.</summary>
    public int Current { get; private set; }

    public bool IsFinished { get; private set; }

    public string TextOf(int part) => _parts[part];

    /// <summary>
    /// Handles the phone's acknowledgement. Returns the next part to send, or null when the transfer
    /// is finished or the acknowledgement does not match the part in flight (ignored).
    /// </summary>
    public int? Acknowledge(int part)
    {
        if (IsFinished || part != Current)
        {
            return null;
        }

        _lastActivity = _time.GetTimestamp();
        if (Current + 1 >= _parts.Count)
        {
            IsFinished = true;
            return null;
        }

        Current++;
        return Current;
    }

    /// <summary>True if the phone has not acknowledged anything for 30 seconds.</summary>
    public bool IsIdle => !IsFinished && _time.GetElapsedTime(_lastActivity) >= IdleTimeout;
}
