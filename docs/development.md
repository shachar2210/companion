# Development

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| Windows | 10 or 11 | The host injects input with Win32 `SendInput`. |
| .NET SDK | 10.0 (LTS) | Recommended: `winget install Microsoft.DotNet.SDK.10` (needs admin, gives IDE support). Alternative: a repo-local SDK in `.dotnet/` (below). |
| Node.js | 22.12+ (tested with 24) | npm workspaces; no other global tools. |
| iPhone | Safari, iOS 26 target | On the same Wi-Fi as the PC. |

**Repo-local SDK.** The scripts prefer `.dotnet/dotnet.exe` if it exists (git-ignored, no admin):

```powershell
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $env:TEMP\dotnet-install.ps1
powershell -ExecutionPolicy Bypass -File $env:TEMP\dotnet-install.ps1 -Channel 10.0 -InstallDir .dotnet -NoPath
```

Without a global .NET 10, use the npm scripts (they set `DOTNET_ROOT`); running
`Companion.Host.exe` directly fails with "You must install or update .NET".

**PowerShell execution policy.** With the default `Restricted` policy, PowerShell refuses npm's own
`npm.ps1` shim ("running scripts is disabled on this system"). Either type `npm.cmd` instead of `npm`
(e.g. `npm.cmd run dev`), use Command Prompt, or allow local scripts for your account once:
`Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`. The repo's own dev scripts are Node scripts
and are not affected.

## Everyday commands

```powershell
npm install                     # once
npm run dev                     # build web client, run host on the LAN (insecure dev transport)
npm run dev -- --dry-run        # same, but print input instead of moving the mouse
npm run dev -- --diagnostics    # also print host stalls / slow input calls (docs/diagnostics.md)
npm run dev -- --tls-cert <fullchain.pem> --tls-key <key.pem>   # HTTPS/WSS instead (docs/s1-https.md)
npm test                        # .NET unit + integration tests, web typecheck + lint + unit tests, release-script tests
npm run smoke                   # end-to-end test of the real host process (dry run, loopback)
npm run check:browser           # real UI in headless Chrome/Edge with touch emulation (dry run)
npm run publish:desktop         # the Windows app for this PC (dist\companion; docs/desktop.md)
npm run package:release         # the release ZIP for other PCs (dist\release; docs/release-checklist.md)
```

In PowerShell with the default execution policy, type `npm.cmd` instead of `npm` (see above).
`npm run dev` runs `dotnet run --project src/host/Companion.Host -- --insecure-dev-http [args]`.

### Host options

| Option | Default | |
|---|---|---|
| `--tls-cert <file>`, `--tls-key <file>` | – | Serve HTTPS/WSS under the certificate's hostname, from a PEM full chain and key kept outside the repository ([s1-https.md](s1-https.md)). |
| `--insecure-dev-http` | required without TLS | Acknowledges the unencrypted development transport. Not combinable with `--tls-cert`. |
| `--address <ipv4>` | auto-detect | LAN address to listen on and put in the QR code; `127.0.0.1` = this PC only. |
| `--port <n>` | 47615 | `0` = any free port (loopback only). |
| `--dry-run` | off | Don't inject input; print button events (gesture drag presses marked "drag start"), zoom steps and motion counts. The PC clipboard is replaced by an in-memory one (Get from PC returns what Copy to PC last stored); Ctrl+V and typing print counts only, never text. |
| `--diagnostics` | off | Print host stalls and slow `SendInput` calls ([diagnostics.md](diagnostics.md)). |
| `--web-root <dir>` | auto-detect | Built web client directory. |
| `--state-dir <dir>` | `%LOCALAPPDATA%\Companion` | Where trusted devices (HTTPS only) and approved networks are kept, encrypted with DPAPI for this Windows user. The smoke and browser checks use a throwaway directory. |
| `--keyboard-lab <dir>` | off | Development only (S2): save keyboard-lab recordings from the phone's `?lab` page as files in `<dir>`. Needs HTTPS; never touches the clipboard or the keyboard ([s2-keyboard-lab.md](s2-keyboard-lab.md)). |
| `--buttons <file>` | none | M2.5: the owner's buttons for this run, a JSON file in Companion's own format (`{"version": 1, "buttons": [{"id", "label", "kind", "color", "path"\|"url"\|"text"\|"chords", "emoji"}]}`, checked like `buttons.dpapi`). With `--dry-run`, pressing one opens and types nothing real ([buttons.md](buttons.md)). |
| `--no-media`, `--no-power` | on | M2.5: no Now Playing, no power from the phone in this run. With `--dry-run` the phone sees sample tracks and a stand-in power, never this PC's. |

Console keys: **Y/N** approve or deny a pairing request · **P** new pairing QR · **D** list devices
(numbered) · **X** then a number: revoke that device · **R** revoke all · **F** forget approved networks ·
**Q** quit (releases all buttons) · **A** (`--dry-run` with HTTPS only, M1.5): pretend the next app is in
front (none → VS Code → Chrome → Ableton Live 12), for the phone's action row; the dry run never reads
the real desktop. Like every command key, it is ignored for 3 s after the phone types or presses keys.

**Approved networks (M1.0a).** On the LAN, the host first checks that Windows identifies the
network and that you approved it; if not, it asks "Allow phones on *network*…? [Y/N]". **N**, or a
network Windows can't identify, means this PC only. While running, the host closes LAN access if the
network changes (see [security.md](security.md#m10a-the-foundation-for-sensitive-features)). Loopback
runs (`--address 127.0.0.1`) never ask.

**Trust (M1.0a).** Over HTTPS, paired devices are remembered across restarts for 90 days after
their last use, at most 4; when full, the host lists the devices instead of a QR code until you
revoke one. The development transport keeps trust in memory only.

### UI work on the PC

1. `npm run dev -- --address 127.0.0.1 --dry-run` (note the token in the printed URL).
2. `npm run web:dev`, then open `http://localhost:5173/#pair=<token>` and press Y in the host console.
   Use the browser's device emulation with touch enabled. Vite proxies `/ws` to the host and rewrites
   the Origin header, which the host otherwise refuses.

## Connecting a real iPhone

1. Phone and PC on the **same Wi-Fi**. Guest networks and "client/AP isolation" block phone-to-PC traffic.
2. Windows Firewall: on first run, Windows asks whether to allow `Companion.Host`. **The prompt pre-ticks
   the current network's profile.** On a network Windows treats as Public, clicking Allow permits the
   host on all Public networks. That works, and it's why the first real test needed no settings changes,
   but it also applies at cafés and hotels (see [security.md](security.md#network-exposure)). The host
   reads its firewall rules and the network profile at startup and says what applies.
3. Optional, tighter: set the home network to **Private** (Settings › Network & internet › Wi-Fi ›
   *network* › Network profile type) and allow the host on Private only, or create a narrow rule
   yourself (admin PowerShell):

   ```powershell
   New-NetFirewallRule -DisplayName "Companion host (dev)" -Direction Inbound -Action Allow `
     -Protocol TCP -LocalPort 47615 -Profile Private -RemoteAddress LocalSubnet
   # remove later: Remove-NetFirewallRule -DisplayName "Companion host (dev)"
   ```

4. Third-party security software (VPN or endpoint-security clients with their own firewall) can block
   inbound LAN traffic separately; if the phone can't connect, test with the VPN disconnected and
   check its firewall policy.
5. `npm run dev`, scan the QR code with the iPhone **Camera** app, open it in Safari, compare the
   6-digit code on both screens and press **Y**.

### Troubleshooting

| Symptom | Likely cause |
|---|---|
| Safari: "Safari can't open the page" / times out | Firewall (read the host's "Network" line at startup), different Wi-Fi, client isolation, VPN policy |
| Occasional freezes | Turn on Settings › Diagnostics and see [diagnostics.md](diagnostics.md) |
| "This QR code can't be used" | Token already used or older than 5 minutes; press **P** for a new one |
| "Pair again" after restarting the host | Expected in M0: trust is in memory only |
| Host: "No private IPv4 address…" | PC not on a LAN; use `--address` |
| Host: "Could not listen on port" | Another host instance is running; use `--port` |
| Pointer feels too fast or jumpy | Tune Pointer speed/Acceleration on the phone; see "Enhance pointer precision" in the checklist |
| Clicks ignored in some windows | That window is elevated (admin) and UIPI blocks injection, or the secure desktop (UAC) is active |

## Tests

| Suite | What it covers |
|---|---|
| `tests/host/Companion.Core.Tests` | Protocol contract fixtures (incl. per-type limits, budgets, features), input dispatcher guarantees (incl. zoom, gesture drag presses, slow-call timing), pairing, device trust (persistence, 90-day expiry with a fake clock, no eviction, revoke, store format), feature policy, message gate, rate limiting, LAN rules, approved networks. M1.1: transfer contract fixtures, JSON escaping and splitting (agreeing with `JSON.stringify`), line-break conversion and repair, the inbound assembler (order, limits, busy, duplicates, timeouts with a fake clock, cancel), outbound pacing, typing chunks, the clipboard privacy policy, parser limits. M1.2: keyboard contract fixtures, the key table, keyboard batches, held modifiers released on every end path, edit contexts (opened, closed by anything that can move the caret, refused after a focus change or a refusal). Cross-platform. |
| `tests/host/Companion.Host.Tests` (2 opt-in) | Real Kestrel on loopback with a recording input controller: pairing/auth flows, input incl. zoom and gesture drags, release on drop/idle/replace/revoke/shutdown, protocol violations, limits, Host/Origin guards, pong timing, stall monitor, network/firewall advice, Win32 struct layout, zoom input batches, drag-press planning. HTTPS/WSS with a throwaway certificate: certificate loading and rejection, CSP, Host/Origin guards over TLS, a full session over WSS, transport options. M1.0a: trust across a host restart, per-device revoke, expiry, the device limit, `session.ready` flags, frame limits before/after authentication, the LAN gate (127.0.0.2 stands in for the LAN listener), the network monitor, DPAPI stores (round trip, tampering, swapped files), durable revocation (SEC-1: failed writes and replacements, invalidation fallbacks, restarts), and a read-only check of the Windows network ID. M1.1 over WSS with an in-memory clipboard: both directions exactly (Hebrew, emoji, 256 KB), Paste and Type on PC (with warnings and refusals), gating over HTTP and before authentication, busy/duplicate/out-of-order, cancel, disconnect and revocation mid-transfer, typing stopped by a disconnect, pointer input and button latency during a large transfer, log canaries, console-command pause; Ctrl+V and typing batches; and the real `Win32Clipboard` in a non-interactive window station (see below). M1.2 over WSS: one answer per keyboard message in order, contexts across clicks, keys, window switches, refusals and reconnects, held modifiers released on every end path, no text or key names in any log. |
| `src/web/src/*.test.ts` | Protocol contract, gestures (tap/double-tap/tap-drag in Instant and Exact modes, scroll, pinch and scroll-zone conflicts), connection state machine (fake socket and timers), diagnostics, pointer math, URL token handling, transport label; `secure`/`features`, revoke and 4009 handling; transfer splitting (measured against `JSON.stringify`), stop-and-wait sending, backed-up sockets, assembly, refusals, timeouts, cancel, disconnect, URL detection. M1.2: the compose line reconciler (graphemes, sentinel, trimming, every curated S2 recording replayed), the keyboard controller (contexts, answers, timeouts, chords from letters including Hebrew, latches, holds, restarts), the key strip and More sheet (sizes for the emoji keyboard), the typing layout. |
| `npm run smoke` | Black-box run of the built host: console pairing, input incl. zoom and a gesture drag, release on disconnect, re-auth, `session.ready` flags, text transfer refused over HTTP (4009) with nothing reaching the clipboard, revoke one device (X, 1), no secret in the host output, quit. |
| `npm run check:browser` | Real Chromium with touch emulation: pairing UI; tap (Instant and Exact timing), double tap, tap-drag in both modes, right click, scroll, pinch and the scroll zone reach the host; the page never scrolls, zooms or overflows sideways; release on page exit; diagnostics panel; screenshots. Not Safari. With `-- --tls-cert <file> --tls-key <file>`, the same over HTTPS/WSS with that certificate (Chrome maps its hostname to 127.0.0.1 and must trust it), plus a check that the device was saved in the encrypted store and the Transfer panel end to end: Copy to PC, Paste on PC, Type on PC, Get from PC, Copy to iPhone, Open for a URL, a 233 KB transfer while the touchpad moves, no text in the host output. Over HTTP it checks that the panel explains transfer needs HTTPS. Keyboard mode: over HTTPS, the Keyboard button, the compact touchpad at the S2b sizes, Hebrew and emoji typing, one Backspace per emoji, strip keys, Ctrl+letter as a shortcut, the More sheet, Return, a touchpad click (which starts the line over and cancels the tap's mouse emulation), the keyboard closing and one-tap reopen, and Done; over HTTP, that it types nothing. The page's `navigator.clipboard` is an in-memory stand-in: Chrome on Windows would otherwise use the real system clipboard. |

Totals on 2026-11-04 (branch `m1.3-pwa-ux`): .NET 700 (2 opt-in skipped), web 372, smoke 20 checks,
browser check 33 (HTTP) and 48 (HTTPS). The browser check now also pairs inside the app (typed code,
and the console's QR code through a stand-in camera) and, over HTTPS, opens the app from the service
worker's cache with the host stopped.

The Home Screen icons are generated: `node scripts/icons.mjs` renders `src/web/public/*.png` from one
SVG with headless Chrome or Edge.

**When your own host is running,** its build output is locked. Set `COMPANION_CHECK_ARTIFACTS` to a
folder outside the repository:

```powershell
$env:COMPANION_CHECK_ARTIFACTS = "$env:TEMP\companion-check"
npm.cmd test; npm.cmd run smoke; npm.cmd run check:browser
Remove-Item Env:COMPANION_CHECK_ARTIFACTS
```

`npm test`, the smoke test and the browser check then build into that folder (`--artifacts-path`, the
web client into its `wwwroot`) and serve the page from there (`--web-root`). Your host keeps its files
and its page.

No test types on the real keyboard. Keyboard input is tested with a recording controller, pure batch
builders and the dry run. Typing into real Windows apps is manual (iPhone checklist §8g), and S3 runs
only with your permission.

Two opt-in tests use real Windows input and need an interactive desktop. One sends a zero-length
`SendInput` move. The other opens a small window under the pointer for about two seconds and clicks
inside it, to check that an Instant drag press is not taken as a double click. The window never takes
focus. Before every press, the test checks that the press can only reach its window:
- the pointer is well inside the window, with nothing on top;
- no mouse button is held;
- no other window holds the mouse (an open menu, a drag).

If any check fails, the test is skipped without pressing. Don't touch the mouse while it runs:

```powershell
$env:COMPANION_WIN32_INPUT_TESTS=1
node scripts/dotnet.mjs test --project tests/host/Companion.Host.Tests --filter-class Companion.Host.Tests.RealWindowsInputTests
Remove-Item Env:COMPANION_WIN32_INPUT_TESTS
```

Without `--filter-class`, both opt-in tests run along with the rest of the project.

**Screen Preview and Live (M2.1, M2.2).** Regular tests never touch the real screen: fakes (`FakeScreenCapture`,
`FakeLiveVideo`), the dry run's test patterns, and the real H.264 encoder on synthetic frames (`LiveEncoderTests`,
`LiveQualityTests`, which reads every frame's quantizer from the bitstream). Opt-in, numbers only, nothing saved:

| Variable | Runs |
|---|---|
| `COMPANION_SCREEN_BENCHMARK=1` | `LiveBenchmark` (the encoders on synthetic frames), the two-minute `LiveQualityTests` sessions, `ScreenQualityBenchmark`, `ScreenRateBenchmark`; with `COMPANION_SCREEN_BENCHMARK_OUT=<folder>`, the numbers go to text files there |
| `COMPANION_SCREEN_CAPTURE_TESTS=1` | Captures this PC's real screen, in memory only (`RealScreenCaptureTests`; with the benchmark variable also `LiveBenchmark`'s real-desktop run). Only when the PC's owner agrees |
| `COMPANION_LIVE_HARDWARE_ENCODER=1` | Lets Live try hardware H.264 encoders (experimental; off by default) |

`npm run measure:live` measures the host end to end (CPU, memory, GPU, flow control, start/stop cycles; `--long <minutes>`
for one long session) on synthetic frames; the browser check covers the phone side (gestures, Live decoding,
sharpness over time). Run heavy measurements with the PC plugged in: on battery, Windows slows the processor and the
numbers mean little.

### The real clipboard in tests

The user's clipboard is never touched by tests. `Win32ClipboardTests` run the real adapter inside a
non-interactive window station (`IsolatedClipboardStation`): every window station has its own clipboard.
The fixture checks that the station is not `WinSta0` and not visible, that its clipboard sequence
number differs from the user's, and empties it; otherwise the tests skip without writing. Afterwards it
fails the run if the user's clipboard sequence number changed. Paste into real apps and Type on PC stay
manual (iPhone checklist §8d).

## Conventions

- Protocol changes start in `src/shared/protocol/fixtures/protocol-v1.json`; both test suites must pass.
- Never drop or reorder a button transition; every session-ending path must release held buttons.
- No logging of pointer trajectories or message contents; secrets are redacted from `ToString()`.
- C#: nullable enabled, warnings are errors, file-scoped namespaces. Web: strict TypeScript, oxlint.
