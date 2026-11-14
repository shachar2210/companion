# Trusted HTTPS for a LAN device: options and recommendation

Status: **analysis for decision** (M0 deliverable). Nothing here is implemented yet; M0 runs on
explicitly labeled development HTTP. Researched November 2026; re-check the facts marked † before
committing, because browser and CA policies in this area change.

## Why it matters

- **Secure-context web APIs.** The asynchronous Clipboard API, `crypto.subtle`, service workers
  (offline app shell) and the Wake Lock API are only available over HTTPS. Text/clipboard transfer
  in M1 depends on this.
- **Confidentiality and integrity on the LAN.** Over HTTP, anyone who can observe or intercept local
  traffic can read credentials, hijack the session or inject script into the controller page.
- **The spec's constraints.** No manual certificate trust ("local IP + self-signed is not acceptable as
  final UX"), no cloud relay, no accounts, no native app.

## Constraints that rule out the obvious answers

1. **No public certificate for a private address or internal name.** Publicly trusted CAs must not
   issue certificates for reserved IP addresses (RFC 1918) or internal names such as `.local` (CA/Browser Forum
   Baseline Requirements). Let's Encrypt's IP-address certificates (generally available since January 2026,
   mandatory six-day lifetime) are for public IPs.†
2. **Self-signed means manual trust on iOS.** The user must install a configuration profile and then
   enable full trust under Settings › General › About › Certificate Trust Settings. That is fine for a
   developer (e.g. mkcert) but rejected for users.
3. **Mixed content.** A page loaded over HTTPS cannot open `ws://` or `http://` connections to the
   PC, so "host the UI on a public HTTPS site, keep the LAN socket plain" does not work.
4. **Local Network Access in Chromium.** Chrome prompts before a public site may reach local
   addresses (shipped in Chrome 142; WebSockets covered; WebRTC planned).† A page served *from* the
   LAN device is not affected. WebKit's behavior must be tested on the iPhone.

## Option A: per-installation subdomain with a publicly trusted certificate (the "plex.direct" model)

**How it works**

1. The project owns a domain, say `lan.example` (placeholder), ideally listed on the Public Suffix List.
2. On first run the host generates an installation ID and its ACME account and TLS keys. **Private keys
   never leave the PC.**
3. A small "challenge relay" service lets each installation write only its *own* `_acme-challenge`
   TXT record (acme-dns-style delegation with per-installation credentials).
4. The host obtains and renews a **wildcard** certificate `*.<id>.lan.example` from Let's Encrypt
   through the DNS-01 challenge (wildcards require DNS-01).
5. The project's authoritative DNS answers names that encode the IP, e.g.
   `192-168-1-18.<id>.lan.example → 192.168.1.18`, so no IP registration is needed.
6. The QR code becomes `https://192-168-1-18.<id>.lan.example:47615/#pair=…`. The host serves the
   page and `wss://` from the same origin; all traffic stays on the LAN.

**Pros**

- A full secure context with standard WebPKI and no custom crypto. The certificate key stays on the PC.
- The M0 architecture is unchanged: the host serves the client, the socket is same-origin `wss://`,
  and HTTP endpoints remain available for file transfer (Release 0.3).
- Proven at scale: Plex issues per-server certificates under `*.plex.direct` and resolves IP-encoded names.
- Rate limits are manageable. Let's Encrypt allows 50 certificates per registered domain per 7 days
  (global, all accounts), determined with the Public Suffix List; a PSL entry makes each
  installation its own registered domain, or an override can be requested.†

**Cons and risks**

- **Infrastructure to run indefinitely:** domain, authoritative DNS, challenge relay, abuse handling. If
  it goes away, certificates stop renewing and HTTPS breaks within one certificate lifetime (and CA
  lifetimes are getting shorter).
- **DNS rebinding protection.** Many routers and filtering resolvers drop public names that resolve
  to private IPs, so the name does not resolve on those networks. This is the most common
  `plex.direct` failure; the fix is a per-domain router exception. Needs detection and guidance in the host.
- **Internet DNS is needed when connecting**, so a LAN without internet fails unless the answer is cached.
- **The origin includes the IP**, so a DHCP change means a new origin (storage, home-screen icon).
  Mitigate with a DHCP reservation, or later a stable per-device name updated by the host.
- **Privacy:** the DNS operator sees lookups (that someone uses Companion and their private IP).
  Certificate Transparency logs show `*.<id>.lan.example`, a random ID with no IP in it.
- **The relay is security-critical:** it must only allow an installation to manage its own record. Add
  CAA records that restrict issuance to the chosen CA (and account).

## Option B: trusted static client plus a WebRTC data channel pinned by the QR code

**How it works**

1. The web client is served from a public HTTPS origin (static hosting, versioned immutable
   deploys). That gives a secure context with a stable URL.
2. The host runs a WebRTC endpoint (ICE-lite on a UDP port, DTLS certificate generated locally). The
   QR code carries the host IP:port, the DTLS certificate fingerprint and the pairing token in the
   URL fragment, e.g. `https://app.example/#h=192.168.1.18:47616&fp=…&pair=…`.
3. The page builds the remote session description from the QR data without a signaling server, as
   libp2p's *WebRTC Direct* transport does with a certificate hash in the address. The browser
   verifies the host's DTLS fingerprint during the handshake. Pairing and auth then run inside the
   encrypted channel.
4. Data channels match the protocol's needs exactly: an unordered, unreliable channel for motion and a
   reliable, ordered one for buttons and transfers.

**Pros**

- No CA, no DNS service, no per-installation certificates. The QR code is the trust anchor, and
  certificate pinning is stronger than WebPKI here.
- A stable app URL, which suits Safari 26, where any site added to the Home Screen opens as a web app.
  A service worker can cache the client.
- No dependency on DNS rebinding policy. Once cached, it works on a LAN without internet.

**Cons and risks**

- **A large host-side stack** (ICE, DTLS, SCTP). It needs a mature library (C#: SIPSorcery; or a
  Go/Rust sidecar such as Pion or webrtc-rs) and a license review.
- **Unverified on iPhone Safari.** Signaling-less ICE-lite to a private IP, Safari's mDNS-obfuscated host
  candidates, and API gaps reported for Safari in libp2p discussions all need checking. This is the
  highest technical risk of either option.
- **Chromium's Local Network Access is planned to cover WebRTC,** which would add a permission
  prompt on Android and desktop Chrome.†
- **Supply chain:** whoever controls the static site can ship code to every user's controller. This
  needs reproducible, signed releases and a strict CSP. Fetching the client also tells the hosting
  provider when it is used, unless it is served from cache.
- File transfer must be chunked over data channels, which is more work than HTTP uploads.

## Rejected approaches

| Approach | Why |
|---|---|
| Self-signed certificate or private CA | Manual profile install plus a trust toggle on iOS. Acceptable only for developer testing (mkcert). |
| A shared wildcard certificate whose private key ships to everyone ("IP-in-hostname" services) | Anyone can impersonate any installation; CAs revoke certificates whose keys are public. |
| A certificate for the private IP itself | Not issuable for reserved addresses; public-IP certificates are short-lived and irrelevant on a LAN. |
| `.local` / mDNS names over HTTPS | No public CA can issue for internal names. |
| HTTPS page in the cloud + `ws://` to the PC | Blocked as mixed content. |
| Tunnels or relays (ngrok, Tailscale Funnel, cloud relay) | Non-goals: traffic leaves the LAN, accounts required. |
| Native app, App Clip, Bluetooth-first | Non-goals for the initial releases. |

## Comparison

| | A: per-install subdomain + ACME | B: static client + WebRTC |
|---|---|---|
| Manual steps for the user | None (router exception on some networks) | None (permission prompt in some Chromium builds) |
| Trust model | WebPKI (public CA), key on the PC | Fingerprint pinned by the QR code |
| Project-operated services | Domain, DNS, challenge relay | Static hosting only |
| Internet needed | Certificate issuance/renewal; DNS on connect | First load (then cached) |
| Host complexity | Low (TLS in Kestrel + ACME client) | High (WebRTC stack) |
| iPhone Safari risk | Low (ordinary HTTPS) | High (needs a spike) |
| Known failure mode | DNS rebinding filters | Unknown until tested |
| Future file transfer | Plain HTTPS uploads/downloads | Chunked data channels |

## Recommendation

**The safest route without manual certificate trust is Option A**, with these guardrails:

- Per-installation wildcard certificates under a project domain on the Public Suffix List.
- Keys generated and kept on the PC.
- A challenge relay that can only touch the caller's own record, plus CAA records pinning the CA.
- Automatic early renewal.
- Host-side detection of DNS-rebinding blocking, with router instructions.
- Sensitive features enabled only when the page is actually loaded over HTTPS.

It relies on ordinary HTTPS in Safari, keeps the M0 architecture, and has a known, diagnosable
failure mode.

Keep **Option B** as the documented alternative. Prefer it if DNS-rebinding failures are common on
real test networks, or if running DNS infrastructure is unacceptable for the project, but only after
a spike proves the connection works on iPhone Safari.

**Decision needed from the project owner:** own a domain and operate a small DNS/ACME service
(A), or host a static site and take on the WebRTC stack (B).

**Proposed M1 spikes (1-2 days each)**

1. A: a test domain with a resolver that returns private IPs for IP-encoded names, plus a Let's
   Encrypt *staging* wildcard through DNS-01. Load it on the iPhone over home Wi-Fi, and note DNS
   rebinding behavior on at least three routers or resolvers.
2. B: a minimal ICE-lite endpoint and a static page. Check whether iPhone Safari connects using only
   the fingerprint from a QR code.

## Sources

- Let's Encrypt rate limits: https://letsencrypt.org/docs/rate-limits/
- Let's Encrypt IP-address and short-lived certificates: https://letsencrypt.org/2025/07/01/issuing-our-first-ip-address-certificate.html
- Chrome Local Network Access: https://developer.chrome.com/blog/local-network-access ; WebSockets intent to ship: https://groups.google.com/a/chromium.org/g/Blink-dev/c/O6GMKt44Ups
- Plex `plex.direct` and router DNS-rebinding protection: https://forums.plex.tv/t/adding-plex-direct-to-dns-rebinding-protection-whitelist/754355 , https://forums.plex.tv/t/plex-cannot-install-ssl-plex-direct/714656
- libp2p WebRTC Direct (certificate hash, no signaling): https://libp2p.io/guides/webrtc ; browser support discussion: https://github.com/libp2p/specs/issues/220
- Safari 26 Home Screen web apps (WebKit, "News from WWDC25"): https://webkit.org/?p=16993 and the spec's reference https://webkit.org/blog/17333/webkit-features-in-safari-26-0/
- Secure-context restrictions of the Clipboard API: https://developer.mozilla.org/en-US/docs/Web/API/Clipboard_API
