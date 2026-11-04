using System.Net.WebSockets;
using System.Text.Json;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>
/// M1.2 keyboard input over real WSS sessions: the feature, the answers, edit contexts, ordering, and
/// every path that releases held modifiers. Input goes to a recording controller: no test touches the
/// real keyboard.
/// </summary>
public sealed class KeyboardSessionTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;

    public KeyboardSessionTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task A_secure_session_gets_the_keyboard()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Equal(["clipboard", "keyboard"], Features(phone).Order());
    }

    [Fact]
    public async Task Over_the_development_transport_keyboard_input_closes_with_4009_and_nothing_is_pressed()
    {
        await using var host = await HostHarness.StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Empty(Features(phone));
        await phone.KeyAsync("KeyC", ["ctrl"]);

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Typed_text_and_autocorrect_edits_reach_the_PC_exactly_and_each_is_acknowledged()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var first = phone.LastSeq + 1;

        await phone.TextAsync("teh");
        await phone.TextAsync("the ", back: 3);
        await phone.TextAsync("שלום 👋");
        await phone.TextAsync("!\nnext\tline", back: 1); // One Backspace removes the whole emoji.
        await phone.TextAsync(string.Empty, back: 2);

        Assert.Equal(Enumerable.Range(0, 5).Select(i => (first + i, (string?)null)), await phone.ReceiveAnswersAsync(5));
        Assert.Equal("the שלום !\nnext\tli", host.Input.Typed);
        Assert.Equal(["edit 0 3", "edit 3 4", "edit 0 7", "edit 1 11", "edit 2 0"], host.Input.Events);
    }

    [Fact]
    public async Task Every_keyboard_message_gets_exactly_one_answer_in_order_with_its_seq_only()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var first = phone.LastSeq + 1;

        await phone.TextAsync("fine");
        await phone.KeyAsync("Enter");
        await phone.HoldAsync("shift", "down");
        await phone.HoldAsync("shift", "up");
        await phone.ActionAsync(["ctrl", "KeyA"]);
        await phone.PingAsync(1);

        for (var seq = first; seq < first + 5; seq++)
        {
            var ack = await phone.ReceiveAsync();
            Assert.Equal("input.ack", ack.GetProperty("type").GetString());
            Assert.Equal(seq, ack.GetProperty("seq").GetInt64());
            Assert.Equal(3, ack.EnumerateObject().Count()); // v, type, seq: nothing else.
        }

        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Pointer_input_gets_no_answer()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(3, 1);
        await phone.ButtonAsync("left", "down");
        await phone.ButtonAsync("left", "up");

        Assert.Equal("pong", (await PingPongAsync(phone)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Keyboard_and_mouse_input_arrive_in_the_order_they_were_sent()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(5, 0);
        await phone.TextAsync("hi");
        await phone.ButtonAsync("left", "down");
        await phone.KeyAsync("Enter");
        await phone.ButtonAsync("left", "up");
        await phone.ActionAsync(["ctrl", "KeyC"]);
        await PingPongAsync(phone);

        Assert.Equal(["move 5,0", "edit 0 2", "left down", "keys Enter", "left up", "keys ctrl+KeyC"], host.Input.Events);
    }

    [Fact]
    public async Task A_new_context_must_be_newer_and_start_empty()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("a", ctx: 2);
        await phone.TextAsync("b", back: 1, ctx: 3); // A new context that would delete what it never typed.
        await phone.TextAsync("c", ctx: 3); // That context stays closed.
        await phone.TextAsync("d", ctx: 1); // An older context.
        await phone.TextAsync("e", ctx: 4);

        Assert.Equal([null, KeyboardErrors.ContextChanged, KeyboardErrors.ContextChanged, KeyboardErrors.ContextChanged, null],
            (await phone.ReceiveAnswersAsync(5)).Select(a => a.Error));
        Assert.Equal("ae", host.Input.Typed);
    }

    public static TheoryData<string> Closers => ["click", "drag", "key", "hold", "action", "release all"];

    [Theory]
    [MemberData(nameof(Closers))]
    public async Task A_late_correction_after_a_click_key_or_shortcut_never_deletes_on_the_PC(string closer)
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("teh", ctx: 1);
        var answers = 1;
        switch (closer)
        {
            case "click":
                await phone.ButtonAsync("left", "down");
                await phone.ButtonAsync("left", "up");
                break;
            case "drag":
                await phone.DragStartAsync(2, 0);
                await phone.ButtonAsync("left", "up");
                break;
            case "key":
                await phone.KeyAsync("ArrowLeft");
                answers++;
                break;
            case "hold":
                await phone.HoldAsync("ctrl", "down");
                await phone.HoldAsync("ctrl", "up");
                answers += 2;
                break;
            case "action":
                await phone.ActionAsync(["ctrl", "KeyV"]);
                answers++;
                break;
            case "release all":
                await phone.ReleaseAllAsync();
                break;
        }

        await phone.TextAsync("the", back: 3, ctx: 1); // Computed before the phone saw the click.
        await phone.TextAsync("x", ctx: 2); // The phone's next context.

        var all = await phone.ReceiveAnswersAsync(answers + 2);
        Assert.Equal(KeyboardErrors.ContextChanged, all[^2].Error);
        Assert.Null(all[^1].Error);
        Assert.DoesNotContain(host.Input.Events, e => e.StartsWith("edit 3 ", StringComparison.Ordinal));
        Assert.Equal("tehx", host.Input.Typed);
    }

    [Fact]
    public async Task A_window_switch_on_the_PC_refuses_the_rest_of_the_context()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("teh", ctx: 1);
        Assert.Null((await phone.ReceiveAnswersAsync(1))[0].Error);
        host.Input.Focus = new FocusTarget(99, 98); // Alt+Tab with the PC's own keyboard.

        await phone.TextAsync("the", back: 3, ctx: 1);
        await phone.TextAsync(" more", ctx: 1);
        await phone.TextAsync("new", ctx: 2);

        Assert.Equal([KeyboardErrors.ContextChanged, KeyboardErrors.ContextChanged, null], (await phone.ReceiveAnswersAsync(3)).Select(a => a.Error));
        Assert.Equal("tehnew", host.Input.Typed);
    }

    [Fact]
    public async Task A_refused_edit_closes_its_context_so_nothing_computed_after_it_applies()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        host.Input.NextTextOutcome = TextInputOutcome.ElevatedTarget;

        await phone.TextAsync("a", ctx: 1);
        Assert.Equal("elevated_target", (await phone.ReceiveAnswersAsync(1))[0].Error);
        host.Input.NextTextOutcome = TextInputOutcome.Sent;

        await phone.TextAsync("b", back: 1, ctx: 1);
        await phone.TextAsync("c", ctx: 2);

        Assert.Equal([KeyboardErrors.ContextChanged, null], (await phone.ReceiveAnswersAsync(2)).Select(a => a.Error));
        Assert.Equal("c", host.Input.Typed);
    }

    [Fact]
    public async Task A_reconnected_phone_starts_its_contexts_again()
    {
        await using var host = await StartAsync();
        var (first, deviceId, secret) = await host.PairAsync();
        await first.TextAsync("a", ctx: 50);
        Assert.Null((await first.ReceiveAnswersAsync(1))[0].Error);
        await first.DisposeAsync();

        await using var second = await host.AuthenticateAsync(deviceId, secret);
        await second.TextAsync("b", ctx: 1);

        Assert.Null((await second.ReceiveAnswersAsync(1))[0].Error);
        Assert.Equal("ab", host.Input.Typed);
    }

    [Fact]
    public async Task Keys_and_actions_are_chords_pressed_in_one_go()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.KeyAsync("ArrowLeft", ["shift"], repeat: 3);
        await phone.ActionAsync(["ctrl", "KeyK"], ["ctrl", "KeyC"]);
        await phone.ActionAsync(["win"]);
        await phone.ActionAsync(["ctrl", "shift", "Escape"]);
        await PingPongAsync(phone);

        Assert.Equal(["keys shift+ArrowLeft x3", "keys ctrl+KeyK", "keys ctrl+KeyC", "keys win", "keys ctrl+shift+Escape"], host.Input.Events);
        Assert.Equal(Modifiers.None, host.Server.Input.HeldModifiers);
    }

    [Fact]
    public async Task A_held_modifier_stays_down_across_keys_until_the_user_releases_it()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.HoldAsync("alt", "down");
        await phone.KeyAsync("Tab");
        await phone.KeyAsync("Tab");
        await phone.HoldAsync("alt", "up");
        await PingPongAsync(phone);

        // The user's own release is plain (not masked): it picks the window in the Alt+Tab switcher.
        Assert.Equal(["mods alt down", "keys Tab (held alt)", "keys Tab (held alt)", "mods alt up"], host.Input.Events);
        Assert.Equal(Modifiers.None, host.Server.Input.HeldModifiers);
    }

    [Fact]
    public async Task A_dropped_connection_releases_held_modifiers()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await HoldAsync(host, phone, "alt", "shift");

        phone.Abort();

        await AssertReleasedAsync(host, "alt+shift");
    }

    [Fact]
    public async Task A_silent_connection_releases_held_modifiers_at_the_idle_timeout()
    {
        await using var host = await StartAsync(o => o with { IdleTimeout = TimeSpan.FromMilliseconds(400) });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "win");

        Assert.Null(await phone.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "win");
    }

    [Fact]
    public async Task A_replaced_session_releases_its_held_modifiers()
    {
        await using var host = await StartAsync();
        var (first, deviceId, secret) = await host.PairAsync();
        await using var _ = first;
        await HoldAsync(host, first, "ctrl");

        await using var second = await host.AuthenticateAsync(deviceId, secret);

        Assert.Equal(CloseCodes.SessionReplaced, await first.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "ctrl");
    }

    [Fact]
    public async Task Revoking_the_device_releases_its_held_modifiers()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "shift");

        host.Server.RevokeAllDevices();

        Assert.Equal(CloseCodes.Revoked, await phone.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "shift");
    }

    [Fact]
    public async Task Stopping_the_host_releases_held_modifiers()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "alt");

        var closed = phone.ReceiveCloseAsync();
        await host.Server.StopAsync();

        Assert.Equal((int)WebSocketCloseStatus.EndpointUnavailable, await closed);
        await AssertReleasedAsync(host, "alt");
    }

    [Fact]
    public async Task A_protocol_error_releases_held_modifiers()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "ctrl");

        await phone.SendAsync(new { v = 1, type = "input.key", seq = phone.LastSeq, key = "KeyV", mods = new[] { "ctrl" } }); // seq not increasing

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "ctrl");
        Assert.DoesNotContain(host.Input.Events, e => e.Contains("KeyV", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_needing_a_missing_feature_releases_held_modifiers()
    {
        await using var host = await StartAsync(o => o with { Features = [Feature.Keyboard] }); // No clipboard.
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "alt");

        await phone.GetClipboardAsync("r1");

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "alt");
    }

    [Fact]
    public async Task Flooding_the_keyboard_budget_closes_the_session_and_releases_held_modifiers()
    {
        // A tiny budget, so the flood exceeds it however slowly the test machine sends.
        await using var host = await StartAsync(o => o with { Budgets = RateBudgets.Default with { Keyboard = new BudgetSpec(5, 0.5) } });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "shift");

        for (var i = 0; i < 50 && phone.State == WebSocketState.Open; i++)
        {
            try
            {
                await phone.KeyAsync("ArrowDown");
            }
            catch (WebSocketException)
            {
                break; // Closed under us: the budget did its job.
            }
        }

        Assert.Equal(CloseCodes.RateLimited, await phone.ReceiveCloseAsync());
        await AssertReleasedAsync(host, "shift");
    }

    [Fact]
    public async Task Release_all_releases_held_modifiers_and_keeps_the_session()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await HoldAsync(host, phone, "ctrl");

        await phone.ReleaseAllAsync();
        await phone.TextAsync("ok");
        await PingPongAsync(phone);

        Assert.Equal(["mods ctrl down", "mods ctrl up masked", "edit 0 2"], host.Input.Events);
    }

    [Fact]
    public async Task Text_is_refused_while_a_modifier_is_held_and_the_phone_is_told()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.HoldAsync("ctrl", "down");

        await phone.TextAsync("abc");

        Assert.Equal<(long, string?)>([(phone.LastSeq - 1, null), (phone.LastSeq, "modifier_held")], await phone.ReceiveAnswersAsync(2));
        Assert.Equal(string.Empty, host.Input.Typed);
    }

    [Fact]
    public async Task Keyboard_input_Windows_refuses_is_reported_with_its_seq_and_a_code_only()
    {
        const string Canary = "CANARY-typed";
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        host.Input.NextTextOutcome = TextInputOutcome.ElevatedTarget;

        await phone.TextAsync(Canary);
        var text = await phone.ReceiveAsync();
        await phone.KeyAsync("KeyQ", ["ctrl"]);
        var key = await phone.ReceiveAsync();
        await phone.ActionAsync(["alt", "Tab"]);
        var action = await phone.ReceiveAsync();

        AssertRefused(text, phone.LastSeq - 2, "elevated_target");
        AssertRefused(key, phone.LastSeq - 1, "elevated_target");
        AssertRefused(action, phone.LastSeq, "elevated_target");
        Assert.DoesNotContain("CANARY", text.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("KeyQ", key.GetRawText(), StringComparison.Ordinal);
        await PingPongAsync(phone); // The session stays.
    }

    [Fact]
    public async Task Keyboard_input_pauses_the_console_commands_before_it_is_injected()
    {
        await using var host = await StartAsync();
        var announced = 0;
        host.Server.TextInjecting += () => Interlocked.Increment(ref announced);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.MoveAsync(1, 1);
        await PingPongAsync(phone);
        Assert.Equal(0, announced); // The touchpad never does.

        await phone.TextAsync("r");
        await phone.KeyAsync("KeyY");
        await phone.HoldAsync("alt", "down");
        await phone.ActionAsync(["KeyQ"]);
        await PingPongAsync(phone);
        Assert.Equal(4, announced);
    }

    [Fact]
    public async Task Typed_text_and_key_names_never_appear_in_any_log()
    {
        using var logger = new CapturingLoggerProvider();
        await using var host = await StartAsync(logger: logger);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("CANARY-keyboard שלום");
        await phone.KeyAsync("PrintScreen", ["win"]);
        await phone.HoldAsync("alt", "down");
        await phone.ActionAsync(["ctrl", "shift", "PageDown"]);
        await phone.TextAsync("CANARY-refused", ctx: 2);
        Assert.Equal("modifier_held", (await phone.ReceiveAnswersAsync(5))[^1].Error); // Alt is held.
        await phone.SendAsync(new { v = 1, type = "input.key", seq = phone.LastSeq + 1, key = "CANARYKey" }); // invalid: closes

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        Assert.DoesNotContain(logger.Messages, m => m.Contains("CANARY", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("PrintScreen", StringComparison.Ordinal) || m.Contains("PageDown", StringComparison.Ordinal));
    }

    /// <summary>A TLS host: it offers the keyboard and the clipboard, unless <paramref name="configure"/> says otherwise.</summary>
    private Task<HostHarness> StartAsync(Func<CompanionServerOptions, CompanionServerOptions>? configure = null, CapturingLoggerProvider? logger = null) =>
        HostHarness.StartAsync(
            o =>
            {
                var secure = o with { Tls = _tls };
                return configure?.Invoke(secure) ?? secure;
            },
            logger);

    private static IEnumerable<string?> Features(PhoneClient phone) => phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());

    /// <summary>A ping and its pong, skipping keyboard acknowledgements: everything sent before has been applied.</summary>
    private static async Task<JsonElement> PingPongAsync(PhoneClient phone)
    {
        await phone.PingAsync(7);
        while (true)
        {
            var message = await phone.ReceiveAsync();
            var type = message.GetProperty("type").GetString();
            if (type == "pong")
            {
                return message;
            }

            Assert.Equal("input.ack", type);
        }
    }

    private static async Task HoldAsync(HostHarness host, PhoneClient phone, params string[] modifiers)
    {
        foreach (var modifier in modifiers)
        {
            await phone.HoldAsync(modifier, "down");
        }

        await Eventually.TrueAsync(() => KeyTable.Each(host.Server.Input.HeldModifiers).Count() == modifiers.Length, "the modifiers are held");
    }

    private static async Task AssertReleasedAsync(HostHarness host, string modifiers)
    {
        await Eventually.TrueAsync(() => host.Server.Input.HeldModifiers == Modifiers.None, "every modifier is released");
        Assert.Contains($"mods {modifiers} up masked", host.Input.Events);
    }

    private static void AssertRefused(JsonElement message, long seq, string error)
    {
        Assert.Equal("input.refused", message.GetProperty("type").GetString());
        Assert.Equal(seq, message.GetProperty("seq").GetInt64());
        Assert.Equal(error, message.GetProperty("error").GetString());
        Assert.Equal(4, message.EnumerateObject().Count()); // v, type, seq, error: nothing else.
    }
}
