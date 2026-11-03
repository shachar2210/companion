# Architecture (M0)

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
| `src/host/Companion.Core` | net10.0, no packages | Protocol parsing/validation and typed messages; `InputDispatcher` (single owner, button tracking, guaranteed release, sub-unit accumulation); pairing tickets and attempts; trusted-device registry; token bucket; LAN address rules. Pure logic, no I/O. |
| `src/host/Companion.Windows` | net10.0-windows | Win32 adapters behind Core interfaces: `SendInput` mouse injection, including where a gesture drag presses (`DragPressPlanner`); network profile probe (Public/Private). Later: foreground app, clipboard listener, tray. |
| `src/host/Companion.Host` | net10.0-windows | Composition and I/O: Kestrel, WebSocket sessions (`ControlConnection`, `SessionManager`), console UI, CLI options, dry-run input. |
| `src/web` | React 19 + TS 7 + Vite 8 | Phone UI. Pure, unit-tested modules (`gestures`, `connection`, `protocol`, `pointerMath`) plus thin React components. |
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
| Host serves the web client | Same origin for page and socket; versions always match. | Depends on the HTTPS decision ([https-trusted-origin.md](https-trusted-origin.md)). |

## Verifiable technical risks

| Risk | Why it matters | How to verify | Status |
|---|---|---|---|
| iOS Safari gesture conflicts (edge-swipe back, long-press callout, double-tap zoom, rubber-banding, page pinch-zoom) | Could steal touches or move the page | iPhone checklist §3 | Mitigated (`touch-action: none` on the pad only, no selection/callout, 16 px gutters, `overscroll-behavior: none`, Safari gesture events cancelled on the pad). Basic touchpad use, pinch, tap-drag (Instant and Exact) and the scroll zone worked on the owner's iPhone |
| `pointercancel` from iOS (Control Center, calls, notifications) | A held button must not stick | Checklist §5 | Handled in code and unit tests; **untested on iPhone** |
| Pointer acceleration stacking | This PC has "Enhance pointer precision" on (`MouseSpeed=1`); Windows accelerates injected relative motion again | Compare EPP on/off (checklist §7) | Open |
| Wi-Fi latency and power-save jitter on the phone | Smoothness; the owner saw occasional 1-2 s freezes | Settings › Diagnostics ([diagnostics.md](diagnostics.md)) | Diagnostics added in M0.5 (direction-aware network delay, phone page stalls, host stalls, slow SendInput); **cause not yet identified** |
| Firewall and network profile | The dev PC's Wi-Fi is set to **Public** | First run on the LAN | Resolved: the firewall prompt created a Public allow rule, so it worked. The host now reports the rule and the exposure ([security.md](security.md#network-exposure)). |
| Third-party security software | A corporate VPN/endpoint-security client (with firewall filter drivers) is installed on the dev PC and may block LAN traffic, especially while connected | First run on the LAN | Open |
| UIPI / secure desktop | Injected input cannot reach elevated windows, UAC prompts or the lock screen | Try Task Manager, UAC prompt | Documented; untested |
| Instant tap-drag press placement | The drag press must not become a double click, and should land on the tapped item | Opt-in real-Windows test; checklist §2b | Planner unit-tested. The real-Windows test passes on the dev PC (125%, one monitor; rectangles not DPI-scaled). Works on the owner's iPhone, except in apps that count clicks themselves: Chrome's address bar may select by word. Multiple monitors untested |
| Trusted HTTPS for a LAN device | Needed for Clipboard API, WebCrypto, PWA features and confidentiality | Spike (see HTTPS doc) | Personal use solved in S1: a free dynv6 hostname and a Let's Encrypt certificate, HTTPS/WSS verified on the owner's iPhone ([s1-https.md](s1-https.md)). Sensitive features still wait for M1.0a. Approach for distribution open |
