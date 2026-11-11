using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host.Https;

namespace Companion.Host.Tests;

/// <summary>
/// A pretend Let's Encrypt (RFC 8555) and dynv6 behind one HTTP handler (M1.7). The CA checks what a real one
/// checks: ES256 signatures, single-use nonces, the signed URL, the account (jwk or kid), the DNS-01 key
/// authorization, and the CSR's name. Nothing reaches the internet; no real DNS changes and no real certificates.
/// </summary>
internal sealed class FakeAcmeAndDynv6 : HttpMessageHandler
{
    public const string Token = "dynv6-test-token-0123456789";
    public const string Zone = "pc-test0000ab.dynv6.net";
    private const string Ca = "https://acme.test";

    private readonly HashSet<string> _nonces = [];
    private readonly X509Certificate2 _issuer;
    private int _nonce;
    private ECDsa? _accountKey;
    private string? _orderName;
    private bool _challengeAnswered;
    private long _nextRecord = 100;

    public FakeAcmeAndDynv6()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Fake Test CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        _issuer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public static Uri Directory => new($"{Ca}/directory");

    public List<string> Log { get; } = [];

    /// <summary>dynv6's TXT records for the zone, by id (the proof only ever lives here during an attempt).</summary>
    public Dictionary<long, string> TxtRecords { get; } = [];

    public List<string> Dynv6Bodies { get; } = [];

    public int Accounts { get; private set; }

    public string? Replaces { get; private set; }

    public TimeSpan IssuedLifetime { get; set; } = TimeSpan.FromDays(90);

    public bool RateLimitOrders { get; set; }

    public bool FailValidation { get; set; }

    public bool BadNonceOnce { get; set; }

    public bool RejectToken { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Log.Add($"{request.Method} {uri.Host}{uri.AbsolutePath}");
        Assert.DoesNotContain(Token, uri.AbsoluteUri, StringComparison.Ordinal); // Never in a URL.
        return uri.Host switch
        {
            "dynv6.com" => await Dynv6Async(request, uri, cancellationToken),
            "acme.test" => await AcmeAsync(request, uri, cancellationToken),
            _ => throw new InvalidOperationException($"unexpected host {uri.Host}"),
        };
    }

    // ---- dynv6

    private async Task<HttpResponseMessage> Dynv6Async(HttpRequestMessage request, Uri uri, CancellationToken cancellationToken)
    {
        if (RejectToken || request.Headers.Authorization?.ToString() != $"Bearer {Token}")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        if (body is not null)
        {
            Dynv6Bodies.Add(body);
        }

        var path = uri.AbsolutePath["/api/v2/".Length..];
        switch (request.Method.Method, path)
        {
            case ("GET", "zones"):
                return Json($"[{{\"id\":7,\"name\":\"{Zone}\",\"ipv4address\":\"\"}}]");
            case ("POST", "zones"):
                var name = JsonNode.Parse(body!)!["name"]!.GetValue<string>();
                return Json($"{{\"id\":8,\"name\":\"{name}\"}}");
            case ("GET", "zones/7/records"):
                return Json("[" + string.Join(",", TxtRecords.Select(r => $"{{\"id\":{r.Key},\"type\":\"TXT\",\"name\":\"_acme-challenge\",\"data\":\"{r.Value}\"}}")) + "]");
            case ("POST", "zones/7/records"):
                var record = JsonNode.Parse(body!)!;
                Assert.Equal("TXT", record["type"]!.GetValue<string>());
                Assert.Equal("_acme-challenge", record["name"]!.GetValue<string>());
                var id = _nextRecord++;
                TxtRecords[id] = record["data"]!.GetValue<string>();
                return Json($"{{\"id\":{id},\"zoneID\":7,\"type\":\"TXT\",\"name\":\"_acme-challenge\",\"data\":\"{TxtRecords[id]}\"}}");
            default:
                if (request.Method == HttpMethod.Delete && path.StartsWith("zones/7/records/", StringComparison.Ordinal))
                {
                    return TxtRecords.Remove(long.Parse(path["zones/7/records/".Length..], System.Globalization.CultureInfo.InvariantCulture))
                        ? new HttpResponseMessage(HttpStatusCode.NoContent)
                        : new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    // ---- The CA

    private async Task<HttpResponseMessage> AcmeAsync(HttpRequestMessage request, Uri uri, CancellationToken cancellationToken)
    {
        var path = uri.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/directory")
        {
            return Json($$$"""{"newNonce":"{{{Ca}}}/nonce","newAccount":"{{{Ca}}}/account","newOrder":"{{{Ca}}}/order","renewalInfo":"{{{Ca}}}/ari","meta":{"termsOfService":"{{{Ca}}}/terms"}}""");
        }

        if (request.Method == HttpMethod.Head && path == "/nonce")
        {
            return WithNonce(new HttpResponseMessage(HttpStatusCode.OK));
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/ari/", StringComparison.Ordinal))
        {
            return Json("""{"suggestedWindow":{"start":"2099-01-01T00:00:00Z","end":"2099-01-02T00:00:00Z"}}""");
        }

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("application/jose+json", request.Content!.Headers.ContentType!.MediaType);
        var jws = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!;
        var header = JsonNode.Parse(Base64Url.DecodeFromChars(jws["protected"]!.GetValue<string>()))!;
        var payloadText = jws["payload"]!.GetValue<string>();
        var payload = payloadText.Length == 0 ? null : JsonNode.Parse(Base64Url.DecodeFromChars(payloadText));

        Assert.Equal("ES256", header["alg"]!.GetValue<string>());
        Assert.Equal(uri.AbsoluteUri, header["url"]!.GetValue<string>());
        if (BadNonceOnce)
        {
            BadNonceOnce = false;
            return Problem(HttpStatusCode.BadRequest, "badNonce", "JWS has an invalid anti-replay nonce");
        }

        Assert.True(_nonces.Remove(header["nonce"]!.GetValue<string>()), "each nonce is used once");
        ECDsa key;
        if (path == "/account")
        {
            Assert.Null(header["kid"]);
            var jwk = header["jwk"]!;
            key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Base64Url.DecodeFromChars(jwk["x"]!.GetValue<string>()), Y = Base64Url.DecodeFromChars(jwk["y"]!.GetValue<string>()) },
            });
        }
        else
        {
            Assert.Null(header["jwk"]);
            Assert.Equal($"{Ca}/acct/1", header["kid"]!.GetValue<string>());
            key = _accountKey!;
        }

        var signed = Encoding.ASCII.GetBytes($"{jws["protected"]!.GetValue<string>()}.{payloadText}");
        Assert.True(key.VerifyData(signed, Base64Url.DecodeFromChars(jws["signature"]!.GetValue<string>()), HashAlgorithmName.SHA256), "valid ES256 signature");

        switch (path)
        {
            case "/account":
                Assert.True(payload!["termsOfServiceAgreed"]!.GetValue<bool>());
                Assert.Null(payload["contact"]); // No email or other contact is sent.
                if (_accountKey is null)
                {
                    _accountKey = key;
                    Accounts++;
                }

                return Created(Json("""{"status":"valid"}"""), $"{Ca}/acct/1");
            case "/order":
                if (RateLimitOrders)
                {
                    var limited = Problem((HttpStatusCode)429, "rateLimited", "too many certificates already issued");
                    limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(5));
                    return limited;
                }

                _orderName = payload!["identifiers"]![0]!["value"]!.GetValue<string>();
                Replaces = payload["replaces"]?.GetValue<string>();
                _challengeAnswered = false;
                return Created(Json(Order("pending")), $"{Ca}/order/1");
            case "/authz/1":
                var status = !_challengeAnswered ? "pending" : FailValidation || !ProofPublished() ? "invalid" : "valid";
                var error = status == "invalid" ? ",\"error\":{\"detail\":\"No TXT record found at _acme-challenge\"}" : string.Empty;
                return Json($$$"""{"status":"{{{status}}}","identifier":{"type":"dns","value":"{{{_orderName}}}"},"challenges":[{"type":"http-01","url":"{{{Ca}}}/chall/0","token":"x","status":"pending"},{"type":"dns-01","url":"{{{Ca}}}/chall/1","token":"tok-123","status":"{{{status}}}"{{{error}}}}]}""");
            case "/chall/1":
                _challengeAnswered = true;
                return Json("""{"status":"processing"}""");
            case "/order/1/finalize":
                var csr = CertificateRequest.LoadSigningRequest(Base64Url.DecodeFromChars(payload!["csr"]!.GetValue<string>()), HashAlgorithmName.SHA256, CertificateRequestLoadOptions.UnsafeLoadCertificateExtensions);
                var san = csr.CertificateExtensions.OfType<X509SubjectAlternativeNameExtension>().Single();
                Assert.Equal(new[] { _orderName! }, san.EnumerateDnsNames());
                csr.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
                csr.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(_issuer, true, false));
                using (var leaf = csr.Create(_issuer, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(-5) + IssuedLifetime, RandomNumberGenerator.GetBytes(12)))
                {
                    IssuedPem = leaf.ExportCertificatePem() + "\n" + _issuer.ExportCertificatePem() + "\n";
                }

                return Json(Order("valid", certificate: true));
            case "/order/1":
                return Json(Order("valid", certificate: true));
            case "/cert/1":
                Assert.Contains("application/pem-certificate-chain", request.Headers.Accept.ToString(), StringComparison.Ordinal);
                return WithNonce(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(IssuedPem!) });
            default:
                return Problem(HttpStatusCode.NotFound, "malformed", "no such resource");
        }
    }

    public string? IssuedPem { get; private set; }

    /// <summary>The CA's view of the proof: the TXT value it expects for the account's key is published.</summary>
    private bool ProofPublished()
    {
        var thumbprint = AcmeClient.JwkThumbprint(_accountKey!);
        var expected = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes($"tok-123.{thumbprint}")));
        return TxtRecords.ContainsValue(expected);
    }

    public bool TxtVisible(string value) => TxtRecords.ContainsValue(value);

    private string Order(string status, bool certificate = false) =>
        $$$"""{"status":"{{{status}}}","identifiers":[{"type":"dns","value":"{{{_orderName}}}"}],"authorizations":["{{{Ca}}}/authz/1"],"finalize":"{{{Ca}}}/order/1/finalize"{{{(certificate ? $",\"certificate\":\"{Ca}/cert/1\"" : string.Empty)}}}}""";

    private HttpResponseMessage Json(string json) => WithNonce(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    private static HttpResponseMessage Created(HttpResponseMessage response, string location)
    {
        response.StatusCode = HttpStatusCode.Created;
        response.Headers.Location = new Uri(location);
        return response;
    }

    private HttpResponseMessage Problem(HttpStatusCode status, string type, string detail)
    {
        var response = Json($"{{\"type\":\"urn:ietf:params:acme:error:{type}\",\"detail\":\"{detail}\"}}");
        response.StatusCode = status;
        return response;
    }

    private HttpResponseMessage WithNonce(HttpResponseMessage response)
    {
        var nonce = $"nonce-{++_nonce}";
        _nonces.Add(nonce);
        response.Headers.Add("Replay-Nonce", nonce);
        return response;
    }
}

public sealed class ManagedHttpsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("companion-https-").FullName;
    private readonly FakeAcmeAndDynv6 _fake = new();
    private readonly HttpClient _http;
    private TxtProbeResult? _probeOverride;
    private int _probes;

    public ManagedHttpsTests() => _http = new HttpClient(_fake);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private ManagedHttps Create(string? name = null)
    {
        var managed = new ManagedHttps(
            new ManagedHttpsOptions(_folder, name ?? FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory },
            _http,
            waitForProof: (record, value, _) =>
            {
                _probes++;
                Assert.Equal($"_acme-challenge.{FakeAcmeAndDynv6.Zone}", record);
                return Task.FromResult(_probeOverride ?? (_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet));
            },
            delay: (_, _) => Task.CompletedTask);
        if (!managed.Store.HasToken)
        {
            managed.Store.SaveToken(FakeAcmeAndDynv6.Token);
        }

        return managed;
    }

    [Fact]
    public async Task Issues_a_certificate_through_DNS_01_and_removes_the_proof_afterwards()
    {
        var managed = Create();
        var steps = new List<IssueStep>();

        var outcome = await managed.IssueAsync(null, userAsked: true, new SyncProgress<IssueStep>(steps.Add), CancellationToken.None);

        Assert.Equal(RenewalResult.Issued, outcome.Result);
        using var issued = outcome.Certificate!;
        Assert.Equal(FakeAcmeAndDynv6.Zone, issued.HostName);
        Assert.Empty(_fake.TxtRecords); // The proof existed only during the attempt.
        Assert.Equal(1, _fake.Accounts);
        Assert.Contains(IssueStep.WaitingForDns, steps);
        Assert.Equal(1, _probes);

        // Saved encrypted (the key never in plain text), and loadable.
        Assert.True(managed.Store.HasCertificate);
        var raw = await File.ReadAllBytesAsync(Path.Combine(_folder, "certificate.dpapi"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("PRIVATE KEY", Encoding.UTF8.GetString(raw), StringComparison.Ordinal);
        using var loaded = managed.LoadCertificate();
        Assert.Equal(issued.NotAfter, loaded.NotAfter);
        var state = managed.Store.ReadState();
        Assert.Equal(0, state.Failures);
        Assert.Single(state.Issued);

        // dynv6 only ever saw the TXT proof: no address, no AAAA, no other record.
        Assert.All(_fake.Dynv6Bodies, body => Assert.DoesNotContain("ipv", body, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_token_is_kept_encrypted_and_never_sent_in_a_URL()
    {
        var managed = Create();
        var raw = await File.ReadAllBytesAsync(Path.Combine(_folder, "dynv6-token.dpapi"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(FakeAcmeAndDynv6.Token, Encoding.UTF8.GetString(raw), StringComparison.Ordinal);
        Assert.Equal(FakeAcmeAndDynv6.Token, managed.Store.ReadToken(out _));

        (await managed.IssueAsync(null, true, null, CancellationToken.None)).Certificate?.Dispose();
        Assert.Contains(_fake.Log, l => l.StartsWith("GET dynv6.com", StringComparison.Ordinal)); // The fake asserts no URL holds it.
    }

    [Fact]
    public async Task A_renewal_reuses_the_account_and_names_the_certificate_it_replaces()
    {
        var managed = Create();
        using var first = (await managed.IssueAsync(null, true, null, CancellationToken.None)).Certificate!;

        var second = await managed.IssueAsync(first, userAsked: true, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Issued, second.Result);
        second.Certificate!.Dispose();
        Assert.Equal(1, _fake.Accounts);
        Assert.Equal(AcmeClient.CertificateId(first.Certificate), _fake.Replaces); // ARI: renewals are exempt from limits.
    }

    [Fact]
    public async Task Nothing_is_asked_while_the_certificate_is_not_due()
    {
        var managed = Create();
        using var current = (await managed.IssueAsync(null, true, null, CancellationToken.None)).Certificate!;
        _fake.Log.Clear();

        var outcome = await managed.RenewIfDueAsync(current, userAsked: false, null, CancellationToken.None);

        Assert.Equal(RenewalResult.NotDue, outcome.Result);
        Assert.DoesNotContain(_fake.Log, l => l.Contains("/order", StringComparison.Ordinal) || l.Contains("dynv6", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_due_certificate_is_renewed_by_the_schedule()
    {
        _fake.IssuedLifetime = TimeSpan.FromHours(3); // Under 7 days left: due at once.
        var managed = Create();
        using var current = (await managed.IssueAsync(null, true, null, CancellationToken.None)).Certificate!;
        _fake.IssuedLifetime = TimeSpan.FromDays(90);

        var outcome = await managed.RenewIfDueAsync(current, userAsked: false, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Issued, outcome.Result); // Less than 7 days left: due whatever the window says.
        outcome.Certificate!.Dispose();
    }

    [Fact]
    public async Task A_rate_limit_is_remembered_and_holds_even_a_manual_retry()
    {
        _fake.RateLimitOrders = true;
        var managed = Create();

        var outcome = await managed.IssueAsync(null, userAsked: true, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Failed, outcome.Result);
        Assert.Contains("too many certificates", outcome.Message, StringComparison.Ordinal);
        var state = managed.Store.ReadState();
        Assert.True(state.RateLimitedUntil > DateTimeOffset.UtcNow.AddHours(4)); // The CA's Retry-After (5 h).
        _fake.Log.Clear();

        var again = await managed.IssueAsync(null, userAsked: true, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Held, again.Result);
        Assert.Empty(_fake.Log); // Not a single request.
    }

    [Fact]
    public async Task A_failed_validation_removes_the_proof_and_backs_off()
    {
        _fake.FailValidation = true;
        var managed = Create();

        var outcome = await managed.IssueAsync(null, userAsked: true, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Failed, outcome.Result);
        Assert.Contains("No TXT record found", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fake.TxtRecords);
        var state = managed.Store.ReadState();
        Assert.Equal(1, state.Failures);
        Assert.True(state.NextAttempt > DateTimeOffset.UtcNow.AddMinutes(55));

        Assert.Equal(RenewalResult.Held, (await managed.IssueAsync(null, userAsked: false, null, CancellationToken.None)).Result);
        _fake.FailValidation = false;
        var manual = await managed.IssueAsync(null, userAsked: true, null, CancellationToken.None); // The owner may try again.
        Assert.Equal(RenewalResult.Issued, manual.Result);
        manual.Certificate!.Dispose();
        Assert.Equal(0, managed.Store.ReadState().Failures);
    }

    [Fact]
    public async Task The_CA_is_not_asked_to_check_a_proof_DNS_doesnt_show_yet()
    {
        _probeOverride = TxtProbeResult.NotYet;
        var managed = Create();

        var outcome = await managed.IssueAsync(null, userAsked: true, null, CancellationToken.None);

        Assert.Equal(RenewalResult.Failed, outcome.Result);
        Assert.Contains("didn't show the proof", outcome.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_fake.Log, l => l.EndsWith("/chall/1", StringComparison.Ordinal)); // No failed validation counted.
        Assert.Empty(_fake.TxtRecords);
    }

    [Fact]
    public async Task A_bad_nonce_is_retried_once()
    {
        _fake.BadNonceOnce = true;
        var outcome = await Create().IssueAsync(null, userAsked: true, null, CancellationToken.None);
        Assert.Equal(RenewalResult.Issued, outcome.Result);
        outcome.Certificate!.Dispose();
    }

    [Fact]
    public async Task A_rejected_token_fails_with_words_not_secrets()
    {
        _fake.RejectToken = true;
        var outcome = await Create().IssueAsync(null, userAsked: true, null, CancellationToken.None);
        Assert.Equal(RenewalResult.Failed, outcome.Result);
        Assert.Contains("didn't accept the token", outcome.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeAcmeAndDynv6.Token, outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_the_token_cant_manage_is_refused_before_the_CA_is_asked()
    {
        var outcome = await Create("someone-else.dynv6.net").IssueAsync(null, userAsked: true, null, CancellationToken.None);
        Assert.Equal(RenewalResult.Failed, outcome.Result);
        Assert.DoesNotContain(_fake.Log, l => l.Contains("acme.test/order", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Setup_helpers_list_and_create_names_and_find_the_terms()
    {
        var names = await ManagedHttps.ListNamesAsync(_http, FakeAcmeAndDynv6.Token, CancellationToken.None);
        Assert.Equal(FakeAcmeAndDynv6.Zone, Assert.Single(names).Name);

        var created = await ManagedHttps.CreateNameAsync(_http, FakeAcmeAndDynv6.Token, CancellationToken.None);
        Assert.True(Dynv6Account.IsValidNewName(created.Name));
        Assert.Equal($"{{\"name\":\"{created.Name}\"}}", _fake.Dynv6Bodies[^1]); // Only the name: no address yet.

        Assert.Equal(new Uri("https://acme.test/terms"), await ManagedHttps.TermsOfServiceAsync(_http, FakeAcmeAndDynv6.Directory, CancellationToken.None));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

public sealed class RenewalPolicyTests
{
    private static readonly DateTimeOffset Issued = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Renews_at_two_thirds_of_the_lifetime_without_a_window()
    {
        Assert.Equal(Issued.AddDays(60), RenewalPolicy.DueAt(Issued, Issued.AddDays(90), new RenewalState()));
        Assert.Equal(Issued.AddDays(30), RenewalPolicy.DueAt(Issued, Issued.AddDays(45), new RenewalState()));
    }

    [Fact]
    public void Follows_the_CAs_window_but_never_later_than_a_week_before_expiry()
    {
        var window = new RenewalState { WindowStart = Issued.AddDays(50), WindowEnd = Issued.AddDays(54) };
        Assert.Equal(Issued.AddDays(51), RenewalPolicy.DueAt(Issued, Issued.AddDays(90), window));
        var late = new RenewalState { WindowStart = Issued.AddDays(88), WindowEnd = Issued.AddDays(89) };
        Assert.Equal(Issued.AddDays(83), RenewalPolicy.DueAt(Issued, Issued.AddDays(90), late));
    }

    [Fact]
    public void Backs_off_1_3_6_12_then_24_hours_and_honors_a_longer_retry_after()
    {
        Assert.Equal(
            new double[] { 1, 3, 6, 12, 24, 24 },
            Enumerable.Range(1, 6).Select(n => RenewalPolicy.WaitAfterFailure(n, null).TotalHours));
        Assert.Equal(TimeSpan.FromHours(5), RenewalPolicy.WaitAfterFailure(1, TimeSpan.FromHours(5)));
        Assert.Equal(TimeSpan.FromHours(1), RenewalPolicy.WaitAfterFailure(1, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void Holds_for_the_backoff_the_rate_limit_and_the_weekly_guard()
    {
        var now = Issued;
        Assert.Null(RenewalPolicy.Hold(new RenewalState(), now, userAsked: false));

        var failed = RenewalPolicy.Failed(new RenewalState(), now, "boom", null, rateLimited: false);
        Assert.NotNull(RenewalPolicy.Hold(failed, now.AddMinutes(30), userAsked: false));
        Assert.Null(RenewalPolicy.Hold(failed, now.AddMinutes(30), userAsked: true)); // The owner may retry a plain failure.
        Assert.Null(RenewalPolicy.Hold(failed, now.AddHours(2), userAsked: false));

        var limited = RenewalPolicy.Failed(new RenewalState(), now, "limit", TimeSpan.FromHours(2), rateLimited: true);
        Assert.Contains("rate limit", RenewalPolicy.Hold(limited, now.AddHours(1), userAsked: true), StringComparison.Ordinal);

        var busy = new RenewalState { Issued = [now.AddDays(-1), now.AddDays(-2), now.AddDays(-3), now.AddDays(-6)] };
        Assert.Contains("weekly limit", RenewalPolicy.Hold(busy, now, userAsked: true), StringComparison.Ordinal);
        Assert.Null(RenewalPolicy.Hold(busy, now.AddDays(2), userAsked: true)); // Two have aged out.
    }

    [Fact]
    public void Success_forgets_failures_and_keeps_the_last_ten_issuances()
    {
        var state = new RenewalState { Failures = 3, LastProblem = "x", Issued = [.. Enumerable.Range(1, 10).Select(d => Issued.AddDays(-d * 10))] };
        var after = RenewalPolicy.Succeeded(state, Issued, "pc-x.dynv6.net");
        Assert.Equal(0, after.Failures);
        Assert.Null(after.LastProblem);
        Assert.Equal(10, after.Issued.Count);
        Assert.Equal(Issued, after.Issued[0]);
    }
}

public sealed class Dynv6AndDnsTests
{
    [Fact]
    public async Task New_names_are_random_private_and_only_under_dynv6_net()
    {
        var a = Dynv6Account.RandomName();
        Assert.Matches(@"^pc-[a-z2-9]{10}\.dynv6\.net$", a);
        Assert.NotEqual(a, Dynv6Account.RandomName());
        Assert.True(Dynv6Account.IsValidNewName("my-pc.dynv6.net"));
        Assert.False(Dynv6Account.IsValidNewName("evil.example.com"));
        Assert.False(Dynv6Account.IsValidNewName("a.b.dynv6.net"));
        Assert.False(Dynv6Account.IsValidNewName("-x.dynv6.net"));
        using var http = new HttpClient();
        await Assert.ThrowsAsync<ArgumentException>(() => new Dynv6Account(http, "t").CreateZoneAsync("example.com", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_TXT_query_is_built_and_its_answer_read()
    {
        var query = DnsTxtProbe.BuildQuery(0x1234, "_acme-challenge.pc-x.dynv6.net");
        Assert.Equal(new byte[] { 0x12, 0x34, 0, 0, 0, 1 }, query[..6]);
        Assert.Equal(new byte[] { 0, 16, 0, 1 }, query[^4..]);

        // An answer: the question echoed, then one TXT record whose name is a pointer to the question (0xC00C).
        var answer = new List<byte>(query);
        answer[2] = 0x84; // Response, authoritative.
        answer[7] = 1; // One answer.
        var text = Encoding.ASCII.GetBytes("proof-value");
        answer.AddRange([0xC0, 0x0C, 0, 16, 0, 1, 0, 0, 0, 60, 0, (byte)(text.Length + 1), (byte)text.Length, .. text]);
        Assert.Equal(new[] { "proof-value" }, DnsTxtProbe.ParseTxt(answer.ToArray(), 0x1234));
        Assert.Null(DnsTxtProbe.ParseTxt(answer.ToArray(), 0x9999)); // Not our query.

        var nxdomain = new List<byte>(query);
        nxdomain[2] = 0x84;
        nxdomain[3] = 0x03;
        Assert.Empty(DnsTxtProbe.ParseTxt(nxdomain.ToArray(), 0x1234)!);
        Assert.Null(DnsTxtProbe.ParseTxt(answer.ToArray()[..20], 0x1234)); // Truncated: unusable, never misread.
    }
}

/// <summary>The host with Companion's own certificate (M1.7): fakes for the CA and dynv6, loopback, dry run.</summary>
public sealed class ManagedHttpsRuntimeTests : IDisposable
{
    private readonly string _state = Directory.CreateTempSubdirectory("companion-managed-").FullName;
    private readonly FakeAcmeAndDynv6 _fake = new();

    public void Dispose() => Directory.Delete(_state, recursive: true);

    [Fact]
    public async Task Starts_by_getting_its_first_certificate_then_swaps_a_renewal_in_without_a_restart()
    {
        _fake.IssuedLifetime = TimeSpan.FromHours(3); // Due at once, so the owner's Renew now renews.
        var https = new ManagedHttpsOptions(ManagedHttpsOptions.DefaultDirectory(_state), FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory };
        new ManagedHttpsStore(https.Directory).SaveToken(FakeAcmeAndDynv6.Token);
        var runtime = new HostRuntime(
            new HostRuntimeOptions { Managed = https, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform
            {
                DeviceStore = _ => new MemoryDeviceStore(),
                ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
                Http = () => new HttpClient(_fake),
                ProofProbe = (_, value, _) => Task.FromResult(_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet),
                RenewalFirstCheck = Timeout.InfiniteTimeSpan,
            });
        await using (runtime)
        {
            var result = await runtime.StartAsync();

            Assert.True(result.IsStarted, result.Message);
            var status = runtime.GetStatus();
            Assert.Equal(FakeAcmeAndDynv6.Zone, status.CertificateName);
            Assert.True(status.Https!.Managed);
            Assert.Null(status.Https.Problem);
            var first = runtime.Tls!;

            _fake.IssuedLifetime = TimeSpan.FromDays(90);
            var renewal = await runtime.RenewCertificateAsync(userAsked: true, progress: null);

            Assert.Equal(RenewalResult.Issued, renewal!.Result);
            Assert.NotSame(first, runtime.Tls);
            Assert.Equal(HostPhase.Running, runtime.GetStatus().Phase); // Same server, new certificate.
            Assert.Equal(1, _fake.Accounts);

            var notDue = await runtime.RenewCertificateAsync(userAsked: true, progress: null);
            Assert.Equal(RenewalResult.NotDue, notDue!.Result); // A fresh certificate: Renew now does nothing.
        }
    }

    [Fact]
    public async Task Without_a_certificate_and_with_the_CA_refusing_it_does_not_start_and_never_falls_back_to_HTTP()
    {
        _fake.RateLimitOrders = true;
        var https = new ManagedHttpsOptions(ManagedHttpsOptions.DefaultDirectory(_state), FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory };
        new ManagedHttpsStore(https.Directory).SaveToken(FakeAcmeAndDynv6.Token);
        await using var runtime = new HostRuntime(
            new HostRuntimeOptions { Managed = https, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform { DeviceStore = _ => new MemoryDeviceStore(), ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(), FirewallRules = () => null, Http = () => new HttpClient(_fake) });

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.Certificate, result.Failure);
        Assert.Contains("too many certificates", result.Message, StringComparison.Ordinal);
        Assert.Null(runtime.Server);
    }

    [Fact]
    public async Task With_its_own_certificate_the_desktop_host_restarts_stops_and_quits_and_still_says_what_it_had()
    {
        var https = new ManagedHttpsOptions(ManagedHttpsOptions.DefaultDirectory(_state), FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory };
        new ManagedHttpsStore(https.Directory).SaveToken(FakeAcmeAndDynv6.Token);
        var controller = new Companion.Desktop.HostController(
            () => new HostRuntimeOptions { Managed = https, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform
            {
                DeviceStore = _ => new MemoryDeviceStore(),
                ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
                Http = () => new HttpClient(_fake, disposeHandler: false),
                ProofProbe = (_, value, _) => Task.FromResult(_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet),
                RenewalFirstCheck = Timeout.InfiniteTimeSpan,
            });
        var statuses = new System.Collections.Concurrent.ConcurrentQueue<HostPhase>();
        controller.Changed += () => statuses.Enqueue(controller.Status.Phase); // As the tray does on every change.

        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted); // Gets its first certificate.
        var expires = controller.Status.Https!.Expires;
        Assert.NotNull(expires);

        // Restart Companion (Settings), Try again, Allow this network, or a restart after the network changed.
        // Before M1.8 the old host was stopped and then asked for its status, which read the certificate it had
        // just let go: an exception, and no new host. Only installations with Companion's own certificate (every
        // new one) were affected; the owner's certificate files hid it.
        var restarted = await controller.StartAsync(mayAsk: false);

        Assert.True(restarted.IsStarted, restarted.Message);
        Assert.Equal(HostPhase.Running, controller.Status.Phase);
        Assert.Equal(1, _fake.Accounts); // The saved certificate again: nothing new was asked of the CA.

        await controller.StopAsync();
        var stopped = controller.Status;
        Assert.Equal(HostPhase.Stopped, stopped.Phase);
        Assert.Equal((FakeAcmeAndDynv6.Zone, expires, true), (stopped.Https!.HostName, stopped.Https.Expires, stopped.Https.Managed));

        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        await controller.DisposeAsync(); // Quit: before M1.8 this threw too, and Companion.exe stayed behind without its icon.
        Assert.Null(controller.Runtime);
        Assert.DoesNotContain(HostPhase.Failed, statuses);
    }

    [Fact]
    public async Task A_stopped_host_with_its_own_certificate_still_reports_its_status()
    {
        var https = new ManagedHttpsOptions(ManagedHttpsOptions.DefaultDirectory(_state), FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory };
        new ManagedHttpsStore(https.Directory).SaveToken(FakeAcmeAndDynv6.Token);
        var runtime = new HostRuntime(
            new HostRuntimeOptions { Managed = https, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform
            {
                DeviceStore = _ => new MemoryDeviceStore(),
                ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
                Http = () => new HttpClient(_fake, disposeHandler: false),
                ProofProbe = (_, value, _) => Task.FromResult(_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet),
                RenewalFirstCheck = Timeout.InfiniteTimeSpan,
            });
        Assert.True((await runtime.StartAsync()).IsStarted);
        var running = runtime.GetStatus().Https!;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<HttpsHealth?>();
        runtime.StatusChanged += () => seen.Enqueue(runtime.GetStatus().Https); // A front end reads the status on every change, the last one included.

        await runtime.DisposeAsync();

        var after = runtime.GetStatus();
        Assert.Equal(HostPhase.Stopped, after.Phase);
        Assert.Equal(running, after.Https); // The same name, dates and renewal time as while it ran.
        Assert.Equal(running, Assert.Single(seen));
    }

    [Fact]
    public async Task A_background_check_that_fails_on_something_unforeseen_is_said_and_the_host_keeps_serving()
    {
        var https = new ManagedHttpsOptions(ManagedHttpsOptions.DefaultDirectory(_state), FakeAcmeAndDynv6.Zone) { CertificateAuthority = FakeAcmeAndDynv6.Directory };
        new ManagedHttpsStore(https.Directory).SaveToken(FakeAcmeAndDynv6.Token);
        var broken = false;
        var notices = new System.Collections.Concurrent.ConcurrentQueue<HostNotice>();
        await using var runtime = new HostRuntime(
            new HostRuntimeOptions { Managed = https, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform
            {
                DeviceStore = _ => new MemoryDeviceStore(),
                ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
                Foreground = () => new FakeForegroundApps(),
                FirewallRules = () => null,
                Http = () => new HttpClient(new BreakableHandler(_fake, () => broken)),
                ProofProbe = (_, value, _) => Task.FromResult(_fake.TxtVisible(value) ? TxtProbeResult.Visible : TxtProbeResult.NotYet),
                RenewalFirstCheck = TimeSpan.FromMilliseconds(100),
            });
        runtime.Notice += notices.Enqueue;

        // The first certificate is issued normally; from then on every request fails in a way nothing plans for.
        runtime.StatusChanged += () => broken |= runtime.GetStatus().Phase == HostPhase.Running;
        Assert.True((await runtime.StartAsync()).IsStarted);

        // Before M1.8 the timer's check ended in a task nobody watched: nothing was said anywhere.
        await Eventually.TrueAsync(
            () => notices.Any(n => n.Level == NoticeLevel.Warning && n.Text.Contains("certificate check failed unexpectedly (NotSupportedException)", StringComparison.Ordinal)),
            "the failed check was reported");
        Assert.Equal(HostPhase.Running, runtime.GetStatus().Phase);
        Assert.NotNull(runtime.Tls); // The certificate it has stays in use.
        Assert.DoesNotContain(notices, n => n.Text.Contains(FakeAcmeAndDynv6.Token, StringComparison.Ordinal));
    }

    /// <summary>Passes requests on until <paramref name="broken"/>, then fails them with an exception no caller expects.</summary>
    private sealed class BreakableHandler(HttpMessageHandler inner, Func<bool> broken) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            broken() ? throw new NotSupportedException("simulated") : base.SendAsync(request, cancellationToken);
    }
}
