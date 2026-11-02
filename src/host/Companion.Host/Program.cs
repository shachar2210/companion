using System.Text;
using Companion.Core.Input;
using Companion.Host;
using Companion.Windows.Input;
using Companion.Windows.Networking;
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
if (!commandLine.InsecureDevHttp)
{
    ui.ShowInsecureTransportRefusal();
    ui.Flush();
    return 2;
}

var endpoint = NetworkSetup.Resolve(commandLine.Address, NetworkSetup.Enumerate(), out var networkError);
if (endpoint is null)
{
    ui.Error(networkError!);
    ui.Flush();
    return 1;
}

using var dryRun = commandLine.DryRun ? new DryRunInputController(ui) : null;
IInputController input = dryRun is not null ? dryRun : new Win32InputController();

var options = new CompanionServerOptions
{
    Endpoint = endpoint,
    Port = commandLine.Port,
    WebRootPath = commandLine.WebRoot ?? WebRootLocator.Locate(),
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
    var profile = NetworkProfileProbe.TryGet(endpoint.InterfaceId);
    var firewall = Environment.ProcessPath is { } exe && Path.GetFileName(exe).Equals("Companion.Host.exe", StringComparison.OrdinalIgnoreCase)
        ? FirewallProbe.TryGetRules(exe)
        : null; // Started as `dotnet Companion.Host.dll`: firewall rules then belong to dotnet.exe.
    networkNotes = NetworkAdvice.Describe(profile, firewall);
}

ui.ShowStartup(server.BaseUri, endpoint, commandLine.DryRun, server.WebClientAvailable, networkNotes);
if (commandLine.Diagnostics)
{
    ui.Diagnostic("diagnostics on: host stalls and slow input calls are reported here");
}

ShowNewPairingCode();

ui.StartCommandLoop(new ConsoleCommands(
    NewPairingCode: ShowNewPairingCode,
    ListDevices: () => ui.ShowDevices(server.Devices.List(), server.Sessions.Active?.Device?.DeviceId),
    RevokeAll: () => ui.Warn($"  Revoked {server.RevokeAllDevices()} device(s) and invalidated the pairing code. Press P to pair again."),
    Quit: server.RequestStop));

await server.WaitForShutdownAsync();
ui.Info("Host stopped; all synthesized buttons were released.");
ui.Flush();
return 0;

void ShowNewPairingCode()
{
    var ticket = server.Pairing.IssueTicket();
    ui.ShowPairingCode(server.PairingUri(ticket), ticket.ExpiresAt);
}
