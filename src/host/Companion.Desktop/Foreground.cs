using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Companion.Desktop;

/// <summary>
/// M2.5: Windows lets only the app the owner is using bring a window to the front; any other app's window only flashes on
/// the taskbar. When the owner's own click or launch makes Companion start another copy of itself (installing or updating
/// it) or wake the copy already running (starting Companion a second time), this one passes that right on to that copy, so
/// its window opens in front. This is Windows' documented hand-over (AllowSetForegroundWindow), not a trick: a copy that
/// has no right (nobody clicked it) has none to give, and Windows takes it back at the owner's next click or key press
/// anywhere else.
/// </summary>
internal static class Foreground
{
    /// <summary>Starts <paramref name="start"/>, which may bring its window to the front.</summary>
    public static void Start(ProcessStartInfo start)
    {
        using var process = Process.Start(InItsOwnFolder(start));
        if (process is not null)
        {
            _ = AllowSetForegroundWindow((uint)process.Id);
        }
    }

    /// <summary>
    /// The other copy works in its own folder, not in this one's: Windows lets nobody move or delete a folder a program works
    /// in. The newer copy couldn't replace the installed folder it was started from (the Start menu starts Companion there),
    /// and the installed one kept the downloaded folder from being deleted.
    /// </summary>
    internal static ProcessStartInfo InItsOwnFolder(ProcessStartInfo start)
    {
        start.WorkingDirectory = Path.GetDirectoryName(start.FileName) ?? string.Empty;
        return start;
    }

    /// <summary>
    /// The copy at the other end of <paramref name="pipe"/> (the one running; the pipe is this Windows user's own) may bring
    /// its window to the front.
    /// </summary>
    public static void AllowServer(NamedPipeClientStream pipe)
    {
        if (ServerProcessId(pipe) is { } processId)
        {
            _ = AllowSetForegroundWindow(processId);
        }
    }

    /// <summary>The process at the other end of a connected <paramref name="pipe"/>; null when Windows can't say.</summary>
    internal static uint? ServerProcessId(NamedPipeClientStream pipe) =>
        GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId) ? processId : null;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
