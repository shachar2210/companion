# Companion

![Companion: the Windows app and the iPhone app side by side](docs/images/companion-hero.png)

Turn your iPhone into a touchpad, keyboard and photo bridge for your Windows PC, over your own Wi-Fi. There is no
phone app to install and no cloud service in between: the iPhone opens Companion in Safari, or from its Home Screen,
and talks straight to the PC on your home network. (Only notifications, if you turn them on, go through Apple's push
service.)

> **Status: early Alpha (0.1.0-alpha.10).** It works day to day on the developer's PC, iPhone and iPad. It has not yet
> been set up on a second PC. Expect rough edges; [known limits](#known-limits) and the
> [release notes](docs/release-notes.md) say what has and hasn't been verified.
> **[Download the latest release](https://github.com/shachar2210/companion/releases).**

## Screenshots

**On the iPhone:** your own buttons, Now Playing, the PC's power, the presentation remote, photos sent to the PC and
files the PC sent.

<p>
  <img src="docs/images/phone-buttons.png" alt="Actions › Buttons: nine cards, each with a line icon on a colored chip: Spotify, VS Code, Downloads, YouTube, Email sign-off, Mute mic, Screenshot, Task Manager and Calendar" width="250">
  <img src="docs/images/phone-media.png" alt="Actions › Media: Night Drive by The Example Band with its artwork, the timeline, previous, pause and next, the PC's volume, and the switch for the Lock Screen controls" width="250">
  <img src="docs/images/phone-pc.png" alt="Actions › PC: the presentation remote, then Lock, Screen off, Sleep, Restart and Shut down" width="250">
</p>
<p>
  <img src="docs/images/phone-presentation.png" alt="The presentation remote: a big Next, Back, Start, From here, Black and End, and a talk timer" width="250">
  <img src="docs/images/phone-photos.png" alt="Transfer › Photos: four photos sent to the PC, each with a green tick" width="250">
  <img src="docs/images/phone-from-pc.png" alt="Transfer › From PC: a photo and a PDF sent from the PC, ready to save" width="250">
</p>

**On the PC:** the Windows app, your buttons, pairing and the guided setup.

| | |
|---|---|
| ![The Windows app's Overview, with the Send to your iPhone card](docs/images/desktop-overview.png) | ![Buttons: your own buttons for the iPhone, as it shows them](docs/images/desktop-buttons.png) |
| ![Pairing a phone](docs/images/desktop-pair.png) | ![Setup: choosing a secure connection](docs/images/desktop-setup-method.png) |

*The Windows app shows sample data. The phone screens come from a test copy in Chrome's phone emulation, not from an
iPhone, with sample photos; the PC's name is shown as "My PC".*

## What it does

- **Touchpad:** move, tap to click, double-tap, tap-and-drag, two-finger right-click and scroll, pinch to zoom, drag
  lock.
- **Keyboard:** the iPhone's own keyboard types on the PC, in any language, with emoji. A compact … palette adds keys
  (Esc, Tab, arrows, F-keys), shortcuts, and Ctrl, Alt, Shift or Win for the next key.
- **Text transfer, both ways:** Get from PC, Copy to PC, Paste on PC, Type on PC. Only when you tap: nothing watches
  the clipboard.
- **Photos and videos to the PC:** choose them on the iPhone (Transfer › Photos), or drag them from the Photos app onto
  Companion: the PC saves them in Pictures › Companion and opens them (several: their folder, selected), or only saves
  them, as you choose on the PC. JPEG, PNG, HEIC, GIF, WebP, MOV and MP4, checked by their content; videos up to 8 GB,
  and an interrupted send goes on where it was.
- **Send to iPhone:** drag files onto Companion's window, or right-click them in File Explorer › Send to › iPhone
  (Companion). They wait on the PC until Companion is open on the iPhone, then show in Transfer › From PC: tap Save to
  keep them (Save Image, Save Video, Save to Files, AirDrop…).
- **Notifications (if you turn them on, in the Home Screen app):** the iPhone tells you when something from the PC is
  waiting; a tap opens Companion and it arrives.
- **Actions:** one-tap shortcuts (Copy, Paste, Undo, Switch app, Desktop…), keys, F1–F12 and media controls (play,
  pause, next, volume). The phone also shows shortcuts for VS Code, Chrome or Ableton Live when that app is in front on
  the PC, and you can customize them.
- **Screen Preview (off until you turn it on, on the PC):** see the PC's screen on the phone as sharp pictures, Auto
  Refresh (1, 2 or 4 a second) or **Live video** (H.264, 720p or 1080p, up to 30 frames a second). Tap the picture to
  click there, double-tap to double-click, press and hold to move the pointer; pinch and pan to zoom; the touchpad sits
  beside it. View only turns taps off. Save or share a full screenshot to the phone's Photos.
- **Your own buttons:** make big buttons on the PC (open an app, a folder or a website, type a text you use often, or
  press a shortcut), with an icon (or the app's own) and a color; tap them on the iPhone in Actions › Buttons. The
  iPhone only presses them: what they do stays on the PC.
- **Now Playing:** Actions › Media shows what plays on the PC (Spotify, YouTube in a browser, most players) with its
  artwork and timeline, play, pause, skip and the PC's own volume. **Lock Screen controls** (off until you turn them on) put
  it in the iPhone's own player too: the Lock Screen, Control Center and the Dynamic Island.
- **Power and presenting:** Actions › PC locks the PC, turns off its screen, puts it to sleep (or hibernates it), and
  restarts or shuts it down after a 30-second countdown you can cancel. The **presentation remote** is a big Next and Back
  for slides, with Start, Black, End and a talk timer.
- **A Windows app** in the notification area: a guided setup, pairing with a QR code, trusted devices, allowed
  networks, your buttons, an activity log, and Start with Windows (off unless you turn it on). It installs itself for your
  Windows user (Start menu, Settings › Apps) and can tell you when a new version is out (off unless you turn it on).

## What you need

- **A PC** with Windows 10 or 11, 64-bit. Tested on Windows 11 only. Nothing else to install: .NET is included.
- **An iPhone or iPad** with Safari, on the same home Wi-Fi as the PC. Other phones aren't tested. Live video needs
  iOS/iPadOS 16.4 or later (WebCodecs).

## How the phone and the PC talk

```text
iPhone (Safari or the Home Screen app)
        │  HTTPS page + one secure WebSocket, on your Wi-Fi only
        ▼                                         ▲ Screen Preview (JPEG pictures or H.264 video), files sent to the iPhone
Companion.exe on the PC  ──►  Windows mouse, keyboard and clipboard; photos and videos into Pictures › Companion
```

- **The PC serves the phone app itself,** on your home network. Nothing is relayed through the internet, and no port
  is opened on your router. The one exception is notifications, if you turn them on: the PC posts each one, encrypted
  for your iPhone and naming no file, to Apple's push service, which delivers it.
- **Every phone is approved on the PC** before it can do anything, and can be removed there at any time.
- **The connection is always HTTPS.** Safari only allows the keyboard, the clipboard, the camera and a Home Screen
  app on a secure page, so Companion needs a certificate the iPhone trusts. There are two ways to get one.

## Two ways to a secure connection

You choose one in the setup and can switch later in Settings › Connection.

| | Trusted HTTPS (recommended) | Local HTTPS (experimental) |
|---|---|---|
| **The certificate** | From Let's Encrypt, for a free name from dynv6 | Made by Companion for this PC alone |
| **On the iPhone** | Nothing to install | Install the certificate and turn on full trust for it, once per iPhone |
| **Accounts** | A free dynv6 account (an e-mail address) | None |
| **Internet** | Needed for the certificate and the name; input still stays on your Wi-Fi | Not needed |
| **Renewal** | By itself, about every two months | None; after about two years you make a new one and install it again |
| **The phone's address** | `https://pc-….dynv6.net:47615` | `https://companion-….local:47615` |
| **Tested** | Daily on the developer's PC; the setup for a brand-new dynv6 account only against simulated services | On one iPhone: installing, trusting, pairing and use |

Details: [Trusted HTTPS](docs/https-setup.md) · [Local HTTPS](docs/local-https.md).

## Download and run

1. **Download** `Companion-<version>-win-x64.zip` and its `.sha256` from the repository's
   [Releases page](https://github.com/shachar2210/companion/releases).
2. **Check it** in PowerShell: `Get-FileHash .\Companion-<version>-win-x64.zip`. The value must match the `.sha256`.
3. **Unblock and extract:** right-click the ZIP › Properties › tick **Unblock** › OK, then extract it anywhere.
4. **Run `Companion.exe`.** The Alpha isn't code-signed, so Windows SmartScreen may warn: choose **More info › Run
   anyway**, but only for a ZIP whose SHA-256 matched.
5. **Follow the setup.** It allows your home network, sets up the secure connection, and asks Windows Firewall for
   access (choose **Allow**).
6. **Install it** (optional): the Overview offers *Install Companion on this PC*. It copies itself to
   `%LOCALAPPDATA%\Programs\Companion` (no administrator rights), with a Start menu entry and an entry in Settings › Apps
   to uninstall. **To update,** start a newer Companion.exe while the old one runs: the old one offers *Update now*
   (0.1.0-alpha.9 and older don't: quit them first, then choose *Install* in the new one).

## Set up your iPhone

The setup shows each step with its own QR code:

1. **Local HTTPS only: trust this PC's certificate.** Scan the certificate code, install the profile, compare its
   SHA-256 fingerprint with the one on the PC, then turn on full trust in Settings › General › About › Certificate
   Trust Settings.
2. **Put Companion on the Home Screen.** Scan the *Open Companion* code with the Camera. In Safari, tap **Share**
   (tap **⋯** first if you don't see it), then **Add to Home Screen**.
3. **Pair from the Home Screen app.** Open Companion from the Home Screen, tap **Scan QR code** and scan the pairing
   code on the PC, or tap **Enter code**. Compare the code on both screens and choose **Approve** on the PC.

On an iPhone, Safari and a Home Screen app keep separate data, so a pairing made in one isn't known to the other.
That is why you pair from the Home Screen app. To stay in Safari, tap **Use in Safari instead**.

Step by step: [docs/getting-started.md](docs/getting-started.md).

## Troubleshooting

| What you see | What to try |
|---|---|
| The iPhone can't open the page | Same Wi-Fi, not a guest network? Did Windows Firewall get an **Allow**? If Windows treats your Wi-Fi as Public, the rule needs the **Public** box too. |
| Safari shows a certificate warning | Don't continue. With Local HTTPS, the certificate isn't installed or full trust isn't on yet. |
| "Waiting: this network isn't allowed yet" on the PC | You're on a network you haven't allowed. Allow it only if it's your own. |
| "Your router's DNS may hide this kind of address" (Trusted HTTPS) | Some routers block names that point into your home network. Allow `dynv6.net` in the router, or use Local HTTPS. |
| The Home Screen app asks to pair although Safari was paired | Expected on an iPhone: pair once from the Home Screen app. |

More: [getting started](docs/getting-started.md#troubleshooting) ·
[connection troubleshooting](docs/connection-troubleshooting.md).

## Security and privacy

- **On your network only.** The PC listens on its private LAN address and on itself, never on public or VPN adapters,
  and accepts phones only on networks you allowed.
- **HTTPS always.** Without a valid certificate the app doesn't start; it never falls back to unencrypted HTTP.
- **You approve every phone** on the PC, after comparing a code. At most 4 phones are trusted, each can be removed,
  and a phone unused for 90 days stops being trusted.
- **Secrets stay encrypted for your Windows account:** trusted devices, certificate keys, the dynv6 token. Nothing
  you type or transfer is ever logged.
- **Screen Preview is off until you turn it on** in the Windows app, and works only over HTTPS, only on a phone you
  approved, never while the PC is locked. The PC shows who is viewing; turning it off stops everything at once. Pictures
  and video are never saved or logged; clicks from the picture are checked on the PC.
- **Photos and videos are judged by their content** on the PC: only real photo and video formats are kept, under
  names the PC chooses, never overwriting a file, and nothing half-sent is saved. A switch in the Windows app turns
  them off.
- **Files go to the iPhone only when you send them** from the PC: the iPhone can't ask for anything. What arrives there
  stays in Companion's memory until you save it.
- **Your buttons are the PC's:** the iPhone presses one by its id and never sees the app, folder, address or text behind
  it. They are kept encrypted for your Windows account.
- **Power asks first:** sleep, restart and shut down are confirmed on the iPhone; restart and shut down wait 30 seconds and
  can be cancelled on either side. Now Playing and power each have a switch in the Windows app.
- **No telemetry, and no update checks unless you turn them on.** The internet is used only by Trusted HTTPS, for dynv6
  and Let's Encrypt; by notifications if you turn them on (Apple's push service; Apple sees that one went, not what it
  says); and by the update check if you turn it on (GitHub's public list of releases, once a day).

More: [SECURITY.md](SECURITY.md) · [threat model](docs/security.md).

## Known limits

- **Windows and iPhone Safari only.**
- **Not code-signed, no installer, no automatic updates.** To update, quit Companion and replace its folder.
- **Not yet set up on a second PC.** The first real certificate for a brand-new dynv6 account is untested.
- **Local HTTPS is experimental:** tested on one iPhone. A changed network address, a replaced certificate and an
  expired one haven't been tried on a real device.
- **Trusted HTTPS needs a dynv6 account,** and dynv6 may delete accounts it considers inactive. Some routers block
  its kind of address.
- **Send to iPhone:** up to 256 MB a file; Companion must be open on the iPhone to receive (a notification can tell
  you), and it keeps what arrived in memory until you save it. On Windows 11, Send to is under *Show more options*.
- **Notifications** need the Home Screen app on iOS 16.4 or later (18.4 or later shows them without Companion's own
  script), and the PC online. On the developer's iPhone they arrive, also with Companion closed.
- **Sleep on request** isn't possible on PCs with *modern standby* only (most new laptops): Companion offers Hibernate
  there instead. On the developer's PC, Screen off, installing and the window were tried; the buttons, Now Playing,
  the other power actions and the presentation remote weren't reported item by item yet.
- **Now Playing** shows what Windows shows in its own volume flyout; an app that doesn't tell Windows shows nothing (its
  media keys still work).
- **Lock Screen controls** use the iPhone's one music player, so music on the iPhone and they exclude each other. They
  work on the developer's iPhone (0.1.0-alpha.10).
- **Live video uses the PC's CPU:** Windows' own software encoder (hardware encoding is off: it failed on the developer's
  PC). A still desktop costs almost nothing; full-screen video about a core at 1080p, half that at 720p. One display at
  a time; Windows "N" editions need the Media Feature Pack. Live needs the PC's display on for its full frame rate.

## How it's built

| Part | Technology | Where |
|---|---|---|
| Protocol, input, pairing, trust | C# (.NET 10), no Windows dependency | `src/host/Companion.Core` |
| Windows adapters: input, clipboard, network, encrypted storage | C#, Win32 | `src/host/Companion.Windows` |
| The host: server, sessions, both HTTPS methods, console front end | ASP.NET Core (Kestrel), WebSockets | `src/host/Companion.Host` |
| The Windows app: tray, window, setup | Windows Forms | `src/host/Companion.Desktop` |
| The phone app | React, TypeScript, Vite | `src/web` |
| The protocol contract both sides are tested against | JSON fixtures | `src/shared/protocol` |
| Tests | xUnit, Vitest, Node's test runner | `tests/host`, `src/web`, `scripts` |

More: [architecture](docs/architecture.md) · [protocol](docs/protocol.md).

## For developers

You need Node.js 22.12 or later and the .NET 10 SDK ([details](docs/development.md#prerequisites)). In PowerShell use
`npm.cmd`, because the default execution policy blocks `npm.ps1`.

```powershell
npm install
npm run dev -- --dry-run --address 127.0.0.1    # console host; prints input instead of moving the mouse
npm test                                       # .NET, web and script tests
```

| Command | What it does |
|---|---|
| `npm run dev [-- options]` | Builds the phone app and runs the console host ([options](docs/development.md#host-options)) |
| `npm test` | .NET tests; web typecheck, lint and tests; script tests |
| `npm run smoke` | End-to-end test of the real host process (dry run, loopback) |
| `npm run check:browser` | The real phone app in headless Chrome or Edge with touch emulation; add `-- --local-https` for Local HTTPS |
| `npm run publish:desktop` | The Windows app for this PC, in `dist\companion` |
| `npm run package:release` | The release ZIP and its SHA-256, in `dist\release` |
| `npm run verify:release` | Checks that ZIP as a new user meets it: checksum, contents, a first run from a clean folder |
| `npm run measure:idle` | Starts a built app in isolation and measures idle CPU and memory |
| `npm run measure:live` | What Live video costs the host, end to end, on synthetic frames (never your screen) |

How the project is organized and tested: [CONTRIBUTING.md](CONTRIBUTING.md) · [development guide](docs/development.md).

## Documentation

- **Using it:** [getting started](docs/getting-started.md) · [the Windows app](docs/desktop.md) ·
  [photos and videos to the PC](docs/photos.md) · [Send to iPhone and notifications](docs/send-to-iphone.md) ·
  [connection troubleshooting](docs/connection-troubleshooting.md) · [release notes](docs/release-notes.md)
- **Secure connection:** [Trusted HTTPS](docs/https-setup.md) · [Local HTTPS](docs/local-https.md) ·
  [security model](docs/security.md)
- **Design:** [architecture](docs/architecture.md) · [protocol](docs/protocol.md) · [gestures](docs/gestures.md) ·
  [Screen Preview and Live](docs/screen-preview.md) · [buttons, Now Playing and power](docs/buttons.md) ·
  [keyboard](docs/m1.2-keyboard.md) · [product spec](docs/PRODUCT_SPEC_v0.1.md)
- **Testing and releasing:** [development guide](docs/development.md) ·
  [iPhone test checklist](docs/iphone-safari-test-checklist.md) · [release checklist](docs/release-checklist.md)
- **History:** [milestone reports and plans](docs/reports/README.md)

## License

Not chosen yet, so for now all rights are reserved. Third-party components:
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
