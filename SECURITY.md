# Security

Companion lets a phone control a PC's mouse and keyboard, so a paired phone is as powerful as a physical keyboard.
The design keeps that power on your own network, behind your explicit approval.

## The model in short

- **Local only.**
  - **Where it listens:** loopback and the PC's private LAN address only; never `0.0.0.0`, public or VPN
    adapters.
  - **When it accepts LAN connections:** only while Windows identifies the network as one you allowed (by
    network ID, not name). Otherwise it drops them before TLS.
  - **No cloud:** no relay and no port forwarding. The one exception is notifications, if you turn them on: each
    is encrypted for your iPhone alone and goes through Apple's push service, naming no file.
- **TLS always** for the phone app. There is never a silent fallback to HTTP. One of two certificates:
  - **Trusted HTTPS:** a publicly trusted certificate for your own name
    ([docs/https-setup.md](docs/https-setup.md)).
  - **Local HTTPS (experimental):** a certificate Companion makes for this PC alone, which you install and trust
    on each iPhone ([docs/local-https.md](docs/local-https.md)). The key that signed it is destroyed at once, so
    what your iPhone trusts can never vouch for another site. Companion never touches a Windows certificate
    store or the iPhone's settings.
  - **The unencrypted development transport** needs an explicit `--insecure-dev-http`.
  - **Over it:** no clipboard, keyboard or other sensitive feature is ever offered, and nothing is persisted.
- **Pairing:**
  - **The code:** single-use, valid 5 minutes. A QR token and an 8-digit code use up the same ticket, and 5
    wrong codes withdraw it.
  - **Approval:** always on the PC, after comparing a 6-digit confirmation code. Nothing approves a phone
    automatically.
- **Trust:**
  - **Limits:** at most 4 phones. A phone unused for 90 days stops being trusted.
  - **Revocation:** revocable on the PC. A revocation counts as done only when saved (and fails closed
    otherwise).
  - **What the PC keeps:** a hash of each phone's secret, encrypted with DPAPI.
- **Feature gating:** every message type has a size limit, a rate budget and a required feature. Sensitive
  features (keyboard, clipboard, app context, screen, photos, files, notifications, buttons, media, power) are granted only to TLS sessions of devices paired over TLS on
  allowed networks.
- **Screen Preview and Live video (off by default):** only for sessions with the HTTPS-only `screen` feature, only while
  the owner's switch on the PC is on, only after the phone opens the preview, never while the PC is locked or on a
  secure desktop. Turning the switch off stops everything at once; the PC shows who is viewing. Pictures and video
  frames are never stored, cached or logged. Clicks from the picture are checked on the PC against what the picture
  showed. Details: [docs/security.md](docs/security.md#m21-and-m22-screen-preview-live-video-and-tapping-to-click).
- **Photos and videos to the PC (on by default, a switch on the PC):** judged by their bytes, not their name or type:
  only JPEG, PNG, HEIC, GIF, WebP, MOV and MP4 are kept, under names the PC chooses, never overwriting a file. Parts go to
  a hidden temporary file that is renamed only when the whole file arrived and checked. Details:
  [docs/security.md](docs/security.md#m23-photos-from-the-iphone-to-the-pc).
- **Files to the iPhone:** only what the owner sends from the PC; the phone has no message that can ask for a file or
  name a path. What arrives stays in the page's memory until the owner saves it, and the service worker never sees it.
- **Notifications (off until turned on in the iPhone app):** a subscription is kept only for known push services
  (Apple's, `*.push.apple.com`, and the major browsers'), encrypted with DPAPI per trusted device, and forgotten with
  the device. Each notification is encrypted for that iPhone (RFC 8291) and carries counts and the PC's name only.
  Details: [docs/security.md](docs/security.md#m24-videos-to-the-pc-files-to-the-iphone-notifications).
- **Secrets at rest:** the certificate key, the ACME account key, the dynv6 token, trusted devices and allowed
  networks are encrypted with DPAPI for the Windows user. Nothing secret is in `desktop.json`.
- **Logs:** they never contain tokens, keys, pairing codes, typed or transferred text, window titles or file
  paths of your documents.
- **The PC never changes** firewall rules, router settings, network profiles or the iPhone's settings.
- **Your own buttons (M2.5)** are made and kept on the PC (encrypted with DPAPI); the phone presses one by its id and
  never sends or learns a path, web address, text or keys. Each is checked again when read.
- **Now Playing and power (M2.5)** each have a switch on the PC (on by default). Now Playing is read only while the phone's
  Media page is open or its Lock Screen controls run (M2.6: off until turned on, on the phone; they show the title on the
  locked phone), and titles never reach a log. Sleep, restart and shut down ask on the phone first; restart and shut
  down wait 30 seconds in Windows' own countdown, cancellable on the PC or the phone, and are never forced.
  Details: [docs/security.md](docs/security.md#m25-the-owners-buttons-now-playing-power-installing-and-update-checks).
- **No telemetry, no auto-update.** An update check (M2.5) only when you turn it on: once a day, GitHub's public list of
  releases, naming nothing but Companion and its version. Nothing is downloaded or installed by itself.

Details: [docs/security.md](docs/security.md) (threat model) and [docs/protocol.md](docs/protocol.md).

## Residual risks you should know

**Trusted HTTPS**

- **Whoever controls your dynv6 name** (dynv6, or anyone with your token) could point it elsewhere and get a
  certificate for it, then serve a page on your Companion origin.
  - **Mitigations:** a dedicated dynv6 account, a token kept with DPAPI and never logged, pairing approval.
  - **If you think the token leaked:** delete it on dynv6's Keys page and set up the secure connection again.
- **Your name is public:** certificate logs list it, and its DNS record shows your PC's private address (not
  reachable from the internet).

**Local HTTPS**

- **The certificate reaches the iPhone over plain HTTP,** because the iPhone can't trust Companion's HTTPS before
  it has that certificate. Someone on your Wi-Fi could swap it during those minutes.
  - **Mitigation:** the PC shows the certificate's SHA-256 fingerprint, and the iPhone shows it before you
    install. Install only if every pair matches.
- **You add a trusted root to your iPhone.** It is made for one PC, its signing key no longer exists, and you can
  turn its trust off or remove it at any time in the iPhone's Settings.
- **The root's name contains your PC's Windows name,** which devices on your allowed network can read.
- **Another device on your Wi-Fi can answer for the PC's `.local` name.** It can't present the certificate, so
  the iPhone refuses to connect: an interruption, never an impersonation.

**Both**

- **Screen Preview, when you turn it on,** lets any phone you trust see the PC's screen (the switch is per PC, not per
  phone), including whatever is shown at the time. Keep it off when you don't need it.
- **Unsigned builds:** the Alpha isn't code-signed. Verify the ZIP's SHA-256 against the release page.
- **Programs on the PC itself** can reach Companion without the network checks. They still need a pairing you
  approve.

## Reporting a vulnerability

Please don't open a public issue. Use the repository's private vulnerability reporting ("Report a
vulnerability" on GitHub's Security tab) once the repository is public. Until then, contact the maintainer
directly.
