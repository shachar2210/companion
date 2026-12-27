using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Windows.Shell;

namespace Companion.Desktop;

/// <summary>What a page can ask the window to do: switch pages.</summary>
internal interface INavigator
{
    void Navigate(PageKind page);

    /// <summary>Runs the Trusted HTTPS part of the setup from Settings (M1.9), then comes back to Manage connection.</summary>
    void ShowTrustedSetup();
}

internal enum PageKind
{
    Overview,
    Pair,
    Devices,

    /// <summary>M2.5: the owner's own buttons for the iPhone.</summary>
    Buttons,
    Settings,
    Activity,

    /// <summary>Settings › Connection › Manage connection (M1.9); not in the rail.</summary>
    Connection,

    /// <summary>Manage connection › Install on an iPhone (Local HTTPS, M1.9); not in the rail.</summary>
    InstallCertificate,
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

    // M2.4: sending to the iPhone.
    private readonly Label _sendHint = Ui.Text(color: Theme.Muted);
    private readonly DotLabel _sendHeadline = new() { Visible = false, Margin = new Padding(0, 2, 0, 6) };
    private readonly Label _sendNote = Ui.Text(color: Theme.Muted);
    private readonly FlowLayoutPanel _sendItems = Ui.Stack();
    private readonly FlatButton _sendChoose = new("Choose files…");
    private readonly FlatButton _sendMenu = new("Add to Explorer's Send to");
    private readonly FlatButton _sendCancel = new("Cancel sending", ButtonKind.Quiet);
    private readonly FlatButton _sendClear = new("Clear list", ButtonKind.Quiet);

    // M2.5: a restart or shutdown an iPhone asked for, while Windows counts down: when, and Cancel. Ticks once a second, only
    // while there is one.
    private readonly Card _power = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, Edge = Theme.Bad };
    private readonly Label _powerTitle = Ui.Text(string.Empty, Theme.Heading);
    private readonly Label _powerDetail = Ui.Text("Apps with unsaved work may still ask you first.", color: Theme.Muted);
    private readonly FlatButton _powerCancel = new("Cancel", ButtonKind.Primary);
    private readonly System.Windows.Forms.Timer _powerTick = new() { Interval = 1000 };

    // M2.5: offers (install, update), one card each, under the countdown.
    private readonly FlowLayoutPanel _offers = Ui.Stack();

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

        _powerTitle.Margin = new Padding(0, 0, 0, 4);
        _powerCancel.Click += (_, _) =>
        {
            _powerDetail.Text = _host.CancelPower();
            RefreshPower(_host);
        };
        var powerStack = Ui.Stack(_powerTitle, _powerDetail, Ui.Row(_powerCancel));
        powerStack.Dock = DockStyle.Top;
        _power.Controls.Add(powerStack);
        // In a stack of its own, with the space under it the other cards have (docked alone it touched the next card).
        _power.Dock = DockStyle.None;
        _power.Margin = new Padding(0, 0, 0, 10);
        Add(Ui.Stack(_power), gap: 0);
        _powerTick.Tick += (_, _) => RefreshPower(_host);
        Disposed += (_, _) => _powerTick.Dispose();
        Add(_offers, gap: 0);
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

        // M2.4: what goes to the iPhone, how to send more, and what happened to the latest.
        var sendTitle = Ui.Text(SendPresenter.Title, Theme.Heading);
        sendTitle.Margin = new Padding(0, 0, 0, 4);
        _sendNote.Visible = false;
        _sendChoose.Click += (_, _) =>
        {
            if (_host.ChooseFilesToSend(FindForm()) is { Length: > 0 } words)
            {
                ShowSendNote(words);
            }
        };
        _sendMenu.Click += (_, _) =>
        {
            ShowSendNote(_host.SetSendToMenu(true) ?? "Added: right-click files in File Explorer › Send to › iPhone (Companion). On Windows 11 it's under Show more options.");
        };
        _sendCancel.Click += (_, _) => _host.CancelAllSends();
        _sendClear.Click += (_, _) => _host.ClearSent();
        Add(Ui.CardOf(sendTitle, _sendHint, _sendHeadline, _sendItems, _sendNote, Ui.Row(_sendChoose, _sendMenu, _sendCancel, _sendClear)));
    }

    /// <summary>M2.4: a line under the card about what the owner just did (dropped, chose, added the menu); counts, never names.</summary>
    public void ShowSendNote(string words)
    {
        _sendNote.Text = words;
        _sendNote.Visible = words.Length > 0;
        RefreshSend(_host);
    }

    /// <summary>M2.4: the card: how to send, what is happening, and the latest items.</summary>
    public void RefreshSend(IDesktopHost host)
    {
        var items = host.Outbox;
        var menu = host.SendToMenu;
        _sendHint.Text = SendPresenter.Hint(menu);
        if (SendPresenter.Headline(items, host.PhoneTakesFiles, host.NotifiedDevices.Count) is { } headline)
        {
            (_sendHeadline.Text, _sendHeadline.Tone, _sendHeadline.Busy) = headline;
            _sendHeadline.Visible = true;
        }
        else
        {
            _sendHeadline.Busy = false;
            _sendHeadline.Visible = false;
        }

        _sendItems.SuspendLayout();
        foreach (Control old in _sendItems.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        foreach (var item in items.Take(6))
        {
            var (text, tone) = SendPresenter.Item(item);
            _sendItems.Controls.Add(new DotLabel { Text = text, Tone = tone, Font = Theme.Small, Margin = new Padding(0, 0, 0, 3), UseMnemonic = false, AutoEllipsis = true });
        }

        if (items.Count > 6)
        {
            _sendItems.Controls.Add(Ui.Muted($"and {items.Count - 6} more"));
        }

        _sendItems.Visible = items.Count > 0;
        _sendItems.ResumeLayout();
        _sendMenu.Visible = host.SendToMenuChangeable && menu != SendToState.On;
        _sendMenu.Text = menu == SendToState.OtherLocation ? "Use this copy in Explorer's Send to" : "Add to Explorer's Send to";
        _sendCancel.Visible = items.Any(i => i.State is OutboxState.Waiting or OutboxState.Sending);
        _sendClear.Visible = items.Any(i => i.State is not (OutboxState.Waiting or OutboxState.Sending));
        ReflowAll();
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
        RefreshOffers(host);
        RefreshPower(host);
        RefreshSend(host);
    }

    /// <summary>M2.5: what the owner may want now: an update, or installing this copy (each can be put off for this run).</summary>
    private void RefreshOffers(IDesktopHost host)
    {
        _offers.SuspendLayout();
        foreach (Control old in _offers.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        foreach (var offer in host.Offers)
        {
            var title = Ui.Text(offer.Title, Theme.Heading);
            title.Margin = new Padding(0, 0, 0, 4);
            if (offer.Kind == OfferKind.Installed)
            {
                // Not an offer: the install or update is done, and the card says what changes for the owner.
                var ok = new FlatButton(offer.Action);
                var done = offer;
                ok.Click += (_, _) => host.DismissOffer(done);
                var confirmation = Ui.CardOf(title, Ui.Text(offer.Text, color: Theme.Muted), Ui.Row(ok));
                confirmation.Edge = Theme.Good;
                confirmation.Dock = DockStyle.None;
                confirmation.Margin = new Padding(0, 0, 0, 10);
                _offers.Controls.Add(confirmation);
                continue;
            }

            var problem = Ui.Text(string.Empty, color: Theme.Bad);
            problem.Visible = false;
            var accept = new FlatButton(offer.Action, ButtonKind.Primary);
            var target = offer;
            accept.Click += (_, _) =>
            {
                if (host.AcceptOffer(target) is { } words)
                {
                    problem.Text = words;
                    problem.Visible = true;
                    ReflowAll();
                }
            };
            var later = new FlatButton("Not now", ButtonKind.Quiet);
            later.Click += (_, _) => host.DismissOffer(target);
            var card = Ui.CardOf(title, Ui.Text(offer.Text, color: Theme.Muted), problem, Ui.Row(accept, later));
            card.Edge = Theme.Accent;
            card.Dock = DockStyle.None;
            card.Margin = new Padding(0, 0, 0, 10);
            _offers.Controls.Add(card);
        }

        _offers.ResumeLayout();
    }

    /// <summary>M2.5: the countdown card, shown only while an iPhone's restart or shutdown is on its way.</summary>
    private void RefreshPower(IDesktopHost host)
    {
        if (host.PowerPending is { } pending)
        {
            var left = Math.Max(0, (int)Math.Ceiling((pending.At - DateTimeOffset.UtcNow).TotalSeconds));
            _powerTitle.Text = pending.Action == Companion.Core.Power.PowerAction.Restart
                ? $"Your iPhone is restarting this PC in {left} s"
                : $"Your iPhone is shutting down this PC in {left} s";
            _powerCancel.Text = pending.Action == Companion.Core.Power.PowerAction.Restart ? "Cancel the restart" : "Cancel the shutdown";
            if (!_power.Visible)
            {
                _powerDetail.Text = "Apps with unsaved work may still ask you first.";
                _power.Visible = true;
                ReflowAll();
            }

            _powerTick.Enabled = true;
        }
        else
        {
            _powerTick.Enabled = false;
            if (_power.Visible)
            {
                _power.Visible = false;
                ReflowAll();
            }
        }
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
            case OverviewAction.ManageConnection:
                _navigator.Navigate(PageKind.Connection);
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

        // M1.9: a new iPhone gets Companion on its Home Screen first, and pairs from there (it keeps its own pairing).
        _host = host;
        var toggle = new FlatButton("Show the code that opens Companion", ButtonKind.Quiet) { Margin = Padding.Empty };
        _openApp.Visible = false;
        toggle.Click += (_, _) =>
        {
            _openApp.Visible = !_openApp.Visible;
            toggle.Text = _openApp.Visible ? "Hide it" : "Show the code that opens Companion";
            _openApp.Show(_host.Status.BaseUri);
            ReflowAll();
        };
        Add(Ui.CardOf(
            Ui.Text("Companion isn't on the iPhone yet?", Theme.Strong),
            Ui.Muted("Open it on the iPhone and add it to the Home Screen first, then pair from the app."),
            Ui.Row(toggle)), gap: 10);
        Add(_openApp);
    }

    private readonly IDesktopHost _host;
    private readonly OpenAppPanel _openApp = new();

    public PairingPanel Panel { get; }

    public override void Refresh(IDesktopHost host)
    {
        if (_openApp.Visible)
        {
            _openApp.Show(host.Status.BaseUri);
        }

        ReflowAll();
    }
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
