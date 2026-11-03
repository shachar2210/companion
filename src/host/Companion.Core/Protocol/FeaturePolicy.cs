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
    /// Features this build grants. <see cref="Feature.Clipboard"/> (M1.1) covers text transfer both
    /// ways: Get PC clipboard, Copy to PC, Paste in PC app and Type it. <see cref="Feature.Keyboard"/>
    /// (M1.2: <c>input.text</c>, <c>input.key</c>, <c>input.key_hold</c>, <c>action.run</c>) is validated and
    /// executed by the host, but granted only once the phone's keyboard is complete (after the S2 iPhone
    /// experiment); until then every keyboard message closes the session with 4009.
    /// </summary>
    public static IReadOnlyList<Feature> Implemented { get; } = [Feature.Clipboard];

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
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };
}
