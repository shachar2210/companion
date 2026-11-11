using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Desktop;
using Companion.Windows.Networking;

namespace Companion.Host.Tests;

/// <summary>
/// A pretend PC network for tests: one Wi-Fi adapter that a test joins to a network, moves to another or takes
/// away (sleep, out of range), and the networks the owner has allowed. A host "on the LAN" listens on 127.0.0.2
/// instead (<see cref="HostPlatform.Listen"/>): nothing binds a real adapter, Windows Firewall never asks, and
/// nothing is reachable from the real network. The real adapters, Windows' network list, the owner's allowed
/// networks and trusted devices are never read or changed.
/// </summary>
internal sealed class FakeNetwork
{
    public static readonly Guid Home = Guid.Parse("6b1f3c1e-0000-4000-8000-000000000001");
    public static readonly Guid Cafe = Guid.Parse("6b1f3c1e-0000-4000-8000-000000000002");
    public static readonly IPAddress LanStandIn = IPAddress.Parse("127.0.0.2");

    private readonly Lock _gate = new();
    private NetworkCandidate? _adapter;
    private NetworkProfile? _profile;

    public MemoryApprovedNetworkStore Approvals { get; } = new();

    /// <summary>One store for every host a test starts, so trusted devices survive a restart as they do on disk.</summary>
    public MemoryDeviceStore Devices { get; } = new();

    /// <summary>The owner allowed the home network earlier.</summary>
    public FakeNetwork AllowHome()
    {
        Assert.Null(new ApprovedNetworks(Approvals, TimeProvider.System).Approve(new NetworkIdentity(Home, "Home Wi-Fi")));
        return this;
    }

    /// <summary>Wi-Fi connects to a network. <paramref name="identified"/> false: Windows hasn't worked out which one yet.</summary>
    public FakeNetwork Join(Guid network, string name, string address = "192.168.77.5", bool identified = true)
    {
        lock (_gate)
        {
            _adapter = new NetworkCandidate("wifi-0", "Wi-Fi", NetworkInterfaceType.Wireless80211, IPAddress.Parse(address), 24, true);
            _profile = identified ? new NetworkProfile(name, NetworkCategory.Private, network) : null;
        }

        return this;
    }

    /// <summary>Wi-Fi is gone: asleep, out of range, switched off.</summary>
    public void Leave()
    {
        lock (_gate)
        {
            _adapter = null;
            _profile = null;
        }
    }

    public HostPlatform Platform() => new()
    {
        EnumerateNetworks = Adapters,
        ProbeNetwork = _ => Profile(),
        IdentifyNetwork = _ => Profile() is { } profile ? new NetworkIdentity(profile.NetworkId, profile.Name) : null,
        ApprovedNetworkStore = _ => Approvals,
        DeviceStore = _ => Devices,
        Foreground = () => new FakeForegroundApps(),
        FirewallRules = () => null,
        Listen = endpoint => endpoint with { Address = LanStandIn, PrefixLength = 8 },
        ResolveName = (_, _) => Task.FromResult<IReadOnlyList<IPAddress>?>(null),

        // Tests check the network when they change it (as Windows' events and a resume do), not on a timer.
        LanPollInterval = TimeSpan.FromHours(1),
    };

    private IReadOnlyList<NetworkCandidate> Adapters()
    {
        lock (_gate)
        {
            return _adapter is null ? [] : [_adapter];
        }
    }

    private NetworkProfile? Profile()
    {
        lock (_gate)
        {
            return _profile;
        }
    }
}

/// <summary>
/// M1.8: the host across network changes, sleep and failed starts, end to end over <see cref="HostRuntime"/> and
/// the desktop's <see cref="HostController"/>, on a pretend network (<see cref="FakeNetwork"/>). Covers what
/// earlier tests reached only in pieces: the LAN listener of a running host, its monitor closing and reopening
/// it, and the restarts that follow a settled network change.
/// </summary>
public sealed class NetworkLifecycleTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly string _state = Directory.CreateTempSubdirectory("companion-network-").FullName;
    private readonly FakeNetwork _network = new();
    private readonly int _port = FreePort();

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    // ---- A running host and its network

    [Fact]
    public async Task On_an_allowed_network_phones_use_the_LAN_listener_and_another_network_disconnects_them_until_home_is_back()
    {
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        await using var runtime = new HostRuntime(Options(), NeverAsked, _network.Platform());
        var changes = new ConcurrentQueue<LanChange>();
        runtime.LanChanged += changes.Enqueue;

        Assert.True((await runtime.StartAsync()).IsStarted);

        var status = runtime.GetStatus();
        Assert.Equal((false, "Home Wi-Fi", LanAccessState.Open), (status.LoopbackOnly, status.NetworkName, status.Lan));
        Assert.False(status.WaitsForNetwork);
        var device = runtime.Server!.Devices.TryAdd("iPhone", pairedSecurely: true)!;
        var phone = await SignInAsync(runtime, device);
        Assert.Contains("keyboard", Features(phone)); // HTTPS, paired securely, on the allowed network.
        await phone.ButtonAsync("left", "down");
        await Eventually.TrueAsync(() => runtime.Server.Input.AnyButtonHeld, "the press arrived");

        // The PC moves to a network the owner never allowed, and gets the same address there: no address
        // change would tell. The check (Windows' events, the 5-second backstop, a resume) closes the LAN.
        _network.Join(FakeNetwork.Cafe, "Café");
        runtime.CheckNetwork();

        Assert.Equal(1001, await phone.ReceiveCloseAsync());
        Assert.False(runtime.Server.Input.AnyButtonHeld);
        var closed = Assert.Single(changes);
        Assert.Equal((LanAccessState.NetworkNotApproved, 1), (closed.State, closed.Disconnected));
        Assert.Equal(LanAccessState.NetworkNotApproved, runtime.GetStatus().Lan);
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(runtime, viaLan: true)); // Dropped before TLS: not even the certificate is served.
        await using (var local = await SignInAsync(runtime, device, viaLan: false))
        {
            Assert.Contains("keyboard", Features(local)); // From this PC: unaffected.
        }

        // Home again: the LAN reopens by itself, and the phone signs in with the credential it has.
        _network.Join(FakeNetwork.Home, "Home Wi-Fi");
        runtime.CheckNetwork();

        Assert.Equal(LanAccessState.Open, runtime.GetStatus().Lan);
        Assert.Equal([LanAccessState.NetworkNotApproved, LanAccessState.Open], changes.Select(c => c.State));
        await using var again = await SignInAsync(runtime, device);
        await phone.DisposeAsync();
    }

    [Fact]
    public async Task A_host_that_had_to_stay_on_this_PC_says_why()
    {
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi", identified: false);
        await using var runtime = new HostRuntime(Options(), NeverAsked, _network.Platform());

        Assert.True((await runtime.StartAsync()).IsStarted);

        var status = runtime.GetStatus() with { DryRun = false }; // The words of a real run (the test's host injects nothing).
        Assert.True(status is { LoopbackOnly: true, NetworkUnidentified: true, NetworkNeedsApproval: false, WaitsForNetwork: true });
        var tray = TrayPresenter.Describe(status);
        Assert.Equal((TrayLook.Waiting, "Waiting: Windows can't identify the network"), (tray.Look, tray.StatusLine));
        Assert.True(tray.OfferRetry); // Before M1.8 this state offered nothing: "Running on this PC only".
        Assert.False(tray.OfferAllowNetwork);
        var overview = OverviewPresenter.Describe(status, StartupState.Off, DateTimeOffset.UtcNow);
        Assert.Contains(overview.Attention, a => a.Action == OverviewAction.Retry);
        Assert.Contains(overview.Rows, r => r is { Label: "Network", Value: "Windows can't identify the network" });
    }

    // ---- The desktop app's controller: restarts after a settled network change

    [Fact]
    public async Task Back_on_an_allowed_network_a_host_waiting_on_this_PC_only_restarts_onto_the_LAN_by_itself()
    {
        // The laptop was opened at a café: Companion started there, on this PC only, without asking anything.
        _network.AllowHome().Join(FakeNetwork.Cafe, "Café", "10.0.0.31");
        await using var controller = Controller();
        var restarts = CountStarts(controller);
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        Assert.True(controller.Status is { LoopbackOnly: true, NetworkNeedsApproval: true });
        restarts.Reset();

        // Another network that isn't allowed either: a restart would end up where it is, so nothing restarts.
        _network.Join(Guid.NewGuid(), "Hotel", "10.20.0.9");
        controller.OnNetworkChanged();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, restarts.Count);

        // Home. Before M1.8 the host stayed on this PC only until the owner chose "Allow phones on this network…".
        _network.Join(FakeNetwork.Home, "Home Wi-Fi", "192.168.1.20");
        controller.OnNetworkChanged();
        controller.OnNetworkChanged(); // Several events, one restart.

        await Eventually.TrueAsync(() => controller.Status is { Phase: HostPhase.Running, LoopbackOnly: false, Lan: LanAccessState.Open }, "the host is on the home network");
        Assert.Equal("Home Wi-Fi", controller.Status.NetworkName);
        Assert.False(controller.Status.NetworkNeedsApproval);
        Assert.Equal(1, restarts.Count);

        // Settled: later events restart nothing.
        controller.OnNetworkChanged();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(1, restarts.Count);
    }

    [Fact]
    public async Task A_network_Windows_had_not_identified_at_the_start_is_used_once_it_is()
    {
        // Signed in while Windows was still working out which network this is.
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi", identified: false);
        await using var controller = Controller();
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        Assert.True(controller.Status is { LoopbackOnly: true, NetworkUnidentified: true });

        _network.Join(FakeNetwork.Home, "Home Wi-Fi");
        controller.OnNetworkChanged();

        await Eventually.TrueAsync(() => controller.Status is { Phase: HostPhase.Running, LoopbackOnly: false, Lan: LanAccessState.Open, NetworkUnidentified: false }, "the host is on the home network");
    }

    [Fact]
    public async Task After_sleep_with_a_new_address_the_host_restarts_on_it_and_the_phone_signs_in_again()
    {
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi", "192.168.1.20");
        await using var controller = Controller();
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        var device = controller.Runtime!.Server!.Devices.TryAdd("iPhone", pairedSecurely: true)!;
        var phone = await SignInAsync(controller.Runtime, device);
        await phone.ButtonAsync("left", "down");
        await phone.HoldAsync("alt", "down");
        var input = controller.Runtime.Server.Input;
        await Eventually.TrueAsync(() => input.AnyButtonHeld && input.HeldModifiers != Core.Keyboard.Modifiers.None, "a button and a key are held");

        // The PC sleeps mid-drag. When it wakes, Wi-Fi isn't back yet.
        _network.Leave();
        controller.OnResume();

        Assert.Equal(1001, await phone.ReceiveCloseAsync()); // At once, not after the idle timeout.
        Assert.False(input.AnyButtonHeld);
        Assert.Equal(Core.Keyboard.Modifiers.None, input.HeldModifiers);
        await Eventually.TrueAsync(() => controller.Status is { Phase: HostPhase.Failed, Failure: HostStartFailure.Network }, "the host waits for a network");
        Assert.True(TrayPresenter.Describe(controller.Status).OfferRetry);

        // Wi-Fi reconnects with a new address from the router.
        _network.Join(FakeNetwork.Home, "Home Wi-Fi", "192.168.1.57");
        controller.OnNetworkChanged();

        await Eventually.TrueAsync(() => controller.Status is { Phase: HostPhase.Running, Lan: LanAccessState.Open }, "the host runs on the new address");
        Assert.Equal(IPAddress.Parse("192.168.1.57"), controller.Runtime!.Endpoint!.Address);
        await using var again = await SignInAsync(controller.Runtime, device); // The same credential: trust survived the restart.
        await phone.DisposeAsync();
    }

    [Fact]
    public async Task Restarting_with_a_phone_connected_frees_the_port_releases_its_input_and_lets_it_sign_in_again()
    {
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        await using var controller = Controller();
        Assert.True((await controller.StartAsync(mayAsk: true)).IsStarted);
        var device = controller.Runtime!.Server!.Devices.TryAdd("iPhone", pairedSecurely: true)!;

        for (var round = 0; round < 3; round++)
        {
            var phone = await SignInAsync(controller.Runtime!, device);
            await phone.ButtonAsync("right", "down");
            var input = controller.Runtime!.Server!.Input;
            await Eventually.TrueAsync(() => input.AnyButtonHeld, "the press arrived");

            var result = await controller.StartAsync(mayAsk: true); // The owner's Restart, on the same port.

            Assert.True(result.IsStarted, result.Message);
            Assert.False(input.AnyButtonHeld);
            await phone.ReceiveCloseAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await phone.DisposeAsync();
        }

        await using var again = await SignInAsync(controller.Runtime!, device);
    }

    // ---- Starts that fail

    [Fact]
    public async Task An_address_that_went_away_while_starting_is_a_network_failure_and_the_next_change_starts_again()
    {
        // Windows listed the address a moment ago, but it is gone when the server binds it (a network changing
        // under the start, e.g. right after sleep). 192.0.2.1 is never a local address: the bind fails at once.
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        var gone = true;
        var platform = _network.Platform() with
        {
            Listen = endpoint => gone ? endpoint with { Address = IPAddress.Parse("192.0.2.1") } : endpoint with { Address = FakeNetwork.LanStandIn, PrefixLength = 8 },
        };
        await using var controller = Controller(platform);
        var faults = new ConcurrentQueue<Exception>();
        controller.Faulted += faults.Enqueue;

        var result = await controller.StartAsync(mayAsk: false); // Before M1.8: a SocketException nobody caught.

        Assert.Equal(HostStartFailure.Network, result.Failure);
        Assert.Contains("no longer this PC's address", result.Message, StringComparison.Ordinal);
        Assert.Null(controller.Runtime);
        Assert.Equal((HostPhase.Failed, HostStartFailure.Network), (controller.Status.Phase, controller.Status.Failure));
        Assert.Empty(faults); // Expected in a changing network: not an error for the log.

        // Nothing stayed half-open on the port, and the next settled change starts the host.
        gone = false;
        controller.OnNetworkChanged();
        await Eventually.TrueAsync(() => controller.Status is { Phase: HostPhase.Running, Lan: LanAccessState.Open }, "the host started after the change");
    }

    [Fact]
    public async Task Windows_failing_to_list_its_adapters_is_a_network_failure_too()
    {
        var failing = true;
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        var listed = _network.Platform().EnumerateNetworks;
        await using var controller = Controller(_network.Platform() with
        {
            EnumerateNetworks = () => failing ? throw new NetworkInformationException(1168) : listed(),
        });

        var result = await controller.StartAsync(mayAsk: false);

        Assert.Equal(HostStartFailure.Network, result.Failure);
        Assert.Null(controller.Runtime);

        failing = false;
        controller.OnNetworkChanged();
        await Eventually.TrueAsync(() => controller.Status.Phase == HostPhase.Running, "the host started once Windows could list them");
    }

    [Fact]
    public async Task An_unexpected_error_while_starting_is_a_failed_start_with_its_reason_never_an_exception()
    {
        var broken = true;
        _network.AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        var listed = _network.Platform().EnumerateNetworks;
        await using var controller = Controller(_network.Platform() with
        {
            EnumerateNetworks = () => broken ? throw new InvalidOperationException("the adapter list exploded") : listed(),
        });
        var faults = new ConcurrentQueue<Exception>();
        controller.Faulted += faults.Enqueue;
        var restarts = CountStarts(controller);

        // Before M1.8 this threw into a task nobody watched, left a half-started host behind, and the tray said
        // "Not running" with no reason and nothing under Activity.
        var result = await controller.StartAsync(mayAsk: false);

        Assert.Equal(HostStartFailure.Unexpected, result.Failure);
        Assert.IsType<InvalidOperationException>(result.Error);
        Assert.Same(result.Error, Assert.Single(faults)); // For desktop-errors.log, with its stack.
        Assert.Null(controller.Runtime); // Nothing half-started is kept.
        var status = controller.Status;
        Assert.Equal((HostPhase.Failed, HostStartFailure.Unexpected), (status.Phase, status.Failure));
        Assert.Contains("InvalidOperationException: the adapter list exploded", status.Problem, StringComparison.Ordinal);
        var tray = TrayPresenter.Describe(status);
        Assert.Equal((TrayLook.Error, "Not running"), (tray.Look, tray.StatusLine));
        Assert.True(tray.OfferRetry);
        Assert.Contains("desktop-errors.log", TrayPresenter.Recovery(status.Failure), StringComparison.Ordinal);

        // No retry loop: an unknown error isn't retried on its own, whatever the network does.
        restarts.Reset();
        controller.OnNetworkChanged();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, restarts.Count);

        // The owner's Try again works once the cause is gone.
        broken = false;
        Assert.True((await controller.StartAsync(mayAsk: true)).IsStarted);
        Assert.Equal(LanAccessState.Open, controller.Status.Lan);
    }

    // ---- Helpers

    private static readonly Func<NetworkApprovalRequest, CancellationToken, Task<bool>> NeverAsked =
        (_, _) => throw new InvalidOperationException("no network question expected");

    private HostRuntimeOptions Options() => new()
    {
        CertificatePath = _files.CertificatePath,
        KeyPath = _files.KeyPath,
        Address = null, // The LAN, when the network allows it.
        Port = _port,
        StateDirectory = _state,
        DryRun = true,
        NoDnsUpdate = true,
    };

    private HostController Controller(HostPlatform? platform = null) =>
        new(Options, NeverAsked, platform ?? _network.Platform(), networkSettle: TimeSpan.FromMilliseconds(50));

    /// <summary>Counts the hosts a controller starts (each start or restart creates one).</summary>
    private static StartCounter CountStarts(HostController controller)
    {
        var counter = new StartCounter();
        controller.RuntimeCreated += _ => counter.Add();
        return counter;
    }

    private sealed class StartCounter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Add() => Interlocked.Increment(ref _count);

        public void Reset() => Volatile.Write(ref _count, 0);
    }

    /// <summary>Connects as a phone does: by the certificate's name, to the LAN listener or (from this PC) to loopback.</summary>
    private static Task<PhoneClient> ConnectAsync(HostRuntime runtime, bool viaLan)
    {
        var port = runtime.Server!.BaseUri.Port;
        var address = viaLan ? FakeNetwork.LanStandIn : IPAddress.Loopback;
        return PhoneClient.ConnectAsync(new Uri($"wss://{address}:{port}/ws"), $"https://{Name}:{port}", runtime.Tls!.Certificate, host: $"{Name}:{port}");
    }

    private static async Task<PhoneClient> SignInAsync(HostRuntime runtime, DeviceCredential device, bool viaLan = true)
    {
        var phone = await ConnectAsync(runtime, viaLan);
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId = device.Device.DeviceId, secret = device.Secret });
        var ready = await phone.ReceiveAsync();
        Assert.Equal("session.ready", ready.GetProperty("type").GetString());
        phone.Ready = ready;
        return phone;
    }

    private static string[] Features(PhoneClient phone) => [.. phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString()!)];

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
