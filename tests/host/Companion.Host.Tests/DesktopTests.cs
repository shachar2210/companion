using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Desktop;
using Companion.Windows.Networking;
using Microsoft.Win32;

namespace Companion.Host.Tests;

/// <summary>
/// M1.6: the desktop app's own parts, without its windows: one instance per session, Start with Windows
/// (on a registry key of the test's own, never the real Run key), settings, launch options, the tray's
/// words for each state, and the controller that starts and stops the shared host.
/// </summary>
public sealed class SingleInstanceTests
{
    [Fact]
    public void The_first_copy_holds_the_session_and_a_second_one_asks_it_to_show_itself()
    {
        var name = $"Companion.Tests.{Guid.NewGuid():N}";
        using var shown = new ManualResetEventSlim();
        using var first = SingleInstance.Claim(name, shown.Set);
        Assert.True(first.IsFirst);

        // Another launch is another process: a mutex is re-entrant on the thread that owns it, so claim elsewhere.
        var secondWasFirst = true;
        var launch = new Thread(() =>
        {
            using var second = SingleInstance.Claim(name);
            secondWasFirst = second.IsFirst;
            second.SignalFirst();
        });
        launch.Start();
        launch.Join();

        Assert.False(secondWasFirst);

        Assert.True(shown.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "the first copy should hear the second launch");
    }

    [Fact]
    public void After_the_first_copy_quits_the_next_launch_is_first()
    {
        var name = $"Companion.Tests.{Guid.NewGuid():N}";
        SingleInstance.Claim(name).Dispose();

        using var next = SingleInstance.Claim(name);

        Assert.True(next.IsFirst);
    }

    [Fact]
    public void A_copy_that_crashed_leaves_no_stale_lock()
    {
        var name = $"Companion.Tests.{Guid.NewGuid():N}";
        SingleInstance? crashed = null;
        var thread = new Thread(() => crashed = SingleInstance.Claim(name)); // Owns the mutex, then its thread ends without releasing it.
        thread.Start();
        thread.Join();
        Assert.True(crashed!.IsFirst);

        // Windows abandons the mutex when the thread's native side has ended, a moment after Join returns (this test failed
        // now and then on a busy PC). A copy started after a real crash comes seconds later; give it up to 2 s here.
        var next = SingleInstance.Claim(name);
        for (var waited = Stopwatch.StartNew(); !next.IsFirst && waited.Elapsed < TimeSpan.FromSeconds(2);)
        {
            next.Dispose();
            Thread.Sleep(20);
            next = SingleInstance.Claim(name);
        }

        using (next)
        {
            Assert.True(next.IsFirst); // The abandoned mutex counts as free.
        }
    }

    [Fact]
    public void A_copy_with_its_own_data_folder_is_its_own_instance_and_the_normal_one_is_never_shared()
    {
        static HostCommandLine Options(params string[] args)
        {
            Assert.True(HostCommandLine.TryParse(args, out var parsed, out var error), error);
            return parsed;
        }

        var a = Path.Combine(Path.GetTempPath(), "companion-instance-a");
        var b = Path.Combine(Path.GetTempPath(), "companion-instance-b");
        var normal = SingleInstance.NameFor(null);
        var copyA = SingleInstance.NameFor(Options("--state-dir", a, "--port", "47625"));

        Assert.Equal(SingleInstance.DefaultName, normal);
        Assert.NotEqual(normal, copyA);
        Assert.NotEqual(copyA, SingleInstance.NameFor(Options("--state-dir", b, "--port", "47625")));

        // The same folder is the same instance, however it is written and whatever else is passed.
        Assert.Equal(copyA, SingleInstance.NameFor(Options("--state-dir", a.ToUpperInvariant() + Path.DirectorySeparatorChar, "--dry-run", "--insecure-dev-http")));

        // Options that keep the normal data folder share one name, apart from the normal instance.
        Assert.Equal(SingleInstance.DefaultName + ".Dev", SingleInstance.NameFor(Options("--port", "47625", "--insecure-dev-http")));
        Assert.DoesNotContain("companion-instance", copyA, StringComparison.OrdinalIgnoreCase); // A hash, never the path.
    }
}

/// <summary>
/// M2.4: the Send to entry, written and read in a temporary folder only (never the real SendTo folder), and the hand-over of
/// files from a second launch over a pipe of a name no other instance uses.
/// </summary>
public sealed class SendToTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("companion-sendto-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void The_entry_starts_this_copy_with_its_flag_and_another_copy_is_told_apart()
    {
        var shortcut = new Companion.Windows.Shell.SendToShortcut(_folder.FullName);
        var exe = Path.Combine(_folder.FullName, "app", "Companion.exe");
        var other = Path.Combine(_folder.FullName, "old", "Companion.exe");
        Assert.Equal(Companion.Windows.Shell.SendToState.Off, shortcut.State(exe));

        shortcut.Set(true, exe);

        Assert.Equal("iPhone (Companion).lnk", Path.GetFileName(shortcut.Path));
        Assert.True(File.Exists(shortcut.Path));
        Assert.Equal(Companion.Windows.Shell.SendToState.On, shortcut.State(exe));
        Assert.Equal(Companion.Windows.Shell.SendToState.OtherLocation, shortcut.State(other));
        Assert.Equal(exe, shortcut.Target(), StringComparer.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_folder.FullName, "*.tmp"));

        shortcut.Set(true, other); // Ticked again in another copy: that copy's now.
        Assert.Equal(Companion.Windows.Shell.SendToState.On, shortcut.State(other));
        shortcut.Set(false, other);
        Assert.Equal(Companion.Windows.Shell.SendToState.Off, shortcut.State(other));
        Assert.False(File.Exists(shortcut.Path));
    }

    [Fact]
    public void A_second_launch_hands_its_files_to_the_running_copy()
    {
        var name = $"Companion.Tests.{Guid.NewGuid():N}";
        var received = new System.Collections.Concurrent.BlockingCollection<IReadOnlyList<string>>();
        using (SendToHandoff.Listen(name, received.Add))
        {
            Assert.True(SendToHandoff.TrySend(name, [@"C:\a\photo.jpg", @"D:\b c\clip.mov"], TimeSpan.FromSeconds(5)));
            Assert.True(received.TryTake(out var paths, TimeSpan.FromSeconds(5)));
            Assert.Equal([@"C:\a\photo.jpg", @"D:\b c\clip.mov"], paths);

            // Another instance's name reaches nobody.
            Assert.False(SendToHandoff.TrySend(name + ".other", [@"C:\a\x.jpg"], TimeSpan.FromMilliseconds(200)));
        }

        Assert.False(SendToHandoff.TrySend(name, [@"C:\a\photo.jpg"], TimeSpan.FromMilliseconds(200))); // Stopped listening.
    }

    [Fact]
    public void A_hand_over_carries_full_paths_only()
    {
        Assert.Equal([@"C:\a.jpg"], SendToHandoff.Parse("[\"C:\\\\a.jpg\", \"relative.jpg\", \"\", \"\\\\\\\\?\\\\C:\\\\b.jpg\"]"u8).Take(1));
        Assert.DoesNotContain("relative.jpg", SendToHandoff.Parse("[\"C:\\\\a.jpg\", \"relative.jpg\"]"u8));
        Assert.Empty(SendToHandoff.Parse("not json"u8));
        Assert.Empty(SendToHandoff.Parse("{\"paths\":[]}"u8));
    }
}


public sealed class StartupRegistrationTests : IDisposable
{
    // A key of this test's own: the real Run key is never read or written by a test.
    private readonly string _key = $@"Software\Companion.Tests\{Guid.NewGuid():N}";
    private readonly StartupRegistration _startup;

    public StartupRegistrationTests() => _startup = new StartupRegistration(_key, "Companion");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);

    [Fact]
    public void Off_by_default_then_on_for_this_exe_in_the_background_then_off_again()
    {
        const string exe = @"C:\Users\Someone\Apps\Companion Portable\Companion.exe";
        Assert.Equal(StartupState.Off, _startup.State(exe));

        Assert.Null(_startup.Enable(exe));
        Assert.Equal(StartupState.On, _startup.State(exe));
        using (var key = Registry.CurrentUser.OpenSubKey(_key)!)
        {
            Assert.Equal($"\"{exe}\" --background", key.GetValue("Companion"));
        }

        Assert.Null(_startup.Disable());
        Assert.Equal(StartupState.Off, _startup.State(exe));
        Assert.Null(_startup.Disable()); // Nothing to remove: fine.
    }

    [Fact]
    public void An_entry_for_a_copy_that_moved_is_reported_and_enabling_replaces_it()
    {
        Assert.Null(_startup.Enable(@"D:\Old\Companion.exe"));
        const string exe = @"C:\New\Companion.exe";

        Assert.Equal(StartupState.OtherLocation, _startup.State(exe));
        Assert.Equal(@"D:\Old\Companion.exe", _startup.RegisteredExecutable());

        _startup.Enable(exe);
        Assert.Equal(StartupState.On, _startup.State(exe));
    }

    [Theory]
    [InlineData("\"C:\\A B\\Companion.exe\" --background", @"C:\A B\Companion.exe")]
    [InlineData(@"C:\Apps\Companion.exe --background", @"C:\Apps\Companion.exe")]
    [InlineData(@"C:\Apps\Companion.exe", @"C:\Apps\Companion.exe")]
    public void The_registered_program_is_read_from_the_command(string command, string exe) =>
        Assert.Equal(exe, StartupRegistration.ExecutableOf(command));
}

public sealed class DesktopSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("companion-desktop-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Without_a_file_the_S1_certificate_and_the_usual_port_are_used()
    {
        var settings = DesktopSettings.Load(_dir, out var problem);

        Assert.Null(problem);
        // The S1 files of the folder in use (M1.9): for %LOCALAPPDATA%\Companion that is the M1.6 path; for any other folder,
        // never the owner's real files.
        Assert.Equal(Path.Combine(_dir, "S1", "cert", "fullchain.pem"), settings.CertificatePath);
        Assert.Equal(Path.Combine(_dir, "S1", "cert", "key.pem"), settings.KeyPath);
        Assert.Equal(CompanionServerOptions.DefaultPort, settings.Port);
        Assert.False(File.Exists(Path.Combine(_dir, DesktopSettings.FileName))); // Loading never writes.
    }

    [Fact]
    public void Saved_paths_come_back_and_the_file_holds_paths_only()
    {
        var saved = new DesktopSettings { CertificatePath = @"D:\certs\chain.pem", KeyPath = @"D:\certs\key.pem", Port = 47616 };

        Assert.Null(saved.Save(_dir));
        var loaded = DesktopSettings.Load(_dir, out var problem);

        Assert.Null(problem);
        Assert.Equal(saved, loaded);
        var json = File.ReadAllText(Path.Combine(_dir, DesktopSettings.FileName));
        Assert.DoesNotContain("BEGIN", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Screen_preview_is_off_without_a_choice_and_an_older_file_keeps_it_off()
    {
        Assert.False(DesktopSettings.Load(_dir, out _).ScreenPreview);

        // A desktop.json from before M2.1 (no field) reads as off; the owner's choice comes back after a save.
        File.WriteAllText(Path.Combine(_dir, DesktopSettings.FileName), "{\"port\": 47615, \"https\": \"managed\", \"hostName\": \"pc-k7m2x9qa4t.dynv6.net\"}");
        var older = DesktopSettings.Load(_dir, out var problem);
        Assert.Null(problem);
        Assert.False(older.ScreenPreview);
        Assert.Null((older with { ScreenPreview = true }).Save(_dir));
        Assert.True(DesktopSettings.Load(_dir, out _).ScreenPreview);
        Assert.True(DesktopSettings.Load(_dir, out _).UsesManagedHttps); // Nothing else changed.
    }

    [Fact]
    public void Photos_are_on_by_default_in_the_default_folder_and_the_owners_choices_come_back()
    {
        var defaultFolder = Path.Combine(_dir, "Photos");
        var fresh = DesktopSettings.Load(_dir, out _);
        Assert.Null(fresh.Photos);
        Assert.Equal(new PhotoSettings(true, defaultFolder, PhotoAfterReceive.Open), DesktopPhotos.ToSettings(fresh.Photos, defaultFolder));

        // The owner's choices, saved: the default folder is kept as "no folder", so it follows Windows when Pictures moves.
        var chosen = new PhotoSettings(false, defaultFolder, PhotoAfterReceive.Save);
        Assert.Null((fresh with { Photos = DesktopPhotos.From(chosen, defaultFolder) }).Save(_dir));
        var json = File.ReadAllText(Path.Combine(_dir, DesktopSettings.FileName));
        Assert.DoesNotContain("folder\": \"", json, StringComparison.Ordinal);
        Assert.Equal(chosen, DesktopPhotos.ToSettings(DesktopSettings.Load(_dir, out _).Photos, defaultFolder));

        var elsewhere = new PhotoSettings(true, @"D:\iPhone photos", PhotoAfterReceive.ShowInFolder);
        Assert.Null((fresh with { Photos = DesktopPhotos.From(elsewhere, defaultFolder) }).Save(_dir));
        Assert.Equal(elsewhere, DesktopPhotos.ToSettings(DesktopSettings.Load(_dir, out _).Photos, defaultFolder));

        // A folder that isn't a full path, or an unknown choice, falls back to the defaults.
        Assert.Equal(new PhotoSettings(true, defaultFolder, PhotoAfterReceive.Open), DesktopPhotos.ToSettings(new DesktopPhotos(true, @"relative\photos", "teleport"), defaultFolder));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"port\": 99999, \"address\": \"not an address\"}")]
    public void A_broken_file_falls_back_to_the_defaults_and_says_so(string json)
    {
        File.WriteAllText(Path.Combine(_dir, DesktopSettings.FileName), json);

        var settings = DesktopSettings.Load(_dir, out var problem);

        Assert.NotNull(problem);
        Assert.Equal(CompanionServerOptions.DefaultPort, settings.Port);
        Assert.Null(settings.Address);
    }
}

public sealed class DesktopLaunchTests
{
    private static readonly DesktopSettings Settings = new() { CertificatePath = @"C:\s1\fullchain.pem", KeyPath = @"C:\s1\key.pem", Port = 47615 };

    [Fact]
    public void A_double_click_uses_the_settings_over_HTTPS()
    {
        Assert.True(DesktopLaunch.TryParse([], out var launch, out _));

        var options = launch.RuntimeOptions(Settings, @"C:\state");

        Assert.False(launch.Background);
        Assert.Equal((@"C:\s1\fullchain.pem", @"C:\s1\key.pem", false, false), (options.CertificatePath, options.KeyPath, options.InsecureDevHttp, options.DryRun));
        Assert.True(options.UsesTls);
        Assert.Equal(@"C:\state", options.StateDirectory);
    }

    [Fact]
    public void Start_with_Windows_starts_in_the_background()
    {
        Assert.True(DesktopLaunch.TryParse(["--background"], out var launch, out _));
        Assert.True(launch.Background);
        Assert.Null(launch.Overrides);
    }

    [Fact]
    public void Developers_can_override_with_the_console_hosts_options()
    {
        Assert.True(DesktopLaunch.TryParse(["--dry-run", "--port", "47699", "--state-dir", @"C:\temp\companion-dev"], out var launch, out _));

        var options = launch.RuntimeOptions(Settings, @"C:\state");

        Assert.True(options.DryRun);
        Assert.Equal(47699, options.Port);
        Assert.Equal(@"C:\temp\companion-dev", options.StateDirectory);
        Assert.True(options.UsesTls); // Still the settings' certificate.
    }

    [Fact]
    public void Plain_HTTP_only_when_asked_for_explicitly_never_as_a_fallback()
    {
        Assert.True(DesktopLaunch.TryParse(["--insecure-dev-http"], out var dev, out _));
        Assert.True(dev.RuntimeOptions(Settings, @"C:\state").InsecureDevHttp);

        var missing = Settings with { CertificatePath = @"C:\nowhere\fullchain.pem" };
        Assert.True(DesktopLaunch.TryParse([], out var normal, out _));
        var options = normal.RuntimeOptions(missing, @"C:\state");
        Assert.False(options.InsecureDevHttp);
        Assert.True(options.UsesTls);
    }

    [Fact]
    public void Explorers_Send_to_starts_in_the_background_and_every_argument_after_its_flag_is_a_file()
    {
        Assert.True(DesktopLaunch.TryParse(["--state-dir", @"C:	empdev", "--send-to-iphone", @"C:aphoto.jpg", "--dry-run", @"D: cclip.mov"], out var launch, out var error), error);

        Assert.True(launch.Background);
        Assert.Equal([@"C:aphoto.jpg", "--dry-run", @"D: cclip.mov"], launch.SendPaths); // A file may look like an option.
        Assert.Equal(@"C:	empdev", launch.Overrides!.StateDirectory);
        Assert.False(launch.Overrides.DryRun);

        Assert.True(DesktopLaunch.TryParse(["--send-to-iphone"], out var empty, out _));
        Assert.Empty(empty.SendPaths!);
        Assert.True(DesktopLaunch.TryParse([], out var normal, out _));
        Assert.Null(normal.SendPaths);
    }

    [Fact]
    public void Unknown_options_are_refused()
    {
        Assert.False(DesktopLaunch.TryParse(["--open-firewall"], out _, out var error));
        Assert.NotNull(error);
    }
}

public sealed class TrayPresenterTests
{
    private static HostStatus Status(HostPhase phase = HostPhase.Running) =>
        new(phase, null, null, new Uri("https://companion.test:47615/"), "companion.test", DateTimeOffset.UtcNow.AddDays(60), false, "Home Wi-Fi", false, LanAccessState.Open, null, 1, false, false);

    [Fact]
    public void Each_state_gets_its_own_look_and_plain_words()
    {
        Assert.Equal((TrayLook.Ready, "Running on \"Home Wi-Fi\""), Look(Status()));
        Assert.Equal((TrayLook.Connected, "Running on \"Home Wi-Fi\""), Look(Status() with { ConnectedDevice = "iPhone · Home Screen" }));
        Assert.Equal((TrayLook.Waiting, "Waiting: this network isn't allowed yet"), Look(Status() with { NetworkNeedsApproval = true, LoopbackOnly = true, Lan = null }));
        Assert.Equal((TrayLook.Waiting, "Waiting: the network changed"), Look(Status() with { Lan = LanAccessState.AddressGone }));
        Assert.Equal((TrayLook.Waiting, "Pairing paused: trusted devices couldn't be saved"), Look(Status() with { PairingPaused = true }));
        Assert.Equal((TrayLook.Idle, "Starting…"), Look(Status(HostPhase.Starting)));
        Assert.Equal((TrayLook.Error, "Not running: the HTTPS certificate needs attention"), Look(Status(HostPhase.Failed) with { Failure = HostStartFailure.Certificate }));
        Assert.Equal((TrayLook.Error, "Not running: another Companion is using the port"), Look(Status(HostPhase.Failed) with { Failure = HostStartFailure.PortInUse }));
        Assert.Equal((TrayLook.Error, "Not running"), Look(Status(HostPhase.Failed) with { Failure = HostStartFailure.Unexpected }));

        // M1.8: on this PC only because Windows hadn't identified the network at the start, in the words of the
        // same thing happening later (the LAN monitor's state).
        var unidentified = Status() with { LoopbackOnly = true, Lan = null, NetworkName = null, NetworkUnidentified = true };
        Assert.Equal((TrayLook.Waiting, "Waiting: Windows can't identify the network"), Look(unidentified));
        Assert.Equal(Look(Status() with { Lan = LanAccessState.NetworkUnidentified }), Look(unidentified));
        Assert.Equal((TrayLook.Waiting, "Running on this PC only"), Look(unidentified with { NetworkUnidentified = false })); // Asked to (a developer's --address 127.0.0.1).
    }

    [Fact]
    public void Screen_preview_shows_in_the_tray_and_on_the_overview_only_once_turned_on()
    {
        var viewing = Status() with { ConnectedDevice = "iPhone", ScreenPreviewEnabled = true, ScreenViewer = "iPhone" };
        Assert.Equal("Connected: iPhone · viewing your screen", TrayPresenter.Describe(viewing).PhoneLine);
        Assert.Contains("viewing your screen", TrayPresenter.Describe(viewing).Tooltip, StringComparison.Ordinal);
        Assert.Equal("Connected: iPhone", TrayPresenter.Describe(viewing with { ScreenViewer = null }).PhoneLine);

        OverviewRow? Row(HostStatus status) =>
            OverviewPresenter.Describe(status, StartupState.Off, DateTimeOffset.UtcNow).Rows.SingleOrDefault(r => r.Label == "Screen Preview");
        Assert.Null(Row(Status())); // Off, the default: no row.
        Assert.Equal(new OverviewRow("Screen Preview", "On · nobody is viewing", Tone.Neutral), Row(Status() with { ScreenPreviewEnabled = true }));
        Assert.Equal(new OverviewRow("Screen Preview", "iPhone is viewing your screen", Tone.Warning), Row(viewing));

        Assert.Equal(Tone.Warning, ScreenPreviewWords.Describe(true, "iPhone").Tone);
        Assert.StartsWith("Off:", ScreenPreviewWords.Describe(false, null).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_menu_says_who_is_connected_and_offers_what_helps()
    {
        var connected = TrayPresenter.Describe(Status() with { ConnectedDevice = "iPhone" });
        Assert.Equal("Connected: iPhone", connected.PhoneLine);
        Assert.False(connected.OfferRetry);
        Assert.True(TrayPresenter.Describe(Status() with { NetworkNeedsApproval = true }).OfferAllowNetwork);
        Assert.True(TrayPresenter.Describe(Status(HostPhase.Failed)).OfferRetry);
        Assert.Equal("Phones can't connect", TrayPresenter.Describe(Status(HostPhase.Failed)).PhoneLine);

        // Waiting for Windows to identify the network: Try again looks now (M1.8). A developer's host on this PC
        // only is where it was asked to be, and offers nothing.
        var onThisPc = Status() with { LoopbackOnly = true, Lan = null, NetworkName = null };
        Assert.True(TrayPresenter.Describe(onThisPc with { NetworkUnidentified = true }).OfferRetry);
        Assert.False(TrayPresenter.Describe(onThisPc).OfferRetry);
        Assert.False(TrayPresenter.Describe(Status()).OfferRetry);
    }

    [Fact]
    public void Tooltips_fit_Windows_limit()
    {
        var view = TrayPresenter.Describe(Status() with { NetworkName = new string('N', 200), ConnectedDevice = new string('D', 64) });
        Assert.True(view.Tooltip.Length <= TrayPresenter.TooltipLimit);
    }

    [Fact]
    public void Failures_say_what_to_do_without_offering_insecure_shortcuts()
    {
        Assert.Contains("never falls back to unencrypted HTTP", TrayPresenter.Recovery(HostStartFailure.Certificate), StringComparison.Ordinal);
        Assert.Contains("press Q in its window", TrayPresenter.Recovery(HostStartFailure.PortInUse), StringComparison.Ordinal);
        Assert.Contains("doesn't stop other programs", TrayPresenter.Recovery(HostStartFailure.PortInUse), StringComparison.Ordinal);
    }

    [Fact]
    public void A_pairing_request_shows_who_how_and_the_code_to_compare()
    {
        var pairing = new PairingService(TimeProvider.System, TimeSpan.FromMinutes(5));
        var attempt = pairing.TryRedeemCode(pairing.IssueTicket().Code, "iPhone · Home Screen", "192.168.1.23")!;

        var text = TrayPresenter.DescribeRequest(attempt);

        Assert.Contains("\"iPhone · Home Screen\" at 192.168.1.23 typed the pairing code.", text, StringComparison.Ordinal);
        Assert.Contains($"{attempt.ConfirmationCode[..3]} {attempt.ConfirmationCode[3..]}", text, StringComparison.Ordinal);
        Assert.Equal("Pairing denied. Choose New code to pair a phone.", TrayPresenter.DescribeDecision(attempt, PairingDecision.Denied));
    }

    [Fact]
    public void A_revocation_is_called_done_only_when_saved()
    {
        var device = new TrustedDevice("Xk2pQ7vN0aLm4RtY8sWc1g", "iPhone", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90), PairedSecurely: true);
        Assert.False(TrayPresenter.DescribeRevocation(new RevocationResult([device], RevocationPersistence.Saved, null), "\"iPhone\"", null).Serious);
        var (text, serious) = TrayPresenter.DescribeRevocation(new RevocationResult([device], RevocationPersistence.NotDurable, "disk full"), "\"iPhone\"", @"C:\state\trusted-devices.dat");
        Assert.True(serious);
        Assert.StartsWith("REVOCATION NOT DURABLE", text, StringComparison.Ordinal);
        Assert.Contains(@"C:\state\trusted-devices.dat", text, StringComparison.Ordinal);
    }

    private static (TrayLook, string) Look(HostStatus status)
    {
        var view = TrayPresenter.Describe(status);
        return (view.Look, view.StatusLine);
    }
}

public sealed class HostControllerTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly string _state = Directory.CreateTempSubdirectory("companion-controller-").FullName;

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    [Fact]
    public async Task Starts_restarts_and_stops_the_shared_host_and_reports_each_change()
    {
        var created = 0;
        var changes = 0;
        await using var controller = Create();
        controller.RuntimeCreated += _ => created++;
        controller.Changed += () => Interlocked.Increment(ref changes);

        Assert.True((await controller.StartAsync(mayAsk: true)).IsStarted);
        var first = controller.Runtime!;
        Assert.Equal(HostPhase.Running, controller.Status.Phase);

        Assert.True((await controller.StartAsync(mayAsk: true)).IsStarted); // Restart.
        Assert.NotSame(first, controller.Runtime);
        Assert.Equal(HostPhase.Stopped, first.GetStatus().Phase); // The old one let everything go.

        await controller.StopAsync();
        Assert.Null(controller.Runtime);
        Assert.Equal(HostPhase.Stopped, controller.Status.Phase);
        Assert.Equal(2, created);
        Assert.True(changes >= 3);
    }

    [Fact]
    public async Task A_failed_start_keeps_why_and_holds_nothing_open()
    {
        await using var controller = Create(o => o with { CertificatePath = Path.Combine(_state, "none.pem") });

        var result = await controller.StartAsync(mayAsk: true);

        Assert.Equal(HostStartFailure.Certificate, result.Failure);
        Assert.Null(controller.Runtime);
        Assert.Equal((HostPhase.Failed, HostStartFailure.Certificate), (controller.Status.Phase, controller.Status.Failure));
        Assert.Contains("could not read the certificate", controller.Status.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starting_on_its_own_never_asks_about_a_network_and_waits_instead()
    {
        var asked = 0;
        var approvals = new MemoryApprovedNetworkStore();
        await using var controller = Create(o => o with { Address = null }, (_, _) => Task.FromResult(++asked > 0), new HostPlatform
        {
            EnumerateNetworks = () => [new NetworkCandidate("wifi-0", "Wi-Fi", NetworkInterfaceType.Wireless80211, IPAddress.Parse("192.168.77.5"), 24, true)],
            ProbeNetwork = _ => new NetworkProfile("Café", NetworkCategory.Public, Guid.NewGuid()),
            ApprovedNetworkStore = _ => approvals,
            DeviceStore = _ => new MemoryDeviceStore(),
            Foreground = () => new FakeForegroundApps(),
            FirewallRules = () => null,
        });

        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);

        Assert.Equal(0, asked);
        Assert.True(controller.Status.NetworkNeedsApproval);
        Assert.True(TrayPresenter.Describe(controller.Status).OfferAllowNetwork);
    }

    [Fact]
    public void Only_a_lost_address_or_a_missing_network_restarts_after_a_network_change()
    {
        var running = new HostStatus(HostPhase.Running, null, null, null, Name, null, false, "Home", false, LanAccessState.Open, null, 0, false, false);
        static bool Unasked() => throw new InvalidOperationException("the network is looked at only when it decides");

        Assert.False(HostController.NeedsRestart(running, Unasked));
        Assert.True(HostController.NeedsRestart(running with { Lan = LanAccessState.AddressGone }, Unasked));
        Assert.False(HostController.NeedsRestart(running with { Lan = LanAccessState.NetworkNotApproved }, Unasked)); // Waits for the approved network to return.
        Assert.True(HostController.NeedsRestart(running with { Phase = HostPhase.Failed, Failure = HostStartFailure.Network }, Unasked));
        Assert.False(HostController.NeedsRestart(running with { Phase = HostPhase.Failed, Failure = HostStartFailure.Certificate }, Unasked)); // No retry loop.
        Assert.False(HostController.NeedsRestart(running with { Phase = HostPhase.Failed, Failure = HostStartFailure.PortInUse }, Unasked));
        Assert.False(HostController.NeedsRestart(running with { Phase = HostPhase.Failed, Failure = HostStartFailure.Unexpected }, Unasked)); // The owner decides.
        Assert.False(HostController.NeedsRestart(running with { LoopbackOnly = true, Lan = null, NetworkName = null }, Unasked)); // Asked to stay on this PC (--address 127.0.0.1).
    }

    [Fact]
    public void A_host_waiting_on_this_PC_only_restarts_once_the_PC_is_on_an_allowed_network_and_only_then()
    {
        var waiting = new HostStatus(HostPhase.Running, null, null, null, Name, null, LoopbackOnly: true, null, NetworkNeedsApproval: true, null, null, 0, false, false);
        var unidentified = waiting with { NetworkNeedsApproval = false, NetworkUnidentified = true };

        Assert.True(HostController.NeedsRestart(waiting, () => true)); // Back home from a network that wasn't allowed.
        Assert.True(HostController.NeedsRestart(unidentified, () => true)); // Windows has identified the home network by now.
        Assert.False(HostController.NeedsRestart(waiting, () => false)); // Still somewhere else: a restart would change nothing.
        Assert.False(HostController.NeedsRestart(unidentified, () => false));
    }

    [Fact]
    public async Task A_network_change_restarts_a_host_that_found_no_network_once_it_settles()
    {
        var networks = new List<NetworkCandidate>();
        await using var controller = Create(o => o with { Address = null }, platform: new HostPlatform
        {
            EnumerateNetworks = () => [.. networks],
            DeviceStore = _ => new MemoryDeviceStore(),
            Foreground = () => new FakeForegroundApps(),
            FirewallRules = () => null,
        }, networkSettle: TimeSpan.FromMilliseconds(50));
        Assert.Equal(HostStartFailure.Network, (await controller.StartAsync(mayAsk: false)).Failure);
        var created = 0;
        controller.RuntimeCreated += _ => Interlocked.Increment(ref created);

        controller.OnNetworkChanged();
        controller.OnNetworkChanged(); // Several events, one restart.
        await Eventually.TrueAsync(() => created == 1, "one restart after the change settled");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, created);
    }

    [Fact]
    public void Quitting_finishes_whatever_the_stop_does_and_never_leaves_input_held()
    {
        var (released, reported) = (0, new List<Exception>());

        // A stop that works: nothing more to do.
        TrayApplication.StopWithin(() => Task.CompletedTask, TimeSpan.FromSeconds(5), () => released++, reported.Add);
        Assert.Equal((0, 0), (released, reported.Count));

        // A stop that fails (M1.8: reading a certificate already let go). Before, this exception left the quit
        // half done: no icon, no window, and a process that ignored every later launch.
        TrayApplication.StopWithin(() => throw new System.Security.Cryptography.CryptographicException("m_safeCertContext is an invalid handle."), TimeSpan.FromSeconds(5), () => released++, reported.Add);
        Assert.Equal(1, released);
        Assert.IsType<System.Security.Cryptography.CryptographicException>(Assert.Single(reported));

        // A stop that hangs: held buttons and keys are released anyway, and the quit goes on.
        using var never = new ManualResetEventSlim();
        TrayApplication.StopWithin(() => Task.Run(() => never.Wait(TimeSpan.FromSeconds(30))), TimeSpan.FromMilliseconds(100), () => released++, reported.Add);
        Assert.Equal(2, released);
        Assert.Single(reported);
        never.Set();
    }

    [Fact]
    public async Task Disposing_stops_the_host_and_twice_is_harmless()
    {
        var controller = Create();
        await controller.StartAsync(mayAsk: true);
        var runtime = controller.Runtime!;

        await controller.DisposeAsync();
        await controller.DisposeAsync();

        Assert.Equal(HostPhase.Stopped, runtime.GetStatus().Phase);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.StartAsync(mayAsk: true));
    }

    private HostController Create(
        Func<HostRuntimeOptions, HostRuntimeOptions>? configure = null,
        Func<NetworkApprovalRequest, CancellationToken, Task<bool>>? ask = null,
        HostPlatform? platform = null,
        TimeSpan? networkSettle = null)
    {
        var options = new HostRuntimeOptions
        {
            CertificatePath = _files.CertificatePath,
            KeyPath = _files.KeyPath,
            Address = IPAddress.Loopback,
            Port = 0,
            StateDirectory = _state,
            DryRun = true,
            NoDnsUpdate = true,
        };
        return new HostController(
            () => configure?.Invoke(options) ?? options,
            ask ?? ((_, _) => throw new InvalidOperationException("no network question expected")),
            platform ?? new HostPlatform { DeviceStore = _ => new MemoryDeviceStore(), Foreground = () => new FakeForegroundApps(), FirewallRules = () => null },
            networkSettle);
    }
}
