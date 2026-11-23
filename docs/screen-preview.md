# Screen Preview (M2.1)

See what the PC shows from the iPhone, without walking to it. A **picture**, refreshed on a tap or about once a second:
not a video stream, not a remote desktop. The touchpad stays the main way to use Companion: Screen Preview is one tap
away in the status bar, and it has the same touchpad under (or beside) the picture, so the owner can watch the PC and
move its pointer at once. **Save/Share** puts the PC's picture itself on the iPhone.

Status: the first version passed the owner's first iPhone test after one layout fix (2026-11-22: the desktop visible,
pinch and pan, Auto Refresh about once a second, the PC's viewing indicator; [§11](#11-found-on-the-real-iphone)). The
polish (picture quality, Save/Share, the touchpad in the preview) is checked by machine and **not yet on the iPhone**:
see [§9](#9-what-still-needs-a-real-iphone).

## 1. In one paragraph

The owner turns on **Settings › Screen Preview** in Companion on the PC (off by default). On the iPhone, the monitor
button in the status bar opens the preview: the phone sends `screen.open`, the PC answers whether it is allowed and
lists its displays, and the phone asks for one picture (`screen.capture`). The PC copies the display with GDI on a
worker thread, compresses it to JPEG in memory, and sends a small JSON header (`screen.frame`) followed by the JPEG in
binary WebSocket messages of at most 32 KB, on the same authenticated, encrypted socket as the touchpad. The phone joins
the parts into a `blob:` URL and shows it, with pinch to zoom, pan and double tap. While the preview is open, the PC
shows that this phone is viewing its screen.

## 2. Where the code is

| Part | File | What it does |
|---|---|---|
| Wire contract | `src/shared/protocol/fixtures/protocol-v1.json` (`screen`, `budgets.screen`, `clientMessageTypes`) | Limits, codes, valid and invalid examples, checked from C# and TypeScript |
| Types and the owner's switch | `src/host/Companion.Core/Screen/ScreenCapture.cs` | `IScreenCapture`, `ScreenCaptureLimits`, `ScreenCaptureResult`, `ScreenAccess` (the switch), `ScreenProtocol` (limits, error codes) |
| Messages and gating | `Companion.Core/Protocol/*` | `ScreenOpenMessage`, `ScreenCaptureMessage`, `ScreenCloseMessage`; `screen.state`, `screen.frame`, `screen.refused`; `Feature.Screen`; `MessageBudget.Screen` |
| Windows capture | `src/host/Companion.Windows/Screen/Win32ScreenCapture.cs`, `ScreenEncoder.cs` | Displays, GDI copy, pointer, lock detection, JPEG |
| Picture quality | `ScreenCaptureLimits.Preview` / `.Full` (`Companion.Core/Screen/ScreenCapture.cs`); `ScreenQualityBenchmark` (opt-in) | Auto Refresh's light pictures and the owner's full ones; the measurements behind them |
| Dry-run pictures | `src/host/Companion.Host/DryRunScreenCapture.cs` | A numbered test pattern of two pretend displays (never the real screen) |
| Per-session logic | `src/host/Companion.Host/ScreenPreview.cs` | `ScreenPreviewService` (one per host: switch, one capture at a time, who is viewing) and `ScreenPreviewSession` (one per connection: open, capture, close, stop) |
| Socket | `src/host/Companion.Host/ControlConnection.cs` | Routes the three messages; sends binary parts (`IScreenChannel`); stops the preview on every end path |
| Host wiring | `CompanionServer.cs`, `CompanionServerOptions.cs`, `HostRuntime.cs` | Feature only with a screen source; `HostStatus.ScreenViewer`; notices; CSP `img-src blob:` |
| Desktop | `Companion.Desktop/SettingsPages.cs`, `Presenters.cs`, `TrayPresenter.cs`, `TrayApplication.cs`, `DesktopSettings.cs` | The switch (saved in `desktop.json` as `screenPreview`), the Overview row, the tray line, Activity |
| Phone state | `src/web/src/screenPreview.ts` | `ScreenPreviewClient`: one request at a time, quality per request, Auto Refresh, assembling parts, blob URLs, what Save/Share exports (`shareable`, `prepareShare`) |
| Save/Share | `src/web/src/screenShare.ts` | The picture as a named JPEG `File` for the share sheet; the download fallback; honest outcomes |
| Phone zoom math | `src/web/src/screenView.ts` | Fit, pinch, pan, double tap, rotation (pure functions) |
| Phone UI | `src/web/src/components/ScreenPreview.tsx`, `StatusBar.tsx`, `App.tsx`, `styles.css` | The overlay, the status bar button, the touchpad beside the picture (the app's own `Touchpad`), background handling |

## 3. How the PC captures its screen

`Win32ScreenCapture` uses **GDI** (`BitBlt`, or `StretchBlt` with `HALFTONE` when the display is larger than the
limits) from the screen's device context into a 32-bit DIB section, then **GDI+** (System.Drawing) to compress that to
JPEG in a `MemoryStream`.

- **Why GDI:** at one still picture a second it is the simplest reliable way, works with .NET 10 and WinForms as they
  are, and needs no new package (System.Drawing is part of the Windows desktop runtime `Companion.exe` already ships).
  Windows.Graphics.Capture and DXGI Desktop Duplication are built for video (Direct3D, WinRT projections; WGC draws a
  yellow border on Windows 10) and would add native plumbing this feature doesn't need. If Screen Preview ever
  becomes a stream, Desktop Duplication is the step up.
- **DPI:** each capture switches its thread to per-monitor DPI awareness (`SetThreadDpiAwarenessContext`) and back, so
  display sizes and the copy are in physical pixels whatever the scaling, in `Companion.exe` and the console host alike.
- **Two qualities** (the phone says which with each request, [§7](#7-picture-quality-and-performance)):
  - **preview**, for Auto Refresh: the long side at most 1920 pixels, JPEG 80;
  - **full**, for a picture the owner asked for (the first one, Refresh, another display, Save/Share): native resolution
    up to 3840 pixels (4K), JPEG 90.

  Larger displays are scaled down *while copying*, so a copy larger than the picture never exists in memory. A picture
  over 4 MiB is refused (`too_large`), never sent; a full one that big is made once more at the preview settings.
- **Displays:** listed with `EnumDisplayMonitors`, primary first, then left to right; the phone asks by index, and a
  display that disappeared falls back to the primary one (the answer says which was captured).
- **Pointer:** drawn into the picture at its own size (`GetCursorInfo`, `DrawIconEx`), so the phone shows where it is.
- **Windows' boundaries:** before and after copying, the capture checks that the input desktop is the user's own
  (`OpenInputDesktop`, name `Default`). A locked PC, the sign-in screen and UAC's secure desktop are reported as
  `locked`; nothing tries to see them. Content an app protects from capture (DRM video) stays black, as Windows draws it
  for every capture.
- **Memory only:** the JPEG is a byte array that lives until its last part is sent. It is never written to disk, logged
  or kept; the host logs nothing about a picture except, through notices, that a device started or stopped viewing.

## 4. How a picture travels to the iPhone

```
phone                                   PC
screen.open                    ──▶      (viewing starts, if allowed)
                               ◀──      screen.state {enabled, displays}
screen.capture {id: 1, display: 0, quality: "full"} ──▶  worker: capture + JPEG
                               ◀──      screen.frame {id: 1, width, height, bytes, parts: 8, …}
                               ◀──      binary part 1 … binary part 8   (pongs and answers may come in between)
screen.capture {id: 2, …}      ──▶      …
screen.close                   ──▶      (viewing ends; a picture on its way is stopped)
```

**Why binary messages on the existing WebSocket, not an HTTPS endpoint:**

- **Security for free:** the socket is already authenticated (paired device credential), encrypted (WSS), limited to
  approved networks and same-subnet peers, Origin-checked and feature-gated. An HTTPS endpoint would need its own
  authorization (a session-bound ticket in a URL or header) and would repeat each of those checks: a second door to keep
  locked.
- **Nothing outlives the session:** a picture can only go to the session that asked for it, and every end path (close,
  Wi-Fi loss, replacement, revocation, the network gate, shutdown) stops it with the session. No URL can leak, be cached
  by the service worker or the browser, or be fetched again.
- **No Base64:** binary parts carry the JPEG as it is; only the small header is JSON.
- **The trade-off:** one socket carries both the picture and the touchpad's answers. Each part is one WebSocket message
  of at most 32 KB and the send lock is taken per message, so a pong or an input acknowledgement waits behind at most
  one part (about 30 ms on a slow 10 Mbit/s Wi-Fi), never a whole picture. Touchpad input from the phone travels the
  other way and isn't held up at all. Captures never run on the receive loop. The browser check measured nothing
  reaching the PC from the preview's touches and kept every other check passing alongside it.

**Order and stale answers:** each request carries the phone's own `id`. The phone accepts a `screen.frame` only for the
id it is waiting for; parts of anything else (a picture it gave up on after 15 s, or one still arriving when the
preview closed) are counted off by the header's `parts` and dropped. A `screen.refused` with the frame's id ends it
early. The PC sends binary only after a header, never otherwise, and still closes the session if a phone sends binary.

## 5. Who may see the screen

Three locks, all on the PC:

1. **The feature** (`screen`), granted exactly like `keyboard` and `clipboard`: HTTPS, a device paired over HTTPS, a
   connection from this PC or an approved network (`FeaturePolicy`), and only by a host with a screen source. The
   development transport (HTTP) never gets it, even with the switch on; a request without it closes the session (4009).
2. **The owner's switch**, `Settings › Screen Preview › Let paired iPhones see this PC's screen`, off by default and
   saved in `desktop.json`. It is a `ScreenAccess` object the desktop app owns; **no message can change it**. Turning it
   off takes effect at once: open previews hear `screen.state {enabled: false}`, a picture on its way stops between two
   parts and is answered `disabled`, and the PC stops showing anyone as viewing.
3. **The preview must be open:** a capture without `screen.open` is refused (`not_open`), so the PC's "viewing"
   indication can never be skipped. Opening while the switch is off returns no displays and shows no one as viewing.

No prompt per picture: the owner decides once (the switch), and sees while it happens:

- **Overview:** a "Screen Preview" row once the switch is on: "On · nobody is viewing", or "<iPhone> is viewing your
  screen" (amber).
- **Settings:** the same, under the switch, with "Untick the box to stop it at once."
- **Notification area:** the tooltip and the menu's phone line say "Connected: <iPhone> · viewing your screen".
- **Activity:** "Screen Preview: "<iPhone>" is viewing this PC's screen." / "… stopped viewing …", and the switch's
  changes.

Rate limits: Screen Preview's requests draw from their own budget (burst 20, 8 a second: twice Auto Refresh's fastest; more closes the session with
4008, which releases every button), so they can never use up what the touchpad needs. One capture at a time per
session (`busy` otherwise) and one at a time on the PC.

## 6. On the iPhone

- **Opening:** the monitor button in the status bar, beside Settings, shown only when the session has the `screen`
  feature. It ends a drag lock and leaves keyboard mode first, like a panel, so nothing stays held underneath.
- **The overlay** covers the app and repeats the connection in a word in its header: Close, Screen, Auto, Share,
  Touchpad, Refresh; a display selector when the PC has more than one; the picture and the touchpad; a footer line
  (display, size, the time it arrived, and how large it was and how long it took: "… · 340 KB in 0.3 s").
- **Two surfaces, two jobs.** The picture's box only zooms and pans the picture (pinch around the fingers, one finger
  pans, a double tap zooms 2.5× there or back to the whole picture). The touchpad is the app's own `Touchpad`, with the
  same settings, gestures and drag lock as the main screen, and it only controls the PC: move, tap and two-finger tap
  to click, two fingers to scroll, tap-and-drag, Ctrl+pinch zoom. They are separate elements, so a pinch on the picture
  can never move the PC's pointer and a drag on the touchpad never moves the picture. There is no clicking *on* the
  picture: pointing stays relative, as everywhere in Companion.
- **Layout: two fixed, separate regions.** The picture's box and the touchpad are siblings in the layout, never one over
  the other, and never the touchpad on the black bands around a picture (zooming removes those). Upright, the picture's
  box takes the picture's own shape across the width (no empty bands) and the touchpad the rest underneath (at least
  140 px); turned, the picture takes the height and the touchpad sits beside it (at least 160 px), since that is where
  the spare space is. Zooming and panning only move the picture inside its clipped box: neither region moves or resizes,
  at any zoom, and a gesture belongs to the region it started in, also when the fingers slide over the other. The **Touchpad** button hides it (remembered on the phone, in
  Settings' storage), and the picture then takes the whole area. The picture always keeps its aspect ratio; safe areas
  and a changing viewport are followed.
- **Zoom across pictures:** a new picture of the same display keeps the zoom, also when a light Auto Refresh picture
  follows a full one (the view is relative to the picture's fitted size, which only its shape decides); another display
  or shape starts whole; rotating keeps the zoom and the middle.
- **States:** opening, getting the picture, and each problem in plain words (off on the PC, locked, no display, too
  large, no answer in time, not connected). Over an older picture, a line says it is older, so it never passes for a
  new one. The Refresh button turns into a spinner while a picture is on its way.
- **Auto Refresh:** off whenever the preview opens. Its pace is the owner's choice beside the footer: **1/s** (the
  default), **2/s** or **4/s**, kept in the phone's settings. The next request starts no sooner than 1/rate after the
  previous one started, only once its answer arrived *and showed* on the phone, and no sooner than the time pictures
  recently took from request to screen (smoothed) after it showed: a slow picture is skipped past, never stacked, and a
  slow PC, connection or phone slows Auto Refresh down by itself (the footer then says "Slowed to 2.6/s"); it speeds up
  again when they recover ([§12](#12-faster-auto-refresh-measurements-and-design)). Its pictures are the light ones. It stops at once when the preview closes, the connection drops, or the app goes to the background (and says
  so); it stays off until tapped again. The touchpad works throughout: input goes to the PC on its own path and never
  waits for pictures ([§4](#4-how-a-picture-travels-to-the-iphone)).
- **Save/Share** exports the PC's picture as it arrived, whatever the zoom or orientation: a real JPEG file named
  "Companion screen 2026-11-22 at 14.03.21.jpg" ("… (display 2).jpg" with several displays), through the iPhone's share
  sheet (Web Share with files, which Safari and the Home Screen app support), whose **Save Image** puts it in Photos.
  - iOS opens the share sheet only from a tap, so the file must already be on the phone at the tap. When the picture on
    screen is a full one (no Auto Refresh), one tap shares it. During Auto Refresh the picture on screen is a light one:
    the first tap gets a full one ready ("Full-quality screenshot ready: tap Share", the Share button highlighted), the
    second shares it. A full picture is never exported once newer light ones show, unless it was made for sharing.
  - The page can't know what the owner chose in the share sheet: it says "Shared.", never "Saved". Cancelling is quiet.
    Without file sharing it falls back to a download (Files › Downloads, or the picture opens to save), and says so.
  - The file lives in the page's memory until shared; nothing goes to the PC or anywhere else.
- **Turning it off on the PC** lets go of the pictures on the phone too (the owner withdrew the permission); a
  disconnection keeps the last picture, marked as such, and it can still be shared.
- **Memory:** the picture on screen (a `blob:` URL, revoked when replaced or closed) and at most one picture made for
  sharing. Nothing is stored; the service worker never sees pictures (they arrive on the WebSocket, and `blob:` URLs
  never reach it).

## 7. Picture quality and performance

Measured with `ScreenQualityBenchmark` (opt-in, `COMPANION_SCREEN_BENCHMARK=1`; the real screen only with
`COMPANION_SCREEN_CAPTURE_TESTS=1` too, reported as numbers only) on the development PC, 2026-11-22. PSNR compares
with the uncompressed pixels (higher is closer; 30 dB looks fine, 38 dB is hard to tell apart); "text" is a block of 9 pt
ClearType text in a synthetic desktop, "brightness" its brightness only, which is what makes text look sharp.

| 1920 × 1080 | Real desktop: size | encode | Synthetic: text | text, brightness | Send at 20 Mbit/s |
|---|---|---|---|---|---|
| JPEG 70 | 271 KB | 6 ms | 21.1 dB | 30.7 dB | 111 ms |
| JPEG 75 | 304 KB | 6 ms | 21.3 dB | 32.2 dB | 125 ms |
| JPEG 85 | 388 KB | 6 ms | 21.7 dB | 35.6 dB | 159 ms |
| JPEG 90 | 467 KB | 6 ms | 21.9 dB | 38.1 dB | 191 ms |
| PNG | 1958 KB | 75 ms | lossless | lossless | 802 ms |

At 3840 × 2160 (synthetic): JPEG 90 903 KB in 22 ms; PNG 1367 KB in 125 ms. Managed memory per encode: 1 to 3 MB
(JPEG), 6 MB (PNG); the copy itself is about 8 MB at 1080p and 33 MB at 4K, freed after each picture.

- **What the numbers say:** JPEG costs about the same time at any quality, so the cost is size and transfer. Text gets
  visibly cleaner from 70 to 90 (halos around letters at 70, clean at 90 in the magnified crops). The colour of text
  barely improves with quality: GDI+'s JPEG always halves colour resolution, which softens ClearType's coloured edges;
  only PNG avoids that, at four times the size and twelve times the time on a real desktop.
- **The choice:** Auto Refresh at JPEG 80, at most 1920 px (about 340 KB a picture, roughly 2.8 Mbit/s at one a second);
  pictures the owner asks for at JPEG 90 and native resolution up to 4K (about 470 KB at 1080p, roughly 1 to 2 MB at 4K).
  No PNG: heavier than useful for a picture viewed on a phone.
- **PC, idle:** nothing. No timer, hook or thread exists for Screen Preview until a phone asks for a picture.
- **Control connection:** pictures travel in parts of at most 32 KB with the send lock taken per part, so a pong or an
  answer waits behind one part at most; input from the phone travels the other way and is never held up. Measured on
  loopback: 20 moves and a click sent while a 4 MiB picture streamed all arrived, in order (`ScreenPreviewTests`); in the
  browser check, 41 of 45 finger moves reached the PC during Auto Refresh (the rest merged into larger moves by the
  phone's usual per-frame coalescing).
- **To tune after the iPhone test:** `ScreenCaptureLimits.Preview` and `.Full`, and the Auto Refresh rates
  (`SCREEN_AUTO_REFRESH_RATES`, in the fixtures as `autoRefreshRates`; the default `autoRefreshMs`). The footer's "KB in
  s" shows real sizes and times; with Settings › Developer › diagnostics on, also how long each picture took to show.

## 8. Tests

- **C# Core:** the contract (`ProtocolContractTests`: every new message, budget, feature, limit and code) and the gate
  (`GatingTests`: feature required, own budget, flood closes).
- **C# sessions over real WSS** (`ScreenPreviewTests`, a fake screen): who gets the feature (HTTPS only, only with a
  screen source); the switch off (no displays, `disabled`, no capture, no viewer); `not_open`; header plus binary parts
  equal the JPEG; `busy` and nothing queued; touchpad input and pongs flow while a capture is held; switching off
  mid-capture and between parts; closing mid-capture; the phone dropping off (viewer cleared, a new session starts
  closed); Windows' refusals as codes and an exception as `failed`; flooding closes with 4008 and releases the button; a
  phone's binary message still closes; the dry-run test pattern.
- **Desktop:** the switch is off until clicked, says who is viewing, and the Overview row and tray line
  (`DesktopUiTests`, `DesktopTests`); `desktop.json` without the field reads as off. Opt-in snapshots
  `1d-overview-screen-preview.png` and `4d-settings-screen-preview.png`.
- **Web:** the contract, `screenPreview.test.ts` (no stacking, Auto Refresh pacing and stops, the 1/2/4 rates, waiting
  for a picture to show, slowing down and recovering, no timer left behind at 4/s, timeout and late parts,
  busy retry, switch off and on, refusals, display choice, broken parts, close mid-picture, disconnection),
  `screenView.test.ts` (fit, pinch, limits, pan, double tap, rotation), and `connection.test.ts` (binary routing only
  with the feature, reopening after a reconnection).
- **Save/Share and quality (web):** `screenPreview.test.ts` also covers the quality of each request, sharing the
  full picture on screen, Share during Auto Refresh (a full one prepared next, never stacked, kept until shared, an older
  one never exported), failures ending the preparing state, the PC's switch letting go of the pictures, and a
  disconnection keeping them; `screenShare.test.ts` the file (name, type, bytes, files only), cancellation, a refused
  share asking for a tap, the download fallback (and its URL let go), and never claiming a save.
- **Quality (C#):** preview vs full limits per request, a full picture too large falling back once, the dry run's
  display 2 (2560 × 1440) at its native size when full and 1920 × 1080 as a preview, touchpad input arriving in order
  while a 4 MiB picture streams; `ScreenPreviewSessionTests` stops a picture between two parts deterministically (switch
  off, close, the session's end).
- **Browser check** (`npm run check:browser -- --local-https`, dry run, loopback): open (the first picture full
  quality, the touchpad under it), the PC's "viewing" notice, pinch and pan without input reaching the PC, the page
  keeping its own scale and the first tap after a pinch working, the preview's touchpad moving, clicking and scrolling
  on the PC without moving the picture, Save/Share while zoomed (the whole 1920 × 1080 picture as a named JPEG file,
  files only; a quiet cancel; the download fallback), Refresh keeping the zoom, Auto Refresh about once a second while
  the touchpad moves the pointer, then at 4 a second (about 12 requests in 3 s, never two at once, the pointer still
  moving, the footer showing the rate, the choice kept in the phone's settings) and back to once a second, stopping in the background and staying off on return, display 2 at 2560 × 1440 when
  asked for and 1920 × 1080 under Auto Refresh, Share during Auto Refresh (prepared, then shared at 2560 × 1440), Close.
  The layout with two displays and with one (the check trims the PC's display list on the page's socket, so the real code
  renders the one-display layout), with and without the touchpad, upright (390 × 844), turned (844 × 390), shorter
  (390 × 560) and narrow (375 × 667): the picture's box at least 150 px, the touchpad under it upright (at least 140 px,
  the box in the picture's shape) and beside it turned (at least 160 px), the footer one line under both and on screen,
  the picture keeping its aspect ratio, fitting and centered, nothing wider than the screen. Zoomed far in (about 11×,
  the picture 10 times its box): both regions keep their place and size, every point of the touchpad reaches the
  touchpad, it moves the pointer without touching the picture, a pinch started on the picture and slid over the touchpad
  sends nothing to the PC, a drag started on the touchpad and slid over the picture moves only the pointer, turned the
  two sit side by side with the zoom kept, and collapsing the touchpad grows the picture's box without losing the zoom
  (screenshots `14k`, `14l`). Over HTTP the button stays
  hidden. Screenshots `14b` to `14j`. The share sheet is a stand-in in this check (it records the file); the real one
  is checked on the iPhone.
- **The real capture, opt-in** (`RealScreenCaptureTests`, `COMPANION_SCREEN_CAPTURE_TESTS=1`, only when the owner asks):
  copies the real screen into memory and checks only the JPEG header, the size (physical pixels, within the limits, the
  display's own size when it fits), the aspect ratio, scaling to 640 px and the fallback display; nothing is saved,
  shown or sent. Run once on the development PC (2026-11-22, the owner asked for the capture to be tested): one
  1920 × 1080 display, captured whole as a 178 KB JPEG in 92 ms including first-use start-up; 640 × 360 at 37 KB.
  Everything else uses fakes and the dry run's pattern, so no regular test copies the real screen.

## 9. What still needs a real iPhone

Passed on the owner's iPhone (2026-11-22, the first version): the desktop visible, pinch and pan, Auto Refresh about
once a second, the PC's viewing indicator. Still to check, after the polish:

1. **Quality:** the first picture and Refresh look sharper than Auto Refresh's (small text, zoomed in); the footer's
   sizes and times on the home Wi-Fi; Auto Refresh still light and smooth.
2. **Save/Share:** one tap with a full picture on screen opens the share sheet with the picture; Save Image puts the
   whole display in Photos at full size, whatever the zoom; the name; cancelling is quiet. During Auto Refresh: the
   first tap gets one ready, the second shares it.
3. **Touchpad in the preview:** move, tap, two-finger tap, scroll and tap-and-drag work as on the main screen; Auto
   Refresh shows the result about a second later; gestures on the picture never move the pointer.
4. **Taps after gestures:** after pinching and after a quick swipe on the picture, the first tap on Refresh, Share or
   Auto works (Chromium alone swallows a tap right after a fast swipe, [§11](#11-found-on-the-real-iphone)).
5. **Layout:** upright (touchpad under), turned (touchpad beside), the Touchpad button hiding it, the Home Screen app's
   safe areas.
6. **Faster Auto Refresh (1/s against 4/s):** see [§12](#12-faster-auto-refresh-measurements-and-design), "On the
   iPhone".
7. **Permission and disconnection:** unticking Screen Preview on the PC clears the picture on the iPhone at once; Wi-Fi
   off and on: the last picture stays marked, the preview opens again with a fresh picture, Auto Refresh off.
8. Still from the first list: a second display if available, a scaled display (125 %, 150 %), Win+L and a UAC prompt
   ("Your PC is locked").

## 10. Limits and trade-offs

- **Pictures, not video:** at most 4 a second (once a second by default); fast motion looks like a slideshow, on
  purpose. Each picture is a whole JPEG: no video codec, no WebRTC, no differences between pictures.
- **GDI's view of the screen:** what Windows composes for screen copies. Hardware-overlay video and DRM-protected
  content may show black; some games in exclusive fullscreen may not be captured.
- **No clicking through the picture:** in View mode the picture sends nothing; in Interact mode a tap only places the
  pointer ([§13](#13-interact-mode-pointing-from-the-picture)), and clicking is a separate, deliberate Click (or a tap on
  the touchpad) at wherever the pointer is. Feedback is the next picture, by design.
- **One viewer:** Companion has one session in control at a time, so one phone views at a time.
- **JPEG:** GDI+ always halves colour resolution, so coloured text edges stay a little soft even at quality 90; the
  brightness detail, which makes text readable, is close to the original. PNG would be exact at about four times the size.
- **Sharing needs a tap with the picture already there:** during Auto Refresh that means two taps (get one ready,
  share it). iOS doesn't let a page open the share sheet after waiting for the network.

## 11. Found on the real iPhone

**2026-11-22, the first snapshot: the preview area stayed empty (black) on a PC with one display.** The overlay showed
"Display 1 · 1920 × 1080" with a time, so the picture had arrived whole (that line appears only once every part is in
and the joined size equals the header's), but nothing was visible.

- **Cause:** layout. The overlay was a CSS grid with four fixed rows (header, display selector, picture, footer). With
  one display there is no selector, so auto-placement moved the picture's box into the selector's `auto` row; its only
  child is positioned (for zoom), so the row was 0 px tall, the picture was fitted to 1 × 1 px, and the footer took
  the picture's row. Reproduced in headless Chrome with the test build's own stylesheet: 2 px box (its border) with one
  display, 606 px with two.
- **Not the cause:** the capture (an all-black 1920 × 1080 JPEG at quality 70 is 32 KB; this PC's real capture was
  178 KB), the transfer (see above), a locked PC (that answers `locked`, with no picture).
- **Why the checks missed it:** the dry run always has two displays, so they only ever saw the two-display layout.
- **Fix:** the overlay is a flex column and the picture's box takes the remaining height (`flex: 1 1 0; min-height: 0`),
  whether the selector is there or not. The browser check now measures both layouts upright, turned and shorter; with
  the old stylesheet it fails exactly as the iPhone did (box 0 px, picture 1 × 1 px).

**2026-11-22, while checking the touchpad and taps by machine: a tap right after a fast swipe didn't click in Chrome.**
The owner wanted to know whether the preview stays responsive after pinching, since an earlier browser check had
clicked its buttons instead of tapping them after the gestures.

- **What it was:** Chromium's tap suppression. A tap within about a second of a fast swipe stops a fling and is not
  turned into a click (by design, so a tap that stops a scrolling list doesn't also press something). Measured: a tap
  0.4 s after a fast swipe didn't click; 2 s after, it did. After a pinch (fingers lifting together or one at a time),
  a pan, or a two-finger touch, the first tap clicked.
- **What it wasn't:** the page itself zooming (its scale stayed 1), pointer capture left behind (the button got its
  pointer and touch events), or the app's gesture code.
- **The check now** asserts that the page keeps its own scale and that the first tap right after a pinch works; it
  clicks buttons only where a swipe came just before. On the iPhone this is checked by hand ([§9](#9-what-still-needs-a-real-iphone) item 4).

## 12. Faster Auto Refresh: measurements and design

The owner asked (2026-11-22) for a smoother Auto Refresh, ideally 4 pictures a second, with the same pictures and path:
measure first, keep input first, slow down by itself, and report rather than force it if it costs responsiveness.

### Measured on the development PC

`ScreenRateBenchmark` (opt-in: `COMPANION_SCREEN_BENCHMARK=1` and `COMPANION_SCREEN_CAPTURE_TESTS=1`; numbers only, the
pictures stay in memory; `COMPANION_SCREEN_BENCHMARK_OUT=<folder>` writes the table there). One 1920 × 1080 display,
8 logical processors, the real desktop, 2026-11-22.

One picture (20 each, after warming up):

| Profile | Size | Capture (copy + JPEG) p50 / p95 | Copy alone | CPU of the capturing thread |
|---|---|---|---|---|
| full: native, JPEG 90 | 295 KB | 80 / 88 ms | 78 ms | ≤ 16 ms |
| **preview: 1920, JPEG 80** (Auto Refresh) | 225 KB | 80 / 83 ms | 79 ms | ≤ 16 ms |
| 1600, JPEG 75 | 162 KB | 79 / 83 ms | 79 ms | ≤ 16 ms |
| 1280, JPEG 75 | 123 KB | 80 / 83 ms | 79 ms | ≤ 16 ms |
| 1280, JPEG 70 | 112 KB | 80 / 82 ms | 79 ms | ≤ 16 ms |

The capture's time is almost all GDI's screen copy *waiting* (for the desktop's compositor), not work: the JPEG takes
a few milliseconds (§7) and the thread's CPU time stays within one 15.6 ms scheduler tick. A smaller picture doesn't make
the copy faster. Back to back, the PC makes about 12.5 pictures a second.

Sustained, over a real WSS session on loopback (the real host stack, a recording input controller), with a phone-like
client moving the pointer 60 times a second and pinging 10 times a second, 8 s each:

| Scenario | Pictures/s | Request → last part p50 / p95 | Mbit/s | Whole PC's CPU | Ping p50 / p95 / max | Host stall max | Input max |
|---|---|---|---|---|---|---|---|
| no pictures | 0 | | 0 | 9.1 % | 0.59 / 1.09 / 8.5 ms | 0 | 0.23 ms |
| 1/s, preview | 1.00 | 61 / 117 ms | 1.8 | 6.1 % | 0.55 / 0.74 / 2.4 ms | 0 | 0.03 ms |
| 2/s, preview | 1.98 | 86 / 105 ms | 3.7 | 6.9 % | 0.52 / 0.67 / 2.8 ms | 0 | 0.03 ms |
| **4/s, preview** | 3.94 | 72 / 104 ms | 7.3 | 7.8 % | 0.48 / 0.73 / 0.8 ms | 0 | 0.07 ms |
| 5/s, preview | 4.86 | 85 / 103 ms | 9.0 | 7.0 % | 0.52 / 0.75 / 0.9 ms | 0 | 0.01 ms |
| 4/s, 1280/75 | 3.96 | 90 / 108 ms | 4.0 | 8.7 % | 0.52 / 0.73 / 0.8 ms | 0 | 0.07 ms |
| 5/s, 1280/75 | 4.96 | 92 / 110 ms | 5.0 | 7.8 % | 0.50 / 0.75 / 0.9 ms | 25 ms (once) | 0.02 ms |
| as fast as possible | 12.6 | 80 / 87 ms | 23.3 | 11.4 % | 0.41 / 0.75 / 1.7 ms | 0 | 0.02 ms |

The whole PC's CPU includes everything else running (the "no pictures" row is the noise level), so the cost of 4
pictures a second is within it: at most a percent or two of the PC. The pings travel through the same receive loop as
the pointer: their round trip didn't change at any rate, and the host's own input timings stayed under 0.25 ms. The
one 25 ms stall (at 5/s, light pictures) is the host's stall monitor seeing a single late tick, the kind a garbage
collection or another program causes; it didn't repeat.

### Estimated for the iPhone (not measured)

Loopback has no Wi-Fi, so the transfer is estimated from the sizes; the footer's "KB in s" measures it on the iPhone.

| Rate | Bandwidth (preview, ~225 KB) | One picture over Wi-Fi at 20 / 50 Mbit/s | Connection busy at 50 Mbit/s |
|---|---|---|---|
| 1/s | 1.8 Mbit/s | 90 / 36 ms | about 4 % |
| 2/s | 3.7 Mbit/s | 90 / 36 ms | about 7 % |
| 4/s | 7.3 Mbit/s | 90 / 36 ms | about 15 % |
| 5/s | 9.0 Mbit/s | 90 / 36 ms | about 18 % |

The picture travels from the PC to the phone, while the touchpad's messages travel from the phone to the PC: on the
same TCP connection, but in the other direction, so they never queue behind a picture. What a picture can delay is the
PC's small answers (pongs, keyboard acknowledgements), by at most one 32 KB part on the PC's side (§7), plus Wi-Fi's
shared airtime. Decoding and showing a 1920 × 1080 JPEG takes an iPhone a few milliseconds to a few tens, measured on
the phone itself as "shown in … ms" (Settings › Developer › diagnostics).

### What was built

- **The rate is the owner's choice** beside the footer: 1/s (the default, the safe fallback), 2/s, 4/s. 5/s isn't
  offered: it adds little over 4 and the copy's ~80 ms wait makes the PC's limit about 12.
- **Same pictures:** Auto Refresh keeps the light profile (1920, JPEG 80) at every rate. The measurements didn't call
  for a lighter one (the PC's cost is the copy's wait, not the size, and 7.3 Mbit/s is a small share of home Wi-Fi);
  1280/75 (4 Mbit/s at 4/s) is measured and ready if the iPhone shows otherwise. Refresh, the first picture and
  Save/Share stay full quality.
- **Never queued or overlapping:** as before, one request at a time, the next only after the answer, the PC refusing a
  second (`busy`) and capturing one at a time for everyone.
- **Input first, and slowing down by itself:** the next request waits until the picture is on screen (the image's load
  event; a picture that doesn't show within a second counts as shown, and as slow), and then at least as long as
  pictures took lately from request to screen (smoothed over the last pictures). So the connection carries pictures at
  most about half the time, whatever the Wi-Fi, and a slow PC, network or phone lowers the rate on its own: with
  400 ms pictures, 4/s becomes about 1.25/s. The footer says "Updating 3.9/s" or "Slowed to 1.3/s"; when the pictures
  are quick again the rate climbs back within a few pictures.
- **Stops at once** as before: closing the preview, the app going to the background, a disconnection or the owner's
  switch; no timer is left behind.
- **The PC's budget** for Screen Preview's requests went from 4 a second (burst 10) to 8 a second (burst 20), twice the
  fastest rate, so Auto Refresh with taps on Refresh, Share or a display can never close the session (4008). One
  capture at a time still bounds the PC's work (about 12 a second at most, from the copy's wait).
- **Not built:** video, WebRTC, differences between pictures, a second connection or channel.

### On the iPhone (the owner's comparison)

1. Open Screen Preview, Auto on at **1/s**, move the pointer with the preview's touchpad for 20 seconds: note how
   smooth the picture feels, and the footer ("Updating 1.0/s · … KB in … s").
2. Tap **4/s** and do the same: the footer should reach "Updating 3.x/s"; note the smoothness, and whether the pointer
   still feels exactly as at 1/s (no lag, no jumps), and typing on the keyboard too.
3. Optional: Settings › Developer › diagnostics on, then the footer also shows "shown in … ms" (the iPhone's decoding);
   the status bar's latency shows the round trip with and without 4/s.
4. Optional: walk to a weaker Wi-Fi spot: the footer may say "Slowed to …/s", and the pointer should still feel the same.
5. Tell me which feels better, and whether anything got worse: then the default stays 1/s, or becomes 2/s or 4/s.

## 13. Interact mode: pointing from the picture (M2.1, replaced by §15)

*Replaced in M2.2 by tapping to click ([§15](#15-tapping-the-picture-to-click-m22)); the mapping and the PC's
checks below are unchanged and still used.*

The owner asked (2026-11-22) to act on what the picture shows, safely: the picture may be older than the desktop, so a
tap must never click by itself. **Interact mode** puts the PC's pointer on the spot tapped; the owner sees it in the
next picture and clicks deliberately.

### What the owner sees

- **View / Interact:** the pointer-arrow button in the header. View (the default every time the preview opens) is as
  before. Interact marks the picture's box with the accent colour and an "Interact" badge, and adds **Click** beside the
  footer.
- **A single tap** on the picture places the pointer there (a ring marks the spot while the PC answers, then fades);
  the footer says "Pointer moved: check it in the next picture, then tap Click". Without Auto Refresh, one fresh picture
  follows by itself, so the pointer shows where it went.
- **Click** is a left click wherever the PC's pointer is *now*, exactly like a tap on the touchpad. It never uses the
  picture's coordinates. The touchpad's tap therefore works as the same confirmation; Click is there for when the
  touchpad is hidden, and to make the step obvious.
- **Unchanged in both modes:** pinch, pan and double tap (zoom); the touchpad, keyboard, Auto Refresh, displays,
  Save/Share. Switching modes keeps the zoom and pan.

### The mapping

On the phone, the picture is laid out whole ("fit" size *f*, centered) and transformed by the view (scale *s*, offset
*o*), inside the box's border. A tap at box position *p* is on the picture at

  `u = (p.x − o.x) / (f.width · s)`, `v = (p.y − o.y) / (f.height · s)`

(`screenView.ts` `pictureAt`, the exact inverse of how the picture is drawn), and counts only for 0 ≤ *u*, *v* < 1:
taps on the bands beside a whole picture are refused on the phone. Fractions don't depend on the picture's resolution,
so a light 1920-pixel picture and a full native one of the same display give the same spot; zoom, pan, letterboxing and
rotation are all inside the formula.

On the PC, the picture's own record says which display was captured and where it sat on the virtual desktop when it
was (`DisplayArea`: left, top, width, height in physical pixels, as the per-monitor DPI aware capture saw them). The
pixel is *left* + ⌊*u*·*width*⌋, *top* + ⌊*v*·*height*⌋ (clamped to the last pixel). Physical pixels make display
scaling irrelevant (a 3840 × 2160 display at 150 % is 3840 × 2160 here); displays left of or above the primary have
negative coordinates, and portrait displays map their own way round.

The pointer is placed with `SetCursorPos` on a per-monitor DPI aware thread: the same coordinate space as the capture,
exact to the pixel, one move, no acceleration, no click (the codebase already places the pointer this way for drag
presses). `SendInput`'s absolute mode was not used: it scales to 0–65535, which can be a pixel off. The PC checks the
pointer arrived (a `ClipCursor` confinement would keep it elsewhere: `failed`).

### Freshness and safeguards

There is no way around one limit: the desktop can change between the picture and the tap (or between the pointing and
the click). The design keeps that window short and visible, and never lets it turn into a click:

| Safeguard | Where |
|---|---|
| Every picture carries its frame id; the PC remembers, per session, the last 3 it sent *whole*: display, area, and the time just before its capture (PC's clock) | PC |
| A picture older than **5 s** (`pointMaxAgeMs`) or unknown is `stale`; a new session (reconnection), closing the preview or the switch turning off forgets them all | PC |
| The display's area must be exactly as captured (resolution, place, arrangement), else `display_changed`; a locked PC or secure desktop is `locked` | PC |
| A held mouse button (drag lock) is `button_held`: moving would drag | PC |
| The phone estimates a picture's age generously (since it arrived + the whole request time) and doesn't send past 5 s: the tap fetches a fresh picture instead and says to tap again | phone |
| No pointing before a picture, while it shows an older one (locked, failed, disconnected), off, or while the chosen display's picture hasn't arrived; one pointing at a time | phone |
| A tap waits out the double-tap window (350 ms); any other touch, a pan, a pinch, a resize or rotation, or another picture shape cancels it | phone |
| Pictures arriving never click or point; Click acts at the pointer's current position, not a picture's | both |

**Why 5 s:** measured, a picture takes about 80 ms to capture and roughly 40–120 ms to reach the phone, and Auto
Refresh replaces it every 0.25 to 1 s (§12). That leaves about 4 s to look, zoom and aim after a picture arrives. With
Auto Refresh on, the limit is reached only if pictures stop coming; a manual snapshot can be used right after it
arrives, and a picture left on screen longer gets refreshed rather than trusted.

Nothing about pointing is logged beyond the dry run's "pointer placed" line (no positions, ever); pictures stay in memory.

### Tests

- **.NET:** `ScreenPointMappingTests` (1080p, the last pixel, any picture size, 150 % scaling, negative and portrait
  displays, every pixel of a 1366-wide display, out of range); `InputDispatcherTests` (one placement, never a click,
  remainders reset, refused while a button is held or for a superseded session); `ScreenPreviewTests` over WSS (the
  pixel on both displays including negative coordinates; stale by age exactly at and past 5 s and unknown frames; only
  the last 3; a moved, resized or unplugged display; locked; switch off and on, close, reopen; a reconnection; drag
  lock; in order with the touchpad while a picture is on its way; Windows refusing; out-of-range fractions; no feature
  over the development transport); the contract (fixtures' messages, errors and age).
- **Web:** `screenView.test.ts` (`pictureAt`: bands, edges, zoom keeps the spot, pan offsets, the inverse of the mark,
  resolution independence, rotation while zoomed, portrait displays); `screenPreview.test.ts` (fractions and frame sent,
  never input; the fresh picture after moving; one at a time; stale by age, also from a slow request; other displays,
  problems; outside points; refusals and timeouts; close, disconnection and switch off forget it; alongside Auto Refresh
  at 4/s); `connection.test.ts` (the message's contract shape).
- **Browser check** (dry run; display 2 sits at negative coordinates): View-mode taps never point; in Interact a single
  tap points, after the double-tap window, at the spot measured from the image's own on-screen rectangle (within 0.2 %
  fitted, 0.1 % zoomed about 10×) and clicks nothing; double tap, pinch and pan don't point or reach the PC; Click clicks;
  a tap on the band beside the picture and on a picture older than 5 s don't point (a fresh picture comes); display 2
  points; turned (844 × 390) and narrow (375 × 667) with Interact on, the header, Click and the rate choice fit; back to
  View keeps the zoom. Opt-in, on the owner's request only: `RealWindowsInputTests` places the real pointer on every
  display's corners and middle and checks it landed exactly (then puts it back; never presses).

### On the iPhone

1. Open Screen Preview, Auto at 1/s or 4/s. Zoom in on a small target (an icon, a tab, a button).
2. Tap the pointer-arrow button: the picture gets a blue outline and "Interact"; **Click** appears.
3. Tap the target once: a ring shows; within a second the next picture shows the PC's pointer on the target.
4. Tap **Click** (or tap the touchpad): the target is clicked. Nothing should ever click without that.
5. Also try: a double tap and a pinch in Interact (zoom only); turning the phone; display 2 if present (also left of the
   main one, and at 125–150 % scaling); Auto off, wait 10 s, tap (the footer says the picture is too old, a fresh one
   comes, tap again); drag lock on the touchpad, then a tap (refused, nothing dragged); Win+L, then a tap (locked).

## 14. Live video (M2.2)

The owner asked (2026-11-22) for a smooth, low-latency option alongside the pictures: about 720p at 30 frames a
second on the home Wi-Fi, no paid service or cloud, the iPhone's Home Screen app, the same pairing and permission.

### The choice

| Option | Why not (or why) |
|---|---|
| WebRTC (SIPSorcery or similar in .NET) | Encrypted UDP media with congestion control, iPhone-native. But a sizeable stack (ICE, DTLS, SRTP via BouncyCastle) with its own license terms, a UDP port beside Companion's (firewall, approved-network gating to redo), signaling to bind to the session, and an H.264 encoder still needed. Much more surface than the gain on one LAN. |
| fMP4 over the socket + Media Source | iPhone has only `ManagedMediaSource` (iOS 17.1+), which buffers for playback: latency hard to keep low. |
| **H.264 over the session's own WebSocket + WebCodecs** (chosen) | No new port, endpoint, certificate or dependency: the frames ride the authenticated, TLS-encrypted socket the session already has, so they can't be reached any other way and stop with it. WebCodecs (`VideoDecoder`, Safari 16.4+, Chrome) decodes as each frame arrives, with no playback buffer. TCP's retransmission can add a spike on a lossy link; flow control keeps it from growing into a queue. |

On the PC:

- **Capture:** DXGI Desktop Duplication (frames only when the screen changes, on the display's own adapter).
  Windows.Graphics.Capture would add a 25 MB WinRT projection and a capture border; GDI copies take about 80 ms (§12).
  When duplication is refused although the PC isn't locked (on the development PC: its panel was off with the lid
  closed), Live falls back to GDI (about 8 frames a second, change-detected).
- **Scale and NV12:** on the CPU, bilinear, with the pointer drawn in (`DrawIconEx`).
- **Encode:** Windows' own Media Foundation H.264 encoder, with the Constrained Baseline profile (no B-frames, so no
  decoder waits to reorder), low-latency mode, one access unit per frame, and key frames only at the start and when
  asked for. Hardware encoders are tried only with `COMPANION_LIVE_HARDWARE_ENCODER=1`: Intel Quick Sync accepted the
  setup and a frame, then failed every `ProcessOutput` with E_UNEXPECTED on the development PC (with or without a D3D
  device, textures, any settings), and its MX450 has no NVENC.
- **Dependencies:** none new. Everything is Windows (DXGI, D3D11, Media Foundation) through hand-written COM calls by
  vtable slot; no packages, no license change. Windows "N" editions without the Media Feature Pack have no H.264
  encoder: Live then says it is unavailable.

### How a frame travels

`live.start` → `live.state running` (its size) → for each frame `live.frame {seq, key, bytes, parts}` and its binary
parts (≤ 32 KB). The phone decodes it, draws it on a canvas and acknowledges it (`live.ack`). The PC keeps at most
**3** frames unacknowledged; past that it doesn't capture at all, so no frame ever waits in a queue and what shows is
at most about 3 frames behind. A page that stops acknowledging for 3 s gets a fresh start from a key frame. A still
picture (Refresh, Save/Share) and a live frame never interleave their parts (one binary sequence at a time on the
connection); text (pongs, input answers) passes between parts. A frame is never cut short: a decoder needs whole
access units.

### Stops and pauses

Live runs only while the owner has chosen it in an open preview with the switch on. `live.stop`, choosing Still or a
rate, closing the preview, the switch turning off, the session ending (disconnection, revocation, Wi-Fi off) and the
app going to the background all stop it: the capture and the encoder are disposed and the thread ends. A locked PC or
a secure desktop pauses it, with nothing captured; it resumes with a key frame once unlocked (checked twice a second
only while paused). A display change restarts it. The phone shows why it stopped or paused.

### Measured (development PC; display off, so GDI capture)

*First measurements, kept for the record; the final ones (display on, constant quality, the whole host) are in §18.*

| What | Result |
|---|---|
| Software encoder alone, 1280 × 720, frames changing completely (worst case) | 3 to 9 ms a frame (wall), about 18 to 37 ms of CPU across its threads |
| Software encoder alone, 1920 × 1080, same | 9 to 22 ms (wall), about 42 to 94 ms of CPU |
| Real desktop, 720p, GDI fallback, nothing changing | one key frame, then nothing sent; about 20 % of one core while Live is on (GDI copies to detect change) |
| Dry run in headless Chrome over loopback (real encoder, real WebCodecs decode) | about 30 frames a second after the pacing fix (22 before), never more than 1 frame ahead of the page, decoded in 3 to 4 ms, PC 4 + 2 ms per frame, round trip 4 to 5 ms |
| Input during heavy video (250 KB frames, as fast as acknowledged) | every pointer move applied, in order; median pong under 100 ms on loopback (`LiveSessionTests`) |
| Companion with Live off | nothing added: no capture, encoder or thread exists until `live.start` (measured with `measure:idle`, §14 below the table in the report) |

Not measured here (display off): Desktop Duplication's own capture time and real-desktop frame rates, and anything
over Wi-Fi or on the iPhone. The footer shows the iPhone's numbers (frames a second; with diagnostics on, its decode
time, the PC's capture and encode time, the bit rate and the round trip).

## 15. Tapping the picture to click (M2.2)

The owner found Interact mode (§13) cumbersome: switch mode, tap, wait, then Click. Now the picture behaves like a
touchscreen, in still pictures, Auto Refresh and Live alike:

- **Tap:** a left click there on the PC. It waits out the double-tap window (300 ms from the first touch), because it
  may be the first half of a double tap. A brief ripple shows where.
- **Double tap (added after the owner's iPad test, 2026-11-23):** a Windows double click where the first tap was. The
  first tap's click never goes out: the second touch withdraws it before its window ends, and the phone sends one
  `screen.point` `action: double`. The PC moves the pointer and presses down/up/down/up at that one pixel under one
  hold of the input lock, so Windows always sees a double click (same spot, far inside its double-click time) and
  nothing comes between. Same checks as a click. The ripple pulses twice.
- **Press and hold (½ s):** the pointer moves there without clicking (hover menus, tooltips).
- **Pan (one finger, when zoomed) and pinch:** the picture's own, as always; either, a second finger, a cancelled
  touch, turning the phone or a picture of another shape cancels a tap or press still waiting.
- **View only (the eye button):** taps do nothing on the PC; a badge says so; **a double tap zooms** 2.5× there or back
  to the whole picture, as in M2.1. Kept in the phone's settings. With taps on, pinch zooms in and out.

**Timing.** Two taps are a double tap when the second starts within 300 ms of the first (and 40 px of it). That is
also what a single click waits: about 0.2 s after the finger lifts for a usual 0.1 s tap, the same as M2.2's first
build (where the window was kept for zooming), so single clicks feel no slower. A longer window would catch slower
double taps but delay every click; a shorter one would split quick double taps. Two taps just outside the window are
two clicks; Windows (double-click time 500 ms by default) may still join them into a double click, as it would two
mouse clicks at that pace. A third quick tap is a click of its own (Windows may count it as a triple click).
- **The touchpad** beside the picture works as before; its tap clicks wherever the pointer is.

### What the PC checks before clicking

The phone names the picture it showed (a still frame's id, or the live frame's seq) and the spot as fractions; the
mapping is §13's (any zoom, pan, display, scaling, negative coordinates). The PC then refuses, without clicking, when:

- the picture is unknown, or a still one older than **3 s** (pointing alone: 5 s), or a live frame whose desktop
  changed more than **1.5 s** ago (a live frame stays valid while nothing changes on the screen);
- the display's size or place changed, the PC is locked, a mouse button is held (drag lock), the switch is off;
- **the window under the point isn't the one the picture showed there** (a dialog, menu or notification opened, a
  window closed or moved): `changed`. The PC records the top-level windows (handles and rectangles only, topmost first,
  never titles) with each picture, and compares the topmost one containing the point with the same now.

Then it moves the pointer and clicks (or double-clicks) in one step under the input lock (`ClickAt`). The phone says why a tap was refused
and, without Auto Refresh or Live, fetches a fresh picture to look at.

### What remains (time of check to time of use)

A window can change *inside* (a list scrolls, a page reloads, a button moves within the same window) between the
picture and the tap; the window check can't see that. Within the limits above that window is short (live frames:
about the network's delay; still pictures: at most 3 s), and View only or the touchpad are there for careful work.

### On the iPhone (owner's checklist)

See `docs/reports/m2.2-report.md` §7 (the final checklist).

## 16. Found on the iPad: Live at 720p stuck on "Starting Live…" (M2.2)

**Report (owner, 2026-11-22):** on the iPad, Live at 720p stayed on "Starting Live…" with no video; 1080p worked
(and looked like real video); 4/s pictures worked; the iPhone showed Live at 720p.

**What was checked.** The PC's 720p stream is valid and ordinary: the SPS (dumped and parsed) is Constrained
Baseline, level 3.1 (right for 1280 × 720 at 30), one reference frame, no reordering (`max_num_reorder_frames` 0,
`max_dec_frame_buffering` 1), the same as 1080p's apart from size, level (4.0) and cropping. "Starting Live…" means no
decoded frame ever came out of the iPad's decoder.

**Most likely cause (not confirmed on the iPad itself).** Live sends frames only when the screen changes: on a still
desktop that is one key frame and nothing more. Some hardware decoders hand a frame over only when the next one
arrives; such a decoder sits on that key frame forever. Nothing showed, so nothing was acknowledged, and the PC had no
reason to send more. When the screen moved (the 1080p test with a lecture playing; the iPhone's test), frames kept
coming and pushed each other out, so it worked. The 720p/1080p difference then follows from what the screen was doing
at the time, or from the iPad's decoder behaving differently by size; either way the same fixes apply.

**Fixed, three ways:**

1. **The PC's settle frame:** 120 ms after the screen stops changing, the same picture once more (a few hundred bytes),
   which pushes a held frame out. One per burst of changes; none on a still screen after that.
2. **The page's flush:** if nothing has shown 0.4 s after a frame went into the decoder and nothing newer came, the
   page flushes the decoder (out comes the frame) and asks for a key frame. Only when nothing has shown yet or two or
   more frames are held, and at most every 5 s (a held settle frame is harmless and left alone).
3. **Decoder settings and errors:** the decoder now gets the stream's exact size; a setting that fails before any frame
   showed is followed by the browser's defaults, then software decoding; when none works Live stops and says why
   instead of trying forever. A frame that fails to draw is still acknowledged, so the stream never stalls behind it.

While Live shows nothing, the footer now says how far it got: frames received, frames decoded, the codec and the last
decoder error. If 720p still fails on the iPad, that line says why.

**Tests:** the browser check now reproduces the iPad case: Chrome's decoder wrapped to hold each frame until the next,
and a still desktop (the dry run's display 2, which changes only once): the picture shows from the key frame and the
settle frame alone (2 frames sent), and the moving display runs at 30 frames a second one frame behind. Unit tests cover
the flush, the settings fallback, the final stop, draw errors and the counters; `LiveSessionTests` the settle frame.

## 17. Found on the iPad: Live's picture grew blocky after a few seconds (M2.2)

**Report (owner, 2026-11-22, with a screen recording):** at 720p and 1080p alike, Live started sharp and became
blurry and blocky over several seconds (icons, text, detailed backgrounds); switching 720p ↔ 1080p restored it, for a
few seconds. Live kept running.

**Investigated first (synthetic content only, nothing from the real screen):** the real encoder fed desktop-like frames
in real time (fine strokes, a moving pointer-sized square, a large change, a still screen, a requested key frame,
video-like motion), each slice's quantizer (QP) read from the bitstream:

| Frames | Before the fix (peak-constrained VBR) |
|---|---|
| key frame, small changes | QP 26 to 27 |
| a large change (a new "window", 260 KB) | QP 27 |
| the next frames | QP 30, 33, 36, 39, 42, 45 … **51** (the coarsest H.264 has) |
| 5 s of a mostly still screen | **still 51**: it never came back down |
| a key frame asked for mid-session | **QP 51**: 28 KB instead of 211 KB, as coarse as the rest |
| video-like motion | QP 51 within 20 frames, about 0.1 Mbit/s |

So **the PC sent the degraded frames**: Windows' encoder, in its bit-rate modes, paid for any large change by raising
the quantizer to the maximum and stayed there while the screen was quiet; everything repainted afterwards (the pointer's
trail, icons, text, a playing video) came back coarse, more of the screen with every second. Switching quality made a
**new encoder** (a new Live run: the PC disposes the stream and the encoder and opens new ones; the phone resets its
decoder for the new size) whose rate control started over at QP 26: hence the few sharp seconds. A key frame alone
(Refresh) didn't help: same encoder, same QP 51. The iPad's decoder, its flush and the settle frame (§16) were not
involved: Chrome decoded the same decay from the same bitstream.

**Fix:** the software encoder now codes at **constant quality** (`CODECAPI_AVEncCommonRateControlMode` Quality,
`CODECAPI_AVEncCommonQuality` 68 ≈ QP 25: the look of the first sharp frames), for every frame of the session, key
frames included. Options measured on the same content:

| Option | QP over the session | 720p / 1080p, video-like motion |
|---|---|---|
| Bit-rate modes (before) | 26 → 51 and stuck | 0.1 / 0.2 Mbit/s (all at QP 51) |
| Bit-rate + a QP cap of 28 | 28 after any large change | 27 / 60 Mbit/s after the change (110 KB frames: unusable) |
| **Constant quality 68 (chosen)** | **25, always** | **4 / 8 to 10 Mbit/s** on deliberately hard synthetic motion |
| Constant quality 60 | 27, always | 2 / 3 to 5 Mbit/s |
| Fixed QP (`CODECAPI_AVEncVideoEncodeQP`) | not accepted (E_INVALIDARG) | |

The bit rate now follows the content: a still screen sends almost nothing, a large change one big frame (about 200 to
300 KB at 720p, 500 to 600 KB at 1080p), a playing video a few Mbit/s. When the Wi-Fi can't carry it, the flow control
(at most 3 frames in flight) lowers the frame rate, never the quality.

**Tests:** `LiveQualityTests` reads every slice's QP from the encoder at 720p and 1080p over 5 s paced in real time
(changes, a large change, a still screen, a requested key frame, motion) and requires 20 to 28 and a spread of 2 at
most; with the old setting it fails (QP 51). Opt-in: two minutes at each quality (QP 25 throughout; 1.4 and 3.2 Mbit/s
on average with a large change every 5 s and bursts of motion). The browser check compares, on the decoded canvas, a
band of fixed text that the moving square keeps uncovering with one left alone, across the dry run's layout switches
every 5 s: 0.97 to 1.00 now; 0.73 to 0.78 and falling with the old setting.

## 18. Live at the end of M2.2: architecture, cost, devices and limits

### The pipeline as built

```
PC  Desktop Duplication (GDI if refused) ─► scale + pointer + BT.709 NV12 (CPU) ─► Windows' H.264 encoder (software,
    Constrained Baseline, low latency, constant quality ≈ QP 25) ─► live.frame + ≤ 32 KB binary parts
    ─► the session's own TLS WebSocket (at most 3 frames unacknowledged; no queue)
Phone  parts ─► WebCodecs VideoDecoder (Annex B → avcC) ─► canvas ─► live.ack
```

**Why H.264 over the existing secure connection** (§14 has the full comparison): the frames inherit everything the
session already proves (HTTPS, a device paired over HTTPS, an approved network, the owner's switch, the preview open)
and end with it; there is no second port, listener, certificate, signaling path or dependency to secure, and no
firewall prompt. H.264 is the one codec every iPhone and iPad decodes in hardware through WebCodecs, and Windows ships an
encoder for it. WebRTC would bring UDP and congestion control, but also a large media stack and a second network path
for one home network; flow control over the WebSocket keeps TCP's weakness (a retransmission delays what follows) from
ever building a queue.

**Constant quality** (§17): every frame at about QP 25, whatever the content; the bit rate follows the screen instead.
A still screen sends almost nothing (one key frame and one settle frame, then nothing until something changes); a
large change costs one big frame (about 200 to 300 KB at 720p, 500 to 600 KB at 1080p); video-like motion about 4
Mbit/s at 720p and 8 to 10 at 1080p on deliberately hard synthetic content (real video and desktops compress better).
When the Wi-Fi can't carry that, the flow control lowers the **frame rate**, never the sharpness: with acknowledgements
200 ms late, 13 frames a second instead of 30, still at QP 25.

### Measured (2026-11-23, development PC: i7-1165G7, 4 cores / 8 threads, Iris Xe + MX450, one 1920 × 1080 display, on)

The whole host, end to end (`npm run measure:live`: console host in a dry run on loopback, Local HTTPS, a scripted
phone that acknowledges frames like the app; Live's source the dry run's **synthetic** pattern, which changes every
frame, through the real scaler, converter and encoder; 30 s per phase):

| Phase | Host CPU (% of one core) | Private / working set | Threads | GPU | Frames, bit rate | Input |
|---|---|---|---|---|---|---|
| Desktop app idle, nobody connected (`measure:idle`, published copy) | 0.3 % | 21 / 73 MB | | | | |
| A phone connected, Live off (heartbeat) | 1.1 to 1.9 % | 19 to 24 / 59 to 70 MB | 22 | 0 % | | |
| Live 720p, picture changing every frame, touchpad moving 60/s | 85 % | 102 / 115 MB | 32 | 0 % | 30.1/s, ≤ 1 unacknowledged; PC 8.0 + 2.5 ms a frame | ping median 0.6 ms, worst 12.6; input calls ≤ 0.3 ms |
| Live 1080p, same | 148 % | 175 / 162 MB | 32 | 0 % | 29.9/s; PC 12.6 + 4.8 ms | ping median 0.6 ms, worst 2.1 |
| Live 1080p, acknowledgements 200 ms late (slow Wi-Fi) | 65 % | 174 MB | 32 | 0 % | 13.2/s, never more than 3 in flight | ping ≤ 0.9 ms |
| No acknowledgements for 10 s (stalled Wi-Fi) | 7 % | flat (175 → 174 MB) | | | 12 frames in 10 s: 3, then 3 more from a key frame every 3 s | |
| Acknowledgements back | | | | | 30 frames/s again at once | |
| Live stopped (preview open) | 0.5 % | 40 / 91 MB | 17 | 0 % | | |
| 60 start/stop cycles (before → after 30 → after 60) | | private 40 → 47 → 45 MB; handles 691 → 690 → 688 | 17 → 23 → 22 | | every start gave a frame, every stop a `stopped` | |
| Connection dropped mid-Live (1080p) | 0.0 % | 52 / 100 MB | 18 | | session ended, Live with it | |

- **What costs the CPU** is the software encoder on a picture that changes everywhere: alone it takes about 16 ms of
  CPU per 720p frame and 39 to 45 ms per 1080p frame, spread over its threads (`LiveBenchmark`), i.e. about half a
  core and 1.2 to 1.3 cores at 30 frames a second. In the dry run the synthetic pattern is drawn inside "source +
  convert", so those milliseconds overstate a real capture's conversion. These rows are therefore the **worst case**
  (every pixel changing, like full-screen video), not typical desktop use.
- **The real desktop** (`LiveBenchmark` with `COMPANION_SCREEN_CAPTURE_TESTS=1`, in memory only, numbers only; the
  owner asked for Live's resource use): Desktop Duplication works with the display on. With a still desktop, over 20 s
  at each quality: 1 to 2 frames (the key frame and one change), **2 % of one core**, GPU 0 % (peak 0.2 %), private
  memory +12 MB (720p) and up to +125 MB at 1080p while the stream is open (capture and encoder buffers), released when
  it closes. Busy real-desktop numbers weren't taken: that would mean moving things on the owner's screen. Expect
  between the still and the synthetic rows, in proportion to how much of the screen changes.
- **GPU:** Desktop Duplication's copy is the only GPU work (the encoder is software): not measurably above 0 % on a
  still desktop; the dry run uses none.
- **Released when stopped:** CPU back to idle at once; private memory 175 → 40 MB; threads 32 → 17. No growth over 60
  start/stop cycles (the small rise after the first cycles is the runtime's thread pool and heap, flat afterwards).
- **Input stays responsive:** with Live at full load the touchpad's moves were applied as they came (each input call
  under 0.3 ms), pongs answered in under a millisecond typically and 13 ms at worst. The host's stall monitor saw one
  39 ms hiccup in one 30 s phase (720p; not repeated at 1080p): likely a garbage collection, as each frame is a new
  buffer. Not noticeable for a pointer; recorded here in case the iPhone shows otherwise.
- **No accumulation:** never more than 3 frames unacknowledged in any phase; a stalled connection costs at most a frame
  a second and no memory; recovery is immediate.
- **30 minutes of Live** (1080p, changing every frame, touchpad moving; 2026-11-24, `measure:live --long 30`): 30 frames
  a second throughout, ping median about 0.5 ms; private memory a sawtooth between 172 and 204 MB (the garbage
  collector), no upward trend; handles flat; 51 MB after stopping. On battery the laptop throttled itself to about 43 %
  and Live gave way to about 18 frames a second, not to a worse picture.

### Supported devices and browsers

| | |
|---|---|
| Phone | iPhone or iPad with iOS/iPadOS 16.4 or later (WebCodecs `VideoDecoder` with H.264); the Home Screen app or Safari over HTTPS. Desktop Chrome and Edge (used by the checks) also work. Without WebCodecs, Live says it isn't supported here; pictures still work. |
| Connection | HTTPS only (Trusted or Local HTTPS); over the development HTTP transport there is no Screen Preview at all |
| PC | Windows 10 or 11 with Media Foundation's H.264 encoder (every edition except "N" without the Media Feature Pack, where Live says it is unavailable). Desktop Duplication needs the display on; when it is refused (display off) Live falls back to GDI (about 8 frames a second). |
| Seen working | The owner's iPad (2026-11-23): Live at 720p and 1080p, steady sharpness, tap to click. The owner's iPhone: Live (earlier build); the rest of M2.2 still to be checked there. |

### Hardware acceleration (investigated, left off)

On the development PC Media Foundation lists three hardware H.264 encoders:

- **NVIDIA H.264 Encoder MFT:** it doesn't even activate (0x8000FFFF). The MX450 appears not to expose a usable
  encoder unit; an unsupported configuration of this hardware, not something Companion can fix.
- **Intel Quick Sync Video H.264 Encoder MFT** (listed twice; Iris Xe, driver 31.0.101.4502 of June 2023): it accepts
  the media types, takes a frame (METransformNeedInput, ProcessInput), announces output (METransformHaveOutput) and
  then fails that `ProcessOutput` with E_UNEXPECTED, in every variant tried: with its own D3D11 device on the Intel
  adapter (confirmed to be DXGI adapter 0) and texture input, with no device and system-memory input, with and without
  the rate-control settings, with the texture also bound for video encoding, with timestamps from zero instead of the
  clock. The software encoder works through the same code (same structures and calls), so the shared parts are right.
  **Conclusion:** most likely a driver problem (or an undocumented requirement of this driver version), not missing
  hardware: Iris Xe has a Quick Sync H.264 encoder. A newer Intel driver might change this; untested.

The software encoder is fast enough here (16 ms of CPU for a fully changed 720p frame, nothing for an unchanged one), so
hardware encoding stays an opt-in experiment (`COMPANION_LIVE_HARDWARE_ENCODER=1`), off by default. Turning it on by
default would need a PC where it demonstrably works, its own quality tests (hardware encoders keep a bit-rate mode,
whose decay §17 describes), and a fallback when it fails mid-stream. `LiveBenchmark` now lists every hardware
encoder's problem, not just the last one's.

### Remaining limits

- **CPU on full-screen motion:** about a core at 1080p30 when the whole screen changes (a full-screen video). 720p
  costs about half as much; a still or mostly still desktop almost nothing.
- **Bandwidth follows the content:** a large change is one large frame; on weak Wi-Fi the frame rate drops (by design)
  and a key frame can take a moment longer to arrive.
- **TCP:** a lost packet delays the frames after it until it's resent; no queue forms, but motion can stutter on a
  lossy link. (WebRTC would trade that for a much larger system; not justified for one home network.)
- **Time of check to time of use** for clicks (§15): a change inside the same window between picture and tap.
- **Rotated displays** in Live: implemented, untested. **Several displays:** one at a time.
- **GDI fallback** (display off): about 8 frames a second and about 20 % of a core while Live is on.
- **Not measured over real Wi-Fi from the PC side**: the iPhone's footer (Settings › Developer › diagnostics) shows
  frames a second, decode time, the PC's times, bit rate and round trip.
