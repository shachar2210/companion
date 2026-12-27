namespace Companion.Core.Protocol;

/// <summary>What the host knows about a session when it becomes active.</summary>
/// <param name="EncryptedTransport">The page and socket are served over TLS (HTTPS/WSS).</param>
/// <param name="DevicePairedSecurely">The device was paired over TLS, so its credential was never sent in clear text.</param>
/// <param name="NetworkApproved">The connection came from this PC, or over the LAN on a network the owner approved.</param>
public readonly record struct SessionSecurity(bool EncryptedTransport, bool DevicePairedSecurely, bool NetworkApproved);

/// <summary>
/// The one rule that decides which optional features a session gets. Enforced on the host: a message
/// that needs a feature the session lacks closes it (<see cref="CloseCodes.FeatureUnavailable"/>).
/// There are no exceptions for unencrypted HTTP, not even on loopback.
/// </summary>
public static class FeaturePolicy
{
    /// <summary>
    /// Features this build grants. <see cref="Feature.Keyboard"/> (M1.2) covers <c>input.text</c>,
    /// <c>input.key</c>, <c>input.key_hold</c> and <c>action.run</c>. <see cref="Feature.Clipboard"/> (M1.1)
    /// covers text transfer both ways: Get PC clipboard, Copy to PC, Paste in PC app and Type it. Like every
    /// feature, they exist only for TLS sessions of devices paired over TLS on approved networks.
    /// </summary>
    /// <remarks>
    /// <see cref="Feature.Context"/> (M1.5) is offered only by hosts that can tell which app is in front
    /// (Windows, <see cref="Companion.Core.Context.IForegroundApps"/>); the rule of who gets it is the same.
    /// <see cref="Feature.Screen"/> (M2.1) likewise only by hosts that can capture the screen; each capture also needs
    /// the owner's switch on the PC (<see cref="Companion.Core.Screen.ScreenAccess"/>), which no phone can change.
    /// <see cref="Feature.Photos"/> (M2.3) only by hosts that keep received photos; each photo also needs the owner's
    /// switch (<see cref="Companion.Core.Photos.PhotoAccess"/>, on by default), which no phone can change either.
    /// <see cref="Feature.Files"/> (M2.4) only by hosts with a place to send from (what the owner chose on the PC), and
    /// <see cref="Feature.Notifications"/> (M2.4) only by hosts that can send Web Push.
    /// <see cref="Feature.Buttons"/> (M2.5) only by hosts that keep the owner's buttons, <see cref="Feature.Media"/> only by
    /// hosts that can tell what plays, and <see cref="Feature.Power"/> only by hosts that can lock or shut down the PC; each of
    /// the last two also needs the owner's switch on the PC for every request.
    /// </remarks>
    public static IReadOnlyList<Feature> Implemented { get; } =
        [Feature.Keyboard, Feature.Clipboard, Feature.Context, Feature.Screen, Feature.Photos, Feature.Files, Feature.Notifications, Feature.Buttons, Feature.Media, Feature.Power];

    private static readonly IReadOnlySet<Feature> None = new HashSet<Feature>();

    public static IReadOnlySet<Feature> Grant(SessionSecurity security) => Grant(security, Implemented);

    public static IReadOnlySet<Feature> Grant(SessionSecurity security, IEnumerable<Feature> implemented) =>
        security is { EncryptedTransport: true, DevicePairedSecurely: true, NetworkApproved: true }
            ? implemented.ToHashSet()
            : None;

    public static string WireName(Feature feature) => feature switch
    {
        Feature.Keyboard => "keyboard",
        Feature.Clipboard => "clipboard",
        Feature.Context => "context",
        Feature.Screen => "screen",
        Feature.Photos => "photos",
        Feature.Files => "files",
        Feature.Notifications => "notifications",
        Feature.Buttons => "buttons",
        Feature.Media => "media",
        Feature.Power => "power",
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };
}
