# Project Companion — Product Specification v0.1

**Status:** Initial working draft  
**Working title:** Project Companion (not a final brand name)  
**Platforms:** Windows-first host; mobile web client, iPhone Safari first; Android later  
**Primary network scope:** Same trusted local network (LAN). No remote access or cloud account.

## 1. Product vision

Turn a smartphone into a customizable, context-aware extension of a Windows PC: a reliable touchpad and keyboard, an adaptive control surface, a live companion, and a lightweight two-way transfer tool. The experience should require as little setup as reasonably possible.

**Principle:** *One interface. Your layout. Your workflow.*

Desk-side and couch use are scenarios, **not** separate product modes. The user controls layout and automation behavior. The mouse/touchpad is an essential first-class function without defining the product's brand.

## 2. Goals and non-goals

### Goals
- **Excellent input:** Responsive, stable mouse movement, click, right-click, drag, scroll, and reasonable multi-touch gesture handling.
- **Low-friction onboarding:** Install the Windows host once; open the phone client by scanning a QR; establish pairing safely; reconnect easily.
- **User-defined interface:** Rearrange/rescale components, keep the touchpad accessible, and configure shortcuts and preferences.
- **Context-aware controls:** Identify the active Windows app and change appropriate actions/widgets without unexpectedly displacing active input.
- **Two-way communication:** Live host-to-phone status and useful phone-to-PC and PC-to-phone transfers.
- **Privacy by default:** Local connectivity, no mandatory accounts, no background clipboard surveillance by default.
- **Resume-grade engineering:** Modular host architecture, typed protocol, tests, documented threat model, metrics, repeatable releases.

### Non-goals for initial releases
- Controlling a PC across the internet.
- Screen streaming, unattended remote desktop, or privileged UAC/secure-desktop interaction.
- Native mobile apps, Bluetooth-first pairing, or a cloud relay.
- Deep integrations for every third-party application.
- Fully automatic background clipboard synchronization on iPhone web browsers.

## 3. Target use cases

1. **Input:** Place the phone beside a keyboard and use it as a mouse; or use it from the couch while looking at a PC monitor/TV.
2. **Adaptive shortcuts:** Keep a large touchpad visible while action buttons follow the active program (e.g., VS Code vs. a browser).
3. **Media:** Pause/play and adjust volume without reaching for the PC.
4. **Copy/share:** Send a short note or link from phone to PC, or show selected text copied on the PC on the phone upon user opt-in.
5. **Live companion (later):** Show a supported application's state and actions, such as debugging or test results, through an integration.

## 4. UX rules

- Launch into an immediately usable default layout with a **large touchpad** and explicit left/right click controls. No configuration required.
- Main navigation must never make returning to pointer control difficult.
- Unified widget/layout system; no hardcoded Desk Mode or Couch Mode.
- Widgets may include: Touchpad, Keyboard, Quick Actions, Media, Transfer, Context Actions, Live Status.
- User decides whether active-app profiles switch the whole layout, update only contextual widgets, or do nothing. **Default: only context-dependent actions change; keep touchpad stable.**
- Do not reflow the touchpad or interrupt an active drag/gesture when foreground application changes.
- Controls need readable labels, adjustable sizing, reachable hit areas, dark/light theme, and good portrait layout; landscape is optional later.
- Explicit connection indicator and useful errors (host offline, different Wi-Fi, pairing rejected, browser restriction).
- Touch input should prevent accidental browser scrolling/zooming on the touchpad surface while leaving the rest of the UI accessible.

## 5. MVP feature requirements (Release 0.1)

### 5.1 Windows host
- Small tray application: Start/Stop service, show connection status, show/rotate pairing code, revoke trusted devices, Quit.
- Onboarding with simple instructions for same-Wi-Fi pairing; firewall rule explained, not silently broadened.
- Serve the mobile interface and a bidirectional control protocol locally.
- Windows input adapter: relative mouse motion, left/right clicks, scroll, drag, and a small set of keyboard/media inputs.
- Foreground-app detection (executable identity or process name; avoid recording content of windows).
- Local settings store for paired devices and preferences.

### 5.2 Mobile client
- Launch via QR in Safari with no mobile installation.
- Connection, pairing and reconnect states.
- Default responsive touchpad + click controls; one-finger move, one-tap click, two-finger scroll, explicit drag controls and/or carefully tested gesture.
- Sensitivity and scrolling preferences saved per device.
- Basic Quick Actions (play/pause, volume, previous/next, Alt+Tab, Escape).
- Context action section with at least two app profiles, e.g. a browser and VS Code (initially mapping shortcuts only).
- Optional simple text/link transfer panel.

### 5.3 Bidirectional transfers
- Start with explicit **Send text / Send link** in either direction and optional Windows clipboard preview in the active phone UI.
- Host-side clipboard change detection uses Windows event notifications, **not busy polling**.
- Clipboard history is off by default and retained only as explicitly configured; do not collect clipboard contents in analytics/logs.
- Writing to or reading the iPhone system clipboard from Safari may need HTTPS, user gestures and/or prompts; provide manual copy/paste UI fallback, and never claim full background sync.

### 5.4 Security and privacy
- Pairing requires short-lived single-use code/QR **plus host approval**, or an equivalent sound confirmation flow.
- Authenticated device sessions, revocation, bounded input rates, and no untrusted unauthenticated input.
- Allow only local-network connections by default; document Wi-Fi guest/client isolation limitations.
- Never run arbitrary shell commands received from the phone. Only allowlisted host actions and explicitly user-configured macros later.
- No privileged service, no running as administrator by default. Windows secure desktop/elevated applications may not accept synthesized input.
- Browser HTTPS/TLS is a **release-blocking design decision** for sensitive transfers. A development-only HTTP LAN prototype can validate touchpad and protocol, but must not be treated as secure or shipped with sensitive transfer features enabled.
- Protect against cross-origin socket use, token leakage, replay, stale sessions, unintended exposure on public networks, oversized payloads and unrestricted uploads.

## 6. Post-MVP backlog

**Release 0.2:** Drag-and-drop layout editing, resizable widgets, persistent custom profiles, per-app context rules, richer gestures, media status, clipboard/link flow polished, easy host installer and updater.

**Release 0.3:** Explicit file/photo transfer both ways, bounded and authenticated, configurable download folder, transfer progress/cancellation, history with expiration.

**Release 0.4+:** Optional VS Code extension exposing debug/test status; plugin contracts for other apps; richer live widgets; import/export user layouts; optional native mobile client only if web platform limitations clearly justify it.

## 7. Recommended architecture

**Host:** C# on **.NET 10 LTS**; Windows tray shell (WinForms or minimal desktop UI), ASP.NET Core/Kestrel for local HTTP(S) and WebSocket; Windows API interop behind an `IInputController` abstraction. Split platform logic from transport and pairing code.

**Mobile:** React + TypeScript + Vite. Pointer Events for touchpad, with `touch-action: none` on the touch input surface. Carefully handle pointer capture/cancel, orientation and browser interruptions. Build layouts from reusable widgets.

**Communication:** Versioned typed JSON messages over WebSocket initially; HTTP endpoints for serving the client, pairing bootstrap and later file transfer. Support ping/heartbeat, reconnect, protocol errors, authorization checks and rate limits. Do not prematurely introduce a remote server/database.

**Suggested repository:**

```text
companion/
  docs/                     # PRD, architecture, security, decisions
  src/
    host/                   # Windows host + local server + tray
    web/                    # React / TS phone UI
    shared/                 # protocol schemas and examples
  tests/
    host/
    protocol/
    web/
  scripts/
  README.md
```

**Conceptual data path:**

```text
Mobile touch events ─▶ Input widget ─▶ WebSocket ─▶ Auth + validation
                                                     │
                                                     ▼
                                              Windows input adapter
                                                     │
                                                     ▼
                                              Windows mouse/keyboard

Active app / clipboard / media ─▶ Host event adapters ─▶ WebSocket ─▶ Mobile widgets
```

The WebSocket protocol must distinguish *high-frequency, lossy* motion events from *reliable* button up/down state transitions. Coalesce or drop stale movement, never drop button-release events. Make state cleanup safe on disconnect.

## 8. Initial protocol sketch (subject to change)

```json
{"v":1,"type":"input.pointer.move","seq":101,"dx":12.4,"dy":-3.7}
{"v":1,"type":"input.button","button":"left","state":"down"}
{"v":1,"type":"input.button","button":"left","state":"up"}
{"v":1,"type":"input.scroll","dx":0,"dy":-80}
{"v":1,"type":"context.active_app","appId":"code"}
{"v":1,"type":"transfer.text","text":"Example text"}
```

All inbound messages need schema validation, permissions and size/rate limits. Clipboard transfer messages require explicit feature opt-in and should not be implemented as unauthenticated commands.

## 9. Engineering milestones

### M0 — Technical feasibility spike
- Inspect actual dev environment and supported SDKs/tools.
- Minimal Windows host and mobile web client connected on the same LAN.
- Touch movement + click + right-click + scroll working from an iPhone Safari session.
- Observe touchpad smoothness, browser gesture conflicts, network disconnect behavior and performance.
- Validate QR URL discovery on the target Wi-Fi.
- Investigate and document at least two viable HTTPS/trusted-origin approaches that do not require the user to manually trust a self-signed certificate, including operational tradeoffs. Do not silently pick an insecure solution.
- Keep development-only network access clearly labeled; no shipping insecure authorization shortcuts.

**M0 exit:** A real phone controls the Windows cursor on a trusted test network; limitations and HTTPS strategy are documented.

### M1 — Minimum useful daily driver
- Tray UX and trustworthy onboarding/pairing.
- Polished touchpad, click, drag, scroll, basic keyboard/media shortcuts.
- Connection recovery; stable default layout and saved sensitivity.
- Context actions for at least two foreground apps.
- Text/link transfers using an HTTPS/trusted-origin approach as required.
- Security and regression tests, basic user-facing instructions.

**M1 exit:** Can use phone instead of mouse for a normal short Windows session without frequent workarounds.

### M2 — Personalized companion
- Widget layout editor, persistence, app profiles, user-chosen automation, quick Transfer Hub, richer host-to-phone state, installer/release packaging.

## 10. Acceptance criteria and measurement

- **Onboarding:** A first-time user can connect without installing an app on the phone or creating an account. Count required taps and failures.
- **Input:** Motion, tap click, right-click, scroll and drag work on iPhone Safari; release held buttons on disconnect and after pointer cancellation.
- **Responsiveness:** Aim to remain perceptually smooth on a typical home Wi-Fi network. Measure median and 95th-percentile end-to-end input latency before claiming numeric results. Instrument without logging pointer trajectories persistently.
- **Reliability:** Reconnect after transient local network loss, avoid duplicate commands and stuck buttons.
- **Context:** Switching foreground apps updates appropriate buttons without moving the touchpad during active use; manual override is respected.
- **Security:** Unknown LAN clients cannot inject input or read transferred content, and owners can revoke devices.
- **Compatibility:** Test Windows 10/11 and at minimum the target iPhone Safari version; other browsers require separate validation.

## 11. Decisions requiring validation, not assumptions

1. **Trusted HTTPS with near-zero-friction local discovery:** Local IP + self-signed certificate is not acceptable as final UX. Determine sustainable certificate/domain/discovery approach or adjust feature scope.
2. **iOS home-screen behavior:** Safari may offer Add to Home Screen without the same prerequisites as full PWA features. Secure-context requirements for clipboard APIs still apply.
3. **Drag UX:** Prefer explicit drag control as reliable baseline, add gesture-based drag after testing.
4. **Permissions and pairing:** Favor convenience without sacrificing authentication; no PIN permanently embedded in shared QR.
5. **Multiple devices:** Scope initial release to one active controller; design protocol so multiple trusted devices can be supported later.

## 12. Authoritative technical references

- Windows input and UIPI: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput
- Foreground window: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getforegroundwindow
- Foreground process: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowthreadprocessid
- Windows clipboard listener: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-addclipboardformatlistener
- Clipboard secure-context restrictions: https://developer.mozilla.org/en-US/docs/Web/API/Clipboard_API
- Pointer-event touch-action: https://developer.mozilla.org/en-US/docs/Web/CSS/touch-action
- PWA installation requirements: https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Guides/Making_PWAs_installable
- Safari 26 home-screen behavior: https://webkit.org/blog/17333/webkit-features-in-safari-26-0/
