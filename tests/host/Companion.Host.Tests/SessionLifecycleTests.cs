using System.Collections.Concurrent;
using System.Net.WebSockets;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>
/// M1.8: what stays true however sessions come and go. Every session that is announced has its device and
/// ends exactly once; a connection that already ended never takes control; after any number of reconnections
/// nothing is held, tracked or in control; and the host only watches for stalls while a phone is connected.
/// Real WebSockets on loopback, a recording input controller: nothing touches the desktop.
/// </summary>
public sealed class SessionLifecycleTests : IDisposable
{
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create(["companion.test"]);
    private readonly TlsCertificate _tls;

    public SessionLifecycleTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task A_session_is_announced_with_its_device_and_ends_exactly_once()
    {
        await using var host = await HostHarness.StartAsync();
        var started = new ConcurrentQueue<string?>();
        var ended = new ConcurrentQueue<string?>();
        host.Server.Sessions.Activated += c => started.Enqueue(c.Device?.Name);
        host.Server.Sessions.Ended += c => ended.Enqueue(c.Device?.Name);

        // A pairing is announced from the approval's thread, a sign-in from the connection's own loop.
        var (phone, deviceId, secret) = await host.PairAsync("iPhone");
        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => ended.Count == 1, "the paired session ended");
        var again = await host.AuthenticateAsync(deviceId, secret);
        Assert.Equal("iPhone", host.Server.Sessions.Active?.Device?.Name);
        await again.DisposeAsync();
        await Eventually.TrueAsync(() => ended.Count == 2, "the signed-in session ended");

        // Before M1.8 the announcement came before the connection knew its device: the console wrote
        // 'Controller connected: ""'.
        Assert.Equal(["iPhone", "iPhone"], started);
        Assert.Equal(["iPhone", "iPhone"], ended);
        Assert.Null(host.Server.Sessions.Active);
        Assert.Equal(0, host.Server.Sessions.SessionCount);
    }

    [Fact]
    public void A_connection_that_already_ended_is_never_put_in_control()
    {
        var input = new InputDispatcher(new RecordingInputController());
        var sessions = new SessionManager(input, maxConnections: 8);
        var (announced, ended) = (0, 0);
        sessions.Activated += _ => announced++;
        sessions.Ended += _ => ended++;
        var live = Connection(sessions);
        var late = Connection(sessions);
        sessions.Track(live);
        sessions.Track(late);
        var lease = sessions.Activate(live);
        Assert.NotNull(lease);
        lease.SetButton(MouseButton.Left, ButtonState.Down);

        // The second phone leaves just before its pairing is approved; the approval arrives a moment later.
        sessions.Untrack(late);
        Assert.Null(sessions.Activate(late));

        // The phone in use keeps control, its lease and the button it holds; nothing was announced for the other.
        Assert.Same(live, sessions.Active);
        Assert.True(lease.IsActive);
        Assert.True(input.AnyButtonHeld);
        Assert.Equal((1, 0), (announced, ended));

        sessions.Untrack(live);
        sessions.Untrack(live); // Twice is harmless.
        Assert.Null(sessions.Active);
        Assert.Equal((1, 1), (announced, ended));
        Assert.Equal(0, sessions.SessionCount);
    }

    [Fact]
    public async Task Many_reconnections_leave_nothing_held_tracked_or_in_control()
    {
        // HTTPS, so each session also holds a keyboard modifier (the keyboard needs it).
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls });
        var (started, ended) = (0, 0);
        host.Server.Sessions.Activated += _ => Interlocked.Increment(ref started);
        host.Server.Sessions.Ended += _ => Interlocked.Increment(ref ended);
        var (first, deviceId, secret) = await host.PairAsync();
        await first.DisposeAsync();

        // The three ways a phone's session ends, over and over: Wi-Fi drops, the page closes, or the same
        // phone comes back before the PC noticed it was gone (the new session replaces the old one).
        const int Cycles = 150;
        PhoneClient? replaced = null;
        for (var i = 0; i < Cycles; i++)
        {
            var phone = await host.AuthenticateAsync(deviceId, secret);
            Assert.True(host.Server.StallMonitor.Watching);
            if (replaced is not null)
            {
                Assert.Equal(CloseCodes.SessionReplaced, await replaced.ReceiveCloseAsync());
                await replaced.DisposeAsync();
                replaced = null;
            }

            await phone.ButtonAsync("left", "down");
            await phone.HoldAsync("shift", "down");
            switch (i % 3)
            {
                case 0:
                    phone.Abort();
                    await phone.DisposeAsync();
                    break;
                case 1:
                    await phone.DisposeAsync();
                    break;
                default:
                    replaced = phone;
                    break;
            }
        }

        if (replaced is not null)
        {
            await replaced.DisposeAsync();
        }

        await Eventually.TrueAsync(() => host.Server.Sessions.ConnectionCount == 0, "every connection ended");
        await Eventually.TrueAsync(() => Volatile.Read(ref ended) == Cycles + 1, "every session that started also ended");
        Assert.Equal(Cycles + 1, Volatile.Read(ref started));
        Assert.Null(host.Server.Sessions.Active);
        Assert.Equal(0, host.Server.Sessions.SessionCount);
        Assert.False(host.Server.Input.AnyButtonHeld);
        Assert.Equal(Modifiers.None, host.Server.Input.HeldModifiers);
        Assert.False(host.Server.StallMonitor.Watching);

        // Every press was matched by a release, in that order, for buttons and for held modifiers.
        var events = host.Input.Events;
        Assert.Equal(events.Count(e => e == "left down"), events.Count(e => e == "left up"));
        Assert.Equal(events.Count(e => e == "mods shift down"), events.Count(e => e.StartsWith("mods shift up", StringComparison.Ordinal)));

        // No connection slot leaked: all of them are free again, and one more than that is still refused.
        var phones = new List<PhoneClient>();
        for (var i = 0; i < 8; i++)
        {
            phones.Add(await host.ConnectAsync());
        }

        var tooMany = await Assert.ThrowsAsync<WebSocketException>(host.ConnectAsync);
        Assert.Contains("503", tooMany.Message, StringComparison.Ordinal);
        foreach (var phone in phones)
        {
            await phone.DisposeAsync();
        }
    }

    [Fact]
    public async Task An_approval_racing_with_the_phone_leaving_never_leaves_a_dead_session_in_control()
    {
        await using var host = await HostHarness.StartAsync(o => o with { DeviceTrust = DeviceTrustPolicy.Development with { Capacity = 1000 } });
        var (started, ended) = (0, 0);
        host.Server.Sessions.Activated += _ => Interlocked.Increment(ref started);
        host.Server.Sessions.Ended += _ => Interlocked.Increment(ref ended);

        for (var i = 0; i < 100; i++)
        {
            var phone = await host.ConnectAsync();
            await phone.SendAsync(new { v = 1, type = "pair.request", token = host.Server.Pairing.IssueTicket().Token, deviceName = "Leaving" });
            await phone.ReceiveAsync(); // pair.pending
            var attempt = Assert.Single(host.Server.Pairing.PendingAttempts);

            // The owner clicks Approve at the very moment the phone's connection drops.
            var approve = Task.Run(attempt.Approve, TestContext.Current.CancellationToken);
            phone.Abort();
            await approve;
            await phone.DisposeAsync();

            await Eventually.TrueAsync(() => host.Server.Sessions.ConnectionCount == 0, "the connection ended");
            Assert.Null(host.Server.Sessions.Active);
        }

        await Eventually.TrueAsync(() => Volatile.Read(ref ended) == Volatile.Read(ref started), "every announced session ended");
        Assert.Equal(0, host.Server.Sessions.SessionCount);
        Assert.False(host.Server.StallMonitor.Watching);
    }

    [Fact]
    public async Task The_host_watches_for_stalls_only_while_a_phone_is_connected()
    {
        await using var host = await HostHarness.StartAsync();
        Assert.False(host.Server.StallMonitor.Watching); // Idle: no timer of its own several times a second.

        var (phone, deviceId, secret) = await host.PairAsync();
        Assert.True(host.Server.StallMonitor.Watching);
        await phone.PingAsync(1);
        Assert.True((await phone.ReceiveAsync()).GetProperty("maxStallMs").GetDouble() >= 0);

        // A second session replaces the first: still one phone connected.
        var second = await host.AuthenticateAsync(deviceId, secret);
        Assert.Equal(CloseCodes.SessionReplaced, await phone.ReceiveCloseAsync());
        await phone.DisposeAsync();
        Assert.True(host.Server.StallMonitor.Watching);

        await second.DisposeAsync();
        await Eventually.TrueAsync(() => !host.Server.StallMonitor.Watching, "nobody is connected any more");
    }

    /// <summary>A connection whose socket leads nowhere: enough to track, activate and end it by hand.</summary>
    private static ControlConnection Connection(SessionManager sessions)
    {
        var time = TimeProvider.System;
        return new ControlConnection(
            WebSocket.CreateFromStream(Stream.Null, new WebSocketCreationOptions { IsServer = true }),
            "127.0.0.1",
            viaLan: false,
            new CompanionServerOptions { Endpoint = LanEndpoint.LoopbackOnly },
            sessions,
            new PairingService(time, TimeSpan.FromMinutes(5)),
            new DeviceRegistry(time, DeviceTrustPolicy.Development),
            time,
            new HostClock(time),
            new HostStallMonitor(time, timer: false),
            UnavailableClipboard.Instance,
            transferReport: null);
    }
}
