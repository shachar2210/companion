using System.Text.Json.Serialization;

namespace Companion.Core.Protocol;

/// <summary>A host-to-client message. Serialize with <see cref="HostMessageJsonContext"/>.</summary>
public abstract record HostMessage(
    [property: JsonPropertyName("type"), JsonPropertyOrder(-1)] string Type)
{
    [JsonPropertyName("v")]
    [JsonPropertyOrder(-2)]
    public int Version => ProtocolConstants.Version;
}

/// <summary>Pairing token accepted; the user must approve on the PC and compare <paramref name="Code"/>.</summary>
public sealed record PairPendingMessage(string Code, int ExpiresInMs) : HostMessage("pair.pending");

/// <summary>Pairing approved. The phone stores this credential and uses it for <c>auth.request</c>.</summary>
public sealed record PairApprovedMessage(string DeviceId, string Secret) : HostMessage("pair.approved")
{
    public override string ToString() => $"PairApproved {{ DeviceId = {DeviceId}, Secret = *** }}";
}

/// <summary>
/// The connection is authenticated and owns input. The client may now send input messages.
/// <paramref name="Secure"/> is true when the session runs over TLS; <paramref name="Features"/> lists the
/// optional features the host granted (wire names, see <see cref="FeaturePolicy"/>).
/// </summary>
public sealed record SessionReadyMessage(
    string SessionId, string HostName, int HeartbeatIntervalMs, int IdleTimeoutMs, bool Secure, IReadOnlyList<string> Features)
    : HostMessage("session.ready");

/// <summary>
/// Heartbeat reply with host-side timing for diagnostics. <paramref name="ReceivedAt"/> and
/// <paramref name="SentAt"/> are host monotonic milliseconds (only differences are meaningful); the
/// maxima cover the time since the previous pong on this connection.
/// </summary>
/// <param name="T">The client's ping timestamp, echoed.</param>
/// <param name="ReceivedAt">When the host received the ping.</param>
/// <param name="SentAt">When the host sent this pong.</param>
/// <param name="MaxGapMs">Longest silence between two messages from this client.</param>
/// <param name="MaxStallMs">Longest host scheduling stall (GC pauses, CPU starvation).</param>
/// <param name="MaxInputMs">Slowest OS input call (SendInput) made for this client.</param>
public sealed record PongMessage(double T, double ReceivedAt, double SentAt, double MaxGapMs, double MaxStallMs, double MaxInputMs)
    : HostMessage("pong");

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PairPendingMessage))]
[JsonSerializable(typeof(PairApprovedMessage))]
[JsonSerializable(typeof(SessionReadyMessage))]
[JsonSerializable(typeof(PongMessage))]
public sealed partial class HostMessageJsonContext : JsonSerializerContext;
