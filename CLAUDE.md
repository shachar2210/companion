# Companion: notes for Claude Code

Phone-to-PC companion: a Windows host (C#/.NET 10) plus a phone web client (React/TS/Vite) talking over
one WebSocket. Spec: `docs/PRODUCT_SPEC_v0.1.md`. Current state and next steps: `docs/m0-report.md`, `docs/m0.5-report.md`, then `docs/m1.0a-report.md` (plan: `docs/m1-plan.md`).

## Commands (run from the repo root)

- In PowerShell the default execution policy blocks `npm.ps1`: use `npm.cmd` (or run from Bash).
- `npm install`: once (npm workspaces; `src/web` is the only workspace).
- `npm test`: all tests (.NET via `scripts/dotnet.mjs`, then web typecheck + oxlint + vitest).
- `npm run smoke` / `npm run check:browser`: end-to-end checks of the real host (dry run, loopback).
- `npm run dev -- --dry-run --address 127.0.0.1`: run locally without moving the real mouse or binding the LAN.
- `npm run dev -- --tls-cert <fullchain.pem> --tls-key <key.pem>`: HTTPS/WSS instead (`docs/s1-https.md`);
  `npm run check:browser -- --tls-cert … --tls-key …` runs the browser check over HTTPS.
- .NET CLI: `node scripts/dotnet.mjs <args>` (prefers the repo-local SDK in `.dotnet/`, sets `DOTNET_ROOT`).
  Tests use Microsoft.Testing.Platform: `node scripts/dotnet.mjs test --project tests/host/<Project>`.

## Invariants (do not break)

- Motion/scroll are lossy; button transitions are never dropped or reordered. The client flushes
  pending motion before a button; the host closes the session rather than drop a reliable message.
- Every session-ending path releases held buttons (`InputLease` disposal in `InputDispatcher`).
  Gesture drags end (and release) on pointercancel and lost capture; zoom never holds a key between
  messages (one atomic Ctrl+wheel `SendInput` batch).
- The owner confirmed the pointer feel on a real iPhone: don't change pointer math, defaults or the
  one-finger path without evidence (see `docs/diagnostics.md` for freeze investigation).
- Gesture drags start with `input.drag_start`, not a plain left down: right after a click, the host
  presses just outside Windows' double-click rectangle (`DragPressPlanner`: live settings, same monitor),
  or the drag would be a double click. See `docs/gestures.md`.
- Never write to the console from the input path synchronously; use `ConsoleUi` (queued output).
- Protocol changes start in `src/shared/protocol/fixtures/protocol-v1.json`; C# and TS contract tests must pass.
- No unauthenticated input; the first socket message is `pair.request` or `auth.request`.
- The dev transport is HTTP: no clipboard, file or other sensitive features over it, ever. Keep the
  transport gate (`--tls-cert`/`--tls-key` or `--insecure-dev-http`; never fall back silently) and the
  DEV · HTTP label. HTTPS mode exists (`docs/s1-https.md`).
- Feature gating (M1.0a): every client message type has a rule in `MessagePolicy` (budget, max bytes,
  feature) mirrored in the fixtures' `clientMessageTypes`. Sensitive types must declare a feature;
  `FeaturePolicy` grants features only to TLS sessions of devices paired over TLS on approved networks.
  Touchpad types stay ungated. Keep `session.ready.features` empty until a feature really exists.
- Trust: only devices paired over HTTPS are persisted (DPAPI, `--state-dir`); the dev transport never
  touches the store. A full registry refuses pairing; it never evicts a device.
- Approved networks: the LAN listener is gated by the Windows network ID (`LanAccessMonitor`), fail
  closed. Never change firewall rules, router settings or network profiles from code.
- Never commit certificates, private keys or DNS tokens. S1 material lives in
  `%LOCALAPPDATA%\Companion\S1` and WSL `~/companion-s1`.
- Never log pointer trajectories, message contents or secrets.

## Testing on this machine

- Don't run the host on the LAN address yourself: it triggers a Windows Firewall prompt and moves the
  user's real cursor. Use `--dry-run --address 127.0.0.1`, plus `--state-dir <temp dir>` with TLS, so
  test runs never write the owner's trusted devices (the smoke and browser checks do this).
- The opt-in real-Windows tests (`COMPANION_WIN32_INPUT_TESTS=1`) click on the user's desktop: run them
  only when the user asks.
- Real-iPhone results only come from the user; never claim device testing that didn't happen.
