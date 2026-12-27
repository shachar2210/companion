using System.Windows.Forms;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>
/// Companion.exe (M1.6): the desktop app. One per signed-in session; a second launch shows the first one's
/// window and exits. The host is the same as the console's (HostRuntime); this only adds the tray.
/// </summary>
internal static class Program
{
    /// <summary>WinForms needs a single-threaded apartment (file dialogs, the clipboard): only Main's attribute counts.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        TrayApplication? app = null;
        ApplicationConfiguration.Initialize();

        // First, before anything that may create a window handle: WinForms refuses to change the exception mode
        // once one exists on this thread, and Application.SetColorMode (below) can create one. In that order the
        // app died at every start, before it could log anything (found 2026-11-08 by the packaged startup check).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => app?.ReportError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                app?.ReportError(ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            app?.ReportError(e.Exception);
            e.SetObserved();
        };

        // M1.7: Windows' own dark controls (title bars, scroll bars, text boxes) under Companion's dark theme. High
        // contrast keeps the system's colors.
        if (!SystemInformation.HighContrast)
        {
            Application.SetColorMode(SystemColorMode.Dark);
        }

        if (!DesktopLaunch.TryParse(args, out var launch, out var error))
        {
            MessageBox.Show($"{error}\n\nCompanion accepts {DesktopLaunch.BackgroundFlag} and the console host's options:\n\n{HostCommandLine.Usage}", "Companion", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        // M2.5: the copy that installed or updated this one quits first; this one starts once it is gone.
        if (launch.WaitFor is { } pid)
        {
            Installing.WaitForExit(pid, TimeSpan.FromSeconds(30));
        }

        // A developer copy with its own options (another port or state folder) doesn't block the normal one, and
        // copies with different state folders don't block each other.
        var instanceName = SingleInstance.NameFor(launch.Overrides);

        // M2.5: Windows' Settings › Apps › Uninstall. A copy that runs is asked to quit first, so its folder can go.
        if (launch.Uninstall)
        {
            return Installing.Uninstall(instanceName);
        }

        // M2.5: a newer copy the owner chose to update to installs itself (the older one has quit), then starts installed.
        if (launch.Install && launch.Overrides is null && Installing.InstallAndRestart())
        {
            return 0;
        }

        using var instance = SingleInstance.Claim(instanceName, () => app?.ShowFromOtherLaunch());
        if (!instance.IsFirst)
        {
            // M2.4: Explorer's Send to: the copy running takes the files (it may still be starting: a few tries). If it
            // can't, its window shows instead.
            if (launch.SendPaths is { Count: > 0 } paths)
            {
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    if (SendToHandoff.TrySend(instanceName, paths, TimeSpan.FromMilliseconds(500)))
                    {
                        return 0;
                    }
                }
            }

            // M2.5: the copy running hears which version this is and where it runs from, so it can offer to update to it.
            SendToHandoff.TrySendLaunch(instanceName, new LaunchNote(Installing.Executable, Installing.Version), TimeSpan.FromMilliseconds(500));
            instance.SignalFirst();
            return 0;
        }

        using (app = new TrayApplication(launch, instanceName))
        {
            Application.Run(app);
        }

        return 0;
    }
}
