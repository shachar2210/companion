using Companion.Core.Pairing;
using Companion.Core.Protocol;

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
    public void The_typed_code_is_eight_random_digits_shown_in_two_groups()
    {
        var ticket = _pairing.IssueTicket();

        Assert.Matches("^[0-9]{8}$", ticket.Code);
        Assert.Equal($"{ticket.Code[..4]} {ticket.Code[4..]}", ticket.DisplayCode);
        Assert.DoesNotContain(ticket.Code, ticket.ToString());
        Assert.DoesNotContain(ticket.Token, ticket.ToString());
        Assert.NotEqual(ticket.Code, _pairing.IssueTicket().Code); // 1 in 10^8 to collide.
    }

    [Fact]
    public void The_typed_code_redeems_the_same_single_use_ticket_as_the_QR_code()
    {
        var ticket = _pairing.IssueTicket();

        var attempt = _pairing.TryRedeemCode(ticket.Code, "iPhone · Home Screen", "192.168.1.23");

        Assert.NotNull(attempt);
        Assert.Equal(PairingMethod.TypedCode, attempt.Method);
        Assert.Null(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23")); // Used up either way.
        Assert.Null(_pairing.TryRedeemCode(ticket.Code, "iPhone", "192.168.1.23"));

        var next = _pairing.IssueTicket();
        Assert.Equal(PairingMethod.QrCode, _pairing.TryRedeem(next.Token, "iPhone", "192.168.1.23")!.Method);
        Assert.Null(_pairing.TryRedeemCode(next.Code, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void An_expired_code_is_rejected()
    {
        var ticket = _pairing.IssueTicket();
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(_pairing.TryRedeemCode(ticket.Code, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void Five_wrong_codes_withdraw_the_ticket_so_the_code_can_be_guessed_at_most_five_times()
    {
        var withdrawn = 0;
        _pairing.TicketWithdrawn += () => withdrawn++;
        var ticket = _pairing.IssueTicket();
        var wrong = ticket.Code == "00000000" ? "11111111" : "00000000";

        for (var i = 1; i < ProtocolConstants.MaxPairingCodeAttempts; i++)
        {
            Assert.Null(_pairing.TryRedeemCode(wrong, "attacker", "192.168.1.66"));
        }

        Assert.Equal(4, _pairing.WrongCodes);
        Assert.Equal(0, withdrawn);
        Assert.Null(_pairing.TryRedeemCode(wrong, "attacker", "192.168.1.66"));
        Assert.Equal(1, withdrawn);

        // Withdrawn: not even the right code or the QR code works, until the PC shows a new ticket.
        Assert.Null(_pairing.TryRedeemCode(ticket.Code, "iPhone", "192.168.1.23"));
        Assert.Null(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23"));
        var fresh = _pairing.IssueTicket();
        Assert.Equal(0, _pairing.WrongCodes);
        Assert.NotNull(_pairing.TryRedeemCode(fresh.Code, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void Wrong_QR_tokens_do_not_count_against_the_typed_code()
    {
        var ticket = _pairing.IssueTicket();
        for (var i = 0; i < 10; i++)
        {
            Assert.Null(_pairing.TryRedeem("AAAAAAAAAAAAAAAAAAAAAA", "old QR", "192.168.1.23"));
        }

        Assert.Equal(0, _pairing.WrongCodes);
        Assert.NotNull(_pairing.TryRedeemCode(ticket.Code, "iPhone", "192.168.1.23"));
    }

    [Fact]
    public void An_attempt_carries_the_device_it_replaces_and_is_announced_with_it()
    {
        PairingAttempt? raised = null;
        _pairing.AttemptStarted += a => raised = a;
        var old = new TrustedDevice("Xk2pQ7vN0aLm4RtY8sWc1g", "iPhone · Safari", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, PairedSecurely: true);

        var attempt = _pairing.TryRedeem(_pairing.IssueTicket().Token, "iPhone · Safari", "192.168.1.23", replaces: old)!;

        Assert.Same(old, attempt.Replaces);
        Assert.Same(old, raised!.Replaces);
    }

    [Fact]
    public void A_refusal_says_why_the_QR_code_or_typed_code_did_not_work()
    {
        var refused = new List<(PairingRefusal, PairingMethod)>();
        _pairing.Refused += (refusal, method) => refused.Add((refusal, method));

        // Nothing shown yet.
        Assert.Null(_pairing.TryRedeemCode("12345678", "iPhone", "192.168.1.23", null, out var refusal));
        Assert.Equal(PairingRefusal.NoCode, refusal);

        // An older QR code after P showed a new one; a typed code that doesn't match.
        var old = _pairing.IssueTicket();
        var current = _pairing.IssueTicket();
        Assert.Null(_pairing.TryRedeem(old.Token, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Replaced, refusal);
        var wrong = current.Code == "00000000" ? "11111111" : "00000000";
        Assert.Null(_pairing.TryRedeemCode(wrong, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.WrongCode, refusal);

        // Used up, by either method.
        Assert.NotNull(_pairing.TryRedeemCode(current.Code, "iPhone", "192.168.1.23", null, out _));
        Assert.Null(_pairing.TryRedeem(current.Token, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Used, refusal);
        Assert.Null(_pairing.TryRedeemCode(current.Code, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Used, refusal);

        // Expired, even when the code itself is right.
        var late = _pairing.IssueTicket();
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(_pairing.TryRedeemCode(late.Code, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Expired, refusal);
        Assert.Null(_pairing.TryRedeem(late.Token, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Expired, refusal);

        // The PC withdrew the code (a full device list): no code is showing.
        _pairing.IssueTicket();
        _pairing.InvalidateTicket();
        Assert.Null(_pairing.TryRedeem(late.Token, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.NoCode, refusal);

        Assert.Equal(
            [
                (PairingRefusal.NoCode, PairingMethod.TypedCode), (PairingRefusal.Replaced, PairingMethod.QrCode), (PairingRefusal.WrongCode, PairingMethod.TypedCode),
                (PairingRefusal.Used, PairingMethod.QrCode), (PairingRefusal.Used, PairingMethod.TypedCode), (PairingRefusal.Expired, PairingMethod.TypedCode),
                (PairingRefusal.Expired, PairingMethod.QrCode), (PairingRefusal.NoCode, PairingMethod.QrCode),
            ],
            refused);
    }

    [Fact]
    public void The_fifth_wrong_code_and_every_try_after_it_are_refused_as_withdrawn()
    {
        var ticket = _pairing.IssueTicket();
        var wrong = ticket.Code == "00000000" ? "11111111" : "00000000";
        var refusal = PairingRefusal.NoCode;
        for (var i = 0; i < ProtocolConstants.MaxPairingCodeAttempts; i++)
        {
            Assert.Null(_pairing.TryRedeemCode(wrong, "attacker", "192.168.1.66", null, out refusal));
        }

        Assert.Equal(PairingRefusal.Withdrawn, refusal);
        Assert.Null(_pairing.TryRedeemCode(ticket.Code, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Withdrawn, refusal);
        Assert.Null(_pairing.TryRedeem(ticket.Token, "iPhone", "192.168.1.23", null, out refusal));
        Assert.Equal(PairingRefusal.Withdrawn, refusal);
    }

    [Fact]
    public void Close_reasons_carry_the_refusal_name_but_never_a_code_or_token()
    {
        var ticket = _pairing.IssueTicket();
        foreach (var refusal in PairingRefusals.All)
        {
            var reason = PairingRefusals.CloseReason(refusal);
            Assert.DoesNotContain(ticket.Code, reason, StringComparison.Ordinal);
            Assert.DoesNotContain(ticket.Token, reason, StringComparison.Ordinal);
        }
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
