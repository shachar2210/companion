using System.Diagnostics;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows.Forms;
using Companion.Core;
using Companion.Core.Buttons;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Core.Power;
using Companion.Core.Screen;
using Companion.Host;
using Companion.Host.Https;
using Companion.Host.LocalHttps;
using Companion.Windows.Networking;
using Companion.Windows.Shell;
using Companion.Windows.Storage;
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

    // M2.1: the owner's Screen Preview switch, one for the app's lifetime, so a host restart keeps it as it is.
    private readonly ScreenAccess _screenAccess;

    // M2.3: the owner's photo settings, likewise one for the app's lifetime; the folder they default to.
    private readonly PhotoAccess _photoAccess;
    private readonly string _defaultPhotoFolder;

    // M2.4: what the owner sends to the iPhone, one outbox for the app's lifetime (a host restart keeps what waits); the
    // Send to entry in Explorer; and the hand-over from a Companion.exe that Send to started while this one runs.
    private readonly Outbox _outbox = new();

    // M2.5: the owner's buttons (encrypted in the state folder), the Now Playing and power switches, one each for the app's
    // lifetime, so a host restart keeps them; and the shell's icons for the Buttons page.
    private readonly ButtonBoard _buttons;
    private readonly OwnerSwitch _nowPlaying;
    private readonly OwnerSwitch _power;
    private readonly ShellIcons _shellIcons = new();
    private readonly SendToShortcut _sendTo = new(SendToShortcut.DefaultFolder);
    private readonly SendToHandoff? _handoff;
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

    // What a click on the balloon showing now does (M2.3: open the photos' folder); null opens the window.
    private Action? _balloonClick;

    public TrayApplication(DesktopLaunch launch, string instanceName = SingleInstance.DefaultName)
    {
        _launch = launch;
        _exePath = Environment.ProcessPath ?? Application.ExecutablePath;
        _stateDirectory = launch.Overrides?.StateDirectory is not null ? launch.Overrides.ResolvedStateDirectory : DesktopSettings.DefaultStateDirectory;
        _errors = new ErrorLog(Path.Combine(_stateDirectory, "desktop-errors.log"));
        _settings = DesktopSettings.Load(_stateDirectory, out var settingsProblem);
        _screenAccess = new ScreenAccess(_settings.ScreenPreview);

        // A copy started with its own state folder (a test copy) keeps its photos there too, never in the owner's Pictures.
        _defaultPhotoFolder = launch.Overrides?.PhotosDirectory is { } photos ? Path.GetFullPath(photos)
            : launch.Overrides?.StateDirectory is not null ? Path.Combine(_stateDirectory, "Photos")
            : PhotoSettings.DefaultFolder;
        _photoAccess = new PhotoAccess(DesktopPhotos.ToSettings(_settings.Photos, _defaultPhotoFolder));
        _outbox.NotifyPhone = _settings.Send?.Notify ?? true;
        _outbox.Changed += () => Post(() => _window?.OnOutboxChanged());
        _buttons = new ButtonBoard(new DpapiButtonStore(_stateDirectory));
        _nowPlaying = new OwnerSwitch(_settings.NowPlaying ?? true);
        _power = new OwnerSwitch(_settings.Power ?? true);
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

        _controller = new HostController(CurrentOptions, AskAboutNetworkAsync);
        _controller.Changed += () => Post(UpdateStatus);
        _controller.RuntimeCreated += Subscribe;
        _controller.Faulted += ReportError; // An unexpected error in a start, also one nobody asked for (a network change).

        var menu = new ContextMenuStrip { Renderer = Theme.MenuRenderer(), BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Body };
        var pair = new ToolStripMenuItem("Pair a new phone…", null, (_, _) => OpenWindow(PageKind.Pair));
        var open = new ToolStripMenuItem("Open Companion", null, (_, _) => OpenWindow(PageKind.Overview)) { Font = Theme.Strong };
        var send = new ToolStripMenuItem("Send to iPhone…", null, (_, _) => SendFromMenu());
        var quit = new ToolStripMenuItem("Quit Companion", null, (_, _) => Quit());
        _setupItem.Click += (_, _) => OpenWindow(PageKind.Overview);
        _allowItem.Click += (_, _) => AllowNetwork();
        _retryItem.Click += (_, _) => Retry();
        menu.Items.AddRange([_statusItem, _phoneItem, new ToolStripSeparator(), open, send, _setupItem, pair, _allowItem, _retryItem, new ToolStripSeparator(), quit]);
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = Theme.Text;
        }

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenWindow(PageKind.Overview);
        _tray.BalloonTipClicked += (_, _) =>
        {
            var click = _balloonClick;
            _balloonClick = null;
            if (click is not null)
            {
                click();
            }
            else
            {
                OpenWindow(PageKind.Overview);
            }
        };
        _tray.BalloonTipClosed += (_, _) => _balloonClick = null;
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
        Post(ScheduleUpdateChecks);

        // M2.4: files from Explorer's Send to: those this launch came with, and those later launches hand over.
        _handoff = SendToHandoff.Listen(instanceName, paths => Post(() => SendFromElsewhere(paths)), note => Post(() => OnOtherLaunch(note)));
        if (launch.SendPaths is { Count: > 0 } sendPaths)
        {
            Post(() => SendFromElsewhere(sendPaths));
        }
    }

    /// <summary>A second launch of Companion asked this one to show itself (any thread).</summary>
    public void ShowFromOtherLaunch() => Post(() => OpenWindow(PageKind.Overview));

    // ---- Installing and updates (M2.5)

    private readonly AppInstaller _installer = AppInstaller.ForUser;
    private LaunchNote? _newerCopy;
    private UpdateOffer? _onlineUpdate;
    private readonly HashSet<OfferKind> _dismissed = [];
    private System.Windows.Forms.Timer? _updateTimer;

    /// <summary>A copy that isn't installed (and isn't a test copy) offers to install itself.</summary>
    private bool InstallOffered => _launch.Overrides is null && !_installer.IsInstalledCopy(_exePath);

    /// <summary>Another Companion.exe was started: a newer one is offered as an update; Windows' uninstall makes this one quit.</summary>
    private void OnOtherLaunch(LaunchNote note)
    {
        if (note.Uninstalling)
        {
            Log(Tone.Warning, "Companion is being uninstalled: this copy quits.");
            ExitThread();
            return;
        }

        if (_launch.Overrides is null && VersionOrder.Compare(note.Version, Version) > 0
            && !string.Equals(Path.GetFullPath(note.Executable), Path.GetFullPath(_exePath), StringComparison.OrdinalIgnoreCase))
        {
            _newerCopy = note;
            _dismissed.Remove(OfferKind.UpdateFromLaunch);
            Log(Tone.Neutral, $"Companion {note.Version} was started. Update to it on the Overview.");
            _window?.ShowStatus();
        }
    }

    public IReadOnlyList<DesktopOffer> Offers
    {
        get
        {
            var offers = new List<DesktopOffer>();
            if (JustInstalled && !_dismissed.Contains(OfferKind.Installed))
            {
                offers.Add(InstalledNote(Version));
            }

            if (_newerCopy is { } newer && !_dismissed.Contains(OfferKind.UpdateFromLaunch))
            {
                offers.Add(new(OfferKind.UpdateFromLaunch, $"Update to Companion {newer.Version}",
                    "You started a newer Companion. This one closes, the new one installs itself in Programs › Companion and starts. Settings and pairings stay.",
                    "Update now"));
            }
            else if (_onlineUpdate is { } online && !_dismissed.Contains(OfferKind.UpdateOnline))
            {
                offers.Add(new(OfferKind.UpdateOnline, $"Companion {online.Version} is out",
                    "Download it from GitHub, then start the new Companion.exe: it offers to update this one.",
                    "See what's new"));
            }
            else if (InstallOffered && !_dismissed.Contains(OfferKind.Install))
            {
                offers.Add(new(OfferKind.Install, "Install Companion on this PC",
                    "It runs from a downloaded folder now. Installed, it has a Start menu entry, shows in Settings › Apps (to uninstall), and updates in one place. Settings and pairings stay."
                        + UnzippedNote(InstallFolder),
                    "Install"));
            }

            return offers;
        }
    }

    /// <summary>The copy that installed or updated this one started it (<c>--installed</c>), and this is the installed copy.</summary>
    private bool JustInstalled => _launch.Installed && _launch.Overrides is null && InstalledFolder is not null;

    /// <summary>The card after an install or update (the owner, 2026-12-27: a notification said only that Companion runs).</summary>
    internal static DesktopOffer InstalledNote(string version) => new(OfferKind.Installed, $"Companion {version.Split(' ')[0]} is installed",
        "From now on, open it from the Start menu; Windows' Settings\u00A0› Apps can uninstall it. Your settings and pairings came along, and you can delete the folder you installed it from.",
        "OK");

    /// <summary>What the install folder holds, read once (the Overview asks often) and again after an install attempt.</summary>
    private (InstallFolderKind Kind, string? Version) InstallFolder => _installFolder ??= _installer.Existing();

    private (InstallFolderKind Kind, string? Version)? _installFolder;

    /// <summary>The Install card says first that a Companion the owner unzipped in Programs › Companion goes to the Recycle Bin.</summary>
    internal static string UnzippedNote((InstallFolderKind Kind, string? Version) existing) => existing.Kind == InstallFolderKind.Unzipped
        ? $" The {(existing.Version is { } version ? $"Companion {version}" : "older Companion")} you unzipped in Programs › Companion goes to the Recycle Bin."
        : string.Empty;

    public void DismissOffer(DesktopOffer offer)
    {
        _dismissed.Add(offer.Kind);
        _window?.ShowStatus();
    }

    public string? AcceptOffer(DesktopOffer offer)
    {
        switch (offer.Kind)
        {
            case OfferKind.UpdateFromLaunch when _newerCopy is { } newer:
                // The newer copy installs itself once this one has quit; Start with Windows and Send to follow it.
                Foreground.Start(new ProcessStartInfo(newer.Executable, $"{DesktopLaunch.InstallFlag} {DesktopLaunch.WaitForFlag} {Environment.ProcessId}") { UseShellExecute = false });
                Log(Tone.Neutral, $"Updating to Companion {newer.Version}.");
                ExitThread();
                return null;
            case OfferKind.UpdateOnline when _onlineUpdate is { } online:
                OpenWebPage(online.Page);
                return null;
            case OfferKind.Install:
                return InstallNow();
            default:
                return null;
        }
    }

    /// <summary>Installs this copy, moves Start with Windows and Send to over, and starts the installed one in its place.</summary>
    private string? InstallNow()
    {
        _installFolder = null;
        if (_installer.Install(AppContext.BaseDirectory, Version) is { } problem)
        {
            Log(Tone.Warning, $"Install: {problem}");
            return problem;
        }

        Installing.FollowInstalledCopy(_installer.Paths.Executable);
        Log(Tone.Good, $"Installed in {_installer.Paths.Folder}, with a Start menu entry. Starting the installed Companion.");
        Foreground.Start(new ProcessStartInfo(_installer.Paths.Executable, $"{DesktopLaunch.InstalledFlag} {DesktopLaunch.WaitForFlag} {Environment.ProcessId}") { UseShellExecute = false });
        ExitThread();
        return null;
    }

    public string? InstalledFolder => _installer.IsInstalledCopy(_exePath) ? _installer.Paths.Folder : null;

    public bool CanInstall => InstallOffered;

    public string? InstallHere() => InstallNow();

    /// <summary>Settings › Advanced › Uninstall: the same as Windows' Settings › Apps (it asks first).</summary>
    public void Uninstall()
    {
        if (InstalledFolder is null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo(_exePath, DesktopLaunch.UninstallFlag) { UseShellExecute = false })?.Dispose();
    }

    public bool UpdateChecks => _settings.UpdateCheck == true;

    public void SetUpdateChecks(bool on)
    {
        if (on == UpdateChecks)
        {
            return;
        }

        _settings = _settings with { UpdateCheck = on };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Updates: {problem}; the choice holds until Companion quits.");
        }

        Log(Tone.Neutral, on
            ? "Updates: Companion asks GitHub once a day whether a newer version is out."
            : "Updates: off. Companion doesn't ask GitHub about new versions.");
        ScheduleUpdateChecks();
    }

    /// <summary>While the owner wants them: a check a minute after start, then once a day; none at all otherwise.</summary>
    private void ScheduleUpdateChecks()
    {
        _updateTimer?.Dispose();
        _updateTimer = null;
        if (!UpdateChecks || _launch.Overrides is not null)
        {
            _onlineUpdate = null;
            return;
        }

        _updateTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer!.Interval = (int)UpdateCheck.Every.TotalMilliseconds;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                if (await UpdateCheck.CheckAsync(_http.Value, Version, timeout.Token) is { } offer && offer.Version != _onlineUpdate?.Version)
                {
                    _onlineUpdate = offer;
                    _dismissed.Remove(OfferKind.UpdateOnline);
                    Log(Tone.Neutral, $"Updates: Companion {offer.Version} is out.");
                    _window?.ShowStatus();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                // Offline or GitHub didn't answer: the next check is in a day.
            }
        };
        _updateTimer.Start();
    }

    // ---- Launch and the host lifecycle

    private async Task LaunchAsync()
    {
        if (JustInstalled)
        {
            Log(Tone.Good, $"Installed: Companion {Version.Split(' ')[0]} runs from Programs › Companion now, with a Start menu entry.");
        }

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

        // The owner started Companion (the Start menu, its file, an install or an update): its window opens at once and says
        // "Starting…" until the host is up (the owner, 2026-12-27: only a notification said it was running). Started with
        // Windows (--background) it waits in the notification area.
        if (!_launch.Background)
        {
            OpenWindow(PageKind.Overview);
        }

        await StartAsync(mayAsk: !_launch.Background, firstStart: true);
    }

    private async Task StartAsync(bool mayAsk, bool firstStart = false)
    {
        var result = await _controller.StartAsync(mayAsk);

        // The window the owner's own start opened says what happened; a notification would only repeat it.
        var windowSays = firstStart && !_launch.Background && _window is { Visible: true };
        if (!result.IsStarted)
        {
            // An unexpected error was reported already (the controller's Faulted: the log file, Activity, a balloon).
            if (result.Error is null)
            {
                Log(Tone.Bad, result.Message ?? "Companion couldn't start.");
                if (!windowSays)
                {
                    Balloon(TrayPresenter.FailureLine(result.Failure), TrayPresenter.Recovery(result.Failure), ToolTipIcon.Error);
                }
            }

            return;
        }

        // Nothing paired yet: the one thing to do is pair (unless the owner went to another page meanwhile).
        if (windowSays && Devices.Count == 0 && _window is { InSetup: false, CurrentPage: PageKind.Overview })
        {
            OpenWindow(PageKind.Pair);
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
        runtime.CertificateDownloaded += () => Post(() => _window?.OnCertificateDownloaded()); // Activity has the runtime's own line.
        runtime.PhotosReceived += report => Post(() => OnPhotosReceived(report));
        runtime.SentToPhone += report => Post(() => OnSentToPhone(report));
        runtime.PowerChanged += () => Post(OnPowerChanged);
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
        return new SetupFacts(network.Approved, CertificateReady(), status.Phase == HostPhase.Running && !status.LoopbackOnly, Devices.Count, _settings.Method);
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

    /// <param name="onClick">What a click on it does; null opens the window.</param>
    private void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        if (_quitting)
        {
            return;
        }

        _balloonClick = onClick;
        _tray.ShowBalloonTip(5000, title, text, icon);
    }

    /// <summary>
    /// M2.3: a send of photos ended. Activity has the runtime's line; when nothing opened on the PC (the owner chose to only
    /// save them, or Windows couldn't show them), a notification says where they are, and a click opens that folder.
    /// </summary>
    private void OnPhotosReceived(PhotoBatchReport report)
    {
        if (report.Saved > 0 && report.Shown == PhotoProtocol.Shown.None)
        {
            var folder = _photoAccess.Settings.Folder;
            var from = report.DeviceName is { Length: > 0 } name ? $" from “{name}”" : string.Empty;
            var what = PhotoWords.What(report.Saved - report.Videos, report.Videos);
            Balloon(
                $"{char.ToUpperInvariant(what[0])}{what[1..]}{from}",
                $"Saved in {report.Folder}. Click to open the folder.",
                ToolTipIcon.Info,
                () => OpenPhotoFolderAt(folder));
        }
    }

    /// <summary>M2.4: things the owner sent reached the iPhone; with the window hidden (Send to from Explorer), a notification says so.</summary>
    private void OnSentToPhone(SendReport report)
    {
        if (_window is not { Visible: true } && report.Delivered > 0)
        {
            var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your iPhone";
            var what = SendService.ItemsWords(report.Photos, report.Videos, report.Files);
            Balloon("Sent to your iPhone", $"{char.ToUpperInvariant(what[0])}{what[1..]} reached {device}.", ToolTipIcon.Info);
        }
    }

    /// <summary>M2.4: files from Explorer's Send to (this launch or a later one): queued, and with the window hidden a notification says what happens.</summary>
    private void SendFromElsewhere(IReadOnlyList<string> paths)
    {
        var words = SendToPhone(paths);
        if (_window is not { Visible: true } && words.Length > 0)
        {
            Balloon("Send to iPhone", words, ToolTipIcon.Info);
        }
    }

    private void SendFromMenu()
    {
        if (ChooseFilesToSend(_window is { Visible: true } ? _window : null) is { Length: > 0 } words && _window is not { Visible: true })
        {
            Balloon("Send to iPhone", words, ToolTipIcon.Info);
        }
    }

    // ---- IDesktopHost: status

    public HostStatus Status => _controller.Status;

    public StartupState Startup => _startup.State(_exePath);

    public string? StartupOtherPath => _startup.RegisteredExecutable();

    public bool StartupChangeable => _launch.MayChangeStartup;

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
        if (!_launch.MayChangeStartup)
        {
            // The window shows the choice as unavailable; this is only a backstop.
            _window?.ShowStatus();
            return;
        }

        var problem = on ? _startup.Enable(_exePath) : _startup.Disable();
        if (problem is not null)
        {
            ThemedDialog.Inform(_window, "Start with Windows", problem);
        }

        Log(Tone.Neutral, on ? "Start with Windows: on." : "Start with Windows: off.");
        _window?.ShowStatus();
    }

    public bool ScreenPreview => _screenAccess.Enabled;

    public void SetScreenPreview(bool on)
    {
        if (on == _screenAccess.Enabled)
        {
            return;
        }

        _settings = _settings with { ScreenPreview = on };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Screen Preview: {problem}; the choice holds until Companion quits.");
        }

        // Takes effect at once: off stops a preview in progress, including a picture on its way.
        _screenAccess.Enabled = on;
        Log(Tone.Neutral, on
            ? "Screen Preview: on. A paired iPhone can now show this PC's screen when you open Screen Preview on it."
            : "Screen Preview: off. iPhones can't see this PC's screen.");
        UpdateStatus();
    }

    public PhotoSettings Photos => _photoAccess.Settings;

    public void SetPhotos(PhotoSettings photos)
    {
        var before = _photoAccess.Settings;
        if (photos == before)
        {
            return;
        }

        _settings = _settings with { Photos = DesktopPhotos.From(photos, _defaultPhotoFolder) };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Photos: {problem}; the choice holds until Companion quits.");
        }

        // Takes effect at once: off stops a photo on its way, and a connected iPhone hears it.
        _photoAccess.Settings = photos;
        Log(Tone.Neutral, PhotoSettingsWords.Changed(before, photos));
        UpdateStatus();
    }

    public string? ChoosePhotoFolder(IWin32Window owner)
    {
        var current = _photoAccess.Settings.Folder;
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where photos from your iPhone go",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? string.Empty,
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return null;
        }

        var folder = dialog.SelectedPath;
        if (PhotoSettingsWords.CheckWritable(folder) is { } problem)
        {
            return problem;
        }

        SetPhotos(_photoAccess.Settings with { Folder = folder });
        return string.Empty;
    }

    public void OpenPhotoFolder() => OpenPhotoFolderAt(_photoAccess.Settings.Folder);

    // ---- IDesktopHost: sending to the iPhone (M2.4)

    public IReadOnlyList<OutboxItem> Outbox => _outbox.Items;

    public bool PhoneTakesFiles => _controller.Runtime?.PhoneTakesFiles == true;

    public string SendToPhone(IReadOnlyList<string> paths)
    {
        var result = _outbox.Add(paths);
        var words = SendWords.Added(result, PhoneTakesFiles);
        if (words.Length > 0)
        {
            Log(result.Skipped > 0 ? Tone.Warning : Tone.Neutral, $"Send to iPhone: {words}");
        }

        return words;
    }

    public string? ChooseFilesToSend(IWin32Window? owner)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose what to send to your iPhone",
            Multiselect = true,
            CheckFileExists = true,
            DereferenceLinks = true,
            Filter = "All files|*.*|Photos and videos|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.gif;*.webp;*.mov;*.mp4;*.m4v",
        };
        return dialog.ShowDialog(owner) == DialogResult.OK && dialog.FileNames.Length > 0 ? SendToPhone(dialog.FileNames) : null;
    }

    public void CancelSend(int id) => _outbox.Cancel(id);

    public void CancelAllSends() => _outbox.CancelAll();

    public void ClearSent() => _outbox.ClearFinished();

    public SendToState SendToMenu => _sendTo.State(_exePath);

    public bool SendToMenuChangeable => _launch.MayChangeStartup;

    public string? SetSendToMenu(bool on)
    {
        if (!SendToMenuChangeable)
        {
            return "Only your installed Companion changes the Send to menu.";
        }

        try
        {
            _sendTo.Set(on, _exePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(Tone.Warning, $"Send to iPhone: Explorer's Send to menu couldn't be changed ({ex.GetType().Name}).");
            return "Windows didn't let Companion change the Send to menu.";
        }

        Log(Tone.Neutral, on
            ? "Send to iPhone: right-click files in File Explorer › Send to › iPhone (Companion). On Windows 11 it's under Show more options."
            : "Send to iPhone: removed from File Explorer's Send to menu.");
        _window?.ShowStatus();
        return null;
    }

    public bool NotifyPhone => _outbox.NotifyPhone;

    public void SetNotifyPhone(bool on)
    {
        if (_outbox.NotifyPhone == on)
        {
            return;
        }

        _outbox.NotifyPhone = on;
        _settings = _settings with { Send = new DesktopSend(on) };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Notifications: {problem}; the choice holds until Companion quits.");
        }

        Log(Tone.Neutral, on
            ? "Notifications: iPhones that turned them on hear when something waits for them."
            : "Notifications: off. Nothing is sent to iPhones' notifications.");
    }

    public bool CanNotify => _controller.Runtime?.CanNotify == true;

    public IReadOnlyList<string> NotifiedDevices => _controller.Runtime?.NotifiedDevices ?? [];

    private void OpenPhotoFolderAt(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log(Tone.Warning, $"Photos: the folder couldn't be created ({ex.GetType().Name}). Choose another one in Settings › Photos.");
            return;
        }

        MainWindow.OpenFolder(folder);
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

        if (_settings.Method == ConnectionMethod.Local)
        {
            return "This PC's local certificate doesn't renew by itself: make a new one in Settings › Connection, and install it on each iPhone again.";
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

    private HostRuntimeOptions CurrentOptions() => _launch.RuntimeOptions(_settings, _stateDirectory) with
    {
        ScreenAccess = _screenAccess,
        Photos = _launch.Overrides?.NoPhotos == true ? null : _photoAccess,
        Outbox = _outbox,
        Buttons = _buttons,
        MediaAccess = _launch.Overrides?.NoMedia == true ? null : _nowPlaying,
        PowerAccess = _launch.Overrides?.NoPower == true ? null : _power,
    };

    // ---- IDesktopHost: the owner's buttons, Now Playing and power (M2.5)

    public IReadOnlyList<ButtonDefinition> Buttons => _buttons.Buttons;

    public string? SaveButtons(IReadOnlyList<ButtonDefinition> buttons)
    {
        var before = _buttons.Buttons.Count;
        if (_buttons.Save(buttons) is { } problem)
        {
            return problem;
        }

        Log(Tone.Neutral, buttons.Count == before
            ? "Buttons: saved. Your iPhone shows them in Actions › Buttons."
            : $"Buttons: {(buttons.Count == 1 ? "1 button" : $"{buttons.Count} buttons")} for your iPhone, in Actions › Buttons.");
        return null;
    }

    public Image? ButtonIcon(Companion.Core.Buttons.ButtonKind kind, string path)
    {
        if (_shellIcons.PngBase64(kind, path) is not { } png)
        {
            return null;
        }

        // GDI+ reads a stream's picture lazily for as long as the bitmap lives: copy it, so the stream can go.
        using var stream = new MemoryStream(Convert.FromBase64String(png));
        using var decoded = new Bitmap(stream);
        return new Bitmap(decoded);
    }

    public string? ChooseButtonTarget(IWin32Window owner, Companion.Core.Buttons.ButtonKind kind)
    {
        if (kind == Companion.Core.Buttons.ButtonKind.Folder)
        {
            using var folders = new FolderBrowserDialog { Description = "The folder the button opens", UseDescriptionForTitle = true };
            return folders.ShowDialog(owner) == DialogResult.OK ? folders.SelectedPath : null;
        }

        using var files = new OpenFileDialog
        {
            Title = "The app or file the button opens",
            Filter = "Apps and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) is { Length: > 0 } start ? Path.Combine(start, "Programs") : string.Empty,
            DereferenceLinks = false, // A shortcut stays a shortcut: its own arguments and icon come with it.
        };
        return files.ShowDialog(owner) == DialogResult.OK ? files.FileName : null;
    }

    public bool NowPlaying => _nowPlaying.Enabled;

    public void SetNowPlaying(bool on)
    {
        if (on == _nowPlaying.Enabled)
        {
            return;
        }

        _settings = _settings with { NowPlaying = on };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Now Playing: {problem}; the choice holds until Companion quits.");
        }

        _nowPlaying.Enabled = on;
        Log(Tone.Neutral, on
            ? "Now Playing: on. Your iPhone shows what plays on this PC and can change its volume."
            : "Now Playing: off. iPhones can't see what plays here or change the volume (the media keys still work).");
    }

    public bool PowerFromPhone => _power.Enabled;

    public void SetPowerFromPhone(bool on)
    {
        if (on == _power.Enabled)
        {
            return;
        }

        _settings = _settings with { Power = on };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            Log(Tone.Warning, $"Power: {problem}; the choice holds until Companion quits.");
        }

        _power.Enabled = on;
        Log(Tone.Neutral, on
            ? "Power: on. Your iPhone can lock this PC, turn off the screen, put it to sleep, and restart or shut it down after a countdown."
            : "Power: off. iPhones can't lock, sleep, restart or shut down this PC.");
    }

    public PowerPending? PowerPending => _controller.Runtime?.PowerPending;

    public string CancelPower()
    {
        var error = _controller.Runtime?.CancelPower() ?? PowerProtocol.Errors.NotPending;
        return error switch
        {
            null => "Cancelled: this PC stays on.",
            PowerProtocol.Errors.NotPending => "Nothing to cancel any more.",
            _ => "Windows didn't cancel it. Save your work: it may still shut down.",
        };
    }

    /// <summary>M2.5: a phone's restart or shutdown started or ended: the window's card, and a balloon when it starts.</summary>
    private void OnPowerChanged()
    {
        if (PowerPending is { } pending && pending != _announcedPower)
        {
            _announcedPower = pending;
            Balloon(
                pending.Action == PowerAction.Restart ? "Restarting in 30 seconds" : "Shutting down in 30 seconds",
                "Your iPhone asked for it. Click to open Companion and cancel.",
                ToolTipIcon.Warning);
        }

        _window?.ShowStatus();
    }

    private PowerPending? _announcedPower;

    private ManagedHttpsOptions ManagedOptions(string hostName) =>
        new(ManagedHttpsOptions.DefaultDirectory(_stateDirectory), hostName)
        {
            CertificateAuthority = _launch.AcmeStaging ? AcmeClient.LetsEncryptStaging : AcmeClient.LetsEncrypt,
        };

    /// <summary>A certificate the host can use for the method in use: this PC's local one, Companion's own (saved), or files.</summary>
    private bool CertificateReady() => _settings.Method == ConnectionMethod.Local
        ? new LocalCertificate(LocalOptions()).Exists
        : _settings.UsesManagedHttps
            ? new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_stateDirectory)).HasCertificate
            : _settings.Https is null && File.Exists(_settings.CertificatePath) && File.Exists(_settings.KeyPath);

    private LocalHttpsOptions LocalOptions() => new(LocalHttpsOptions.DefaultDirectory(_stateDirectory));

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
            // The owner set up Trusted HTTPS (the setup, or Manage connection after confirming): it is now in use.
            _settings = _settings with { Https = DesktopSettings.ManagedHttps, HostName = hostName };
            if (_settings.Save(_stateDirectory) is { } problem)
            {
                Log(Tone.Bad, $"Settings: {problem}.");
            }

            Log(Tone.Good, $"HTTPS: {outcome.Message}");
            if (Install == InstallState.Ready)
            {
                Restart(); // From Settings: serve it now. In the first-run setup, its check step starts the host.
            }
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

    // ---- IDesktopHost: connection methods (M1.9)

    public ConnectionSetup Connection
    {
        get
        {
            var local = new LocalCertificate(LocalOptions());
            LocalTrustInfo? info = null;
            string? problem = null;
            if (local.Exists)
            {
                info = local.Describe(out problem);
            }

            var trustedReady = _settings.Trusted == TrustedKind.Managed
                ? new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_stateDirectory)).HasCertificate
                : File.Exists(_settings.CertificatePath) && File.Exists(_settings.KeyPath);
            return new ConnectionSetup(_settings.Method, _settings.Trusted, trustedReady, _settings.Trusted == TrustedKind.Managed ? _settings.HostName : null, info, problem);
        }
    }

    public string? SwitchMethod(ConnectionMethod method)
    {
        if (method == _settings.Method)
        {
            return null;
        }

        var setup = Connection;
        if (method == ConnectionMethod.Local && !setup.LocalReady)
        {
            return setup.LocalProblem is { } problem ? $"This PC's local certificate can't be used: {problem}." : "Make this PC's local certificate first.";
        }

        // During the first-run setup the owner may go back to Trusted HTTPS before it is set up: that's where it starts.
        if (method == ConnectionMethod.Trusted && !setup.TrustedReady && Install == InstallState.Ready)
        {
            return "Trusted HTTPS isn't set up on this PC yet.";
        }

        var switched = _settings.WithMethod(method);
        if (switched.Save(_stateDirectory) is { } saveProblem)
        {
            return $"Nothing changed: {saveProblem}.";
        }

        _settings = switched;
        Log(Tone.Neutral, method == ConnectionMethod.Local
            ? $"Connection: now Local HTTPS (experimental). iPhones use {setup.LocalAddress(_settings.Port)} and pair again there, after installing this PC's certificate."
            : "Connection: now Trusted HTTPS. iPhones paired with it connect as before.");

        // In the setup the check step starts the host; otherwise (or if one runs) a restart serves the new certificate.
        if (Install == InstallState.Ready || _controller.Runtime is not null)
        {
            Restart();
        }

        return null;
    }

    public string? MakeLocalCertificate(bool replace)
    {
        try
        {
            var made = new LocalCertificate(LocalOptions()).Create(Environment.MachineName, replace);
            Log(Tone.Good, replace
                ? $"Local HTTPS: made a new certificate for {made.HostName}. Install it on each iPhone again, and remove the old one there."
                : $"Local HTTPS: made this PC's certificate for {made.HostName}.");
            if (replace && _settings.Method == ConnectionMethod.Local && _controller.Runtime is not null)
            {
                Restart(); // Serve the new one; phones that don't trust it yet can't connect until they do.
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return $"The certificate couldn't be made: {ex.Message}";
        }
    }

    public async Task<CertificateDownloadResult> OpenCertificateDownloadAsync() =>
        _controller.Runtime is { } runtime
            ? await runtime.OpenCertificateDownloadAsync()
            : new CertificateDownloadResult(null, "Companion isn't running, so it can't offer the certificate. Choose Try again on the Overview.");

    public Task CloseCertificateDownloadAsync() => _controller.Runtime?.CloseCertificateDownloadAsync() ?? Task.CompletedTask;

    public string? SaveCertificateFile(IWin32Window owner)
    {
        var root = new LocalCertificate(LocalOptions()).RootCertificate(out var problem);
        if (root is null)
        {
            return $"There's no certificate to save: {problem}.";
        }

        using var dialog = new SaveFileDialog
        {
            Title = "Save this PC's certificate for your iPhone (public: no key in it)",
            FileName = "Companion.cer",
            Filter = "Certificate (*.cer)|*.cer",
            DefaultExt = "cer",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, root);
            Log(Tone.Neutral, "Local HTTPS: saved this PC's certificate as a file. Compare its fingerprint on the iPhone before trusting it.");
            return string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"It couldn't be saved there ({ex.GetType().Name}).";
        }
    }

    // ---- IDesktopHost: networks and technical details (M1.9)

    public IReadOnlyList<AllowedNetworkView> AllowedNetworks
    {
        get
        {
            var runtime = _controller.Runtime;
            var current = runtime?.CurrentNetworkId ?? DescribeNetwork().NetworkId;
            var networks = runtime?.ListNetworks() ?? HostRuntime.ListApprovedNetworks(CurrentOptions());
            return [.. networks.Select(n => new AllowedNetworkView(n.NetworkId, n.Name, n.ApprovedAt, n.NetworkId == current))];
        }
    }

    public string ForgetNetwork(Guid networkId)
    {
        string? error;
        var forgotten = _controller.Runtime is { } runtime
            ? runtime.ForgetNetwork(networkId, out error)
            : HostRuntime.ForgetApprovedNetwork(CurrentOptions(), networkId, out error);
        var text = error is not null ? $"Allowed networks: {error}."
            : forgotten ? "Forgot that network. Phones can't connect on it until you allow it again."
            : "That network wasn't on the list.";
        Log(Tone.Neutral, text);
        return text;
    }

    public IReadOnlyList<TechnicalDetail> TechnicalDetails
    {
        get
        {
            var status = Status;
            var runtime = _controller.Runtime;
            var details = new List<TechnicalDetail>
            {
                new("Version", Version),
                new("Address", status.BaseUri is { } uri ? uri.GetLeftPart(UriPartial.Authority) : "Not running"),
                new("Listening on", runtime?.Endpoint is { } endpoint
                    ? endpoint.IsLoopback ? "This PC only (127.0.0.1)" : $"{endpoint.Address} ({endpoint.InterfaceName}), port {_settings.Port}"
                    : "Not running"),
            };
            switch (_settings.Method)
            {
                case ConnectionMethod.Local:
                    details.Add(new("Certificate", $"Local HTTPS (experimental), kept encrypted in {LocalHttpsOptions.DefaultDirectory(_stateDirectory)}"));
                    if (Connection.Local is { } local)
                    {
                        details.Add(new("Fingerprint", local.Fingerprint));
                    }

                    break;
                case ConnectionMethod.Trusted when _settings.UsesManagedHttps:
                    details.Add(new("Certificate", $"Let's Encrypt for {_settings.HostName}, kept encrypted in {ManagedHttpsOptions.DefaultDirectory(_stateDirectory)}"));
                    break;
                default:
                    details.Add(new("Certificate", $"Your files: {_settings.CertificatePath} and {_settings.KeyPath}"));
                    break;
            }

            details.Add(new("Photos folder", _photoAccess.Settings.Folder));
            details.Add(new("Send to entry", _sendTo.Path));
            details.Add(new("Data folder", _stateDirectory));
            details.Add(new("Error log", Path.Combine(_stateDirectory, "desktop-errors.log")));
            return details;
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
        _handoff?.Dispose();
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
