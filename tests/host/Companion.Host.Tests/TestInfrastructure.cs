using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Companion.Core.Clipboard;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Networking;
using Companion.Core.Transfers;
using Microsoft.Extensions.Logging;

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

    /// <summary>What the next absolute move reports (M2.1), e.g. to simulate a confined cursor.</summary>
    public bool NextMoveToSucceeds { get; set; } = true;

    public bool MoveTo(int x, int y)
    {
        _events.Enqueue($"moveto {x},{y}");
        return NextMoveToSucceeds;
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

    /// <summary>What the next Paste or TypeText call reports, e.g. to simulate an elevated target.</summary>
    public TextInputOutcome NextTextOutcome { get; set; } = TextInputOutcome.Sent;

    /// <summary>Text typed so far (in memory only, for assertions).</summary>
    public string Typed => _typed.ToString();

    private readonly StringBuilder _typed = new();

    public TextInputOutcome Paste()
    {
        if (NextTextOutcome == TextInputOutcome.Sent)
        {
            _events.Enqueue("paste");
        }

        return NextTextOutcome;
    }

    public TextInputOutcome TypeText(string chunk)
    {
        if (NextTextOutcome != TextInputOutcome.Sent)
        {
            return NextTextOutcome;
        }

        lock (_typed)
        {
            _typed.Append(chunk);
        }

        _events.Enqueue($"type {chunk.Length}");
        return TextInputOutcome.Sent;
    }

    /// <summary>Simulates an editor: each Backspace removes one text element (a whole emoji or accented letter).</summary>
    public TextInputOutcome Edit(int back, string chunk)
    {
        if (NextTextOutcome != TextInputOutcome.Sent)
        {
            return NextTextOutcome;
        }

        lock (_typed)
        {
            var elements = StringInfo.ParseCombiningCharacters(_typed.ToString());
            var keep = Math.Max(0, elements.Length - back);
            if (keep < elements.Length)
            {
                _typed.Length = elements[keep];
            }

            _typed.Append(chunk);
        }

        _events.Enqueue($"edit {back} {chunk.Length}");
        return TextInputOutcome.Sent;
    }

    /// <summary>Records each chord as "keys ctrl+shift+KeyC x2" (key names stay in test memory only).</summary>
    public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held)
    {
        if (NextTextOutcome != TextInputOutcome.Sent)
        {
            return NextTextOutcome;
        }

        foreach (var chord in chords)
        {
            var names = KeyTable.Each(chord.Modifiers).Select(KeyTable.NameOf).ToList();
            if (chord.Key is { } key)
            {
                names.Add(KeyTable.NameOf(key));
            }

            _events.Enqueue($"keys {string.Join('+', names)}{(chord.Repeat > 1 ? $" x{chord.Repeat}" : string.Empty)}{(held != Modifiers.None ? " (held " + string.Join('+', KeyTable.Each(held).Select(KeyTable.NameOf)) + ")" : string.Empty)}");
        }

        return TextInputOutcome.Sent;
    }

    /// <summary>Records "mods alt down", "mods ctrl+alt up masked".</summary>
    public bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked)
    {
        _events.Enqueue($"mods {string.Join('+', KeyTable.Each(modifiers).Select(KeyTable.NameOf))} {state.ToString().ToLowerInvariant()}{(masked ? " masked" : string.Empty)}");
        return true;
    }

    /// <summary>Where keyboard input would go; a test changes it to play a window switch on the PC.</summary>
    public FocusTarget Focus { get; set; } = new(10, 11);

    public FocusTarget CurrentFocus() => Focus;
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

    public static async Task<HostHarness> StartAsync(
        Func<CompanionServerOptions, CompanionServerOptions>? configure = null, ILoggerProvider? logger = null, TimeProvider? time = null)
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
        var server = CompanionServer.Create(
            options,
            input,
            time,
            configureLogging: logger is null ? null : logging => logging.AddProvider(logger).SetMinimumLevel(LogLevel.Trace));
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

    /// <param name="host">The Host header, when it differs from the address in <paramref name="uri"/> (a phone uses the certificate's name).</param>
    public static async Task<PhoneClient> ConnectAsync(Uri uri, string? origin, X509Certificate2? trustedServerCertificate = null, string? host = null)
    {
        var socket = new ClientWebSocket();
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        if (host is not null)
        {
            socket.Options.SetRequestHeader("Host", host);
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

    /// <summary><c>input.text</c>, escaped as the phone's JSON.stringify does (raw UTF-8 for Hebrew and emoji).</summary>
    public Task TextAsync(string text, int back = 0, int ctx = 1) =>
        SendRawAsync(JsonSerializer.Serialize(new { v = 1, type = "input.text", seq = ++_seq, ctx, back, text }, PhoneJson));

    public Task KeyAsync(string key, string[]? mods = null, int repeat = 1) =>
        SendAsync(new { v = 1, type = "input.key", seq = ++_seq, key, mods = mods ?? [], repeat });

    public Task HoldAsync(string modifier, string state) => SendAsync(new { v = 1, type = "input.key_hold", seq = ++_seq, key = modifier, state });

    public Task ActionAsync(params string[][] chords) =>
        SendAsync(new { v = 1, type = "action.run", seq = ++_seq, action = new { kind = "keys", chords } });

    /// <summary>An action meant for one app (M1.5): the host presses it only while that app is in front.</summary>
    public Task AppActionAsync(string app, params string[][] chords) =>
        SendAsync(new { v = 1, type = "action.run", seq = ++_seq, action = new { kind = "keys", chords }, app });

    /// <summary>The sequence number of the last input message sent.</summary>
    public long LastSeq => _seq;

    private static readonly JsonSerializerOptions PhoneJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A transfer part escaped the way the phone's JSON.stringify does (raw UTF-8 for Hebrew and emoji).</summary>
    public Task SendPartAsync(string id, string deliver, int part, int parts, string text)
    {
        var quoted = new ArrayBufferWriter<byte>();
        TransferText.WriteQuoted(quoted, text);
        var frame = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(frame))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteString("type", "transfer.text");
            writer.WriteString("id", id);
            writer.WriteString("deliver", deliver);
            writer.WriteNumber("part", part);
            writer.WriteNumber("parts", parts);
            writer.WritePropertyName("text");
            writer.WriteRawValue(quoted.WrittenSpan);
            writer.WriteEndObject();
        }

        return _socket.SendAsync(frame.WrittenMemory, WebSocketMessageType.Text, true, TestContext.Current.CancellationToken).AsTask();
    }

    /// <summary>
    /// The host's answers to keyboard input (<c>input.ack</c> or <c>input.refused</c>), <paramref name="count"/> of
    /// them in order, as (seq, error) with a null error for an ack. Fails on anything else.
    /// </summary>
    public async Task<List<(long Seq, string? Error)>> ReceiveAnswersAsync(int count)
    {
        var answers = new List<(long, string?)>();
        while (answers.Count < count)
        {
            var message = await ReceiveAsync();
            var kind = message.GetProperty("type").GetString();
            Assert.True(kind is "input.ack" or "input.refused", $"unexpected {kind}");
            answers.Add((message.GetProperty("seq").GetInt64(), kind == "input.refused" ? message.GetProperty("error").GetString() : null));
        }

        return answers;
    }

    /// <summary>Receives messages until one of <paramref name="type"/>, skipping transfer acknowledgements and results.</summary>
    public async Task<JsonElement> ReceiveSkippingTransfersAsync(string type)
    {
        while (true)
        {
            var message = await ReceiveAsync();
            var kind = message.GetProperty("type").GetString();
            if (kind == type)
            {
                return message;
            }

            Assert.True(kind is "transfer.ack" or "transfer.result", $"unexpected {kind}");
        }
    }

    public Task AckAsync(string id, int part) => SendAsync(new { v = 1, type = "transfer.ack", id, part });

    public Task CancelAsync(string id) => SendAsync(new { v = 1, type = "transfer.cancel", id });

    public Task GetClipboardAsync(string id) => SendAsync(new { v = 1, type = "clipboard.get", id });

    /// <summary>
    /// Sends text the way the phone does: split by escaped size, each part only after the previous
    /// one was acknowledged. Returns the final transfer.result (or the first result that ends it early).
    /// </summary>
    public async Task<JsonElement> SendTextAsync(string id, string deliver, string text)
    {
        var parts = TransferText.Split(text);
        for (var part = 0; part < parts.Count; part++)
        {
            await SendPartAsync(id, deliver, part, parts.Count, parts[part]);
            var reply = await ReceiveAsync();
            if (reply.GetProperty("type").GetString() == "transfer.result")
            {
                return reply;
            }

            Assert.Equal("transfer.ack", reply.GetProperty("type").GetString());
            Assert.Equal(id, reply.GetProperty("id").GetString());
            Assert.Equal(part, reply.GetProperty("part").GetInt32());
        }

        var result = await ReceiveAsync();
        Assert.Equal("transfer.result", result.GetProperty("type").GetString());
        Assert.Equal(id, result.GetProperty("id").GetString());
        return result;
    }

    /// <summary>
    /// Asks for the PC clipboard and assembles the parts, acknowledging each. Returns the text, or
    /// null and the result message when the host refused.
    /// </summary>
    public async Task<(string? Text, JsonElement? Result, int Parts)> ReceiveClipboardAsync(string id)
    {
        await GetClipboardAsync(id);
        var text = new StringBuilder();
        for (var expected = 0; ; expected++)
        {
            var message = await ReceiveAsync();
            if (message.GetProperty("type").GetString() == "transfer.result")
            {
                return (null, message, expected);
            }

            Assert.Equal("transfer.text", message.GetProperty("type").GetString());
            Assert.Equal("clipboard", message.GetProperty("source").GetString());
            Assert.Equal(expected, message.GetProperty("part").GetInt32());
            text.Append(message.GetProperty("text").GetString());
            await AckAsync(id, expected);
            if (expected == message.GetProperty("parts").GetInt32() - 1)
            {
                return (text.ToString(), null, expected + 1);
            }
        }
    }

    /// <summary>Receives the next message; fails the test if the host closes instead.</summary>
    public async Task<JsonElement> ReceiveAsync()
    {
        var (text, closeStatus) = await ReceiveFrameAsync();
        Assert.True(text is not null, $"expected a message but the host closed the connection with {closeStatus}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// The next message, text or binary (M2.1: a Screen Preview picture's parts are binary). Fails the test if the host
    /// closes instead.
    /// </summary>
    public async Task<(JsonElement? Message, byte[]? Binary)> ReceiveAnyAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, timeout.Token);
            Assert.True(result.MessageType != WebSocketMessageType.Close, $"expected a message but the host closed the connection with {result.CloseStatus}");
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                return (null, message.ToArray());
            }

            using var document = JsonDocument.Parse(message.ToArray());
            return (document.RootElement.Clone(), null);
        }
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

    /// <summary>The reason the host gave in its close frame (after <see cref="ReceiveCloseAsync"/>).</summary>
    public string? CloseReason => _socket.CloseStatusDescription;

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
        using var message = new MemoryStream();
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

            // Decode the whole message at once: a UTF-8 sequence can span two receives.
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return (Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length), null);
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

/// <summary>
/// An in-memory PC clipboard. <see cref="Hold"/> keeps the next operations waiting (like requests queued
/// for the clipboard thread) until <see cref="Release"/>; an operation whose token was cancelled
/// meanwhile does nothing, exactly like the real adapter.
/// </summary>
internal sealed class FakeClipboard : IClipboard
{
    private readonly Lock _gate = new();
    private TaskCompletionSource _held = CompletedSource();

    public string? Text { get; set; }

    /// <summary>When set, reads report this instead of the text.</summary>
    public ClipboardReadResult? ReadOverride { get; set; }

    public ClipboardWriteStatus WriteStatus { get; set; } = ClipboardWriteStatus.Written;

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    /// <summary>Completed when an operation is waiting on <see cref="Hold"/>.</summary>
    public TaskCompletionSource Waiting { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Hold()
    {
        lock (_gate)
        {
            _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _held.TrySetResult();
        }
    }

    public async Task<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken)
    {
        await WaitAsync();
        cancellationToken.ThrowIfCancellationRequested();
        Reads++;
        return ReadOverride ?? (string.IsNullOrEmpty(Text) ? ClipboardReadResult.Of(ClipboardReadStatus.Empty) : new ClipboardReadResult(ClipboardReadStatus.Text, Text));
    }

    public async Task<ClipboardWriteStatus> WriteTextAsync(string text, CancellationToken cancellationToken)
    {
        await WaitAsync();
        cancellationToken.ThrowIfCancellationRequested();
        Writes++;
        if (WriteStatus == ClipboardWriteStatus.Written)
        {
            Text = text;
        }

        return WriteStatus;
    }

    private Task WaitAsync()
    {
        Task held;
        lock (_gate)
        {
            held = _held.Task;
        }

        if (!held.IsCompleted)
        {
            Waiting.TrySetResult();
        }

        return held;
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }
}

/// <summary>Collects every log message the host writes, at every level (canary checks).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _messages = new();

    public IReadOnlyList<string> Messages => [.. _messages];

    public ILogger CreateLogger(string categoryName) => new Logger(_messages);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Enqueue($"{formatter(state, exception)} {exception}");
    }
}
