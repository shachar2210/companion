using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Companion.Host;

internal sealed record HostCommandLine(
    bool InsecureDevHttp,
    bool DryRun,
    bool ShowHelp,
    IPAddress? Address,
    int Port,
    string? WebRoot,
    bool Diagnostics = false,
    string? TlsCertificate = null,
    string? TlsKey = null,
    string? StateDirectory = null,
    string? KeyboardLab = null,
    bool NoDnsUpdate = false,
    bool LocalHttps = false,
    bool ScreenPreview = false,
    string? PhotosDirectory = null,
    bool NoPhotos = false,
    IReadOnlyList<string>? SendFiles = null,
    bool NoNotifications = false,
    string? ButtonsFile = null,
    bool NoMedia = false,
    bool NoPower = false)
{
    public const string Usage = """
        Usage: Companion.Host (--tls-cert <file> --tls-key <file> | --local-https | --insecure-dev-http) [options]

          --tls-cert <file>    HTTPS: the certificate (PEM, full chain) for this PC's hostname.
          --tls-key <file>     HTTPS: its private key (PEM). Keep both outside the repository.
          --local-https        HTTPS with this PC's own certificate for a .local name (Local HTTPS,
                               experimental; docs/local-https.md). Made on first use, kept encrypted in
                               <state-dir>\local-https. Each iPhone installs and trusts it once (key C).
          --insecure-dev-http  Instead of HTTPS: acknowledges the unencrypted development transport.
                               Do not use it on networks you do not trust.
          --address <ipv4>     Address to listen on and put in the QR code (default: auto-detect the
                               private LAN address). Use 127.0.0.1 to accept this PC only.
          --port <port>        TCP port (default: 47615). 0 picks a free port (loopback only).
          --dry-run            Do not inject input; print button events and motion counts instead.
          --diagnostics        Print host-side stalls and slow input calls (see docs/diagnostics.md).
          --web-root <dir>     Directory containing the built web client (default: auto-detect).
          --state-dir <dir>    Where trusted devices and approved networks are kept, encrypted for this
                               Windows user (default: %LOCALAPPDATA%\Companion).
          --keyboard-lab <dir> Development only (S2, S2b): save lab recordings from the phone (page URL
                               with ?lab, or ?lab=layout for the layout test) as files in <dir>.
                               Needs HTTPS.
          --no-dns-update      Don't point the HTTPS hostname's dynv6 A record at this PC's LAN address
                               (done by default with HTTPS on an approved network, with the token saved
                               by Save-Dynv6Token.ps1; see docs/s1-https.md).
          --screen-preview     Console host: allow Screen Preview (M2.1) for this run, which Companion.exe
                               leaves to its own switch in Settings. Needs HTTPS; with --dry-run the
                               phone sees a test pattern, never this PC's screen.
          --photos-dir <dir>   Where photos from paired iPhones are saved (M2.3; default: <state-dir>\Photos
                               with --state-dir, else Pictures\Companion). Needs HTTPS. With --dry-run
                               they are saved, but nothing opens on this PC.
          --no-photos          Don't take photos from phones in this run.
          --send <file>        Console host: a file to send to the paired phone (M2.4) when you press S;
                               repeat it for several. Needs HTTPS.
          --no-notifications   Don't send notifications (Web Push) to phones in this run (M2.4).
          --buttons <file>     Console host: the owner's buttons for this run (M2.5), a JSON file in the
                               format Companion.exe keeps them in (docs/buttons.md). Needs HTTPS; with
                               --dry-run pressing one opens nothing on this PC.
          --no-media           Don't show what plays on this PC, or change its volume, in this run (M2.5).
                               With --dry-run the phone sees sample tracks, never this PC's.
          --no-power           Don't let phones lock, sleep, restart or shut down this PC in this run
                               (M2.5). With --dry-run nothing happens to this PC's power either way.
          -h, --help           Show this help.
        """;

    /// <summary>The dynv6 token saved by the S1 script Save-Dynv6Token.ps1 (DPAPI, this Windows user only).</summary>
    public static string DnsTokenPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Companion", "S1", "dynv6-token.dpapi");

    /// <summary>True when the host serves HTTPS: with the given certificate, or this PC's local one (M1.9).</summary>
    public bool UsesTls => TlsCertificate is not null || LocalHttps;

    /// <summary>The state directory to use: <c>--state-dir</c>, or <c>%LOCALAPPDATA%\Companion</c>.</summary>
    public string ResolvedStateDirectory => StateDirectory is { } dir
        ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Companion");

    /// <summary>
    /// M2.3: where photos go: <c>--photos-dir</c>; with <c>--state-dir</c> (a test copy, a check) a folder inside it, so a
    /// test run never writes into the owner's Pictures; else <c>Pictures\Companion</c>.
    /// </summary>
    public string ResolvedPhotosDirectory => PhotosDirectory is { } photos
        ? Path.GetFullPath(photos)
        : StateDirectory is not null ? Path.Combine(ResolvedStateDirectory, "Photos") : Companion.Core.Photos.PhotoSettings.DefaultFolder;

    public static bool TryParse(IReadOnlyList<string> args, out HostCommandLine result, out string? error)
    {
        bool insecure = false, dryRun = false, help = false, diagnostics = false, noDnsUpdate = false, localHttps = false, screenPreview = false, noPhotos = false, noNotifications = false, noMedia = false, noPower = false;
        var sendFiles = new List<string>();
        IPAddress? address = null;
        var port = CompanionServerOptions.DefaultPort;
        string? webRoot = null, tlsCertificate = null, tlsKey = null, stateDirectory = null, keyboardLab = null, photosDirectory = null, buttonsFile = null;
        result = new HostCommandLine(false, false, false, null, port, null);
        error = null;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--insecure-dev-http":
                    insecure = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--diagnostics":
                    diagnostics = true;
                    break;
                case "--no-dns-update":
                    noDnsUpdate = true;
                    break;
                case "--local-https":
                    localHttps = true;
                    break;
                case "--screen-preview":
                    screenPreview = true;
                    break;
                case "--no-photos":
                    noPhotos = true;
                    break;
                case "--no-notifications":
                    noNotifications = true;
                    break;
                case "--no-media":
                    noMedia = true;
                    break;
                case "--no-power":
                    noPower = true;
                    break;
                case "--buttons":
                    if (!TryTakeValue(args, ref i, out var buttonsText))
                    {
                        error = "--buttons needs a JSON file of buttons";
                        return false;
                    }

                    buttonsFile = buttonsText;
                    break;
                case "--send":
                    if (!TryTakeValue(args, ref i, out var sendText))
                    {
                        error = "--send needs a file to send to the phone";
                        return false;
                    }

                    sendFiles.Add(sendText);
                    break;
                case "--photos-dir":
                    if (!TryTakeValue(args, ref i, out var photosText))
                    {
                        error = "--photos-dir needs a directory for the photos";
                        return false;
                    }

                    photosDirectory = photosText;
                    break;
                case "-h" or "--help" or "/?":
                    help = true;
                    break;
                case "--address":
                    if (!TryTakeValue(args, ref i, out var addressText)
                        || !IPAddress.TryParse(addressText, out address)
                        || address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        error = "--address needs an IPv4 address, e.g. --address 192.168.1.18";
                        return false;
                    }

                    break;
                case "--port":
                    if (!TryTakeValue(args, ref i, out var portText)
                        || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                        || port > 65535)
                    {
                        error = "--port needs a number between 0 and 65535";
                        return false;
                    }

                    break;
                case "--web-root":
                    if (!TryTakeValue(args, ref i, out webRoot))
                    {
                        error = "--web-root needs a directory";
                        return false;
                    }

                    break;
                case "--state-dir":
                    if (!TryTakeValue(args, ref i, out var stateText))
                    {
                        error = "--state-dir needs a directory";
                        return false;
                    }

                    stateDirectory = stateText;
                    break;
                case "--keyboard-lab":
                    if (!TryTakeValue(args, ref i, out var labText))
                    {
                        error = "--keyboard-lab needs a directory for the recordings";
                        return false;
                    }

                    keyboardLab = labText;
                    break;
                case "--tls-cert":
                    if (!TryTakeValue(args, ref i, out var certificateFile))
                    {
                        error = "--tls-cert needs the certificate file (PEM, full chain)";
                        return false;
                    }

                    tlsCertificate = certificateFile;
                    break;
                case "--tls-key":
                    if (!TryTakeValue(args, ref i, out var keyFile))
                    {
                        error = "--tls-key needs the private key file (PEM)";
                        return false;
                    }

                    tlsKey = keyFile;
                    break;
                default:
                    error = $"Unknown option '{args[i]}'.";
                    return false;
            }
        }

        if (port == 0 && (address is null || !IPAddress.IsLoopback(address)))
        {
            error = "--port 0 is only allowed together with --address 127.0.0.1";
            return false;
        }

        if ((tlsCertificate is null) != (tlsKey is null))
        {
            error = "--tls-cert and --tls-key go together";
            return false;
        }

        if ((tlsCertificate is not null ? 1 : 0) + (localHttps ? 1 : 0) + (insecure ? 1 : 0) > 1)
        {
            error = "Choose one transport: --tls-cert with --tls-key (HTTPS), --local-https (HTTPS, this PC's own certificate), or --insecure-dev-http";
            return false;
        }

        result = new HostCommandLine(insecure, dryRun, help, address, port, webRoot, diagnostics, tlsCertificate, tlsKey, stateDirectory, keyboardLab, noDnsUpdate, localHttps, screenPreview, photosDirectory, noPhotos, sendFiles.Count > 0 ? sendFiles : null, noNotifications, buttonsFile, noMedia, noPower);
        return true;
    }

    private static bool TryTakeValue(IReadOnlyList<string> args, ref int index, out string value)
    {
        if (index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = args[++index];
            return true;
        }

        value = string.Empty;
        return false;
    }
}
