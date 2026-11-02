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
    bool Diagnostics = false)
{
    public const string Usage = """
        Usage: Companion.Host --insecure-dev-http [options]

          --insecure-dev-http  Required. Acknowledges that this M0 build uses unencrypted HTTP on the
                               local network. Do not use it on networks you do not trust.
          --address <ipv4>     Address to listen on and put in the QR code (default: auto-detect the
                               private LAN address). Use 127.0.0.1 to accept this PC only.
          --port <port>        TCP port (default: 47615). 0 picks a free port (loopback only).
          --dry-run            Do not inject input; print button events and motion counts instead.
          --diagnostics        Print host-side stalls and slow input calls (see docs/diagnostics.md).
          --web-root <dir>     Directory containing the built web client (default: auto-detect).
          -h, --help           Show this help.
        """;

    public static bool TryParse(IReadOnlyList<string> args, out HostCommandLine result, out string? error)
    {
        bool insecure = false, dryRun = false, help = false, diagnostics = false;
        IPAddress? address = null;
        var port = CompanionServerOptions.DefaultPort;
        string? webRoot = null;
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

        result = new HostCommandLine(insecure, dryRun, help, address, port, webRoot, diagnostics);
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
