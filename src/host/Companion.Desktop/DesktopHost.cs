using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;
using Companion.Host.Https;
using Companion.Windows.Networking;

namespace Companion.Desktop;

/// <summary>A line in Activity: when, how serious, what (never a secret, a code or transferred text).</summary>
internal sealed record ActivityEntry(DateTimeOffset At, Tone Tone, string Text);

/// <summary>Whether Windows Firewall lets phones reach Companion on the current network, in plain words.</summary>
internal sealed record FirewallView(Tone Tone, string Text);

/// <summary>
/// What the window reads and asks for (M1.7). The tray app implements it over the shared host; tests and the
/// screenshot renderer use a fake. The window never starts or stops a host itself, and never decides a pairing
/// request: only the owner's click does, through <see cref="Decide"/>.
/// </summary>
internal interface IDesktopHost
{
    HostStatus Status { get; }

    StartupState Startup { get; }

    /// <summary>Where Start with Windows points when it is set for another copy.</summary>
    string? StartupOtherPath { get; }

    /// <summary>The app's version, e.g. "0.1.0-alpha.1".</summary>
    string Version { get; }

    /// <summary>Recent activity, oldest first (at most 200).</summary>
    IReadOnlyList<ActivityEntry> Activity { get; }

    // ---- Pairing and devices

    IReadOnlyList<TrustedDevice> Devices { get; }

    string? ActiveDeviceId { get; }

    int DeviceCapacity { get; }

    IReadOnlyList<PairingAttempt> PendingPairings { get; }

    PairingCodeProblem NewPairingCode(out PairingCode? code);

    /// <summary>The owner's decision on a request (a click); false if it was already decided.</summary>
    bool Decide(PairingAttempt attempt, bool approve);

    /// <summary>Revokes after the owner confirmed; the words for the outcome (serious: needs attention, SEC-1).</summary>
    (string Text, bool Serious)? Revoke(TrustedDevice device);

    (string Text, bool Serious)? RevokeAll();

    // ---- Host and settings

    void Retry();

    void AllowNetwork();

    void Restart();

    void SetStartWithWindows(bool on);

    /// <summary>Forgets allowed networks (after confirmation); the words for the outcome.</summary>
    string ForgetNetworks();

    void OpenDataFolder();

    /// <summary>Renews Companion's own certificate now (the owner asked); the outcome in words.</summary>
    Task<string> RenewCertificateAsync();

    /// <summary>Lets the owner pick certificate files (advanced); null when cancelled, else a problem or "".</summary>
    string? ChooseCertificateFiles(IWin32Window owner);

    void OpenCertificateFolder();

    // ---- First-run setup

    InstallState Install { get; }

    CurrentNetwork DescribeNetwork();

    /// <summary>Allows the current network (the owner clicked Allow); a problem, or null.</summary>
    string? AllowCurrentNetwork();

    FirewallView DescribeFirewall();

    /// <summary>Checks a dynv6 token by listing its names; on success it is saved encrypted for this Windows user.</summary>
    Task<IReadOnlyList<Dynv6Zone>> ConnectDynv6Async(string token, CancellationToken cancellationToken);

    Task<Dynv6Zone> CreateNameAsync(CancellationToken cancellationToken);

    Task<Uri?> TermsOfServiceAsync(CancellationToken cancellationToken);

    /// <summary>Gets the first certificate for <paramref name="hostName"/> and switches to it (the owner agreed to the CA's terms).</summary>
    Task<RenewalOutcome> GetCertificateAsync(string hostName, IProgress<IssueStep> progress, CancellationToken cancellationToken);

    /// <summary>Starts (or restarts) the host for the setup's check step.</summary>
    Task<HostStartResult> StartHostAsync();

    /// <summary>The last DNS report (does the name point at this PC yet?).</summary>
    DnsSyncReport? LastDns { get; }

    void BeginSetup();

    void FinishSetup(bool startWithWindows);

    /// <summary>Opens a web page the owner asked for (dynv6, the CA's terms) in the default browser.</summary>
    void OpenWebPage(Uri page);
}

internal static class FirewallWords
{
    /// <summary>The firewall in plain words, for the setup's check (read-only: Companion never changes firewall rules).</summary>
    public static FirewallView Describe(FirewallRules? rules, FirewallProfiles current)
    {
        if (rules is null || current == FirewallProfiles.None)
        {
            return new(Tone.Neutral, "When your iPhone first connects, Windows may ask whether Companion may use the network. Choose Allow (private networks).");
        }

        if (rules.BlockedOn.HasFlag(current))
        {
            return new(Tone.Bad, "Windows Firewall blocks Companion on this network, so your iPhone can't reach it. Allow it in Windows Security › Firewall & network protection › Allow an app through firewall.");
        }

        if (rules.AllowedOn.HasFlag(current))
        {
            return new(Tone.Good, "Windows Firewall lets your iPhone reach Companion on this network.");
        }

        return new(Tone.Neutral, "Windows will ask the first time your iPhone connects: choose Allow.");
    }
}
