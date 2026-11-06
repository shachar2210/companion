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
/// Why a pairing ticket couldn't be redeemed (M1.4), so the phone can say what to do instead of only
/// "invalid". Sent as the reason of the <see cref="Protocol.CloseCodes.PairingInvalid"/> close (wire
/// names in <see cref="PairingRefusals"/>). None of them reveals a token or code: they tell a client
/// whether a pairing code is showing on the PC, which anyone on the LAN can try anyway.
/// </summary>
public enum PairingRefusal
{
    /// <summary>No pairing code is showing: none since the host started, or the PC withdrew it (full list).</summary>
    NoCode,

    /// <summary>The current code's five minutes are over.</summary>
    Expired,

    /// <summary>The last code was already redeemed (by this phone or another one).</summary>
    Used,

    /// <summary>A QR token that isn't the current one: an older QR code, after P showed a new one.</summary>
    Replaced,

    /// <summary>A typed code that doesn't match the current one; it counts against the ticket.</summary>
    WrongCode,

    /// <summary>Too many wrong codes withdrew the ticket (this one may have been the last).</summary>
    Withdrawn,
}

/// <summary>The wire names of <see cref="PairingRefusal"/> (protocol fixtures, <c>pairing.refusals</c>).</summary>
public static class PairingRefusals
{
    public static readonly IReadOnlyList<PairingRefusal> All = Enum.GetValues<PairingRefusal>();

    public static string WireName(PairingRefusal refusal) => refusal switch
    {
        PairingRefusal.NoCode => "no_code",
        PairingRefusal.Expired => "expired",
        PairingRefusal.Used => "used",
        PairingRefusal.Replaced => "replaced",
        PairingRefusal.WrongCode => "wrong_code",
        PairingRefusal.Withdrawn => "withdrawn",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
    };

    /// <summary>
    /// The close reason for a refusal: the wire name first (what the phone reads), then words for logs.
    /// Well under the 123-byte limit of a WebSocket close reason.
    /// </summary>
    public static string CloseReason(PairingRefusal refusal) => $"{WireName(refusal)}: " + refusal switch
    {
        PairingRefusal.NoCode => "no pairing code is showing on the PC",
        PairingRefusal.Expired => "the pairing code has expired",
        PairingRefusal.Used => "the pairing code was already used",
        PairingRefusal.Replaced => "this QR code is no longer the current one",
        PairingRefusal.WrongCode => "the typed code doesn't match",
        _ => "too many wrong codes withdrew the pairing code",
    };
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

    /// <summary>Why there is no ticket now: what a redemption is told while <see cref="_ticket"/> is null.</summary>
    private PairingRefusal _noTicket = PairingRefusal.NoCode;

    /// <summary>Raised (outside any lock) when a ticket is redeemed and needs a decision.</summary>
    public event Action<PairingAttempt>? AttemptStarted;

    /// <summary>Raised (outside any lock) when too many wrong codes withdrew the ticket.</summary>
    public event Action? TicketWithdrawn;

    /// <summary>Raised (outside any lock) for every refused redemption, with how it was tried. Never carries the token or code.</summary>
    public event Action<PairingRefusal, PairingMethod>? Refused;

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
    public PairingAttempt? TryRedeem(string token, string deviceName, string remoteAddress, TrustedDevice? replaces = null) =>
        TryRedeem(token, deviceName, remoteAddress, replaces, out _);

    /// <inheritdoc cref="TryRedeem(string, string, string, TrustedDevice?)"/>
    /// <param name="refusal">Why it was refused, when it returns null.</param>
    public PairingAttempt? TryRedeem(string token, string deviceName, string remoteAddress, TrustedDevice? replaces, out PairingRefusal refusal)
    {
        PairingAttempt? attempt = null;
        refusal = default;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (Unusable(now) is { } unusable)
            {
                refusal = unusable;
            }
            else if (!SecureTokens.FixedTimeEquals(_ticket!.Token, token))
            {
                // Wrong tokens don't count against the ticket: 128 bits can't be guessed.
                refusal = PairingRefusal.Replaced;
            }
            else
            {
                attempt = Consume(deviceName, remoteAddress, now, PairingMethod.QrCode, replaces);
            }
        }

        if (attempt is null)
        {
            Refused?.Invoke(refusal, PairingMethod.QrCode);
            return null;
        }

        return Started(attempt);
    }

    /// <summary>
    /// Redeems the typed <paramref name="code"/>, like <see cref="TryRedeem(string, string, string, TrustedDevice?)"/>.
    /// A wrong code counts against the ticket; the last allowed one withdraws it (<see cref="TicketWithdrawn"/>).
    /// </summary>
    public PairingAttempt? TryRedeemCode(string code, string deviceName, string remoteAddress, TrustedDevice? replaces = null) =>
        TryRedeemCode(code, deviceName, remoteAddress, replaces, out _);

    /// <inheritdoc cref="TryRedeemCode(string, string, string, TrustedDevice?)"/>
    /// <param name="refusal">Why it was refused, when it returns null.</param>
    public PairingAttempt? TryRedeemCode(string code, string deviceName, string remoteAddress, TrustedDevice? replaces, out PairingRefusal refusal)
    {
        PairingAttempt? attempt = null;
        var withdrawn = false;
        refusal = default;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (Unusable(now) is { } unusable)
            {
                refusal = unusable;
            }
            else if (SecureTokens.FixedTimeEquals(_ticket!.Code, code))
            {
                attempt = Consume(deviceName, remoteAddress, now, PairingMethod.TypedCode, replaces);
            }
            else if (++_wrongCodes >= ProtocolConstants.MaxPairingCodeAttempts)
            {
                _ticket = null;
                _noTicket = PairingRefusal.Withdrawn;
                withdrawn = true;
                refusal = PairingRefusal.Withdrawn;
            }
            else
            {
                refusal = PairingRefusal.WrongCode;
            }
        }

        if (withdrawn)
        {
            TicketWithdrawn?.Invoke();
        }

        if (attempt is null)
        {
            Refused?.Invoke(refusal, PairingMethod.TypedCode);
            return null;
        }

        return Started(attempt);
    }

    /// <summary>Why no ticket can be redeemed at <paramref name="now"/>, or null while the current one is usable. Call under the lock.</summary>
    private PairingRefusal? Unusable(DateTimeOffset now) =>
        _ticket is null ? _noTicket
        : now >= _ticket.ExpiresAt ? PairingRefusal.Expired
        : null;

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
            _noTicket = PairingRefusal.NoCode;
        }
    }

    /// <summary>Invalidates the current ticket and cancels every pending attempt.</summary>
    public void Reset()
    {
        PairingAttempt[] pending;
        lock (_gate)
        {
            _ticket = null;
            _noTicket = PairingRefusal.NoCode;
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
        _noTicket = PairingRefusal.Used;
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
