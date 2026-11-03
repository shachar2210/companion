using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Companion.Core.Input;
using Companion.Core.Networking;

namespace Companion.Host.Tests;

/// <summary>Records what would have been injected into Windows.</summary>
internal sealed class RecordingInputController : IInputController
{
    private readonly ConcurrentQueue<string> _events = new();

    public IReadOnlyList<string> Events => [.. _events];

    public bool MoveBy(int dx, int dy)
    {
        _events.Enqueue($"move {dx},{dy}");
        return true;
    }

    public bool Scroll(int horizontal, int vertical)
    {
        _events.Enqueue($"scroll {horizontal},{vertical}");
        return true;
    }

    public bool Zoom(int steps)
    {
        _events.Enqueue($"zoom {steps}");
        return true;
    }

    public bool StartDrag(MouseButton button, double directionX, double directionY)
    {
        _events.Enqueue($"{button} drag-start".ToLowerInvariant());
        return true;
    }

    public bool SetButton(MouseButton button, ButtonState state)
    {
        _events.Enqueue($"{button} {state}".ToLowerInvariant());
        return true;
    }
}

/// <summary>A clock that only moves when the test says so.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _timestamp = 1;

    public override long GetTimestamp() => _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan by) => _timestamp += by.Ticks;
}

/// <summary>
/// A real <see cref="CompanionServer"/> on a random loopback port with short timeouts. With a TLS
/// certificate it speaks HTTPS/WSS, and its clients trust exactly that certificate.
/// </summary>
internal sealed class HostHarness : IAsyncDisposable
{
    private HostHarness(CompanionServer server, RecordingInputController input, X509Certificate2? serverCertificate)
    {
        Server = server;
        Input = input;
        ServerCertificate = serverCertificate;
    }

    public CompanionServer Server { get; }

    public RecordingInputController Input { get; }

    /// <summary>The certificate clients accept over TLS; null for the development transport.</summary>
    public X509Certificate2? ServerCertificate { get; }

    public Uri SocketUri => new($"{(Server.IsSecure ? "wss" : "ws")}://127.0.0.1:{Server.BaseUri.Port}/ws");

    /// <summary>The stand-in LAN listener (127.0.0.2) of a host started with <see cref="StartWithLanAsync"/>.</summary>
    public Uri LanSocketUri => new($"ws://{LanAddress}:{Server.BaseUri.Port}/ws");

    /// <summary>What a browser sends: the page's own origin (the certificate's name over HTTPS).</summary>
    public string Origin => Server.IsSecure
        ? $"https://{Server.BaseUri.Host}:{Server.BaseUri.Port}"
        : $"http://127.0.0.1:{Server.BaseUri.Port}";

    /// <summary>127.0.0.2 plays the LAN address: the server treats it as its LAN listener, gated by <paramref name="gate"/>.</summary>
    public static readonly IPAddress LanAddress = IPAddress.Parse("127.0.0.2");

    public static Task<HostHarness> StartWithLanAsync(ILanGate gate, Func<CompanionServerOptions, CompanionServerOptions>? configure = null) =>
        StartAsync(o => (configure?.Invoke(o) ?? o) with
        {
            Endpoint = new LanEndpoint(LanAddress, 8, "test LAN", "test-adapter"),
            Port = FreePort(),
            LanGate = gate,
        });

    public static async Task<HostHarness> StartAsync(Func<CompanionServerOptions, CompanionServerOptions>? configure = null)
    {
        var options = new CompanionServerOptions
        {
            Endpoint = LanEndpoint.LoopbackOnly,
            Port = 0,
            HostName = "TEST-PC",
            HelloTimeout = TimeSpan.FromSeconds(3),
            IdleTimeout = TimeSpan.FromSeconds(3),
            ApprovalTimeout = TimeSpan.FromSeconds(3),
            CloseHandshakeTimeout = TimeSpan.FromSeconds(1),
        };
        options = configure?.Invoke(options) ?? options;

        var input = new RecordingInputController();
        var server = CompanionServer.Create(options, input);
        await server.StartAsync(TestContext.Current.CancellationToken);
        return new HostHarness(server, input, options.Tls?.Certificate);
    }

    public Task<PhoneClient> ConnectAsync() => PhoneClient.ConnectAsync(SocketUri, Origin, ServerCertificate);

    /// <summary>Connects through the LAN listener, as a phone on the network would.</summary>
    public Task<PhoneClient> ConnectViaLanAsync() =>
        PhoneClient.ConnectAsync(LanSocketUri, $"http://{LanAddress}:{Server.BaseUri.Port}", ServerCertificate);

    /// <summary>Pairs a new phone through the full approval flow; returns it in the ready state.</summary>
    public async Task<PairedPhone> PairAsync(string deviceName = "Test phone", bool viaLan = false)
    {
        var phone = viaLan ? await ConnectViaLanAsync() : await ConnectAsync();
        var ticket = Server.Pairing.IssueTicket();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = ticket.Token, deviceName });

        var pending = await phone.ReceiveAsync();
        Assert.Equal("pair.pending", pending.GetProperty("type").GetString());
        var attempt = Assert.Single(Server.Pairing.PendingAttempts);
        Assert.Equal(attempt.ConfirmationCode, pending.GetProperty("code").GetString());
        Assert.True(attempt.Approve());

        var approved = await phone.ReceiveAsync();
        Assert.Equal("pair.approved", approved.GetProperty("type").GetString());
        var ready = await phone.ReceiveAsync();
        Assert.Equal("session.ready", ready.GetProperty("type").GetString());
        phone.Ready = ready;

        return new PairedPhone(phone, approved.GetProperty("deviceId").GetString()!, approved.GetProperty("secret").GetString()!);
    }

    /// <summary>Reconnects an already-paired device; returns it in the ready state.</summary>
    public async Task<PhoneClient> AuthenticateAsync(string deviceId, string secret, bool viaLan = false)
    {
        var phone = viaLan ? await ConnectViaLanAsync() : await ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId, secret });
        var ready = await phone.ReceiveAsync();
        Assert.Equal("session.ready", ready.GetProperty("type").GetString());
        phone.Ready = ready;
        return phone;
    }

    /// <summary>Sends <c>auth.request</c> and returns the close code (for credentials the host must refuse).</summary>
    public async Task<int?> AuthenticateExpectingCloseAsync(string deviceId, string secret)
    {
        await using var phone = await ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId, secret });
        return await phone.ReceiveCloseAsync();
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync() => await Server.DisposeAsync();
}

internal sealed record PairedPhone(PhoneClient Client, string DeviceId, string Secret);

/// <summary>A minimal phone: a WebSocket client that speaks protocol v1.</summary>
internal sealed class PhoneClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket;
    private long _seq;

    private PhoneClient(ClientWebSocket socket) => _socket = socket;

    public WebSocketState State => _socket.State;

    /// <summary>The <c>session.ready</c> message, once authenticated through the harness.</summary>
    public JsonElement Ready { get; set; }

    public static async Task<PhoneClient> ConnectAsync(Uri uri, string? origin, X509Certificate2? trustedServerCertificate = null)
    {
        var socket = new ClientWebSocket();
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        if (trustedServerCertificate is not null)
        {
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate is not null && certificate.GetCertHashString() == trustedServerCertificate.GetCertHashString();
        }

        await socket.ConnectAsync(uri, TestContext.Current.CancellationToken);
        return new PhoneClient(socket);
    }

    public Task SendAsync(object message) => SendRawAsync(JsonSerializer.Serialize(message));

    public Task SendRawAsync(string text) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);

    public Task SendBinaryAsync(byte[] data) =>
        _socket.SendAsync(data, WebSocketMessageType.Binary, true, TestContext.Current.CancellationToken);

    public Task MoveAsync(double dx, double dy) => SendAsync(new { v = 1, type = "input.pointer.move", seq = ++_seq, dx, dy });

    public Task ScrollAsync(double dx, double dy) => SendAsync(new { v = 1, type = "input.scroll", seq = ++_seq, dx, dy });

    public Task ButtonAsync(string button, string state) => SendAsync(new { v = 1, type = "input.button", seq = ++_seq, button, state });

    public Task ZoomAsync(int steps) => SendAsync(new { v = 1, type = "input.zoom", seq = ++_seq, steps });

    public Task DragStartAsync(double dx, double dy) => SendAsync(new { v = 1, type = "input.drag_start", seq = ++_seq, dx, dy });

    public Task ReleaseAllAsync() => SendAsync(new { v = 1, type = "input.release_all", seq = ++_seq });

    public Task PingAsync(double t) => SendAsync(new { v = 1, type = "ping", t });

    /// <summary>Receives the next message; fails the test if the host closes instead.</summary>
    public async Task<JsonElement> ReceiveAsync()
    {
        var (text, closeStatus) = await ReceiveFrameAsync();
        Assert.True(text is not null, $"expected a message but the host closed the connection with {closeStatus}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>Reads until the host closes. Returns the close code, or null if the connection was dropped without one.</summary>
    public async Task<int?> ReceiveCloseAsync()
    {
        try
        {
            while (true)
            {
                var (text, closeStatus) = await ReceiveFrameAsync();
                if (text is null)
                {
                    return closeStatus;
                }
            }
        }
        catch (WebSocketException)
        {
            return null;
        }
    }

    /// <summary>Drops the TCP connection without a close handshake, like a phone losing Wi-Fi.</summary>
    public void Abort() => _socket.Abort();

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            }
            catch (WebSocketException)
            {
            }
        }

        _socket.Dispose();
    }

    private async Task<(string? Text, int? CloseStatus)> ReceiveFrameAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[4096];
        var builder = new StringBuilder();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (_socket.State == WebSocketState.CloseReceived)
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
                }

                return (null, (int?)result.CloseStatus);
            }

            builder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (result.EndOfMessage)
            {
                return (builder.ToString(), null);
            }
        }
    }
}

internal static class Eventually
{
    public static async Task TrueAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Timed out waiting until {because}");
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
