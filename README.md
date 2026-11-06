# Companion

Turn a phone into a touchpad and control surface for a Windows PC over the local network: open it
in Safari from a QR code, with no phone app and no account.

> **Status: Milestone 0 (feasibility spike).** Mouse input from the phone works end to end. The
> transport is **unencrypted HTTP on the LAN, for development only**: the host refuses to start without
> `--insecure-dev-http`. No clipboard or file features exist. See [security](docs/security.md) and the
> [M0 report](docs/m0-report.md) for what has and hasn't been verified.

## What M0 does

- **Windows host** (console app): serves the phone UI and pairs phones via QR code plus approval on the PC
  (matching 6-digit code). It injects relative mouse motion, left/right/middle buttons and scrolling with `SendInput`.
- **Phone client** (React, Safari first):
  - A large touchpad: move, tap to click (instantly by default), double-tap to double-click, tap-then-drag,
    two-finger tap to right-click, two-finger scroll, pinch to zoom, and an optional one-finger scroll strip
    along the left or right edge.
  - Left and Right buttons, plus drag lock.
  - Sensitivity settings, a connection and latency indicator, and optional freeze diagnostics.
  - Automatic reconnection.
- **Reliability:** one controller at a time. Motion is batched and dropped under load, while button presses
  are never dropped. Held buttons are released on disconnect, heartbeat loss, page hide, takeover,
  revocation and shutdown.

## Quick start (Windows)

Prerequisites: Node.js 22.12+, .NET 10 SDK ([details](docs/development.md#prerequisites)).

```powershell
npm install
npm run dev              # or: npm run dev -- --dry-run   (prints input instead of moving the mouse)
```

PowerShell says "running scripts is disabled"? Use `npm.cmd run dev`, or see
[execution policy](docs/development.md#prerequisites).

**Everyday use (M1.6):** `npm run publish:desktop` builds `dist\companion\Companion.exe`, a
notification-area app with the same host and no console: pairing, devices and Start with Windows are in its
window ([desktop.md](docs/desktop.md)).

Scan the QR code in the console with the iPhone camera, check that the codes match, then press **Y** on the PC.
If the phone can't connect, check that both are on the same Wi-Fi, that the network profile is
**Private**, and the [firewall setup](docs/development.md#connecting-a-real-iphone).

| Command | |
|---|---|
| `npm run dev [-- options]` | Build the web client and run the host ([options](docs/development.md#host-options)) |
| `npm test` | .NET unit and integration tests; web typecheck, lint and unit tests |
| `npm run smoke` | End-to-end test of the real host process (dry run, loopback only) |
| `npm run check:browser` | Real UI in headless Chrome/Edge with touch emulation (dry run) |
| `npm run web:dev` | Vite dev server for UI work on the PC |
| `npm run publish:desktop` | The portable desktop app: `dist\companion\Companion.exe` ([desktop.md](docs/desktop.md)) |
| `npm run measure:idle` | Checks the published app and measures idle CPU and memory |

## Repository layout

```text
docs/                    spec, architecture, protocol, security, HTTPS options, dev guide, checklist, M0 report
src/host/
  Companion.Core/        protocol, input dispatcher, pairing, trust, rate limits (pure, cross-platform)
  Companion.Windows/     SendInput adapter, network profile probe
  Companion.Host/        Kestrel server, WebSocket sessions, HostRuntime, console UI (serves src/web's build)
  Companion.Desktop/     Companion.exe: notification-area app over the same HostRuntime (M1.6)
src/web/                 React + TypeScript + Vite phone client
src/shared/protocol/     protocol contract fixtures used by both test suites
tests/host/              xUnit test projects
scripts/                 dev, smoke and browser-check runners (Node)
```

## Documentation

- [Product spec v0.1](docs/PRODUCT_SPEC_v0.1.md)
- [Architecture and risks](docs/architecture.md)
- [Touchpad gestures](docs/gestures.md)
- [Latency indicator and diagnostics](docs/diagnostics.md)
- [Protocol v1](docs/protocol.md)
- [Security (M0)](docs/security.md)
- [Trusted HTTPS options](docs/https-trusted-origin.md)
- [Development guide](docs/development.md)
- [iPhone Safari test checklist](docs/iphone-safari-test-checklist.md)
- [M0 report](docs/m0-report.md) · [M0.5 report](docs/m0.5-report.md)
