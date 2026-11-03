using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Companion.Core.Pairing;

/// <summary>A trusted device as kept on disk: never the secret, only its SHA-256 hash.</summary>
public sealed record StoredDevice(string DeviceId, string Name, byte[] SecretHash, DateTimeOffset PairedAt, DateTimeOffset LastSeenAt)
{
    public override string ToString() => $"StoredDevice {{ DeviceId = {DeviceId}, Name = {Name}, PairedAt = {PairedAt:O}, LastSeenAt = {LastSeenAt:O} }}";
}

/// <param name="Problem">Why nothing could be loaded (unreadable, tampered or invalid); null when the load succeeded.</param>
public sealed record DeviceStoreContents(IReadOnlyList<StoredDevice> Devices, string? Problem)
{
    public static DeviceStoreContents Empty { get; } = new([], null);

    public static DeviceStoreContents Failed(string problem) => new([], problem);
}

/// <summary>Durable storage for securely paired devices. The Windows implementation encrypts it with DPAPI.</summary>
public interface IDeviceStore
{
    /// <summary>Where the devices are kept, for messages.</summary>
    string Location { get; }

    /// <summary>
    /// Loads every stored device. A missing store is empty; a store that cannot be read or fails
    /// validation yields no devices and a <see cref="DeviceStoreContents.Problem"/>.
    /// </summary>
    DeviceStoreContents Load();

    /// <summary>
    /// Replaces the stored devices atomically and durably: on failure the previous contents stay intact.
    /// Throws <see cref="IOException"/> on failure.
    /// </summary>
    void Save(IReadOnlyList<StoredDevice> devices);

    /// <summary>
    /// Fallback when <see cref="Save"/> fails after a revocation: makes the stored devices unusable, so
    /// a restart trusts no device (delete, else move aside, else empty in place). Succeeds if nothing is
    /// stored. Throws <see cref="IOException"/> if every attempt fails.
    /// </summary>
    void Invalidate();
}

/// <summary>A store that lives only as long as the object, for tests and tools.</summary>
public sealed class MemoryDeviceStore : IDeviceStore
{
    private readonly Lock _gate = new();
    private IReadOnlyList<StoredDevice> _devices = [];

    public string Location => "memory";

    public int SaveCount { get; private set; }

    /// <summary>When set, <see cref="Save"/> throws, to simulate a full or locked disk.</summary>
    public bool FailSaves { get; set; }

    /// <summary>When set, <see cref="Invalidate"/> throws too (writing, renaming and deleting all fail).</summary>
    public bool FailInvalidate { get; set; }

    public int InvalidateCount { get; private set; }

    public void Invalidate()
    {
        lock (_gate)
        {
            if (FailInvalidate)
            {
                throw new IOException("simulated invalidation failure");
            }

            _devices = [];
            InvalidateCount++;
        }
    }

    public DeviceStoreContents Load()
    {
        lock (_gate)
        {
            return new DeviceStoreContents(_devices, null);
        }
    }

    public void Save(IReadOnlyList<StoredDevice> devices)
    {
        lock (_gate)
        {
            if (FailSaves)
            {
                throw new IOException("simulated save failure");
            }

            _devices = [.. devices];
            SaveCount++;
        }
    }
}

/// <summary>
/// The serialized form of the device store (UTF-8 JSON, encrypted by the caller), with strict
/// validation on load: one bad entry rejects the whole file.
/// </summary>
public static class DeviceStoreFormat
{
    public const int Version = 1;

    public static byte[] Serialize(IReadOnlyList<StoredDevice> devices) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new DeviceFile(Version, [.. devices.Select(d => new DeviceRecord(d.DeviceId, d.Name, Base64Url.EncodeToString(d.SecretHash), d.PairedAt, d.LastSeenAt))]),
            StoreJsonContext.Default.DeviceFile);

    public static DeviceStoreContents Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        DeviceFile? file;
        try
        {
            file = JsonSerializer.Deserialize(utf8Json, StoreJsonContext.Default.DeviceFile);
        }
        catch (JsonException)
        {
            return DeviceStoreContents.Failed("the trusted-device file is not valid JSON");
        }

        if (file is null || file.Format != Version || file.Devices is null)
        {
            return DeviceStoreContents.Failed("the trusted-device file has an unknown format");
        }

        var devices = new List<StoredDevice>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in file.Devices)
        {
            if (record is null
                || !SecureTokens.IsToken(record.Id)
                || !ids.Add(record.Id)
                || !DisplayText.IsValid(record.Name, 64)
                || !TryDecodeHash(record.SecretHash, out var hash)
                || record.LastSeenAt < record.PairedAt)
            {
                return DeviceStoreContents.Failed("the trusted-device file contains an invalid entry");
            }

            devices.Add(new StoredDevice(record.Id, record.Name, hash, record.PairedAt, record.LastSeenAt));
        }

        return new DeviceStoreContents(devices, null);
    }

    private static bool TryDecodeHash(string? text, out byte[] hash)
    {
        hash = [];
        if (text is null || text.Length != 43)
        {
            return false;
        }

        try
        {
            hash = Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return false;
        }

        return hash.Length == 32;
    }
}

internal sealed record DeviceFile(int Format, IReadOnlyList<DeviceRecord?>? Devices);

internal sealed record DeviceRecord(string Id, string Name, string SecretHash, DateTimeOffset PairedAt, DateTimeOffset LastSeenAt);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(DeviceFile))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;
