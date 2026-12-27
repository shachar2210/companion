using System.Collections.Concurrent;
using System.Text.Json;
using Companion.Core;
using Companion.Core.Buttons;
using Companion.Core.Keyboard;
using Companion.Core.Media;
using Companion.Core.Power;

namespace Companion.Host.Tests;

/// <summary>Records what buttons would open; opens nothing.</summary>
internal sealed class FakeShellLauncher : IShellLauncher
{
    public ConcurrentQueue<(ButtonKind Kind, string Target)> Opened { get; } = new();

    public LaunchOutcome Answer { get; set; } = LaunchOutcome.Opened;

    public Task<LaunchOutcome> OpenAsync(ButtonKind kind, string target, CancellationToken token)
    {
        Opened.Enqueue((kind, target));
        return Task.FromResult(Answer);
    }
}

internal sealed class FakeButtonIcons(string? png) : IButtonIcons
{
    public string? PngBase64(ButtonKind kind, string path) => kind == ButtonKind.App ? png : null;
}

/// <summary>A media source in memory: what it says plays, and every control and volume change asked of it.</summary>
internal sealed class FakeMediaSource : IMediaSource
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public MediaReading Reading { get; set; } = new(
        new MediaNowPlaying("Night Drive", "The Example Band", "Late Hours", MediaStatus.Playing, 61_234, 200_040, false, true, true, true, true,
            new MediaArtwork("a3f9c2d1", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3])),
        new MediaVolume(42, false));

    public int Reads;

    public Task<MediaReading> ReadAsync(CancellationToken token)
    {
        Interlocked.Increment(ref Reads);
        return Task.FromResult(Reading);
    }

    public Task<bool> ControlAsync(MediaAction action, long? positionMs, CancellationToken token)
    {
        Calls.Enqueue(positionMs is { } p ? $"{action} {p}" : action.ToString());
        return Task.FromResult(true);
    }

    public Task<bool> SetVolumeAsync(int? level, bool? muted, CancellationToken token)
    {
        Calls.Enqueue($"volume {level?.ToString() ?? "-"} {muted?.ToString() ?? "-"}");
        Reading = Reading with { Volume = new MediaVolume(level ?? Reading.Volume!.Value.Level, muted ?? Reading.Volume!.Value.Muted) };
        return Task.FromResult(true);
    }
}

/// <summary>Power that never touches the PC: records what it was asked, offers what the test says.</summary>
internal sealed class FakePowerControl : IPowerControl
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public List<PowerAction> Offered { get; } = [PowerAction.Lock, PowerAction.ScreenOff, PowerAction.Hibernate, PowerAction.Restart, PowerAction.Shutdown];

    public IReadOnlyList<PowerAction> Available() => Offered;

    public PowerOutcome Run(PowerAction action, TimeSpan grace)
    {
        Calls.Enqueue($"{action} {(int)grace.TotalSeconds}");
        return PowerOutcome.Done;
    }

    public PowerOutcome Cancel()
    {
        Calls.Enqueue("cancel");
        return PowerOutcome.Done;
    }
}

/// <summary>
/// M2.5 over real WSS sessions: the owner's buttons (who gets them, what the phone sees and never sees, every kind of press,
/// the answers), Now Playing (artwork once, the owner's switch, controls, the volume slider's latest value) and power (what
/// the PC offers, the countdown and its cancel, the switch). Everything the PC would open, play or switch off is a stand-in.
/// </summary>
public sealed class ButtonsMediaPowerTests : IDisposable
{
    private const string Name = "companion.test";
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg==";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("companion-buttons-test-");
    private readonly FakeShellLauncher _shell = new();
    private readonly FakeMediaSource _media = new();
    private readonly FakePowerControl _power = new();
    private readonly OwnerSwitch _mediaSwitch = new(true);
    private readonly OwnerSwitch _powerSwitch = new(true);
    private readonly MemoryButtonStore _store;
    private readonly ButtonBoard _board;

    public ButtonsMediaPowerTests()
    {
        _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);
        var app = Path.Combine(_root.FullName, "Music.exe");
        File.WriteAllBytes(app, [0x4D, 0x5A]);
        _store = new MemoryButtonStore(
        [
            new ButtonDefinition("b1Xk2pQ7", "Music", ButtonKind.App, ButtonsProtocol.Colors.Green, Path: app),
            new ButtonDefinition("Lm4-Rt_8", "Downloads", ButtonKind.Folder, ButtonsProtocol.Colors.Yellow, Path: _root.FullName, Icon: "download"),
            new ButtonDefinition("sWc1gJb7", "News", ButtonKind.Website, ButtonsProtocol.Colors.Red, Url: "https://news.example/today"),
            new ButtonDefinition("Kq2Lx9Vn", "Sign-off", ButtonKind.Text, ButtonsProtocol.Colors.Teal, Text: "Best wishes,\nSam"),
            new ButtonDefinition("4Pz8Wm1R", "Mute mic", ButtonKind.Keys, ButtonsProtocol.Colors.Purple, Icon: "mic-off",
                Chords: [new KeyChord(Modifiers.Win | Modifiers.Alt, Key.KeyK)]),
        ]);
        _board = new ButtonBoard(_store);
    }

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task Only_a_secure_host_with_them_offers_buttons_media_and_power()
    {
        await using (var host = await StartAsync())
        {
            var (phone, _, _) = await host.PairAsync();
            await using var connection = phone;
            Assert.Contains("buttons", Features(phone));
            Assert.Contains("media", Features(phone));
            Assert.Contains("power", Features(phone));
        }

        await using (var host = await HostHarness.StartAsync(o => o with { Tls = _tls }))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var connection = phone;
            Assert.DoesNotContain("buttons", Features(phone));
            Assert.DoesNotContain("media", Features(phone));
            Assert.DoesNotContain("power", Features(phone));
        }

        // The development transport never gets them, whatever the host has.
        await using (var host = await HostHarness.StartAsync(o => o with { Buttons = _board, Media = _media, Power = _power }))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var connection = phone;
            Assert.Empty(Features(phone));
            await phone.SendAsync(new { v = 1, type = "buttons.run", id = "b1Xk2pQ7", req = 1 });
            Assert.Equal(4009, await phone.ReceiveCloseAsync());
            Assert.Empty(_shell.Opened);
        }
    }

    [Fact]
    public async Task The_phone_sees_labels_colors_icons_and_hints_never_paths_addresses_or_text()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;

        var state = await ReceiveTypeAsync(phone, "buttons.state");
        var buttons = state.GetProperty("buttons").EnumerateArray().ToList();
        Assert.Equal(["Music", "Downloads", "News", "Sign-off", "Mute mic"], buttons.Select(b => b.GetProperty("label").GetString()));
        Assert.Equal(["app", "folder", "website", "text", "keys"], buttons.Select(b => b.GetProperty("kind").GetString()));
        Assert.Equal(Png, buttons[0].GetProperty("image").GetString()); // The app's own icon, as the owner chose none.
        Assert.False(buttons[0].TryGetProperty("icon", out _));
        Assert.Equal("download", buttons[1].GetProperty("icon").GetString());
        Assert.False(buttons[1].TryGetProperty("image", out _)); // A folder shows its icon from the set, never Windows' own.
        Assert.Equal("globe", buttons[2].GetProperty("icon").GetString()); // A website without one shows the globe.
        Assert.Equal("pen", buttons[3].GetProperty("icon").GetString());
        Assert.Equal("mic-off", buttons[4].GetProperty("icon").GetString());
        Assert.Equal("Win+Alt+K", buttons[4].GetProperty("hint").GetString());
        Assert.False(buttons[3].TryGetProperty("hint", out _)); // A text button's words stay on the PC.

        var raw = state.GetRawText();
        Assert.DoesNotContain("Music.exe", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(_root.Name, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("news.example", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Best wishes", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_the_owner_saves_reaches_the_phone_at_once()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "buttons.state");

        Assert.Null(_board.Save([.. _board.Buttons.Skip(1).Take(2)]));

        var state = await ReceiveTypeAsync(phone, "buttons.state");
        Assert.Equal(["Downloads", "News"], state.GetProperty("buttons").EnumerateArray().Select(b => b.GetProperty("label").GetString()));
        Assert.Equal(1, _store.Saves);

        // The PC never keeps a button that breaks the rules.
        Assert.NotNull(_board.Save([new ButtonDefinition("Zz9-yy_X", "Bad", ButtonKind.Website, ButtonsProtocol.Colors.Blue, Url: "javascript:alert(1)")]));
        Assert.NotNull(_board.Save([new ButtonDefinition("Zz9-yy_X", "Bad", ButtonKind.App, ButtonsProtocol.Colors.Blue, Path: "relative\\path.exe")]));
        Assert.Equal(1, _store.Saves);
    }

    [Fact]
    public async Task Pressing_buttons_does_what_the_PC_keeps_and_answers_each_press()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "buttons.state");

        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "4Pz8Wm1R", req = 1 });
        Assert.True((await ResultAsync(phone, 1)).GetProperty("ok").GetBoolean());
        Assert.Contains(host.Input.Events, e => e.StartsWith("keys", StringComparison.Ordinal) && e.Contains("KeyK", StringComparison.Ordinal));

        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "Kq2Lx9Vn", req = 2 });
        Assert.True((await ResultAsync(phone, 2)).GetProperty("ok").GetBoolean());
        Assert.Equal("Best wishes,\nSam", host.Input.Typed);

        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "b1Xk2pQ7", req = 3 });
        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "Lm4-Rt_8", req = 4 });
        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "sWc1gJb7", req = 5 });
        foreach (var req in new[] { 3, 4, 5 })
        {
            Assert.True((await ResultAsync(phone, req)).GetProperty("ok").GetBoolean());
        }

        Assert.Equal(
            [(ButtonKind.App, Path.Combine(_root.FullName, "Music.exe")), (ButtonKind.Folder, _root.FullName), (ButtonKind.Website, "https://news.example/today")],
            [.. _shell.Opened.OrderBy(o => o.Kind)]);
    }

    [Fact]
    public async Task A_press_the_PC_cant_do_is_answered_with_why()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "buttons.state");

        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "ZZZZZZZZ", req = 1 });
        Assert.Equal("unknown", (await ResultAsync(phone, 1)).GetProperty("error").GetString());

        _shell.Answer = LaunchOutcome.Missing;
        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "b1Xk2pQ7", req = 2 });
        Assert.Equal("missing", (await ResultAsync(phone, 2)).GetProperty("error").GetString());

        host.Input.NextTextOutcome = Companion.Core.Input.TextInputOutcome.ElevatedTarget;
        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "Kq2Lx9Vn", req = 3 });
        Assert.Equal("elevated_target", (await ResultAsync(phone, 3)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task One_text_button_types_at_a_time()
    {
        var long_ = string.Concat(Enumerable.Repeat("All work and no play. ", 90)); // About 30 chunks with pauses between them.
        Assert.Null(_board.Save([.. _board.Buttons, new ButtonDefinition("LongText", "Long", ButtonKind.Text, ButtonsProtocol.Colors.Gray, Text: long_.Trim())]));
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "buttons.state");

        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "LongText", req = 1 });
        await phone.SendAsync(new { v = 1, type = "buttons.run", id = "LongText", req = 2 });

        Assert.Equal("busy", (await ResultAsync(phone, 2)).GetProperty("error").GetString());
        Assert.True((await ResultAsync(phone, 1)).GetProperty("ok").GetBoolean());
        Assert.Equal(long_.Trim(), host.Input.Typed);
    }

    [Fact]
    public async Task Now_playing_sends_the_artwork_once_then_only_its_id()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;

        await phone.SendAsync(new { v = 1, type = "media.get" });
        var art = await ReceiveTypeAsync(phone, "media.art");
        Assert.Equal("a3f9c2d1", art.GetProperty("id").GetString());
        Assert.Equal("image/jpeg", art.GetProperty("mime").GetString());
        Assert.Equal(Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]), art.GetProperty("data").GetString());
        var state = await ReceiveTypeAsync(phone, "media.state");
        var session = state.GetProperty("session");
        Assert.Equal("Night Drive", session.GetProperty("title").GetString());
        Assert.Equal("playing", session.GetProperty("status").GetString());
        Assert.Equal(61_234, session.GetProperty("positionMs").GetInt64());
        Assert.Equal("a3f9c2d1", session.GetProperty("art").GetString());
        Assert.Equal(42, state.GetProperty("volume").GetProperty("level").GetInt32());

        await phone.SendAsync(new { v = 1, type = "media.get" });
        var (message, _) = await phone.ReceiveAnyAsync();
        Assert.Equal("media.state", message!.Value.GetProperty("type").GetString()); // No second media.art for the same picture.
    }

    [Fact]
    public async Task With_the_owners_switch_off_nothing_is_read_or_changed()
    {
        _mediaSwitch.Enabled = false;
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;

        await phone.SendAsync(new { v = 1, type = "media.control", action = "toggle" });
        await phone.SendAsync(new { v = 1, type = "media.volume", level = 100 });
        await phone.SendAsync(new { v = 1, type = "media.get" });
        var state = await ReceiveTypeAsync(phone, "media.state");

        Assert.Equal("disabled", state.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("session").ValueKind);
        Assert.Equal(JsonValueKind.Null, state.GetProperty("volume").ValueKind);
        Assert.Empty(_media.Calls);
        Assert.Equal(0, _media.Reads);
    }

    [Fact]
    public async Task Controls_reach_the_app_and_a_volume_slider_ends_on_its_last_value()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;

        await phone.SendAsync(new { v = 1, type = "media.control", action = "next" });
        await phone.SendAsync(new { v = 1, type = "media.control", action = "seek", positionMs = 30_000 });
        for (var level = 10; level <= 60; level += 10)
        {
            await phone.SendAsync(new { v = 1, type = "media.volume", level });
        }

        await Eventually.TrueAsync(() => _media.Calls.Contains("volume 60 -"), "the slider's last value reaches the PC");
        var calls = _media.Calls.ToList();
        Assert.Equal(["Next", "Seek 30000"], calls.Take(2));
        Assert.True(calls.Count(c => c.StartsWith("volume", StringComparison.Ordinal)) <= 6);
        Assert.Equal("volume 60 -", calls.Last(c => c.StartsWith("volume", StringComparison.Ordinal)));
        var state = await ReceiveTypeAsync(phone, "media.state");
        Assert.Equal(JsonValueKind.Object, state.GetProperty("session").ValueKind);
    }

    [Fact]
    public async Task Power_says_what_this_PC_offers_and_locks_it_when_asked()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;

        var state = await ReceiveTypeAsync(phone, "power.state");
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(["lock", "screen_off", "hibernate", "restart", "shutdown"], state.GetProperty("actions").EnumerateArray().Select(a => a.GetString()));

        await phone.SendAsync(new { v = 1, type = "power.run", action = "lock" });
        var result = await ReceiveTypeAsync(phone, "power.result");
        Assert.Equal("lock", result.GetProperty("action").GetString());
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(["Lock 30"], _power.Calls);

        await phone.SendAsync(new { v = 1, type = "power.run", action = "sleep" }); // This PC offers hibernate instead.
        result = await ReceiveTypeAsync(phone, "power.result");
        Assert.Equal("unsupported", result.GetProperty("error").GetString());
        Assert.Single(_power.Calls);
    }

    [Fact]
    public async Task A_shutdown_counts_down_and_either_side_can_stop_it()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "power.state");

        await phone.SendAsync(new { v = 1, type = "power.run", action = "shutdown" });
        Assert.True((await ReceiveTypeAsync(phone, "power.result")).GetProperty("ok").GetBoolean());
        var state = await ReceiveTypeAsync(phone, "power.state");
        var pending = state.GetProperty("pending");
        Assert.Equal("shutdown", pending.GetProperty("action").GetString());
        Assert.InRange(pending.GetProperty("remainingMs").GetInt32(), 25_000, 30_000);
        Assert.NotNull(host.Server.Power!.Pending);

        await phone.SendAsync(new { v = 1, type = "power.cancel" });
        var cancelled = await ReceiveTypeAsync(phone, "power.result");
        Assert.Equal("cancel", cancelled.GetProperty("action").GetString());
        Assert.True(cancelled.GetProperty("ok").GetBoolean());
        state = await ReceiveTypeAsync(phone, "power.state");
        Assert.False(state.TryGetProperty("pending", out _));
        Assert.Equal(["Shutdown 30", "cancel"], _power.Calls);

        // Nothing on its way: nothing to stop, and nothing of anyone else's is ever cancelled.
        await phone.SendAsync(new { v = 1, type = "power.cancel" });
        Assert.Equal("not_pending", (await ReceiveTypeAsync(phone, "power.result")).GetProperty("error").GetString());
        Assert.Equal(2, _power.Calls.Count);

        // The owner's Cancel on the PC.
        await phone.SendAsync(new { v = 1, type = "power.run", action = "restart" });
        await ReceiveTypeAsync(phone, "power.result");
        Assert.Null(host.Server.Power.Cancel("You, on this PC"));
        Assert.Null(host.Server.Power.Pending);
    }

    [Fact]
    public async Task With_the_power_switch_off_the_phone_is_told_and_nothing_happens()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var connection = phone;
        await ReceiveTypeAsync(phone, "power.state");

        _powerSwitch.Enabled = false;
        var state = await ReceiveTypeAsync(phone, "power.state");
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.Empty(state.GetProperty("actions").EnumerateArray());

        await phone.SendAsync(new { v = 1, type = "power.run", action = "shutdown" });
        Assert.Equal("disabled", (await ReceiveTypeAsync(phone, "power.result")).GetProperty("error").GetString());
        Assert.Empty(_power.Calls);
    }

    [Fact]
    public void Buttons_kept_on_disk_are_checked_again_when_read()
    {
        var data = ButtonSetFormat.Serialize(_board.Buttons);
        var read = ButtonSetFormat.Deserialize(data);
        Assert.Equal(_board.Buttons, read.Buttons);
        Assert.Null(read.Problem);

        var edited = System.Text.Encoding.UTF8.GetString(data)
            .Replace("https://news.example/today", "file:///C:/Windows/System32/cmd.exe", StringComparison.Ordinal);
        var checkedAgain = ButtonSetFormat.Deserialize(System.Text.Encoding.UTF8.GetBytes(edited));
        Assert.DoesNotContain(checkedAgain.Buttons, b => b.Kind == ButtonKind.Website);
        Assert.NotNull(checkedAgain.Problem);

        // An icon this version doesn't know is only a look: the button stays, with its kind's own.
        var unknownIcon = System.Text.Encoding.UTF8.GetString(data).Replace("\"download\"", "\"<svg onload=x>\"", StringComparison.Ordinal);
        var kept = ButtonSetFormat.Deserialize(System.Text.Encoding.UTF8.GetBytes(unknownIcon));
        Assert.Equal(5, kept.Buttons.Count);
        Assert.Null(kept.Buttons[1].Icon);
        Assert.Null(kept.Problem);
        Assert.DoesNotContain("Music", _board.Buttons[0].ToString(), StringComparison.Ordinal); // Labels and targets stay out of logs.
    }

    private Task<HostHarness> StartAsync() =>
        HostHarness.StartAsync(o => o with
        {
            Tls = _tls,
            Buttons = _board,
            ButtonShell = _shell,
            ButtonIcons = new FakeButtonIcons(Png),
            Media = _media,
            MediaAccess = _mediaSwitch,
            Power = _power,
            PowerAccess = _powerSwitch,
        });

    private static IEnumerable<string?> Features(PhoneClient phone) =>
        phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PhoneClient, Dictionary<int, JsonElement>> Results = [];

    /// <summary>The answer to press <paramref name="req"/>; answers to other presses that come first are kept for later.</summary>
    private static async Task<JsonElement> ResultAsync(PhoneClient phone, int req)
    {
        var seen = Results.GetOrCreateValue(phone);
        while (!seen.ContainsKey(req))
        {
            var result = await ReceiveTypeAsync(phone, "buttons.result");
            seen[result.GetProperty("req").GetInt32()] = result;
        }

        return seen[req];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PhoneClient, List<JsonElement>> Unread = [];

    /// <summary>The next text message of this type, in order; others that come first are kept for their own turn (binary skipped).</summary>
    private static async Task<JsonElement> ReceiveTypeAsync(PhoneClient phone, string type)
    {
        var unread = Unread.GetOrCreateValue(phone);
        var kept = unread.FindIndex(m => m.GetProperty("type").GetString() == type);
        if (kept >= 0)
        {
            var found = unread[kept];
            unread.RemoveAt(kept);
            return found;
        }

        while (true)
        {
            var (message, _) = await phone.ReceiveAnyAsync();
            if (message is not { } m)
            {
                continue;
            }

            if (m.GetProperty("type").GetString() == type)
            {
                return m;
            }

            unread.Add(m);
        }
    }
}
