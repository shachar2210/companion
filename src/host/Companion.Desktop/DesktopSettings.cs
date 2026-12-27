using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Companion.Core.Photos;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>
/// The desktop app's settings (M1.6), in <c>%LOCALAPPDATA%\Companion\desktop.json</c>: where the HTTPS
/// certificate and key are, the port and (optionally) the address. Paths only, never a secret. Without the
/// file, the certificate is the one the S1 scripts keep in <c>%LOCALAPPDATA%\Companion\S1\cert</c>, so a PC
/// set up for the console host needs no configuration. Start with Windows lives in the registry
/// (<see cref="StartupRegistration"/>), not here.
/// </summary>
internal sealed record DesktopSettings
{
    public const string FileName = "desktop.json";

    public static string DefaultStateDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Companion");

    public static string DefaultCertificateFolder => Path.Combine(DefaultStateDirectory, "S1", "cert");

    public string CertificatePath { get; init; } = Path.Combine(DefaultCertificateFolder, "fullchain.pem");

    public string KeyPath { get; init; } = Path.Combine(DefaultCertificateFolder, "key.pem");

    public int Port { get; init; } = CompanionServerOptions.DefaultPort;

    /// <summary>The LAN address to listen on; null picks the private LAN address automatically.</summary>
    public string? Address { get; init; }

    /// <summary>
    /// Which certificate the host serves (the active connection method):
    /// <list type="bullet">
    /// <item>absent (M1.6): Trusted HTTPS with the certificate and key files above;</item>
    /// <item><c>"managed"</c> (M1.7): Trusted HTTPS with Companion's own certificate (Let's Encrypt for
    /// <see cref="HostName"/>, renewed automatically, in <c>%LOCALAPPDATA%\Companion\https</c>);</item>
    /// <item><c>"local"</c> (M1.9, experimental): Local HTTPS, this PC's own certificate for its <c>.local</c> name, in
    /// <c>%LOCALAPPDATA%\Companion\local-https</c>.</item>
    /// </list>
    /// Switching methods changes only this field, so the other method's setup (<see cref="HostName"/>, the files)
    /// stays as it was and switching back needs nothing set up again.
    /// </summary>
    public string? Https { get; init; }

    /// <summary>M1.7: the managed certificate's name, e.g. <c>pc-abcdefghjk.dynv6.net</c> (kept while Local HTTPS is in use).</summary>
    public string? HostName { get; init; }

    /// <summary>M1.7: the first-run setup's progress; absent for installations set up before it existed.</summary>
    public SetupProgress? Setup { get; init; }

    /// <summary>
    /// M2.1: Screen Preview, whether paired iPhones may show this PC's screen. Off unless the owner turns it on in
    /// Settings; no phone can change it. A test copy (<c>--state-dir</c>) keeps its own.
    /// </summary>
    public bool ScreenPreview { get; init; }

    /// <summary>
    /// M2.3: photos from paired iPhones. Absent: on, saved in <c>Pictures\Companion</c> (a test copy: its own folder), and
    /// opened when they arrive. No phone can change it.
    /// </summary>
    public DesktopPhotos? Photos { get; init; }

    /// <summary>
    /// M2.4: sending to the iPhone. Absent: iPhones that turned notifications on are notified when something waits for
    /// them. (The Send to entry in Explorer is a shortcut in the user's SendTo folder, not a setting here.)
    /// </summary>
    public DesktopSend? Send { get; init; }

    /// <summary>
    /// M2.5: Now Playing, whether paired iPhones see what plays on this PC and may change its volume. Absent: on. No phone can
    /// change it.
    /// </summary>
    public bool? NowPlaying { get; init; }

    /// <summary>
    /// M2.5: power from the iPhone (lock, screen off, sleep or hibernate, restart and shut down with a countdown). Absent: on
    /// (a paired iPhone can already press the keys that do it). No phone can change it.
    /// </summary>
    public bool? Power { get; init; }

    /// <summary>
    /// M2.5: ask GitHub once a day whether a newer Companion is out, and say so on the Overview. Absent: off (Companion makes
    /// no request of its own until the owner turns it on).
    /// </summary>
    public bool? UpdateCheck { get; init; }

    public const string ManagedHttps = "managed";

    public const string LocalHttps = "local";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesManagedHttps => Https == ManagedHttps && !string.IsNullOrWhiteSpace(HostName);

    /// <summary>M1.9: the connection method in use (Trusted HTTPS unless Local HTTPS was chosen).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ConnectionMethod Method => Https == LocalHttps ? ConnectionMethod.Local : ConnectionMethod.Trusted;

    /// <summary>What Trusted HTTPS means on this PC: Companion's own certificate when one was set up, else certificate files.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TrustedKind Trusted => string.IsNullOrWhiteSpace(HostName) ? TrustedKind.Files : TrustedKind.Managed;

    /// <summary>The same settings with another method in use; the other method's setup is kept as it is.</summary>
    public DesktopSettings WithMethod(ConnectionMethod method) => method == ConnectionMethod.Local
        ? this with { Https = LocalHttps }
        : this with { Https = Trusted == TrustedKind.Managed ? ManagedHttps : null };

    /// <summary>
    /// The defaults for a state folder (M1.9): the S1 certificate files inside that folder. For the normal folder
    /// (<c>%LOCALAPPDATA%\Companion</c>) these are the paths M1.6 used; a copy started with its own <c>--state-dir</c> (a
    /// test copy) never falls back to the owner's real certificate files.
    /// </summary>
    public static DesktopSettings DefaultsFor(string directory) => new()
    {
        CertificatePath = Path.Combine(directory, "S1", "cert", "fullchain.pem"),
        KeyPath = Path.Combine(directory, "S1", "cert", "key.pem"),
    };

    /// <summary>Whether a settings file exists in <paramref name="directory"/> (an M1.6 or later installation).</summary>
    public static bool Exists(string directory) => File.Exists(Path.Combine(directory, FileName));

    /// <summary>Reads the settings; a missing file gives the defaults, a broken one the defaults and a problem to show.</summary>
    public static DesktopSettings Load(string directory, out string? problem)
    {
        problem = null;
        var path = Path.Combine(directory, FileName);
        try
        {
            var defaults = DefaultsFor(directory);
            if (!File.Exists(path))
            {
                return defaults;
            }

            var loaded = JsonSerializer.Deserialize(File.ReadAllText(path), DesktopSettingsJson.Default.DesktopSettings) ?? defaults;
            var port = loaded.Port is > 0 and <= 65535 ? loaded.Port : defaults.Port;
            var address = loaded.Address is { } a && IPAddress.TryParse(a, out _) ? a : null;
            if (loaded.Port != port || loaded.Address != address)
            {
                problem = $"{path}: an invalid port or address was ignored";
            }

            return loaded with
            {
                CertificatePath = string.IsNullOrWhiteSpace(loaded.CertificatePath) ? defaults.CertificatePath : loaded.CertificatePath,
                KeyPath = string.IsNullOrWhiteSpace(loaded.KeyPath) ? defaults.KeyPath : loaded.KeyPath,
                Port = port,
                Address = address,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = $"{path} couldn't be read ({ex.GetType().Name}); using the defaults";
            return DefaultsFor(directory);
        }
    }

    /// <summary>Saves the settings; returns a problem to show, or null.</summary>
    public string? Save(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FileName);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, DesktopSettingsJson.Default.DesktopSettings));
            File.Move(temporary, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"the settings couldn't be saved ({ex.GetType().Name})";
        }
    }
}

/// <summary>
/// The owner's photo settings as <c>desktop.json</c> keeps them (M2.3). A null <see cref="Folder"/> is the default folder,
/// so it follows Windows when Pictures moves; <see cref="After"/> is <c>open</c>, <c>folder</c> or <c>save</c>.
/// </summary>
internal sealed record DesktopPhotos(bool Enabled = true, string? Folder = null, string? After = null)
{
    public const string Open = "open";

    public const string ShowInFolder = "folder";

    public const string Save = "save";

    /// <summary>The settings the host uses; a folder that isn't a full path falls back to <paramref name="defaultFolder"/>.</summary>
    public static PhotoSettings ToSettings(DesktopPhotos? photos, string defaultFolder) => new(
        photos?.Enabled ?? true,
        photos?.Folder is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? folder : defaultFolder,
        photos?.After switch
        {
            ShowInFolder => PhotoAfterReceive.ShowInFolder,
            Save => PhotoAfterReceive.Save,
            _ => PhotoAfterReceive.Open,
        });

    public static DesktopPhotos From(PhotoSettings settings, string defaultFolder) => new(
        settings.Enabled,
        string.Equals(Path.TrimEndingDirectorySeparator(settings.Folder), Path.TrimEndingDirectorySeparator(defaultFolder), StringComparison.OrdinalIgnoreCase) ? null : settings.Folder,
        settings.After switch
        {
            PhotoAfterReceive.ShowInFolder => ShowInFolder,
            PhotoAfterReceive.Save => Save,
            _ => Open,
        });
}

/// <summary>The owner's choices for sending to the iPhone as <c>desktop.json</c> keeps them (M2.4).</summary>
/// <param name="Notify">Notify iPhones that turned notifications on when something waits for them.</param>
internal sealed record DesktopSend(bool Notify = true);

/// <summary>The first-run setup (M1.7): started, and finished or not. Every step's own state is checked separately.</summary>
internal sealed record SetupProgress(bool Completed, DateTimeOffset Started);

/// <summary>How phones get a secure (HTTPS) address for this PC (M1.9). One at a time; the owner switches in Settings.</summary>
internal enum ConnectionMethod
{
    /// <summary>A publicly trusted certificate (Let's Encrypt for a dynv6 name, or the owner's own files): nothing to install on the iPhone.</summary>
    Trusted,

    /// <summary>Experimental: this PC's own certificate for its .local name, installed and trusted on each iPhone by the owner.</summary>
    Local,
}

/// <summary>Where a Trusted HTTPS certificate comes from on this PC.</summary>
internal enum TrustedKind
{
    /// <summary>Certificate files the owner keeps (M1.6, the S1 scripts, or "I already have a certificate").</summary>
    Files,

    /// <summary>Companion's own Let's Encrypt certificate for a dynv6 name (the first-run setup, M1.7).</summary>
    Managed,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DesktopSettings))]
internal sealed partial class DesktopSettingsJson : JsonSerializerContext;

/// <summary>
/// How Companion.exe was started. With no options it uses <see cref="DesktopSettings"/>. Developers can pass
/// the console host's options (<c>--dry-run</c>, <c>--state-dir</c>, <c>--port</c>, <c>--tls-cert</c>…), which
/// override the settings; <c>--background</c> (Start with Windows) starts without showing the window.
/// </summary>
internal sealed record DesktopLaunch(bool Background, HostCommandLine? Overrides, bool AcmeStaging = false, IReadOnlyList<string>? SendPaths = null)
{
    public const string BackgroundFlag = "--background";

    /// <summary>M2.5: Windows' Settings › Apps › Uninstall starts the installed Companion with this.</summary>
    public const string UninstallFlag = "--uninstall";

    /// <summary>M2.5: a newer Companion the owner chose to update to installs itself, once the older one has quit.</summary>
    public const string InstallFlag = "--install";

    /// <summary>M2.5: start only once the process with this id has ended (the copy that installed or updated this one).</summary>
    public const string WaitForFlag = "--wait-for";

    /// <summary>M2.5: the copy that installed or updated this one started it, so its Overview confirms the install.</summary>
    public const string InstalledFlag = "--installed";

    /// <summary>M2.5: <see cref="UninstallFlag"/> was given.</summary>
    public bool Uninstall { get; init; }

    /// <summary>M2.5: <see cref="InstallFlag"/> was given.</summary>
    public bool Install { get; init; }

    /// <summary>M2.5: <see cref="InstalledFlag"/> was given.</summary>
    public bool Installed { get; init; }

    /// <summary>M2.5: the process to wait for before starting (<see cref="WaitForFlag"/>).</summary>
    public int? WaitFor { get; init; }

    /// <summary>
    /// M2.4: how Explorer's Send to entry starts Companion; every argument after it is a file to send to the iPhone. A copy
    /// already running gets them handed over (<see cref="SendToHandoff"/>).
    /// </summary>
    public const string SendFlag = Companion.Windows.Shell.SendToShortcut.Argument;

    /// <summary>Developers: get certificates from Let's Encrypt's staging CA (not trusted by phones) to test the setup.</summary>
    public const string StagingFlag = "--acme-staging";

    /// <summary>
    /// Only a normal launch may change Start with Windows (M1.9). A copy started with developer options (its own port or
    /// state folder, e.g. a test copy beside the owner's installation) must never rewrite or delete the owner's Run entry.
    /// </summary>
    public bool MayChangeStartup => Overrides is null;

    public static bool TryParse(IReadOnlyList<string> args, out DesktopLaunch launch, out string? error)
    {
        // Explorer passes the chosen files after the Send to entry's own argument: they are paths, never options.
        var send = args.ToList().FindIndex(a => a.Equals(SendFlag, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<string>? sendPaths = null;
        if (send >= 0)
        {
            sendPaths = [.. args.Skip(send + 1)];
            args = [.. args.Take(send)];
        }

        // M2.5: installing, uninstalling and waiting for the copy that started this one.
        int? waitFor = null;
        var waitAt = args.ToList().FindIndex(a => a.Equals(WaitForFlag, StringComparison.OrdinalIgnoreCase));
        if (waitAt >= 0)
        {
            if (waitAt + 1 < args.Count && int.TryParse(args[waitAt + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
            {
                waitFor = pid;
            }

            args = [.. args.Where((_, i) => i != waitAt && i != waitAt + 1)];
        }

        var uninstall = args.Contains(UninstallFlag, StringComparer.OrdinalIgnoreCase);
        var install = args.Contains(InstallFlag, StringComparer.OrdinalIgnoreCase);
        var installed = args.Contains(InstalledFlag, StringComparer.OrdinalIgnoreCase);
        var background = sendPaths is not null || args.Contains(BackgroundFlag, StringComparer.OrdinalIgnoreCase);
        var staging = args.Contains(StagingFlag, StringComparer.OrdinalIgnoreCase);
        string[] own = [BackgroundFlag, StagingFlag, UninstallFlag, InstallFlag, InstalledFlag];
        var rest = args.Where(a => !own.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        launch = new DesktopLaunch(background, null, staging, sendPaths) { Uninstall = uninstall, Install = install, Installed = installed, WaitFor = waitFor };
        error = null;
        if (rest.Count == 0)
        {
            return true;
        }

        if (!HostCommandLine.TryParse(rest, out var overrides, out error))
        {
            return false;
        }

        launch = launch with { Overrides = overrides };
        return true;
    }

    /// <summary>
    /// The runtime's options: the settings, with any developer overrides on top. The desktop app always uses
    /// HTTPS unless <c>--insecure-dev-http</c> is passed explicitly; a missing certificate is an error to
    /// show, never a reason to fall back to HTTP.
    /// </summary>
    public HostRuntimeOptions RuntimeOptions(DesktopSettings settings, string defaultStateDirectory)
    {
        var o = Overrides;
        var insecure = o?.InsecureDevHttp == true && o.TlsCertificate is null;
        var stateDirectory = o?.StateDirectory is not null ? o.ResolvedStateDirectory : defaultStateDirectory;

        // Companion's own certificate (M1.7) or this PC's local one (M1.9), unless a developer passed certificate files,
        // --local-https or the HTTP transport.
        var fromSettings = !insecure && o?.TlsCertificate is null && o?.LocalHttps != true;
        var managed = fromSettings && settings.Method == ConnectionMethod.Trusted && settings.UsesManagedHttps
            ? new Host.Https.ManagedHttpsOptions(Host.Https.ManagedHttpsOptions.DefaultDirectory(stateDirectory), settings.HostName!)
            {
                CertificateAuthority = AcmeStaging ? Host.Https.AcmeClient.LetsEncryptStaging : Host.Https.AcmeClient.LetsEncrypt,
            }
            : null;
        var local = !insecure && o?.TlsCertificate is null && (o?.LocalHttps == true || settings.Method == ConnectionMethod.Local)
            ? new Host.LocalHttps.LocalHttpsOptions(Host.LocalHttps.LocalHttpsOptions.DefaultDirectory(stateDirectory))
            : null;
        var files = !insecure && managed is null && local is null;
        return new HostRuntimeOptions
        {
            Managed = managed,
            Local = local,
            CertificatePath = files ? o?.TlsCertificate ?? settings.CertificatePath : null,
            KeyPath = files ? o?.TlsKey ?? settings.KeyPath : null,
            InsecureDevHttp = insecure,
            Address = o?.Address ?? (settings.Address is { } a ? IPAddress.Parse(a) : null),
            Port = o is not null && o.Port != CompanionServerOptions.DefaultPort ? o.Port : settings.Port,
            WebRoot = o?.WebRoot,
            StateDirectory = stateDirectory,
            DryRun = o?.DryRun == true,
            Diagnostics = o?.Diagnostics == true,
            KeyboardLab = o?.KeyboardLab,
            NoDnsUpdate = o?.NoDnsUpdate == true,
            Notifications = o?.NoNotifications != true,

            // The S1 token of this state folder: a copy with its own --state-dir never uses the owner's real token.
            DnsTokenPath = Path.Combine(stateDirectory, "S1", "dynv6-token.dpapi"),
        };
    }
}
