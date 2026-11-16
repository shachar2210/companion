using System.Windows.Forms;
using Companion.Desktop;
using Companion.Host.Https;

namespace Companion.Host.Tests;

/// <summary>
/// The owner's first fresh install (2026-11-16): waits in the setup looked stuck, with nothing moving while Companion
/// worked. Every wait now shows a turning ring and says what it waits for; nothing turns once the wait is over, or
/// when the owner has to act.
/// </summary>
public sealed class SetupWaitingTests
{
    [Fact]
    public void Getting_the_certificate_shows_what_is_being_done_until_it_is_done()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress, CertificateGate = new TaskCompletionSource<RenewalOutcome>() };
            using var window = Build(host);
            window.ShowSetup(SetupStep.SecureConnection);
            var setup = Descendants(window).OfType<SetupPage>().Single();
            Click(window, "Continue"); // Trusted HTTPS.
            Descendants(window).OfType<TextBox>().Single().Text = "a-token-for-the-test";
            Click(window, "Connect");
            Pump(() => Descendants(window).OfType<CheckBox>().Any(c => c.Text.StartsWith("I agree", StringComparison.Ordinal)));
            Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("I agree", StringComparison.Ordinal)).Checked = true;
            Assert.False(setup.WaitingLine.Busy);

            Click(window, "Get certificate");

            Assert.True(setup.WaitingLine.Busy);
            Assert.StartsWith("Getting your certificate", setup.WaitingLine.Text, StringComparison.Ordinal);
            var created = Lines(window, setup).Single(l => l.Text == "Creating your name at dynv6");
            Assert.False(created.Busy); // Done: its dot is green.
            Assert.Equal(Tone.Good, created.Tone);

            host.CertificateProgress!.Report(IssueStep.WaitingForDns);
            Application.DoEvents();
            var waiting = Lines(window, setup).Single(l => l.Text == SetupFlow.Describe(IssueStep.WaitingForDns));
            Assert.True(waiting.Busy); // The step under way turns.

            host.CertificateGate.SetResult(new RenewalOutcome(RenewalResult.Issued, "New certificate."));
            Application.DoEvents();

            Assert.False(waiting.Busy);
            Assert.Equal(Tone.Good, waiting.Tone);
            Assert.False(setup.WaitingLine.Busy);
        });
    }

    [Fact]
    public void A_failed_certificate_request_stops_turning_and_marks_the_step_that_failed()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress, CertificateGate = new TaskCompletionSource<RenewalOutcome>() };
            using var window = Build(host);
            window.ShowSetup(SetupStep.SecureConnection);
            var setup = Descendants(window).OfType<SetupPage>().Single();
            Click(window, "Continue");
            Descendants(window).OfType<TextBox>().Single().Text = "a-token-for-the-test";
            Click(window, "Connect");
            Pump(() => Descendants(window).OfType<CheckBox>().Any(c => c.Text.StartsWith("I agree", StringComparison.Ordinal)));
            Descendants(window).OfType<CheckBox>().Single(c => c.Text.StartsWith("I agree", StringComparison.Ordinal)).Checked = true;
            Click(window, "Get certificate");
            host.CertificateProgress!.Report(IssueStep.Validating);
            Application.DoEvents();

            host.CertificateGate.SetResult(new RenewalOutcome(RenewalResult.Failed, "Let's Encrypt couldn't check the name."));
            Application.DoEvents();

            var failed = Lines(window, setup).Single(l => l.Text == SetupFlow.Describe(IssueStep.Validating));
            Assert.False(failed.Busy);
            Assert.Equal(Tone.Bad, failed.Tone);
            Assert.False(setup.WaitingLine.Busy);
            Assert.DoesNotContain(Lines(window, setup), l => l.Busy);
        });
    }

    [Fact]
    public void Getting_ready_says_what_it_still_checks_and_stops_once_everything_is_green()
    {
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress, LastDns = null };
            host.Status = host.Status with { Phase = HostPhase.Starting };
            using var window = Build(host);

            window.ShowSetup(SetupStep.Check);
            var setup = Descendants(window).OfType<SetupPage>().Single();
            var table = Descendants(setup).OfType<InfoTable>().Single();
            Assert.Equal("Starting Companion…", setup.WaitingLine.Text);
            Assert.True(table.Busy);

            host.Status = DesktopUiTests.Running(); // Started; the name isn't pointed yet, Windows hasn't asked yet.
            window.ShowStatus();
            Assert.Equal("Still checking the address and Windows Firewall…", setup.WaitingLine.Text);

            host.LastDns = new DnsSyncReport(DnsSyncStatus.InSync, "points to this PC");
            window.ShowStatus();
            Assert.Equal("Waiting for Windows Firewall: answer its question when it appears…", setup.WaitingLine.Text);

            host.Firewall = new FirewallView(Tone.Good, "Windows Firewall lets your iPhone reach Companion on this network.");
            setup.OnFirewallWatch();
            Assert.False(setup.WaitingLine.Busy);
            Assert.False(table.Busy);
        });
    }

    [Fact]
    public void Nothing_turns_when_the_owner_has_to_act()
    {
        var running = DesktopUiTests.Running();
        OverviewRow[] blocked = [new("Companion", "Running", Tone.Good), new("Windows Firewall", "Windows Firewall blocks Companion on this network.", Tone.Bad)];
        Assert.Null(SetupPage.CheckWaitingFor(running, blocked)); // The red row says what to do; waiting won't help.
        Assert.Null(SetupPage.CheckWaitingFor(running with { Phase = HostPhase.Failed }, [new("Companion", "Didn't start", Tone.Bad)]));
        Assert.Null(SetupPage.CheckWaitingFor(running, [new("Companion", "Running", Tone.Good)]));

        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Status = host.Status with { TrustedDevices = 0 };
            using var window = Build(host);
            window.ShowSetup(SetupStep.Pair);
            var setup = Descendants(window).OfType<SetupPage>().Single();
            Assert.Equal("Waiting for your iPhone's request…", setup.WaitingLine.Text);

            var pairing = new Companion.Core.Pairing.PairingService(TimeProvider.System, TimeSpan.FromMinutes(5));
            var attempt = pairing.TryRedeemCode(pairing.IssueTicket().Code, "iPhone · Home Screen", "192.168.1.23")!;
            host.Pending.Add(attempt);
            window.OnPairingRequested(attempt);
            Assert.False(setup.WaitingLine.Busy); // The owner compares the code and decides.

            window.ShowSetup(SetupStep.Done);
            Assert.False(setup.WaitingLine.Busy);
        });
    }

    [Fact]
    public void The_ring_runs_no_timer_while_its_window_is_not_on_screen()
    {
        // UI tests never show a window, so this is the hidden case: a window closed to the tray, or never opened.
        DesktopUiTests.OnSta(() =>
        {
            var host = new FakeDesktopHost { Install = InstallState.SetupInProgress };
            host.Status = host.Status with { Phase = HostPhase.Starting };
            using var window = Build(host);
            window.ShowSetup(SetupStep.Check);
            var setup = Descendants(window).OfType<SetupPage>().Single();

            Assert.True(setup.WaitingLine.Busy);
            Assert.False(setup.WaitingLine.Turning);
            Assert.False(Descendants(setup).OfType<InfoTable>().Single().Turning);
        });
    }

    /// <summary>Lets posted continuations run (the token check finishes on the UI thread) until <paramref name="done"/>.</summary>
    private static void Pump(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }

        Assert.True(done());
    }

    private static MainWindow Build(FakeDesktopHost host)
    {
        var window = new MainWindow(host, TrayIcons.LoadMark(new System.Drawing.Size(32, 32)));
        _ = window.Handle;
        window.Navigate(PageKind.Overview);
        return window;
    }

    /// <summary>The progress lines in the page (not the footer's busy line).</summary>
    private static List<DotLabel> Lines(Control root, SetupPage setup) => [.. Descendants(root).OfType<DotLabel>().Where(l => !ReferenceEquals(l, setup.WaitingLine))];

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
}
