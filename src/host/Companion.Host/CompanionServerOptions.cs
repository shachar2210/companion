using Companion.Core.Clipboard;
using Companion.Core.Context;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host;

/// <summary>Host configuration. Tests shorten the timeouts.</summary>
public sealed record CompanionServerOptions
{
    public const int DefaultPort = 47615;

    public required LanEndpoint Endpoint { get; init; }

    public int Port { get; init; } = DefaultPort;

    /// <summary>Directory containing the built web client; null or missing serves a "not built" notice.</summary>
    public string? WebRootPath { get; init; }

    public string HostName { get; init; } = Environment.MachineName;

    /// <summary>
    /// HTTPS certificate. When set, the host serves only HTTPS and WSS, under the certificate's name;
    /// otherwise it serves the unencrypted development transport.
    /// </summary>
    public TlsCertificate? Tls { get; init; }

    /// <summary>A new connection must send <c>pair.request</c> or <c>auth.request</c> within this time.</summary>
    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Interval the client is told to send pings at.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>A connection that sends nothing (not even a ping) for this long is dropped and its buttons released.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(7);

    public TimeSpan ApprovalTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan PairingTicketLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Where devices paired over HTTPS are kept across restarts. Used only with <see cref="Tls"/>: the
    /// development transport never reads or writes it, so a credential that crossed the network in clear
    /// text never becomes persistent trust. Null keeps HTTPS trust in memory only.
    /// </summary>
    public IDeviceStore? DeviceStore { get; init; }

    /// <summary>Trust lifetime and device limit; null picks <see cref="DeviceTrustPolicy.Persistent"/> with TLS, else <see cref="DeviceTrustPolicy.Development"/>.</summary>
    public DeviceTrustPolicy? DeviceTrust { get; init; }

    /// <summary>
    /// Whether connections on the LAN listener are allowed right now (approved network, verified).
    /// Connections from this PC (loopback listener) never depend on it. Null keeps the LAN closed.
    /// </summary>
    public ILanGate? LanGate { get; init; }

    /// <summary>Concurrent WebSocket connections, authenticated or not.</summary>
    public int MaxConnections { get; init; } = 8;

    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan CloseHandshakeTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The PC clipboard for text transfer (Windows clipboard, or an in-memory one for <c>--dry-run</c>
    /// and tests). Only sessions granted the clipboard feature can reach it. Null means unavailable.
    /// </summary>
    public IClipboard? Clipboard { get; init; }

    /// <summary>
    /// Development only (S2): the folder where keyboard-lab recordings from the phone are saved.
    /// Null (the default) refuses them.
    /// </summary>
    public string? KeyboardLabDirectory { get; init; }

    /// <summary>
    /// The features this host can grant (<see cref="FeaturePolicy.Implemented"/>). Tests add features that
    /// are built on the host but not yet offered (the M1.2 keyboard, until the phone's side is complete);
    /// the rule of who gets them (<see cref="FeaturePolicy.Grant(SessionSecurity, IEnumerable{Feature})"/>) never changes.
    /// </summary>
    internal IReadOnlyList<Feature> Features { get; init; } = FeaturePolicy.Implemented;

    /// <summary>
    /// The app in front on the PC (M1.5): Windows' foreground window, or a fake for <c>--dry-run</c> and
    /// tests. Null means the host can't tell, and then it never grants the <c>context</c> feature.
    /// </summary>
    public IForegroundApps? Foreground { get; init; }

    /// <summary>
    /// Screen Preview (M2.1): pictures of the PC's screen (Windows' desktop, or a test pattern for <c>--dry-run</c> and
    /// tests). Null means the host can't capture, and then it never grants the <c>screen</c> feature.
    /// </summary>
    public IScreenCapture? ScreenCapture { get; init; }

    /// <summary>Live video (M2.2): the desktop or the dry run's pattern; null: no Live (pictures only).</summary>
    public ILiveVideo? LiveVideo { get; init; }

    /// <summary>The owner's Screen Preview switch (off by default); null keeps Screen Preview off.</summary>
    public ScreenAccess? ScreenAccess { get; init; }

    /// <summary>
    /// Photos from paired phones (M2.3): the owner's settings (on or off, the folder, what happens after). Null means this
    /// host keeps no photos, and then it never grants the <c>photos</c> feature.
    /// </summary>
    public PhotoAccess? Photos { get; init; }

    /// <summary>How received photos are shown (Windows' shell, or the dry run's stand-in); null: saved, never shown.</summary>
    public IPhotoShell? PhotoShell { get; init; }

    /// <summary>The free bytes on a folder's drive (tests: their own); null asks Windows.</summary>
    internal Func<string, long?>? PhotoFreeSpace { get; init; }

    /// <summary>
    /// M2.4: what the owner sends from the PC to the phone (drag and drop, Explorer's Send to, a file dialog). The desktop app
    /// keeps one for its lifetime; null: this host sends nothing, and no session gets the <c>files</c> feature.
    /// </summary>
    public Outbox? Outbox { get; init; }

    /// <summary>
    /// M2.4: where the PC keeps its push identity and the devices' subscriptions. With <see cref="PushTransport"/>, sessions
    /// get the <c>notifications</c> feature; without either, nothing is ever pushed.
    /// </summary>
    public Companion.Core.Notifications.IPushStore? PushStore { get; init; }

    /// <summary>M2.4: how notifications reach push services (HTTPS; the dry run and tests: stand-ins).</summary>
    public IPushTransport? PushTransport { get; init; }

    /// <summary>M2.4: how long a test notification waits, so the owner can lock the phone to see it arrive (tests: none).</summary>
    internal TimeSpan PushTestDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// M2.5: the owner's buttons. The desktop app keeps one board for its lifetime (changed only in its window); the console
    /// host's comes from <c>--buttons</c>. Null: this host offers no buttons, and no session gets the <c>buttons</c> feature.
    /// </summary>
    public ButtonBoard? Buttons { get; init; }

    /// <summary>M2.5: how buttons open files, apps, folders and sites (Windows' shell; the dry run and tests: stand-ins).</summary>
    public Companion.Core.Buttons.IShellLauncher? ButtonShell { get; init; }

    /// <summary>M2.5: the shell's icons for buttons that open an app or a file; null: icons from the shared set only.</summary>
    public Companion.Core.Buttons.IButtonIcons? ButtonIcons { get; init; }

    /// <summary>M2.5: what plays and the volume (Windows; the dry run: sample tracks). Null: no <c>media</c> feature.</summary>
    public Companion.Core.Media.IMediaSource? Media { get; init; }

    /// <summary>M2.5: the owner's Now Playing switch (on unless the owner turned it off); null: on.</summary>
    public Companion.Core.OwnerSwitch? MediaAccess { get; init; }

    /// <summary>M2.5: lock, sleep, restart and shut down (Windows; the dry run: a stand-in). Null: no <c>power</c> feature.</summary>
    public Companion.Core.Power.IPowerControl? Power { get; init; }

    /// <summary>M2.5: the owner's switch for power from the phone; null: on.</summary>
    public Companion.Core.OwnerSwitch? PowerAccess { get; init; }

    /// <summary>How long an app must stay in front before the phone hears of it (Alt+Tab passes through several).</summary>
    public TimeSpan ContextDebounce { get; init; } = TimeSpan.FromMilliseconds(350);

    /// <summary>After a revocation could not be saved, how often saving is retried (SEC-1).</summary>
    public TimeSpan TrustSaveRetryInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Per-connection rate budgets (see <see cref="RateBudgets"/>): motion is dropped when over budget;
    /// control, keyboard and transfer each have their own budget and close the session when exceeded,
    /// which releases all buttons. A motion flood can never starve a button release, and future typing or
    /// transfers can never use up the control budget.
    /// </summary>
    public RateBudgets Budgets { get; init; } = RateBudgets.Default;
}
