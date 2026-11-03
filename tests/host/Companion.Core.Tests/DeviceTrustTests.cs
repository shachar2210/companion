using System.Security.Cryptography;
using System.Text;
using Companion.Core.Pairing;

namespace Companion.Core.Tests;

public sealed class DeviceRegistryTests
{
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void Only_the_issued_secret_authenticates_the_device()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Development);
        var credential = devices.TryAdd("iPhone", pairedSecurely: false)!;

        Assert.Equal(credential.Device, devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        Assert.Null(devices.Authenticate(credential.Device.DeviceId, credential.Secret + "x"));
        Assert.Null(devices.Authenticate("unknown-device-id-0000", credential.Secret));
        Assert.True(credential.Secret.Length >= 43, "secrets carry 256 bits");
    }

    [Fact]
    public void Development_trust_expires_12_hours_after_pairing_even_when_used()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Development);
        var credential = devices.TryAdd("iPhone", pairedSecurely: false)!;

        _time.Advance(TimeSpan.FromHours(11));
        Assert.NotNull(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Null(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        Assert.Empty(devices.List());
    }

    [Fact]
    public void Persistent_trust_expires_90_days_after_the_last_use()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, new MemoryDeviceStore());
        var credential = devices.TryAdd("iPhone", pairedSecurely: true)!;

        _time.Advance(TimeSpan.FromDays(89));
        Assert.NotNull(devices.Authenticate(credential.Device.DeviceId, credential.Secret)); // Used: the 90 days restart.
        _time.Advance(TimeSpan.FromDays(89));
        Assert.True(devices.IsTrusted(credential.Device.DeviceId));
        _time.Advance(TimeSpan.FromDays(1));

        Assert.False(devices.IsTrusted(credential.Device.DeviceId));
        Assert.Null(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
    }

    [Fact]
    public void A_full_registry_refuses_a_new_device_and_evicts_nobody()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent with { Capacity = 2 }, new MemoryDeviceStore());
        var first = devices.TryAdd("one", pairedSecurely: true)!;
        var second = devices.TryAdd("two", pairedSecurely: true)!;

        Assert.Null(devices.TryAdd("three", pairedSecurely: true));

        Assert.True(devices.IsTrusted(first.Device.DeviceId));
        Assert.True(devices.IsTrusted(second.Device.DeviceId));
        Assert.Equal(2, devices.Count);
    }

    [Fact]
    public void Expired_devices_free_their_slot()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent with { Capacity = 1 }, new MemoryDeviceStore());
        devices.TryAdd("old", pairedSecurely: true);
        _time.Advance(TimeSpan.FromDays(90));

        Assert.NotNull(devices.TryAdd("new", pairedSecurely: true));
    }

    [Fact]
    public void Revoking_one_device_keeps_the_others()
    {
        var store = new MemoryDeviceStore();
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);
        var keep = devices.TryAdd("keep", pairedSecurely: true)!;
        var drop = devices.TryAdd("drop", pairedSecurely: true)!;

        Assert.Equal("drop", devices.Revoke(drop.Device.DeviceId)?.Name);
        Assert.Null(devices.Revoke(drop.Device.DeviceId));

        Assert.Null(devices.Authenticate(drop.Device.DeviceId, drop.Secret));
        Assert.NotNull(devices.Authenticate(keep.Device.DeviceId, keep.Secret));
        Assert.Equal([keep.Device.DeviceId], store.Load().Devices.Select(d => d.DeviceId));
    }

    [Fact]
    public void RevokeAll_forgets_every_device_and_empties_the_store()
    {
        var store = new MemoryDeviceStore();
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);
        var credential = devices.TryAdd("iPhone", pairedSecurely: true)!;

        Assert.Equal(1, devices.RevokeAll());
        Assert.Null(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        Assert.Empty(store.Load().Devices);
    }

    [Fact]
    public void Securely_paired_devices_survive_a_restart()
    {
        var store = new MemoryDeviceStore();
        var credential = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store).TryAdd("iPhone", pairedSecurely: true)!;
        _time.Advance(TimeSpan.FromHours(1));

        var restarted = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);

        Assert.Null(restarted.LoadProblem);
        var device = restarted.Authenticate(credential.Device.DeviceId, credential.Secret);
        Assert.NotNull(device);
        Assert.Equal("iPhone", device.Name);
        Assert.True(device.PairedSecurely);
    }

    [Fact]
    public void Devices_paired_without_TLS_are_never_stored()
    {
        var store = new MemoryDeviceStore();
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);
        var insecure = devices.TryAdd("over HTTP", pairedSecurely: false)!;
        devices.TryAdd("over HTTPS", pairedSecurely: true);

        Assert.Equal(["over HTTPS"], store.Load().Devices.Select(d => d.Name));
        Assert.Null(new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store).Authenticate(insecure.Device.DeviceId, insecure.Secret));
    }

    [Fact]
    public void The_store_keeps_only_a_hash_of_the_secret()
    {
        var store = new MemoryDeviceStore();
        var credential = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store).TryAdd("iPhone", pairedSecurely: true)!;

        var stored = Assert.Single(store.Load().Devices);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(credential.Secret)), stored.SecretHash);
        Assert.DoesNotContain(credential.Secret, Encoding.UTF8.GetString(DeviceStoreFormat.Serialize(store.Load().Devices)));
        Assert.DoesNotContain(credential.Secret, credential.ToString());
    }

    [Fact]
    public void Last_use_is_saved_at_most_every_12_hours()
    {
        var store = new MemoryDeviceStore();
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);
        var credential = devices.TryAdd("iPhone", pairedSecurely: true)!;
        var saves = store.SaveCount;

        for (var i = 0; i < 20; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(30));
            Assert.NotNull(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
        }

        Assert.Equal(saves, store.SaveCount); // 10 hours of reconnects: no writes.
        _time.Advance(TimeSpan.FromHours(2));
        devices.Authenticate(credential.Device.DeviceId, credential.Secret);
        Assert.Equal(saves + 1, store.SaveCount);
        Assert.Equal(_time.GetUtcNow(), Assert.Single(store.Load().Devices).LastSeenAt);
    }

    [Fact]
    public void Expired_devices_are_dropped_from_the_store_at_startup()
    {
        var store = new MemoryDeviceStore();
        new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store).TryAdd("iPhone", pairedSecurely: true);
        _time.Advance(TimeSpan.FromDays(91));

        var restarted = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);

        Assert.Empty(restarted.List());
        Assert.Empty(store.Load().Devices);
    }

    [Fact]
    public void A_failed_save_is_reported_but_the_revocation_still_holds_for_this_run()
    {
        var store = new MemoryDeviceStore();
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, store);
        var credential = devices.TryAdd("iPhone", pairedSecurely: true)!;
        var failures = new List<string>();
        devices.StoreFailed += failures.Add;
        store.FailSaves = true;

        devices.Revoke(credential.Device.DeviceId);

        Assert.Contains("could not save", Assert.Single(failures));
        Assert.Null(devices.Authenticate(credential.Device.DeviceId, credential.Secret));
    }

    [Fact]
    public void An_unreadable_store_trusts_nobody()
    {
        var devices = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent, new BrokenStore());

        Assert.Equal("damaged", devices.LoadProblem);
        Assert.Empty(devices.List());
    }

    [Fact]
    public void A_store_with_more_devices_than_allowed_trusts_nobody()
    {
        var store = new MemoryDeviceStore();
        var full = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent with { Capacity = 3 }, store);
        for (var i = 0; i < 3; i++)
        {
            full.TryAdd($"phone {i}", pairedSecurely: true);
        }

        var smaller = new DeviceRegistry(_time, DeviceTrustPolicy.Persistent with { Capacity = 2 }, store);

        Assert.NotNull(smaller.LoadProblem);
        Assert.Empty(smaller.List());
    }

    private sealed class BrokenStore : IDeviceStore
    {
        public string Location => "broken";

        public DeviceStoreContents Load() => DeviceStoreContents.Failed("damaged");

        public void Save(IReadOnlyList<StoredDevice> devices) => throw new IOException("broken");
    }
}

public sealed class DeviceStoreFormatTests
{
    private static readonly DateTimeOffset Paired = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private static StoredDevice Device(string id = "Xk2pQ7vN0aLm4RtY8sWc1g", string name = "Dana’s iPhone") =>
        new(id, name, SHA256.HashData("secret"u8), Paired, Paired.AddDays(1));

    [Fact]
    public void Round_trips_devices()
    {
        var device = Device();

        var loaded = DeviceStoreFormat.Deserialize(DeviceStoreFormat.Serialize([device]));

        Assert.Null(loaded.Problem);
        var single = Assert.Single(loaded.Devices);
        Assert.Equal((device.DeviceId, device.Name, device.PairedAt, device.LastSeenAt), (single.DeviceId, single.Name, single.PairedAt, single.LastSeenAt));
        Assert.Equal(device.SecretHash, single.SecretHash);
    }

    public static TheoryData<string> InvalidFiles => new()
    {
        "not json",
        "[]",
        """{"format":2,"devices":[]}""",
        """{"format":1}""",
        """{"format":1,"devices":[null]}""",
        """{"format":1,"devices":[{"id":"short","name":"x","secretHash":"47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU","pairedAt":"2026-11-03T10:00:00+00:00","lastSeenAt":"2026-11-03T10:00:00+00:00"}]}""",
        """{"format":1,"devices":[{"id":"Xk2pQ7vN0aLm4RtY8sWc1g","name":"bad\u001b[2J","secretHash":"47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU","pairedAt":"2026-11-03T10:00:00+00:00","lastSeenAt":"2026-11-03T10:00:00+00:00"}]}""",
        """{"format":1,"devices":[{"id":"Xk2pQ7vN0aLm4RtY8sWc1g","name":"x","secretHash":"AAAA","pairedAt":"2026-11-03T10:00:00+00:00","lastSeenAt":"2026-11-03T10:00:00+00:00"}]}""",
        """{"format":1,"devices":[{"id":"Xk2pQ7vN0aLm4RtY8sWc1g","name":"x","secretHash":"47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU","pairedAt":"2026-11-03T10:00:00+00:00","lastSeenAt":"2026-11-01T10:00:00+00:00"}]}""",
        """{"format":1,"devices":[{"id":"Xk2pQ7vN0aLm4RtY8sWc1g","name":"x","pairedAt":"2026-11-03T10:00:00+00:00","lastSeenAt":"2026-11-03T10:00:00+00:00"}]}""",
    };

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Rejects_the_whole_file_on_any_invalid_entry(string json)
    {
        var loaded = DeviceStoreFormat.Deserialize(Encoding.UTF8.GetBytes(json));

        Assert.NotNull(loaded.Problem);
        Assert.Empty(loaded.Devices);
    }

    [Fact]
    public void Rejects_duplicate_device_ids()
    {
        var loaded = DeviceStoreFormat.Deserialize(DeviceStoreFormat.Serialize([Device(), Device(name: "copy")]));

        Assert.NotNull(loaded.Problem);
        Assert.Empty(loaded.Devices);
    }

    [Fact]
    public void Stored_devices_redact_the_hash_from_ToString()
    {
        var device = Device();

        Assert.DoesNotContain(Convert.ToHexString(device.SecretHash), device.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SecretHash", device.ToString());
    }
}
