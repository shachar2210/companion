using System.Text.Json;
using System.Text.Json.Serialization;

namespace Companion.Core.Notifications;

/// <summary>A device's Web Push subscription (M2.4): where its notifications go and the keys that encrypt them for it alone.</summary>
public sealed record PushSubscription(string DeviceId, string Endpoint, string P256dh, string Auth, DateTimeOffset Created)
{
    public override string ToString() => $"PushSubscription {{ DeviceId = {DeviceId}, Endpoint = ***, Created = {Created:O} }}";
}

/// <summary>What the push store holds: the PC's VAPID private key (PKCS#8) and one subscription per device.</summary>
/// <param name="Problem">Why an existing store couldn't be read (it is then set aside and the PC starts empty).</param>
public sealed record PushStoreContents(byte[]? PrivateKey, IReadOnlyList<PushSubscription> Subscriptions, string? Problem = null)
{
    public static PushStoreContents Empty { get; } = new(null, []);
}

/// <summary>
/// Where the PC keeps its push identity and the subscriptions (M2.4): a DPAPI file in the state folder on Windows
/// (<c>push.dpapi</c>), memory for tests and the development transport.
/// </summary>
public interface IPushStore
{
    string Location { get; }

    PushStoreContents Load();

    void Save(PushStoreContents contents);
}

/// <summary>
/// A push store in memory: tests, and hosts without a persistent store. It copies the key in and out, like a file would:
/// its users wipe the arrays they are given once done with them.
/// </summary>
public sealed class MemoryPushStore : IPushStore
{
    private PushStoreContents _contents = PushStoreContents.Empty;

    public string Location => "memory";

    public int Saves { get; private set; }

    public PushStoreContents Load() => _contents with { PrivateKey = _contents.PrivateKey?.ToArray() };

    public void Save(PushStoreContents contents)
    {
        _contents = contents with { PrivateKey = contents.PrivateKey?.ToArray() };
        Saves++;
    }
}

/// <summary>The push store's format: JSON, versioned; subscriptions that don't look right are dropped when read.</summary>
public static class PushStoreFormat
{
    public const int Version = 1;

    public static byte[] Serialize(PushStoreContents contents) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new StoredPush(Version, contents.PrivateKey is { } key ? Convert.ToBase64String(key) : null, [.. contents.Subscriptions.Select(s => new StoredSubscription(s.DeviceId, s.Endpoint, s.P256dh, s.Auth, s.Created))]),
            PushStoreJson.Default.StoredPush);

    public static PushStoreContents Deserialize(ReadOnlySpan<byte> data)
    {
        try
        {
            var stored = JsonSerializer.Deserialize(data, PushStoreJson.Default.StoredPush);
            if (stored is null || stored.Version != Version)
            {
                return PushStoreContents.Empty with { Problem = "it has an unknown format" };
            }

            byte[]? key = null;
            if (stored.Key is { } text)
            {
                key = Convert.FromBase64String(text);
            }

            var subscriptions = (stored.Subscriptions ?? [])
                .Where(s => s.DeviceId is { Length: > 0 } && PushEndpoints.IsAllowed(s.Endpoint) && PushKeys.IsPublicKey(s.P256dh) && PushKeys.IsAuthSecret(s.Auth))
                .GroupBy(s => s.DeviceId, StringComparer.Ordinal)
                .Select(g => g.MaxBy(s => s.Created)!)
                .Select(s => new PushSubscription(s.DeviceId!, s.Endpoint!, s.P256dh!, s.Auth!, s.Created))
                .ToList();
            return new PushStoreContents(key, subscriptions);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return PushStoreContents.Empty with { Problem = "it couldn't be read" };
        }
    }

    internal sealed record StoredPush(int Version, string? Key, List<StoredSubscription>? Subscriptions);

    internal sealed record StoredSubscription(string? DeviceId, string? Endpoint, string? P256dh, string? Auth, DateTimeOffset Created);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PushStoreFormat.StoredPush))]
internal sealed partial class PushStoreJson : JsonSerializerContext;
