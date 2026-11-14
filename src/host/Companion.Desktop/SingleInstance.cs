using System.Security.Cryptography;
using System.Text;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>
/// One Companion desktop app per signed-in session (M1.6). The first copy holds a named mutex; a second
/// launch finds it taken, signals the first to show its window, and exits without starting a server.
/// <para>
/// Windows releases the mutex when its owner exits, even after a crash: the next launch then acquires an
/// abandoned mutex, which counts as free, so there is never a stale lock to clean up. The names are
/// session-local (<c>Local\</c>). The console host doesn't take part: it only shares the port, and a
/// clash there is reported, never resolved by stopping anything.
/// </para>
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    public const string DefaultName = "Companion.Desktop";

    /// <summary>
    /// The instance a launch belongs to: the normal one, or, for a copy started with developer options, one per data
    /// folder (M2.0). A test copy with its own <c>--state-dir</c> then neither blocks nor wakes another test copy with a
    /// different folder; starting the same one twice still hands over. Options without a data folder share one name,
    /// because they all use the normal data.
    /// </summary>
    public static string NameFor(HostCommandLine? overrides)
    {
        if (overrides is null)
        {
            return DefaultName;
        }

        if (overrides.StateDirectory is null)
        {
            return DefaultName + ".Dev";
        }

        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(overrides.ResolvedStateDirectory)).ToUpperInvariant();
        return DefaultName + ".Dev." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16];
    }

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle? _wait;
    private bool _owned;

    private SingleInstance(Mutex mutex, EventWaitHandle show, bool owned, Action? onShowRequested)
    {
        _mutex = mutex;
        _show = show;
        _owned = owned;
        if (owned && onShowRequested is not null)
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    /// <summary>True for the first copy; a later one should call <see cref="SignalFirst"/> and exit.</summary>
    public bool IsFirst => _owned;

    /// <summary>
    /// Claims the session's single instance. <paramref name="onShowRequested"/> runs (on a pool thread) each
    /// time a later launch asks the first copy to show itself.
    /// </summary>
    public static SingleInstance Claim(string name = DefaultName, Action? onShowRequested = null)
    {
        var mutex = new Mutex(false, $@"Local\{name}");
        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true; // The previous copy ended without releasing it (a crash): it is ours now.
        }

        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
        return new SingleInstance(mutex, show, owned, onShowRequested);
    }

    /// <summary>Asks the first copy to show its window.</summary>
    public void SignalFirst() => _show.Set();

    public void Dispose()
    {
        _wait?.Unregister(null);
        if (_owned)
        {
            _owned = false;
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread anymore; Windows releases it at exit.
            }
        }

        _mutex.Dispose();
        _show.Dispose();
    }
}
