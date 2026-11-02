using System.Security.Cryptography;

namespace Companion.Core.Pairing;

public sealed record TrustedDevice(string DeviceId, string Name, DateTimeOffset PairedAt, DateTimeOffset ExpiresAt);

/// <summary>The one-time result of pairing. The secret is returned to the phone and never stored by the host.</summary>
public sealed record DeviceCredential(TrustedDevice Device, string Secret)
{
    public override string ToString() => $"DeviceCredential {{ Device = {Device}, Secret = *** }}";
}

/// <summary>
/// Trusted devices. M0 keeps trust in memory only, so restarting the host forgets every device.
/// Only a SHA-256 hash of each secret is kept; secrets are 256-bit random values, so a fast hash
/// is sufficient. Trust expires after <c>trustLifetime</c>; the oldest device is evicted past <c>capacity</c>.
/// </summary>
public sealed class DeviceRegistry(TimeProvider time, TimeSpan trustLifetime, int capacity)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _devices = new(StringComparer.Ordinal);

    public DeviceCredential Add(string name)
    {
        var now = time.GetUtcNow();
        var secret = SecureTokens.Create(32);
        var device = new TrustedDevice(SecureTokens.Create(16), name, now, now + trustLifetime);

        lock (_gate)
        {
            RemoveExpired(now);
            while (_devices.Count >= capacity)
            {
                var oldest = _devices.Values.MinBy(e => e.Device.PairedAt)!;
                _devices.Remove(oldest.Device.DeviceId);
            }

            _devices[device.DeviceId] = new Entry(device, SecureTokens.Hash(secret));
        }

        return new DeviceCredential(device, secret);
    }

    /// <summary>Returns the device if the credential is valid and unexpired, otherwise null.</summary>
    public TrustedDevice? Authenticate(string deviceId, string secret)
    {
        var presentedHash = SecureTokens.Hash(secret);
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceId, out var entry))
            {
                return null;
            }

            if (time.GetUtcNow() >= entry.Device.ExpiresAt)
            {
                _devices.Remove(deviceId);
                return null;
            }

            return CryptographicOperations.FixedTimeEquals(entry.SecretHash, presentedHash) ? entry.Device : null;
        }
    }

    public bool IsTrusted(string deviceId)
    {
        lock (_gate)
        {
            return _devices.TryGetValue(deviceId, out var entry) && time.GetUtcNow() < entry.Device.ExpiresAt;
        }
    }

    public IReadOnlyList<TrustedDevice> List()
    {
        lock (_gate)
        {
            RemoveExpired(time.GetUtcNow());
            return [.. _devices.Values.Select(e => e.Device).OrderBy(d => d.PairedAt)];
        }
    }

    /// <summary>Forgets every device. Returns how many were removed.</summary>
    public int RevokeAll()
    {
        lock (_gate)
        {
            var count = _devices.Count;
            _devices.Clear();
            return count;
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var id in _devices.Where(p => now >= p.Value.Device.ExpiresAt).Select(p => p.Key).ToList())
        {
            _devices.Remove(id);
        }
    }

    private sealed record Entry(TrustedDevice Device, byte[] SecretHash);
}
