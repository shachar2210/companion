using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Companion.Host.Https;

/// <summary>A dynv6 name ("zone") the token can manage.</summary>
internal sealed record Dynv6Zone(long Id, string Name, IPAddress? IPv4);

/// <summary>Publishes and removes the DNS-01 proof for one name (an <c>_acme-challenge</c> TXT record).</summary>
internal interface IAcmeDnsChallenge
{
    /// <summary>Removes proofs left behind by an earlier attempt that was interrupted.</summary>
    Task RemoveLeftoversAsync(CancellationToken cancellationToken);

    /// <summary>Publishes the TXT value; returns an id to remove it with.</summary>
    Task<string> PublishAsync(string value, CancellationToken cancellationToken);

    Task RemoveAsync(string id, CancellationToken cancellationToken);
}

/// <summary>
/// The dynv6 account calls Companion's HTTPS setup needs (REST API v2, the same API as <see cref="Dynv6Provider"/>):
/// list the names the token can manage, create a new name, and add or remove the <c>_acme-challenge</c> TXT
/// record during a certificate request. Nothing else is ever written: a new name is created with no address
/// (the host sets its A record later, only on an approved network), and no AAAA record is ever sent.
/// The token goes only in the Authorization header; errors carry HTTP status codes, never the token or a body.
/// </summary>
internal sealed partial class Dynv6Account(HttpClient http, string token)
{
    public const string Suffix = ".dynv6.net";
    public const string ChallengeName = "_acme-challenge";

    /// <summary>The names this token can manage.</summary>
    public async Task<IReadOnlyList<Dynv6Zone>> ListZonesAsync(CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, "zones");
        using var response = await SendAsync(request, null, cancellationToken).ConfigureAwait(false);
        var json = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            return [.. json.AsArray().OfType<JsonObject>().Select(ParseZone)];
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new DnsProviderException("dynv6 answered in an unexpected format", permanent: false);
        }
    }

    /// <summary>Creates a new <c>*.dynv6.net</c> name with no address yet (the host sets it later).</summary>
    public async Task<Dynv6Zone> CreateZoneAsync(string name, CancellationToken cancellationToken)
    {
        if (!IsValidNewName(name))
        {
            throw new ArgumentException("Only a plain <name>.dynv6.net name can be created.", nameof(name));
        }

        using var request = Request(HttpMethod.Post, "zones");
        request.Content = Json(new JsonObject { ["name"] = name });
        using var response = await SendAsync(request, name, cancellationToken).ConfigureAwait(false);
        try
        {
            return ParseZone((await ReadAsync(response, cancellationToken).ConfigureAwait(false)).AsObject());
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new DnsProviderException("dynv6 answered in an unexpected format", permanent: false);
        }
    }

    /// <summary>The proof publisher for one of the token's names.</summary>
    public IAcmeDnsChallenge ChallengeFor(Dynv6Zone zone) => new Challenge(this, zone);

    /// <summary>A name nobody can link to the owner: <c>pc-</c> and 10 random letters and digits.</summary>
    public static string RandomName()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789"; // No l, o, 0, 1: easy to read aloud.
        return "pc-" + RandomNumberGenerator.GetString(alphabet, 10) + Suffix;
    }

    /// <summary>A name Companion may create: one label of 3 to 40 lowercase letters, digits or hyphens under dynv6.net.</summary>
    public static bool IsValidNewName(string name) => NewName().IsMatch(name);

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]{1,38})[a-z0-9]\.dynv6\.net$", RegexOptions.CultureInvariant)]
    private static partial Regex NewName();

    private sealed class Challenge(Dynv6Account account, Dynv6Zone zone) : IAcmeDnsChallenge
    {
        public async Task RemoveLeftoversAsync(CancellationToken cancellationToken)
        {
            foreach (var id in await account.ChallengeRecordsAsync(zone.Id, cancellationToken).ConfigureAwait(false))
            {
                await account.DeleteRecordAsync(zone.Id, id, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<string> PublishAsync(string value, CancellationToken cancellationToken)
        {
            using var request = account.Request(HttpMethod.Post, $"zones/{Id(zone.Id)}/records");
            request.Content = Json(new JsonObject { ["type"] = "TXT", ["name"] = ChallengeName, ["data"] = value });
            using var response = await account.SendAsync(request, zone.Name, cancellationToken).ConfigureAwait(false);
            var json = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            return json["id"] is JsonValue id && id.TryGetValue<long>(out var recordId)
                ? Id(recordId)
                : throw new DnsProviderException("dynv6 didn't return the new record's id", permanent: false);
        }

        public Task RemoveAsync(string id, CancellationToken cancellationToken) =>
            account.DeleteRecordAsync(zone.Id, long.Parse(id, CultureInfo.InvariantCulture), cancellationToken);
    }

    /// <summary>The ids of the zone's <c>_acme-challenge</c> TXT records (and no other record).</summary>
    private async Task<IReadOnlyList<long>> ChallengeRecordsAsync(long zoneId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, $"zones/{Id(zoneId)}/records");
        using var response = await SendAsync(request, null, cancellationToken).ConfigureAwait(false);
        var json = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
        return [.. json.AsArray().OfType<JsonObject>()
            .Where(r => r["type"]?.GetValue<string>() == "TXT" && r["name"]?.GetValue<string>() == ChallengeName && r["id"] is JsonValue)
            .Select(r => r["id"]!.GetValue<long>())];
    }

    private async Task DeleteRecordAsync(long zoneId, long recordId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, $"zones/{Id(zoneId)}/records/{Id(recordId)}");
        try
        {
            using var _ = await SendAsync(request, null, cancellationToken).ConfigureAwait(false);
        }
        catch (DnsProviderException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            // Already gone.
        }
    }

    private static Dynv6Zone ParseZone(JsonObject zone) => new(
        zone["id"]!.GetValue<long>(),
        zone["name"]!.GetValue<string>(),
        zone["ipv4address"] is JsonValue a && a.TryGetValue<string>(out var text) && IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? ip : null);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(Dynv6Provider.Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string? name, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new DnsProviderException($"couldn't reach dynv6 ({ex.HttpRequestError})", permanent: false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DnsProviderException("dynv6 didn't answer in time", permanent: false);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var code = (int)response.StatusCode;
        response.Dispose();
        throw code switch
        {
            401 => new DnsProviderException("dynv6 didn't accept the token (HTTP 401)", permanent: true),
            403 => new DnsProviderException("this dynv6 token isn't allowed to do that (HTTP 403)", permanent: true),
            404 => new DnsProviderException("dynv6 doesn't know that name for this token (HTTP 404)", permanent: true),
            409 or 422 when name is not null => new DnsProviderException($"dynv6 didn't accept the name {name} (HTTP {code}); it may be taken", permanent: true),
            408 or 429 or >= 500 => new DnsProviderException($"dynv6 is unavailable right now (HTTP {code})", permanent: false),
            _ => new DnsProviderException($"dynv6 refused the request (HTTP {code})", permanent: true),
        };
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
                ?? throw new DnsProviderException("dynv6 answered in an unexpected format", permanent: false);
        }
        catch (JsonException)
        {
            throw new DnsProviderException("dynv6 answered in an unexpected format", permanent: false);
        }
    }

    public override string ToString() => "Dynv6Account(token ***)";
}
