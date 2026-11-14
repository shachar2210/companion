# S1: HTTPS/WSS with a free hostname (personal use)

Status: **done** (2026-11-03), on branch `s1-https-wss`, and **verified on the owner's iPhone**.
Zero cost, for the owner's PC and iPhone only (see [m1-plan.md](reports/m1-plan.md) §3 for the design and
the provider comparison).
Facts marked † change over time.

## What it is

- A free dynv6 hostname, `<name>.dynv6.net`. Its only record is an **A record with the PC's private
  LAN IPv4 address**; there is no AAAA record and no port forwarding. Phones resolve the name through
  public DNS, then connect directly to the PC on the LAN.
- A **publicly trusted Let's Encrypt certificate** for that name, obtained through the DNS-01 challenge
  (a temporary `_acme-challenge` TXT record). The private key never leaves the PC. Nothing is
  installed on the iPhone.
- The host serves the page and the control socket over **HTTPS/WSS** on its usual port, under the
  certificate's name. Without a certificate it still offers the unencrypted development transport,
  but only with `--insecure-dev-http`. It never falls back from one to the other.

## Where things live (all outside the repository)

| What | Where | Protection |
|---|---|---|
| dynv6 API token | `%LOCALAPPDATA%\Companion\S1\dynv6-token.dpapi` | DPAPI, this Windows user only |
| acme.sh 3.1.6, ACME accounts, issued certificates | WSL: `~/companion-s1/` | Folders `700`, files `600`, the WSL user only |
| Certificate and key for the host | `%LOCALAPPDATA%\Companion\S1\cert\fullchain.pem`, `key.pem` | Only this Windows user; no inherited permissions |
| Scripts | `%LOCALAPPDATA%\Companion\S1\` | Owner's profile |

**The S1 scripts:**
- `Save-Dynv6Token.ps1`: enters the token at a hidden prompt.
- `Set-Dynv6Address.ps1`: sets the A record to the PC's Wi-Fi address only.
- `Invoke-Acme.ps1`, `acme-run.sh` and `dns_companion_dynv6.sh`: issue or renew the certificate.
- `Install-S1Cert.ps1`: copies the certificate to Windows and checks it.

**How the token is protected:**
- It never appears in command lines, logs, files in plain text or the repository.
- It reaches WSL on standard input and reaches `curl` through a config on standard input.
- acme.sh's bundled dynv6 plugin would put it in `curl`'s argument list, so a small hook replaces it.

## Running the host with HTTPS

```powershell
npm.cmd run dev -- --tls-cert "$env:LOCALAPPDATA\Companion\S1\cert\fullchain.pem" --tls-key "$env:LOCALAPPDATA\Companion\S1\cert\key.pem"
```

The console shows the certificate's validity and whether the hostname points at this PC. The host
refuses to start with an expired or mismatched certificate.

## How the host serves TLS, and what Windows does

- **Key loading:** the PEM key is re-imported in memory into a key Windows' TLS stack (SChannel) can
  use. That temporary key is deleted when the host exits normally (Q or Ctrl+C). If the process is
  killed, a DPAPI-protected key file can remain in the user profile.
- **No store writes by .NET:** the certificate context is built **offline, without extra
  certificates**. Given intermediates it cannot complete offline, .NET would add them to the user's
  certificate store; this way it never writes to a store.
- **Windows' own chain building:** the first HTTPS handshake made Windows itself fetch the missing
  public certificates from Let's Encrypt:
  - It **cached YE1 and Root YE (cross-signed by ISRG Root X2) in the user's "Intermediate
    Certification Authorities" store**, as it had cached other public intermediates there before.
  - Its **automatic root update installed ISRG Root X2** from Microsoft's trusted root list.

  This is standard Windows behavior and adds no trust that Windows did not already extend.
- **What the server sends:** the leaf, YE1, and Root YE cross-signed by ISRG Root X2. OpenSSL
  verifies this chain ("Verify return code: 0") against the Mozilla root bundle. A phone that trusts
  ISRG Root X2 can build it even if it doesn't trust the new Root YE yet.†
- **Protocol:** HTTP/1.1 only, as before, so the WebSocket keeps a TCP connection of its own.
- **Guards:**
  - Host and Origin must match the certificate's name (loopback names stay allowed for local
    tools); the LAN IP is refused, since it would fail the certificate check.
  - The CSP allows only `wss://` to that name.
- **Client label:** the status bar shows a green **HTTPS** badge instead of **DEV · HTTP**.

## Renewal (manual for now)

**Lifetime:** Let's Encrypt certificates last 90 days today: 64 days from February 2027, 45 days
from February 2028.† The host warns 14 days before expiry. There is **no scheduled task or cron job**:
nothing renews unattended.

**Steps:**
1. Renew through DNS-01:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Companion\S1\Invoke-Acme.ps1" -Mode production -Action renew
   ```
   acme.sh follows Let's Encrypt's renewal window. Exit code 2 with "Skipping" means the
   certificate is not due yet.
2. Copy it to Windows and verify it:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Companion\S1\Install-S1Cert.ps1"
   ```
3. Restart the host. It loads the certificate at startup only.

**If the PC's IP address changes: automatic since 2026-11-04 (M1.0b)**

At startup, a host with HTTPS for a `*.dynv6.net` name points that name's A record at its LAN address.

**When it acts:**
- Only on a LAN endpoint whose network Windows identifies as one you approved, and only while LAN access
  is open (the address is still on its adapter). On an unknown or unapproved network it does nothing.
- Only a private (RFC 1918) IPv4 address is ever sent, and only as the zone's A record.
  - The request body is exactly `{"ipv4address":"…"}`, so no AAAA and no other record is created.
  - The zone must be the certificate's hostname.

**What it calls:**
- Nothing, if the name already resolves to this PC.
- One read, if dynv6 already has the address and resolvers are only catching up.
- Otherwise a read, one update and a read to check.
- Afterwards it checks every 10 s, for up to 3 minutes, that the system resolver returns this PC's
  address, and says so in the console.

**The token:** it is read from `%LOCALAPPDATA%\Companion\S1\dynv6-token.dpapi`, the file
`Save-Dynv6Token.ps1` writes, encrypted with DPAPI for this Windows user. It only ever goes in the
HTTPS Authorization header. It never appears in arguments, logs, console messages or errors; errors
carry an HTTP status code only.

**Failures:**
- dynv6 unreachable, rate-limited or failing: the host retries after 30 s, 1, 2, 5 and then every
  10 minutes.
- A rejected token or an unknown zone: no retry until the host restarts.

**While running:** the listener is bound to the address the host started with.
- A new DHCP address closes LAN access, and the console says to restart the host. The restart then
  updates DNS.
- If the approved network comes back with the same address, the host checks DNS again.

**Turned off:** with `--no-dns-update`, in `--dry-run`, on loopback, and when the token file is missing
or unreadable (the console says which).

**Code and tests:** `DnsAddressKeeper`, `Dynv6Provider` and `PowerShellSecretFile`, tested with a fake
provider, a fake HTTP handler and a fake resolver. No test reaches dynv6 or changes real DNS.

**Console lines:**

| Line | Meaning |
|---|---|
| `DNS  <name>.dynv6.net points to this PC (…)` | Nothing to do |
| `DNS  updated … on dynv6: old → new (this PC)` | Changed; then `DNS: … now resolves to this PC: phones can connect` |
| `DNS: … already has … ; waiting for DNS caches` | dynv6 is right; resolvers lag (TTL 60 s) |
| `DNS  not updating …: this PC isn't verified on an approved network` | Unknown or unapproved network: nothing sent |
| `DNS: could not reach dynv6 … retrying later` / `… rejected the token (HTTP 401)` | See recovery below |
| `DNS: dynv6 has … but this network's DNS still returns no address for it …` (M1.4) | dynv6 is right, but this network's resolver answers with nothing: most likely DNS rebinding protection. See [connection-troubleshooting.md](connection-troubleshooting.md) |
| `DNS: … still resolves to <old>, not <new>, after 3 minutes` (M1.4) | A cache still holds the old address; it clears within minutes |

**Recovery:**
1. If the host can't update the record (no internet, dynv6 down), it keeps retrying. You can also set
   the record by hand:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Companion\S1\Set-Dynv6Address.ps1" -Address <this PC's Wi-Fi IPv4>
   ```
   The script refuses any address that isn't private and on this PC's Wi-Fi adapter.
2. "rejected the token" or "token can't be used": save the token again with `Save-Dynv6Token.ps1`
   (hidden prompt), then restart the host.
3. "still resolves to <old>": wait a minute more. "returns no address": the network's DNS filters
   private addresses; see [connection-troubleshooting.md](connection-troubleshooting.md). The PC and the
   iPhone can use different resolvers, so test on the iPhone too.
4. A DHCP reservation on the router avoids address changes altogether (your choice).

**History:** DHCP moved the PC from 192.168.1.18 to .20 on 2026-11-03, and to .21 on 2026-11-04. Both
were fixed with `Set-Dynv6Address.ps1` before the automatic update existed. Each time, only the A
record changed and no AAAA record appeared. dynv6's name server, 8.8.8.8 and 1.1.1.1 all returned the
new address afterwards.

## Results (dev PC, 2026-11-03)

- **Certificates:** Let's Encrypt staging, then production, issued through DNS-01 at zero cost.
- **After each issuance:**
  - no TXT record left;
  - the A record unchanged (private IPv4 only), and no AAAA record;
  - no plaintext token copies in WSL or on Windows;
  - no cron entries, no profile changes, and the acme.sh tree still clean at the signed commit.
- **Tests:** all pass:
  - **.NET:** 159 tests (157 passed, 2 opt-in skipped);
  - **web:** 108 tests;
  - **smoke:** 15 checks;
  - **browser check:** 18 checks over HTTP, and **19 over HTTPS/WSS with the real certificate**
    (headless Chrome with the hostname mapped to loopback).
- **Real iPhone (owner, 2026-11-03):**
  - Safari opened the page over HTTPS with no certificate warning, and the socket connected over WSS.
  - QR pairing worked.
  - The touchpad and gestures felt normal, with no regressions noticed.
  - iCloud Private Relay on and off was not reported separately.

## Limitations and remaining work

- **Scope:** personal use only. Each user would need their own free account and token; distribution
  needs the design in [m1-plan.md](reports/m1-plan.md) §3.10.
- **dynv6:**
  - **Policy:** it may delete accounts whose IP address rarely changes. The startup DNS check
    notices; recovering means a new name and pairing again.
  - **Exposure:** the hostname appears in public Certificate Transparency logs, and its A record
    publishes the PC's private IP.
- **Renewal tooling:** it depends on WSL and acme.sh, and the token sits in acme.sh's environment
  while a renewal runs (readable only by the WSL user).
- **Built in M1.0a** (branch `m1.0a-foundation`): persistent DPAPI trust for devices paired over
  HTTPS, per-device revoke, feature gating, per-type message limits and budgets, approved networks.
  Keyboard and clipboard are still not built.
- **Not yet built (M1.0b):** built-in renewal, and the certificate swapped without a restart.
  A-record updates on startup were built on 2026-11-04 (see above).
