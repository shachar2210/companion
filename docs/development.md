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
npm test                        # .NET unit + integration tests, web typecheck + lint + unit tests
npm run smoke                   # end-to-end test of the real host process (dry run, loopback)
npm run check:browser           # real UI in headless Chrome/Edge with touch emulation (dry run)
```

`npm run dev` runs `dotnet run --project src/host/Companion.Host -- --insecure-dev-http [args]`.

### Host options

| Option | Default | |
|---|---|---|
| `--insecure-dev-http` | required | Acknowledges the unencrypted M0 transport. |
| `--address <ipv4>` | auto-detect | LAN address to listen on and put in the QR code; `127.0.0.1` = this PC only. |
| `--port <n>` | 47615 | `0` = any free port (loopback only). |
| `--dry-run` | off | Don't inject input; print button events and motion counts. |
| `--web-root <dir>` | auto-detect | Built web client directory. |

Console keys: **Y/N** approve or deny a pairing request · **P** new pairing QR · **D** list devices · **R** revoke all · **Q** quit (releases all buttons).

### UI work on the PC

1. `npm run dev -- --address 127.0.0.1 --dry-run` (note the token in the printed URL).
2. `npm run web:dev`, then open `http://localhost:5173/#pair=<token>` and press Y in the host console.
   Use the browser's device emulation with touch enabled. Vite proxies `/ws` to the host and rewrites
   the Origin header, which the host otherwise refuses.

## Connecting a real iPhone

1. Phone and PC on the **same Wi-Fi**. Guest networks and "client/AP isolation" block phone-to-PC traffic.
2. Windows network profile **Private** for that network: Settings › Network & internet › Wi-Fi ›
   *network* › Network profile type. The host detects a Public profile and warns at startup.
3. Windows Firewall: on first run, Windows asks whether to allow `Companion.Host`. Allow **Private
   networks only**. Or create a narrow rule yourself (admin PowerShell):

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
| Safari: "Safari can't open the page" / times out | Firewall (profile Public, or the prompt was dismissed), different Wi-Fi, client isolation, VPN policy |
| "This QR code can't be used" | Token already used or older than 5 minutes; press **P** for a new one |
| "Pair again" after restarting the host | Expected in M0: trust is in memory only |
| Host: "No private IPv4 address…" | PC not on a LAN; use `--address` |
| Host: "Could not listen on port" | Another host instance is running; use `--port` |
| Pointer feels too fast or jumpy | Tune Pointer speed/Acceleration on the phone; see "Enhance pointer precision" in the checklist |
| Clicks ignored in some windows | That window is elevated (admin) and UIPI blocks injection, or the secure desktop (UAC) is active |

## Tests

| Suite | What it covers |
|---|---|
| `tests/host/Companion.Core.Tests` (80) | Protocol contract fixtures, input dispatcher guarantees, pairing, device trust, rate limiting, LAN rules. Cross-platform. |
| `tests/host/Companion.Host.Tests` (29) | Real Kestrel on loopback with a recording input controller: pairing/auth flows, release on drop/idle/replace/revoke/shutdown, protocol violations, limits, Host/Origin guards, Win32 struct layout. |
| `src/web/src/*.test.ts` (66) | Protocol contract, gesture recognizer, connection state machine (fake socket and timers), pointer math, URL token handling. |
| `npm run smoke` | Black-box run of the built host: console pairing, input, release, re-auth, revoke, quit. |
| `npm run check:browser` | Real Chromium with touch emulation: pairing UI, taps/drags/two-finger gestures reach the host, release on page exit, screenshots. Not Safari. |

The real `SendInput` call is covered by an opt-in test (it needs an interactive desktop):
`$env:COMPANION_WIN32_INPUT_TESTS=1; node scripts/dotnet.mjs test --solution Companion.slnx`.

## Conventions

- Protocol changes start in `src/shared/protocol/fixtures/protocol-v1.json`; both test suites must pass.
- Never drop or reorder a button transition; every session-ending path must release held buttons.
- No logging of pointer trajectories or message contents; secrets are redacted from `ToString()`.
- C#: nullable enabled, warnings are errors, file-scoped namespaces. Web: strict TypeScript, oxlint.
