using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Companion.Core;
using Companion.Core.Buttons;
using Companion.Core.Clipboard;
using Companion.Core.Context;
using Companion.Core.Input;
using Companion.Core.Media;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Core.Power;
using Companion.Core.Screen;
using Companion.Core.Transfers;
using Companion.Host.Https;
using Companion.Host.LocalHttps;
using Companion.Windows.Clipboard;
using Companion.Windows.Context;
using Companion.Windows.Input;
using Companion.Windows.Networking;
using Companion.Windows.Live;
using Companion.Windows.Media;
using Companion.Windows.Power;
using Companion.Windows.Screen;
using Companion.Windows.Shell;
using Companion.Windows.Storage;
using Microsoft.Extensions.Logging;

namespace Companion.Host;

/// <summary>How a host is started: from the command line (<see cref="HostCommandLine"/>) or the desktop app's settings.</summary>
internal sealed record HostRuntimeOptions
{
    /// <summary>HTTPS: the certificate chain and key (PEM). Both or neither.</summary>
    public string? CertificatePath { get; init; }

    public string? KeyPath { get; init; }

    /// <summary>The unencrypted development transport, explicitly chosen. Never a fallback for a missing certificate.</summary>
    public bool InsecureDevHttp { get; init; }

    public IPAddress? Address { get; init; }

    public int Port { get; init; } = CompanionServerOptions.DefaultPort;

    public string? WebRoot { get; init; }

    public required string StateDirectory { get; init; }

    public bool DryRun { get; init; }

    public bool Diagnostics { get; init; }

    public string? KeyboardLab { get; init; }

    public bool NoDnsUpdate { get; init; }

    public string DnsTokenPath { get; init; } = HostCommandLine.DnsTokenPath;

    /// <summary>
    /// M1.7: Companion's own certificate (Let's Encrypt for the owner's dynv6 name), kept and renewed by the host
    /// instead of files from elsewhere. Exclusive with <see cref="CertificatePath"/>.
    /// </summary>
    public ManagedHttpsOptions? Managed { get; init; }

    /// <summary>
    /// M1.9 (experimental): Local HTTPS, this PC's own certificate for its <c>.local</c> name, from a single-use root
    /// each iPhone installs and trusts (<c>docs/local-https.md</c>). Exclusive with the other two. Never created at
    /// start: only the owner makes it.
    /// </summary>
    public LocalHttpsOptions? Local { get; init; }

    /// <summary>
    /// M2.1: the owner's Screen Preview switch. The desktop app keeps one for its lifetime (from its settings, changed
    /// only in its window); the console host's comes from <c>--screen-preview</c>. Null keeps Screen Preview off.
    /// </summary>
    public ScreenAccess? ScreenAccess { get; init; }

    /// <summary>
    /// M2.3: the owner's photo settings. The desktop app keeps one for its lifetime (from its settings, changed only in its
    /// window); the console host's comes from <c>--photos-dir</c> and <c>--no-photos</c>. Null: this host takes no photos.
    /// Only HTTPS sessions can send any.
    /// </summary>
    public PhotoAccess? Photos { get; init; }

    /// <summary>
    /// M2.4: what the owner sends to the phone. The desktop app keeps one for its lifetime (a host restart keeps what
    /// waits); the console host's gets the <c>--send</c> files when S is pressed. Null: nothing is sent. HTTPS only.
    /// </summary>
    public Outbox? Outbox { get; init; }

    /// <summary>M2.4: notifications (Web Push) to phones that turned them on (HTTPS only; <c>--no-notifications</c> turns them off).</summary>
    public bool Notifications { get; init; } = true;

    /// <summary>M2.4, console host: the files <c>--send</c> names, queued when S is pressed.</summary>
    public IReadOnlyList<string> SendFiles { get; init; } = [];

    /// <summary>
    /// M2.5: the owner's buttons. The desktop app keeps one board for its lifetime (changed only in its window); the console
    /// host's comes from <c>--buttons</c>. Null: no buttons. HTTPS only.
    /// </summary>
    public ButtonBoard? Buttons { get; init; }

    /// <summary>M2.5: the owner's Now Playing switch (the desktop app's, from its settings); null: no Now Playing (<c>--no-media</c>).</summary>
    public OwnerSwitch? MediaAccess { get; init; }

    /// <summary>M2.5: the owner's switch for power from the phone; null: none (<c>--no-power</c>).</summary>
    public OwnerSwitch? PowerAccess { get; init; }

    public bool UsesTls => CertificatePath is not null || Managed is not null || Local is not null;

    public static HostRuntimeOptions From(HostCommandLine commandLine) => new()
    {
        CertificatePath = commandLine.TlsCertificate,
        KeyPath = commandLine.TlsKey,
        InsecureDevHttp = commandLine.InsecureDevHttp,
        Address = commandLine.Address,
        Port = commandLine.Port,
        WebRoot = commandLine.WebRoot,
        StateDirectory = commandLine.ResolvedStateDirectory,
        DryRun = commandLine.DryRun,
        Diagnostics = commandLine.Diagnostics,
        KeyboardLab = commandLine.KeyboardLab,
        NoDnsUpdate = commandLine.NoDnsUpdate,
        Local = commandLine.LocalHttps ? new LocalHttpsOptions(LocalHttpsOptions.DefaultDirectory(commandLine.ResolvedStateDirectory)) : null,
        ScreenAccess = new ScreenAccess(commandLine.ScreenPreview),
        Photos = commandLine.NoPhotos ? null : new PhotoAccess(new PhotoSettings(true, commandLine.ResolvedPhotosDirectory, PhotoAfterReceive.Open)),
        Outbox = new Outbox(),
        Notifications = !commandLine.NoNotifications,
        SendFiles = commandLine.SendFiles ?? [],
        Buttons = commandLine.ButtonsFile is { } file ? new ButtonBoard(new MemoryButtonStore(ReadButtonsFile(file))) : null,
        MediaAccess = commandLine.NoMedia ? null : new OwnerSwitch(true),
        PowerAccess = commandLine.NoPower ? null : new OwnerSwitch(true),
    };

    /// <summary>The console host's <c>--buttons</c> file: the buttons that meet the rules (a broken file gives none).</summary>
    private static IReadOnlyList<ButtonDefinition> ReadButtonsFile(string path)
    {
        try
        {
            return ButtonSetFormat.Deserialize(File.ReadAllBytes(path)).Buttons;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>
/// What the runtime touches on this PC. The defaults are the real ones; tests swap in fakes so they never
/// read the real network profile, write the owner's stores or inject input.
/// </summary>
internal sealed record HostPlatform
{
    public Func<IReadOnlyList<NetworkCandidate>> EnumerateNetworks { get; init; } = NetworkSetup.Enumerate;

    public Func<string, NetworkProfile?> ProbeNetwork { get; init; } = NetworkProfileProbe.TryGet;

    public Func<string, NetworkIdentity?> IdentifyNetwork { get; init; } = NetworkProfileProbe.TryGetIdentity;

    public Func<string, IApprovedNetworkStore> ApprovedNetworkStore { get; init; } = dir => new DpapiApprovedNetworkStore(dir);

    public Func<string, IDeviceStore> DeviceStore { get; init; } = dir => new DpapiDeviceStore(dir);

    /// <summary>Firewall rules for the running program (null: unknown, e.g. started as <c>dotnet x.dll</c>).</summary>
    public Func<FirewallRules?> FirewallRules { get; init; } = ReadFirewallRules;

    /// <summary>
    /// Where the server listens for a LAN endpoint; null: on the endpoint itself. Tests give a loopback
    /// stand-in (127.0.0.2), so a host "on the LAN" never binds a real adapter: no Windows Firewall prompt,
    /// and nothing reachable from the network. Approval and monitoring still follow the real endpoint.
    /// </summary>
    public Func<LanEndpoint, LanEndpoint>? Listen { get; init; }

    /// <summary>The system resolver: a name's IPv4 addresses, or null when the lookup fails (tests: no lookup leaves the PC).</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>?>> ResolveName { get; init; } = HostRuntime.ResolveIPv4Async;

    /// <summary>The app in front (M1.5). Null: the real Windows watcher, or the dry run's fake.</summary>
    public Func<IForegroundApps?>? Foreground { get; init; }

    /// <summary>Screen Preview's pictures (M2.1). Null: Windows' desktop, or the dry run's test pattern (tests: a fake).</summary>
    public Func<IScreenCapture>? ScreenCapture { get; init; }

    /// <summary>Live video (M2.2). Null: Windows' desktop, or the dry run's pattern (tests: a fake).</summary>
    public Func<ILiveVideo?>? LiveVideo { get; init; }

    /// <summary>M2.3: how received photos are shown. Null: Windows' shell, or the dry run's stand-in (tests: a fake).</summary>
    public Func<IPhotoShell>? PhotoShell { get; init; }

    /// <summary>M2.4: where the push identity and subscriptions are kept (tests: memory; never the owner's store).</summary>
    public Func<string, Companion.Core.Notifications.IPushStore> PushStore { get; init; } = dir => new DpapiPushStore(dir);

    /// <summary>M2.4: how notifications reach push services. Null: HTTPS, or the dry run's stand-in (tests: a fake; never a real service).</summary>
    public Func<IPushTransport>? PushTransport { get; init; }

    /// <summary>M2.5: how buttons open things. Null: Windows' shell, or the dry run's stand-in (tests: a fake; never opens anything).</summary>
    public Func<IShellLauncher>? ButtonShell { get; init; }

    /// <summary>M2.5: the shell's icons for buttons. Null: Windows' shell, or none in the dry run.</summary>
    public Func<IButtonIcons>? ButtonIcons { get; init; }

    /// <summary>M2.5: what plays and the volume. Null: Windows, or the dry run's sample tracks (tests: a fake; never the owner's media).</summary>
    public Func<IMediaSource>? Media { get; init; }

    /// <summary>M2.5: the PC's power. Null: Windows, or the dry run's stand-in (tests: a fake; never the real power).</summary>
    public Func<IPowerControl>? Power { get; init; }

    public Action<ILoggingBuilder>? ConfigureLogging { get; init; }

    public TimeSpan LanPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>M1.7: HTTP for Let's Encrypt and dynv6 (tests: a fake handler; never the real services).</summary>
    public Func<HttpClient>? Http { get; init; }

    /// <summary>M1.7: whether dynv6's name servers show the DNS proof yet (tests: a fake).</summary>
    public Func<string, string, CancellationToken, Task<TxtProbeResult>>? ProofProbe { get; init; }

    /// <summary>M1.7: the first renewal check after start (then every 12 hours); a short delay keeps startup quick.</summary>
    public TimeSpan RenewalFirstCheck { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>M1.9: answers for the Local HTTPS name on the LAN (mDNS, port 5353). Tests: a fake (no socket).</summary>
    public Func<NameAnnouncerSetup, INameAnnouncer> Announcer { get; init; } = MdnsResponder.Start;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    private static FirewallRules? ReadFirewallRules() =>
        Environment.ProcessPath is { } exe && Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? FirewallProbe.TryGetRules(exe)
            : null;
}

internal enum NoticeLevel
{
    Info,
    Success,
    Warning,
    Error,
    Diagnostic,
}

/// <summary>A line for the owner: what happened and what to do. Never a secret, a typed code or transferred text.</summary>
internal sealed record HostNotice(NoticeLevel Level, string Text);

/// <summary>Why a host didn't start; each says what to do.</summary>
internal enum HostStartFailure
{
    /// <summary>Neither HTTPS nor the explicit development transport was chosen.</summary>
    NoTransport,

    /// <summary>The certificate or key is missing, unreadable, expired or not for TLS servers.</summary>
    Certificate,

    /// <summary>No private LAN address to listen on (or the requested one isn't this PC's).</summary>
    Network,

    /// <summary>The port is taken: most likely another Companion host (the console one) is running.</summary>
    PortInUse,

    /// <summary>
    /// An error nobody planned for (M1.8); the message says what kind. The host let go of everything it had
    /// opened, and stays stopped until the owner tries again.
    /// </summary>
    Unexpected,
}

internal sealed record HostStartResult(HostStartFailure? Failure, string? Message)
{
    public static HostStartResult Started { get; } = new(null, null);

    public bool IsStarted => Failure is null;

    /// <summary>The exception behind an <see cref="HostStartFailure.Unexpected"/> failure, for the error log.</summary>
    public Exception? Error { get; init; }
}

/// <summary>A network the owner hasn't approved yet: the host asks before phones on it may connect.</summary>
internal sealed record NetworkApprovalRequest(string NetworkName, string InterfaceName);

internal enum HostPhase
{
    NotStarted,
    Starting,
    Running,
    Stopped,
    Failed,
}

/// <summary>A snapshot of the host for a front end (the console, the tray). Only public details.</summary>
internal sealed record HostStatus(
    HostPhase Phase,
    HostStartFailure? Failure,
    string? Problem,
    Uri? BaseUri,
    string? CertificateName,
    DateTimeOffset? CertificateExpires,
    bool LoopbackOnly,
    string? NetworkName,
    bool NetworkNeedsApproval,
    LanAccessState? Lan,
    string? ConnectedDevice,
    int TrustedDevices,
    bool PairingPaused,
    bool DryRun,
    HttpsHealth? Https = null,
    bool NetworkUnidentified = false,
    bool ScreenPreviewEnabled = false,
    string? ScreenViewer = null)
{
    /// <summary>
    /// The host wanted the LAN but listens on this PC only, because the network wasn't allowed or Windows
    /// couldn't identify it when the host started. It gets onto the LAN by starting again on an allowed network.
    /// </summary>
    public bool WaitsForNetwork => Phase == HostPhase.Running && (NetworkNeedsApproval || NetworkUnidentified);
}

/// <summary>The network this PC is on now, for the setup's "your network" step (M1.7). Only public details.</summary>
internal sealed record CurrentNetwork(string? Name, string? InterfaceName, bool Approved, bool Identified, string? Problem, FirewallProfiles Profile = FirewallProfiles.None, Guid? NetworkId = null);

/// <summary>A change of LAN access while the host runs, with how many phones it disconnected.</summary>
internal sealed record LanChange(LanAccessState State, int Disconnected, LanEndpoint Endpoint, bool DnsKept);

internal enum PairingCodeProblem
{
    None,

    /// <summary>Trusted devices could not be saved after a revocation: pairing waits until a save works (SEC-1).</summary>
    Paused,

    /// <summary>The PC trusts the most devices it allows; one must be revoked first.</summary>
    DeviceLimit,
}

/// <summary>A pairing code to show: the QR link and the typed code. Only on the PC's own screen, never logged.</summary>
internal sealed record PairingCode(Uri Link, string TypedCode, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"PairingCode {{ ExpiresAt = {ExpiresAt:O}, Link = ***, TypedCode = *** }}";
}

/// <summary>
/// One Companion host: certificate, network approval, LAN monitoring, the server, DNS upkeep, pairing and
/// trusted devices, behind one boundary. The console (<c>Companion.Host.exe</c>) and the desktop tray app
/// (<c>Companion.exe</c>) are front ends over it; neither starts a server of its own (M1.6).
/// <para>
/// Front ends subscribe to the events before <see cref="StartAsync"/>, then use the commands. Events
/// come from any thread. Pairing requests are only ever decided by the front end, by the owner:
/// nothing here approves one.
/// </para>
/// </summary>
internal sealed class HostRuntime : IAsyncDisposable
{
    private readonly HostRuntimeOptions _options;
    private readonly HostPlatform _platform;
    private readonly Func<NetworkApprovalRequest, CancellationToken, Task<bool>> _approveNetwork;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IDisposable> _owned = [];
    private readonly Lock _gate = new();
    private HostPhase _phase = HostPhase.NotStarted;
    private HostStartResult? _failure;
    private TlsCertificate? _tls;

    // The certificate's public details, kept for the status after the certificate itself is let go: a front end
    // asks for the status of a stopped host too, and a disposed certificate can't be read any more (its dates
    // throw CryptographicException). Set with the certificate (Serve), read under the lock.
    private string? _certificateName;
    private DateTimeOffset? _certificateValidFrom;
    private DateTimeOffset? _certificateExpires;
    private LanEndpoint? _endpoint;
    private ApprovedNetworks? _approvals;
    private NetworkProfile? _profile;
    private string? _approvedNetworkName;
    private bool _networkNeedsApproval;
    private bool _networkUnidentified;
    private LanAccessMonitor? _lanMonitor;
    private CompanionServer? _server;
    private DnsAddressKeeper? _dnsKeeper;
    private FakeForegroundApps? _fakeApps;
    private bool _disposed;

    /// <param name="approveNetwork">
    /// Asks the owner whether phones on a network they haven't approved may connect. False (or a cancelled
    /// question) listens on this PC only.
    /// </param>
    public HostRuntime(HostRuntimeOptions options, Func<NetworkApprovalRequest, CancellationToken, Task<bool>> approveNetwork, HostPlatform? platform = null)
    {
        _options = options;
        _approveNetwork = approveNetwork;
        _platform = platform ?? new HostPlatform();
    }

    public event Action<HostNotice>? Notice;

    public event Action? StatusChanged;

    public event Action<PairingAttempt>? PairingRequested;

    public event Action<PairingAttempt, PairingDecision>? PairingDecided;

    public event Action? PairingWithdrawn;

    public event Action<PairingRefusal, PairingMethod>? PairingRefused;

    public event Action<ControlConnection>? SessionStarted;

    public event Action<ControlConnection>? SessionEnded;

    public event Action<LanChange>? LanChanged;

    public event Action<DnsSyncReport>? DnsReported;

    public event Action<TransferReport>? TransferFinished;

    /// <summary>M2.3: a phone's send of photos ended (counts and what was shown, never names or contents). Any thread.</summary>
    public event Action<PhotoBatchReport>? PhotosReceived;

    /// <summary>M2.4: things the owner sent reached the phone (or couldn't): counts, never names.</summary>
    public event Action<SendReport>? SentToPhone;

    /// <summary>Text or keys are about to be injected into the focused window, which may be the console.</summary>
    public event Action? TextInjecting;

    /// <summary>M2.5: a restart or shutdown a phone asked for started or ended its countdown, or the power switch changed. Any thread.</summary>
    public event Action? PowerChanged;

    /// <summary>M2.5: the restart or shutdown Windows is counting down for a phone, if any.</summary>
    public PowerPending? PowerPending => _server?.Power?.Pending;

    /// <summary>M2.5: the owner stops that countdown on the PC; null when it stopped, else why not.</summary>
    public string? CancelPower() => _server?.Power is { } power ? power.Cancel("You, on this PC") : PowerProtocol.Errors.NotPending;

    /// <summary>The running server (null before a successful start). For the console's own wiring and tests.</summary>
    public CompanionServer? Server => _server;

    public TlsCertificate? Tls => _tls;

    public LanEndpoint? Endpoint => _endpoint;

    /// <summary>Startup lines worth showing (network, firewall, certificate, DNS, transfer, profiles, trust).</summary>
    public IReadOnlyList<AdviceLine> StartupNotes { get; private set; } = [];

    /// <summary>The dry run's pretend app in front (A in the console); null outside a dry run with HTTPS.</summary>
    public FakeForegroundApps? FakeApps => _fakeApps;

    public bool IsDryRun => _options.DryRun;

    /// <summary>
    /// Starts everything. Returns why it couldn't, with what to do; it never falls back to HTTP. A failure
    /// nobody planned for is a result too (<see cref="HostStartFailure.Unexpected"/>), never an exception: a
    /// front end always has a reason to show, and disposing the runtime lets go of whatever it had opened.
    /// </summary>
    public async Task<HostStartResult> StartAsync()
    {
        lock (_gate)
        {
            if (_phase != HostPhase.NotStarted)
            {
                throw new InvalidOperationException("A runtime starts once; create a new one to start again.");
            }

            _phase = HostPhase.Starting;
        }

        RaiseStatus();
        HostStartResult result;
        try
        {
            result = await StartCoreAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The type and the message only: Companion never puts a secret in an exception.
            result = new HostStartResult(HostStartFailure.Unexpected, $"Companion couldn't start ({ex.GetType().Name}: {ex.Message})") { Error = ex };
        }

        lock (_gate)
        {
            _phase = result.IsStarted ? HostPhase.Running : HostPhase.Failed;
            _failure = result.IsStarted ? null : result;
        }

        RaiseStatus();
        return result;
    }

    private async Task<HostStartResult> StartCoreAsync()
    {
        if (!_options.UsesTls && !_options.InsecureDevHttp)
        {
            return new(HostStartFailure.NoTransport, "Refusing to start without a transport choice: HTTPS needs a certificate and its key.");
        }

        if (_options.Managed is { } managed)
        {
            if (await LoadManagedCertificateAsync(managed) is { } failure)
            {
                return failure;
            }
        }
        else if (_options.Local is { } local)
        {
            if (LoadLocalCertificate(local) is { } failure)
            {
                return failure;
            }
        }
        else if (_options.UsesTls)
        {
            if (_options.KeyPath is null)
            {
                return new(HostStartFailure.Certificate, "HTTPS certificate: the key file is missing from the settings.");
            }

            try
            {
                // Disposing the certificate at exit also deletes the temporary key Windows' TLS stack used.
                Serve(TlsCertificate.Load(_options.CertificatePath!, _options.KeyPath, DateTimeOffset.UtcNow));
            }
            catch (InvalidOperationException ex)
            {
                return new(HostStartFailure.Certificate, $"HTTPS certificate: {ex.Message}");
            }
        }

        IReadOnlyList<NetworkCandidate> networks;
        try
        {
            networks = _platform.EnumerateNetworks();
        }
        catch (NetworkInformationException ex)
        {
            // Windows can fail to list its adapters while the network is changing (after sleep, a new Wi-Fi).
            // A network failure, so a front end tries again once the change has settled.
            return new(HostStartFailure.Network, $"Windows couldn't list this PC's network adapters just now ({ex.Message})");
        }

        var endpoint = NetworkSetup.Resolve(_options.Address, networks, out var networkError);
        if (endpoint is null)
        {
            return new(HostStartFailure.Network, networkError!);
        }

        endpoint = await DecideNetworkAsync(endpoint);
        _endpoint = endpoint;

        // Keeps verifying the network while the host runs, and closes LAN access the moment it cannot.
        if (!endpoint.IsLoopback && _approvals is not null)
        {
            _lanMonitor = Own(new LanAccessMonitor(endpoint, _platform.EnumerateNetworks, _platform.IdentifyNetwork, _approvals.IsApproved, TimeProvider.System, _platform.LanPollInterval));
        }

        IInputController input;
        IClipboard clipboard;
        if (_options.DryRun)
        {
            input = Own(new DryRunInputController(text => Raise(NoticeLevel.Info, text)));
            clipboard = new DryRunClipboard(text => Raise(NoticeLevel.Info, text));
        }
        else
        {
            input = new Win32InputController();

            // The real clipboard is touched only on an explicit request from a phone with the clipboard feature (HTTPS).
            clipboard = Own(new Win32Clipboard());
        }

        // M1.5: which known app is in front, for the phone's action row. Only HTTPS sessions can get it (the
        // context feature), so without a certificate nothing watches the foreground at all. The dry run uses a
        // fake that A cycles, and never looks at the real desktop.
        IForegroundApps? foreground = null;
        if (_tls is not null)
        {
            if (_platform.Foreground is { } custom)
            {
                foreground = custom();
            }
            else if (_options.DryRun)
            {
                foreground = _fakeApps = new FakeForegroundApps();
            }
            else
            {
                foreground = Own(new Win32ForegroundApps());
            }
        }

        // M2.1: Screen Preview's pictures. Only HTTPS sessions can get the screen feature, so without a certificate there
        // is no screen source at all; the dry run shows a test pattern, never the real desktop. Each capture still needs
        // the owner's switch (_options.ScreenAccess).
        IScreenCapture? screen = null;
        ILiveVideo? live = null;
        if (_tls is not null)
        {
            screen = _platform.ScreenCapture?.Invoke() ?? (_options.DryRun ? new DryRunScreenCapture(_platform.Time) : new Win32ScreenCapture());
            // M2.2: Live video is created lazily by nothing but a phone's live.start; this is only its factory.
            live = _platform.LiveVideo is { } liveFactory ? liveFactory() : _options.DryRun ? new DryRunLiveVideo() : new Win32LiveVideo();
        }

        // M2.3: photos from paired phones. Only HTTPS sessions can get the photos feature, so without a certificate there is
        // no place for them at all. The dry run saves them but never opens anything on this PC.
        var photos = _tls is not null ? _options.Photos : null;
        IPhotoShell? photoShell = null;
        if (photos is not null)
        {
            photoShell = _platform.PhotoShell?.Invoke() ?? (_options.DryRun ? new DryRunPhotoShell(text => Raise(NoticeLevel.Info, text)) : new ShellPhotoViewer());
        }

        // M2.4: sending to the phone and notifications, HTTPS only like every feature. The dry run never reaches a real push
        // service: it says what it would send.
        var outbox = _tls is not null ? _options.Outbox : null;
        Companion.Core.Notifications.IPushStore? pushStore = null;
        IPushTransport? pushTransport = null;
        if (_tls is not null && _options.Notifications)
        {
            pushStore = _platform.PushStore(_options.StateDirectory);
            pushTransport = _platform.PushTransport?.Invoke()
                ?? (_options.DryRun ? new DryRunPushTransport(text => Raise(NoticeLevel.Info, text)) : new HttpPushTransport(Own(HttpPushTransport.CreateClient())));
        }

        // M2.5: buttons, Now Playing and power, HTTPS only like every feature. The dry run opens nothing, plays sample tracks
        // and never touches this PC's power; each Windows request also needs the owner's switch.
        var buttons = _tls is not null ? _options.Buttons : null;
        IShellLauncher? buttonShell = null;
        IButtonIcons? buttonIcons = null;
        if (buttons is not null)
        {
            buttonShell = _platform.ButtonShell?.Invoke() ?? (_options.DryRun ? new DryRunShellLauncher(text => Raise(NoticeLevel.Info, text)) : new Win32ShellLauncher());
            buttonIcons = _platform.ButtonIcons?.Invoke() ?? (_options.DryRun ? NoButtonIcons.Instance : new ShellIcons());
        }

        IMediaSource? media = null;
        if (_tls is not null && _options.MediaAccess is not null)
        {
            media = _platform.Media?.Invoke() ?? (_options.DryRun ? new DryRunMedia(_platform.Time, text => Raise(NoticeLevel.Info, text)) : Own(new WindowsMedia()));
        }

        IPowerControl? power = null;
        if (_tls is not null && _options.PowerAccess is not null)
        {
            power = _platform.Power?.Invoke() ?? (_options.DryRun ? new DryRunPower(text => Raise(NoticeLevel.Info, text)) : new Win32PowerControl());
        }

        var options = new CompanionServerOptions
        {
            Endpoint = endpoint.IsLoopback ? endpoint : _platform.Listen?.Invoke(endpoint) ?? endpoint,
            Port = _options.Port,
            WebRootPath = _options.WebRoot ?? WebRootLocator.Locate(),
            Tls = _tls,
            DeviceStore = _tls is null ? null : _platform.DeviceStore(_options.StateDirectory),
            LanGate = _lanMonitor,
            Clipboard = clipboard,
            KeyboardLabDirectory = _options.KeyboardLab is { } lab ? Path.GetFullPath(lab) : null,
            Foreground = foreground,
            ScreenCapture = screen,
            LiveVideo = live,
            ScreenAccess = _options.ScreenAccess,
            Photos = photos,
            PhotoShell = photoShell,
            Outbox = outbox,
            PushStore = pushStore,
            PushTransport = pushTransport,
            Buttons = buttons,
            ButtonShell = buttonShell,
            ButtonIcons = buttonIcons,
            Media = media,
            MediaAccess = _options.MediaAccess,
            Power = power,
            PowerAccess = _options.PowerAccess,
        };

        var server = CompanionServer.Create(options, input, configureLogging: _platform.ConfigureLogging);
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await server.DisposeAsync(); // Nothing half-open stays behind, whatever went wrong.
            switch (ex)
            {
                case IOException:
                    // Kestrel's "address already in use".
                    return new(HostStartFailure.PortInUse, $"Could not listen on port {options.Port}: {ex.Message}");
                case SocketException { SocketErrorCode: SocketError.AddressNotAvailable }:
                    // The address was this PC's a moment ago: the network is changing under the start (after
                    // sleep, a new DHCP lease). A network failure, so a front end tries again once it has settled.
                    return new(HostStartFailure.Network, $"{options.Endpoint.Address} is no longer this PC's address: the network changed while Companion was starting.");
                case SocketException socket:
                    return new(HostStartFailure.Unexpected, $"Windows refused to listen on port {options.Port} ({socket.SocketErrorCode}): {ex.Message}") { Error = ex };
                default:
                    throw;
            }
        }

        _server = server;
        WireServer(server);

        if (server.Devices.LoadProblem is { } trustProblem)
        {
            Raise(NoticeLevel.Warning, $"Trusted devices: {trustProblem}. No device is trusted; phones must pair again.");
        }

        if (server.Devices.StoreFailureNote is { } trustNote)
        {
            Raise(NoticeLevel.Error, $"Trusted devices: {trustNote}.");
        }

        SetUpDns(endpoint);
        SetUpNameAnnouncer(endpoint);
        WireLanMonitor(endpoint, server);

        if (_options.Diagnostics)
        {
            // Host-side causes only; the phone's Settings › Diagnostics panel correlates them with network and browser data.
            server.StallMonitor.Stalled += stall => Raise(NoticeLevel.Diagnostic, $"host stalled {stall.TotalMilliseconds:F0} ms (GC pause or CPU/thread-pool starvation)");
            server.Input.SlowCall += call => Raise(NoticeLevel.Diagnostic, $"Windows input call took {call.TotalMilliseconds:F0} ms (SendInput)");
        }

        StartupNotes = await DescribeStartupAsync(endpoint, server);
        if (_dnsKeeper is not null)
        {
            // Runs until the host stops. If it ever ends on an error instead, say so: the name would silently
            // stop following this PC's address.
            var stop = _stop.Token;
            _ = _dnsKeeper.RunAsync(_dnsFirst, stop).ContinueWith(
                t =>
                {
                    if (t.Exception?.GetBaseException() is { } error && !stop.IsCancellationRequested)
                    {
                        Raise(NoticeLevel.Warning, $"DNS: keeping the name on this PC's address stopped unexpectedly ({error.GetType().Name}). Restart Companion to resume it.");
                    }
                },
                TaskScheduler.Default);
        }

        if (_managed is not null)
        {
            // One timer: a first look shortly after start, then every 12 hours. Renewing needs the internet, not
            // the phone; a renewed certificate is swapped in without a restart.
            _renewalTimer = _platform.Time.CreateTimer(_ => _ = RenewInBackgroundAsync(), null, _platform.RenewalFirstCheck, RenewalPolicy.CheckInterval);
        }

        return HostStartResult.Started;
    }

    // ---- Companion's own certificate (M1.7)

    private ManagedHttps? _managed;
    private ITimer? _renewalTimer;
    private readonly List<TlsCertificate> _retired = [];

    /// <summary>
    /// Loads the saved certificate. Without one, or with an expired one, it asks for a new one right away (once,
    /// within the backoff rules); if that fails, the host doesn't start and says why. Never falls back to HTTP.
    /// </summary>
    private async Task<HostStartResult?> LoadManagedCertificateAsync(ManagedHttpsOptions managed)
    {
        _managed = new ManagedHttps(managed, _platform.Http?.Invoke() ?? Own(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }), _platform.Time, _platform.ProofProbe);
        _certificateName = managed.HostName;
        try
        {
            Serve(_managed.LoadCertificate());
        }
        catch (InvalidOperationException ex)
        {
            Raise(NoticeLevel.Info, $"HTTPS: {ex.Message}; asking Let's Encrypt for a certificate for {managed.HostName}…");
            var outcome = await _managed.RenewIfDueAsync(null, userAsked: false, progress: null, _stop.Token);
            if (outcome.Certificate is null)
            {
                return new(HostStartFailure.Certificate, $"HTTPS certificate for {managed.HostName}: {ex.Message}. {outcome.Message}");
            }

            Serve(outcome.Certificate);
            Raise(NoticeLevel.Success, outcome.Message);
        }

        return null;
    }

    /// <summary>
    /// Takes a certificate into use and remembers its public details for the status, which outlives it
    /// (see <see cref="GetStatus"/>). Returns the one it replaces, still the caller's to keep or let go.
    /// </summary>
    private TlsCertificate? Serve(TlsCertificate tls)
    {
        lock (_gate)
        {
            var previous = _tls;
            _tls = tls;
            _certificateName = tls.HostName;
            _certificateValidFrom = tls.NotBefore;
            _certificateExpires = tls.NotAfter;
            return previous;
        }
    }

    private async Task RenewInBackgroundAsync()
    {
        try
        {
            await RenewCertificateAsync(userAsked: false, progress: null);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Stopping.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nobody awaits a background check, so its failure is said here rather than lost. The type only:
            // the next check, in 12 hours or at the next start, tries again.
            Raise(NoticeLevel.Warning, $"HTTPS: the certificate check failed unexpectedly ({ex.GetType().Name}). Companion checks again in {RenewalPolicy.CheckInterval.TotalHours:F0} hours; the current certificate stays in use.");
        }
    }

    /// <summary>
    /// Renews Companion's own certificate when it is due (or right away, when the owner asks), and serves the new one
    /// from the next connection on. Null when this host doesn't manage its certificate.
    /// </summary>
    public async Task<RenewalOutcome?> RenewCertificateAsync(bool userAsked, IProgress<IssueStep>? progress)
    {
        if (_managed is not { } managed || _server is not { } server)
        {
            return null;
        }

        var current = _tls;
        var outcome = await managed.RenewIfDueAsync(current, userAsked, progress, _stop.Token);
        switch (outcome.Result)
        {
            case RenewalResult.Issued when outcome.Certificate is { } renewed:
                if (server.ReplaceCertificate(renewed))
                {
                    lock (_gate)
                    {
                        if (Serve(renewed) is { } replaced)
                        {
                            _retired.Add(replaced); // Open sessions still use it; let go at stop.
                        }
                    }

                    Raise(NoticeLevel.Success, $"HTTPS: {outcome.Message} Phones keep their connection.");
                }
                else
                {
                    renewed.Dispose();
                }

                break;
            case RenewalResult.Failed:
                Raise(NoticeLevel.Warning, $"HTTPS: couldn't renew the certificate yet. {outcome.Message}");
                break;
            case RenewalResult.Held when userAsked:
                Raise(NoticeLevel.Info, $"HTTPS: {outcome.Message}");
                break;
        }

        RaiseStatus();
        return outcome;
    }

    // ---- Local HTTPS (M1.9, experimental)

    private LocalCertificate? _local;
    private LocalTrustInfo? _localInfo;
    private INameAnnouncer? _announcer;
    private string? _localNameProblem;
    private CertificateDownloadServer? _download;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);

    /// <summary>An iPhone downloaded the local root certificate (any thread).</summary>
    public event Action? CertificateDownloaded;

    /// <summary>The local certificate's public facts while this host serves it (null otherwise).</summary>
    public LocalTrustInfo? LocalTrust => _localInfo;

    /// <summary>Loads this PC's local certificate. Never makes one: without it the host doesn't start, and never falls back to HTTP.</summary>
    private HostStartResult? LoadLocalCertificate(LocalHttpsOptions local)
    {
        _local = new LocalCertificate(local, _platform.Time);
        try
        {
            var (tls, info) = _local.Load();
            _localInfo = info;
            Serve(tls);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return new(HostStartFailure.Certificate, $"Local HTTPS: {ex.Message}.");
        }
    }

    /// <summary>
    /// Answers for the local name on the LAN (mDNS), so phones find this PC by name whatever its address. Only on a LAN
    /// endpoint the monitor watches: it answers only while LAN access is open, like the listener itself.
    /// </summary>
    private void SetUpNameAnnouncer(LanEndpoint endpoint)
    {
        if (_localInfo is null || _lanMonitor is not { } lanMonitor || endpoint.IsLoopback)
        {
            return;
        }

        _announcer = Own(_platform.Announcer(new NameAnnouncerSetup(_localInfo.HostName, endpoint, () => lanMonitor.IsOpen)));
        _localNameProblem = _announcer.Problem;
        if (_localNameProblem is not null)
        {
            Raise(NoticeLevel.Warning, $"Local HTTPS: {_localNameProblem}. iPhones can't find {_localInfo.HostName} until Companion restarts.");
        }
    }

    /// <summary>
    /// Opens the root certificate download for iPhones (the owner asked, in the window): plain HTTP, one public file,
    /// for <paramref name="lifetime"/> (10 minutes by default), on the approved network only. Replaces an open one.
    /// </summary>
    public async Task<CertificateDownloadResult> OpenCertificateDownloadAsync(TimeSpan? lifetime = null)
    {
        if (_server is null || _local is null || _localInfo is not { } info || _endpoint is not { } endpoint)
        {
            return new(null, "Companion isn't running with Local HTTPS.");
        }

        if (_networkNeedsApproval || _networkUnidentified || _lanMonitor is { IsOpen: false })
        {
            return new(null, "Phones can't reach this PC on this network yet. Allow the network first.");
        }

        var certificate = _local.RootCertificate(out var problem);
        if (certificate is null)
        {
            return new(null, $"Local HTTPS: {problem}.");
        }

        CancellationToken stopping;
        lock (_gate)
        {
            if (_disposed)
            {
                return new(null, "Companion is restarting. Try again in a moment.");
            }

            stopping = _stop.Token;
        }

        try
        {
            await _downloadGate.WaitAsync(stopping);
        }
        catch (OperationCanceledException)
        {
            return new(null, "Companion is restarting. Try again in a moment.");
        }

        try
        {
            if (stopping.IsCancellationRequested)
            {
                return new(null, "Companion is restarting. Try again in a moment.");
            }

            await CloseDownloadCoreAsync();
            var download = await CertificateDownloadServer.StartAsync(new CertificateDownloadOptions
            {
                Endpoint = endpoint,
                Listen = endpoint.IsLoopback ? null : _platform.Listen?.Invoke(endpoint).Address,
                Certificate = certificate,
                Fingerprint = info.Fingerprint,
                Gate = _lanMonitor,
                Lifetime = lifetime ?? TimeSpan.FromMinutes(10),
                Time = _platform.Time,
            }, stopping);
            download.Downloaded += () =>
            {
                Raise(NoticeLevel.Info, "Local HTTPS: an iPhone downloaded this PC's certificate. Compare its fingerprint before trusting it.");
                CertificateDownloaded?.Invoke();
            };
            _download = download;
            return new(download.Describe(), null);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            return new(null, $"Companion couldn't offer the certificate on the network ({ex.Message}).");
        }
        catch (OperationCanceledException)
        {
            return new(null, "Companion is restarting. Try again in a moment.");
        }
        finally
        {
            _downloadGate.Release();
        }
    }

    /// <summary>Stops offering the certificate (the owner closed the panel); the link stops working.</summary>
    public async Task CloseCertificateDownloadAsync()
    {
        await _downloadGate.WaitAsync();
        try
        {
            await CloseDownloadCoreAsync();
        }
        finally
        {
            _downloadGate.Release();
        }
    }

    private async Task CloseDownloadCoreAsync()
    {
        if (_download is { } download)
        {
            _download = null;
            await download.DisposeAsync();
        }
    }

    // ---- The network, before a start (the desktop setup, M1.7)

    /// <summary>The network the host would listen on now, and whether the owner has approved it.</summary>
    public static CurrentNetwork DescribeNetwork(HostRuntimeOptions options, HostPlatform? platform = null)
    {
        platform ??= new HostPlatform();
        var endpoint = NetworkSetup.Resolve(options.Address, platform.EnumerateNetworks(), out var error);
        if (endpoint is null || endpoint.IsLoopback || endpoint.InterfaceId is null)
        {
            return new CurrentNetwork(null, null, Approved: false, Identified: false, error ?? "This PC isn't connected to a home network.");
        }

        var profile = platform.ProbeNetwork(endpoint.InterfaceId);
        if (profile is null || profile.NetworkId == Guid.Empty)
        {
            return new CurrentNetwork(null, endpoint.InterfaceName, Approved: false, Identified: false, "Windows can't identify this network yet, so it can't be allowed.");
        }

        var approvals = new ApprovedNetworks(platform.ApprovedNetworkStore(options.StateDirectory), TimeProvider.System);
        var firewallProfile = profile.Category switch
        {
            NetworkCategory.Private => FirewallProfiles.Private,
            NetworkCategory.DomainAuthenticated => FirewallProfiles.Domain,
            _ => FirewallProfiles.Public,
        };
        return new CurrentNetwork(DisplayText.Sanitize(profile.Name, 64), endpoint.InterfaceName, approvals.IsApproved(profile.NetworkId), Identified: true, approvals.LoadProblem, firewallProfile, profile.NetworkId);
    }

    /// <summary>The networks the owner allowed, read from the store (a host that isn't running; M1.9).</summary>
    public static IReadOnlyList<ApprovedNetwork> ListApprovedNetworks(HostRuntimeOptions options, HostPlatform? platform = null)
    {
        platform ??= new HostPlatform();
        return new ApprovedNetworks(platform.ApprovedNetworkStore(options.StateDirectory), TimeProvider.System).List();
    }

    /// <summary>Forgets one allowed network in the store (a host that isn't running; M1.9).</summary>
    public static bool ForgetApprovedNetwork(HostRuntimeOptions options, Guid networkId, out string? error, HostPlatform? platform = null)
    {
        platform ??= new HostPlatform();
        return new ApprovedNetworks(platform.ApprovedNetworkStore(options.StateDirectory), TimeProvider.System).Forget(networkId, out error);
    }

    /// <summary>The owner allowed the current network (a click in the setup): saves it like the start-up question does.</summary>
    public static string? ApproveCurrentNetwork(HostRuntimeOptions options, HostPlatform? platform = null)
    {
        platform ??= new HostPlatform();
        var endpoint = NetworkSetup.Resolve(options.Address, platform.EnumerateNetworks(), out var error);
        if (endpoint?.InterfaceId is not { } interfaceId || endpoint.IsLoopback)
        {
            return error ?? "This PC isn't connected to a home network.";
        }

        if (platform.ProbeNetwork(interfaceId) is not { } profile || profile.NetworkId == Guid.Empty)
        {
            return "Windows can't identify this network yet, so it can't be allowed.";
        }

        var approvals = new ApprovedNetworks(platform.ApprovedNetworkStore(options.StateDirectory), TimeProvider.System);
        return approvals.IsApproved(profile.NetworkId) ? null : approvals.Approve(new NetworkIdentity(profile.NetworkId, profile.Name));
    }

    /// <summary>
    /// Phones may connect over the LAN only on a network the owner approved, recognized by the network ID
    /// Windows assigns it (not by its name or its Public/Private category). Anything else: this PC only.
    /// </summary>
    private async Task<LanEndpoint> DecideNetworkAsync(LanEndpoint endpoint)
    {
        if (endpoint.IsLoopback || endpoint.InterfaceId is null)
        {
            return endpoint;
        }

        _profile = _platform.ProbeNetwork(endpoint.InterfaceId);
        _approvals = new ApprovedNetworks(_platform.ApprovedNetworkStore(_options.StateDirectory), TimeProvider.System);
        if (_approvals.LoadProblem is { } approvalProblem)
        {
            Raise(NoticeLevel.Warning, $"Approved networks: {approvalProblem}. No network is approved until you allow it again.");
        }

        var shownName = DisplayText.Sanitize(_profile?.Name, 64);
        if (_profile is null || _profile.NetworkId == Guid.Empty)
        {
            _networkUnidentified = true;
            Raise(NoticeLevel.Warning, $"Windows cannot identify the network on {endpoint.InterfaceName}, so it cannot be approved. Listening on this PC only.");
            return LanEndpoint.LoopbackOnly;
        }

        if (_approvals.IsApproved(_profile.NetworkId))
        {
            _approvedNetworkName = shownName;
            return endpoint;
        }

        bool approved;
        try
        {
            approved = await _approveNetwork(new NetworkApprovalRequest(shownName, endpoint.InterfaceName), _stop.Token);
        }
        catch (OperationCanceledException)
        {
            approved = false;
        }

        if (!approved)
        {
            _networkNeedsApproval = true;
            Raise(NoticeLevel.Info, "  Not approved: listening on this PC only. Restart the host to be asked again.");
            return LanEndpoint.LoopbackOnly;
        }

        if (_approvals.Approve(new NetworkIdentity(_profile.NetworkId, _profile.Name)) is { } saveError)
        {
            Raise(NoticeLevel.Error, $"  Approved for this run only: {saveError}.");
        }

        _approvedNetworkName = shownName;
        return endpoint;
    }

    private void WireServer(CompanionServer server)
    {
        server.Devices.StoreFailed += message =>
        {
            Raise(NoticeLevel.Error, $"  Trusted devices: {message}. Recent pairings or last-use times may be lost after a restart.");
            RaiseStatus();
        };
        server.Devices.Resumed += () =>
        {
            Raise(NoticeLevel.Success, "  Trusted devices saved again: the revocation is now durable, and phones can connect again.");
            RaiseStatus();
        };
        server.TransferFinished += report => TransferFinished?.Invoke(report);
        server.TextInjecting += () => TextInjecting?.Invoke();
        server.Pairing.AttemptStarted += attempt =>
        {
            attempt.Decision.ContinueWith(
                t =>
                {
                    PairingDecided?.Invoke(attempt, t.Result);
                    RaiseStatus();
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
            PairingRequested?.Invoke(attempt);
        };
        server.Pairing.TicketWithdrawn += () => PairingWithdrawn?.Invoke();
        server.Pairing.Refused += (refusal, method) => PairingRefused?.Invoke(refusal, method);
        server.Sessions.Activated += c =>
        {
            SessionStarted?.Invoke(c);
            RaiseStatus();
        };
        server.Sessions.Ended += c =>
        {
            SessionEnded?.Invoke(c);
            RaiseStatus();
        };
        if (server.ScreenPreview is { } preview)
        {
            preview.ViewingChanged += (device, viewing) =>
            {
                Raise(NoticeLevel.Info, viewing
                    ? $"Screen Preview: “{device}” is viewing this PC's screen."
                    : $"Screen Preview: “{device}” stopped viewing this PC's screen.");
                RaiseStatus();
            };
        }

        if (server.Photos is { } photos)
        {
            photos.BatchFinished += report =>
            {
                Raise(report.Saved > 0 ? NoticeLevel.Success : NoticeLevel.Warning, PhotoWords.Describe(report));
                PhotosReceived?.Invoke(report);
            };
        }

        if (server.Send is { } send)
        {
            send.Finished += report =>
            {
                Raise(report.Delivered > 0 ? NoticeLevel.Success : NoticeLevel.Warning, SendWords.Describe(report));
                SentToPhone?.Invoke(report);
            };
        }

        if (server.Buttons is { } buttonService)
        {
            buttonService.Pressed += report => Raise(report.Error is null ? NoticeLevel.Info : NoticeLevel.Warning, ButtonWords.Describe(report));
            if (buttonService.Board.LoadProblem is { } problem)
            {
                Raise(NoticeLevel.Warning, $"Buttons: some of your buttons couldn't be read ({problem}).");
            }
        }

        if (server.Power is { } powerService)
        {
            powerService.Requested += report => Raise(report.Cancel && report.Error is null ? NoticeLevel.Info : NoticeLevel.Warning, PowerWords.Describe(report));
            powerService.Changed += () =>
            {
                PowerChanged?.Invoke();
                RaiseStatus();
            };
        }

        if (server.Push is { } push)
        {
            push.Reported += report => Raise(report.Outcome == PushOutcome.Sent ? NoticeLevel.Info : NoticeLevel.Warning, PushWords.Describe(report));
            if (push.LoadProblem is { } problem)
            {
                Raise(NoticeLevel.Warning, $"Notifications: the stored push key couldn't be used ({problem}); phones that had notifications on turn them on again.");
            }
        }
    }

    private DnsSyncReport? _dnsFirst;
    private AdviceLine? _dnsNote;

    /// <summary>
    /// Keeps the HTTPS hostname's A record on this PC's LAN address (M1.0b; docs/s1-https.md), only while
    /// the network is verified as approved, with the token Save-Dynv6Token.ps1 encrypted for this user.
    /// </summary>
    private void SetUpDns(LanEndpoint endpoint)
    {
        if (_tls is null || _lanMonitor is null || !_tls.HostName.EndsWith(".dynv6.net", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var lanMonitor = _lanMonitor;

        // Companion's own certificate (M1.7) keeps its token with it; otherwise the S1 script's file.
        string? token;
        string? problem;
        if (_managed is not null)
        {
            token = _managed.Store.ReadToken(out problem);
        }
        else
        {
            var read = PowerShellSecretFile.Read(_options.DnsTokenPath);
            (token, problem) = (read.Secret, read.Problem);
        }

        if (_options.NoDnsUpdate)
        {
            _dnsNote = new(false, "DNS update  off (--no-dns-update): if this PC's address changes, update the A record by hand (docs/s1-https.md)");
        }
        else if (_options.DryRun)
        {
            _dnsNote = new(false, "DNS update  off in --dry-run");
        }
        else if (token is not null)
        {
            var http = Own(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
            var provider = new Dynv6Provider(http, _tls.HostName, token);
            _dnsKeeper = new DnsAddressKeeper(_tls.HostName, endpoint.Address, provider, _platform.ResolveName, () => lanMonitor.IsOpen, Task.Delay);
            _dnsKeeper.Reported += report => DnsReported?.Invoke(report);
        }
        else
        {
            _dnsNote = new(true, _managed is not null
                ? $"DNS update  off: the dynv6 token can't be used ({problem}). Set up the secure connection again in Settings"
                : $"DNS update  off: the dynv6 token can't be used ({problem}). Save it with Save-Dynv6Token.ps1 (docs/s1-https.md)");
        }
    }

    private void WireLanMonitor(LanEndpoint endpoint, CompanionServer server)
    {
        if (_lanMonitor is not { } lanMonitor)
        {
            return;
        }

        lanMonitor.Changed += state =>
        {
            if (state == LanAccessState.Open)
            {
                _dnsKeeper?.Trigger();
                _announcer?.Announce(); // Local HTTPS: phones' caches learn the name again at once.
                LanChanged?.Invoke(new LanChange(state, 0, endpoint, _dnsKeeper is not null));
            }
            else
            {
                var closed = server.CloseLanSessions("the PC's network changed");
                LanChanged?.Invoke(new LanChange(state, closed, endpoint, _dnsKeeper is not null));
            }

            RaiseStatus();
        };
        lanMonitor.Start();
    }

    private async Task<IReadOnlyList<AdviceLine>> DescribeStartupAsync(LanEndpoint endpoint, CompanionServer server)
    {
        IReadOnlyList<AdviceLine> notes = [];
        if (!endpoint.IsLoopback && endpoint.InterfaceId is not null)
        {
            notes = NetworkAdvice.Describe(_profile, _platform.FirewallRules());
            if (_approvedNetworkName is not null)
            {
                notes = [.. notes, new(false, $"Phones      allowed on the approved network \"{_approvedNetworkName}\"; LAN access closes if the network changes.")];
            }
        }

        if (_localInfo is { } local)
        {
            // A .local name isn't in DNS: the system resolver can't vouch for it, so it isn't asked.
            var until = local.Expires.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            notes = [.. notes,
                new(local.Expires - DateTimeOffset.UtcNow < LocalCertificate.ExpiryWarning, $"Local HTTPS {local.HostName} (experimental): this PC's own certificate, valid until {until}; each iPhone installs and trusts it once"),
                new(false, $"Fingerprint {local.Fingerprint}"),
                endpoint.IsLoopback
                    ? new(false, "Name        not announced: this PC only")
                    : _localNameProblem is { } nameProblem
                        ? new(true, $"Name        {nameProblem}")
                        : new(false, $"Name        {local.HostName} is answered on this network (mDNS), whatever this PC's address")];
        }
        else if (_tls is not null && _dnsKeeper is not null)
        {
            // The keeper checks the name itself (and fixes it if needed), so its outcome replaces the plain check.
            _dnsFirst = await _dnsKeeper.SyncAsync(_stop.Token);
            notes = [.. notes, .. TlsAdvice.Describe(_tls.HostName, _tls.NotAfter, null, DateTimeOffset.UtcNow, null),
                new(_dnsFirst.Status is DnsSyncStatus.Failed or DnsSyncStatus.Skipped or DnsSyncStatus.Filtered, $"DNS         {_dnsFirst.Message}")];
        }
        else if (_tls is not null)
        {
            var resolved = endpoint.IsLoopback ? null : await _platform.ResolveName(_tls.HostName, _stop.Token);
            notes = [.. notes, .. TlsAdvice.Describe(_tls.HostName, _tls.NotAfter, endpoint.IsLoopback ? null : endpoint.Address, DateTimeOffset.UtcNow, resolved)];
        }

        if (_dnsNote is not null)
        {
            notes = [.. notes, _dnsNote];
        }

        notes = [.. notes, new(false, _tls is not null
            ? "Transfer    text both ways with paired phones, only when the phone asks; the clipboard is never read otherwise"
            : "Transfer    off: text transfer needs HTTPS (--tls-cert)")];

        notes = [.. notes, new(false, _tls is null || server.Photos is null
            ? _tls is null ? "Photos      off: photos from phones need HTTPS (--tls-cert)" : "Photos      off (--no-photos)"
            : $"Photos      from paired phones, only when the phone sends them; saved in {server.Photos.Access.Settings.Folder}")];

        notes = [.. notes, new(false, _tls is null || server.Send is null
            ? "Send        off: sending to the phone needs HTTPS (--tls-cert)"
            : _options.SendFiles.Count > 0
                ? $"Send        press S to send {_options.SendFiles.Count} file(s) (--send) to the phone; they wait until Companion is open on it"
                : "Send        to the phone only what you choose here (--send <file>, then S); nothing is ever sent on a phone's request")];

        notes = [.. notes, new(false, server.Push is null
            ? _tls is null ? "Notify      off: notifications need HTTPS (--tls-cert)" : "Notify      off (--no-notifications)"
            : _options.DryRun
                ? "Notify      dry run: notifications are written here, never sent to a push service"
                : "Notify      phones that turned notifications on hear when something waits for them (Web Push, encrypted; counts only, never names)")];

        notes = [.. notes, new(false, _tls is null
            ? "Profiles    off: the phone's action row needs HTTPS (--tls-cert)"
            : _options.DryRun
                ? "Profiles    dry run: press A to pretend VS Code, Chrome or Ableton Live is in front"
                : "Profiles    the phone's action row follows the app in front (VS Code, Chrome, Ableton Live); only which of these it is is sent, never window titles")];

        if (_options.KeyboardLab is { } lab)
        {
            notes = [.. notes, new(_tls is null, _tls is not null
                ? $"Lab         keyboard lab (S2): open {new Uri(server.BaseUri, "/?lab")} on the phone, layout test (S2b): {new Uri(server.BaseUri, "/?lab=layout")}; recordings are saved in {Path.GetFullPath(lab)}"
                : "Lab         keyboard lab recordings need HTTPS (--tls-cert); they can't be saved over this transport")];
        }

        notes = [.. notes, new(false, server.Devices.IsPersistent
            ? $"Trust       {server.Devices.Count} trusted device(s), kept encrypted for this Windows user in {server.Devices.StoreLocation}"
            : "Trust       in memory only (development transport): restarting the host means pairing again")];
        return notes;
    }

    // ---- Status

    /// <summary>
    /// The host as it is now. Also valid after <see cref="DisposeAsync"/> (a front end keeps the last status of
    /// a stopped host, and <see cref="StatusChanged"/> is raised once more at the very end): it reads nothing
    /// that stopping lets go of, the certificate least of all.
    /// </summary>
    public HostStatus GetStatus()
    {
        HostPhase phase;
        HostStartResult? failure;
        string? certificateName;
        DateTimeOffset? validFrom;
        DateTimeOffset? expires;
        lock (_gate)
        {
            phase = _phase;
            failure = _failure;
            certificateName = _certificateName;
            validFrom = _certificateValidFrom;
            expires = _certificateExpires;
        }

        var server = _server;
        var endpoint = _endpoint;
        var connected = server?.Sessions.Active?.Device?.Name;
        return new HostStatus(
            phase,
            failure?.Failure,
            failure?.Message,
            server?.BaseUri,
            certificateName,
            expires,
            endpoint?.IsLoopback ?? false,
            _approvedNetworkName,
            _networkNeedsApproval,
            _lanMonitor?.State,
            connected,
            server?.Devices.Count ?? 0,
            server?.Devices.IsSuspended ?? false,
            _options.DryRun,
            _managed is { } managed ? managed.Describe(validFrom, expires)
                : _localInfo is { } local ? new HttpsHealth(local.HostName, expires, Managed: false, Problem: _localNameProblem, Local: local)
                : certificateName is not null ? new HttpsHealth(certificateName, expires, Managed: false)
                : null,
            _networkUnidentified,
            ScreenPreviewEnabled: _options.ScreenAccess?.Enabled == true && server?.ScreenPreview is not null,
            ScreenViewer: server?.ScreenPreview?.Viewer);
    }

    // ---- Pairing (the owner decides every request; nothing here approves one)

    /// <summary>Shows a new single-use code (QR link and typed code), replacing the previous one.</summary>
    public PairingCodeProblem NewPairingCode(out PairingCode? code)
    {
        code = null;
        var server = RequireServer();
        if (!server.TryIssuePairingTicket(out var ticket))
        {
            return server.Devices.IsSuspended ? PairingCodeProblem.Paused : PairingCodeProblem.DeviceLimit;
        }

        code = new PairingCode(server.PairingUri(ticket), ticket.DisplayCode, ticket.ExpiresAt);
        return PairingCodeProblem.None;
    }

    /// <summary>Requests waiting for the owner's decision, oldest first.</summary>
    public IReadOnlyList<PairingAttempt> PendingPairings => _server?.Pairing.PendingAttempts ?? [];

    /// <summary>Approves a request of this host. False when it was already decided (timed out, cancelled) or isn't this host's.</summary>
    public bool Approve(PairingAttempt attempt) => Owns(attempt) && attempt.Approve();

    public bool Deny(PairingAttempt attempt) => Owns(attempt) && attempt.Deny();

    private bool Owns(PairingAttempt attempt) => _server?.Pairing.PendingAttempts.Contains(attempt) == true;

    // ---- Trusted devices

    public IReadOnlyList<TrustedDevice> ListDevices() => _server?.Devices.List() ?? [];

    /// <summary>M2.4, console host: queues the <c>--send</c> files for the phone; null when this host sends nothing (no HTTPS).</summary>
    public OutboxAddResult? QueueSendFiles() =>
        _server?.Send is { } send && _options.SendFiles.Count > 0 ? send.Outbox.Add(_options.SendFiles) : null;

    /// <summary>
    /// M2.4: whether the phone is connected and taking what is sent (for the owner's words); not while Companion is only
    /// connected in the background (M2.6).
    /// </summary>
    public bool PhoneTakesFiles => _server?.Send?.IsTaken == true;

    /// <summary>M2.4: notifications can go from this host now.</summary>
    public bool CanNotify => _server?.Push is not null;

    /// <summary>M2.4: the names of the paired devices with notifications on.</summary>
    public IReadOnlyList<string> NotifiedDevices =>
        _server is { Push: { } push } server
            ? [.. push.SubscribedDevices.Select(id => server.Devices.List().FirstOrDefault(d => d.DeviceId == id)?.Name).OfType<string>()]
            : [];

    public string? ActiveDeviceId => _server?.Sessions.Active?.Device?.DeviceId;

    public string? DeviceStoreLocation => _server?.Devices.StoreLocation;

    public int DeviceCapacity => _server?.Devices.Capacity ?? 0;

    /// <summary>Revokes one device (and disconnects it). Report it as done only if the result is saved (SEC-1).</summary>
    public RevocationResult Revoke(string deviceId)
    {
        var result = RequireServer().RevokeDevice(deviceId);
        RaiseStatus();
        return result;
    }

    public RevocationResult RevokeAll()
    {
        var result = RequireServer().RevokeAllDevices();
        RaiseStatus();
        return result;
    }

    /// <summary>A revocation couldn't be made durable: quitting now would let the revoked device back after a restart.</summary>
    public bool RevocationNotDurable => _server?.Devices.RevocationNotDurable == true;

    // ---- Networks

    /// <summary>The networks the owner allowed (M1.9: listed in Settings).</summary>
    public IReadOnlyList<ApprovedNetwork> ListNetworks()
    {
        _approvals ??= new ApprovedNetworks(_platform.ApprovedNetworkStore(_options.StateDirectory), TimeProvider.System);
        return _approvals.List();
    }

    /// <summary>The network this host's LAN endpoint is on, when Windows identified it (null on this PC only).</summary>
    public Guid? CurrentNetworkId => _profile is { NetworkId: var id } && id != Guid.Empty ? id : null;

    /// <summary>Forgets one allowed network; if it is the one in use, LAN access closes at once (phones are disconnected).</summary>
    public bool ForgetNetwork(Guid networkId, out string? error)
    {
        _approvals ??= new ApprovedNetworks(_platform.ApprovedNetworkStore(_options.StateDirectory), TimeProvider.System);
        var forgotten = _approvals.Forget(networkId, out error);
        _lanMonitor?.Check();
        RaiseStatus();
        return forgotten;
    }

    /// <summary>Forgets every approved network; LAN access closes until a restart approves one again.</summary>
    public int ForgetNetworks(out string? error)
    {
        _approvals ??= new ApprovedNetworks(_platform.ApprovedNetworkStore(_options.StateDirectory), TimeProvider.System);
        var count = _approvals.ForgetAll(out error);
        _lanMonitor?.Check();
        RaiseStatus();
        return count;
    }

    /// <summary>Re-checks the network now (after resume from sleep, or a network change).</summary>
    public void CheckNetwork()
    {
        _lanMonitor?.Check();
        _dnsKeeper?.Trigger();
    }

    // ---- Lifecycle

    /// <summary>Stops the server; <see cref="WaitForShutdownAsync"/> completes once it has.</summary>
    public void RequestStop() => _server?.RequestStop();

    public Task WaitForShutdownAsync() => _server?.WaitForShutdownAsync() ?? Task.CompletedTask;

    /// <summary>Stops everything: sessions close, every held button and modifier is released, the stores and certificate are let go.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await _stop.CancelAsync();
        if (_renewalTimer is not null)
        {
            await _renewalTimer.DisposeAsync();
        }

        // The certificate link stops working with the host. Under its gate, so a download being opened right now is
        // either never kept or closed here.
        await _downloadGate.WaitAsync();
        try
        {
            await CloseDownloadCoreAsync();
        }
        finally
        {
            _downloadGate.Release();
        }

        if (_server is { } server)
        {
            server.Input.ReleaseAll();
            await server.DisposeAsync();
        }

        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            _owned[i].Dispose();
        }

        _tls?.Dispose();
        foreach (var retired in _retired)
        {
            retired.Dispose();
        }
        _stop.Dispose();
        lock (_gate)
        {
            if (_phase is HostPhase.Running or HostPhase.Starting)
            {
                _phase = HostPhase.Stopped;
            }
        }

        RaiseStatus();
    }

    private CompanionServer RequireServer() => _server ?? throw new InvalidOperationException("The host isn't running.");

    private T Own<T>(T disposable)
        where T : IDisposable
    {
        _owned.Add(disposable);
        return disposable;
    }

    private void Raise(NoticeLevel level, string text) => Notice?.Invoke(new HostNotice(level, text));

    private void RaiseStatus() => StatusChanged?.Invoke();

    /// <summary>The system resolver's IPv4 answer for a name, or null when the lookup fails or takes over 3 s.</summary>
    internal static async Task<IReadOnlyList<IPAddress>?> ResolveIPv4Async(string name, CancellationToken cancellationToken)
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
}
