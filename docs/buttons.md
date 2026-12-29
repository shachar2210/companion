# Buttons, Now Playing, power and the presentation remote (M2.5, M2.6)

Four ways to do more on the PC from the iPhone, all in **Actions** on the phone: **Buttons** (the owner's own, made on the
PC), **Media** (what plays on the PC, with its artwork, controls and the PC's volume; since M2.6 also on the iPhone's Lock
Screen and in the Dynamic Island), and **PC** (the presentation remote, then lock, screen off, sleep or hibernate, restart
and shut down). Plus installing Companion properly on the PC and an opt-in check for new versions (at the end).

## How the owner uses them

### Buttons

- **Made on the PC only.** Companion › **Buttons**: *Add a button* (or *Add some examples* the first time). Each one:
  - **What it does:** open an app or a file (a program, a shortcut from the Start menu, a document), open a folder, open
    a website (http or https, in the default browser), type a saved text into the app in front (like Type it), or press
    keys (up to four shortcuts one after another, e.g. Win+Alt+K).
  - **Name, icon and color:** the name follows what it does until the owner types one; the icon is one of 48 line icons
    drawn for Companion (`src/shared/buttons/icons-v1.json`, the same file the iPhone draws from), or an app's own icon
    (an app button starts with it); nine colors.
  - Click a tile on the page to change it, move it left or right, or remove it (asked first). Up to 24.
- **On the iPhone:** Actions › **Buttons**: cards three to a row, each with its icon in white on a chip of its color (or
  the app's own icon) and its name, like the PC page's cards. A tap
  presses it on the PC; the tile shows a turning ring, then a tick, or a mark and a line saying why not (the app isn't there
  any more, an administrator app is in front, …). Scrolling the grid never presses anything (a tap, not a touch-down).
- **No buttons yet:** the page says where to make them.

### Now Playing

- Actions › **Media** on the iPhone shows what plays on the PC: the session Windows itself shows in its volume flyout
  (Spotify, YouTube or Netflix in a browser, Windows' Media Player, most players), with its **title, artist, album and
  artwork**, its **timeline** (drag to jump), **previous, play/pause and next**, and the PC's own **volume** with **mute**.
- The phone asks only while that page is open, about once a second (and less often for the Lock Screen controls, below); the
  timeline plays forward on the phone between answers, and a tap shows at once (the PC's next answer confirms it).
- With nothing playing, or Now Playing turned off on the PC, the page says so and keeps the media keys (play/pause, next,
  previous, volume, mute), which work through the keyboard as before.
- **On the PC:** Settings › **Now Playing** › *Show what plays on this PC on paired iPhones, and let them change its volume*
  (on by default).

### Lock Screen controls (M2.6)

What plays on the PC, in the iPhone's own player: on the Lock Screen, in Control Center and in the Dynamic Island, with its
title, artist and artwork, play/pause, previous, next and the timeline. The PC's music can be paused or skipped without
opening Companion.

- **Turning them on:** the switch *Lock Screen controls* under the card in Actions › **Media**. Off at first, and kept on that
  phone. On the PC nothing has to be set, as long as Now Playing is on.
- **They come up** once the Media page is open and the PC plays something, or right when the switch is turned on (or *Show
  again* is tapped) for whatever the PC has then, paused or not. Opening Companion only for the touchpad never stops music on
  the phone. iOS shows them as soon as Companion isn't in front, never while it is.
- **They take the iPhone's sound.** iOS has one player, for the app that plays sound. Turning them on stops music or a podcast
  on the phone; starting something on the phone takes the player over, while the PC plays on. A call pauses them: iOS should
  bring them back after it, and *Show again* does otherwise.
- **They end by themselves,** because they cost some battery: after 30 minutes paused, 5 minutes with nothing playing or 2
  minutes without the PC. The switch ends them at once; so does swiping Companion away, or another device taking over.
- **Meanwhile the phone stays connected** in the background, only for this: held buttons are released, Live stops, Screen
  Preview closes, and what the PC sends waits and is announced by a notification, as when Companion is closed.
- **Only iOS's own buttons.** Its volume slider there is the iPhone's; the PC's volume stays in Companion.

### Power

- Actions › **PC** on the iPhone: **Lock**, **Screen off**, **Sleep** or **Hibernate** (whichever this PC can do on
  request), **Restart** and **Shut down**.
  - Lock and Screen off happen at once. The next touchpad move or key, from the iPhone or the PC, brings the screen back.
  - **Screen off on a PC with modern standby** (most new laptops, like the owner's) is a black screen over every display,
    without a pointer: there a display turned off for real puts the whole PC into standby within seconds, and Windows then
    pauses every app, Companion with it, so nothing from the phone could wake it (the owner's laptop, 2026-12-27). Black,
    the PC stays awake; its own power settings still turn the display off later. A locked PC, and every PC with classic
    sleep, turn the display off for real.
  - Sleep, Hibernate, Restart and Shut down **ask first** on the phone.
  - Restart and Shut down **count down 30 seconds** on the PC (Windows' own countdown); the phone shows *Shutting down in
    27s* with **Cancel**, and the PC's Overview shows a red card with *Cancel the shutdown* (and a notification). Apps with
    unsaved work may still ask before Windows closes them: nothing is forced.
- **Sleep vs Hibernate:** a PC with *modern standby* (most new laptops, like the developer's) can't be put to sleep by an
  app, so it offers Hibernate instead; one with classic sleep (S3) offers Sleep. Either way the phone disconnects until the
  PC is woken on the PC itself.
- **On the PC:** Settings › **Power** › *Let paired iPhones lock, sleep, restart or shut down this PC* (on by default: a
  paired phone can already press the keys that do it).

### The presentation remote

- Actions › PC › **Presentation remote** opens a full-screen remote over the app:
  - a big **Next** and a **Back** (Page Down and Page Up, the keys a presentation clicker sends: PowerPoint, Google Slides,
    PDF viewers and most others follow them);
  - **Start** (F5), **From here** (Shift+F5), **Black** (B) and **End** (Esc);
  - a **timer**: tap it for Start, Pause, Reset and the talk's length (none, 5 to 60 minutes). With a length it counts down,
    turns amber for the last two minutes (a short talk: its last fifth, at least a minute), and red with +0:12 when over.
- The iPhone's screen stays on while the remote is open. On its side, Back and Next sit side by side.
- Keys go through the keyboard, so an app running as administrator refuses them as it refuses typing: the remote says so.

## The design

### Who may do what

- **Features:** `buttons`, `media` and `power`, granted like `keyboard`: TLS only, a device paired over TLS, an approved
  network; each only by a host that has it (a button board, a media source, power control).
- **Buttons are the plan's tier 2** ([m1-plan.md §6.2](reports/m1-plan.md)): entries made on the PC, referenced by id. The
  phone sends `buttons.run {id, req}`; it never sends a path, address, text or keys for a button, and never learns them:
  `buttons.state` carries only the label, kind, color, an icon's id from the shared set or the shell's icon (a PNG), and
  for keys the shortcut as Windows writes it. Text a button types is never sent to the phone. The phone draws only icons
  from its own copy of the set: an id it doesn't have is refused, and no outline or markup comes from the PC.
- **The owner's switches** (`desktop.json` `nowPlaying` and `power`, on when absent) are read for every request; no message
  changes them. Off: Now Playing answers `disabled` and reads nothing; power answers `disabled` and does nothing.

### Buttons

- **Kept** encrypted with DPAPI for the Windows user (`%LOCALAPPDATA%\Companion\buttons.dpapi`): a text button may hold
  something personal. Every button is checked against the rules when the owner saves it **and** again when the file is read
  (`ButtonRules`, `ButtonSetFormat`): a full path, an http or https address with a host and no user name, typed text without
  control characters (line breaks and tabs are fine), 1 to 4 chords. A damaged or edited file gives fewer buttons, never one
  the phone could reach otherwise.
- **Pressing:** keys go on the receive loop like `action.run` (one atomic batch, in order with the touchpad); text is typed
  in 64-unit chunks on a task of its own, one text button at a time (`busy`); apps, files, folders and sites open through
  the shell on an STA thread of their own, after checking the path still exists (`missing`). Every press gets one answer.
- **Icons:** the shell's own (`IShellItemImageFactory`, icon only, never a thumbnail of a document), 96 px PNG (64 when
  larger than 12 KB), cached per path and modification time, made on a worker.
- **The console host** reads buttons from `--buttons <file>` (the same format, in plain JSON) for the dry run and the
  browser check.

### Now Playing

- **Windows' media session manager** (`Windows.Media.Control`), called through vtables with slot numbers and interface ids
  read from Windows' own metadata (`C:\Windows\System32\WinMetadata`), like Live's COM: no projection assembly (the Windows
  SDK projection would add about 25 MB), nothing kept alive by the GC, one MTA thread of its own. Async operations are waited
  for by their `IAsyncInfo` status, at most 3 seconds.
- **Artwork** is read only when the track changes (and again after a few seconds while it has none: apps add theirs a moment
  later), made a JPEG of at most 300 px, and sent once per session (`media.art`) before the state that names it.
- **The volume** is the default output's (`IAudioEndpointVolume`), 0 to 100 and mute. A slider sends at most every 100 ms
  and always its last value; the PC works only the latest volume and coalesces reads, so a finger on the slider never piles
  up work.
- **Nothing runs on its own:** every read answers the phone's `media.get`, sent only while the Media page is open or the Lock
  Screen controls run.
- **Privacy:** titles, artists and albums never reach a log (`ToString` hides them). They go only to the session in control.

### Lock Screen controls (M2.6)

Live Activities are for native apps, and iOS gives its player to a web app only while that app plays sound, which is also the
only thing that keeps it running in the background. So while the controls are up, the phone plays two sounds nobody hears and
describes the PC's track with the Media Session API (`src/web/src/lockScreen.ts`). The rules below come from WebKit's source
(`MediaElementSession.cpp`, `HTMLMediaElement.cpp`, `MediaSession.cpp`; branches safari-7625 and safari-7626).

- **Two sounds,** because the player's play or pause button follows a sound, never what the page says. The *keeper* plays the
  whole time and keeps Companion running; the *face* plays while the PC plays and is paused while it is paused. iOS shows the
  sound a tap touched last, so the face always comes after the keeper.
- **The sound** is made in the page: ten seconds of a 24 Hz tone at −63 dB that loop without a seam. Never muted and never at
  volume 0: neither would count as playing.
- **A tap first.** iOS lets a page start sound only from a tap. The first tap anywhere in Companion loads both sounds, which
  plays nothing and stops nothing, and lets them start later without one, when the PC starts to play.
- **By how things are, not by events:** one function (`sync`) looks at the sounds, the connection and the PC's last answer
  and puts the player right, on every change and every 5 seconds. A late or missed event can't leave it wrong.
- **A call or another app** (`navigator.audioSession.state` is `interrupted`): the sounds are left alone, because iOS starts
  them again itself, but not once the page touched them. In the background the session ends 5 seconds later, before iOS stops
  the page. **Headphones that go away** pause the sounds without that state: they go on after 0.3 s.
- **`playbackState` is never set in Safari:** WebKit would then press *pause* on the PC when a call comes in.
- **Taps** show at once, and the PC has 2.5 s to follow. *Play* and *pause* go to the PC only when they change something, never
  as a toggle: an earphone taken out sends *pause* too. The timeline sends a position at most every 250 ms (over 12 messages a
  second the PC would close the session). A tap while the PC is out of reach does nothing, now or later.
- **The PC is asked** every 2.5 s while it plays, every 5 s while it is paused, and every second for 5 s after a tap.
- **`file.hold`** tells the PC to keep new files while Companion is connected in the background, where nobody would see them
  arrive ([send-to-iphone.md](send-to-iphone.md#notifications-step-by-step)).
- **Settings › Developer** on the phone lists what the controls did (times and events, never titles): how iOS treats them
  can't be seen from the PC.
- **Phones and tablets only.** In a browser on the PC itself, Windows would take the silent sound for something the PC plays.

### Power

- **Lock:** `LockWorkStation`.
- **Screen off:** with modern standby (`GetPwrCapabilities`' AoAc) and the user's desktop in front, `BlackScreen`: one
  borderless, topmost, never-activated black window per display, no pointer over it, a click eaten; it ends at the first
  input after 0.6 s (Windows' last-input tick, which the phone's injected input moves too), when the displays change, or
  after 12 hours. Otherwise `SC_MONITORPOWER` sent once to a hidden window of Companion's own. The first version posted it
  to every top-level window (`HWND_BROADCAST`): apps that handled their copy late turned the screen off again each time
  the phone woke it (eleven times in eleven seconds in Windows' log on the owner's laptop), and on modern standby the PC
  went into standby 0.2 to 5 seconds after the screen went off, even with power requests held (measured there with the
  owner's permission: a test program was paused 17 s and the PC woke on its own after 26 s).
- **Sleep / Hibernate:** `SetSuspendState`, offered from `GetPwrCapabilities`: Sleep only with S1–S3, else Hibernate when it
  is on. The answer is sent after the call returns (a PC that slept answers nothing: the phone's connection simply ends).
- **Restart / Shut down:** `InitiateShutdown` with a 30-second grace period and *planned* as the reason, never forced;
  `AbortSystemShutdown` cancels it. Only a countdown Companion started is ever cancelled, and only one at a time (a second one
  replaces the first). The host clears its record a few seconds after the countdown, whatever happened.
- **Words:** Activity says who asked for what, e.g. *Power: “iPhone” asked to shut down this PC: Windows shuts it down in 30
  seconds. Cancel on the Overview to stop it.*

### The presentation remote

- Phone only: keys through the keyboard controller (`action.run`), so answers and refusals work as everywhere else. The timer
  is the phone's own (`presentation.ts`): nothing about it is sent. iOS web apps can't vibrate, so the timer warns by color.
- The Screen Wake Lock keeps the iPhone's screen on while the remote is open (asked again when the app comes back).

## Messages

Protocol v1, fixtures first (`buttons`, `media`, `power` sections of
[protocol-v1.json](../src/shared/protocol/fixtures/protocol-v1.json)); [protocol.md](protocol.md#buttons-now-playing-and-power-m25)
has the full shapes.

| Message | Direction | What |
|---|---|---|
| `buttons.state {buttons}` | PC → phone | The owner's buttons, after session.ready and on every change |
| `buttons.run {id, req}` | phone → PC | Press one; answered `buttons.result {req, id, ok, error?}` |
| `media.get` | phone → PC | What plays, please (while the Media page is open or the Lock Screen controls run) |
| `media.control {action, positionMs?}` | phone → PC | play, pause, toggle, next, previous, seek |
| `media.volume {level?, muted?}` | phone → PC | The PC's volume, its mute, or both |
| `media.state {session, volume, error?}` | PC → phone | The answer to each of the three |
| `media.art {id, mime, data}` | PC → phone | Artwork, once per session |
| `power.state {enabled, actions, pending?}` | PC → phone | What this PC offers, and a countdown |
| `power.run {action}`, `power.cancel` | phone → PC | Answered `power.result {action, ok, error?}` |

Budgets of their own: buttons 20 burst, 5/s; media 30, 12/s; power 6, 1/s (exceeding one closes the session, as for every
reliable budget).

## Limits

- 24 buttons; a label of 32 characters; one of 48 icons (or an app's own); a text of 2,000 characters; up to 4 shortcuts.
- An app a button opens comes to the front like a photo does: by itself, except after Win+D (it then flashes on the
  taskbar), as the owner chose to keep it (2026-12-22).
- Now Playing shows the session Windows shows; an app that doesn't tell Windows (some players) shows nothing, but the media
  keys still reach it.
- Sleep isn't possible on request on a PC with modern standby only: Hibernate is offered there.
- **Lock Screen controls:** one player at a time on the phone, so they and the phone's own music exclude each other. The title of
  what plays shows on the locked phone, and whoever holds it can pause and skip, as with any music app. Headphones that
  switch by themselves (AirPods) may leave the PC for the iPhone, because the iPhone plays a sound: in the iPhone's Settings,
  the AirPods' *Connect to This iPhone* › *When Last Connected to This iPhone* stops that. How long iOS keeps a web app
  running this way is iOS's decision.

## Installing and updates (M2.5)

- **Install:** a Companion.exe started from a downloaded folder (not a test copy) offers on the Overview: *Install Companion
  on this PC* (also in Settings › Advanced). It copies its whole folder to `%LOCALAPPDATA%\Programs\Companion` (no
  administrator), adds a Start menu entry and an entry in Windows' Settings › Apps, moves Start with Windows and Explorer's
  Send to over when they started another copy, then starts the installed copy and quits. Settings, pairings and
  certificates stay in `%LOCALAPPDATA%\Companion`.
- **Right after:** the installed copy's window opens (in front: the copy the owner clicked passes Windows' right to come
  to the front on, `AllowSetForegroundWindow`), its Overview headed by *Companion … is installed*: open it from the Start
  menu from now on, Settings › Apps uninstalls it, the folder it came from can go; *OK* puts the card away. The owner,
  2026-12-27: after installing, only a notification said Companion was running (`--installed` tells the new copy).
- **An older installation** is replaced whole and only once the new copy is complete (`Companion.new`, then a swap); a
  folder without Companion's marker is never touched; a running installation can't be replaced (it says so).
- **Updating:** start the newer Companion.exe while the older one runs: the older one hears of it (its version and where it
  runs, over the same per-user pipe as Send to) and offers *Update to Companion …* on its Overview. *Update now* quits it;
  the newer one installs itself once it has gone and starts installed, with the same card.
- **Uninstall:** Windows' Settings › Apps › Companion › Uninstall (or Settings › Advanced › Uninstall…) asks the running copy
  to quit, asks the owner (with *Also remove my settings, pairings and certificates*), removes the entries, Start with
  Windows and Send to when they start it, and deletes the install folder (only one with the marker) a moment after it exits.
- **The update check (off by default):** Settings › General › *Tell me when a new version of Companion is out*. Then a minute
  after start and once a day Companion asks GitHub's public releases list of this project, sending only *Companion/version*
  as its user agent, and shows *Companion … is out* with *See what's new* (the release page) on the Overview. It never
  downloads or installs anything by itself; only this project's own release pages are ever offered.

## Tried on the owner's iPhone and PC

First built and checked by machine only (unit tests, the session tests over WSS with stand-ins, the browser check with the
dry run, the desktop window's tests and snapshots). On this PC, read only and printing yes or no, the opt-in
`RealMediaTests` read Windows' media session and volume, and found hibernate offered and sleep not (modern standby).

The owner, 2026-12-27, with the alpha.8 candidate (first look):

- **Screen off:** the iPhone's touchpad couldn't bring the screen back. Windows' log showed why (see *Power* in the design):
  fixed the same day with the black screen on modern standby and a single request elsewhere. With the owner's permission,
  the black screen was checked on their laptop: it covered the whole screen, stayed without input, and was gone 0.1 s after
  a one-pixel nudge. The owner's second look the same day: it works from the iPhone.
- **Install:** `Programs\Companion` held a Companion 0.1.0-alpha.4 the owner had unzipped there in November, and Install
  could only say the folder wasn't a Companion installation. Now a folder holding nothing but unzipped Companion releases
  is moved aside whole (not at all while one runs from it) and sent to the Recycle Bin, and the Install card says so first;
  anything else there is still never touched, with words that say what to do. The owner's second look: installed.
- **Notifications** (from alpha.7): see `docs/send-to-iphone.md` (changed again after the second look; to try again).
- **The PC window** (second look): Settings › Advanced's buttons touched when they wrapped; fixed with the rest of a layout
  review of every page (`docs/release-notes.md`).

The third look the same day, with the rebuilt candidate: notifications arrive (the test, and a photo sent with Companion
swiped away on the iPhone), and the window fits. One wish: after the install, only a notification said Companion was
running. Now starting Companion yourself always opens its window, and an install or update confirms itself on the
Overview (see *Installing and updates*).

The fourth look, on `6d40c18` (published as alpha.8): the window opens at start, comes back in front after *Install*
with the card, opens from the Start menu, and comes to the front when Companion is opened again while it runs.

**Lock Screen controls (M2.6):** the owner, 2026-12-29, with the first alpha.10 build (`25deab2`): "looks like it works
well", then "all working". Not reported point by point, so ten minutes locked, a call and headphones aren't confirmed one by one.

**Updating** (the same day): starting alpha.10 while alpha.9 ran brought no *Update now*. The running copy compared its version
with its build name, `0.1.0-alpha.9 (1beeb40)`, so nothing ever counted as newer, the online check included. Fixed; every
version up to alpha.9 has it, so those are quit first and the new copy's *Install* replaces them. Found with it: a copy started
by another one worked in that one's folder, which Windows then lets nobody move or delete; each now works in its own.

## What to try (the owner)

1. **Buttons:** on the PC, *Add some examples*, then make an app button (choose Spotify or another app from the Start
   menu), a website and a text. On the iPhone, Actions › Buttons: press each. Does the app open, and come to the front? Is
   the text typed where the cursor is?
2. **Now Playing:** play something in Spotify or on YouTube in a browser. Actions › Media: title, artist, artwork? Play,
   pause, next, a jump on the timeline, the volume slider and mute?
3. **Power:** Lock (unlock on the PC). Screen off: does the screen come back when you move the iPhone's touchpad, or did
   the PC go to sleep? Shut down, then Cancel on the iPhone; again, then *Cancel the shutdown* on the PC's Overview.
   Hibernate (wake the PC with its power button; the iPhone reconnects).
4. **Presentation:** a PowerPoint (or Google Slides) deck: Start, Next and Back, Black, End; a 5-minute timer turning amber
   and red; does the iPhone's screen stay on?
5. **Install:** quit Companion, start the new one from its folder: its window opens. *Install* on the Overview: does the
   installed copy's window come to the front with *Companion … is installed*? Start menu entry; Settings › Apps shows
   Companion; Start with Windows still on (now for the installed copy).
   **Opening:** quit, then open Companion from the Start menu: the window opens. Open it from the Start menu again while
   it runs: does its window come to the front? After a restart of the PC (Start with Windows): only the icon, no window.
6. **Update check:** turn it on in Settings › General (nothing shows while there's no newer release).
7. **Lock Screen controls (M2.6):** play something on the PC, open Actions › Media on the iPhone and turn on *Lock Screen
   controls*.
   - Go to the Home Screen: is the track in the Dynamic Island? In Control Center, and on the Lock Screen, with its artwork?
   - Pause, play, next, previous and the timeline there: does the PC follow, and does the button show the right state? Pause on
     the PC itself: does the iPhone's button follow?
   - Leave the iPhone locked for ten minutes with the PC playing, then skip a track: does it still work?
   - A call (or Siri) in between; headphones taken out; music started on the iPhone, then *Show again* in Companion.
   - If something goes wrong: Settings › Developer › *Lock Screen controls: last events* says what the iPhone did.
