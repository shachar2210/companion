# Companion: notes for Claude Code

Phone-to-PC companion: a Windows host (C#/.NET 10) plus a phone web client (React/TS/Vite) talking over
one WebSocket. Spec: `docs/PRODUCT_SPEC_v0.1.md`. Current state and next steps: `docs/m0-report.md`.

## Commands (run from the repo root)

- `npm install`: once (npm workspaces; `src/web` is the only workspace).
- `npm test`: all tests (.NET via `scripts/dotnet.mjs`, then web typecheck + oxlint + vitest).
- `npm run smoke` / `npm run check:browser`: end-to-end checks of the real host (dry run, loopback).
- `npm run dev -- --dry-run --address 127.0.0.1`: run locally without moving the real mouse or binding the LAN.
- .NET CLI: `node scripts/dotnet.mjs <args>` (prefers the repo-local SDK in `.dotnet/`, sets `DOTNET_ROOT`).
  Tests use Microsoft.Testing.Platform: `node scripts/dotnet.mjs test --project tests/host/<Project>`.

## Invariants (do not break)

- Motion/scroll are lossy; button transitions are never dropped or reordered. The client flushes
  pending motion before a button; the host closes the session rather than drop a reliable message.
- Every session-ending path releases held buttons (`InputLease` disposal in `InputDispatcher`).
- Protocol changes start in `src/shared/protocol/fixtures/protocol-v1.json`; C# and TS contract tests must pass.
- No unauthenticated input; the first socket message is `pair.request` or `auth.request`.
- The dev transport is HTTP: no clipboard, file or other sensitive features until trusted HTTPS
  (`docs/https-trusted-origin.md`). Keep the `--insecure-dev-http` gate and the DEV labels.
- Never log pointer trajectories, message contents or secrets.

## Testing on this machine

- Don't run the host on the LAN address yourself: it triggers a Windows Firewall prompt and moves the
  user's real cursor. Use `--dry-run --address 127.0.0.1`.
- Real-iPhone results only come from the user; never claim device testing that didn't happen.
