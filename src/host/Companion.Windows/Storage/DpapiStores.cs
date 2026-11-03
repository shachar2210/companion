using System.Runtime.Versioning;
using System.Security.Cryptography;
using Companion.Core.Networking;
using Companion.Core.Pairing;

namespace Companion.Windows.Storage;

/// <summary>Trusted devices in <c>&lt;state dir&gt;\trusted-devices.dpapi</c>, encrypted for the current Windows user.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiDeviceStore(string directory) : IDeviceStore
{
    private readonly ProtectedFile _file = new(Path.Combine(directory, "trusted-devices.dpapi"), "trusted-devices/v1");

    public string Location => _file.Path;

    public DeviceStoreContents Load()
    {
        var read = _file.Read();
        if (read.Data is null)
        {
            return read.Problem is null ? DeviceStoreContents.Empty : DeviceStoreContents.Failed(read.Problem);
        }

        try
        {
            var contents = DeviceStoreFormat.Deserialize(read.Data);
            return contents.Problem is null ? contents : DeviceStoreContents.Failed(_file.Quarantine(contents.Problem));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(read.Data);
        }
    }

    public void Save(IReadOnlyList<StoredDevice> devices)
    {
        var data = DeviceStoreFormat.Serialize(devices);
        try
        {
            _file.Write(data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public void Invalidate() => _file.Invalidate();
}

/// <summary>Approved networks in <c>&lt;state dir&gt;\approved-networks.dpapi</c>, encrypted for the current Windows user.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiApprovedNetworkStore(string directory) : IApprovedNetworkStore
{
    private readonly ProtectedFile _file = new(Path.Combine(directory, "approved-networks.dpapi"), "approved-networks/v1");

    public string Location => _file.Path;

    public ApprovedNetworkContents Load()
    {
        var read = _file.Read();
        if (read.Data is null)
        {
            return new([], read.Problem);
        }

        var contents = ApprovedNetworkFormat.Deserialize(read.Data);
        return contents.Problem is null ? contents : new([], _file.Quarantine(contents.Problem));
    }

    public void Save(IReadOnlyList<ApprovedNetwork> networks) => _file.Write(ApprovedNetworkFormat.Serialize(networks));
}
