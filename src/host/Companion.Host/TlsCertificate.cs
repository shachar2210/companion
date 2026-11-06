using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Companion.Host;

/// <summary>
/// The HTTPS certificate, from PEM files as an ACME client writes them: the certificate chain (the
/// server certificate first) and its private key. Loaded once at startup; restart the host after a
/// renewal. Only public certificate details are ever shown; the key is never logged or printed.
/// </summary>
public sealed class TlsCertificate : IDisposable
{
    private const string SubjectAlternativeNameOid = "2.5.29.17";
    private const string EnhancedKeyUsageOid = "2.5.29.37";
    private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    private TlsCertificate(X509Certificate2 certificate, string hostName)
    {
        Certificate = certificate;
        HostName = hostName;
    }

    /// <summary>The server certificate, with a private key that Windows' TLS stack can use.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The one DNS name the certificate is issued for. Phones reach the host under this name.</summary>
    public string HostName { get; }

    public DateTimeOffset NotAfter => new(Certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);

    public DateTimeOffset NotBefore => new(Certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);

    /// <summary>Loads and checks the certificate; any problem is an <see cref="InvalidOperationException"/>.</summary>
    public static TlsCertificate Load(string certificatePath, string keyPath, DateTimeOffset now)
    {
        X509Certificate2 pem;
        try
        {
            pem = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"could not read the certificate and key ({ex.GetType().Name}). Check both paths and that the key belongs to the certificate.", ex);
        }

        return Check(pem, now);
    }

    /// <summary>
    /// Loads and checks a certificate chain and key held in memory (M1.7: Companion's own certificate, whose key
    /// is kept encrypted with DPAPI and never written in plain text). Problems are <see cref="InvalidOperationException"/>s.
    /// </summary>
    public static TlsCertificate LoadPem(string chainPem, string keyPem, DateTimeOffset now)
    {
        X509Certificate2 pem;
        try
        {
            pem = X509Certificate2.CreateFromPem(chainPem, keyPem);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            throw new InvalidOperationException($"the saved certificate and key don't fit together or are damaged ({ex.GetType().Name}).", ex);
        }

        return Check(pem, now);
    }

    private static TlsCertificate Check(X509Certificate2 pem, DateTimeOffset now)
    {
        using (pem)
        {
            var hostName = SingleDnsName(pem);
            if (now < pem.NotBefore.ToUniversalTime() || now >= pem.NotAfter.ToUniversalTime())
            {
                throw new InvalidOperationException(
                    $"the certificate for {hostName} is not valid now (valid {pem.NotBefore.ToUniversalTime():yyyy-MM-dd HH:mm} to {pem.NotAfter.ToUniversalTime():yyyy-MM-dd HH:mm} UTC). Renew it.");
            }

            if (!AllowsServerAuthentication(pem))
            {
                throw new InvalidOperationException("the certificate is not issued for TLS servers (no serverAuth key usage).");
            }

            // CreateFromPemFile gives an ephemeral key, which Windows' TLS stack (SChannel) cannot use.
            // A PKCS#12 round trip in memory gives it a usable key. Without PersistKeySet, that key is
            // deleted again when the certificate is disposed (host exit).
            var pkcs12 = pem.Export(X509ContentType.Pkcs12);
            try
            {
                return new TlsCertificate(X509CertificateLoader.LoadPkcs12(pkcs12, password: null), hostName);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs12);
            }
        }
    }

    public void Dispose() => Certificate.Dispose();

    /// <summary>The host serves exactly one name, so the certificate must name exactly one host (no wildcard).</summary>
    private static string SingleDnsName(X509Certificate2 certificate)
    {
        var extension = certificate.Extensions[SubjectAlternativeNameOid];
        List<string> names = extension is null
            ? []
            : [.. new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical).EnumerateDnsNames()
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (names.Count != 1 || names[0].Contains('*', StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the certificate must name exactly one host without a wildcard; it names {names.Count}.");
        }

        return names[0].ToLowerInvariant();
    }

    private static bool AllowsServerAuthentication(X509Certificate2 certificate)
    {
        if (certificate.Extensions[EnhancedKeyUsageOid] is not { } extension)
        {
            return true; // No EKU extension: usable for any purpose.
        }

        var usages = new X509EnhancedKeyUsageExtension(extension, extension.Critical).EnhancedKeyUsages;
        return usages.Cast<Oid>().Any(oid => oid.Value == ServerAuthenticationOid);
    }
}
