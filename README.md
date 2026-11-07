# Companion

Turn your iPhone into a touchpad and keyboard for your Windows PC, over your own Wi-Fi. No phone app to install,
no cloud service in between: the iPhone opens Companion in Safari (or from its Home Screen), and talks straight
to the PC on your home network.

> **Status: early Alpha (0.1.0-alpha.2, private testing).** It works day to day on the developer's PC and iPhone.
> The first-run setup for a brand-new PC, including the first real certificate for a new dynv6 account, is built
> and tested with simulated services, but not yet verified on a fresh Windows installation. Expect rough edges;
> see [known limits](#known-limits) and the [release notes](docs/release-notes.md).

| | |
|---|---|
| ![Overview](docs/images/desktop-overview.png) | ![Pairing](docs/images/desktop-pair.png) |
| ![Setup: secure connection](docs/images/desktop-setup-secure.png) | ![Devices](docs/images/desktop-devices.png) |

*The Windows app (sample data). iPhone screenshots: to be added.*

## What it does

- **Touchpad:** move, tap to click, double-tap, tap-and-drag, two-finger right-click and scroll, pinch to zoom,
  drag lock.
- **Keyboard:** the iPhone's own keyboard types on the PC (any language, emoji). A compact … palette adds keys
  (Esc, Tab, arrows, F-keys), shortcuts, and Ctrl, Alt, Shift or Win for the next key.
- **Text transfer, both ways:** "Get from PC" and "Copy to PC", "Paste on PC" and "Type on PC". Only when you
  tap: there is no clipboard watching.
- **The app in front:** the phone shows actions for VS Code, Chrome or Ableton Live when that app is in
  front on the PC, and you can customize them.
- **Windows app:** it lives in the notification area. It has a first-run setup, pairing with a QR code, trusted
  devices, Start with Windows (off unless you turn it on), and an activity log.

## Quick start (Windows users)

1. Download `Companion-<version>-win-x64.zip` from the release page. Right-click it › Properties › **Unblock**,
   then extract it, for example to `%LOCALAPPDATA%\Programs\Companion`.
2. Run `Companion.exe`. The Alpha isn't code-signed yet, so Windows SmartScreen may warn: choose **More info ›
   Run anyway**, but only for a file from the official release page. Compare its SHA-256 if you can.
3. Follow the setup. It takes about 10 minutes:
   - allow your home network;
   - create a free [dynv6](https://dynv6.com) account and paste a token. Companion then gets a free Let's
     Encrypt certificate and renews it by itself;
   - when Windows Firewall asks, choose **Allow** (private networks);
   - scan the code with your iPhone's Camera and approve the phone on the PC.

Details, and what to do when something doesn't work: [docs/getting-started.md](docs/getting-started.md).

## Security and privacy

- **On your LAN only.** The PC listens only on its private LAN address and loopback, never on public or VPN
  adapters. It accepts LAN connections only on networks you allowed, recognized by Windows' network ID.
  Nothing is relayed through the internet, and there is no port forwarding.
- **HTTPS, always.** Without a valid certificate the app doesn't start. It never falls back to unencrypted
  HTTP. The development transport exists only for developers, behind an explicit flag.
- **You approve every phone** on the PC, after comparing a code. Phones keep a revocable credential. At most 4
  phones are trusted, and a phone unused for 90 days stops being trusted.
- **Secrets stay encrypted for your Windows account** (DPAPI): trusted devices, the certificate key, the
  dynv6 token. They never appear in logs, and neither does anything you type or transfer.
- **The internet is used only for** DNS, the dynv6 API and Let's Encrypt. There is no telemetry and no
  update checks.

More: [SECURITY.md](SECURITY.md) · [the HTTPS design and its limits](docs/https-setup.md) · [threat model](docs/security.md).

## Known limits

- **A free dynv6 account is needed** for the secure address. dynv6 may delete accounts it considers
  inactive. Some routers block names that point into your home network (DNS rebinding protection);
  Companion detects it, but you fix it on the router. See [getting-started](docs/getting-started.md#troubleshooting).
- **Windows only** for now, and the iPhone in Safari (other phones aren't tested).
- **Not code-signed:** SmartScreen warns on first run. There's no installer or auto-update; to update,
  replace the folder.
- **Not yet verified on a fresh PC:** the first real certificate for a brand-new dynv6 account. The first
  testers decide ([Alpha tester checklist](docs/release/ALPHA-TEST-CHECKLIST.txt)).
- **Alpha:** see the [release notes](docs/release-notes.md) for what has been verified on real devices.

## For developers

Prerequisites: Node.js 22.12+, and the .NET 10 SDK ([details](docs/development.md#prerequisites)). In PowerShell,
use `npm.cmd` (the default execution policy blocks `npm.ps1`).

```powershell
npm install
npm run dev -- --dry-run --address 127.0.0.1    # console host, prints input instead of moving the mouse
npm test                                       # .NET + web + script tests
npm run package:release                        # the portable release ZIP in dist\release
```

| Command | |
|---|---|
| `npm run dev [-- options]` | Build the web client and run the console host ([options](docs/development.md#host-options)) |
| `npm test` | .NET unit and integration tests; web typecheck, lint and unit tests; release-script tests |
| `npm run smoke` | End-to-end test of the real host process (dry run, loopback only) |
| `npm run check:browser` | Real UI in headless Chrome/Edge with touch emulation (dry run) |
| `npm run web:dev` | Vite dev server for UI work on the PC |
| `npm run publish:desktop` | The desktop app for this PC: `dist\companion\Companion.exe` ([desktop.md](docs/desktop.md)) |
| `npm run package:release` | The release ZIP and its SHA-256: `dist\release\` ([release checklist](docs/release-checklist.md)) |
| `npm run measure:idle` | Checks a built app and measures idle CPU and memory |

See [CONTRIBUTING.md](CONTRIBUTING.md) for how the project is organized and tested.

```text
docs/                    guides, design notes, protocol, security, milestone reports, test checklists
src/host/
  Companion.Core/        protocol, input dispatcher, pairing, trust, rate limits (pure, cross-platform)
  Companion.Windows/     SendInput, clipboard, network profile, firewall probe, DPAPI storage
  Companion.Host/        Kestrel server, WebSocket sessions, HostRuntime, HTTPS (ACME), console host
  Companion.Desktop/     Companion.exe: the Windows app (tray, window, setup) over the same HostRuntime
src/web/                 React + TypeScript + Vite phone client
src/shared/protocol/     protocol contract fixtures used by both test suites
tests/host/              xUnit test projects
scripts/                 dev, smoke, browser-check, publish and release scripts (Node)
```

## Documentation

- [Getting started on Windows](docs/getting-started.md) · [Release notes](docs/release-notes.md) · [Alpha tester checklist](docs/release/ALPHA-TEST-CHECKLIST.txt) · [The desktop app](docs/desktop.md) · [HTTPS setup design](docs/https-setup.md)
- [Product spec](docs/PRODUCT_SPEC_v0.1.md) · [Architecture](docs/architecture.md) · [Protocol v1](docs/protocol.md) · [Gestures](docs/gestures.md)
- [Security model](docs/security.md) · [Connection troubleshooting](docs/connection-troubleshooting.md)
- [Development guide](docs/development.md) · [iPhone test checklist](docs/iphone-safari-test-checklist.md) · [Release checklist](docs/release-checklist.md)
- Milestone reports: [M0](docs/m0-report.md) … [M1.6](docs/m1.6-report.md), [M1.7](docs/m1.7-report.md)

## License

Not chosen yet: the project's license must be decided before the first public release (see the
[release checklist](docs/release-checklist.md)). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
