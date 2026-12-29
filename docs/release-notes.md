# Release notes

**Commit ids changed on 2026-11-15.** The history was rewritten once, before the first upload, to remove personal
details from old commits (the [M2.0 report, §11](reports/m2.0-report.md#11-the-history-privacy-rewrite-2026-11-15)).
The source of every commit is otherwise the same. ZIPs built before that date name the old id in their `README.txt`:

| ZIP | Old id in its `README.txt` | The same commit now |
|---|---|---|
| 0.1.0-alpha.2 | `229c4e3` | `ad7c75e` |
| 0.1.0-alpha.3 | `c684646` | `6831dcb` |
| 0.1.0-alpha.4, first candidate (replaced, never shared) | `50e3aa2` | `a0fdf29` |

## 0.1.0-alpha.10: Lock Screen controls (published 2026-12-29 from `9dd37c9`)

What plays on the PC, in the iPhone's own player. How it works and what to try:
[buttons.md](buttons.md#lock-screen-controls-m26).

### New

- **Lock Screen controls:** a switch in **Actions › Media** on the iPhone (off until you turn it on). What plays on the PC
  then shows on the Lock Screen, in Control Center and in the Dynamic Island, with its artwork, play/pause, previous, next
  and the timeline, without opening Companion.
  - They come up once the Media page is open and the PC plays something, and show as soon as Companion isn't in front.
  - iOS has one player, for the app that plays sound, so Companion plays a sound nobody hears: turning them on stops music on
    the iPhone, and starting music there takes the player over (*Show again* in Companion brings them back).
  - The volume slider there is the iPhone's own. They end by themselves after 30 minutes paused, 5 minutes with nothing
    playing or 2 minutes without the PC.
- **Settings › Developer** on the iPhone lists what these controls did, for when something goes wrong.

### Changed

- While these controls run, Companion stays connected in the background. What the PC sends meanwhile waits and is announced
  by a notification, as when Companion is closed.
- The Media page is a little taller, so the switch shows without scrolling.

### Fixed

- **A newer Companion was never offered as an update,** neither when it was started while the older one ran nor by the
  optional check for new versions. The fix works for updates from this version on.
- **Updating a Companion opened from the Start menu** would have stopped with "still running", because the new copy worked in
  the folder it had to replace. For the same reason the downloaded folder couldn't be deleted while the installed Companion
  ran, and uninstalling could leave an empty folder.

### To update from 0.1.0-alpha.9 or older

- Quit Companion first (right-click its icon next to the clock, **Quit Companion**), start this version's `Companion.exe`
  and choose **Install**. Settings and pairings stay.

### Tried on the owner's iPhone (2026-12-29)

- The Lock Screen controls: the owner reports that they work.

## 0.1.0-alpha.9: Scan QR code works without the PC (published 2026-12-28 from `1beeb40`)

One fix over alpha.8, and clearer help. Nothing changes on the PC side.

- **Fixed: Scan QR code left a blank screen when the PC couldn't be reached** (the owner's iPhone, 2026-12-28), until the
  app was reopened. The scanner was fetched from the PC on the tap; it is now part of the app itself, so the camera opens,
  reads the code and the app says when it can't reach the PC.
- **Can't connect?** now also says that dynv6 itself may be having trouble, which no DNS setting on the iPhone fixes
  ([connection-troubleshooting.md](connection-troubleshooting.md#when-dynv6-itself-is-having-trouble-seen-2026-12-28)).

### Tried on the owner's iPhone (2026-12-28)

- Scan QR code works, also while the PC is out of reach (the case that left a blank screen).

### Checks

- All automatic checks pass, the browser check over Local HTTPS included. Its simulated push step failed when this was
  published: the check's own timing with Chrome, not Companion; the check is fixed since.

## 0.1.0-alpha.8: Your own buttons, Now Playing, power, the presentation remote, installing (published 2026-12-27 from `6d40c18`)

Four new things in Actions on the iPhone, an installer, and an opt-in check for new versions. Design and the owner's
checklist: [buttons.md](buttons.md); the milestone: [M2.5 report](reports/m2.5-report.md).

### New

- **Your own buttons:** Companion › **Buttons** on the PC makes big buttons for the iPhone: open an app or a file, open a
  folder, open a website, type a text you use often, or press keys (up to four shortcuts in a row), each with a name, one
  of 48 icons (or the app's own) and a color; *Add some examples* to start. On the iPhone they are cards in
  **Actions › Buttons**, each icon on a chip of its color: a tap does it on the PC, with a tick or a word on why not. Up
  to 24.
- **Now Playing:** **Actions › Media** shows what plays on the PC (the session Windows shows in its volume flyout:
  Spotify, YouTube in a browser, most players) with its title, artist, artwork and timeline, previous, play/pause, next, a
  jump on the timeline, and the PC's own volume and mute. Settings › Now Playing turns it off.
- **Power:** **Actions › PC**: Lock, Screen off, Sleep (or Hibernate, on PCs that can't sleep on request), Restart and
  Shut down. Sleep, Restart and Shut down ask first; Restart and Shut down count down 30 seconds, with Cancel on the iPhone
  and on the PC's Overview. Settings › Power turns it off.
- **The presentation remote:** Actions › PC › *Presentation remote*: a big Next and Back (Page Down and Page Up, like a
  clicker), Start, From here, Black and End, and a talk timer (amber near the end, red when over). The iPhone's screen
  stays on meanwhile.
- **Installing:** the Overview offers *Install Companion on this PC*: Programs › Companion for this Windows user (no
  administrator), a Start menu entry, an entry in Settings › Apps to uninstall; Start with Windows and Send to follow.
  **Updating:** start a newer Companion.exe while the older one runs: the older one offers *Update now*.
- **Update check (off by default):** Settings › General › *Tell me when a new version of Companion is out*: GitHub once a
  day; the Overview links to the new release. Nothing is downloaded by itself.
- Console host: `--buttons <file>`, `--no-media`, `--no-power`.

### Changed

- Actions on the iPhone: Quick, Buttons, Media, PC, Shortcuts, Keys, F1–F12 (the row scrolls when it doesn't fit).
- **Opening Companion opens its window:** from the Start menu, its file, or right after an install or update, the window
  opens at once and comes to the front; started again while it runs, its window comes to the front. Until now a start
  with a phone paired showed only a "Companion is running" notification. After an install or update the Overview says
  *Companion … is installed*. Started with Windows, still only the icon.
- **The ZIP's README and tester checklist** said to extract Companion into Programs › Companion, the folder it now
  installs itself into (a copy unzipped there looks installed but has no Start menu entry). They say Downloads now, then
  *Install* on the Overview; updating and removing follow M2.5 too. The checklist also expected the window to open when
  Companion starts again, which it now does.
- The PC window's dialogs (confirmations, notices) have their margins again: their text touched the left and top edges.

### Fixed after the owner's first look (2026-12-27)

- **Screen off couldn't be undone from the iPhone.** The request went to every window on the PC, and apps that handled
  their copy late turned the screen off again each time the touchpad woke it. And on a PC with modern standby (most new
  laptops), a screen turned off for real puts the PC into standby within seconds, where Windows pauses Companion. Now such a
  PC gets a black screen over every display instead, gone at the first touchpad move or key; other PCs turn the display
  off with a single request.
- **No notification when something waited for the iPhone** (also in alpha.7). The PC sent it and Apple took it (Activity:
  "was notified"), but the iPhone never showed it, while the test notification always came. Now the PC sends Declarative
  Web Push, which iOS 18.4 and later shows by itself, each notification with a tag of its own and nothing closed before it
  shows; the test goes exactly the same way, so a test that comes means the real ones do.
- **Install refused a folder holding a Companion you unzipped there yourself.** Such a folder (nothing but unzipped
  Companion releases) now goes to the Recycle Bin, and the Install card says so first. Anything else there is still left
  alone, with words that say what to do.
- **The PC window on a narrow window or at 125% scaling:** wrapped buttons touched each other (Settings › Advanced); long
  options, addresses and paths ran past their cards; the pairing code was cut off after four digits; the status table
  broke words into the next row; a countdown card touched the next. Everything now wraps or stacks to fit, from the
  smallest window up; bullets indent their wrapped lines, and the scrollbars are dark.

### Security

- All three need the same as the keyboard: HTTPS, a device paired over HTTPS, an allowed network.
- Buttons are made and kept on the PC (encrypted for the Windows user); the iPhone presses one by its id and never sees or
  sends the app, folder, address, text or keys behind it.
- Now Playing is read only while the Media page is open; titles never reach a log. Power never forces anything and only
  cancels Companion's own countdown.
- Installing touches only the user's own folders and registry; the update check sends nothing but Companion's name and
  version. Details: [security.md](security.md#m25-the-owners-buttons-now-playing-power-installing-and-update-checks).

### Not verified yet

- Everything new, on the owner's iPhone and PC: the checklist is in [buttons.md](buttons.md#what-to-try-the-owner). On
  this PC, read only, Windows' media session and volume were read without trouble, and hibernate is offered rather than
  sleep (modern standby).
- From the owner's second look (2026-12-27): Screen off and installing over the unzipped copy work. The third look the
  same day: notifications arrive on the iPhone (the test, and a photo sent with Companion swiped away), and the window
  fits. The fourth look, on `6d40c18`: the window opens when Companion starts, comes back in front after Install with
  *Companion … is installed*, opens from the Start menu, and comes to the front when opened again while it runs.
- Not reported item by item: the buttons, Now Playing, the power actions other than Screen off, the presentation remote,
  updating from a newer copy, uninstalling, and the quiet start with Windows.

## 0.1.0-alpha.7: Videos, Send to iPhone and notifications (published 2026-12-22 from `a109b4f`)

Videos to the PC, photos and files from the PC to the iPhone, and notifications on the iPhone when something waits.
Designs and the owner's checklists: [photos.md](photos.md) (videos) and [send-to-iphone.md](send-to-iphone.md); the
milestone: [M2.4 report](reports/m2.4-report.md).

### New

- **Videos to the PC:** Transfer › Photos › *Choose photos and videos* (or a drag from the Photos app) now takes
  videos too: MOV and MP4, up to 8 GB each. The PC saves them as `Video 2026-12-22 091510.mov` beside the photos and
  opens them like photos. The iPhone's screen stays on while a send is under way.
- **Interrupted sends go on where they were:** when the connection drops (the app in the background, Wi-Fi), what
  arrived waits on the PC for 15 minutes, and the iPhone goes on from there instead of starting over.
- **Send to iPhone:** drag photos, videos or any file onto Companion's window, or right-click files in File Explorer ›
  *Send to* › *iPhone (Companion)* (on Windows 11: *Show more options*; the entry is added from the Overview or
  Settings › Send to your iPhone), or the tray's *Send to iPhone…*. They wait on the PC (up to 50, 256 MB each, 24 hours)
  until Companion is open on the iPhone, then arrive in **Transfer › From PC**, which opens by itself: a thumbnail, the
  name and *Save* (the share sheet: Save Image, Save Video, Save to Files, AirDrop…).
- **Notifications:** on the iPhone, Settings › Notifications › *Turn on notifications* (the Home Screen app, iOS 16.4 or
  later). When something waits on the PC and Companion isn't open, the iPhone shows *From <PC>: 2 photos are waiting.*;
  a tap opens Companion and they arrive. *Send a test* tries it. On the PC, Settings › Send to your iPhone has the switch
  (on by default) and says which iPhones have them on. Free, no Apple account; the PC needs to be online.
- Console host: `--send <file>` (repeatable; the S key sends) and `--no-notifications`.

### Security

- All three need the same as the keyboard: HTTPS, a device paired over HTTPS, an allowed network. Over the
  development transport none exists.
- Videos are judged by their own bytes like photos; nothing partial ever has a real name (it is written to a hidden
  temporary file, renamed when whole); an interrupted upload can be resumed only by the same iPhone.
- Only the owner on the PC chooses what goes to the iPhone: no message lets a phone ask for a file. On the iPhone
  nothing that arrives is opened as a page.
- Notifications are encrypted for the one iPhone (Apple sees that one went, not what it says), name no file, go only to
  known push services, and identify the PC with a placeholder contact, never the owner's e-mail address. Details:
  [security.md](security.md#m24-videos-to-the-pc-files-to-the-iphone-notifications).

### Tried on the owner's iPhone (2026-12-22)

- Photos sent from the PC arrive in Transfer › From PC; Explorer's Send to works; the test notification arrives (Apple
  accepts the PC's notifications). A video arrived and opened on the PC, with no "Compressing" on the iPhone, and went
  on where it was after a switch to another app and back.
- A photo sent while Companion was in the background brought no notification. Fixed before publishing: the PC checks
  again once the iPhone's connection ends or stops answering, asks Apple to deliver at once, and each notification
  alerts (an older one is closed first). With Companion open there is none, by design: the photo shows at once.

### Not verified yet

- The notification fix on the iPhone; Safari; a very long video; Wi-Fi dropping during a send; Save Video and Save to
  Files from the share sheet. The checklists are in
  [photos.md](photos.md#videos-and-resuming-m24-to-try-on-the-iphone) and
  [send-to-iphone.md](send-to-iphone.md#what-is-not-verified-yet-the-owners-iphone).

### Changed

- Settings › Photos is now *Photos and videos* in the Windows app, and the Overview has a *Send to your iPhone* card.
- Tests: the single-instance test waits for a lock a crashed copy left (Windows frees it a moment later).

## 0.1.0-alpha.6: Photos to the PC (published 2026-12-22 from `a75d0e8`)

Photos from the iPhone, saved on the PC and opened there. Design and the owner's checklist: [photos.md](photos.md); the
milestone: [M2.3 report](reports/m2.3-report.md).

### New

- **Photos to the PC:** on the iPhone, Transfer › Photos › *Choose photos* (the iPhone's own picker: the library or the
  camera), or **drag photos from the Photos app onto Companion** ("Drop to send to your PC"). Each photo shows its
  progress and a tick; the PC saves them in **Pictures › Companion** under names it chooses (`Photo 2026-12-21
  143205.jpg`) and, when the send is over, opens the photo (several: their folder, with them selected).
- **Settings › Photos** in the Windows app: *Let paired iPhones send photos to this PC* (on by default), *When photos
  arrive*: open them, show them in their folder, or only save them (a notification says where; a click opens the
  folder), and the folder (*Change folder…*, *Open folder*). Activity says how many photos arrived and where.
- Up to 50 photos at a time, up to 64 MB each; JPEG, PNG, HEIC, GIF and WebP, recognized by their content.
- A lost connection doesn't lose the send: the photo on its way goes again once the connection is back, and *Try again*
  sends what didn't arrive.
- Console host: `--photos-dir <dir>` and `--no-photos`.

### Security

- Only HTTPS sessions of devices paired over HTTPS on allowed networks can send photos, and the owner's switch on the PC
  can turn them off at once. The PC keeps a photo only when its own bytes are an image, names it itself, gives it the
  extension of its format, never overwrites a file, and never writes anything partial. Names never leave the iPhone,
  and nothing about a photo is logged beyond counts and sizes. Details:
  [security.md](security.md#m23-photos-from-the-iphone-to-the-pc).
- The phone may now send binary messages, but only the parts of a photo the PC accepted; any other still ends the
  session, as before.

### Not verified yet

- The owner's first test (2026-12-21, Home Screen app): one photo opened, several opened selected in their folder, and
  dragging from the Photos app works; the photo's window comes to the front, except after Win+D, when it only flashes
  on the taskbar (kept that way). The PC gets JPEG (iOS converts HEIC). Not tried yet: drag and drop in Safari,
  Live Photos, location data. The checklist is in
  [photos.md](photos.md#what-is-not-verified-yet-the-owners-iphone).

### Changed

- The Transfer panel has three tabs: From PC, To PC and Photos. The dock's Transfer button is now called "Transfer" for
  VoiceOver too (it was "Transfer text").

## 0.1.0-alpha.5: Screen Preview, Live video, tap to click (release candidate, 2026-11-24)

The first release with Screen Preview: the PC's screen on the iPhone or iPad, as pictures or live video, and clicking
on it. Off until the owner turns it on, on the PC. Design and measurements: [screen-preview.md](screen-preview.md);
the milestone: [M2.2 report](reports/m2.2-report.md).

### New

- **Screen Preview** (the monitor button on the phone; turned on in the Windows app's Settings › Screen Preview):
  - **Pictures:** a sharp picture on request (JPEG 90, native resolution up to 4K), or **Auto Refresh** at 1, 2 or 4
    a second (lighter pictures, ≤ 1920 px), which waits for each picture to show and slows down by itself.
  - **Live video:** H.264, 720p or 1080p, up to 30 frames a second, at constant quality (every frame equally sharp;
    the frame rate gives way on a slow link, never the sharpness). Windows' own encoder on the PC, WebCodecs on the
    phone; no new port, service or dependency.
  - **Clicking on the picture:** tap = click, double-tap = double-click, press and hold = move the pointer only; one
    finger pans and two zoom. The PC checks every click against the picture it was made on and refuses rather than
    click on something that changed. **View only** (the eye button) turns taps off; then a double tap zooms.
  - **The touchpad beside the picture**, the app's own, independent of the picture's zoom.
  - **Save/Share** a full-quality screenshot to Photos or Files; a display selector when the PC has several.
- **Visible on the PC:** while a phone views the screen, the Overview, Settings, the notification area and Activity say
  so; unticking Screen Preview stops pictures and Live at once.

### Security

- Only HTTPS sessions of devices paired over HTTPS on allowed networks get Screen Preview, and every picture, Live start
  and click also needs the owner's switch on the PC (off by default) and an open preview. Never while the PC is locked
  or on a secure desktop. Pictures and frames are never stored, cached or logged. Details:
  [security.md](security.md#m21-and-m22-screen-preview-live-video-and-tapping-to-click).

### Fixed in the final audit

- Live: the phone's acknowledgements could wait behind a slow statistics send on the PC (the receive loop, which also
  applies the touchpad and keyboard, held up on a congested link).
- Live: after a "busy" answer, starting Live again with the same settings started nothing ("Starting Live…" for good);
  and a new session that replaced another (a reconnect) could hear "busy" for a few seconds while the old stream let go.
- Live: after a decoder error, the phone now acknowledges what the failed decoder swallowed, so the PC sends the key
  frame at once instead of after its 3 s timeout.
- Live: a frame larger than the phone accepts is never sent (it would have ended the connection).
- Earlier in M2.2, found on the owner's iPad: Live stuck on "Starting Live…" at 720p (a decoder holding its frame);
  the picture growing blocky over seconds (the encoder's bit-rate control; now constant quality).

### Changed

- **The setup never looks stuck while it works.** Every wait shows a turning ring and says beside the button what it
  waits for: checking the token, getting the certificate (and its step under way), starting, the address and Windows
  Firewall on Getting ready, the iPhone's request and its connection. Nothing turns when the owner has to act.
- **Extracting:** the tester checklist, the ZIP's README and the docs say to type the full path in Explorer's
  Extract All box, which doesn't expand `%LOCALAPPDATA%`; the checklist mentions Defender's first-start check.
- **Interact mode** (an earlier, unreleased test build: point, then Click) was replaced by tapping the picture.

### Verified on real devices (the owner's iPhone and iPad, 2026-11-22 to 11-24)

Screenshots and Auto Refresh; Live at 720p and 1080p, steady sharpness over minutes; tap to click and double-click;
View only, pinch and pan; the touchpad in the preview; saving screenshots to Photos; pairing, HTTPS and remote control
as before.

### Not verified yet

- On a second PC, or on a PC with a weaker processor (Live's frame rate there).
- Several displays, a rotated (portrait) display, scaling other than the developer's; Windows "N" editions.
- Live over a weak or lossy Wi-Fi; locking the PC, losing Wi-Fi and the switch during Live on a real device.
- Hardware H.264 encoding (off: it failed on the developer's PC; see screen-preview.md §18).

### Requirements

- **Live video:** iOS/iPadOS 16.4 or later (WebCodecs H.264); Windows with Media Foundation's H.264 encoder (every
  edition except "N" without the Media Feature Pack); the PC's display on for full frame rate (with it off, about 8
  frames a second through GDI).

### Known limitations

- Live uses the CPU: almost nothing for a still desktop, about a core at 1080p (half at 720p) for full-screen video.
- One display at a time in Live. Bandwidth follows the content (a big change is one big frame).
- A change inside the same window between the picture and a tap can't be detected (the window check sees windows,
  not their contents); live frames keep that window to about the network delay.
- TCP: a lost packet on lossy Wi-Fi briefly delays what follows it, input included.

## 0.1.0-alpha.4: two ways to connect, simpler Settings (release candidate, 2026-11-14)

### Verified after release: a clean install (the developer's PC and iPhone, 2026-11-16)

After removing every earlier installation, its data, startup entry, shortcut and firewall rules (and, on the iPhone,
the Home Screen app, Companion's website data and the old certificate profile), the published alpha.4 ZIP was
downloaded from the private GitHub release and set up like a new user's: the SHA-256 matched; Trusted HTTPS with a new
dynv6 token and a new `pc-…` name in an existing account; the first real Let's Encrypt certificate on a fresh install
(about 20 seconds); Windows Firewall's question (Public pre-ticked; no administrator prompt); Safari without a warning;
the Home Screen app; pairing by the in-app scanner with approval on the PC; the touchpad and the features.
Seen on the way: Microsoft Defender checks the new, unsigned program in the cloud on its first start (up to 10 s); with
the ZIP unblocked, SmartScreen didn't ask.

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
