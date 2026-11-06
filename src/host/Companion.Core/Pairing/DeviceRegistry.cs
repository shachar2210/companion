using System.Security.Cryptography;

namespace Companion.Core.Pairing;

/// <param name="PairedSecurely">Paired over TLS, so the credential never crossed the network in clear text.</param>
public sealed record TrustedDevice(
    string DeviceId, string Name, DateTimeOffset PairedAt, DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt, bool PairedSecurely);

/// <summary>
/// The one-time result of pairing. The secret is returned to the phone and never stored by the host.
/// <paramref name="Replaced"/> is the earlier record of the same client that this one replaced, if any.
/// </summary>
public sealed record DeviceCredential(TrustedDevice Device, string Secret, TrustedDevice? Replaced = null)
{
    public override string ToString() => $"DeviceCredential {{ Device = {Device}, Secret = ***, Replaced = {Replaced} }}";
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

/// <summary>Whether a revocation will still hold after the host restarts.</summary>
public enum RevocationPersistence
{
    /// <summary>The new device list was saved.</summary>
    Saved,

    /// <summary>No store (development transport): nothing persists, so nothing can come back.</summary>
    InMemoryOnly,

    /// <summary>Saving failed, but the old store was made unusable: after a restart no phone is trusted.</summary>
    StoreInvalidated,

    /// <summary>
    /// Saving failed and the old store could not be made unusable either: a restart now would trust the
    /// revoked device again. Trust stays suspended until a save succeeds.
    /// </summary>
    NotDurable,
}

/// <param name="Removed">The devices that were revoked (empty if none matched).</param>
/// <param name="Problem">Why saving failed; null when it did not.</param>
public sealed record RevocationResult(IReadOnlyList<TrustedDevice> Removed, RevocationPersistence Persistence, string? Problem)
{
    /// <summary>True when a host restart cannot bring a revoked device back.</summary>
    public bool IsDurable => Persistence != RevocationPersistence.NotDurable;

    /// <summary>True when the revocation was saved normally (or nothing needs saving).</summary>
    public bool IsSaved => Persistence is RevocationPersistence.Saved or RevocationPersistence.InMemoryOnly;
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
/// <para>
/// Revocation fails closed (SEC-1). If the new device list cannot be saved, the registry
/// <see cref="IsSuspended">suspends all trust</see> in this process (no authentication, no pairing)
/// and makes the old store unusable, so no revoked device can come back after a restart. If even that
/// fails, the result says the revocation is <see cref="RevocationPersistence.NotDurable"/>. Trust
/// resumes only once a save succeeds (<see cref="RetrySave"/>).
/// </para>
/// </summary>
public sealed class DeviceRegistry
{
    private readonly TimeProvider _time;
    private readonly DeviceTrustPolicy _policy;
    private readonly IDeviceStore? _store;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _devices = new(StringComparer.Ordinal);

    /// <summary>
    /// Devices revoked in this run (M1.4): their id and secret hash, so a phone that presents a revoked
    /// credential hears "revoked" instead of "unknown". Memory only and bounded; it grants nothing.
    /// </summary>
    private readonly Queue<(string DeviceId, byte[] SecretHash)> _revoked = new();
    private bool _suspended;
    private bool _notDurable;
    private bool _resumed;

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

    /// <summary>
    /// Raised (outside any lock) when a save that does not affect revocation failed (a new pairing or a
    /// last-use time). The in-memory state is authoritative for this run; nothing revoked can come back.
    /// </summary>
    public event Action<string>? StoreFailed;

    /// <summary>Raised (outside any lock) when a save succeeds after a failed revocation: trust is no longer suspended.</summary>
    public event Action? Resumed;

    public int Capacity => _policy.Capacity;

    public bool IsPersistent => _store is not null;

    /// <summary>True after a revocation could not be saved: no device authenticates and none can pair until a save succeeds.</summary>
    public bool IsSuspended
    {
        get
        {
            lock (_gate)
            {
                return _suspended;
            }
        }
    }

    /// <summary>True while the old store may still be usable, i.e. a restart now could bring a revoked device back.</summary>
    public bool RevocationNotDurable
    {
        get
        {
            lock (_gate)
            {
                return _notDurable;
            }
        }
    }

    /// <summary>Number of trusted, unexpired devices.</summary>
    public int Count => List().Count;

    /// <summary>
    /// Adds a device and returns its credential, or null if the registry is full or suspended. A full
    /// registry never evicts a device: the owner revokes one explicitly first.
    /// <para>
    /// With <paramref name="replacing"/> (a device whose credential the same client proved, see
    /// <see cref="Verify"/>), the new device takes that one's place in one step, so pairing the same
    /// client again leaves no orphaned record; it fits even in a full registry. If that device is gone
    /// by now (revoked, expired), this is a plain addition.
    /// </para>
    /// </summary>
    public DeviceCredential? TryAdd(string name, bool pairedSecurely, string? replacing = null)
    {
        var now = _time.GetUtcNow();
        var secret = SecureTokens.Create(32);
        var entry = new Entry(SecureTokens.Create(16), name, SecureTokens.Hash(secret), now, now, pairedSecurely) { SavedLastSeenAt = now };

        string? failure = null;
        var added = false;
        TrustedDevice? replaced = null;
        lock (_gate)
        {
            var changed = RemoveExpired(now);
            Entry? old = null;
            if (replacing is not null && _devices.TryGetValue(replacing, out var found) && found.PairedSecurely == pairedSecurely)
            {
                old = found;
            }

            if (!_suspended && _devices.Count - (old is null ? 0 : 1) < _policy.Capacity)
            {
                if (old is not null)
                {
                    _devices.Remove(old.DeviceId);
                    replaced = old.ToDevice(_policy);
                }

                _devices[entry.DeviceId] = entry;
                added = true;
                failure = Save();
            }
            else if (changed)
            {
                failure = Save();
            }
        }

        Notify(failure);
        return added ? new DeviceCredential(entry.ToDevice(_policy), secret, replaced) : null;
    }

    /// <summary>
    /// Returns the device if the credential is valid and unexpired, like <see cref="Authenticate"/>, but
    /// without recording a use: a proof that a pairing request comes from the client holding it.
    /// </summary>
    public TrustedDevice? Verify(string deviceId, string secret)
    {
        var presentedHash = SecureTokens.Hash(secret);
        lock (_gate)
        {
            return !_suspended
                && _devices.TryGetValue(deviceId, out var entry)
                && _time.GetUtcNow() < entry.ExpiresAt(_policy)
                && CryptographicOperations.FixedTimeEquals(entry.SecretHash, presentedHash)
                ? entry.ToDevice(_policy)
                : null;
        }
    }

    /// <summary>
    /// Returns the device if the credential is valid and unexpired, otherwise null. Records the use.
    /// Always null while trust is suspended; check <see cref="IsSuspended"/> to tell the two apart.
    /// </summary>
    public TrustedDevice? Authenticate(string deviceId, string secret)
    {
        var presentedHash = SecureTokens.Hash(secret);
        string? failure = null;
        TrustedDevice? device = null;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!_suspended && _devices.TryGetValue(deviceId, out var entry))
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

        Notify(failure);
        return device;
    }

    /// <summary>The most revoked credentials remembered (<see cref="WasRevoked"/>); older ones are forgotten.</summary>
    public const int RevokedMemory = 32;

    /// <summary>
    /// True if this exact credential (id and secret) belonged to a device revoked since the host started,
    /// so its phone is told "revoked" rather than "unknown" (M1.4). Only the holder of the secret learns
    /// it; after a restart, or once <see cref="RevokedMemory"/> newer revocations pushed it out, the
    /// credential is just unknown. Never authenticates anything.
    /// </summary>
    public bool WasRevoked(string deviceId, string secret)
    {
        var presentedHash = SecureTokens.Hash(secret);
        lock (_gate)
        {
            var found = false;
            foreach (var (id, hash) in _revoked)
            {
                found |= id == deviceId && CryptographicOperations.FixedTimeEquals(hash, presentedHash);
            }

            return found;
        }
    }

    /// <summary>False for every device while trust is suspended.</summary>
    public bool IsTrusted(string deviceId)
    {
        lock (_gate)
        {
            return !_suspended && _devices.TryGetValue(deviceId, out var entry) && _time.GetUtcNow() < entry.ExpiresAt(_policy);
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

        Notify(failure);
        return devices;
    }

    /// <summary>
    /// Forgets one device. Check <see cref="RevocationResult.Persistence"/> before telling anyone the
    /// revocation succeeded: only <see cref="RevocationResult.IsDurable"/> results survive a restart.
    /// </summary>
    public RevocationResult Revoke(string deviceId)
    {
        RevocationResult result;
        lock (_gate)
        {
            if (_devices.Remove(deviceId, out var entry))
            {
                Remember(entry);
                result = PersistRevocation([entry.ToDevice(_policy)]);
            }
            else
            {
                result = new RevocationResult([], CurrentPersistence(), null);
            }
        }

        Notify(null);
        return result;
    }

    /// <summary>Forgets every device. See <see cref="Revoke"/> for what the result means.</summary>
    public RevocationResult RevokeAll()
    {
        RevocationResult result;
        lock (_gate)
        {
            IReadOnlyList<TrustedDevice> removed = [.. _devices.Values.Select(e => e.ToDevice(_policy))];
            foreach (var entry in _devices.Values)
            {
                Remember(entry);
            }

            _devices.Clear();
            result = PersistRevocation(removed);
        }

        Notify(null);
        return result;
    }

    /// <summary>
    /// While suspended, tries to save the current devices again (and, if the old store is still usable,
    /// to make it unusable). Returns true when trust is no longer suspended.
    /// </summary>
    public bool RetrySave()
    {
        lock (_gate)
        {
            if (!_suspended)
            {
                return true;
            }

            if (Save() is not null && _notDurable)
            {
                TryInvalidate(out _);
            }
        }

        Notify(null);
        return !IsSuspended;
    }

    /// <summary>Saves after a removal; on failure suspends trust and invalidates the old store. Call under the lock.</summary>
    /// <summary>Notes a revoked device for <see cref="WasRevoked"/>. Call under the lock.</summary>
    private void Remember(Entry entry)
    {
        _revoked.Enqueue((entry.DeviceId, entry.SecretHash));
        while (_revoked.Count > RevokedMemory)
        {
            _revoked.Dequeue();
        }
    }

    private RevocationResult PersistRevocation(IReadOnlyList<TrustedDevice> removed)
    {
        if (_store is null)
        {
            return new RevocationResult(removed, RevocationPersistence.InMemoryOnly, null);
        }

        var failure = Save();
        if (failure is null)
        {
            return new RevocationResult(removed, RevocationPersistence.Saved, null);
        }

        // Fail closed: nobody authenticates or pairs in this process until a save succeeds.
        _suspended = true;
        if (TryInvalidate(out var invalidateError))
        {
            return new RevocationResult(removed, RevocationPersistence.StoreInvalidated, failure);
        }

        return new RevocationResult(removed, RevocationPersistence.NotDurable, $"{failure}; making it unusable also failed: {invalidateError}");
    }

    private bool TryInvalidate(out string? error)
    {
        try
        {
            _store!.Invalidate();
            _notDurable = false;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notDurable = true;
            error = ex.Message;
            return false;
        }
    }

    private RevocationPersistence CurrentPersistence() =>
        _store is null ? RevocationPersistence.InMemoryOnly
        : _notDurable ? RevocationPersistence.NotDurable
        : _suspended ? RevocationPersistence.StoreInvalidated
        : RevocationPersistence.Saved;

    private bool RemoveExpired(DateTimeOffset now)
    {
        var expired = _devices.Where(p => now >= p.Value.ExpiresAt(_policy)).Select(p => p.Key).ToList();
        foreach (var id in expired)
        {
            _devices.Remove(id);
        }

        return expired.Count > 0;
    }

    /// <summary>
    /// Writes the securely paired devices to the store. Call under the lock; returns an error message or
    /// null. A successful save ends a suspension, since the store then holds exactly the current devices.
    /// </summary>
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

        if (_suspended)
        {
            _suspended = false;
            _notDurable = false;
            _resumed = true;
        }

        return null;
    }

    /// <summary>Raises the pending events outside the lock.</summary>
    private void Notify(string? failure)
    {
        bool resumed;
        lock (_gate)
        {
            resumed = _resumed;
            _resumed = false;
        }

        if (failure is not null)
        {
            StoreFailed?.Invoke(failure);
        }

        if (resumed)
        {
            Resumed?.Invoke();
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
