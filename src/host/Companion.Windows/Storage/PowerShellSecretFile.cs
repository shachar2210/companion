using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Windows.Storage;

/// <summary>The result of reading a <see cref="PowerShellSecretFile"/>. Never printed as a whole.</summary>
/// <param name="Secret">The secret; null when it could not be read.</param>
/// <param name="Problem">Why not, without any of the file's contents; null when read.</param>
public sealed record SecretRead(string? Secret, string? Problem)
{
    public override string ToString() => Problem is null ? "SecretRead(secret read)" : $"SecretRead({Problem})";
}

/// <summary>
/// A secret saved by PowerShell (<c>Read-Host -AsSecureString | ConvertFrom-SecureString</c>, as the
/// S1 script <c>Save-Dynv6Token.ps1</c> does): the hex text of a DPAPI blob of UTF-16 text, readable
/// only by this Windows user on this PC. Problems never quote the file's contents.
/// </summary>
[SupportedOSPlatform("windows")]
public static class PowerShellSecretFile
{
    public static SecretRead Read(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return new SecretRead(null, $"{path} does not exist");
            }

            text = File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SecretRead(null, $"could not read {path}: {ex.Message}");
        }

        return Decode(text, path);
    }

    internal static SecretRead Decode(string text, string source)
    {
        byte[] blob;
        try
        {
            blob = Convert.FromHexString(text);
        }
        catch (FormatException)
        {
            return new SecretRead(null, $"{source} is not a PowerShell secure string");
        }

        byte[]? plain = null;
        try
        {
            plain = ProtectedFile.UnprotectUnsalted(blob);
            var secret = Encoding.Unicode.GetString(plain);
            return secret.Length == 0 ? new SecretRead(null, $"{source} holds an empty secret") : new SecretRead(secret, null);
        }
        catch (CryptographicException)
        {
            return new SecretRead(null, $"{source} could not be decrypted (made by another Windows user or on another PC?)");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    /// <summary>What ConvertFrom-SecureString writes for <paramref name="secret"/>; for tests.</summary>
    internal static string Encode(string secret) =>
        Convert.ToHexString(ProtectedFile.ProtectUnsalted(Encoding.Unicode.GetBytes(secret))).ToLowerInvariant();
}
