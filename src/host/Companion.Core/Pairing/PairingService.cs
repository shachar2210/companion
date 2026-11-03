namespace Companion.Core.Pairing;

/// <summary>A pairing token for the QR code. It is single-use and expires at <see cref="ExpiresAt"/>.</summary>
public sealed record PairingTicket(string Token, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"PairingTicket {{ ExpiresAt = {ExpiresAt:O}, Token = *** }}";
}

public enum PairingDecision
{
    Approved,
    Denied,
    TimedOut,
    Cancelled,
}

/// <summary>
/// A redeemed pairing token waiting for the PC user's decision. The same <see cref="ConfirmationCode"/>
/// is shown on the phone and on the PC, so the user can tell their own request from a racing one.
/// </summary>
public sealed class PairingAttempt
{
    private readonly TaskCompletionSource<PairingDecision> _decision =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PairingAttempt(string deviceName, string remoteAddress, string confirmationCode, DateTimeOffset requestedAt)
    {
        DeviceName = deviceName;
        RemoteAddress = remoteAddress;
        ConfirmationCode = confirmationCode;
        RequestedAt = requestedAt;
    }

    public string DeviceName { get; }

    public string RemoteAddress { get; }

    public string ConfirmationCode { get; }

    public DateTimeOffset RequestedAt { get; }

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
/// <see cref="PairingAttempt"/> that needs explicit approval on the PC. At most one ticket is
/// valid at a time: issuing a new one invalidates the previous one.
/// </summary>
public sealed class PairingService(TimeProvider time, TimeSpan ticketLifetime)
{
    private readonly Lock _gate = new();
    private readonly List<PairingAttempt> _pending = [];
    private PairingTicket? _ticket;

    /// <summary>Raised (outside any lock) when a ticket is redeemed and needs a decision.</summary>
    public event Action<PairingAttempt>? AttemptStarted;

    public PairingTicket IssueTicket()
    {
        var ticket = new PairingTicket(SecureTokens.Create(16), time.GetUtcNow() + ticketLifetime);
        lock (_gate)
        {
            _ticket = ticket;
        }

        return ticket;
    }

    /// <summary>
    /// Redeems <paramref name="token"/>. Returns null if it is unknown, expired or already used.
    /// The ticket is consumed even if the attempt is later denied, so a denied or abandoned
    /// request can never be retried with the same QR code.
    /// </summary>
    public PairingAttempt? TryRedeem(string token, string deviceName, string remoteAddress)
    {
        PairingAttempt attempt;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_ticket is null || now >= _ticket.ExpiresAt || !SecureTokens.FixedTimeEquals(_ticket.Token, token))
            {
                return null;
            }

            _ticket = null;
            attempt = new PairingAttempt(deviceName, remoteAddress, SecureTokens.CreateSixDigitCode(), now);
            _pending.Add(attempt);
        }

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

    /// <summary>Invalidates the current ticket (the QR code); attempts already waiting for a decision stay.</summary>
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
}
