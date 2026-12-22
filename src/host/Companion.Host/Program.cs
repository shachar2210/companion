using System.Text;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;
using Microsoft.Extensions.Logging;

// The console host (Companion.Host.exe): a front end over HostRuntime, like the desktop tray app
// (Companion.exe, M1.6). Everything the host does lives in HostRuntime; this file only talks to the console.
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

if (commandLine.LocalHttps)
{
    // --local-https is the owner's explicit choice: the first time, this PC's local certificate is made here (never
    // replaced; Companion.exe's Settings › Connection replaces it). See docs/local-https.md.
    var local = new Companion.Host.LocalHttps.LocalCertificate(new Companion.Host.LocalHttps.LocalHttpsOptions(Companion.Host.LocalHttps.LocalHttpsOptions.DefaultDirectory(commandLine.ResolvedStateDirectory)));
    if (!local.Exists)
    {
        try
        {
            var made = local.Create(Environment.MachineName, replace: false);
            ui.Success($"Local HTTPS: made this PC's own certificate for {made.HostName} (experimental). Press C to show it to an iPhone.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ui.Error($"Local HTTPS: the certificate couldn't be made or saved ({ex.Message}).");
            ui.Flush();
            return 2;
        }
    }

    ui.OfferCertificateKey();
}

var runtimeOptions = HostRuntimeOptions.From(commandLine);
if (runtimeOptions.SendFiles.Count > 0)
{
    ui.OfferSendKey();
}

await using var runtime = new HostRuntime(
    runtimeOptions,
    (request, _) => Task.Run(() =>
    {
        ui.Info(string.Empty);
        ui.Info($"  This PC is on the network \"{request.NetworkName}\" ({request.InterfaceName}), which you have not approved for Companion.");
        ui.Info("  Approve only your own trusted networks (home, not cafés or hotels). The approval applies to this network");
        ui.Info("  only; Windows recognizes it by its network ID, not by its name.");
        return ui.AskYesNo($"  Allow phones on \"{request.NetworkName}\" to pair with and control this PC?");
    }),
    new HostPlatform { ConfigureLogging = logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning) });

runtime.Notice += notice =>
{
    switch (notice.Level)
    {
        case NoticeLevel.Success:
            ui.Success(notice.Text);
            break;
        case NoticeLevel.Warning:
            ui.Warn(notice.Text);
            break;
        case NoticeLevel.Error:
            ui.Error(notice.Text);
            break;
        case NoticeLevel.Diagnostic:
            ui.Diagnostic(notice.Text);
            break;
        default:
            ui.Info(notice.Text);
            break;
    }
};

runtime.LanChanged += change =>
{
    if (change.State == LanAccessState.Open)
    {
        ui.Success("  Network verified again: phones on the LAN can connect.");
        return;
    }

    if (change.State == LanAccessState.AddressGone && change.DnsKept)
    {
        ui.Warn("  This PC's LAN address changed: restart the host to listen on the new one; it then updates DNS by itself.");
    }

    var endpoint = change.Endpoint;
    ui.Warn(change.State switch
    {
        LanAccessState.AddressGone => $"  Network changed: {endpoint.Address} is no longer on {endpoint.InterfaceName}. LAN access is closed",
        LanAccessState.NetworkNotApproved => "  Network changed: the adapter is on a network you have not approved. LAN access is closed",
        _ => "  Network changed: Windows cannot identify the network right now. LAN access is closed",
    } + $" ({change.Disconnected} phone(s) disconnected). It reopens if the approved network comes back; otherwise restart the host.");
};

runtime.TransferFinished += report =>
{
    if (report.Deliver is Companion.Core.Protocol.TransferDelivery.Paste or Companion.Core.Protocol.TransferDelivery.Type)
    {
        ui.PauseCommands(TimeSpan.FromSeconds(1.5)); // Keystrokes may still be arriving in this console.
    }

    ui.ShowTransfer(report);
};

// Pasted or typed text can land in this console if it has the focus: it must not act as commands.
runtime.TextInjecting += () => ui.PauseCommands(TimeSpan.FromSeconds(3));
runtime.PairingRequested += ui.OnPairingRequested;
runtime.PairingWithdrawn += ui.ShowPairingWithdrawn;
runtime.PairingRefused += ui.ShowPairingRefused;
runtime.SessionStarted += c => ui.Success($"  Controller connected: \"{c.Device?.Name}\" from {c.RemoteAddress}");
runtime.SessionEnded += c => ui.Info($"  Controller disconnected: \"{c.Device?.Name}\" ({c.EndReason}); its buttons were released.");
runtime.DnsReported += report =>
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

var started = await runtime.StartAsync();
if (!started.IsStarted)
{
    ui.Error(started.Message!);
    if (started.Failure == HostStartFailure.PortInUse)
    {
        ui.Info("Is another Companion host running? Use --port to pick a different port.");
    }

    ui.Flush();
    return started.Failure is HostStartFailure.Certificate or HostStartFailure.NoTransport ? 2 : 1;
}

var server = runtime.Server!;

// Last-resort cleanup: Windows does not release synthesized buttons when the injecting process exits.
AppDomain.CurrentDomain.ProcessExit += (_, _) => server.Input.ReleaseAll();
AppDomain.CurrentDomain.UnhandledException += (_, _) => server.Input.ReleaseAll();

ui.ShowStartup(server.BaseUri, runtime.Endpoint!, commandLine.DryRun, server.WebClientAvailable, runtime.StartupNotes, runtime.Tls);
if (commandLine.Diagnostics)
{
    ui.Diagnostic("diagnostics on: host stalls and slow input calls are reported here");
}

var quitConfirmed = false;
ShowNewPairingCode();

var fakeApps = runtime.FakeApps;
ui.StartCommandLoop(new ConsoleCommands(
    NewPairingCode: ShowNewPairingCode,
    TrustedDevices: runtime.ListDevices,
    ShowDevices: ShowDevices,
    RevokeDevice: device => ReportRevocation(runtime.Revoke(device.DeviceId), $"\"{device.Name}\""),
    RevokeAll: () => ReportRevocation(runtime.RevokeAll(), "all devices"),
    ForgetNetworks: ForgetNetworks,
    Quit: Quit,
    NextFakeApp: fakeApps is null ? null : () => ui.Info($"  [dry-run] app in front: {FakeForegroundApps.Describe(fakeApps.Advance())}"),
    ShowCertificate: runtime.LocalTrust is null ? null : () => _ = ShowCertificateAsync(),
    SendFiles: runtimeOptions.SendFiles.Count == 0 ? null : SendFiles));

await runtime.WaitForShutdownAsync();
ui.Info("Host stopped; all synthesized buttons were released.");
ui.Flush();
return 0;

void SendFiles()
{
    // M2.4: counts and sizes only; the console never shows what the files are called.
    if (runtime.QueueSendFiles() is not { } result)
    {
        ui.Warn("  Sending to the phone needs HTTPS (--tls-cert or --local-https).");
        return;
    }

    ui.Info($"  {SendWords.Added(result, runtime.PhoneTakesFiles)}");
}

void ShowNewPairingCode()
{
    switch (runtime.NewPairingCode(out var code))
    {
        case PairingCodeProblem.Paused:
            ui.Error("  Pairing is paused: trusted devices could not be saved (see above). The host retries every few seconds.");
            return;
        case PairingCodeProblem.DeviceLimit:
            ShowDevices(runtime.ListDevices());
            ui.ShowDeviceLimit(runtime.DeviceCapacity);
            return;
        default:
            ui.ShowPairingCode(code!.Link, code.TypedCode, code.ExpiresAt);
            return;
    }
}

// A revocation is reported as done only when it is saved (SEC-1). Otherwise the console says what
// does and doesn't hold after a restart, and how to recover.
void ReportRevocation(RevocationResult result, string what)
{
    var path = runtime.DeviceStoreLocation;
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
    if (runtime.RevocationNotDurable && !quitConfirmed)
    {
        quitConfirmed = true;
        ui.Error($"  A revocation is not durable yet: after a restart the revoked device would be trusted again. Delete {runtime.DeviceStoreLocation} before restarting. Press Q again to quit anyway.");
        return;
    }

    ui.Info("Stopping…");
    runtime.RequestStop();
}

void ShowDevices(IReadOnlyList<TrustedDevice> devices) =>
    ui.ShowDevices(devices, runtime.ActiveDeviceId, runtime.DeviceStoreLocation);

// Local HTTPS (M1.9): the root certificate for iPhones, offered for 10 minutes on this network only.
async Task ShowCertificateAsync()
{
    var offered = await runtime.OpenCertificateDownloadAsync();
    if (offered.Download is { } download)
    {
        ui.ShowCertificateDownload(download.Link, download.ExpiresAt, download.Fingerprint);
    }
    else
    {
        ui.Warn($"  {offered.Problem}");
    }
}

void ForgetNetworks()
{
    var count = runtime.ForgetNetworks(out var error);
    if (error is not null)
    {
        ui.Error($"  Approved networks: {error}.");
    }

    ui.Warn(runtime.Endpoint is { IsLoopback: false } && runtime.GetStatus().Lan is not null
        ? $"  Forgot {count} approved network(s); LAN access is closed. Restart the host to approve this network again."
        : $"  Forgot {count} approved network(s).");
}
