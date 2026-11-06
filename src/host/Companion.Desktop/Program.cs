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
        ApplicationConfiguration.Initialize();
        if (!DesktopLaunch.TryParse(args, out var launch, out var error))
        {
            MessageBox.Show($"{error}\n\nCompanion accepts {DesktopLaunch.BackgroundFlag} and the console host's options:\n\n{HostCommandLine.Usage}", "Companion", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        // A developer copy with its own options (another port or state folder) doesn't block the normal one.
        TrayApplication? app = null;
        using var instance = SingleInstance.Claim(
            launch.Overrides is null ? SingleInstance.DefaultName : SingleInstance.DefaultName + ".Dev",
            () => app?.ShowFromOtherLaunch());
        if (!instance.IsFirst)
        {
            instance.SignalFirst();
            return 0;
        }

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

        using (app = new TrayApplication(launch))
        {
            Application.Run(app);
        }

        return 0;
    }
}
