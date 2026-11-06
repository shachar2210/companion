using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Protocol;
using Companion.Windows.Networking;

namespace Companion.Host.Tests;

/// <summary>
/// M1.6: the host behind both front ends (console and tray). Loopback only, dry-run input, in-memory stores
/// and a throwaway certificate: no test touches the owner's network approvals, trusted devices, clipboard or
/// running host, and none approves a pairing request without saying so.
/// </summary>
public sealed class HostRuntimeTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly string _state = Directory.CreateTempSubdirectory("companion-runtime-").FullName;
    private readonly MemoryApprovedNetworkStore _approvedNetworks = new();
    private readonly List<HostNotice> _notices = [];

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    [Fact]
    public async Task Starts_with_HTTPS_on_loopback_reports_its_status_and_stops_cleanly()
    {
        var runtime = Create();
        var changes = 0;
        runtime.StatusChanged += () => Interlocked.Increment(ref changes);
        Assert.Equal(HostPhase.NotStarted, runtime.GetStatus().Phase);

        var result = await runtime.StartAsync();

        Assert.True(result.IsStarted, result.Message);
        var status = runtime.GetStatus();
        Assert.Equal(HostPhase.Running, status.Phase);
        Assert.Equal(Name, status.CertificateName);
        Assert.Equal($"https://{Name}:{runtime.Server!.BaseUri.Port}/", status.BaseUri!.AbsoluteUri);
        Assert.True(status.LoopbackOnly);
        Assert.Null(status.Lan); // Loopback: no LAN monitor.
        Assert.True(changes >= 2); // Starting, then Running.
        Assert.Contains(runtime.StartupNotes, n => n.Text.StartsWith("Trust ", StringComparison.Ordinal));

        await runtime.DisposeAsync();
        Assert.Equal(HostPhase.Stopped, runtime.GetStatus().Phase);
        await runtime.DisposeAsync(); // Twice is harmless.
    }

    [Fact]
    public async Task A_missing_certificate_fails_with_guidance_and_never_falls_back_to_HTTP()
    {
        var runtime = Create(o => o with { CertificatePath = Path.Combine(_state, "missing.pem"), KeyPath = Path.Combine(_state, "missing-key.pem") });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.Certificate, result.Failure);
        Assert.StartsWith("HTTPS certificate: could not read the certificate and key", result.Message, StringComparison.Ordinal);
        Assert.Null(runtime.Server); // Nothing listens, over HTTP or otherwise.
        Assert.Equal(HostPhase.Failed, runtime.GetStatus().Phase);
        Assert.Equal(HostStartFailure.Certificate, runtime.GetStatus().Failure);
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task An_expired_certificate_says_to_renew_it()
    {
        using var expired = TestCertificateFiles.Create([Name], DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        await using var runtime = Create(o => o with { CertificatePath = expired.CertificatePath, KeyPath = expired.KeyPath });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.Certificate, result.Failure);
        Assert.Contains("is not valid now", result.Message, StringComparison.Ordinal);
        Assert.Contains("Renew it", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_certificate_or_the_explicit_development_transport_nothing_starts()
    {
        await using var runtime = Create(o => o with { CertificatePath = null, KeyPath = null, InsecureDevHttp = false });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.NoTransport, result.Failure);
        Assert.Null(runtime.Server);
    }

    [Fact]
    public async Task A_port_in_use_is_reported_and_whoever_holds_it_is_left_alone()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var runtime = Create(o => o with { Port = port });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.PortInUse, result.Failure);
        Assert.Contains($"port {port}", result.Message, StringComparison.Ordinal);
        Assert.True(other.Server.IsBound); // The other listener keeps its port.
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task An_unapproved_network_is_asked_about_and_a_no_keeps_the_host_on_this_PC()
    {
        var asked = new List<NetworkApprovalRequest>();
        await using var runtime = Create(
            o => o with { Address = null },
            (request, _) =>
            {
                asked.Add(request);
                return Task.FromResult(false);
            },
            HomeNetwork());

        var result = await runtime.StartAsync();

        Assert.True(result.IsStarted, result.Message);
        Assert.Equal([new NetworkApprovalRequest("Home Wi-Fi", "Wi-Fi")], asked);
        var status = runtime.GetStatus();
        Assert.True(status.LoopbackOnly);
        Assert.True(status.NetworkNeedsApproval);
        Assert.Empty(_approvedNetworks.Load().Networks); // Nothing saved without a yes.
    }

    [Fact]
    public async Task A_question_that_fails_or_is_cancelled_counts_as_no()
    {
        await using var runtime = Create(o => o with { Address = null }, (_, _) => Task.FromCanceled<bool>(new CancellationToken(true)), HomeNetwork());

        var result = await runtime.StartAsync();

        Assert.True(result.IsStarted, result.Message);
        Assert.True(runtime.GetStatus().LoopbackOnly);
        Assert.Empty(_approvedNetworks.Load().Networks);
    }

    [Fact]
    public async Task A_network_Windows_cannot_identify_is_never_asked_about()
    {
        var asked = 0;
        await using var runtime = Create(o => o with { Address = null }, (_, _) => Task.FromResult(++asked > 0), HomeNetwork(identified: false));

        var result = await runtime.StartAsync();

        Assert.True(result.IsStarted, result.Message);
        Assert.Equal(0, asked);
        Assert.True(runtime.GetStatus().LoopbackOnly);
        Assert.False(runtime.GetStatus().NetworkNeedsApproval);
        Assert.Contains(_notices, n => n.Text.Contains("cannot identify the network", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_private_network_is_a_network_failure()
    {
        await using var runtime = Create(o => o with { Address = null }, platform: new HostPlatform { EnumerateNetworks = () => [], DeviceStore = _ => new MemoryDeviceStore() });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.Network, result.Failure);
    }

    [Fact]
    public async Task Pairing_through_the_boundary_needs_the_owners_decision_and_a_denial_adds_nobody()
    {
        await using var runtime = Create();
        await runtime.StartAsync();
        var requested = new TaskCompletionSource<PairingAttempt>();
        var decided = new TaskCompletionSource<PairingDecision>();
        runtime.PairingRequested += a => requested.TrySetResult(a);
        runtime.PairingDecided += (_, d) => decided.TrySetResult(d);

        Assert.Equal(PairingCodeProblem.None, runtime.NewPairingCode(out var code));
        Assert.DoesNotContain(code!.TypedCode, code.ToString(), StringComparison.Ordinal);
        await using var phone = await ConnectAsync(runtime);
        await phone.SendAsync(new { v = 1, type = "pair.request", code = code.TypedCode.Replace(" ", string.Empty, StringComparison.Ordinal), deviceName = "iPhone · Home Screen" });
        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        var attempt = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Nobody decides for the owner.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.True(attempt.IsPending);
        Assert.Equal([attempt], runtime.PendingPairings);

        Assert.True(runtime.Deny(attempt));
        Assert.Equal(PairingDecision.Denied, await decided.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(CloseCodes.PairingDenied, await phone.ReceiveCloseAsync());
        Assert.Empty(runtime.ListDevices());
        Assert.False(runtime.Approve(attempt)); // Already decided.
    }

    [Fact]
    public async Task An_approval_pairs_the_phone_and_shutdown_releases_what_it_held()
    {
        await using var runtime = Create();
        await runtime.StartAsync();
        var requested = new TaskCompletionSource<PairingAttempt>();
        runtime.PairingRequested += a => requested.TrySetResult(a);
        runtime.NewPairingCode(out var code);
        var phone = await ConnectAsync(runtime);
        await phone.SendAsync(new { v = 1, type = "pair.request", code = code!.TypedCode.Replace(" ", string.Empty, StringComparison.Ordinal), deviceName = "iPhone" });
        await phone.ReceiveAsync(); // pair.pending
        var attempt = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(runtime.Approve(attempt));
        Assert.Equal("pair.approved", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.Equal("session.ready", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await Eventually.TrueAsync(() => runtime.GetStatus().ConnectedDevice == "iPhone", "the connected phone in the status");
        Assert.Equal(1, runtime.GetStatus().TrustedDevices);

        await phone.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => runtime.Server!.Input.AnyButtonHeld, "the press");
        var input = runtime.Server!.Input;
        await runtime.DisposeAsync();

        Assert.False(input.AnyButtonHeld);
        await phone.ReceiveCloseAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); // The phone was disconnected.
        await phone.DisposeAsync();
    }

    [Fact]
    public async Task A_request_from_another_host_cannot_be_decided_here()
    {
        await using var runtime = Create();
        await runtime.StartAsync();
        var other = new PairingService(TimeProvider.System, TimeSpan.FromMinutes(5));
        var foreign = other.TryRedeem(other.IssueTicket().Token, "Stranger", "192.168.1.66")!;

        Assert.False(runtime.Approve(foreign));
        Assert.True(foreign.IsPending);
    }

    [Fact]
    public async Task Revoking_through_the_boundary_is_saved_and_updates_the_status()
    {
        await using var runtime = Create();
        await runtime.StartAsync();
        var device = runtime.Server!.Devices.TryAdd("iPhone", pairedSecurely: true)!.Device;
        var changes = 0;
        runtime.StatusChanged += () => Interlocked.Increment(ref changes);

        var result = runtime.Revoke(device.DeviceId);

        Assert.Equal(RevocationPersistence.Saved, result.Persistence);
        Assert.Empty(runtime.ListDevices());
        Assert.True(changes > 0);
        Assert.False(runtime.RevocationNotDurable);
    }

    [Fact]
    public void The_console_options_map_onto_the_runtime_unchanged()
    {
        Assert.True(HostCommandLine.TryParse(["--tls-cert", "c.pem", "--tls-key", "k.pem", "--port", "47616", "--dry-run", "--state-dir", _state, "--no-dns-update"], out var commandLine, out _));

        var options = HostRuntimeOptions.From(commandLine);

        Assert.Equal(("c.pem", "k.pem", 47616, true, true, false), (options.CertificatePath, options.KeyPath, options.Port, options.DryRun, options.NoDnsUpdate, options.InsecureDevHttp));
        Assert.Equal(Path.GetFullPath(_state), options.StateDirectory);
    }

    private HostRuntime Create(
        Func<HostRuntimeOptions, HostRuntimeOptions>? configure = null,
        Func<NetworkApprovalRequest, CancellationToken, Task<bool>>? ask = null,
        HostPlatform? platform = null)
    {
        var options = new HostRuntimeOptions
        {
            CertificatePath = _files.CertificatePath,
            KeyPath = _files.KeyPath,
            Address = IPAddress.Loopback,
            Port = 0,
            StateDirectory = _state,
            DryRun = true,
            NoDnsUpdate = true,
        };
        var runtime = new HostRuntime(
            configure?.Invoke(options) ?? options,
            ask ?? ((_, _) => throw new InvalidOperationException("no network question expected")),
            platform ?? new HostPlatform
            {
                DeviceStore = _ => new MemoryDeviceStore(),
                ApprovedNetworkStore = _ => _approvedNetworks,
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
            });
        runtime.Notice += n =>
        {
            lock (_notices)
            {
                _notices.Add(n);
            }
        };
        return runtime;
    }

    /// <summary>A pretend home Wi-Fi: a private address with a gateway, identified by Windows (or not).</summary>
    private HostPlatform HomeNetwork(bool identified = true)
    {
        var id = Guid.Parse("6b1f3c1e-0000-4000-8000-000000000001");
        return new HostPlatform
        {
            EnumerateNetworks = () => [new NetworkCandidate("wifi-0", "Wi-Fi", NetworkInterfaceType.Wireless80211, IPAddress.Parse("192.168.77.5"), 24, true)],
            ProbeNetwork = _ => identified ? new NetworkProfile("Home Wi-Fi", NetworkCategory.Private, id) : null,
            IdentifyNetwork = _ => identified ? new NetworkIdentity(id, "Home Wi-Fi") : null,
            ApprovedNetworkStore = _ => _approvedNetworks,
            DeviceStore = _ => new MemoryDeviceStore(),
            Foreground = () => new FakeForegroundApps(),
            FirewallRules = () => null,
        };
    }

    private async Task<PhoneClient> ConnectAsync(HostRuntime runtime)
    {
        var port = runtime.Server!.BaseUri.Port;
        return await PhoneClient.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/ws"), $"https://{Name}:{port}", runtime.Tls!.Certificate);
    }
}
