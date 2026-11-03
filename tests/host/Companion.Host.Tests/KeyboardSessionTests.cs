using System.Net.WebSockets;
using System.Text.Json;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>
/// M1.2 keyboard input over real WSS sessions. The host offers the keyboard feature only when a test
/// asks for it (production doesn't yet, until the phone's keyboard is complete). Input goes to a
/// recording controller: no test touches the real keyboard.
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
    public async Task The_keyboard_is_built_but_not_offered_yet_so_keyboard_input_closes_with_4009()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Equal(["clipboard"], Features(phone));
        await phone.TextAsync("not typed");

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task Over_the_development_transport_keyboard_input_closes_with_4009_and_nothing_is_pressed()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Features = [Feature.Clipboard, Feature.Keyboard] });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Empty(Features(phone));
        await phone.KeyAsync("KeyC", ["ctrl"]);

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.Empty(host.Input.Events);
    }

    [Fact]
    public async Task A_secure_session_gets_the_keyboard_when_the_host_offers_it()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Equal(["clipboard", "keyboard"], Features(phone));
    }

    [Fact]
    public async Task Typed_text_and_autocorrect_edits_reach_the_PC_exactly()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("teh");
        await phone.TextAsync("the ", back: 3);
        await phone.TextAsync("שלום 👋");
        await phone.TextAsync("!\nnext\tline", back: 1); // One Backspace removes the whole emoji.
        await phone.TextAsync(string.Empty, back: 2);
        await PingPongAsync(phone);

        Assert.Equal("the שלום !\nnext\tli", host.Input.Typed);
        Assert.Equal(["edit 0 3", "edit 3 4", "edit 0 7", "edit 1 11", "edit 2 0"], host.Input.Events);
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
        var refused = await phone.ReceiveAsync();

        AssertRefused(refused, phone.LastSeq, "modifier_held");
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
    public async Task Keyboard_input_that_was_typed_gets_no_reply()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.TextAsync("fine");
        await phone.KeyAsync("Enter");

        var next = await PingPongAsync(phone);
        Assert.Equal("pong", next.GetProperty("type").GetString());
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
        await phone.TextAsync("CANARY-refused");
        await phone.ReceiveAsync(); // input.refused (Alt is held)
        await phone.SendAsync(new { v = 1, type = "input.key", seq = phone.LastSeq + 1, key = "CANARYKey" }); // invalid: closes

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        Assert.DoesNotContain(logger.Messages, m => m.Contains("CANARY", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("PrintScreen", StringComparison.Ordinal) || m.Contains("PageDown", StringComparison.Ordinal));
    }

    /// <summary>A TLS host that offers the keyboard (and the clipboard), unless <paramref name="configure"/> says otherwise.</summary>
    private Task<HostHarness> StartAsync(Func<CompanionServerOptions, CompanionServerOptions>? configure = null, CapturingLoggerProvider? logger = null) =>
        HostHarness.StartAsync(
            o =>
            {
                var secure = o with { Tls = _tls, Features = [Feature.Clipboard, Feature.Keyboard] };
                return configure?.Invoke(secure) ?? secure;
            },
            logger);

    private static IEnumerable<string?> Features(PhoneClient phone) => phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());

    /// <summary>A ping and its pong: everything sent before has been applied.</summary>
    private static async Task<JsonElement> PingPongAsync(PhoneClient phone)
    {
        await phone.PingAsync(7);
        var pong = await phone.ReceiveAsync();
        Assert.Equal("pong", pong.GetProperty("type").GetString());
        return pong;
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
