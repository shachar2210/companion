using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Companion.Core.Networking;

namespace Companion.Host;

internal static class NetworkSetup
{
    public static IReadOnlyList<NetworkCandidate> Enumerate()
    {
        var candidates = new List<NetworkCandidate>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            var properties = nic.GetIPProperties();
            var hasGateway = properties.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    candidates.Add(new NetworkCandidate(
                        nic.Id, nic.Name, nic.NetworkInterfaceType, unicast.Address, unicast.PrefixLength, hasGateway));
                }
            }
        }

        return candidates;
    }

    /// <summary>Resolves the endpoint to listen on: the requested address, or the auto-detected primary LAN address.</summary>
    public static LanEndpoint? Resolve(IPAddress? requested, IReadOnlyList<NetworkCandidate> candidates, out string? error)
    {
        error = null;
        if (requested is not null)
        {
            if (IPAddress.IsLoopback(requested))
            {
                return LanEndpoint.LoopbackOnly;
            }

            var match = candidates.FirstOrDefault(c => c.Address.Equals(requested));
            if (match is null)
            {
                error = $"{requested} is not an address of this PC.";
                return null;
            }

            if (!LanAddressing.IsPrivateIPv4(match.Address))
            {
                error = $"{requested} is not a private (10.x, 172.16-31.x, 192.168.x) address. The host only listens on private networks.";
                return null;
            }

            return LanEndpoint.From(match);
        }

        var primary = LanAddressing.ChoosePrimary(candidates);
        if (primary is null)
        {
            error = "No private IPv4 address on a Wi-Fi or Ethernet adapter with a default gateway was found. " +
                    "Connect to your home network, or pass --address <ipv4> (or --address 127.0.0.1 for local testing).";
            return null;
        }

        return LanEndpoint.From(primary);
    }
}
