using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Protocol;
using Companion.Windows.Storage;

namespace Companion.Host.Tests;

/// <summary>M1.0a over real sockets: persistent and revocable trust, limits, feature gating and LAN access.</summary>
public sealed class TrustTests
{
    private const string Name = "companion.test";

    [Fact]
    public async Task A_device_paired_over_TLS_reconnects_after_a_host_restart_without_pairing()
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        var store = new MemoryDeviceStore();

        PairedPhone paired;
        await using (var first = await HostHarness.StartAsync(o => o with { Tls = tls, DeviceStore = store }))
        {
            paired = await first.PairAsync("Persistent phone");
            await paired.Client.DisposeAsync();
        }

        await using var second = await HostHarness.StartAsync(o => o with { Tls = tls, DeviceStore = store });
        await using var phone = await second.AuthenticateAsync(paired.DeviceId, paired.Secret);

        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");
        await Eventually.TrueAsync(() => second.Input.Events.Count == 2, "input works after the restart");
        Assert.Equal("Persistent phone", Assert.Single(second.Server.Devices.List()).Name);
    }

    [Fact]
    public async Task The_development_transport_never_stores_trust_even_when_given_a_store()
    {
        var store = new MemoryDeviceStore();

        PairedPhone paired;
        await using (var first = await HostHarness.StartAsync(o => o with { DeviceStore = store }))
        {
            paired = await first.PairAsync();
            await paired.Client.DisposeAsync();
            Assert.False(first.Server.Devices.IsPersistent);
        }

        Assert.Equal(0, store.SaveCount);
        Assert.Empty(store.Load().Devices);
        await using var second = await HostHarness.StartAsync(o => o with { DeviceStore = store });
        Assert.Equal(CloseCodes.AuthFailed, await second.AuthenticateExpectingCloseAsync(paired.DeviceId, paired.Secret));
    }

    [Fact]
    public async Task Revoking_one_device_disconnects_only_that_device_and_it_cannot_reconnect()
    {
        await using var host = await HostHarness.StartAsync();
        var a = await host.PairAsync("Phone A");
        var b = await host.PairAsync("Phone B"); // Takes control; A is closed as replaced.
        Assert.Equal(CloseCodes.SessionReplaced, await a.Client.ReceiveCloseAsync());
        await using var phoneA = await host.AuthenticateAsync(a.DeviceId, a.Secret); // A takes control back.
        Assert.Equal(CloseCodes.SessionReplaced, await b.Client.ReceiveCloseAsync());

        // Revoking B (not connected) leaves A's session alone.
        Assert.Equal("Phone B", Assert.Single(host.Server.RevokeDevice(b.DeviceId).Removed).Name);
        await phoneA.PingAsync(1);
        Assert.Equal("pong", (await phoneA.ReceiveAsync()).GetProperty("type").GetString());
        Assert.Equal(CloseCodes.Revoked, await host.AuthenticateExpectingCloseAsync(b.DeviceId, b.Secret)); // M1.4: told "revoked", still refused.

        // Revoking A, while it holds a button, disconnects it at once and releases the button.
        await phoneA.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the press arrived");
        host.Server.RevokeDevice(a.DeviceId);
        Assert.Equal(CloseCodes.Revoked, await phoneA.ReceiveCloseAsync());
        await Eventually.TrueAsync(() => !host.Server.Input.AnyButtonHeld, "the revoked session's button was released");
        Assert.Equal(CloseCodes.Revoked, await host.AuthenticateExpectingCloseAsync(a.DeviceId, a.Secret));

        await b.Client.DisposeAsync();
        await a.Client.DisposeAsync();
    }

    [Fact]
    public async Task A_stored_device_unused_for_90_days_must_pair_again()
    {
        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        const string secret = "Jb7Kq2Lx9Vn4Pz8Wm1Rt5Ys3Hd6Fg0Ac2Ue9Io7Mk4Q";
        var lastUsed = DateTimeOffset.UtcNow.AddDays(-91);
        var store = new MemoryDeviceStore();
        store.Save([
            new StoredDevice("Xk2pQ7vN0aLm4RtY8sWc1g", "Old phone", SHA256.HashData(Encoding.UTF8.GetBytes(secret)), lastUsed, lastUsed),
            new StoredDevice("Yk2pQ7vN0aLm4RtY8sWc1g", "Recent phone", SHA256.HashData(Encoding.UTF8.GetBytes(secret)), lastUsed, DateTimeOffset.UtcNow.AddDays(-89)),
        ]);

        await using var host = await HostHarness.StartAsync(o => o with { Tls = tls, DeviceStore = store });

        Assert.Equal(CloseCodes.AuthFailed, await host.AuthenticateExpectingCloseAsync("Xk2pQ7vN0aLm4RtY8sWc1g", secret));
        await using var recent = await host.AuthenticateAsync("Yk2pQ7vN0aLm4RtY8sWc1g", secret);
        Assert.Equal(["Recent phone"], store.Load().Devices.Select(d => d.Name));
    }

    [Fact]
    public async Task A_full_PC_issues_no_pairing_code_and_never_evicts_a_device()
    {
        await using var host = await HostHarness.StartAsync(o => o with { DeviceTrust = DeviceTrustPolicy.Development with { Capacity = 2 } });
        var first = await host.PairAsync("one");
        var second = await host.PairAsync("two");

        Assert.False(host.Server.TryIssuePairingTicket(out _));

        Assert.Equal(["one", "two"], host.Server.Devices.List().Select(d => d.Name));
        await first.Client.DisposeAsync();
        await second.Client.DisposeAsync();
    }

    [Fact]
    public async Task A_pending_request_counts_toward_the_limit_and_survives_a_refused_pairing_code()
    {
        await using var host = await HostHarness.StartAsync(o => o with { DeviceTrust = DeviceTrustPolicy.Development with { Capacity = 1 } });
        Assert.True(host.Server.TryIssuePairingTicket(out var ticket));
        await using var phone = await host.ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = ticket.Token, deviceName = "waiting" });
        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        Assert.False(host.Server.TryIssuePairingTicket(out _)); // The waiting request holds the only slot.

        Assert.True(Assert.Single(host.Server.Pairing.PendingAttempts).Approve());
        Assert.Equal("pair.approved", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Approving_a_pairing_after_the_last_slot_was_taken_is_refused()
    {
        await using var host = await HostHarness.StartAsync(o => o with { DeviceTrust = DeviceTrustPolicy.Development with { Capacity = 1 } });
        await using var phone = await host.ConnectAsync();
        var ticket = host.Server.Pairing.IssueTicket();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = ticket.Token, deviceName = "late" });
        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        host.Server.Devices.TryAdd("took the slot", pairedSecurely: false);

        Assert.True(Assert.Single(host.Server.Pairing.PendingAttempts).Approve());

        Assert.Equal(CloseCodes.PairingDenied, await phone.ReceiveCloseAsync());
        Assert.Equal(["took the slot"], host.Server.Devices.List().Select(d => d.Name));
    }

    [Fact]
    public async Task Session_ready_reports_the_transport_and_grants_the_keyboard_and_clipboard_only_over_TLS()
    {
        await using (var http = await HostHarness.StartAsync())
        {
            var (phone, _, _) = await http.PairAsync();
            await using var _ = phone;
            Assert.False(phone.Ready.GetProperty("secure").GetBoolean());
            Assert.Empty(phone.Ready.GetProperty("features").EnumerateArray());
        }

        using var files = TestCertificateFiles.Create([Name]);
        using var tls = TlsCertificate.Load(files.CertificatePath, files.KeyPath, DateTimeOffset.UtcNow);
        await using var https = await HostHarness.StartAsync(o => o with { Tls = tls, DeviceStore = new MemoryDeviceStore() });
        var (securePhone, _, _) = await https.PairAsync();
        await using var __ = securePhone;
        Assert.True(securePhone.Ready.GetProperty("secure").GetBoolean());
        Assert.Equal(["clipboard", "keyboard"], securePhone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
    }
}

public sealed class MessageLimitTests
{
    [Fact]
    public async Task Before_authentication_frames_over_1_KB_are_refused()
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();

        await phone.SendRawAsync(Padded("ping", 1100));

        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task After_authentication_every_current_message_type_must_still_fit_in_1_KB()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the press arrived");

        await phone.SendRawAsync(Padded("ping", 2000));

        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await phone.ReceiveCloseAsync());
        await Eventually.TrueAsync(() => !host.Server.Input.AnyButtonHeld, "closing released the held button");
    }

    [Fact]
    public async Task After_authentication_frames_over_32_KB_are_refused()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendRawAsync(Padded("ping", 40_000));

        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_message_exactly_at_the_limit_is_accepted()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendRawAsync(Padded("ping", 1024));

        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    /// <summary>A valid message of exactly <paramref name="bytes"/> UTF-8 bytes (unknown fields are ignored).</summary>
    private static string Padded(string type, int bytes)
    {
        var start = $"{{\"v\":1,\"type\":\"{type}\",\"t\":1,\"pad\":\"";
        const string End = "\"}";
        return start + new string('x', bytes - start.Length - End.Length) + End;
    }
}

public sealed class LanAccessTests
{
    [Fact]
    public async Task A_closed_gate_drops_LAN_connections_but_not_connections_from_this_PC()
    {
        var gate = new ManualLanGate(isOpen: false);
        await using var host = await HostHarness.StartWithLanAsync(gate);

        await Assert.ThrowsAnyAsync<Exception>(host.ConnectViaLanAsync);
        using (var http = new HttpClient())
        {
            await Assert.ThrowsAnyAsync<HttpRequestException>(
                () => http.GetAsync($"http://{HostHarness.LanAddress}:{host.Server.BaseUri.Port}/", TestContext.Current.CancellationToken));
        }

        var (local, _, _) = await host.PairAsync("local");
        await using var _ = local;
        await local.PingAsync(1);
        Assert.Equal("pong", (await local.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Closing_LAN_access_disconnects_LAN_phones_releases_their_buttons_and_refuses_reconnects()
    {
        var gate = new ManualLanGate(isOpen: true);
        await using var host = await HostHarness.StartWithLanAsync(gate);
        var lan = await host.PairAsync("lan phone", viaLan: true);
        await lan.Client.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("left down"), "the LAN press arrived");

        gate.IsOpen = false;
        Assert.Equal(1, host.Server.CloseLanSessions("the PC's network changed"));

        Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await lan.Client.ReceiveCloseAsync());
        await Eventually.TrueAsync(() => !host.Server.Input.AnyButtonHeld, "the LAN session's button was released");
        await Assert.ThrowsAnyAsync<Exception>(() => host.AuthenticateAsync(lan.DeviceId, lan.Secret, viaLan: true));

        // The same approved network back: the phone reconnects with its credential.
        gate.IsOpen = true;
        await using var again = await host.AuthenticateAsync(lan.DeviceId, lan.Secret, viaLan: true);
        await lan.Client.DisposeAsync();
    }

    [Fact]
    public async Task A_LAN_connection_that_missed_the_sweep_is_refused_when_it_authenticates()
    {
        var gate = new ManualLanGate(isOpen: true);
        await using var host = await HostHarness.StartWithLanAsync(gate);
        var paired = await host.PairAsync("lan phone", viaLan: true);
        await paired.Client.DisposeAsync();
        await using var phone = await host.ConnectViaLanAsync(); // Accepted while the gate was open.

        gate.IsOpen = false; // Closed, but this connection was never swept.
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId = paired.DeviceId, secret = paired.Secret });

        Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task Closing_LAN_access_keeps_sessions_from_this_PC()
    {
        var gate = new ManualLanGate(isOpen: true);
        await using var host = await HostHarness.StartWithLanAsync(gate);
        var (local, _, _) = await host.PairAsync("local");
        await using var _ = local;

        gate.IsOpen = false;
        Assert.Equal(0, host.Server.CloseLanSessions("the PC's network changed"));

        await local.PingAsync(1);
        Assert.Equal("pong", (await local.ReceiveAsync()).GetProperty("type").GetString());
    }
}

public sealed class LanAccessMonitorTests
{
    private static readonly Guid Home = Guid.NewGuid();
    private static readonly LanEndpoint Endpoint = new(System.Net.IPAddress.Parse("10.0.0.5"), 24, "Wi-Fi", "adapter-1");

    private readonly List<NetworkCandidate> _candidates =
        [new("adapter-1", "Wi-Fi", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, System.Net.IPAddress.Parse("10.0.0.5"), 24, true)];

    private NetworkIdentity? _network = new(Home, "Home");
    private bool _throw;

    [Fact]
    public void Closes_on_a_network_change_and_reopens_only_when_the_approved_network_is_back()
    {
        using var monitor = Create();
        var changes = new List<LanAccessState>();
        monitor.Changed += changes.Add;
        Assert.True(monitor.IsOpen);

        _network = new(Guid.NewGuid(), "Home"); // Same name, different network.
        Assert.Equal(LanAccessState.NetworkNotApproved, monitor.Check());
        Assert.False(monitor.IsOpen);

        _network = null; // Identifying...
        Assert.Equal(LanAccessState.NetworkUnidentified, monitor.Check());
        Assert.False(monitor.IsOpen);

        _network = new(Home, "Home");
        Assert.Equal(LanAccessState.Open, monitor.Check());
        Assert.True(monitor.IsOpen);

        Assert.Equal([LanAccessState.NetworkNotApproved, LanAccessState.NetworkUnidentified, LanAccessState.Open], changes);
    }

    [Fact]
    public void Unrelated_network_events_do_not_close_access()
    {
        using var monitor = Create();
        var changes = new List<LanAccessState>();
        monitor.Changed += changes.Add;

        _candidates.Add(new("wsl", "vEthernet (WSL)", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, System.Net.IPAddress.Parse("172.20.0.1"), 20, false));
        monitor.Check();

        Assert.True(monitor.IsOpen);
        Assert.Empty(changes);
    }

    [Fact]
    public void Fails_closed_when_the_address_disappears_or_verification_throws()
    {
        using var monitor = Create();

        _candidates.Clear();
        Assert.Equal(LanAccessState.AddressGone, monitor.Check());
        Assert.False(monitor.IsOpen);

        _candidates.Add(new("adapter-1", "Wi-Fi", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, System.Net.IPAddress.Parse("10.0.0.5"), 24, true));
        _throw = true;
        Assert.Equal(LanAccessState.NetworkUnidentified, monitor.Check());
        Assert.False(monitor.IsOpen);
    }

    private LanAccessMonitor Create() => new(
        Endpoint,
        () => [.. _candidates],
        _ => _throw ? throw new COMExceptionStandIn() : _network,
        id => id == Home,
        TimeProvider.System,
        TimeSpan.FromHours(1));

    private sealed class COMExceptionStandIn : Exception;
}

public sealed class NetworkIdentityProbeTests
{
    [Fact]
    public void Reads_a_network_ID_for_the_primary_adapter_read_only()
    {
        var primary = LanAddressing.ChoosePrimary(NetworkSetup.Enumerate());
        if (primary is null)
        {
            Assert.Skip("This PC has no private LAN address right now.");
        }

        var identity = Companion.Windows.Networking.NetworkProfileProbe.TryGetIdentity(primary.InterfaceId);

        Assert.NotNull(identity);
        Assert.NotEqual(Guid.Empty, identity.NetworkId);
        Assert.Equal(identity, Companion.Windows.Networking.NetworkProfileProbe.TryGetIdentity(primary.InterfaceId)); // Stable.
    }
}

/// <summary>
/// SEC-1: a revocation that cannot be saved must fail closed and never be undone by a restart.
/// Failures are real Windows ones: the trust file held open exclusively (replace, rename, delete and
/// truncate all fail), or a directory squatting on the temporary file's path (the write fails).
/// </summary>
public sealed class RevocationDurabilityTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("companion-sec1-test-");
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);

    private string TrustFile => Path.Combine(_directory.FullName, "trusted-devices.dpapi");

    [Fact]
    public void A_failed_write_leaves_the_previous_file_intact()
    {
        var file = new ProtectedFile(Path.Combine(_directory.FullName, "data.dpapi"), "test");
        file.Write("old"u8);
        Directory.CreateDirectory(file.Path + ".tmp"); // The temporary file cannot be created.

        Assert.Throws<IOException>(() => file.Write("new"u8));

        Assert.Equal("old"u8.ToArray(), file.Read().Data);
    }

    [Fact]
    public void A_failed_replacement_leaves_the_previous_file_intact_and_no_temporary_file()
    {
        var file = new ProtectedFile(Path.Combine(_directory.FullName, "data.dpapi"), "test");
        file.Write("old"u8);

        using (new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => file.Write("new"u8));
        }

        Assert.Equal("old"u8.ToArray(), file.Read().Data);
        Assert.False(File.Exists(file.Path + ".tmp"));
    }

    [Fact]
    public void Invalidating_deletes_the_file_and_reports_when_every_fallback_fails()
    {
        var file = new ProtectedFile(Path.Combine(_directory.FullName, "data.dpapi"), "test");
        file.Write("old"u8);

        using (new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<IOException>(file.Invalidate);
            Assert.Contains("still usable", error.Message);
        }

        file.Invalidate();
        Assert.False(File.Exists(file.Path));
        file.Invalidate(); // Nothing left: still fine.
    }

    [Fact]
    public async Task When_nothing_can_be_written_the_revocation_is_not_durable_all_phones_are_refused_and_a_retry_fixes_it()
    {
        using var tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);
        PairedPhone revoked, kept;
        await using (var host = await StartAsync(tls))
        {
            revoked = await host.PairAsync("revoked");
            kept = await host.PairAsync("kept");
            Assert.Equal(CloseCodes.SessionReplaced, await revoked.Client.ReceiveCloseAsync());
            await using var keptAgain = await host.AuthenticateAsync(kept.DeviceId, kept.Secret);
            await kept.Client.DisposeAsync();

            RevocationResult result;
            using (new FileStream(TrustFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                result = host.Server.RevokeDevice(revoked.DeviceId);

                Assert.Equal(RevocationPersistence.NotDurable, result.Persistence);
                Assert.True(host.Server.Devices.RevocationNotDurable);

                // Fail closed: the remaining phone is disconnected too, but told to retry rather than to
                // forget its credential, and it is refused the same way while the problem lasts.
                Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await keptAgain.ReceiveCloseAsync());
                await using var refused = await host.ConnectAsync();
                await refused.SendAsync(new { v = 1, type = "auth.request", deviceId = kept.DeviceId, secret = kept.Secret });
                Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await refused.ReceiveCloseAsync());
                Assert.False(host.Server.TryIssuePairingTicket(out _));
                Assert.False(host.Server.Devices.RetrySave()); // Still locked.
            }

            // The cause is gone: the retry saves the list without the revoked device.
            Assert.True(host.Server.Devices.RetrySave());
            Assert.False(host.Server.Devices.IsSuspended);
            await using var back = await host.AuthenticateAsync(kept.DeviceId, kept.Secret);
        }

        await using var restarted = await StartAsync(tls);
        Assert.Equal(CloseCodes.AuthFailed, await restarted.AuthenticateExpectingCloseAsync(revoked.DeviceId, revoked.Secret));
        await using var survivor = await restarted.AuthenticateAsync(kept.DeviceId, kept.Secret);
        await revoked.Client.DisposeAsync();
    }

    [Fact]
    public async Task When_only_the_write_fails_the_old_file_is_removed_so_a_restart_trusts_nobody()
    {
        using var tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);
        PairedPhone revoked, kept;
        await using (var host = await StartAsync(tls))
        {
            revoked = await host.PairAsync("revoked");
            kept = await host.PairAsync("kept");
            Directory.CreateDirectory(TrustFile + ".tmp"); // Every write fails from now on.

            var result = host.Server.RevokeDevice(revoked.DeviceId);

            Assert.Equal(RevocationPersistence.StoreInvalidated, result.Persistence);
            Assert.True(result.IsDurable);
            Assert.False(File.Exists(TrustFile));
            Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await kept.Client.ReceiveCloseAsync());
        }

        await using var restarted = await StartAsync(tls); // The write is still blocked: nothing to load.
        Assert.Equal(CloseCodes.AuthFailed, await restarted.AuthenticateExpectingCloseAsync(revoked.DeviceId, revoked.Secret));
        Assert.Equal(CloseCodes.AuthFailed, await restarted.AuthenticateExpectingCloseAsync(kept.DeviceId, kept.Secret));
        await revoked.Client.DisposeAsync();
        await kept.Client.DisposeAsync();
    }

    public void Dispose()
    {
        _files.Dispose();
        _directory.Delete(recursive: true);
    }

    private Task<HostHarness> StartAsync(TlsCertificate tls) => HostHarness.StartAsync(o => o with
    {
        Tls = tls,
        DeviceStore = new DpapiDeviceStore(_directory.FullName),
        TrustSaveRetryInterval = TimeSpan.FromHours(1), // The tests retry by hand.
    });
}

public sealed class DpapiStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("companion-store-test-");

    [Fact]
    public void Devices_round_trip_and_the_file_is_encrypted()
    {
        var store = new DpapiDeviceStore(_directory.FullName);
        var hash = SHA256.HashData("secret"u8);
        var now = DateTimeOffset.UtcNow;
        store.Save([new StoredDevice("Xk2pQ7vN0aLm4RtY8sWc1g", "Dana’s iPhone", hash, now, now)]);

        var loaded = new DpapiDeviceStore(_directory.FullName).Load();

        Assert.Null(loaded.Problem);
        Assert.Equal("Dana’s iPhone", Assert.Single(loaded.Devices).Name);
        var raw = File.ReadAllBytes(store.Location);
        Assert.DoesNotContain("Xk2pQ7vN0aLm4RtY8sWc1g", Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("iPhone", Encoding.UTF8.GetString(raw));
        Assert.Empty(Directory.GetFiles(_directory.FullName, "*.tmp"));
    }

    [Fact]
    public void A_missing_file_is_an_empty_store()
    {
        var loaded = new DpapiDeviceStore(_directory.FullName).Load();

        Assert.Null(loaded.Problem);
        Assert.Empty(loaded.Devices);
    }

    [Fact]
    public void A_changed_file_is_moved_aside_and_trusts_nobody()
    {
        var store = new DpapiDeviceStore(_directory.FullName);
        var now = DateTimeOffset.UtcNow;
        store.Save([new StoredDevice("Xk2pQ7vN0aLm4RtY8sWc1g", "iPhone", SHA256.HashData("s"u8), now, now)]);
        var bytes = File.ReadAllBytes(store.Location);
        bytes[^5] ^= 0x01;
        File.WriteAllBytes(store.Location, bytes);

        var loaded = store.Load();

        Assert.NotNull(loaded.Problem);
        Assert.Empty(loaded.Devices);
        Assert.False(File.Exists(store.Location));
        Assert.True(File.Exists(store.Location + ".unreadable"));
        Assert.Empty(new DeviceRegistry(TimeProvider.System, DeviceTrustPolicy.Persistent, store).List());
    }

    [Fact]
    public void One_Companion_file_cannot_be_swapped_in_for_another()
    {
        var networks = new DpapiApprovedNetworkStore(_directory.FullName);
        networks.Save([new ApprovedNetwork(Guid.NewGuid(), "Home", DateTimeOffset.UtcNow)]);
        File.Copy(networks.Location, Path.Combine(_directory.FullName, "trusted-devices.dpapi"));

        var loaded = new DpapiDeviceStore(_directory.FullName).Load();

        Assert.NotNull(loaded.Problem);
        Assert.Empty(loaded.Devices);
    }

    [Fact]
    public void Approved_networks_round_trip()
    {
        var id = Guid.NewGuid();
        new DpapiApprovedNetworkStore(_directory.FullName).Save([new ApprovedNetwork(id, "Home", DateTimeOffset.UtcNow)]);

        var approvals = new ApprovedNetworks(new DpapiApprovedNetworkStore(_directory.FullName), TimeProvider.System);

        Assert.Null(approvals.LoadProblem);
        Assert.True(approvals.IsApproved(id));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
