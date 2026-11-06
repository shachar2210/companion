using System.Text.Json;
using Companion.Core.Context;
using Companion.Core.Keyboard;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>
/// M1.5 over real WSS sessions: which known app is in front (<c>context.app</c>), who hears it, and the
/// host's check of actions meant for one app. The app in front is a fake and input goes to a recording
/// controller: no test reads the real desktop or presses a key.
/// </summary>
public sealed class ContextSessionTests : IDisposable
{
    private const string Name = "companion.test";
    private static readonly AppIdentity VsCode = new(KnownApps.VsCode);
    private static readonly AppIdentity Chrome = new(KnownApps.Chrome);
    private static readonly AppIdentity Live12 = new(KnownApps.Ableton, 12);

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakeForegroundApps _apps = new();

    public ContextSessionTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task A_secure_session_gets_the_context_feature_and_hears_the_app_in_front_right_after_ready()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Equal(["clipboard", "context", "keyboard"], Features(phone).Order());
        var context = await phone.ReceiveAsync();
        Assert.Equal("context.app", context.GetProperty("type").GetString());
        Assert.Equal("vscode", context.GetProperty("app").GetString());
        Assert.False(context.TryGetProperty("version", out var version), $"unexpected version {version}");
    }

    [Fact]
    public async Task Only_the_app_id_is_sent_with_Ableton_Lives_version_and_null_for_anything_else()
    {
        _apps.Set(Live12);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var live = await phone.ReceiveAsync();
        Assert.Equal(["v", "type", "app", "version"], live.EnumerateObject().Select(p => p.Name));
        Assert.Equal(12, live.GetProperty("version").GetInt32());

        _apps.Set(null);
        var none = await ReceiveContextAsync(phone);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("app").ValueKind);
        Assert.Equal(["v", "type", "app"], none.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Rapid_switching_reaches_the_phone_as_the_app_it_settles_on_and_unchanged_apps_send_nothing()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync(debounce: TimeSpan.FromMilliseconds(300));
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        Assert.Equal("vscode", (await phone.ReceiveAsync()).GetProperty("app").GetString());

        foreach (var app in new AppIdentity?[] { Chrome, null, Live12, Chrome })
        {
            _apps.Set(app);
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.Equal("chrome", (await ReceiveContextAsync(phone)).GetProperty("app").GetString());

        // Back and forth to the same app: nothing new; a ping's pong comes first.
        _apps.Set(null);
        _apps.Set(Chrome);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task An_action_for_the_app_in_front_is_pressed_and_acknowledged()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ReceiveAsync(); // context.app

        await phone.AppActionAsync("vscode", ["ctrl", "Backquote"]);

        Assert.Equal([(phone.LastSeq, (string?)null)], await phone.ReceiveAnswersAsync(1));
        Assert.Contains("keys ctrl+Backquote", host.Input.Events);
    }

    [Fact]
    public async Task An_action_for_another_app_presses_nothing_and_the_phone_hears_the_app_really_in_front()
    {
        _apps.Set(Live12);
        await using var host = await StartAsync(debounce: TimeSpan.FromSeconds(30)); // The phone's view lags behind.
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        Assert.Equal("ableton", (await phone.ReceiveAsync()).GetProperty("app").GetString());

        // The user switched to Chrome; the debounced view hasn't caught up when Play/Stop is tapped.
        _apps.Set(Chrome);
        await phone.AppActionAsync("ableton", ["Space"]);

        var refused = await phone.ReceiveAsync();
        Assert.Equal("input.refused", refused.GetProperty("type").GetString());
        Assert.Equal(KeyboardErrors.WrongApp, refused.GetProperty("error").GetString());
        Assert.Equal("chrome", (await ReceiveContextAsync(phone)).GetProperty("app").GetString()); // Without waiting for the debounce.
        Assert.DoesNotContain(host.Input.Events, e => e.StartsWith("keys", StringComparison.Ordinal));
        Assert.Equal(Modifiers.None, host.Server.Input.HeldModifiers);
    }

    [Fact]
    public async Task The_app_check_uses_the_window_in_front_now_not_the_one_the_phone_was_told_about()
    {
        _apps.Set(Chrome);
        await using var host = await StartAsync(debounce: TimeSpan.FromSeconds(30));
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        Assert.Equal("chrome", (await phone.ReceiveAsync()).GetProperty("app").GetString());

        _apps.Set(VsCode); // Not yet published to the phone.
        await phone.AppActionAsync("vscode", ["F5"]);

        Assert.Equal([(phone.LastSeq, (string?)null)], await phone.ReceiveAnswersAsync(1));
        Assert.Contains("keys F5", host.Input.Events);
    }

    [Fact]
    public async Task A_refused_app_action_closes_the_edit_context_like_any_refusal()
    {
        _apps.Set(Chrome);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ReceiveAsync(); // context.app

        await phone.TextAsync("he", ctx: 1);
        await phone.AppActionAsync("vscode", ["ctrl", "KeyP"]);
        await phone.TextAsync("llo", ctx: 1);

        var answers = await phone.ReceiveAnswersAsync(3);
        Assert.Equal([null, KeyboardErrors.WrongApp, KeyboardErrors.ContextChanged], answers.Select(a => a.Error));
    }

    [Fact]
    public async Task General_actions_run_whatever_is_in_front()
    {
        _apps.Set(null);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.ReceiveAsync(); // context.app

        await phone.ActionAsync(["ctrl", "KeyC"]);

        Assert.Equal([(phone.LastSeq, (string?)null)], await phone.ReceiveAnswersAsync(1));
    }

    [Fact]
    public async Task A_host_that_cannot_tell_the_app_in_front_offers_no_context_and_closes_app_actions_with_4009()
    {
        await using var host = await StartAsync(foreground: false);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Equal(["clipboard", "keyboard"], Features(phone).Order());
        await phone.AppActionAsync("chrome", ["ctrl", "KeyT"]);

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.DoesNotContain(host.Input.Events, e => e.StartsWith("keys", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Over_the_development_transport_nothing_about_apps_is_sent()
    {
        _apps.Set(VsCode);
        await using var host = await HostHarness.StartAsync(o => o with { Foreground = _apps, ContextDebounce = TimeSpan.FromMilliseconds(20) });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        Assert.Empty(Features(phone));
        _apps.Set(Chrome);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Before_sign_in_nothing_about_apps_is_sent()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync();
        await using var stranger = await host.ConnectAsync();

        _apps.Set(Chrome);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await stranger.SendAsync(new { v = 1, type = "pair.request", code = "12345678", deviceName = "Stranger" });

        Assert.Equal(CloseCodes.PairingInvalid, await stranger.ReceiveCloseAsync()); // The close came first: no context.app.
    }

    [Fact]
    public async Task Only_the_session_in_control_hears_changes()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync();
        var first = await host.PairAsync("First");
        await first.Client.ReceiveAsync(); // context.app
        var second = await host.PairAsync("Second"); // Takes control; the first is closed as replaced.
        await using var a = first.Client;
        await using var b = second.Client;
        Assert.Equal("vscode", (await b.ReceiveAsync()).GetProperty("app").GetString());
        Assert.Equal(CloseCodes.SessionReplaced, await a.ReceiveCloseAsync());

        _apps.Set(Chrome);

        Assert.Equal("chrome", (await ReceiveContextAsync(b)).GetProperty("app").GetString());
    }

    [Fact]
    public async Task A_change_while_the_phone_drops_off_is_harmless_and_a_new_session_hears_the_current_app()
    {
        _apps.Set(VsCode);
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        await phone.ReceiveAsync(); // context.app
        phone.Abort(); // Wi-Fi drops.
        _apps.Set(Live12);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        var context = await again.ReceiveAsync();
        Assert.Equal("ableton", context.GetProperty("app").GetString());
        Assert.False(host.Server.Input.AnyButtonHeld);
    }

    [Fact]
    public async Task Held_modifiers_are_released_when_a_session_ends_whatever_the_app_in_front()
    {
        _apps.Set(Live12);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await phone.ReceiveAsync(); // context.app

        await phone.HoldAsync("shift", "down");
        await phone.AppActionAsync("chrome", ["ctrl", "KeyT"]); // Refused: wrong app.
        await phone.ReceiveAnswersAsync(2);
        Assert.Equal(Modifiers.Shift, host.Server.Input.HeldModifiers);
        phone.Abort();

        await Eventually.TrueAsync(() => host.Server.Input.HeldModifiers == Modifiers.None, "the held Shift released at the end of the session");
    }

    private async Task<HostHarness> StartAsync(TimeSpan? debounce = null, bool foreground = true) =>
        await HostHarness.StartAsync(o => o with
        {
            Tls = _tls,
            Foreground = foreground ? _apps : null,
            ContextDebounce = debounce ?? TimeSpan.FromMilliseconds(20),
        });

    /// <summary>The next context.app, skipping pongs and keyboard answers.</summary>
    private static async Task<JsonElement> ReceiveContextAsync(PhoneClient phone)
    {
        while (true)
        {
            var message = await phone.ReceiveAsync();
            if (message.GetProperty("type").GetString() == "context.app")
            {
                return message;
            }
        }
    }

    private static IEnumerable<string?> Features(PhoneClient phone) => phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());
}
