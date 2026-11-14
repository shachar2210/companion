# Contributing

Thanks for looking. Companion is an early Alpha maintained by one person; small, focused changes with tests are
the easiest to review.

## Set up

- Windows 10/11, Node.js 22.12+, the .NET 10 SDK (or the repository-local SDK, see
  [docs/development.md](docs/development.md#prerequisites)).
- `npm install` once (npm workspaces; `src/web` is the only workspace).
- In PowerShell, use `npm.cmd` (the default execution policy blocks `npm.ps1`).

## Run and test

| Command | What |
|---|---|
| `npm run dev -- --dry-run --address 127.0.0.1` | The console host on loopback, printing input instead of moving your mouse |
| `node scripts/dotnet.mjs run --project src/host/Companion.Desktop -- --dry-run --address 127.0.0.1 --port 47620 --state-dir %TEMP%\companion-dev` | The Windows app, isolated from a real installation (it shows the first-run setup) |
| `npm test` | All tests: .NET, web (typecheck, oxlint, vitest), release scripts |
| `npm run smoke`, `npm run check:browser` | End-to-end checks of the real host (dry run, loopback) |
| `npm run package:release` | The portable release ZIP in `dist\release` (only from a committed working tree) |
| `npm run verify:release` | Extracts that ZIP into a clean folder and starts it with empty data and throwaway certificates |

**Test rules:**
- **Never touch the real system:** no real clipboard, no real input outside opt-in tests, no real registry Run
  key, no firewall changes, no real DNS updates or certificate requests (fakes cover dynv6 and Let's Encrypt).
- **UI tests never show a window.** `COMPANION_UI_SNAPSHOTS=<folder>` renders the pages to PNG, off-screen,
  for review.

## How the code is organized

- `src/host/Companion.Core`: protocol, input, pairing, trust. Pure and cross-platform; most logic and tests
  live here.
- `src/host/Companion.Windows`: Windows adapters (SendInput, clipboard, network profile, DPAPI).
- `src/host/Companion.Host`:
  - `HostRuntime`: the one host every front end uses;
  - the server and sessions;
  - `Https/`: ACME, dynv6, renewal;
  - the console front end.
- `src/host/Companion.Desktop`: the Windows app (tray, window, setup). Windows-specific UI stays here, so a
  future macOS app can reuse the host.
- `src/web`: the phone app (React, TypeScript, Vite).
- **Protocol changes** start in `src/shared/protocol/fixtures/protocol-v1.json`; both test suites check it.
- `docs`: guides and design documents for the project as it is now. `docs/reports` holds the milestone reports
  and plans, which are records of their date. A script test checks that links between documents still resolve.

**Invariants:** the project's invariants (security, input safety, what never gets logged) are listed in
`CLAUDE.md` and [docs/security.md](docs/security.md). A change that touches them needs a test that shows they
still hold.

## Style

- .NET: nullable on, warnings as errors, analyzers at latest.
- Web: TypeScript strict, oxlint.
- **Line endings:** files are CRLF in the working tree. Don't reformat files you didn't change.
- **Words:** user-facing text is short and plain, with no jargon on the main screens.
