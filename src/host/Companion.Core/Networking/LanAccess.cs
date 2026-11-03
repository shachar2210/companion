namespace Companion.Core.Networking;

public enum LanAccessState
{
    /// <summary>The listening address is still on its adapter, and that adapter is on an approved network.</summary>
    Open,

    /// <summary>The listening address is no longer on its adapter (disconnected, moved, or a new DHCP lease).</summary>
    AddressGone,

    /// <summary>Windows cannot tell which network the adapter is on (yet), so it cannot be verified.</summary>
    NetworkUnidentified,

    /// <summary>The adapter is on a network the owner has not approved.</summary>
    NetworkNotApproved,
}

/// <summary>
/// Whether phones on the LAN may reach the host right now. Fails closed: anything that cannot be
/// verified (address missing, network unknown, network not approved) closes LAN access.
/// </summary>
public static class LanAccessPolicy
{
    public static LanAccessState Evaluate(
        LanEndpoint endpoint, IReadOnlyList<NetworkCandidate> candidates, NetworkIdentity? network, Func<Guid, bool> isApproved)
    {
        var stillBound = candidates.Any(c =>
            c.InterfaceId == endpoint.InterfaceId && c.Address.Equals(endpoint.Address) && c.PrefixLength == endpoint.PrefixLength);
        if (!stillBound)
        {
            return LanAccessState.AddressGone;
        }

        if (network is null || network.NetworkId == Guid.Empty)
        {
            return LanAccessState.NetworkUnidentified;
        }

        return isApproved(network.NetworkId) ? LanAccessState.Open : LanAccessState.NetworkNotApproved;
    }
}

/// <summary>Read by the server for every connection that arrives on the LAN listener.</summary>
public interface ILanGate
{
    bool IsOpen { get; }
}

/// <summary>A gate set by hand, for tests and tools.</summary>
public sealed class ManualLanGate(bool isOpen) : ILanGate
{
    public bool IsOpen { get; set; } = isOpen;
}
