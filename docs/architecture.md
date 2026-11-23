# Architecture (M0 → M2.2)

```text
 iPhone Safari                          Windows PC (one process: Companion.Host)
┌──────────────────────────┐          ┌──────────────────────────────────────────────────┐
│ React UI                 │  HTTP    │ Kestrel ── RequestGuard (same subnet, Host allow- │
│  Touchpad ─▶ gestures.ts │ ◀──────▶ │            list, security headers, CSP)           │
│  ButtonBar               │          │   ├─ static files: the built web client          │
│        │                 │          │   └─ /ws ── Origin check ── ControlConnection    │
│        ▼                 │   WS     │               │  parse + validate (Core)         │
│  HostConnection ─────────┼────────▶ │               │  pairing / auth (Core)           │
│  (coalesce, backpressure,│          │               ▼                                  │
│   heartbeat, reconnect)  │          │        SessionManager ─▶ InputDispatcher (Core)  │
└──────────────────────────┘          │                              │ lease + release  │
                                      │                              ▼                  │
                                      │                   Win32InputController (SendInput)│
                                      │ ConsoleUi: QR, approve Y/N, revoke, quit         │
                                      └──────────────────────────────────────────────────┘
```

## Components

| Project | Target | Responsibility |
|---|---|---|
| `src/host/Companion.Core` | net10.0, no packages | Protocol parsing/validation and typed messages; `InputDispatcher` (single owner, button tracking, guaranteed release, sub-unit accumulation); pairing tickets and attempts; trusted-device registry; token bucket; LAN address rules; transfer assembly, splitting, escaping and limits (`Transfers`), clipboard privacy policy (`Clipboard`). Pure logic, no I/O. |
| `src/host/Companion.Windows` | net10.0-windows | Win32 adapters behind Core interfaces: `SendInput` mouse injection, including where a gesture drag presses (`DragPressPlanner`); network profile probe (Public/Private); `Win32Clipboard` (dedicated thread, message-only window, privacy markers); Paste (Ctrl+V) and typing batches. Later: tray. |
| `src/host/Companion.Host` | net10.0-windows | Composition and I/O: Kestrel, WebSocket sessions (`ControlConnection`, `SessionManager`), console UI, CLI options, dry-run input and clipboard; `TransferSession` (one per connection: delivery, PC-clipboard sends, timeouts). |
| `src/web` | React 19 + TS 7 + Vite 8 | Phone UI. Pure, unit-tested modules (`gestures`, `connection`, `protocol`, `pointerMath`, `transfer`) plus thin React components (the Transfer panel among them). |
| `src/shared/protocol` | JSON | Contract fixtures shared by both test suites. |

The only third-party runtime dependencies are React and QRCoder (console QR rendering).

## Input reliability model

The rule from the spec: **motion is lossy, button transitions are reliable, cleanup is guaranteed.**

- **Phone.** Gestures produce motion; `HostConnection` accumulates it and sends at most one message
  per animation frame. If the socket buffer is backed up (>8 KB unsent), motion keeps accumulating
  instead of queueing, so latency cannot pile up behind a slow link. Buttons bypass coalescing but
  first flush pending motion (ordering). Input is discarded while disconnected; nothing is replayed.
- **Host.** `InputDispatcher` accepts input only from the current `InputLease`. A lease is acquired
  when a session becomes active and disposed when it ends; acquiring a new lease or disposing one
  releases every button it pressed. A superseded lease can never press or release anything again,
  so a stale session cannot release a button that the new session is holding. Duplicate transitions
  (down while down, up while up) are not sent. A release that Windows rejects stays "held" and is retried.
  A gesture drag's press (`input.drag_start`) goes through the same tracking as any other press.
- **Release triggers.** Socket close or error; idle timeout (no ping for 7 s); session replaced;
  revocation; rate-limit violation; host shutdown (including Ctrl+C and process exit). On the phone:
  `pointercancel` on a held button or during a tap-drag, page hidden (`visibilitychange`/`pagehide`),
  window blur, disconnect (UI state reset, so a reconnect never resumes a drag).
- **Zoom** never holds a key between messages: each step is one atomic `SendInput` batch
  (Ctrl↓, wheel notch, Ctrl↑), so it adds no new stuck-key state. See [gestures.md](gestures.md).
- **Console output** goes through a queue drained by its own thread, so a session's receive loop or
  the dispatcher never waits on the console (a mouse selection in a classic console pauses output).

## Text transfer (M1.1)

```text
 Phone: TransferSheet ─▶ TransferClient ──── WSS ────▶ ControlConnection ─▶ TransferSession
        (tap only)       split, stop-and-wait,           size, feature,     assemble (Core), then deliver
                         timeouts, cancel                 transfer budget    off the receive loop:
                                                                              ├─ IClipboard ─▶ Win32Clipboard thread
                                                                              └─ InputLease ─▶ Ctrl+V / typing batches
```

- **Explicit only.** Text moves when the user taps: Get from PC, Copy to PC, Paste on PC or
  Type on PC. There is no clipboard listener and no background synchronization.
- **Never blocks input.** A session's receive loop only validates and assembles parts; clipboard
  calls run on the clipboard thread and typing runs in 64-character chunks through the dispatcher,
  whose lock is held per chunk, so pointer input and button releases interleave. Parts go one at a
  time (stop-and-wait), so at most ~16 KB is ever queued ahead of pointer traffic in either direction.
- **The clipboard thread** owns a message-only window (the clipboard owner) and pumps messages
  continuously, so other apps that empty the clipboard never wait on it. It needs no COM apartment
  (the Win32 clipboard API, not OLE). Requests carry the session's cancellation token: a request
  still queued when the session ends never runs.
- **Ends with the session.** `ControlConnection` aborts its `TransferSession` on every end path
  (close, idle timeout, replacement, revocation, LAN closure, shutdown) before the lease is disposed.
- **Console safety.** Paste and typing announce themselves first; the console then ignores its
  command keys for a while, in case the focused window is the console itself.
- **Tests never touch the user's clipboard.** Unit and integration tests use an in-memory clipboard;
  the real adapter is tested in a separate, non-interactive window station, whose clipboard is not
  the user's; the browser check stubs `navigator.clipboard`. `--dry-run` uses an in-memory clipboard.

## Keyboard (M1.2: host and phone foundations; UI after S2)

```text
 Phone: keyboard UI (after S2) ─▶ HostConnection ──── WSS ────▶ ControlConnection ─▶ InputLease ─▶ Win32InputController
        keys.ts mirrors the host's   typeText, pressKey,          keyboard feature,      held modifiers;    KeyboardBatch:
        rules; never queued while    holdModifier, runAction      keyboard budget,       released on every  one SendInput batch
        disconnected                 (motion flushed first)       applied in order       end path           per message
```

- **One message, one batch.** A key with its modifiers, a whole action, or an edit (Backspaces plus up
  to 64 characters) is one `SendInput` batch, so nothing stays down and nothing interleaves.
- **Ordered with the touchpad.** Keyboard input is applied on the receive loop, like mouse input; the
  dispatcher lock serializes it with Type on PC running on another thread.
- **Held modifiers belong to the lease**, like mouse buttons, and are released on every end path.
- **Refusals are reported** (`input.refused`, a code), never retried.
- **Actions** are typed definitions from a closed set (`Core/Actions`), validated when parsed; the
  built-in catalog lives in `src/shared/actions/` for both sides' tests and the phone's UI.
- **S2 lab** (development only): `src/web/src/lab/` on the phone, `KeyboardLabArchive` on the host
  ([s2-keyboard-lab.md](s2-keyboard-lab.md)).

## Connection methods (M1.9)

The host serves one HTTPS certificate, from one of three sources chosen by the settings (`desktop.json` `https`):
certificate files, Companion's own Let's Encrypt certificate for a dynv6 name (Trusted HTTPS), or this PC's own
certificate for a `.local` name (Local HTTPS, experimental). Everything after the certificate is the same code: the
server, guard, pairing, trusted devices, feature policy, protocol and phone app. Per method only: the dynv6 DNS upkeep
(Trusted), or an mDNS responder for the name and an on-request certificate download (Local). Design, trust model and
open questions: [local-https.md](local-https.md); the current architecture overview: [m1.8-report.md](reports/m1.8-report.md) §2.

## Screen Preview and Live video (M2.1, M2.2)

Design, measurements and history: [screen-preview.md](screen-preview.md); security: [security.md](security.md#m21-and-m22-screen-preview-live-video-and-tapping-to-click).

```text
PC                                                                     Phone
Win32ScreenCapture (GDI, JPEG) ─┐                                     ┌─► screenPreview.ts → <img> (blob: URL)
                                ├─► ScreenPreviewSession ─► the session's WebSocket:
Win32LiveVideo: Desktop         │   (one per connection;      text header + binary parts ≤ 32 KB
Duplication → scale + NV12 →    │    the owner's switch,                └─► liveVideo.ts → WebCodecs → <canvas>
H264Encoder (Media Foundation) ─┘    one capture/stream at a time)        live.ack per decoded frame
screen.point ◄──── tap / double tap / long press (fractions of the picture) ◄── ScreenPreview.tsx gestures
   └─► checked against the picture, then InputLease.MoveTo / ClickAt (SetCursorPos + SendInput, one lock)
```

- **Core** (`Companion.Core/Screen`): the wire limits and codes (`ScreenProtocol`, `LiveProtocol`), the owner's switch
  (`ScreenAccess`), the source interfaces (`IScreenCapture`, `ILiveVideo`, `ILiveStream`), display geometry and the
  window check (`DisplayArea`, `DesktopWindow`).
- **Windows** (`Companion.Windows/Screen`, `/Live`): GDI capture and JPEG; Desktop Duplication, the CPU scaler and
  NV12 converter (`FrameConverter`), the H.264 encoder through hand-written COM calls (`Com.cs`, `H264Encoder`). Per
  monitor DPI aware threads, so coordinates are physical pixels everywhere.
- **Host:** `ScreenPreviewService` (one per PC: the switch, who is viewing, one capture and one stream at a time) and
  `ScreenPreviewSession` (one per connection: pictures on a worker, Live on a thread of its own, clicks on the receive
  loop with the touchpad and keyboard). Still pictures' and live frames' parts never interleave (one binary sequence
  per connection); text passes between parts. `DryRunScreenCapture` and `DryRunLiveVideo` are the test patterns.
- **Phone:** `screenPreview.ts` (pictures, Auto Refresh's pacing, pointing, Save/Share), `liveVideo.ts` (assembling
  frames, the decoder and its fallbacks, acknowledgements), `screenView.ts` (zoom and pan math), `screenShare.ts`,
  and the overlay `ScreenPreview.tsx` with its gesture handling and the app's own `Touchpad` beside the picture.

## Session lifecycle and threading

Each WebSocket is a `ControlConnection` with one receive loop and phases
`AwaitingHello → (AwaitingApproval) → Active → Closing`. Sends are serialized by a per-connection
lock; closes initiated from other threads (approval result, revoke, replacement, shutdown) send a
close frame and bound the handshake to 2 s. Pairing approval comes from the console thread through
`PairingAttempt` (a `TaskCompletionSource`), so the receive loop keeps answering pings while the user
decides. `InputDispatcher` serializes all injection behind one lock (SendInput is microseconds).

## Decisions (M0)

| Decision | Why | Revisit |
|---|---|---|
| Relative `SendInput` | Requested; works across monitors and with apps that read relative input. Windows applies the user's pointer speed and "Enhance pointer precision" on top. | If acceleration stacking feels wrong on hardware: compensate, or use absolute positioning. |
| Console UI with Y/N approval | No web-based admin surface on the PC (CSRF/DNS-rebinding risk); simplest trustworthy approval. | Tray app in M1. |
| Pairing token in the URL fragment | Fragments are not sent in requests, Referer or server logs; the client removes it on load. | Keep. |
| Credential sent in the first socket message | Browsers cannot set WebSocket headers; query strings leak into logs; cookies invite cross-site socket hijacking. | With TLS in M1, this is the standard bearer pattern. |
| Trust kept in memory only (12 h) | No permanent controller in a dev build; host restart means pairing again. | Done in M1.0a for HTTPS: DPAPI store, 90 days after last use, max 4 (no eviction), per-device revoke. The dev transport stays in memory. |
| Bind loopback + the one primary LAN address | Not 0.0.0.0: avoids exposure on VPN, virtual and public adapters. | M1.0a: the LAN listener only on approved networks (Windows network ID), re-verified on every network event and every 5 s; closes before TLS when it can't verify. Rebinding to a new address still needs a restart. |
| Explicit Left/Right/Drag lock before gesture drag | Spec: reliable baseline first; gesture drag after hardware testing. | Done in M0.5: double-tap-and-drag added; Drag lock kept as an alternative. |
| Taps click instantly; a tap-drag clicks first, then presses beside the click (M0.5 refinement) | The first M0.5 build delayed every click by 220 ms so a drag could start as a single press; on the device the delay was noticeable. No design both clicks at once and never clicks before a drag. The host places the drag press just outside Windows' double-click rectangle (live settings, same monitor), so it starts a drag, not a double click. | Both modes stay; revisit the default before a public release (owner). Consider press-now/release-later for Exact ([gestures.md](gestures.md#review-of-the-instant-approach)). |
| Pinch → Ctrl + wheel notches (M0.5) | Works in most zoomable Windows apps, no driver, atomic batches keep the stuck-key guarantees. Stepwise and centered on the pointer. | Touch injection or a virtual precision touchpad for smooth, finger-centered zoom. |
| Additive protocol changes stay in v1 (M0.5) | Host and client ship together; the host is always at least as new as its page. | Bump when clients can be newer than hosts. |
| Newest session wins; replaced client stays stopped | Reconnects must work even when the host has not noticed a dead socket; tabs must not fight. | Multiple controllers later; protocol already identifies devices. |
| Host serves the web client | Same origin for page and socket; versions always match. | Depends on the HTTPS decision ([https-trusted-origin.md](reports/https-trusted-origin.md)). |
| Text transfer over the control socket, stop-and-wait (M1.1) | One connection, one auth; acknowledgements per ~16 KB part keep pointer latency flat during a 256 KB transfer, at the cost of one round trip per part (about 17 for the largest text). | Files and images use HTTPS endpoints later (plan §5.3). |
| Win32 clipboard on its own thread (M1.1) | No WinForms/WPF dependency; an owner window is required for writes, and continuous message pumping keeps other apps from waiting on us. | — |
| Text sent to the PC is kept out of clipboard history (M1.1) | It may be a password from the phone; the user chose to send it, not to keep it in Win+V history or synced devices. | Owner may prefer history; one line to change. |
| Keyboard input on the receive loop, one `SendInput` batch per message (M1.2) | Text, keys and clicks reach the PC in the order sent; a batch can't be interleaved and leaves nothing held. Batches stay ≤ 256 events. | — |
| Pairing inside the app: the same ticket as a QR token or an 8-digit typed code (M1.3) | The Home Screen app has its own storage, and the Camera app opens Safari. A typed code works without a camera; 5 tries per ticket and approval on the PC keep it safe | QR scanning only, or a longer code |
| A conservative service worker, HTTPS only (M1.3) | The installed app must open and say it can't reach the PC when the PC is off. Caching only the static shell, network-first, keeps secrets out and versions fresh | No service worker (Safari's error page) |
| The dock: modes and compact mouse buttons in one row (M1.3) | Touchpad first, every mode one tap away, one panel at a time; approved in the M1 plan | Separate rows; buttons in the status bar |
| Typing as a reconciled line with edit contexts and answers (M1.2) | Safari reports the field's value reliably but not its event types (S2). Diffing the value against what was sent survives autocorrect and predictions. Contexts and answers keep a late correction from deleting text the phone never typed. | One Backspace per grapheme cluster until S3 measures the Windows apps. |
| Screen pictures and Live video over the session's own WebSocket (M2.1, M2.2) | No second listener, port, certificate or signaling: the media inherits the session's pairing, TLS, allowed-network gate and teardown. Parts of at most 32 KB and at most 3 unacknowledged frames keep input flowing between them | WebRTC (UDP, congestion control) if lossy Wi-Fi makes TCP's head-of-line delay a real problem |
| H.264 by Windows' software encoder at constant quality (M2.2) | Every iPhone and iPad decodes H.264 in hardware through WebCodecs; Windows ships the encoder (no codec in the package). Bit-rate modes drove the quantizer to its coarsest after any large change; constant quality (≈ QP 25) keeps every frame sharp and lets the frame rate, not the sharpness, give way on a slow link | Hardware encoding where it works (it failed on the dev PC) |
| The PC decides every click from a picture (M2.2) | The phone's word is never enough: the PC checks the picture's age, the display, the lock and the window under the point, then moves and clicks under one input lock | — |
| Get, then Copy (two taps) on the phone (M1.1) | Safari allows clipboard writes only inside a tap; fetching inside the same tap needs `ClipboardItem` with a promise, which is less predictable. | A one-tap "Get and copy" later. |

## Verifiable technical risks

| Risk | Why it matters | How to verify | Status |
|---|---|---|---|
| iOS Safari gesture conflicts (edge-swipe back, long-press callout, double-tap zoom, rubber-banding, page pinch-zoom) | Could steal touches or move the page | iPhone checklist §3 | Mitigated (`touch-action: none` on the pad only, no selection/callout, 16 px gutters, `overscroll-behavior: none`, Safari gesture events cancelled on the pad). Basic touchpad use, pinch, tap-drag (Instant and Exact) and the scroll zone worked on the owner's iPhone |
| `pointercancel` from iOS (Control Center, calls, notifications) | A held button must not stick | Checklist §5 | Handled in code and unit tests; **untested on iPhone** |
| Pointer acceleration stacking | This PC has "Enhance pointer precision" on (`MouseSpeed=1`); Windows accelerates injected relative motion again | Compare EPP on/off (checklist §7) | Open |
| Wi-Fi latency and power-save jitter on the phone | Smoothness; the owner saw occasional 1-2 s freezes | Settings › Diagnostics ([diagnostics.md](diagnostics.md)) | Diagnostics added in M0.5 (direction-aware network delay, phone page stalls, host stalls, slow SendInput); **cause not yet identified** |
| Firewall and network profile | The dev PC's Wi-Fi is set to **Public** | First run on the LAN | Resolved: the firewall prompt created a Public allow rule, so it worked. The host now reports the rule and the exposure ([security.md](security.md#network-exposure)). |
| Third-party security software | A corporate VPN/endpoint-security client (with firewall filter drivers) is installed on the dev PC and may block LAN traffic, especially while connected | First run on the LAN | Open |
| Live's CPU on weaker PCs | The software encoder spends about 16 ms of CPU per fully changed 720p frame and ~40 ms at 1080p (4-core laptop) | `npm run measure:live`, Task Manager during full-screen video | Measured on the dev PC ([screen-preview.md §18](screen-preview.md#18-live-at-the-end-of-m22-architecture-cost-devices-and-limits)); a slower PC gets fewer frames a second, not a worse picture. Untested on a weaker PC |
| UIPI / secure desktop | Injected input cannot reach elevated windows, UAC prompts or the lock screen | Try Task Manager, UAC prompt | Documented; untested |
| Instant tap-drag press placement | The drag press must not become a double click, and should land on the tapped item | Opt-in real-Windows test; checklist §2b | Planner unit-tested. The real-Windows test passes on the dev PC (125%, one monitor; rectangles not DPI-scaled). Works on the owner's iPhone, except in apps that count clicks themselves: Chrome's address bar may select by word. Multiple monitors untested |
| Trusted HTTPS for a LAN device | Needed for Clipboard API, WebCrypto, PWA features and confidentiality | Spike (see HTTPS doc) | Personal use solved in S1: a free dynv6 hostname and a Let's Encrypt certificate, HTTPS/WSS verified on the owner's iPhone ([s1-https.md](s1-https.md)). M1.0a gating and M1.1 text transfer build on it. Approach for distribution open |
| Clipboard and paste behavior in real apps | Paste and Type on PC must work in common apps; privacy markers vary by app | iPhone checklist §8d; opt-in manual checks | Adapter tested against a real Windows clipboard in an isolated window station (round trip, markers, busy, oversized). Paste/typing batches unit-tested. Both transfer directions verified on the owner's iPhone (2026-11-03) |
