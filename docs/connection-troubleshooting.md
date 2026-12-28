# Connection troubleshooting (M1.4)

Companion connects the phone straight to the PC on the local network: the phone looks up the PC's
`*.dynv6.net` name, gets the PC's private address, and opens HTTPS/WSS to it. Nothing is relayed.
When that fails, a browser can't say why: a PC that is off, a phone on another network and a name that
doesn't resolve all look like a connection that never opens. So the app doesn't guess. It says it
**can't reach the PC**, keeps trying, and lists what to check.

## What the app shows

| The card says | Meaning | What to do |
|---|---|---|
| Connecting to `<PC>`… | The first try since the app opened (at most 8 s) | Nothing yet |
| Reconnecting… | A working connection dropped for a moment | Nothing; it comes back by itself |
| Can't reach `<PC>` | Tries keep failing, or one got no answer at all. Companion keeps trying and keeps the pairing | **Try again**; check the list below. **Pair again** if the PC was reset |
| Access revoked | The PC removed this app (Devices › Revoke in the Companion window; X in the console host) | Pair again |
| Pair again | The PC no longer knows this app (removed after a restart, unused for 90 days) | Pair again |
| This code has expired / was already used / That's an older QR code / Too many wrong codes / No code is showing | The PC said why the code didn't work | Get a new code on the PC: **New code** in the Companion window (P in the console host) |
| That code doesn't match | A typing mistake | Correct the digits |
| Can't reach your PC (while pairing) | No connection opened; the code wasn't sent and still works | Check the network, then Pair |
| Pairing was interrupted | The connection dropped (or the app was closed) after the code went out | Get a new code on the PC |

The cards name no keys (M1.8): `Companion.exe` has buttons (New code, Approve, Deny), and only the console
host has the P and Y keys the cards used to mention.

Settings › Connection shows the same status, the PC's name and address, and offers Try again, Pair
again and Forget this PC.

## The checklist

1. The PC is on and awake, and the Companion window is open.
2. The iPhone is on the same Wi-Fi as the PC: not mobile data, not a guest network that isolates
   devices.
3. The Companion window accepts connections on this network (an unapproved network closes LAN access;
   the window says so).
4. **The network's DNS finds the PC** (below).

## DNS that hides private addresses (confirmed, M1.4)

**What happened.** On a second trusted, private Wi-Fi network:
- the host recognized the approved network;
- it updated the dynv6 A record to its new LAN address;
- the router's DNS resolver didn't return that private A record, so the iPhone couldn't find the PC;
- Cloudflare DNS (1.1.1.1) returned the right address;
- with the iPhone's DNS for that Wi-Fi set to Cloudflare, Companion connected.

**Most likely cause: DNS rebinding protection.** Many routers and filtering resolvers drop answers that
put a public name on a private address (`192.168.x.x`, `10.x`, `172.16–31.x`). They do it to stop a
malicious website's name from pointing at devices on the home network. Companion's name does exactly
that, by design. The router's model and settings weren't examined, so this is the likely explanation,
not a proven one; a filtering DNS service would look the same.

**What Companion does about it now.**
- **The host:** after updating the record, it checks for 3 minutes whether its own resolver returns
  the new address. If that resolver keeps returning *no address at all* while dynv6 has the right one,
  the console says so (`this network's DNS still returns no address for it … DNS rebinding
  protection`). A resolver that still returns the *old* address is reported as a cache instead. The PC
  and the iPhone can use different resolvers, so this is a hint, not a verdict.
- **The app:** "Can't reach" offers the checklist, including this cause and its fixes.
- **Never:** Companion doesn't change the iPhone's DNS, the router, the firewall or which networks are
  trusted. It adds no relay, port forwarding or paid service, and certificate validation is unchanged.

**Fixes, best first.**
1. **Allow the name in the router.** Most routers with rebinding protection keep a list of allowed
   domains: for example dnsmasq/OpenWrt's `rebind_domain`, the FRITZ!Box's "DNS rebind protection"
   exceptions, or pfSense/OPNsense's private-domain setting in Unbound. Add `<name>.dynv6.net`. It works
   for every device on that network, and nothing else changes.
2. **Set the iPhone's DNS for that Wi-Fi only.** Settings › Wi-Fi › ⓘ next to the network › Configure
   DNS › Manual, then add a public resolver such as `1.1.1.1` and remove the router's address.
   - It applies only to that Wi-Fi.
   - That resolver then sees every name the iPhone looks up on that network.
   - Names that only the router knows (for example a printer's local name) stop resolving.
3. Use a network without the filter (for example the main home Wi-Fi).

**How to check.**
- **On the PC** (on the same Wi-Fi), compare the network's resolver with a public one. If the first
  returns nothing and the second returns the PC's address, the network filters private answers.
  ```powershell
  Resolve-DnsName <name>.dynv6.net -Type A
  Resolve-DnsName <name>.dynv6.net -Type A -Server 1.1.1.1
  ```
- **On the iPhone,** open `https://<name>.dynv6.net:47615/` in a **Private Browsing** tab, which has no
  cached copy of the app. Safari's error says it **can't find the server** when the name doesn't
  resolve, and something else when the server doesn't answer.

## When dynv6 itself is having trouble (seen 2026-12-28)

**What happened.** On another Wi-Fi the iPhone couldn't reach the PC, and setting its DNS to 1.1.1.1 changed nothing.
On the PC, Companion was listening, the certificate was valid and dynv6's record already held the new address. But for a
while **every** resolver failed for the name (*server failure* or no answer): the router's, the provider's, 1.1.1.1 and 8.8.8.8. Minutes
later all of them returned the right address, and about an hour and a half later three of four failed again. One of dynv6's
own name servers didn't answer at all when it was checked in between.

**How to tell it from a filter.** With a filter the network's DNS returns nothing and 1.1.1.1 returns the PC's address.
With dynv6 in trouble, 1.1.1.1 fails too (*DNS server failure*).

**What to do.** Wait a few minutes, turn the iPhone's Wi-Fi off and on (it may remember the failed lookup), and try
again. Changing DNS servers doesn't help. Local HTTPS ([local-https.md](local-https.md), experimental) doesn't use dynv6
or the internet to find the PC.

**Later (not M1.4).** Discovery that doesn't depend on public DNS: the documented Option B in
[https-trusted-origin.md](reports/https-trusted-origin.md) (a static client and a WebRTC channel pinned by the
QR code), or a per-network fallback. It stays local-first and free; it's deferred to a future
milestone.

## Pairing problems

- Every code is **single use** and lasts **5 minutes**; **5 wrong codes** withdraw it. Choose **New code**
  in the Companion window for a new one (P in the console host). The phone says which of these happened.
- The PC always asks for **approval** (the **Approve** button; Y in the console host), after you compare
  the 6-digit confirmation code.
- **Keep the phone awake** until you've approved. Closing the app or locking the phone cancels the
  request, and the code is used up by then.
- **Scanning with the iPhone's Camera app** opens Safari, not the Home Screen app, and the two keep
  separate pairings. Use **Scan QR code** inside the app.
