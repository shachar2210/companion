using System.Globalization;
using System.Net;

namespace Companion.Host;

/// <summary>Startup notes for HTTPS: certificate expiry, and whether the hostname points at this PC.</summary>
internal static class TlsAdvice
{
    /// <summary>Warn this long before the certificate expires, so there is time to renew it.</summary>
    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(14);

    /// <param name="hostName">The certificate's hostname.</param>
    /// <param name="notAfter">When the certificate expires.</param>
    /// <param name="lanAddress">The LAN address phones should reach; null when listening on loopback only.</param>
    /// <param name="now">The current time.</param>
    /// <param name="resolved">The hostname's IPv4 addresses from the system resolver, or null if the lookup failed.</param>
    public static IReadOnlyList<AdviceLine> Describe(
        string hostName, DateTimeOffset notAfter, IPAddress? lanAddress, DateTimeOffset now, IReadOnlyList<IPAddress>? resolved)
    {
        var lines = new List<AdviceLine>();
        var expires = notAfter.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (notAfter - now < ExpiryWarning)
        {
            lines.Add(new(true, $"Certificate expires {expires}: renew it soon (docs/s1-https.md)."));
        }

        if (lanAddress is null)
        {
            return lines;
        }

        if (resolved is null || resolved.Count == 0)
        {
            lines.Add(new(true, $"DNS         could not look up {hostName}; phones may not find this PC (no internet, or the DNS provider is down)."));
        }
        else if (!resolved.Contains(lanAddress))
        {
            lines.Add(new(true, $"DNS         {hostName} points to {string.Join(", ", resolved)}, not to this PC ({lanAddress}). Update its A record, or phones will not reach this PC."));
        }
        else
        {
            lines.Add(new(false, $"DNS         {hostName} points to this PC ({lanAddress})"));
        }

        return lines;
    }
}
