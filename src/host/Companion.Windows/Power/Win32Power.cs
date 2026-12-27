using System.Runtime.InteropServices;
using Companion.Core.Power;

namespace Companion.Windows.Power;

/// <summary>
/// The PC's power (M2.5): lock (<c>LockWorkStation</c>), turn off the display (<c>SC_MONITORPOWER</c>), sleep or hibernate
/// (<c>SetSuspendState</c>), and restart or shut down through Windows' own countdown (<c>InitiateShutdown</c> with a grace
/// period, stopped by <c>AbortSystemShutdown</c>). Never forced: apps with unsaved work may still ask. Sleep is offered only
/// where Windows can sleep on request (S1 to S3); a PC with modern standby only offers hibernate when it is on. Tests never
/// call this: they use stand-ins.
/// </summary>
public sealed unsafe class Win32PowerControl : IPowerControl
{
    private const int ErrorNotSupported = 50;
    private const int ErrorNoShutdownInProgress = 1116;

    public IReadOnlyList<PowerAction> Available()
    {
        var list = new List<PowerAction> { PowerAction.Lock, PowerAction.ScreenOff };
        var capabilities = Capabilities();
        if (capabilities.CanSleep)
        {
            list.Add(PowerAction.Sleep);
        }
        else if (capabilities.CanHibernate)
        {
            list.Add(PowerAction.Hibernate);
        }

        list.Add(PowerAction.Restart);
        list.Add(PowerAction.Shutdown);
        return list;
    }

    /// <summary>What Windows says this PC can do (<c>GetPwrCapabilities</c>): read only, safe to call anywhere.</summary>
    public static (bool CanSleep, bool CanHibernate, bool ModernStandby) Capabilities()
    {
        // SYSTEM_POWER_CAPABILITIES: BOOLEANs from the start: ... SystemS1 3, SystemS2 4, SystemS3 5, SystemS4 6,
        // HiberFilePresent 8, ... AoAc 20. A generous buffer, of which only those bytes are read.
        var buffer = stackalloc byte[256];
        if (!GetPwrCapabilities(buffer))
        {
            return (false, false, false);
        }

        var sleep = buffer[3] != 0 || buffer[4] != 0 || buffer[5] != 0;
        var hibernate = buffer[6] != 0 && buffer[8] != 0;
        return (sleep, hibernate, buffer[20] != 0);
    }

    public PowerOutcome Run(PowerAction action, TimeSpan grace)
    {
        switch (action)
        {
            case PowerAction.Lock:
                return LockWorkStation() ? PowerOutcome.Done : PowerOutcome.Failed;
            case PowerAction.ScreenOff:
                // Every top-level window's default handler turns the display off; posting never waits on a hung app.
                return PostMessage(0xFFFF /* HWND_BROADCAST */, 0x0112 /* WM_SYSCOMMAND */, 0xF170 /* SC_MONITORPOWER */, 2)
                    ? PowerOutcome.Done
                    : PowerOutcome.Failed;
            case PowerAction.Sleep or PowerAction.Hibernate:
                if (!EnableShutdownPrivilege())
                {
                    return PowerOutcome.Failed;
                }

                // Returns once the PC is awake again (or at once, when Windows refuses).
                return SetSuspendState(action == PowerAction.Hibernate, false, false)
                    ? PowerOutcome.Done
                    : Marshal.GetLastPInvokeError() == ErrorNotSupported ? PowerOutcome.Unsupported : PowerOutcome.Failed;
            case PowerAction.Restart or PowerAction.Shutdown:
                if (!EnableShutdownPrivilege())
                {
                    return PowerOutcome.Failed;
                }

                var flags = action == PowerAction.Restart ? 0x4u /* SHUTDOWN_RESTART */ : 0x8u /* SHUTDOWN_POWEROFF */;
                var message = action == PowerAction.Restart
                    ? "Companion: your iPhone asked to restart this PC. Open Companion to cancel."
                    : "Companion: your iPhone asked to shut down this PC. Open Companion to cancel.";
                var seconds = (uint)Math.Clamp(grace.TotalSeconds, 1, 600);
                // SHTDN_REASON_FLAG_PLANNED | MAJOR_OTHER | MINOR_OTHER.
                return InitiateShutdown(null, message, seconds, flags, 0x80000000) == 0 ? PowerOutcome.Done : PowerOutcome.Failed;
            default:
                return PowerOutcome.Unsupported;
        }
    }

    public PowerOutcome Cancel()
    {
        if (!EnableShutdownPrivilege())
        {
            return PowerOutcome.Failed;
        }

        return AbortSystemShutdown(null) ? PowerOutcome.Done
            : Marshal.GetLastPInvokeError() == ErrorNoShutdownInProgress ? PowerOutcome.NotPending
            : PowerOutcome.Failed;
    }

    /// <summary>Restarting, shutting down and sleeping need SeShutdownPrivilege enabled in this process's token.</summary>
    private static bool EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008 /* TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY */, out var token))
        {
            return false;
        }

        try
        {
            var privileges = new TokenPrivileges { Count = 1, Attributes = 0x2 /* SE_PRIVILEGE_ENABLED */ };
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out privileges.Luid))
            {
                return false;
            }

            return AdjustTokenPrivileges(token, false, &privileges, 0, null, null) && Marshal.GetLastPInvokeError() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] // LUID is two DWORDs: no padding after the count.
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool GetPwrCapabilities(byte* capabilities);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint InitiateShutdown(string? machine, string message, uint gracePeriod, uint flags, uint reason);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AbortSystemShutdown(string? machine);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(nint token, bool disableAll, TokenPrivileges* newState, uint length, void* previous, uint* returnLength);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
