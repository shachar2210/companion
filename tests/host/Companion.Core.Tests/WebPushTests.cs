using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Companion.Core.Notifications;

namespace Companion.Core.Tests;

/// <summary>
/// M2.4 notifications: the payload encryption (RFC 8291) against the RFC's own worked example, the VAPID token (RFC 8292)
/// as Apple's push service takes it, the key checks, and the push store's format. Nothing here reaches a push service.
/// </summary>
public sealed class WebPushTests
{
    // RFC 8291, Section 5 and Appendix A.
    private const string RfcPlaintext = "When I grow up, I want to be a watermelon";
    private const string AsPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string AsPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string UaPrivate = "q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94";
    private const string UaPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";

    private const string RfcBody =
        "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27ml" +
        "mlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPT" +
        "pK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    private const string RfcCiphertext = "8pfeW0KbunFT06SuDKoJH9Ql87S1QUrdirN6GcG7sFz1y1sqLgVi1VhjVkHsUoEsbI_0LpXMuGvnzQ";

    [Fact]
    public void Encryption_matches_the_RFC_8291_example_byte_for_byte()
    {
        Assert.Equal(RfcPlaintext, Encoding.UTF8.GetString(Base64Url.DecodeFromChars("V2hlbiBJIGdyb3cgdXAsIEkgd2FudCB0byBiZSBhIHdhdGVybWVsb24")));
        using var server = Key(AsPrivate, AsPublic);

        var body = WebPushEncryption.Encrypt(Encoding.UTF8.GetBytes(RfcPlaintext), Base64Url.DecodeFromChars(UaPublic), Base64Url.DecodeFromChars(AuthSecret), server, Base64Url.DecodeFromChars(Salt));

        Assert.Equal(RfcBody, Base64Url.EncodeToString(body));
        Assert.Equal(Base64Url.DecodeFromChars(RfcCiphertext), body[86..]);
        Assert.Equal(86, 16 + 4 + 1 + 65); // salt, record size, key id length, the server's key: the RFC's 86-octet header.
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)));
        Assert.Equal(65, body[20]);
        Assert.Equal(Base64Url.DecodeFromChars(AsPublic), body[21..86]);
    }

    [Fact]
    public void Only_the_subscription_reads_a_message_and_every_message_has_a_new_key_and_salt()
    {
        using var phone = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = RandomNumberGenerator.GetBytes(16);
        var uaPublic = PushKeys.Uncompressed(phone.ExportParameters(false));
        var text = "{\"title\":\"From PC\",\"body\":\"2 photos are waiting. Tap to receive them.\",\"tag\":\"companion-waiting\"}"u8.ToArray();

        var first = WebPushEncryption.Encrypt(text, uaPublic, auth);
        var second = WebPushEncryption.Encrypt(text, uaPublic, auth);

        Assert.Equal(text, PushDecryption.Decrypt(first, phone, auth));
        Assert.Equal(text, PushDecryption.Decrypt(second, phone, auth));
        Assert.NotEqual(first[..16], second[..16]); // New salt.
        Assert.NotEqual(first[21..86], second[21..86]); // New server key.

        // Another phone, or the right phone with the wrong secret, can't read it.
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Assert.ThrowsAny<CryptographicException>(() => PushDecryption.Decrypt(first, other, auth));
        Assert.ThrowsAny<CryptographicException>(() => PushDecryption.Decrypt(first, phone, RandomNumberGenerator.GetBytes(16)));
    }

    [Fact]
    public void A_notification_too_long_for_one_record_or_a_wrong_key_is_refused()
    {
        using var phone = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = PushKeys.Uncompressed(phone.ExportParameters(false));
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt(new byte[WebPushEncryption.MaxPlaintext + 1], uaPublic, new byte[16]));
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt("x"u8, uaPublic, new byte[15]));
        var notOnTheCurve = (byte[])uaPublic.Clone();
        notOnTheCurve[40] ^= 0x55;
        // Windows reports a point off the curve as PlatformNotSupportedException; either way nothing is encrypted to it.
        Assert.True(Throws(() => WebPushEncryption.Encrypt("x"u8, notOnTheCurve, new byte[16])) is CryptographicException or PlatformNotSupportedException);
        Assert.ThrowsAny<CryptographicException>(() => WebPushEncryption.Encrypt("x"u8, uaPublic[1..], new byte[16]));
    }

    [Fact]
    public void The_VAPID_token_names_the_service_expires_within_a_day_has_a_mailto_subject_and_verifies()
    {
        using var identity = VapidIdentity.Create();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        var authorization = identity.Authorization("https://web.push.apple.com/QGuQyavXutnMH-qfa3SIGrNAlbyyyiZXQoyFZ2jL", now);

        Assert.StartsWith("vapid t=", authorization, StringComparison.Ordinal);
        Assert.EndsWith($", k={identity.PublicKey}", authorization, StringComparison.Ordinal);
        Assert.True(PushKeys.IsPublicKey(identity.PublicKey));
        var token = authorization["vapid t=".Length..authorization.IndexOf(',', StringComparison.Ordinal)];
        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Equal("{\"typ\":\"JWT\",\"alg\":\"ES256\"}", Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0])));
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
        Assert.Equal("https://web.push.apple.com", claims.RootElement.GetProperty("aud").GetString());
        var expires = DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal(now + VapidIdentity.TokenLifetime, expires);
        Assert.True(expires - now <= TimeSpan.FromDays(1)); // Apple refuses tokens that expire more than a day ahead.
        Assert.Equal("mailto:companion@example.com", claims.RootElement.GetProperty("sub").GetString());
        Assert.StartsWith("mailto:", VapidIdentity.Subject, StringComparison.Ordinal);
        Assert.DoesNotContain(' ', VapidIdentity.Subject); // Apple refuses "mailto: <address>".

        // The signature (ES256, r || s) verifies with the public key the phone subscribed with.
        using var verifier = ECDsa.Create(PushKeys.PublicParameters(Base64Url.DecodeFromChars(identity.PublicKey)));
        var signature = Base64Url.DecodeFromChars(parts[2]);
        Assert.Equal(64, signature.Length);
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void A_token_is_reused_until_less_than_an_hour_of_it_is_left_and_kept_apart_per_service()
    {
        using var identity = VapidIdentity.Create();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var first = identity.Token("https://web.push.apple.com", now);

        Assert.Equal(first, identity.Token("https://web.push.apple.com", now + TimeSpan.FromHours(10.9)));
        Assert.NotEqual(first, identity.Token("https://web.push.apple.com", now + TimeSpan.FromHours(11.1)));
        Assert.NotEqual(first, identity.Token("https://fcm.googleapis.com", now));
        Assert.Equal("https://web.push.apple.com", PushEndpoints.Audience("https://web.push.apple.com/QGuQ?x=1"));
    }

    [Fact]
    public void The_identity_survives_the_store_and_a_key_of_another_curve_is_refused()
    {
        using var identity = VapidIdentity.Create();
        var stored = identity.ExportPrivateKey();

        using var again = VapidIdentity.FromPrivateKey(stored);

        Assert.Equal(identity.PublicKey, again.PublicKey);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.ThrowsAny<CryptographicException>(() => VapidIdentity.FromPrivateKey(p384.ExportPkcs8PrivateKey()));
        Assert.ThrowsAny<CryptographicException>(() => VapidIdentity.FromPrivateKey(new byte[40]));
    }

    [Theory]
    [InlineData(UaPublic, true)]
    [InlineData(AsPublic, true)]
    [InlineData("ACVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", false)] // Not uncompressed (0x00).
    [InlineData("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw", false)] // One character short.
    [InlineData("BCVxsr7N+eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", false)] // Base64, not base64url.
    [InlineData("", false)]
    public void A_subscription_key_must_be_an_uncompressed_P256_point_in_base64url(string key, bool valid)
    {
        Assert.Equal(valid, PushKeys.IsPublicKey(key));
    }

    [Theory]
    [InlineData(AuthSecret, true)]
    [InlineData("BTBZMqHH6r4Tts7J_aSIg", false)]
    [InlineData("BTBZMqHH6r4Tts7J_aSIggA", false)]
    [InlineData("BTBZMqHH6r4Tts7J/aSIgg", false)]
    public void An_authentication_secret_is_16_bytes_in_base64url(string auth, bool valid)
    {
        Assert.Equal(valid, PushKeys.IsAuthSecret(auth));
    }

    [Fact]
    public void The_push_store_keeps_the_key_and_one_good_subscription_per_device()
    {
        var created = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        var good = new PushSubscription("device-a-0123456789", "https://web.push.apple.com/QGuQ", UaPublic, AuthSecret, created);
        var newer = good with { Endpoint = "https://web.push.apple.com/NEWER", Created = created.AddMinutes(5) };
        var elsewhere = new PushSubscription("device-b-0123456789", "https://push.example.net/x", UaPublic, AuthSecret, created);
        var key = RandomNumberGenerator.GetBytes(138);

        var read = PushStoreFormat.Deserialize(PushStoreFormat.Serialize(new PushStoreContents(key, [good, newer, elsewhere])));

        Assert.Null(read.Problem);
        Assert.Equal(key, read.PrivateKey);
        Assert.Equal([newer], read.Subscriptions); // The latest of a device; never an endpoint the PC wouldn't post to.
        Assert.DoesNotContain(AuthSecret, good.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("web.push", good.ToString(), StringComparison.Ordinal);

        Assert.NotNull(PushStoreFormat.Deserialize("{"u8).Problem);
        Assert.NotNull(PushStoreFormat.Deserialize("{\"version\":2}"u8).Problem);
        Assert.Empty(PushStoreFormat.Deserialize("{\"version\":1}"u8).Subscriptions);
    }

    private static Exception? Throws(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static ECDiffieHellman Key(string privateKey, string publicKey)
    {
        var point = Base64Url.DecodeFromChars(publicKey);
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Base64Url.DecodeFromChars(privateKey),
            Q = new ECPoint { X = point[1..33], Y = point[33..65] },
        });
    }
}

/// <summary>What a browser does with a push message (RFC 8291): the tests' way to read what the PC sends.</summary>
internal static class PushDecryption
{
    public static byte[] Decrypt(byte[] body, ECDiffieHellman phone, byte[] authSecret)
    {
        var salt = body[..16];
        var idLength = body[20];
        var serverPublic = body[21..(21 + idLength)];
        var cipher = body[(21 + idLength)..^16];
        var tag = body[^16..];
        var uaPublic = PushKeys.Uncompressed(phone.ExportParameters(false));
        using var server = ECDiffieHellman.Create(PushKeys.PublicParameters(serverPublic));
        var secret = phone.DeriveRawSecretAgreement(server.PublicKey);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(uaPublic).Concat(serverPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, authSecret, keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        var record = new byte[cipher.Length];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher, tag, record);
        var end = Array.LastIndexOf(record, (byte)0x02);
        if (end < 0 || record.AsSpan(end + 1).ContainsAnyExcept((byte)0))
        {
            throw new CryptographicException("No last-record delimiter.");
        }

        return record[..end];
    }
}
