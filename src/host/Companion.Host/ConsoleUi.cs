using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Core.Protocol;
using Companion.Core.Transfers;
using QRCoder;

namespace Companion.Host;

internal sealed record ConsoleCommands(
    Action NewPairingCode,
    Func<IReadOnlyList<TrustedDevice>> TrustedDevices,
    Action<IReadOnlyList<TrustedDevice>> ShowDevices,
    Action<TrustedDevice> RevokeDevice,
    Action RevokeAll,
    Action ForgetNetworks,
    Action Quit,
    Action? NextFakeApp = null,
    Action? ShowCertificate = null,
    Action? SendFiles = null);

/// <summary>
/// The M0 developer console: security banner, pairing QR code, approval prompts and single-key
/// commands. A tray UI replaces this in M1.
/// Output goes through a queue drained by one writer thread, so no caller (in particular a session's
/// receive loop or the input dispatcher) ever blocks on the console; in a classic console window, a
/// mouse selection pauses all output until it ends.
/// </summary>
internal sealed class ConsoleUi
{
    private const string BaseKeys = "Keys: [P] new pairing code   [D] devices   [X] revoke one   [R] revoke all   [F] forget networks   [Q] quit";

    private string Keys => BaseKeys + (_offersCertificate ? "   [C] certificate for iPhones" : string.Empty) + (_offersSend ? "   [S] send the --send files" : string.Empty);

    private volatile bool _offersSend;

    /// <summary>M2.4: the key list mentions [S], which sends the <c>--send</c> files to the phone.</summary>
    public void OfferSendKey() => _offersSend = true;

    private volatile bool _offersCertificate;

    /// <summary>Local HTTPS (M1.9): the key list mentions [C], the certificate download for iPhones.</summary>
    public void OfferCertificateKey() => _offersCertificate = true;

    private readonly Lock _gate = new();
    private readonly List<PairingAttempt> _approvals = [];
    private readonly BlockingCollection<Action> _output = [];
    private IReadOnlyList<TrustedDevice>? _revokeChoices;
    private long _ignoreKeysUntil;

    public ConsoleUi()
    {
        var writer = new Thread(() =>
        {
            foreach (var write in _output.GetConsumingEnumerable())
            {
                write();
            }
        })
        {
            IsBackground = true,
            Name = "Console output",
        };
        writer.Start();
    }

    public void Info(string text) => Post(() => Console.WriteLine(text));

    public void Success(string text) => Post(() => Write(ConsoleColor.Green, text + Environment.NewLine));

    public void Warn(string text) => Post(() => Write(ConsoleColor.Yellow, text + Environment.NewLine));

    public void Error(string text) => Post(() => Write(ConsoleColor.Red, text + Environment.NewLine));

    /// <summary>Diagnostics output (enabled with --diagnostics). Never contains input contents or trajectories.</summary>
    public void Diagnostic(string text)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        Post(() => Write(ConsoleColor.DarkGray, $"  [diag {stamp}] {text}{Environment.NewLine}"));
    }

    /// <summary>Waits (briefly) until everything queued so far is written, e.g. before the process exits.</summary>
    public void Flush()
    {
        using var written = new ManualResetEventSlim();
        Post(written.Set);
        written.Wait(TimeSpan.FromSeconds(2));
    }

    public void ShowInsecureTransportRefusal()
    {
        Error("Refusing to start without a transport choice.");
        Info("For HTTPS, pass --tls-cert and --tls-key (see docs/s1-https.md). For the unencrypted development");
        Info("transport, pass --insecure-dev-http, and use it only on a private network you trust.");
        Info(string.Empty);
        Info(HostCommandLine.Usage);
    }

    public void ShowStartup(
        Uri baseUri, LanEndpoint endpoint, bool dryRun, bool webClientAvailable, IReadOnlyList<AdviceLine> networkNotes, TlsCertificate? tls) => Post(() =>
    {
        Console.WriteLine();
        Console.WriteLine("  Companion host · development build");
        Console.WriteLine();
        if (tls is null)
        {
            Write(ConsoleColor.Yellow, """
                  ⚠ DEVELOPMENT ONLY: UNENCRYPTED HTTP ON YOUR LOCAL NETWORK
                    • The pairing token, the device secret and all input travel unencrypted.
                    • Anyone who can watch or tamper with this network's traffic could control this PC.
                    • Use only on a private network you trust. Clipboard and file transfer are not available.

                """);
        }
        else
        {
            var expires = tls.NotAfter.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            Write(ConsoleColor.Green, $"  HTTPS       certificate for {tls.HostName}, valid until {expires} UTC\n");
        }

        Console.WriteLine();
        var network = endpoint.IsLoopback ? "this PC only" : $"{endpoint.InterfaceName}, /{endpoint.PrefixLength}";
        Console.WriteLine($"  Listening   {baseUri.GetLeftPart(UriPartial.Authority)}   ({network})");
        if (dryRun)
        {
            Write(ConsoleColor.Cyan, "  Input       DRY RUN: input is NOT injected into Windows, and the PC clipboard is not touched\n");
        }
        else
        {
            Console.WriteLine("  Input       Windows SendInput (mouse, Ctrl+wheel zoom; Ctrl+V or typing when a phone sends text)");
        }

        if (!webClientAvailable)
        {
            Write(ConsoleColor.Red, "  Web client  NOT BUILT: run `npm run build` in the repository root, then restart.\n");
        }

        foreach (var note in networkNotes)
        {
            if (note.IsWarning)
            {
                Write(ConsoleColor.Yellow, $"  {note.Text}\n");
            }
            else
            {
                Console.WriteLine($"  {note.Text}");
            }
        }

        Console.WriteLine();
    });

    public void ShowPairingCode(Uri pairingUri, string typedCode, DateTimeOffset expiresAt) => Post(() =>
    {
        var expires = expiresAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Console.WriteLine($"  Pair a phone (single use, valid until {expires}): scan this QR code with the iPhone camera,");
        Console.WriteLine("  or with Scan QR code in the Companion app:");
        Console.WriteLine();
        WriteQrCode(pairingUri.AbsoluteUri);
        Console.WriteLine();
        Console.WriteLine($"  {pairingUri.AbsoluteUri}");
        Console.WriteLine();
        Write(ConsoleColor.Cyan, $"  Or type this code in the app (Enter code):  {typedCode}\n");
        Console.WriteLine();
        Console.WriteLine($"  {Keys}");
        Console.WriteLine();
    });

    /// <summary>
    /// Local HTTPS (M1.9): the link to this PC's root certificate, as a QR code for the iPhone's camera, and the
    /// fingerprint to compare on the iPhone before trusting it. The link is plain HTTP and serves only that file.
    /// </summary>
    public void ShowCertificateDownload(Uri link, DateTimeOffset expiresAt, string fingerprint) => Post(() =>
    {
        var expires = expiresAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Console.WriteLine($"  Install this PC's certificate on the iPhone (Local HTTPS; the link works until {expires}):");
        Console.WriteLine("  scan this QR code with the iPhone camera, allow the download, then install it in Settings.");
        Console.WriteLine();
        WriteQrCode(link.AbsoluteUri);
        Console.WriteLine();
        Console.WriteLine($"  Certificate {link.AbsoluteUri}");
        Write(ConsoleColor.Cyan, $"  Before you trust it, the iPhone must show this SHA-256 fingerprint:\n  Fingerprint {fingerprint}\n");
        Console.WriteLine();
    });

    /// <summary>Numbered list of trusted devices; the numbers are what [X] asks for.</summary>
    public void ShowDevices(IReadOnlyList<TrustedDevice> devices, string? activeDeviceId, string? storeLocation) => Post(() =>
    {
        if (devices.Count == 0)
        {
            Console.WriteLine("  No paired devices.");
            return;
        }

        Console.WriteLine(storeLocation is null
            ? "  Trusted devices (in memory only, forgotten when the host stops):"
            : $"  Trusted devices (kept in {storeLocation}):");
        for (var i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            var active = device.DeviceId == activeDeviceId ? "   [connected]" : string.Empty;
            var until = storeLocation is null
                ? device.ExpiresAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : device.ExpiresAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var paired = device.PairedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var lastUsed = device.LastSeenAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            Console.WriteLine($"  {i + 1}. {device.Name}   paired {paired}, last used {lastUsed}, trusted until {until}{active}");
        }
    });

    /// <summary>
    /// One line per finished transfer, so the PC user sees every time text arrived or the clipboard
    /// left the PC. Sizes and outcomes only: the text itself is never shown.
    /// </summary>
    public void ShowTransfer(TransferReport report)
    {
        var device = report.DeviceName is { } name ? $"\"{name}\"" : "the phone";
        var size = $"{report.Characters.ToString("N0", CultureInfo.InvariantCulture)} characters";
        if (report.Direction == TransferDirection.FromPc)
        {
            if (report.Error is null)
            {
                Info($"  PC clipboard sent to {device} ({size}).");
            }
            else
            {
                Warn($"  PC clipboard not sent to {device}: {Describe(report.Error)}.");
            }

            return;
        }

        if (report.Error is not null)
        {
            Warn($"  Text from {device} not delivered: {Describe(report.Error)}.");
            return;
        }

        switch (report.Deliver)
        {
            case TransferDelivery.Paste when report.Warning is not null:
                Warn($"  Text from {device} copied to the PC clipboard ({size}), but not pasted: {Describe(report.Warning)}.");
                break;
            case TransferDelivery.Paste:
                Info($"  Text from {device} copied to the PC clipboard and pasted with Ctrl+V ({size}).");
                break;
            case TransferDelivery.Type:
                Info($"  Typed text from {device} ({size}).");
                break;
            case TransferDelivery.Lab:
                Info($"  Keyboard lab recording from {device} saved ({size}).");
                break;
            default:
                Info($"  Text from {device} copied to the PC clipboard ({size}).");
                break;
        }
    }

    private static string Describe(string code) => code switch
    {
        TransferErrors.Busy => "another transfer was still running",
        TransferErrors.Duplicate or TransferErrors.OutOfOrder => "the transfer was garbled",
        TransferErrors.TooLarge => "too large",
        TransferErrors.Timeout => "it stalled and timed out",
        TransferErrors.Cancelled => "cancelled on the phone",
        TransferErrors.Empty => "empty",
        TransferErrors.NotText => "the clipboard holds no text",
        TransferErrors.Private => "the app that copied it marked it private",
        TransferErrors.ClipboardBusy => "another app kept the clipboard open",
        TransferErrors.ClipboardFailed => "the clipboard could not be used",
        TransferErrors.ModifierHeld => "Ctrl, Alt or Windows is held down on the PC",
        TransferErrors.ElevatedTarget => "the focused app runs as administrator, so Windows blocks input into it",
        TransferErrors.NoTarget => "no app has the keyboard focus",
        TransferErrors.InputFailed => "Windows refused the keystrokes",
        TransferErrors.NotAvailable => "this host doesn't offer it (keyboard lab recordings need --keyboard-lab)",
        TransferErrors.Invalid => "it was not what the PC expected",
        TransferErrors.WriteFailed => "the file could not be written",
        _ => "failed",
    };

    /// <summary>Shown instead of a QR code when every device slot is taken.</summary>
    public void ShowDeviceLimit(int capacity) =>
        Warn($"  This PC already trusts {capacity} devices, the most it allows. Revoke one with X, then press P to pair another.");

    /// <summary>
    /// Asks a yes/no question before the command loop starts (reads the console directly). Anything
    /// but Y, including a closed input, is "no".
    /// </summary>
    public bool AskYesNo(string question)
    {
        Post(() => Write(ConsoleColor.Cyan, $"{question}  [Y] yes   [N] no\n"));
        Flush();
        while (ReadKey() is { } key)
        {
            switch (char.ToLowerInvariant(key))
            {
                case 'y':
                    return true;
                case 'n':
                    return false;
            }
        }

        return false;
    }

    /// <summary>Queues an approval prompt. Prompts are answered one at a time with Y/N.</summary>
    public void OnPairingRequested(PairingAttempt attempt)
    {
        lock (_gate)
        {
            _approvals.Add(attempt);
            if (_approvals.Count == 1)
            {
                Post(() => WritePrompt(attempt));
            }
        }

        attempt.Decision.ContinueWith(
            t => OnPairingDecided(attempt, t.Result),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    public void StartCommandLoop(ConsoleCommands commands)
    {
        var thread = new Thread(() =>
        {
            while (ReadKey() is { } key)
            {
                Handle(char.ToLowerInvariant(key), commands);
            }
        })
        {
            IsBackground = true,
            Name = "Console commands",
        };
        thread.Start();
    }

    private void Post(Action write) => _output.Add(write);

    /// <summary>
    /// Ignores command keys for a while. Paste in PC app and Type it inject keystrokes into whatever
    /// window has the focus, which can be this console: pasted or typed text must never act as
    /// commands (R would revoke every device, Y approve a pairing, Q quit).
    /// </summary>
    public void PauseCommands(TimeSpan duration)
    {
        var until = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        long current;
        do
        {
            current = Interlocked.Read(ref _ignoreKeysUntil);
            if (current >= until)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _ignoreKeysUntil, until, current) != current);
    }

    /// <summary>False while <see cref="PauseCommands"/> is in effect.</summary>
    internal bool AcceptsCommands => Environment.TickCount64 >= Interlocked.Read(ref _ignoreKeysUntil);

    private void Handle(char key, ConsoleCommands commands)
    {
        if (!AcceptsCommands)
        {
            return; // Most likely text a phone just pasted or typed into this console.
        }

        PairingAttempt? pending;
        IReadOnlyList<TrustedDevice>? choices;
        lock (_gate)
        {
            pending = _approvals.FirstOrDefault();
            choices = _revokeChoices;
            _revokeChoices = null;
        }

        if (choices is not null)
        {
            // The key after X picks a device by its number in the list shown then.
            if (key is >= '1' and <= '9' && key - '1' < choices.Count)
            {
                commands.RevokeDevice(choices[key - '1']);
            }
            else if (key is not ('\r' or '\n'))
            {
                Info("  Revoke cancelled.");
            }
            else
            {
                lock (_gate)
                {
                    _revokeChoices = choices; // Redirected input: the newline after X is not a choice.
                }
            }

            return;
        }

        switch (key)
        {
            case 'y' when pending is not null:
                pending.Approve();
                break;
            case 'n' when pending is not null:
                pending.Deny();
                break;
            case 'p':
                commands.NewPairingCode();
                break;
            case 'd':
                commands.ShowDevices(commands.TrustedDevices());
                break;
            case 'x':
                var devices = commands.TrustedDevices();
                if (devices.Count == 0)
                {
                    Info("  No paired devices.");
                    break;
                }

                commands.ShowDevices(devices);
                Post(() => Write(ConsoleColor.Cyan, $"  Revoke which device? Press 1-{devices.Count} (any other key cancels).\n"));
                lock (_gate)
                {
                    _revokeChoices = devices;
                }

                break;
            case 'r':
                commands.RevokeAll();
                break;
            case 'f':
                commands.ForgetNetworks();
                break;
            case 'q':
                commands.Quit();
                break;
            case 'a' when commands.NextFakeApp is not null:
                commands.NextFakeApp(); // Dry run only: the next pretend app in front (M1.5).
                break;
            case 's' when commands.SendFiles is not null:
                commands.SendFiles(); // M2.4: the --send files, to the phone (they wait until Companion is open on it).
                break;
            case 'c' when commands.ShowCertificate is not null:
                commands.ShowCertificate(); // Local HTTPS only (M1.9): the root certificate for iPhones, 10 minutes.
                break;
            case 'h' or '?':
                Info($"  {Keys}");
                break;
        }
    }

    private void OnPairingDecided(PairingAttempt attempt, PairingDecision decision)
    {
        PairingAttempt? next = null;
        lock (_gate)
        {
            var wasPrompted = _approvals.Count > 0 && ReferenceEquals(_approvals[0], attempt);
            _approvals.Remove(attempt);
            if (wasPrompted && _approvals.Count > 0)
            {
                next = _approvals[0];
            }
        }

        Post(() =>
        {
            switch (decision)
            {
                case PairingDecision.Approved:
                    Write(ConsoleColor.Green, $"  ✓ Paired \"{attempt.DeviceName}\".\n");
                    break;
                case PairingDecision.Denied:
                    Write(ConsoleColor.Yellow, "  ✗ Pairing denied. Press P for a new pairing code.\n");
                    break;
                case PairingDecision.TimedOut:
                    Write(ConsoleColor.Yellow, "  Pairing request expired (not approved in time). Press P for a new pairing code.\n");
                    break;
                case PairingDecision.Cancelled:
                    Write(ConsoleColor.Yellow, "  Pairing request cancelled (the phone disconnected). Press P for a new pairing code.\n");
                    break;
            }

            if (next is not null)
            {
                WritePrompt(next);
            }
        });
    }

    private static void WritePrompt(PairingAttempt attempt)
    {
        var code = $"{attempt.ConfirmationCode[..3]} {attempt.ConfirmationCode[3..]}";
        var how = attempt.Method == PairingMethod.TypedCode ? "typed the pairing code" : "scanned the QR code";
        var replaces = attempt.Replaces is { } old
            ? $"\n    It pairs again and replaces its earlier entry \"{old.Name}\" (paired {old.PairedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})."
            : string.Empty;
        Console.WriteLine();
        Write(ConsoleColor.Cyan, $"""
              ▶ Pairing request from "{attempt.DeviceName}" at {attempt.RemoteAddress} ({how}){replaces}
                Check that the phone shows the code {code}, then approve:  [Y] approve   [N] deny

            """);
    }

    /// <summary>Too many wrong codes withdrew the pairing ticket.</summary>
    public void ShowPairingWithdrawn() =>
        Warn("  Too many wrong pairing codes were typed, so this pairing code no longer works. Press P for a new one.");

    private readonly Dictionary<PairingRefusal, long> _refusalShownAt = [];

    /// <summary>
    /// A phone tried a code that doesn't work (M1.4): says what to do on the PC. At most one line per
    /// kind every 10 s, so repeated tries can't flood the window. Never shows the code or token.
    /// </summary>
    public void ShowPairingRefused(PairingRefusal refusal, PairingMethod method)
    {
        var text = refusal switch
        {
            PairingRefusal.Expired => "A phone tried a pairing code that has expired. Press P for a new one.",
            PairingRefusal.Used => "A phone tried a pairing code that was already used. Press P for a new one.",
            PairingRefusal.Replaced => "A phone scanned an older QR code. Scan the one shown now, or press P for a new one.",
            PairingRefusal.WrongCode => "A phone typed a pairing code that doesn't match the one shown.",
            PairingRefusal.NoCode => "A phone tried to pair, but no pairing code is showing. Press P to show one.",
            _ => null, // Withdrawn: ShowPairingWithdrawn says it once.
        };
        if (text is null)
        {
            return;
        }

        var now = Environment.TickCount64;
        lock (_gate)
        {
            if (_refusalShownAt.TryGetValue(refusal, out var shown) && now - shown < 10_000)
            {
                return;
            }

            _refusalShownAt[refusal] = now;
        }

        Warn($"  {text}");
    }

    private static void Write(ConsoleColor color, string text)
    {
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ResetColor();
    }

    /// <summary>
    /// Renders the QR code with half-block characters (two modules per text row), forced to dark
    /// modules on a light background so phone cameras can read it on dark terminal themes too.
    /// </summary>
    private static void WriteQrCode(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        var size = matrix.Count;
        var row = new StringBuilder(size);
        for (var y = 0; y < size; y += 2)
        {
            row.Clear();
            for (var x = 0; x < size; x++)
            {
                var top = matrix[y][x];
                var bottom = y + 1 < size && matrix[y + 1][x];
                row.Append((top, bottom) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    _ => ' ',
                });
            }

            Console.Write("  ");
            Console.BackgroundColor = ConsoleColor.White;
            Console.ForegroundColor = ConsoleColor.Black;
            Console.Write(row.ToString());
            Console.ResetColor();
            Console.WriteLine();
        }
    }

    private static char? ReadKey()
    {
        if (Console.IsInputRedirected)
        {
            var c = Console.In.Read();
            return c < 0 ? null : (char)c;
        }

        return Console.ReadKey(intercept: true).KeyChar;
    }
}
