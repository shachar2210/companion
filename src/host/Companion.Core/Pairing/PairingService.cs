using Companion.Core.Protocol;

namespace Companion.Core.Pairing;

/// <summary>
/// The current pairing ticket: a token for the QR code and a short code to type on the phone instead
/// (<see cref="DisplayCode"/>). Either redeems it once; it expires at <see cref="ExpiresAt"/>.
/// </summary>
public sealed record PairingTicket(string Token, string Code, DateTimeOffset ExpiresAt)
{
    /// <summary>The code as the PC shows it, in two groups of four ("4821 0937").</summary>
    public string DisplayCode => Code.Length == 8 ? $"{Code[..4]} {Code[4..]}" : Code;

    public override string ToString() => $"PairingTicket {{ ExpiresAt = {ExpiresAt:O}, Token = ***, Code = *** }}";
}

public enum PairingDecision
{
    Approved,
    Denied,
    TimedOut,
    Cancelled,
}

/// <summary>How a ticket was redeemed, for the PC's approval prompt.</summary>
public enum PairingMethod
{
    QrCode,
    TypedCode,
}

/// <summary>
/// A redeemed pairing ticket waiting for the PC user's decision. The same <see cref="ConfirmationCode"/>
/// is shown on the phone and on the PC, so the user can tell their own request from a racing one.
/// </summary>
public sealed class PairingAttempt
{
    private readonly TaskCompletionSource<PairingDecision> _decision =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PairingAttempt(string deviceName, string remoteAddress, string confirmationCode, DateTimeOffset requestedAt, PairingMethod method, TrustedDevice? replaces)
    {
        DeviceName = deviceName;
        RemoteAddress = remoteAddress;
        ConfirmationCode = confirmationCode;
        RequestedAt = requestedAt;
        Method = method;
        Replaces = replaces;
    }

    public string DeviceName { get; }

    public string RemoteAddress { get; }

    public string ConfirmationCode { get; }

    public DateTimeOffset RequestedAt { get; }

    public PairingMethod Method { get; }

    /// <summary>
    /// The trusted device this request replaces once approved: the client proved its earlier credential
    /// (verified before the ticket was redeemed). Null for a new device.
    /// </summary>
    public TrustedDevice? Replaces { get; }

    public Task<PairingDecision> Decision => _decision.Task;

    public bool IsPending => !_decision.Task.IsCompleted;

    /// <summary>Each method returns false if the attempt was already decided.</summary>
    public bool Approve() => _decision.TrySetResult(PairingDecision.Approved);

    public bool Deny() => _decision.TrySetResult(PairingDecision.Denied);

    public bool Expire() => _decision.TrySetResult(PairingDecision.TimedOut);

    public bool Cancel() => _decision.TrySetResult(PairingDecision.Cancelled);
}

/// <summary>
/// Issues short-lived, single-use pairing tickets and turns a redeemed ticket into a
/// <see cref="PairingAttempt"/> that needs explicit approval on the PC. At most one ticket is valid at
/// a time: issuing a new one invalidates the previous one.
/// <para>
/// A ticket is redeemed by its token (from the QR code, 128 random bits) or by its typed code
/// (<see cref="ProtocolConstants.PairingCodeDigits"/> digits). The code is guessable in principle, so
/// after <see cref="ProtocolConstants.MaxPairingCodeAttempts"/> wrong codes the ticket is withdrawn
/// until the PC shows a new one: at most that many guesses per ticket, whoever sends them. Approval on
/// the PC is still required either way.
/// </para>
/// </summary>
public sealed class PairingService(TimeProvider time, TimeSpan ticketLifetime)
{
    private readonly Lock _gate = new();
    private readonly List<PairingAttempt> _pending = [];
    private PairingTicket? _ticket;
    private int _wrongCodes;

    /// <summary>Raised (outside any lock) when a ticket is redeemed and needs a decision.</summary>
    public event Action<PairingAttempt>? AttemptStarted;

    /// <summary>Raised (outside any lock) when too many wrong codes withdrew the ticket.</summary>
    public event Action? TicketWithdrawn;

    public PairingTicket IssueTicket()
    {
        var ticket = new PairingTicket(SecureTokens.Create(16), SecureTokens.CreateDigits(ProtocolConstants.PairingCodeDigits), time.GetUtcNow() + ticketLifetime);
        lock (_gate)
        {
            _ticket = ticket;
            _wrongCodes = 0;
        }

        return ticket;
    }

    /// <summary>
    /// Redeems <paramref name="token"/> from the QR code. Returns null if it is unknown, expired or
    /// already used. The ticket is consumed even if the attempt is later denied, so a denied or
    /// abandoned request can never be retried with the same QR code.
    /// </summary>
    public PairingAttempt? TryRedeem(string token, string deviceName, string remoteAddress, TrustedDevice? replaces = null)
    {
        PairingAttempt attempt;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_ticket is null || now >= _ticket.ExpiresAt || !SecureTokens.FixedTimeEquals(_ticket.Token, token))
            {
                return null;
            }

            attempt = Consume(deviceName, remoteAddress, now, PairingMethod.QrCode, replaces);
        }

        return Started(attempt);
    }

    /// <summary>
    /// Redeems the typed <paramref name="code"/>, like <see cref="TryRedeem"/>. A wrong code counts
    /// against the ticket; the last allowed one withdraws it (<see cref="TicketWithdrawn"/>).
    /// </summary>
    public PairingAttempt? TryRedeemCode(string code, string deviceName, string remoteAddress, TrustedDevice? replaces = null)
    {
        PairingAttempt? attempt = null;
        var withdrawn = false;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_ticket is null || now >= _ticket.ExpiresAt)
            {
                return null;
            }

            if (SecureTokens.FixedTimeEquals(_ticket.Code, code))
            {
                attempt = Consume(deviceName, remoteAddress, now, PairingMethod.TypedCode, replaces);
            }
            else if (++_wrongCodes >= ProtocolConstants.MaxPairingCodeAttempts)
            {
                _ticket = null;
                withdrawn = true;
            }
        }

        if (withdrawn)
        {
            TicketWithdrawn?.Invoke();
        }

        return attempt is null ? null : Started(attempt);
    }

    /// <summary>Wrong codes typed against the current ticket (for tests and the console).</summary>
    public int WrongCodes
    {
        get
        {
            lock (_gate)
            {
                return _wrongCodes;
            }
        }
    }

    /// <summary>Attempts still waiting for a decision. Decided ones are dropped from the list asynchronously, so filter here too.</summary>
    public IReadOnlyList<PairingAttempt> PendingAttempts
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending.Where(a => a.IsPending)];
            }
        }
    }

    /// <summary>Invalidates the current ticket (the QR code and its typed code); attempts already waiting for a decision stay.</summary>
    public void InvalidateTicket()
    {
        lock (_gate)
        {
            _ticket = null;
        }
    }

    /// <summary>Invalidates the current ticket and cancels every pending attempt.</summary>
    public void Reset()
    {
        PairingAttempt[] pending;
        lock (_gate)
        {
            _ticket = null;
            pending = [.. _pending];
        }

        foreach (var attempt in pending)
        {
            attempt.Cancel();
        }
    }

    /// <summary>Uses up the ticket for a new attempt. Call under the lock.</summary>
    private PairingAttempt Consume(string deviceName, string remoteAddress, DateTimeOffset now, PairingMethod method, TrustedDevice? replaces)
    {
        _ticket = null;
        var attempt = new PairingAttempt(deviceName, remoteAddress, SecureTokens.CreateSixDigitCode(), now, method, replaces);
        _pending.Add(attempt);
        return attempt;
    }

    /// <summary>Tracks the attempt until decided and announces it. Outside the lock.</summary>
    private PairingAttempt Started(PairingAttempt attempt)
    {
        attempt.Decision.ContinueWith(
            _ =>
            {
                lock (_gate)
                {
                    _pending.Remove(attempt);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        AttemptStarted?.Invoke(attempt);
        return attempt;
    }
}
