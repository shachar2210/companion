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

/// <summary>The connection is authenticated and owns input. The client may now send input messages.</summary>
public sealed record SessionReadyMessage(string SessionId, string HostName, int HeartbeatIntervalMs, int IdleTimeoutMs)
    : HostMessage("session.ready");

public sealed record PongMessage(double T) : HostMessage("pong");

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PairPendingMessage))]
[JsonSerializable(typeof(PairApprovedMessage))]
[JsonSerializable(typeof(SessionReadyMessage))]
[JsonSerializable(typeof(PongMessage))]
public sealed partial class HostMessageJsonContext : JsonSerializerContext;
