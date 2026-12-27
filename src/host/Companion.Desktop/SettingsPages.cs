using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Photos;
using Companion.Host;
using Companion.Windows.Shell;

namespace Companion.Desktop;

/// <summary>
/// Settings (M1.7; simplified in M1.9; Screen Preview M2.1, Photos M2.3, Send to iPhone M2.4): General, Screen Preview, Photos, Send to iPhone, Connection, Network
/// and Advanced. Each section says in one line
/// whether all is well. Details, paths and certificate data appear only when the owner asks for them, or by
/// themselves when something needs the owner.
/// </summary>
internal sealed class SettingsPage : Page
{
    /// <summary>Under the Start with Windows box of a test copy (M1.9), which can't change it.</summary>
    public const string StartupLockedNote = "Not available in this test copy of Companion: your installed Companion keeps its own setting.";

    private readonly IDesktopHost _host;
    private readonly IWin32Window _owner;
    private readonly IDialogs _dialogs;
    private readonly INavigator _navigator;

    // General
    private readonly CheckBox _startWithWindows = new() { Text = "Start Companion when I sign in to Windows", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _startNote = Ui.Muted();

    // Screen Preview (M2.1)
    private readonly CheckBox _screenPreview = new() { Text = "Let paired iPhones see this PC's screen", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    private readonly DotLabel _screenNote = new() { Font = Theme.Small, ForeColor = Theme.Muted };

    // Photos (M2.3)
    private readonly CheckBox _photos = new() { Text = PhotoSettingsWords.Switch, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    private readonly RadioButton _photoOpen = Choice(PhotoSettingsWords.Open);
    private readonly RadioButton _photoShow = Choice(PhotoSettingsWords.ShowInFolder);
    private readonly RadioButton _photoSave = Choice(PhotoSettingsWords.Save);
    private readonly Label _photoFolder = Ui.Text();
    private readonly DotLabel _photoNote = new() { Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(0, 6, 0, 0) };

    // Send to iPhone (M2.4)
    private readonly CheckBox _sendToMenu = new() { Text = "Show “iPhone (Companion)” in File Explorer's Send to menu", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _sendToNote = Ui.Muted();
    private readonly CheckBox _notify = new() { Text = "Notify iPhones when something waits for them", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 4) };
    private readonly DotLabel _notifyNote = new() { Font = Theme.Small, ForeColor = Theme.Muted };

    // Updates and installing (M2.5)
    private readonly CheckBox _updates = new() { Text = "Tell me when a new version of Companion is out", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 8, 0, 2) };
    private readonly Label _installed = Ui.Muted();
    private readonly FlatButton _install = new("Install on this PC");
    private readonly FlatButton _uninstall = new("Uninstall…", ButtonKind.Danger);

    // Now Playing and Power (M2.5)
    private readonly CheckBox _nowPlaying = new() { Text = "Show what plays on this PC on paired iPhones, and let them change its volume", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    private readonly CheckBox _power = new() { Text = "Let paired iPhones lock, sleep, restart or shut down this PC", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };

    // Connection
    private readonly DotLabel _connection = new() { Font = Theme.Strong, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _method = Ui.Muted();
    private readonly Label _connectionAttention = Ui.Text(string.Empty, color: Theme.Warning);
    private readonly FlatButton _renew = new("Renew now");
    private readonly FlatButton _connectionToggle = new("Show details", ButtonKind.Quiet);
    private readonly InfoTable _connectionDetails = new() { ShowDots = false, Visible = false };
    private bool _connectionOpen;

    // Network
    private readonly DotLabel _network = new() { Font = Theme.Strong, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _networkNote = Ui.Muted();
    private readonly FlatButton _allow = new("Allow this network…", ButtonKind.Primary);
    private readonly FlatButton _networksToggle = new("Manage allowed networks", ButtonKind.Quiet);
    private readonly FlowLayoutPanel _networks = Ui.Stack();
    private bool _networksOpen;

    // Advanced
    private readonly Label _version = Ui.Muted();
    private readonly FlatButton _technicalToggle = new("Show technical details", ButtonKind.Quiet);
    private readonly InfoTable _technicalTable = new() { ShowDots = false };
    private readonly FlowLayoutPanel _technical;
    private bool _technicalOpen;
    private bool _updating;

    public SettingsPage(IDesktopHost host, IWin32Window owner, IDialogs dialogs, INavigator navigator)
        : base("Settings")
    {
        _host = host;
        _owner = owner;
        _dialogs = dialogs;
        _navigator = navigator;

        _startWithWindows.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetStartWithWindows(_startWithWindows.Checked);
            }
        };
        _updates.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetUpdateChecks(_updates.Checked);
            }
        };
        Add(Section("General", _startWithWindows, _startNote, _updates, Ui.Muted("Companion then asks GitHub once a day, saying only that it is Companion and its version. It never downloads anything by itself.")));

        _screenPreview.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetScreenPreview(_screenPreview.Checked);
            }
        };
        Add(Section("Screen Preview", _screenPreview, _screenNote));

        _photos.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetPhotos(_host.Photos with { Enabled = _photos.Checked });
            }
        };
        foreach (var (choice, after) in new[] { (_photoOpen, PhotoAfterReceive.Open), (_photoShow, PhotoAfterReceive.ShowInFolder), (_photoSave, PhotoAfterReceive.Save) })
        {
            choice.CheckedChanged += (_, _) =>
            {
                if (!_updating && choice.Checked)
                {
                    _host.SetPhotos(_host.Photos with { After = after });
                }
            };
        }

        var changeFolder = new FlatButton("Change folder…");
        changeFolder.Click += (_, _) =>
        {
            if (_host.ChoosePhotoFolder(_owner) is { Length: > 0 } problem)
            {
                _dialogs.Inform("Photos", problem);
            }

            Refresh(_host);
        };
        var openFolder = new FlatButton("Open folder");
        openFolder.Click += (_, _) => _host.OpenPhotoFolder();
        var afterHeading = Ui.Text(PhotoSettingsWords.AfterHeading, Theme.Strong);
        afterHeading.Margin = new Padding(0, 6, 0, 2);
        Add(Section(PhotoSettingsWords.Heading, _photos, afterHeading, Ui.Stack(_photoOpen, _photoShow, _photoSave), _photoFolder, Ui.Row(changeFolder, openFolder), _photoNote));

        _sendToMenu.CheckedChanged += (_, _) =>
        {
            if (!_updating && _host.SetSendToMenu(_sendToMenu.Checked) is { } problem)
            {
                _dialogs.Inform("Send to iPhone", problem);
                Refresh(_host);
            }
        };
        _notify.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetNotifyPhone(_notify.Checked);
                Refresh(_host);
            }
        };
        var sendHint = Ui.Text("Drag photos, videos or files onto Companion's window, or use the Send to menu. They wait on this PC until Companion is open on your iPhone.", color: Theme.Muted);
        Add(Section(SendPresenter.Title, sendHint, _sendToMenu, _sendToNote, _notify, _notifyNote));

        _nowPlaying.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetNowPlaying(_nowPlaying.Checked);
            }
        };
        Add(Section("Now Playing", _nowPlaying, Ui.Muted("Title, artist and artwork of what plays (music, videos in the browser) show in Actions › Media on the iPhone, with play, pause, skip and the volume. The media keys work either way.")));

        _power.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetPowerFromPhone(_power.Checked);
            }
        };
        Add(Section("Power", _power, Ui.Muted("In Actions › PC on the iPhone. It asks before sleep, restart and shut down; restart and shut down wait 30 seconds, and you can cancel them here on the Overview or on the iPhone.")));

        var manage = new FlatButton("Manage connection…");
        manage.Click += (_, _) => _navigator.Navigate(PageKind.Connection);
        _renew.Click += async (_, _) =>
        {
            _renew.Enabled = false;
            _connectionAttention.Text = "Renewing… this can take a few minutes.";
            _connectionAttention.Visible = true;
            ReflowAll();
            _connectionAttention.Text = await _host.RenewCertificateAsync();
            _renew.Enabled = true;
            ReflowAll();
        };
        _connectionToggle.Click += (_, _) =>
        {
            _connectionOpen = !_connectionOpen;
            Refresh(_host);
        };
        Add(Section("Connection", _connection, _method, _connectionAttention, Ui.Row(manage, _renew, _connectionToggle), _connectionDetails));

        _allow.Click += (_, _) => _host.AllowNetwork();
        _networksToggle.Click += (_, _) =>
        {
            _networksOpen = !_networksOpen;
            Refresh(_host);
        };
        _networks.Visible = false;
        Add(Section("Network", _network, _networkNote, Ui.Row(_allow, _networksToggle), _networks));

        var restart = new FlatButton("Restart Companion");
        restart.Click += (_, _) => _host.Restart();
        var data = new FlatButton("Open data folder");
        data.Click += (_, _) => _host.OpenDataFolder();
        _technicalToggle.Click += (_, _) =>
        {
            _technicalOpen = !_technicalOpen;
            Refresh(_host);
        };
        var files = new FlatButton("Use certificate files…");
        files.Click += (_, _) => ChooseFiles();
        var folder = new FlatButton("Open certificate folder");
        folder.Click += (_, _) => _host.OpenCertificateFolder();
        _technical = Ui.Stack(
            _technicalTable,
            Ui.Muted("Certificate files are for a certificate you get and renew yourself (Trusted HTTPS)."),
            Ui.Row(files, folder));
        _technical.Visible = false;
        _install.Click += (_, _) =>
        {
            if (_host.InstallHere() is { } problem)
            {
                _dialogs.Inform("Install Companion", problem);
            }
        };
        _uninstall.Click += (_, _) => _host.Uninstall();
        Add(Section("Advanced", _version, _installed, Ui.Row(restart, data, _install, _uninstall, _technicalToggle), _technical));
    }

    private static RadioButton Choice(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Theme.Body,
        ForeColor = Theme.Text,
        Margin = new Padding(0, 0, 0, 4),
    };

    private static Card Section(string title, params Control[] children)
    {
        var heading = Ui.Text(title, Theme.Heading);
        heading.Margin = new Padding(0, 0, 0, 8);
        return Ui.CardOf([heading, .. children]);
    }

    public override void Refresh(IDesktopHost host)
    {
        // General
        _updating = true;
        _startWithWindows.Checked = host.StartupChangeable && host.Startup == StartupState.On;
        _startWithWindows.Enabled = host.StartupChangeable;
        _screenPreview.Checked = host.ScreenPreview;
        var photos = host.Photos;
        _photos.Checked = photos.Enabled;
        _photoOpen.Checked = photos.After == PhotoAfterReceive.Open;
        _photoShow.Checked = photos.After == PhotoAfterReceive.ShowInFolder;
        _photoSave.Checked = photos.After == PhotoAfterReceive.Save;
        var menu = host.SendToMenu;
        _sendToMenu.Checked = menu == SendToState.On;
        _sendToMenu.Enabled = host.SendToMenuChangeable;
        _notify.Checked = host.NotifyPhone;
        _nowPlaying.Checked = host.NowPlaying;
        _power.Checked = host.PowerFromPhone;
        _updates.Checked = host.UpdateChecks;
        _updating = false;
        _installed.Text = host.InstalledFolder is { } folder ? $"Installed in {folder}." : host.CanInstall ? "Runs from the folder you downloaded it to: install it to get a Start menu entry and updates in one place." : string.Empty;
        _installed.Visible = _installed.Text.Length > 0;
        _install.Visible = host.CanInstall;
        _uninstall.Visible = host.InstalledFolder is not null;
        _sendToNote.Text = !host.SendToMenuChangeable ? "Not available in this test copy of Companion: your installed Companion keeps its own menu entry."
            : menu == SendToState.OtherLocation ? "The Send to entry starts another copy of Companion. Tick the box to use this one."
            : menu == SendToState.On ? "On Windows 11, Send to is under Show more options (or Shift + right-click)."
            : "Adds one shortcut to your own Send to folder; untick to remove it.";
        (_notifyNote.Text, _notifyNote.Tone) = SendPresenter.Notifications(host.NotifyPhone, host.CanNotify, host.NotifiedDevices);
        _startNote.Text = !host.StartupChangeable ? StartupLockedNote : host.Startup switch
        {
            StartupState.On => "Companion starts in the notification area after you sign in, without a window.",
            StartupState.OtherLocation => $"Start with Windows is set for another copy of Companion ({host.StartupOtherPath}). Tick the box to use this one.",
            _ => "Off: start Companion yourself when you need it.",
        };

        // Screen Preview
        (_screenNote.Text, _screenNote.Tone) = ScreenPreviewWords.Describe(host.ScreenPreview, host.Status.ScreenViewer);

        // Photos
        _photoFolder.Text = PhotoSettingsWords.Folder(photos);
        (_photoNote.Text, _photoNote.Tone) = PhotoSettingsWords.Describe(photos);

        // Connection: one line, the method, and only what needs attention; the rest on request.
        var summary = ConnectionPresenter.Summarize(host.Status, host.Connection, DateTimeOffset.UtcNow);
        _connection.Text = summary.Headline;
        _connection.Tone = summary.Tone;
        _method.Text = summary.MethodLine;
        if (_renew.Enabled)
        {
            _connectionAttention.Text = summary.Attention ?? string.Empty;
            _connectionAttention.Visible = summary.Attention is not null;
        }

        _renew.Visible = summary.OfferRenew;
        _connectionDetails.SetRows(summary.Details);
        _connectionDetails.Visible = _connectionOpen;
        _connectionToggle.Text = _connectionOpen ? "Hide details" : "Show details";

        // Network
        var status = host.Status;
        var (tone, line, note) = status switch
        {
            { Phase: not HostPhase.Running } => (Tone.Neutral, "Phones connect only on networks you allow", "Companion isn't running."),
            { NetworkNeedsApproval: true } => (Tone.Warning, "This network isn't allowed yet", "Phones can't connect here until you allow it. Allow it only if it is your own home network."),
            { NetworkUnidentified: true } => (Tone.Warning, "Windows hasn't identified this network yet", "Phones can't connect yet. Companion looks again when the network changes; Restart Companion looks now."),
            { NetworkName: { } name } => (Tone.Good, $"Phones may connect on “{name}”", "On any other network, Companion waits until you allow it."),
            { LoopbackOnly: true } => (Tone.Neutral, "This PC only", "Companion was started for this PC only."),
            _ => (Tone.Neutral, "Phones connect only on networks you allow", string.Empty),
        };
        _network.Text = line;
        _network.Tone = tone;
        _networkNote.Text = note;
        _allow.Visible = status.NetworkNeedsApproval;
        _networksToggle.Text = _networksOpen ? "Hide allowed networks" : "Manage allowed networks";
        _networks.Visible = _networksOpen;
        if (_networksOpen)
        {
            RebuildNetworks(host);
        }

        // Advanced
        _version.Text = $"Companion {host.Version}";
        _technical.Visible = _technicalOpen;
        _technicalToggle.Text = _technicalOpen ? "Hide technical details" : "Show technical details";
        if (_technicalOpen)
        {
            _technicalTable.SetRows([.. host.TechnicalDetails.Select(d => new OverviewRow(d.Label, d.Value, Tone.Neutral))]);
        }

        ReflowAll();
    }

    private void RebuildNetworks(IDesktopHost host)
    {
        _networks.SuspendLayout();
        foreach (Control old in _networks.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        var allowed = host.AllowedNetworks;
        if (allowed.Count == 0)
        {
            _networks.Controls.Add(Ui.Muted("No network is allowed yet."));
        }

        foreach (var network in allowed)
        {
            var name = Ui.Text(network.Current ? $"{network.Name} · this network" : network.Name, Theme.Strong);
            name.Margin = new Padding(0, 6, 0, 0);
            var when = Ui.Muted($"Allowed {network.AllowedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}");
            var forget = new FlatButton("Forget…", ButtonKind.Danger) { AccessibleName = $"Forget {network.Name}" };
            var target = network;
            forget.Click += (_, _) =>
            {
                if (_dialogs.Confirm(
                        $"Forget “{target.Name}”?",
                        target.Current ? "Phones on it are disconnected now, and can't connect on it until you allow it again." : "Phones can't connect on it until you allow it again.",
                        "Forget"))
                {
                    _dialogs.Inform("Networks", _host.ForgetNetwork(target.Id));
                    Refresh(_host);
                }
            };
            _networks.Controls.Add(Ui.Stack(name, when, Ui.Row(forget)));
        }

        if (allowed.Count > 1)
        {
            var all = new FlatButton("Forget all…", ButtonKind.Danger);
            all.Click += (_, _) =>
            {
                if (_dialogs.Confirm("Forget every allowed network?", "Phones can't connect until you allow a network again.", "Forget all"))
                {
                    _dialogs.Inform("Networks", _host.ForgetNetworks());
                    Refresh(_host);
                }
            };
            var row = Ui.Row(all);
            row.Margin = new Padding(0, 6, 0, 0); // With the button's own 6 above it: 12 below the list.
            _networks.Controls.Add(row);
        }

        _networks.ResumeLayout(true);
    }

    private void ChooseFiles()
    {
        if (_host.Connection.Active == ConnectionMethod.Local && !_dialogs.Confirm(
                "Use certificate files?",
                "Certificate files switch Companion to Trusted HTTPS with them. iPhones then use the name in the certificate and pair again there. This PC's local certificate stays saved.",
                "Choose files",
                danger: false))
        {
            return;
        }

        if (_host.ChooseCertificateFiles(_owner) is { Length: > 0 } problem)
        {
            _dialogs.Inform("Certificate files", problem);
        }
    }
}

/// <summary>
/// Manage connection (M1.9): the two ways to a secure address, side by side, with what each asks of the owner.
/// Nothing switches without a confirmation, and switching never deletes the other method's setup.
/// </summary>
internal sealed class ConnectionPage : Page
{
    private readonly IDesktopHost _host;
    private readonly INavigator _navigator;
    private readonly IDialogs _dialogs;
    private string _note = string.Empty;
    private Tone _noteTone;

    public ConnectionPage(IDesktopHost host, INavigator navigator, IDialogs dialogs)
        : base("Manage connection")
    {
        _host = host;
        _navigator = navigator;
        _dialogs = dialogs;
    }

    public override void Refresh(IDesktopHost host)
    {
        SuspendLayout();
        ClearBody();
        var back = new FlatButton("‹ Settings", ButtonKind.Quiet) { Margin = Padding.Empty };
        back.Click += (_, _) => _navigator.Navigate(PageKind.Settings);
        Add(Ui.Row(back), gap: 4);
        Add(Ui.Text("The iPhone needs a secure (HTTPS) address for Companion. There are two ways to get one; Companion uses one at a time, and you can switch back whenever you like.", color: Theme.Muted), gap: 10);
        if (_note.Length > 0)
        {
            var note = Ui.CardOf(Ui.Text(_note));
            note.Edge = Theme.ToneColor(_noteTone);
            Add(note, gap: 10);
        }

        var setup = host.Connection;
        Add(Describe(ConnectionPresenter.Trusted(setup), setup), gap: 10);
        Add(Describe(ConnectionPresenter.Local(setup), setup));
        ResumeLayout(true);
        ReflowAll();
    }

    private Card Describe(MethodCard method, ConnectionSetup setup)
    {
        var title = Ui.Text(method.Title, Theme.Heading);
        title.Margin = new Padding(0, 0, 0, 2);
        var tag = Ui.Text(method.InUse ? $"{method.Tag} · in use" : method.Tag, Theme.Small, method.Tag == "Experimental" ? Theme.Warning : method.InUse ? Theme.Good : Theme.Muted);
        tag.Margin = new Padding(0, 0, 0, 8);
        List<Control> parts = [title, tag, Ui.Text(method.What)];
        parts.AddRange(method.Tradeoffs.Select(t => (Control)Ui.Bullet(t)));
        parts.Add(new DotLabel { Text = method.State, Tone = method.InUse ? Tone.Good : Tone.Neutral, Margin = new Padding(0, 6, 0, 2) });
        parts.Add(Ui.Row([.. method.Actions.Select(a => (Control)Button(a, setup))]));
        var card = Ui.CardOf([.. parts]);
        if (method.InUse)
        {
            card.Edge = Theme.Good;
        }

        return card;
    }

    private FlatButton Button(MethodAction action, ConnectionSetup setup)
    {
        var (text, kind) = action switch
        {
            MethodAction.UseTrusted => ("Use Trusted HTTPS…", ButtonKind.Secondary),
            MethodAction.SetUpTrusted => ("Set up Trusted HTTPS…", ButtonKind.Secondary),
            MethodAction.RenewNow => ("Renew now", ButtonKind.Secondary),
            MethodAction.MakeLocal => ("Make this PC's certificate", ButtonKind.Secondary),
            MethodAction.UseLocal => ("Use Local HTTPS…", ButtonKind.Secondary),
            MethodAction.InstallOnPhone => ("Install on an iPhone…", ButtonKind.Primary),
            _ => ("Make a new certificate…", ButtonKind.Secondary),
        };
        var button = new FlatButton(text, kind);
        button.Click += async (_, _) => await ActAsync(action, setup, button);
        return button;
    }

    private async Task ActAsync(MethodAction action, ConnectionSetup setup, FlatButton button)
    {
        var port = _host.Status.BaseUri?.Port ?? CompanionServerOptions.DefaultPort;
        switch (action)
        {
            case MethodAction.UseTrusted or MethodAction.UseLocal:
                var to = action == MethodAction.UseLocal ? ConnectionMethod.Local : ConnectionMethod.Trusted;
                var (title, message, confirm) = ConnectionPresenter.SwitchQuestion(to, setup, port);
                if (_dialogs.Confirm(title, message, confirm, danger: false))
                {
                    var problem = _host.SwitchMethod(to);
                    Show(problem ?? (to == ConnectionMethod.Local
                        ? "Switched to Local HTTPS. Companion is restarting; then choose Install on an iPhone."
                        : "Switched to Trusted HTTPS. Companion is restarting."), problem is null);
                }

                break;
            case MethodAction.SetUpTrusted:
                if (_dialogs.Confirm(
                        "Set up Trusted HTTPS?",
                        "You create a free dynv6 account and paste a token; Companion then gets a certificate and switches to Trusted HTTPS. iPhones then use the new name and pair again there. This PC's local certificate stays saved.",
                        "Set it up",
                        danger: false))
                {
                    _navigator.ShowTrustedSetup();
                }

                break;
            case MethodAction.RenewNow:
                button.Enabled = false;
                Show(await _host.RenewCertificateAsync(), ok: true);
                break;
            case MethodAction.MakeLocal:
                var made = _host.MakeLocalCertificate(replace: false);
                Show(made ?? "This PC's certificate is made. Choose Use Local HTTPS when you're ready to switch.", made is null);
                break;
            case MethodAction.InstallOnPhone:
                _navigator.Navigate(PageKind.InstallCertificate);
                break;
            case MethodAction.ReplaceLocal:
                var (replaceTitle, replaceMessage, replaceConfirm) = ConnectionPresenter.ReplaceQuestion(setup);
                if (_dialogs.Confirm(replaceTitle, replaceMessage, replaceConfirm))
                {
                    var replaced = _host.MakeLocalCertificate(replace: true);
                    Show(replaced ?? "A new certificate is made. Install it on each iPhone again (Install on an iPhone).", replaced is null);
                }

                break;
        }
    }

    /// <summary>The outcome, in a note at the top: green when it worked, amber with the reason when it didn't.</summary>
    private void Show(string text, bool ok)
    {
        _note = text;
        _noteTone = ok ? Tone.Good : Tone.Warning;
        Refresh(_host);
    }
}

/// <summary>Install on your iPhone (Local HTTPS, M1.9): the trust steps, with the certificate offered only while this page is open.</summary>
internal sealed class InstallCertificatePage : Page
{
    private readonly TrustPanel _panel;

    public InstallCertificatePage(IDesktopHost host, INavigator navigator, IWin32Window owner, IDialogs dialogs)
        : base("Install on your iPhone")
    {
        var back = new FlatButton("‹ Manage connection", ButtonKind.Quiet) { Margin = Padding.Empty };
        back.Click += (_, _) => navigator.Navigate(PageKind.Connection);
        Add(Ui.Row(back), gap: 4);
        Add(Ui.Text("Once per iPhone, on the same Wi-Fi as this PC. Companion never changes anything on the iPhone by itself.", color: Theme.Muted), gap: 10);
        _panel = Add(new TrustPanel(host, owner, dialogs));
    }

    public TrustPanel Panel => _panel;

    public override void Refresh(IDesktopHost host)
    {
        _panel.Describe();
        ReflowAll();
    }

    /// <summary>Shown: offer the certificate (a new link for 10 minutes).</summary>
    public void Opened() => _ = _panel.OpenAsync();

    /// <summary>Left (another page, or the window hidden): stop offering it.</summary>
    public override void LeavePage() => _ = _panel.CloseAsync();
}
