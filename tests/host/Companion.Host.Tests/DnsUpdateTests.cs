using System.Net;
using System.Text;
using Companion.Windows.Storage;

namespace Companion.Host.Tests;

/// <summary>
/// M1.0b automatic A-record updates: when the keeper calls the provider and when it must not, retries,
/// verification, and that the token never shows up. Fakes only: no test reaches dynv6 or real DNS.
/// </summary>
public sealed class DnsAddressKeeperTests
{
    private const string Host = "companion-example.dynv6.net";
    private static readonly IPAddress Pc = IPAddress.Parse("192.168.1.21");
    private static readonly IPAddress Old = IPAddress.Parse("192.168.1.20");

    private sealed class FakeProvider : IDnsProvider
    {
        public string ZoneName { get; set; } = Host;
        public IPAddress? IPv4 { get; set; } = Old;
        public Queue<Exception> Failures { get; } = new();
        public List<string> Calls { get; } = [];
        public bool IgnoreSet { get; set; }

        public string Name => "fake";

        public Task<DnsZone> GetZoneAsync(CancellationToken cancellationToken)
        {
            Calls.Add("get");
            return Failures.TryDequeue(out var failure) ? Task.FromException<DnsZone>(failure) : Task.FromResult(new DnsZone(ZoneName, IPv4));
        }

        public Task SetIPv4Async(IPAddress address, CancellationToken cancellationToken)
        {
            Calls.Add($"set {address}");
            if (!IgnoreSet)
            {
                IPv4 = address;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class Setup
    {
        public FakeProvider Provider { get; } = new();
        public List<IPAddress>? Resolves { get; set; } = [Old];
        public int Lookups { get; private set; }
        public bool Approved { get; set; } = true;
        public List<TimeSpan> Delays { get; } = [];
        public List<DnsSyncReport> Reports { get; } = [];

        /// <summary>The resolver follows the provider after this many lookups following a change (caches).</summary>
        public int LookupsUntilFresh { get; set; } = 1;

        public DnsAddressKeeper Keeper(IPAddress? address = null)
        {
            var keeper = new DnsAddressKeeper(Host, address ?? Pc, Provider, Resolve, () => Approved, Delay);
            keeper.Reported += Reports.Add;
            return keeper;
        }

        private int _sinceChange;

        private Task<IReadOnlyList<IPAddress>?> Resolve(string name, CancellationToken cancellationToken)
        {
            Assert.Equal(Host, name);
            Lookups++;
            if (Provider.IPv4 is { } current && current.Equals(Pc) && Resolves is not null && !Resolves.Contains(current) && ++_sinceChange >= LookupsUntilFresh)
            {
                Resolves = [current];
            }

            return Task.FromResult<IReadOnlyList<IPAddress>?>(Resolves?.ToArray());
        }

        private Task Delay(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delays.Add(delay);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_name_that_already_points_here_costs_no_API_call()
    {
        var setup = new Setup { Resolves = [Pc] };
        var report = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.InSync, report.Status);
        Assert.Empty(setup.Provider.Calls);
    }

    [Fact]
    public async Task An_out_of_date_record_gets_this_PCs_address_and_nothing_else()
    {
        var setup = new Setup { LookupsUntilFresh = 99 };
        var report = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.Updated, report.Status);
        Assert.Equal(["get", "set 192.168.1.21", "get"], setup.Provider.Calls);
        Assert.Contains("192.168.1.20 → 192.168.1.21", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_happens_unless_the_network_is_verified_as_approved()
    {
        var setup = new Setup { Approved = false };
        var report = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.Skipped, report.Status);
        Assert.Empty(setup.Provider.Calls);
        Assert.Equal(0, setup.Lookups);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.10.10")]
    public async Task A_public_or_non_LAN_address_is_never_sent(string address)
    {
        var setup = new Setup();
        var report = await setup.Keeper(IPAddress.Parse(address)).SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.Failed, report.Status);
        Assert.False(report.RetryLater);
        Assert.Empty(setup.Provider.Calls);
    }

    [Fact]
    public async Task Another_zone_is_never_changed()
    {
        var setup = new Setup();
        setup.Provider.ZoneName = "someone-else.dynv6.net";
        var report = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.Failed, report.Status);
        Assert.Equal(["get"], setup.Provider.Calls);
    }

    [Fact]
    public async Task When_the_provider_already_has_the_address_resolvers_are_left_to_catch_up()
    {
        var setup = new Setup();
        setup.Provider.IPv4 = Pc;
        setup.Resolves = [Old];
        setup.LookupsUntilFresh = 99;
        var keeper = setup.Keeper();
        Assert.Equal(DnsSyncStatus.Pending, (await keeper.SyncAsync(TestContext.Current.CancellationToken)).Status);
        Assert.Equal(DnsSyncStatus.Pending, (await keeper.SyncAsync(TestContext.Current.CancellationToken)).Status);
        Assert.Equal(["get"], setup.Provider.Calls); // The second check made no API call.
    }

    [Fact]
    public async Task A_rejected_token_stops_retrying_and_an_outage_retries()
    {
        var setup = new Setup();
        setup.Provider.Failures.Enqueue(new DnsProviderException("rejected (HTTP 401)", permanent: true));
        var rejected = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(DnsSyncStatus.Failed, rejected.Status);
        Assert.False(rejected.RetryLater);

        setup.Provider.Failures.Enqueue(new HttpRequestException("no route"));
        var offline = await setup.Keeper().SyncAsync(TestContext.Current.CancellationToken);
        Assert.True(offline.RetryLater);
        Assert.DoesNotContain("no route", offline.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_retries_with_backoff_then_verifies_that_phones_can_resolve_the_name()
    {
        var setup = new Setup { LookupsUntilFresh = 3 };
        setup.Provider.Failures.Enqueue(new DnsProviderException("unavailable (HTTP 503)", permanent: false));
        setup.Provider.Failures.Enqueue(new HttpRequestException("timeout"));
        using var stop = new CancellationTokenSource();
        var keeper = setup.Keeper();
        keeper.Reported += r =>
        {
            if (r.Message.Contains("now resolves", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keeper.RunAsync(null, stop.Token));

        Assert.Equal([DnsAddressKeeper.RetryDelays[0], DnsAddressKeeper.RetryDelays[1]], setup.Delays.Take(2));
        Assert.All(setup.Delays.Skip(2), d => Assert.Equal(DnsAddressKeeper.VerifyInterval, d));
        Assert.Equal(
            [DnsSyncStatus.Failed, DnsSyncStatus.Failed, DnsSyncStatus.Updated, DnsSyncStatus.InSync],
            setup.Reports.Select(r => r.Status));
        Assert.Single(setup.Provider.Calls, c => c.StartsWith("set", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_change_that_never_shows_up_in_DNS_is_reported_and_rechecked_later()
    {
        var setup = new Setup { LookupsUntilFresh = int.MaxValue };
        using var stop = new CancellationTokenSource();
        var keeper = setup.Keeper();
        keeper.Reported += r =>
        {
            if (r.Message.Contains("still resolves to", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keeper.RunAsync(null, stop.Token));
        var expectedPolls = (int)(DnsAddressKeeper.VerifyFor / DnsAddressKeeper.VerifyInterval);
        Assert.Equal(expectedPolls, setup.Delays.Count);
        // The resolver still returns the old address: a cache, not a filter.
        Assert.Equal(DnsSyncStatus.Failed, setup.Reports[^1].Status);
        Assert.Contains($"still resolves to {Old}, not {Pc}", setup.Reports[^1].Message, StringComparison.Ordinal);

        // The next check asks the provider again instead of trusting its own write.
        setup.Provider.Calls.Clear();
        await keeper.SyncAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["get"], setup.Provider.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_resolver_that_never_returns_an_address_is_reported_as_probably_filtering_private_addresses(bool lookupFails)
    {
        // M1.4: on the owner's second Wi-Fi the router's DNS returned nothing for the name while dynv6 had
        // the PC's address. Either a failed lookup or an empty answer looks like that.
        var setup = new Setup { Resolves = lookupFails ? null : [], LookupsUntilFresh = int.MaxValue };
        using var stop = new CancellationTokenSource();
        var keeper = setup.Keeper();
        keeper.Reported += r =>
        {
            if (r.Status == DnsSyncStatus.Filtered)
            {
                stop.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => keeper.RunAsync(null, stop.Token));

        Assert.Equal([DnsSyncStatus.Updated, DnsSyncStatus.Filtered], setup.Reports.Select(r => r.Status));
        var message = setup.Reports[^1].Message;
        Assert.Contains($"has {Pc} for {Host}", message, StringComparison.Ordinal);
        Assert.Contains("DNS rebinding protection", message, StringComparison.Ordinal);
        Assert.Contains("docs/connection-troubleshooting.md", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_trigger_after_the_network_returns_checks_again()
    {
        var setup = new Setup { Approved = false };
        using var stop = new CancellationTokenSource();
        var keeper = setup.Keeper();
        var run = keeper.RunAsync(null, stop.Token);
        await Eventually.TrueAsync(() => setup.Reports.Count == 1, "the first check");
        Assert.Equal(DnsSyncStatus.Skipped, setup.Reports[0].Status);

        setup.Approved = true;
        keeper.Trigger();
        keeper.Trigger(); // Collapses into one check.
        await Eventually.TrueAsync(() => setup.Reports.Any(r => r.Status == DnsSyncStatus.InSync), "the check after the trigger");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Single(setup.Provider.Calls, c => c.StartsWith("set", StringComparison.Ordinal));
    }
}

/// <summary>The dynv6 client against a fake HTTP handler: exact requests, error mapping, no token leaks.</summary>
public sealed class Dynv6ProviderTests
{
    private const string Token = "TOKEN-CANARY-7f3a9c";
    private const string Zone = "companion-example.dynv6.net";

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? Auth, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private const string ZoneJson = "{\"name\":\"companion-example.dynv6.net\",\"ipv4address\":\"192.168.1.20\",\"ipv6prefix\":\"\",\"id\":7654321}";

    [Fact]
    public async Task Reads_the_zone_by_name_and_patches_only_its_IPv4_address_over_HTTPS()
    {
        var handler = new FakeHandler(r => r.Method == HttpMethod.Get ? Json(ZoneJson) : Json("{}"));
        using var http = new HttpClient(handler);
        var provider = new Dynv6Provider(http, Zone, Token);

        var zone = await provider.GetZoneAsync(TestContext.Current.CancellationToken);
        await provider.SetIPv4Async(IPAddress.Parse("192.168.1.21"), TestContext.Current.CancellationToken);

        Assert.Equal(new DnsZone(Zone, IPAddress.Parse("192.168.1.20")), zone);
        Assert.Equal("https://dynv6.com/api/v2/zones/by-name/companion-example.dynv6.net", handler.Requests[0].Uri.ToString());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal("https://dynv6.com/api/v2/zones/7654321", handler.Requests[1].Uri.ToString());
        Assert.Equal("{\"ipv4address\":\"192.168.1.21\"}", handler.Requests[1].Body);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal($"Bearer {Token}", r.Auth);
            Assert.Equal("https", r.Uri.Scheme);
            Assert.DoesNotContain(Token, r.Uri.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Never_writes_an_IPv6_address()
    {
        using var http = new HttpClient(new FakeHandler(_ => Json(ZoneJson)));
        var provider = new Dynv6Provider(http, Zone, Token);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.SetIPv4Async(IPAddress.IPv6Loopback, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Errors_carry_a_status_code_never_the_token_or_the_response(HttpStatusCode code, bool permanent)
    {
        using var http = new HttpClient(new FakeHandler(_ => Json($"{{\"error\":\"bad token {Token}\"}}", code)));
        var provider = new Dynv6Provider(http, Zone, Token);
        var error = await Assert.ThrowsAsync<DnsProviderException>(() => provider.GetZoneAsync(TestContext.Current.CancellationToken));
        Assert.Equal(permanent, error.Permanent);
        Assert.Contains(((int)code).ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, provider.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keeper_reports_never_contain_the_token()
    {
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.InternalServerError })
        {
            using var http = new HttpClient(new FakeHandler(_ => Json($"{{\"error\":\"{Token}\"}}", code)));
            var keeper = new DnsAddressKeeper(Zone, IPAddress.Parse("192.168.1.21"), new Dynv6Provider(http, Zone, Token),
                (_, _) => Task.FromResult<IReadOnlyList<IPAddress>?>(null), () => true, (_, _) => Task.CompletedTask);
            var report = await keeper.SyncAsync(TestContext.Current.CancellationToken);
            Assert.Equal(DnsSyncStatus.Failed, report.Status);
            Assert.DoesNotContain(Token, report.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_unexpected_answer_is_a_retryable_failure()
    {
        using var http = new HttpClient(new FakeHandler(_ => Json("not json")));
        var keeper = new DnsAddressKeeper(Zone, IPAddress.Parse("192.168.1.21"), new Dynv6Provider(http, Zone, Token),
            (_, _) => Task.FromResult<IReadOnlyList<IPAddress>?>(null), () => true, (_, _) => Task.CompletedTask);
        var report = await keeper.SyncAsync(TestContext.Current.CancellationToken);
        Assert.True(report.RetryLater);
    }
}

/// <summary>The token file written by Save-Dynv6Token.ps1 (PowerShell secure string, DPAPI for this user).</summary>
public sealed class PowerShellSecretFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("companion-secret-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Reads_what_ConvertFrom_SecureString_writes()
    {
        var path = Path.Combine(_directory, "token.dpapi");
        File.WriteAllText(path, PowerShellSecretFile.Encode("secret-token-value") + "\r\n");
        var read = PowerShellSecretFile.Read(path);
        Assert.Equal("secret-token-value", read.Secret);
        Assert.Null(read.Problem);
        Assert.DoesNotContain("secret-token-value", read.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_never_quote_the_file()
    {
        var missing = PowerShellSecretFile.Read(Path.Combine(_directory, "missing.dpapi"));
        Assert.Null(missing.Secret);
        Assert.Contains("does not exist", missing.Problem, StringComparison.Ordinal);

        var path = Path.Combine(_directory, "plain.dpapi");
        File.WriteAllText(path, "plaintext-token-xyz");
        var plain = PowerShellSecretFile.Read(path);
        Assert.Null(plain.Secret);
        Assert.DoesNotContain("plaintext-token-xyz", plain.Problem, StringComparison.Ordinal);

        File.WriteAllText(path, "00112233445566778899");
        var garbled = PowerShellSecretFile.Read(path);
        Assert.Null(garbled.Secret);
        Assert.Contains("could not be decrypted", garbled.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_can_turn_updates_off()
    {
        Assert.True(HostCommandLine.TryParse(["--insecure-dev-http", "--no-dns-update"], out var parsed, out _));
        Assert.True(parsed.NoDnsUpdate);
        Assert.True(HostCommandLine.TryParse(["--insecure-dev-http"], out var plain, out _));
        Assert.False(plain.NoDnsUpdate);
    }
}
