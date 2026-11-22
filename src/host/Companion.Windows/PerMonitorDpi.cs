using System.Runtime.InteropServices;

namespace Companion.Windows;

/// <summary>
/// Makes the calling thread per-monitor DPI aware (v2) for one operation, whatever the process is, and restores it
/// after. Every coordinate Windows reports or takes on that thread is then in physical pixels: what Screen Preview's
/// capture copies and where pointing from its picture puts the cursor (M2.1), so both agree on every display, at any
/// scaling, whichever process (desktop app or console host) runs them.
/// </summary>
internal readonly struct PerMonitorDpi : IDisposable
{
    private static readonly nint PerMonitorAwareV2 = -4;

    private readonly nint _previous;

    private PerMonitorDpi(nint previous) => _previous = previous;

    public static PerMonitorDpi Enter()
    {
        try
        {
            return new PerMonitorDpi(SetThreadDpiAwarenessContext(PerMonitorAwareV2));
        }
        catch (EntryPointNotFoundException)
        {
            return default; // Before Windows 10 1607: the process's own awareness applies.
        }
    }

    public void Dispose()
    {
        if (_previous != 0)
        {
            SetThreadDpiAwarenessContext(_previous);
        }
    }

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
