using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows.Forms;
using Companion.Windows.Shell;
using Microsoft.Win32;

namespace Companion.Desktop;

/// <summary>Companion's versions in order (0.1.0-alpha.7 &lt; 0.1.0-alpha.8 &lt; 0.1.0): numbers first, then the pre-release.</summary>
internal static class VersionOrder
{
    /// <summary>Negative when <paramref name="a"/> is older, 0 when the same, positive when newer; an unreadable one is the oldest.</summary>
    public static int Compare(string? a, string? b)
    {
        var x = Parse(a);
        var y = Parse(b);
        if (x is null || y is null)
        {
            return (x is null ? 0 : 1) - (y is null ? 0 : 1);
        }

        for (var i = 0; i < 3; i++)
        {
            if (x.Value.Numbers[i] != y.Value.Numbers[i])
            {
                return x.Value.Numbers[i].CompareTo(y.Value.Numbers[i]);
            }
        }

        // A release is newer than its pre-releases; pre-releases compare part by part (alpha.10 after alpha.9).
        var xRelease = x.Value.Pre.Length == 0;
        var yRelease = y.Value.Pre.Length == 0;
        if (xRelease || yRelease)
        {
            return xRelease == yRelease ? 0 : xRelease ? 1 : -1;
        }

        for (var i = 0; i < Math.Min(x.Value.Pre.Length, y.Value.Pre.Length); i++)
        {
            var p = x.Value.Pre[i];
            var q = y.Value.Pre[i];
            var pn = int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var pi);
            var qn = int.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out var qi);
            var order = pn && qn ? pi.CompareTo(qi) : pn ? -1 : qn ? 1 : string.CompareOrdinal(p, q);
            if (order != 0)
            {
                return order;
            }
        }

        return x.Value.Pre.Length.CompareTo(y.Value.Pre.Length);
    }

    private static (int[] Numbers, string[] Pre)? Parse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        // The build doesn't count, however it is written: "+1beeb40", or " (1beeb40)" as the running copy shows its version.
        var text = version.Trim().TrimStart('v', 'V').Split(['+', ' '], 2)[0];
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? text : text[..dash];
        var pre = dash < 0 ? [] : text[(dash + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
        var parts = core.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        var numbers = new int[3];
        for (var i = 0; i < 3; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return (numbers, pre);
    }
}

/// <summary>
/// Where Companion installs itself for the signed-in Windows user (M2.5): no administrator, nothing outside the user's own
/// folders and registry. Tests give their own folders and registry key.
/// </summary>
internal sealed record InstallPaths(string ProgramsRoot, string StartMenuFolder, string UninstallKey)
{
    public const string UninstallKeyName = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Companion";

    public static InstallPaths ForUser => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        UninstallKeyName);

    public string Folder => Path.Combine(ProgramsRoot, "Companion");

    public string Executable => Path.Combine(Folder, "Companion.exe");

    public string Shortcut => Path.Combine(StartMenuFolder, "Companion.lnk");

    /// <summary>Written by an installation; uninstalling deletes only a folder that has it.</summary>
    public string Marker => Path.Combine(Folder, MarkerName);

    public const string MarkerName = ".companion-install";
}

/// <summary>
/// Installs, updates and uninstalls Companion for this Windows user (M2.5): the app's folder copied into
/// <c>%LOCALAPPDATA%\Programs\Companion</c> (an older installation replaced whole, never half), a Start menu entry, and an
/// entry in Windows' Settings › Apps whose Uninstall runs <c>Companion.exe --uninstall</c>. Settings, pairings and
/// certificates live in <c>%LOCALAPPDATA%\Companion</c> and stay. Only the owner's click does any of it.
/// </summary>
internal sealed partial class AppInstaller(
    InstallPaths paths,
    Func<string, string, string, string, bool>? writeShortcut = null,
    Func<string, bool>? recycle = null)
{
    /// <summary>The installation for this Windows user.</summary>
    public static AppInstaller ForUser { get; } = new(InstallPaths.ForUser);

    public InstallPaths Paths { get; } = paths;

    public bool IsInstalledCopy(string executable) =>
        string.Equals(Path.GetFullPath(executable), Path.GetFullPath(Paths.Executable), StringComparison.OrdinalIgnoreCase);

    /// <summary>The installed version, when Companion is installed.</summary>
    public string? InstalledVersion()
    {
        try
        {
            return File.Exists(Paths.Executable) && File.Exists(Paths.Marker)
                ? FileVersionInfo.GetVersionInfo(Paths.Executable).ProductVersion?.Split('+')[0]
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the install folder holds now, without its marker: nothing, Companion's installation, a Companion the owner unzipped
    /// there by hand (one release folder or several, nothing else; the owner's PC, 2026-12-27: 0.1.0-alpha.4, from November),
    /// or something else, which is never touched.
    /// </summary>
    public (InstallFolderKind Kind, string? Version) Existing()
    {
        try
        {
            if (!Directory.Exists(Paths.Folder))
            {
                return (InstallFolderKind.None, null);
            }

            if (File.Exists(Paths.Marker))
            {
                return (InstallFolderKind.Installed, InstalledVersion());
            }

            if (IsRelease(Paths.Folder))
            {
                return (InstallFolderKind.Unzipped, ReleaseVersion(Paths.Folder));
            }

            var entries = Directory.EnumerateFileSystemEntries(Paths.Folder).ToList();
            if (entries.Count > 0 && entries.All(e => Directory.Exists(e) && IsRelease(e)))
            {
                var versions = entries.Select(ReleaseVersion).OfType<string>().Order(Comparer<string>.Create(VersionOrder.Compare)).ToList();
                return (InstallFolderKind.Unzipped, versions.Count > 0 ? versions[^1] : null);
            }

            return (InstallFolderKind.Other, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (InstallFolderKind.Other, null);
        }
    }

    /// <summary>A folder of Companion's release ZIP: its program and its web app, with the service worker.</summary>
    private static bool IsRelease(string folder) =>
        File.Exists(Path.Combine(folder, "Companion.exe"))
        && File.Exists(Path.Combine(folder, "wwwroot", "index.html"))
        && File.Exists(Path.Combine(folder, "wwwroot", "sw.js"));

    /// <summary>The version a release folder's name gives (Companion-0.1.0-alpha.4-win-x64), else its program's.</summary>
    private static string? ReleaseVersion(string folder)
    {
        if (ReleaseFolderName().Match(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))) is { Success: true } match)
        {
            return match.Groups[1].Value;
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(folder, "Companion.exe"));
            return info.ProductName == "Companion" ? info.ProductVersion?.Split('+')[0] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^Companion-([0-9][0-9A-Za-z.\-]*)-win-x64$")]
    private static partial Regex ReleaseFolderName();

    /// <summary>
    /// Copies <paramref name="sourceFolder"/> (the folder Companion.exe runs from) into the install folder, then adds the Start
    /// menu entry and the Settings › Apps entry. An older installation is replaced only once the new one is complete; one that
    /// is running can't be replaced (it says so). A Companion the owner unzipped there by hand goes to the Recycle Bin (the
    /// Install card says so first); anything else there is left alone. Returns why it couldn't, in the owner's words, or null.
    /// </summary>
    public string? Install(string sourceFolder, string version)
    {
        sourceFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceFolder));
        if (!File.Exists(Path.Combine(sourceFolder, "Companion.exe")))
        {
            return "Companion.exe isn't in the folder it runs from.";
        }

        var folder = Path.TrimEndingDirectorySeparator(Paths.Folder);
        if (string.Equals(sourceFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            return null; // Already the installed copy.
        }

        if (sourceFolder.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return $"This Companion runs from inside {Paths.Folder}, where it would install itself. Move its folder somewhere else (Documents, for example), start it from there, then install.";
        }

        var unzipped = Paths.Folder + ".unzipped";

        var staged = Paths.Folder + ".new";
        var old = Paths.Folder + ".old";
        try
        {
            Directory.CreateDirectory(Paths.ProgramsRoot);
            RemoveOurs(staged);
            RemoveOurs(old);
            Copy(sourceFolder, staged);
            File.WriteAllText(Path.Combine(staged, InstallPaths.MarkerName), $"Companion {version}, installed {DateTimeOffset.UtcNow:O}");
            if (Directory.Exists(Paths.Folder) && Existing().Kind == InstallFolderKind.Unzipped)
            {
                // Moved aside first, whole or not at all (a copy running from it keeps it where it is), then recycled.
                try
                {
                    Directory.Move(Paths.Folder, unzipped);
                }
                catch (IOException)
                {
                    Directory.Delete(staged, recursive: true);
                    return $"A Companion you unzipped in {Paths.Folder} is still running. Quit it (in the notification area), then try again.";
                }
            }

            if (Directory.Exists(Paths.Folder))
            {
                if (!File.Exists(Paths.Marker))
                {
                    Directory.Delete(staged, recursive: true);
                    return $"{Paths.Folder} already holds files that aren't Companion's, so Companion won't install over them. Move or rename that folder, then try again.";
                }

                try
                {
                    Directory.Move(Paths.Folder, old);
                }
                catch (IOException)
                {
                    Directory.Delete(staged, recursive: true);
                    return "The installed Companion is still running. Quit it (in the notification area), then try again.";
                }
            }

            Directory.Move(staged, Paths.Folder);
            RemoveOurs(old);
            if (Directory.Exists(unzipped))
            {
                // To the Recycle Bin, where the owner can still get it back; if Windows won't, it stays beside the installation.
                _ = (recycle ?? RecycleBin.Send)(unzipped);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Companion couldn't be copied to {Paths.Folder}: {ex.Message}";
        }

        try
        {
            var shortcut = writeShortcut ?? ((path, exe, args, description) =>
            {
                SendToShortcut.Create(path, exe, args, description);
                return true;
            });
            shortcut(Paths.Shortcut, Paths.Executable, string.Empty, "Use your iPhone as the PC's touchpad and keyboard");
            Register(version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Companion is installed, but Windows didn't let it add its Start menu or Apps entry ({ex.GetType().Name}).";
        }

        return null;
    }

    /// <summary>
    /// Removes the Start menu and Apps entries, then (once this process has exited) the install folder, only if it is
    /// Companion's (its marker). <paramref name="dataFolder"/>, when given, goes too (settings, pairings, certificates).
    /// </summary>
    public string? Uninstall(string? dataFolder)
    {
        try
        {
            if (File.Exists(Paths.Shortcut))
            {
                File.Delete(Paths.Shortcut);
            }

            Registry.CurrentUser.DeleteSubKeyTree(Paths.UninstallKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Windows didn't let Companion remove its entries ({ex.GetType().Name}).";
        }

        var folders = new List<string>();
        if (File.Exists(Paths.Marker))
        {
            folders.Add(Paths.Folder);
        }

        if (dataFolder is { Length: > 0 } && Directory.Exists(dataFolder) && File.Exists(Path.Combine(dataFolder, DesktopSettings.FileName)))
        {
            folders.Add(dataFolder); // Only a folder that is plainly Companion's own data.
        }

        if (folders.Count > 0)
        {
            // This process runs from the folder: a hidden command deletes it a moment after it exits.
            var command = string.Join(" & ", folders.Select(f => $"rmdir /s /q \"{f}\""));
            Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping 127.0.0.1 -n 4 >nul & {command}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(), // Not the folder it deletes: Windows would keep that one, empty.
            })?.Dispose();
        }

        return null;
    }

    private void Register(string version)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Paths.UninstallKey, writable: true);
        key.SetValue("DisplayName", "Companion");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "Companion");
        key.SetValue("DisplayIcon", $"{Paths.Executable},0");
        key.SetValue("InstallLocation", Paths.Folder);
        key.SetValue("UninstallString", $"\"{Paths.Executable}\" {DesktopLaunch.UninstallFlag}");
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        key.SetValue("EstimatedSize", (int)(FolderBytes(Paths.Folder) / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    /// <summary>Deletes a leftover staging folder, only when it is plainly ours (it has the marker, or is empty).</summary>
    private static void RemoveOurs(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        if (File.Exists(Path.Combine(folder, InstallPaths.MarkerName)) || !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file in it is still open: tried again at the next install.
            }
        }
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
        }
    }

    private static long FolderBytes(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

/// <summary>What the install folder holds (<see cref="AppInstaller.Existing"/>).</summary>
internal enum InstallFolderKind
{
    None,
    Installed,
    Unzipped,
    Other,
}

/// <summary>Moving a folder to the Recycle Bin (<c>SHFileOperation</c> with undo), without dialogs but Windows' own warning.</summary>
internal static class RecycleBin
{
    public static bool Send(string folder)
    {
        var operation = new FileOperation
        {
            Function = 3, // FO_DELETE
            From = Path.GetFullPath(folder) + "\0\0",
            // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING: to the bin, and should
            // it not fit there, Windows asks before deleting it for good.
            Flags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000,
        };
        return SHFileOperation(ref operation) == 0 && !operation.Aborted && !Directory.Exists(folder);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Aborted;
        public nint NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref FileOperation operation);
}

/// <summary>A newer version on GitHub, and its release page.</summary>
internal sealed record UpdateOffer(string Version, Uri Page);

/// <summary>
/// M2.5, off until the owner turns it on: asks GitHub's public releases list at most once a day whether a newer Companion is
/// out. It sends nothing about this PC or its owner (the request names only "Companion" and its version) and never downloads
/// anything: the owner opens the release page.
/// </summary>
internal static class UpdateCheck
{
    public const string Repository = "shachar2210/companion";

    public static readonly Uri Releases = new($"https://api.github.com/repos/{Repository}/releases?per_page=20");

    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    public static async Task<UpdateOffer?> CheckAsync(HttpClient http, string currentVersion, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Releases);
        request.Headers.UserAgent.ParseAdd($"Companion/{currentVersion}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 1_000_000)
        {
            return null;
        }

        var json = await response.Content.ReadAsByteArrayAsync(token);
        return json.Length > 1_000_000 ? null : Newest(json, currentVersion);
    }

    /// <summary>The newest published release (pre-releases too: every Companion so far is one) newer than <paramref name="currentVersion"/>.</summary>
    internal static UpdateOffer? Newest(ReadOnlySpan<byte> json, string currentVersion)
    {
        UpdateOffer? best = null;
        try
        {
            using var document = JsonDocument.Parse(json.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object
                    || release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
                    || !release.TryGetProperty("tag_name", out var tag) || tag.GetString() is not { Length: > 0 and < 64 } version
                    || !release.TryGetProperty("html_url", out var html) || !Uri.TryCreate(html.GetString(), UriKind.Absolute, out var page)
                    || page.Scheme != Uri.UriSchemeHttps || page.Host != "github.com"
                    || !page.AbsolutePath.StartsWith($"/{Repository}/releases/", StringComparison.Ordinal))
                {
                    continue; // Only this project's own release pages are ever offered.
                }

                version = version.TrimStart('v', 'V');
                if (VersionOrder.Compare(version, currentVersion) > 0 && (best is null || VersionOrder.Compare(version, best.Version) > 0))
                {
                    best = new UpdateOffer(version, page);
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return best;
    }
}

/// <summary>
/// What the Overview offers the owner (M2.5): install, update to a newer copy that was started, a newer release; and, right
/// after an install or update, the card that confirms it.
/// </summary>
internal enum OfferKind
{
    Install,
    UpdateFromLaunch,
    UpdateOnline,

    /// <summary>Not an offer: this copy was just installed (or updated); the card says so until the owner puts it away.</summary>
    Installed,
}

internal sealed record DesktopOffer(OfferKind Kind, string Title, string Text, string Action);

/// <summary>Installing at start, uninstalling, and the facts both need (M2.5).</summary>
internal static class Installing
{
    public static string Executable => Environment.ProcessPath ?? Application.ExecutablePath;

    public static string Version => typeof(Installing).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static void WaitForExit(int processId, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.WaitForExit(timeout);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    /// <summary>
    /// <c>--install</c>: an older Companion handed over to this newer one (the owner clicked Update there). Installs this copy,
    /// moves Start with Windows and Send to over when they started another copy, starts the installed one. False when this is
    /// the installed copy already, or installing failed (it says why, and this copy starts as usual).
    /// </summary>
    public static bool InstallAndRestart()
    {
        var installer = AppInstaller.ForUser;
        if (installer.IsInstalledCopy(Executable))
        {
            return false;
        }

        if (installer.Install(AppContext.BaseDirectory, Version) is { } problem)
        {
            ThemedDialog.Inform(null, "Companion couldn't update", problem);
            return false;
        }

        FollowInstalledCopy(installer.Paths.Executable);
        Foreground.Start(new ProcessStartInfo(installer.Paths.Executable, DesktopLaunch.InstalledFlag) { UseShellExecute = false });
        return true;
    }

    /// <summary>Start with Windows and Explorer's Send to, when they start another copy, start the installed one instead.</summary>
    public static void FollowInstalledCopy(string installedExecutable)
    {
        var startup = new StartupRegistration();
        if (startup.RegisteredExecutable() is { } registered && !string.Equals(Path.GetFullPath(registered), installedExecutable, StringComparison.OrdinalIgnoreCase))
        {
            startup.Enable(installedExecutable);
        }

        var sendTo = new SendToShortcut(SendToShortcut.DefaultFolder);
        if (sendTo.Target() is { } target && !string.Equals(Path.GetFullPath(target), installedExecutable, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                sendTo.Set(true, installedExecutable);
            }
            catch (IOException)
            {
                // The owner can add it again in Settings.
            }
        }
    }

    /// <summary>
    /// <c>--uninstall</c> (Windows' Settings › Apps): asks the copy that runs to quit, asks the owner (keep or remove settings
    /// and pairings), then removes Companion's entries and folder. Start with Windows and Send to go when they start it.
    /// </summary>
    public static int Uninstall(string instanceName)
    {
        var installer = AppInstaller.ForUser;
        var installed = installer.Paths.Executable;
        if (SendToHandoff.TrySendLaunch(instanceName, new LaunchNote(Executable, Version, Uninstalling: true), TimeSpan.FromMilliseconds(800)))
        {
            // Only copies in this Windows session: another user's Companion is theirs.
            var session = Process.GetCurrentProcess().SessionId;
            foreach (var process in Process.GetProcessesByName("Companion"))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id != Environment.ProcessId && process.SessionId == session)
                        {
                            process.WaitForExit(TimeSpan.FromSeconds(10));
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Gone already, or not ours to wait for.
                    }
                }
            }
        }

        using var dialog = new UninstallDialog();
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return 1;
        }

        var startup = new StartupRegistration();
        if (startup.RegisteredExecutable() is { } registered && string.Equals(Path.GetFullPath(registered), installed, StringComparison.OrdinalIgnoreCase))
        {
            startup.Disable();
        }

        var sendTo = new SendToShortcut(SendToShortcut.DefaultFolder);
        if (sendTo.Target() is { } target && string.Equals(Path.GetFullPath(target), installed, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                sendTo.Set(false, installed);
            }
            catch (IOException)
            {
            }
        }

        if (installer.Uninstall(dialog.RemoveData ? DesktopSettings.DefaultStateDirectory : null) is { } problem)
        {
            ThemedDialog.Inform(null, "Uninstall Companion", problem);
            return 1;
        }

        ThemedDialog.Inform(null, "Companion is uninstalled", dialog.RemoveData
            ? "Companion, its settings and its pairings are removed from this PC. Your iPhone's Home Screen app can be removed there."
            : "Companion is removed. Its settings and pairings stay in your user folder, ready if you install it again.");
        return 0;
    }

    /// <summary>The owner's yes, and whether settings and pairings go too.</summary>
    private sealed class UninstallDialog : Form
    {
        private readonly CheckBox _data = new() { Text = "Also remove my settings, pairings and certificates", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 4, 0, 12) };

        public UninstallDialog()
        {
            Text = "Uninstall Companion";
            Font = Theme.Body;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0, 0, 22, 16);
            var remove = new FlatButton("Uninstall", ButtonKind.Danger) { DialogResult = DialogResult.OK };
            var keep = new FlatButton("Cancel") { DialogResult = DialogResult.Cancel };
            CancelButton = keep;
            var content = Ui.Stack(
                Ui.Text("Uninstall Companion?", Theme.Heading, maxWidth: 420),
                Ui.Text("Companion is removed from this PC, with its Start menu entry, Start with Windows and Explorer's Send to. Your iPhone can't connect to this PC any more.", maxWidth: 420),
                _data,
                Ui.Row(remove, keep));
            content.Location = new Point(LogicalToDeviceUnits(22), LogicalToDeviceUnits(18));
            Controls.Add(content);
        }

        public bool RemoveData => _data.Checked;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(this);
        }
    }
}
