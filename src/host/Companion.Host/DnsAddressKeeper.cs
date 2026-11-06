using System.Net;
using Companion.Core.Networking;

namespace Companion.Host;

/// <summary>The provider's view of the zone: its name and its single A record. Nothing else is read or written.</summary>
internal sealed record DnsZone(string Name, IPAddress? IPv4);

/// <summary>A DNS provider that can point the hostname's A record at this PC (dynv6 today).</summary>
internal interface IDnsProvider
{
    /// <summary>Shown in reports, e.g. "dynv6".</summary>
    string Name { get; }

    Task<DnsZone> GetZoneAsync(CancellationToken cancellationToken);

    /// <summary>Sets the zone's IPv4 address (its A record) and nothing else: no IPv6, no other records.</summary>
    Task SetIPv4Async(IPAddress address, CancellationToken cancellationToken);
}

/// <summary>
/// A provider error. <see cref="Permanent"/>: retrying cannot help (rejected token, unknown zone).
/// The message carries status codes only, never the token or a response body.
/// </summary>
internal sealed class DnsProviderException(string message, bool permanent) : Exception(message)
{
    public bool Permanent { get; } = permanent;
}

internal enum DnsSyncStatus
{
    /// <summary>The name already resolves to this PC: nothing was sent to the provider.</summary>
    InSync,

    /// <summary>The A record was changed to this PC's address.</summary>
    Updated,

    /// <summary>The provider already has this PC's address; resolvers are still catching up.</summary>
    Pending,

    /// <summary>Nothing was done: the network isn't verified as approved.</summary>
    Skipped,

    /// <summary>
    /// The provider has this PC's address, but this PC's resolver keeps returning no address for the name:
    /// the network's DNS most likely drops private answers (DNS rebinding protection, M1.4). Phones that
    /// use the same DNS can't find the PC. A hint, not a certainty: the PC and the phone may use different DNS.
    /// </summary>
    Filtered,

    Failed,
}

internal sealed record DnsSyncReport(DnsSyncStatus Status, string Message, bool RetryLater = false);

/// <summary>
/// Keeps the HTTPS hostname's A record pointing at this PC's private LAN address (M1.0b, personal
/// phase). Safe by construction:
/// <list type="bullet">
/// <item>It acts only while LAN access is open, that is, while the listening address is still on its
/// adapter and Windows identifies the network as one the owner approved. Otherwise it does nothing.</item>
/// <item>Only a private (RFC 1918) IPv4 address is ever sent, and only as the zone's A record.</item>
/// <item>No API call when the name already resolves to this PC, or when the provider already has the
/// address; one GET and one PATCH (plus a GET to check) when it doesn't.</item>
/// <item>Transient failures retry with backoff; a rejected token or unknown zone stops until restart.</item>
/// </list>
/// The listener is bound to the address the host started with, so a new DHCP address closes LAN access
/// (<see cref="LanAccessMonitor"/>) and needs a restart, which then updates the record.
/// </summary>
internal sealed class DnsAddressKeeper
{
    internal static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10)];

    internal static readonly TimeSpan VerifyInterval = TimeSpan.FromSeconds(10);

    /// <summary>dynv6 uses a 60 s TTL; three minutes covers resolvers that hold an answer a little longer.</summary>
    internal static readonly TimeSpan VerifyFor = TimeSpan.FromMinutes(3);

    private readonly string _hostName;
    private readonly IPAddress _address;
    private readonly IDnsProvider _provider;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>?>> _resolve;
    private readonly Func<bool> _networkVerified;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _trigger = new(0, 1);
    private readonly SemaphoreSlim _busy = new(1, 1);
    private bool _setByUs;

    /// <param name="resolve">The system resolver: the name's IPv4 addresses, or null when the lookup fails.</param>
    /// <param name="networkVerified">True while LAN access is open (address bound, approved network).</param>
    public DnsAddressKeeper(
        string hostName,
        IPAddress address,
        IDnsProvider provider,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>?>> resolve,
        Func<bool> networkVerified,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _hostName = hostName;
        _address = address;
        _provider = provider;
        _resolve = resolve;
        _networkVerified = networkVerified;
        _delay = delay;
    }

    /// <summary>Raised for every outcome worth telling the owner, in order.</summary>
    public event Action<DnsSyncReport>? Reported;

    /// <summary>Asks for a check soon (LAN access reopened). Several requests collapse into one.</summary>
    public void Trigger()
    {
        try
        {
            _trigger.Release();
        }
        catch (SemaphoreFullException)
        {
            // A check is already pending.
        }
    }

    /// <summary>
    /// Checks (or continues from <paramref name="first"/>, a check already made and reported), retries
    /// with backoff while that can help, then waits for <see cref="Trigger"/>. Ends when cancelled.
    /// </summary>
    public async Task RunAsync(DnsSyncReport? first, CancellationToken cancellationToken)
    {
        var attempt = 0;
        var report = first;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (report is null)
            {
                report = await SyncAsync(cancellationToken).ConfigureAwait(false);
                Reported?.Invoke(report);
            }

            if (report.Status is DnsSyncStatus.Updated or DnsSyncStatus.Pending)
            {
                await VerifyAsync(cancellationToken).ConfigureAwait(false);
            }

            var retry = report.RetryLater;
            report = null;
            if (retry)
            {
                await _delay(RetryDelays[Math.Min(attempt++, RetryDelays.Length - 1)], cancellationToken).ConfigureAwait(false);
                continue;
            }

            attempt = 0;
            await _trigger.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One check, and an update when needed. Never throws for provider or network errors.</summary>
    public async Task<DnsSyncReport> SyncAsync(CancellationToken cancellationToken)
    {
        await _busy.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SyncOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task<DnsSyncReport> SyncOnceAsync(CancellationToken cancellationToken)
    {
        if (!_networkVerified())
        {
            return new(DnsSyncStatus.Skipped, $"not updating {_hostName}: this PC isn't verified on an approved network");
        }

        if (!LanAddressing.IsPrivateIPv4(_address))
        {
            return new(DnsSyncStatus.Failed, $"not updating {_hostName}: {_address} is not a private LAN address");
        }

        var resolved = await _resolve(_hostName, cancellationToken).ConfigureAwait(false);
        if (resolved is not null && resolved.Contains(_address))
        {
            return new(DnsSyncStatus.InSync, $"{_hostName} points to this PC ({_address})");
        }

        if (_setByUs)
        {
            return new(DnsSyncStatus.Pending, $"{_provider.Name} already has {_address} for {_hostName}; waiting for DNS caches");
        }

        try
        {
            var zone = await _provider.GetZoneAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(zone.Name, _hostName, StringComparison.OrdinalIgnoreCase))
            {
                return new(DnsSyncStatus.Failed, $"not updating: the {_provider.Name} zone is {zone.Name}, not {_hostName}");
            }

            if (_address.Equals(zone.IPv4))
            {
                _setByUs = true;
                return new(DnsSyncStatus.Pending, $"{_provider.Name} already has {_address} for {_hostName}; waiting for DNS caches");
            }

            await _provider.SetIPv4Async(_address, cancellationToken).ConfigureAwait(false);
            var check = await _provider.GetZoneAsync(cancellationToken).ConfigureAwait(false);
            if (!_address.Equals(check.IPv4))
            {
                return new(DnsSyncStatus.Failed, $"{_provider.Name} did not keep the new address for {_hostName}; retrying later", RetryLater: true);
            }

            _setByUs = true;
            var before = zone.IPv4?.ToString() ?? "no address";
            return new(DnsSyncStatus.Updated, $"updated {_hostName} on {_provider.Name}: {before} → {_address} (this PC)");
        }
        catch (DnsProviderException ex)
        {
            return ex.Permanent
                ? new(DnsSyncStatus.Failed, $"could not update {_hostName}: {ex.Message}. Not retrying; see docs/s1-https.md")
                : new(DnsSyncStatus.Failed, $"could not update {_hostName}: {ex.Message}; retrying later", RetryLater: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException
                                   && !cancellationToken.IsCancellationRequested)
        {
            return new(DnsSyncStatus.Failed, $"could not reach {_provider.Name} to update {_hostName}; retrying later", RetryLater: true);
        }
    }

    /// <summary>After a change, waits until the system resolver returns this PC's address, and says so.</summary>
    private async Task VerifyAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<IPAddress>? resolved = null;
        for (var waited = TimeSpan.Zero; waited < VerifyFor; waited += VerifyInterval)
        {
            await _delay(VerifyInterval, cancellationToken).ConfigureAwait(false);
            resolved = await _resolve(_hostName, cancellationToken).ConfigureAwait(false);
            if (resolved is not null && resolved.Contains(_address))
            {
                Reported?.Invoke(new(DnsSyncStatus.InSync, $"{_hostName} now resolves to this PC ({_address}): phones can connect"));
                return;
            }
        }

        // Let the next check ask the provider again rather than trust our own write.
        _setByUs = false;
        Reported?.Invoke(Unresolved(resolved));
    }

    /// <summary>
    /// What to tell the owner when the provider has this PC's address but the resolver still doesn't
    /// return it. No address at all, minutes after the change, is what a resolver that drops private
    /// answers looks like (the owner's second Wi-Fi, M1.4: the router's DNS returned nothing, 1.1.1.1
    /// the right address). Another address is a cache still holding the old one.
    /// </summary>
    internal DnsSyncReport Unresolved(IReadOnlyList<IPAddress>? resolved)
    {
        var minutes = $"{VerifyFor.TotalMinutes:F0} minutes";
        if (resolved is null || resolved.Count == 0)
        {
            return new(DnsSyncStatus.Filtered,
                $"{_provider.Name} has {_address} for {_hostName}, but this network's DNS still returns no address for it after {minutes}. " +
                "It probably blocks private addresses (\"DNS rebinding protection\"), so phones that use it can't find this PC. " +
                "Allow the name in the router, or set the phone's DNS for this Wi-Fi to a public resolver: see docs/connection-troubleshooting.md");
        }

        var seen = string.Join(", ", resolved);
        return new(DnsSyncStatus.Failed, $"{_hostName} still resolves to {seen}, not {_address}, after {minutes} (a DNS cache holding the old address)");
    }
}
