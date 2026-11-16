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
    private readonly IDialogs _dialogs;
    private readonly Label _position = Ui.Muted();
    private readonly FlatButton _back = new("Back", ButtonKind.Quiet);
    private readonly FlatButton _next = new("Continue", ButtonKind.Primary);
    private readonly Panel _footer = new() { Dock = DockStyle.Bottom, BackColor = Theme.Background };

    /// <summary>What Companion is busy with, beside the button that waits for it (in place of the step's position).</summary>
    private readonly DotLabel _waiting = new() { Visible = false, UseMnemonic = false, Font = Theme.Small, ForeColor = Theme.Muted };
    private SetupStep _step;
    private Action? _onNext;
    private CancellationTokenSource? _work;

    // Secure connection
    private IReadOnlyList<Host.Https.Dynv6Zone>? _zones;
    private Uri? _terms;

    /// <summary>The method chosen on the secure connection step (M1.9); null until the owner chooses.</summary>
    private ConnectionMethod? _choice;

    /// <summary>A resumed setup takes up the method chosen before, once; after that only the owner's choice counts.</summary>
    private bool _choiceRestored;

    // Check, trust and pairing
    private InfoTable? _checks;
    private OpenAppPanel? _openApp;

    /// <summary>
    /// M1.9: while the check step shows, the firewall row is read again every 2 seconds until Windows lets phones in, so
    /// answering Windows' prompt shows up without going Back. Only on this step, and only until then: no timer otherwise.
    /// </summary>
    private readonly System.Windows.Forms.Timer _firewallWatch = new() { Interval = 2000 };
    private TrustPanel? _trust;
    private PairingPanel? _pairing;
    private Label? _pairState;
    private string? _connectedPhone;

    public SetupPage(IDesktopHost host, IWin32Window owner, IDialogs dialogs)
        : base("Set up Companion")
    {
        _host = host;
        _owner = owner;
        _dialogs = dialogs;
        _firewallWatch.Tick += (_, _) => OnFirewallWatch();
        Disposed += (_, _) => _firewallWatch.Dispose();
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
        _footer.Controls.AddRange([_position, _back, _next, _waiting]);
        _footer.Layout += (_, _) => PlaceWaiting();
        AddFooter(_footer);
    }

    /// <summary>The footer's busy line (tests).</summary>
    internal DotLabel WaitingLine => _waiting;

    /// <summary>
    /// Shows what Companion is working on (a turning ring and <paramref name="text"/>) beside the button, or nothing.
    /// Every wait in the setup says so, so a step whose button is waiting never looks stuck.
    /// </summary>
    private void Waiting(string? text)
    {
        _waiting.Text = text ?? string.Empty;
        _waiting.AccessibleName = text;
        _waiting.Visible = text is not null;
        _waiting.Busy = text is not null;
        _position.Visible = text is null;
        PlaceWaiting();
    }

    private void PlaceWaiting()
    {
        if (!_waiting.Visible)
        {
            return;
        }

        var left = _back.Visible ? _back.Right : _footer.Padding.Left;
        var right = _next.Visible ? _next.Left : _footer.Width - _footer.Padding.Right;
        var room = Math.Max(right - left - LogicalToDeviceUnits(24), LogicalToDeviceUnits(80));
        _waiting.MaximumSize = new Size(room, 0);
        _waiting.Location = new Point(left + ((right - left - _waiting.Width) / 2), (_footer.Height - _waiting.Height) / 2);
    }

    /// <summary>The owner finished the setup (or, when adding Trusted HTTPS from Settings, finished or cancelled that).</summary>
    public event Action? Finished;

    public SetupStep Step => _step;

    /// <summary>M1.9: only the Trusted HTTPS part, started from Manage connection; it ends there again.</summary>
    public bool AddingTrusted { get; private set; }

    /// <summary>The method the steps follow: the one chosen here, else the one in use.</summary>
    private ConnectionMethod Method => _choice ?? _host.Connection.Active;

    /// <summary>The first-run setup at <paramref name="step"/> (also when resuming).</summary>
    public void ShowFirstRun(SetupStep step)
    {
        AddingTrusted = false;
        _choice = null; // Taken up again from the settings (a method chosen before) on the secure connection step.
        _choiceRestored = false;
        Show(step);
    }

    /// <summary>M1.9: set up Trusted HTTPS from Settings (the owner confirmed there); Back cancels.</summary>
    public void ShowTrustedSetup()
    {
        AddingTrusted = true;
        _choice = ConnectionMethod.Trusted;
        _zones = null;
        Show(SetupStep.SecureConnection);
    }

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
        else if (_step == SetupStep.GetApp)
        {
            _openApp?.Show(host.Status.BaseUri); // A restart may have just given it the address.
        }
    }

    public void Show(SetupStep step)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        if (_trust is not null)
        {
            _ = _trust.CloseAsync(); // The certificate is offered only while its step is on screen.
            _trust = null;
        }

        _step = step;
        _firewallWatch.Enabled = false;
        _openApp = null;
        _checks = null;
        _pairing = null;
        _pairState = null;
        SuspendLayout();
        ClearBody();
        Title = AddingTrusted ? "Set up Trusted HTTPS" : SetupFlow.Title(step);
        _position.Text = AddingTrusted ? string.Empty : SetupFlow.Position(step, Method);
        _back.Text = AddingTrusted && _zones is null ? "Cancel" : "Back";
        _back.Visible = AddingTrusted || step is not (SetupStep.Welcome or SetupStep.Network or SetupStep.Done);
        _next.Visible = true;
        _next.Enabled = true;
        Waiting(null);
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
            case SetupStep.TrustOnPhone:
                BuildTrustOnPhone();
                break;
            case SetupStep.GetApp:
                BuildGetApp();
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
        if (AddingTrusted)
        {
            if (_zones is not null)
            {
                _zones = null;
                Show(SetupStep.SecureConnection);
            }
            else
            {
                Finished?.Invoke(); // Cancelled: nothing was switched.
            }

            return;
        }

        if (_step == SetupStep.SecureConnection && _choice is not null && _zones is null)
        {
            _choice = null; // Back to the choice of method.
            Show(SetupStep.SecureConnection);
            return;
        }

        var previous = SetupFlow.Previous(_step, Method);
        if (previous != _step)
        {
            Show(previous);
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
            Point("About 10 minutes", "Setup needs this PC and your iPhone on the same home Wi-Fi. The recommended secure connection also needs an email address, for a free account.")));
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
        var connection = _host.Connection;
        if (!_choiceRestored)
        {
            _choiceRestored = true;
            if (!AddingTrusted && _choice is null && connection is { Active: ConnectionMethod.Local, LocalReady: true })
            {
                _choice = ConnectionMethod.Local; // A resumed setup that had chosen Local HTTPS.
            }
        }

        switch (_choice)
        {
            case null:
                BuildMethodChoice();
                return;
            case ConnectionMethod.Local:
                BuildLocalSetup(connection);
                return;
        }

        Add(Ui.Text("Companion gets a free, publicly trusted certificate and renews it by itself: a private name from dynv6 and a certificate from Let's Encrypt. Your iPhone still connects straight to this PC over your Wi-Fi.", color: Theme.Muted), gap: 10);
        if (_zones is null)
        {
            BuildConnectDynv6();
        }
        else
        {
            BuildChooseName();
        }
    }

    // ---- 3a. Choosing the method (M1.9)

    /// <summary>
    /// The two ways to a secure address, with what each asks of the owner. Trusted HTTPS is preselected (recommended,
    /// proven on a real iPhone); Local HTTPS is marked experimental: it has worked on one real iPhone so far.
    /// </summary>
    private void BuildMethodChoice()
    {
        Add(Ui.Text("Safari needs a secure (HTTPS) address before it lets Companion use the keyboard, transfer text and open from the Home Screen. Choose how this PC gets one. You can change it later in Settings.", color: Theme.Muted), gap: 10);
        RadioButton Option(string text, bool selected) => new()
        {
            Text = text,
            Checked = selected,
            AutoSize = true,
            Font = Theme.Strong,
            ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 0, 6),
        };

        var trustedCard = ConnectionPresenter.Trusted(_host.Connection);
        var localCard = ConnectionPresenter.Local(_host.Connection);
        var trusted = Option("Trusted HTTPS  (recommended)", selected: true);
        var local = Option("Local HTTPS  (experimental)", selected: false);
        Add(Ui.CardOf([trusted, Ui.Text(trustedCard.What), .. trustedCard.Tradeoffs.Select(t => (Control)Ui.Muted($"•  {t}"))]), gap: 10);
        var localOption = Ui.CardOf([local, Ui.Text(localCard.What), .. localCard.Tradeoffs.Select(t => (Control)Ui.Muted($"•  {t}"))]);
        localOption.Edge = Theme.Warning;
        Add(localOption);

        // Two cards, so each radio button sits in its own container: they don't uncheck each other by themselves.
        trusted.CheckedChanged += (_, _) => local.Checked = !trusted.Checked;
        local.CheckedChanged += (_, _) => trusted.Checked = !local.Checked;
        Primary("Continue", () =>
        {
            _choice = local.Checked ? ConnectionMethod.Local : ConnectionMethod.Trusted;
            if (_choice == ConnectionMethod.Trusted && _host.Connection.Active == ConnectionMethod.Local)
            {
                _host.SwitchMethod(ConnectionMethod.Trusted); // Changed their mind during the setup.
            }

            Show(SetupStep.SecureConnection);
        });
    }

    // ---- 3b. Local HTTPS (M1.9, experimental)

    private void BuildLocalSetup(ConnectionSetup connection)
    {
        Add(Ui.Text("Companion makes a certificate for this PC alone: no account, no internet. Next you install it on your iPhone and turn on full trust for it. Experimental.", color: Theme.Muted), gap: 10);
        if (connection.Local is { } made)
        {
            var fingerprint = Ui.Text(made.Fingerprint, Theme.Mono, Theme.Muted);
            Add(Ui.CardOf(
                new DotLabel { Text = "This PC's certificate is ready", Tone = Tone.Good, Font = Theme.Strong },
                Ui.Text($"Your iPhone will reach Companion at https://{made.HostName}:{_host.Status.BaseUri?.Port ?? CompanionServerOptions.DefaultPort}, on your home Wi-Fi only."),
                Ui.Muted($"Valid until {made.Expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Its fingerprint, to compare on the iPhone later:"),
                fingerprint), gap: 10);
            Primary("Continue", () =>
            {
                if (_host.Connection.Active != ConnectionMethod.Local && _host.SwitchMethod(ConnectionMethod.Local) is { } problem)
                {
                    _dialogs.Inform("Local HTTPS", problem);
                    return;
                }

                Show(SetupStep.Check);
            });
        }
        else
        {
            Add(Ui.CardOf(
                Ui.Text("What Companion does now", Theme.Strong),
                Ui.Muted("•  Makes a certificate for a random name like companion-k7m2xq.local, valid for about two years."),
                Ui.Muted("•  Destroys the key that signed it at once, so what your iPhone trusts can never vouch for anything else."),
                Ui.Muted("•  Keeps its own key encrypted for your Windows account; nothing secret goes to the iPhone.")), gap: 10);
            if (connection.LocalProblem is { } problem)
            {
                Add(Ui.Text($"The previous certificate can't be used: {problem}", color: Theme.Warning), gap: 10);
            }

            Primary("Make this PC's certificate", () =>
            {
                var made = _host.MakeLocalCertificate(replace: connection.LocalProblem is not null) ?? _host.SwitchMethod(ConnectionMethod.Local);
                if (made is not null)
                {
                    _dialogs.Inform("Local HTTPS", made);
                }

                Show(SetupStep.SecureConnection);
            });
        }

        var other = new FlatButton("Use Trusted HTTPS instead", ButtonKind.Quiet) { Margin = new Padding(0) };
        other.Click += (_, _) =>
        {
            _choice = null;
            if (_host.Connection.Active == ConnectionMethod.Local)
            {
                _host.SwitchMethod(ConnectionMethod.Trusted);
            }

            Show(SetupStep.SecureConnection);
        };
        Add(Ui.Row(other));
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
                case { Length: 0 } when AddingTrusted:
                    Finished?.Invoke(); // Companion restarts with the files.
                    return;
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
            Waiting("Checking the token with dynv6…");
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
                Waiting(null);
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
            Waiting("Getting your certificate: usually 1 to 3 minutes…");
            try
            {
                var name = choice is Host.Https.Dynv6Zone zone ? zone.Name : null;
                if (name is null)
                {
                    progress.Controls.Add(new DotLabel { Text = "Creating your name at dynv6", Tone = Tone.Neutral, Busy = true });
                    ReflowAll();
                    name = (await _host.CreateNameAsync(_work!.Token)).Name;
                    MarkDone(progress);
                }

                var reporter = new Progress<IssueStep>(step =>
                {
                    MarkDone(progress);
                    progress.Controls.Add(new DotLabel { Text = SetupFlow.Describe(step), Tone = Tone.Neutral, Busy = true });
                    ReflowAll();
                });
                var outcome = await _host.GetCertificateAsync(name, reporter, _work!.Token);
                if (outcome.Result == RenewalResult.Issued)
                {
                    MarkDone(progress);
                    if (AddingTrusted)
                    {
                        Finish(Tone.Good, $"Done. {outcome.Message} Companion now uses Trusted HTTPS and renews it by itself; pair your iPhone again at {name}.");
                        _back.Visible = false;
                        Primary("Done", () => Finished?.Invoke());
                        return;
                    }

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
            Waiting(null);
            if (tone != Tone.Good && progress.Controls.Count > 0 && progress.Controls[^1] is DotLabel stopped)
            {
                stopped.Busy = false; // The step that failed stops turning; the message below says why.
                stopped.Tone = Tone.Bad;
            }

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
            last.Busy = false;
            last.Tone = Tone.Good;
        }
    }

    // ---- 4. Getting ready

    private void BuildCheck()
    {
        Add(Ui.Text("Companion starts and checks that your iPhone will be able to reach it.", color: Theme.Muted), gap: 10);
        _checks = new InfoTable { NeutralIsBusy = true }; // A grey row here is one still being checked.
        var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 4, 16, 4) };
        _checks.Dock = DockStyle.Top;
        card.Controls.Add(_checks);
        Add(card);
        Primary("Continue", () => Show(SetupFlow.Next(SetupStep.Check, Method)), enabled: false);
        _firewallWatch.Enabled = true; // Until Windows Firewall lets phones in (the owner answers its prompt meanwhile).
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
            var until = expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            rows.Add(new OverviewRow("Secure address", https.Method == HttpsMethod.Local ? $"{https.HostName} · this PC's own certificate, valid until {until}" : $"{https.HostName} · valid until {until}", Tone.Good));
        }

        if (status.Phase == HostPhase.Running)
        {
            rows.Add(status switch
            {
                { NetworkNeedsApproval: true } or { LoopbackOnly: true } => new OverviewRow("Network", "Phones can't connect on this network yet", Tone.Bad),
                { NetworkName: { } name } => new OverviewRow("Network", $"Phones on “{name}” can connect", Tone.Good),
                _ => new OverviewRow("Network", "Checking…", Tone.Neutral),
            });
            rows.Add(status.Https is { Method: HttpsMethod.Local } local ? local switch
            {
                // Local HTTPS: the name is answered on the Wi-Fi itself (mDNS); no DNS provider is involved.
                { Problem: { } problem } => new OverviewRow("Address", $"iPhones may not find this PC by name: {problem}", Tone.Warning),
                _ when status.LoopbackOnly => new OverviewRow("Address", "Not answered: Companion runs on this PC only", Tone.Warning),
                _ => new OverviewRow("Address", $"Your iPhone can find {local.HostName} on this Wi-Fi", Tone.Good),
            } : _host.LastDns switch
            {
                { Status: DnsSyncStatus.InSync or DnsSyncStatus.Updated } => new OverviewRow("Address", "The name points to this PC", Tone.Good),
                { Status: DnsSyncStatus.Pending } => new OverviewRow("Address", "Updated; DNS is catching up (about a minute)", Tone.Neutral),
                { Status: DnsSyncStatus.Filtered } => new OverviewRow("Address", "Your router's DNS may hide this kind of address (DNS rebinding protection). If your iPhone can't connect, see Troubleshooting in the README.", Tone.Warning),
                { Status: DnsSyncStatus.Failed } report => new OverviewRow("Address", report.Message, Tone.Warning),
                null when status.Https?.Managed == true => new OverviewRow("Address", "Pointing the name at this PC…", Tone.Neutral),
                _ => new OverviewRow("Address", "Managed with your certificate files", Tone.Neutral),
            });
            var firewall = _host.DescribeFirewall();
            _firewallTone = firewall.Tone;
            rows.Add(new OverviewRow("Windows Firewall", firewall.Text, firewall.Tone));
        }

        _checks.SetRows(rows);
        _next.Enabled = status is { Phase: HostPhase.Running, LoopbackOnly: false, NetworkNeedsApproval: false };
        if (status.Phase == HostPhase.Running)
        {
            Primary("Continue", () => Show(SetupFlow.Next(SetupStep.Check, Method)), _next.Enabled);
        }

        Waiting(CheckWaitingFor(status, rows));
        ReflowAll();
    }

    /// <summary>
    /// What Getting ready still waits for, in the owner's words, or null when nothing is pending: everything is green, or
    /// a red row needs the owner (it says what to do; a turning ring there would suggest waiting helps).
    /// </summary>
    internal static string? CheckWaitingFor(HostStatus status, IReadOnlyList<OverviewRow> rows)
    {
        if (status.Phase == HostPhase.Failed || rows.Any(r => r.Tone == Tone.Bad))
        {
            return null;
        }

        if (status.Phase != HostPhase.Running)
        {
            return "Starting Companion…";
        }

        var pending = rows.Where(r => r.Tone == Tone.Neutral).Select(r => r.Label).ToList();
        if (pending.Count == 0)
        {
            return null;
        }

        if (pending is ["Windows Firewall"])
        {
            return "Waiting for Windows Firewall: answer its question when it appears…";
        }

        static string Words(string label) => label switch
        {
            "Windows Firewall" => label,
            _ => "the " + label.ToLowerInvariant(),
        };

        return pending.Count == 1
            ? $"Still checking {Words(pending[0])}…"
            : $"Still checking {string.Join(", ", pending.SkipLast(1).Select(Words))} and {Words(pending[^1])}…";
    }

    // ---- 4b. Trusting this PC on the iPhone (Local HTTPS, M1.9)

    private void BuildTrustOnPhone()
    {
        Add(Ui.Text("Your iPhone has to trust this PC's certificate before Safari will open Companion. You do it once, on the iPhone; Companion can't and won't do it for you.", color: Theme.Muted), gap: 10);
        _trust = Add(new TrustPanel(_host, _owner, _dialogs));
        _ = _trust.OpenAsync();
        Primary("I've trusted it on my iPhone", () => Show(SetupStep.GetApp));
    }

    private Tone? _firewallTone;

    /// <summary>Whether the check step is still waiting to see Windows Firewall let phones in (tests).</summary>
    internal bool WatchingFirewall => _firewallWatch.Enabled;

    /// <summary>The firewall watch's tick: read the checks again; stop once the firewall lets phones in, or off this step.</summary>
    internal void OnFirewallWatch()
    {
        if (_step != SetupStep.Check)
        {
            _firewallWatch.Enabled = false;
            return;
        }

        UpdateChecks();
        if (_host.Status.Phase == HostPhase.Running && _firewallTone == Tone.Good)
        {
            _firewallWatch.Enabled = false;
        }
    }

    // ---- 4c. Companion on the iPhone's Home Screen (M1.9)

    /// <summary>
    /// The app first, pairing second: the Home Screen app keeps its own pairing and settings (separate from Safari's),
    /// so it pairs from inside itself, at the next step. This code only opens the page; it carries no pairing token.
    /// </summary>
    private void BuildGetApp()
    {
        Add(Ui.Text("Companion works best from your iPhone's Home Screen: full screen, with its own icon. Add it there first, then pair from it.", color: Theme.Muted), gap: 10);
        _openApp = Add(new OpenAppPanel());
        _openApp.Show(_host.Status.BaseUri);
        Add(Ui.Muted("Prefer Safari? Skip adding it and pair in Safari instead: the app will offer that choice."));
        Primary("Continue", () => Show(SetupStep.Pair));
    }

    /// <summary>An iPhone downloaded the certificate while the trust step is open.</summary>
    public void OnCertificateDownloaded() => _trust?.OnDownloaded();

    /// <summary>The window was hidden or shown again: the trust step stops or resumes offering the certificate.</summary>
    public void WindowVisible(bool visible)
    {
        if (_trust is null)
        {
            return;
        }

        _ = visible ? _trust.OpenAsync() : _trust.CloseAsync();
    }

    // ---- 5. Pairing

    private void BuildPair()
    {
        Add(Ui.Text("Open Companion from your iPhone's Home Screen. When its request appears here, compare the code and approve it.", color: Theme.Muted), gap: 8);
        _pairing = Add(new PairingPanel(_host));
        _pairing.Approved += _ =>
        {
            _pairState!.Text = "Paired. Waiting for your iPhone to connect…";
            Waiting("Waiting for your iPhone to connect…");
            ReflowAll();
        };
        _pairState = Add(Ui.Text(string.Empty, color: Theme.Muted));
        Primary("Continue", () => Show(SetupStep.Done), enabled: _host.Devices.Count > 0);
        _back.Visible = true;
        Waiting(WaitingForRequest);
        _pairing.NewCode();
        UpdatePairState();
    }

    private const string WaitingForRequest = "Waiting for your iPhone's request…";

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
            Waiting(null);
        }

        _next.Enabled = _host.Devices.Count > 0;
        ReflowAll();
    }

    public void OnPairingRequested(PairingAttempt attempt)
    {
        _pairing?.OnRequested(attempt);
        if (_step == SetupStep.Pair)
        {
            Waiting(null); // Now it is the owner's turn: compare the code, then Approve or Deny.
        }
    }

    public void OnPairingDecided(PairingAttempt attempt, PairingDecision decision)
    {
        _pairing?.OnDecided(attempt, decision);
        if (_step == SetupStep.Pair && decision != PairingDecision.Approved && _host.Status.ConnectedDevice is null)
        {
            Waiting(WaitingForRequest); // Denied, timed out or withdrawn: the next request is awaited again.
        }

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
            Point("On your iPhone", "Open Companion from your Home Screen whenever you want to use it."),
            Point("On this PC", "Companion lives in the notification area, next to the clock. Closing this window keeps it running; Quit Companion in its menu stops it.")), gap: 10);
        var startup = new CheckBox { Text = "Start Companion when I sign in to Windows", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Checked = false, Enabled = _host.StartupChangeable };
        Add(Ui.CardOf(startup, Ui.Muted(_host.StartupChangeable ? "Off unless you tick it. You can change it later in Settings." : SettingsPage.StartupLockedNote)));
        Primary("Finish", () =>
        {
            _host.FinishSetup(startup.Checked);
            Finished?.Invoke();
        });
    }
}
