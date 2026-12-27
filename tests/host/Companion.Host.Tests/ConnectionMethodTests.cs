using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Windows.Forms;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Desktop;
using Companion.Host.Https;
using Companion.Host.LocalHttps;

namespace Companion.Host.Tests;

/// <summary>
/// M1.9: the two connection methods in the desktop app's settings. Existing installations (alpha.3 with Companion's own
/// certificate, the owner's certificate files) keep exactly what they had; switching changes only which method is used.
/// </summary>
public sealed class ConnectionSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("companion-methods-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_alpha_3_installation_with_companions_own_certificate_keeps_trusted_HTTPS_untouched()
    {
        // The settings file the first-run setup of 0.1.0-alpha.2/3 writes.
        File.WriteAllText(Path.Combine(_folder, DesktopSettings.FileName), """
            {
              "certificatePath": "C:\\Users\\someone\\AppData\\Local\\Companion\\S1\\cert\\fullchain.pem",
              "keyPath": "C:\\Users\\someone\\AppData\\Local\\Companion\\S1\\cert\\key.pem",
              "port": 47615,
              "https": "managed",
              "hostName": "pc-abcdefghjk.dynv6.net",
              "setup": { "completed": true, "started": "2026-11-08T10:00:00+00:00" }
            }
            """);

        var settings = DesktopSettings.Load(_folder, out var problem);

        Assert.Null(problem);
        Assert.Equal((ConnectionMethod.Trusted, TrustedKind.Managed), (settings.Method, settings.Trusted));
        var options = new DesktopLaunch(false, null).RuntimeOptions(settings, _folder);
        Assert.Equal("pc-abcdefghjk.dynv6.net", options.Managed!.HostName);
        Assert.Null(options.Local);
        Assert.Null(options.CertificatePath);
        Assert.Equal(InstallState.Ready, SetupFlow.Classify(settings, true, false, false)); // No setup again.

        // Saving it again (e.g. Start with Windows elsewhere, a later setting) writes nothing new about methods.
        Assert.Null(settings.Save(_folder));
        using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, DesktopSettings.FileName)));
        Assert.Equal("managed", saved.RootElement.GetProperty("https").GetString());
    }

    [Fact]
    public void The_owners_certificate_files_without_any_settings_file_stay_trusted_HTTPS_with_those_files()
    {
        var settings = DesktopSettings.Load(_folder, out var problem); // No desktop.json: the S1 setup.

        Assert.Null(problem);
        Assert.Equal((ConnectionMethod.Trusted, TrustedKind.Files), (settings.Method, settings.Trusted));
        var options = new DesktopLaunch(false, null).RuntimeOptions(settings, _folder);
        Assert.Equal(Path.Combine(_folder, "S1", "cert", "fullchain.pem"), options.CertificatePath);
        Assert.Null(options.Managed);
        Assert.Null(options.Local);
        Assert.False(DesktopSettings.Exists(_folder)); // Reading never creates the file.

        // The owner's normal folder keeps exactly the M1.6 paths (computed here, never read from the real folder).
        var normal = DesktopSettings.DefaultsFor(DesktopSettings.DefaultStateDirectory);
        Assert.Equal((Path.Combine(DesktopSettings.DefaultCertificateFolder, "fullchain.pem"), Path.Combine(DesktopSettings.DefaultCertificateFolder, "key.pem")), (normal.CertificatePath, normal.KeyPath));
        Assert.Equal(HostCommandLine.DnsTokenPath, new DesktopLaunch(false, null).RuntimeOptions(normal, DesktopSettings.DefaultStateDirectory).DnsTokenPath);
    }

    [Fact]
    public void A_copy_with_its_own_state_folder_never_uses_the_owners_certificate_token_or_startup_entry()
    {
        // A test copy beside the owner's installation (M1.9 real-iPhone test): its own folder, its own defaults.
        Assert.True(DesktopLaunch.TryParse(["--state-dir", _folder, "--port", "47625"], out var launch, out _));
        var settings = DesktopSettings.Load(_folder, out _);
        var options = launch.RuntimeOptions(settings, _folder);

        Assert.StartsWith(_folder, options.CertificatePath!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_folder, options.KeyPath!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_folder, options.DnsTokenPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(47625, options.Port);
        Assert.Equal(InstallState.Fresh, SetupFlow.Classify(settings, DesktopSettings.Exists(_folder), File.Exists(options.CertificatePath) && File.Exists(options.KeyPath), false)); // The setup, not the owner's certificate.
        Assert.False(launch.MayChangeStartup); // Never writes or deletes the owner's Run entry.
        Assert.True(new DesktopLaunch(false, null).MayChangeStartup);
        Assert.True(DesktopLaunch.TryParse(["--background"], out var normal, out _));
        Assert.True(normal.MayChangeStartup);
    }

    [Fact]
    public void Switching_changes_only_which_method_is_used_and_switching_back_restores_it_exactly()
    {
        var managed = new DesktopSettings { Https = DesktopSettings.ManagedHttps, HostName = "pc-abcdefghjk.dynv6.net", Setup = new SetupProgress(true, DateTimeOffset.UnixEpoch) };

        var local = managed.WithMethod(ConnectionMethod.Local);

        Assert.Equal(ConnectionMethod.Local, local.Method);
        Assert.Equal((managed.HostName, managed.CertificatePath, managed.KeyPath, managed.Setup), (local.HostName, local.CertificatePath, local.KeyPath, local.Setup));
        var options = new DesktopLaunch(false, null).RuntimeOptions(local, _folder);
        Assert.Equal(Path.Combine(_folder, "local-https"), options.Local!.Directory);
        Assert.Null(options.Managed);
        Assert.Null(options.CertificatePath);
        Assert.Equal(managed, local.WithMethod(ConnectionMethod.Trusted));

        var files = new DesktopSettings { CertificatePath = @"C:\certs\fullchain.pem", KeyPath = @"C:\certs\key.pem" };
        Assert.Equal(files, files.WithMethod(ConnectionMethod.Local).WithMethod(ConnectionMethod.Trusted));

        Assert.Null(local.Save(_folder));
        Assert.Equal(ConnectionMethod.Local, DesktopSettings.Load(_folder, out _).Method);
    }

    [Fact]
    public void Developer_options_still_win_over_the_saved_method()
    {
        var local = new DesktopSettings { Https = DesktopSettings.LocalHttps };
        Assert.True(DesktopLaunch.TryParse(["--tls-cert", "a.pem", "--tls-key", "b.pem"], out var files, out _));
        Assert.True(DesktopLaunch.TryParse(["--insecure-dev-http"], out var http, out _));
        var managed = new DesktopSettings { Https = DesktopSettings.ManagedHttps, HostName = "pc-abcdefghjk.dynv6.net" };
        Assert.True(DesktopLaunch.TryParse(["--local-https"], out var localFlag, out _));

        var withFiles = files.RuntimeOptions(local, _folder);
        Assert.Equal(("a.pem", (LocalHttpsOptions?)null), (withFiles.CertificatePath, withFiles.Local));
        var withHttp = http.RuntimeOptions(local, _folder);
        Assert.True(withHttp is { InsecureDevHttp: true, Local: null, Managed: null, CertificatePath: null });
        var withLocalFlag = localFlag.RuntimeOptions(managed, _folder);
        Assert.True(withLocalFlag is { Local: not null, Managed: null, CertificatePath: null });
    }
}

/// <summary>
/// M1.9: switching methods end to end, over the desktop's <see cref="HostController"/>, the way the tray app does it:
/// Trusted HTTPS (Companion's own certificate, from the fake CA) → Local HTTPS → back, with one trusted-device store.
/// </summary>
public sealed class MethodSwitchingTests : IDisposable
{
    private readonly string _state = Directory.CreateTempSubdirectory("companion-switch-").FullName;
    private readonly FakeAcmeAndDynv6 _fake = new();
    private readonly MemoryDeviceStore _devices = new();

    public void Dispose() => Directory.Delete(_state, recursive: true);

    [Fact]
    public async Task Switching_to_local_and_back_keeps_the_trusted_certificate_and_the_paired_phones_and_asks_the_CA_nothing_new()
    {
        new ManagedHttpsStore(ManagedHttpsOptions.DefaultDirectory(_state)).SaveToken(FakeAcmeAndDynv6.Token);
        var local = new LocalCertificate(new LocalHttpsOptions(LocalHttpsOptions.DefaultDirectory(_state))).Create("PC", replace: false);
        var settings = new DesktopSettings { Https = DesktopSettings.ManagedHttps, HostName = FakeAcmeAndDynv6.Zone, Setup = new SetupProgress(true, DateTimeOffset.UtcNow) };
        Assert.True(DesktopLaunch.TryParse(["--dry-run", "--address", "127.0.0.1", "--port", "0", "--no-dns-update", "--state-dir", _state], out var launch, out _));
        var controller = new HostController(
            () =>
            {
                var options = launch.RuntimeOptions(settings, _state);
                return options with { Managed = options.Managed is { } m ? m with { CertificateAuthority = FakeAcmeAndDynv6.Directory } : null };
            },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform
            {
                DeviceStore = _ => _devices,
                ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
                Http = () => new HttpClient(_fake, disposeHandler: false),
                ProofProbe = (_, value, _) => Task.FromResult(_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet),
                RenewalFirstCheck = Timeout.InfiniteTimeSpan,
                Announcer = _ => throw new InvalidOperationException("no announcer on loopback"),
            });
        await using var running0 = controller;

        // Trusted HTTPS: the first certificate, and a phone paired there.
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        Assert.Equal(HttpsMethod.Managed, controller.Status.Https!.Method);
        var orders = _fake.Log.Count(l => l.EndsWith("/order", StringComparison.Ordinal));
        var phone = await PairAsync(controller.Runtime!);

        // Local HTTPS (the owner confirmed): another name, the same trusted phones; the old origin is refused.
        settings = settings.WithMethod(ConnectionMethod.Local);
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        var running = controller.Status;
        Assert.Equal((HttpsMethod.Local, local.HostName, local.Fingerprint), (running.Https!.Method, running.Https.HostName, running.Https.Local!.Fingerprint));
        Assert.Equal(local.HostName, running.BaseUri!.Host);
        Assert.Single(controller.Runtime!.ListDevices());
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(controller.Runtime, FakeAcmeAndDynv6.Zone)); // The old address isn't this host's now.

        // Back to Trusted HTTPS: the saved certificate again (no new order), and the phone signs in as before.
        settings = settings.WithMethod(ConnectionMethod.Trusted);
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        Assert.Equal((HttpsMethod.Managed, FakeAcmeAndDynv6.Zone), (controller.Status.Https!.Method, controller.Status.Https.HostName));
        Assert.Equal(orders, _fake.Log.Count(l => l.EndsWith("/order", StringComparison.Ordinal)));
        Assert.Equal(1, _fake.Accounts);
        await using var again = await ConnectAsync(controller.Runtime!, FakeAcmeAndDynv6.Zone);
        await again.SendAsync(new { v = 1, type = "auth.request", deviceId = phone.DeviceId, secret = phone.Secret });
        Assert.Equal("session.ready", (await again.ReceiveAsync()).GetProperty("type").GetString());
        Assert.True(new LocalCertificate(new LocalHttpsOptions(LocalHttpsOptions.DefaultDirectory(_state))).Exists); // Kept for switching again.
    }

    private static async Task<PairedPhone> PairAsync(HostRuntime runtime)
    {
        var phone = await ConnectAsync(runtime, runtime.Tls!.HostName);
        await phone.SendAsync(new { v = 1, type = "pair.request", token = runtime.Server!.Pairing.IssueTicket().Token, deviceName = "iPhone · Home Screen" });
        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.True(runtime.Approve(Assert.Single(runtime.PendingPairings)));
        var approved = await phone.ReceiveAsync();
        Assert.Equal("session.ready", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await phone.DisposeAsync();
        return new PairedPhone(phone, approved.GetProperty("deviceId").GetString()!, approved.GetProperty("secret").GetString()!);
    }

    private static Task<PhoneClient> ConnectAsync(HostRuntime runtime, string hostName)
    {
        var port = runtime.Server!.BaseUri.Port;
        return PhoneClient.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/ws"), $"https://{hostName}:{port}", runtime.Tls!.Certificate, host: $"{hostName}:{port}");
    }
}

/// <summary>M1.9: the words and offers for the two methods, the Overview with Local HTTPS, and the setup's extra step.</summary>
public sealed class ConnectionPresenterTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly LocalTrustInfo Local = new("companion-k7m2xq.local", string.Join(' ', Enumerable.Repeat("AB", 32)), "Companion on PC (2026-11-14)", Now, Now.AddDays(800));

    private static ConnectionSetup Setup(ConnectionMethod active, bool trustedReady = true, bool localMade = true) =>
        new(active, TrustedKind.Managed, trustedReady, "pc-abcdefghjk.dynv6.net", localMade ? Local : null, null);

    private static HostStatus Running(HttpsHealth https) => new(
        HostPhase.Running, null, null, new Uri($"https://{https.HostName}:47615/"), https.HostName, https.Expires, false, "Home Wi-Fi", false, LanAccessState.Open, null, 1, false, false, https);

    private static HttpsHealth LocalHealth(DateTimeOffset? expires = null, string? problem = null) =>
        new(Local.HostName, expires ?? Local.Expires, Managed: false, Problem: problem, Local: Local with { Expires = expires ?? Local.Expires });

    [Fact]
    public void Trusted_is_recommended_and_local_is_marked_experimental_and_says_how_far_it_was_tested()
    {
        var trusted = ConnectionPresenter.Trusted(Setup(ConnectionMethod.Trusted));
        var local = ConnectionPresenter.Local(Setup(ConnectionMethod.Local));

        Assert.Equal(("Recommended", true), (trusted.Tag, trusted.InUse));
        Assert.Equal(("Experimental", true), (local.Tag, local.InUse));
        Assert.Contains(local.Tradeoffs, t => t.Contains("Tested on one iPhone so far", StringComparison.Ordinal));
        Assert.Contains(local.Tradeoffs, t => t.Contains("full trust", StringComparison.Ordinal));
        Assert.Contains(trusted.Tradeoffs, t => t.Contains("dynv6 account", StringComparison.Ordinal));
        Assert.Contains(trusted.Tradeoffs, t => t.Contains("Nothing to install", StringComparison.Ordinal));
        Assert.DoesNotContain(local.Tradeoffs.Append(local.What), t => t.Contains("safer", StringComparison.OrdinalIgnoreCase) || t.Contains("easier", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Each_method_offers_only_what_fits_its_state()
    {
        Assert.Equal([MethodAction.RenewNow], ConnectionPresenter.Trusted(Setup(ConnectionMethod.Trusted)).Actions);
        Assert.Equal([MethodAction.UseTrusted], ConnectionPresenter.Trusted(Setup(ConnectionMethod.Local)).Actions);
        Assert.Equal([MethodAction.SetUpTrusted], ConnectionPresenter.Trusted(Setup(ConnectionMethod.Local, trustedReady: false)).Actions);
        Assert.Equal([MethodAction.MakeLocal], ConnectionPresenter.Local(Setup(ConnectionMethod.Trusted, localMade: false)).Actions);
        Assert.Equal([MethodAction.UseLocal, MethodAction.ReplaceLocal], ConnectionPresenter.Local(Setup(ConnectionMethod.Trusted)).Actions);
        Assert.Equal([MethodAction.InstallOnPhone, MethodAction.ReplaceLocal], ConnectionPresenter.Local(Setup(ConnectionMethod.Local)).Actions);
    }

    [Fact]
    public void Switching_is_asked_first_and_says_what_changes_for_the_iPhone()
    {
        var (title, message, _) = ConnectionPresenter.SwitchQuestion(ConnectionMethod.Local, Setup(ConnectionMethod.Trusted), 47615);
        Assert.Equal("Switch to Local HTTPS?", title);
        Assert.Contains("https://companion-k7m2xq.local:47615", message, StringComparison.Ordinal);
        Assert.Contains("pair again", message, StringComparison.Ordinal);
        Assert.Contains("full trust", message, StringComparison.Ordinal);
        Assert.Contains("stays saved", message, StringComparison.Ordinal);

        var (_, back, _) = ConnectionPresenter.SwitchQuestion(ConnectionMethod.Trusted, Setup(ConnectionMethod.Local), 47615);
        Assert.Contains("https://pc-abcdefghjk.dynv6.net:47615", back, StringComparison.Ordinal);
        Assert.Contains("connect as before", back, StringComparison.Ordinal);
        Assert.Contains("iPhone must install the new one", ConnectionPresenter.ReplaceQuestion(Setup(ConnectionMethod.Local)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_connection_is_one_calm_line_when_all_is_well_with_details_only_on_request()
    {
        var summary = ConnectionPresenter.Summarize(Running(LocalHealth()), Setup(ConnectionMethod.Local), Now);

        Assert.Equal((Tone.Good, "The secure connection is working"), (summary.Tone, summary.Headline));
        Assert.Equal("Local HTTPS (experimental) · companion\u2011k7m2xq.local", summary.MethodLine); // A name that never breaks at its hyphen.
        Assert.Null(summary.Attention);
        Assert.False(summary.OfferRenew);
        Assert.Equal(["Method", "Address", "Certificate", "Valid until", "Fingerprint"], summary.Details.Select(d => d.Label));
        Assert.Contains('\n', summary.Details[^1].Value); // Two rows of 16 pairs, like the iPhone's.
        Assert.DoesNotContain(summary.Details, d => d.Value.Contains(":\\", StringComparison.Ordinal) || d.Value.Contains("dpapi", StringComparison.OrdinalIgnoreCase));

        var managed = ConnectionPresenter.Summarize(
            Running(new HttpsHealth("pc-abcdefghjk.dynv6.net", Now.AddDays(5), Managed: true, Now.AddDays(-20), "dynv6 is unavailable right now (HTTP 503).", Now.AddHours(3))),
            Setup(ConnectionMethod.Trusted),
            Now);
        Assert.Equal("The secure connection needs attention", managed.Headline);
        Assert.True(managed.OfferRenew);
        Assert.Contains("dynv6 is unavailable", managed.Attention, StringComparison.Ordinal);
    }

    [Fact]
    public void A_certificate_that_stops_the_start_is_said_plainly()
    {
        var failed = new HostStatus(HostPhase.Failed, HostStartFailure.Certificate, "Local HTTPS: this PC has no local certificate yet. Make one in Settings › Connection.", null, null, null, false, null, false, null, null, 0, false, false);

        var summary = ConnectionPresenter.Summarize(failed, Setup(ConnectionMethod.Local, localMade: false), Now);

        Assert.Equal((Tone.Bad, "The secure connection isn't working"), (summary.Tone, summary.Headline));
        Assert.Contains("Settings › Connection", summary.Attention, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overview_says_local_HTTPS_and_flags_what_needs_the_owner()
    {
        var calm = OverviewPresenter.Describe(Running(LocalHealth()), StartupState.Off, Now, CultureInfo.InvariantCulture);
        Assert.Contains(calm.Rows, r => r is { Label: "Secure connection", Tone: Tone.Good } && r.Value.StartsWith("Local HTTPS (experimental) · valid until", StringComparison.Ordinal));
        Assert.Empty(calm.Attention);

        var expiring = OverviewPresenter.Describe(Running(LocalHealth(Now.AddDays(20))), StartupState.Off, Now, CultureInfo.InvariantCulture);
        var renew = Assert.Single(expiring.Attention);
        Assert.Equal(OverviewAction.ManageConnection, renew.Action);
        Assert.Contains("install it on each iPhone again", renew.Text, StringComparison.Ordinal);

        var unnamed = OverviewPresenter.Describe(Running(LocalHealth(problem: "Windows didn't let Companion answer (AccessDenied)")), StartupState.Off, Now, CultureInfo.InvariantCulture);
        Assert.Contains(unnamed.Attention, a => a.Action == OverviewAction.Retry);
    }

    [Fact]
    public void The_setup_with_local_HTTPS_adds_the_trust_step_and_resumes_there_until_a_phone_is_paired()
    {
        Assert.Equal([SetupStep.Welcome, SetupStep.Network, SetupStep.SecureConnection, SetupStep.Check, SetupStep.TrustOnPhone, SetupStep.GetApp, SetupStep.Pair, SetupStep.Done], SetupFlow.StepsFor(ConnectionMethod.Local));
        Assert.Equal([SetupStep.Welcome, SetupStep.Network, SetupStep.SecureConnection, SetupStep.Check, SetupStep.GetApp, SetupStep.Pair, SetupStep.Done], SetupFlow.StepsFor(ConnectionMethod.Trusted));
        Assert.Equal(SetupStep.TrustOnPhone, SetupFlow.ResumeAt(new SetupFacts(true, true, true, 0, ConnectionMethod.Local)));
        Assert.Equal(SetupStep.GetApp, SetupFlow.ResumeAt(new SetupFacts(true, true, true, 0, ConnectionMethod.Trusted)));
        Assert.Equal(SetupStep.Done, SetupFlow.ResumeAt(new SetupFacts(true, true, true, 1, ConnectionMethod.Local)));
        Assert.Equal("Step 4 of 7", SetupFlow.Position(SetupStep.TrustOnPhone, ConnectionMethod.Local));
        Assert.Equal("Step 5 of 6", SetupFlow.Position(SetupStep.Pair, ConnectionMethod.Trusted));
        Assert.Equal(SetupStep.TrustOnPhone, SetupFlow.Next(SetupStep.Check, ConnectionMethod.Local));
        Assert.Equal(SetupStep.GetApp, SetupFlow.Next(SetupStep.TrustOnPhone, ConnectionMethod.Local));
        Assert.Equal(SetupStep.GetApp, SetupFlow.Next(SetupStep.Check, ConnectionMethod.Trusted));
        Assert.Equal(SetupStep.Pair, SetupFlow.Next(SetupStep.GetApp, ConnectionMethod.Trusted));
        Assert.Equal(SetupStep.GetApp, SetupFlow.Previous(SetupStep.Pair, ConnectionMethod.Local));
        Assert.Equal(SetupStep.Network, SetupFlow.Previous(SetupStep.Network, ConnectionMethod.Local)); // Never back to Welcome.
    }
}

/// <summary>M1.9: the simplified Settings and Manage connection in the window, over a fake host, never shown.</summary>
public sealed class SettingsWindowTests
{
    [Fact]
    public void Settings_has_four_plain_sections_and_shows_paths_only_on_request()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost();
            using var window = Build(host);
            window.Navigate(PageKind.Settings);

            var texts = AllText(window);
            Assert.True(new[] { "General", "Connection", "Network", "Advanced" }.All(texts.Contains));
            Assert.Contains("The secure connection is working", texts);
            Assert.DoesNotContain(texts, t => t.Contains(":\\", StringComparison.Ordinal) || t.Contains("%LOCALAPPDATA%", StringComparison.Ordinal) || t.Contains(".pem", StringComparison.Ordinal));
            Assert.DoesNotContain(Tables(window), t => t.Contains("Data folder", StringComparison.Ordinal));

            Click(window, "Show technical details");

            Assert.Contains(Tables(window), t => t.Contains("Data folder", StringComparison.Ordinal));
            Assert.Contains(AllText(window), t => t == "Hide technical details");
            Click(window, "Manage connection…");
            Assert.Equal(PageKind.Connection, window.CurrentPage);
        });
    }

    [Fact]
    public void Switching_methods_happens_only_after_the_owner_confirms()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost();
            host.Connection = host.Connection with { Local = FakeDesktopHost.SampleLocal };
            var dialogs = new ScriptedDialogs(answer: false);
            using var window = Build(host);
            window.DialogsOverride = dialogs;
            window.Navigate(PageKind.Connection);

            Click(window, "Use Local HTTPS…");
            Assert.Equal("Switch to Local HTTPS?", Assert.Single(dialogs.Asked));
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("SwitchMethod", StringComparison.Ordinal));

            dialogs.Answer = true;
            Click(window, "Use Local HTTPS…");
            Assert.Equal(["SwitchMethod Local"], host.Calls.Where(c => c.StartsWith("SwitchMethod", StringComparison.Ordinal)));
            Assert.Contains(AllText(window), t => t.StartsWith("Switched to Local HTTPS", StringComparison.Ordinal));

            // Replacing the certificate is asked too, as a destructive action.
            dialogs.Answer = false;
            Click(window, "Make a new certificate…");
            Assert.DoesNotContain("MakeLocalCertificate True", host.Calls);
        });
    }

    [Fact]
    public void The_certificate_is_offered_only_while_the_install_page_is_open()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost();
            host.Connection = host.Connection with { Active = ConnectionMethod.Local, Local = FakeDesktopHost.SampleLocal };
            using var window = Build(host);

            window.Navigate(PageKind.InstallCertificate);
            Application.DoEvents();

            Assert.Contains("OpenCertificateDownload", host.Calls);
            Assert.DoesNotContain("CloseCertificateDownload", host.Calls);
            var texts = AllText(window);
            Assert.Contains(texts, t => t == ConnectionPresenter.TwoLines(FakeDesktopHost.SampleLocal.Fingerprint));
            Assert.Contains(texts, t => t.Contains(FakeDesktopHost.SampleLocal.RootName, StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("Certificate Trust Settings", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("don't continue", StringComparison.Ordinal)); // Never "continue anyway".

            window.Navigate(PageKind.Settings);
            Assert.Contains("CloseCertificateDownload", host.Calls);
        });
    }

    [Fact]
    public void A_network_is_forgotten_only_after_the_owner_confirms()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost();
            var dialogs = new ScriptedDialogs(answer: false);
            using var window = Build(host);
            window.DialogsOverride = dialogs;
            window.Navigate(PageKind.Settings);
            Click(window, "Manage allowed networks");
            Assert.Contains(AllText(window), t => t == "Home Wi-Fi · this network");

            Click(window, "Forget…");
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("ForgetNetwork", StringComparison.Ordinal));
            dialogs.Answer = true;
            Click(window, "Forget…");
            Assert.Single(host.Calls, c => c.StartsWith("ForgetNetwork", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_setup_preselects_trusted_HTTPS_and_makes_a_local_certificate_only_when_local_is_chosen()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Connection = host.Connection with { TrustedReady = false, TrustedName = null };
            using var window = Build(host);
            window.ShowSetup(SetupStep.SecureConnection);

            var radios = Descendants(window).OfType<RadioButton>().ToList();
            Assert.True(radios.Single(r => r.Text.StartsWith("Trusted HTTPS", StringComparison.Ordinal)).Checked);
            Assert.False(radios.Single(r => r.Text.StartsWith("Local HTTPS", StringComparison.Ordinal)).Checked);
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("MakeLocalCertificate", StringComparison.Ordinal));

            radios.Single(r => r.Text.StartsWith("Local HTTPS", StringComparison.Ordinal)).Checked = true;
            Click(window, "Continue");
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("MakeLocalCertificate", StringComparison.Ordinal)); // Explained first.
            Click(window, "Make this PC's certificate");

            Assert.Equal(["MakeLocalCertificate False", "SwitchMethod Local"], host.Calls.Where(c => c.StartsWith("MakeLocal", StringComparison.Ordinal) || c.StartsWith("SwitchMethod", StringComparison.Ordinal)));
            Assert.Contains(AllText(window), t => t == "This PC's certificate is ready");
            Assert.Equal("Step 2 of 7", AllText(window).Single(t => t.StartsWith("Step ", StringComparison.Ordinal)));
        });
    }

    [Fact]
    public void Before_pairing_the_setup_shows_a_code_that_only_opens_Companion_and_the_pairing_step_points_into_the_app()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Status = host.Status with { TrustedDevices = 0 };
            using var window = Build(host);

            window.ShowSetup(SetupStep.GetApp);

            var open = Descendants(window).OfType<OpenAppPanel>().Single();
            Assert.Equal("https://pc-k7m2x9qa4t.dynv6.net:47615/", open.Address!.AbsoluteUri); // The page only: no pairing token.
            Assert.DoesNotContain(host.Calls, c => c == "NewPairingCode"); // Nothing to pair with yet.
            var texts = AllText(window);
            Assert.Contains(texts, t => t == "This code opens Companion. It doesn't pair anything.");
            Assert.Contains(texts, t => t.Contains("Add to Home Screen", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains("reconnects by itself", StringComparison.Ordinal) || t.Contains("carry over", StringComparison.Ordinal));

            Click(window, "Continue");

            Assert.Contains("NewPairingCode", host.Calls);
            Assert.Contains(AllText(window), t => t.StartsWith("Open Companion from your iPhone's Home Screen.", StringComparison.Ordinal));
            Assert.Contains(AllText(window), t => t.StartsWith("In Companion on your iPhone, tap Scan QR code", StringComparison.Ordinal)); // The panel beside the code.

            // Even given a pairing link, the panel shows the page alone.
            using var panel = new OpenAppPanel();
            panel.Show(new Uri("https://companion-k7m2xq.local:47615/#pair=SECRETTOKEN"));
            Assert.Equal("https://companion-k7m2xq.local:47615/", panel.Address!.AbsoluteUri);
        });
    }

    [Fact]
    public void With_local_HTTPS_trusting_the_certificate_comes_before_getting_the_app()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Connection = host.Connection with { Active = ConnectionMethod.Local, Local = FakeDesktopHost.SampleLocal };
            using var window = Build(host);

            window.ShowSetup(SetupStep.TrustOnPhone);
            Click(window, "I've trusted it on my iPhone");

            Assert.Equal(SetupStep.GetApp, Descendants(window).OfType<SetupPage>().Single().Step);
        });
    }

    [Fact]
    public void The_firewall_row_turns_green_by_itself_once_windows_lets_phones_in()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Firewall = new FirewallView(Tone.Bad, "Windows Firewall blocks Companion on this network.");
            using var window = Build(host);
            window.ShowSetup(SetupStep.Check);
            var setup = Descendants(window).OfType<SetupPage>().Single();
            Assert.True(setup.WatchingFirewall);
            Assert.Contains(Tables(window), t => t.Contains("blocks Companion", StringComparison.Ordinal));

            host.Firewall = new FirewallView(Tone.Good, "Windows Firewall lets your iPhone reach Companion on this network."); // The owner chose Allow.
            setup.OnFirewallWatch(); // The watch's next tick (every 2 seconds on this step).

            Assert.Contains(Tables(window), t => t.Contains("lets your iPhone reach Companion", StringComparison.Ordinal));
            Assert.False(setup.WatchingFirewall); // Done: no timer once it is green.

            host.Firewall = new FirewallView(Tone.Bad, "Windows Firewall blocks Companion on this network.");
            window.ShowSetup(SetupStep.Check);
            window.ShowSetup(SetupStep.GetApp);
            Assert.False(setup.WatchingFirewall); // And none off the check step.
        });
    }

    [Fact]
    public void A_test_copy_shows_start_with_windows_as_unavailable_instead_of_refusing_a_click()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { StartupChangeable = false, Startup = StartupState.OtherLocation };
            using var window = Build(host);
            window.Navigate(PageKind.Settings);

            var box = Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("Start Companion", StringComparison.Ordinal));
            Assert.False(box.Enabled);
            Assert.False(box.Checked);
            Assert.Contains(SettingsPage.StartupLockedNote, AllText(window));
            Assert.DoesNotContain(AllText(window), t => t.Contains("developer", StringComparison.OrdinalIgnoreCase) || t.Contains("Tick the box", StringComparison.Ordinal));

            host.Install = InstallState.SetupInProgress;
            window.ShowSetup(SetupStep.Done);
            Assert.All(Descendants(window).OfType<CheckBox>().Where(c => c.Text.StartsWith("Start Companion", StringComparison.Ordinal)), c => Assert.False(c.Enabled));
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("StartWithWindows", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_pair_page_can_show_the_code_that_opens_Companion_for_a_new_iPhone()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost();
            using var window = Build(host);
            window.Navigate(PageKind.Pair);

            Click(window, "Show the code that opens Companion");

            var open = Descendants(window).OfType<OpenAppPanel>().Single();
            Assert.Equal("https://pc-k7m2x9qa4t.dynv6.net:47615/", open.Address!.AbsoluteUri);
        });
    }


    private static MainWindow Build(FakeDesktopHost host)
    {
        var window = new MainWindow(host, TrayIcons.LoadMark(new System.Drawing.Size(32, 32)));
        _ = window.Handle;
        window.Navigate(PageKind.Overview);
        return window;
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

    /// <summary>What the info tables say (their rows, as screen readers hear them); a closed one has none.</summary>
    private static List<string> Tables(Control root) => [.. Descendants(root).OfType<InfoTable>().Select(t => t.AccessibleDescription ?? string.Empty)];

    private sealed class ScriptedDialogs(bool answer) : IDialogs
    {
        public bool Answer { get; set; } = answer;

        public List<string> Asked { get; } = [];

        public bool Confirm(string title, string message, string confirm, bool danger = true)
        {
            Asked.Add(title);
            return Answer;
        }

        public void Inform(string title, string message)
        {
        }
    }
}
