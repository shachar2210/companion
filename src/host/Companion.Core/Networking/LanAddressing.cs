using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Companion.Core.Networking;

/// <summary>An IPv4 address of a local network interface, as reported by the OS.</summary>
public sealed record NetworkCandidate(
    string InterfaceId,
    string InterfaceName,
    NetworkInterfaceType InterfaceType,
    IPAddress Address,
    int PrefixLength,
    bool HasDefaultGateway);

/// <summary>
/// The address the host listens on and advertises in the QR code. Peers must be on the same IPv4
/// subnet (or loopback); a loopback endpoint accepts loopback peers only.
/// </summary>
public sealed record LanEndpoint(IPAddress Address, int PrefixLength, string InterfaceName, string? InterfaceId = null)
{
    public static LanEndpoint LoopbackOnly { get; } = new(IPAddress.Loopback, 8, "loopback");

    public static LanEndpoint From(NetworkCandidate candidate) =>
        new(candidate.Address, candidate.PrefixLength, candidate.InterfaceName, candidate.InterfaceId);

    /// <summary>The loopback-only endpoint (127.0.0.1): no LAN listener. Tests use other 127.x addresses as a stand-in LAN.</summary>
    public bool IsLoopback => Address.Equals(IPAddress.Loopback);

    public bool AllowsPeer(IPAddress? remote)
    {
        if (remote is null)
        {
            return false;
        }

        if (remote.IsIPv4MappedToIPv6)
        {
            remote = remote.MapToIPv4();
        }

        if (IPAddress.IsLoopback(remote))
        {
            return true;
        }

        return !IsLoopback && LanAddressing.IsSameSubnet(remote, Address, PrefixLength);
    }
}

public static class LanAddressing
{
    /// <summary>RFC 1918 private IPv4 ranges: 10/8, 172.16/12, 192.168/16.</summary>
    public static bool IsPrivateIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> b = stackalloc byte[4];
        address.TryWriteBytes(b, out _);
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static bool IsSameSubnet(IPAddress a, IPAddress b, int prefixLength)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork || b.AddressFamily != AddressFamily.InterNetwork
            || prefixLength is < 1 or > 32)
        {
            return false;
        }

        var mask = prefixLength == 32 ? uint.MaxValue : ~(uint.MaxValue >> prefixLength);
        return (ToUInt32(a) & mask) == (ToUInt32(b) & mask);
    }

    /// <summary>
    /// Picks the address to advertise: a private IPv4 address on a physical Ethernet or Wi-Fi
    /// interface that has a default gateway. Virtual switches (WSL/Hyper-V) usually have no
    /// gateway and VPN adapters are usually not Ethernet/Wi-Fi, so both are skipped. Wired is
    /// preferred over Wi-Fi when both qualify. Returns null if nothing qualifies.
    /// </summary>
    public static NetworkCandidate? ChoosePrimary(IEnumerable<NetworkCandidate> candidates) =>
        candidates
            .Where(c => c.HasDefaultGateway && IsPrivateIPv4(c.Address) && IsPhysicalLan(c.InterfaceType))
            .OrderBy(c => c.InterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0)
            .FirstOrDefault();

    private static bool IsPhysicalLan(NetworkInterfaceType type) => type is NetworkInterfaceType.Ethernet
        or NetworkInterfaceType.GigabitEthernet
        or NetworkInterfaceType.FastEthernetT
        or NetworkInterfaceType.FastEthernetFx
        or NetworkInterfaceType.Ethernet3Megabit
        or NetworkInterfaceType.Wireless80211;

    private static uint ToUInt32(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[4];
        address.TryWriteBytes(bytes, out _);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }
}
