using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Companion.Host.Tests;

/// <summary>
/// M2.4: the real push transport against a stand-in push service on loopback (plain HTTP on 127.0.0.1, written by the
/// test; the allowlist that keeps real requests on known push services is <see cref="SendToPhoneTests"/>' and Core's).
/// What it sends, what it reads of an answer, and that it never follows a redirect.
/// </summary>
public sealed class PushTransportTests
{
    private static PushRequest Request(string endpoint) =>
        new(endpoint, "vapid t=a.b.c, k=key", 43200, "normal", [1, 2, 3, 4]);

    [Fact]
    public async Task It_posts_the_encrypted_body_with_the_web_push_headers()
    {
        await using var service = new LoopbackHttpServer("HTTP/1.1 201 Created\r\nContent-Length: 0\r\n\r\n");
        using var http = HttpPushTransport.CreateClient();

        var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push/abc")), TestContext.Current.CancellationToken);

        Assert.Equal(201, answer.Status);
        Assert.True(answer.Delivered);
        var request = await service.Request;
        Assert.StartsWith("POST /push/abc HTTP/1.1\r\n", request.Head, StringComparison.Ordinal);
        Assert.Contains("Authorization: vapid t=a.b.c, k=key\r\n", request.Head, StringComparison.Ordinal);
        Assert.Contains("TTL: 43200\r\n", request.Head, StringComparison.Ordinal);
        Assert.Contains("Urgency: normal\r\n", request.Head, StringComparison.Ordinal);
        Assert.DoesNotContain("Topic:", request.Head, StringComparison.Ordinal); // alpha.8: every notification is its own.
        Assert.Contains("Content-Encoding: aes128gcm\r\n", request.Head, StringComparison.Ordinal);
        Assert.Contains("Content-Type: application/octet-stream\r\n", request.Head, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3, 4], request.Body);
    }

    [Fact]
    public async Task A_redirect_is_never_followed()
    {
        // Somewhere else a redirect could point to: it must never hear from the PC.
        await using var elsewhere = new LoopbackHttpServer("HTTP/1.1 201 Created\r\nContent-Length: 0\r\n\r\n");
        foreach (var status in new[] { "301 Moved Permanently", "302 Found", "307 Temporary Redirect", "308 Permanent Redirect" })
        {
            await using var service = new LoopbackHttpServer($"HTTP/1.1 {status}\r\nLocation: {elsewhere.Url("/elsewhere")}\r\nContent-Length: 0\r\n\r\n");
            using var http = HttpPushTransport.CreateClient();

            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);

            Assert.Equal(int.Parse(status[..3], System.Globalization.CultureInfo.InvariantCulture), answer.Status);
            Assert.False(answer.Delivered);
            Assert.False(answer.Gone);
        }

        Assert.False(elsewhere.Request.IsCompleted, "a redirect reached the address it pointed to");
    }

    [Fact]
    public async Task An_error_answer_keeps_only_a_plain_reason_word()
    {
        await using (var service = new LoopbackHttpServer(Answer(400, """{"reason":"BadJwtToken"}""")))
        {
            using var http = HttpPushTransport.CreateClient();
            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);
            Assert.Equal(new PushDelivery(400, "BadJwtToken"), answer);
        }

        await using (var service = new LoopbackHttpServer(Answer(410, """{"reason":"Unregistered"}""")))
        {
            using var http = HttpPushTransport.CreateClient();
            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);
            Assert.True(answer.Gone);
            Assert.Equal("Unregistered", answer.Reason);
        }

        // Anything but a short plain word (markup, a sentence, a path) is dropped: Activity shows the status alone.
        foreach (var body in new[] { """{"reason":"<b>x</b>"}""", """{"reason":"Bad token, see C:\\x"}""", "not json", """{"reason":42}""" })
        {
            await using var service = new LoopbackHttpServer(Answer(400, body));
            using var http = HttpPushTransport.CreateClient();
            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);
            Assert.Equal(new PushDelivery(400, null), answer);
        }
    }

    [Fact]
    public async Task An_oversized_answer_or_a_closed_connection_is_unreachable_not_a_crash()
    {
        await using (var service = new LoopbackHttpServer(Answer(400, new string('x', HttpPushTransport.MaxAnswerBytes + 1))))
        {
            using var http = HttpPushTransport.CreateClient();
            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);
            Assert.Equal(new PushDelivery(0, null), answer);
        }

        await using (var service = new LoopbackHttpServer(answer: null))
        {
            using var http = HttpPushTransport.CreateClient();
            var answer = await new HttpPushTransport(http).SendAsync(Request(service.Url("/push")), TestContext.Current.CancellationToken);
            Assert.Equal(new PushDelivery(0, null), answer);
        }
    }

    private static string Answer(int status, string body) =>
        $"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>One request on 127.0.0.1, answered with fixed bytes (or a closed connection when <c>answer</c> is null).</summary>
    private sealed class LoopbackHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<(string Head, byte[] Body)> _request = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;

        public LoopbackHttpServer(string? answer)
        {
            _listener.Start();
            _serving = ServeAsync(answer);
        }

        public Task<(string Head, byte[] Body)> Request => _request.Task;

        public string Url(string path) => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{path}";

        private async Task ServeAsync(string? answer)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var stream = client.GetStream();
                var received = new List<byte>();
                var buffer = new byte[8192];
                int headEnd;
                while ((headEnd = HeadEnd(received)) < 0)
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0)
                    {
                        return;
                    }

                    received.AddRange(buffer.AsSpan(0, read));
                }

                var head = Encoding.ASCII.GetString([.. received.Take(headEnd)]);
                var length = head.Split("\r\n").Select(line => line.Split(':', 2)).Where(p => p.Length == 2 && p[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
                while (received.Count < headEnd + 4 + length)
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0)
                    {
                        break;
                    }

                    received.AddRange(buffer.AsSpan(0, read));
                }

                _request.TrySetResult((head + "\r\n", [.. received.Skip(headEnd + 4).Take(length)]));
                if (answer is not null)
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(answer), _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }

        private static int HeadEnd(List<byte> bytes)
        {
            for (var i = 0; i + 3 < bytes.Count; i++)
            {
                if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                {
                    return i;
                }
            }

            return -1;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try
            {
                await _serving;
            }
            catch (SocketException)
            {
            }

            _stop.Dispose();
        }
    }
}
