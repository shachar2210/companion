using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Host.Https;

namespace Companion.Desktop;

/// <summary>
/// The first-run setup (M1.7): welcome, the network, the secure connection, a readiness check, pairing the first
/// phone, and done. Each step checks what is really there, so an interrupted setup resumes safely. The words avoid
/// jargon; what is automatic and what needs the owner is said plainly.
/// </summary>
internal sealed class SetupPage : Page
{
    private static readonly Uri Dynv6Home = new("https://dynv6.com/");
    private static readonly Uri Dynv6Keys = new("https://dynv6.com/keys");

    private readonly IDesktopHost _host;
    private readonly IWin32Window _owner;
    private readonly Label _position = Ui.Muted();
    private readonly FlatButton _back = new("Back", ButtonKind.Quiet);
    private readonly FlatButton _next = new("Continue", ButtonKind.Primary);
    private readonly Panel _footer = new() { Dock = DockStyle.Bottom, BackColor = Theme.Background };
    private SetupStep _step;
    private Action? _onNext;
    private CancellationTokenSource? _work;

    // Secure connection
    private IReadOnlyList<Host.Https.Dynv6Zone>? _zones;
    private Uri? _terms;

    // Check and pairing
    private InfoTable? _checks;
    private PairingPanel? _pairing;
    private Label? _pairState;
    private string? _connectedPhone;

    public SetupPage(IDesktopHost host, IWin32Window owner)
        : base("Set up Companion")
    {
        _host = host;
        _owner = owner;
        _back.Click += (_, _) => GoBack();
        _next.Click += (_, _) => _onNext?.Invoke();
        _position.Tag = "nowrap";
        _footer.Height = LogicalToDeviceUnits(64);
        _footer.Padding = new Padding(LogicalToDeviceUnits(28), LogicalToDeviceUnits(12), LogicalToDeviceUnits(28), LogicalToDeviceUnits(14));
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };
        _back.Dock = DockStyle.Left;
        _next.Dock = DockStyle.Right;
        _position.Dock = DockStyle.Fill;
        _position.TextAlign = ContentAlignment.MiddleCenter;
        _position.AutoSize = false;
        _footer.Controls.AddRange([_position, _back, _next]);
        AddFooter(_footer);
    }

    /// <summary>The owner finished the setup.</summary>
    public event Action? Finished;

    public SetupStep Step => _step;

    public override void Refresh(IDesktopHost host)
    {
        if (_step == SetupStep.Check)
        {
            UpdateChecks();
        }
        else if (_step == SetupStep.Pair)
        {
            UpdatePairState();
        }
    }

    public void Show(SetupStep step)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        _step = step;
        _checks = null;
        _pairing = null;
        _pairState = null;
        SuspendLayout();
        ClearBody();
        Title = SetupFlow.Title(step);
        _position.Text = SetupFlow.Position(step);
        _back.Visible = step is not (SetupStep.Welcome or SetupStep.Network or SetupStep.Done);
        _next.Visible = true;
        _next.Enabled = true;
        switch (step)
        {
            case SetupStep.Welcome:
                BuildWelcome();
                break;
            case SetupStep.Network:
                BuildNetwork();
                break;
            case SetupStep.SecureConnection:
                BuildSecureConnection();
                break;
            case SetupStep.Check:
                BuildCheck();
                break;
            case SetupStep.Pair:
                BuildPair();
                break;
            default:
                BuildDone();
                break;
        }

        ResumeLayout(true);
        ReflowAll();
    }

    private void GoBack()
    {
        var index = SetupFlow.Steps.ToList().IndexOf(_step);
        if (index > 1)
        {
            Show(SetupFlow.Steps[index - 1]);
        }
    }

    private void Primary(string text, Action action, bool enabled = true)
    {
        _next.Text = text;
        _next.Enabled = enabled;
        _onNext = action;
        _footer.PerformLayout();
    }

    // ---- 1. Welcome

    private void BuildWelcome()
    {
        Add(Ui.Text("Companion turns your iPhone into a touchpad and keyboard for this PC.", Theme.Heading), gap: 8);
        Add(Ui.CardOf(
            Point("Private", "Your iPhone talks to this PC directly over your Wi-Fi. Mouse movements and typing never go through the internet."),
            Point("You decide", "Every phone must be approved here, on the PC, before it can do anything."),
            Point("About 10 minutes", "Setup needs this PC and your iPhone on the same home Wi-Fi, and an email address for a free account that gives Companion a secure address.")));
        Primary("Get started", () =>
        {
            _host.BeginSetup();
            Show(SetupStep.Network);
        });
    }

    private static FlowLayoutPanel Point(string title, string text)
    {
        var heading = Ui.Text(title, Theme.Strong);
        heading.Margin = new Padding(0, 0, 0, 2);
        var body = Ui.Text(text, color: Theme.Muted);
        body.Margin = new Padding(0, 0, 0, 12);
        return Ui.Stack(heading, body);
    }

    // ---- 2. The network

    private void BuildNetwork()
    {
        var network = _host.DescribeNetwork();
        Add(Ui.Text("Companion lets phones connect only on networks you allow. Windows recognizes each network by its own ID, so a café's Wi-Fi with the same name doesn't count.", color: Theme.Muted), gap: 10);
        if (!network.Identified || network.Name is null)
        {
            var card = Ui.CardOf(new DotLabel { Text = "No home network found", Tone = Tone.Bad, Font = Theme.Strong }, Ui.Text(network.Problem ?? "Connect this PC to your home Wi-Fi or Ethernet, then check again."));
            card.Edge = Theme.Bad;
            Add(card);
            Primary("Check again", () => Show(SetupStep.Network));
            return;
        }

        if (network.Approved)
        {
            Add(Ui.CardOf(new DotLabel { Text = $"Phones may connect on “{network.Name}”", Tone = Tone.Good, Font = Theme.Strong }, Ui.Muted("You allowed this network already.")));
            Primary("Continue", () => Show(SetupStep.SecureConnection));
            return;
        }

        Add(Ui.CardOf(
            Ui.Text($"This PC is on “{network.Name}”.", Theme.Strong),
            Ui.Text("Allow it only if it is your own home network, not a café, hotel or office network.", color: Theme.Muted)));
        Primary($"Allow “{network.Name}”", () =>
        {
            if (_host.AllowCurrentNetwork() is { } problem)
            {
                ThemedDialog.Inform(_owner, "Network", problem);
            }

            Show(SetupStep.Network);
        });
    }

    // ---- 3. The secure connection

    private void BuildSecureConnection()
    {
        Add(Ui.Text("Safari needs a secure (HTTPS) address before it lets Companion use the keyboard and transfer text. Companion gets one for free and renews it by itself: a private name from dynv6 and a certificate from Let's Encrypt. Your iPhone still connects straight to this PC over your Wi-Fi.", color: Theme.Muted), gap: 10);
        if (_zones is null)
        {
            BuildConnectDynv6();
        }
        else
        {
            BuildChooseName();
        }
    }

    private void BuildConnectDynv6()
    {
        var open = new FlatButton("Open dynv6.com");
        open.Click += (_, _) => _host.OpenWebPage(Dynv6Home);
        Add(Ui.CardOf(
            Ui.Text("1  Create a free dynv6 account", Theme.Strong),
            Ui.Muted("Sign up with an email address you use (you confirm it by email). dynv6 is free; it may delete accounts that look unused."),
            Ui.Row(open)), gap: 10);

        var keys = new FlatButton("Open the Keys page");
        keys.Click += (_, _) => _host.OpenWebPage(Dynv6Keys);
        Add(Ui.CardOf(
            Ui.Text("2  Create a token", Theme.Strong),
            Ui.Muted("Signed in at dynv6, open Keys, add an HTTP token, and copy it. It lets Companion manage your dynv6 names; treat it like a password."),
            Ui.Row(keys)), gap: 10);

        var token = new TextBox
        {
            UseSystemPasswordChar = true,
            Font = Theme.Mono,
            BackColor = Theme.SurfacePressed,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Width = LogicalToDeviceUnits(360),
            Margin = new Padding(0, 4, 0, 4),
            AccessibleName = "dynv6 token",
            ShortcutsEnabled = true,
        };
        var status = Ui.Muted("Companion keeps it encrypted for your Windows account and never shows or logs it.");
        var connect = new FlatButton("Connect", ButtonKind.Primary);
        Add(Ui.CardOf(Ui.Text("3  Paste the token here", Theme.Strong), token, status, Ui.Row(connect)), gap: 10);

        var advanced = new FlatButton("I already have a certificate (advanced)…", ButtonKind.Quiet) { Margin = new Padding(0) };
        advanced.Click += (_, _) =>
        {
            switch (_host.ChooseCertificateFiles(_owner))
            {
                case null:
                    return; // Cancelled.
                case { Length: 0 }:
                    Show(SetupStep.Check);
                    return;
                case var problem:
                    ThemedDialog.Inform(_owner, "Certificate files", problem);
                    return;
            }
        };
        Add(Ui.Row(advanced));

        async void Connect()
        {
            var text = token.Text.Trim();
            if (text.Length < 10)
            {
                status.Text = "Paste the whole token from dynv6's Keys page.";
                status.ForeColor = Theme.Warning;
                return;
            }

            connect.Enabled = token.Enabled = false;
            status.ForeColor = Theme.Muted;
            status.Text = "Checking the token with dynv6…";
            ReflowAll();
            try
            {
                _zones = await _host.ConnectDynv6Async(text, _work!.Token);
                _terms = await _host.TermsOfServiceAsync(_work.Token).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null, TaskScheduler.Default);
                token.Text = string.Empty;
                Show(SetupStep.SecureConnection);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is DnsProviderException or HttpRequestException or IOException or UnauthorizedAccessException)
            {
                status.Text = $"That didn't work: {ex.Message}. Check the token and this PC's internet connection.";
                status.ForeColor = Theme.Bad;
                connect.Enabled = token.Enabled = true;
                ReflowAll();
            }
        }

        connect.Click += (_, _) => Connect();
        token.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Connect();
            }
        };
        _next.Visible = false;
    }

    private void BuildChooseName()
    {
        var choices = new List<RadioButton>();
        RadioButton Choice(string text, object tag) => new()
        {
            Text = text,
            Tag = tag,
            AutoSize = true,
            Font = Theme.Body,
            ForeColor = Theme.Text,
            Margin = new Padding(0, 2, 0, 4),
        };

        var create = Choice("Create a new private name for this PC (recommended)", "new");
        choices.Add(create);
        foreach (var zone in _zones!.Where(z => z.Name.EndsWith(Host.Https.Dynv6Account.Suffix, StringComparison.OrdinalIgnoreCase)))
        {
            choices.Add(Choice($"Use {zone.Name}", zone));
        }

        choices[choices.Count > 1 && _zones!.Count == 1 ? 1 : 0].Checked = true; // One existing name: use it.
        Add(Ui.CardOf([
            Ui.Text("Choose this PC's name", Theme.Strong),
            .. choices,
            Ui.Muted("A new name looks like pc-k7m2x9qa4t.dynv6.net and says nothing about you. It becomes public (all certificates are listed publicly) and points to this PC's address on your home network, which can't be reached from the internet."),
        ]), gap: 10);

        var agree = new CheckBox { Text = "I agree to the Let's Encrypt Subscriber Agreement", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
        var read = new FlatButton("Read the agreement", ButtonKind.Quiet) { Margin = new Padding(0), Visible = _terms is not null };
        read.Click += (_, _) => _host.OpenWebPage(_terms!);
        Add(Ui.CardOf(
            Ui.Text("Let's Encrypt", Theme.Strong),
            Ui.Muted("A free, non-profit certificate authority. Companion asks it for a certificate now and about every two months after that, by itself."),
            agree,
            Ui.Row(read)), gap: 10);

        var progress = Ui.Stack();
        var result = Ui.Text();
        result.Visible = false;
        Add(progress, gap: 6);
        Add(result);
        var other = new FlatButton("Use another token", ButtonKind.Quiet) { Margin = new Padding(0) };
        other.Click += (_, _) =>
        {
            _zones = null;
            Show(SetupStep.SecureConnection);
        };
        Add(Ui.Row(other));

        async void GetCertificate()
        {
            var choice = choices.First(c => c.Checked).Tag;
            _next.Enabled = false;
            agree.Enabled = false;
            foreach (var c in choices)
            {
                c.Enabled = false;
            }

            result.Visible = false;
            progress.Controls.Clear();
            try
            {
                var name = choice is Host.Https.Dynv6Zone zone ? zone.Name : null;
                if (name is null)
                {
                    progress.Controls.Add(new DotLabel { Text = "Creating your name at dynv6", Tone = Tone.Neutral });
                    ReflowAll();
                    name = (await _host.CreateNameAsync(_work!.Token)).Name;
                    MarkDone(progress);
                }

                var reporter = new Progress<IssueStep>(step =>
                {
                    MarkDone(progress);
                    progress.Controls.Add(new DotLabel { Text = SetupFlow.Describe(step), Tone = Tone.Neutral });
                    ReflowAll();
                });
                var outcome = await _host.GetCertificateAsync(name, reporter, _work!.Token);
                if (outcome.Result == RenewalResult.Issued)
                {
                    MarkDone(progress);
                    Finish(Tone.Good, $"Done. {outcome.Message} Companion renews it by itself.");
                    Primary("Continue", () => Show(SetupStep.Check));
                    return;
                }

                Finish(Tone.Bad, outcome.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is DnsProviderException or HttpRequestException or IOException or UnauthorizedAccessException)
            {
                Finish(Tone.Bad, $"That didn't work: {ex.Message}.");
            }

            agree.Enabled = true;
            foreach (var c in choices)
            {
                c.Enabled = true;
            }

            Primary("Try again", GetCertificate, agree.Checked);
        }

        void Finish(Tone tone, string text)
        {
            result.Text = text;
            result.ForeColor = tone == Tone.Good ? Theme.Good : Theme.Bad;
            result.Visible = true;
            ReflowAll();
        }

        agree.CheckedChanged += (_, _) => _next.Enabled = agree.Checked;
        Primary("Get certificate", GetCertificate, enabled: false);
    }

    private static void MarkDone(FlowLayoutPanel progress)
    {
        if (progress.Controls.Count > 0 && progress.Controls[^1] is DotLabel last)
        {
            last.Tone = Tone.Good;
        }
    }

    // ---- 4. Getting ready

    private void BuildCheck()
    {
        Add(Ui.Text("Companion starts and checks that your iPhone will be able to reach it.", color: Theme.Muted), gap: 10);
        _checks = new InfoTable();
        var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 4, 16, 4) };
        _checks.Dock = DockStyle.Top;
        card.Controls.Add(_checks);
        Add(card);
        Primary("Continue", () => Show(SetupStep.Pair), enabled: false);
        UpdateChecks();
        if (_host.Status.Phase is not (HostPhase.Running or HostPhase.Starting))
        {
            _ = StartAsync();
        }
    }

    private async Task StartAsync()
    {
        var result = await _host.StartHostAsync();
        if (!result.IsStarted && _step == SetupStep.Check)
        {
            Primary("Try again", () => _ = StartAsync());
        }

        UpdateChecks();
    }

    private void UpdateChecks()
    {
        if (_checks is null)
        {
            return;
        }

        var status = _host.Status;
        var rows = new List<OverviewRow>
        {
            status.Phase switch
            {
                HostPhase.Running => new OverviewRow("Companion", "Running", Tone.Good),
                HostPhase.Failed => new OverviewRow("Companion", $"Didn't start: {status.Problem}", Tone.Bad),
                _ => new OverviewRow("Companion", "Starting…", Tone.Neutral),
            },
        };
        if (status.Https is { Expires: { } expires } https)
        {
            rows.Add(new OverviewRow("Secure address", $"{https.HostName} · valid until {expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}", Tone.Good));
        }

        if (status.Phase == HostPhase.Running)
        {
            rows.Add(status switch
            {
                { NetworkNeedsApproval: true } or { LoopbackOnly: true } => new OverviewRow("Network", "Phones can't connect on this network yet", Tone.Bad),
                { NetworkName: { } name } => new OverviewRow("Network", $"Phones on “{name}” can connect", Tone.Good),
                _ => new OverviewRow("Network", "Checking…", Tone.Neutral),
            });
            rows.Add(_host.LastDns switch
            {
                { Status: DnsSyncStatus.InSync or DnsSyncStatus.Updated } => new OverviewRow("Address", "The name points to this PC", Tone.Good),
                { Status: DnsSyncStatus.Pending } => new OverviewRow("Address", "Updated; DNS is catching up (about a minute)", Tone.Neutral),
                { Status: DnsSyncStatus.Filtered } => new OverviewRow("Address", "Your router's DNS may hide this kind of address (DNS rebinding protection). If your iPhone can't connect, see Troubleshooting in the README.", Tone.Warning),
                { Status: DnsSyncStatus.Failed } report => new OverviewRow("Address", report.Message, Tone.Warning),
                null when status.Https?.Managed == true => new OverviewRow("Address", "Pointing the name at this PC…", Tone.Neutral),
                _ => new OverviewRow("Address", "Managed with your certificate files", Tone.Neutral),
            });
            var firewall = _host.DescribeFirewall();
            rows.Add(new OverviewRow("Windows Firewall", firewall.Text, firewall.Tone));
        }

        _checks.SetRows(rows);
        _next.Enabled = status is { Phase: HostPhase.Running, LoopbackOnly: false, NetworkNeedsApproval: false };
        if (status.Phase == HostPhase.Running)
        {
            Primary("Continue", () => Show(SetupStep.Pair), _next.Enabled);
        }

        ReflowAll();
    }

    // ---- 5. Pairing

    private void BuildPair()
    {
        Add(Ui.Text("Scan the code with your iPhone's Camera, open the link, and approve the request here. Use Safari on the iPhone.", color: Theme.Muted), gap: 8);
        _pairing = Add(new PairingPanel(_host));
        _pairing.Approved += _ =>
        {
            _pairState!.Text = "Paired. Waiting for your iPhone to connect…";
            ReflowAll();
        };
        _pairState = Add(Ui.Text(string.Empty, color: Theme.Muted));
        Primary("Continue", () => Show(SetupStep.Done), enabled: _host.Devices.Count > 0);
        _back.Visible = true;
        _pairing.NewCode();
        UpdatePairState();
    }

    private void UpdatePairState()
    {
        if (_pairState is null)
        {
            return;
        }

        if (_host.Status.ConnectedDevice is { } phone)
        {
            _connectedPhone = phone;
            _pairState.Text = $"{phone} is connected.";
            _pairState.ForeColor = Theme.Good;
        }

        _next.Enabled = _host.Devices.Count > 0;
        ReflowAll();
    }

    public void OnPairingRequested(PairingAttempt attempt) => _pairing?.OnRequested(attempt);

    public void OnPairingDecided(PairingAttempt attempt, PairingDecision decision)
    {
        _pairing?.OnDecided(attempt, decision);
        UpdatePairState();
    }

    public void OnPairingMessage(string text) => _pairing?.ShowMessage(text);

    /// <summary>A phone connected: during the pairing step, that's the confirmation the setup waits for.</summary>
    public void OnSessionStarted()
    {
        if (_step == SetupStep.Pair && _host.Devices.Count > 0)
        {
            UpdatePairState();
            Show(SetupStep.Done);
        }
    }

    // ---- 6. Done

    private void BuildDone()
    {
        var phone = _host.Status.ConnectedDevice ?? _connectedPhone;
        Add(Ui.CardOf(
            new DotLabel { Text = phone is null ? "Companion is ready" : $"{phone} is connected", Tone = Tone.Good, Font = Theme.Strong },
            Ui.Muted(phone is null ? "Open Companion's link on your iPhone to connect." : "Move your finger on the iPhone to move this PC's pointer.")), gap: 10);
        Add(Ui.CardOf(
            Point("On your iPhone", "In Safari, tap Share › Add to Home Screen. Companion then opens full screen and reconnects by itself."),
            Point("On this PC", "Companion lives in the notification area, next to the clock. Closing this window keeps it running; Quit Companion in its menu stops it.")), gap: 10);
        var startup = new CheckBox { Text = "Start Companion when I sign in to Windows", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Checked = false };
        Add(Ui.CardOf(startup, Ui.Muted("Off unless you tick it. You can change it later in Settings.")));
        Primary("Finish", () =>
        {
            _host.FinishSetup(startup.Checked);
            Finished?.Invoke();
        });
    }
}
