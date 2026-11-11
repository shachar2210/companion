using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>What a page can ask the window to do: switch pages.</summary>
internal interface INavigator
{
    void Navigate(PageKind page);
}

internal enum PageKind
{
    Overview,
    Pair,
    Devices,
    Settings,
    Activity,
}

/// <summary>Overview (M1.7): running or not, the network, the phone, HTTPS, and only what needs attention.</summary>
internal sealed class OverviewPage : Page
{
    private readonly INavigator _navigator;
    private readonly IDesktopHost _host;
    private readonly Card _hero = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    private readonly DotLabel _headline = new() { Font = Theme.Heading };
    private readonly Label _detail = Ui.Text(color: Theme.Muted);
    private readonly InfoTable _table = new();
    private readonly FlowLayoutPanel _attention = Ui.Stack();
    private readonly FlowLayoutPanel _actions;

    public OverviewPage(IDesktopHost host, INavigator navigator)
        : base("Overview")
    {
        _host = host;
        _navigator = navigator;
        _headline.Margin = new Padding(0, 0, 0, 4);
        _detail.Margin = new Padding(0);
        var heroStack = Ui.Stack(_headline, _detail);
        heroStack.Dock = DockStyle.Top;
        _hero.Controls.Add(heroStack);
        Add(_hero);
        Add(_attention, gap: 0);
        var tableCard = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 4, 16, 4) };
        _table.Dock = DockStyle.Top;
        tableCard.Controls.Add(_table);
        Add(tableCard);

        var pair = new FlatButton("Pair a phone", ButtonKind.Primary);
        pair.Click += (_, _) => _navigator.Navigate(PageKind.Pair);
        var settings = new FlatButton("Settings");
        settings.Click += (_, _) => _navigator.Navigate(PageKind.Settings);
        _actions = Ui.Row(pair, settings);
        Add(_actions);
    }

    public override void Refresh(IDesktopHost host)
    {
        var view = OverviewPresenter.Describe(host.Status, host.Startup, DateTimeOffset.UtcNow);
        _headline.Text = view.Headline;
        _headline.Tone = view.Tone;
        _detail.Text = view.Detail;
        _hero.Edge = view.Tone switch
        {
            Tone.Bad => Theme.Bad,
            Tone.Warning => Theme.Warning,
            _ => null,
        };
        _table.SetRows(view.Rows);

        _attention.SuspendLayout();
        foreach (Control old in _attention.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        foreach (var item in view.Attention)
        {
            var text = Ui.Text(item.Text);
            var card = Ui.CardOf(text);
            card.Edge = Theme.Warning;
            card.Dock = DockStyle.None;
            card.Margin = new Padding(0, 0, 0, 10);
            if (item.ActionText is { } label)
            {
                var button = new FlatButton(label, ButtonKind.Primary);
                var action = item.Action;
                button.Click += (_, _) => Act(action);
                ((FlowLayoutPanel)card.Controls[0]).Controls.Add(Ui.Row(button));
            }

            _attention.Controls.Add(card);
        }

        _attention.ResumeLayout();
        ReflowAll();
    }

    private void Act(OverviewAction action)
    {
        switch (action)
        {
            case OverviewAction.Retry:
                _host.Retry();
                break;
            case OverviewAction.AllowNetwork:
                _host.AllowNetwork();
                break;
            case OverviewAction.RenewCertificate:
                _ = _host.RenewCertificateAsync();
                break;
            case OverviewAction.OpenSettings:
                _navigator.Navigate(PageKind.Settings);
                break;
            case OverviewAction.Pair:
                _navigator.Navigate(PageKind.Pair);
                break;
        }
    }
}

/// <summary>Pair a phone: the shared pairing panel, with a line on what pairing means.</summary>
internal sealed class PairPage : Page
{
    public PairPage(IDesktopHost host)
        : base("Pair a phone")
    {
        Add(Ui.Text("Pairing lets a phone use this PC's mouse and keyboard. Each code works once, for 5 minutes, and you approve every phone here.", color: Theme.Muted), gap: 6);
        Panel = Add(new PairingPanel(host));
    }

    public PairingPanel Panel { get; }

    public override void Refresh(IDesktopHost host) => ReflowAll();
}

/// <summary>Trusted phones (M1.7): one card each, in plain words, with Revoke (always confirmed).</summary>
internal sealed class DevicesPage : Page
{
    private readonly IDesktopHost _host;
    private readonly IDialogs _dialogs;
    private string _note = string.Empty;
    private Tone _noteTone;

    public DevicesPage(IDesktopHost host, IDialogs dialogs)
        : base("Devices")
    {
        _host = host;
        _dialogs = dialogs;
    }

    public override void Refresh(IDesktopHost host)
    {
        SuspendLayout();
        ClearBody();
        var devices = host.Devices;
        var running = host.Status.Phase == HostPhase.Running;
        Add(Ui.Text(running ? DevicePresenter.Summary(devices.Count, host.DeviceCapacity) : "Companion isn't running, so its trusted phones can't be shown.", color: Theme.Muted), gap: 6);
        if (_note.Length > 0)
        {
            var note = Ui.CardOf(Ui.Text(_note));
            note.Edge = Theme.ToneColor(_noteTone);
            Add(note, gap: 10);
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var device in devices)
        {
            var row = DevicePresenter.Describe(device, device.DeviceId == host.ActiveDeviceId, now);
            var name = Ui.Text(row.Name, Theme.Heading);
            var state = new DotLabel { Text = row.State, Tone = row.Connected ? Tone.Good : Tone.Neutral, Margin = new Padding(0, 0, 0, 6) };
            var detail = Ui.Muted(row.Detail);
            var revoke = new FlatButton("Revoke…", ButtonKind.Danger) { AccessibleName = $"Revoke {row.Name}" };
            var target = device;
            revoke.Click += (_, _) => RevokeOne(target);
            var card = Ui.CardOf(name, state, detail, Ui.Row(revoke));
            if (row.Connected)
            {
                card.Edge = Theme.Good;
            }

            Add(card, gap: 10);
        }

        if (devices.Count > 0)
        {
            var revokeAll = new FlatButton("Revoke all…", ButtonKind.Danger);
            revokeAll.Click += (_, _) => RevokeEvery();
            Add(Ui.Row(revokeAll));
        }
        else if (running)
        {
            Add(Ui.Text("Pair your iPhone under Pair a phone.", color: Theme.Muted));
        }

        ResumeLayout(true);
        ReflowAll();
    }

    private void RevokeOne(TrustedDevice device)
    {
        if (!_dialogs.Confirm("Revoke this phone?", $"“{device.Name}” is disconnected and must pair again to use this PC.", "Revoke"))
        {
            return;
        }

        Show(_host.Revoke(device));
    }

    private void RevokeEvery()
    {
        if (!_dialogs.Confirm("Revoke every phone?", "All phones are disconnected and must pair again to use this PC.", "Revoke all"))
        {
            return;
        }

        Show(_host.RevokeAll());
    }

    private void Show((string Text, bool Serious)? outcome)
    {
        if (outcome is not { } result)
        {
            return;
        }

        _note = result.Text;
        _noteTone = result.Serious ? Tone.Bad : Tone.Good;
        if (result.Serious)
        {
            _dialogs.Inform("Revocation", result.Text);
        }

        Refresh(_host);
    }
}

/// <summary>Settings (M1.7): Start with Windows, the secure connection, the network, and a few advanced actions.</summary>
internal sealed class SettingsPage : Page
{
    private readonly IDesktopHost _host;
    private readonly IWin32Window _owner;
    private readonly IDialogs _dialogs;
    private readonly CheckBox _startWithWindows = new() { Text = "Start Companion when I sign in to Windows", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _startNote = Ui.Muted();
    private readonly Label _https = Ui.Text();
    private readonly Label _httpsNote = Ui.Muted();
    private readonly FlatButton _renew = new("Renew now");
    private readonly FlatButton _chooseFiles = new("Use certificate files…");
    private readonly FlatButton _openFolder = new("Open certificate folder");
    private readonly Label _network = Ui.Text();
    private readonly FlatButton _allow = new("Allow this network…", ButtonKind.Primary);
    private readonly Label _version = Ui.Muted();
    private bool _updating;

    public SettingsPage(IDesktopHost host, IWin32Window owner, IDialogs dialogs)
        : base("Settings")
    {
        _host = host;
        _owner = owner;
        _dialogs = dialogs;
        _startWithWindows.CheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _host.SetStartWithWindows(_startWithWindows.Checked);
            }
        };
        Add(Section("Start with Windows", _startWithWindows, _startNote));

        _renew.Click += async (_, _) =>
        {
            _renew.Enabled = false;
            _httpsNote.Text = "Renewing… this can take a few minutes.";
            ReflowAll();
            _httpsNote.Text = await _host.RenewCertificateAsync();
            _renew.Enabled = true;
            ReflowAll();
        };
        _chooseFiles.Click += (_, _) =>
        {
            if (_host.ChooseCertificateFiles(_owner) is { Length: > 0 } problem)
            {
                _dialogs.Inform("Certificate files", problem);
            }
        };
        _openFolder.Click += (_, _) => _host.OpenCertificateFolder();
        Add(Section("Secure connection (HTTPS)", _https, _httpsNote, Ui.Row(_renew, _chooseFiles, _openFolder)));

        _allow.Click += (_, _) => _host.AllowNetwork();
        var forget = new FlatButton("Forget allowed networks…", ButtonKind.Danger);
        forget.Click += (_, _) =>
        {
            if (_dialogs.Confirm("Forget allowed networks?", "Phones can't connect until you allow this network again.", "Forget"))
            {
                _dialogs.Inform("Networks", _host.ForgetNetworks());
            }
        };
        Add(Section("Network", _network, Ui.Row(_allow, forget)));

        var restart = new FlatButton("Restart Companion");
        restart.Click += (_, _) => _host.Restart();
        var data = new FlatButton("Open data folder");
        data.Click += (_, _) => _host.OpenDataFolder();
        Add(Section("Advanced", Ui.Muted("Companion keeps its settings, trusted phones and certificate in your Windows profile (%LOCALAPPDATA%\\Companion), encrypted where they are secret. Nothing is kept in the app's own folder."), Ui.Row(restart, data), _version));
    }

    private static Card Section(string title, params Control[] children)
    {
        var heading = Ui.Text(title, Theme.Heading);
        heading.Margin = new Padding(0, 0, 0, 8);
        return Ui.CardOf([heading, .. children]);
    }

    public override void Refresh(IDesktopHost host)
    {
        _updating = true;
        _startWithWindows.Checked = host.Startup == StartupState.On;
        _updating = false;
        _startNote.Text = host.Startup switch
        {
            StartupState.On => "Companion starts in the notification area after you sign in, without a window.",
            StartupState.OtherLocation => $"Start with Windows is set for another copy of Companion ({host.StartupOtherPath}). Tick the box to use this one.",
            _ => "Off: start Companion yourself when you need it.",
        };

        var status = host.Status;
        var https = status.Https;
        _https.Text = https is null
            ? status.Failure == HostStartFailure.Certificate ? $"Not working: {status.Problem}" : "No certificate is loaded."
            : https.Expires is { } expires
                ? $"{https.HostName} · valid until {expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}"
                : $"{https.HostName} · no certificate yet";
        _httpsNote.Text = https switch
        {
            { Managed: true, Problem: { } problem } => $"The last renewal failed: {problem}",
            { Managed: true, RenewsAround: { } renew } => $"Let's Encrypt certificate, renewed automatically around {renew.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture)}. Your iPhone keeps its connection when it renews.",
            { Managed: true } => "Let's Encrypt certificate, renewed automatically.",
            { Managed: false } => "Certificate files you manage yourself (for example the S1 scripts). Renew them before they expire, then restart Companion.",
            _ => string.Empty,
        };
        _renew.Visible = https?.Managed == true;
        _openFolder.Visible = https?.Managed != true;

        _network.Text = status switch
        {
            { NetworkNeedsApproval: true } => "This PC's network isn't allowed yet, so phones can't connect. Allow it only if it is your own home network.",
            { NetworkUnidentified: true } => "Windows hadn't identified this PC's network when Companion started, so phones can't connect yet. Companion looks again when the network changes; Restart Companion looks now.",
            { NetworkName: { } name } => $"Phones may connect on “{name}”. On any other network Companion waits until you allow it.",
            { LoopbackOnly: true } => "Listening on this PC only.",
            _ => "Phones may connect only on networks you allow.",
        };
        _allow.Visible = status.NetworkNeedsApproval;
        _version.Text = $"Companion {host.Version}";
        ReflowAll();
    }
}

/// <summary>Activity: recent events, newest first (connections, pairing, network, certificate). Never text, codes or keys.</summary>
internal sealed class ActivityPage : Page
{
    private readonly ActivityList _list = new();

    public ActivityPage()
        : base("Activity")
    {
        var card = new Card { Padding = new Padding(6), Height = 360 };
        _list.Dock = DockStyle.Fill;
        card.Controls.Add(_list);
        Add(card, gap: 0);
        Resize += (_, _) => card.Height = Math.Max(ClientSize.Height - LogicalToDeviceUnits(110), LogicalToDeviceUnits(200));
    }

    public override void Refresh(IDesktopHost host) => _list.SetEntries(host.Activity);

    public void Append(ActivityEntry entry) => _list.Add(entry);
}
