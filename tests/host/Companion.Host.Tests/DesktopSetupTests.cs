using System.Globalization;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Desktop;
using Companion.Host.Https;
using Companion.Windows.Networking;

namespace Companion.Host.Tests;

/// <summary>
/// M1.7: the first-run setup's decisions and the window's words, without windows: which installations see the
/// setup (existing ones never do), where an interrupted setup resumes, settings compatibility with M1.6, and the
/// Overview, Devices and firewall wording.
/// </summary>
public sealed class DesktopSetupTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("companion-setup-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // ---- Which installations see the setup

    [Fact]
    public void A_new_PC_gets_the_setup()
    {
        Assert.Equal(InstallState.Fresh, SetupFlow.Classify(new DesktopSettings(), settingsFileExists: false, certificateFilesExist: false, trustedDevicesExist: false));
    }

    [Theory]
    [InlineData(true, false, false)] // M1.6 wrote desktop.json (chose certificate files).
    [InlineData(false, true, false)] // The S1 certificate the console host uses (the owner's PC).
    [InlineData(false, false, true)] // Trusted phones from an earlier version.
    public void Existing_installations_are_recognized_and_never_sent_through_the_setup(bool settings, bool certificate, bool devices)
    {
        Assert.Equal(InstallState.Ready, SetupFlow.Classify(new DesktopSettings(), settings, certificate, devices));
    }

    [Fact]
    public void A_started_setup_resumes_and_a_finished_one_stays_finished()
    {
        var started = new DesktopSettings { Setup = new SetupProgress(false, Now) };
        Assert.Equal(InstallState.SetupInProgress, SetupFlow.Classify(started, true, true, true)); // Even with a certificate by now.
        Assert.Equal(InstallState.Ready, SetupFlow.Classify(started with { Setup = new SetupProgress(true, Now) }, true, false, false));
    }

    [Fact]
    public void The_setup_resumes_at_the_first_step_that_isnt_done()
    {
        Assert.Equal(SetupStep.Welcome, SetupFlow.ResumeAt(new SetupFacts(false, false, false, 0)));
        Assert.Equal(SetupStep.Network, SetupFlow.ResumeAt(new SetupFacts(false, true, false, 0))); // E.g. a new network meanwhile.
        Assert.Equal(SetupStep.SecureConnection, SetupFlow.ResumeAt(new SetupFacts(true, false, false, 0)));
        Assert.Equal(SetupStep.Check, SetupFlow.ResumeAt(new SetupFacts(true, true, false, 0)));
        Assert.Equal(SetupStep.GetApp, SetupFlow.ResumeAt(new SetupFacts(true, true, true, 0))); // M1.9: the Home Screen app, then pairing.
        Assert.Equal(SetupStep.Done, SetupFlow.ResumeAt(new SetupFacts(true, true, true, 1)));
        Assert.Equal("Step 2 of 6", SetupFlow.Position(SetupStep.SecureConnection));
        Assert.Equal(string.Empty, SetupFlow.Position(SetupStep.Welcome));
    }

    // ---- Settings: M1.6 files still work, the new fields round-trip

    [Fact]
    public void An_M1_6_settings_file_loads_unchanged_and_keeps_using_its_files()
    {
        File.WriteAllText(Path.Combine(_folder, DesktopSettings.FileName), """{ "certificatePath": "C:\\certs\\fullchain.pem", "keyPath": "C:\\certs\\key.pem", "port": 47615 }""");

        var settings = DesktopSettings.Load(_folder, out var problem);

        Assert.Null(problem);
        Assert.False(settings.UsesManagedHttps);
        Assert.Null(settings.Setup);
        var options = new DesktopLaunch(false, null).RuntimeOptions(settings, _folder);
        Assert.Null(options.Managed);
        Assert.Equal(@"C:\certs\fullchain.pem", options.CertificatePath);
    }

    [Fact]
    public void Managed_HTTPS_and_setup_progress_round_trip_and_map_to_the_runtime()
    {
        var settings = new DesktopSettings { Https = DesktopSettings.ManagedHttps, HostName = "pc-abcdefghjk.dynv6.net", Setup = new SetupProgress(true, Now) };
        Assert.Null(settings.Save(_folder));

        var loaded = DesktopSettings.Load(_folder, out _);

        Assert.True(loaded.UsesManagedHttps);
        Assert.Equal(new SetupProgress(true, Now), loaded.Setup);
        var options = new DesktopLaunch(false, null).RuntimeOptions(loaded, _folder);
        Assert.Equal("pc-abcdefghjk.dynv6.net", options.Managed!.HostName);
        Assert.Equal(Path.Combine(_folder, "https"), options.Managed.Directory);
        Assert.Equal(AcmeClient.LetsEncrypt, options.Managed.CertificateAuthority);
        Assert.Null(options.CertificatePath);
        Assert.False(options.InsecureDevHttp);
        Assert.DoesNotContain("token", File.ReadAllText(Path.Combine(_folder, DesktopSettings.FileName)), StringComparison.OrdinalIgnoreCase); // No secret in settings.
    }

    [Fact]
    public void Developers_can_use_the_staging_CA_and_certificate_files_override_managed_HTTPS()
    {
        Assert.True(DesktopLaunch.TryParse(["--acme-staging", "--background"], out var launch, out _));
        Assert.True(launch.AcmeStaging);
        Assert.True(launch.Background);
        var managed = new DesktopSettings { Https = DesktopSettings.ManagedHttps, HostName = "pc-abcdefghjk.dynv6.net" };
        Assert.Equal(AcmeClient.LetsEncryptStaging, launch.RuntimeOptions(managed, _folder).Managed!.CertificateAuthority);

        Assert.True(DesktopLaunch.TryParse(["--tls-cert", "a.pem", "--tls-key", "b.pem"], out var files, out _));
        var options = files.RuntimeOptions(managed, _folder);
        Assert.Null(options.Managed);
        Assert.Equal("a.pem", options.CertificatePath);
    }

    // ---- Overview

    private static HostStatus Running(string? phone = null, int devices = 1) => new(
        HostPhase.Running, null, null, null, "pc-x.dynv6.net", Now.AddDays(80), false, "Home Wi-Fi", false, LanAccessState.Open, phone, devices, false, false,
        new HttpsHealth("pc-x.dynv6.net", Now.AddDays(80), Managed: true, Now.AddDays(50)));

    [Fact]
    public void Overview_all_well_is_short_and_calm()
    {
        var view = OverviewPresenter.Describe(Running("iPhone · Home Screen"), StartupState.On, Now, CultureInfo.InvariantCulture);

        Assert.Equal(Tone.Good, view.Tone);
        Assert.Equal("Connected", view.Headline);
        Assert.Empty(view.Attention);
        Assert.Equal(["Network", "Phone", "Secure connection", "Start with Windows"], view.Rows.Select(r => r.Label));
        Assert.Contains(view.Rows, r => r.Value == "Valid until 25 Jan 2027 · renews automatically" && r.Tone == Tone.Good);
    }

    [Fact]
    public void Overview_names_what_needs_attention_with_one_action_each()
    {
        var failed = OverviewPresenter.Describe(new HostStatus(HostPhase.Failed, HostStartFailure.PortInUse, "port taken", null, null, null, false, null, false, null, null, 0, false, false), StartupState.Off, Now);
        Assert.Equal(Tone.Bad, failed.Tone);
        Assert.Equal(OverviewAction.Retry, Assert.Single(failed.Attention).Action);

        var network = OverviewPresenter.Describe(Running() with { NetworkNeedsApproval = true, LoopbackOnly = true, NetworkName = null }, StartupState.Off, Now);
        Assert.Equal(Tone.Warning, network.Tone);
        Assert.Contains(network.Attention, a => a.Action == OverviewAction.AllowNetwork);

        var nobody = OverviewPresenter.Describe(Running(devices: 0), StartupState.Off, Now);
        Assert.Equal("Ready to pair", nobody.Headline);
        Assert.Contains(nobody.Attention, a => a.Action == OverviewAction.Pair);

        var renewal = OverviewPresenter.Describe(Running() with { Https = new HttpsHealth("pc-x.dynv6.net", Now.AddDays(5), true, Now.AddDays(-20), "dynv6 is unavailable right now (HTTP 503).", Now.AddHours(3)) }, StartupState.Off, Now);
        Assert.Contains(renewal.Attention, a => a.Action == OverviewAction.RenewCertificate);
        Assert.Contains(renewal.Rows, r => r.Label == "Secure connection" && r.Tone == Tone.Bad); // Under a week left.
    }

    [Fact]
    public void Overview_flags_own_certificate_files_two_weeks_before_they_expire()
    {
        var soon = Running() with { Https = new HttpsHealth("pc-x.dynv6.net", Now.AddDays(10), Managed: false) };
        var view = OverviewPresenter.Describe(soon, StartupState.Off, Now, CultureInfo.InvariantCulture);
        Assert.Contains(view.Rows, r => r.Value == "Expires 16 Nov 2026" && r.Tone == Tone.Warning);
        Assert.Contains(view.Attention, a => a.Action == OverviewAction.OpenSettings);
    }

    [Fact]
    public void The_overview_and_the_tray_agree_on_the_state()
    {
        foreach (var status in new[] { Running(), Running("iPhone"), Running() with { NetworkNeedsApproval = true } })
        {
            var tray = TrayPresenter.Describe(status).Look;
            var overview = OverviewPresenter.Describe(status, StartupState.Off, Now).Tone;
            Assert.Equal(tray == TrayLook.Waiting ? Tone.Warning : Tone.Good, overview);
        }
    }

    // ---- Devices and the firewall

    [Fact]
    public void A_device_is_described_by_name_state_and_dates_without_ids()
    {
        var device = new TrustedDevice("dev-42", "iPhone · Home Screen", Now.AddDays(-3), Now.AddHours(-1), Now.AddDays(90), true);

        var row = DevicePresenter.Describe(device, connected: true, Now, CultureInfo.InvariantCulture);

        Assert.Equal("iPhone · Home Screen", row.Name);
        Assert.Equal("Connected now", row.State);
        Assert.Contains("paired 3 days ago · last used today", row.Detail, StringComparison.Ordinal);
        Assert.Contains("4 Feb 2027", row.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("dev-42", row.Detail, StringComparison.Ordinal);
        var ending = DevicePresenter.Describe(device with { ExpiresAt = Now.AddDays(1) }, false, Now, CultureInfo.InvariantCulture);
        Assert.Contains("Its trust ends tomorrow", ending.Detail, StringComparison.Ordinal);
        Assert.Contains("the most this PC trusts", DevicePresenter.Summary(4, 4), StringComparison.Ordinal);
    }

    [Fact]
    public void The_version_shows_the_release_and_a_short_commit()
    {
        Assert.Equal("0.1.0-alpha.1 (8d502bf)", TrayApplication.ShortVersion("0.1.0-alpha.1+8d502bfb74d80201492b27a583ce2682e9d76fe6"));
        Assert.Equal("0.1.0-alpha.1", TrayApplication.ShortVersion("0.1.0-alpha.1"));
        Assert.Equal("dev", TrayApplication.ShortVersion(null));
    }

    [Fact]
    public void The_firewall_is_described_without_changing_anything()
    {
        Assert.Equal(Tone.Good, FirewallWords.Describe(new FirewallRules(FirewallProfiles.Private, FirewallProfiles.None), FirewallProfiles.Private).Tone);
        Assert.Equal(Tone.Bad, FirewallWords.Describe(new FirewallRules(FirewallProfiles.None, FirewallProfiles.Public), FirewallProfiles.Public).Tone);
        Assert.Contains("Windows will ask", FirewallWords.Describe(new FirewallRules(FirewallProfiles.Private, FirewallProfiles.None), FirewallProfiles.Public).Text, StringComparison.Ordinal);
        Assert.Contains("choose Allow", FirewallWords.Describe(null, FirewallProfiles.None).Text, StringComparison.OrdinalIgnoreCase);
    }
}
