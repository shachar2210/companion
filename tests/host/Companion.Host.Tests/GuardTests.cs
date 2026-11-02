using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Companion.Core.Protocol;
using Companion.Windows.Input;

namespace Companion.Host.Tests;

/// <summary>Protocol violations, transport limits and HTTP-level guards.</summary>
public sealed class GuardTests
{
    public static TheoryData<string, int> FirstMessageViolations => new()
    {
        { "{\"v\":1,\"type\":\"input.pointer.move\",\"seq\":1,\"dx\":1,\"dy\":1}", CloseCodes.ProtocolError },
        { "{\"v\":1,\"type\":\"ping\",\"t\":1}", CloseCodes.ProtocolError },
        { "{\"v\":1,\"type\":\"shell.exec\",\"cmd\":\"calc\"}", CloseCodes.ProtocolError },
        { "{\"v\":2,\"type\":\"auth.request\"}", CloseCodes.UnsupportedVersion },
        { "not json", CloseCodes.ProtocolError },
    };

    [Theory]
    [MemberData(nameof(FirstMessageViolations))]
    public async Task Unauthenticated_connections_must_start_with_pairing_or_auth(string firstMessage, int expectedClose)
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();

        await phone.SendRawAsync(firstMessage);

        Assert.Equal(expectedClose, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Input_while_waiting_for_approval_is_a_protocol_error()
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = host.Server.Pairing.IssueTicket().Token, deviceName = "Phone" });
        await phone.ReceiveAsync();

        await phone.MoveAsync(1, 1);

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Sequence_numbers_must_increase()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendAsync(new { v = 1, type = "input.pointer.move", seq = 5, dx = 1, dy = 0 });
        await phone.SendAsync(new { v = 1, type = "input.pointer.move", seq = 5, dx = 1, dy = 0 });

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        Assert.Equal(["move 1,0"], host.Input.Events);
    }

    [Fact]
    public async Task Oversized_messages_are_rejected()
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();

        await phone.SendRawAsync("{\"v\":1,\"type\":\"ping\",\"t\":1,\"pad\":\"" + new string('x', 2000) + "\"}");

        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task Binary_messages_are_rejected()
    {
        await using var host = await HostHarness.StartAsync();
        await using var phone = await host.ConnectAsync();

        await phone.SendBinaryAsync([1, 2, 3]);

        Assert.Equal((int)WebSocketCloseStatus.InvalidMessageType, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_connection_that_never_says_hello_is_dropped()
    {
        await using var host = await HostHarness.StartAsync(o => o with { HelloTimeout = TimeSpan.FromMilliseconds(300) });
        await using var phone = await host.ConnectAsync();

        Assert.Null(await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task WebSocket_handshakes_from_foreign_origins_are_refused()
    {
        await using var host = await HostHarness.StartAsync();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://evil.example");
        socket.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(host.SocketUri, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
    }

    [Fact]
    public async Task Connections_beyond_the_limit_are_refused()
    {
        await using var host = await HostHarness.StartAsync(o => o with { MaxConnections = 2 });
        await using var a = await host.ConnectAsync();
        await using var b = await host.ConnectAsync();
        using var c = new ClientWebSocket();
        c.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<WebSocketException>(() => c.ConnectAsync(host.SocketUri, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, c.HttpStatusCode);
    }

    [Fact]
    public async Task Requests_with_unexpected_Host_headers_are_refused()
    {
        await using var host = await HostHarness.StartAsync();
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, host.Server.BaseUri);
        request.Headers.Host = $"rebind.attacker.example:{host.Server.BaseUri.Port}";

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        await using var host = await HostHarness.StartAsync();
        using var http = new HttpClient();

        using var response = await http.GetAsync(host.Server.BaseUri, TestContext.Current.CancellationToken);

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public void Native_INPUT_struct_matches_the_Win32_size()
    {
        Assert.Equal(RuntimeInformation.ProcessArchitecture == Architecture.X86 ? 28 : 40, Win32InputController.InputSize);
    }

    /// <summary>
    /// Calls the real SendInput with a zero-length move (no visible effect). Opt-in, because it needs
    /// an interactive desktop session: set COMPANION_WIN32_INPUT_TESTS=1.
    /// </summary>
    [Fact]
    public void SendInput_accepts_a_zero_length_move()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("COMPANION_WIN32_INPUT_TESTS") == "1",
            "Set COMPANION_WIN32_INPUT_TESTS=1 to call the real SendInput.");

        Assert.True(new Win32InputController().MoveBy(0, 0));
    }
}
