using Companion.Core.Networking;

namespace Companion.Host;

/// <summary>Host configuration. Defaults are the M0 values; tests shorten the timeouts.</summary>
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

    /// <summary>M0 keeps trust in memory only; it also ends when the host exits.</summary>
    public TimeSpan DeviceTrustLifetime { get; init; } = TimeSpan.FromHours(12);

    public int MaxTrustedDevices { get; init; } = 4;

    /// <summary>Concurrent WebSocket connections, authenticated or not.</summary>
    public int MaxConnections { get; init; } = 8;

    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan CloseHandshakeTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Per-connection budget for lossy messages (motion, scroll): burst size and sustained rate.
    /// Over budget, these are dropped. A 120 Hz client uses about half of the sustained rate.
    /// </summary>
    public double MotionRateBurst { get; init; } = 250;

    public double MotionRatePerSecond { get; init; } = 250;

    /// <summary>
    /// Separate budget for everything else (buttons, release, pings, hello), so a motion flood can
    /// never starve a button release. Over budget, the session is closed, which releases all buttons.
    /// </summary>
    public double ControlRateBurst { get; init; } = 60;

    public double ControlRatePerSecond { get; init; } = 30;
}
