using System.Drawing;
using System.Net.NetworkInformation;
using System.Windows.Forms;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;
using Microsoft.Win32;

namespace Companion.Desktop;

/// <summary>
/// The desktop app (M1.6): a notification-area icon with a short menu, a small window on demand, and the
/// shared host running behind them (<see cref="HostController"/> over <see cref="HostRuntime"/>). No console,
/// no main window by default. Every host event is marshalled to the UI thread; nothing here polls.
/// </summary>
internal sealed class TrayApplication : ApplicationContext, IWindowActions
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
    private readonly ToolStripMenuItem _allowItem = new("Allow phones on this network…") { Visible = false };
    private readonly ToolStripMenuItem _retryItem = new("Try again") { Visible = false };
    private readonly HostController _controller;
    private readonly ErrorLog _errors;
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
        _ui.CreateControl(); // A window handle on this thread: host events are posted to it.

        _controller = new HostController(() => _launch.RuntimeOptions(_settings, _stateDirectory), AskAboutNetworkAsync);
        _controller.Changed += () => Post(UpdateStatus);
        _controller.RuntimeCreated += Subscribe;

        var menu = new ContextMenuStrip();
        var pair = new ToolStripMenuItem("Pair a new device…", null, (_, _) => OpenWindow(pair: true));
        var open = new ToolStripMenuItem("Settings and devices…", null, (_, _) => OpenWindow(pair: false));
        var quit = new ToolStripMenuItem("Quit Companion", null, (_, _) => Quit());
        _allowItem.Click += (_, _) => AllowNetwork();
        _retryItem.Click += (_, _) => Retry();
        menu.Items.AddRange([_statusItem, _phoneItem, new ToolStripSeparator(), pair, _allowItem, _retryItem, open, new ToolStripSeparator(), quit]);
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenWindow(pair: false);
        _tray.BalloonTipClicked += (_, _) => OpenWindow(pair: false);
        UpdateStatus();
        _tray.Visible = true;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        Application.ApplicationExit += (_, _) => Shutdown();
        if (settingsProblem is not null)
        {
            Log($"Settings: {settingsProblem}.");
        }

        Post(() => _ = StartAsync(mayAsk: !_launch.Background, firstStart: true));
    }

    /// <summary>A second launch of Companion asked this one to show itself (any thread).</summary>
    public void ShowFromOtherLaunch() => Post(() => OpenWindow(pair: false));

    // ---- Host lifecycle

    private async Task StartAsync(bool mayAsk, bool firstStart = false)
    {
        var result = await _controller.StartAsync(mayAsk);
        if (!result.IsStarted)
        {
            Log(result.Message ?? "Companion couldn't start.");
            Balloon(TrayPresenter.FailureLine(result.Failure), TrayPresenter.Recovery(result.Failure), ToolTipIcon.Error);
            return;
        }

        if (firstStart && !_launch.Background)
        {
            if (_controller.Runtime?.ListDevices().Count == 0)
            {
                OpenWindow(pair: true); // Nothing paired yet: the one thing to do is pair.
            }
            else
            {
                Balloon("Companion is running", "It's in the notification area. Double-click its icon to pair a phone or manage devices.", ToolTipIcon.Info);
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
            var text = $"This PC is on the network \"{request.NetworkName}\" ({request.InterfaceName}), which you haven't allowed for Companion.\n\n" +
                       "Allow it only if it is your own trusted network (home, not a café or hotel). Windows recognizes it by its network ID, not its name.\n\n" +
                       $"Allow phones on \"{request.NetworkName}\" to pair with and control this PC?";
            var result = MessageBox.Show(_window is { Visible: true } ? _window : null, text, "Companion: allow this network?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            answer.TrySetResult(result == DialogResult.Yes);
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
                Post(() => Log(notice.Text.Trim()));
            }
        };
        runtime.PairingRequested += attempt => Post(() =>
        {
            OpenWindow(pair: false);
            _window!.OnPairingRequested(attempt);
            Balloon("Pairing request", $"\"{attempt.DeviceName}\" wants to pair. Approve or deny it in the Companion window.", ToolTipIcon.Info);
        });
        runtime.PairingDecided += (attempt, decision) => Post(() =>
        {
            Log(TrayPresenter.DescribeDecision(attempt, decision));
            _window?.OnPairingDecided(attempt, decision);
        });
        runtime.PairingRefused += (refusal, _) => Post(() =>
        {
            if (TrayPresenter.DescribeRefusal(refusal) is { } text)
            {
                Log(text);
                _window?.OnPairingMessage(text);
            }
        });
        runtime.PairingWithdrawn += () => Post(() => Log(TrayPresenter.DescribeRefusal(PairingRefusal.Withdrawn)!));
        runtime.SessionStarted += c => Post(() => Log($"Connected: \"{c.Device?.Name}\" from {c.RemoteAddress}."));
        runtime.SessionEnded += c => Post(() => Log($"Disconnected: \"{c.Device?.Name}\" ({c.EndReason}); its buttons and keys were released."));
        runtime.LanChanged += change => Post(() => Log(change.State switch
        {
            LanAccessState.Open => "Network verified again: phones on the LAN can connect.",
            LanAccessState.AddressGone => $"The PC's address changed ({change.Disconnected} phone(s) disconnected). Companion restarts on the new one once the network settles.",
            LanAccessState.NetworkNotApproved => $"The PC moved to a network you haven't allowed ({change.Disconnected} phone(s) disconnected). It reopens on an allowed network.",
            _ => $"Windows can't identify the network right now ({change.Disconnected} phone(s) disconnected).",
        }));
        runtime.DnsReported += report => Post(() => Log($"DNS: {report.Message}"));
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
        if (_shownLook != view.Look)
        {
            _tray.Icon = _icons[view.Look];
            _shownLook = view.Look;
        }

        _tray.Text = view.Tooltip;
        _statusItem.Text = view.StatusLine;
        _phoneItem.Text = view.PhoneLine;
        _allowItem.Visible = view.OfferAllowNetwork;
        _retryItem.Visible = view.OfferRetry;
        _window?.ShowStatus(status);
    }

    private void OpenWindow(bool pair)
    {
        if (_quitting)
        {
            return;
        }

        if (_window is null)
        {
            _window = new MainWindow(_controller, this, _windowIcon);
            _window.ShowStatus(_controller.Status);
            _window.ShowStartup(_startup.State(_exePath), _startup.RegisteredExecutable());
            foreach (var line in _pendingLog)
            {
                _window.AddActivity(line);
            }

            _pendingLog.Clear();
        }

        if (!_window.Visible)
        {
            _window.Show();
        }

        if (_window.WindowState == FormWindowState.Minimized)
        {
            _window.WindowState = FormWindowState.Normal;
        }

        _window.Activate();
        if (pair)
        {
            _window.ShowPairTab(newCode: true);
        }
    }

    private readonly List<string> _pendingLog = [];

    private void Log(string line)
    {
        if (_window is null)
        {
            _pendingLog.Add(line);
            if (_pendingLog.Count > 200)
            {
                _pendingLog.RemoveAt(0);
            }
        }
        else
        {
            _window.AddActivity(line);
        }
    }

    private void Balloon(string title, string text, ToolTipIcon icon)
    {
        if (_quitting)
        {
            return;
        }

        _tray.ShowBalloonTip(5000, title, text, icon);
    }

    // ---- Settings

    public void SetStartWithWindows(bool on)
    {
        var problem = on ? _startup.Enable(_exePath) : _startup.Disable();
        if (problem is not null)
        {
            MessageBox.Show(_window, problem, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Log(on ? "Start with Windows: on." : "Start with Windows: off.");
        _window?.ShowStartup(_startup.State(_exePath), _startup.RegisteredExecutable());
    }

    public void ChooseCertificate()
    {
        using var certificate = new OpenFileDialog
        {
            Title = "Choose the certificate (full chain, PEM)",
            Filter = "PEM certificate (*.pem;*.crt)|*.pem;*.crt|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(_settings.CertificatePath),
        };
        if (certificate.ShowDialog(_window) != DialogResult.OK)
        {
            return;
        }

        using var key = new OpenFileDialog
        {
            Title = "Choose its private key (PEM)",
            Filter = "PEM key (*.pem;*.key)|*.pem;*.key|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(certificate.FileName),
        };
        if (key.ShowDialog(_window) != DialogResult.OK)
        {
            return;
        }

        // Only the paths are saved; the key stays where it is and is never copied or shown.
        _settings = _settings with { CertificatePath = certificate.FileName, KeyPath = key.FileName };
        if (_settings.Save(_stateDirectory) is { } problem)
        {
            MessageBox.Show(_window, problem, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        Restart();
    }

    public void OpenCertificateFolder() => MainWindow.OpenFolder(Path.GetDirectoryName(_settings.CertificatePath) ?? DesktopSettings.DefaultCertificateFolder);

    // ---- Quitting

    private void Quit()
    {
        var runtime = _controller.Runtime;
        if (runtime?.RevocationNotDurable == true && MessageBox.Show(
                _window,
                $"A revocation isn't saved yet: after a restart the revoked device would be trusted again. Delete {runtime.DeviceStoreLocation} before starting Companion again.\n\nQuit anyway?",
                "Quit Companion",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        ExitThread(); // Runs Shutdown through ApplicationExit... and ends the message loop.
    }

    protected override void ExitThreadCore()
    {
        Shutdown();
        base.ExitThreadCore();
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

        // Stopped here, off the UI thread, so a session's last messages can still be answered; bounded.
        if (!Task.Run(async () => await _controller.DisposeAsync()).Wait(TimeSpan.FromSeconds(8)))
        {
            _controller.Runtime?.Server?.Input.ReleaseAll();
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
        }

        base.Dispose(disposing);
    }

    // ---- Errors

    /// <summary>Reports an unexpected error: the log file (type and message, no secrets), the Activity tab, and at most one balloon a minute.</summary>
    public void ReportError(Exception error)
    {
        _errors.Write(error);
        Post(() =>
        {
            Log($"Unexpected error: {error.GetType().Name}: {error.Message}");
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
                // Nowhere to write it; the Activity tab still shows it.
            }
        }
    }
}
