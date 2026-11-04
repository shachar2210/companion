using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Companion.Host;

/// <summary>
/// dynv6's REST API (v2), over HTTPS only. Reads the zone by name and sets only its <c>ipv4address</c>
/// (the A record): the request body is exactly <c>{"ipv4address":"…"}</c>, so no IPv6 prefix (AAAA)
/// and no other record is ever written. The token goes in the Authorization header of each request,
/// never in a URL, and no error message includes it or a response body.
/// </summary>
internal sealed class Dynv6Provider(HttpClient http, string zoneName, string token) : IDnsProvider
{
    internal static readonly Uri Api = new("https://dynv6.com/api/v2/");

    private long? _zoneId;

    public string Name => "dynv6";

    public async Task<DnsZone> GetZoneAsync(CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, $"zones/by-name/{Uri.EscapeDataString(zoneName)}");
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = json.RootElement;
        try
        {
            _zoneId = root.GetProperty("id").GetInt64();
            var name = root.GetProperty("name").GetString() ?? string.Empty;
            var ipv4 = root.TryGetProperty("ipv4address", out var a) && a.ValueKind == JsonValueKind.String
                && IPAddress.TryParse(a.GetString(), out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork
                    ? parsed
                    : null;
            return new DnsZone(name, ipv4);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new DnsProviderException("dynv6 answered in an unexpected format", permanent: false);
        }
    }

    public async Task SetIPv4Async(IPAddress address, CancellationToken cancellationToken)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Only an IPv4 address goes into the A record.", nameof(address));
        }

        if (_zoneId is not { } id)
        {
            await GetZoneAsync(cancellationToken).ConfigureAwait(false);
            id = _zoneId!.Value;
        }

        using var request = Request(HttpMethod.Patch, $"zones/{id.ToString(CultureInfo.InvariantCulture)}");
        request.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["ipv4address"] = address.ToString() }), Encoding.UTF8, "application/json");
        using var _ = await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var code = (int)response.StatusCode;
        response.Dispose();
        throw code switch
        {
            401 or 403 => new DnsProviderException($"dynv6 rejected the token (HTTP {code})", permanent: true),
            404 => new DnsProviderException($"dynv6 has no zone {zoneName} for this token (HTTP 404)", permanent: true),
            408 or 429 or >= 500 => new DnsProviderException($"dynv6 is unavailable (HTTP {code})", permanent: false),
            _ => new DnsProviderException($"dynv6 refused the request (HTTP {code})", permanent: true),
        };
    }

    public override string ToString() => $"Dynv6Provider({zoneName})";
}
