using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Companion.Core.Clipboard;
using Companion.Core.Input;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Host.Tests;

/// <summary>
/// M1.1 text transfer over real WSS: both directions, the limits, the privacy outcomes, gating, and
/// what happens on cancel, disconnect and revocation. The PC clipboard is a fake: no test touches the
/// real one.
/// </summary>
public sealed class TransferTests : IDisposable
{
    private const string Name = "companion.test";
    private const string Mixed = "שלום עולם, hello 👋\nשורה שנייה with \"quotes\" and \\ backslash\n\thttps://example.com/path?q=1&x=א";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakeClipboard _clipboard = new();

    public TransferTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task Copy_to_PC_puts_exactly_the_text_on_the_clipboard_with_Windows_line_breaks()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("t1", "clipboard", Mixed);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.False(result.TryGetProperty("warning", out JsonElement _));
        Assert.Equal(Mixed.Replace("\n", "\r\n", StringComparison.Ordinal), _clipboard.Text);
        Assert.DoesNotContain("paste", host.Input.Events);
    }

    [Fact]
    public async Task A_256_KB_transfer_arrives_exactly_in_acknowledged_parts()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var text = LargeText(ProtocolConstants.MaxTransferTextBytes);
        Assert.Equal(ProtocolConstants.MaxTransferTextBytes, Encoding.UTF8.GetByteCount(text));
        Assert.True(TransferText.Split(text).Count > 16, "the text needs many parts");

        var result = await phone.SendTextAsync("big", "clipboard", text);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(TransferText.ToCrLf(text), _clipboard.Text);
        Assert.Equal(1, _clipboard.Writes);
    }

    [Fact]
    public async Task Text_over_256_KB_is_refused_and_nothing_reaches_the_clipboard()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("huge", "clipboard", LargeText(ProtocolConstants.MaxTransferTextBytes + 4));

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal("too_large", result.GetProperty("error").GetString());
        Assert.True(result.GetProperty("bytes").GetInt64() > ProtocolConstants.MaxTransferTextBytes);
        Assert.Equal(0, _clipboard.Writes);
        await AssertStillConnected(phone);
    }

    [Fact]
    public async Task Paste_puts_the_text_on_the_clipboard_then_presses_Ctrl_V()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("p1", "paste", "פסקה\nparagraph");

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.False(result.TryGetProperty("warning", out JsonElement _));
        Assert.Equal("פסקה\r\nparagraph", _clipboard.Text);
        Assert.Equal(["paste"], host.Input.Events);
    }

    [Theory]
    [InlineData(TextInputOutcome.ElevatedTarget, "elevated_target")]
    [InlineData(TextInputOutcome.NoTarget, "no_target")]
    [InlineData(TextInputOutcome.ModifierHeld, "modifier_held")]
    [InlineData(TextInputOutcome.Failed, "input_failed")]
    public async Task When_Ctrl_V_cannot_be_pressed_the_text_stays_on_the_clipboard_with_a_warning(TextInputOutcome outcome, string warning)
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        host.Input.NextTextOutcome = outcome;

        var result = await phone.SendTextAsync("p1", "paste", "text");

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(warning, result.GetProperty("warning").GetString());
        Assert.Equal("text", _clipboard.Text);
    }

    [Fact]
    public async Task Type_it_types_the_text_without_touching_the_clipboard()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var text = string.Concat(Enumerable.Repeat("שלום 👋 typed\r\n", 20));

        var result = await phone.SendTextAsync("ty", "type", text);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(text.Replace("\r\n", "\n", StringComparison.Ordinal), host.Input.Typed);
        Assert.Equal(0, _clipboard.Writes);
        Assert.True(host.Input.Events.Count(e => e.StartsWith("type ", StringComparison.Ordinal)) > 1, "typed in several chunks");
    }

    [Fact]
    public async Task Type_it_refuses_more_than_2000_characters_and_types_nothing()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("ty", "type", new string('x', ProtocolConstants.MaxTypeChars + 1));

        Assert.Equal("too_large", result.GetProperty("error").GetString());
        Assert.Empty(host.Input.Typed);
    }

    [Theory]
    [InlineData(TextInputOutcome.ModifierHeld, "modifier_held")]
    [InlineData(TextInputOutcome.ElevatedTarget, "elevated_target")]
    [InlineData(TextInputOutcome.NoTarget, "no_target")]
    public async Task Type_it_fails_cleanly_when_Windows_would_not_take_the_input(TextInputOutcome outcome, string error)
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        host.Input.NextTextOutcome = outcome;

        var result = await phone.SendTextAsync("ty", "type", "hello");

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal(error, result.GetProperty("error").GetString());
        Assert.Empty(host.Input.Typed);
    }

    [Fact]
    public async Task Get_PC_clipboard_sends_the_text_in_parts_one_acknowledgement_at_a_time()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var text = LargeText(200_000);
        _clipboard.Text = TransferText.ToCrLf(text);

        // Stop-and-wait: without an acknowledgement, the host sends nothing after the first part.
        await phone.GetClipboardAsync("r1");
        var first = await phone.ReceiveAsync();
        Assert.Equal(0, first.GetProperty("part").GetInt32());
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        var assembled = new StringBuilder(first.GetProperty("text").GetString());
        var parts = first.GetProperty("parts").GetInt32();
        for (var part = 0; part < parts - 1; part++)
        {
            await phone.AckAsync("r1", part);
            var next = await phone.ReceiveAsync();
            Assert.Equal(part + 1, next.GetProperty("part").GetInt32());
            assembled.Append(next.GetProperty("text").GetString());
        }

        await phone.AckAsync("r1", parts - 1);
        Assert.Equal(text, assembled.ToString());
        Assert.True(parts > 10);
    }

    [Fact]
    public async Task Clipboard_text_round_trips_exactly_both_ways()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendTextAsync("t1", "clipboard", Mixed);
        var (text, result, _) = await phone.ReceiveClipboardAsync("r1");

        Assert.Null(result);
        Assert.Equal(Mixed, text);
    }

    [Theory]
    [InlineData(ClipboardReadStatus.Private, "private")]
    [InlineData(ClipboardReadStatus.Empty, "empty")]
    [InlineData(ClipboardReadStatus.NotText, "not_text")]
    [InlineData(ClipboardReadStatus.Busy, "clipboard_busy")]
    [InlineData(ClipboardReadStatus.Failed, "clipboard_failed")]
    public async Task Clipboard_refusals_are_reported_without_any_text(ClipboardReadStatus status, string error)
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        _clipboard.Text = "secret value that must not travel";
        _clipboard.ReadOverride = ClipboardReadResult.Of(status);

        var (text, result, parts) = await phone.ReceiveClipboardAsync("r1");

        Assert.Null(text);
        Assert.Equal(0, parts);
        Assert.Equal(error, result!.Value.GetProperty("error").GetString());
        Assert.DoesNotContain("secret", result.Value.GetRawText());
    }

    [Fact]
    public async Task Clipboard_text_too_large_to_send_is_refused_with_its_size()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        _clipboard.Text = LargeText(ProtocolConstants.MaxTransferTextBytes + 10);

        var (text, result, _) = await phone.ReceiveClipboardAsync("r1");

        Assert.Null(text);
        Assert.Equal("too_large", result!.Value.GetProperty("error").GetString());
        Assert.True(result.Value.GetProperty("bytes").GetInt64() > ProtocolConstants.MaxTransferTextBytes);
    }

    [Fact]
    public async Task Transfers_are_refused_over_the_development_transport_and_never_reach_the_clipboard()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Clipboard = _clipboard });
        var paired = await host.PairAsync();
        Assert.Empty(paired.Client.Ready.GetProperty("features").EnumerateArray());
        _clipboard.Text = "PC clipboard";

        await paired.Client.GetClipboardAsync("r1");
        Assert.Equal(CloseCodes.FeatureUnavailable, await paired.Client.ReceiveCloseAsync());

        await using var again = await host.AuthenticateAsync(paired.DeviceId, paired.Secret);
        await again.SendPartAsync("t1", "clipboard", 0, 1, "from phone");
        Assert.Equal(CloseCodes.FeatureUnavailable, await again.ReceiveCloseAsync());

        await using var third = await host.AuthenticateAsync(paired.DeviceId, paired.Secret);
        await third.SendPartAsync("t2", "type", 0, 1, "typed");
        Assert.Equal(CloseCodes.FeatureUnavailable, await third.ReceiveCloseAsync());

        Assert.Equal(0, _clipboard.Reads);
        Assert.Equal(0, _clipboard.Writes);
        Assert.Empty(host.Input.Typed);
        await paired.Client.DisposeAsync();
    }

    [Fact]
    public async Task Transfer_messages_before_authentication_are_refused()
    {
        await using var host = await StartAsync();
        await using var phone = await host.ConnectAsync();

        await phone.SendPartAsync("t1", "clipboard", 0, 1, "unauthenticated");

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Equal(0, _clipboard.Writes);
    }

    [Fact]
    public async Task One_transfer_at_a_time_ids_are_single_use_and_parts_must_arrive_in_order()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendPartAsync("a", "clipboard", 0, 2, "first half");
        Assert.Equal("transfer.ack", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        await phone.SendPartAsync("b", "clipboard", 0, 1, "overtaking");
        var busy = await phone.ReceiveAsync();
        Assert.Equal(("b", "busy"), (busy.GetProperty("id").GetString(), busy.GetProperty("error").GetString()));

        await phone.SendPartAsync("a", "clipboard", 0, 2, "repeated part");
        var outOfOrder = await phone.ReceiveAsync();
        Assert.Equal(("a", "out_of_order"), (outOfOrder.GetProperty("id").GetString(), outOfOrder.GetProperty("error").GetString()));

        var duplicate = await phone.SendTextAsync("a", "clipboard", "reused id");
        Assert.Equal("duplicate", duplicate.GetProperty("error").GetString());

        Assert.Equal(0, _clipboard.Writes);
        await AssertStillConnected(phone);
    }

    [Fact]
    public async Task A_cancelled_transfer_writes_nothing_and_its_later_parts_are_refused()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendPartAsync("c", "clipboard", 0, 3, "one");
        await phone.ReceiveAsync();
        await phone.CancelAsync("c");
        Assert.Equal("cancelled", (await phone.ReceiveAsync()).GetProperty("error").GetString());
        await phone.SendPartAsync("c", "clipboard", 1, 3, "two");
        Assert.Equal("out_of_order", (await phone.ReceiveAsync()).GetProperty("error").GetString());

        Assert.Equal(0, _clipboard.Writes);
        Assert.True((await phone.SendTextAsync("d", "clipboard", "next one works")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_disconnect_mid_transfer_writes_nothing()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();

        await phone.SendPartAsync("c", "paste", 0, 3, "one");
        await phone.ReceiveAsync();
        await phone.SendPartAsync("c", "paste", 1, 3, "two");
        await phone.ReceiveAsync();
        phone.Abort();

        await Eventually.TrueAsync(() => host.Server.Sessions.ConnectionCount == 0, "the session ended");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(0, _clipboard.Writes);
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task A_revocation_before_the_clipboard_write_prevents_the_write()
    {
        await using var host = await StartAsync();
        var paired = await host.PairAsync();
        _clipboard.Hold(); // The write waits, like a request queued behind a busy clipboard thread.

        await paired.Client.SendPartAsync("late", "paste", 0, 1, "must never arrive");
        Assert.Equal("transfer.ack", (await paired.Client.ReceiveAsync()).GetProperty("type").GetString());
        await _clipboard.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        host.Server.RevokeDevice(paired.DeviceId);
        Assert.Equal(CloseCodes.Revoked, await paired.Client.ReceiveCloseAsync());
        _clipboard.Release();
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(0, _clipboard.Writes);
        Assert.Null(_clipboard.Text);
        Assert.DoesNotContain("paste", host.Input.Events);
        await paired.Client.DisposeAsync();
    }

    [Fact]
    public async Task A_disconnect_while_typing_stops_the_typing()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        var text = new string('x', ProtocolConstants.MaxTypeChars);

        await phone.SendPartAsync("ty", "type", 0, 1, text);
        await Eventually.TrueAsync(() => host.Input.Typed.Length > 0, "typing started");
        phone.Abort();
        await Eventually.TrueAsync(() => host.Server.Sessions.ConnectionCount == 0, "the session ended");
        var typedAtEnd = host.Input.Typed.Length;
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.True(typedAtEnd < text.Length, "typing stopped before the end");
        Assert.Equal(typedAtEnd, host.Input.Typed.Length);
    }

    [Fact]
    public async Task Cancelling_Type_it_stops_between_chunks()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendPartAsync("ty", "type", 0, 1, new string('x', ProtocolConstants.MaxTypeChars));
        Assert.Equal("transfer.ack", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        await Eventually.TrueAsync(() => host.Input.Typed.Length > 0, "typing started");
        await phone.CancelAsync("ty");

        var result = await phone.ReceiveAsync();
        Assert.Equal("cancelled", result.GetProperty("error").GetString());
        Assert.True(host.Input.Typed.Length < ProtocolConstants.MaxTypeChars);
    }

    [Fact]
    public async Task Pointer_input_keeps_flowing_while_a_large_transfer_runs()
    {
        // Built before pairing: the PC's idle limit counts from the pairing request, and this client sends no heartbeats.
        var parts = TransferText.Split(LargeText(ProtocolConstants.MaxTransferTextBytes));
        var clock = Stopwatch.StartNew();
        await using var host = await StartAsync();
        string? endReason = null;
        var endedAt = TimeSpan.Zero;
        host.Server.Sessions.Ended += c =>
        {
            endedAt = clock.Elapsed;
            endReason = c.EndReason;
        };

        var pairing = clock.Elapsed;
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var paired = clock.Elapsed;

        // A client that ignores flow control: every part at once, with pointer input in between.
        var sent = 0;
        try
        {
            for (var part = 0; part < parts.Count; part++, sent = part)
            {
                await phone.SendPartAsync("load", "clipboard", part, parts.Count, parts[part]);
                await phone.MoveAsync(1, 0);
                if (part == parts.Count / 2)
                {
                    await phone.ButtonAsync("left", "down");
                    await phone.ButtonAsync("left", "up");
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or IOException)
        {
            // Say why and when the host ended the session, rather than only that the socket broke.
            var brokeAt = clock.Elapsed;
            while (endReason is null && clock.Elapsed - brokeAt < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Fail(
                $"the host ended the session mid-transfer ({endReason ?? "no reason reported"}; pairing from {pairing.TotalMilliseconds:0} ms " +
                $"to {paired.TotalMilliseconds:0} ms, ended at {endedAt.TotalMilliseconds:0} ms, the socket broke at {brokeAt.TotalMilliseconds:0} ms " +
                $"after {sent} of {parts.Count} parts; thread pool: " +
                $"{ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} waiting): {e.Message}");
        }

        // Still connected (no budget was exceeded). The receive loop handles messages in order, so once
        // the pong is back every move sent before it has been applied; the clipboard write, on a worker,
        // may finish before the last move does.
        await phone.PingAsync(42);
        await phone.ReceiveSkippingTransfersAsync("pong");
        await Eventually.TrueAsync(() => _clipboard.Writes == 1, "the transfer was delivered");
        var events = host.Input.Events;
        Assert.Equal(parts.Count, events.Count(e => e == "move 1,0"));
        Assert.Equal(["left down", "left up"], events.Where(e => e.StartsWith("left", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_button_press_during_a_large_transfer_is_handled_within_milliseconds()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var text = LargeText(ProtocolConstants.MaxTransferTextBytes);
        var transfer = Task.Run(() => phone.SendTextAsync("load", "clipboard", text), TestContext.Current.CancellationToken);

        // The well-behaved client paces parts by acknowledgement, so at most one part is ahead of a press.
        await Eventually.TrueAsync(() => !transfer.IsCompleted, "the transfer is running");
        var watch = Stopwatch.StartNew();
        await phone.ButtonAsync("right", "down");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("right down"), "the press arrived");
        var latency = watch.Elapsed;
        await phone.ButtonAsync("right", "up");

        Assert.True((await transfer).GetProperty("ok").GetBoolean());
        Assert.True(latency < TimeSpan.FromMilliseconds(250), $"press took {latency.TotalMilliseconds:F0} ms");
        await Eventually.TrueAsync(() => host.Input.Events.Contains("right up"), "the release arrived");
    }

    [Fact]
    public async Task Transferred_text_never_appears_in_any_log_output()
    {
        const string Canary = "CANARY-7f3e transfer secret שלום";
        using var logger = new CapturingLoggerProvider();
        await using var host = await StartAsync(logger);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendTextAsync("t1", "clipboard", Canary);
        await phone.SendTextAsync("t2", "paste", Canary);
        await phone.SendTextAsync("t3", "type", Canary);
        await phone.ReceiveClipboardAsync("r1");
        await phone.SendTextAsync("t4", "clipboard", LargeText(ProtocolConstants.MaxTransferTextBytes + 1) + Canary);
        await phone.SendPartAsync("bad", "clipboard", 1, 2, Canary);
        await phone.ReceiveAsync();

        Assert.DoesNotContain(logger.Messages, m => m.Contains("CANARY", StringComparison.Ordinal));
        Assert.NotEmpty(host.Input.Typed); // The transfers really happened.
    }

    [Fact]
    public async Task Transfer_reports_carry_sizes_and_codes_only()
    {
        await using var host = await StartAsync();
        var reports = new List<TransferReport>();
        host.Server.TransferFinished += reports.Add;
        var (phone, _, _) = await host.PairAsync("Reporting phone");
        await using var _ = phone;

        await phone.SendTextAsync("t1", "clipboard", "12345");
        _clipboard.ReadOverride = ClipboardReadResult.Of(ClipboardReadStatus.Private);
        await phone.ReceiveClipboardAsync("r1");

        await Eventually.TrueAsync(() => reports.Count == 2, "both transfers were reported");
        Assert.Equal(new TransferReport("Reporting phone", TransferDirection.ToPc, TransferDelivery.Clipboard, 5, null, null), reports[0]);
        Assert.Equal(new TransferReport("Reporting phone", TransferDirection.FromPc, null, 0, "private", null), reports[1]);
    }

    [Fact]
    public async Task Paste_and_Type_announce_their_keystrokes_first_but_Copy_to_PC_does_not()
    {
        await using var host = await StartAsync();
        var announced = 0;
        host.Server.TextInjecting += () => Interlocked.Increment(ref announced);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendTextAsync("c", "clipboard", "copied only");
        Assert.Equal(0, announced);
        await phone.SendTextAsync("p", "paste", "pasted");
        Assert.Equal(1, announced);
        await phone.SendTextAsync("t", "type", "typed");
        Assert.Equal(2, announced);
    }

    [Fact]
    public async Task A_large_part_as_the_very_first_message_after_pairing_approval_is_read_in_full()
    {
        // Approval completes while the receive loop already waits with the 1 KB pre-authentication
        // buffer; the first message after it must still get the full 32 KB.
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var text = new string('ש', 8000); // 16,000 bytes of UTF-8.

        var result = await phone.SendTextAsync("first", "clipboard", text);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(text, _clipboard.Text);
    }

    // The product's own 7 s of silence rather than the harness's 3 s: no test here waits for the idle timeout, and a
    // large transfer on a machine busy with the rest of the suite was closed for a stall of the test machine, not of the
    // host (the intermittent failure noted in the M2.0 and M2.3 reports).
    private Task<HostHarness> StartAsync(CapturingLoggerProvider? logger = null) =>
        HostHarness.StartAsync(o => o with { Tls = _tls, Clipboard = _clipboard, IdleTimeout = TimeSpan.FromSeconds(7) }, logger);

    private static async Task AssertStillConnected(PhoneClient phone)
    {
        await phone.PingAsync(42);
        var pong = await phone.ReceiveAsync();
        Assert.Equal("pong", pong.GetProperty("type").GetString());
    }

    /// <summary>Mixed Hebrew, ASCII, emoji and line breaks, exactly <paramref name="utf8Bytes"/> bytes of UTF-8.</summary>
    /// <summary>
    /// Text of <paramref name="utf8Bytes"/> UTF-8 bytes (a few more when the last line goes past), counted as it grows:
    /// measuring the whole text again for every line took several seconds under load, long enough for the PC's idle
    /// limit to end a session meanwhile (M2.5).
    /// </summary>
    private static string LargeText(int utf8Bytes)
    {
        var builder = new StringBuilder();
        var bytes = 0;
        var line = 0;
        while (bytes < utf8Bytes - 64)
        {
            var next = (line++ % 3) switch
            {
                0 => "שורה בעברית עם טקסט ארוך למדי 👋\n",
                1 => "An English line with \"quotes\", a tab\tand a URL https://example.com/x\n",
                _ => "Mixed: abc אבג 123 🎉 \\ end\n",
            };
            builder.Append(next);
            bytes += Encoding.UTF8.GetByteCount(next);
        }

        builder.Append('x', Math.Max(0, utf8Bytes - bytes));
        return builder.ToString();
    }
}
