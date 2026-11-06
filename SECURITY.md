# Security

Companion lets a phone control a PC's mouse and keyboard, so a paired phone is as powerful as a physical keyboard.
The design keeps that power on your own network, behind your explicit approval.

## The model in short

- **Local only.**
  - **Where it listens:** loopback and the PC's private LAN address only; never `0.0.0.0`, public or VPN
    adapters.
  - **When it accepts LAN connections:** only while Windows identifies the network as one you allowed (by
    network ID, not name). Otherwise it drops them before TLS.
  - **No cloud:** no relay and no port forwarding.
- **TLS always** for the phone app: a publicly trusted certificate for your own name (see
  [docs/https-setup.md](docs/https-setup.md)). There is never a silent fallback to HTTP.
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
  features (keyboard, clipboard, app context) are granted only to TLS sessions of devices paired over TLS on
  allowed networks.
- **Secrets at rest:** the certificate key, the ACME account key, the dynv6 token, trusted devices and allowed
  networks are encrypted with DPAPI for the Windows user. Nothing secret is in `desktop.json`.
- **Logs:** they never contain tokens, keys, pairing codes, typed or transferred text, window titles or file
  paths of your documents.
- **The PC never changes** firewall rules, router settings, network profiles or the iPhone's settings.
- **No telemetry, no auto-update.**

Details: [docs/security.md](docs/security.md) (threat model) and [docs/protocol.md](docs/protocol.md).

## Residual risks you should know

- **Whoever controls your dynv6 name** (dynv6, or anyone with your token) could point it elsewhere and get a
  certificate for it, then serve a page on your Companion origin.
  - **Mitigations:** a dedicated dynv6 account, a token kept with DPAPI and never logged, pairing approval.
  - **If you think the token leaked:** delete it on dynv6's Keys page and set up the secure connection again.
- **Your name is public:** certificate logs list it, and its DNS record shows your PC's private address (not
  reachable from the internet).
- **Unsigned builds:** the Alpha isn't code-signed. Verify the ZIP's SHA-256 against the release page.

## Reporting a vulnerability

Please don't open a public issue. Use the repository's private vulnerability reporting ("Report a
vulnerability" on GitHub's Security tab) once the repository is public. Until then, contact the maintainer
directly.
