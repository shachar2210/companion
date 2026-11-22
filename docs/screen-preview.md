# Screen Preview (M2.1)

See what the PC shows from the iPhone, without walking to it. A **picture**, refreshed on a tap or about once a second:
not a video stream, not a remote desktop. The touchpad stays the main way to use Companion; Screen Preview is one tap
away in the status bar and closes back to it.

Status: built and checked by machine (unit, session, desktop UI and browser tests, dry run), and the real Windows capture
once in an opt-in test. **Not yet tried on a real iPhone, or end to end in the running app**: see
[§9](#9-what-still-needs-a-real-iphone).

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
| Windows capture | `src/host/Companion.Windows/Screen/Win32ScreenCapture.cs`, `JpegEncoder.cs` | Displays, GDI copy, pointer, lock detection, JPEG |
| Dry-run pictures | `src/host/Companion.Host/DryRunScreenCapture.cs` | A numbered test pattern of two pretend displays (never the real screen) |
| Per-session logic | `src/host/Companion.Host/ScreenPreview.cs` | `ScreenPreviewService` (one per host: switch, one capture at a time, who is viewing) and `ScreenPreviewSession` (one per connection: open, capture, close, stop) |
| Socket | `src/host/Companion.Host/ControlConnection.cs` | Routes the three messages; sends binary parts (`IScreenChannel`); stops the preview on every end path |
| Host wiring | `CompanionServer.cs`, `CompanionServerOptions.cs`, `HostRuntime.cs` | Feature only with a screen source; `HostStatus.ScreenViewer`; notices; CSP `img-src blob:` |
| Desktop | `Companion.Desktop/SettingsPages.cs`, `Presenters.cs`, `TrayPresenter.cs`, `TrayApplication.cs`, `DesktopSettings.cs` | The switch (saved in `desktop.json` as `screenPreview`), the Overview row, the tray line, Activity |
| Phone state | `src/web/src/screenPreview.ts` | `ScreenPreviewClient`: one request at a time, Auto Refresh, assembling parts, blob URLs |
| Phone zoom math | `src/web/src/screenView.ts` | Fit, pinch, pan, double tap, rotation (pure functions) |
| Phone UI | `src/web/src/components/ScreenPreview.tsx`, `StatusBar.tsx`, `App.tsx`, `styles.css` | The overlay, the status bar button, background handling |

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
- **Size:** the long side is at most 1920 pixels (`ScreenCaptureLimits.Default`); larger displays are scaled down
  *while copying*, so a full-size copy of a 4K display never exists in memory. JPEG quality 70. A picture over 4 MiB is
  refused (`too_large`), never sent.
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
screen.capture {id: 1, display: 0} ──▶  worker: capture + JPEG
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

Rate limits: Screen Preview's requests draw from their own budget (burst 10, 4 a second; more closes the session with
4008, which releases every button), so they can never use up what the touchpad needs. One capture at a time per
session (`busy` otherwise) and one at a time on the PC.

## 6. On the iPhone

- **Opening:** the monitor button in the status bar, beside Settings, shown only when the session has the `screen`
  feature. It ends a drag lock and leaves keyboard mode first, like a panel, so nothing stays held underneath.
- **The overlay** covers the app (the touchpad underneath gets no touches) and repeats the connection in a word in its
  header: Close, Screen, Auto, Refresh; a display selector when the PC has more than one; the picture; a footer line
  (display, size, the time it arrived).
- **Zoom and pan:** pinch zooms around the fingers, one finger pans, a double tap zooms 2.5× there or back to the
  whole picture. The picture always keeps its aspect ratio and never shows an empty margin when zoomed. A new picture of
  the same display keeps the zoom (so Auto Refresh never pulls the view away); another display starts whole; rotating
  keeps the zoom and the middle.
- **States:** opening, getting the picture, and each problem in plain words (off on the PC, locked, no display, too
  large, no answer in time, not connected). Over an older picture, a line says it is older, so it never passes for a
  new one. The Refresh button turns into a spinner while a picture is on its way.
- **Auto Refresh:** off whenever the preview opens. When on, the next request starts at least 1 s after the previous one
  started and only once its answer arrived: a slow picture is skipped past, never stacked. It stops at once when the
  preview closes, the connection drops, or the app goes to the background (and says so); it stays off until tapped again.
- **Memory:** one picture at a time as a `blob:` URL, revoked when replaced or closed. Nothing is stored; the service
  worker never sees pictures (they arrive on the WebSocket, and `blob:` URLs never reach it).

## 7. Performance

- **PC, idle:** nothing. No timer, hook or thread exists for Screen Preview until a phone asks for a picture.
- **PC, per picture:** one GDI copy and one JPEG encode on a worker thread: 92 ms for the first 1920 × 1080 picture on
  the development PC, including first-use start-up (later pictures are faster; scaling a 4K display down costs more). Memory: the DIB (about 8 MB at 1920 × 1080) and the
  JPEG, freed after each picture.
- **Network:** a desktop at 1920 × 1080, quality 70, was 178 KB on the development PC; expect 150 to 400 KB, more for
  photo-heavy screens.
  With Auto Refresh at one a second that is roughly 1 to 3 Mbit/s on the home Wi-Fi.
- **To tune after the iPhone test:** the size cap and quality (`ScreenCaptureLimits.Default`), the Auto Refresh pace
  (`SCREEN_AUTO_REFRESH_MS`, in the fixtures as `autoRefreshMs`). These are estimates until measured on the owner's PC.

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
- **Web:** the contract, `screenPreview.test.ts` (no stacking, Auto Refresh pacing and stops, timeout and late parts,
  busy retry, switch off and on, refusals, display choice, broken parts, close mid-picture, disconnection),
  `screenView.test.ts` (fit, pinch, limits, pan, double tap, rotation), and `connection.test.ts` (binary routing only
  with the feature, reopening after a reconnection).
- **Browser check** (`npm run check:browser -- --local-https`, dry run, loopback): open, the picture fitted 16:9 and
  centered, the PC's "viewing" notice, pinch and pan without input reaching the PC, Refresh keeps the zoom, Auto Refresh
  about once a second, stopping in the background and staying off on return, display 2, Close lets go of the picture.
  The layout with two displays and with one (the check trims the PC's display list on the page's socket, so the real
  code renders the one-display layout), each upright (390 × 844), turned (844 × 390) and shorter (390 × 560): the
  picture's box is at least 150 px and most of the space between the header and the footer, the footer is one line
  under it and on screen, and the picture keeps its aspect ratio, fits and is centered. Over HTTP the button stays
  hidden. Screenshots `14b` to `14g`.
- **The real capture, opt-in** (`RealScreenCaptureTests`, `COMPANION_SCREEN_CAPTURE_TESTS=1`, only when the owner asks):
  copies the real screen into memory and checks only the JPEG header, the size (physical pixels, within the limits, the
  display's own size when it fits), the aspect ratio, scaling to 640 px and the fallback display; nothing is saved,
  shown or sent. Run once on the development PC (2026-11-22, the owner asked for the capture to be tested): one
  1920 × 1080 display, captured whole as a 178 KB JPEG in 92 ms including first-use start-up; 640 × 360 at 37 KB.
  Everything else uses fakes and the dry run's pattern, so no regular test copies the real screen.

## 9. What still needs a real iPhone

The owner's checks, in order:

1. The switch: off by default; a paired iPhone opening Screen Preview sees "Screen Preview is off on your PC".
2. On: the picture is the real desktop, sharp enough to read text when zoomed, the pointer visible, colours right, the
   right display with two monitors, and a scaled display (125 %, 150 %) captured whole.
3. The PC shows the iPhone as viewing (Overview, Settings, tray tooltip, Activity), and stops when the preview closes;
   unticking the switch stops it at once on the iPhone.
4. Pinch, pan and double tap feel right in the Home Screen app, and never move the PC's pointer.
5. Auto Refresh: the pace feels right (about once a second), the touchpad still feels as before right after closing,
   and the iPhone and PC stay cool. Background the app: it stops; come back: one fresh picture, Auto off.
6. Lock the PC (Win+L): "Your PC is locked". A UAC prompt: the same while it shows.
7. Picture sizes and timing on the home Wi-Fi (Settings › Developer › latency while Auto Refresh runs).

## 10. Limits and trade-offs

- **Pictures, not video:** about one a second at most; fast motion looks like a slideshow, on purpose.
- **GDI's view of the screen:** what Windows composes for screen copies. Hardware-overlay video and DRM-protected
  content may show black; some games in exclusive fullscreen may not be captured.
- **No input through the picture:** tapping the picture never clicks the PC. Controlling the PC stays the touchpad's job.
- **One viewer:** Companion has one session in control at a time, so one phone views at a time.
- **JPEG:** small text can blur at quality 70; zooming helps, and the quality is one constant to raise if the iPhone
  test shows it is needed.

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
