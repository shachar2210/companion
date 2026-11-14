# HTTPS for a new user: the M1.7 design

Date: 2026-11-06. Facts marked † change over time; they were checked on this date.

## The problem

Safari gives Companion's phone app the clipboard, keyboard focus and a Home Screen install only on a secure
(HTTPS) origin. A secure origin needs a certificate the iPhone trusts, and a name that resolves to the PC on
the home network.
- **What worked so far:** the owner's S1 setup (a dynv6 name and a Let's Encrypt certificate through DNS-01,
  via acme.sh in WSL). It was one person's hand-made setup.
- **What M1.7 needs:** the same result for someone who has never used a terminal, at no cost, with traffic
  staying on the LAN.

## Options evaluated

| Option | Works with iPhone Safari and the Home Screen app? | Cost and accounts | Verdict |
|---|---|---|---|
| **Let's Encrypt certificate for the PC's LAN IP** | — | — | **Impossible.** Let's Encrypt issues IP certificates only on its 6-day `shortlived` profile and only for addresses it can reach; private (RFC 1918) addresses are reserved and never get a publicly trusted certificate (CA/Browser Forum Baseline Requirements).† |
| **Free dynamic DNS name + Let's Encrypt via DNS-01, automated by Companion** (dynv6) | Yes: a publicly trusted certificate; nothing to install on the phone. Proven on the owner's iPhone since S1 (2026-11-03) | Free dynv6 account (e-mail) and a token the user pastes once | **Chosen.** |
| Same with DuckDNS | Yes | Free; sign-in with Google/GitHub/… | Fallback. Its API puts the token in the URL (against our rule that tokens go only in headers), allows one TXT value per account name, and its token covers the whole account. |
| Same with deSEC (`dedyn.io`) | Yes | Free | New `dedyn.io` registrations have been suspended since 2026-09-21; no date to resume.† |
| A local CA (mkcert-style) installed on the iPhone | Yes, after the user installs a profile **and** turns on full trust in Settings › General › About › Certificate Trust Settings, on every phone | No account | Deferred in M1.7. It needs per-phone steps users find hard (and iOS has had bugs hiding the trust switch). A root that can sign for any name is a real risk; name constraints would limit it, but how iOS enforces them isn't verified. It also needs a safe way to get the profile onto the phone. **M1.9: built as the experimental Local HTTPS** with a *single-use* root (its key is destroyed after signing, so it can't sign for any other name), a `.local` name Companion answers itself, and an HTTP download checked by fingerprint: [local-https.md](local-https.md). Not yet tested on a real iPhone. |
| Per-installation names under a project domain (like Plex's `plex.direct`) | Yes | A paid domain, plus a maintained service holding the DNS credential | Excluded for the Alpha: no paid domain or maintained infrastructure. |
| A shared certificate shipped with the app | — | — | **Rejected:** the private key would be public, so anyone could impersonate any installation. |
| Free `sslip.io`/`nip.io`-style names with a public TXT store | — | — | **Rejected:** anyone can get a certificate for `192-168-1-20.<domain>`, which is the same name on millions of networks. |
| Tunnels or relays (Tailscale, Cloudflare Tunnel) | — | — | Out of scope: an app on the phone, or traffic through outside servers. |

## The chosen design

### What the user does, and what is automatic

1. **User:** create a free dynv6 account (e-mail, confirm the e-mail).
2. **User:** on dynv6's Keys page, create an HTTP token and paste it into Companion. Companion checks it right
   away (it lists the token's names) and keeps it encrypted with DPAPI for this Windows user.
3. **User:** pick "Create a new private name" (recommended) or a dynv6 name they already have, and tick
   "I agree to the Let's Encrypt Subscriber Agreement" (linked from the CA's own directory).
4. **Automatic, after that:**
   - **The name:** a random `pc-xxxxxxxxxx.dynv6.net`, created with no address yet.
   - **The first certificate:** Let's Encrypt over DNS-01, typically one to three minutes.
   - **The A record:** pointed at the PC's private LAN address, only while the network is an approved one
     (M1.0b's `DnsAddressKeeper`, unchanged).
   - **Renewal:** about every two months, swapped in without disconnecting the phone.

The user never opens a terminal or edits a file. The only outside accounts are dynv6 and Let's Encrypt (no
Let's Encrypt account to create: Companion registers a key-only account, no e-mail).

### How it works (Companion.Host, reusable for a future macOS host)

**`AcmeClient`:** a small RFC 8555 client with ES256 JWS.
- **Account key:** a P-256 key, kept with DPAPI.
- **Nonces:** single-use; a `badNonce` is retried once.
- **Waits:** `Retry-After` is honored and reported.
- **Renewals:** ACME Renewal Information (ARI, RFC 9773), so a renewal names the certificate it replaces.
  ARI renewals are exempt from Let's Encrypt's rate limits.†
- **Why in-house:** the .NET ACME libraries are unmaintained or archived, and the protocol subset needed is
  small and fully tested against a fake CA.

**`Dynv6Account`** (dynv6 REST API v2, bearer token in the header only):
- **Calls:** list names, create a name, and add or remove the `_acme-challenge` TXT record.
- **Never:** an AAAA record, a public address, or any other record.

**`DnsTxtProbe`:** before asking Let's Encrypt to validate, Companion asks dynv6's own name servers directly
whether the proof is visible.
- **Why:** a failed validation counts against the CA's limit of 5 per name per hour.
- **If they never show it within 3 minutes:** the attempt stops without asking the CA.

**`ManagedHttps` and `RenewalPolicy`:**
- **Renewal timing:** at two thirds of the lifetime (day 60 of 90 today, day 30 of 45 later) or inside the
  CA's suggested window, and always at least 7 days before expiry.
- **One attempt at a time.**
- **After a failure:** wait 1, 3, 6, 12, then 24 hours, or longer if the CA says so.
- **A rate limit:** holds even a manual "Renew now" until it ends.
- **Weekly guard:** at most 4 certificates per name per week (Let's Encrypt allows 5 for the same name).
- **Each certificate:** a new key.

**Storage** (`%LOCALAPPDATA%\Companion\https`):
- **The certificate with its key:** one DPAPI file, so they are always replaced together.
- **The ACME account and the dynv6 token:** DPAPI.
- **`renewal.json`:** timing only, no secrets.

**The host** (`HostRuntime`, with `HostRuntimeOptions.Managed`):
- **At start:** it loads the certificate. With none, or an expired one, it requests one first (within the
  same rules).
- **While running:** it checks every 12 hours and swaps a renewed certificate in from the next TLS handshake
  (`CompanionServer.ReplaceCertificate`), so open sessions keep going.
- **If HTTPS isn't available:** it never falls back to HTTP.

### Privacy and trust

- **The name is public:** every certificate is listed in Certificate Transparency logs. The random name says
  nothing about the user.
- **The A record publishes a private address** (e.g. `192.168.1.20`): not reachable from the internet, and
  only meaningful inside the home network.
- **dynv6 and anyone holding the token are in the trust chain:** they could point the name elsewhere and get
  a certificate for it.
  - **Mitigations:** the token is DPAPI-protected and never logged; pairing approval and device secrets still
    protect the PC itself.
  - **Recommended:** a dedicated dynv6 account.
- **Phone-to-PC traffic stays on the LAN.** The internet is used for DNS, the dynv6 API and Let's Encrypt only.

## Known limits

- **External accounts:** the dynv6 account is a manual step (about 5 minutes). There is no fully automatic,
  free, trustworthy alternative today (see the table).
- **dynv6's terms:** it may delete inactive accounts, including ones "whose IP addresses do not change
  regularly".
  - **Detection:** Companion's DNS check and renewal notice it.
  - **Recovery:** a new name, then the phone pairs once more (a new origin).
- **DNS rebinding protection:** some routers, DNS filters and iCloud Private Relay setups drop public names
  that resolve to private addresses.
  - **What Companion does:** it reports it ("your router's DNS may hide this kind of address").
  - **What it won't do:** change the router or the iPhone's DNS. The fix is the user's (a router allow-list
    entry, or another DNS).
- **Not yet verified:** Let's Encrypt production issuance by Companion's own client hasn't run against the
  real service. Only the fake CA in the tests has exercised it. The protocol steps are the same ones S1 used
  through acme.sh, and the first real run is part of the manual checklist (§8l).
  - **To test without trusted certificates:** `Companion.exe --acme-staging` uses Let's Encrypt's staging CA.
    Its certificates aren't trusted by phones.
- **Advanced path:** "I already have a certificate" accepts PEM files (as M1.6 did); then renewing them is up
  to the user.

## Sources (checked 2026-11-06)

- Let's Encrypt profiles (lifetimes, IP identifiers only on `shortlived`): https://letsencrypt.org/docs/profiles/
- Let's Encrypt rate limits (5 failed authorizations per name per hour, 5 duplicates per week, ARI exemption):
  https://letsencrypt.org/docs/rate-limits/
- 45-day certificates and renewals: https://letsencrypt.org/2026/02/24/rate-limits-45-day-certs.html
- IP and 6-day certificates (2026): https://www.helpnetsecurity.com/2026/01/20/lets-encrypt-6-day-tls-certificates/
- dynv6 REST API (zones, records, bearer tokens): https://github.com/dynv6/api-spec (`api/openapi.yml`)
- iOS certificate trust settings for installed roots: https://docs.webmate.io/app-testing/install-certificates-ios/ ,
  https://developer.apple.com/forums/thread/764673
- Earlier comparison (deSEC suspension, DuckDNS, PSL): [m1-plan.md](reports/m1-plan.md) §3.3, [https-trusted-origin.md](reports/https-trusted-origin.md)
