# Security (M0 → M1.0a)

> **Two transports.** With `--tls-cert`/`--tls-key` the host serves HTTPS/WSS with a publicly trusted
> certificate ([s1-https.md](s1-https.md)). With `--insecure-dev-http` it serves the unencrypted
> development transport described in the M0 notes below. It never falls back from one to the other.

> **The development transport is plain HTTP + WebSocket on the local network.** The host refuses
> to start without a transport choice, and both the console and the phone UI label the session as
> insecure. Do not use it on networks you do not trust. It never gets clipboard, keyboard or other
> sensitive features: the host enforces this (feature gating, below), with no exceptions.

## M1.0a: the foundation for sensitive features

| Threat | Mitigation | Tested by |
|---|---|---|
| A credential that crossed the LAN in clear text becomes lasting trust | Only devices paired **over HTTPS** are saved. The development transport never reads or writes the trust store; its trust stays in memory, 12 h from pairing, gone on restart. The phone's HTTP and HTTPS credentials live in different origins anyway | `TrustTests.The_development_transport_never_stores_trust…`, `DeviceRegistryTests.Devices_paired_without_TLS_are_never_stored` |
| Trust file read or changed by someone else | `%LOCALAPPDATA%\Companion\trusted-devices.dpapi`, encrypted with DPAPI for the current Windows user, with a per-file purpose (entropy) so one Companion file can't be swapped for another. It holds id, name, SHA-256 of the secret (never the secret), paired-at and last use. Any change makes decryption fail | `DpapiStoreTests` |
| Damaged or tampered trust file | Nothing is trusted partially: an unreadable file, or one bad entry, means **no device is trusted**, a console warning, and the file moved aside to `.unreadable` | `DpapiStoreTests`, `DeviceStoreFormatTests`, `DeviceRegistryTests` |
| Forgotten devices keep access | Trust ends after **90 days without use**. Last use is saved at most every 12 h (fewer disk writes), so after a restart expiry can come up to 12 h early, never late | `DeviceRegistryTests` (fake clock), `TrustTests.A_stored_device_unused_for_90_days…` |
| A lost phone stays trusted | **X** then the device number revokes one device: it is removed and saved first, then its session is closed with `4007` (releasing its buttons). A session racing to authenticate rechecks trust after activation. **R** still revokes all | `TrustTests.Revoking_one_device…`, smoke test |
| A revocation undone by a restart because it couldn't be saved (SEC-1) | Saves are atomic and durable (temp file, write-through, one `MoveFileEx` replace). "Revoked" is shown only once the save succeeded. If it fails: **all trust is suspended in this process** (every session closed; phones not revoked get `1001` and keep their credential; no pairing), and the old file is made unusable (delete → rename → empty in place), so a restart trusts no one. If all of that fails, the console shows **REVOCATION NOT DURABLE** with a recovery procedure, and Q asks for confirmation. Saving is retried every 10 s; success resumes trust | `DeviceRegistryTests` (failure injection), `RevocationDurabilityTests` (real files held open or blocked, host restarts) |
| Silent eviction of a trusted device | At most **4 devices**. A full PC shows the list and issues no pairing code until one is revoked; approving a pairing that lost the race for the last slot is refused (`4004`) | `TrustTests.A_full_PC…`, `TrustTests.Approving_a_pairing_after…` |
| Keyboard or clipboard over unencrypted HTTP | **Feature gating on the host:** features only for TLS sessions, of devices paired over TLS, from this PC or an approved network. Every message type declares the feature it needs; a message needing a missing feature closes the session (`4009`). No feature exists yet, so `session.ready.features` is always empty | `FeaturePolicyTests`, `MessageGateTests`, contract fixtures |
| Host reachable on a café or hotel network | **Approved networks:** the LAN listener only runs on networks approved on the PC, recognized by the Windows network ID (derived from the network's signature, e.g. the gateway's MAC address), not by its name or Public/Private category. Unapproved or unidentifiable networks: this PC only | `LanAccessPolicyTests`, `ApprovedNetworksTests` |
| The PC moves to another network while the host runs | The host re-verifies on every Windows network event and every 5 s. If the address left its adapter, Windows cannot identify the network, or it is not approved, LAN access closes at once: new LAN connections are dropped **before TLS**, open LAN sessions are closed (`1001`, buttons released). It reopens only on the same address and an approved network ID. No firewall rule, router setting or network profile is changed | `LanAccessMonitorTests`, `LanAccessTests` |
| Floods and oversized messages starving input | 1 KB frames before authentication; afterwards 32 KB frames, but each message must fit its type's limit (1 KB for all current types). Separate budgets for motion (dropped), control, keyboard and transfer (each closes when exceeded) | `MessageLimitTests`, `MessageGateTests`, `SessionTests` |
| Spoofing the console through a network name | Wi-Fi names come from whoever runs the network; control and bidi characters are replaced before display or storage | `DisplayTextTests` |

**Not protected in M1.0a (known limits):**
- **Network IDs are not cryptographic.** An attacker who clones your Wi-Fi name *and* your router's
  MAC address could make Windows treat their network as yours. They would still need a paired
  phone's credential (or your approval at the PC) to do anything, and over HTTPS they can't read it
  from the air.
- **Other software running as you** can read the DPAPI files, like any of your data. Out of scope,
  as before.
- **A revocation that can't be made durable at all.** If writing, renaming, deleting and emptying
  the trust file all fail, a crash, Ctrl+C or a closed console window (which can't ask for
  confirmation) leaves the old file usable. Delete it before starting the host again, as the console
  instructs. Until then the running host trusts no one ([m1.0a-report.md](m1.0a-report.md#sec-1-durable-revocation-found-2026-11-03-fixed-before-the-merge)).
- **Network changes reopen automatically only for the same address.** A new DHCP address, or a new
  network, needs a host restart (and an approval, for a new network).

## M0 notes

## What is protected

| Threat | Mitigation | Tested by |
|---|---|---|
| Unknown device on the LAN injects input | No input before authentication; pairing needs a single-use, 5-minute, 128-bit token from the QR **and** approval on the PC | `SessionTests`, `GuardTests`, smoke test |
| Someone races the legitimate phone with a leaked QR | Token is consumed on first use; PC prompt shows device name, IP and a 6-digit code that must match the phone | `PairingServiceTests`, smoke test |
| Replaying an old QR / token | Single use, short expiry, only one valid token at a time | `PairingServiceTests` |
| Guessing a device credential | 256-bit secret, stored as a SHA-256 hash, compared in constant time | `DeviceRegistryTests` |
| Stale or forgotten devices | Development transport: in-memory trust, 12 h expiry, gone on host restart; `R` revokes all and disconnects (HTTPS: see M1.0a above) | `SessionTests` |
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

## Network exposure

### Why the phone connected on a "Public" Wi-Fi profile (M0.5 review)

On first start, Windows Defender Firewall showed its "Allow access" prompt for `Companion.Host.exe`.
That prompt pre-ticks the profile of the current network, which was Public, so clicking Allow created
two "Query User" inbound allow rules (TCP and UDP) for that exe on the **Public profile only**. No
setting had to be changed.

Consequences:

- Whenever the host runs on *any* network Windows treats as Public (cafés, hotels), devices on that
  network can reach the pairing page and socket. Pairing still needs your approval on the PC, and
  input still needs a paired device. But this build is unencrypted, so only run it on networks you trust.
- If you later mark the home network Private, that rule no longer applies and Windows asks again.
- Rules are per exe path: a Release build or another folder gets its own prompt.

The host now reads its firewall rules and the network profile at startup and says exactly this,
instead of guessing that the firewall "probably blocks" the phone. No change is required. The
optional tighter setup is: home network set to Private, the host allowed on Private only, and the
Public rule removed.

### What is enforced (verified on the dev PC's real LAN, M0.5)

Checked against the real host exe on the LAN address, in dry-run mode:

| Check | Result |
|---|---|
| Listening sockets | Only `127.0.0.1` and the LAN IP (`192.168.1.18`): no `0.0.0.0`, VPN or virtual adapters |
| Page via the LAN IP | 200, with CSP and security headers |
| Foreign `Host` header (DNS rebinding) | 400 |
| WebSocket with a foreign `Origin` | 403; with the host's own Origin: 101 |
| Wrong pairing token / forged credential / input without auth | Closed 4003 / 4002 / 4000; nothing reached the input layer |
| Refuses to start without `--insecure-dev-http` | Exit code 2 |
| Request from WSL 2 (VM address 172.24.x.x) | **Allowed**: Windows NAT rewrites VM traffic to the PC's own LAN address, so the host sees it as the PC itself (see below) |

**What the subnet check means.** It rejects routed traffic from other networks. It cannot tell the PC from
software NAT'd behind it: WSL 2, Docker or Hyper-V NAT VMs, Internet Connection Sharing. That's
acceptable because such software already runs on your PC as you. Authentication, not the subnet
check, is what keeps unknown devices out. It also admits every device on the same subnet by
design. That's why pairing needs a single-use token *and* approval with a matching code.

### Checklist

- Run the host only on networks you trust; this build is unencrypted.
- Optional: home network Private, firewall rule for Private only.
- Third-party security or VPN software may block or reroute LAN traffic.
- Stop the host (`Q`) when you are not using it. Development-transport trust is forgotten on exit;
  HTTPS trust is kept until revoked (X/R) or unused for 90 days.

## Rules for later milestones

1. No sensitive transfer (clipboard, text, files) over a non-secure transport, ever. Enforced by
   feature gating since M1.0a: a new sensitive message type must declare its feature.
2. Persistent device trust only with revocation and an expiry (done in M1.0a: X/R, 90 days).
3. Keep the pairing approval on the PC; never embed a long-lived secret in a shareable QR code.
4. Keep the "no arbitrary commands" rule: only allowlisted actions and user-configured macros.
