# Companion for Windows: the desktop app (M1.6, M1.7; Send to iPhone M2.4)

`Companion.exe` runs the Companion host in the background, with an icon in the notification area and a small
window. It needs no console or command line.
- **The same host as the console one:** `Companion.Host.exe`, still there for development. Both are front ends
  over `HostRuntime`, with the same pairing rules, trusted devices, approved networks and protocol.
- **M1.7 adds:**
  - a first-run setup for a new PC;
  - Companion's own HTTPS certificate (free, renewed automatically);
  - a dark window with Overview, Pair a phone, Devices, Settings and Activity;
  - a release ZIP for other PCs.

For end users, [getting-started.md](getting-started.md) is the short version.

## Build it

```powershell
npm.cmd install                  # once
npm.cmd run publish:desktop      # this PC: dist\companion\Companion.exe
npm.cmd run package:release      # other PCs: dist\release\Companion-<version>-win-x64.zip (+ .sha256)
```

- **Self-contained:** both folders include the .NET runtime and the phone's web app (`wwwroot`), so the target
  PC needs no Node, .NET or Visual Studio. No Vite server is involved.
- **The release ZIP** adds `README.txt` and `THIRD-PARTY-NOTICES.txt`. Its build is deterministic (no paths from
  this PC) with English resources only.
- **The packaging check:** before zipping, it checks the folder for keys, certificates, DPAPI files, settings,
  logs, debug symbols, this PC's user paths and your git e-mail (`scripts/release-check.mjs`), and stops if it
  finds any. The version comes from `Directory.Build.props`.
- **Where to keep it:** copy the folder somewhere permanent, e.g. `%LOCALAPPDATA%\Programs\Companion`, and pin
  `Companion.exe` to Start.
  - **Updating:** quit, replace the folder, start again.
  - **What stays:** settings, trusted phones, certificate and networks, which live in `%LOCALAPPDATA%\Companion`,
    never in the app folder.

## First start

**A new PC** (nothing in `%LOCALAPPDATA%\Companion`) opens the setup:
1. **Welcome:** what Companion does, in three sentences.
2. **Your network:** allow it (only your own home network). Windows recognizes it by its network ID.
3. **Secure connection (M1.9: a choice):** **Trusted HTTPS** (recommended, preselected) or **Local HTTPS**
   (experimental), each with what it asks of you.
   - **Trusted HTTPS:** create a free dynv6 account, paste an HTTP token, choose "Create a new private name", and
     agree to the Let's Encrypt Subscriber Agreement. Companion then keeps the token with DPAPI, creates
     `pc-….dynv6.net`, and gets the certificate (DNS-01, 1 to 3 minutes, with each step shown). **Advanced:** "I
     already have a certificate" takes PEM files instead.
   - **Local HTTPS:** "Make this PC's certificate" (instant, no account). A later step, **Trust this PC on your
     iPhone**, shows the certificate's QR code and fingerprint and the iPhone's steps ([local-https.md](local-https.md)).
4. **Getting ready:** Companion starts and checks:
   - the certificate;
   - the network;
   - the name pointing at this PC (including a DNS-filter warning);
   - Windows Firewall, read-only.
5. **Put Companion on your iPhone (M1.9):** an *Open Companion* code (the page only, no pairing token) and the steps to
   add it to the Home Screen. (Local HTTPS first has *Trust this PC on your iPhone*.)
6. **Pair your iPhone:** from inside the Home Screen app (Scan QR code, or Enter code). You approve the request; the
   setup moves on when the phone connects. Safari works too: it offers *Use in Safari instead*.
7. **You're all set:** tips (open Companion from the Home Screen; the notification area), and **Start Companion when I sign in**
   (unticked).

**Resuming:** each step checks what is really there (an allowed network, a working certificate, a paired
phone), so a setup closed halfway resumes at the first step that isn't done. `desktop.json` remembers only that
the setup was started or finished.

**Existing installations never see the setup.** Any of these counts:
- a `desktop.json` from M1.6;
- the S1 certificate files;
- trusted devices.

They start as before. The design is in [https-setup.md](https-setup.md).

## The window

| Page | What it shows |
|---|---|
| **Overview** | Running or not, the network, the phone, the secure connection, Screen Preview (once turned on: who is viewing), Start with Windows; below, only what needs you, each with one button (Try again, Allow this network, Renew now, Pair a phone). M2.4: **Send to your iPhone**: how to send, what waits or is on its way, the latest items with what happened to each; *Choose files…*, *Add to Explorer's Send to*, *Cancel sending*, *Clear list*. Files dropped anywhere on the window go to the iPhone ("Drop to send to your iPhone" while they are over it) ([send-to-iphone.md](send-to-iphone.md)). M2.5: a red card while an iPhone's restart or shutdown counts down (*Cancel the shutdown*), and offers in an accent card: *Install Companion on this PC*, *Update to Companion …* (a newer copy was started), *Companion … is out* (the update check) |
| **Pair a phone** | QR code, the 8-digit code with a countdown, New code; a request card with the phone's name, address, how it paired and the 6-digit code to compare, then **Approve** / **Deny** |
| **Buttons** (M2.5) | The owner's own buttons for the iPhone, drawn as the iPhone shows them (cards with the icon on a chip of the color, or the app's own icon; the name; a keys button's shortcut). A click opens the editor: what it does (an app or file, a folder, a website, a text, keys), name, icon (one of 48, named on hover, or an app's own icon), color; *Move left*, *Move right*, *Remove…* (confirmed). The last tile adds one; *Add some examples* the first time. Up to 24 ([buttons.md](buttons.md)) |
| **Devices** | One card per trusted phone: full name, connected or not, paired, last used, until when it stays trusted; **Revoke…** and **Revoke all…** (always confirmed). No ids or file paths |
| **Settings** (simplified in M1.9) | **General:** Start with Windows; M2.5: *Tell me when a new version of Companion is out* (off by default; GitHub once a day). **Screen Preview** (M2.1): *Let paired iPhones see this PC's screen* (off by default), and who is viewing now ([screen-preview.md](screen-preview.md)). **Photos and videos** (M2.3, videos M2.4): *Let paired iPhones send photos and videos to this PC* (on by default); *When they arrive*: open them (several: their folder, selected), show them in their folder, or only save them (a notification says where); the folder in words (*Pictures › Companion*), *Change folder…*, *Open folder* ([photos.md](photos.md)). **Send to your iPhone** (M2.4): *Show “iPhone (Companion)” in File Explorer's Send to menu* (off until ticked; unavailable in a test copy), *Notify iPhones when something waits for them* (on by default) and which iPhones have notifications on ([send-to-iphone.md](send-to-iphone.md)). **Now Playing** (M2.5): *Show what plays on this PC on paired iPhones, and let them change its volume* (on by default). **Power** (M2.5): *Let paired iPhones lock, sleep, restart or shut down this PC* (on by default). **Connection:** one line (working or what needs you), the method and name, *Manage connection…*, *Show details* (address, certificate, dates, fingerprint). **Network:** where phones may connect, *Allow this network…* when needed, *Manage allowed networks* (each one with *Forget…*, and *Forget all…*). **Advanced:** the version, where Companion is installed (M2.5: *Install on this PC* when it runs from a downloaded folder, *Uninstall…* when installed), Restart Companion, Open data folder, *Show technical details* (address, listening interface, certificate source, data folder, error log; *Use certificate files…*, *Open certificate folder*) |
| **Manage connection** (M1.9, from Settings) | Trusted HTTPS and Local HTTPS side by side: what each is, what it asks of you, its state, and *Use…* / *Set up…* / *Make this PC's certificate* / *Install on an iPhone…* / *Make a new certificate…*. Every switch and replacement is confirmed |
| **Install on your iPhone** (M1.9, Local HTTPS) | The certificate's QR code (a 10-minute HTTP link that serves only the public certificate), its fingerprint to compare, the three iPhone steps, what full trust means and how to undo it |
| **Activity** | Recent events with time and a colored dot, newest first. Never typed or transferred text, codes, keys or tokens |

**Look and feel:**
- **Theme:** the phone app's dark palette, with Windows' own dark title bar and controls
  (`Application.SetColorMode`).
- **Accessibility:** under a high-contrast theme, Windows' colors are used instead.
- **Scaling:** text follows Windows' text size and DPI.
- **Size:** the window resizes down to 660 × 480, and text wraps.
- **Opening it** (2026-12-27): starting Companion yourself (the Start menu, `Companion.exe`, an install or an update)
  opens its window at once, "Starting…" until it's ready, on Pair a phone while nothing is paired. Started again while it
  runs, it brings the running copy's window to the front. Started with Windows (`--background`), only the icon shows.
  Until then, a start with a phone paired showed only a "Companion is running" notification.
- **Closing it:** Companion keeps running; **Quit Companion** in the tray menu stops it.

**The tray icon:**

| Icon | Meaning |
|---|---|
| Companion mark | Running: phones on your approved network can connect |
| Green dot | A phone is connected |
| Amber dot | Waiting: the setup isn't finished, this network isn't allowed, the network changed, or pairing is paused |
| Red dot | Not running: the certificate, the port or the network needs attention (the Overview says what to do) |

**Menu:** the status, the connected phone, **Open Companion**, **Send to iPhone…** (M2.4: a file dialog), **Finish
setting up…** (while needed), **Pair a new phone…**, **Allow phones on this network…** and **Try again** (when needed),
**Quit Companion**. Quitting:
- disconnects phones;
- releases every held mouse button and key;
- deletes the certificate's temporary key;
- M2.4: forgets what still waited to go to the iPhone (the files themselves stay where they are), and deletes what had
  arrived of an interrupted photo or video upload.

## The secure connection

**Companion's own certificate** (set up by the setup; `"https": "managed"` in `desktop.json`):
- **What it is:** Let's Encrypt, for the dynv6 name.
- **Where it's kept:** in `%LOCALAPPDATA%\Companion\https`. The certificate and key, the ACME account and the
  dynv6 token are DPAPI-encrypted; `renewal.json` holds only timing.
- **Renewal:**
  - **When:** at two thirds of the lifetime, or inside Let's Encrypt's suggested window (ARI); checked at start
    and every 12 hours.
  - **How:** the new certificate is used from the next connection. The phone stays connected.
  - **Failures:** they wait 1 to 24 hours, honor Let's Encrypt's Retry-After, and never exceed 4 certificates
    per name per week. A rate limit holds even Settings › **Renew now**.
- **Missing or expired at start:** Companion requests one before starting. If that fails, it doesn't start
  (red icon, the reason, when it retries). It never falls back to HTTP.

**Your own certificate files** (M1.6 behavior, and the setup's advanced path): `certificatePath`/`keyPath`
in `desktop.json`, or by default the S1 files `%LOCALAPPDATA%\Companion\S1\cert\fullchain.pem` and `key.pem`.
- **Renewing:** you renew them, then Settings › Restart Companion. The Overview warns 14 days before they
  expire.
- **Choosing new files:** "Use certificate files…" checks the pair before saving it, so a wrong pair never
  replaces a working one.

**DNS:** the name's A record follows the PC's private LAN address, only on an approved network (unchanged
since M1.0b). The token comes from the managed store, or for the S1 setup from `S1\dynv6-token.dpapi`.

**Local HTTPS** (M1.9, experimental; `"https": "local"`; [local-https.md](local-https.md)):
- **What it is:** this PC's own certificate for a random `companion-xxxxxx.local` name, made only when you ask, from a
  root whose key is destroyed right after; kept DPAPI-encrypted in `%LOCALAPPDATA%\Companion\local-https`.
- **On the iPhone:** install the certificate once and turn on full trust for it (Install on your iPhone). Tested
  on one iPhone so far.
- **The name:** Companion answers for it on your Wi-Fi itself (mDNS), only on an allowed network, so a new address
  changes nothing for the iPhone.
- **Renewal:** none; it lasts about two years. Make a new one in Manage connection (same name), and install it again on
  each iPhone.
- **Missing, damaged or expired:** Companion doesn't start, and says what to do. It never falls back to HTTP.

**Switching** (Settings › Connection › Manage connection): always confirmed; the other method's setup stays, so
switching back is one click. iPhones pair again at the new address (Safari keeps one storage per address).

## Start with Windows

**Off** by default. Only the setup's last step or Settings turns it on.
- **The entry:** one value under your own `HKCU\…\CurrentVersion\Run` key: `"…\Companion.exe" --background`. It
  shows only the icon at sign-in. No service, no administrator rights.
- **An unallowed network at sign-in:** never asked about; the icon turns amber.
- **If you move the folder:** Settings says the entry points to another copy. Ticking the box re-points it;
  Companion never changes it on its own.

## Settings file

`%LOCALAPPDATA%\Companion\desktop.json` (no secrets):

| Field | Meaning |
|---|---|
| `certificatePath`, `keyPath` | Your own certificate files (default: the S1 files) |
| `https`, `hostName` | The method in use: absent (certificate files), `"managed"` (Companion's own certificate for `hostName`, M1.7) or `"local"` (Local HTTPS, M1.9). `hostName` stays while Local HTTPS is in use, for switching back |
| `setup` | `{ "completed": …, "started": … }` from the first-run setup (absent on installations set up before M1.7) |
| `screenPreview` | M2.1: `true` once you allow Screen Preview in Settings; absent or `false` means off. Older versions ignore it |
| `photos` | M2.3: `{"enabled": …, "folder": …, "after": "open" \| "folder" \| "save"}` once you change Settings › Photos; absent means on, `Pictures\Companion` (a test copy with `--state-dir`: its own `Photos` folder), open them. No `folder` means the default one. Older versions ignore it |
| `send` | M2.4: `{"notify": false}` once you untick *Notify iPhones when something waits for them*; absent means on. Older versions ignore it. (Explorer's Send to entry is a shortcut in your SendTo folder, `iPhone (Companion).lnk`, not a setting) |
| `nowPlaying` | M2.5: `false` once you untick Settings › Now Playing; absent means on |
| `power` | M2.5: `false` once you untick Settings › Power; absent means on |
| `updateCheck` | M2.5: `true` once you tick Settings › General › *Tell me when a new version of Companion is out*; absent means off |

The owner's buttons (M2.5) are not in `desktop.json`: they are in `buttons.dpapi` beside it, encrypted for this Windows user.
| `port`, `address` | Normally absent: 47615 and the automatic LAN address |

## Background behavior

- **Networks:**
  - **The same approved network:** if it drops and comes back, LAN access reopens by itself.
  - **A new address:** Companion restarts on it once the change has settled.
  - **Started before Wi-Fi:** it starts once Windows reports a network.
  - **An unallowed network:** it waits (amber), on this PC only.
  - **Back on an allowed network (M1.8):** a Companion that was waiting on this PC only (it started on a network
    that wasn't allowed, or one Windows hadn't identified yet) restarts onto the LAN once Windows reports the
    change. It never restarts for a network that isn't allowed, and never asks anything on its own.
  - **Windows hasn't identified the network:** the tray and the Overview say so and offer Try again. If Windows
    identifies it later without any further network event, that is the way to look again
    ([m1.8-report.md](reports/m1.8-report.md), remaining risks).
- **Sleep:** on resume, Companion checks the network at once. Phones reconnect by themselves. It never keeps
  the PC awake.
- **No retry loops:**
  - **A failed start** stays failed until Try again, or a network change for a network failure (no network
    yet, or an address that went away while starting).
  - **Timers:** the certificate check (every 12 hours) and the LAN check (every 5 seconds, unchanged). The
    stall measurement (a 50 ms timer) runs only while a phone is connected (M1.8). M2.4 adds only one-shot timers:
    3 seconds after files are added to send (the notification), and the end of the 15 minutes an interrupted upload
    waits for its iPhone.
  - **Error notices:** at most one a minute.
- **Send to from Explorer (M2.4):** the entry starts `Companion.exe --send-to-iphone <files>`. When Companion is already
  running, the new copy hands the files to it (a named pipe only this Windows user, in this session, can open) and
  exits at once; otherwise it starts Companion in the notification area with them. A notification says they wait for
  the iPhone.
- **Stopping never gets stuck (M1.8):** Quit always ends the app, and a restart always starts the new host,
  whatever happened while the old one stopped; what went wrong is in `desktop-errors.log`.
- **Unexpected errors:** they go to Activity and to `%LOCALAPPDATA%\Companion\desktop-errors.log` (type,
  message, stack; capped at 256 KB). Never secrets. A start that fails this way is an ordinary failed start
  ("Not running", with the reason on the Overview and Try again), also when Companion restarted on its own.

## Running the console host meanwhile

Both use port 47615; whichever starts second can't listen and says so. Neither stops the other. For development,
give the console host its own `--port` and `--state-dir`.

## Development

- **`node scripts/dotnet.mjs run --project src/host/Companion.Desktop -- --dry-run --address 127.0.0.1 --port 47620 --state-dir %TEMP%\companion-dev`**
  - **What it is:** the app in a dry run, with its own state.
  - **With an empty state folder:** it shows the setup. On loopback, the network and check steps can't
    complete; use it to look at the screens.
  - **Options:** the console host's options work and override the settings. A copy started with options
    doesn't block the normal one.
- **`--acme-staging`:** Let's Encrypt's staging CA, to test the certificate flow. Its certificates aren't
  trusted by phones.
- **`--background`:** starts without the window.
- **`--uninstall`** (M2.5): what Windows' Settings › Apps › Uninstall runs: quits the running copy, asks, removes
  Companion. **`--install`** and **`--wait-for <process id>`**: an update hand-over (the older copy quits, the newer one
  waits for it, installs itself and starts installed). **`--installed`**: the copy an install or update started; its
  Overview confirms the install. A copy Companion starts this way, or wakes by a second launch, may bring its window to
  the front: the copy the owner used passes that right on (`Foreground`, `AllowSetForegroundWindow`).
- **`--insecure-dev-http`:** must be passed explicitly; it is never a fallback.
- **Tests:**
  - The UI tests build the window over a fake host and never show it.
  - `COMPANION_UI_SNAPSHOTS=<folder>` renders every page and setup step to PNG, off-screen, never activated.
  - The HTTPS tests use a fake Let's Encrypt and a fake dynv6. Nothing reaches the real services.

## Resource use

`npm.cmd run measure:idle -- --app <folder>` checks a built app and measures it (loopback, dry run, a temporary
state folder; it ends only the process it started).
- **`--skip-handoff`:** avoids opening the running copy's window on your desktop.
- **`--skip-phone`:** measures the app only.

Results on the development PC (your PC will differ):

| What | CPU (share of one core) | Memory |
|---|---|---|
| Desktop app (M1.6), idle, no phone, 60 s | 0.36 % (0.22 s CPU per minute) | 83 MB working set, 24 MB private |
| Release build (M1.7), idle, no phone, 60 s | 0.31 % (0.19 s CPU per minute) | 78 MB working set, 23 MB private |
| M1.8, before its changes, idle, no phone, 60 s (two runs, 2026-11-10) | 0.54 % (0.33 s CPU per minute) | 80 MB working set, 24 MB private |
| M1.8, idle, no phone, 60 s (two runs, same day) | 0.21–0.29 % (0.13–0.17 s CPU per minute) | 79–81 MB working set, 23–24 MB private |
| Console host, one phone connected, heartbeat every 2 s | 0.9–1.3 % | 58 MB working set, 19 MB private |

Compare rows measured on the same day: the PC's own load moves the numbers (M1.7's row and M1.8's "before" row
are the same code path). M1.8's change: the 50 ms stall timer runs only while a phone is connected.

**Not covered by the numbers:**
- **On a real LAN:** the LAN check every 5 seconds (measured separately in M1.8: about 30 ms elapsed, 6 ms of
  CPU and 84 KB allocated per check, so about 0.07 s CPU per minute), real `SendInput` calls, and the
  certificate check every 12 hours.
- **Renewal traffic:** a renewal is a few HTTPS requests to dynv6 and Let's Encrypt, about every two months.

**Network while idle:**
- **With a phone connected:** its heartbeat, a ~60-byte ping and pong every 2 s.
- **DNS:** a check at start and after network changes.
- **ARI:** one small request to Let's Encrypt every 12 hours or so, while Companion runs.
- **Nothing else:** no telemetry, no update checks.
