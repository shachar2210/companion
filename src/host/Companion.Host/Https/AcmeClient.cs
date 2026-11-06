using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Companion.Host.Https;

/// <summary>
/// An ACME error (RFC 8555 §6.7), with the server's problem type and a short message for the owner. Never
/// carries a key, a token or a whole response body: only the problem's own <c>detail</c> text, shortened.
/// </summary>
internal sealed class AcmeException(string message, string? problemType = null, TimeSpan? retryAfter = null) : Exception(message)
{
    public string? ProblemType { get; } = problemType;

    /// <summary>How long the server asked us to wait (Retry-After), if it said.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>A Let's Encrypt rate limit: wait at least <see cref="RetryAfter"/> before any new attempt.</summary>
    public bool RateLimited => ProblemType?.EndsWith(":rateLimited", StringComparison.Ordinal) == true;
}

internal sealed record AcmeDirectory(Uri NewNonce, Uri NewAccount, Uri NewOrder, Uri? RenewalInfo, Uri? TermsOfService);

internal sealed record AcmeOrder(Uri Location, string Status, IReadOnlyList<Uri> Authorizations, Uri Finalize, Uri? Certificate);

internal sealed record AcmeChallenge(Uri Url, string Token, string Status);

internal sealed record AcmeAuthorization(string Status, string Identifier, AcmeChallenge? Dns01, string? Error);

/// <summary>The CA's suggested renewal window for a certificate (ACME Renewal Information, RFC 9773).</summary>
internal sealed record RenewalWindow(DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// A small ACME v2 client (RFC 8555) for one thing: a certificate for one DNS name through the DNS-01
/// challenge, from Let's Encrypt. Requests are signed with the account's P-256 key (ES256 JWS); nonces are
/// reused from responses; a <c>badNonce</c> is retried; Retry-After is honored and reported, never ignored.
/// <para>
/// It never retries a failed order by itself: the caller (<see cref="ManagedHttps"/>) decides when to try
/// again, with backoff, so Let's Encrypt's rate limits are never hammered.
/// </para>
/// </summary>
internal sealed class AcmeClient
{
    public static readonly Uri LetsEncrypt = new("https://acme-v02.api.letsencrypt.org/directory");
    public static readonly Uri LetsEncryptStaging = new("https://acme-staging-v02.api.letsencrypt.org/directory");

    private const string JoseJson = "application/jose+json";
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromSeconds(3);

    private readonly HttpClient _http;
    private readonly Uri _directoryUrl;
    private readonly ECDsa _accountKey;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private AcmeDirectory? _directory;
    private string? _nonce;

    public AcmeClient(HttpClient http, Uri directoryUrl, ECDsa accountKey, Uri? accountUrl, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (accountKey.KeySize != 256)
        {
            throw new ArgumentException("The account key must be ECDSA P-256 (ES256).", nameof(accountKey));
        }

        _http = http;
        _directoryUrl = directoryUrl;
        _accountKey = accountKey;
        AccountUrl = accountUrl;
        _delay = delay ?? Task.Delay;
        Thumbprint = JwkThumbprint(accountKey);
    }

    /// <summary>The account's URL (the JWS <c>kid</c>); null until <see cref="EnsureAccountAsync"/>.</summary>
    public Uri? AccountUrl { get; private set; }

    /// <summary>The account key's JWK thumbprint (RFC 7638), part of every key authorization.</summary>
    public string Thumbprint { get; }

    public async Task<AcmeDirectory> GetDirectoryAsync(CancellationToken cancellationToken)
    {
        if (_directory is not null)
        {
            return _directory;
        }

        using var response = await _http.GetAsync(_directoryUrl, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var json = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            var meta = json["meta"] as JsonObject;
            _directory = new AcmeDirectory(
                Url(json, "newNonce"),
                Url(json, "newAccount"),
                Url(json, "newOrder"),
                json["renewalInfo"] is JsonValue ? Url(json, "renewalInfo") : null,
                meta?["termsOfService"] is JsonValue ? Url(meta, "termsOfService") : null);
            return _directory;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or UriFormatException)
        {
            throw new AcmeException("Let's Encrypt answered in an unexpected format (directory).");
        }
    }

    /// <summary>
    /// Registers the account key, or finds the account it already has (RFC 8555 §7.3). The owner has agreed to
    /// the CA's terms in the setup before this is called; no contact address is sent.
    /// </summary>
    public async Task<Uri> EnsureAccountAsync(CancellationToken cancellationToken)
    {
        if (AccountUrl is not null)
        {
            return AccountUrl;
        }

        var directory = await GetDirectoryAsync(cancellationToken).ConfigureAwait(false);
        using var response = await PostAsync(directory.NewAccount, new JsonObject { ["termsOfServiceAgreed"] = true }, useJwk: true, cancellationToken).ConfigureAwait(false);
        AccountUrl = response.Headers.Location ?? throw new AcmeException("Let's Encrypt didn't return the account's address.");
        return AccountUrl;
    }

    /// <summary>A new order for one DNS name; <paramref name="replaces"/> is the ARI id of the certificate it renews.</summary>
    public async Task<AcmeOrder> NewOrderAsync(string hostName, string? replaces, CancellationToken cancellationToken)
    {
        var directory = await GetDirectoryAsync(cancellationToken).ConfigureAwait(false);
        var payload = new JsonObject { ["identifiers"] = new JsonArray(new JsonObject { ["type"] = "dns", ["value"] = hostName }) };
        if (replaces is not null && directory.RenewalInfo is not null)
        {
            payload["replaces"] = replaces;
        }

        using var response = await PostAsync(directory.NewOrder, payload, useJwk: false, cancellationToken).ConfigureAwait(false);
        var location = response.Headers.Location ?? throw new AcmeException("Let's Encrypt didn't return the order's address.");
        return ParseOrder(location, await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false));
    }

    public async Task<AcmeOrder> GetOrderAsync(Uri location, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(location, payload: null, useJwk: false, cancellationToken).ConfigureAwait(false);
        return ParseOrder(location, await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false));
    }

    public async Task<AcmeAuthorization> GetAuthorizationAsync(Uri url, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(url, payload: null, useJwk: false, cancellationToken).ConfigureAwait(false);
        var json = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            AcmeChallenge? dns01 = null;
            string? error = null;
            foreach (var node in json["challenges"]?.AsArray() ?? [])
            {
                if (node is not JsonObject challenge)
                {
                    continue;
                }

                if (challenge["error"]?["detail"]?.GetValue<string>() is { } detail)
                {
                    error = Shorten(detail);
                }

                if (challenge["type"]?.GetValue<string>() == "dns-01")
                {
                    dns01 = new AcmeChallenge(Url(challenge, "url"), Text(challenge, "token"), Text(challenge, "status"));
                }
            }

            return new AcmeAuthorization(Text(json, "status"), json["identifier"]?["value"]?.GetValue<string>() ?? string.Empty, dns01, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or UriFormatException)
        {
            throw new AcmeException("Let's Encrypt answered in an unexpected format (authorization).");
        }
    }

    /// <summary>The TXT value for a DNS-01 challenge: base64url(SHA-256(token "." thumbprint)) (RFC 8555 §8.4).</summary>
    public string Dns01Value(string token) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes($"{token}.{Thumbprint}")));

    /// <summary>Tells the CA the TXT record is in place, so it validates the challenge.</summary>
    public async Task RespondAsync(AcmeChallenge challenge, CancellationToken cancellationToken)
    {
        using var _ = await PostAsync(challenge.Url, new JsonObject(), useJwk: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until the authorization is valid; an invalid one throws with the CA's reason.</summary>
    public async Task<AcmeAuthorization> WaitForAuthorizationAsync(Uri url, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            var authorization = await GetAuthorizationAsync(url, cancellationToken).ConfigureAwait(false);
            switch (authorization.Status)
            {
                case "valid":
                    return authorization;
                case "pending" or "processing" when DateTimeOffset.UtcNow < deadline:
                    await _delay(DefaultPoll, cancellationToken).ConfigureAwait(false);
                    continue;
                case "pending" or "processing":
                    throw new AcmeException("Let's Encrypt didn't finish checking the proof in time.");
                default:
                    throw new AcmeException(authorization.Error is { } why
                        ? $"Let's Encrypt couldn't verify the proof: {why}"
                        : $"Let's Encrypt couldn't verify the proof (authorization {authorization.Status}).");
            }
        }
    }

    /// <summary>Sends the CSR and waits for the certificate to be issued; returns the order with its certificate URL.</summary>
    public async Task<AcmeOrder> FinalizeAsync(AcmeOrder order, byte[] csrDer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using (var response = await PostAsync(order.Finalize, new JsonObject { ["csr"] = Base64Url.EncodeToString(csrDer) }, useJwk: false, cancellationToken).ConfigureAwait(false))
        {
            order = ParseOrder(order.Location, await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false));
        }

        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            switch (order.Status)
            {
                case "valid" when order.Certificate is not null:
                    return order;
                case "processing" or "ready" or "pending" or "valid" when DateTimeOffset.UtcNow < deadline:
                    await _delay(DefaultPoll, cancellationToken).ConfigureAwait(false);
                    order = await GetOrderAsync(order.Location, cancellationToken).ConfigureAwait(false);
                    continue;
                case "invalid":
                    throw new AcmeException("Let's Encrypt refused to issue the certificate (order invalid).");
                default:
                    throw new AcmeException("Let's Encrypt didn't issue the certificate in time.");
            }
        }
    }

    /// <summary>Downloads the issued chain (PEM, the server certificate first).</summary>
    public async Task<string> DownloadCertificateAsync(Uri certificateUrl, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(certificateUrl, payload: null, useJwk: false, cancellationToken, accept: "application/pem-certificate-chain").ConfigureAwait(false);
        var pem = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!pem.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
        {
            throw new AcmeException("Let's Encrypt returned something that isn't a certificate chain.");
        }

        return pem;
    }

    /// <summary>
    /// The CA's suggested renewal window (ARI), or null when the CA doesn't offer ARI or the answer isn't
    /// usable. Unauthenticated GET; errors are null rather than exceptions (the lifetime rule still applies).
    /// </summary>
    public async Task<(RenewalWindow? Window, TimeSpan? RetryAfter)> GetRenewalInfoAsync(X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        try
        {
            var directory = await GetDirectoryAsync(cancellationToken).ConfigureAwait(false);
            if (directory.RenewalInfo is null || CertificateId(certificate) is not { } id)
            {
                return (null, null);
            }

            using var response = await _http.GetAsync(new Uri(directory.RenewalInfo.AbsoluteUri.TrimEnd('/') + "/" + id), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, RetryAfterOf(response));
            }

            var json = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            var start = DateTimeOffset.Parse(json["suggestedWindow"]!["start"]!.GetValue<string>(), CultureInfo.InvariantCulture);
            var end = DateTimeOffset.Parse(json["suggestedWindow"]!["end"]!.GetValue<string>(), CultureInfo.InvariantCulture);
            return end > start ? (new RenewalWindow(start, end), RetryAfterOf(response)) : (null, RetryAfterOf(response));
        }
        catch (Exception ex) when (ex is HttpRequestException or AcmeException or InvalidOperationException or FormatException or NullReferenceException or JsonException or TaskCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, null);
        }
    }

    /// <summary>The ARI certificate id: base64url(Authority Key Identifier) "." base64url(serial number) (RFC 9773 §4.1).</summary>
    public static string? CertificateId(X509Certificate2 certificate)
    {
        var aki = certificate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault()?.KeyIdentifier;
        if (aki is not { Length: > 0 } keyId)
        {
            return null;
        }

        return $"{Base64Url.EncodeToString(keyId.Span)}.{Base64Url.EncodeToString(certificate.SerialNumberBytes.Span)}";
    }

    /// <summary>A PKCS#10 request for one DNS name (no wildcard), signed with the certificate's own new key.</summary>
    public static byte[] CreateCsr(string hostName, ECDsa certificateKey)
    {
        var request = new CertificateRequest(new X500DistinguishedName($"CN={hostName}"), certificateKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(hostName);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSigningRequest();
    }

    /// <summary>RFC 7638 thumbprint of a P-256 public key: SHA-256 of {"crv","kty","x","y"} in that order, no spaces.</summary>
    public static string JwkThumbprint(ECDsa key) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(Jwk(key).ToJsonString())));

    private static JsonObject Jwk(ECDsa key)
    {
        var parameters = key.ExportParameters(includePrivateParameters: false);
        return new JsonObject
        {
            ["crv"] = "P-256",
            ["kty"] = "EC",
            ["x"] = Base64Url.EncodeToString(parameters.Q.X),
            ["y"] = Base64Url.EncodeToString(parameters.Q.Y),
        };
    }

    // ---- Signed requests

    private async Task<HttpResponseMessage> PostAsync(Uri url, JsonObject? payload, bool useJwk, CancellationToken cancellationToken, string? accept = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            var nonce = _nonce ?? await NewNonceAsync(cancellationToken).ConfigureAwait(false);
            _nonce = null;

            var header = new JsonObject { ["alg"] = "ES256", ["nonce"] = nonce, ["url"] = url.AbsoluteUri };
            if (useJwk)
            {
                header["jwk"] = Jwk(_accountKey);
            }
            else
            {
                header["kid"] = (AccountUrl ?? throw new InvalidOperationException("No ACME account yet.")).AbsoluteUri;
            }

            var protectedPart = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString()));
            var payloadPart = payload is null ? string.Empty : Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()));
            var signature = _accountKey.SignData(Encoding.ASCII.GetBytes($"{protectedPart}.{payloadPart}"), HashAlgorithmName.SHA256);
            var body = new JsonObject { ["protected"] = protectedPart, ["payload"] = payloadPart, ["signature"] = Base64Url.EncodeToString(signature) };

            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(JoseJson);
            if (accept is not null)
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            }

            var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.Headers.TryGetValues("Replay-Nonce", out var nonces))
            {
                _nonce = nonces.FirstOrDefault();
            }

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                var problem = await ReadProblemAsync(response, cancellationToken).ConfigureAwait(false);
                if (problem.ProblemType?.EndsWith(":badNonce", StringComparison.Ordinal) == true && attempt < 2)
                {
                    continue; // RFC 8555 §6.5: retry with the fresh nonce from the error.
                }

                throw problem;
            }
        }
    }

    private async Task<string> NewNonceAsync(CancellationToken cancellationToken)
    {
        var directory = await GetDirectoryAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Head, directory.NewNonce);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return response.Headers.TryGetValues("Replay-Nonce", out var values) && values.FirstOrDefault() is { Length: > 0 } nonce
            ? nonce
            : throw new AcmeException("Let's Encrypt didn't send a nonce.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await ReadProblemAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<AcmeException> ReadProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? type = null;
        string? detail = null;
        try
        {
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonObject;
            type = json?["type"]?.GetValue<string>();
            detail = json?["detail"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not a problem document: the status code says enough.
        }

        var code = (int)response.StatusCode;
        var retryAfter = RetryAfterOf(response);
        var message = detail is null
            ? $"Let's Encrypt answered HTTP {code}{(type is null ? string.Empty : $" ({type})")}"
            : $"Let's Encrypt: {Shorten(detail)}";
        if (code == 429 && type is null)
        {
            type = "urn:ietf:params:acme:error:rateLimited";
        }

        return new AcmeException(message, type, retryAfter);
    }

    internal static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static async Task<JsonObject> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonObject
                ?? throw new AcmeException("Let's Encrypt answered in an unexpected format.");
        }
        catch (JsonException)
        {
            throw new AcmeException("Let's Encrypt answered in an unexpected format.");
        }
    }

    private static AcmeOrder ParseOrder(Uri location, JsonObject json)
    {
        try
        {
            return new AcmeOrder(
                location,
                Text(json, "status"),
                [.. (json["authorizations"]?.AsArray() ?? []).Select(a => new Uri(a!.GetValue<string>()))],
                Url(json, "finalize"),
                json["certificate"] is JsonValue ? Url(json, "certificate") : null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or UriFormatException or NullReferenceException)
        {
            throw new AcmeException("Let's Encrypt answered in an unexpected format (order).");
        }
    }

    private static string Text(JsonObject json, string name) =>
        json[name]?.GetValue<string>() ?? throw new FormatException($"missing {name}");

    private static Uri Url(JsonObject json, string name)
    {
        var uri = new Uri(Text(json, name), UriKind.Absolute);
        return uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new FormatException($"{name} isn't an HTTPS address");
    }

    private static string Shorten(string text)
    {
        var flat = text.ReplaceLineEndings(" ").Trim();
        return flat.Length <= 300 ? flat : flat[..299] + "…";
    }
}
