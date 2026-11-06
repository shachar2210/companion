using System.Net;
using System.Net.Sockets;
using System.Text;
using Companion.Core;
using Companion.Core.Clipboard;
using Companion.Core.Context;
using Companion.Core.Input;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Windows.Clipboard;
using Companion.Windows.Context;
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

// The real clipboard is touched only on an explicit request from a phone with the clipboard feature
// (HTTPS); --dry-run keeps everything in memory.
using var windowsClipboard = commandLine.DryRun ? null : new Win32Clipboard();
IClipboard clipboard = windowsClipboard is not null ? windowsClipboard : new DryRunClipboard(ui);

// M1.5: which known app is in front, for the phone's action row. Only HTTPS sessions can get it (the
// context feature), so without a certificate nothing watches the foreground at all. The dry run uses a
// fake that A cycles, and never looks at the real desktop.
var fakeApps = commandLine.DryRun && tls is not null ? new FakeForegroundApps() : null;
using var windowsApps = !commandLine.DryRun && tls is not null ? new Win32ForegroundApps() : null;
IForegroundApps? foreground = fakeApps is not null ? fakeApps : windowsApps;

var options = new CompanionServerOptions
{
    Endpoint = endpoint,
    Port = commandLine.Port,
    WebRootPath = commandLine.WebRoot ?? WebRootLocator.Locate(),
    Tls = tls,
    DeviceStore = tls is null ? null : new DpapiDeviceStore(stateDirectory),
    LanGate = lanMonitor,
    Clipboard = clipboard,
    KeyboardLabDirectory = commandLine.KeyboardLab is { } lab ? Path.GetFullPath(lab) : null,
    Foreground = foreground,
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
    ui.Error($"  Trusted devices: {message}. Recent pairings or last-use times may be lost after a restart.");
server.Devices.Resumed += () =>
    ui.Success("  Trusted devices saved again: the revocation is now durable, and phones can connect again.");

// Keeps the HTTPS hostname's A record on this PC's LAN address (M1.0b; docs/s1-https.md), only while
// the network is verified as approved, with the token Save-Dynv6Token.ps1 encrypted for this user.
using var dnsStop = new CancellationTokenSource();
using var dnsHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
DnsAddressKeeper? dnsKeeper = null;
AdviceLine? dnsNote = null;
if (tls is not null && lanMonitor is not null && tls.HostName.EndsWith(".dynv6.net", StringComparison.OrdinalIgnoreCase))
{
    if (commandLine.NoDnsUpdate)
    {
        dnsNote = new(false, "DNS update  off (--no-dns-update): if this PC's address changes, update the A record by hand (docs/s1-https.md)");
    }
    else if (commandLine.DryRun)
    {
        dnsNote = new(false, "DNS update  off in --dry-run");
    }
    else if (PowerShellSecretFile.Read(HostCommandLine.DnsTokenPath) is { Secret: { } token })
    {
        var provider = new Dynv6Provider(dnsHttp, tls.HostName, token);
        dnsKeeper = new DnsAddressKeeper(tls.HostName, endpoint.Address, provider, ResolveIPv4Async, () => lanMonitor.IsOpen, Task.Delay);
    }
    else
    {
        var problem = PowerShellSecretFile.Read(HostCommandLine.DnsTokenPath).Problem;
        dnsNote = new(true, $"DNS update  off: the dynv6 token can't be used ({problem}). Save it with Save-Dynv6Token.ps1 (docs/s1-https.md)");
    }
}

if (lanMonitor is not null)
{
    lanMonitor.Changed += state =>
    {
        if (state == LanAccessState.Open)
        {
            ui.Success("  Network verified again: phones on the LAN can connect.");
            dnsKeeper?.Trigger();
            return;
        }

        if (state == LanAccessState.AddressGone && dnsKeeper is not null)
        {
            ui.Warn("  This PC's LAN address changed: restart the host to listen on the new one; it then updates DNS by itself.");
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

server.TransferFinished += report =>
{
    if (report.Deliver is Companion.Core.Protocol.TransferDelivery.Paste or Companion.Core.Protocol.TransferDelivery.Type)
    {
        ui.PauseCommands(TimeSpan.FromSeconds(1.5)); // Keystrokes may still be arriving in this console.
    }

    ui.ShowTransfer(report);
};

// Pasted or typed text can land in this console if it has the focus: it must not act as commands.
server.TextInjecting += () => ui.PauseCommands(TimeSpan.FromSeconds(3));
server.Pairing.AttemptStarted += ui.OnPairingRequested;
server.Pairing.TicketWithdrawn += ui.ShowPairingWithdrawn;
server.Pairing.Refused += ui.ShowPairingRefused;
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

DnsSyncReport? dnsFirst = null;
if (tls is not null && dnsKeeper is not null)
{
    // The keeper checks the name itself (and fixes it if needed), so its outcome replaces the plain check.
    dnsFirst = await dnsKeeper.SyncAsync(dnsStop.Token);
    networkNotes = [.. networkNotes, .. TlsAdvice.Describe(tls.HostName, tls.NotAfter, null, DateTimeOffset.UtcNow, null),
        new(dnsFirst.Status is DnsSyncStatus.Failed or DnsSyncStatus.Skipped or DnsSyncStatus.Filtered, $"DNS         {dnsFirst.Message}")];
}
else if (tls is not null)
{
    var resolved = endpoint.IsLoopback ? null : await ResolveIPv4Async(tls.HostName, CancellationToken.None);
    networkNotes = [.. networkNotes, .. TlsAdvice.Describe(tls.HostName, tls.NotAfter, endpoint.IsLoopback ? null : endpoint.Address, DateTimeOffset.UtcNow, resolved)];
}

if (dnsNote is not null)
{
    networkNotes = [.. networkNotes, dnsNote];
}

networkNotes = [.. networkNotes, new(false, tls is not null
    ? "Transfer    text both ways with paired phones, only when the phone asks; the clipboard is never read otherwise"
    : "Transfer    off: text transfer needs HTTPS (--tls-cert)")];

networkNotes = [.. networkNotes, new(false, tls is null
    ? "Profiles    off: the phone's action row needs HTTPS (--tls-cert)"
    : commandLine.DryRun
        ? "Profiles    dry run: press A to pretend VS Code, Chrome or Ableton Live is in front"
        : "Profiles    the phone's action row follows the app in front (VS Code, Chrome, Ableton Live); only which of these it is is sent, never window titles")];

if (options.KeyboardLabDirectory is { } labDirectory)
{
    networkNotes = [.. networkNotes, new(tls is null, tls is not null
        ? $"Lab         keyboard lab (S2): open {new Uri(server.BaseUri, "/?lab")} on the phone, layout test (S2b): {new Uri(server.BaseUri, "/?lab=layout")}; recordings are saved in {labDirectory}"
        : "Lab         keyboard lab recordings need HTTPS (--tls-cert); they can't be saved over this transport")];
}

networkNotes = [.. networkNotes, new(false, server.Devices.IsPersistent
    ? $"Trust       {server.Devices.Count} trusted device(s), kept encrypted for this Windows user in {server.Devices.StoreLocation}"
    : "Trust       in memory only (development transport): restarting the host means pairing again")];

ui.ShowStartup(server.BaseUri, endpoint, commandLine.DryRun, server.WebClientAvailable, networkNotes, tls);
if (commandLine.Diagnostics)
{
    ui.Diagnostic("diagnostics on: host stalls and slow input calls are reported here");
}

var quitConfirmed = false;
ShowNewPairingCode();

if (dnsKeeper is not null)
{
    dnsKeeper.Reported += report =>
    {
        var line = $"  DNS: {report.Message}";
        switch (report.Status)
        {
            case DnsSyncStatus.InSync or DnsSyncStatus.Updated:
                ui.Success(line);
                break;
            case DnsSyncStatus.Failed or DnsSyncStatus.Filtered:
                ui.Warn(line);
                break;
            default:
                ui.Info(line);
                break;
        }
    };
    _ = dnsKeeper.RunAsync(dnsFirst, dnsStop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
}

ui.StartCommandLoop(new ConsoleCommands(
    NewPairingCode: ShowNewPairingCode,
    TrustedDevices: server.Devices.List,
    ShowDevices: ShowDevices,
    RevokeDevice: device => ReportRevocation(server.RevokeDevice(device.DeviceId), $"\"{device.Name}\""),
    RevokeAll: () => ReportRevocation(server.RevokeAllDevices(), "all devices"),
    ForgetNetworks: ForgetNetworks,
    Quit: Quit,
    NextFakeApp: fakeApps is null ? null : () => ui.Info($"  [dry-run] app in front: {FakeForegroundApps.Describe(fakeApps.Advance())}")));

await server.WaitForShutdownAsync();
await dnsStop.CancelAsync();
ui.Info("Host stopped; all synthesized buttons were released.");
ui.Flush();
return 0;

// The system resolver's IPv4 answer for a name, or null when the lookup fails or takes over 3 s.
static async Task<IReadOnlyList<IPAddress>?> ResolveIPv4Async(string name, CancellationToken cancellationToken)
{
    try
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        return await Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, timeout.Token);
    }
    catch (Exception ex) when (ex is SocketException or OperationCanceledException)
    {
        return null;
    }
}

void ShowNewPairingCode()
{
    if (!server.TryIssuePairingTicket(out var ticket) && server.Devices.IsSuspended)
    {
        ui.Error("  Pairing is paused: trusted devices could not be saved (see above). The host retries every few seconds.");
        return;
    }

    if (ticket is null)
    {
        ShowDevices(server.Devices.List());
        ui.ShowDeviceLimit(server.Devices.Capacity);
        return;
    }

    ui.ShowPairingCode(server.PairingUri(ticket), ticket.DisplayCode, ticket.ExpiresAt);
}

// A revocation is reported as done only when it is saved (SEC-1). Otherwise the console says what
// does and doesn't hold after a restart, and how to recover.
void ReportRevocation(RevocationResult result, string what)
{
    var path = server.Devices.StoreLocation;
    switch (result.Persistence)
    {
        case RevocationPersistence.Saved or RevocationPersistence.InMemoryOnly when result.Removed.Count == 0:
            ui.Warn($"  Nothing to revoke ({what}): no matching trusted device.");
            break;
        case RevocationPersistence.Saved or RevocationPersistence.InMemoryOnly:
            ui.Warn($"  Revoked {what} ({result.Removed.Count} device(s)): disconnected; they must pair again.");
            break;
        case RevocationPersistence.StoreInvalidated:
            ui.Error($"""
                  Revoked {what}, but the trusted-device list could not be saved: {result.Problem}.
                  The old file was made unusable instead, so the revocation holds after a restart, but then
                  EVERY phone must pair again. Until saving works, all phones are disconnected and pairing
                  is paused; the host retries every few seconds and says when it is saved.
                """);
            break;
        case RevocationPersistence.NotDurable:
            ui.Error($"""
                  REVOCATION NOT DURABLE: {what} is revoked in this running host only.
                  The trusted-device file could not be rewritten, moved, deleted or emptied: {result.Problem}.
                  If the host restarts now, a revoked device would be trusted again. All phones are
                  disconnected and pairing is paused until this is fixed. Do NOT restart the host yet:
                    1. Fix the cause (free disk space, close programs that have the file open, or restore
                       write access to its folder). The host retries every few seconds and says when the
                       revocation is durable.
                    2. If it cannot be fixed: quit (Q twice), then delete {path ?? "the trusted-device file"}
                       by hand before starting the host again. Every phone then pairs again.
                """);
            break;
    }
}

void Quit()
{
    if (server.Devices.RevocationNotDurable && !quitConfirmed)
    {
        quitConfirmed = true;
        ui.Error($"  A revocation is not durable yet: after a restart the revoked device would be trusted again. Delete {server.Devices.StoreLocation} before restarting. Press Q again to quit anyway.");
        return;
    }

    ui.Info("Stopping…");
    server.RequestStop();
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
