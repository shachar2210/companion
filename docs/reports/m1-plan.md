# M1 plan: architecture and product proposal

Status: **draft for review**, written 2026-11-02, revised 2026-11-03 after the owner's review
(zero-cost requirement; approved decisions in §14). S1 is done and verified on the owner's iPhone ([s1-https.md](../s1-https.md)). M1.0a is done and verified on the iPhone, including the SEC-1 fix ([m1.0a-report.md](m1.0a-report.md)). M1.1 (text and clipboard) is done and verified on the iPhone ([m1.1-report.md](m1.1-report.md)). M1.2 (keyboard and actions) is in progress on branch `m1.2-keyboard`: the S2 keyboard lab is ready for the iPhone run ([s2-keyboard-lab.md](../s2-keyboard-lab.md)), and the host and phone foundations that don't depend on Safari are built and tested ([m1.2-keyboard.md](../m1.2-keyboard.md)); the text capture and keyboard UI wait for the S2 results.
Baseline: commit `a09be6a` (M0.5 refinements). Facts marked † are policies or browser behavior that
change; re-check them before relying on them.

**Preserved unchanged in all of M1:**
- the pointer path, its defaults and gestures: motion math, Instant/Exact/Off, scroll zone, pinch;
- the reliability invariants: lossy motion, reliable buttons, release on every session end.

Every phase re-runs the existing tests and a short touchpad check on the iPhone.

## 0. Summary

1. **Secure transport comes first, at zero cost.** Split M1.0:
   - **M1.0a** adds TLS with a free certificate (below), persistent device trust, host-enforced
     feature gating, the message limits and separate rate budgets that transfers need, and approved networks.
   - **M1.0b** automates certificate renewal and address updates for personal use.

   Keyboard and clipboard are built and tested over TLS from M1.0a on. Infrastructure for public
   distribution is decided later (§3.10).
2. **HTTPS for now: a free dynamic-DNS hostname and Let's Encrypt.** The hostname's A record points
   at the PC's private IP. The host gets a certificate through DNS-01, using your own token at the
   provider, and keeps the key. Nothing is bought, no relay runs, and all traffic stays on the LAN.
   - Provider: dynv6 (recommended for S1), DuckDNS as the fallback; deSEC has suspended new free names (§3.3).
   - No provider documents private addresses, so the S1 experiment (§9.1) tests that first.
   - The origin is the hostname, so a new IP no longer means pairing again.
3. **Keyboard:**
   - **Text:** goes out as Unicode injection (`KEYEVENTF_UNICODE`). On the phone it is captured by a
     mirror buffer, a text field whose changes are diffed into edits. That copes with autocorrect,
     predictions, swipe typing and dictation without depending on iOS event types.
   - **Special keys and shortcuts:** sent as virtual keys. A shortcut is one atomic batch, so no
     modifier can stick.
4. **Clipboard and text transfer:**
   - Only explicit, user-initiated transfers in both directions, with no background sync and no history.
   - Text up to 256 KB.
   - Known Windows privacy markers (set by many password managers) are respected, as a best effort.
   - No content ever appears in logs.
5. **Actions:** a closed set of typed action kinds, validated on the host. M1 implements only `keys`.
   Nothing can express command execution; privileged kinds will need approval on the PC.
6. **UI:**
   - Keep the large touchpad.
   - Replace the 88 px Left/Drag lock/Right row with a slim dock (keyboard, transfer, shortcuts,
     compact mouse buttons).
   - Keep the pad usable while the iOS keyboard is open.
   - Make it a Home Screen web app once the HTTPS hostname is settled (the origin then stays the same).
7. **Order (approved):** the S1 HTTPS experiment (§9.1) and two short spikes, then M1.0a, then
   **transfer before keyboard**, then shortcuts and UX polish. M1.0b runs alongside.

Section 14 lists what was approved on 2026-11-03 and the decisions still open.

## 1. Assessment of the current codebase

The M0/M0.5 structure carries M1 well:
- pure, cross-platform logic in `Companion.Core`;
- Win32 adapters in `Companion.Windows`;
- I/O and composition in `Companion.Host`;
- shared contract fixtures in `src/shared/protocol`;
- pure web modules (`gestures`, `connection`, `protocol`) with thin React components.

M1 extends these; it does not replace any of them.

| Area | Today | Reused as is | Needed for M1 |
|---|---|---|---|
| Server (`CompanionServer`) | Kestrel on loopback plus one LAN IP, HTTP only. Host allowlist from the IP; CSP `connect-src ws://`; Origin must start with `http://` | Pipeline, guard, static files, cache rules | TLS endpoint with a certificate selector (renewal without restart). Allowlists and CSP for the HTTPS name. Re-listen when the IP changes |
| Connection (`ControlConnection`) | Phases, single receive buffer of 1 KB (`MaxClientMessageBytes`), reliable/lossy rate budgets, strict `seq` | State machine, heartbeat, close semantics | Frame limit 1 KB before authentication, larger after, per message type. Feature gating per session. A keyboard budget (reliable messages share 30/s today and exceeding it closes the session). Transfer handling. A send queue that keeps pongs ahead of large frames |
| Protocol (`ClientMessageParser`, fixtures) | Typed, range-checked fields; errors never echo input; C# and TS contract tests | Parser style, fixture-first workflow | New types (§7): text validation (well-formed UTF-16, no NUL), key tables |
| Input (`InputDispatcher`, `InputLease`) | One owner; held buttons tracked; release on every end path; slow-call timing | Lease, lock, release paths | Keyboard operations in the same lease and lock (mouse and keys stay ordered). Explicitly held keys tracked like buttons |
| Win32 (`Win32InputController`) | SendInput mouse; `BuildZoom` builds one atomic Ctrl+wheel batch as a pure, tested function | The `BuildZoom` pattern | Pure keyboard batch builders (Unicode text, VK chords). A clipboard adapter |
| Pairing and trust (`PairingService`, `DeviceRegistry`) | QR token plus PC approval with a matching code; trust in memory for 12 h; SHA-256 hashes of 256-bit secrets | Pairing flow and credential format | Persistent store (DPAPI), per-device revoke, expiry by inactivity, last seen |
| Console (`ConsoleUi`) | Y/N approval; P/D/R/Q keys; queued output | Through M1.2 | Tray shell later (decision 13) |
| Web client | `HostConnection` with coalescing, flush before reliable messages, backpressure at 8 KB buffered, reconnect. `main.tsx` already picks `wss` on HTTPS pages | All | `text`/`key`/`transfer` methods. Features from `session.ready`. Keyboard and transfer panels. Dock |
| Credentials (`credentials.ts`) | localStorage, keyed by the origin = IP:port, so a new IP means pairing again | Format | Stays; the stable HTTPS name fixes the origin problem |
| Tests | 138 .NET (2 opt-in), 106 web, smoke 15, browser 18 | All | TLS, gating, persistence, keyboard, transfer, canary "no content in logs" tests |

Things to verify early because they could change the keyboard design (spike S2):
- **The pad keeps the keyboard open.** The touchpad calls `preventDefault` on `pointerdown`. That
  should stop it from blurring a focused text field, but it hasn't been checked on iOS.
- **Releasing on blur doesn't misfire.** `App.tsx` releases everything on `window` blur. Focusing a
  field inside the page shouldn't blur the window; check that it doesn't.

## 2. Proposed architecture

```text
 iPhone (Safari, later Home Screen web app)        Windows PC: Companion.Host (one process, runs as the user)
┌──────────────────────────────────────┐        ┌─────────────────────────────────────────────────────────┐
│ Touchpad ── gestures.ts (unchanged)  │        │ Kestrel HTTPS ◀── CertificateManager (store, renewal)   │
│ KeyboardPanel ── compose/diff.ts     │ wss:// │   └ /ws ── ControlConnection ── FeaturePolicy           │
│ KeyStrip, ShortcutStrip ── actions/  │──────▶ │         ├ input.*     ─▶ InputDispatcher ─▶ Win32 mouse+keys│
│ TransferSheet ── transfer.ts         │        │         ├ action.run  ─▶ ActionValidator ─▶ ActionExecutor  │
│ HostConnection: lossy/reliable lanes,│◀────── │         └ transfer.*  ─▶ TransferService ─▶ Win32Clipboard  │
│   transfers, features                │        │ DeviceStore (DPAPI) · PairingService · ConsoleUi/TrayUi │
└──────────────────────────────────────┘        └──────────────────────────────┬──────────────────────────┘
                                                      provisioning only: setup,  │ HTTPS, outbound
                                                      IP change, renewal         ▼
                                     ┌───────────────────────────────────────────────────────────┐
                                     │ IDnsProvider: free dynamic DNS now (your token):           │
                                     │ A record + _acme-challenge TXT. A relay only later.        │
                                     └───────────────────────────────────────────────────────────┘
                                     Let's Encrypt validates the TXT record. Input and transfers never leave the LAN.
```

| Component | Project | Responsibility |
|---|---|---|
| `FeaturePolicy` | Core | Which features a session may use: keyboard and clipboard only over TLS or from loopback |
| Key table and validation | Core | Protocol key names → abstract keys; chords and limits; shared with fixtures |
| `ActionValidator` and definitions | Core | Closed set of action kinds; per-kind rules; capability tiers (§6) |
| `TransferAssembler` | Core | Parts, size and time limits, cancellation; one transfer per direction |
| `ClipboardPolicy` | Core | Decides from format flags whether clipboard text may leave the PC |
| `DeviceRegistry` + `IDeviceStore` | Core + Windows | Persistent trust; the store is DPAPI-encrypted (Windows) or in memory (tests) |
| Keyboard batch builders | Windows | Pure functions like `BuildZoom`: Unicode runs, VK chords, edits (Backspace × n + text) |
| `Win32Clipboard` | Windows | STA thread with a message-only window; open with retries; text only; privacy formats; optional change listener |
| `CertificateManager`, `IDnsProvider` (dynv6 now; DuckDNS or others later), ACME client | Host | Loads and hot-swaps the certificate (M1.0a); renewal, address updates and DNS self-check (M1.0b). Key in the Windows certificate store, non-exportable; provider token protected with DPAPI |
| `TransferService` | Host | Per session; executes deliveries (clipboard, paste, type); chunks host→phone sends with lower priority than control messages |
| Relay (distribution phase only, not in M1) | — | Edits only the caller's records; needed only when many installations share one project domain (§3.10) |

Guidelines carried over: no new interface without a second implementation, except test doubles for
Win32 adapters (as today); everything that leaves state on the PC (buttons, held keys) goes through
the input lease.

## 3. Secure connection and pairing

### 3.0 Zero-cost requirement (owner decision, 2026-11-03)

For development and personal use, everything must be free: no domain purchase, subscription, VPS
or paid relay. Domain ownership, central provisioning and onboarding for many users are decided
before public distribution, not now. The DNS and provisioning mechanism stays replaceable behind one
small interface.

### 3.1 Requirements

From the brief:
- trusted HTTPS/WSS, with all traffic on the LAN (nothing relayed through external servers);
- ideally no certificate installation on the iPhone;
- QR pairing and fast reconnection without pairing again;
- revocable device credentials;
- safe behavior on Public networks;
- zero cost for now (§3.0).

### 3.2 Two phases

| | Personal phase (now) | Distribution phase (later) |
|---|---|---|
| Hostname | One free hostname from a dynamic-DNS provider, e.g. `<name>.dynv6.net` or `<name>.duckdns.org` | One name per installation under a project domain (§3.10) |
| Setup | You, once: free account, a name, an API token | Automatic |
| DNS updates and ACME challenge | The PC calls the provider's API with your token | A relay that edits only the caller's records |
| Certificate | Let's Encrypt through DNS-01; the key never leaves the PC | Same |
| Cost | None | A domain plus free tiers |

In both phases the phone talks to the PC directly on the LAN. The internet is used only for DNS
lookups, the provider's API, and certificate issuance and renewal.

**No relay in the personal phase.** A relay exists to keep one shared DNS credential away from many
users. With your own account and token there is nothing to protect that way, so it would only add a
service to run.

**Seam:** `IDnsProvider` with three operations: set the address, set the ACME TXT record, clear it.
There is one small implementation per provider, and the certificate manager doesn't know which is
behind it. Moving to a relay later means a new implementation, not a redesign.

### 3.3 Free DNS providers (checked 2026-11-03)

Checked against each provider's own documentation and terms, the Public Suffix List (PSL) and live
DNS. "Not documented" means S1 has to test it.

**deSEC is out for now.** Staff on deSEC's official forum: "We suspended new .dedyn.io registrations
on Sep 21, 2026"; asked whether it would resume: "Unfortunately, we don't know right now" (Oct 6,
2026). No reason was given.

| | **dynv6** (`dynv6.net`), first choice | **DuckDNS** (`duckdns.org`), fallback |
|---|---|---|
| Operator | Digineo GmbH (Germany): "provided free of charge" | Two engineers (Canada), hosted on AWS; free |
| New signups | Open: email and password; no suspension notice | Open: sign-in with Google, GitHub, Reddit or Twitter; no notice |
| Free names | Free hostnames; the zone list is only visible after login (`dynv6.net` appears in the docs) | Subdomains of `duckdns.org`; count not documented |
| On the PSL, so the name gets its own Let's Encrypt limit (50 certificates/week) | Yes, `dynv6.net` only (not `v6.rocks` or the other dynv6 zones) | Yes |
| CAA on the parent domain | None (Let's Encrypt may issue) | None |
| A record with a private IPv4 address | Not documented. Evidence: of 80 live `dynv6.net` names sampled from Certificate Transparency logs, 1 resolves to a private address, so private records exist there | Not documented ("a valid IPv4 address"). No live evidence collected (the log search timed out) |
| `_acme-challenge` TXT through an API | Yes. REST API v2 (spec 0.2.0, "a preview", on GitHub `dynv6/api-spec`): `POST /zones/{id}/records` with type `TXT`; `DELETE /zones/{id}/records/{recordId}`; `Authorization: Bearer <token>`. The SSH API can add TXT records but not yet remove them | Yes: one URL (`txt=`, `clear=true`), one value; documented "to prove your ownership with letsencrypt.org" |
| Token scope | HTTP update token per zone; REST token scope not documented (managed after login) | One token for the whole account |
| Address updates | Update API (`ipv4=…`) or REST | Update API (`ip=…`) |
| Documented limits | "Unreasonably frequent API requests may be throttled"; no numbers | None documented |
| Availability and policies | "As is", no availability guarantee; "Don't use it for critical services"; "Accounts using a disposable email address will be deleted"; **"Inactive accounts may be deleted. This includes in particular accounts whose IP addresses do not change regularly."** ("inactive" not defined, no period) | No warranty; "We may terminate this agreement or suspend your account at any time"; no inactivity or expiry rule documented; names must not match a person's name |
| ACME clients | acme.sh (`dns_dynv6`, REST or SSH; runs in bash, so WSL here). No Posh-ACME or lego plugin found | Posh-ACME (native Windows), acme.sh, lego, certbot |

**Your network (read-only check, 2026-11-03):** the Wi-Fi's DNS resolvers return private addresses
in 10/8, 172.16/12 and 192.168/16 for public names, so they don't filter them. The iPhone may resolve
through iCloud Private Relay, a DNS profile or IPv6 resolvers instead; S1 checks on the device.

**dynv6's inactivity rule.** A LAN address rarely changes, which is exactly the pattern the terms
name. We can't rule out deletion, so the design makes it cheap to detect and recover from:
- **A dedicated dynv6 account just for Companion**, with a real (non-disposable) email address.
  Its token's scope is undocumented, so a separate account also limits what the token can touch.
- **The host refreshes the record** through the API on startup and at most once a day, so the
  account shows regular use. It is not known whether dynv6 counts that as activity, so this
  reduces the risk without removing it.
- **Detection:** the startup self-check resolves the name and warns if it is gone or wrong.
- **Recovery:** register a new name (minutes). A new name is a new origin, so the phone pairs once
  more. Optionally, you could ask dynv6 support how they define "inactive".
- **Swap:** `IDnsProvider` keeps DuckDNS (or a later owned domain) a small change away.

**Recommendation:** run S1 with **dynv6**, using a name under `dynv6.net`; keep **DuckDNS** as the
fallback.
- dynv6 has open signups, a documented TXT API, a PSL listing, no CAA, and live evidence of private
  records.
- Its weaknesses are the vague inactivity rule, the undocumented token scope, and no native Windows
  ACME client.
- DuckDNS has the simplest API and native Windows tooling, but no live private-address evidence, an
  account-wide token, and sign-in through a third-party account.

### 3.4 Personal-phase design

- **Hostname:** one name you choose that doesn't identify you. Once a certificate is issued, the
  name is public in Certificate Transparency logs, and its A record publishes the PC's private IP.
- **Token:** you create it at the provider, as narrow as the provider allows. The PC stores it
  encrypted with DPAPI (CurrentUser); it never goes into the repository, chat or logs.
- **Certificate:** Let's Encrypt through DNS-01. The ECDSA key is generated on the PC and kept in the
  CurrentUser certificate store (non-exportable) or a DPAPI-protected file.
- **Tools:**
  - S1 uses an existing ACME client: acme.sh inside WSL for dynv6 (Posh-ACME if we fall back to DuckDNS).
    acme.sh must be pointed at Let’s Encrypt explicitly (its default CA is ZeroSSL), and it saves the
    provider token in its own config file in WSL, so S1 removes that copy afterwards. From M1.0b the
    host keeps the token with DPAPI instead.
  - M1.0a's host only *loads* a certificate and swaps it when it changes, without a restart
    (Kestrel certificate selector). Proving the approach needs no ACME code.
- **Renewal:**
  - At two thirds of the lifetime: about 60 days today. Let's Encrypt moves to 64 days in February
    2027 and 45 days in February 2028.†
  - From M1.0b the host checks at startup and renews through its provider adapter. A scheduled task
    with the ACME client is the alternative; your choice when we get there.
  - Renewal needs the internet and the provider, not the phone.
- **IP changes:** the hostname stays the same, and the A record must follow the PC's address. Either
  the host updates the record through the provider's API at startup and after network changes
  (M1.0b), or you set a DHCP reservation on the router (optional, your setting). With a 60 s TTL the
  phone sees a new address within about a minute.
  - **Usability issue, seen 2026-11-03 (fix in M1.0b):** the PC's DHCP lease moved from .18 to .20,
    and the iPhone couldn't load the S2 lab until the record was fixed by hand (`Set-Dynv6Address.ps1`).
    The host's startup check reported it correctly, but the user had to act. M1.0b must update the
    record automatically and securely when the Wi-Fi address changes:
    - token from DPAPI, sent only in the Authorization header;
    - private RFC 1918 address of the approved network's adapter only;
    - A record only: never a public address, never AAAA.
    It should also show a clear console message when an update fails.
  - **Built 2026-11-04** (after a second change, .20 → .21, on branch `m1.2-keyboard`): the host
    updates the record at startup and retries; details in [s1-https.md](../s1-https.md). A new address
    while the host runs still needs a restart, because the listener is bound to the old one.
- **Reconnecting:** the origin is the hostname, so the phone's stored credential survives IP
  changes. With persistent trust (M1.0a) it also survives host restarts.
- **Duplicate trusted devices (found 2026-11-04):** the owner's single iPhone holds 3 of the 4
  trusted-device slots.
  - **What they are:** all named "iPhone", paired on 2026-11-03 at 10:03, 14:35 and 21:54 UTC, each
    once. The last pairing came 2 minutes before the S2 run.
  - **Cause, from the code:** a page opened with a pairing link (the QR code's `#pair=` URL) always
    sends `pair.request`, even when the phone already holds a credential. The phone replaces its stored
    credential, and the PC keeps the old record, which now has no owner. So every QR scan for a new
    test round adds a record.
  - **Other ways to get a new record:** a Home Screen app has its own storage, and so do cleared site
    data and Private Browsing. The PC can't tell these apart from a QR scan.
  - **Can't tell yet:** which record the phone uses now. Last use is saved at most every 12 hours, so
    each record still shows its pairing time.
  - **Nothing was revoked.** Unused records expire after 90 days without use. With one more slot left,
    pairing is refused once a fourth record exists; the registry never evicts.
  - **Recommended:**
    1. Now: with the phone connected, press D in the host console to see which record is active, then
       revoke the others with X if you want.
    2. Later, a small fix: a phone that already holds a credential pairs again by proving it (stored
       device ID and secret), and the PC replaces that record instead of adding one. Alternatively,
       the page signs in with the stored credential first and ignores the pairing link when that works.
    3. Device names saying where they came from ("Safari" or "Home Screen") and when they were paired,
       shown in the D list.
- **Self-check:** at startup the host resolves its own name and warns if the answer isn't its own
  address (stale record, filtering resolver, provider outage).
- **HTTP development mode:** `--insecure-dev-http` stays, for development and as a touchpad-only
  fallback.

### 3.5 Failure cases (personal phase)

| Case | Effect | Handling |
|---|---|---|
| The provider refuses private IPv4 records | No usable name | S1 step 2 finds out first; switch provider |
| Provider outage | The name doesn't resolve (every lookup depends on the provider's DNS); no renewals | The certificate stays valid; retries; warning before expiry; HTTP development mode for the touchpad meanwhile |
| The provider deletes the account or name (e.g. dynv6's inactivity rule) | HTTPS stops; the name may be gone | The startup self-check notices; register again (a new name means pairing again) |
| Another network, a DNS profile or Private Relay filters private answers | The name doesn't resolve there | Self-check and guidance; your home Wi-Fi passed the resolver check |
| No internet | No lookups, no renewal | Cached answers for a short while; HTTP development mode |
| The token is stolen from the PC | The thief could point the name elsewhere and get a certificate for it | DPAPI, least-privilege token, revoke it at the provider |
| The PC's IP changes | The phone reaches the old IP until the record is updated | The host updates the record; DHCP reservation optional |
| Renewals missed | Safari warns about the certificate | Renew at startup; warnings 14 days ahead |

### 3.6 Trust model and residual risk

- Traffic is TLS end to end on the LAN. The key stays on the PC, and there is no relay.
- **Whoever controls the name is in the trust chain:** the provider, or anyone with the token. They
  could point the name elsewhere, obtain a certificate and serve a page on the same origin, which
  can read that phone's stored credential.
  - **Mitigations:** a least-privilege token protected with DPAPI; occasionally checking
    Certificate Transparency logs for the name (e.g. on crt.sh).
- **Safari storage:** Safari deletes script-written storage after 7 days of Safari use without a
  visit to the site.† A phone unused for a week pairs again (one QR scan). A Home Screen web app
  keeps its own counter and avoids this.

### 3.7 Pairing, credentials and reconnecting (M1.0a, approved)

- **Pairing flow:** unchanged (single-use QR token plus approval on the PC with a matching code), now
  over HTTPS.
- **Persistent trust:** `%LOCALAPPDATA%\Companion\devices` encrypted with DPAPI (CurrentUser). It
  holds id, name, secret hash, paired-at and last-seen. Trust expires after 90 days without use, and
  each device can be revoked on the PC.
- **What a paired phone can do:** with keyboard access, a paired phone is as powerful as a physical
  keyboard (Win+R, then any command). That is why revocation, expiry and TLS come before the keyboard.
- **Feature gating, enforced on the host:**
  - Sessions over TLS, or from loopback (for tests), get `features: ["keyboard","clipboard"]`.
  - Sessions over LAN HTTP (`--insecure-dev-http`) get none.
  - Feature messages on such a session close it with a new code, 4009.

### 3.8 Firewall and Public networks (approved)

Windows 11 marks new networks Public, so most homes are "Public". A Private-only rule would push
users into changing system settings, and the Public rule that today's Windows prompt creates also
applies in cafés.

- **Approved networks in the host (M1.0a).** The host listens on the LAN only on networks approved
  on the PC ("Allow phones to connect on *network name*?"), identified by the Windows network ID.
  Other networks get loopback only.
- **Installer later.** It creates one rule for `Companion.Host.exe`, scoped to `LocalSubnet`.
- **Until then nothing changes:** the HTTPS listener uses the same exe and port, so today's firewall
  rule applies as it is.

### 3.9 Gate: what must exist before keyboard and clipboard are enabled (approved)

- [ ] TLS for the page and the socket (M1.0a), using the free-hostname certificate from S1. No setup
      on the iPhone; mkcert only as a fallback.
- [ ] Host-side feature gating, tested: feature messages rejected on non-TLS LAN sessions.
- [ ] Persistent, revocable, expiring device trust (M1.0a).
- [ ] Message limits and separate rate budgets (§7), before any transfer.
- [ ] Tests proving keyboard and clipboard content never reaches logs or the dry-run output.

### 3.10 Distribution phase and fallbacks (later)

- **Distribution:** per-installation names under a project domain with a relay (A′ in the first
  draft), or the alternatives compared there:
  - an IP-encoded wildcard (A);
  - a static client with WebRTC (B);
  - a local CA (C).

  Decided before public release; none of them is needed now.
- **Zero-cost fallbacks if no free provider accepts private records:**
  - mkcert's local CA on your own iPhone. It needs a manual profile install and trust toggle, which
    you'd rather avoid, but it has no external dependency.
  - A free domain from eu.org, delegated to free DNS hosting such as deSEC. Approval can take weeks.†
- **Rejected:**
  - Tailscale: it needs an app on the iPhone.
  - Cloudflare Tunnel and similar: traffic goes through external servers.
  - A shared certificate whose key ships to everyone: anyone can impersonate any installation.

## 4. Keyboard input

### 4.1 Windows: Unicode text vs virtual keys

| | Unicode (`KEYEVENTF_UNICODE`, sent as `VK_PACKET`) | Virtual key (VK + scan code) |
|---|---|---|
| What the app receives | `WM_KEYDOWN(VK_PACKET)`, then `WM_CHAR` with the UTF-16 unit | `WM_KEYDOWN/UP` with the VK; characters come from the PC's active layout |
| Keyboard layout on the PC | Irrelevant: Hebrew arrives correctly with an English layout active | Characters depend on it. Shortcuts are layout-stable, because accelerators use VKs |
| Enter, Tab, Backspace, arrows, shortcuts | Unsuitable; apps act on the VK key-down (e.g. Enter in a browser's address bar) | Required |
| Emoji and other non-BMP characters | Two events (surrogate pair). Modern apps fine; some legacy apps show boxes | n/a |
| Games, VMs, remote desktop, apps reading raw input | Often ignored | Usually work |
| IME active on the PC (e.g. Japanese) | Arrives as committed text† | Goes through the IME |

**Mapping:**
- **Text** (letters, digits, punctuation, Hebrew, emoji, space) → Unicode.
- **Special characters and keys:**
  - `\n` → `VK_RETURN`; `\t` → `VK_TAB`.
  - Backspace, Delete, arrows, Home, End, PageUp/Down, Escape, F-keys, media keys → VKs.
- **Shortcuts** are one atomic SendInput batch: modifiers down, key down, key up, modifiers up in
  reverse order. Like the zoom batch, nothing stays held between messages, so a dropped connection
  can't leave Ctrl stuck.
- **Explicit holds** (Alt for the Alt+Tab switcher, Shift or Ctrl while clicking on the touchpad) use
  `input.key_hold`. Held modifiers are tracked by the lease and released on every end path, exactly
  like buttons.
- **No text while modifiers are held.** The host never injects Unicode text while it holds a
  modifier, because Ctrl + `VK_PACKET` can turn into a shortcut. A Ctrl already held on the physical
  keyboard is detected the way `Zoom` does it.
- **Batches:** at most 64 characters per SendInput call, keeping calls short. Long text goes through
  the clipboard (§5). Typing 10,000 characters would also approach the target thread's 10,000-message
  queue limit.

**Windows limits:**
- No input reaches elevated windows (UIPI), and SendInput gives no error when it is blocked.
- No input reaches UAC prompts or the lock screen.
- Ctrl+Alt+Del cannot be simulated.
- Win+L may be refused when injected; a future "Lock PC" action would call `LockWorkStation()`.

### 4.2 iPhone Safari: capturing text reliably

**What constrains the design:**
- The software keyboard opens only when an editable element is focused during a tap. It can't be
  opened from a timer.
- Software-keyboard `keydown` events often carry no usable key.
- Autocorrect may arrive as `insertText` rather than `insertReplacementText` (WebKit bug 164077,
  similar 2025 reports).†
- Moving the selection from script can desynchronize the prediction bar (WebKit bug 265674).†
- Japanese, Chinese and Korean keyboards use composition (marked text).

**Design: the mirror buffer.** Don't interpret event types; compare the field's state.

1. A real `<textarea>` (styled as a slim compose line) holds the text typed since the last context
   reset, and the caret.
2. On every `input` event and on `compositionend`, it compares (value, caret) with the previous
   snapshot. The common prefix and suffix give the changed region: delete *n*, insert *text*, caret
   moves.
3. Each change becomes `input.text {back, text}`, plus arrow keys when the caret moved (for example
   with the space-bar trackpad).
4. During composition nothing is sent; the field shows the marked text locally and the result goes
   out on `compositionend`.

Unit: grapheme clusters (`Intl.Segmenter`), which is what modern Windows apps remove per Backspace.
Apps that remove emoji sequences one code point at a time will disagree (limitation).

**Context resets** clear the buffer only at safe moments, never mid-word, to avoid the
prediction-bar problem:
- after a click on the pad;
- after Enter;
- after arrow, Home or End keys from the key strip;
- when the keyboard closes.

**Smaller rules:**
- **Backspace with an empty buffer:** S2 decides between iOS `keydown` (if it delivers Backspace)
  and a one-character sentinel.
- **iOS undo:** shake-to-undo and three-finger undo arrive as `beforeinput` with
  `historyUndo`/`historyRedo`; cancel them, or a gesture could edit text on the PC.
- **Field attributes:**
  - autocorrect (with predictions) and auto-capitalization are both settings;
  - their defaults are decided by testing on the iPhone (S2 and the M1.2 device tests), not in
    advance. The phone only sees its own context, so after a reset auto-capitalization may
    capitalize mid-sentence words;
  - `dir="auto"` for Hebrew, `enterkeyhint="enter"`.
- **Modifiers** on the key strip are one-shot (tap) or locked (double tap). The next key, from the
  iOS keyboard or the strip, goes out as a chord and isn't added to the buffer.
- **While disconnected** the field is read-only and says so. Nothing is queued or replayed later,
  because a replay could type into whatever window has focus by then.

### 4.3 Switching between keyboard and touchpad

- The pad stays visible and fully usable while the keyboard is open (sized above it using
  `visualViewport`), and touching it doesn't close the keyboard (verify in S2).
- The phone never changes the PC's foreground window; typing goes to whatever has focus on the PC.
  Later, the phone can show the active app's name, using foreground detection without window titles.
- The pad resizes only when the user opens or closes the keyboard, never during a gesture (spec UX rule).

### 4.4 Expected limitations

- Typing doesn't reach elevated windows, UAC or the lock screen, and may not reach games or VMs.
- Autocorrect only sees the phone's local context, not the PC's document.
- Emoji edits can go out of sync in apps that delete per code point.
- Safari's bar above the keyboard (arrows, Done) can't be hidden. The Home Screen app has more room.
- No hardware keyboards (iPad, Bluetooth) in M1. Their `keydown` events are reliable, so they're a
  natural later addition.

## 5. Bidirectional text and clipboard transfer

### 5.1 What iOS Safari allows

| Capability | HTTP (development only) | HTTPS (secure context) |
|---|---|---|
| Show received text | Yes | Yes |
| Put text on the iPhone clipboard | Only legacy `execCommand('copy')` during a tap† (not used) | `navigator.clipboard.writeText()` during a tap. `ClipboardItem` with a promise allows "fetch and copy" in one tap.† Never without a tap |
| Read the iPhone clipboard | No API; the user pastes into a field | `readText()`, after the user taps the system Paste callout.† Never silently |
| Share sheet to other iOS apps | No | `navigator.share()` during a tap |
| Receive shares from other iOS apps (share target) | No | No (not supported on iOS)† |
| Background delivery | No (page suspended) | No |
| Home Screen app with offline shell | Opens as an app (Safari 26), no service worker | Yes |

Independently of the browser, **our rule** is that transfers are disabled on non-secure sessions (§3.7).

### 5.2 Flows

**Phone → PC.** The user types into the Transfer sheet's field, pastes (long press › Paste) or taps
*Paste from iPhone*, then chooses:
- **Copy to PC clipboard.**
- **Paste into PC app:** sets the clipboard, then sends Ctrl+V. The text stays on the PC clipboard
  afterwards; restoring the old clipboard would race the paste.
- **Type it:** Unicode, up to 2,000 characters, without touching the PC clipboard. Line breaks
  become Enter, which can submit forms, so the UI says so.

**PC → phone.**
1. The user taps *Get PC clipboard*.
2. The host reads `CF_UNICODETEXT` and applies the privacy rules.
3. The phone shows the text with *Copy* (one tap), *Share*, and *Open* for http/https links.

**Optional, off by default:** "Tell me when the PC clipboard changes". The host uses
`AddClipboardFormatListener` (an event, not polling) to send a notice with no content, only the
length. Content follows only after a tap.

**Later, with the tray app:** a PC-initiated *Send to phone* from a hotkey or the tray menu.

### 5.3 Policies

- **No automatic transmission and no history.** The phone keeps only the latest received item, in
  memory. The PC keeps nothing beyond the clipboard itself.
- **Privacy markers, best effort:** the host refuses to send clipboard text that carries
  `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0` or the
  `Clipboard Viewer Ignore` convention, and the phone says why.
  - Many password managers and some other apps set these markers, but not all do.
  - Text from an app without a marker can't be recognized as sensitive, so tapping *Get PC
    clipboard* sends it.
  - That's why clipboard content only ever leaves the PC on that explicit tap.
- **No loops:** loops need automatic sync, which doesn't exist. For later, the host already tags its
  own writes (clipboard sequence number plus a private format) and ignores them.
- **Limits:**
  - 256 KB of UTF-8 per transfer, in 16 KB parts;
  - one transfer per direction at a time;
  - 30 s timeout between parts;
  - text must be well-formed and contain no NUL.

  Larger content belongs to file transfer later.
- **Reconnect:** a transfer in flight is abandoned. Nothing partial reaches the clipboard. The phone
  keeps the text and offers Retry.
- **Errors:**
  - clipboard busy (retried for about 200 ms);
  - not text;
  - too large;
  - private;
  - paste into an elevated window, which fails silently (documented, plus a UI hint).
- **Logs:** sizes and outcomes only; canary tests enforce this.
- **Extensibility:** a transfer has an id, kind, size and state. Text travels in socket parts. Files,
  images and screenshots later use HTTPS upload and download endpoints, authorized by one-time
  tokens issued over the socket (as the spec planned).

## 6. Action system

### 6.1 Layers

| Layer | Where | M1 |
|---|---|---|
| **Definition:** typed JSON `{kind, ...params}` plus presentation (`label`, `icon`); schema and fixtures shared like the protocol | `src/shared/actions/` | `keys` kind and a built-in catalog |
| **Trigger:** what invokes a definition: a button, a gesture, a profile, an integration | Phone (buttons, gestures); host (profiles, integrations, later) | Buttons |
| **Validation:** closed set of kinds, per-kind parameter rules, capability tier | Host, authoritative (`Core/Actions`); the phone mirrors it for the UI | `keys` rules |
| **Execution:** one executor per kind | `Companion.Windows` | `keys` → keyboard batch builder |

### 6.2 Kinds and tiers

| Tier | Kinds (examples) | Rule |
|---|---|---|
| 0, input-equivalent | `keys` (chords and short sequences, including media keys) | Any paired device |
| 1, benign | `desktop.show`, `url.open` (https only), `clipboard.*` | Any paired device; parameters validated |
| 2, privileged | `app.launch`, `power.*`, `lock` | Only entries created and approved **on the PC**; the phone can only reference them by id |
| Never | Shell commands, scripts, arbitrary paths or arguments | Not representable in the schema |

With keyboard access a paired phone already has full control. So tiers protect against
configuration accidents and shared or imported layouts and profiles, not against a malicious paired
phone. An imported profile can never create a tier-2 entry.

### 6.3 M1 scope

- `keys`: `chords: [[mod…, key], …]`, at most 4 chords, keys from the shared key table (the same
  table as `input.key`).
- **Built-in catalog:**
  - editing: Copy, Cut, Paste, Undo, Redo, Select all, Find, Escape;
  - windows: Alt+Tab (hold), Win+D, Win+Tab, Ctrl+Shift+Esc;
  - media: play/pause, next, previous, volume up/down, mute.
- **Not in M1:** user-defined actions, gesture triggers, profiles, tier 1 and 2.

## 7. Protocol extensions (v1, additive)

Host and client still ship together, so these stay in v1 ([protocol.md](../protocol.md#versioning)).

**Session**

```json
{"v":1,"type":"session.ready","sessionId":"s3","hostName":"PC","heartbeatIntervalMs":2000,"idleTimeoutMs":7000,
 "secure":true,"features":["keyboard","clipboard"]}
```

**Keyboard (phone → PC, reliable, `seq` like other input)**

```json
{"v":1,"type":"input.text","seq":120,"text":"Hello שלום 👋"}
{"v":1,"type":"input.text","seq":121,"back":4,"text":"the "}
{"v":1,"type":"input.key","seq":122,"key":"Enter"}
{"v":1,"type":"input.key","seq":123,"key":"ArrowLeft","mods":["shift"],"repeat":3}
{"v":1,"type":"input.key_hold","seq":124,"key":"alt","state":"down"}
{"v":1,"type":"action.run","seq":125,"action":{"kind":"keys","chords":[["ctrl","KeyK"],["ctrl","KeyC"]]}}
```

- **Key names:** W3C `code` names (`KeyA`…`KeyZ`, `Digit0`…`Digit9`, `F1`…`F24`, `Enter`, `Tab`,
  `Backspace`, `Delete`, `Escape`, arrows, `Home`, `End`, `PageUp`, `PageDown`, `Insert`,
  `PrintScreen`, `ContextMenu`, punctuation codes, `Media*`, `AudioVolume*`).
- **Modifiers:** `ctrl`, `alt`, `shift`, `win`. Only modifiers can be held.
- **Example 121:** an autocorrect replacement. Four Backspaces and the new word go out in one batch.

**Transfer (both directions, reliable, `id` instead of `seq`)**

```json
{"v":1,"type":"transfer.text","id":"p1","deliver":"paste","part":0,"parts":1,"text":"short note"}
{"v":1,"type":"transfer.text","id":"p2","deliver":"clipboard","part":0,"parts":3,"text":"…up to 16 KB…"}
{"v":1,"type":"transfer.cancel","id":"p2"}
{"v":1,"type":"clipboard.get","id":"r1"}
{"v":1,"type":"transfer.text","id":"r1","source":"clipboard","part":0,"parts":1,"text":"https://example.com/"}
{"v":1,"type":"transfer.result","id":"p1","ok":true}
{"v":1,"type":"transfer.result","id":"r1","ok":false,"error":"private"}
{"v":1,"type":"clipboard.changed","chars":42}
```

**Limits and budgets**

| Message | Limits | Budget |
|---|---|---|
| Any, before authentication | 1 KB frame (as today) | As today |
| `input.text` | `text` 0-256 UTF-16 units (empty only with `back` > 0), well-formed, no C0 controls except `\n` `\t`; `back` 0-64 | Keyboard: 60/s, burst 120 (reliable: exceeding it closes the session) |
| `input.key`, `input.key_hold` | `repeat` 1-32; key and modifiers from the table | Keyboard |
| `action.run` | 1-4 chords; ≤ 4 modifiers each | Keyboard (changed in M1.2 from Control: a burst of shortcut taps must not use up the budget that button releases and pings need) |
| `transfer.*` | 32 KB frame after authentication; parts ≤ 16 KB escaped, `parts` ≤ 128; total ≤ 256 KB; `deliver` ∈ clipboard, paste, type (type ≤ 2,000 chars) | Transfer: burst 256, 128/s (as built in M1.1; parts are paced by acknowledgements) |

**Flow control (as built in M1.1):**
- Stop-and-wait in both directions: the next part goes out only after `transfer.ack` for the previous
  one, so at most one ~16 KB part is ever queued ahead of pointer input, pongs or results. This replaced
  the planned send lanes: it bounds the queue end to end, including the OS socket buffers that
  `bufferedAmount` can't see.
- The phone also sends a part only while `bufferedAmount` is below the existing 8 KB threshold, so
  pointer motion keeps flowing.

**Before any transfer (part of M1.0a):** the current 1 KB limit and the shared budget for reliable
messages change first.
- The receive buffer stays at 1 KB until the session is authenticated.
- After authentication, frames up to 32 KB are read. Any message that isn't a `transfer.*` message
  must still fit in 1 KB, or the session closes (1009).
- Reliable messages get separate budgets: control, keyboard and transfer. A burst of typing or a
  large paste then can't close the session through the control budget. Lossy motion keeps its own
  budget.
- Contract fixtures and connection tests cover the limits before any transfer message is added.

**Keyboard refusals (added in M1.2):** `{"v":1,"type":"input.refused","seq":121,"error":"elevated_target"}` tells the phone that keyboard input was not typed (codes only), so it can start its text over.

**Close codes:** new **4009** = "feature not available on this connection" (for example the keyboard
on an insecure session).

## 8. UI and UX for M1

The goals are a big pad, short paths back to the pointer, small controls, and one interface with no
modes.

**Default (keyboard closed)**

```text
┌──────────────────────────────────┐
│ ● Connected · PC        🔒     ⚙ │  "Secure" replaces DEV · HTTP
│ ┌──────────────────────────────┐ │
│ │                              │ │
│ │                              │ │
│ │           Touchpad           │ │  ~36 px taller than today; ~80 px more as a Home Screen app
│ │                              │ │
│ │                              │ │
│ └──────────────────────────────┘ │
│ Keys  Transfer  Shortcuts  L|◉|R │  dock, ~52 px; mouse buttons: Full / Compact / Hidden
└──────────────────────────────────┘
```

**Keyboard open**

```text
┌──────────────────────────────────┐
│ ● Connected · PC        🔒     ⚙ │
│ ┌──────────────────────────────┐ │
│ │  Touchpad (shorter, still    │ │  pointer, taps, scroll and scroll zone keep working
│ │  fully usable)               │ │
│ └──────────────────────────────┘ │
│ ┌──────────────────────────────┐ │
│ │ …recent words▌           [✕] │ │  compose line (what iOS autocorrects); ✕ hides the keyboard
│ └──────────────────────────────┘ │
│ Esc Tab Ctrl Alt ⇧ ⊞ ← ↑ ↓ → ⋯   │  key strip; ⋯ = Del, Home/End, PgUp/PgDn, F1-F12
├──────────────────────────────────┤
│           iOS keyboard           │
└──────────────────────────────────┘
```

**Transfer sheet**

```text
┌──────────────────────────────────┐
│ ┌──────────────────────────────┐ │
│ │ Touchpad (still usable)      │ │
│ └──────────────────────────────┘ │
│ Transfer                      ✕  │
│ From PC        [Get PC clipboard]│
│ ┌──────────────────────────────┐ │
│ │ https://example.com/a-link   │ │
│ └──────────────────────────────┘ │
│ [Copy]  [Share]  [Open]          │
│ To PC         [Paste from iPhone]│
│ ┌──────────────────────────────┐ │
│ │ Type or paste here…          │ │
│ └──────────────────────────────┘ │
│[Copy to PC] [Paste in app] [Type]│
└──────────────────────────────────┘
```

**Details:**
- **Dock:**
  - Mouse buttons default to **Compact**: still explicit, as the spec asks, but about 40 px tall.
    *Hidden* relies on taps, two-finger taps and tap-drag.
  - Drag lock stays in the compact group.
  - Settings stays in the status bar.
- **Shortcut strip (M1.3):** a scrollable row of catalog actions above the dock or inside the
  Shortcuts sheet. Not editable yet; the action layer makes editing a later UI change, not a redesign.
- **Home Screen web app (after M1.0b):** manifest, icons, standalone display, safe-area insets.
  Safari's toolbar (about 80 px) disappears. The app has its own storage, so a phone pairs once more
  inside it.
- **Unchanged rules:** 44 px touch targets, labels, dark and light themes, portrait first; the pad
  never moves during a gesture.

## 9. Milestones

```text
S1 free-hostname HTTPS (§9.1) ──┐
S2 iOS keyboard recording ──────┼──▶ M1.0a TLS + trust + gating + limits ──▶ M1.1 Text/clipboard ──▶ M1.2 Keyboard + actions ──▶ M1.3 Shortcuts + UX
S3 Windows injection matrix ────┘            │
                                             └──▶ M1.0b Certificate automation, personal (parallel)
```

**Order (approved 2026-11-03):**
- **Transfer before keyboard:** your priority, and lower risk. It needs only one fixed chord
  (Ctrl+V), and it exercises the gating, limits and send lanes the keyboard reuses.
- **M1.0 is split:** M1.0a gets HTTPS working with the free certificate from S1, M1.0b automates
  renewal and address updates.
- No distribution infrastructure in M1.

Sizes are relative (S = days, M = about a week, L = more).

| Phase | Deliverables | Acceptance criteria | Size |
|---|---|---|---|
| **S1** Free-hostname HTTPS · **done 2026-11-03** | dynv6 hostname, Let's Encrypt certificate through DNS-01, `--tls-cert`/`--tls-key` on branch `s1-https-wss` | All six points in §9.1 met; verified on the owner's iPhone ([s1-https.md](../s1-https.md)) | S |
| **S2** iOS keyboard spike · **lab ready 2026-11-03, awaiting the owner's iPhone run** ([s2-keyboard-lab.md](../s2-keyboard-lab.md)) | Development-only "input lab" page that records keyboard and selection events and `visualViewport` sizes locally (test phrases only) | Recorded sequences for typing, autocorrect accept/revert, predictions, swipe typing, dictation, emoji, Hebrew, Backspace (empty field, held), Return and undo gestures. Answers: does the pad keep the field focused; how is Backspace on an empty field delivered. The recordings become unit-test fixtures | S |
| **S3** Windows injection spike | Opt-in isolated-window test for Unicode, chords and edits; manual app checks | A matrix of Notepad, Chrome (page and address bar), Word, VS Code, Windows Terminal and Explorer rename: Hebrew, emoji, newline, Backspace edits, Ctrl+V | S |
| **M1.0a** Trust, gating, limits, approved networks · **done 2026-11-03: verified on the owner's iPhone; SEC-1 (durable revocation) fixed** | (TLS, `wss`, allowlists, CSP and the HTTPS badge came with S1.) Persistent DPAPI device store for devices paired over HTTPS, with per-device revoke and expiry; `secure`/`features` in `session.ready`; 4009; frame limits by phase and separate rate budgets (§7); approved networks (moved from M1.0b), closing LAN access when the network changes; no eviction at the device limit (owner refinement) | Reconnects after a host restart without pairing again. Non-secure sessions get no features (test). Revoking one device disconnects only it. Expiry tested with a fake clock. Limits and budgets covered by fixtures and connection tests. The LAN listener runs only on approved networks. All existing checks pass | M |
| **M1.0b** Certificate automation (personal) | `IDnsProvider` for dynv6; renewal at startup through it, or a scheduled ACME client (decision 4); certificate swap without a restart; A-record updates on IP changes; token stored with DPAPI. (The startup DNS check and expiry warnings came with S1. **A-record updates built 2026-11-04**: `IDnsProvider`, dynv6 client, DPAPI token, startup update with retries; renewal and the certificate swap remain.) | Renewal and an IP change complete without manual steps. Provider outage, refused updates and expiry tested with fakes. No token or secret in logs | M |
| **M1.1** Text and clipboard · **done 2026-11-03: verified on the owner's iPhone** | Transfer messages, assembler, stop-and-wait flow control (instead of send lanes; see the report); `Win32Clipboard`; privacy policy; Transfer panel; Copy to PC, Paste in PC app, Type it, Get PC clipboard, Copy, Share, Open. Not built: the optional change notice (no clipboard listener at all) | Multiline Hebrew, English, emoji and URLs up to 256 KB arrive exactly, both ways. Paste works in the S3 apps. A copy carrying a privacy marker (e.g. from a password manager that sets one) is refused with a reason. The touchpad keeps moving during a 256 KB transfer (diagnostics). Disconnecting mid-transfer writes nothing. No content in logs (canaries) | M |
| **M1.2** Keyboard and actions · **in progress: host and phone foundations built and tested; capture and UI wait for S2** ([m1.2-keyboard.md](../m1.2-keyboard.md)) | Mirror buffer and diff; key strip; modifiers (one-shot and lock); `input.text`/`key`/`key_hold`; keyboard batch builders; held keys in the lease; `keys` actions and validation | On the iPhone with English and Hebrew keyboards, every S2 scenario produces the same text on the PC in the S3 apps. No stuck modifiers after any session end path (tests plus checklist). The pad works with the keyboard open. No content or key names in logs | L |
| **M1.3** Shortcuts and UX | Dock; mouse-button visibility; shortcut strip with the catalog; Home Screen manifest and icons on the HTTPS hostname; onboarding copy; optional minimal tray app (decision 13) | Pad height gain measured. Catalog actions work in the S3 apps. Pairing inside the Home Screen app. Touchpad re-check on the iPhone shows no regression | M |

**M1 exit** (spec): a normal short Windows session with the phone instead of mouse and keyboard,
with no frequent workarounds:
- secure by default;
- text moves both ways in a few taps;
- Hebrew typing works;
- no stuck buttons or keys.

### 9.1 S1: HTTPS feasibility experiment (zero cost)

**Goal:** show on your PC and iPhone that a free hostname plus a Let's Encrypt certificate gives a
trusted HTTPS/WSS connection on the LAN, with the touchpad unchanged.

**Already done**, read-only and without accounts: provider documentation, PSL, CAA, and your Wi-Fi
resolvers (§3.3).

**Steps.** 🔒 marks a step that needs your approval, or that you do yourself. Nothing in S1 creates
accounts, changes network settings or touches your iPhone without it.

| # | Who | Step | Demonstrates |
|---|---|---|---|
| 1 🔒 | You | Create a free account at the chosen provider and register a name that doesn't identify you. Create a token, narrowed to that name where the provider allows it. Enter the token yourself in your own terminal, with a prompt that doesn’t echo it or save it to shell history; never in chat, the repository or logs | — |
| 2 🔒 | Me | Set the name's A record to the PC's current Wi-Fi address through the API. Check that it resolves through a public resolver, through your Wi-Fi resolvers and on the PC | 1. A free hostname resolving to the PC's private address, and the provider accepting it |
| 3 🔒 | Me | Install the ACME client for your user only: acme.sh inside WSL (nothing installed on Windows itself), set to Let’s Encrypt; Posh-ACME only if we fall back to DuckDNS. Afterwards, remove the token copy acme.sh keeps. Get a **staging** certificate to test the DNS-01 flow, then a **production** one. Key and certificate stay in your user profile | 2. A publicly trusted certificate without buying a domain |
| 4 🔒 | Me | The smallest host change, the start of M1.0a, on a branch with tests: `--tls-certificate <file>` and `--public-name <name>`; HTTPS and WSS on the existing port; Host, Origin and CSP for the name; QR code with the `https://` URL. Same exe and port, so today's firewall rule still applies | — |
| 5 | Me | TLS integration test with a test certificate; existing tests, smoke and browser checks still pass | No regression |
| 6 🔒 | You | Run the host on the LAN as in earlier device tests and scan the QR code on the iPhone. Expect: lock icon and no warning; pairing works; Settings shows a secure connection; a quick touchpad pass (move, taps, tap-drag, scroll, pinch, scroll zone) with latency similar to HTTP. Repeat with iCloud Private Relay on and off | 3. Safari without warnings · 4. WSS works · 5. Touchpad unchanged |
| 7 | Me + you | **Renewal:** renew early with the ACME client; the host uses the new certificate after a restart (hot swap comes in M1.0a), and the phone reconnects after a reload. **Address change:** point the record at another address and back, and time how long the phone takes to follow. **Host restart:** in S1 this still means pairing again (persistent trust comes in M1.0a) | 6. A workable renewal and reconnect strategy |

**Success:**
- the iPhone resolves the name to the PC, with and without Private Relay;
- Safari shows no certificate warning;
- `wss://` connects;
- the touchpad passes the quick check;
- a renewal completes without editing DNS by hand.

**If something fails:**
- The provider refuses private addresses → the next provider.
- The iPhone can't resolve the name → find out whether Private Relay or the network is
  responsible, then choose between a router exception (your setting), mkcert, or the distribution
  options.
- WSS fails → serve WebSockets over HTTP/1.1 only.

**Rollback:**
- delete the record, token and account at the provider;
- remove the certificate files and the ACME client;
- drop the branch if we don't continue.

**To start, I need:**
1. your OK to use dynv6 (DuckDNS as the fallback);
2. your account and token (step 1);
3. OK to install the ACME client for your user;
4. OK for the step-4 host change on a branch;
5. a short device session.

## 10. Testing strategy

**Automated** (each phase adds to the existing 138 + 106 tests, smoke and browser checks):
- **Contract fixtures:** every new message, with valid and invalid cases (oversized text, lone
  surrogates, unknown keys, too many chords, forbidden action kinds). Both languages run them.
- **Web unit tests:**
  - the mirror-buffer diff, **replaying the real iOS event recordings from S2**;
  - modifier state machine, key repeat, transfer splitting and Retry, feature gating from
    `session.ready`.
- **.NET unit tests:**
  - key table → VK; chord batch order, built as pure functions (like `BuildZoom`);
  - Unicode runs (surrogates, newline → Enter); edit batches;
  - held keys released on every path; transfer assembler limits and timeouts; `ClipboardPolicy`
    markers;
  - action validation; device store (fake DPAPI); renewal scheduling and IP-change logic (fake
    clock); DNS provider adapter (fake HTTP).
- **Integration (Host.Tests):**
  - Kestrel over TLS with a test certificate, `wss` client;
  - 4009 on non-secure sessions; keyboard reaching the recording controller; held keys released
    when the connection drops; transfer round trips;
  - **canary tests:** a known string sent as text and clipboard must not appear in console or
    dry-run output.
- **Smoke and browser checks** (loopback, which browsers treat as a secure context):
  - keyboard and transfer panels;
  - clipboard permissions granted through the Chromium DevTools protocol;
  - layout under a simulated small `visualViewport`;
  - no horizontal overflow.
- **Opt-in real-Windows tests** (same isolation rules as today's test):
  - Typing needs focus, so the keyboard test window must be the foreground window. The test checks
    that before every batch and otherwise skips without typing.
  - Real clipboard tests stay manual: the clipboard belongs to the user.
- **Certificate automation tests:** the provider adapter against fakes, plus an end-to-end run
  against Let's Encrypt staging.

**On the real iPhone** (checklist sections to add):
- **HTTPS onboarding:**
  - scan, see no warning, pair;
  - restart the host: no pairing again;
  - change IP: no pairing again;
  - rebinding router: guidance shown.
- **Keyboard** (S2 scenarios × S3 apps):
  - English and Hebrew;
  - emoji, autocorrect, predictions, swipe typing, dictation;
  - Backspace hold, Return, modifiers, Alt+Tab;
  - switching to the pad and back;
  - interruptions (Control Center, lock, app switch) with a modifier held.
- **Transfer:**
  - both directions; 100 KB text;
  - reconnect mid-transfer;
  - a copy marked private by the source app (e.g. a password manager that sets the markers);
  - Copy, Share and Open on the phone.
- **Touchpad regression:** short version of §2/§3 of the existing checklist, every phase.

## 11. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| Routers or resolvers drop private DNS answers† | No secure connection on those networks | Your home Wi-Fi passed; S1 checks the iPhone (Private Relay). Host self-check and guidance; mkcert as the fallback |
| Free provider policies: no SLA; dynv6 may delete accounts whose IP rarely changes; providers can suspend signups (deSEC did) | HTTPS stops; the name may be lost | Startup self-check; the provider is swappable behind `IDnsProvider`; mkcert as the fallback |
| Provider token stolen from the PC | The name can be pointed elsewhere and the origin taken over | DPAPI; least-privilege token; revoke it at the provider |
| Shorter certificate lifetimes† | More frequent renewals; the provider must be reachable more often | Renew at two thirds of the lifetime, ARI, retries; DNS-PERSIST-01 when available† |
| iOS keyboard quirks | Wrong text on the PC | Mirror-buffer diff, recorded fixtures, device matrix |
| Caret out of sync (emoji, PC caret moved by the mouse) | Edits hit the wrong text | Resets on clicks, Enter and navigation keys; grapheme units; `back` ≤ 64 |
| Stuck modifier keys | PC behaves oddly | Atomic chords; holds only via the lease; release on every end path |
| Unicode ignored by some apps (games, VMs) | Typing fails there | Paste via clipboard; VK typing for ASCII as a later option |
| Clipboard privacy | Sensitive text leaves the PC | Explicit only; markers; TLS only; no logs or history |
| Large transfers starve input | Touchpad stutters | 16 KB parts, send lanes, existing backpressure |
| Typing into the wrong window | Text lands somewhere unexpected | No replay after reconnecting; active-app name later |
| Scope creep (actions, layouts) | Delay and complexity | M1 fixed to `keys` and the catalog; no editor |
| Touchpad regression | Core value lost | Pointer path untouched; tests; device re-check every phase |

## 12. Freeze investigation (follow-up, parallel to M1)

The 1-2 s freezes stay an **open investigation**. Diagnostics remain available.

**Proposed steps:**
1. **"Mark freeze" button** in the Diagnostics panel. It snapshots the last 30 s of timing samples
   (RTTs, host gaps, frame gaps, send backlog, host stalls) with timestamps, ready to copy. It
   contains no content, and copying works once the connection is HTTPS.
2. **Experiment matrix** for the owner: about 10-minute sessions each, counting freezes.
   - charger vs battery;
   - PC Wi-Fi adapter power saving at maximum performance vs default;
   - 5 GHz vs 2.4 GHz;
   - VPN client connected vs disconnected;
   - iPhone Low Power Mode on and off.
3. **At the times of marked freezes:**
   - read Windows' WLAN-AutoConfig operational log (scans, roaming);
   - optionally capture with `pktmon` to see TCP retransmissions. Payloads are encrypted from M1.0a on.
4. **Only if evidence shows TCP head-of-line blocking:** consider an unreliable channel for motion
   (a WebRTC data channel) in a later milestone. That is a large change and is not planned.

## 13. Future backlog (documented, not in M1)

| Direction | Foundation laid in M1 |
|---|---|
| Configurable three- and four-finger gestures | Gesture recognizer is pure and tested; triggers resolve to action definitions |
| Gesture-to-action mapping with defaults | Action definitions, validation, catalog |
| Shortcut buttons and an editable layout | Catalog, dock and panels as separate components |
| Profiles that follow the active Windows app (default: only contextual actions change, the pad stays put) | Action layer; foreground detection planned without window titles |
| Context-aware information and actions | Host → phone message lanes |
| Full Transfer Hub: files, images, links | Transfer ids and states; HTTPS endpoints for files |
| Phone button that captures a Windows screenshot and sends it | Transfer Hub plus a tier-1 action |
| Live system and app widgets | Host → phone messages |
| Optional Chrome or VS Code extensions, only after maximizing what works without them | Tier rules; integrations as triggers |
| Hardware keyboards on iPad; Android Chrome | Key table uses W3C names; the diff design suits Android's composition-heavy keyboards |

## 14. Decisions

**Approved by the owner (2026-11-03):**
- Zero cost for development and personal use; infrastructure for distribution is decided later.
- TLS before keyboard and clipboard. No sensitive input or clipboard transfer over unencrypted LAN
  connections. Host-side authorization and feature gating.
- Persistent, revocable per-device credentials protected with DPAPI.
- Clipboard transfer only on explicit user action, no persistent history, and no keyboard or
  clipboard content in logs. Known privacy markers are respected, without promising that all
  sensitive content is detected.
- Approved-network restrictions.
- Transfer before the full keyboard; the 1 KB limit and the shared reliable budget are fixed first.
- Unicode for text, virtual keys for shortcuts; a small typed action system starting with `keys`.
- A compact dock with smaller mouse buttons; existing touchpad behavior preserved.
- Gesture mapping, profiles and the layout editor stay in later milestones.
- Autocorrect configurable, with the default decided by testing on the iPhone.

**Resolved in S1 (2026-11-03):** provider dynv6 (`dynv6.net`, a dedicated account); acme.sh 3.1.6 inside
WSL with Let's Encrypt and a custom DNS hook that keeps the token out of process arguments; the host
change on branch `s1-https-wss`. Verified on the owner's iPhone ([s1-https.md](../s1-https.md)).

**Open, later in M1** (current assumptions; say if you disagree):

| # | Decision | Assumption | Alternatives |
|---|---|---|---|
| 4 | Renewal in the personal phase | The host renews at startup through the provider adapter | A scheduled task running the ACME client |
| 5 | Address updates | The host updates the A record on IP changes | A DHCP reservation on your router |
| 6 | Device trust details | 90 days without use; all features for a paired device | Shorter; per-feature permissions |
| 7 | Transfer transport | Socket parts for text; HTTPS endpoints for files later | Everything over the socket |
| 8 | Default for the mouse buttons | Compact (Full / Compact / Hidden) | Full |
| 9 | Host shell | Console through M1.2; minimal tray app in M1.3; installer later | Tray earlier |

**Questions only you can answer:**
- Which hostname would you like (one that doesn't identify you)?
- Which Windows apps matter most to you for typing Hebrew and pasting?
- Do you use a password manager on the PC, so the privacy markers can be tested with it?

## Sources

- Let's Encrypt lifetime schedule (secondary reports of the official announcement; confirm on
  letsencrypt.org): https://linuxiac.com/lets-encrypt-to-cut-certificate-lifetimes-to-45-days-by-2028/ ,
  https://cybersecuritynews.com/lets-encrypt-45-days-certificate/amp/
- Let's Encrypt rate limits: https://letsencrypt.org/docs/rate-limits/ ; Public Suffix List: https://publicsuffix.org/
- WebKit autocorrect input type: https://bugs.webkit.org/show_bug.cgi?id=164077 ; 2025 report:
  https://lists.w3.org/Archives/Public/public-webapps-github/2025Nov/0239.html ; prediction bar and
  programmatic selection: https://bugs.webkit.org/show_bug.cgi?id=265674
- SendInput and UIPI: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput ;
  KEYBDINPUT (`KEYEVENTF_UNICODE`): https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-keybdinput
- Clipboard formats, including the clipboard-history and monitor-exclusion formats:
  https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats ; listener:
  https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-addclipboardformatlistener
- Clipboard API secure-context rules: https://developer.mozilla.org/en-US/docs/Web/API/Clipboard_API
- Safari's 7-day cap on script-writable storage and the Home Screen exemption:
  https://webkit.org/blog/10218/full-third-party-cookie-blocking-and-more/
- Public Suffix List (checked 2026-11-03): https://publicsuffix.org/list/public_suffix_list.dat
- deSEC: https://desec.readthedocs.io/en/latest/dns/domains.html ,
  https://desec.readthedocs.io/en/latest/auth/tokens.html ,
  https://desec.readthedocs.io/en/latest/rate-limits.html ,
  https://desec.readthedocs.io/en/latest/dyndns/update-api.html ; address blocklist:
  https://talk.desec.io/t/ip-address-8-8-8-8-not-allowed/1239
- dynv6: https://dynv6.com/docs/apis , https://dynv6.com/terms ; acme.sh plugin source (mirror):
  https://code.nicolabs.net/nicolabs/acme.sh/src/branch/master/dnsapi/dns_dynv6.sh
- DuckDNS: https://www.duckdns.org/spec.jsp , https://www.duckdns.org/tac.jsp ; single TXT value:
  https://github.com/infinityofspace/certbot_dns_duckdns/issues/21
- deSEC registration suspension (official forum): https://talk.desec.io/t/dedyn-io-registration-suspended/1837
- dynv6 REST API spec: https://github.com/dynv6/api-spec (api/openapi.yml)
- Posh-ACME plugins (DeSEC, DuckDNS): https://powershellgallery.com/packages/Posh-ACME/4.27.0
- iCloud Private Relay and DNS: https://support.apple.com/en-ke/guide/security/secad8ce3233/web ,
  https://docs.dns0.eu/known-issues/icloud-private-relay
- Earlier analysis: [https-trusted-origin.md](https-trusted-origin.md)
