using System.Runtime.InteropServices;
using Companion.Core.Context;

namespace Companion.Windows.Context;

/// <summary>
/// Which known app owns Windows' foreground window (M1.5).
/// <list type="bullet">
/// <item>Event-driven: a WinEvent hook (<c>EVENT_SYSTEM_FOREGROUND</c>, plus minimize start and end) on a
/// thread of its own with a message loop. Nothing is polled; the hook runs out of context, so no code
/// is loaded into other processes.</item>
/// <item>Reads only the owning process's program file name (<c>QueryFullProcessImageName</c> with
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c>), never a window title. A process that can't be opened
/// (protected, or gone) counts as no known app.</item>
/// <item>Elevated apps are identified like any other; Windows still keeps our input out of them, and
/// the keyboard says so (<c>elevated_target</c>).</item>
/// </list>
/// </summary>
public sealed class Win32ForegroundApps : IForegroundApps, IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const uint WmQuit = 0x0012;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    // The hook callback is a static function; it reaches the (single) instance through this field.
    private static Win32ForegroundApps? s_instance;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private uint _threadId;
    private bool _disposed;

    public Win32ForegroundApps()
    {
        if (Interlocked.CompareExchange(ref s_instance, this, null) is not null)
        {
            throw new InvalidOperationException("Only one foreground watcher per process.");
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "Companion foreground watcher" };
        _thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
    }

    public event Action? Changed;

    /// <summary>True while the hook is installed (for tests).</summary>
    public bool Hooked { get; private set; }

    public AppIdentity? Current()
    {
        var window = GetForegroundWindow();
        if (window == 0)
        {
            return null; // Nothing in front: a switch in progress, the lock screen, a secure desktop.
        }

        _ = GetWindowThreadProcessId(window, out var processId);
        return processId == 0 ? null : KnownApps.Identify(ImagePathOf(processId));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
        }

        _thread.Join(TimeSpan.FromSeconds(2));
        _started.Dispose();
        Interlocked.CompareExchange(ref s_instance, null, this);
    }

    /// <summary>The program's full path, read only to take its file name; null when the process can't be opened.</summary>
    private static unsafe string? ImagePathOf(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            const int Capacity = 1024;
            var buffer = stackalloc char[Capacity];
            var length = (uint)Capacity;
            return QueryFullProcessImageNameW(process, 0, buffer, ref length) && length > 0 ? new string(buffer, 0, (int)length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private unsafe void Run()
    {
        _threadId = GetCurrentThreadId();
        delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback = &OnWinEvent;
        var flags = WinEventOutOfContext | WinEventSkipOwnProcess;
        var foreground = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, callback, 0, 0, flags);
        var minimize = SetWinEventHook(EventSystemMinimizeStart, EventSystemMinimizeEnd, 0, callback, 0, 0, flags);
        Hooked = foreground != 0;
        _started.Set();
        try
        {
            // The hook's callbacks are delivered through this thread's message loop.
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(in message);
                DispatchMessageW(in message);
            }
        }
        finally
        {
            Hooked = false;
            if (foreground != 0)
            {
                UnhookWinEvent(foreground);
            }

            if (minimize != 0)
            {
                UnhookWinEvent(minimize);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            s_instance?.Changed?.Invoke();
        }
        catch
        {
            // Never let an exception cross into Windows from a hook callback.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern unsafe bool QueryFullProcessImageNameW(nint process, uint flags, char* name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern unsafe nint SetWinEventHook(
        uint eventMin, uint eventMax, nint module, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, nint window, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(in Message message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(in Message message);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);
}
