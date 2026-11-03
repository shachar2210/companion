using System.Security.Cryptography;

namespace Companion.Core.Pairing;

/// <param name="PairedSecurely">Paired over TLS, so the credential never crossed the network in clear text.</param>
public sealed record TrustedDevice(
    string DeviceId, string Name, DateTimeOffset PairedAt, DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt, bool PairedSecurely);

/// <summary>The one-time result of pairing. The secret is returned to the phone and never stored by the host.</summary>
public sealed record DeviceCredential(TrustedDevice Device, string Secret)
{
    public override string ToString() => $"DeviceCredential {{ Device = {Device}, Secret = *** }}";
}

/// <summary>How long trust lasts and how many devices may hold it.</summary>
/// <param name="Lifetime">Trust ends this long after pairing, or after the last use when <paramref name="ExpiresAfterLastUse"/>.</param>
/// <param name="Capacity">At most this many trusted devices. A full registry refuses new devices; it never evicts one.</param>
/// <param name="LastSeenSaveInterval">
/// Last use is saved at most this often per device, to avoid a disk write on every reconnect. Expiry can
/// then come up to this much early after a restart, never late.
/// </param>
public sealed record DeviceTrustPolicy(TimeSpan Lifetime, bool ExpiresAfterLastUse, int Capacity, TimeSpan LastSeenSaveInterval)
{
    /// <summary>Unencrypted development transport: in memory only, 12 hours from pairing (as in M0).</summary>
    public static DeviceTrustPolicy Development { get; } = new(TimeSpan.FromHours(12), ExpiresAfterLastUse: false, Capacity: 4, TimeSpan.Zero);

    /// <summary>HTTPS: kept across restarts, until 90 days without use.</summary>
    public static DeviceTrustPolicy Persistent { get; } = new(TimeSpan.FromDays(90), ExpiresAfterLastUse: true, Capacity: 4, TimeSpan.FromHours(12));
}

/// <summary>
/// Trusted devices. Only a SHA-256 hash of each secret is kept; secrets are 256-bit random values, so a
/// fast hash is sufficient.
/// <para>
/// With an <see cref="IDeviceStore"/>, devices paired securely (over TLS) are saved after every change
/// and loaded at startup; devices paired over unencrypted HTTP are never saved. Without a store,
/// everything is forgotten when the host exits. A store that cannot be read means no device is
/// trusted (<see cref="LoadProblem"/>); nothing is trusted partially.
/// </para>
/// </summary>
public sealed class DeviceRegistry
{
    private readonly TimeProvider _time;
    private readonly DeviceTrustPolicy _policy;
    private readonly IDeviceStore? _store;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _devices = new(StringComparer.Ordinal);

    public DeviceRegistry(TimeProvider time, DeviceTrustPolicy policy, IDeviceStore? store = null)
    {
        _time = time;
        _policy = policy;
        _store = store;
        if (store is null)
        {
            return;
        }

        var contents = store.Load();
        LoadProblem = contents.Problem;
        if (contents.Problem is null && contents.Devices.Count > policy.Capacity)
        {
            LoadProblem = $"the store lists {contents.Devices.Count} devices, more than the limit of {policy.Capacity}; none is trusted";
            return;
        }

        if (contents.Problem is not null)
        {
            return;
        }

        foreach (var stored in contents.Devices)
        {
            _devices[stored.DeviceId] = new Entry(stored.DeviceId, stored.Name, stored.SecretHash, stored.PairedAt, stored.LastSeenAt, pairedSecurely: true)
            {
                SavedLastSeenAt = stored.LastSeenAt,
            };
        }

        string? failure = null;
        lock (_gate)
        {
            if (RemoveExpired(_time.GetUtcNow()))
            {
                failure = Save();
            }
        }

        StoreFailureNote = failure;
    }

    /// <summary>Why the stored devices could not be loaded; null if they were (or there is no store).</summary>
    public string? LoadProblem { get; }

    /// <summary>A save failure during construction (e.g. while dropping expired devices), reported once by the host.</summary>
    public string? StoreFailureNote { get; }

    /// <summary>Where trusted devices are kept, for messages; null when they are kept in memory only.</summary>
    public string? StoreLocation => _store?.Location;

    /// <summary>Raised (outside any lock) when saving failed; the in-memory state is still authoritative for this run.</summary>
    public event Action<string>? StoreFailed;

    public int Capacity => _policy.Capacity;

    public bool IsPersistent => _store is not null;

    /// <summary>Number of trusted, unexpired devices.</summary>
    public int Count => List().Count;

    /// <summary>
    /// Adds a device and returns its credential, or null if the registry is full. A full registry never
    /// evicts a device: the owner revokes one explicitly first.
    /// </summary>
    public DeviceCredential? TryAdd(string name, bool pairedSecurely)
    {
        var now = _time.GetUtcNow();
        var secret = SecureTokens.Create(32);
        var entry = new Entry(SecureTokens.Create(16), name, SecureTokens.Hash(secret), now, now, pairedSecurely) { SavedLastSeenAt = now };

        string? failure;
        lock (_gate)
        {
            var changed = RemoveExpired(now);
            if (_devices.Count >= _policy.Capacity)
            {
                failure = changed ? Save() : null;
                Report(failure);
                return null;
            }

            _devices[entry.DeviceId] = entry;
            failure = Save();
        }

        Report(failure);
        return new DeviceCredential(entry.ToDevice(_policy), secret);
    }

    /// <summary>Returns the device if the credential is valid and unexpired, otherwise null. Records the use.</summary>
    public TrustedDevice? Authenticate(string deviceId, string secret)
    {
        var presentedHash = SecureTokens.Hash(secret);
        string? failure = null;
        TrustedDevice? device = null;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_devices.TryGetValue(deviceId, out var entry))
            {
                if (now >= entry.ExpiresAt(_policy))
                {
                    _devices.Remove(deviceId);
                    failure = Save();
                }
                else if (CryptographicOperations.FixedTimeEquals(entry.SecretHash, presentedHash))
                {
                    entry.LastSeenAt = now;
                    if (now - entry.SavedLastSeenAt >= _policy.LastSeenSaveInterval)
                    {
                        failure = Save();
                    }

                    device = entry.ToDevice(_policy);
                }
            }
        }

        Report(failure);
        return device;
    }

    public bool IsTrusted(string deviceId)
    {
        lock (_gate)
        {
            return _devices.TryGetValue(deviceId, out var entry) && _time.GetUtcNow() < entry.ExpiresAt(_policy);
        }
    }

    /// <summary>Unexpired devices, oldest pairing first.</summary>
    public IReadOnlyList<TrustedDevice> List()
    {
        string? failure = null;
        IReadOnlyList<TrustedDevice> devices;
        lock (_gate)
        {
            if (RemoveExpired(_time.GetUtcNow()))
            {
                failure = Save();
            }

            devices = [.. _devices.Values.OrderBy(e => e.PairedAt).Select(e => e.ToDevice(_policy))];
        }

        Report(failure);
        return devices;
    }

    /// <summary>Forgets one device. Returns it, or null if it was not trusted.</summary>
    public TrustedDevice? Revoke(string deviceId)
    {
        string? failure = null;
        TrustedDevice? removed = null;
        lock (_gate)
        {
            if (_devices.Remove(deviceId, out var entry))
            {
                removed = entry.ToDevice(_policy);
                failure = Save();
            }
        }

        Report(failure);
        return removed;
    }

    /// <summary>Forgets every device. Returns how many were removed.</summary>
    public int RevokeAll()
    {
        string? failure;
        int count;
        lock (_gate)
        {
            count = _devices.Count;
            _devices.Clear();
            failure = Save();
        }

        Report(failure);
        return count;
    }

    private bool RemoveExpired(DateTimeOffset now)
    {
        var expired = _devices.Where(p => now >= p.Value.ExpiresAt(_policy)).Select(p => p.Key).ToList();
        foreach (var id in expired)
        {
            _devices.Remove(id);
        }

        return expired.Count > 0;
    }

    /// <summary>Writes the securely paired devices to the store. Call under the lock; returns an error message or null.</summary>
    private string? Save()
    {
        if (_store is null)
        {
            return null;
        }

        var secure = _devices.Values.Where(e => e.PairedSecurely).ToList();
        try
        {
            _store.Save([.. secure.Select(e => new StoredDevice(e.DeviceId, e.Name, e.SecretHash, e.PairedAt, e.LastSeenAt))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"could not save trusted devices to {_store.Location}: {ex.Message}";
        }

        foreach (var entry in secure)
        {
            entry.SavedLastSeenAt = entry.LastSeenAt;
        }

        return null;
    }

    private void Report(string? failure)
    {
        if (failure is not null)
        {
            StoreFailed?.Invoke(failure);
        }
    }

    private sealed class Entry(string deviceId, string name, byte[] secretHash, DateTimeOffset pairedAt, DateTimeOffset lastSeenAt, bool pairedSecurely)
    {
        public string DeviceId { get; } = deviceId;

        public string Name { get; } = name;

        public byte[] SecretHash { get; } = secretHash;

        public DateTimeOffset PairedAt { get; } = pairedAt;

        public DateTimeOffset LastSeenAt { get; set; } = lastSeenAt;

        public DateTimeOffset SavedLastSeenAt { get; set; }

        public bool PairedSecurely { get; } = pairedSecurely;

        public DateTimeOffset ExpiresAt(DeviceTrustPolicy policy) => (policy.ExpiresAfterLastUse ? LastSeenAt : PairedAt) + policy.Lifetime;

        public TrustedDevice ToDevice(DeviceTrustPolicy policy) => new(DeviceId, Name, PairedAt, LastSeenAt, ExpiresAt(policy), PairedSecurely);
    }
}
