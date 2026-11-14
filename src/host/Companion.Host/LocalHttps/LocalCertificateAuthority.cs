using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Companion.Host.LocalHttps;

/// <summary>
/// A new local certificate pair (M1.9): the root an iPhone is asked to trust (public: certificate only) and the
/// server certificate with its private key, as PEM. The root's own key is not part of it: it was destroyed right
/// after it signed the server certificate.
/// </summary>
internal sealed record LocalIdentity(string HostName, string RootPem, string ChainPem, string KeyPem, DateTimeOffset Created, DateTimeOffset Expires)
{
    public override string ToString() => $"LocalIdentity {{ HostName = {HostName}, Expires = {Expires:O}, KeyPem = *** }}";
}

/// <summary>
/// Makes Companion's local HTTPS certificates (M1.9, <c>docs/local-https.md</c>): a single-use root and one server
/// certificate for this PC's <c>.local</c> name, both unique to this installation.
/// <list type="bullet">
/// <item><b>Single use:</b> the root's key exists only in memory while it signs the server certificate, and is
/// destroyed before this returns. It is never written anywhere, so the root an iPhone trusts can never vouch for
/// anything else: not another name, not another site, not a later certificate.</item>
/// <item><b>Exactly one name:</b> the server certificate names one <c>.local</c> host and no IP address, for TLS
/// servers only (serverAuth), and can't sign other certificates.</item>
/// <item><b>Apple's rules for certificates from a root the user added:</b> a DNS name in the Subject Alternative
/// Name, serverAuth in Extended Key Usage, SHA-256, and a validity of at most 825 days (here 800).</item>
/// <item><b>No certificate store</b> is read or written: everything here is in memory and returned as PEM.</item>
/// </list>
/// </summary>
internal static partial class LocalCertificateAuthority
{
    /// <summary>How long both certificates are valid: under the 825 days Apple allows for a root the user added.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(800);

    /// <summary>Valid from a little before now, in case the iPhone's clock is slightly behind the PC's.</summary>
    public static readonly TimeSpan Backdate = TimeSpan.FromHours(1);

    public const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    public const string Suffix = ".local";

    /// <summary>A new name for this PC: <c>companion-</c>, six random letters or digits, <c>.local</c>. Says nothing about the PC or its owner.</summary>
    public static string RandomHostName()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789"; // No l, o, 0, 1: easy to read aloud.
        return "companion-" + RandomNumberGenerator.GetString(alphabet, 6) + Suffix;
    }

    /// <summary>One lowercase label under <c>.local</c> (letters, digits, inner hyphens): the only names a local certificate is made for.</summary>
    public static bool IsValidHostName(string? name) => name is not null && LocalName().IsMatch(name);

    /// <summary>
    /// Makes a root and a server certificate for <paramref name="hostName"/>. <paramref name="label"/> (e.g. the PC's
    /// name) only helps the owner recognize the root in the iPhone's settings; it is sanitized and shortened.
    /// </summary>
    public static LocalIdentity Create(string hostName, string label, DateTimeOffset now)
    {
        if (!IsValidHostName(hostName))
        {
            throw new ArgumentException("A local certificate is only made for one name under .local.", nameof(hostName));
        }

        var notBefore = now - Backdate;
        var notAfter = notBefore + Lifetime;

        // The root's key: never exported, disposed (destroyed) at the end of this method.
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signer = X509SignatureGenerator.CreateForECDsa(rootKey);
        var rootName = RootName(label, now);
        var rootRequest = new CertificateRequest(rootName, rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: true, pathLengthConstraint: 0, critical: true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        var rootKeyId = new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, critical: false);
        rootRequest.CertificateExtensions.Add(rootKeyId);

        // Signed with a generator, not CreateSelfSigned: the returned certificate never carries the key.
        using var root = rootRequest.Create(rootName, signer, notBefore, notAfter, NewSerialNumber());

        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var serverName = new X500DistinguishedNameBuilder();
        serverName.AddCommonName(hostName);
        var serverRequest = new CertificateRequest(serverName.Build(), serverKey, HashAlgorithmName.SHA256);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthenticationOid)], critical: false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(hostName);
        serverRequest.CertificateExtensions.Add(names.Build(critical: false));
        serverRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(serverRequest.PublicKey, critical: false));
        serverRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(rootKeyId));
        using var server = serverRequest.Create(rootName, signer, notBefore, notAfter, NewSerialNumber());

        return new LocalIdentity(
            hostName,
            root.ExportCertificatePem(),
            server.ExportCertificatePem(),
            serverKey.ExportPkcs8PrivateKeyPem(),
            now,
            new DateTimeOffset(server.NotAfter.ToUniversalTime(), TimeSpan.Zero));
    }

    /// <summary>The root's SHA-256 fingerprint as the iPhone shows it (Settings › General › About › Certificate Trust Settings, and the profile's details): hex pairs.</summary>
    public static string Fingerprint(X509Certificate2 root) =>
        string.Join(' ', root.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>"Companion on DESKTOP-AB12 (2026-11-14)": what the iPhone lists, so an older one is easy to tell apart and remove.</summary>
    private static X500DistinguishedName RootName(string label, DateTimeOffset now)
    {
        var shown = new string([.. label.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ' ')]).Trim();
        if (shown.Length == 0)
        {
            shown = "this PC";
        }

        var name = new X500DistinguishedNameBuilder();
        name.AddCommonName($"Companion on {shown[..Math.Min(shown.Length, 32)]} ({now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})");
        name.AddOrganizationName("Companion (this PC only)");
        return name.Build();
    }

    /// <summary>A random positive 16-byte serial number, unique per certificate.</summary>
    private static byte[] NewSerialNumber()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x01); // Positive, and no leading zero byte.
        return serial;
    }

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.local$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalName();
}
