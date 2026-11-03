# Control protocol v1

Phone ⇄ host messages over one WebSocket (`/ws` on the host's origin). The executable contract is
[`src/shared/protocol/fixtures/protocol-v1.json`](../src/shared/protocol/fixtures/protocol-v1.json):
the C# tests (`ProtocolContractTests`) and the TypeScript tests (`protocol.test.ts`,
`connection.test.ts`) both run against it. **To change the protocol, change the fixtures first**,
then make both sides pass.

## Framing and limits

- UTF-8 JSON text frames, one message per frame. Binary frames are rejected (close `1003`).
- Every message has `"v": 1` and a `"type"`. Unknown fields are ignored; unknown types are errors.
- **Size (M1.0a).** Before authentication the host reads at most **1024 bytes** per frame. An
  authenticated session may send frames up to **32 KB**, but every message must also fit its own
  type's limit (`clientMessageTypes` in the fixtures); today every type allows 1024 bytes, so
  nothing larger is accepted yet. Too big → close `1009`. At most 4 levels deep.
- Numbers must be finite. Pointer deltas: |dx|, |dy| ≤ 4096. Scroll deltas: |dx|, |dy| ≤ 12000.
- **Separate rate budgets** per connection (`budgets` in the fixtures). Each budget is its own
  token bucket, so no category can use up another's:

  | budget | messages | burst | per second | over budget |
  |---|---|---|---|---|
  | motion | `input.pointer.move`, `input.scroll`, `input.zoom` | 250 | 250 | **dropped** |
  | control | hello, `ping`, `input.button`, `input.drag_start`, `input.release_all` | 60 | 30 | session **closed** (`4008`) |
  | keyboard | reserved for M1.2 | 120 | 60 | session closed (`4008`) |
  | transfer | reserved for M1.1 | 16 | 4 | session closed (`4008`) |

  Closing instead of dropping keeps the reliable-message guarantee: closing releases every button.
- **Order of checks** for each message: parse and validate, then size for its type, then the
  feature it needs, then its budget.

## Session flow

```text
Pairing (new phone)                        Reconnect (paired phone)
phone                     host             phone                     host
  │ pair.request(token) ──▶ │                │ auth.request(id,secret) ▶ │
  │ ◀── pair.pending(code)  │ console: Y/N?  │ ◀────────── session.ready │
  │   (user compares codes) │                │ input… / ping ▶ ◀ pong    │
  │ ◀── pair.approved(id,secret)             │
  │ ◀── session.ready       │
  │ input… / ping ▶ ◀ pong  │
```

The first message on a connection **must** be `pair.request` or `auth.request` (within 10 s).
Input is accepted only after `session.ready`. Pings are allowed in any state after the first message.

## Client → host

| type | fields | delivery |
|---|---|---|
| `pair.request` | `token` (base64url, 16-64), `deviceName` (1-64 printable chars) | first message only |
| `auth.request` | `deviceId` (base64url, 16-64), `secret` (base64url, 32-128) | first message only |
| `ping` | `t`: client timestamp (ms, opaque to the host) | heartbeat |
| `input.pointer.move` | `seq`, `dx`, `dy`: pointer units | lossy |
| `input.scroll` | `seq`, `dx`, `dy`: wheel units, 120 = one notch; **+dy scrolls towards the end of the content, +dx to the right** | lossy |
| `input.zoom` | `seq`, `steps`: non-zero integer, \|steps\| ≤ 10; positive zooms in (from a pinch) | lossy |
| `input.button` | `seq`, `button`: `left`\|`right`\|`middle`, `state`: `down`\|`up` | reliable |
| `input.drag_start` | `seq`, `dx`, `dy`: direction of the drag's first motion (pointer units, \|dx\|, \|dy\| ≤ 4096). Presses left for a gesture drag; released by `input.button` left up | reliable |
| `input.release_all` | `seq` | reliable |

`deviceName` rejects control, format (bidi override, zero-width), separator, private-use and
unassigned characters, because it is shown in the PC's approval prompt.

## Host → client

| type | fields |
|---|---|
| `pair.pending` | `code`: six digits, also shown on the PC; `expiresInMs` |
| `pair.approved` | `deviceId`, `secret`: the device credential, sent exactly once |
| `session.ready` | `sessionId`, `hostName`, `heartbeatIntervalMs`, `idleTimeoutMs`; `secure`: true over TLS (HTTPS/WSS); `features`: the optional features the host granted (`keyboard`, `clipboard`), **always empty in M1.0a** |
| `pong` | `t`: echoed from the ping; host timing for [diagnostics](diagnostics.md): `receivedAt`, `sentAt` (host monotonic ms; only differences matter), `maxGapMs` (longest silence from this client), `maxStallMs` (longest host stall), `maxInputMs` (slowest SendInput call), all since the previous pong |

## Semantics

- **Sequence numbers.** Every input message carries `seq`, starting at 1 on each connection and
  strictly increasing (non-increasing → close `4000`). It detects duplicates and makes gaps visible;
  it is kept within JavaScript's safe-integer range.
- **Lossy vs reliable.** Motion and scroll describe *displacement* and can be merged or dropped
  under load. Button transitions are never dropped: if the host cannot accept one, it closes the
  session, which releases every button. The client sends any pending motion *before* a button
  message, so a click lands where the pointer is.
- **Drag start.** `input.drag_start` is a left press that knows it starts a drag. Right after a click
  at the same spot, the host places it just outside Windows' double-click rectangle, sideways to the
  direction, so it starts a drag instead of a double click ([gestures.md](gestures.md#how-instant-keeps-the-drag-from-becoming-a-double-click)).
  It is tracked and released like any press, and does nothing while left is already held.
- **Sub-unit precision.** Both sides keep fractional remainders: the client sends 0.01-precision
  deltas and keeps the rest; the host accumulates and injects whole units.
- **Heartbeat.** The client pings every `heartbeatIntervalMs` (2 s). The host closes a connection
  that sends nothing for `idleTimeoutMs` (7 s); the client treats ~5 s without any message as a dead
  link. Either way the host releases held buttons.
- **One controller.** A new authenticated session replaces the previous one (`4006`); the replaced
  client must not reconnect automatically, or two tabs or phones would keep taking control from each other.
- **Features (M1.0a).** The host grants a feature only when all three hold: the session runs over
  TLS, the device was paired over TLS, and the connection comes from this PC or from the LAN on an
  approved network. The development transport never gets one, not even on loopback. Each client
  message type declares the feature it needs (`clientMessageTypes`); every touchpad message needs
  none. A message that needs a feature the session lacks closes it with `4009`. No message type
  needs a feature yet; the first will come with M1.1.
- **Head-of-line blocking.** All messages share one TCP connection, so a large frame delays the ones
  behind it. The 32 KB frame cap and the transfer budget (at most ~128 KB/s sustained) bound that
  delay; M1.1's client will also send transfer parts only while its socket buffer is below 8 KB, as
  it already does for motion.

## Close codes

| code | meaning | client behavior |
|---|---|---|
| 1001 | host shutting down; LAN access closed because the PC's network changed; or trust suspended because a revocation couldn't be saved | reconnect with backoff (keep the credential) |
| 1003 / 1009 | binary frame / message too big | (client bug) |
| 4000 | protocol error | stop; offer "Try again" |
| 4001 | unsupported protocol version | stop; offer "Reload" |
| 4002 | unknown/expired device credential | forget credential; ask to pair |
| 4003 | pairing token invalid, expired or used | ask to scan a new QR (or authenticate if already paired) |
| 4004 | pairing denied/cancelled on the PC | ask to pair again |
| 4005 | pairing not approved in time | ask to pair again |
| 4006 | another session took control | stop; offer "Take control" |
| 4007 | access revoked on the PC | forget credential; ask to pair |
| 4008 | rate limited | reconnect with backoff |
| 4009 | feature not available on this connection | stop; offer "Reconnect" |
| other / abnormal (1006) | network loss | reconnect with backoff (250 ms → 5 s, jittered) |

## Versioning

`v` is bumped for any change an old peer could misinterpret. Because the host serves the web
client (and `index.html` is `no-store`), the two normally match; a mismatch means a stale page,
and the client shows "Update needed" instead of guessing.

Additive changes stay in v1 while host and client ship together: new fields (receivers ignore
unknown fields) and new client message types, because a page always comes from a host at least as new
as itself, and a stale page only sends types its host already knows. M0.5 added `input.zoom`,
`input.drag_start` and the pong timing fields this way; M1.0a added `secure`, `features`, `4009` and
the per-type limits. A bump becomes necessary once clients can be newer than hosts (e.g. a
separately hosted client, see [https-trusted-origin.md](https-trusted-origin.md)).
