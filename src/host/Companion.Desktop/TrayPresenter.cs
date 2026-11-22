using System.Globalization;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>The tray icon's look: the Companion mark, with a dot for what needs attention.</summary>
internal enum TrayLook
{
    /// <summary>Starting or stopped: plain mark.</summary>
    Idle,

    /// <summary>Phones on the approved network can connect.</summary>
    Ready,

    /// <summary>A phone is connected.</summary>
    Connected,

    /// <summary>Waiting for the user or the network: not approved, network changed, pairing paused.</summary>
    Waiting,

    /// <summary>Not running: certificate, port, network.</summary>
    Error,
}

/// <summary>What the tray shows for one host status: the icon, its tooltip and the menu's two status lines.</summary>
internal sealed record TrayView(TrayLook Look, string Tooltip, string StatusLine, string PhoneLine, bool OfferAllowNetwork, bool OfferRetry);

/// <summary>
/// Turns a <see cref="HostStatus"/> into words for the tray and the window (M1.6). Pure, so every state is
/// tested. Short, plain words for someone who never used a command line; never a secret.
/// </summary>
internal static class TrayPresenter
{
    /// <summary>Windows cuts a notification-area tooltip at 127 characters.</summary>
    public const int TooltipLimit = 127;

    public static TrayView Describe(HostStatus status)
    {
        var phone = status.ConnectedDevice is { } device ? $"Connected: {device}" : "No phone connected";
        if (status.ScreenViewer is not null)
        {
            phone += " · viewing your screen"; // M2.1: Screen Preview is open on that phone.
        }
        var (look, line) = status switch
        {
            { Phase: HostPhase.NotStarted or HostPhase.Starting } => (TrayLook.Idle, "Starting…"),
            { Phase: HostPhase.Stopped } => (TrayLook.Idle, "Stopped"),
            { Phase: HostPhase.Failed } => (TrayLook.Error, FailureLine(status.Failure)),
            { PairingPaused: true } => (TrayLook.Waiting, "Pairing paused: trusted devices couldn't be saved"),
            { NetworkNeedsApproval: true } => (TrayLook.Waiting, "Waiting: this network isn't allowed yet"),
            { Lan: LanAccessState.AddressGone } => (TrayLook.Waiting, "Waiting: the network changed"),
            { Lan: LanAccessState.NetworkNotApproved } => (TrayLook.Waiting, "Waiting: on a network you haven't allowed"),
            { Lan: LanAccessState.NetworkUnidentified } or { NetworkUnidentified: true } => (TrayLook.Waiting, "Waiting: Windows can't identify the network"),
            { LoopbackOnly: true } => (TrayLook.Waiting, "Running on this PC only"),
            { ConnectedDevice: not null } => (TrayLook.Connected, status.NetworkName is { } n ? $"Running on \"{n}\"" : "Running"),
            _ => (TrayLook.Ready, status.NetworkName is { } name ? $"Running on \"{name}\"" : "Running"),
        };

        if (status.DryRun && status.Phase == HostPhase.Running)
        {
            line += " (dry run)";
        }

        var tooltip = $"Companion · {line}" + (status.Phase == HostPhase.Running ? $"\n{phone}" : string.Empty);
        if (tooltip.Length > TooltipLimit)
        {
            tooltip = tooltip[..(TooltipLimit - 1)] + "…";
        }

        return new TrayView(
            look,
            tooltip,
            line,
            status.Phase == HostPhase.Running ? phone : "Phones can't connect",
            OfferAllowNetwork: status.Phase == HostPhase.Running && status.NetworkNeedsApproval,

            // Also while it waits for Windows to identify the network: Companion looks again by itself when the
            // network changes, and this is the way to look now (M1.8: that state used to offer nothing).
            OfferRetry: status.Phase is HostPhase.Failed or HostPhase.Stopped || status is { Phase: HostPhase.Running, NetworkUnidentified: true });
    }

    public static string FailureLine(HostStartFailure? failure) => failure switch
    {
        HostStartFailure.Certificate => "Not running: the HTTPS certificate needs attention",
        HostStartFailure.PortInUse => "Not running: another Companion is using the port",
        HostStartFailure.Network => "Not running: no home network found yet",
        HostStartFailure.NoTransport => "Not running: no HTTPS certificate set",
        _ => "Not running",
    };

    /// <summary>What to do about a failed start, in a sentence or two (the detail comes from the runtime).</summary>
    public static string Recovery(HostStartFailure? failure) => failure switch
    {
        HostStartFailure.Certificate =>
            "Companion needs a valid HTTPS certificate. If Companion manages it, choose Renew now in Settings › Secure connection; if you use your own certificate files, renew them or choose them again there. Companion never falls back to unencrypted HTTP.",
        HostStartFailure.PortInUse =>
            "Another Companion host is probably running: most likely the console one (Companion.Host). Quit it (press Q in its window), then choose Try again. Companion doesn't stop other programs.",
        HostStartFailure.Network =>
            "Connect this PC to your home Wi-Fi or Ethernet. Companion starts by itself once Windows reports the network.",
        HostStartFailure.Unexpected =>
            "Companion hit an error while starting. Choose Try again; if it keeps happening, the details are under Activity and in desktop-errors.log (Settings › Open data folder).",
        _ => "Choose Try again, or check Settings.",
    };

    /// <summary>The owner's question for a pairing request: who, from where, how, and the code to compare.</summary>
    public static string DescribeRequest(PairingAttempt attempt)
    {
        var code = $"{attempt.ConfirmationCode[..3]} {attempt.ConfirmationCode[3..]}";
        var how = attempt.Method == PairingMethod.TypedCode ? "typed the pairing code" : "scanned the QR code";
        var replaces = attempt.Replaces is { } old
            ? $" It pairs again and replaces its earlier entry \"{old.Name}\" (paired {old.PairedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})."
            : string.Empty;
        return $"\"{attempt.DeviceName}\" at {attempt.RemoteAddress} {how}.{replaces}\nApprove only if the phone shows the code {code}.";
    }

    public static string DescribeDecision(PairingAttempt attempt, PairingDecision decision) => decision switch
    {
        PairingDecision.Approved => $"Paired \"{attempt.DeviceName}\".",
        PairingDecision.Denied => "Pairing denied. Choose New code to pair a phone.",
        PairingDecision.TimedOut => "The request wasn't approved in time. Choose New code to try again.",
        _ => "The phone left before the request was decided. Choose New code to try again.",
    };

    public static string? DescribeRefusal(PairingRefusal refusal) => refusal switch
    {
        PairingRefusal.Expired => "A phone tried a code that has expired. Choose New code.",
        PairingRefusal.Used => "A phone tried a code that was already used. Choose New code.",
        PairingRefusal.Replaced => "A phone scanned an older QR code. Scan the one shown now.",
        PairingRefusal.WrongCode => "A phone typed a code that doesn't match the one shown.",
        PairingRefusal.NoCode => "A phone tried to pair, but no code is showing. Choose New code.",
        PairingRefusal.Withdrawn => "Too many wrong codes: this code no longer works. Choose New code.",
        _ => null,
    };

    /// <summary>A revocation's outcome; it is "done" only when saved (SEC-1). The flag says it needs the owner's attention.</summary>
    public static (string Text, bool Serious) DescribeRevocation(RevocationResult result, string what, string? storePath) => result.Persistence switch
    {
        RevocationPersistence.Saved or RevocationPersistence.InMemoryOnly when result.Removed.Count == 0 => ($"Nothing to revoke ({what}).", false),
        RevocationPersistence.Saved or RevocationPersistence.InMemoryOnly => ($"Revoked {what}: disconnected; it must pair again to connect.", false),
        RevocationPersistence.StoreInvalidated => (
            $"Revoked {what}, but the trusted-device list couldn't be saved ({result.Problem}). The old list was made unusable instead, so the revocation holds after a restart, but then every phone must pair again. Until saving works, all phones are disconnected and pairing is paused; Companion retries every few seconds.",
            true),
        _ => (
            $"REVOCATION NOT DURABLE: {what} is revoked in this running Companion only; the trusted-device file couldn't be changed ({result.Problem}). Don't quit yet: fix the cause (disk space, a program holding the file, folder access); Companion retries and says when it holds. If it can't be fixed, quit, then delete {storePath ?? "the trusted-device file"} before starting again; every phone then pairs again.",
            true),
    };
}
