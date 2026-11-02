using Companion.Core.Pairing;

namespace Companion.Core.Tests;

public sealed class PairingServiceTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly PairingService _pairing;

    public PairingServiceTests() => _pairing = new PairingService(_time, TimeSpan.FromMinutes(5));

    [Fact]
    public void A_ticket_can_be_redeemed_exactly_once()
    {
        var ticket = _pairing.IssueTicket();

        var attempt = _pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23");

        Assert.NotNull(attempt);
        Assert.Matches("^[0-9]{6}$", attempt.ConfirmationCode);
        Assert.True(attempt.IsPending);
        Assert.Null(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void An_expired_ticket_is_rejected()
    {
        var ticket = _pairing.IssueTicket();
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void Issuing_a_new_ticket_invalidates_the_previous_one()
    {
        var old = _pairing.IssueTicket();
        var current = _pairing.IssueTicket();

        Assert.NotEqual(old.Token, current.Token);
        Assert.Null(_pairing.TryRedeem(old.Token, "iPhone", "192.168.1.23"));
        Assert.NotNull(_pairing.TryRedeem(current.Token, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void A_wrong_token_is_rejected_and_does_not_consume_the_ticket()
    {
        var ticket = _pairing.IssueTicket();

        Assert.Null(_pairing.TryRedeem("AAAAAAAAAAAAAAAAAAAAAA", "iPhone", "192.168.1.23"));
        Assert.NotNull(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public async Task Redeeming_raises_AttemptStarted_and_decisions_are_final()
    {
        PairingAttempt? raised = null;
        _pairing.AttemptStarted += a => raised = a;
        var attempt = _pairing.TryRedeem(_pairing.IssueTicket().Token, "iPhone", "192.168.1.23")!;

        Assert.Same(attempt, raised);
        Assert.True(attempt.Approve());
        Assert.False(attempt.Deny());
        Assert.Equal(PairingDecision.Approved, await attempt.Decision);
    }

    [Fact]
    public async Task Reset_cancels_pending_attempts_and_the_current_ticket()
    {
        var attempt = _pairing.TryRedeem(_pairing.IssueTicket().Token, "iPhone", "192.168.1.23")!;
        var unused = _pairing.IssueTicket();

        _pairing.Reset();

        Assert.Equal(PairingDecision.Cancelled, await attempt.Decision);
        Assert.Null(_pairing.TryRedeem(unused.Token, "iPhone", "192.168.1.23"));
        Assert.Empty(_pairing.PendingAttempts);
    }
}

public sealed class DeviceRegistryTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly DeviceRegistry _devices;

    public DeviceRegistryTests() => _devices = new DeviceRegistry(_time, TimeSpan.FromHours(12), capacity: 2);

    [Fact]
    public void Only_the_issued_secret_authenticates_the_device()
    {
        var credential = _devices.Add("iPhone");

        Assert.Equal(credential.Device, _devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        Assert.Null(_devices.Authenticate(credential.Device.DeviceId, credential.Secret + "x"));
        Assert.Null(_devices.Authenticate("unknown-device-id-0000", credential.Secret));
        Assert.True(credential.Secret.Length >= 43, "secrets carry 256 bits");
    }

    [Fact]
    public void Trust_expires()
    {
        var credential = _devices.Add("iPhone");
        _time.Advance(TimeSpan.FromHours(12));

        Assert.Null(_devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        Assert.Empty(_devices.List());
    }

    [Fact]
    public void The_oldest_device_is_evicted_beyond_capacity()
    {
        var first = _devices.Add("one");
        _time.Advance(TimeSpan.FromSeconds(1));
        var second = _devices.Add("two");
        _time.Advance(TimeSpan.FromSeconds(1));
        var third = _devices.Add("three");

        Assert.False(_devices.IsTrusted(first.Device.DeviceId));
        Assert.True(_devices.IsTrusted(second.Device.DeviceId));
        Assert.True(_devices.IsTrusted(third.Device.DeviceId));
    }

    [Fact]
    public void RevokeAll_forgets_every_device()
    {
        var credential = _devices.Add("iPhone");

        Assert.Equal(1, _devices.RevokeAll());
        Assert.Null(_devices.Authenticate(credential.Device.DeviceId, credential.Secret));
    }

    [Fact]
    public void Credentials_are_redacted_from_ToString()
    {
        var credential = _devices.Add("iPhone");

        Assert.DoesNotContain(credential.Secret, credential.ToString());
    }
}
