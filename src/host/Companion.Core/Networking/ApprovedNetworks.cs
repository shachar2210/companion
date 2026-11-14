using System.Text.Json;
using System.Text.Json.Serialization;

namespace Companion.Core.Networking;

/// <summary>
/// A network as Windows identifies it. <paramref name="NetworkId"/> is the Network List Manager's
/// network GUID, which Windows derives from the network's signature (for a routed network, mainly the
/// default gateway's MAC address, plus the SSID on Wi-Fi), not from its visible name or its
/// Public/Private category. <paramref name="Name"/> is only for display.
/// </summary>
public sealed record NetworkIdentity(Guid NetworkId, string Name);

public sealed record ApprovedNetwork(Guid NetworkId, string Name, DateTimeOffset ApprovedAt);

/// <param name="Problem">Why nothing could be loaded; null when the load succeeded.</param>
public sealed record ApprovedNetworkContents(IReadOnlyList<ApprovedNetwork> Networks, string? Problem);

/// <summary>Durable storage for approved networks. The Windows implementation encrypts it with DPAPI.</summary>
public interface IApprovedNetworkStore
{
    string Location { get; }

    ApprovedNetworkContents Load();

    /// <summary>Replaces the stored list atomically. Throws <see cref="IOException"/> on failure.</summary>
    void Save(IReadOnlyList<ApprovedNetwork> networks);
}

/// <summary>A store that lives only as long as the object, for tests and tools.</summary>
public sealed class MemoryApprovedNetworkStore : IApprovedNetworkStore
{
    private IReadOnlyList<ApprovedNetwork> _networks = [];

    public string Location => "memory";

    public ApprovedNetworkContents Load() => new(_networks, null);

    public void Save(IReadOnlyList<ApprovedNetwork> networks) => _networks = [.. networks];
}

/// <summary>
/// Networks on which the owner allowed phones to connect. On any other network the host listens on
/// this PC only. A store that cannot be read approves nothing (the host asks again).
/// </summary>
public sealed class ApprovedNetworks
{
    public const int Capacity = 32;

    private readonly IApprovedNetworkStore _store;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<ApprovedNetwork> _networks = [];

    public ApprovedNetworks(IApprovedNetworkStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
        var contents = store.Load();
        LoadProblem = contents.Problem;
        if (contents.Problem is null)
        {
            _networks.AddRange(contents.Networks);
        }
    }

    public string? LoadProblem { get; }

    public string Location => _store.Location;

    public bool IsApproved(Guid networkId)
    {
        lock (_gate)
        {
            return _networks.Any(n => n.NetworkId == networkId);
        }
    }

    public IReadOnlyList<ApprovedNetwork> List()
    {
        lock (_gate)
        {
            return [.. _networks];
        }
    }

    /// <summary>
    /// Approves a network and saves the list. The approval holds for this run even if saving fails;
    /// returns an error message in that case.
    /// </summary>
    public string? Approve(NetworkIdentity network)
    {
        lock (_gate)
        {
            if (_networks.Any(n => n.NetworkId == network.NetworkId))
            {
                return null;
            }

            _networks.Add(new(network.NetworkId, DisplayText.Sanitize(network.Name, 64), _time.GetUtcNow()));
            if (_networks.Count > Capacity)
            {
                _networks.RemoveAt(0); // Approvals are cheap to repeat; forgetting the oldest only means asking again.
            }

            return Save();
        }
    }

    /// <summary>
    /// Forgets one approval (M1.9: Settings lists them); false when that network wasn't approved. In memory it always
    /// succeeds; <paramref name="error"/> reports a failed save.
    /// </summary>
    public bool Forget(Guid networkId, out string? error)
    {
        lock (_gate)
        {
            error = null;
            if (_networks.RemoveAll(n => n.NetworkId == networkId) == 0)
            {
                return false;
            }

            error = Save();
            return true;
        }
    }

    /// <summary>Forgets every approval and returns how many there were. In memory it always succeeds; <paramref name="error"/> reports a failed save.</summary>
    public int ForgetAll(out string? error)
    {
        lock (_gate)
        {
            var count = _networks.Count;
            _networks.Clear();
            error = Save();
            return count;
        }
    }

    private string? Save()
    {
        try
        {
            _store.Save([.. _networks]);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"could not save approved networks to {_store.Location}: {ex.Message}";
        }
    }
}

public static class ApprovedNetworkFormat
{
    public const int Version = 1;

    public static byte[] Serialize(IReadOnlyList<ApprovedNetwork> networks) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new NetworkFile(Version, [.. networks.Select(n => new NetworkRecord(n.NetworkId, n.Name, n.ApprovedAt))]),
            NetworkJsonContext.Default.NetworkFile);

    public static ApprovedNetworkContents Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        NetworkFile? file;
        try
        {
            file = JsonSerializer.Deserialize(utf8Json, NetworkJsonContext.Default.NetworkFile);
        }
        catch (JsonException)
        {
            return new([], "the approved-network file is not valid JSON");
        }

        if (file is null || file.Format != Version || file.Networks is null || file.Networks.Count > ApprovedNetworks.Capacity)
        {
            return new([], "the approved-network file has an unknown format");
        }

        var networks = new List<ApprovedNetwork>();
        foreach (var record in file.Networks)
        {
            if (record is null || record.Id == Guid.Empty || !DisplayText.IsValid(record.Name, 65) || networks.Any(n => n.NetworkId == record.Id))
            {
                return new([], "the approved-network file contains an invalid entry");
            }

            networks.Add(new ApprovedNetwork(record.Id, record.Name, record.ApprovedAt));
        }

        return new(networks, null);
    }
}

internal sealed record NetworkFile(int Format, IReadOnlyList<NetworkRecord?>? Networks);

internal sealed record NetworkRecord(Guid Id, string Name, DateTimeOffset ApprovedAt);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(NetworkFile))]
internal sealed partial class NetworkJsonContext : JsonSerializerContext;
