using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Companion.Core.Buttons;
using Companion.Core.Keyboard;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Desktop;
using Companion.Host.Https;
using Companion.Host.LocalHttps;

namespace Companion.Host.Tests;

/// <summary>
/// A stand-in for the tray app behind the window (M1.7): canned status, devices and setup answers, and a record of
/// what the window asked for. No host, network, registry or certificate is touched.
/// </summary>
internal sealed class FakeDesktopHost : IDesktopHost
{
    public HostStatus Status { get; set; } = DesktopUiTests.Running();

    public StartupState Startup { get; set; } = StartupState.Off;

    public string? StartupOtherPath { get; set; }

    public bool StartupChangeable { get; set; } = true;

    public string Version => "0.1.0-alpha.1";

    public List<ActivityEntry> Log { get; } = [];

    public IReadOnlyList<ActivityEntry> Activity => Log;

    public List<TrustedDevice> TrustedDevices { get; } = [];

    public IReadOnlyList<TrustedDevice> Devices => TrustedDevices;

    public string? ActiveDeviceId { get; set; }

    public int DeviceCapacity => 4;

    public List<PairingAttempt> Pending { get; } = [];

    public IReadOnlyList<PairingAttempt> PendingPairings => Pending;

    public List<string> Calls { get; } = [];

    public PairingCode? Code { get; set; } = new(new Uri("https://pc-k7m2x9qa4t.dynv6.net:47615/#pair=example"), "12345678", DateTimeOffset.UtcNow.AddMinutes(5));

    public PairingCodeProblem NewPairingCode(out PairingCode? code)
    {
        Calls.Add("NewPairingCode");
        code = Code;
        return code is null ? PairingCodeProblem.DeviceLimit : PairingCodeProblem.None;
    }

    public bool Decide(PairingAttempt attempt, bool approve)
    {
        Calls.Add(approve ? "Approve" : "Deny");
        return approve ? attempt.Approve() : attempt.Deny();
    }

    public (string Text, bool Serious)? Revoke(TrustedDevice device)
    {
        Calls.Add($"Revoke {device.DeviceId}");
        return ("Revoked.", false);
    }

    public (string Text, bool Serious)? RevokeAll()
    {
        Calls.Add("RevokeAll");
        return ("Revoked all.", false);
    }

    public void Retry() => Calls.Add("Retry");

    public void AllowNetwork() => Calls.Add("AllowNetwork");

    public void Restart() => Calls.Add("Restart");

    public void SetStartWithWindows(bool on) => Calls.Add($"StartWithWindows {on}");

    public bool ScreenPreview { get; set; }

    public void SetScreenPreview(bool on)
    {
        Calls.Add($"ScreenPreview {on}");
        ScreenPreview = on;
    }

    public Companion.Core.Photos.PhotoSettings Photos { get; set; } = new(true, @"C:\Users\someone\Pictures\Companion", Companion.Core.Photos.PhotoAfterReceive.Open);

    public void SetPhotos(Companion.Core.Photos.PhotoSettings photos)
    {
        Calls.Add($"Photos {photos.Enabled} {photos.After}");
        Photos = photos;
    }

    /// <summary>What the folder picker "chose" (null: cancelled); a problem string to return instead, when set.</summary>
    public string? PhotoFolderChoice { get; set; }

    public string? ChoosePhotoFolder(IWin32Window owner)
    {
        Calls.Add("ChoosePhotoFolder");
        if (PhotoFolderChoice is null)
        {
            return null;
        }

        Photos = Photos with { Folder = PhotoFolderChoice };
        return string.Empty;
    }

    public void OpenPhotoFolder() => Calls.Add("OpenPhotoFolder");

    public IReadOnlyList<OutboxItem> Outbox { get; set; } = [];

    public bool PhoneTakesFiles { get; set; }

    public string SendToPhone(IReadOnlyList<string> paths)
    {
        Calls.Add($"SendToPhone {paths.Count}");
        return $"{paths.Count} items wait for your iPhone.";
    }

    public string? ChooseFilesToSend(IWin32Window? owner)
    {
        Calls.Add("ChooseFilesToSend");
        return null;
    }

    public void CancelSend(int id) => Calls.Add($"CancelSend {id}");

    public void CancelAllSends() => Calls.Add("CancelAllSends");

    public void ClearSent() => Calls.Add("ClearSent");

    public Companion.Windows.Shell.SendToState SendToMenu { get; set; } = Companion.Windows.Shell.SendToState.Off;

    public bool SendToMenuChangeable { get; set; } = true;

    public string? SetSendToMenu(bool on)
    {
        Calls.Add($"SendToMenu {on}");
        SendToMenu = on ? Companion.Windows.Shell.SendToState.On : Companion.Windows.Shell.SendToState.Off;
        return null;
    }

    public bool NotifyPhone { get; set; } = true;

    public void SetNotifyPhone(bool on)
    {
        Calls.Add($"NotifyPhone {on}");
        NotifyPhone = on;
    }

    public bool CanNotify { get; set; } = true;

    public IReadOnlyList<string> NotifiedDevices { get; set; } = [];

    // M2.5
    public IReadOnlyList<Companion.Core.Buttons.ButtonDefinition> Buttons { get; set; } = [];

    public string? SaveProblem { get; set; }

    public string? SaveButtons(IReadOnlyList<Companion.Core.Buttons.ButtonDefinition> buttons)
    {
        Calls.Add($"SaveButtons {buttons.Count}");
        if (SaveProblem is null)
        {
            Buttons = [.. buttons];
        }

        return SaveProblem;
    }

    public System.Drawing.Image? ButtonIcon(Companion.Core.Buttons.ButtonKind kind, string path) => null;

    public string? NextTarget { get; set; }

    public string? ChooseButtonTarget(IWin32Window owner, Companion.Core.Buttons.ButtonKind kind)
    {
        Calls.Add($"ChooseButtonTarget {kind}");
        return NextTarget;
    }

    public bool NowPlaying { get; set; } = true;

    public void SetNowPlaying(bool on)
    {
        Calls.Add($"NowPlaying {on}");
        NowPlaying = on;
    }

    public bool PowerFromPhone { get; set; } = true;

    public void SetPowerFromPhone(bool on)
    {
        Calls.Add($"PowerFromPhone {on}");
        PowerFromPhone = on;
    }

    public Companion.Host.PowerPending? PowerPending { get; set; }

    public List<DesktopOffer> OfferList { get; } = [];

    public IReadOnlyList<DesktopOffer> Offers => OfferList;

    public string? AcceptOffer(DesktopOffer offer)
    {
        Calls.Add($"AcceptOffer {offer.Kind}");
        return null;
    }

    public void DismissOffer(DesktopOffer offer)
    {
        Calls.Add($"DismissOffer {offer.Kind}");
        OfferList.Remove(offer);
    }

    public string? InstalledFolder { get; set; }

    public bool CanInstall { get; set; }

    public string? InstallHere()
    {
        Calls.Add("Install");
        return null;
    }

    public void Uninstall() => Calls.Add("Uninstall");

    public bool UpdateChecks { get; set; }

    public void SetUpdateChecks(bool on)
    {
        Calls.Add($"UpdateChecks {on}");
        UpdateChecks = on;
    }

    public string CancelPower()
    {
        Calls.Add("CancelPower");
        PowerPending = null;
        return "Cancelled: this PC stays on.";
    }

    public string ForgetNetworks() => "Forgot.";

    public void OpenDataFolder() => Calls.Add("OpenDataFolder");

    public Task<string> RenewCertificateAsync()
    {
        Calls.Add("Renew");
        return Task.FromResult("Renewed.");
    }

    public string? ChooseCertificateFiles(IWin32Window owner) => null;

    public void OpenCertificateFolder() => Calls.Add("OpenCertificateFolder");

    public InstallState Install { get; set; } = InstallState.Ready;

    public CurrentNetwork Network { get; set; } = new("Home Wi-Fi", "Wi-Fi", Approved: false, Identified: true, null, Companion.Windows.Networking.FirewallProfiles.Private);

    public CurrentNetwork DescribeNetwork() => Network;

    public string? AllowCurrentNetwork()
    {
        Calls.Add("AllowCurrentNetwork");
        Network = Network with { Approved = true };
        return null;
    }

    public FirewallView Firewall { get; set; } = new(Tone.Neutral, "Windows may ask whether Companion may use the network. Choose Allow.");

    public FirewallView DescribeFirewall() => Firewall;

    public IReadOnlyList<Dynv6Zone> Zones { get; set; } = [];

    public Task<IReadOnlyList<Dynv6Zone>> ConnectDynv6Async(string token, CancellationToken cancellationToken)
    {
        Calls.Add("ConnectDynv6");
        return Task.FromResult(Zones);
    }

    public Task<Dynv6Zone> CreateNameAsync(CancellationToken cancellationToken) => Task.FromResult(new Dynv6Zone(1, "pc-k7m2x9qa4t.dynv6.net", null));

    public Task<Uri?> TermsOfServiceAsync(CancellationToken cancellationToken) => Task.FromResult<Uri?>(new Uri("https://letsencrypt.org/repository/"));

    /// <summary>When set, a certificate request waits for it (tests look at the window meanwhile).</summary>
    public TaskCompletionSource<RenewalOutcome>? CertificateGate { get; set; }

    /// <summary>The progress of the last certificate request (tests report its steps).</summary>
    public IProgress<IssueStep>? CertificateProgress { get; private set; }

    public Task<RenewalOutcome> GetCertificateAsync(string hostName, IProgress<IssueStep> progress, CancellationToken cancellationToken)
    {
        Calls.Add($"GetCertificate {hostName}");
        CertificateProgress = progress;
        if (CertificateGate is { } gate)
        {
            return gate.Task;
        }

        return Task.FromResult(new RenewalOutcome(RenewalResult.Issued, "New certificate."));
    }

    public Task<HostStartResult> StartHostAsync()
    {
        Calls.Add("StartHost");
        return Task.FromResult(HostStartResult.Started);
    }

    public DnsSyncReport? LastDns { get; set; } = new(DnsSyncStatus.InSync, "points to this PC");

    public void BeginSetup() => Calls.Add("BeginSetup");

    public void FinishSetup(bool startWithWindows) => Calls.Add($"FinishSetup {startWithWindows}");

    public void OpenWebPage(Uri page) => Calls.Add($"Open {page}");

    // ---- M1.9: connection methods, networks, technical details

    public static readonly LocalTrustInfo SampleLocal = new(
        "companion-k7m2xq.local",
        "9B E0 AC 3B 62 6D 5D EB DD AE 5C 69 F8 F0 99 1D D5 DD AE 32 D8 45 DF AC D8 7A 24 C3 16 3F 19 26",
        "Companion on DESKTOP-TEST (2026-11-14)",
        DateTimeOffset.UtcNow.AddDays(-1),
        DateTimeOffset.UtcNow.AddDays(799));

    public ConnectionSetup Connection { get; set; } = new(ConnectionMethod.Trusted, TrustedKind.Managed, TrustedReady: true, "pc-k7m2x9qa4t.dynv6.net", null, null);

    public string? SwitchMethod(ConnectionMethod method)
    {
        Calls.Add($"SwitchMethod {method}");
        Connection = Connection with { Active = method };
        return null;
    }

    public string? MakeLocalCertificate(bool replace)
    {
        Calls.Add($"MakeLocalCertificate {replace}");
        Connection = Connection with { Local = SampleLocal };
        return null;
    }

    public CertificateDownloadResult? Download { get; set; } = new(new CertificateDownloadLink(new Uri("http://192.168.1.20:52814/AAAAAAAAAAAAAAAAAAAAAA/Companion.cer"), DateTimeOffset.UtcNow.AddMinutes(10), SampleLocal.Fingerprint), null);

    public Task<CertificateDownloadResult> OpenCertificateDownloadAsync()
    {
        Calls.Add("OpenCertificateDownload");
        return Task.FromResult(Download!);
    }

    public Task CloseCertificateDownloadAsync()
    {
        Calls.Add("CloseCertificateDownload");
        return Task.CompletedTask;
    }

    public string? SaveCertificateFile(IWin32Window owner) => null;

    public List<AllowedNetworkView> Networks { get; } = [new(Guid.Parse("6b1f3c1e-0000-4000-8000-000000000001"), "Home Wi-Fi", DateTimeOffset.UtcNow.AddDays(-20), Current: true)];

    public IReadOnlyList<AllowedNetworkView> AllowedNetworks => Networks;

    public string ForgetNetwork(Guid networkId)
    {
        Calls.Add($"ForgetNetwork {networkId}");
        Networks.RemoveAll(n => n.Id == networkId);
        return "Forgot that network.";
    }

    public IReadOnlyList<TechnicalDetail> TechnicalDetails { get; set; } =
    [
        new("Version", "0.1.0-alpha.4 (abc1234)"),
        new("Address", "https://pc-k7m2x9qa4t.dynv6.net:47615"),
        new("Data folder", @"C:\Users\someone\AppData\Local\Companion"),
    ];
}

/// <summary>
/// M1.7: the desktop window over a fake host, built but never shown (no window appears on the desktop). Checks the
/// pages build and behave; an opt-in test renders every page to PNG for review (COMPANION_UI_SNAPSHOTS=&lt;folder&gt;).
/// </summary>
public sealed class DesktopUiTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    internal static HostStatus Running(string? phone = null) => new(
        HostPhase.Running, null, null, new Uri("https://pc-k7m2x9qa4t.dynv6.net:47615/"), "pc-k7m2x9qa4t.dynv6.net", Now.AddDays(80),
        false, "Home Wi-Fi", false, LanAccessState.Open, phone, 2, false, false,
        new HttpsHealth("pc-k7m2x9qa4t.dynv6.net", Now.AddDays(80), Managed: true, Now.AddDays(50)));

    private static FakeDesktopHost HostWithDevices()
    {
        var host = new FakeDesktopHost { Status = Running("iPhone · Home Screen"), ActiveDeviceId = "a" };
        host.TrustedDevices.Add(new TrustedDevice("a", "iPhone · Home Screen", Now.AddDays(-3), Now, Now.AddDays(90), true));
        host.TrustedDevices.Add(new TrustedDevice("b", "iPad · Safari", Now.AddDays(-40), Now.AddDays(-12), Now.AddDays(78), true));
        host.Log.Add(new ActivityEntry(Now.AddMinutes(-9), Tone.Good, "Paired “iPhone · Home Screen”."));
        host.Log.Add(new ActivityEntry(Now.AddMinutes(-8), Tone.Good, "Connected: “iPhone · Home Screen” from 192.168.1.23."));
        host.Log.Add(new ActivityEntry(Now.AddMinutes(-2), Tone.Neutral, "DNS: pc-k7m2x9qa4t.dynv6.net points to this PC (192.168.1.20)."));
        host.Log.Add(new ActivityEntry(Now, Tone.Warning, "The PC's address changed (1 phone(s) disconnected). Companion restarts on the new one once the network settles."));
        return host;
    }

    internal static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("UI test failed on the STA thread.", failure);
        }
    }

    private static MainWindow Build(FakeDesktopHost host, bool render = false)
    {
        var window = new MainWindow(host, TrayIcons.LoadMark(new Size(32, 32)));
        if (render)
        {
            // Painted for real, but far off-screen, never activated and not in the taskbar.
            window.RenderOnly = true;
            window.ShowInTaskbar = false;
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.Show();
        }

        _ = window.Handle; // Create the handles; the other tests never show anything.
        window.Navigate(PageKind.Overview);
        return window;
    }

    [Fact]
    public void Every_page_builds_and_navigates_without_showing_a_window()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            foreach (var page in Enum.GetValues<PageKind>())
            {
                window.Navigate(page);
                Assert.Equal(page, window.CurrentPage);
            }

            Assert.False(window.Visible);
            Assert.Contains("NewPairingCode", host.Calls); // Opening Pair a phone shows a fresh code.
        });
    }

    [Fact]
    public void After_an_install_the_Overview_confirms_it_until_the_owner_puts_it_away()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            host.OfferList.Add(TrayApplication.InstalledNote("0.1.0-alpha.8 (47481bd)"));
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            window.Navigate(PageKind.Overview); // A page refreshes when it shows.

            var title = Descendants(window).OfType<Label>().Single(l => l.Text == "Companion 0.1.0-alpha.8 is installed");
            var card = Assert.IsType<Card>(title.Parent?.Parent);
            Assert.Equal(Theme.Good, card.Edge);
            Assert.Contains(AllText(card), t => t.StartsWith("From now on, open it from the Start menu;", StringComparison.Ordinal));
            Assert.Equal(["OK"], Descendants(card).OfType<FlatButton>().Select(b => b.Text)); // A confirmation: no Install, no Not now.

            Descendants(card).OfType<FlatButton>().Single().Press();
            Assert.Equal(["DismissOffer Installed"], host.Calls.Where(c => c.Contains("Offer", StringComparison.Ordinal)));
            window.Navigate(PageKind.Settings);
            window.Navigate(PageKind.Overview);
            Assert.DoesNotContain("Companion 0.1.0-alpha.8 is installed", AllText(window));
        });
    }

    [Fact]
    public void Screen_preview_is_off_until_the_owner_ticks_it_and_says_who_is_viewing()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            var box = Descendants(window).OfType<CheckBox>().Single(c => c.Text == "Let paired iPhones see this PC's screen");
            Assert.False(box.Checked);
            Assert.Contains(AllText(window), t => t.StartsWith("Off: iPhones can't see this PC's screen", StringComparison.Ordinal));

            box.Checked = true; // The owner's click.
            Assert.Equal(["ScreenPreview True"], host.Calls.Where(c => c.StartsWith("ScreenPreview", StringComparison.Ordinal)));

            host.Status = host.Status with { ScreenPreviewEnabled = true, ScreenViewer = "iPhone · Home Screen" };
            window.Navigate(PageKind.Settings); // A page refreshes when it shows (ShowStatus does it only for a visible window).
            Assert.True(box.Checked);
            Assert.Contains(AllText(window), t => t == "iPhone · Home Screen is viewing your screen now. Untick the box to stop it at once.");
            window.Navigate(PageKind.Overview);
            Assert.Contains(
                new OverviewRow("Screen Preview", "iPhone · Home Screen is viewing your screen", Tone.Warning),
                Descendants(window).OfType<InfoTable>().SelectMany(t => t.Rows));

            // Refreshing the page never clicks the box by itself.
            window.Navigate(PageKind.Settings);
            Assert.Single(host.Calls, c => c.StartsWith("ScreenPreview", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Photos_are_on_and_open_by_default_and_every_choice_is_the_owners_click()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            var box = Descendants(window).OfType<CheckBox>().Single(c => c.Text == "Let paired iPhones send photos and videos to this PC");
            var choices = Descendants(window).OfType<RadioButton>().Where(r => r.Text.StartsWith("Open them", StringComparison.Ordinal) || r.Text.StartsWith("Show them", StringComparison.Ordinal) || r.Text.StartsWith("Only save", StringComparison.Ordinal)).ToList();
            Assert.True(box.Checked);
            Assert.Equal([true, false, false], choices.Select(c => c.Checked));
            Assert.Contains(AllText(window), t => t.StartsWith("On: on your iPhone, open Transfer › Photos", StringComparison.Ordinal));
            Assert.Contains(AllText(window), t => t.StartsWith("Saved in ", StringComparison.Ordinal));
            Assert.DoesNotContain(AllText(window), t => t.Contains(":\\", StringComparison.Ordinal)); // The folder in words, never a path.
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("Photos", StringComparison.Ordinal)); // Showing the page changes nothing.

            choices[2].Checked = true; // The owner's clicks.
            box.Checked = false;
            Assert.Equal(["Photos True Save", "Photos False Save"], host.Calls.Where(c => c.StartsWith("Photos", StringComparison.Ordinal)));
            window.Navigate(PageKind.Settings);
            Assert.Contains(AllText(window), t => t.StartsWith("Off: iPhones can't send photos or videos to this PC", StringComparison.Ordinal));

            Click(window, "Open folder");
            host.PhotoFolderChoice = @"D:\iPhone";
            Click(window, "Change folder…");
            Assert.Contains("OpenPhotoFolder", host.Calls);
            Assert.Contains("ChoosePhotoFolder", host.Calls);
            Assert.Contains(AllText(window), t => t == "Saved in “iPhone” on drive D:");
        });
    }

    [Fact]
    public void Devices_show_names_and_state_but_no_ids()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Devices);
            var texts = AllText(window);
            Assert.Contains("iPhone · Home Screen", texts);
            Assert.Contains("Connected now", texts);
            Assert.Contains("Not connected", texts);
            Assert.DoesNotContain(texts, t => t.Contains("trusted-devices", StringComparison.OrdinalIgnoreCase) || t == "a" || t == "b");
        });
    }

    [Fact]
    public void A_pairing_request_is_decided_only_by_a_click()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            var pairing = new PairingService(TimeProvider.System, TimeSpan.FromMinutes(5));
            var attempt = pairing.TryRedeemCode(pairing.IssueTicket().Code, "iPhone · Safari", "192.168.1.23")!;
            host.Pending.Add(attempt);
            using var window = Build(host);

            window.OnPairingRequested(attempt);

            Assert.Equal(PageKind.Pair, window.CurrentPage);
            Assert.True(attempt.IsPending);
            Assert.DoesNotContain("Approve", host.Calls);
            Assert.DoesNotContain("Deny", host.Calls);
            Click(window, "Deny");
            Assert.Equal(["Deny"], host.Calls.Where(c => c is "Approve" or "Deny"));
            Assert.False(attempt.IsPending);
        });
    }

    [Fact]
    public void The_setup_resumes_where_it_stopped_and_finishes_without_start_with_windows_by_default()
    {
        OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            using var window = Build(host);
            window.ShowSetup(SetupStep.Network);
            Assert.True(window.InSetup);
            Click(window, "Allow “Home Wi-Fi”");
            Assert.Contains("AllowCurrentNetwork", host.Calls);
            Click(window, "Continue");
            Assert.Contains(AllText(window), t => t.StartsWith("Trusted HTTPS", StringComparison.Ordinal)); // M1.9: the choice, Trusted preselected.
            Click(window, "Continue");
            Assert.Contains(AllText(window), t => t.Contains("Paste the token here", StringComparison.Ordinal));

            window.ShowSetup(SetupStep.Done);
            Click(window, "Finish");
            Assert.Contains("FinishSetup False", host.Calls); // Start with Windows stays off unless ticked.
            Assert.False(window.InSetup);
        });
    }

    [Fact]
    public void Snapshots_of_every_page_for_review()
    {
        var folder = Environment.GetEnvironmentVariable("COMPANION_UI_SNAPSHOTS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "Set COMPANION_UI_SNAPSHOTS=<folder> to render the window's pages to PNG files.");
        Directory.CreateDirectory(folder!);
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host, render: true);
            foreach (var page in Enum.GetValues<PageKind>())
            {
                window.Navigate(page);
                Save(window, Path.Combine(folder!, $"{(int)page + 1}-{page}.png".ToLowerInvariant()));
            }

            var pairing = new PairingService(TimeProvider.System, TimeSpan.FromMinutes(5));
            var attempt = pairing.TryRedeemCode(pairing.IssueTicket().Code, "iPhone · Safari", "192.168.1.23")!;
            host.Pending.Add(attempt);
            window.OnPairingRequested(attempt);
            Save(window, Path.Combine(folder!, "2b-pair-request.png"));

            host.Status = new HostStatus(HostPhase.Failed, HostStartFailure.Certificate, "HTTPS certificate: the certificate for pc-k7m2x9qa4t.dynv6.net is not valid now. Renew it.", null, null, null, false, null, false, null, null, 0, false, false);
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1b-overview-failed.png"));

            host.Status = Running() with { NetworkNeedsApproval = true, NetworkName = null, LoopbackOnly = true, Https = new HttpsHealth("pc-k7m2x9qa4t.dynv6.net", Now.AddDays(5), true, Now.AddDays(-25), "Let's Encrypt: too many failed authorizations recently.", Now.AddHours(3)) };
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1c-overview-attention.png"));

            var setupHost = new FakeDesktopHost { Install = InstallState.Fresh, Status = Running() with { TrustedDevices = 0 } };
            using var setup = Build(setupHost, render: true);
            foreach (var step in Enum.GetValues<SetupStep>())
            {
                setup.ShowSetup(step);
                Save(setup, Path.Combine(folder!, $"setup-{(int)step + 1}-{step}.png".ToLowerInvariant()));
            }

            setupHost.Zones = [new Dynv6Zone(7, "my-old-name.dynv6.net", null)];
            setup.ShowSetup(SetupStep.SecureConnection);
            Click(setup, "Continue"); // Trusted HTTPS, the preselected choice.
            Descendants(setup).OfType<TextBox>().Single().Text = "token-for-the-snapshot";
            Click(setup, "Connect");
            Application.DoEvents();
            Save(setup, Path.Combine(folder!, "setup-3b-choose-name.png"));

            // 2026-11-16: a wait shows a turning ring and says what it waits for.
            // The app runs under WinForms' context; by now this test thread has a plain one, which would report progress
            // from the thread pool.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            setupHost.CertificateGate = new TaskCompletionSource<RenewalOutcome>();
            Descendants(setup).OfType<CheckBox>().Single(c => c.Text.StartsWith("I agree", StringComparison.Ordinal)).Checked = true;
            Click(setup, "Get certificate");
            setupHost.CertificateProgress!.Report(IssueStep.WaitingForDns);
            Application.DoEvents();
            Save(setup, Path.Combine(folder!, "setup-3e-certificate-waiting.png"));            setupHost.CertificateGate.SetResult(new RenewalOutcome(RenewalResult.Issued, "New certificate."));
            Application.DoEvents();
            setupHost.CertificateGate = null;

            // M1.9: the Local HTTPS path of the setup.
            setup.ShowSetup(SetupStep.SecureConnection);
            Descendants(setup).OfType<RadioButton>().Single(r => r.Text.StartsWith("Local HTTPS", StringComparison.Ordinal)).Checked = true;
            Click(setup, "Continue");
            Save(setup, Path.Combine(folder!, "setup-3c-local.png"));
            Click(setup, "Make this PC's certificate");
            Save(setup, Path.Combine(folder!, "setup-3d-local-ready.png"));
            setupHost.Status = LocalRunning() with { TrustedDevices = 0 };
            setup.ShowSetup(SetupStep.Check);
            Save(setup, Path.Combine(folder!, "setup-4b-check-local.png"));

            // M1.9: Settings with Local HTTPS in use, everything opened, and Manage connection.
            host.Connection = host.Connection with { Active = ConnectionMethod.Local, Local = FakeDesktopHost.SampleLocal };
            host.Status = LocalRunning("iPhone · Home Screen");
            window.Navigate(PageKind.Settings);
            Save(window, Path.Combine(folder!, "4b-settings-local.png"));
            Click(window, "Show details");
            Click(window, "Manage allowed networks");
            Click(window, "Show technical details");
            Save(window, Path.Combine(folder!, "4c-settings-opened.png"));
            window.Navigate(PageKind.Connection);
            Save(window, Path.Combine(folder!, "6b-connection-local.png"));
            window.Navigate(PageKind.InstallCertificate);
            Click(window, "What does full trust mean?");
            Save(window, Path.Combine(folder!, "7b-install-local.png"));

            // M2.1: Screen Preview on, with an iPhone viewing the screen.
            host.ScreenPreview = true;
            host.Status = Running("iPhone · Home Screen") with { ScreenPreviewEnabled = true, ScreenViewer = "iPhone · Home Screen" };
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1d-overview-screen-preview.png"));
            window.Navigate(PageKind.Settings);
            Save(window, Path.Combine(folder!, "4d-settings-screen-preview.png"));

            // M2.4: sending to the iPhone: the Overview's card with an item in each state, the drop area, and Settings.
            host.ScreenPreview = false;
            host.Status = Running("iPhone · Home Screen");
            host.Connection = host.Connection with { Active = ConnectionMethod.Trusted };
            var added = DateTimeOffset.UtcNow;
            host.Outbox =
            [
                new OutboxItem(5, "Holiday 2026.jpg", "photo", 2_500_000, OutboxState.Sending, 1_250_000, null, null, added),
                new OutboxItem(4, "Notes for the meeting.pdf", "file", 150_000, OutboxState.Waiting, 0, null, null, added),
                new OutboxItem(3, "Clip.mov", "video", 9_000_000, OutboxState.Delivered, 9_000_000, null, "iPhone · Home Screen", added),
                new OutboxItem(2, "Old.png", "photo", 5_000, OutboxState.Failed, 0, "changed", null, added),
            ];
            host.PhoneTakesFiles = true;
            host.SendToMenu = Companion.Windows.Shell.SendToState.On;
            host.NotifiedDevices = ["iPhone · Home Screen"];
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1e-overview-send.png"));
            // DrawToBitmap paints overlapping siblings in the wrong order, so the drop area is drawn on its own, at the
            // window's size (it fills the window while files are dragged over it).
            var drop = Descendants(window).OfType<DropArea>().Single();
            drop.Visible = true;
            drop.BringToFront();
            window.PerformLayout();
            Application.DoEvents();
            using (var dropped = new Bitmap(drop.Width, drop.Height))
            {
                drop.DrawToBitmap(dropped, new Rectangle(Point.Empty, drop.Size));
                dropped.Save(Path.Combine(folder!, "1f-overview-drop.png"), ImageFormat.Png);
            }

            drop.Visible = false;
            host.Outbox = [];
            host.PhoneTakesFiles = false;
            host.SendToMenu = Companion.Windows.Shell.SendToState.Off;
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1g-overview-send-empty.png"));
            window.Navigate(PageKind.Settings);
            // The whole Send to your iPhone section: its last line scrolled into view.
            var sendTo = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Show “iPhone (Companion)”", StringComparison.Ordinal));
            var lastLine = sendTo.Parent!.Controls.Cast<Control>().OrderBy(c => c.Bottom).Last();
            for (Control? parent = sendTo.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is ScrollableControl { AutoScroll: true } scrolling)
                {
                    scrolling.ScrollControlIntoView(lastLine);
                    break;
                }
            }

            Save(window, Path.Combine(folder!, "4e-settings-send.png"));

            // M2.5: the Buttons page with buttons, the editor for each kind, Settings' new sections, the countdown card.
            host.Buttons = SampleButtons();
            window.Navigate(PageKind.Buttons);
            Save(window, Path.Combine(folder!, "4f-buttons.png"));
            foreach (var (name, button) in new[] { ("app", (ButtonDefinition?)null), ("website", host.Buttons[2]), ("text", host.Buttons[3]), ("keys", host.Buttons[4]) })
            {
                using var editor = new ButtonEditor(host, button, button is null ? -1 : 2, host.Buttons.Count) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
                editor.Show();
                Save(editor, Path.Combine(folder!, $"4g-editor-{name}.png"));
                editor.Close();
            }

            window.Navigate(PageKind.Settings);
            var power = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Let paired iPhones lock", StringComparison.Ordinal));
            var powerLast = power.Parent!.Controls.Cast<Control>().OrderBy(c => c.Bottom).Last();
            for (Control? parent = power.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is ScrollableControl { AutoScroll: true } scrolling)
                {
                    scrolling.ScrollControlIntoView(powerLast);
                    break;
                }
            }

            Save(window, Path.Combine(folder!, "4h-settings-media-power.png"));
            host.PowerPending = new Companion.Host.PowerPending(Companion.Core.Power.PowerAction.Shutdown, DateTimeOffset.UtcNow.AddSeconds(27));
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1h-overview-shutdown.png"));
            host.PowerPending = null;

            // M2.5: the offers on the Overview, and Settings' install and update rows.
            host.CanInstall = true;
            host.OfferList.Add(new DesktopOffer(OfferKind.Install, "Install Companion on this PC",
                "It runs from a downloaded folder now. Installed, it has a Start menu entry, shows in Settings › Apps (to uninstall), and updates in one place. Settings and pairings stay.", "Install"));
            window.Navigate(PageKind.Settings);
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1i-overview-install.png"));
            host.OfferList.Clear();
            host.OfferList.Add(new DesktopOffer(OfferKind.UpdateFromLaunch, "Update to Companion 0.1.0-alpha.9",
                "You started a newer Companion. This one closes, the new one installs itself in Programs › Companion and starts. Settings and pairings stay.", "Update now"));
            window.Navigate(PageKind.Settings);
            window.Navigate(PageKind.Overview);
            Save(window, Path.Combine(folder!, "1j-overview-update.png"));
            host.OfferList.Clear();
            window.Navigate(PageKind.Settings);
            Save(window, Path.Combine(folder!, "4i-settings-general.png"));
            using (var confirm = new ThemedDialog("Remove this button?", "“Spotify” goes from your iPhone too.", "Remove", "Cancel", danger: true) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) })
            {
                confirm.Show();
                Save(confirm, Path.Combine(folder!, "9-dialog-confirm.png"));
                confirm.Close();
            }
        });
    }

    /// <summary>
    /// For reviewing the layout (opt-in, like the snapshots above): every page whole, as tall as it is, at this PC's display
    /// scaling (Companion.exe is per-monitor aware) and at the window's smallest and usual widths. The owner, 2026-12-27:
    /// Settings › Advanced's buttons wrapped onto a second row that touched the first. Run alone, so this process's first
    /// window is made after the scaling is chosen (a later one keeps the process's first choice).
    /// </summary>
    [Fact]
    public void Whole_pages_at_this_PCs_scaling_for_review()
    {
        var folder = Environment.GetEnvironmentVariable("COMPANION_UI_SNAPSHOTS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "Set COMPANION_UI_SNAPSHOTS=<folder> to render the window's pages to PNG files.");
        var whole = Path.Combine(folder!, "whole");
        Directory.CreateDirectory(whole);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        OnSta(() =>
        {
            var host = HostWithDevices();
            host.Buttons = SampleButtons();
            host.InstalledFolder = @"C:\Users\Sam\AppData\Local\Programs\Companion";
            host.NotifiedDevices = ["iPhone · Home Screen"];
            host.Status = Running("iPhone · Home Screen");
            for (var i = 0; i < 14; i++)
            {
                host.Log.Add(new ActivityEntry(Now.AddMinutes(i - 30), i % 3 == 0 ? Tone.Warning : Tone.Neutral, $"Send to iPhone: “iPhone · Home Screen” received a photo and a file ({i + 2} KB). Line {i + 1} of the log, long enough to wrap on a narrow window."));
            }

            using var window = Build(host, render: true);
            var usual = window.Size;
            var smallest = window.MinimumSize;
            void Shoot(string name, Size size) => ShootWindow(window, name, size);
            void ShootWindow(MainWindow window, string name, Size size)
            {
                // As tall as Windows lets a window be, then scrolled down a screenful at a time.
                window.Size = new Size(size.Width, 1100);
                window.PerformLayout();
                Application.DoEvents();
                var body = Descendants(window).OfType<Panel>().First(p => p.AutoScroll && p.Visible && p.Parent is Page { Visible: true });
                var part = 1;
                for (var top = 0; ; top += body.ClientSize.Height - 40, part++)
                {
                    body.AutoScrollPosition = new Point(0, top);
                    window.PerformLayout();
                    Application.DoEvents();
                    using var bitmap = new Bitmap(window.Width, window.Height);
                    window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
                    bitmap.Save(Path.Combine(whole, $"{name}-{size.Width}-{part}.png"), ImageFormat.Png);
                    if (top + body.ClientSize.Height >= body.DisplayRectangle.Height || part == 6)
                    {
                        break;
                    }
                }

                body.AutoScrollPosition = Point.Empty;
            }

            foreach (var size in new[] { smallest, usual })
            {
                foreach (var page in Enum.GetValues<PageKind>())
                {
                    window.Navigate(page);
                    Shoot($"{(int)page + 1}-{page}".ToLowerInvariant(), size);
                }

                window.Navigate(PageKind.Settings);
                foreach (var label in new[] { "Show details", "Manage allowed networks", "Show technical details" })
                {
                    if (Descendants(window).OfType<FlatButton>().Any(b => b.Text == label))
                    {
                        Click(window, label);
                    }
                }

                Shoot("4z-settings-opened", size);
                host.CanInstall = true;
                host.OfferList.Add(new DesktopOffer(OfferKind.Install, "Install Companion on this PC",
                    "It runs from a downloaded folder now. Installed, it has a Start menu entry, shows in Settings › Apps (to uninstall), and updates in one place. Settings and pairings stay. The Companion 0.1.0-alpha.4 you unzipped in Programs › Companion goes to the Recycle Bin.", "Install"));
                host.PowerPending = new Companion.Host.PowerPending(Companion.Core.Power.PowerAction.Shutdown, DateTimeOffset.UtcNow.AddSeconds(27));
                window.Navigate(PageKind.Settings);
                window.Navigate(PageKind.Overview);
                Shoot("1z-overview-offers", size);
                host.OfferList.Clear();
                host.PowerPending = null;
                host.CanInstall = false;

                // Right after an install: the card that confirms it.
                host.OfferList.Add(TrayApplication.InstalledNote("0.1.0-alpha.8 (47481bd)"));
                window.Navigate(PageKind.Settings);
                window.Navigate(PageKind.Overview);
                Shoot("1z-overview-installed", size);
                host.OfferList.Clear();
            }

            // The first run's setup, every step, as a new user meets it.
            var setupHost = new FakeDesktopHost { Install = InstallState.Fresh, Status = Running() with { TrustedDevices = 0 } };
            using var setup = Build(setupHost, render: true);
            foreach (var size in new[] { smallest, usual })
            {
                foreach (var step in Enum.GetValues<SetupStep>())
                {
                    setup.ShowSetup(step);
                    ShootWindow(setup, $"setup-{(int)step + 1}-{step}".ToLowerInvariant(), size);
                }
            }

            File.WriteAllText(Path.Combine(whole, "scale.txt"), $"{window.DeviceDpi} dpi; usual {usual}, smallest {smallest}");
        });
    }

    internal static IReadOnlyList<ButtonDefinition> SampleButtons() =>
    [
        new("b1Xk2pQ7", "Spotify", Companion.Core.Buttons.ButtonKind.App, ButtonsProtocol.Colors.Green, Path: @"C:\Program Files\Spotify\Spotify.exe", Icon: "music"),
        new("Lm4-Rt_8", "Downloads", Companion.Core.Buttons.ButtonKind.Folder, ButtonsProtocol.Colors.Yellow, Path: @"C:\Users\Public\Downloads", Icon: "download"),
        new("sWc1gJb7", "YouTube", Companion.Core.Buttons.ButtonKind.Website, ButtonsProtocol.Colors.Red, Url: "https://www.youtube.com/", Icon: "play"),
        new("Kq2Lx9Vn", "Email sign-off", Companion.Core.Buttons.ButtonKind.Text, ButtonsProtocol.Colors.Teal, Text: "Best wishes,\nSam", Icon: "pen"),
        new("4Pz8Wm1R", "Mute mic", Companion.Core.Buttons.ButtonKind.Keys, ButtonsProtocol.Colors.Purple, Chords: [new KeyChord(Modifiers.Win | Modifiers.Alt, Key.KeyK)], Icon: "mic-off"),
        new("Zz9-yy_X", "Task Manager", Companion.Core.Buttons.ButtonKind.Keys, ButtonsProtocol.Colors.Orange, Chords: [new KeyChord(Modifiers.Ctrl | Modifiers.Shift, Key.Escape)], Icon: "activity"),
    ];

    [Fact]
    public void The_buttons_page_starts_empty_with_examples_and_shows_the_owners_buttons_as_tiles()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Buttons);
            Assert.Contains("No buttons yet", AllText(window));
            Click(window, "Add some examples");
            Assert.Equal(["SaveButtons 4"], host.Calls.Where(c => c.StartsWith("SaveButtons", StringComparison.Ordinal)));
            Assert.All(host.Buttons, b => Assert.Null(ButtonRules.Problem(b)));
            Assert.Equal(["Downloads", "Screenshot", "Task Manager", "Emoji"], host.Buttons.Select(b => b.Label));

            host.Buttons = SampleButtons();
            window.Navigate(PageKind.Overview);
            window.Navigate(PageKind.Buttons);
            var tiles = Descendants(window).OfType<ButtonTile>().ToList();
            Assert.Equal([.. host.Buttons.Select(b => b.Label), "Add a button"], tiles.Select(t => t.Text));
            Assert.Contains("Presses Win+Alt+K", tiles[4].AccessibleName, StringComparison.Ordinal);
            Assert.Contains(AllText(window), t => t.StartsWith("6 of 24.", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_editor_saves_only_a_button_that_keeps_the_rules_and_names_new_ones_itself()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var editor = new ButtonEditor(host, null, -1, 0);
            _ = editor.Handle;

            editor.Set(Companion.Core.Buttons.ButtonKind.Website, target: "javascript:alert(1)");
            Assert.False(editor.TrySave());
            Assert.Contains("https://", editor.Problem, StringComparison.Ordinal);

            editor.Set(Companion.Core.Buttons.ButtonKind.Website, target: "https://www.youtube.com/watch", color: ButtonsProtocol.Colors.Red);
            Assert.True(editor.TrySave());
            Assert.Equal("Youtube", editor.Result!.Label); // Named after the site.
            Assert.Null(editor.Result.Icon); // The kind's own: the globe, as the picker shows.
            Assert.Equal("globe", editor.ShownIcon);
            Assert.Equal(ButtonsProtocol.Colors.Red, editor.Result.Color);

            using var keys = new ButtonEditor(host, null, -1, 0);
            _ = keys.Handle;
            keys.Set(Companion.Core.Buttons.ButtonKind.Keys);
            Assert.False(keys.TrySave()); // No keys yet.
            keys.Set(Companion.Core.Buttons.ButtonKind.Keys, chords: [new KeyChord(Modifiers.Win | Modifiers.Shift, Key.KeyS)], label: "Snip", icon: "screenshot");
            Assert.True(keys.TrySave());
            Assert.Equal(("Snip", "screenshot"), (keys.Result!.Label, keys.Result.Icon));
            Assert.Equal("screenshot", keys.ShownIcon);

            // A new app button uses the app's own icon until the owner picks one from the set.
            using var app = new ButtonEditor(host, null, -1, 0);
            _ = app.Handle;
            app.Set(Companion.Core.Buttons.ButtonKind.App, target: @"C:\Program Files\Example\Example.exe");
            Assert.True(app.TrySave());
            Assert.Null(app.Result!.Icon);
            Assert.Null(app.ShownIcon);
            app.Set(Companion.Core.Buttons.ButtonKind.App, target: @"C:\Program Files\Example\Example.exe", icon: "code");
            Assert.True(app.TrySave());
            Assert.Equal("code", app.Result!.Icon);

            using var text = new ButtonEditor(host, null, -1, 0);
            _ = text.Handle;
            text.Set(Companion.Core.Buttons.ButtonKind.Text, text: "Best wishes,\r\nSam");
            Assert.True(text.TrySave());
            Assert.Equal("Best wishes,\nSam", text.Result!.Text); // Kept with plain line breaks, typed as Enter.
            Assert.Equal("Best wishes,", text.Result.Label);
        });
    }

    [Fact]
    public void Keys_pressed_in_the_editor_map_to_what_the_phone_presses()
    {
        Assert.Equal(Key.KeyK, ButtonEditor.FromWinForms(Keys.K));
        Assert.Equal(Key.Digit7, ButtonEditor.FromWinForms(Keys.D7));
        Assert.Equal(Key.F12, ButtonEditor.FromWinForms(Keys.F12));
        Assert.Equal(Key.Escape, ButtonEditor.FromWinForms(Keys.Escape));
        Assert.Equal(Key.Period, ButtonEditor.FromWinForms(Keys.OemPeriod));
        Assert.Equal(Key.PageDown, ButtonEditor.FromWinForms(Keys.PageDown));
        Assert.Null(ButtonEditor.FromWinForms(Keys.ShiftKey)); // Modifiers are chosen, not recorded as keys.
        Assert.Null(ButtonEditor.FromWinForms(Keys.LWin));
    }

    [Fact]
    public void Settings_turns_now_playing_and_power_off_and_on_and_the_overview_can_stop_a_shutdown()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            var nowPlaying = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Show what plays", StringComparison.Ordinal));
            var power = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Let paired iPhones lock", StringComparison.Ordinal));
            Assert.True(nowPlaying.Checked);
            Assert.True(power.Checked);
            nowPlaying.Checked = false;
            power.Checked = false;
            Assert.Equal(["NowPlaying False", "PowerFromPhone False"], host.Calls.Where(c => c.StartsWith("NowPlaying", StringComparison.Ordinal) || c.StartsWith("PowerFromPhone", StringComparison.Ordinal)));

            host.PowerPending = new Companion.Host.PowerPending(Companion.Core.Power.PowerAction.Restart, DateTimeOffset.UtcNow.AddSeconds(20));
            window.Navigate(PageKind.Overview);
            Assert.Contains(AllText(window), t => t.StartsWith("Your iPhone is restarting this PC in", StringComparison.Ordinal));
            Click(window, "Cancel the restart");
            Assert.Contains("CancelPower", host.Calls);
            Assert.Contains("Cancelled: this PC stays on.", AllText(window));
        });
    }

    internal static HostStatus LocalRunning(string? phone = null) => Running(phone) with
    {
        BaseUri = new Uri("https://companion-k7m2xq.local:47615/"),
        CertificateName = "companion-k7m2xq.local",
        Https = new HttpsHealth("companion-k7m2xq.local", FakeDesktopHost.SampleLocal.Expires, Managed: false, Local: FakeDesktopHost.SampleLocal),
    };

    [Fact]
    public void The_overview_shows_what_goes_to_the_iPhone_and_how_to_send_more()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            var added = DateTimeOffset.UtcNow;
            host.Outbox =
            [
                new OutboxItem(3, "Holiday.jpg", "photo", 2_500_000, OutboxState.Sending, 1_250_000, null, null, added),
                new OutboxItem(4, "Notes.pdf", "file", 150_000, OutboxState.Waiting, 0, null, null, added),
                new OutboxItem(2, "Clip.mov", "video", 9_000_000, OutboxState.Delivered, 9_000_000, null, "Owner's iPhone", added),
                new OutboxItem(1, "Old.png", "photo", 5_000, OutboxState.Failed, 0, "changed", null, added),
            ];
            using var window = Build(host);
            window.Navigate(PageKind.Overview);

            var text = AllText(window);
            Assert.Contains(SendPresenter.Title, text);
            Assert.Contains("Drag photos, videos or files onto this window, or choose them here.", text);
            Assert.Contains(text, t => t.StartsWith("Sending to your iPhone", StringComparison.Ordinal));
            Assert.Contains("Holiday.jpg · 2.4 MB · sending, 50%", text);
            Assert.Contains("Notes.pdf · 146 KB · waiting", text);
            Assert.Contains("Clip.mov · 8.6 MB · on “Owner's iPhone”", text);
            Assert.Contains(text, t => t.StartsWith("Old.png · 5 KB · not sent: it changed since you chose it", StringComparison.Ordinal));

            Click(window, "Cancel sending");
            Click(window, "Clear list");
            Click(window, "Choose files…");
            Click(window, "Add to Explorer's Send to");
            Assert.Equal(["CancelAllSends", "ClearSent", "ChooseFilesToSend", "SendToMenu True"], host.Calls.Where(c => c is "CancelAllSends" or "ClearSent" or "ChooseFilesToSend" || c.StartsWith("SendToMenu", StringComparison.Ordinal)));
            window.Navigate(PageKind.Overview);
            Assert.Contains("Drag photos, videos or files onto this window, or right-click them in File Explorer › Send to › iPhone (Companion).", AllText(window));
            Assert.DoesNotContain(Descendants(window).OfType<FlatButton>(), b => b.Text == "Add to Explorer's Send to" && b.Visible);
        });
    }

    [Fact]
    public void Files_dropped_on_the_window_go_to_the_iPhone_and_the_overview_says_what_happened()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            using var window = Build(host);
            window.Navigate(PageKind.Settings);

            window.SendDropped([@"C:\a\one.jpg", @"C:\a\two.mov"]);

            Assert.Contains("SendToPhone 2", host.Calls);
            Assert.Equal(PageKind.Overview, window.CurrentPage);
            Assert.Contains("2 items wait for your iPhone.", AllText(window));
        });
    }

    [Fact]
    public void While_waiting_the_overview_says_to_open_Companion_on_the_iPhone_and_whether_it_was_notified()
    {
        var waiting = new OutboxItem(1, "a.jpg", "photo", 1000, OutboxState.Waiting, 0, null, null, DateTimeOffset.UtcNow);

        var (text, tone, busy) = SendPresenter.Headline([waiting], phoneTakes: false, notifiedDevices: 1)!.Value;
        Assert.Equal("Waiting for your iPhone: open Companion on it to receive it. Your iPhone was told by a notification.", text);
        Assert.Equal((Tone.Warning, false), (tone, busy));
        Assert.Equal("Waiting for your iPhone: open Companion on it to receive them.", SendPresenter.Headline([waiting, waiting with { Id = 2 }], false, 0)!.Value.Text);
        Assert.True(SendPresenter.Headline([waiting], phoneTakes: true, 0)!.Value.Busy);
        Assert.Null(SendPresenter.Headline([waiting with { State = OutboxState.Delivered }], false, 0));
        Assert.Contains("within a day", SendPresenter.Item(waiting with { State = OutboxState.Expired }).Text, StringComparison.Ordinal);
        Assert.Contains("dismissed on the iPhone", SendPresenter.Item(waiting with { State = OutboxState.Cancelled, Error = "dismissed" }).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Send_to_and_notifications_are_the_owners_choices_and_a_test_copy_never_changes_the_menu()
    {
        OnSta(() =>
        {
            var host = HostWithDevices();
            host.NotifiedDevices = ["Owner's iPhone"];
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            var menu = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Show “iPhone (Companion)”", StringComparison.Ordinal));
            var notify = Descendants(window).OfType<CheckBox>().Single(c => c.Text == "Notify iPhones when something waits for them");
            Assert.False(menu.Checked);
            Assert.True(notify.Checked);
            Assert.Contains(AllText(window), t => t.StartsWith("On for “Owner's iPhone”.", StringComparison.Ordinal));
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("SendToMenu", StringComparison.Ordinal) || c.StartsWith("NotifyPhone", StringComparison.Ordinal));

            menu.Checked = true;
            notify.Checked = false;
            Assert.Equal(["SendToMenu True", "NotifyPhone False"], host.Calls.Where(c => c.StartsWith("SendToMenu", StringComparison.Ordinal) || c.StartsWith("NotifyPhone", StringComparison.Ordinal)));
            window.Navigate(PageKind.Settings);
            Assert.Contains(AllText(window), t => t.Contains("Show more options", StringComparison.Ordinal));
            Assert.Contains(AllText(window), t => t.StartsWith("Off: iPhones aren't notified.", StringComparison.Ordinal));
        });

        OnSta(() =>
        {
            var host = HostWithDevices();
            host.SendToMenuChangeable = false;
            using var window = Build(host);
            window.Navigate(PageKind.Settings);
            Assert.False(Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Show “iPhone (Companion)”", StringComparison.Ordinal)).Enabled);
            Assert.Contains(AllText(window), t => t.StartsWith("Not available in this test copy", StringComparison.Ordinal));
            window.Navigate(PageKind.Overview);
            Assert.DoesNotContain(Descendants(window).OfType<FlatButton>(), b => b.Text == "Add to Explorer's Send to" && b.Visible);
        });
    }


    private static void Save(Form window, string path)
    {
        window.PerformLayout();
        Application.DoEvents();
        using var bitmap = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void Click(Control root, string text) =>
        Descendants(root).OfType<FlatButton>().First(b => b.Text == text).Press();

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var grandchild in Descendants(child))
            {
                yield return grandchild;
            }
        }
    }

    private static List<string> AllText(Control root) => [.. Descendants(root).Where(c => c is Label or ButtonBase).Select(c => c.Text)];
}
