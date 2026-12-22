using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Core.Notifications;

/// <summary>
/// Notifications (M2.4): Web Push to the phone's Home Screen app. The wire limits and codes; keep in sync with the
/// fixtures' <c>notifications</c> section (the contract tests check it).
/// </summary>
public static class PushProtocol
{
    /// <summary>A P-256 public key in uncompressed form (65 bytes), as base64url without padding.</summary>
    public const int KeyLength = 87;

    /// <summary>A subscription's authentication secret (16 bytes), as base64url without padding.</summary>
    public const int AuthLength = 22;

    public const int MaxEndpointLength = 1024;

    /// <summary>A phone asks for a test notification at most this often.</summary>
    public static readonly TimeSpan TestInterval = TimeSpan.FromSeconds(30);

    /// <summary>The push services the PC sends to ('*.' matches any subdomain): Apple's, Google's, Mozilla's, Microsoft's.</summary>
    public static IReadOnlyList<string> Services { get; } = ["*.push.apple.com", "fcm.googleapis.com", "updates.push.services.mozilla.com", "*.notify.windows.com"];

    public static class Errors
    {
        /// <summary>The subscription's endpoint isn't on a push service the PC sends to.</summary>
        public const string UnsupportedService = "unsupported_service";

        public const string Failed = "failed";

        public static IReadOnlyList<string> All { get; } = [UnsupportedService, Failed];
    }
}

/// <summary>
/// Which push endpoints the PC posts to (M2.4). A phone hands over the endpoint its browser was given; the PC posts only to
/// a known push service over HTTPS on port 443, never to an address of the phone's choosing (no requests into the LAN, to
/// this PC or anywhere else).
/// </summary>
public static class PushEndpoints
{
    public static bool IsAllowed(string? endpoint)
    {
        if (endpoint is null || endpoint.Length > PushProtocol.MaxEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || uri.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        foreach (var service in PushProtocol.Services)
        {
            if (service.StartsWith("*.", StringComparison.Ordinal)
                ? host.EndsWith(service[1..], StringComparison.Ordinal) && host.Length > service.Length - 1
                : host == service)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The origin a VAPID token names as its audience: the endpoint's scheme and host.</summary>
    public static string Audience(string endpoint)
    {
        var uri = new Uri(endpoint);
        return $"{uri.Scheme}://{uri.IdnHost}";
    }
}

/// <summary>
/// Message encryption for Web Push (RFC 8291, the <c>aes128gcm</c> content coding of RFC 8188): only the phone that made
/// the subscription can read a notification's text; the push service in between sees bytes.
/// </summary>
public static class WebPushEncryption
{
    /// <summary>The record size Companion declares (one record: a notification is far smaller).</summary>
    public const int RecordSize = 4096;

    /// <summary>The longest text one record carries: the record size less the padding delimiter and the 16-byte tag.</summary>
    public const int MaxPlaintext = RecordSize - 17;

    /// <summary>
    /// The encrypted body for a subscription's public key (<paramref name="uaPublic"/>, 65 bytes) and authentication secret
    /// (16 bytes). A new key pair and salt are made for every message; tests pass their own to check the RFC's example.
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> uaPublic, ReadOnlySpan<byte> authSecret, ECDiffieHellman? serverKey = null, byte[]? salt = null)
    {
        if (plaintext.Length > MaxPlaintext)
        {
            throw new ArgumentException("The notification is too long for one record.", nameof(plaintext));
        }

        if (authSecret.Length != 16)
        {
            throw new ArgumentException("The authentication secret must be 16 bytes.", nameof(authSecret));
        }

        using var own = serverKey is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var key = serverKey ?? own!;
        salt ??= RandomNumberGenerator.GetBytes(16);
        var asPublic = PushKeys.Uncompressed(key.ExportParameters(includePrivateParameters: false));
        using var ua = ECDiffieHellman.Create(PushKeys.PublicParameters(uaPublic));
        var ecdhSecret = key.DeriveRawSecretAgreement(ua.PublicKey);

        // IKM = HKDF(salt = auth_secret, IKM = ecdh_secret, info = "WebPush: info" 0x00 ua_public as_public, L = 32)
        var keyInfo = Concat("WebPush: info\0"u8, uaPublic, asPublic);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret.ToArray(), keyInfo);

        // RFC 8188: PRK = HKDF-Extract(salt, IKM); CEK and NONCE from it.
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        // One record, the last: the text, then the delimiter 0x02 (no further padding).
        var record = new byte[plaintext.Length + 1];
        plaintext.CopyTo(record);
        record[^1] = 0x02;

        // The header: salt (16), record size (4, big-endian), key id length (1), key id (the server's public key).
        var body = new byte[16 + 4 + 1 + asPublic.Length + record.Length + 16];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), RecordSize);
        body[20] = (byte)asPublic.Length;
        asPublic.CopyTo(body, 21);
        var cipher = body.AsSpan(21 + asPublic.Length, record.Length);
        var tag = body.AsSpan(21 + asPublic.Length + record.Length, 16);
        using var aes = new AesGcm(cek, 16);
        aes.Encrypt(nonce, record, cipher, tag);
        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(ikm);
        CryptographicOperations.ZeroMemory(prk);
        CryptographicOperations.ZeroMemory(cek);
        return body;
    }

    private static byte[] Concat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c)
    {
        var result = new byte[a.Length + b.Length + c.Length];
        a.CopyTo(result);
        b.CopyTo(result.AsSpan(a.Length));
        c.CopyTo(result.AsSpan(a.Length + b.Length));
        return result;
    }
}

/// <summary>P-256 keys as Web Push writes them: 65-byte uncompressed points (0x04, X, Y), in base64url.</summary>
public static class PushKeys
{
    /// <summary>Whether <paramref name="value"/> is a P-256 public key in base64url: 87 characters, 65 bytes, starting with 0x04.</summary>
    public static bool IsPublicKey(string? value)
    {
        if (value is not { Length: PushProtocol.KeyLength } || !value.All(IsBase64UrlChar))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[66];
        return Base64Url.TryDecodeFromChars(value, bytes, out var written) && written == 65 && bytes[0] == 0x04;
    }

    /// <summary>Whether <paramref name="value"/> is a 16-byte authentication secret in base64url (22 characters).</summary>
    public static bool IsAuthSecret(string? value)
    {
        if (value is not { Length: PushProtocol.AuthLength } || !value.All(IsBase64UrlChar))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[17];
        return Base64Url.TryDecodeFromChars(value, bytes, out var written) && written == 16;
    }

    public static byte[] Uncompressed(ECParameters parameters)
    {
        var point = new byte[65];
        point[0] = 0x04;
        parameters.Q.X!.CopyTo(point, 1);
        parameters.Q.Y!.CopyTo(point, 33);
        return point;
    }

    /// <summary>The parameters of a public key given as a 65-byte uncompressed point. Throws for anything else.</summary>
    public static ECParameters PublicParameters(ReadOnlySpan<byte> point)
    {
        if (point.Length != 65 || point[0] != 0x04)
        {
            throw new CryptographicException("Not an uncompressed P-256 point.");
        }

        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33].ToArray(), Y = point[33..65].ToArray() },
        };
    }

    private static bool IsBase64UrlChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
}

/// <summary>
/// The PC's identity towards push services (VAPID, RFC 8292): a P-256 key pair the phone subscribes with, and the signed
/// token (a JWT, ES256) every request carries. Apple's service takes a token that names the service's origin as audience,
/// expires at most a day ahead, and has a subject that is a URL or a <c>mailto:</c>; it asks senders not to make a new one
/// more often than hourly, so a token is kept and reused for most of its 12 hours.
/// </summary>
public sealed class VapidIdentity : IDisposable
{
    /// <summary>
    /// The token's subject. A self-hosted PC has no contact address of its own, and Companion never sends the owner's
    /// e-mail address to a push service: this is a fixed address at a domain reserved for examples.
    /// </summary>
    public const string Subject = "mailto:companion@example.com";

    /// <summary>How long a token is valid (Apple: at most one day).</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    /// <summary>A kept token is replaced once less than this is left of it.</summary>
    public static readonly TimeSpan TokenRenewal = TimeSpan.FromHours(1);

    private readonly ECDsa _key;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    private VapidIdentity(ECDsa key)
    {
        _key = key;
        PublicKey = Base64Url.EncodeToString(PushKeys.Uncompressed(key.ExportParameters(includePrivateParameters: false)));
    }

    /// <summary>The public key (base64url, 87 characters): the phone's <c>applicationServerKey</c>.</summary>
    public string PublicKey { get; }

    public static VapidIdentity Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>From a stored private key (PKCS#8); throws <see cref="CryptographicException"/> when it isn't a P-256 key.</summary>
    public static VapidIdentity FromPrivateKey(ReadOnlySpan<byte> pkcs8)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            if (key.KeySize != 256)
            {
                throw new CryptographicException("Not a P-256 key.");
            }

            return new VapidIdentity(key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>The private key (PKCS#8), for the PC's protected store only.</summary>
    public byte[] ExportPrivateKey() => _key.ExportPkcs8PrivateKey();

    /// <summary>The <c>Authorization</c> header's value for a request to <paramref name="endpoint"/>: <c>vapid t=…, k=…</c>.</summary>
    public string Authorization(string endpoint, DateTimeOffset now) => $"vapid t={Token(PushEndpoints.Audience(endpoint), now)}, k={PublicKey}";

    /// <summary>A token for <paramref name="audience"/>: the kept one while it has more than an hour left, else a new one.</summary>
    public string Token(string audience, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_tokens.TryGetValue(audience, out var kept) && kept.Expires - now > TokenRenewal)
            {
                return kept.Token;
            }

            var expires = now + TokenLifetime;
            var header = Base64Url.EncodeToString("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"u8);
            var claims = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
                $"{{\"aud\":\"{audience}\",\"exp\":{expires.ToUnixTimeSeconds()},\"sub\":\"{Subject}\"}}"));
            var signed = header + "." + claims;
            var signature = _key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var token = signed + "." + Base64Url.EncodeToString(signature);
            _tokens[audience] = (token, expires);
            return token;
        }
    }

    public void Dispose() => _key.Dispose();
}
