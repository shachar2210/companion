using System.Text.RegularExpressions;

namespace Companion.Core.Context;

/// <summary>
/// A Windows app Companion has a profile for (M1.5), and for Ableton Live its major version (from the
/// program's name, e.g. "Ableton Live 12 Suite.exe"), which decides whether the metronome has a default key.
/// </summary>
public readonly record struct AppIdentity(string Id, int? Version = null);

/// <summary>
/// The apps Companion recognizes (protocol fixtures: <c>context.apps</c>), identified by the program's
/// file name only: never a window title, document, path or URL. Anything else is "no known app", and
/// the phone falls back to its General profile. A program could rename itself to look like one of
/// these; that only changes which buttons the phone shows, and every action still needs the keyboard
/// feature and the app check.
/// </summary>
public static partial class KnownApps
{
    public const string VsCode = "vscode";
    public const string Chrome = "chrome";
    public const string Ableton = "ableton";

    public static IReadOnlyList<string> All { get; } = [VsCode, Chrome, Ableton];

    private static readonly Dictionary<string, string> ByFileName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["code.exe"] = VsCode,
        ["code - insiders.exe"] = VsCode,
        ["chrome.exe"] = Chrome,
    };

    /// <summary>
    /// The app for a program, from its path or file name; null when it isn't one of <see cref="All"/>.
    /// Only the file name counts, so the folder (which may hold a user name) is never looked at.
    /// </summary>
    public static AppIdentity? Identify(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        var name = imagePath[(imagePath.LastIndexOfAny(['\\', '/']) + 1)..];
        if (ByFileName.TryGetValue(name, out var id))
        {
            return new AppIdentity(id);
        }

        // Live names its program after the version and edition: "Ableton Live 12 Suite.exe", "Ableton
        // Live 11 Lite.exe". Its helpers ("Ableton Index.exe") don't match.
        var live = AbletonLive().Match(name);
        return live.Success && int.TryParse(live.Groups[1].ValueSpan, out var version)
            ? new AppIdentity(Ableton, version)
            : null;
    }

    [GeneratedRegex(@"^Ableton Live (\d{1,2})(?: [^\\/]*)?\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbletonLive();
}

/// <summary>
/// The app in front on the PC, as far as Companion cares. Kept apart from input and from the phone's UI:
/// it only tells which known app (if any) owns the foreground window.
/// </summary>
public interface IForegroundApps
{
    /// <summary>
    /// The known app that owns the foreground window right now (not debounced), or null: another app, no
    /// foreground window (desktop, lock screen, a switch in progress), or a process that can't be read.
    /// </summary>
    AppIdentity? Current();

    /// <summary>Raised, on any thread, when the foreground window may have changed. A signal only; read <see cref="Current"/>.</summary>
    event Action? Changed;
}

/// <summary>
/// Follows the app in front, debounced (M1.5): Alt+Tab and minimizing pass through several windows,
/// and only one that stays in front for <c>debounce</c> counts, so the phone's row doesn't flicker.
/// <see cref="Changed"/> is a signal; subscribers read <see cref="Current"/>, so two changes arriving out
/// of order still end on the latest. Event-driven: no polling.
/// </summary>
public sealed class AppContextMonitor : IDisposable
{
    private readonly IForegroundApps _source;
    private readonly TimeSpan _debounce;
    private readonly ITimer _timer;
    private readonly Lock _gate = new();
    private AppIdentity? _current;
    private bool _disposed;

    public AppContextMonitor(IForegroundApps source, TimeProvider time, TimeSpan debounce)
    {
        _source = source;
        _debounce = debounce;
        _timer = time.CreateTimer(_ => Refresh(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _current = Read();
        source.Changed += OnSourceChanged;
    }

    /// <summary>The app in front once it settled (null: no known app).</summary>
    public AppIdentity? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Raised (outside any lock) when <see cref="Current"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Reads the app in front now, without waiting (e.g. after an action was refused for the wrong app).</summary>
    public void Refresh()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = Read();
            changed = now != _current;
            _current = now;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _source.Changed -= OnSourceChanged;
        _timer.Dispose();
    }

    /// <summary>Every change pushes the reading out by the debounce time, so only a settled app counts.</summary>
    private void OnSourceChanged()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private AppIdentity? Read()
    {
        try
        {
            return _source.Current();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // Unreadable: the General profile, never a guess.
        }
    }
}
