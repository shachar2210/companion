# Companion for Windows: the desktop app (M1.6)

`Companion.exe` runs the Companion host in the background, with an icon in the notification area. It needs
no console window or command line. It is the same host as the console one (`Companion.Host.exe`, still there
for development): the same certificate, pairing rules, trusted devices, approved networks and protocol.
Both are front ends over `HostRuntime`.

## Build it once

```powershell
npm.cmd install                 # once
npm.cmd run publish:desktop     # → dist\companion\Companion.exe
```

- **The folder** `dist\companion` is portable and self-contained (about 145 MB):
  - it includes the .NET runtime, because .NET 10 is installed only in the repository's `.dotnet` folder
    on this PC;
  - it includes the phone's web app, in `wwwroot`. No Vite server is involved.
- **Where to keep it:** run it from there, or copy the whole folder somewhere permanent, for example
  `%LOCALAPPDATA%\Programs\Companion`. Then right-click `Companion.exe` › Pin to Start (or Show more options
  › Send to › Desktop).
- **Another folder:** `npm.cmd run publish:desktop -- --out <folder>`.
- **Updating:** quit Companion, build again, and replace the folder. Settings, trusted devices and approved
  networks live in `%LOCALAPPDATA%\Companion`, not in the app's folder, so they stay.

## Start it

Double-click `Companion.exe`.
- **Where it runs:** in the notification area (click ^ next to the clock if the icon is hidden; drag it
  next to the clock to keep it visible).
- **What you see first:** if nothing is paired yet, its window opens on **Pair a device**. Otherwise a
  short notice says it's running.
- **Windows Firewall:** the first time a new `Companion.exe` (a new folder) listens on your network,
  Windows asks whether to allow it. Allow **Private networks** only. Companion never changes firewall
  rules itself.
- **Launching it again** shows the running copy's window; a second copy never starts.

**The tray icon:**

| Icon | Meaning |
|---|---|
| Companion mark | Running: phones on your approved network can connect |
| Green dot | A phone is connected |
| Amber dot | Waiting: this network isn't allowed yet, the network changed, or pairing is paused |
| Red dot | Not running: the certificate, the port or the network needs attention (the window says what to do) |

**Menu** (right-click): the status, the connected phone, **Pair a new device…**, **Allow phones on this
network…** (when needed), **Try again** (after a failure), **Settings and devices…**, **Quit Companion**.
Double-click opens the window. Closing the window keeps Companion running; **Quit** stops it:
- phones are disconnected;
- every held mouse button and key is released;
- the certificate's temporary key is deleted.

## Pairing and devices, without a console

- **Pair a device:** a QR code and the 8-digit code.
  - **On the iPhone:** Companion › Scan QR code, or Enter code.
  - **Limits:** each code works once, for 5 minutes (a countdown shows), and 5 wrong codes withdraw it.
  - **New code** replaces the previous one; a code is shown only when you ask for one.
- **Requests:** when a phone uses the code, the window comes forward with the request:
  - which phone, from which address;
  - whether it scanned or typed;
  - whether it replaces its own earlier entry;
  - the 6-digit code to compare with the iPhone.

  **Approve** or **Deny**. Nothing is ever approved for you. Expired, used, older and wrong codes are
  explained right there.
- **Devices:** the trusted phones (paired, last used, expires; the connected one marked).
  - **Revoke…** or **Revoke all…** asks first, then disconnects. A revocation counts as done only when it
    is saved. If it can't be saved, the window says what holds and what to do, as the console did
    (SEC-1).
  - Quitting while a revocation isn't durable asks for confirmation.
- **Settings:**
  - **Start with Windows;**
  - the HTTPS certificate (name and expiry, **Choose certificate files…**, **Open certificate folder**);
  - the network (**Allow this network…**, **Forget allowed networks…**);
  - **Restart the host.**
- **Activity:** recent events (connections, pairing, network, DNS). No typed text, transferred text,
  codes or keys ever appear there or anywhere else.

## Start with Windows

**Off** by default. To turn it on, open Settings and tick **Start Companion when I sign in to Windows**.
- **How it works:** one entry under your own `HKCU\…\CurrentVersion\Run` key starts
  `"…\Companion.exe" --background` after you sign in, in your session. No service, no administrator rights.
- **What it starts:** the icon only, no window.
- **A network that isn't allowed** is not asked about at startup; the icon turns amber and the menu offers
  **Allow phones on this network…**.
- **Turning it off:** untick the box; the entry is removed.
- **If you move the folder:** Settings says the entry points to another copy (which may no longer exist).
  Ticking the box points it at the copy you're running. Companion never changes the entry on its own.

## Settings file and certificate

`%LOCALAPPDATA%\Companion\desktop.json` is optional:
- **Without it:** the certificate is the one the S1 scripts keep in
  `%LOCALAPPDATA%\Companion\S1\cert\fullchain.pem` and `key.pem`, on port 47615.
- **Choose certificate files…** writes the two paths there; the key itself is never copied or shown.
- **What else it may hold:** `port` and `address` (normally absent).

A missing, unreadable or expired certificate:
- **What happens:** Companion doesn't start. It shows a red icon and says what's wrong (renew it as in
  [s1-https.md](s1-https.md), or choose the files). It never falls back to unencrypted HTTP.
- **Renewal:** restart Companion after a renewal (Settings › Restart the host); automatic renewal isn't
  part of M1.6.

## Background behavior

- **Networks:**
  - **The same approved network:** if it drops and comes back, it reopens by itself (as before).
  - **A new address on it:** Companion restarts on the new address once the change has settled (a few
    seconds), without asking anything.
  - **Started before Wi-Fi connected** (at sign-in): it starts once Windows reports a network.
  - **A network you haven't allowed:** it waits (amber) until you allow it from the menu.
- **Sleep:**
  - On resume, Companion checks the network at once.
  - Phones reconnect by themselves; a session that slept is closed by its idle timeout, which releases
    its buttons.
  - Companion never keeps the PC awake.
- **No retry loops:** a failed start stays failed until you choose Try again, or (for a missing network)
  until Windows reports a network change. Error notices are limited to one a minute.
- **Unexpected errors** go to the Activity tab and to `%LOCALAPPDATA%\Companion\desktop-errors.log`
  (exception type, message and stack only, capped at 256 KB). They never contain secrets.

## Running the console host meanwhile

Both use port 47615. Whichever starts second can't listen:
- the desktop app shows "another Companion is using the port" (quit the console one with Q, then **Try
  again**);
- the console host prints its port error.

Neither stops the other. For development, run the console host with another `--port` and a `--state-dir`
of its own (as the checks do).

## Development

- `node scripts/dotnet.mjs run --project src/host/Companion.Desktop -- --dry-run --address 127.0.0.1 --port 47620 --state-dir %TEMP%\companion-dev`
  starts the tray app in a dry run on loopback, with its own state.
- The console host's options all work and override the settings. A copy started with options doesn't
  block the normal one.
- `--background` starts without the window.
- `--insecure-dev-http` must be passed explicitly; it is never a fallback.

## Resource use

`npm.cmd run measure:idle` (after `publish:desktop`) checks the published app and measures it:
- **The desktop app:** a dry run on loopback with the S1 certificate. The script checks that it starts
  without a window, serves the built phone app and hands a second launch over to the first copy, then
  samples its idle CPU and memory.
- **One connected phone:** the console host (the same runtime), with a test phone pinging every 2 s.

Results on the development PC (2026-11-06, 60 s windows; your PC will differ):

| What | CPU (share of one core) | Memory |
|---|---|---|
| Desktop app, idle, no phone (dry run, loopback) | 0.36 % (0.22 s CPU per minute) | 83 MB working set, 24 MB private |
| Console host, one phone connected, heartbeat every 2 s | 0.9–1.3 % (0.56–0.78 s per minute) | 58 MB working set, 19 MB private |

**Not covered by the numbers:**
- **On a real LAN,** the host also re-verifies the network every 5 s (an adapter list and one Windows
  network-profile query) and on every address change.
- **The app-in-front watcher** (M1.5) runs only on window switches, and real input adds `SendInput` calls
  while you use the touchpad.

**Your own numbers:** Task Manager › Details shows `Companion.exe`'s CPU and memory. For a number over
time, run this in PowerShell, wait a minute, run it again and subtract:
`Get-Process Companion | Select-Object CPU, WorkingSet64`.

**Network while idle:**
- **With a phone connected:** its heartbeat (a ~60-byte ping and pong every 2 s).
- **The DNS keeper** (HTTPS with dynv6) checks the hostname at startup and when the network changes. It
  calls dynv6's API only when the record is wrong, and retries with backoff (30 s up to 10 min) only after
  failures.
- **Nothing else:** no telemetry, no update checks.
