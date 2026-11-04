using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Core.Pairing;

internal static class SecureTokens
{
    /// <summary>A base64url string carrying <paramref name="byteCount"/> bytes of CSPRNG output.</summary>
    public static string Create(int byteCount) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(byteCount));

    /// <summary>A uniformly random six-digit confirmation code, e.g. "048213".</summary>
    public static string CreateSixDigitCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>A uniformly random code of <paramref name="digits"/> decimal digits (the pairing code typed on the phone).</summary>
    public static string CreateDigits(int digits)
    {
        var builder = new StringBuilder(digits);
        for (var i = 0; i < digits; i++)
        {
            builder.Append((char)('0' + RandomNumberGenerator.GetInt32(0, 10)));
        }

        return builder.ToString();
    }

    public static bool FixedTimeEquals(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));

    /// <summary>True for a base64url string of 16-128 characters, the shape of every id and secret the host issues.</summary>
    public static bool IsToken(string? value) =>
        value is { Length: >= 16 and <= 128 } && value.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_');

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}
