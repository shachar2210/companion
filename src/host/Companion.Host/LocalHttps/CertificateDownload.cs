using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Companion.Core.Networking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Companion.Host.LocalHttps;

/// <summary>The link an iPhone opens (as a QR code on the PC) to get the root certificate, and until when it works.</summary>
internal sealed record CertificateDownloadLink(Uri Link, DateTimeOffset ExpiresAt, string Fingerprint)
{
    public override string ToString() => $"CertificateDownloadLink {{ ExpiresAt = {ExpiresAt:O}, Link = *** }}";
}

/// <summary>A download the owner asked for, or why there can't be one now.</summary>
internal sealed record CertificateDownloadResult(CertificateDownloadLink? Download, string? Problem);

internal sealed record CertificateDownloadOptions
{
    /// <summary>The endpoint phones use (the LAN address, or loopback for local tools); the link names it.</summary>
    public required LanEndpoint Endpoint { get; init; }

    /// <summary>Where to listen, when it isn't the endpoint itself (tests: a loopback stand-in for the LAN).</summary>
    public IPAddress? Listen { get; init; }

    /// <summary>0: any free port (the link says which).</summary>
    public int Port { get; init; }

    /// <summary>The root certificate (DER): public, the only thing ever served.</summary>
    public required byte[] Certificate { get; init; }

    public required string Fingerprint { get; init; }

    /// <summary>LAN access (an approved network); null on loopback.</summary>
    public ILanGate? Gate { get; init; }

    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(10);

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// Hands the local root certificate to an iPhone (Local HTTPS, M1.9). It must be plain HTTP: the iPhone doesn't trust
/// Companion's HTTPS until it has installed this very certificate, and telling the owner to click through a
/// certificate warning is not an option. So it is kept as small as possible:
/// <list type="bullet">
/// <item><b>One public file:</b> the root certificate (DER), at a random path. Everything else is 404: no page, no
/// app, no socket, no pairing. Nothing is accepted from the phone.</item>
/// <item><b>Only on request, briefly:</b> it opens when the owner shows the certificate QR code on the PC and closes
/// after <see cref="CertificateDownloadOptions.Lifetime"/> (10 minutes) or when the owner closes it.</item>
/// <item><b>Only on this LAN:</b> on the approved network (the same gate as the main listener) and from the same
/// subnet.</item>
/// <item><b>Integrity by the owner's eyes:</b> HTTP can be tampered with on the way, so the PC shows the certificate's
/// fingerprint and the owner compares it with the one the iPhone shows before trusting it.</item>
/// </list>
/// </summary>
internal sealed class CertificateDownloadServer : IAsyncDisposable
{
    public const string FileName = "Companion.cer";

    private readonly WebApplication _app;
    private readonly CertificateDownloadOptions _options;
    private readonly string _path;
    private ITimer? _expiry;
    private int _downloads;
    private volatile bool _closed;

    private CertificateDownloadServer(WebApplication app, CertificateDownloadOptions options, string path)
    {
        _app = app;
        _options = options;
        _path = path;
        ExpiresAt = options.Time.GetUtcNow() + options.Lifetime;
    }

    /// <summary>The iPhone downloaded the certificate (any thread).</summary>
    public event Action? Downloaded;

    public Uri Link { get; private set; } = new("http://127.0.0.1/");

    public DateTimeOffset ExpiresAt { get; }

    public int Downloads => Volatile.Read(ref _downloads);

    public bool IsOpen => !_closed && _options.Time.GetUtcNow() < ExpiresAt;

    public CertificateDownloadLink Describe() => new(Link, ExpiresAt, _options.Fingerprint);

    public static async Task<CertificateDownloadServer> StartAsync(CertificateDownloadOptions options, CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(CertificateDownloadServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
        var listen = options.Listen ?? options.Endpoint.Address;
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxConcurrentConnections = 8;
            kestrel.Limits.MaxRequestBodySize = 0;
            kestrel.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
            kestrel.Listen(listen, options.Port);
        });

        // 128 random bits in the path: other devices on the network can't stumble on it (it is public anyway).
        var path = $"/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))}/{FileName}";
        var server = new CertificateDownloadServer(builder.Build(), options, path);
        server._app.Run(server.HandleAsync);
        try
        {
            await server._app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await server._app.DisposeAsync().ConfigureAwait(false); // Nothing half-open stays behind.
            throw;
        }

        var port = new Uri(server._app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First()).Port;
        server.Link = new Uri($"http://{options.Endpoint.Address}:{port}{path}");
        server._expiry = options.Time.CreateTimer(_ => server.Close(), null, options.Lifetime, Timeout.InfiniteTimeSpan);
        return server;
    }

    /// <summary>Stops serving now; the link stops working.</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _ = _app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        if (_expiry is not null)
        {
            await _expiry.DisposeAsync().ConfigureAwait(false);
        }

        await _app.DisposeAsync().ConfigureAwait(false);
    }

    private async Task HandleAsync(HttpContext context)
    {
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
        response.Headers["Referrer-Policy"] = "no-referrer";

        // Off this network, or after it closed: no answer at all.
        if (!IsOpen || (_options.Gate is { } gate && !gate.IsOpen))
        {
            context.Abort();
            return;
        }

        if (!_options.Endpoint.AllowsPeer(context.Connection.RemoteIpAddress))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var request = context.Request;
        if (!(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) || request.Path.Value != _path || request.QueryString.HasValue)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Safari offers to install a certificate served with this type (a "configuration profile" on the iPhone).
        response.ContentType = "application/x-x509-ca-cert";
        response.ContentLength = _options.Certificate.Length;
        if (HttpMethods.IsGet(request.Method))
        {
            await response.Body.WriteAsync(_options.Certificate, context.RequestAborted).ConfigureAwait(false);
            Interlocked.Increment(ref _downloads);
            Downloaded?.Invoke();
        }
    }
}
