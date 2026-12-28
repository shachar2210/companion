# Control protocol v1

Phone ⇄ host messages over one WebSocket (`/ws` on the host's origin). The executable contract is
[`src/shared/protocol/fixtures/protocol-v1.json`](../src/shared/protocol/fixtures/protocol-v1.json):
the C# tests (`ProtocolContractTests`) and the TypeScript tests (`protocol.test.ts`,
`connection.test.ts`) both run against it. **To change the protocol, change the fixtures first**,
then make both sides pass.

## Framing and limits

- UTF-8 JSON text frames, one message per frame. Binary frames are rejected (close `1003`), with one exception since
  M2.3: the parts of a photo the PC accepted ([Photos](#photos-m23)).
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
  | transfer | `transfer.text`, `transfer.ack`, `transfer.cancel`, `clipboard.get` | 256 | 128 | session closed (`4008`) |
  | screen | Screen Preview's requests (M2.1, M2.2) | 20 | 8 | session closed (`4008`) |
  | live | `live.ack` (M2.2) | 90 | 60 | session closed (`4008`) |
  | photo | `photo.offer`, `photo.cancel`, `photo.end` (M2.3); a photo's binary parts draw nothing | 64 | 32 | session closed (`4008`) |
  | file | `file.accept`, `file.decline`, `file.ack` (M2.4), `file.hold` (M2.6) | 256 | 256 | session closed (`4008`) |

  M2.4's `push.subscribe`, `push.unsubscribe` and `push.test` draw from **control** (at most a few per session).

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
| `pair.request` | Exactly one of `token` (base64url, 16-64, from the QR code) or `code` (8 ASCII digits typed from the PC screen); `deviceName` (1-64 printable chars); `replaces` (optional): `{deviceId, secret}` of this client's earlier credential | first message only |
| `auth.request` | `deviceId` (base64url, 16-64), `secret` (base64url, 32-128) | first message only |
| `ping` | `t`: client timestamp (ms, opaque to the host) | heartbeat |
| `input.pointer.move` | `seq`, `dx`, `dy`: pointer units | lossy |
| `input.scroll` | `seq`, `dx`, `dy`: wheel units, 120 = one notch; **+dy scrolls towards the end of the content, +dx to the right** | lossy |
| `input.zoom` | `seq`, `steps`: non-zero integer, \|steps\| ≤ 10; positive zooms in (from a pinch) | lossy |
| `input.button` | `seq`, `button`: `left`\|`right`\|`middle`, `state`: `down`\|`up` | reliable |
| `input.drag_start` | `seq`, `dx`, `dy`: direction of the drag's first motion (pointer units, \|dx\|, \|dy\| ≤ 4096). Presses left for a gesture drag; released by `input.button` left up | reliable |
| `input.release_all` | `seq`: releases every held button and held modifier | reliable |
| `input.text` | `seq`, `ctx` (1 to 2³¹−1): the phone's edit context (below); `back` (0-64, optional, default 0): Backspaces first; `text` (0-256 UTF-16 units, well-formed, no control characters except LF and TAB; empty only with `back` > 0) | reliable; keyboard; needs `keyboard` |
| `input.key` | `seq`, `key`: a key name (below), `mods` (optional): distinct `ctrl`\|`alt`\|`shift`\|`win`, `repeat` (1-32, optional, default 1) | reliable; keyboard; needs `keyboard` |
| `input.key_hold` | `seq`, `key`: `ctrl`\|`alt`\|`shift`\|`win`, `state`: `down`\|`up` | reliable; keyboard; needs `keyboard` |
| `action.run` | `seq`, `action`: `{"kind":"keys","chords":[[mod…, key?], …]}` (1-4 chords); `app` (optional, M1.5): `vscode`\|`chrome`\|`ableton`, pressed only while that app is in front | reliable; keyboard; needs `keyboard` (and `context` with `app`) |
| `transfer.text` | `id` (1-32 of `[A-Za-z0-9_-]`, unique per session), `deliver`: `clipboard`\|`paste`\|`type`\|`lab`, `part`, `parts` (1-128), `text`: one part (no NUL, well-formed, ≤ 16 KB) | transfer; needs `clipboard` |
| `transfer.ack` | `id`, `part`: the phone received this part of the PC clipboard | transfer; needs `clipboard` |
| `transfer.cancel` | `id`: abandon a transfer in either direction | transfer; needs `clipboard` |
| `clipboard.get` | `id`: send me the PC clipboard's text (only ever on a tap) | transfer; needs `clipboard` |
| `screen.open` | M2.1: Screen Preview opened; the PC shows this phone as viewing (while the owner allows it) | screen; needs `screen` |
| `screen.capture` | M2.1: `id` (1 to 2³¹−1, the phone's counter), `display` (0-15, optional, default 0), `quality` (optional): `preview` (default; Auto Refresh: ≤ 1920 px, JPEG 80) or `full` (asked for by the owner: native up to 3840 px, JPEG 90): one picture, only while open | screen; needs `screen` |
| `screen.close` | M2.1: Screen Preview closed; a picture on its way is stopped | screen; needs `screen` |
| `screen.point` | M2.1/M2.2: `id` (the phone's counter); exactly one of `frame` (a `screen.frame` id this session received whole) and `live` (a `live.frame` seq); `x`, `y` (fractions of the picture, each 0 up to, not including, 1); `action`: `move` (default: the pointer there), `click` (the pointer there and a left click, checked against the window under it) or `double` (M2.2: the same, double-clicking at that one pixel) | screen; needs `screen` |
| `live.start` | M2.2: `display` (optional, default 0), `quality` (`720p` default, `1080p`): start or change Live video | screen; needs `screen` |
| `live.stop` | M2.2: stop Live video | screen; needs `screen` |
| `live.ack` | M2.2: `seq`: every live frame up to it is decoded (flow control) | live (90 burst, 60/s); needs `screen` |
| `live.key` | M2.2: a key frame, please | screen; needs `screen` |
| `photo.offer` | M2.3: `id` (1 to 2³¹−1, the phone's counter, strictly increasing in a session), `batch` (the owner's send, 1 to 2³¹−1), `bytes` (1 to 8 GiB since M2.4; a photo over 64 MiB is answered `too_large` once its first bytes show it is one); `resume` (M2.4, optional): the key of an upload a lost connection interrupted. Nothing else: no name, no type | photo; needs `photos` |
| `photo.cancel` | M2.3: `id`: stop the photo arriving (nothing partial is kept) | photo; needs `photos` |
| `photo.end` | M2.3: `batch`: the owner's send is over; the PC shows what it saved | photo; needs `photos` |
| *(binary)* | M2.3: a part of the accepted photo: 1 to 32 768 bytes, in order, never more than 8 unacknowledged | needs `photos` and an accepted photo |
| `file.accept` | M2.4: `id` (the PC's item), `from`: bytes this phone already holds of it (0 for all) | file; needs `files` |
| `file.decline` | M2.4: `id`, `error`: `too_large`, `no_room`, `dismissed` or `failed` | file; needs `files` |
| `file.ack` | M2.4: `id`, `offset`: bytes this phone now holds (one per whole chunk) | file; needs `files` |
| `file.hold` | M2.6: `hold` (true or false): while true, offer nothing new (Companion is connected in the background) | file; needs `files` |
| `push.subscribe` | M2.4: `endpoint` (an https URL, ≤ 1024 characters), `p256dh` (a P-256 point, base64url), `auth` (16 bytes, base64url): this device's Web Push subscription | control (≤ 2 KB); needs `notifications` |
| `push.unsubscribe` | M2.4: forget this device's subscription | control; needs `notifications` |
| `push.test` | M2.4: one notification in a few seconds (at most every 30 s) | control; needs `notifications` |
| `buttons.run` | M2.5: `id` (8 base64url characters, one of the owner's buttons), `req` (1 to 2³¹−1, the phone's number for the press) | buttons (20 burst, 5/s); needs `buttons` |
| `media.get` | M2.5: what plays and the volume, please (only while the Media page is open, about once a second, or the Lock Screen controls run, less often: M2.6) | media (30 burst, 12/s); needs `media` |
| `media.control` | M2.5: `action`: `play`, `pause`, `toggle`, `next`, `previous` or `seek` (with `positionMs`, 0 to a day; no other action carries it) | media; needs `media` |
| `media.volume` | M2.5: `level` (0-100, an integer), `muted` (true or false), or both | media; needs `media` |
| `power.run` | M2.5: `action`: `lock`, `screen_off`, `sleep`, `hibernate`, `restart` or `shutdown` | power (6 burst, 1/s); needs `power` |
| `power.cancel` | M2.5: stop the restart or shutdown counting down | power; needs `power` |

`deviceName` rejects control, format (bidi override, zero-width), separator, private-use and
unassigned characters, because it is shown in the PC's approval prompt.

## Host → client

| type | fields |
|---|---|
| `pair.pending` | `code`: six digits, also shown on the PC; `expiresInMs` |
| `pair.approved` | `deviceId`, `secret`: the device credential, sent exactly once |
| `session.ready` | `sessionId`, `hostName`, `heartbeatIntervalMs`, `idleTimeoutMs`; `secure`: true over TLS (HTTPS/WSS); `features`: the optional features the host granted: `clipboard` (M1.1), `keyboard` (M1.2), `context` (M1.5, on hosts that can tell the app in front), `screen` (M2.1, on hosts that can capture the screen), `photos` (M2.3, on hosts that keep received photos; videos too since M2.4), `files` (M2.4, on hosts with a place to send from), `notifications` (M2.4, on hosts that can send Web Push), `buttons`, `media` and `power` (M2.5, on hosts that have them) over HTTPS, empty over the development transport |
| `pong` | `t`: echoed from the ping; host timing for [diagnostics](diagnostics.md): `receivedAt`, `sentAt` (host monotonic ms; only differences matter), `maxGapMs` (longest silence from this client), `maxStallMs` (longest host stall), `maxInputMs` (slowest SendInput call), all since the previous pong |
| `transfer.text` | `id` (of the `clipboard.get`), `source`: `clipboard`, `part`, `parts`, `text` |
| `transfer.ack` | `id`, `part`: the host received this part from the phone |
| `transfer.result` | `id`, `ok`; `error`: a code (below); `warning`: on a successful Paste in PC app, why Ctrl+V was not pressed; `bytes`: the refused size for `too_large` |
| `input.ack` | `seq` of keyboard input the PC applied |
| `input.refused` | `seq` of keyboard input the PC did not apply; `error`: `modifier_held`, `elevated_target`, `no_target`, `input_failed`, `context_changed` or `wrong_app` (M1.5). Never the text or key |
| `context.app` | M1.5, with `context` only: `app`: `vscode`\|`chrome`\|`ableton` or null (no known app in front); `version`: Ableton Live's major version, when its program name says it |
| `screen.state` | M2.1, after `screen.open` and when the owner's switch changes: `enabled`; `displays`: `{width, height, primary}` in physical pixels, primary first (empty while off) |
| `screen.frame` | M2.1: `id`, `display` (the one captured), `width`, `height`, `format`: `jpeg`, `bytes` (≤ 4 MiB), `parts` (= ⌈bytes / 32768⌉), `displays`; exactly `parts` **binary** messages follow, in order |
| `screen.refused` | M2.1: `id`; `error`: `disabled`, `not_open`, `busy`, `locked`, `no_display`, `too_large`, `failed` or `stopped` |
| `screen.pointed` | M2.1: `id` of the `screen.point`: the pointer is there (nothing clicked) |
| `screen.point_refused` | M2.1: `id`; `error`: `disabled`, `not_open`, `stale` (unknown picture, older than 5 s to point or 3 s to click, or a live frame the desktop changed after more than 1.5 s ago), `display_changed`, `locked`, `button_held`, `changed` (M2.2, clicks: another window under the point now) or `failed` |
| `live.state` | M2.2: `state` (`running`, `paused`, `stopped`), `display`, `width`, `height`, `quality`, `reason` (when paused or stopped: `stopped`, `disabled`, `unavailable`, `locked`, `failed`, `busy`), `encoder` (diagnostics) |
| `live.frame` | M2.2: `seq`, `key`, `bytes`, `parts`; exactly `parts` **binary** messages follow, one H.264 access unit (Annex B, Constrained Baseline); a still picture's parts never come between |
| `live.stats` | M2.2, every 2 s while frames flow: `fps`, `kbps`, `captureMs`, `encodeMs`, `rttMs`, `skipped` |
| `photo.state` | M2.3, with `photos` only: `enabled`: whether the owner lets the PC take photos now; once after `session.ready`, then whenever it changes. M2.4: `videos: true` from a PC that takes videos (a phone offers none to a PC without it) |
| `photo.accept` | M2.3: `id`: send that photo's parts now. M2.4: `key` (22 base64url characters) resumes this upload in a later session; `from` (absent = 0): the PC already has that many bytes, go on from there |
| `photo.ack` | M2.3: `id`, `part`: that part arrived, counted from the start of the file (offset / 32 768), also when resumed |
| `photo.result` | M2.3: `id`, `ok`; `format` (on success: `jpeg`, `png`, `heic`, `gif`, `webp`, and since M2.4 `mov` or `mp4`: what its bytes are) or `error`: `busy`, `duplicate`, `disabled`, `too_large`, `not_image`, `no_space`, `write_failed`, `cancelled`, `timeout`. Never a name or path |
| `photo.done` | M2.3: `batch`, `saved` (photos of it the PC saved), `shown`: `opened` (the one photo opened in its app), `folder` (their folder opened, them selected) or `none` |
| `file.offer` | M2.4, with `files` only: `id` (the PC's number for the item, the same when offered again), `name` (its name, ≤ 128 characters, never a path, a control or a bidi character), `kind` (`photo`, `video`, `file`; anything else reads as `file`), `mime` (from its extension), `bytes` (≤ 256 MiB) |
| `file.data` | M2.4: `id`, `offset`, `bytes` (≤ 256 KB), `parts` (= ⌈bytes / 32768⌉); exactly `parts` **binary** messages follow, in order; no other binary sequence comes between |
| `file.cancel` | M2.4: `id`, `error`: `cancelled` (on the PC), `unreadable` or `changed` (the file isn't what the owner chose any more) |
| `buttons.state` | M2.5, with `buttons` only, after `session.ready` and on every change: `buttons` (≤ 24, the owner's order), each `{id, label, kind, color, icon?, image?, hint?}`: `kind` `app`\|`folder`\|`website`\|`text`\|`keys`, `color` one of nine, `icon` an id from `src/shared/buttons/icons-v1.json` (the fixtures' `iconDefaults` when absent), `image` instead of it an app's own icon (PNG, base64, ≤ 16 384 characters), `hint` the shortcut for `keys` (Win+Alt+K). Never a path, address, text or keys |
| `buttons.result` | M2.5: `req`, `id`, `ok`; `error`: `unknown`, `missing`, `failed`, `busy`, or the keyboard's `modifier_held`, `elevated_target`, `no_target`, `input_failed` |
| `media.state` | M2.5, the answer to every media message: `session` (null: nothing plays; else `{title, artist?, album?, status, positionMs?, durationMs?, canPlay, canPause, canNext, canPrevious, canSeek, art?}`), `volume` (null, or `{level, muted}`), `error` (`disabled`: the owner's switch is off; `unavailable`) |
| `media.art` | M2.5: `id`, `mime` (`image/jpeg`), `data` (base64, ≤ 300 px on the longer side): once per session, before the first state that names it |
| `power.state` | M2.5, with `power` only, after `session.ready` and on every change: `enabled` (the owner's switch), `actions` (what this PC offers now), `pending` (`{action: restart\|shutdown, remainingMs}` while Windows counts down) |
| `power.result` | M2.5: `action` (asked, or `cancel`), `ok`; `error`: `disabled`, `unsupported`, `failed` or `not_pending` |
| `push.state` | M2.4, with `notifications` only: `key` (the PC's VAPID public key, 87 base64url characters), `subscribed` (the PC holds this device's subscription), `error` (`unsupported_service` or `failed`, after a `push.subscribe` it refused); after `session.ready` and after every subscribe or unsubscribe |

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
  none. A message that needs a feature the session lacks closes it with `4009`. Since M1.1 every
  transfer message needs `clipboard`; since M1.2 every keyboard message needs `keyboard` (below); since M2.3 every
  photo message needs `photos`.
- **Head-of-line blocking.** All messages share one TCP connection, so a large frame delays the ones
  behind it. Transfers are therefore stop-and-wait in both directions (below): at most one part of
  about 16 KB is ever queued ahead of pointer input or a pong.

## Pairing inside the app (M1.3)

A Home Screen web app has its own storage, so it pairs by itself, without Safari.
- **Two ways, one ticket.** The PC shows one single-use ticket at a time (at startup and on P), valid
  for 5 minutes, in two forms:
  - a QR code (`https://<this PC>:<port>/#pair=<token>`, 128 random bits);
  - an 8-digit code to type.

  `pair.request` carries one of them, and redeeming either uses up both. The PC user still approves
  every request with Y, after comparing the 6-digit confirmation code. Limits are in the fixtures'
  `pairing` section.
- **Guessing.** A wrong code closes with `4003`, like a stale QR code. After 5 wrong codes the ticket is
  withdrawn until the PC shows a new one, whoever sent them. That allows at most 5 guesses out of 10⁸
  per ticket, and the approval on the PC still stands after that. Wrong QR tokens don't count: an old
  QR code isn't an attack.
- **The QR code inside the app.** The app's own camera view decodes the code on the phone. It accepts
  only a link to its own origin: the same scheme, host and port, the root path, no query, and a
  well-formed token. Only the PC knows whether the token is still valid.
- **Pairing again replaces.** `replaces` proves the client's current credential. The host checks it
  against the stored hash without counting it as a use. On approval it swaps the two records in one
  step, so a client that pairs again leaves no orphaned record.
  - A proof that doesn't verify is ignored and never reported.
  - A denied or abandoned request leaves the old record untouched.
  - The new device gets a new id, so nobody takes over an identity.
- **Client rules:**
  - A client that opens a QR link while holding a credential signs in first. It pairs only if the
    PC refuses that credential (`4002`), so scanning again with the iPhone camera no longer adds a
    record.
  - A client forgets a credential only when the PC refuses that same device. A newer credential,
    saved by another page of the same app, survives.

## Why a pairing failed, and revoked credentials (M1.4)

- **Refusal reasons.** A `4003` close carries the reason in its close frame: a name from the fixtures'
  `pairing.refusals`, then `: ` and words for logs (`expired: the pairing code has expired`). The client
  reads the name before the first `:`; an older host's reason (only words) reads as no reason.

  | Name | When |
  |---|---|
  | `no_code` | No code is showing on the PC: none since the host started, or the PC withdrew it (full list) |
  | `expired` | The current code's 5 minutes are over (even if the code itself is right) |
  | `used` | The last code was already redeemed (approved, denied or abandoned) |
  | `replaced` | A QR token that isn't the current one: an older QR code, after P showed a new one |
  | `wrong_code` | A typed code that doesn't match; it counts against the ticket |
  | `withdrawn` | Too many wrong codes withdrew the ticket (the fifth wrong code already says so) |

  None carries a token or code. They tell a client whether a code is showing on the PC, which anyone
  on the LAN can find out by trying one; the limits, single use and approval on the PC are unchanged.
- **Revoked, not unknown.** The host remembers the id and secret hash of up to 32 devices revoked since
  it started, in memory only. A client that presents one of those credentials (the exact secret) gets
  `4007` instead of `4002`, so an app that was in the background when the PC revoked it shows
  "Access revoked". After a restart it gets `4002` again. Either way the credential is refused.
- **The client never retries a used code.** A pairing the user started (scanned in the app, or typed)
  always ends with an answer: approved, refused (with the reason), declined, timed out,
  `pairing_unreachable` (no connection opened, so the code wasn't sent and still works), or
  `pairing_interrupted` (the connection dropped after the code went out, or the app was hidden
  meanwhile: it may be used up). It doesn't fall back to signing in with an older credential behind the
  user's back.
- **Connect timeout.** A connection that hasn't opened after 8 s counts as failed, so no state can sit
  on "Connecting" for the minute or more a WebSocket can take to give up.

## Text transfer (M1.1)

Explicit, user-initiated text transfer both ways. Nothing is sent automatically and nothing is kept
beyond the PC clipboard itself. Limits are in the fixtures' `transfers` section.

```text
 phone → PC (Copy to PC, Paste in PC app, Type it)        PC → phone (Get PC clipboard)
 transfer.text {id, deliver, part 0, parts n} ──▶         clipboard.get {id} ──▶
           ◀── transfer.ack {id, part 0}                            (reads the clipboard, privacy check)
 transfer.text {part 1} ──▶                                         ◀── transfer.text {id, part 0, parts n}
           ◀── transfer.ack {part 1}                     transfer.ack {id, part 0} ──▶
   …                                                                ◀── transfer.text {id, part 1}
           ◀── transfer.ack {last part}                    …
   (PC delivers: clipboard, Ctrl+V or typing)            transfer.ack {id, last part} ──▶
           ◀── transfer.result {id, ok, warning?}         (or, instead of any part: transfer.result {id, ok: false, error})
```

- **Splitting.** The sender splits text so that each part's JSON-escaped text (escaped exactly as
  `JSON.stringify` does: `"` `\` and C0 controls; everything else raw UTF-8) is at most 16 KB. Both sides
  use the same rule; parts never split an emoji. A whole transfer is at most 256 KB of UTF-8 (2,000
  UTF-16 units for Type it) and at most 128 parts.
- **Flow control.** Stop-and-wait: the next part goes out only after the previous one was
  acknowledged. The phone also waits while its socket buffer holds more than 8 KB, as it does for
  motion. So a large transfer never queues more than one part ahead of pointer input, and the host
  sends its pongs and results between parts.
- **One transfer per direction per session.** A second one gets `busy`; an id used before in the
  session gets `duplicate`; a part out of sequence (or with different `parts`/`deliver`) abandons
  the transfer with `out_of_order`.
- **Atomic delivery.** The PC delivers only after the last part arrived and every limit passed: one
  clipboard write (CR LF line breaks on Windows), then for `paste` one Ctrl+V batch, or for `type`
  typing in chunks of 64 characters. An abandoned, cancelled, timed-out or disconnected transfer
  leaves nothing on the clipboard.
- **Timeouts.** A transfer that sees no part or acknowledgement for 30 s is abandoned on both sides
  (`timeout`).
- **Cancel.** `transfer.cancel` abandons a transfer still arriving (result `cancelled`), stops sending
  the PC clipboard, or stops Type it between chunks. A clipboard write that already happened stays.
- **Session end.** Disconnect, replacement, revocation or a LAN-access change abandons everything in
  flight before it can reach the clipboard or the keyboard. Nothing is retried automatically.
- **Codes** (`transfer.result`): `busy`, `duplicate`, `out_of_order`, `too_large`, `timeout`,
  `cancelled`, `empty`, `not_text`, `private` (the copying app marked the content private),
  `clipboard_busy`, `clipboard_failed`, and for typing `modifier_held`, `elevated_target`,
  `no_target`, `input_failed`. The last four are *warnings* on a successful Paste in PC app: the text
  is on the PC clipboard, but Ctrl+V was not pressed. For the keyboard lab: `not_available`, `invalid`,
  `write_failed`. Results never contain transferred text.

## Keyboard (M1.2)

The phone's keyboard mode types on the PC. The host grants `keyboard` like `clipboard`: to TLS
sessions of devices paired over TLS, on approved networks. The development transport never gets it,
so there every keyboard message closes the session with `4009`. Limits and the key table are in the
fixtures' `keyboard` section. How the phone turns the iPhone keyboard into these messages is in
[m1.2-keyboard.md](m1.2-keyboard.md) and [s2-results.md](s2-results.md).

```text
 phone                                                 PC
 input.text {seq 5, ctx 7, back 0, text "teh"}    ──▶  ctx 7 opens on the focused control; types
                           ◀── input.ack {seq 5}
 input.text {seq 6, ctx 7, back 2, text "he "}    ──▶  same control: 2 Backspaces, then "he "
                           ◀── input.ack {seq 6}
                                                       (another window takes the focus)
 input.text {seq 7, ctx 7, back 1, text ""}       ──▶  focus changed: ctx 7 closes, nothing typed
                           ◀── input.refused {seq 7, error "context_changed"}
 (the phone starts its line over)
 input.text {seq 8, ctx 8, back 0, text "x"}      ──▶  ctx 8 opens on the new focus
```

- **Answers.** The host answers every keyboard message (`input.text`, `input.key`,
  `input.key_hold`, `action.run`) exactly once, in order: `input.ack` once applied, `input.refused`
  when not. The phone treats what it sent as unconfirmed until then. If no answer comes within 3 s,
  or more than 48 messages await one, it starts its line over instead of guessing what the PC has.
- **Edit contexts.** `input.text` carries `ctx`, the phone's current line. A new context must be
  greater than every earlier one in the session and start with `back` 0, since a new line is empty.
  It is bound to the focus target of its first edit: the foreground window and its focused control.
  The host closes the context on anything that can move the PC's caret or change text outside the line:
  - any mouse button change or drag start;
  - `input.key`, `input.key_hold`, `action.run` or `input.release_all`;
  - Paste in PC app or Type it;
  - a change of focus target.

  Edits of a closed or older context, and every later edit of a context that had a refusal, are
  refused with `context_changed` and type nothing. Their Backspaces were computed against text that
  may no longer be where the caret is.

- **Text is Unicode.** `input.text` presses Backspace `back` times, then types `text` as characters
  (`KEYEVENTF_UNICODE`), so Hebrew, emoji and accents arrive exactly whatever the PC's keyboard layout.
  LF presses Enter and TAB presses Tab, as real keys. Longer text is several messages, sent in order.
- **Keys are virtual keys.** Key names are W3C `code` names (`KeyA`…`KeyZ`, `Digit0`…`Digit9`,
  `F1`…`F24`, `Enter`, `Tab`, `Space`, `Backspace`, `Delete`, `Escape`, `Insert`, arrows, `Home`,
  `End`, `PageUp`, `PageDown`, `PrintScreen`, `ContextMenu`, punctuation, media and volume keys). The
  PC presses the Windows virtual key printed on each, so shortcuts don't depend on its layout:
  `KeyC` with `ctrl` copies on a Hebrew layout too. Lock keys are not in the table.
- **Atomic.** One `input.key` (its modifiers, the key `repeat` times, the modifiers released in
  reverse) or one `action.run` (all its chords) is one `SendInput` batch: nothing stays held after
  it, and no other input interleaves. A modifier the PC already has down (held by this session, or
  on the PC's own keyboard) is neither pressed nor released.
- **Holds.** `input.key_hold` holds one modifier across messages (the Alt+Tab switcher, Ctrl+click).
  The input lease tracks it like a mouse button: duplicate transitions are ignored, and every session
  end (disconnect, idle timeout, replacement, revocation, `4000`/`4008`/`4009`, host shutdown,
  `input.release_all`) releases it. Those releases first tap an unassigned key (0xE8), so a lone Win
  or Alt doesn't open Start or a menu, and Alt+Shift doesn't switch the input language. The user's own
  `up` is a plain release.
- **No text while a modifier is held.** While this session holds a modifier, `input.text` (and Paste
  in PC app, Type it) are refused with `modifier_held`: Ctrl with characters would be shortcuts. Ctrl,
  Alt or Windows held on the PC's own keyboard refuses text too.
- **Refusals.** Keyboard input the PC could not apply gets `input.refused` with its `seq` and a code.
  The reasons are: the focused app runs as administrator, nothing has the focus, a modifier is held,
  Windows refused the input, or the context changed. The phone's idea of the text may no longer match
  the PC's, so a refusal in its current line makes it start the line over. Nothing is retried.
- **Never queued.** The phone drops keyboard input while not connected; nothing typed is replayed
  after reconnecting, because it could land in whatever window has the focus by then.
- **Actions.** `action.run` carries a typed definition from a closed set of kinds; only `keys` exists
  (1-4 chords, each up to four distinct modifiers followed by at most one key, e.g. `[["win"]]` taps Win
  to open Start). Nothing can express a program, path, command or URL. The built-in catalog
  (`src/shared/actions/catalog-v1.json`) is data for the phone's UI; the host validates its entries
  like any other action.
- **Never logged.** Message records redact text and key names in `ToString`; the console and the
  dry run print counts only.

## The app in front (M1.5)

The phone's action row follows the app in front on the PC. The PC says which known app that is, and
nothing more.
- **Identity.** The host identifies a program by its file name only: `Code.exe` and `Code - Insiders.exe`
  (VS Code), `chrome.exe` (Chrome), `Ableton Live <major> <edition>.exe` (Ableton Live, with its major
  version). It never reads a window title, so no document name, path or URL can leave the PC. Any
  other program, the desktop, the lock screen and processes it can't open count as no known app
  (`null`). The fixtures' `context.images` are the examples both sides test.
- **Detection.** Windows: an out-of-context WinEvent hook (`EVENT_SYSTEM_FOREGROUND`, minimize start
  and end) on a thread of its own; no polling, no code injected into other processes. A change counts
  once the same app has stayed in front for 350 ms, so Alt+Tab and minimize animations don't flicker
  the phone's row.
- **Who hears it.** Only the session in control, with the `context` feature (granted like `keyboard`:
  TLS, a device paired over TLS, an approved network; and only by a host that can tell the app in
  front). It gets `context.app` once after `session.ready`, then on every settled change. Nothing is
  sent before sign-in, over the development transport, or to a replaced session.
- **App actions.** `action.run` with `app` needs `context` too (else `4009`). The host checks the window
  in front at that moment, under the input lock, right before pressing: not the debounced app the
  phone was told about. When another app is in front it presses nothing, answers `input.refused`
  `wrong_app`, and then sends `context.app` with the app really in front. A shortcut meant for one app
  never reaches another, even when the phone's row is locked to a profile or a switch is under way.
- **Nothing held, nothing queued.** An action is one atomic batch, so a profile change can't leave a key
  down; the phone never queues or replays an action, and forgets the app in front when a session ends.
- **Never logged.** The host doesn't print the app in front; the dry run prints its own fake one.

## Screen Preview (M2.1)

A picture of the PC's screen on the phone, one at a time: [screen-preview.md](screen-preview.md) has the design.
- **Who.** The `screen` feature is granted like `keyboard` (TLS, a device paired over TLS, an approved network), and
  only by hosts that can capture the screen. On top of it, every capture needs the owner's Screen Preview switch on the
  PC; no message can change it. A capture needs `screen.open` first (`not_open`), so the PC always shows who is viewing.
- **Binary messages, host to phone only.** A `screen.frame` header is followed by exactly `parts` binary messages
  (at most 32 KB each) that together are the JPEG. Text messages may arrive between them. A `screen.refused` with the
  frame's id ends it early (`stopped`: the preview closed; `disabled`: the owner turned the switch off); its parts are
  discarded. A phone's binary message still closes the session (1003).
- **One at a time.** At most one capture per session (`busy` otherwise; never queued) and one on the PC. The phone sends
  the next request only after the previous answer, gives up after 15 s, and drops a late answer by its id. Auto Refresh
  asks for 1, 2 or 4 pictures a second (`autoRefreshRates`, the owner's choice on the phone; once a second by default),
  only after the previous picture arrived and showed, and slower by itself when pictures take long. Requests have their
  own budget (burst 20, 8 a second: twice the fastest rate; more closes with 4008).
- **Stops.** `screen.close`, every end of the session, and the switch turning off stop a picture between two parts.
  When the switch changes while the preview is open, the phone hears `screen.state` at once.
- **Never kept.** Pictures exist only in memory on both sides: never written to disk, logged or cached.
- **Pointing from the picture** (`screen.point`, Interact mode). The phone names the picture (`frame`) and the spot as
  fractions of it; the PC checks the picture itself (one of the last 3 this session sent whole, at most `pointMaxAgeMs`
  old from just before its capture on the PC's clock), that the PC isn't locked, that the display is exactly where it
  was captured and that no mouse button is held, then maps the fraction onto that display in physical desktop pixels and
  places the pointer there. It never clicks; clicking stays `input.button`, at wherever the pointer is. Applied in order
  with the touchpad and keyboard; answered with `screen.pointed` or `screen.point_refused`.

## Photos (M2.3)

Photos from the phone to the PC: [photos.md](photos.md) has the design and the owner's checklist.
- **Who.** The `photos` feature is granted like `keyboard` (TLS, a device paired over TLS, an approved network), and only
  by hosts that keep received photos. On top of it, the owner's switch on the PC (on by default) decides every photo; no
  message can change it. `photo.state` tells the phone, once after `session.ready` and whenever it changes.
- **One at a time.** `photo.offer` → `photo.accept` (the PC checked the switch, the size, its folder and the room on its
  drive) or `photo.result` with an error. Only after the accept does the phone send the bytes, as **binary messages**
  of 1 to 32 768 bytes, in order, together exactly `bytes`, never more than 8 unacknowledged. A second offer before the
  first one's result is `busy`; ids must increase (`duplicate`).
- **Checked by its bytes.** Once the first 64 bytes arrived, the PC checks that they start a JPEG, PNG, HEIC, GIF or
  WebP (the fixtures' `photos.formatExamples`); if not, `not_image` at once, and up to 8 parts already on their way are
  discarded. Any other binary message closes the session (`1003`); an empty one, one larger than 32 768 bytes, or bytes
  beyond the size offered close it with `4000` (or `1009`).
- **Named by the PC, whole.** M2.4: written as it arrives into a hidden temporary file in the owner's folder (a part is
  acknowledged once written), then renamed to `Photo <date> <time>.<extension>` or `Video <date> <time>.<extension>`
  (with ` (2)` … when taken), never overwriting a file; nothing partial ever carries a real name. Cancel, a 30-second
  stall (`timeout`), a refusal and the switch delete it.
- **Resumed (M2.4).** When the session ends with an upload on its way, the PC keeps what was written for 15 minutes for
  that device; the next session's `photo.offer {…, resume: key}` with the same `bytes` gets `photo.accept {key, from}`
  and goes on from there; one already saved is answered `photo.result {ok: true}` at once. A key the PC doesn't know (or
  another device's) starts over. A session closed for a protocol error, a rate limit, a refused feature or a revocation
  keeps nothing.
- **Shown when the send ends.** `photo.end` → the PC shows the send's saved photos as the owner chose (one opens in its
  app, several in their folder, selected; or nothing) and answers `photo.done`. A session that ends first shows nothing.
- **Never logged.** Counts and sizes only; results carry codes.

## From the PC to the phone (M2.4)

What the owner sends from the PC: [send-to-iphone.md](send-to-iphone.md) has the design and the owner's checklist.

- **Who.** The `files` feature is granted like `keyboard`, only by hosts with a place to send from. Only the owner on
  the PC chooses what goes; a phone can only take (`file.accept`), decline (`file.decline`) and acknowledge
  (`file.ack`) what the PC offers. No message asks for a file.
- **One item at a time, to the session in control.** `file.offer` → `file.accept {from}` → chunks: `file.data` and its
  binary parts (≤ 8 of 32 KB), never more than 4 chunks unacknowledged; delivered when `file.ack`'s `offset` is the
  whole size. Under the connection's binary lock: a Screen Preview picture's or a Live frame's parts never come between.
- **Interrupted.** The item waits again on the PC and is offered again (same `id`) in the next session; the phone takes
  it from what it holds. No answer for 30 seconds: it waits for the next session.
- **The file is checked when it goes.** Its size must still be the one the owner chose (`file.cancel changed`); one the
  PC can't read is `unreadable`.
- **On hold (M2.6).** After `file.hold {hold: true}` nothing new is offered and an offer not yet accepted goes back in line (the
  phone leaves it unanswered); an item it took finishes. The session counts as not taking files, so what waits is announced by
  a notification. It lasts until `{hold: false}` or the session's end, and starts off in every session.

## Notifications (M2.4)

- **Who.** The `notifications` feature is granted like `keyboard`, only by hosts that can send Web Push. `push.state`
  gives the phone the PC's VAPID key after `session.ready`; `push.subscribe` hands over this device's subscription,
  kept for this device only and only for a known push service (fixtures' `notifications.services`: https, port 443,
  no user information; the fixtures' `endpointExamples` show which); else `unsupported_service`.
- **What goes.** When items wait and no session of the phone takes them (3 s after the last was added), each trusted,
  subscribed device gets one notification, encrypted for it (RFC 8291, aes128gcm), identified with VAPID (RFC 8292,
  ES256, 12-hour tokens). Counts and kinds, never names. `404`/`410` from the push service forgets the subscription.
- **Forgotten** when the device is revoked, or the phone sends `push.unsubscribe`.

## Buttons, Now Playing and power (M2.5)

The owner's buttons, what plays on the PC and its power: [buttons.md](buttons.md) has the design and the owner's checklist.

- **Who.** `buttons`, `media` and `power` are granted like `keyboard`, each only by a host that has it. `media` and
  `power` also need the owner's switch on the PC (`desktop.json` `nowPlaying`, `power`; on when absent), read for every
  request: off, media answers `disabled` and reads nothing; power answers `disabled` and does nothing.
- **Buttons are made on the PC.** The phone presses one by `id`; it never sends or learns a path, an address, a text or
  keys (the plan's tier 2, [m1-plan.md §6.2](reports/m1-plan.md)). Keys press on the receive loop like `action.run`, text
  types in chunks off it (one text button at a time: `busy`), apps, files, folders and sites open through the shell off it.
  One answer per press.
- **Now Playing asks, the PC answers.** `media.get` only while the Media page is open or the phone's
  [Lock Screen controls](buttons.md#lock-screen-controls-m26) run (M2.6); each control or volume change is answered by a fresh
  `media.state`. The PC works one request at a time per session, the latest volume only. Artwork goes
  once per session (`media.art`), before the state that names it; titles never reach a log.
- **Power.** `lock` and `screen_off` at once; `sleep` or `hibernate` (only the one this PC offers: sleep needs S1–S3)
  answer after Windows returns (a PC that slept answers nothing); `restart` and `shutdown` start Windows' 30-second
  countdown (`power.state.pending`), which `power.cancel` or the owner on the PC stops. Never forced.

## Keyboard lab (S2, development only)

`transfer.text` with `deliver`: `lab` saves a keyboard-lab recording from the phone's `?lab` page as a
file in the folder given to `--keyboard-lab`. It follows every transfer rule (TLS, the `clipboard`
feature, parts and limits) and never touches the clipboard or the keyboard. The content must be a lab
recording (JSON with `"kind": "companion-keyboard-lab"`, `"version": 1`), else `invalid`; the PC
chooses the file name and never overwrites a file (`write_failed` if it can't write). Without
`--keyboard-lab` the result is `not_available`.

## Close codes

| code | meaning | client behavior |
|---|---|---|
| 1001 | host shutting down; LAN access closed because the PC's network changed; or trust suspended because a revocation couldn't be saved | reconnect with backoff (keep the credential) |
| 1003 / 1009 | binary frame (other than an accepted photo's part) / message too big | (client bug) |
| 4000 | protocol error | stop; offer "Try again" |
| 4001 | unsupported protocol version | stop; offer "Reload" |
| 4002 | unknown/expired device credential | forget credential; ask to pair |
| 4003 | pairing token or code refused; the reason starts with a refusal name (M1.4) | say why and offer to pair again (a QR link that came with a sign-in: authenticate) |
| 4004 | pairing denied/cancelled on the PC | ask to pair again |
| 4005 | pairing not approved in time | ask to pair again |
| 4006 | another session took control | stop; offer "Take control" |
| 4007 | access revoked on the PC (also at sign-in, for a credential revoked since the host started) | forget credential; say "Access revoked"; ask to pair |
| 4008 | rate limited | reconnect with backoff |
| 4009 | feature not available on this connection | stop; offer "Reconnect" |
| other / abnormal (1006), or no open within 8 s | network loss, or no answer | reconnect with backoff (250 ms → 5 s, jittered); a pairing the user started stops instead (M1.4) |

## Versioning

`v` is bumped for any change an old peer could misinterpret. Because the host serves the web
client (and `index.html` is `no-store`), the two normally match; a mismatch means a stale page,
and the client shows "Update needed" instead of guessing.

Additive changes stay in v1 while host and client ship together: new fields (receivers ignore
unknown fields) and new client message types, because a page always comes from a host at least as new
as itself, and a stale page only sends types its host already knows. M0.5 added `input.zoom`,
`input.drag_start` and the pong timing fields this way; M1.0a added `secure`, `features`, `4009` and
the per-type limits; M1.1 added the transfer messages. M1.5 added the host message `context.app` (to sessions
granted `context`). M2.3 added the photo messages, and the phone's binary messages for an accepted photo (a host from
before M2.3 never grants `photos`, so a page never sends them there). A page from before M1.5 stops on it as an unknown type (left open across
the update, it says "Update needed" from M1.5 on); the service worker's marked offline copy reloads into
the PC's current page once the PC answers. A bump becomes necessary once clients can be newer than hosts (e.g. a
separately hosted client, see [https-trusted-origin.md](reports/https-trusted-origin.md)).
