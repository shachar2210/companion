# Security (M0)

> **M0 is a development build.** Its transport is plain HTTP + WebSocket on the local network.
> The host refuses to start unless you pass `--insecure-dev-http`, and both the console and the phone
> UI label the session as insecure. Do not use it on networks you do not trust, and do not add
> clipboard, file or other sensitive features until trusted HTTPS exists ([https-trusted-origin.md](https-trusted-origin.md)).

## What is protected

| Threat | Mitigation | Tested by |
|---|---|---|
| Unknown device on the LAN injects input | No input before authentication; pairing needs a single-use, 5-minute, 128-bit token from the QR **and** approval on the PC | `SessionTests`, `GuardTests`, smoke test |
| Someone races the legitimate phone with a leaked QR | Token is consumed on first use; PC prompt shows device name, IP and a 6-digit code that must match the phone | `PairingServiceTests`, smoke test |
| Replaying an old QR / token | Single use, short expiry, only one valid token at a time | `PairingServiceTests` |
| Guessing a device credential | 256-bit secret, stored as a SHA-256 hash, compared in constant time | `DeviceRegistryTests` |
| Stale or forgotten devices | In-memory trust, 12 h expiry, gone on host restart; `R` revokes all and disconnects | `SessionTests` |
| Another web page on the phone drives the socket (cross-site WebSocket hijacking) | `Origin` must be the host's own origin; credential lives in this origin's storage only | `GuardTests` |
| DNS rebinding from a malicious site in a browser on the LAN | `Host` header allowlist (host's own IP/loopback names + port) | `GuardTests`, smoke test |
| Exposure beyond the LAN | Listens only on loopback and the detected private LAN address (never 0.0.0.0); peers must be in the same subnet; private ranges only | `LanAddressingTests` |
| Clickjacking / framing the controller | `X-Frame-Options: DENY`, CSP `frame-ancestors 'none'` | `GuardTests` |
| Script injection into the page | CSP `script-src 'self'` with no inline scripts; device names are rendered as text | smoke test |
| Terminal spoofing through the device name | Control, bidi-override and zero-width characters rejected before display | contract fixtures |
| Oversized or malformed messages, floods | 1 KB messages, depth limit, strict validation, per-connection rate limits, max 8 connections | `GuardTests`, contract fixtures |
| Stuck buttons | Lease-based release on every session end path (see architecture.md) | `InputDispatcherTests`, `SessionTests` |
| Arbitrary command execution | The protocol has no command message; the host only maps validated input to mouse events | contract fixtures (`shell.exec` rejected) |
| Credentials in logs | Records redact secrets in `ToString`; error details never echo client input | `ProtocolContractTests`, `DeviceRegistryTests` |

## What is NOT protected in M0

- **Passive eavesdropping and active tampering on the LAN.** Without TLS, anyone who can observe or
  intercept traffic (shared Wi-Fi, ARP spoofing, a compromised router) can read the pairing token and
  device secret, hijack the session, or **inject code into the page**. This is why M0 is dev-only.
- **Malware on the PC or the phone.** Out of scope.
- **Physical access to an unlocked, paired phone.**
- **Wi-Fi without client isolation is assumed.** Guest networks often isolate clients (the phone can't
  reach the PC); that is a connectivity limit, not a protection.
- **No privilege boundary inside the PC.** The host runs as the user (not elevated, by design).
  Windows blocks injected input into elevated windows (UIPI) and the secure desktop.

## Network exposure checklist

- Windows Firewall: allow `Companion.Host` on **Private** networks only. Never on Public.
- Set your trusted home network's profile to **Private** (this PC's Wi-Fi is currently Public; the host warns at startup).
- Third-party security or VPN software may block or reroute LAN traffic.
- Stop the host (`Q`) when you are not testing; trust is forgotten on exit.

## Rules for later milestones

1. No sensitive transfer (clipboard, text, files) over a non-secure transport, ever.
2. Persistent device trust only with revocation UI and an expiry.
3. Keep the pairing approval on the PC; never embed a long-lived secret in a shareable QR code.
4. Keep the "no arbitrary commands" rule: only allowlisted actions and user-configured macros.
