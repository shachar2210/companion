using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Companion.Windows.Storage;

namespace Companion.Host.LocalHttps;

/// <summary>Companion's local certificate (M1.9): where it is kept.</summary>
internal sealed record LocalHttpsOptions(string Directory)
{
    public static string DefaultDirectory(string stateDirectory) => Path.Combine(stateDirectory, "local-https");
}

/// <summary>
/// What the owner may see about the local certificate: the name, the dates, and the root's fingerprint and name as
/// the iPhone shows them. Public facts only; never the key.
/// </summary>
internal sealed record LocalTrustInfo(string HostName, string Fingerprint, string RootName, DateTimeOffset Created, DateTimeOffset Expires);

internal sealed record StoredLocalIdentity(string HostName, string Root, string Chain, string Key, DateTimeOffset Created);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredLocalIdentity))]
internal sealed partial class LocalHttpsJson : JsonSerializerContext;

/// <summary>
/// The local certificate on disk (M1.9): one DPAPI file, <c>%LOCALAPPDATA%\Companion\local-https\certificate.dpapi</c>,
/// with the name, the root certificate (public), the server certificate and its key. Encrypted for this Windows user,
/// and any change to it makes it unreadable, so the root a phone is offered and the key that serves always belong
/// together. The root's key is never here: it no longer exists.
/// </summary>
internal sealed class LocalHttpsStore(string directory)
{
    private readonly ProtectedFile _file = new(Path.Combine(directory, "certificate.dpapi"), "local-https-certificate/v1");

    public string Directory { get; } = directory;

    public bool HasCertificate => File.Exists(_file.Path);

    public StoredLocalIdentity? Read(out string? problem)
    {
        var read = _file.Read();
        problem = read.Problem;
        if (read.Data is null)
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize(read.Data, LocalHttpsJson.Default.StoredLocalIdentity);
            if (stored is null || !LocalCertificateAuthority.IsValidHostName(stored.HostName))
            {
                problem = _file.Quarantine("its contents aren't a local certificate");
                return null;
            }

            return stored;
        }
        catch (JsonException)
        {
            problem = _file.Quarantine("its contents aren't readable");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(read.Data);
        }
    }

    /// <summary>Saves a new identity in one atomic write (the previous one, if any, is replaced as a whole).</summary>
    public void Save(LocalIdentity identity)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new StoredLocalIdentity(identity.HostName, identity.RootPem, identity.ChainPem, identity.KeyPem, identity.Created),
            LocalHttpsJson.Default.StoredLocalIdentity);
        try
        {
            _file.Write(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

/// <summary>
/// Local HTTPS (M1.9, experimental; <c>docs/local-https.md</c>): this PC's own certificate for its <c>.local</c> name,
/// made by a single-use root that each iPhone installs and trusts by the owner's own steps. No account, no internet.
/// <list type="bullet">
/// <item>Made only when the owner asks (<see cref="Create"/>); never replaced without being asked to.</item>
/// <item>Checked on every load: valid now, for its name, for TLS servers, and really signed by the stored root
/// (verified in memory against that root alone, never with a certificate store).</item>
/// <item>No renewal without the owner: a new certificate needs a new root, which each iPhone must install again.
/// Replacing keeps the name, so the phone's address, Home Screen app and pairing stay the same.</item>
/// </list>
/// </summary>
internal sealed class LocalCertificate
{
    /// <summary>The Overview and Settings warn this long before the certificate expires.</summary>
    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(30);

    private readonly TimeProvider _time;

    public LocalCertificate(LocalHttpsOptions options, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        Store = new LocalHttpsStore(options.Directory);
    }

    public LocalHttpsStore Store { get; }

    public bool Exists => Store.HasCertificate;

    /// <summary>The certificate to serve, checked; problems are <see cref="InvalidOperationException"/>s in plain words.</summary>
    public (TlsCertificate Tls, LocalTrustInfo Info) Load()
    {
        var stored = Read();
        using var root = LoadRoot(stored);
        var info = Describe(stored, root);
        TlsCertificate tls;
        try
        {
            tls = TlsCertificate.LoadPem(stored.Chain, stored.Key, _time.GetUtcNow());
        }
        catch (InvalidOperationException ex) when (_time.GetUtcNow() >= info.Expires)
        {
            throw new InvalidOperationException($"this PC's local certificate expired on {info.Expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}. Make a new one in Settings › Connection; each iPhone then installs it again", ex);
        }

        if (!tls.HostName.Equals(stored.HostName, StringComparison.OrdinalIgnoreCase) || !IssuedBy(tls.Certificate, root, _time.GetUtcNow()))
        {
            tls.Dispose();
            throw new InvalidOperationException("the saved local certificate doesn't match its root. Make a new one in Settings › Connection");
        }

        return (tls, info);
    }

    /// <summary>The public facts (null when there is no certificate, or it can't be read: see <paramref name="problem"/>).</summary>
    public LocalTrustInfo? Describe(out string? problem)
    {
        var stored = Store.Read(out problem);
        if (stored is null)
        {
            return null;
        }

        try
        {
            using var root = LoadRoot(stored);
            return Describe(stored, root);
        }
        catch (InvalidOperationException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>The root certificate (DER) an iPhone installs. Public; null with a problem when there is none.</summary>
    public byte[]? RootCertificate(out string? problem)
    {
        var stored = Store.Read(out problem);
        if (stored is null)
        {
            problem ??= "this PC has no local certificate yet";
            return null;
        }

        try
        {
            using var root = LoadRoot(stored);
            return root.RawData;
        }
        catch (InvalidOperationException ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Makes this PC's local certificate (the owner asked). With <paramref name="replace"/>, a new pair replaces the
    /// current one under the same name; without it, an existing certificate is never touched. Returns its public facts.
    /// </summary>
    public LocalTrustInfo Create(string label, bool replace)
    {
        string? hostName = null;
        if (Store.HasCertificate)
        {
            var existing = Store.Read(out _);
            if (!replace && existing is not null)
            {
                throw new InvalidOperationException("this PC already has a local certificate; replacing it must be asked for");
            }

            hostName = existing?.HostName; // Same name: the phone's address, Home Screen app and pairing stay.
        }

        var identity = LocalCertificateAuthority.Create(hostName ?? LocalCertificateAuthority.RandomHostName(), label, _time.GetUtcNow());
        Store.Save(identity);
        return Describe(out var problem) ?? throw new InvalidOperationException(problem ?? "the new local certificate couldn't be read back");
    }

    /// <summary>True when <paramref name="server"/> chains to <paramref name="root"/> alone, for TLS servers, at <paramref name="now"/>; no certificate store is used.</summary>
    internal static bool IssuedBy(X509Certificate2 server, X509Certificate2 root, DateTimeOffset now)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(LocalCertificateAuthority.ServerAuthenticationOid));
        try
        {
            return chain.Build(server)
                && chain.ChainElements.Count == 2
                && chain.ChainElements[^1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData);
        }
        finally
        {
            foreach (var element in chain.ChainElements)
            {
                if (!ReferenceEquals(element.Certificate, server) && !ReferenceEquals(element.Certificate, root))
                {
                    element.Certificate.Dispose();
                }
            }
        }
    }

    private StoredLocalIdentity Read() =>
        Store.Read(out var problem) ?? throw new InvalidOperationException(problem ?? "this PC has no local certificate yet. Make one in Settings › Connection");

    private static X509Certificate2 LoadRoot(StoredLocalIdentity stored)
    {
        try
        {
            return X509Certificate2.CreateFromPem(stored.Root);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException("the saved local root certificate is damaged. Make a new one in Settings › Connection", ex);
        }
    }

    private static LocalTrustInfo Describe(StoredLocalIdentity stored, X509Certificate2 root) => new(
        stored.HostName,
        LocalCertificateAuthority.Fingerprint(root),
        root.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
        stored.Created,
        new DateTimeOffset(root.NotAfter.ToUniversalTime(), TimeSpan.Zero));
}
