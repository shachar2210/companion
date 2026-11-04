using Companion.Core.Pairing;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>
/// M1.3: pairing from inside the installed app (the typed code), and pairing the same client again
/// without leaving an orphaned device record. End to end over a real WebSocket.
/// </summary>
public sealed class PairingFlowTests
{
    [Fact]
    public async Task The_code_typed_from_the_PC_screen_pairs_after_approval_on_the_PC()
    {
        await using var host = await HostHarness.StartAsync();
        var ticket = host.Server.Pairing.IssueTicket();
        await using var phone = await host.ConnectAsync();

        await phone.SendAsync(new { v = 1, type = "pair.request", code = ticket.Code, deviceName = "iPhone · Home Screen" });

        var pending = await phone.ReceiveAsync();
        Assert.Equal("pair.pending", pending.GetProperty("type").GetString());
        var attempt = Assert.Single(host.Server.Pairing.PendingAttempts);
        Assert.Equal(PairingMethod.TypedCode, attempt.Method);
        Assert.Equal("iPhone · Home Screen", attempt.DeviceName);
        Assert.True(attempt.Approve());
        Assert.Equal("pair.approved", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.Equal("session.ready", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.Equal(1, host.Server.Devices.Count);
    }

    [Fact]
    public async Task A_wrong_code_is_refused_like_a_stale_QR_code_and_five_withdraw_the_ticket()
    {
        await using var host = await HostHarness.StartAsync();
        var withdrawn = 0;
        host.Server.Pairing.TicketWithdrawn += () => withdrawn++;
        var ticket = host.Server.Pairing.IssueTicket();
        var wrong = ticket.Code == "00000000" ? "11111111" : "00000000";

        for (var i = 0; i < ProtocolConstants.MaxPairingCodeAttempts; i++)
        {
            await using var guesser = await host.ConnectAsync();
            await guesser.SendAsync(new { v = 1, type = "pair.request", code = wrong, deviceName = "Guesser" });
            Assert.Equal(CloseCodes.PairingInvalid, await guesser.ReceiveCloseAsync());
        }

        Assert.Equal(1, withdrawn);
        await using var phone = await host.ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "pair.request", code = ticket.Code, deviceName = "iPhone" });
        Assert.Equal(CloseCodes.PairingInvalid, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Server.Pairing.PendingAttempts);
        Assert.Equal(0, host.Server.Devices.Count);
    }

    [Fact]
    public async Task Pairing_again_with_proof_of_the_old_credential_replaces_the_record()
    {
        await using var host = await HostHarness.StartAsync();
        var (first, oldId, oldSecret) = await host.PairAsync("iPhone · Safari");
        await first.DisposeAsync();
        var ticket = host.Server.Pairing.IssueTicket();
        await using var phone = await host.ConnectAsync();

        await phone.SendAsync(new
        {
            v = 1, type = "pair.request", token = ticket.Token, deviceName = "iPhone · Safari",
            replaces = new { deviceId = oldId, secret = oldSecret },
        });

        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        var attempt = Assert.Single(host.Server.Pairing.PendingAttempts);
        Assert.Equal(oldId, attempt.Replaces?.DeviceId);
        Assert.True(attempt.Approve());
        var approved = await phone.ReceiveAsync();
        Assert.Equal("session.ready", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        var device = Assert.Single(host.Server.Devices.List());
        Assert.Equal(approved.GetProperty("deviceId").GetString(), device.DeviceId);
        Assert.Equal(CloseCodes.AuthFailed, await host.AuthenticateExpectingCloseAsync(oldId, oldSecret));
    }

    [Fact]
    public async Task A_proof_that_does_not_verify_is_ignored_and_never_removes_anyone()
    {
        await using var host = await HostHarness.StartAsync();
        var (owner, ownerId, ownerSecret) = await host.PairAsync("Owner's iPhone");
        await owner.DisposeAsync();
        var ticket = host.Server.Pairing.IssueTicket();
        await using var phone = await host.ConnectAsync();

        await phone.SendAsync(new
        {
            v = 1, type = "pair.request", token = ticket.Token, deviceName = "Someone else",
            replaces = new { deviceId = ownerId, secret = "Jb7Kq2Lx9Vn4Pz8Wm1Rt5Ys3Hd6Fg0Ac2Ue9Io7Mk4Q" },
        });

        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        var attempt = Assert.Single(host.Server.Pairing.PendingAttempts);
        Assert.Null(attempt.Replaces);
        Assert.True(attempt.Approve());
        Assert.Equal("pair.approved", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        Assert.Equal(2, host.Server.Devices.Count);
        await using var again = await host.AuthenticateAsync(ownerId, ownerSecret);
    }

    [Fact]
    public async Task A_denied_re_pairing_keeps_the_old_record()
    {
        await using var host = await HostHarness.StartAsync();
        var (first, oldId, oldSecret) = await host.PairAsync("iPhone");
        await first.DisposeAsync();
        var ticket = host.Server.Pairing.IssueTicket();
        await using var phone = await host.ConnectAsync();

        await phone.SendAsync(new { v = 1, type = "pair.request", code = ticket.Code, deviceName = "iPhone", replaces = new { deviceId = oldId, secret = oldSecret } });
        await phone.ReceiveAsync();
        Assert.True(Assert.Single(host.Server.Pairing.PendingAttempts).Deny());

        Assert.Equal(CloseCodes.PairingDenied, await phone.ReceiveCloseAsync());
        await using var again = await host.AuthenticateAsync(oldId, oldSecret);
    }
}
