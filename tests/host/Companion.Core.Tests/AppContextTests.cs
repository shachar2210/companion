using Companion.Core.Context;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Protocol;

namespace Companion.Core.Tests;

/// <summary>M1.5: telling which known app is in front, and following it without flicker.</summary>
public sealed class KnownAppsTests
{
    [Theory]
    [InlineData("Code.exe", "vscode", null)]
    [InlineData("CODE.EXE", "vscode", null)]
    [InlineData(@"D:\tools\VS Code\Code - Insiders.exe", "vscode", null)]
    [InlineData("chrome.exe", "chrome", null)]
    [InlineData("Ableton Live 12 Suite.exe", "ableton", 12)]
    [InlineData("Ableton Live 12 Intro.exe", "ableton", 12)]
    [InlineData("Ableton Live 10 Standard.exe", "ableton", 10)]
    [InlineData("Ableton Live 12.exe", "ableton", 12)]
    [InlineData("ableton live 11 suite.exe", "ableton", 11)]
    [InlineData("Ableton Live Suite.exe", null, null)] // No version: not a program name Live uses.
    [InlineData("Ableton Index.exe", null, null)]
    [InlineData("Ableton Live 123 Suite.exe", null, null)]
    [InlineData("Ableton Live 12 Suite.exe.lnk", null, null)]
    [InlineData("code.exe.bak", null, null)]
    [InlineData("vscode.exe", null, null)]
    [InlineData(@"C:\Users\chrome.exe\notepad.exe", null, null)] // Only the file name counts, never a folder.
    [InlineData("   ", null, null)]
    [InlineData(null, null, null)]
    public void Programs_are_identified_by_their_file_name_only(string? image, string? app, int? version)
    {
        var identity = KnownApps.Identify(image);

        Assert.Equal(app, identity?.Id);
        Assert.Equal(version, identity?.Version);
    }
}

public sealed class AppContextMonitorTests
{
    private static readonly AppIdentity VsCode = new(KnownApps.VsCode);
    private static readonly AppIdentity Chrome = new(KnownApps.Chrome);
    private static readonly AppIdentity Live12 = new(KnownApps.Ableton, 12);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(350);

    private readonly ManualTimeProvider _time = new();
    private readonly FakeApps _apps = new();

    [Fact]
    public void Starts_with_the_app_in_front_and_publishes_only_after_it_settles()
    {
        _apps.Set(VsCode);
        using var monitor = new AppContextMonitor(_apps, _time, Debounce);
        var changes = 0;
        monitor.Changed += () => changes++;

        Assert.Equal(VsCode, monitor.Current);
        _apps.Set(Chrome);
        _time.Advance(Debounce - TimeSpan.FromMilliseconds(1));
        Assert.Equal(VsCode, monitor.Current);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(Chrome, monitor.Current);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Rapid_switching_publishes_only_where_it_ends()
    {
        _apps.Set(VsCode);
        using var monitor = new AppContextMonitor(_apps, _time, Debounce);
        var seen = new List<AppIdentity?>();
        monitor.Changed += () => seen.Add(monitor.Current);

        // Alt+Tab through Chrome, the desktop and Live, landing on Live: 100 ms apart.
        foreach (var app in new AppIdentity?[] { Chrome, null, Live12, Chrome, Live12 })
        {
            _apps.Set(app);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Empty(seen);
        _time.Advance(Debounce);
        Assert.Equal([Live12], seen);
    }

    [Fact]
    public void A_switch_that_comes_back_to_the_same_app_publishes_nothing()
    {
        _apps.Set(VsCode);
        using var monitor = new AppContextMonitor(_apps, _time, Debounce);
        var changes = 0;
        monitor.Changed += () => changes++;

        _apps.Set(null); // A minimize animation, or the task switcher.
        _apps.Set(VsCode);
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(0, changes);
        Assert.Equal(VsCode, monitor.Current);
    }

    [Fact]
    public void Unknown_apps_the_desktop_and_unreadable_processes_are_no_known_app()
    {
        _apps.Set(VsCode);
        using var monitor = new AppContextMonitor(_apps, _time, Debounce);

        _apps.Set(null);
        _time.Advance(Debounce);
        Assert.Null(monitor.Current);

        _apps.Set(VsCode);
        _time.Advance(Debounce);
        _apps.Throw = true; // Access denied, a process that just exited.
        _apps.RaiseChanged();
        _time.Advance(Debounce);
        Assert.Null(monitor.Current);
    }

    [Fact]
    public void Refresh_reads_now_without_waiting()
    {
        _apps.Set(VsCode);
        using var monitor = new AppContextMonitor(_apps, _time, Debounce);
        var changes = 0;
        monitor.Changed += () => changes++;

        _apps.SetSilently(Chrome); // A change the hook missed.
        monitor.Refresh();

        Assert.Equal(Chrome, monitor.Current);
        Assert.Equal(1, changes);
        monitor.Refresh();
        Assert.Equal(1, changes);
    }

    [Fact]
    public void After_dispose_nothing_is_read_or_published()
    {
        _apps.Set(VsCode);
        var monitor = new AppContextMonitor(_apps, _time, Debounce);
        var changes = 0;
        monitor.Changed += () => changes++;
        monitor.Dispose();

        _apps.Set(Chrome);
        _time.Advance(TimeSpan.FromSeconds(1));
        monitor.Refresh();

        Assert.Equal(0, changes);
        Assert.Equal(0, _apps.Subscribers);
    }

    private sealed class FakeApps : IForegroundApps
    {
        private AppIdentity? _current;
        private Action? _changed;

        public bool Throw { get; set; }

        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;

        public event Action? Changed
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public AppIdentity? Current() => Throw ? throw new UnauthorizedAccessException() : _current;

        public void Set(AppIdentity? app)
        {
            _current = app;
            _changed?.Invoke();
        }

        public void SetSilently(AppIdentity? app) => _current = app;

        public void RaiseChanged() => _changed?.Invoke();
    }
}

/// <summary>M1.5: an action meant for one app presses nothing while another is in front.</summary>
public sealed class AppBoundActionTests
{
    [Fact]
    public void The_app_check_runs_before_the_keys_and_a_failed_check_presses_nothing()
    {
        var controller = new CountingController();
        var dispatcher = new InputDispatcher(controller);
        using var lease = dispatcher.Acquire();
        var chords = new[] { new KeyChord(Modifiers.Ctrl, Key.KeyT) };

        Assert.Equal(TextInputOutcome.WrongApp, lease.SendChords(chords, () => false));
        Assert.Equal(0, controller.Chords);
        Assert.Equal(KeyboardErrors.WrongApp, KeyboardErrors.Code(TextInputOutcome.WrongApp));

        Assert.Equal(TextInputOutcome.Sent, lease.SendChords(chords, () => true));
        Assert.Equal(TextInputOutcome.Sent, lease.SendChords(chords));
        Assert.Equal(2, controller.Chords);
        Assert.Equal(Modifiers.None, dispatcher.HeldModifiers);
    }

    [Fact]
    public void A_lease_that_lost_control_neither_checks_nor_presses()
    {
        var controller = new CountingController();
        var dispatcher = new InputDispatcher(controller);
        var old = dispatcher.Acquire();
        using var current = dispatcher.Acquire();
        var checkedApp = false;

        Assert.Equal(TextInputOutcome.Failed, old.SendChords([new KeyChord(Modifiers.None, Key.Space)], () => checkedApp = true));
        Assert.False(checkedApp);
        Assert.Equal(0, controller.Chords);
    }

    [Fact]
    public void Without_the_context_feature_an_app_bound_action_is_not_admitted()
    {
        var gate = new MessageGate(RateBudgets.Default, new ManualTimeProvider());
        var bound = new ActionRunMessage(1, new Actions.KeysAction([new KeyChord(Modifiers.None, Key.Space)]), KnownApps.Ableton);
        var keyboardOnly = new HashSet<Feature> { Feature.Keyboard };

        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(bound, 100, keyboardOnly));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(bound, 100, new HashSet<Feature> { Feature.Context }));
        Assert.Equal(Admission.Accept, gate.Admit(bound, 100, new HashSet<Feature> { Feature.Keyboard, Feature.Context }));
        Assert.Equal(Admission.Accept, gate.Admit(bound with { App = null }, 100, keyboardOnly));
        Assert.Equal(Admission.TooLarge, gate.Admit(bound, 5000, keyboardOnly)); // Size is still checked first.
    }

    private sealed class CountingController : IInputController
    {
        public int Chords { get; private set; }

        public bool MoveBy(int dx, int dy) => true;

        public bool MoveTo(int x, int y) => true;

        public bool SetButton(MouseButton button, ButtonState state) => true;

        public bool StartDrag(MouseButton button, double directionX, double directionY) => true;

        public bool Scroll(int horizontal, int vertical) => true;

        public bool Zoom(int steps) => true;

        public TextInputOutcome Paste() => TextInputOutcome.Sent;

        public TextInputOutcome TypeText(string chunk) => TextInputOutcome.Sent;

        public TextInputOutcome Edit(int back, string chunk) => TextInputOutcome.Sent;

        public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held)
        {
            Chords += chords.Count;
            return TextInputOutcome.Sent;
        }

        public bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked) => true;
    }
}
