using System.Diagnostics;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows.Forms;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Host.Https;
using Companion.Windows.Networking;
using Microsoft.Win32;

namespace Companion.Desktop;

/// <summary>
/// The desktop app (M1.6, M1.7): a notification-area icon with a short menu, a window on demand (with the first-run
/// setup on a new PC), and the shared host behind them (<see cref="HostController"/> over <see cref="HostRuntime"/>).
/// No console. Every host event is marshalled to the UI thread; nothing here polls.
/// </summary>
internal sealed class TrayApplication : ApplicationContext, IDesktopHost
{
    private readonly DesktopLaunch _launch;
    private readonly string _stateDirectory;
    private readonly string _exePath;
    private readonly StartupRegistration _startup = new();
    private readonly Control _ui = new();
    private readonly TrayIcons _icons = new();
    private readonly Icon _windowIcon;
    private readonly NotifyIcon _tray = new();
    private readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _phoneItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _setupItem = new("Finish setting up Companion…") { Visible = false };
    private readonly ToolStripMenuItem _allowItem = new("Allow phones on this network…") { Visible = false };
    private readonly ToolStripMenuItem _retryItem = new("Try again") { Visible = false };
    private readonly HostController _controller;
    private readonly ErrorLog _errors;
    private readonly List<ActivityEntry> _activity = [];
    private readonly Lazy<HttpClient> _http;
    private DesktopSettings _settings;
    private MainWindow? _window;
    private TrayLook? _shownLook;
    private bool _quitting;
    private long _lastErrorBalloon;

    public TrayApplication(DesktopLaunch launch)
    {
        _launch = launch;
        _exePath = Environment.ProcessPath ?? Application.ExecutablePath;
        _stateDirectory = launch.Overrides?.StateDirectory is not null ? launch.Overrides.ResolvedStateDirectory : DesktopSettings.DefaultStateDirectory;
        _errors = new ErrorLog(Path.Combine(_stateDirectory, "desktop-errors.log"));
        _settings = DesktopSettings.Load(_stateDirectory, out var settingsProblem);
        _windowIcon = TrayIcons.LoadMark(new Size(32, 32));
        _http = new Lazy<HttpClient>(() =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Companion/{Version.Split(' ')[0]}");
            return http;
        });
        _ui.CreateControl(); // A window handle on this thread: host events are posted to it.

        Install = launch.Overrides is { TlsCertificate: not null } or { InsecureDevHttp: true }
            ? InstallState.Ready
            : SetupFlow.Classify(
                _settings,
                DesktopSettings.Exists(_stateDirectory),
                File.Exists(_settings.CertificatePath) && File.Exists(_settings.KeyPath),
                File.Exists(Path.Combine(_stateDirectory, "trusted-devices.dpapi")));

        _controller = new HostController(() => _launch.RuntimeOptions(_settings, _stateDirectory), AskAboutNetworkAsync);
        _controller.Changed += () => Post(UpdateStatus);
        _controller.RuntimeCreated += Subscribe;
        _controller.Faulted += ReportError; // An unexpected error in a start, also one nobody asked for (a network change).

        var menu = new ContextMenuStrip { Renderer = Theme.MenuRenderer(), BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Body };
        var pair = new ToolStripMenuItem("Pair a new phone…", null, (_, _) => OpenWindow(PageKind.Pair));
        var open = new ToolStripMenuItem("Open Companion", null, (_, _) => OpenWindow(PageKind.Overview)) { Font = Theme.Strong };
        var quit = new ToolStripMenuItem("Quit Companion", null, (_, _) => Quit());
        _setupItem.Click += (_, _) => OpenWindow(PageKind.Overview);
        _allowItem.Click += (_, _) => AllowNetwork();
        _retryItem.Click += (_, _) => Retry();
        menu.Items.AddRange([_statusItem, _phoneItem, new ToolStripSeparator(), open, _setupItem, pair, _allowItem, _retryItem, new ToolStripSeparator(), quit]);
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = Theme.Text;
        }

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenWindow(PageKind.Overview);
        _tray.BalloonTipClicked += (_, _) => OpenWindow(PageKind.Overview);
        UpdateStatus();
        _tray.Visible = true;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        Application.ApplicationExit += (_, _) => Shutdown();
        if (settingsProblem is not null)
        {
            Log(Tone.Warning, $"Settings: {settingsProblem}.");
        }

        Post(() => _ = LaunchAsync());
    }

    /// <summary>A second launch of Companion asked this one to show itself (any thread).</summary>
    public void ShowFromOtherLaunch() => Post(() => OpenWindow(PageKind.Overview));

    // ---- Launch and the host lifecycle

    private async Task LaunchAsync()
    {
        if (Install != InstallState.Ready)
        {
            // A new PC (or a setup that was interrupted): the setup decides when the host starts. With a certificate
            // already in place, the host starts now so the setup can go on with pairing.
            if (CertificateReady())
            {
                await _controller.StartAsync(mayAsk: false);
            }

            if (_launch.Background)
            {
                Balloon("Finish setting up Companion", "Click here to continue the setup.", ToolTipIcon.Info);
            }
            else
            {
                OpenWindow(PageKind.Overview);
            }

            return;
        }

        await StartAsync(mayAsk: !_launch.Background, firstStart: true);
    }

    private async Task StartAsync(bool mayAsk, bool firstStart = false)
    {
        var result = await _controller.StartAsync(mayAsk);
        if (!result.IsStarted)
        {
            // An unexpected error was reported already (the controller's Faulted: the log file, Activity, a balloon).
            if (result.Error is null)
            {
                Log(Tone.Bad, result.Message ?? "Companion couldn't start.");
                Balloon(TrayPresenter.FailureLine(result.Failure), TrayPresenter.Recovery(result.Failure), ToolTipIcon.Error);
            }

            return;
        }

        if (firstStart && !_launch.Background)
        {
            if (_controller.Runtime?.ListDevices().Count == 0)
            {
                OpenWindow(PageKind.Pair); // Nothing paired yet: the one thing to do is pair.
            }
            else
            {
                Balloon("Companion is running", "It's in the notification area. Double-click its icon to open it.", ToolTipIcon.Info);
            }
        }
    }

    public void Retry() => _ = StartAsync(mayAsk: true);

    public void Restart() => _ = StartAsync(mayAsk: true);

    /// <summary>The user asked to allow this network: restart, asking about it.</summary>
    public void AllowNetwork() => _ = StartAsync(mayAsk: true);

    /// <summary>Asks the owner whether phones on a new network may connect (on the UI thread, never on its own).</summary>
    private Task<bool> AskAboutNetworkAsync(NetworkApprovalRequest request, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            // A dialog that fails must still answer (no), or the host would wait in "Starting" for ever.
            using var _ = new AnswerOnExit(answer);
            var allowed = ThemedDialog.Confirm(
                _window is { Visible: true } ? _window : null,
                $"Allow phones on “{request.NetworkName}”?",
                $"This PC is on “{request.NetworkName}”, which you haven't allowed for Companion. Allow it only if it is your own home network, not a café, hotel or office. Windows recognizes it by its network ID, not its name.",
                "Allow",
                danger: false);
            answer.TrySetResult(allowed);
        });
        cancellationToken.Register(() => answer.TrySetResult(false));
        return answer.Task;
    }

    private void Subscribe(HostRuntime runtime)
    {
        runtime.Notice += notice =>
        {
            if (notice.Level != NoticeLevel.Diagnostic && !notice.Text.StartsWith("[dry-run]", StringComparison.Ordinal))
            {
                var tone = notice.Level switch
                {
                    NoticeLevel.Success => Tone.Good,
                    NoticeLevel.Warning => Tone.Warning,
                    NoticeLevel.Error => Tone.Bad,
                    _ => Tone.Neutral,
                };
                Post(() => Log(tone, notice.Text.Trim()));
            }
        };
        runtime.PairingRequested += attempt => Post(() =>
        {
            OpenWindow(null);
            _window!.OnPairingRequested(attempt);
            Balloon("Pairing request", $"“{attempt.DeviceName}” wants to pair. Approve or deny it in the Companion window.", ToolTipIcon.Info);
        });
        runtime.PairingDecided += (attempt, decision) => Post(() =>
        {
            Log(decision == PairingDecision.Approved ? Tone.Good : Tone.Neutral, TrayPresenter.DescribeDecision(attempt, decision));
            _window?.OnPairingDecided(attempt, decision);
        });
        runtime.PairingRefused += (refusal, _) => Post(() =>
        {
            if (TrayPresenter.DescribeRefusal(refusal) is { } text)
            {
                Log(Tone.Warning, text);
                _window?.OnPairingMessage(text);
            }
        });
        runtime.PairingWithdrawn += () => Post(() => Log(Tone.Warning, TrayPresenter.DescribeRefusal(PairingRefusal.Withdrawn)!));
        runtime.SessionStarted += c => Post(() =>
        {
            Log(Tone.Good, $"Connected: “{c.Device?.Name}” from {c.RemoteAddress}.");
            _window?.OnSessionStarted();
        });
        runtime.SessionEnded += c => Post(() => Log(Tone.Neutral, $"Disconnected: “{c.Device?.Name}” ({c.EndReason}); its buttons and keys were released."));
        runtime.LanChanged += change => Post(() => Log(change.State == LanAccessState.Open ? Tone.Good : Tone.Warning, change.State switch
        {
            LanAccessState.Open => "Network verified again: phones on the LAN can connect.",
            LanAccessState.AddressGone => $"The PC's address changed ({change.Disconnected} phone(s) disconnected). Companion restarts on the new one once the network settles.",
            LanAccessState.NetworkNotApproved => $"The PC moved to a network you haven't allowed ({change.Disconnected} phone(s) disconnected). It reopens on an allowed network.",
            _ => $"Windows can't identify the network right now ({change.Disconnected} phone(s) disconnected).",
        }));
        runtime.DnsReported += report => Post(() =>
        {
            LastDns = report;
            Log(report.Status is DnsSyncStatus.Failed or DnsSyncStatus.Filtered ? Tone.Warning : Tone.Neutral, $"DNS: {report.Message}");
            _window?.ShowStatus();
        });
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _controller.OnResume();
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => _controller.OnNetworkChanged();

    // ---- Tray and window

    private void UpdateStatus()
    {
        var status = _controller.Status;
        var view = TrayPresenter.Describe(status);
        if (Install != InstallState.Ready && status.Phase != HostPhase.Running)
        {
            view = view with { Look = TrayLook.Waiting, StatusLine = "Setup not finished", Tooltip = "Companion · Setup not finished", PhoneLine = "Phones can't connect yet", OfferRetry = false };
        }

        if (_shownLook != view.Look)
        {
            _tray.Icon = _icons[view.Look];
            _shownLook = view.Look;
        }

        _tray.Text = view.Tooltip;
        _statusItem.Text = view.StatusLine;
        _phoneItem.Text = view.PhoneLine;
        _setupItem.Visible = Install != InstallState.Ready;
        _allowItem.Visible = view.OfferAllowNetwork;
        _retryItem.Visible = view.OfferRetry && Install == InstallState.Ready;
        _window?.ShowStatus();
    }

    /// <param name="page">The page to show; null keeps the current one.</param>
    private void OpenWindow(PageKind? page)
    {
        if (_quitting)
        {
            return;
        }

        var created = _window is null;
        _window ??= new MainWindow(this, _windowIcon);
        if (!_window.Visible)
        {
            _window.Show();
        }

        if (_window.WindowState == FormWindowState.Minimized)
        {
            _window.WindowState = FormWindowState.Normal;
        }

        _window.Activate();
        if (Install != InstallState.Ready)
        {
            if (created || !_window.InSetup)
            {
                _window.ShowSetup(SetupFlow.ResumeAt(SetupFacts()));
            }
        }
        else if (page is { } kind)
        {
            _window.Navigate(kind);
        }
        else if (created)
        {
            _window.Navigate(PageKind.Overview);
        }

        _window.ShowStatus();
    }

    private SetupFacts SetupFacts()
    {
        var network = DescribeNetwork();
        var status = _controller.Status;
        return new SetupFacts(network.Approved, CertificateReady(), status.Phase == HostPhase.Running && !status.LoopbackOnly, Devices.Count);
    }

    private void Log(Tone tone, string line)
    {
        var entry = new ActivityEntry(DateTimeOffset.UtcNow, tone, line);
        _activity.Add(entry);
        if (_activity.Count > 200)
        {
            _activity.RemoveAt(0);
        }

        _window?.AddActivity(entry);
    }

    private void Balloon(string title, string text, ToolTipIcon icon)
    {
        if (_quitting)
        {
            return;
        }

        _tray.ShowBalloonTip(5000, title, text, icon);
    }

    // ---- IDesktopHost: status

    public HostStatus Status => _controller.Status;

    public StartupState Startup => _startup.State(_exePath);

    public string? StartupOtherPath => _startup.RegisteredExecutable();

    public string Version { get; } = ShortVersion(typeof(TrayApplication).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>"0.1.0-alpha.1+&lt;commit&gt;" as "0.1.0-alpha.1 (abc1234)".</summary>
    internal static string ShortVersion(string? informational) => informational?.Split('+') switch
    {
        [var version, var commit] when commit.Length >= 7 => $"{version} ({commit[..7]})",
        [var version, ..] => version,
        _ => "dev",
    };

    public IReadOnlyList<ActivityEntry> Activity => _activity;

    public InstallState Install { get; private set; }

    public DnsSyncReport? LastDns { get; private set; }

    // ---- IDesktopHost: pairing and devices

    public IReadOnlyList<TrustedDevice> Devices => _controller.Runtime?.ListDevices() ?? [];

    public string? ActiveDeviceId => _controller.Runtime?.ActiveDeviceId;

    public int DeviceCapacity => _controller.Runtime?.DeviceCapacity is { } capacity and > 0 ? capacity : 4;

    public IReadOnlyList<PairingAttempt> PendingPairings => _controller.Runtime?.PendingPairings ?? [];

    public PairingCodeProblem NewPairingCode(out PairingCode? code)
    {
        code = null;
        return _controller.Runtime?.NewPairingCode(out code) ?? PairingCodeProblem.Paused;
    }

    public bool Decide(PairingAttempt attempt, bool approve) =>
        _controller.Runtime is { } runtime && (approve ? runtime.Approve(attempt) : runtime.Deny(attempt));

    public (string Text, bool Serious)? Revoke(TrustedDevice device) =>
        _controller.Runtime is { } runtime ? Report(runtime.Revoke(device.DeviceId), $"“{device.Name}”", runtime) : null;

    public (string Text, bool Serious)? RevokeAll() =>
        _controller.Runtime is { } runtime ? Report(runtime.RevokeAll(), "all phones", runtime) : null;

    private (string Text, bool Serious) Report(RevocationResult result, string what, HostRuntime runtime)
    {
        var outcome = TrayPresenter.DescribeRevocation(result, what, runtime.DeviceStoreLocation);
        Log(outcome.Serious ? Tone.Bad : Tone.Neutral, outcome.Text);
        return outcome;
    }

    // ---- IDesktopHost: settings

    public void SetStartWithWindows(bool on)
    {
        var problem = on ? _startup.Enable(_exePath) : _startup.Disable();
        if (problem is not null)
        {
            ThemedDialog.Inform(_window, "Start with Windows", problem);
        }

        Log(Tone.Neutral, on ? "Start with Windows: on." : "Start with Windows: off.");
        _window?.ShowStatus();
    }

    public string ForgetNetworks()
    {
        if (_controller.Runtime is not { } runtime)
        {
            return "Companion isn't running; start it first.";
        }

        var count = runtime.ForgetNetworks(out var error);
        var text = error is null ? $"Forgot {count} allowed network(s). Choose Allow this network when you want phones to connect again." : $"Allowed networks: {error}.";
        Log(Tone.Neutral, text);
        return text;
    }

    public void OpenDataFolder() => MainWindow.OpenFolder(_stateDirectory);

    public void OpenCertificateFolder() => MainWindow.OpenFolder(Path.GetDirectoryName(_settings.CertificatePath) ?? DesktopSettings.DefaultCertificateFolder);

    public async Task<string> RenewCertificateAsync()
    {
        if (_controller.Runtime is { } runtime && await runtime.RenewCertificateAsync(userAsked: true, progress: null) is { } outcome)
        {
            return outcome.Result == RenewalResult.NotDue ? $"Nothing to do yet. {outcome.Message}" : outcome.Message;
        }

        if (!_settings.UsesManagedHttps)
        {
            return "This certificate is managed outside Companion; renew it there, then restart Companion.";
        }

        // Not running (e.g. the certificate expired while the PC was off): renew if it is due (the same rules as
        // when running: a valid certificate that isn't due is left alone), then start.
        var managed = new ManagedHttps(ManagedOptions(_settings.HostName!), _http.Value);
        TlsCertificate? current = null;
        try
        {
            current = managed.LoadCertificate();
        }
        catch (InvalidOperationException)
        {
            // Missing, damaged or expired: a new one is needed.
        }

        RenewalOutcome result;
        using (current)
        {
            result = await managed.RenewIfDueAsync(current, userAsked: true, null, CancellationToken.None);
        }

        result.Certificate?.Dispose();
        if (result.Result == RenewalResult.NotDue)
        {
            Restart();
            return $"The certificate is fine. {result.Message} Restarting Companion.";
        }
        if (result.Result == RenewalResult.Issued)
        {
            Restart();
        }

        Log(result.Result == RenewalResult.Issued ? Tone.Good : Tone.Warning, $"HTTPS: {result.Message}");
        return result.Message;
    }

    public string? ChooseCertificateFiles(IWin32Window owner)
    {
        using var certificate = new OpenFileDialog
        {
            Title = "Choose the certificate (full chain, PEM)",
            Filter = "PEM certificate (*.pem;*.crt)|*.pem;*.crt|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(_settings.CertificatePath),
        };
        if (certificate.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        using var key = new OpenFileDialog
        {
            Title = "Choose its private key (PEM)",
            Filter = "PEM key (*.pem;*.key)|*.pem;*.key|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(certificate.FileName),
        };
        if (key.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        // Checked before it is saved, so a wrong pair never replaces a working one. Only the paths are saved; the
        // key stays where it is and is never copied or shown.
        try
        {
            using var check = TlsCertificate.Load(certificate.FileName, key.FileName, DateTimeOffset.UtcNow);
        }
        catch (InvalidOperationException ex)
        {
            return $"These files can't be used: {ex.Message}";
        }

        _settings = _settings with { CertificatePath = certificate.FileName, KeyPath = key.FileName, Https = null, HostName = null };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            return problem;
        }

        Log(Tone.Neutral, "HTTPS: using the chosen certificate files.");
        if (Install == InstallState.Ready)
        {
            Restart();
        }

        return string.Empty;
    }

    // ---- IDesktopHost: first-run setup

    private HostRuntimeOptions CurrentOptions() => _launch.RuntimeOptions(_settings, _stateDirectory);

    private ManagedHttpsOptions ManagedOptions(string hostName) =>
        new(ManagedHttpsOptions.DefaultDirectory(_stateDirectory), hostName)
        {
            CertificateAuthority = _launch.AcmeStaging ? AcmeClient.LetsEncryptStaging : AcmeClient.LetsEncrypt,
        };

    /// <summary>A certificate the host can use: Companion's own (saved), or files chosen during the setup or before it.</summary>
    private bool CertificateReady() => _settings.UsesManagedHttps
        ? new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_stateDirectory)).HasCertificate
        : _settings.Https is null && File.Exists(_settings.CertificatePath) && File.Exists(_settings.KeyPath);

    public CurrentNetwork DescribeNetwork() => HostRuntime.DescribeNetwork(CurrentOptions());

    public string? AllowCurrentNetwork()
    {
        var problem = HostRuntime.ApproveCurrentNetwork(CurrentOptions());
        Log(problem is null ? Tone.Good : Tone.Warning, problem is null ? "Network allowed for Companion." : $"Network: {problem}");
        return problem;
    }

    public FirewallView DescribeFirewall()
    {
        var rules = Path.GetFileName(_exePath).Equals("Companion.exe", StringComparison.OrdinalIgnoreCase) ? FirewallProbe.TryGetRules(_exePath) : null;
        return FirewallWords.Describe(rules, DescribeNetwork().Profile);
    }

    public async Task<IReadOnlyList<Dynv6Zone>> ConnectDynv6Async(string token, CancellationToken cancellationToken)
    {
        var zones = await ManagedHttps.ListNamesAsync(_http.Value, token, cancellationToken);
        new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_stateDirectory)).SaveToken(token); // DPAPI, this Windows user.
        Log(Tone.Good, $"dynv6: connected ({zones.Count} name(s) available).");
        return zones;
    }

    public async Task<Dynv6Zone> CreateNameAsync(CancellationToken cancellationToken)
    {
        var token = new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_stateDirectory)).ReadToken(out var problem)
            ?? throw new DnsProviderException($"the dynv6 token can't be used ({problem})", permanent: true);
        var zone = await ManagedHttps.CreateNameAsync(_http.Value, token, cancellationToken);
        Log(Tone.Good, $"dynv6: created {zone.Name}.");
        return zone;
    }

    public Task<Uri?> TermsOfServiceAsync(CancellationToken cancellationToken) =>
        ManagedHttps.TermsOfServiceAsync(_http.Value, ManagedOptions("unused.dynv6.net").CertificateAuthority, cancellationToken);

    public async Task<RenewalOutcome> GetCertificateAsync(string hostName, IProgress<IssueStep> progress, CancellationToken cancellationToken)
    {
        var managed = new ManagedHttps(ManagedOptions(hostName), _http.Value);
        var outcome = await managed.IssueAsync(null, userAsked: true, progress, cancellationToken);
        outcome.Certificate?.Dispose(); // The host loads it from the store when it starts.
        if (outcome.Result == RenewalResult.Issued)
        {
            _settings = _settings with { Https = DesktopSettings.ManagedHttps, HostName = hostName };
            if (_settings.Save(_stateDirectory) is { } problem)
            {
                Log(Tone.Bad, $"Settings: {problem}.");
            }

            Log(Tone.Good, $"HTTPS: {outcome.Message}");
        }
        else
        {
            Log(Tone.Warning, $"HTTPS: {outcome.Message}");
        }

        return outcome;
    }

    public Task<HostStartResult> StartHostAsync() => _controller.StartAsync(mayAsk: false);

    public void BeginSetup()
    {
        if (_settings.Setup is not null)
        {
            return;
        }

        _settings = _settings with { Setup = new SetupProgress(false, DateTimeOffset.UtcNow) };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Bad, $"Settings: {problem}.");
        }

        Install = InstallState.SetupInProgress;
    }

    public void FinishSetup(bool startWithWindows)
    {
        _settings = _settings with { Setup = new SetupProgress(true, _settings.Setup?.Started ?? DateTimeOffset.UtcNow) };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Bad, $"Settings: {problem}.");
        }

        Install = InstallState.Ready;
        if (startWithWindows)
        {
            SetStartWithWindows(true);
        }

        Log(Tone.Good, "Setup finished.");
        UpdateStatus();
    }

    public void OpenWebPage(Uri page)
    {
        if (page.Scheme == Uri.UriSchemeHttps)
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    // ---- Quitting

    private void Quit()
    {
        var runtime = _controller.Runtime;
        if (runtime?.RevocationNotDurable == true && !ThemedDialog.Confirm(
                _window,
                "Quit Companion?",
                $"A revocation isn't saved yet: after a restart the revoked phone would be trusted again. Delete {runtime.DeviceStoreLocation} before starting Companion again.",
                "Quit anyway"))
        {
            return;
        }

        ExitThread(); // Runs Shutdown and ends the message loop.
    }

    /// <summary>
    /// Quit always quits: whatever goes wrong while stopping, the message loop ends. Before M1.8 an exception
    /// here left Companion.exe running without its icon or window, and it then answered every later launch
    /// (the single-instance hand-over) by doing nothing, until it was ended in Task Manager.
    /// </summary>
    protected override void ExitThreadCore()
    {
        try
        {
            Shutdown();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _errors.Write(ex);
        }
        finally
        {
            base.ExitThreadCore();
        }
    }

    /// <summary>Stops the host (phones disconnected, every held button and key released) and removes the icon.</summary>
    private void Shutdown()
    {
        if (_quitting)
        {
            return;
        }

        _quitting = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _tray.Visible = false;
        if (_window is not null)
        {
            _window.Quitting = true;
            _window.Close();
        }

        // Stopped here, off the UI thread, so a session's last messages can still be answered; bounded. The input
        // is looked up first: once the stop is under way the controller no longer has the runtime to ask, and a
        // stop that takes too long or fails part-way must still leave no button or key held.
        var input = _controller.Runtime?.Server?.Input;
        StopWithin(async () => await _controller.DisposeAsync(), TimeSpan.FromSeconds(8), () => input?.ReleaseAll(), _errors.Write);
    }

    /// <summary>
    /// Runs the host's stop off the calling (UI) thread and waits for it, at most <paramref name="limit"/>. A stop
    /// that takes too long or fails still gets <paramref name="releaseInput"/>, a failure is passed to
    /// <paramref name="report"/>, and nothing is thrown: quitting must always be able to finish.
    /// </summary>
    internal static void StopWithin(Func<Task> stop, TimeSpan limit, Action releaseInput, Action<Exception> report)
    {
        try
        {
            if (!Task.Run(stop).Wait(limit))
            {
                releaseInput();
            }
        }
        catch (AggregateException ex)
        {
            releaseInput();
            report(ex.GetBaseException());
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shutdown();
            _tray.Dispose();
            _icons.Dispose();
            _windowIcon.Dispose();
            _window?.Dispose();
            _ui.Dispose();
            if (_http.IsValueCreated)
            {
                _http.Value.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    // ---- Errors

    /// <summary>Reports an unexpected error: the log file (type and message, no secrets), Activity, and at most one balloon a minute.</summary>
    public void ReportError(Exception error)
    {
        _errors.Write(error);
        Post(() =>
        {
            Log(Tone.Bad, $"Unexpected error: {error.GetType().Name}: {error.Message}");
            var now = Environment.TickCount64;
            if (now - _lastErrorBalloon > 60_000)
            {
                _lastErrorBalloon = now;
                Balloon("Companion hit an error", "It keeps running. Details are under Activity, and in desktop-errors.log.", ToolTipIcon.Warning);
            }
        });
    }

    private void Post(Action action)
    {
        if (_ui.IsDisposed || !_ui.IsHandleCreated)
        {
            return;
        }

        try
        {
            _ui.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // The window handle is gone: quitting.
        }
    }
}

/// <summary>Answers a question "no" when the code asking it ends without an answer (an exception).</summary>
internal readonly struct AnswerOnExit(TaskCompletionSource<bool> answer) : IDisposable
{
    public void Dispose() => answer.TrySetResult(false);
}

/// <summary>
/// Unexpected errors, appended to a small file next to the app's other state (kept under 256 KB). Exception
/// type, message and stack only: Companion never puts secrets, typed text or transferred text in exceptions.
/// </summary>
internal sealed class ErrorLog(string path)
{
    private const long Limit = 256 * 1024;
    private readonly Lock _gate = new();

    public void Write(Exception error)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > Limit)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {error.GetType().FullName}: {error.Message}{Environment.NewLine}{error.StackTrace}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nowhere to write it; Activity still shows it.
            }
        }
    }
}
