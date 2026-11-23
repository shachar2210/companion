# Release notes

**Commit ids changed on 2026-11-15.** The history was rewritten once, before the first upload, to remove personal
details from old commits (the [M2.0 report, §11](reports/m2.0-report.md#11-the-history-privacy-rewrite-2026-11-15)).
The source of every commit is otherwise the same. ZIPs built before that date name the old id in their `README.txt`:

| ZIP | Old id in its `README.txt` | The same commit now |
|---|---|---|
| 0.1.0-alpha.2 | `229c4e3` | `ad7c75e` |
| 0.1.0-alpha.3 | `c684646` | `6831dcb` |
| 0.1.0-alpha.4, first candidate (replaced, never shared) | `50e3aa2` | `a0fdf29` |

## Unreleased (after 0.1.0-alpha.4)

### Verified: a clean install of alpha.4 (the developer's PC and iPhone, 2026-11-16)

After removing every earlier installation, its data, startup entry, shortcut and firewall rules (and, on the iPhone,
the Home Screen app, Companion's website data and the old certificate profile), the published alpha.4 ZIP was
downloaded from the private GitHub release and set up like a new user's: the SHA-256 matched; Trusted HTTPS with a new
dynv6 token and a new `pc-…` name in an existing account; the first real Let's Encrypt certificate on a fresh install
(about 20 seconds); Windows Firewall's question (Public pre-ticked; no administrator prompt); Safari without a warning;
the Home Screen app; pairing by the in-app scanner with approval on the PC; the touchpad and the features.
Seen on the way: Microsoft Defender checks the new, unsigned program in the cloud on its first start (up to 10 s); with
the ZIP unblocked, SmartScreen didn't ask.

### New: Screen Preview (M2.1, on branch `m2.1-screen-preview`; not in any ZIP yet)

- **See the PC's screen from the iPhone:** the monitor button in the status bar opens a picture of the PC's screen, with
  Refresh, Auto Refresh (about one picture a second), a display selector, and pinch to zoom, pan and double tap.
  [screen-preview.md](screen-preview.md) has the design.
- **Off until the owner turns it on in Companion on the PC** (Settings › Screen Preview). No phone can turn it on.
  While an iPhone views the screen, the Overview, Settings, the notification area and Activity say so; unticking stops
  it at once.
- **Same connection, same rules:** pictures travel on the paired, encrypted WebSocket as binary parts, only to HTTPS
  sessions of devices paired over HTTPS on approved networks; never stored, logged or cached.
- **On the owner's iPhone (2026-11-22):** after one fix (with one display the picture's box collapsed to 0 px), the
  desktop showed, pinch and pan worked, Auto Refresh updated about once a second, and the PC showed the iPhone viewing.
- **Polished, not yet on the iPhone:** sharper pictures when the owner asks for one (JPEG 90, native resolution up to
  4K; Auto Refresh stays light at JPEG 80, ≤ 1920 px), chosen from measurements; **Save/Share** of the PC's picture
  itself through the iPhone's share sheet (or a download), whatever the zoom; and **the touchpad inside Screen Preview**
  (under the picture upright, beside it turned, optional), so the owner can watch the PC and point at once. The
  checklist is [screen-preview.md §9](screen-preview.md#9-what-still-needs-a-real-iphone).
- **Faster Auto Refresh, to compare on the iPhone:** 1, 2 or 4 pictures a second (once a second stays the default),
  chosen beside the preview's footer. Still one picture at a time and the same light pictures; it waits for each
  picture to show and slows down by itself when the PC, the Wi-Fi or the phone can't keep up. Measured on the
  development PC first: 4 a second costs about a percent or two of the PC and doesn't change input timings
  ([screen-preview.md §12](screen-preview.md#12-faster-auto-refresh-measurements-and-design)). The PC's budget for
  Screen Preview's requests is now 8 a second (burst 20).
- **M2.2 (branch `m2.2-live-screen`, local; not released):** tapping the picture clicks there on the PC, a double tap
  double-clicks, a long press only moves the pointer; the eye button (View only) turns taps off and makes a double tap
  zoom. Every click is checked by the PC against the picture (fresh, same display, same window under the point).
  **Live video:** H.264 over the same secure connection (720p or 1080p, up to 30 frames a second, constant quality),
  decoded on the phone with WebCodecs; Windows' own software encoder, no new dependency, port or service.
  **Seen on the owner's iPad (2026-11-23):** Live at 720p and 1080p, steady sharpness after the constant-quality fix, and
  tap to click. Double tap, and the rest of the checklist on the iPhone, still to do.
  See [screen-preview.md §14 to §18](screen-preview.md#14-live-video-m22) and `docs/reports/m2.2-report.md`.
- **Interact mode (replaced by tapping in M2.2), to try on the iPhone:** in Screen Preview, a single tap on the picture puts the PC's pointer on that
  spot (never a click); the next picture shows it, and **Click** (or a tap on the touchpad) clicks wherever the pointer
  is. The PC checks the picture itself (at most 5 s old, its display unchanged, not locked) and places the pointer
  exactly, on any display and at any scaling. View mode, the default, is unchanged
  ([screen-preview.md §13](screen-preview.md#13-interact-mode-pointing-from-the-picture)).

### Changed

- **The setup never looks stuck while it works.** Every wait shows a turning ring and says beside the button what it
  waits for: checking the token, getting the certificate (and its step under way), starting, the address and Windows
  Firewall on Getting ready, the iPhone's request and its connection. Nothing turns when the owner has to act.
- **Extracting:** the tester checklist, the ZIP's README and the docs say to type the full path in Explorer's
  Extract All box, which doesn't expand `%LOCALAPPDATA%`; the checklist mentions Defender's first-start check.

## 0.1.0-alpha.4: two ways to connect, simpler Settings (release candidate, 2026-11-14)

M1.9 ([report](reports/m1.9-report.md)) and the M2.0 release preparation ([audit](reports/m2.0-audit.md)), from alpha.3
(`6831dcb`). The ZIP's `README.txt` names the commit it was built from. Not sent to anyone yet.

### Verified on a real iPhone (the developer's, 2026-11-14)

With Local HTTPS, from an isolated test copy:
- downloading the certificate, installing it and turning on full trust; the SHA-256 fingerprint the iPhone shows
  matched the PC's;
- Safari opening `https://companion-….local` without a warning; pairing; using Companion;
- the new order: the *Open Companion* code, adding to the Home Screen, pairing from the Home Screen app.

### Not verified yet

- **Another PC.** No release has been set up on a PC other than the developer's, and never on Windows 10.
- **Trusted HTTPS for a new user:** the first real certificate for a brand-new dynv6 account, and the first automatic
  renewal. Both were tested against simulated services only.
- **Local HTTPS beyond the first setup:** a changed PC address, replacing the certificate, switching methods with a
  paired iPhone, an expired certificate, other iPhones and iOS versions, networks that block device discovery.
- **Each feature on its own over Local HTTPS** (keyboard, Actions, text transfer, the in-app scanner): they pass the
  automated browser check, and the developer used Companion normally, but no item-by-item device run was recorded.

### New

- **Local HTTPS (experimental).** A second way to a secure address, with no account and no internet: Companion makes a
  certificate for this PC's `.local` name, and you install and trust it on each iPhone. Shown as experimental in the
  setup and Settings; Trusted HTTPS stays the recommended default. Design, iPhone steps and the open questions:
  [local-https.md](local-https.md).
- **Manage connection** (Settings › Connection): both methods side by side, with what each asks of you. Switching is
  always confirmed and never deletes the other method's setup, so switching back is one click.

### Changed

- **Settings, simplified:** General, Connection, Network and Advanced. Each says in one line whether all is well;
  details, paths and certificate data appear only when you open them or when something needs you.
- **Allowed networks** are listed (Settings › Network › Manage allowed networks), and each can be forgotten on its own.
- **The first-run setup** asks how to connect: Trusted HTTPS (recommended, preselected) or Local HTTPS (experimental).
- **The iPhone's "Can't connect?" list** gives advice that fits a `.local` address (no DNS advice there).
- **Pair from the Home Screen app** (after the real-iPhone test): the setup first shows a code that only opens Companion,
  with the steps to add it to the Home Screen, then the pairing code for the app's Scan QR code. In Safari an unpaired
  iPhone sees *Add Companion to your Home Screen*; a scanned pairing code waits, unused, until *Use in Safari instead*.
  Safari and the Home Screen app keep separate pairings and settings on iOS, so this avoids pairing twice.
- **Getting ready's Windows Firewall row** turns green by itself after you allow Companion.
- **The ZIP no longer contains the developer console host** (`Companion.Host.exe`); only `Companion.exe` starts
  Companion. The package is built only from a committed working tree, so its build name is exact.
- **The README, the getting-started guide, the ZIP's `README.txt` and the tester's checklist** describe both methods
  and the new pairing order.

### Unchanged on purpose

Existing installations keep exactly what they had: no migration, no new setup. The protocol, pairing rules, stored
files (trusted devices, networks, certificates) and the pointer and keyboard behavior are unchanged.

## 0.1.0-alpha.3: reliability (packaged 2026-11-11 from `6831dcb`)

The M1.8 review ([m1.8-report.md](reports/m1.8-report.md)), on the `m1.8-reliability-hardening` branch. No new features.
**alpha.2 testers who finished the setup are affected by the first two items**; an alpha.3 ZIP should replace
theirs once this branch has been reviewed and its manual checklist passed.

### Fixed

- **Quit, Restart and network changes with Companion's own certificate.** In alpha.2, on a PC set up through the
  first-run setup (not the developer's own, which uses certificate files):
  - **Quit Companion** removed the icon but left `Companion.exe` running, and starting Companion again then did
    nothing until that process was ended in Task Manager (or after signing out);
  - **Restart Companion**, **Try again** and **Allow phones on this network…** stopped the host without
    starting it again (a second click did);
  - after sleep or a new Wi-Fi address, the host stopped and stayed stopped.

  The cause was one read of the certificate after it had been let go. The tests now cover both kinds of
  certificate.
- **Back home, Companion comes back by itself.** A Companion that started on a network you hadn't allowed (or
  one Windows hadn't identified yet) stayed on "this PC only" after you returned to your home network, until you
  chose Allow phones on this network… or restarted it. It now restarts onto the home network once Windows
  reports the change. While it waits for Windows to identify a network, the tray and the Overview say so and
  offer Try again.
- **A start that fails always says why.** An address that vanished while Companion was starting (right after
  sleep), or any unexpected error, used to leave "Not running" with no reason and nothing under Activity. Both
  are now ordinary failed starts with a reason; the first starts again by itself on the next network change.
- **The iPhone's pairing messages** no longer say "press P" or "press Y" on the PC: those are keys of the
  developer console. They now say to get a new code, or approve the request, in the Companion window.
- **The developer console** shows the phone's name when it connects (it showed `""`).

### Changed

- **Lighter while idle.** With no phone connected, Companion no longer runs a 20-times-a-second timer: measured
  idle CPU went from 0.33 s to 0.13–0.17 s of processor time per minute on the developer's PC. Host stalls
  are still measured while a phone is connected.
- **A background certificate check or DNS upkeep that fails unexpectedly** is now reported under Activity instead
  of being lost.

### Not verified yet

As for alpha.2, plus the manual checklist in [m1.8-report.md](reports/m1.8-report.md#9-manual-acceptance-checklist): the
fixes above were found and tested with simulated networks and a simulated certificate authority, not on a second
PC.

## 0.1.0-alpha.2: first private Alpha (2026-11-08)

For a few friends, by hand: not published. The ZIP is `Companion-0.1.0-alpha.2-win-x64.zip`, with its SHA-256 in
the `.sha256` file next to it. Testers follow `ALPHA-TEST-CHECKLIST.txt` inside the ZIP.

### What's in it

- **Windows app:**
  - `Companion.exe`, a portable app in the notification area, with a dark window: Overview, Pair a phone,
    Devices, Settings, Activity.
  - It needs no installation, Node.js or .NET.
  - Start with Windows is off unless you tick it.
- **First-run setup:**
  - it allows your home network;
  - it guides you through a free dynv6 account and token;
  - it gets and renews a Let's Encrypt certificate by itself;
  - it pairs your iPhone with a QR code.
  - An interrupted setup resumes where it stopped.
- **Security:**
  - HTTPS/WSS only;
  - phones connect only on networks you allowed;
  - every phone is approved on the PC, at most 4 are trusted, and each can be revoked;
  - secrets are encrypted for your Windows account;
  - no telemetry.
- **iPhone (Safari or Home Screen app):**
  - touchpad and gestures (tap, drag, two-finger scroll and right-click, pinch to zoom);
  - the iPhone's own keyboard, with the compact … palette;
  - text transfer both ways (only when you tap);
  - Actions, and profiles for the app in front (VS Code, Chrome, Ableton Live), which you can customize.

### Changed since 0.1.0-alpha.1

alpha.1 was built only for the developer's own PC, from M1.7. This build also has:
- **Keyboard mode, one row:**
  - text field, …, Done;
  - the … palette opens above a touchpad that still works;
  - Ctrl, Alt, Shift and Win apply to the next key only;
  - Start (the Win key alone) is under Shortcuts.
- **Revoke and Revoke all work again.** In alpha.1, their confirmation dialog failed to open, so nothing was
  revoked.
- **No crash at start.** On 2026-11-08, the alpha.1 build crashed at every start on the developer's PC, before
  showing or logging anything. The cause was the order of two start-up calls. The packaged app is now
  start-checked before release.

### Verified so far

- **On the developer's PC (Windows 11) and iPhone:**
  - the desktop app and its dark window;
  - touchpad, keyboard (including the new palette), text transfer, app profiles;
  - Revoke.
- **Automated:**
  - .NET, web and script tests;
  - end-to-end checks of the real host (dry run, loopback, HTTP and HTTPS);
  - the package content check.

### Not verified yet (the testers decide)

- **Setup on a fresh PC:** the full first-run setup on a PC that never had Companion.
- **The first real certificate:** the issuance for a brand-new dynv6 account has only been tested against
  simulated dynv6 and Let's Encrypt services.
- **The first automatic renewal**, about two months after setup.
- **Windows 10**, and SmartScreen's exact wording on another PC.
- **Routers with DNS rebinding protection:** Companion detects them; the fix is in the router.

### Known limits

- **Unsigned:** SmartScreen warns on first run. Compare the SHA-256 before running.
- **No installer and no auto-update:** to update, quit Companion and replace the folder.
- **dynv6 needed:** a free dynv6 account is required. dynv6 may delete accounts it considers inactive.
- **Platforms:** Windows and iPhone Safari only.
