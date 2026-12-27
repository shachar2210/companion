using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Host;
using Companion.Host.Https;
using Companion.Host.LocalHttps;
using Companion.Windows.Networking;
using Companion.Windows.Shell;

namespace Companion.Desktop;

/// <summary>A line in Activity: when, how serious, what (never a secret, a code or transferred text).</summary>
internal sealed record ActivityEntry(DateTimeOffset At, Tone Tone, string Text);

/// <summary>Whether Windows Firewall lets phones reach Companion on the current network, in plain words.</summary>
internal sealed record FirewallView(Tone Tone, string Text);

/// <summary>
/// What is set up for each connection method on this PC, and which one is in use (M1.9). Both can be set up at once;
/// only the active one is served.
/// </summary>
/// <param name="TrustedReady">Trusted HTTPS has a certificate to serve: Companion's own (saved) or the files (both there).</param>
/// <param name="TrustedName">The dynv6 name of Companion's own certificate; null for certificate files.</param>
/// <param name="Local">This PC's local certificate, once made.</param>
/// <param name="LocalProblem">Why the local certificate can't be read, when it can't.</param>
internal sealed record ConnectionSetup(ConnectionMethod Active, TrustedKind TrustedKind, bool TrustedReady, string? TrustedName, LocalTrustInfo? Local, string? LocalProblem)
{
    public bool LocalReady => Local is not null;

    /// <summary>The address phones use with Local HTTPS (null until the certificate is made).</summary>
    public string? LocalAddress(int port) => Local is { } local ? $"https://{local.HostName}:{port}" : null;
}

/// <summary>An allowed network, as Settings lists it.</summary>
internal sealed record AllowedNetworkView(Guid Id, string Name, DateTimeOffset AllowedAt, bool Current);

/// <summary>One line of Settings › Advanced › Technical details: a label and a value (paths, ports: never a secret).</summary>
internal sealed record TechnicalDetail(string Label, string Value);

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

    /// <summary>
    /// M1.9: false for a copy started with developer options (e.g. a test copy beside the owner's installation): it
    /// never changes Start with Windows, and the window shows the choice as unavailable rather than refusing it.
    /// </summary>
    bool StartupChangeable { get; }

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

    /// <summary>M2.1: the owner's Screen Preview switch (off by default). Only the window changes it, never a phone.</summary>
    bool ScreenPreview { get; }

    /// <summary>Turns Screen Preview on or off (the owner's click); off stops every preview at once.</summary>
    void SetScreenPreview(bool on);

    /// <summary>M2.3: the owner's photo settings (on by default; the folder; what happens when photos arrive).</summary>
    PhotoSettings Photos { get; }

    /// <summary>Changes the photo settings (the owner's click): saved, and in effect at once; off stops a photo on its way.</summary>
    void SetPhotos(PhotoSettings photos);

    /// <summary>Lets the owner pick the photos' folder; null when cancelled, else a problem in words or "".</summary>
    string? ChoosePhotoFolder(IWin32Window owner);

    /// <summary>Opens the photos' folder in File Explorer (creating it when it doesn't exist yet).</summary>
    void OpenPhotoFolder();

    /// <summary>M2.4: what the owner sends to the iPhone: waiting, on its way, then the latest finished.</summary>
    IReadOnlyList<OutboxItem> Outbox { get; }

    /// <summary>A phone is connected and takes what is sent now.</summary>
    bool PhoneTakesFiles { get; }

    /// <summary>Adds files the owner dropped or chose; the owner's words for what happened (counts, never names).</summary>
    string SendToPhone(IReadOnlyList<string> paths);

    /// <summary>Lets the owner choose files to send; null when cancelled, else the words for what happened.</summary>
    string? ChooseFilesToSend(IWin32Window? owner);

    void CancelSend(int id);

    void CancelAllSends();

    void ClearSent();

    /// <summary>Whether File Explorer's Send to menu has "iPhone (Companion)" for this copy.</summary>
    SendToState SendToMenu { get; }

    /// <summary>False for a test copy: only the installed Companion changes the Send to menu.</summary>
    bool SendToMenuChangeable { get; }

    /// <summary>Adds or removes the Send to entry (the owner's click); null, or a problem in words.</summary>
    string? SetSendToMenu(bool on);

    /// <summary>The owner's choice: notify iPhones that turned notifications on when something waits for them.</summary>
    bool NotifyPhone { get; }

    void SetNotifyPhone(bool on);

    /// <summary>Notifications can go from this PC now (HTTPS, a push identity).</summary>
    bool CanNotify { get; }

    /// <summary>The names of the paired phones with notifications on.</summary>
    IReadOnlyList<string> NotifiedDevices { get; }

    /// <summary>Forgets allowed networks (after confirmation); the words for the outcome.</summary>
    string ForgetNetworks();

    void OpenDataFolder();

    /// <summary>Renews Companion's own certificate now (the owner asked); the outcome in words.</summary>
    Task<string> RenewCertificateAsync();

    /// <summary>Lets the owner pick certificate files (advanced); null when cancelled, else a problem or "".</summary>
    string? ChooseCertificateFiles(IWin32Window owner);

    void OpenCertificateFolder();

    // ---- The owner's buttons, Now Playing and power (M2.5)

    /// <summary>The owner's buttons, in their order (only this window changes them; phones press them by id).</summary>
    IReadOnlyList<Companion.Core.Buttons.ButtonDefinition> Buttons { get; }

    /// <summary>Keeps the buttons (the owner saved, removed or moved one); null, or a problem in words.</summary>
    string? SaveButtons(IReadOnlyList<Companion.Core.Buttons.ButtonDefinition> buttons);

    /// <summary>The shell's icon for an app, file or folder, for the page's tiles; null when there is none.</summary>
    System.Drawing.Image? ButtonIcon(Companion.Core.Buttons.ButtonKind kind, string path);

    /// <summary>Lets the owner pick what a button opens (a file or app, or a folder); null when cancelled.</summary>
    string? ChooseButtonTarget(IWin32Window owner, Companion.Core.Buttons.ButtonKind kind);

    /// <summary>The owner's Now Playing switch (on by default).</summary>
    bool NowPlaying { get; }

    void SetNowPlaying(bool on);

    /// <summary>The owner's switch for power from the iPhone (on by default).</summary>
    bool PowerFromPhone { get; }

    void SetPowerFromPhone(bool on);

    /// <summary>A restart or shutdown an iPhone asked for, while Windows counts down.</summary>
    PowerPending? PowerPending { get; }

    /// <summary>The owner's Cancel on the PC; the words for what happened.</summary>
    string CancelPower();

    // ---- Installing and updates (M2.5)

    /// <summary>What the Overview offers now: an update to a newer copy that was started, a newer release, or to install.</summary>
    IReadOnlyList<DesktopOffer> Offers { get; }

    /// <summary>The owner's click on an offer; null, or a problem in words (it may quit this copy: an update, an install).</summary>
    string? AcceptOffer(DesktopOffer offer);

    void DismissOffer(DesktopOffer offer);

    /// <summary>Where Companion is installed, when this is the installed copy.</summary>
    string? InstalledFolder { get; }

    /// <summary>This copy can install itself (it isn't the installed one, nor a test copy).</summary>
    bool CanInstall { get; }

    string? InstallHere();

    /// <summary>Starts Windows' uninstall of this installed copy (it asks first).</summary>
    void Uninstall();

    /// <summary>The owner's choice: ask GitHub once a day whether a newer Companion is out (off by default).</summary>
    bool UpdateChecks { get; }

    void SetUpdateChecks(bool on);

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

    // ---- Connection methods (M1.9)

    /// <summary>What is set up for Trusted and Local HTTPS, and which one is in use.</summary>
    ConnectionSetup Connection { get; }

    /// <summary>
    /// Uses the other method, after the owner confirmed in the window, and restarts Companion. Nothing of the other
    /// method is deleted, so switching back needs nothing set up again. A problem in words, or null.
    /// </summary>
    string? SwitchMethod(ConnectionMethod method);

    /// <summary>
    /// Makes this PC's local certificate, or (<paramref name="replace"/>, confirmed by the owner) a new one for the same
    /// name. Doesn't switch methods; when Local HTTPS is in use, Companion restarts with the new one. A problem, or null.
    /// </summary>
    string? MakeLocalCertificate(bool replace);

    /// <summary>Offers the local root certificate to iPhones for 10 minutes: plain HTTP, one public file, this network only.</summary>
    Task<CertificateDownloadResult> OpenCertificateDownloadAsync();

    /// <summary>Stops offering it (the owner moved on).</summary>
    Task CloseCertificateDownloadAsync();

    /// <summary>Saves the local root certificate (public) where the owner chooses, to get it to an iPhone another way. Null when cancelled, else a problem or "".</summary>
    string? SaveCertificateFile(IWin32Window owner);

    // ---- Networks (M1.9)

    /// <summary>The networks the owner allowed, the current one marked.</summary>
    IReadOnlyList<AllowedNetworkView> AllowedNetworks { get; }

    /// <summary>Forgets one allowed network (confirmed by the owner); the words for the outcome.</summary>
    string ForgetNetwork(Guid networkId);

    // ---- Advanced (M1.9)

    /// <summary>Paths, address and certificate source for Settings › Advanced (only when the owner opens them).</summary>
    IReadOnlyList<TechnicalDetail> TechnicalDetails { get; }
}

internal static class FirewallWords
{
    /// <summary>The firewall in plain words, for the setup's check (read-only: Companion never changes firewall rules).</summary>
    public static FirewallView Describe(FirewallRules? rules, FirewallProfiles current)
    {
        if (rules is null || current == FirewallProfiles.None)
        {
            return new(Tone.Neutral, "Windows may ask whether Companion may use the network. Choose Allow.");
        }

        if (rules.BlockedOn.HasFlag(current))
        {
            return new(Tone.Bad, "Windows Firewall blocks Companion on this network, so your iPhone can't reach it. Allow it in Windows Security › Firewall & network protection › Allow an app through firewall.");
        }

        if (rules.AllowedOn.HasFlag(current))
        {
            return new(Tone.Good, "Windows Firewall lets your iPhone reach Companion on this network.");
        }

        // Windows asks when Companion starts listening on the network. Its box for the kind of network this one is must
        // be ticked, or the rule allows the other kind only.
        return new(Tone.Neutral, current == FirewallProfiles.Public
            ? "Windows will ask whether Companion may use the network: choose Allow, with Public networks ticked (Windows treats this Wi-Fi as public)."
            : "Windows will ask whether Companion may use the network: choose Allow.");
    }
}
