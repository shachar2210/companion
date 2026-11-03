using System.Net;
using System.Net.Sockets;
using System.Text;
using Companion.Core;
using Companion.Core.Input;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Windows.Input;
using Companion.Windows.Networking;
using Companion.Windows.Storage;
using Microsoft.Extensions.Logging;

Console.OutputEncoding = Encoding.UTF8;

if (!HostCommandLine.TryParse(args, out var commandLine, out var parseError))
{
    Console.Error.WriteLine(parseError);
    Console.Error.WriteLine();
    Console.Error.WriteLine(HostCommandLine.Usage);
    return 2;
}

if (commandLine.ShowHelp)
{
    Console.WriteLine(HostCommandLine.Usage);
    return 0;
}

var ui = new ConsoleUi();
if (!commandLine.InsecureDevHttp && !commandLine.UsesTls)
{
    ui.ShowInsecureTransportRefusal();
    ui.Flush();
    return 2;
}

TlsCertificate? tls = null;
if (commandLine.UsesTls)
{
    try
    {
        tls = TlsCertificate.Load(commandLine.TlsCertificate!, commandLine.TlsKey!, DateTimeOffset.UtcNow);
    }
    catch (InvalidOperationException ex)
    {
        ui.Error($"HTTPS certificate: {ex.Message}");
        ui.Flush();
        return 2;
    }
}

// Disposing the certificate at exit also deletes the temporary key that Windows' TLS stack used.
using var tlsCertificate = tls;

var endpoint = NetworkSetup.Resolve(commandLine.Address, NetworkSetup.Enumerate(), out var networkError);
if (endpoint is null)
{
    ui.Error(networkError!);
    ui.Flush();
    return 1;
}

var stateDirectory = commandLine.ResolvedStateDirectory;
ApprovedNetworks? approvals = null;
NetworkProfile? profile = null;
string? approvedNetworkName = null;
if (!endpoint.IsLoopback && endpoint.InterfaceId is not null)
{
    // Phones may connect over the LAN only on a network the owner approved, recognized by the network
    // ID Windows assigns it (not by its name or its Public/Private category). Anything else: this PC only.
    profile = NetworkProfileProbe.TryGet(endpoint.InterfaceId);
    approvals = new ApprovedNetworks(new DpapiApprovedNetworkStore(stateDirectory), TimeProvider.System);
    if (approvals.LoadProblem is { } approvalProblem)
    {
        ui.Warn($"Approved networks: {approvalProblem}. No network is approved until you allow it again.");
    }

    var shownName = DisplayText.Sanitize(profile?.Name, 64);
    if (profile is null || profile.NetworkId == Guid.Empty)
    {
        ui.Warn($"Windows cannot identify the network on {endpoint.InterfaceName}, so it cannot be approved. Listening on this PC only.");
        endpoint = LanEndpoint.LoopbackOnly;
    }
    else if (!approvals.IsApproved(profile.NetworkId))
    {
        ui.Info(string.Empty);
        ui.Info($"  This PC is on the network \"{shownName}\" ({endpoint.InterfaceName}), which you have not approved for Companion.");
        ui.Info("  Approve only your own trusted networks (home, not cafés or hotels). The approval applies to this network");
        ui.Info("  only; Windows recognizes it by its network ID, not by its name.");
        if (ui.AskYesNo($"  Allow phones on \"{shownName}\" to pair with and control this PC?"))
        {
            if (approvals.Approve(new NetworkIdentity(profile.NetworkId, profile.Name)) is { } saveError)
            {
                ui.Error($"  Approved for this run only: {saveError}.");
            }

            approvedNetworkName = shownName;
        }
        else
        {
            ui.Info("  Not approved: listening on this PC only. Restart the host to be asked again.");
            endpoint = LanEndpoint.LoopbackOnly;
        }
    }
    else
    {
        approvedNetworkName = shownName;
    }
}

// Keeps verifying the network while the host runs, and closes LAN access the moment it cannot.
using var lanMonitor = endpoint.IsLoopback || approvals is null
    ? null
    : new LanAccessMonitor(endpoint, NetworkSetup.Enumerate, NetworkProfileProbe.TryGetIdentity, approvals.IsApproved, TimeProvider.System, TimeSpan.FromSeconds(5));

using var dryRun = commandLine.DryRun ? new DryRunInputController(ui) : null;
IInputController input = dryRun is not null ? dryRun : new Win32InputController();

var options = new CompanionServerOptions
{
    Endpoint = endpoint,
    Port = commandLine.Port,
    WebRootPath = commandLine.WebRoot ?? WebRootLocator.Locate(),
    Tls = tls,
    DeviceStore = tls is null ? null : new DpapiDeviceStore(stateDirectory),
    LanGate = lanMonitor,
};

await using var server = CompanionServer.Create(options, input, configureLogging: logging => logging
    .AddSimpleConsole(o => o.SingleLine = true)
    .SetMinimumLevel(LogLevel.Warning));

// Last-resort cleanup: Windows does not release synthesized buttons when the injecting process exits.
AppDomain.CurrentDomain.ProcessExit += (_, _) => server.Input.ReleaseAll();
AppDomain.CurrentDomain.UnhandledException += (_, _) => server.Input.ReleaseAll();

try
{
    await server.StartAsync();
}
catch (IOException ex)
{
    ui.Error($"Could not listen on port {options.Port}: {ex.Message}");
    ui.Info("Is another Companion host running? Use --port to pick a different port.");
    ui.Flush();
    return 1;
}

if (server.Devices.LoadProblem is { } trustProblem)
{
    ui.Warn($"Trusted devices: {trustProblem}. No device is trusted; phones must pair again.");
}

if (server.Devices.StoreFailureNote is { } trustNote)
{
    ui.Error($"Trusted devices: {trustNote}.");
}

server.Devices.StoreFailed += message =>
    ui.Error($"  Trusted devices: {message}. Until saving works again, a device revoked now could be trusted again after a restart.");

if (lanMonitor is not null)
{
    lanMonitor.Changed += state =>
    {
        if (state == LanAccessState.Open)
        {
            ui.Success("  Network verified again: phones on the LAN can connect.");
            return;
        }

        var closed = server.CloseLanSessions("the PC's network changed");
        ui.Warn(state switch
        {
            LanAccessState.AddressGone => $"  Network changed: {endpoint.Address} is no longer on {endpoint.InterfaceName}. LAN access is closed",
            LanAccessState.NetworkNotApproved => "  Network changed: the adapter is on a network you have not approved. LAN access is closed",
            _ => "  Network changed: Windows cannot identify the network right now. LAN access is closed",
        } + $" ({closed} phone(s) disconnected). It reopens if the approved network comes back; otherwise restart the host.");
    };
    lanMonitor.Start();
}

server.Pairing.AttemptStarted += ui.OnPairingRequested;
server.Sessions.Activated += c => ui.Success($"  Controller connected: \"{c.Device?.Name}\" from {c.RemoteAddress}");
server.Sessions.Ended += c => ui.Info($"  Controller disconnected: \"{c.Device?.Name}\" ({c.EndReason}); its buttons were released.");

if (commandLine.Diagnostics)
{
    // Host-side causes only; the phone's Settings › Diagnostics panel correlates them with network and browser data.
    server.StallMonitor.Stalled += stall => ui.Diagnostic($"host stalled {stall.TotalMilliseconds:F0} ms (GC pause or CPU/thread-pool starvation)");
    server.Input.SlowCall += call => ui.Diagnostic($"Windows input call took {call.TotalMilliseconds:F0} ms (SendInput)");
}

IReadOnlyList<AdviceLine> networkNotes = [];
if (!endpoint.IsLoopback && endpoint.InterfaceId is not null)
{
    var firewall = Environment.ProcessPath is { } exe && Path.GetFileName(exe).Equals("Companion.Host.exe", StringComparison.OrdinalIgnoreCase)
        ? FirewallProbe.TryGetRules(exe)
        : null; // Started as `dotnet Companion.Host.dll`: firewall rules then belong to dotnet.exe.
    networkNotes = NetworkAdvice.Describe(profile, firewall);
    if (approvedNetworkName is not null)
    {
        networkNotes = [.. networkNotes, new(false, $"Phones      allowed on the approved network \"{approvedNetworkName}\"; LAN access closes if the network changes.")];
    }
}

if (tls is not null)
{
    IReadOnlyList<IPAddress>? resolved = null;
    if (!endpoint.IsLoopback)
    {
        try
        {
            using var lookupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            resolved = await Dns.GetHostAddressesAsync(tls.HostName, AddressFamily.InterNetwork, lookupTimeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            // Reported as "could not look up" below.
        }
    }

    networkNotes = [.. networkNotes, .. TlsAdvice.Describe(tls.HostName, tls.NotAfter, endpoint.IsLoopback ? null : endpoint.Address, DateTimeOffset.UtcNow, resolved)];
}

networkNotes = [.. networkNotes, new(false, server.Devices.IsPersistent
    ? $"Trust       {server.Devices.Count} trusted device(s), kept encrypted for this Windows user in {server.Devices.StoreLocation}"
    : "Trust       in memory only (development transport): restarting the host means pairing again")];

ui.ShowStartup(server.BaseUri, endpoint, commandLine.DryRun, server.WebClientAvailable, networkNotes, tls);
if (commandLine.Diagnostics)
{
    ui.Diagnostic("diagnostics on: host stalls and slow input calls are reported here");
}

ShowNewPairingCode();

ui.StartCommandLoop(new ConsoleCommands(
    NewPairingCode: ShowNewPairingCode,
    TrustedDevices: server.Devices.List,
    ShowDevices: ShowDevices,
    RevokeDevice: device => ui.Warn(server.RevokeDevice(device.DeviceId) is null
        ? $"  \"{device.Name}\" was no longer trusted."
        : $"  Revoked \"{device.Name}\": it was disconnected and must pair again."),
    RevokeAll: () => ui.Warn($"  Revoked {server.RevokeAllDevices()} device(s) and invalidated the pairing code. Press P to pair again."),
    ForgetNetworks: ForgetNetworks,
    Quit: server.RequestStop));

await server.WaitForShutdownAsync();
ui.Info("Host stopped; all synthesized buttons were released.");
ui.Flush();
return 0;

void ShowNewPairingCode()
{
    if (!server.TryIssuePairingTicket(out var ticket))
    {
        ShowDevices(server.Devices.List());
        ui.ShowDeviceLimit(server.Devices.Capacity);
        return;
    }

    ui.ShowPairingCode(server.PairingUri(ticket), ticket.ExpiresAt);
}

void ShowDevices(IReadOnlyList<TrustedDevice> devices) =>
    ui.ShowDevices(devices, server.Sessions.Active?.Device?.DeviceId, server.Devices.StoreLocation);

void ForgetNetworks()
{
    approvals ??= new ApprovedNetworks(new DpapiApprovedNetworkStore(stateDirectory), TimeProvider.System);
    var count = approvals.ForgetAll(out var error);
    if (error is not null)
    {
        ui.Error($"  Approved networks: {error}.");
    }

    lanMonitor?.Check();
    ui.Warn(lanMonitor is null
        ? $"  Forgot {count} approved network(s)."
        : $"  Forgot {count} approved network(s); LAN access is closed. Restart the host to approve this network again.");
}
