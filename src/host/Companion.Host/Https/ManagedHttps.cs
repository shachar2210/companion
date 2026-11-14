using System.Globalization;
using System.Security.Cryptography;
using Companion.Host.LocalHttps;

namespace Companion.Host.Https;

/// <summary>Companion's own certificate (M1.7): its folder, its name, and which CA issues it.</summary>
internal sealed record ManagedHttpsOptions(string Directory, string HostName)
{
    /// <summary>Let's Encrypt in production; the staging CA (untrusted certificates) only for testing the flow.</summary>
    public Uri CertificateAuthority { get; init; } = AcmeClient.LetsEncrypt;

    public static string DefaultDirectory(string stateDirectory) => Path.Combine(stateDirectory, "https");
}

internal enum RenewalResult
{
    /// <summary>The certificate is good for a while yet: nothing was asked.</summary>
    NotDue,

    Issued,

    /// <summary>Not attempted: backoff, the CA's rate limit, or the weekly guard (see the message).</summary>
    Held,

    Failed,
}

/// <param name="Certificate">The new certificate (owned by the caller) when <see cref="RenewalResult.Issued"/>.</param>
internal sealed record RenewalOutcome(RenewalResult Result, string Message, TlsCertificate? Certificate = null);

/// <summary>The steps of a certificate request, for a progress display.</summary>
internal enum IssueStep
{
    Account,
    Order,
    PublishingProof,
    WaitingForDns,
    Validating,
    Issuing,
    Saving,
}

/// <summary>Where the certificate a host serves comes from (M1.9): one of two connection methods, Trusted or Local.</summary>
internal enum HttpsMethod
{
    /// <summary>Trusted HTTPS: certificate files the owner keeps (e.g. the S1 scripts), publicly trusted.</summary>
    Files,

    /// <summary>Trusted HTTPS: Companion's own Let's Encrypt certificate for a dynv6 name, renewed automatically (M1.7).</summary>
    Managed,

    /// <summary>Local HTTPS (experimental): this PC's own certificate for its .local name, trusted on each iPhone by hand.</summary>
    Local,
}

/// <summary>
/// What the owner sees about HTTPS: the name, until when, when it renews, and any problem. For Local HTTPS (M1.9),
/// <see cref="Local"/> has the fingerprint, and <see cref="Problem"/> says when the name can't be answered on the network.
/// </summary>
internal sealed record HttpsHealth(
    string HostName,
    DateTimeOffset? Expires,
    bool Managed,
    DateTimeOffset? RenewsAround = null,
    string? Problem = null,
    DateTimeOffset? NextAttempt = null,
    LocalTrustInfo? Local = null)
{
    public HttpsMethod Method => Local is not null ? HttpsMethod.Local : Managed ? HttpsMethod.Managed : HttpsMethod.Files;
}

/// <summary>
/// Gets and renews Companion's own certificate (M1.7): a Let's Encrypt certificate for the owner's free dynv6
/// name, through the DNS-01 challenge, with the owner's dynv6 token. Phones still talk to the PC only on the LAN;
/// the internet is used for the certificate and DNS only.
/// <list type="bullet">
/// <item>One attempt at a time; a failure waits 1 to 24 hours (longer if the CA asks); a rate limit holds even a
/// manual retry; at most <see cref="RenewalPolicy.WeeklyLimit"/> certificates per name per week.</item>
/// <item>The DNS proof is published only for the attempt and removed afterwards, also after a failure.</item>
/// <item>A new key for every certificate; the key and the token are kept with DPAPI, never in plain text.</item>
/// </list>
/// </summary>
internal sealed class ManagedHttps
{
    /// <summary>How long dynv6's name servers get to show the proof before the attempt is abandoned (without asking the CA).</summary>
    public static readonly TimeSpan ProofTimeout = TimeSpan.FromMinutes(3);

    private readonly ManagedHttpsOptions _options;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Func<string, string, CancellationToken, Task<TxtProbeResult>> _waitForProof;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _busy = new(1, 1);

    public ManagedHttps(
        ManagedHttpsOptions options,
        HttpClient http,
        TimeProvider? time = null,
        Func<string, string, CancellationToken, Task<TxtProbeResult>>? waitForProof = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _options = options;
        _http = http;
        _time = time ?? TimeProvider.System;
        _delay = delay ?? Task.Delay;
        _waitForProof = waitForProof ?? ((name, value, ct) => DnsTxtProbe.WaitForAsync(name, value, DnsTxtProbe.Dynv6NameServers, ProofTimeout, _delay, ct));
        Store = new ManagedHttpsStore(options.Directory);
    }

    public ManagedHttpsStore Store { get; }

    public string HostName => _options.HostName;

    /// <summary>The saved certificate, checked like any other (name, validity, server use); problems are <see cref="InvalidOperationException"/>s.</summary>
    public TlsCertificate LoadCertificate()
    {
        var stored = Store.ReadCertificate(out var problem)
            ?? throw new InvalidOperationException(problem ?? "there is no certificate yet");
        var tls = TlsCertificate.LoadPem(stored.Chain, stored.Key, _time.GetUtcNow());
        if (!tls.HostName.Equals(_options.HostName, StringComparison.OrdinalIgnoreCase))
        {
            tls.Dispose();
            throw new InvalidOperationException($"the saved certificate is for {tls.HostName}, not {_options.HostName}");
        }

        return tls;
    }

    /// <summary>
    /// What the owner sees about the certificate in use, from its dates (null: none yet). The dates, not the
    /// certificate: the status is also asked for after the host stopped, when the certificate has been let go
    /// and can't be read any more (M1.8: that read threw, which broke every restart, stop and quit).
    /// </summary>
    public HttpsHealth Describe(DateTimeOffset? validFrom, DateTimeOffset? expires)
    {
        var state = Store.ReadState();
        return new HttpsHealth(
            _options.HostName,
            expires,
            Managed: true,
            validFrom is { } from && expires is { } until ? RenewalPolicy.DueAt(from, until, state) : null,
            state.Failures > 0 || state.RateLimitedUntil > _time.GetUtcNow() ? state.LastProblem : null,
            state.Failures > 0 ? state.NextAttempt : null);
    }

    /// <summary>
    /// Renews when due (or gets the first certificate when there is none or it expired), unless held back.
    /// Also refreshes the CA's suggested renewal window (ARI) when it is time to. Never throws for CA or DNS
    /// problems: they are in the outcome and remembered for the backoff.
    /// </summary>
    public async Task<RenewalOutcome> RenewIfDueAsync(TlsCertificate? current, bool userAsked, IProgress<IssueStep>? progress, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        if (current is not null && current.NotAfter > now)
        {
            await RefreshWindowAsync(current, cancellationToken).ConfigureAwait(false);
            var state = Store.ReadState();
            var due = RenewalPolicy.DueAt(current.NotBefore, current.NotAfter, state);

            // The owner's "Renew now" retries a failed renewal at once, but never replaces a certificate that isn't
            // due: each one counts against the CA's weekly limit for the name.
            if (now < due && !(userAsked && state.Failures > 0))
            {
                return new RenewalOutcome(RenewalResult.NotDue, $"The certificate renews around {due.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture)}.");
            }
        }

        return await IssueAsync(current, userAsked, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks for a new certificate now (the first one in the setup, or a renewal), unless held back.</summary>
    public async Task<RenewalOutcome> IssueAsync(TlsCertificate? current, bool userAsked, IProgress<IssueStep>? progress, CancellationToken cancellationToken)
    {
        await _busy.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = Store.ReadState();
            if (RenewalPolicy.Hold(state, _time.GetUtcNow(), userAsked) is { } hold)
            {
                return new RenewalOutcome(RenewalResult.Held, hold);
            }

            return await IssueCoreAsync(current, state, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task<RenewalOutcome> IssueCoreAsync(TlsCertificate? current, RenewalState state, IProgress<IssueStep>? progress, CancellationToken cancellationToken)
    {
        var token = Store.ReadToken(out var tokenProblem);
        if (token is null)
        {
            return Fail(state, $"the dynv6 token can't be used ({tokenProblem}). Set up the secure connection again in Settings.", null, rateLimited: false);
        }

        ECDsa? accountKey = null;
        try
        {
            progress?.Report(IssueStep.Account);
            var dynv6 = new Dynv6Account(_http, token);
            var zone = (await dynv6.ListZonesAsync(cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(z => z.Name.Equals(_options.HostName, StringComparison.OrdinalIgnoreCase))
                ?? throw new DnsProviderException($"this dynv6 token can't manage {_options.HostName}", permanent: true);
            (var acme, accountKey) = await AccountAsync(cancellationToken).ConfigureAwait(false);

            progress?.Report(IssueStep.Order);
            var replaces = current is null ? null : AcmeClient.CertificateId(current.Certificate);
            AcmeOrder order;
            try
            {
                order = await acme.NewOrderAsync(_options.HostName, replaces, cancellationToken).ConfigureAwait(false);
            }
            catch (AcmeException ex) when (replaces is not null && !ex.RateLimited)
            {
                // E.g. that certificate was already replaced: an ordinary order is a renewal too.
                order = await acme.NewOrderAsync(_options.HostName, null, cancellationToken).ConfigureAwait(false);
            }

            var proof = dynv6.ChallengeFor(zone);
            foreach (var url in order.Authorizations)
            {
                await ProveAsync(acme, proof, url, progress, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(IssueStep.Issuing);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            order = await acme.FinalizeAsync(order, AcmeClient.CreateCsr(_options.HostName, key), TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            var chain = await acme.DownloadCertificateAsync(order.Certificate!, cancellationToken).ConfigureAwait(false);
            var keyPem = key.ExportPkcs8PrivateKeyPem();

            // Checked like any certificate before it is kept: this name, valid now, for TLS servers, fits the key.
            var now = _time.GetUtcNow();
            var tls = TlsCertificate.LoadPem(chain, keyPem, now);
            if (!tls.HostName.Equals(_options.HostName, StringComparison.OrdinalIgnoreCase))
            {
                tls.Dispose();
                return Fail(state, $"Let's Encrypt issued a certificate for another name ({tls.HostName}).", null, rateLimited: false);
            }

            progress?.Report(IssueStep.Saving);
            Store.SaveCertificate(chain, keyPem);
            Store.SaveState(RenewalPolicy.Succeeded(state, now, _options.HostName));
            return new RenewalOutcome(
                RenewalResult.Issued,
                $"New certificate for {_options.HostName}, valid until {tls.NotAfter.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.",
                tls);
        }
        catch (AcmeException ex)
        {
            return Fail(state, ex.Message, ex.RetryAfter, ex.RateLimited);
        }
        catch (DnsProviderException ex)
        {
            return Fail(state, $"dynv6: {ex.Message}.", null, rateLimited: false);
        }
        catch (HttpRequestException ex)
        {
            return Fail(state, $"couldn't reach Let's Encrypt ({ex.HttpRequestError}). Check this PC's internet connection.", null, rateLimited: false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail(state, "Let's Encrypt didn't answer in time.", null, rateLimited: false);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(state, $"the new certificate couldn't be used: {ex.Message}", null, rateLimited: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(state, $"the certificate couldn't be saved ({ex.GetType().Name}).", null, rateLimited: false);
        }
        finally
        {
            accountKey?.Dispose();
        }
    }

    /// <summary>One authorization: publish the TXT proof, wait until dynv6 serves it, let the CA check, remove it.</summary>
    private async Task ProveAsync(AcmeClient acme, IAcmeDnsChallenge proof, Uri url, IProgress<IssueStep>? progress, CancellationToken cancellationToken)
    {
        var authorization = await acme.GetAuthorizationAsync(url, cancellationToken).ConfigureAwait(false);
        if (authorization.Status == "valid")
        {
            return; // Proven recently (the CA reuses authorizations for a while).
        }

        if (authorization.Dns01 is not { } challenge)
        {
            throw new AcmeException("Let's Encrypt offered no DNS check for this name.");
        }

        await proof.RemoveLeftoversAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(IssueStep.PublishingProof);
        var value = acme.Dns01Value(challenge.Token);
        var record = await proof.PublishAsync(value, cancellationToken).ConfigureAwait(false);
        try
        {
            progress?.Report(IssueStep.WaitingForDns);
            switch (await _waitForProof($"{Dynv6Account.ChallengeName}.{_options.HostName}", value, cancellationToken).ConfigureAwait(false))
            {
                case TxtProbeResult.NotYet:
                    // Asking the CA now would most likely fail, and failures count against its limits.
                    throw new DnsProviderException("dynv6's name servers didn't show the proof within 3 minutes", permanent: false);
                case TxtProbeResult.Unreachable:
                    await _delay(TimeSpan.FromSeconds(45), cancellationToken).ConfigureAwait(false); // Can't look: give DNS a fair chance.
                    break;
            }

            progress?.Report(IssueStep.Validating);
            await acme.RespondAsync(challenge, cancellationToken).ConfigureAwait(false);
            await acme.WaitForAuthorizationAsync(url, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await proof.RemoveAsync(record, cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DnsProviderException or OperationCanceledException)
            {
                // Left behind: the next attempt removes it first (RemoveLeftoversAsync).
            }
        }
    }

    /// <summary>The ACME account: the saved key and address, or a new key registered (saved before registering, so a crash never orphans an account).</summary>
    private async Task<(AcmeClient Client, ECDsa Key)> AccountAsync(CancellationToken cancellationToken)
    {
        var stored = Store.ReadAccount(out _);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Uri? url = null;
        if (stored is not null && stored.Directory == _options.CertificateAuthority.AbsoluteUri)
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(stored.Key), out _);
            url = stored.Url is { } saved ? new Uri(saved) : null;
        }
        else
        {
            stored = new StoredAccount(_options.CertificateAuthority.AbsoluteUri, Convert.ToBase64String(key.ExportPkcs8PrivateKey()), null);
            Store.SaveAccount(stored);
        }

        var acme = new AcmeClient(_http, _options.CertificateAuthority, key, url, _delay);
        if (url is null)
        {
            var registered = await acme.EnsureAccountAsync(cancellationToken).ConfigureAwait(false);
            Store.SaveAccount(stored with { Url = registered.AbsoluteUri });
        }

        return (acme, key);
    }

    /// <summary>Asks the CA for its suggested renewal window (ARI) when it is time to; cheap and unauthenticated.</summary>
    private async Task RefreshWindowAsync(TlsCertificate current, CancellationToken cancellationToken)
    {
        var state = Store.ReadState();
        var now = _time.GetUtcNow();
        if (state.NextWindowCheck is { } next && now < next)
        {
            return;
        }

        var stored = Store.ReadAccount(out _);
        if (stored is null)
        {
            return;
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); // ARI needs no account; the client just needs a key.
        var acme = new AcmeClient(_http, _options.CertificateAuthority, key, null, _delay);
        var (window, retryAfter) = await acme.GetRenewalInfoAsync(current.Certificate, cancellationToken).ConfigureAwait(false);
        var wait = retryAfter is { } asked ? TimeSpan.FromTicks(Math.Clamp(asked.Ticks, TimeSpan.FromHours(1).Ticks, TimeSpan.FromHours(24).Ticks)) : RenewalPolicy.CheckInterval;
        try
        {
            Store.SaveState(state with { WindowStart = window?.Start, WindowEnd = window?.End, NextWindowCheck = now + wait });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a hint; the lifetime rule still applies.
        }
    }

    private RenewalOutcome Fail(RenewalState state, string problem, TimeSpan? retryAfter, bool rateLimited)
    {
        var failed = RenewalPolicy.Failed(state, _time.GetUtcNow(), problem, retryAfter, rateLimited);
        try
        {
            Store.SaveState(failed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The backoff is then in memory only for this attempt; the CA's limits still protect it.
        }

        var next = failed.RateLimitedUntil > _time.GetUtcNow() ? failed.RateLimitedUntil!.Value : failed.NextAttempt!.Value;
        return new RenewalOutcome(RenewalResult.Failed, $"{Capitalize(problem)} Companion tries again after {next.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}.");
    }

    private static string Capitalize(string text)
    {
        var trimmed = text.TrimEnd();
        if (!trimmed.EndsWith('.') && !trimmed.EndsWith('…'))
        {
            trimmed += ".";
        }

        return trimmed.Length == 0 ? trimmed : char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }

    // ---- Setup (the owner's dynv6 account)

    /// <summary>The names a token can manage (the setup's "connect" step). Throws <see cref="DnsProviderException"/>.</summary>
    public static Task<IReadOnlyList<Dynv6Zone>> ListNamesAsync(HttpClient http, string token, CancellationToken cancellationToken) =>
        new Dynv6Account(http, token).ListZonesAsync(cancellationToken);

    /// <summary>Creates a new random <c>pc-…​.dynv6.net</c> name (a second random name if the first is refused).</summary>
    public static async Task<Dynv6Zone> CreateNameAsync(HttpClient http, string token, CancellationToken cancellationToken)
    {
        var account = new Dynv6Account(http, token);
        try
        {
            return await account.CreateZoneAsync(Dynv6Account.RandomName(), cancellationToken).ConfigureAwait(false);
        }
        catch (DnsProviderException ex) when (ex.Message.Contains("didn't accept the name", StringComparison.Ordinal))
        {
            return await account.CreateZoneAsync(Dynv6Account.RandomName(), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The CA's terms of service (the Let's Encrypt Subscriber Agreement), to link before the owner agrees.</summary>
    public static async Task<Uri?> TermsOfServiceAsync(HttpClient http, Uri certificateAuthority, CancellationToken cancellationToken)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (await new AcmeClient(http, certificateAuthority, key, null).GetDirectoryAsync(cancellationToken).ConfigureAwait(false)).TermsOfService;
    }
}
