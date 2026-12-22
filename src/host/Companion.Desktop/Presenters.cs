using System.Globalization;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Host;
using Companion.Host.Https;
using Companion.Host.LocalHttps;
using Companion.Windows.Shell;

namespace Companion.Desktop;

/// <summary>What the owner can do about something on the Overview.</summary>
internal enum OverviewAction
{
    None,
    Retry,
    AllowNetwork,
    RenewCertificate,
    OpenSettings,
    Pair,

    /// <summary>Settings › Connection › Manage connection (M1.9).</summary>
    ManageConnection,
}

internal sealed record OverviewRow(string Label, string Value, Tone Tone);

internal sealed record AttentionItem(string Text, OverviewAction Action, string? ActionText);

/// <summary>The Overview at a glance: a headline, a few rows, and only what needs attention.</summary>
internal sealed record OverviewView(Tone Tone, string Headline, string Detail, IReadOnlyList<OverviewRow> Rows, IReadOnlyList<AttentionItem> Attention);

/// <summary>
/// The Overview page (M1.7), from the host's status: understandable in a few seconds, no diagnostics when all is
/// well. Pure, so every state is tested; the tray uses the same status (<see cref="TrayPresenter"/>), so the two agree.
/// </summary>
internal static class OverviewPresenter
{
    /// <summary>A certificate the owner renews by hand (files) is flagged this long before it expires.</summary>
    public static readonly TimeSpan ExpirySoon = TimeSpan.FromDays(14);

    public static OverviewView Describe(HostStatus status, StartupState startup, DateTimeOffset now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var tray = TrayPresenter.Describe(status);
        var attention = new List<AttentionItem>();

        var (tone, headline, detail) = status switch
        {
            { Phase: HostPhase.NotStarted or HostPhase.Starting } => (Tone.Neutral, "Starting…", "Companion is getting ready."),
            { Phase: HostPhase.Stopped } => (Tone.Neutral, "Stopped", "Phones can't connect until Companion starts again."),
            { Phase: HostPhase.Failed } => (Tone.Bad, "Companion isn't running", status.Problem ?? TrayPresenter.FailureLine(status.Failure)),
            { ConnectedDevice: { } phone } => (Tone.Good, "Connected", $"{phone} is using this PC."),
            _ when tray.Look == TrayLook.Waiting => (Tone.Warning, "Waiting", Sentence(tray.StatusLine.Replace("Waiting: ", string.Empty, StringComparison.Ordinal))),
            { TrustedDevices: 0 } => (Tone.Good, "Ready to pair", "Pair your iPhone to start using Companion."),
            _ => (Tone.Good, "Ready", "Open Companion on your iPhone to connect."),
        };

        if (status.Phase == HostPhase.Failed)
        {
            attention.Add(new(TrayPresenter.Recovery(status.Failure), OverviewAction.Retry, "Try again"));
        }

        var rows = new List<OverviewRow>();

        // Network
        if (status.Phase == HostPhase.Running)
        {
            rows.Add(status switch
            {
                { NetworkNeedsApproval: true } => new OverviewRow("Network", "This network isn't allowed yet", Tone.Warning),
                { Lan: LanAccessState.AddressGone } => new OverviewRow("Network", "The network changed; reconnecting", Tone.Warning),
                { Lan: LanAccessState.NetworkNotApproved } => new OverviewRow("Network", "On a network you haven't allowed", Tone.Warning),
                { Lan: LanAccessState.NetworkUnidentified } or { NetworkUnidentified: true } => new OverviewRow("Network", "Windows can't identify the network", Tone.Warning),
                { NetworkName: { } name } => new OverviewRow("Network", $"{name} · phones can connect", Tone.Good),
                { LoopbackOnly: true } => new OverviewRow("Network", "This PC only", Tone.Warning),
                _ => new OverviewRow("Network", "Unknown", Tone.Neutral),
            });
            if (status.NetworkNeedsApproval)
            {
                attention.Add(new("Phones can connect only on networks you allow. Allow this one only if it is your own home network.", OverviewAction.AllowNetwork, "Allow this network…"));
            }
            else if (status.NetworkUnidentified)
            {
                attention.Add(new("Windows hadn't identified this PC's network when Companion started, so phones can't connect yet. Companion looks again when the network changes; you can also look now.", OverviewAction.Retry, "Try again"));
            }
        }

        // Phone
        rows.Add(status switch
        {
            { ConnectedDevice: { } phone } => new OverviewRow("Phone", $"{phone} · connected", Tone.Good),
            { Phase: HostPhase.Running, TrustedDevices: 0 } => new OverviewRow("Phone", "None paired yet", Tone.Neutral),
            { Phase: HostPhase.Running, TrustedDevices: var n } => new OverviewRow("Phone", $"Not connected · {n} trusted", Tone.Neutral),
            _ => new OverviewRow("Phone", "Not connected", Tone.Neutral),
        });
        if (status is { Phase: HostPhase.Running, TrustedDevices: 0, PairingPaused: false })
        {
            attention.Add(new("No phone is paired yet.", OverviewAction.Pair, "Pair a phone"));
        }

        if (status.PairingPaused)
        {
            attention.Add(new("Trusted devices couldn't be saved, so pairing is paused and phones are disconnected. Companion keeps retrying; see Activity.", OverviewAction.None, null));
        }

        // Secure connection
        if (status.Https is { } https)
        {
            rows.Add(DescribeHttps(https, now, culture, out var httpsAttention));
            if (httpsAttention is not null)
            {
                attention.Add(httpsAttention);
            }
        }
        else if (status.Phase == HostPhase.Running && !status.DryRun)
        {
            rows.Add(new OverviewRow("Secure connection", "Off (development mode)", Tone.Warning));
        }

        // Screen Preview (M2.1): only once the owner turned it on, and loud while a phone is viewing.
        if (status.Phase == HostPhase.Running && (status.ScreenPreviewEnabled || status.ScreenViewer is not null))
        {
            rows.Add(status.ScreenViewer is { } viewer
                ? new OverviewRow("Screen Preview", $"{viewer} is viewing your screen", Tone.Warning)
                : new OverviewRow("Screen Preview", "On · nobody is viewing", Tone.Neutral));
        }

        rows.Add(new OverviewRow("Start with Windows", startup switch
        {
            StartupState.On => "On",
            StartupState.OtherLocation => "Set for another copy",
            _ => "Off",
        }, startup == StartupState.OtherLocation ? Tone.Warning : Tone.Neutral));

        return new OverviewView(tone, headline, detail, rows, attention);
    }

    private static string Sentence(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..] + (text.EndsWith('.') ? string.Empty : ".");

    internal static OverviewRow DescribeHttps(HttpsHealth https, DateTimeOffset now, CultureInfo culture, out AttentionItem? attention)
    {
        attention = null;
        var until = https.Expires is { } expires ? expires.ToLocalTime().ToString("d MMM yyyy", culture) : null;
        if (https.Expires is null)
        {
            attention = https.Problem is { } failed ? new(failed, OverviewAction.RenewCertificate, "Try again") : null;
            return new OverviewRow("Secure connection", "No certificate", Tone.Bad);
        }

        if (https.Method == HttpsMethod.Local)
        {
            // Local HTTPS (M1.9): nothing renews by itself; a new certificate means installing it on each iPhone again.
            if (https.Expires - now < LocalCertificate.ExpiryWarning)
            {
                attention = new($"This PC's local certificate expires on {until}. Make a new one in Settings › Connection, then install it on each iPhone again.", OverviewAction.ManageConnection, "Manage connection");
                return new OverviewRow("Secure connection", $"Local HTTPS · expires {until}", https.Expires - now < TimeSpan.FromDays(7) ? Tone.Bad : Tone.Warning);
            }

            if (https.Problem is { } announce)
            {
                attention = new($"iPhones may not find this PC by its name ({https.HostName}): {announce}. Restarting Companion usually fixes it.", OverviewAction.Retry, "Restart Companion");
                return new OverviewRow("Secure connection", "Local HTTPS · this PC's name isn't answered", Tone.Warning);
            }

            return new OverviewRow("Secure connection", $"Local HTTPS (experimental) · valid until {until}", Tone.Good);
        }

        if (https.Managed && https.Problem is { } problem)
        {
            var tone = https.Expires - now < TimeSpan.FromDays(7) ? Tone.Bad : Tone.Warning;
            attention = new($"The certificate couldn't be renewed yet: {problem}", OverviewAction.RenewCertificate, "Renew now");
            return new OverviewRow("Secure connection", $"Valid until {until} · renewal failed", tone);
        }

        if (https.Managed)
        {
            return new OverviewRow("Secure connection", $"Valid until {until} · renews automatically", Tone.Good);
        }

        if (https.Expires - now < ExpirySoon)
        {
            attention = new($"The certificate for {https.HostName} expires on {until}. Renew it, or let Companion manage it (Settings › Secure connection).", OverviewAction.OpenSettings, "Open Settings");
            return new OverviewRow("Secure connection", $"Expires {until}", Tone.Warning);
        }

        return new OverviewRow("Secure connection", $"Valid until {until}", Tone.Good);
    }
}

/// <summary>One trusted phone as the Devices page shows it.</summary>
internal sealed record DeviceRow(string Name, bool Connected, string State, string Detail);

/// <summary>Trusted devices in plain words (M1.7): no ids, paths or technical data in the main view.</summary>
internal static class DevicePresenter
{
    public static DeviceRow Describe(TrustedDevice device, bool connected, DateTimeOffset now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var state = connected ? "Connected now" : "Not connected";
        var detail = $"Trusted · paired {Day(device.PairedAt, now, culture)} · last used {Day(device.LastSeenAt, now, culture)}";
        var left = device.ExpiresAt - now;
        detail += left < TimeSpan.FromDays(14)
            ? $"\nIts trust ends {Day(device.ExpiresAt, now, culture)} unless it connects before then"
            : $"\nStays trusted until {device.ExpiresAt.ToLocalTime().ToString("d MMM yyyy", culture)} if unused (each use extends it)";
        return new DeviceRow(device.Name, connected, state, detail);
    }

    /// <summary>"today", "yesterday", "3 days ago", or a date.</summary>
    public static string Day(DateTimeOffset when, DateTimeOffset now, CultureInfo culture)
    {
        var days = (now.ToLocalTime().Date - when.ToLocalTime().Date).Days;
        return days switch
        {
            0 => "today",
            1 => "yesterday",
            -1 => "tomorrow",
            > 1 and < 7 => $"{days} days ago",
            _ => when.ToLocalTime().ToString("d MMM yyyy", culture),
        };
    }

    public static string Summary(int count, int capacity) => count switch
    {
        0 => $"No trusted phones. This PC can trust up to {capacity}.",
        _ when count >= capacity => $"{count} of {capacity} phones: the most this PC trusts. Revoke one to pair another.",
        _ => $"{count} of {capacity} phones trusted. A phone unused for 90 days is no longer trusted.",
    };
}

/// <summary>Where a Companion installation stands, decided at launch (M1.7).</summary>
internal enum InstallState
{
    /// <summary>Nothing set up on this PC: the first-run setup starts.</summary>
    Fresh,

    /// <summary>The setup was started but not finished: it resumes where it stopped.</summary>
    SetupInProgress,

    /// <summary>Set up (by the setup, or before M1.7 by hand): the normal window.</summary>
    Ready,
}

internal enum SetupStep
{
    Welcome,
    Network,
    SecureConnection,
    Check,

    /// <summary>Local HTTPS only (M1.9): install and trust this PC's certificate on the iPhone.</summary>
    TrustOnPhone,

    /// <summary>M1.9: open Companion on the iPhone and add it to the Home Screen, before pairing from inside it.</summary>
    GetApp,
    Pair,
    Done,
}

/// <summary>What the setup can see is already done, so it resumes safely after an interruption.</summary>
internal sealed record SetupFacts(bool NetworkAllowed, bool CertificateReady, bool HostReady, int TrustedDevices, ConnectionMethod Method = ConnectionMethod.Trusted);

/// <summary>
/// The first-run setup's order and resume point (M1.7). Progress isn't a stored pointer: every step is checked
/// against what is really there (an allowed network, a working certificate, a paired phone), so an interrupted
/// setup resumes at the first step that isn't done, and nothing valid is redone or lost.
/// <para>
/// M1.9: before pairing, the iPhone gets Companion on its Home Screen (<see cref="SetupStep.GetApp"/>), and pairs from
/// inside that app: Safari and the Home Screen app keep separate storage, so a pairing made in Safari wouldn't carry
/// over. Local HTTPS adds one more step first: trusting this PC's certificate on the iPhone. The PC can't see either
/// on the phone, so a setup without a paired phone resumes at the first of them.
/// </para>
/// </summary>
internal static class SetupFlow
{
    /// <summary>The steps with Trusted HTTPS (the recommended method, and the only one before M1.9).</summary>
    public static readonly IReadOnlyList<SetupStep> Steps =
        [SetupStep.Welcome, SetupStep.Network, SetupStep.SecureConnection, SetupStep.Check, SetupStep.GetApp, SetupStep.Pair, SetupStep.Done];

    /// <summary>The steps with Local HTTPS (experimental).</summary>
    public static readonly IReadOnlyList<SetupStep> LocalSteps =
        [SetupStep.Welcome, SetupStep.Network, SetupStep.SecureConnection, SetupStep.Check, SetupStep.TrustOnPhone, SetupStep.GetApp, SetupStep.Pair, SetupStep.Done];

    public static IReadOnlyList<SetupStep> StepsFor(ConnectionMethod method) => method == ConnectionMethod.Local ? LocalSteps : Steps;

    /// <summary>The step after <paramref name="step"/> for this method (Done stays Done).</summary>
    public static SetupStep Next(SetupStep step, ConnectionMethod method)
    {
        var steps = StepsFor(method);
        var index = steps.ToList().IndexOf(step);
        return index < 0 || index + 1 >= steps.Count ? SetupStep.Done : steps[index + 1];
    }

    /// <summary>The step before <paramref name="step"/> for this method, never before the network step.</summary>
    public static SetupStep Previous(SetupStep step, ConnectionMethod method)
    {
        var steps = StepsFor(method);
        var index = steps.ToList().IndexOf(step);
        return index > 1 ? steps[index - 1] : step;
    }

    /// <summary>
    /// Existing installations (M1.6 and the console host's S1 certificate) are recognized and never sent through
    /// the setup: a settings file without setup progress, the S1 certificate files, or trusted devices.
    /// </summary>
    public static InstallState Classify(DesktopSettings settings, bool settingsFileExists, bool certificateFilesExist, bool trustedDevicesExist) => settings.Setup switch
    {
        { Completed: true } => InstallState.Ready,
        { Completed: false } => InstallState.SetupInProgress,
        _ when settingsFileExists || certificateFilesExist || trustedDevicesExist => InstallState.Ready,
        _ => InstallState.Fresh,
    };

    /// <summary>Where a setup (re)starts: Welcome if nothing is done yet, otherwise the first step not done.</summary>
    public static SetupStep ResumeAt(SetupFacts facts) => facts switch
    {
        { NetworkAllowed: false, CertificateReady: false, TrustedDevices: 0 } => SetupStep.Welcome,
        { NetworkAllowed: false } => SetupStep.Network,
        { CertificateReady: false } => SetupStep.SecureConnection,
        { HostReady: false } => SetupStep.Check,
        { TrustedDevices: 0, Method: ConnectionMethod.Local } => SetupStep.TrustOnPhone,
        { TrustedDevices: 0 } => SetupStep.GetApp,
        _ => SetupStep.Done,
    };

    /// <summary>"Step 2 of 5" (Welcome isn't counted).</summary>
    public static string Position(SetupStep step, ConnectionMethod method = ConnectionMethod.Trusted)
    {
        var steps = StepsFor(method).ToList();
        return step == SetupStep.Welcome || !steps.Contains(step) ? string.Empty : $"Step {steps.IndexOf(step)} of {steps.Count - 1}";
    }

    public static string Title(SetupStep step) => step switch
    {
        SetupStep.Welcome => "Welcome to Companion",
        SetupStep.Network => "Your network",
        SetupStep.SecureConnection => "Secure connection",
        SetupStep.Check => "Getting ready",
        SetupStep.TrustOnPhone => "Trust this PC on your iPhone",
        SetupStep.GetApp => "Put Companion on your iPhone",
        SetupStep.Pair => "Pair your iPhone",
        _ => "You're all set",
    };

    /// <summary>The words for each step of a certificate request.</summary>
    public static string Describe(Host.Https.IssueStep step) => step switch
    {
        Host.Https.IssueStep.Account => "Checking your dynv6 account and Let's Encrypt",
        Host.Https.IssueStep.Order => "Asking Let's Encrypt for a certificate",
        Host.Https.IssueStep.PublishingProof => "Proving the name is yours (a temporary DNS record)",
        Host.Https.IssueStep.WaitingForDns => "Waiting for DNS to show the proof (up to 3 minutes)",
        Host.Https.IssueStep.Validating => "Let's Encrypt is checking the proof",
        Host.Https.IssueStep.Issuing => "Receiving the certificate",
        _ => "Saving it, encrypted for your Windows account",
    };
}

/// <summary>Screen Preview's line in Settings (M2.1): what the switch means, and who is viewing right now.</summary>
internal static class ScreenPreviewWords
{
    public static (string Text, Tone Tone) Describe(bool on, string? viewer) => (on, viewer) switch
    {
        (true, { } phone) => ($"{phone} is viewing your screen now. Untick the box to stop it at once.", Tone.Warning),
        (true, null) => ("On: a paired iPhone shows this PC's screen while Screen Preview is open on it. Companion shows it here, on the Overview and in the notification area. Nothing is recorded or saved.", Tone.Neutral),
        _ => ("Off: iPhones can't see this PC's screen. Turn it on to check the screen from your iPhone; nothing is recorded or saved.", Tone.Neutral),
    };
}

/// <summary>Settings › Photos in words (M2.3): what the choices mean, and what changed.</summary>
/// <summary>
/// M2.4: the window's words for what the owner sends to the iPhone: the card's headline and a line per item (the file's
/// name is the owner's own, shown in the owner's window only, never logged).
/// </summary>
internal static class SendPresenter
{
    public const string Title = "Send to your iPhone";

    /// <summary>How to send, as the Send to entry stands.</summary>
    public static string Hint(SendToState menu) => menu == SendToState.On
        ? "Drag photos, videos or files onto this window, or right-click them in File Explorer › Send to › iPhone (Companion)."
        : "Drag photos, videos or files onto this window, or choose them here.";

    /// <summary>What is happening now; null when nothing waits or is on its way.</summary>
    public static (string Text, Tone Tone, bool Busy)? Headline(IReadOnlyList<OutboxItem> items, bool phoneTakes, int notifiedDevices)
    {
        var active = items.Where(i => i.State is OutboxState.Waiting or OutboxState.Sending).ToList();
        if (active.Count == 0)
        {
            return null;
        }

        if (phoneTakes || active.Exists(i => i.State == OutboxState.Sending))
        {
            return (active.Count == 1 ? "Sending to your iPhone…" : $"Sending to your iPhone: {active.Count} to go…", Tone.Neutral, true);
        }

        var them = active.Count == 1 ? "it" : "them";
        var notified = notifiedDevices > 0 ? " Your iPhone was told by a notification." : string.Empty;
        return ($"Waiting for your iPhone: open Companion on it to receive {them}.{notified}", Tone.Warning, false);
    }

    /// <summary>One item: its name and size, then where it is.</summary>
    public static (string Text, Tone Tone) Item(OutboxItem item)
    {
        var start = $"{item.Name} · {PhotoWords.Size(item.Bytes)}";
        return item.State switch
        {
            OutboxState.Waiting => ($"{start} · waiting", Tone.Neutral),
            OutboxState.Sending => ($"{start} · sending, {(int)(item.Sent * 100 / Math.Max(1, item.Bytes))}%", Tone.Neutral),
            OutboxState.Delivered => ($"{start} · on {(item.Device is { Length: > 0 } device ? $"“{device}”" : "your iPhone")}", Tone.Good),
            OutboxState.Cancelled => ($"{start} · {(item.Error == Companion.Core.Files.FileProtocol.DeclineErrors.Dismissed ? "dismissed on the iPhone" : "cancelled")}", Tone.Neutral),
            OutboxState.Expired => ($"{start} · not sent: Companion wasn't opened on your iPhone within a day", Tone.Warning),
            _ => ($"{start} · not sent: {Problem(item.Error)}", Tone.Bad),
        };
    }

    private static string Problem(string? error) => error switch
    {
        Companion.Core.Files.FileProtocol.CancelErrors.Changed => "it changed since you chose it; send it again",
        Companion.Core.Files.FileProtocol.CancelErrors.Unreadable => "Companion couldn't read it (moved, deleted or open in another app)",
        Companion.Core.Files.FileProtocol.DeclineErrors.TooLarge => "too large for the iPhone",
        Companion.Core.Files.FileProtocol.DeclineErrors.NoRoom => "the iPhone had no room for it: save or clear what is in Transfer › From PC there, then send it again",
        _ => "the iPhone couldn't take it",
    };

    /// <summary>The Settings line about notifications.</summary>
    public static (string Text, Tone Tone) Notifications(bool notify, bool canNotify, IReadOnlyList<string> devices)
    {
        if (!notify)
        {
            return ("Off: iPhones aren't notified. They receive what waits when you open Companion on them.", Tone.Neutral);
        }

        if (!canNotify)
        {
            return ("Notifications start once Companion runs with HTTPS.", Tone.Neutral);
        }

        return devices.Count == 0
            ? ("No iPhone has notifications on yet: in Companion on the iPhone (the Home Screen app), open Settings › Notifications.", Tone.Neutral)
            : ($"On for {string.Join(", ", devices.Select(d => $"“{d}”"))}. Notifications go through Apple's push service, encrypted; they say how many photos or files wait, never their names.", Tone.Good);
    }
}

internal static class PhotoSettingsWords
{
    public const string Heading = "Photos and videos";

    public const string Switch = "Let paired iPhones send photos and videos to this PC";

    public const string AfterHeading = "When they arrive";

    public const string Open = "Open them: one in its app, several in their folder, selected";

    public const string ShowInFolder = "Show them in their folder, selected";

    public const string Save = "Only save them (a notification says where)";

    /// <summary>The line under the section: on or off, and where they go.</summary>
    public static (string Text, Tone Tone) Describe(PhotoSettings photos) => photos.Enabled
        ? ($"On: on your iPhone, open Transfer › Photos and choose photos or videos, or drag them from the Photos app onto Companion. They're saved in {photos.FolderDisplay}.", Tone.Good)
        : ("Off: iPhones can't send photos or videos to this PC. Tick the box to take them from your paired iPhone.", Tone.Neutral);

    public static string Folder(PhotoSettings photos) => $"Saved in {photos.FolderDisplay}";

    /// <summary>The Activity line for a change the owner made.</summary>
    public static string Changed(PhotoSettings before, PhotoSettings after)
    {
        if (before.Enabled != after.Enabled)
        {
            return after.Enabled
                ? $"Photos: on. Paired iPhones can send photos and videos to this PC; they're saved in {after.FolderDisplay}."
                : "Photos: off. iPhones can't send photos or videos to this PC.";
        }

        if (!string.Equals(before.Folder, after.Folder, StringComparison.OrdinalIgnoreCase))
        {
            return $"Photos: new photos and videos are saved in {after.FolderDisplay}.";
        }

        return after.After switch
        {
            PhotoAfterReceive.ShowInFolder => "Photos: when photos and videos arrive, Companion shows them in their folder.",
            PhotoAfterReceive.Save => "Photos: when photos and videos arrive, Companion only saves them and says where.",
            _ => "Photos: when photos and videos arrive, Companion opens them.",
        };
    }

    /// <summary>Whether Companion can write in <paramref name="folder"/> (it tries, with a file it removes at once): null, or why not.</summary>
    public static string? CheckWritable(string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
        {
            return "Choose a folder on this PC.";
        }

        var probe = Path.Combine(folder, $".companion-check-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Companion can't save photos in that folder ({ex.GetType().Name}). Choose another one.";
        }
    }
}
