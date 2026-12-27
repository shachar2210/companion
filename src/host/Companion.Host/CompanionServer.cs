using Companion.Core.Buttons;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using Companion.Core.Clipboard;
using Companion.Core.Context;
using Companion.Core.Input;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Core.Protocol;
using Companion.Core.Screen;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Companion.Host;

/// <summary>
/// The local server: serves the phone web client and the control WebSocket, restricts who may
/// connect (approved network, same-subnet peers, Host and Origin allowlists) and owns pairing and
/// session state.
/// </summary>
public sealed class CompanionServer : IAsyncDisposable
{
    private const string WebClientMissingMessage =
        "The Companion web client has not been built. Run `npm run build` in the repository root, then restart the host.";

    private readonly WebApplication _app;
    private readonly CompanionServerOptions _options;
    private readonly TimeProvider _time;
    private volatile string[] _allowedHosts = [];
    private readonly Lock _retryGate = new();
    private readonly Lock _stallGate = new();
    private readonly KeyboardLabArchive? _lab;
    private ITimer? _saveRetry;

    private CompanionServer(WebApplication app, CompanionServerOptions options, IInputController input, TimeProvider time)
    {
        _app = app;
        // A host that can't tell which app is in front never offers the context feature (M1.5), and one that can't
        // capture the screen never offers Screen Preview (M2.1).
        var features = options.Features
            .Where(f => f != Feature.Context || options.Foreground is not null)
            .Where(f => f != Feature.Screen || options.ScreenCapture is not null)
            .Where(f => f != Feature.Photos || options.Photos is not null)
            .Where(f => f != Feature.Files || options.Outbox is not null)
            .Where(f => f != Feature.Notifications || (options.PushStore is not null && options.PushTransport is not null))
            .Where(f => f != Feature.Buttons || options.Buttons is not null)
            .Where(f => f != Feature.Media || options.Media is not null)
            .Where(f => f != Feature.Power || options.Power is not null);
        _options = options with { Features = [.. features] };
        _time = time;

        Clock = new HostClock(time);
        StallMonitor = new HostStallMonitor(time, watching: false);
        Input = new InputDispatcher(input, time);
        Pairing = new PairingService(time, options.PairingTicketLifetime);
        // The development transport never touches the store: trust from it stays in memory and dies with the process.
        Devices = options.Tls is null
            ? new DeviceRegistry(time, options.DeviceTrust ?? DeviceTrustPolicy.Development)
            : new DeviceRegistry(time, options.DeviceTrust ?? DeviceTrustPolicy.Persistent, options.DeviceStore);
        Sessions = new SessionManager(Input, options.MaxConnections);

        // Stalls are only looked for while a phone is connected to hear of them (its pongs carry them): with
        // nobody connected, the host has no timer of its own running several times a second.
        Sessions.Activated += _ => WatchStallsWhileConnected();
        Sessions.Ended += _ => WatchStallsWhileConnected();
        BaseUri = new Uri("http://127.0.0.1/");
        Devices.Resumed += StopSaveRetries;
        _lab = options.KeyboardLabDirectory is { } lab ? new KeyboardLabArchive(lab) : null;
        if (options.Foreground is { } foreground)
        {
            // Only the session in control hears which app is in front; it reads the latest when it sends.
            Apps = new AppContextMonitor(foreground, time, options.ContextDebounce);
            Apps.Changed += () => _ = Sessions.Active?.PushContextAsync();
        }

        if (options.ScreenCapture is { } capture)
        {
            ScreenPreview = new ScreenPreviewService(capture, options.ScreenAccess ?? new ScreenAccess(), time: time, live: options.LiveVideo);
        }

        if (options.Photos is { } photos)
        {
            Photos = new PhotoService(photos, options.PhotoShell ?? NoPhotoShell.Instance, time, options.PhotoFreeSpace);
        }

        if (options.PushStore is { } pushStore && options.PushTransport is { } pushTransport)
        {
            Push = new PushService(pushStore, pushTransport, Devices, time, () => BaseUri);
        }

        if (options.Outbox is { } outbox)
        {
            Send = new SendService(outbox, Push, options.HostName);
        }

        if (options.Buttons is { } buttons)
        {
            Buttons = new ButtonsService(buttons, options.ButtonShell ?? new DryRunShellLauncher(_ => { }), options.ButtonIcons ?? NoButtonIcons.Instance, time);
        }

        if (options.Media is { } media)
        {
            Media = new MediaService(media, options.MediaAccess ?? new Companion.Core.OwnerSwitch(true));
        }

        if (options.Power is { } power)
        {
            Power = new PowerService(power, options.PowerAccess ?? new Companion.Core.OwnerSwitch(true), time);
        }
    }

    /// <summary>M2.5: the owner's buttons as phones press them; null when this host offers none.</summary>
    public ButtonsService? Buttons { get; }

    /// <summary>M2.5: Now Playing; null when this host can't tell what plays.</summary>
    public MediaService? Media { get; }

    /// <summary>M2.5: power from the phone; null when this host can't do it.</summary>
    public PowerService? Power { get; }

    public InputDispatcher Input { get; }

    /// <summary>The app in front, debounced (M1.5); null when the host can't tell (no <see cref="CompanionServerOptions.Foreground"/>).</summary>
    public AppContextMonitor? Apps { get; }

    public PairingService Pairing { get; }

    /// <summary>Screen Preview (M2.1): the owner's switch and who is viewing; null when the host can't capture the screen.</summary>
    public ScreenPreviewService? ScreenPreview { get; }

    /// <summary>Photos from paired phones (M2.3): the owner's settings and every finished send; null when this host keeps none.</summary>
    public PhotoService? Photos { get; }

    /// <summary>Sending to the phone (M2.4): the owner's outbox and the session taking it; null when this host sends nothing.</summary>
    public SendService? Send { get; }

    /// <summary>Notifications (M2.4): the PC's push identity and the devices that turned them on; null when this host can't push.</summary>
    public PushService? Push { get; }

    public DeviceRegistry Devices { get; }

    public SessionManager Sessions { get; }

    /// <summary>Raised when a text transfer finishes, either way: sizes and outcome codes only, never text.</summary>
    public event Action<TransferReport>? TransferFinished;

    /// <summary>Raised just before Ctrl+V or typed text is injected into the focused window (which may be this console).</summary>
    public event Action? TextInjecting;

    public HostClock Clock { get; }

    /// <summary>
    /// Detects host stalls (GC, CPU starvation) while a phone is connected; reported in pongs and, optionally,
    /// on the console.
    /// </summary>
    public HostStallMonitor StallMonitor { get; }

    /// <summary>
    /// Read and applied under one lock, so two sessions starting and ending at once always leave the monitor
    /// in the state of whichever count is current.
    /// </summary>
    private void WatchStallsWhileConnected()
    {
        lock (_stallGate)
        {
            StallMonitor.Watching = Sessions.SessionCount > 0;
        }
    }

    /// <summary>
    /// The origin phones load the client from: <c>https://&lt;certificate name&gt;:47615/</c>, or with the
    /// development transport e.g. <c>http://192.168.0.10:47615/</c>. Valid after start.
    /// </summary>
    public Uri BaseUri { get; private set; }

    /// <summary>True when the host serves HTTPS and WSS (a certificate is configured).</summary>
    public bool IsSecure => _options.Tls is not null;

    public bool WebClientAvailable { get; private set; }

    public static CompanionServer Create(
        CompanionServerOptions options,
        IInputController input,
        TimeProvider? time = null,
        Action<ILoggingBuilder>? configureLogging = null)
    {
        if (options.Port == 0 && !options.Endpoint.IsLoopback)
        {
            throw new ArgumentException("Port 0 (any free port) is only supported for loopback-only hosts.", nameof(options));
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(CompanionServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Logging.ClearProviders();
        configureLogging?.Invoke(builder.Logging);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));

        // Never changes a certificate store (see CertificateSlot); a renewal swaps it in place.
        var certificateContext = options.Tls is { } tls ? new CertificateSlot(tls) : null;

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxConcurrentConnections = 64;
            kestrel.Limits.MaxRequestBodySize = 4 * 1024;
            kestrel.Limits.MaxRequestHeadersTotalSize = 16 * 1024;

            // Listen on loopback and on the one LAN address we advertise, never on 0.0.0.0, so the
            // host is not exposed on VPN, virtual or public adapters.
            kestrel.Listen(IPAddress.Loopback, options.Port, listen => UseTls(listen, certificateContext));
            if (!options.Endpoint.IsLoopback)
            {
                kestrel.Listen(options.Endpoint.Address, options.Port, listen =>
                {
                    // Runs before TLS: on an unapproved or unverified network, LAN connections are
                    // dropped without a handshake, so nothing (not even the certificate) is served.
                    listen.Use(next => connection => IsLanOpen(options) ? next(connection) : DropAsync(connection));
                    UseTls(listen, certificateContext);
                });
            }
        });

        var server = new CompanionServer(builder.Build(), options, input, time ?? TimeProvider.System) { _certificate = certificateContext };
        server.ConfigurePipeline();
        return server;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _app.StartAsync(cancellationToken);

        var addresses = _app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses;
        var port = new Uri(addresses.First()).Port;
        if (_options.Tls is { } tls)
        {
            // Phones use the certificate's name; the LAN IP would fail the certificate check, so it is
            // not an allowed host. Loopback names stay allowed for local tools.
            _allowedHosts = [$"{tls.HostName}:{port}", $"127.0.0.1:{port}", $"localhost:{port}"];
            BaseUri = new Uri($"https://{tls.HostName}:{port}/");
            return;
        }

        var advertised = _options.Endpoint.IsLoopback ? "127.0.0.1" : _options.Endpoint.Address.ToString();
        _allowedHosts = [.. new[] { $"{advertised}:{port}", $"127.0.0.1:{port}", $"localhost:{port}" }.Distinct()];
        BaseUri = new Uri($"http://{advertised}:{port}/");
    }

    /// <summary>
    /// The QR code URL. The token travels in the fragment, so browsers never send it in an HTTP
    /// request line, Referer header or server log; the client reads and removes it on load.
    /// </summary>
    public Uri PairingUri(PairingTicket ticket) => new(BaseUri, $"/#pair={ticket.Token}");

    /// <summary>
    /// Issues a pairing QR code, unless every device slot is taken (counting requests still waiting for
    /// approval): the owner then revokes a device first. A full registry never evicts one by itself.
    /// </summary>
    public bool TryIssuePairingTicket([NotNullWhen(true)] out PairingTicket? ticket)
    {
        if (Devices.IsSuspended || Devices.Count + Pairing.PendingAttempts.Count >= Devices.Capacity)
        {
            Pairing.InvalidateTicket(); // The previous QR code must not work on a full PC either.
            ticket = null;
            return false;
        }

        ticket = Pairing.IssueTicket();
        return true;
    }

    /// <summary>
    /// Forgets one device and disconnects it at once. It is removed (and the removal saved) before its
    /// session is closed, so it cannot reconnect, and a session racing to activate rechecks its trust.
    /// Report success to the user only if <see cref="RevocationResult.IsSaved"/>; see <see cref="FailClosed"/>.
    /// </summary>
    public RevocationResult RevokeDevice(string deviceId)
    {
        var result = Devices.Revoke(deviceId);
        Push?.Unsubscribe(deviceId); // A forgotten phone hears nothing more from this PC.
        Sessions.CloseDevice(deviceId, CloseCodes.Revoked, "access was revoked on the PC");
        FailClosed(result);
        return result;
    }

    /// <summary>Disconnects every phone on the LAN (the network changed or is no longer approved).</summary>
    public int CloseLanSessions(string reason) => Sessions.CloseLan((int)WebSocketCloseStatus.EndpointUnavailable, reason);

    /// <summary>Forgets all trusted devices, invalidates the QR code and disconnects everyone.</summary>
    public RevocationResult RevokeAllDevices()
    {
        var result = Devices.RevokeAll();
        foreach (var removed in result.Removed)
        {
            Push?.Unsubscribe(removed.DeviceId);
        }

        Pairing.Reset();
        Sessions.CloseAll(CloseCodes.Revoked, "access was revoked on the PC");
        FailClosed(result);
        return result;
    }

    /// <summary>
    /// After a revocation that could not be saved (SEC-1): the registry has suspended all trust, so
    /// every remaining session is closed too, with a code that makes phones retry later rather than
    /// forget their credential. Saving is retried every <see cref="CompanionServerOptions.TrustSaveRetryInterval"/>
    /// until it succeeds (<see cref="DeviceRegistry.Resumed"/>).
    /// </summary>
    private void FailClosed(RevocationResult result)
    {
        if (result.IsSaved || !Devices.IsSuspended)
        {
            return;
        }

        Pairing.Reset();
        Sessions.CloseAll((int)WebSocketCloseStatus.EndpointUnavailable, "trusted devices could not be saved on the PC");
        lock (_retryGate)
        {
            _saveRetry ??= _time.CreateTimer(_ => { if (Devices.RetrySave()) { StopSaveRetries(); } }, null, _options.TrustSaveRetryInterval, _options.TrustSaveRetryInterval);
        }
    }

    private void StopSaveRetries()
    {
        lock (_retryGate)
        {
            _saveRetry?.Dispose();
            _saveRetry = null;
        }
    }

    public void RequestStop() => _app.Lifetime.StopApplication();

    public Task StopAsync() => _app.StopAsync();

    public Task WaitForShutdownAsync() => _app.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        StopSaveRetries();
        StallMonitor.Dispose();
        Apps?.Dispose();
        ScreenPreview?.Dispose();
        Photos?.Dispose();
        Send?.Dispose();
        Push?.Dispose();
        Power?.Dispose();
        Input.ReleaseAll();
    }

    private void ConfigurePipeline()
    {
        _app.Lifetime.ApplicationStopping.Register(() =>
            Sessions.CloseAll((int)WebSocketCloseStatus.EndpointUnavailable, "host is shutting down"));
        _app.Lifetime.ApplicationStopped.Register(Input.ReleaseAll);

        _app.Use(GuardAsync);
        _app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero }); // App-level heartbeats instead.
        _app.Map("/ws", (RequestDelegate)AcceptControlConnectionAsync);

        var webRoot = _options.WebRootPath;
        if (webRoot is not null && File.Exists(Path.Combine(webRoot, "index.html")))
        {
            var files = new PhysicalFileProvider(Path.GetFullPath(webRoot));
            _app.Lifetime.ApplicationStopped.Register(files.Dispose);
            _app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            _app.UseStaticFiles(new StaticFileOptions { FileProvider = files, OnPrepareResponse = SetCacheHeaders });
            WebClientAvailable = true;
        }
        else
        {
            _app.MapGet("/", () => Results.Text(WebClientMissingMessage, "text/plain", statusCode: StatusCodes.Status503ServiceUnavailable));
        }
    }

    /// <summary>
    /// Applied to every request: rejects peers outside the local subnet and unexpected Host headers
    /// (which also defeats DNS rebinding), then adds security headers.
    /// </summary>
    private Task GuardAsync(HttpContext context, RequestDelegate next)
    {
        // Kept-alive LAN connections opened before the gate closed are refused here.
        if (ArrivedViaLan(context) && !IsLanOpen(_options))
        {
            context.Abort();
            return Task.CompletedTask;
        }

        if (!_options.Endpoint.AllowsPeer(context.Connection.RemoteIpAddress))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        var host = context.Request.Host.Value;
        if (host is null || !IsAllowedHost(host))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        }

        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.ContentSecurityPolicy =
            $"default-src 'self'; connect-src 'self' {(IsSecure ? "wss" : "ws")}://{host}; img-src 'self' data: blob:; media-src 'self' blob:; style-src 'self'; script-src 'self'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        return next(context);
    }

    private async Task AcceptControlConnectionAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Browsers always send Origin on WebSocket handshakes. Rejecting foreign origins stops other
        // web pages open on the phone from driving this socket (cross-site WebSocket hijacking).
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !IsAllowedOrigin(origin))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!Sessions.TryReserve())
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var connection = new ControlConnection(
                socket, remote, ArrivedViaLan(context), _options, Sessions, Pairing, Devices, _time, Clock, StallMonitor,
                _options.Clipboard ?? UnavailableClipboard.Instance, report => TransferFinished?.Invoke(report), () => TextInjecting?.Invoke(), _lab, Apps, ScreenPreview, Photos, Send, Push,
                Buttons, Media, Power);
            await connection.RunAsync();
        }
        finally
        {
            Sessions.Unreserve();
        }
    }

    private static bool IsLanOpen(CompanionServerOptions options) => options.LanGate?.IsOpen == true;

    private static Task DropAsync(ConnectionContext connection)
    {
        connection.Abort(new ConnectionAbortedException("LAN access is closed"));
        return Task.CompletedTask;
    }

    /// <summary>True for connections on the LAN listener (not the loopback one).</summary>
    private bool ArrivedViaLan(HttpContext context) =>
        !_options.Endpoint.IsLoopback && _options.Endpoint.Address.Equals(Normalize(context.Connection.LocalIpAddress));

    private static IPAddress? Normalize(IPAddress? address) => address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;

    private bool IsAllowedHost(string host) => _allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase);

    private bool IsAllowedOrigin(string origin)
    {
        var scheme = IsSecure ? "https://" : "http://";
        return origin.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && IsAllowedHost(origin[scheme.Length..]);
    }

    /// <summary>HTTPS on a listener, when a certificate is configured.</summary>
    private static void UseTls(ListenOptions listen, CertificateSlot? certificate)
    {
        if (certificate is null)
        {
            return;
        }

        // HTTP/1.1 only, as with plain HTTP: the WebSocket keeps a TCP connection of its own.
        listen.Protocols = HttpProtocols.Http1;
        listen.UseHttps(new TlsHandshakeCallbackOptions
        {
            // Read per handshake, so a renewed certificate is used from the next connection on (M1.7).
            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate.Current,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }),
        });
    }

    private CertificateSlot? _certificate;

    /// <summary>
    /// Serves a renewed certificate from the next TLS handshake on, without a restart: sessions already open
    /// keep theirs. Only a certificate for the same name is accepted, since phones keep their credential per
    /// origin. The caller keeps ownership of both certificates (the old one stays valid for open sessions).
    /// </summary>
    public bool ReplaceCertificate(TlsCertificate renewed)
    {
        if (_certificate is not { } slot || !string.Equals(slot.HostName, renewed.HostName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        slot.Replace(renewed);
        return true;
    }

    /// <summary>
    /// The certificate the listeners hand out. Built offline and without extra certificates on purpose: when .NET
    /// on Windows is handed intermediates that the offline system stores cannot complete, it adds them to the
    /// user's "Intermediate Certification Authorities" store; this way it never changes a certificate store.
    /// Windows' TLS stack then builds and sends the chain itself.
    /// </summary>
    private sealed class CertificateSlot(TlsCertificate tls)
    {
        private volatile SslStreamCertificateContext _current = Create(tls);

        public string HostName { get; } = tls.HostName;

        public SslStreamCertificateContext Current => _current;

        public void Replace(TlsCertificate renewed) => _current = Create(renewed);

        private static SslStreamCertificateContext Create(TlsCertificate tls) =>
            SslStreamCertificateContext.Create(tls.Certificate, additionalCertificates: null, offline: true);
    }

    private static void SetCacheHeaders(StaticFileResponseContext context)
    {
        // Vite content-hashes everything under /assets. index.html must never be cached, so the
        // phone always runs the client version that matches this host's protocol.
        context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-store";
    }
}

/// <summary>Stands in when no clipboard is configured: every operation fails cleanly.</summary>
internal sealed class UnavailableClipboard : IClipboard
{
    public static UnavailableClipboard Instance { get; } = new();

    public Task<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ClipboardReadResult.Of(ClipboardReadStatus.Failed));

    public Task<ClipboardWriteStatus> WriteTextAsync(string text, CancellationToken cancellationToken) =>
        Task.FromResult(ClipboardWriteStatus.Failed);
}
