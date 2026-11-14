# M0 report: technical feasibility spike

> **Update:** the owner has since tested M0 on a real iPhone. Pairing and the touchpad worked, and the
> phone connected despite the Public profile, because the firewall prompt created a Public allow rule.
> See the [M0.5 report](m0.5-report.md) for the results and follow-up changes. The text below is the
> original M0 report.

Date: 2026-11-02 · Environment: Windows 11 Home 10.0.26200 (x64), .NET SDK 10.0.403 (repo-local),
Node.js 24.20, headless Chrome for browser checks. **No iPhone was available, so nothing in this
report was tested on an iPhone.**

## Summary

The M0 vertical slice is implemented and verified end to end on this PC with simulated phones: a
WebSocket client, and real Chromium with iPhone-sized touch emulation. The path covers:

- phone touch surface
- QR pairing with approval on the PC
- authenticated WebSocket session
- relative cursor motion, clicks and scrolling via `SendInput`
- guaranteed button release

Validating on the real iPhone and LAN is the remaining M0 exit step, together with the HTTPS
decision.

## Verified on this PC

| What | Evidence |
|---|---|
| Everything builds; C# warnings are errors; TypeScript strict and lint clean | `npm run build`, `npm test` |
| Host logic: protocol contract, dispatcher guarantees, pairing, trust, limits, LAN rules | 80 unit tests pass |
| Host over a real WebSocket: pairing approve/deny/timeout/reuse, auth, input, release on drop, idle timeout, replacement, revocation and shutdown; protocol violations; size, rate and connection limits; Host and Origin guards | 28 integration tests pass (+1 opt-in) |
| Real `SendInput` accepts input (struct layout and P/Invoke) | Opt-in test run once with a zero-length move: passed. No visible mouse movement or clicks were made on this PC. |
| Web client: protocol contract, gestures, connection state machine (coalescing, ordering, backpressure, clamping, heartbeat, backoff, close-code handling), settings, URL token removal | 66 tests pass |
| Built host process, black box: console QR and pairing with matching codes, input, release on disconnect, re-auth, revoke, clean exit | `npm run smoke`: 14 checks pass |
| Real browser UI (Chromium, not Safari): token stripped from the URL; codes match; tap, two-finger tap, drag and two-finger scroll reach the host; the page doesn't scroll; drag lock released on page exit; reconnect with the stored credential; light and dark layout | `npm run check:browser`: 9 checks pass, with screenshots |
| LAN auto-detection | Picks `WiFi 192.168.1.18/24` and skips the WSL virtual adapter |
| Network profile detection | Reports the dev PC's Wi-Fi as **Public**; the host warns at startup |
| Host overhead | Loopback ping RTT p50 ≈ 0.3 ms, p95 ≈ 0.5 ms (50 pings). Same machine only: **not** a Wi-Fi or end-to-end latency figure. |

## Not verified (needs the real devices)

- **iPhone Safari:** touch feel, tap accuracy, edge-swipe and other gesture conflicts, `pointercancel` during
  Control Center, calls or locking, page lifecycle and reconnect, QR scanning, layout around the Safari toolbar.
- **Windows output:** real cursor motion and clicks, multi-monitor and DPI behavior, interaction with
  "Enhance pointer precision", UIPI with elevated windows. Windows 10 has not been tested.
- **LAN:** firewall prompt and network profile, third-party security software, Wi-Fi latency, jitter and
  power-save effects. No latency numbers exist yet. Measure with the Settings readout (checklist §7).

## Findings on this PC that affect the first real test

1. **The Wi-Fi profile is Public.** Windows Firewall will likely block the phone. Set the home network to Private and
   allow `Companion.Host` on Private networks only ([development.md](../development.md#connecting-a-real-iphone)).
2. **"Enhance pointer precision" is on** (`MouseSpeed=1`), so Windows accelerates injected motion on top
   of the phone's acceleration. The defaults may need tuning; compare with it off.
3. **A corporate VPN/endpoint-security client** is running, with firewall filter drivers installed. If the phone
   can't connect, try with the VPN disconnected.
4. **.NET 10 is not installed system-wide.** The SDK lives in `.dotnet/` (git-ignored) and the npm scripts use it.
   For IDE support, install it with `winget install Microsoft.DotNet.SDK.10`.
5. **The PowerShell script execution policy is Restricted**, so all tooling is Node scripts (`npm run …`).

## Defects the tests caught and that are fixed

- A shared rate budget let a motion flood close the session on the next button press. Motion and control
  messages now have separate budgets: motion is dropped, control messages are never dropped.
- Motion beyond the per-message limit was split, but the remainder waited for the next finger movement.
  It now goes out on the next frame.
- The network-profile probe could crash the host when built-in COM is disabled, and couldn't read
  adapter IDs through late binding. It now uses a typed vtable call and fails safe to "unknown".

## Security status

The development transport is deliberately limited and labeled: the host refuses to start without
`--insecure-dev-http`, and the phone shows a "DEV · HTTP" badge.

- Pairing needs a single-use 5-minute QR token **and** approval on the PC, with a matching 6-digit code.
- Device trust is in memory only and expires after 12 hours.
- One controller at a time. The host listens on loopback plus one private LAN address and accepts only
  same-subnet peers, the expected Host header and its own Origin.
- Messages and rates are bounded.
- No clipboard or file features exist.

What HTTP cannot protect against (sniffing, MITM, script injection) is listed in
[security.md](../security.md).

## Trusted HTTPS

See [https-trusted-origin.md](https-trusted-origin.md). The recommended safest route without manual
certificate trust is **per-installation subdomains with publicly trusted wildcard certificates via ACME
DNS-01**, the "plex.direct" model, with keys kept on the PC. The researched alternative is a static
HTTPS client with a WebRTC data channel pinned by a fingerprint in the QR code.

**Decision needed:** whether the project will own a domain and run a small DNS/ACME service.

## Next steps

**M0 exit (needs you):**

1. Make the home network Private.
2. Run `npm run dev` and work through [the iPhone checklist](../iphone-safari-test-checklist.md).
3. Record the RTT and feel notes.
4. Choose the HTTPS direction.

**Proposed M1 backlog:**

- Tray app replacing the console: QR window, approval dialog, device list with revoke.
- Persistent trust store (DPAPI) with revocation.
- Keyboard, media keys and quick actions.
- Foreground-app detection with two context profiles.
- Re-detecting the address when the network changes.
- The HTTPS spike, then the implementation, then text/link transfer.
- Gesture drag and acceleration tuning, after device results.
- CI on a Windows runner (build, tests, smoke).
