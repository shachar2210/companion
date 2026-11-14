# Local HTTPS (experimental)

Built in M1.9; last updated 2026-11-14 (M2.0).

**Status: experimental, working on one real iPhone.** Tested automatically (unit and integration tests with fakes, a
dry-run host on loopback, headless Chrome). On 2026-11-14 the owner ran it on their iPhone from an isolated test copy,
and these passed ([m1.9-report.md §11](reports/m1.9-report.md#11-the-real-iphone-test-owner-2026-11-14)):
- the certificate download, installing it, and full trust;
- the SHA-256 fingerprint on the iPhone matching the PC's, in full;
- Safari over `https://companion-….local`, pairing and use;
- the pairing order of the polish pass: the *Open Companion* code, the Home Screen app, pairing from it.

The rest of the [real-iPhone checklist](#9-real-iphone-acceptance-checklist) (network changes, replacing the
certificate, switching methods, expiry, other iPhones) is unverified; don't describe Local HTTPS as supported or
production-ready before it passes.
Trusted HTTPS (dynv6 + Let's Encrypt) stays the recommended method and the first-run setup's default.

## 1. Two ways to a secure address

Safari gives Companion's phone app the keyboard focus, the clipboard, the camera and a Home Screen install only on a
secure (HTTPS) origin. Companion now offers two ways to get one, in the same app, with the same phone app, pairing,
security checks and features. One is used at a time.

| | **Trusted HTTPS** (M1.7, recommended) | **Local HTTPS** (M1.9, experimental) |
|---|---|---|
| Certificate | Let's Encrypt, for a free dynv6 name (or the owner's own files) | Made by Companion for this PC's `.local` name |
| On the iPhone | Nothing to install | Install the certificate once and turn on full trust (a few minutes per iPhone) |
| Accounts and internet | A dynv6 account; internet for the certificate and DNS | None |
| Address | `https://pc-xxxxxxxxxx.dynv6.net:47615` | `https://companion-xxxxxx.local:47615` |
| Name lookup | Public DNS (some routers filter private answers) | The Wi-Fi itself (mDNS), answered by Companion |
| Renewal | Automatic, every ~2 months | None: after ~2 years a new certificate, installed again on each iPhone |
| Verified on a real iPhone | Yes (S1, M1.7) | First setup, Safari and pairing (2026-11-14); the rest not yet |

Neither is "safer" in general: Trusted HTTPS puts dynv6 and anyone with the token in the trust chain; Local HTTPS asks
the owner to add a trusted root to the iPhone. Their risks are different and are both described below.

## 2. One host, a replaceable certificate source

```text
 desktop.json "https":   (absent) = files     "managed"            "local"
                               │                  │                   │
 HostRuntime ─ certificate ─ Files            ManagedHttps         LocalCertificate
   source (exactly one)      TlsCertificate.  ACME + dynv6,        DPAPI store, checked
                             Load             renewal timer         against its own root
                               │                  │                   │
                               └──────── TlsCertificate (one name, one key) ──────┘
                                                  │
 shared, unchanged:  CompanionServer (Kestrel TLS, Host/Origin guard, LAN gate) · pairing and approval ·
                     trusted devices · FeaturePolicy · protocol · phone app · tray and window
                                                  │
 per method:         Trusted: DnsAddressKeeper (the dynv6 A record)     Local: MdnsResponder (the .local name),
                                                                         certificate download (on request)
```

- **`HostRuntimeOptions`** has three exclusive certificate sources: `CertificatePath`/`KeyPath`, `Managed`, `Local`. The
  runtime turns each into a `TlsCertificate`; from there, nothing knows or cares where it came from.
- **What is method-specific is small:** for Trusted, the DNS upkeep (only for `*.dynv6.net` names, as before); for
  Local, the name announcer and the certificate download. No second server, pairing system or security path.
- **Settings** (`DesktopSettings.Https`): absent means certificate files (M1.6), `"managed"` Companion's own Let's
  Encrypt certificate (M1.7), `"local"` Local HTTPS (M1.9). Switching changes only this field.
- **The console host** has `--local-https` (made on first use in `<state-dir>\local-https`; key **C** offers it to an
  iPhone), for development and the browser check.

## 3. Trust and security model

### The certificates (`LocalCertificateAuthority`)

- **Per installation:** a new root and server certificate, with new ECDSA P-256 keys, made only when the owner asks
  (setup or Settings). Nothing is shared between installations; nothing is bundled.
- **A single-use root.** The root's key exists only in memory while it signs the server certificate, and is destroyed
  before `Create` returns. It is never written anywhere.
  - **So:** the root an iPhone trusts can never vouch for anything else: not another name, not a website, not a later
    certificate. Stealing the PC's files can't produce a certificate the iPhone would accept for another site.
  - **The price:** Companion can't re-issue the server certificate by itself. A new one means a new root, installed
    again on each iPhone (§6).
  - **Compared with mkcert:** mkcert keeps its CA key, so a leaked key can sign for any site on every device that
    trusts it. Companion has no such key.
- **No name constraints.** With the key destroyed they would add nothing, and how iOS treats them on a root the user
  added isn't verified; adding them could only break the certificate.
- **The root:** `CN=Companion on <PC name> (<date>)`, `O=Companion (this PC only)`; CA with path length 0; key usage
  certificate and CRL signing only. The date tells an old one from a new one in the iPhone's lists.
- **The server certificate:** exactly one DNS name (`companion-xxxxxx.local`, random, says nothing about the owner) and
  no IP address; not a CA; digital signature; serverAuth only; SHA-256.
- **Apple's rules for certificates that chain to a root the user added** (iOS 13 and later): the name in the Subject
  Alternative Name, serverAuth in Extended Key Usage, SHA-2, and at most 825 days. Companion uses **800 days**.

### Where things are kept (`LocalHttpsStore`)

- **One file:** `%LOCALAPPDATA%\Companion\local-https\certificate.dpapi`, encrypted with DPAPI for this Windows user
  (with Companion's own entropy): the name, the root certificate, the server certificate and its key. Any change makes
  it unreadable; an unreadable file is moved aside (`.unreadable`) and the start says what to do.
- **Never** in the app's folder, the repository, a log, a URL or a message. Never sent to the iPhone.
- **Checked at every start:** valid now, for its one name, for TLS servers, and really signed by the stored root. The
  chain is built in memory against that root alone (`X509ChainTrustMode.CustomRootTrust`): no Windows certificate store
  is read or written, then or ever.

### Getting the root onto the iPhone (`CertificateDownloadServer`)

- **Why plain HTTP:** the iPhone doesn't trust Companion's HTTPS until it has this very root, and telling the owner to
  click through a certificate warning is not acceptable. So the download is HTTP, and kept as small as possible:
  - **one public file** (the root, DER, `application/x-x509-ca-cert`) at a random 128-bit path; everything else is 404:
    no page, no app, no socket, no pairing; nothing is accepted from the phone;
  - **only on request:** while the owner has "Install on your iPhone" open (or the setup's trust step), at most 10
    minutes, then the link stops working;
  - **only on the approved network** (the same LAN gate as the main listener) and from the same subnet;
  - **integrity by the owner's eyes:** HTTP can be tampered with on the way, so the PC shows the root's SHA-256
    fingerprint and the owner compares it with the iPhone's (the profile's More Details) before installing.
- **Another way:** Settings can save the root as a `.cer` file (public; no key in it), for when the download can't reach
  the iPhone. The fingerprint check applies the same way.

### What stays the same

- **Pairing and approval:** unchanged and mandatory: a single-use code, the owner's Approve on the PC, the confirmation
  code. Trusting the certificate gives an iPhone nothing but the ability to open the page.
- **Features:** granted exactly as for Trusted HTTPS (HTTPS session, device paired over HTTPS, approved network).
- **No fallback:** without a usable local certificate the host doesn't start, and says why. `--insecure-dev-http` is
  still only an explicit developer choice.

### Threats

| Threat | What happens |
|---|---|
| Someone on the Wi-Fi swaps the certificate during the download | The fingerprint differs; the owner doesn't install it. **This depends on the owner comparing**, which the screens ask for at the step itself |
| Someone on the Wi-Fi answers for `companion-xxxxxx.local` with their own address | The iPhone connects to them, TLS fails (they can't have a certificate for the name from this root), Safari shows an error and nothing is sent. A denial of service on the home Wi-Fi, like other LAN-local ones (M1.8 R4) |
| Malware running as the PC's user | It can read the DPAPI file and impersonate `companion-xxxxxx.local` to iPhones that trust this root, but no other site. It could already drive the PC directly, as with Trusted HTTPS (where it could take the dynv6 token) |
| The PC's disk is stolen | DPAPI ties the key to the Windows user's credentials. The root's key isn't there at all |
| An old certificate after a replacement | Its root stays trusted on iPhones that didn't remove it, but can't sign anything new, and its server key is gone from the PC |

### Full trust on the iPhone, in plain words

iOS installs a downloaded certificate as a profile, but uses it for websites only after the owner turns on **full
trust** for it in Settings › General › About › Certificate Trust Settings. iOS warns that a trusted root lets "third
parties view private data sent to websites". In general that's true: a root can vouch for any site. Companion's can't,
because the key that would sign anything else no longer exists. To undo it, turn the switch off there, or remove the
profile in Settings › General › VPN & Device Management.

## 4. Finding the PC by name, and address changes

- **The name:** `companion-xxxxxx.local`, random per installation. **Companion answers for it itself** (`MdnsResponder`,
  a minimal Multicast DNS responder, RFC 6762):
  - on the LAN address only, sharing UDP 5353 with Windows' own mDNS (address reuse, never exclusive);
  - only while LAN access is open (an approved network) and only for peers on the same subnet;
  - only its own name: an A record with this PC's address and an NSEC record saying there is no IPv6 address. It never
    answers other names, never queries, never forwards, and ignores other hosts' answers;
  - it announces itself at start and when the network reopens, and says goodbye (TTL 0) when it stops;
  - multicast answers at most once a second, all answers at most 20 a second; no timer of its own.
- **When the PC's address changes,** nothing changes for the iPhone: the host restarts on the new address (M1.8), the
  responder answers with it and announces it, and the certificate names no address, so it stays valid. The origin, the
  Home Screen app and the pairing stay the same. No DHCP reservation needed.
- **Why not the Windows computer name** (which Windows answers by itself): renaming the PC would change the origin, and
  Companion can't see or fix Windows' responder. **Why no IP address in the certificate:** the origin would change with
  every new address (pairing and Home Screen app again), and re-issuing needs a root key Companion doesn't keep.
- **Limits:** networks that keep devices apart (guest Wi-Fi, client isolation, some mesh systems or IGMP snooping) can
  block the name. Not verified on a real network yet (§8).

## 5. What the owner does on the iPhone

Once per iPhone, on the same Wi-Fi as the PC:

1. **Get it:** in Companion on the PC, *Install on your iPhone* (or the setup's step). Scan the QR code with the
   Camera, open the link, and **Allow** the configuration profile.
2. **Check and install it:** Settings shows *Profile Downloaded* (or Settings › General › VPN & Device Management).
   Tap *Companion on <PC> (<date>)*, *More Details*, the certificate, and compare its **SHA-256** with the fingerprint
   on the PC. Install it only if every pair matches.
3. **Trust it:** Settings › General › About › Certificate Trust Settings: turn it on, confirm.
4. **Home Screen (M1.9 polish):** scan the PC's *Open Companion* code (it opens the page, it doesn't pair), then in
   Safari Share (behind ⋯ on iOS 26), *Add to Home Screen*, *Add*. If Safari ever says *This Connection Is Not
   Private* for Companion, don't continue: the certificate isn't trusted (yet), or it was replaced. Repeat 1 to 3.
5. **Pair from the Home Screen app:** open Companion from the Home Screen, tap *Scan QR code* (or *Enter code*), and
   approve on the PC. The Home Screen app keeps its own pairing and settings, separate from Safari's. Safari alone
   works too: *Use in Safari instead* on the card Safari shows.

## 6. Expiry, renewal, recovery and backup

- **Expiry:** 800 days after it was made. The Overview and Settings warn 30 days before. An expired certificate stops
  the start, with *Make a new one in Settings › Connection*.
- **No automatic renewal**, by design (the root's key is gone). *Manage connection › Make a new certificate…*
  (confirmed) makes a new pair **for the same name**: the address, the Home Screen app and the pairing stay. Each
  iPhone installs and trusts the new root (and should remove the old one: the dates tell them apart).
  - **Today the new certificate is used at once:** iPhones can't connect until they trust it. An overlap (prepare,
    install on the phones, then switch) is future work.
- **Recovery:** a damaged or unreadable file (Windows profile reset, another Windows user, a restore onto another PC)
  stops the start with what to do: make a new certificate and install it on each iPhone again. Paired phones stay
  paired if the trusted-device store survived (also DPAPI).
- **Backup: deliberately none.** The server key is bound to this Windows user, and the root key no longer exists. A new
  PC gets its own certificate and name, and phones pair again. If you think the PC's key was copied, make a new
  certificate and remove the old one from the iPhones.

## 7. Switching methods

**Where:** Settings › Connection › *Manage connection*. Both methods are shown side by side with what each asks of the
owner. Nothing switches without a confirmation that says what changes.

- **What changes:** the address the iPhone uses (a different origin), so:
  - the iPhone pairs again at the new address, and the Home Screen app is added again from it (Safari keeps a
    separate storage per origin);
  - with Local HTTPS, the iPhone first installs and trusts this PC's certificate.
- **What doesn't:** the other method's setup is kept (the dynv6 name, its certificate and token; or the local
  certificate). Switching back is one confirmation, and phones (and Home Screen apps) paired at that address connect
  again as before. Trusted devices are one list for both.
- **Device slots:** pairings from both methods count toward the limit of 4. Revoke the ones you no longer use.
- **Not set up yet:** *Make this PC's certificate* (Local) or *Set up Trusted HTTPS…* (the setup's dynv6 steps, from
  Settings, after a confirmation) come first.
- **Existing installations (alpha.3 and earlier) are untouched:** no migration, no new setup. Their `desktop.json`
  keeps its meaning (`"managed"` or no `https`), and Local HTTPS appears only as an option in Manage connection.
- **Developer options** (`--tls-cert`, `--local-https`, `--insecure-dev-http`) still override the saved method.

## 8. iPhone compatibility: what is known

Evidence levels: **automated** (this PC, no iPhone), **expected** (documented platform behavior), **unverified**.

| Item | What is known | Status |
|---|---|---|
| Safari trusting the root | Profile + Certificate Trust Settings; certificates follow Apple's rules for user-added roots | **Passed** on the owner's iPhone (2026-11-14) |
| The trust switch exists | It did on the owner's iPhone; iOS 18 reports of it missing for some private roots (Apple developer forums, thread 764673) | **Passed once**; a risk on other devices |
| Profile download from an `http://` link opened by the Camera | Safari offers `application/x-x509-ca-cert` as a profile | **Passed** on the owner's iPhone |
| The fingerprint on the iPhone | iOS shows the certificate's full SHA-256 under More Details; it matched the PC's | **Passed** on the owner's iPhone |
| `.local` resolution by Safari | Companion's own mDNS answer | **Passed** on the owner's home Wi-Fi; other networks unverified |
| HTTPS, WSS, pairing, use in Safari | Browser check in Chrome, .NET tests; the owner's iPhone | **Passed** on the owner's iPhone (features one by one not reported) |
| Touchpad, keyboard, Actions, text transfer | Same browser check: all pass | Automated (Chromium); **unverified** on iPhone |
| The Home Screen app | Added from Safari, opened, paired from inside it | **Passed** on the owner's iPhone |
| The offline page of the Home Screen app (PC off) | Registered and served the offline shell in Chrome | Automated (Chromium); **unverified** in WebKit with a user-trusted root |
| Camera (in-app QR scanner), clipboard | Need a secure context, which a trusted root gives | Expected; **unverified** |
| Reopening the Home Screen app | It keeps its own pairing (separate from Safari's on iOS) | Expected; not reported one by one |
| A new PC address | The host re-announces the name (tested with a fake network) and the certificate has no address in it | Host side automated; **unverified** end to end |
| Windows Firewall | The first-run prompt's program rule covered the page and mDNS (UDP 5353) on the owner's PC | **Passed once**; other PCs unverified |

How the browser check trusts the certificate without touching a store: it downloads the root over the link, checks the
fingerprint, verifies the server with Node's TLS against that root alone (name accepted; other names and the IP
refused), then starts Chrome with `--ignore-certificate-errors-spki-list` for that one server key. That is not how an
iPhone trusts it, which is why the device checklist matters.

## 9. Real-iPhone acceptance checklist

On a PC where Companion runs from a copy of this branch's build (not the owner's permanent installation), with a
second Windows user or a test PC if possible. iPhone on the same home Wi-Fi. Write down the iOS version.

**A. Setup and trust**
- [ ] Settings › Connection › Manage connection › *Make this PC's certificate*, then *Use Local HTTPS…*: the
      confirmation names the new address; after switching, the Overview says Local HTTPS and Ready.
- [ ] *Install on an iPhone…*: scan the QR code with the Camera. Safari asks to allow a configuration profile. **Note
      exactly what iOS shows** (wording, any "Not Verified" label).
- [ ] The PC says the iPhone downloaded it.
- [ ] Settings › General › VPN & Device Management: the profile is named *Companion on <PC> (<date>)*. Its SHA-256
      (More Details) matches the PC's fingerprint, every pair.
- [ ] Install it (passcode). Then Settings › General › About › Certificate Trust Settings: the switch **is there** and
      can be turned on. If it isn't there, stop and note the iOS version (known iOS 18 issue).
- [ ] Tamper test (optional): scan an old or another PC's certificate link: the fingerprint must differ.

**B. Safari, the Home Screen app and pairing** (the order of the M1.9 polish)
- [ ] Scan the *Open Companion* code: Safari opens `https://companion-xxxxxx.local:<port>` **with no certificate
      warning** and shows *Add Companion to your Home Screen* (no pairing yet); the status bar shows the HTTPS lock.
- [ ] Before trusting (or with trust turned off): Safari shows *This Connection Is Not Private*. Don't continue; note it.
- [ ] Follow the card's three steps; the Home Screen icon opens Companion full screen, unpaired, with *Scan QR code*
      and *Enter code*. Note whether the camera prompt appears and the scanner works there.
- [ ] Pair from the Home Screen app with the PC's pairing code; approve on the PC; the confirmation codes match.
- [ ] Scan the PC's *pairing* code with the Camera instead: Safari shows the card saying the scanned code wasn't used,
      and the PC shows no request until *Use in Safari instead*.

**C. Features**
- [ ] Touchpad, gestures, pinch zoom: as with Trusted HTTPS.
- [ ] Keyboard mode: typing, Backspace, the palette.
- [ ] Actions (Quick, the row for the app in front).
- [ ] Transfer: Get from PC / Copy to iPhone; Copy to PC / Paste on PC / Type on PC.
- [ ] The in-app QR scanner (camera permission prompt appears, scanning works).

**D. Home Screen app**
- [ ] Share › Add to Home Screen; open it: it pairs (its own storage) and works.
- [ ] Close it completely, reopen: it reconnects without pairing.
- [ ] Quit Companion on the PC, open the app: it opens from its cache and says it can't reach the PC; start Companion:
      it reconnects.

**E. Network and name**
- [ ] Toggle the iPhone's Wi-Fi off and on: it reconnects within a few seconds.
- [ ] Change the PC's address (renew the DHCP lease, or another band on the same network) so Companion restarts on a
      new address: the iPhone reconnects at the same `.local` address without re-trusting or re-pairing. Note how long
      it takes.
- [ ] On a network that isn't allowed: the name isn't answered (Safari can't find the server), and nothing is offered.
- [ ] iCloud Private Relay on and off; an iPhone VPN on and off: note the results.

**F. Replacing, switching back, removing**
- [ ] *Make a new certificate…*: the iPhone can't connect until it trusts the new one; after installing and trusting
      it, it connects **without pairing again**. Remove the old profile.
- [ ] *Use Trusted HTTPS…*: the iPhone's earlier Trusted HTTPS Home Screen app connects again as before.
- [ ] Turn trust off in Certificate Trust Settings: Companion stops opening (a certificate warning, not a page). Remove
      the profile.

## 10. Blockers before offering Local HTTPS as supported

1. **The rest of the real-iPhone checklist (§9).** The first setup, the fingerprint check and pairing from the Home
   Screen app passed (2026-11-14). Features one by one, network changes, replacing the certificate and switching
   methods are unverified.
2. **The trust switch may be missing** on some iOS versions for private roots (iOS 18 reports). It was there on the
   owner's iPhone; one device isn't all of them.
3. **Some WebKit specifics are unproven:** the service worker's offline page on a `.local` origin trusted through
   a user root; the camera and clipboard there, item by item.
4. **mDNS on real networks** (port sharing with Windows, the firewall rule for UDP, multicast across the Wi-Fi) is
   unverified; some networks will block it by design.
5. **Replacing the certificate cuts phones off until they trust the new one** (no prepared overlap yet).
6. **The owner's decision:** whether the first-run setup should offer it to testers before §9 passes (today: offered,
   clearly marked experimental, never preselected).

## Sources (checked 2026-11-14)

- Apple, Requirements for trusted certificates in iOS 13 and macOS 10.15 (SAN, EKU serverAuth, SHA-2, 825 days):
  https://support.apple.com/103769
- Apple developer forums, Certificate Trust Settings missing for private roots on iOS 18:
  https://developer.apple.com/forums/thread/764673
- RFC 6762, Multicast DNS: https://www.ietf.org/rfc/rfc6762.txt
- Sharing UDP 5353 with other mDNS stacks (address reuse): https://techcommunity.microsoft.com/blog/networkingblog/mdns-in-the-enterprise/3275777
- Earlier analysis of a local CA (deferred in M1.7): [https-setup.md](https-setup.md), [https-trusted-origin.md](reports/https-trusted-origin.md)
