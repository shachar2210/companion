using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Companion.Windows.Storage;

namespace Companion.Host.Https;

/// <summary>What Companion remembers about its renewals (no secrets): for backoff, the rate-limit guard and ARI.</summary>
internal sealed record RenewalState
{
    public string? HostName { get; init; }

    public DateTimeOffset? LastAttempt { get; init; }

    /// <summary>Failed attempts in a row; reset by a success.</summary>
    public int Failures { get; init; }

    /// <summary>No automatic attempt before this (backoff, or the CA's Retry-After).</summary>
    public DateTimeOffset? NextAttempt { get; init; }

    /// <summary>The CA said "rate limited" until then: not even a manual attempt before it.</summary>
    public DateTimeOffset? RateLimitedUntil { get; init; }

    /// <summary>The last failure, in words for the owner (no secrets).</summary>
    public string? LastProblem { get; init; }

    /// <summary>When certificates were issued for this name (the most recent 10): the weekly guard counts them.</summary>
    public IReadOnlyList<DateTimeOffset> Issued { get; init; } = [];

    /// <summary>The CA's suggested renewal window (ARI) for the current certificate, when it offers one.</summary>
    public DateTimeOffset? WindowStart { get; init; }

    public DateTimeOffset? WindowEnd { get; init; }

    /// <summary>When to ask for the window again (the CA's Retry-After, or 12 hours).</summary>
    public DateTimeOffset? NextWindowCheck { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(RenewalState))]
[JsonSerializable(typeof(StoredCertificate))]
[JsonSerializable(typeof(StoredAccount))]
internal sealed partial class ManagedHttpsJson : JsonSerializerContext;

internal sealed record StoredCertificate(string Chain, string Key);

internal sealed record StoredAccount(string Directory, string Key, string? Url);

/// <summary>
/// Companion's own HTTPS material (M1.7), in <c>%LOCALAPPDATA%\Companion\https</c>, outside the app folder:
/// <list type="bullet">
/// <item><c>certificate.dpapi</c>: the chain and its private key, encrypted together with DPAPI for this
/// Windows user (one file, so they are always replaced together);</item>
/// <item><c>acme-account.dpapi</c>: the Let's Encrypt account key and address (DPAPI);</item>
/// <item><c>dynv6-token.dpapi</c>: the dynv6 token (DPAPI);</item>
/// <item><c>renewal.json</c>: when renewals happened or failed. No secrets.</item>
/// </list>
/// The key and token are never written in plain text; nothing here is ever logged.
/// </summary>
internal sealed class ManagedHttpsStore(string directory)
{
    private readonly ProtectedFile _certificate = new(Path.Combine(directory, "certificate.dpapi"), "https-certificate/v1");
    private readonly ProtectedFile _account = new(Path.Combine(directory, "acme-account.dpapi"), "acme-account/v1");
    private readonly ProtectedFile _token = new(Path.Combine(directory, "dynv6-token.dpapi"), "dynv6-token/v1");
    private readonly string _statePath = Path.Combine(directory, "renewal.json");

    public string Directory { get; } = directory;

    public bool HasCertificate => File.Exists(_certificate.Path);

    public bool HasToken => File.Exists(_token.Path);

    // ---- Certificate

    public StoredCertificate? ReadCertificate(out string? problem) => ReadJson(_certificate, ManagedHttpsJson.Default.StoredCertificate, out problem);

    public void SaveCertificate(string chainPem, string keyPem) =>
        WriteJson(_certificate, new StoredCertificate(chainPem, keyPem), ManagedHttpsJson.Default.StoredCertificate);

    // ---- ACME account

    public StoredAccount? ReadAccount(out string? problem) => ReadJson(_account, ManagedHttpsJson.Default.StoredAccount, out problem);

    public void SaveAccount(StoredAccount account) => WriteJson(_account, account, ManagedHttpsJson.Default.StoredAccount);

    // ---- dynv6 token

    public string? ReadToken(out string? problem)
    {
        var read = _token.Read();
        problem = read.Problem;
        if (read.Data is null)
        {
            problem ??= "no dynv6 token is saved";
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(read.Data);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(read.Data);
        }
    }

    public void SaveToken(string token)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var bytes = Encoding.UTF8.GetBytes(token);
        try
        {
            _token.Write(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    // ---- Renewal state (not secret)

    public RenewalState ReadState()
    {
        try
        {
            return File.Exists(_statePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(_statePath), ManagedHttpsJson.Default.RenewalState) ?? new RenewalState()
                : new RenewalState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new RenewalState(); // Losing it only forgets backoff timing; the CA's own limits still apply.
        }
    }

    public void SaveState(RenewalState state)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var temporary = _statePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, ManagedHttpsJson.Default.RenewalState));
        File.Move(temporary, _statePath, overwrite: true);
    }

    private static T? ReadJson<T>(ProtectedFile file, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, out string? problem)
        where T : class
    {
        var read = file.Read();
        problem = read.Problem;
        if (read.Data is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(read.Data, type);
        }
        catch (JsonException)
        {
            problem = file.Quarantine("its contents aren't readable");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(read.Data);
        }
    }

    private void WriteJson<T>(ProtectedFile file, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, type);
        try
        {
            file.Write(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
