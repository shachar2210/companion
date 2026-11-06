using Microsoft.Win32;

namespace Companion.Desktop;

/// <summary>What Start with Windows says about this copy of Companion.exe.</summary>
internal enum StartupState
{
    Off,

    /// <summary>On, for this Companion.exe.</summary>
    On,

    /// <summary>On, but for a Companion.exe somewhere else (moved, or another copy); it may not exist anymore.</summary>
    OtherLocation,
}

/// <summary>
/// Start with Windows (M1.6): one value under the user's own Run key, so Companion starts in the signed-in
/// session after sign-in, without a service and without administrator rights. Off by default; only the
/// user turns it on or off (Settings). Nothing here changes it on its own. Tests use a key of their own,
/// never the real Run key.
/// </summary>
internal sealed class StartupRegistration(string keyPath = StartupRegistration.RunKey, string valueName = StartupRegistration.ValueName)
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Companion";

    /// <summary>The command a sign-in runs: this exe, in the background (tray only).</summary>
    public static string CommandFor(string exePath) => $"\"{exePath}\" {DesktopLaunch.BackgroundFlag}";

    public StartupState State(string exePath)
    {
        var command = Read();
        if (command is null)
        {
            return StartupState.Off;
        }

        return string.Equals(ExecutableOf(command), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase)
            ? StartupState.On
            : StartupState.OtherLocation;
    }

    /// <summary>The program the registered command starts, or null when nothing is registered.</summary>
    public string? RegisteredExecutable() => Read() is { } command ? ExecutableOf(command) : null;

    /// <summary>Starts this exe after sign-in (replacing an entry for another location). Returns a problem, or null.</summary>
    public string? Enable(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
            key.SetValue(valueName, CommandFor(Path.GetFullPath(exePath)), RegistryValueKind.String);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return $"Start with Windows couldn't be turned on ({ex.GetType().Name})";
        }
    }

    /// <summary>Removes the entry, whatever location it names. Returns a problem, or null.</summary>
    public string? Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return $"Start with Windows couldn't be turned off ({ex.GetType().Name})";
        }
    }

    private string? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The program in a Run command: the quoted path, or the first word.</summary>
    internal static string ExecutableOf(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : trimmed.Trim('"');
        }

        var space = trimmed.IndexOf(' ');
        return space < 0 ? trimmed : trimmed[..space];
    }
}
