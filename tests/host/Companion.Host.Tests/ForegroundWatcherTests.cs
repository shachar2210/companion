using Companion.Core.Context;
using Companion.Windows.Context;

namespace Companion.Host.Tests;

/// <summary>
/// M1.5: the real foreground watcher. Read-only: it installs an out-of-context WinEvent hook and reads
/// which program owns the foreground window; it presses nothing and prints nothing. Whatever is in
/// front while the tests run is fine.
/// </summary>
public sealed class ForegroundWatcherTests
{
    [Fact]
    public void Hooks_reads_the_app_in_front_and_unhooks_cleanly()
    {
        var apps = new Win32ForegroundApps();
        try
        {
            Assert.True(apps.Hooked);
            var current = apps.Current();
            Assert.True(current is null || KnownApps.All.Contains(current.Value.Id));
        }
        finally
        {
            apps.Dispose();
        }

        Assert.False(apps.Hooked);
        apps.Dispose(); // Twice is harmless.

        // The next one (a restarted host) starts like the first.
        using var again = new Win32ForegroundApps();
        Assert.True(again.Hooked);
    }

    [Fact]
    public void Feeds_the_monitor_without_polling()
    {
        using var apps = new Win32ForegroundApps();
        using var monitor = new AppContextMonitor(apps, TimeProvider.System, TimeSpan.FromMilliseconds(50));

        monitor.Refresh();

        Assert.True(monitor.Current is null || KnownApps.All.Contains(monitor.Current.Value.Id));
    }
}
