using System.Collections;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Companion.Core.Networking;

namespace Companion.Windows.Networking;

public enum NetworkCategory
{
    Public = 0,
    Private = 1,
    DomainAuthenticated = 2,
}

/// <param name="NetworkId">The Network List Manager's network GUID: see <see cref="Companion.Core.Networking.NetworkIdentity"/>.</param>
public sealed record NetworkProfile(string Name, NetworkCategory Category, Guid NetworkId);

/// <summary>
/// Reads the Windows network profile (Public/Private/Domain) and network identity of an adapter through
/// the Network List Manager. Windows Defender Firewall applies per-profile rules, so on a "Public"
/// network inbound connections from the phone are typically blocked unless the user explicitly allows
/// them. The identity decides whether the network is approved; the name and category never do.
/// </summary>
[SupportedOSPlatform("windows")]
public static class NetworkProfileProbe
{
    private static readonly Guid NetworkListManagerClsid = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

    /// <summary>Returns null if the profile cannot be determined. Callers must treat that as an unverified network.</summary>
    public static NetworkProfile? TryGet(string adapterId)
    {
        if (!Guid.TryParse(adapterId, out var adapter))
        {
            return null;
        }

        try
        {
            var type = Type.GetTypeFromCLSID(NetworkListManagerClsid, throwOnError: true)!;
            dynamic manager = Activator.CreateInstance(type)!;
            foreach (var connection in (IEnumerable)manager.GetNetworkConnections())
            {
                // GetAdapterId returns a GUID, which late binding (IDispatch) cannot marshal; call it through the vtable.
                if (((INetworkConnection)connection).GetAdapterId() == adapter)
                {
                    dynamic network = ((dynamic)connection).GetNetwork();
                    return new NetworkProfile((string)network.GetName(), (NetworkCategory)(int)network.GetCategory(), ((INetwork)network).GetNetworkId());
                }
            }
        }
#pragma warning disable CA1031 // Advisory only: any failure (COM errors, COM disabled by trimming/AOT) means "unknown".
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        return null;
    }

    /// <summary>The adapter's network identity, or null if Windows cannot tell (yet).</summary>
    public static NetworkIdentity? TryGetIdentity(string adapterId) =>
        TryGet(adapterId) is { } profile && profile.NetworkId != Guid.Empty ? new NetworkIdentity(profile.NetworkId, profile.Name) : null;

    /// <summary>INetwork from netlistmgr.h, declared up to GetNetworkId (a GUID, like GetAdapterId below).</summary>
    [ComImport]
    [Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        void Slot1GetName();

        void Slot2SetName();

        void Slot3GetDescription();

        void Slot4SetDescription();

        Guid GetNetworkId();
    }

    /// <summary>
    /// INetworkConnection from netlistmgr.h, declared only up to the method we call. Earlier members
    /// are placeholders that keep the vtable slots in order; they must never be called.
    /// </summary>
    [ComImport]
    [Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        void Slot1GetNetwork();

        void Slot2IsConnectedToInternet();

        void Slot3IsConnected();

        void Slot4GetConnectivity();

        void Slot5GetConnectionId();

        Guid GetAdapterId();
    }
}
