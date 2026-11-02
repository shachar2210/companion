# Touchpad gestures

Implemented by the pure recognizer in [`src/web/src/gestures.ts`](../src/web/src/gestures.ts) (unit
tests in `gestures.test.ts`), checked in real Chromium by `npm run check:browser`, and on Windows by
the host's input layer (`src/host/Companion.Windows/Input`).

| Gesture | Result on the PC |
|---|---|
| One finger moves | Pointer motion (speed and acceleration from Settings; unchanged since M0) |
| Tap | Left click (immediately in the default **Instant** mode) |
| Tap, tap | Double click (a triple tap gives three clicks) |
| Tap, then touch and **move** | Drag: left button held while the finger moves, released when it lifts |
| Two-finger tap | Right click (immediately) |
| Two fingers move together | Scroll, locked to the dominant axis |
| Two fingers spread / pinch | Zoom in / out in whole steps |
| One finger slides vertically in the **scroll zone** (optional) | Scroll, without moving the pointer |
| Three or more fingers | Ignored |

The Left and Right buttons and **Drag lock** still work as before. A tap while drag lock is on ends the
drag lock. A tap-drag that starts while drag lock holds the button takes over that hold.

## Tap and drag modes (Settings › Tap and drag)

The core constraint: when a tap ends, nobody can know whether a second touch will follow to start a
drag. So a design can either click **now** (and a tap-drag then follows a real click), or **wait**
(and every click arrives late). There is no third way that both clicks instantly and never clicks
before a drag.

| Mode | Single tap | Double tap | Tap, then touch and move |
|---|---|---|---|
| **Instant** (default) | Click immediately | Two immediate clicks = double click | The tap's click, then a drag press (see below) |
| **Exact** | Click after ~220 ms | Double click | One press exactly where you tapped, with no click first |
| **Off** | Click immediately | Double click | Not a drag; use Drag lock or the Left button |

Measured in the browser check (Chromium, loopback): Instant clicks reached the host in about 30 ms,
Exact clicks in about 240 ms.

### How Instant keeps the drag from becoming a double click

Windows decides double clicks itself. A press counts as the second click of a double click when it
comes within the **double-click time** (Mouse settings, 500 ms by default) **and** inside a small
rectangle around the previous press (`SM_CXDOUBLECLK` × `SM_CYDOUBLECLK`, 4 × 4 px by default). After
an instant click, the drag's press would meet both conditions: a title bar would maximize instead of
moving, and text would be selected word by word.

So when the host is asked to start a drag (`input.drag_start`), it checks those conditions **using
the live Windows settings** (`GetDoubleClickTime`, `GetSystemMetrics`, read on every drag). If they
apply, it:

1. Moves the pointer just outside the double-click rectangle (half the rectangle + 2 px), sideways to
   the drag direction, on the same monitor.
2. Presses there.
3. Moves the pointer straight back. The drag's first motion follows at once.

So apps see the drag begin a few pixels to the side of where you tapped (see the review below). If a
press could not form a double click (a later or distant press, or Exact mode without a preceding
click), the host presses exactly where the pointer is.

### Review of the Instant approach

| Concern | Assessment |
|---|---|
| Windows settings | Double-click time and rectangle are read from Windows on every drag, not hard-coded. A slow double-click setting or a larger rectangle (accessibility) is honored. Only the 2 px margin and a 50 ms timing tolerance are fixed (the host's clock and Windows' input timestamps are read at slightly different moments; an unneeded step aside is harmless). |
| Screen edges | Clamped positions are checked after moving. If one side is off-screen (or inside a `ClipCursor` area), the mirrored side is used. If neither works, the press happens exactly where the user is (and may then be a double click). |
| DPI | Windows does not scale these rectangles with DPI: on the dev PC (125%), `GetSystemMetricsForDpi` reports 4 × 4 for both the double-click and the drag rectangle at every DPI from 96 to 288. The host is DPI-unaware and works in logical pixels, which are never smaller than physical ones (4 logical px = 5 physical at 125%, 8 at 200%), so the step always clears the rectangle. Positions are verified after moving, in the same coordinates. At fractional scaling, moving back may land 1 physical pixel off. |
| Multiple monitors | The step stays on the monitor where you tapped. Near an edge shared with another monitor, a step across it would press on that monitor's windows; the host treats it like a screen edge and uses the other side. Not tested on multi-monitor hardware. |
| Small targets | The press lands ~4 px to the side (5 px at 125%). That suits splitters, window resize edges and slider thumbs, which extend sideways to the way you drag them (a splitter dragged left or right is tall). It can miss very thin targets dragged along their length: a collapsed 2-3 px overlay scrollbar, or a horizontal text drag that started on the very edge of a line (the selection then starts on the neighboring line). |
| Text selection | Character by character from where you tapped (see the previous row for the line-edge case) in apps that follow Windows' rule. That includes web pages: Chrome counts clicks in pages with a fixed 500 ms / ±2 px rule. Apps that count clicks themselves with a wider radius select by word on a quick tap-drag. Chrome's and Edge's own text boxes, such as the address bar, count any press within 8 px as a double click (Chromium's `SelectionController`); the owner saw this on the device. Qt and GTK apps (5 px by default) are probably affected too; not tested. Waiting half a second before moving, or Exact mode, avoids it. |
| **The click before a drag** | Inherent to clicking instantly. A tap-drag on something that acts on click runs that action first: a link navigates, a button or checkbox fires, a taskbar or Start item opens, Explorer in single-click mode opens the item. Harmless for title bars, files and icons, text, cells and scrollbars. **Use Exact mode, Drag lock or the Left button to drag such items.** |
| Apps see the offset | The press is ~4 px to the side, then the pointer moves back (more than Windows' 4 × 4 drag rectangle, so the drag starts at once; the finger's motion follows anyway). A moved window can end up those pixels off from where an exact press would leave it, and a drawing app adds a short tick to the stroke. Hover effects may flicker for a frame. |

### Alternatives considered

| Alternative | Why not (now) |
|---|---|
| Shorter delay in Exact mode | Still a delay, and slower tap-drags would be missed. |
| Press immediately, release after the window | Exact drags with instant *press* feedback (focus, caret, selection), but buttons and links act on release, so they still wait ~220 ms. A candidate to make **Exact** more responsive later. |
| Wait out the double-click time, then press at the exact spot | No offset, but a quick tap-drag would stall for up to the double-click time (500 ms by default, longer with a slower setting) before anything moves. |
| A larger step (9 px or more) | Would also clear Chrome's text boxes and Qt/GTK apps, but the press would often land on the neighboring line of text or miss thin targets. |
| Future-dated press timestamp (`MOUSEINPUT.time`) instead of moving the pointer | No position change at all, but relies on undocumented Windows behavior and puts message times out of order for apps. Not worth the risk without proof on real hardware. |
| Touch-and-hold to drag (no tap first) | No click before a drag, but a different gesture, and accidental drags whenever a finger rests still before moving. |
| Instant click, plain second press | Windows sees a double click: title bars maximize, text selects by word. |

**Recommendation:** keep **Instant** as the default, because responsive clicks matter on every tap
while tap-drags on click-sensitive targets are rare. Keep **Exact** for users who drag links or
taskbar items, and consider the press-now/release-later variant for Exact later. The Instant
implementation stays as it is, with three targeted fixes from this review: the exact-position
fallback, the timing tolerance and the same-monitor check. An opt-in test checks it against real
Windows (below).

## Scroll zone (Settings › Scroll zone)

Off by default. When set to Left or Right, a subtle strip appears along that edge. Width (24-72 px)
and scroll speed are adjustable; natural scrolling applies as for two fingers.

- A touch that **starts** in the strip and moves mostly vertically scrolls, and the pointer does not move.
- A tap in the strip is a normal click, and a mostly sideways movement is normal pointing. The strip
  costs no touchpad area for those.
- A touch that starts outside the strip keeps pointing when it slides into it.
- A second finger turns a touch that started in the strip into a normal two-finger gesture. Extra
  fingers during a zone scroll are ignored.
- A tap-drag sequence (tap, then touch) takes precedence over the strip.

## Pinch-to-zoom: the Windows mapping

A pinch becomes zoom **steps**: each time the finger spread changes by 20%, one step is sent. The
host turns each step into **Ctrl + one mouse-wheel notch**, the zoom shortcut of browsers, Office,
VS Code, Explorer, PDF and image viewers.

- **Atomic batch.** Each message is one `SendInput` batch: Ctrl↓, notches, Ctrl↑. Windows never
  interleaves a batch with other input, so Ctrl cannot be left held. A Ctrl already held on the keyboard
  is left alone.
- **One notch per step**, because some apps (Chromium-based) zoom one level per wheel event.
- **Hysteresis** stops jitter at a step boundary from flickering the zoom.
- **Pinch vs scroll** is decided once per gesture (pinch when the finger distance changes at least
  1.5 times as much as their common position). The page itself never zooms.

**Limitations:**

- Zoom is stepwise, and centers on the mouse pointer rather than between your fingers.
- Only apps with Ctrl+wheel zoom react.
- The brief Ctrl press can trigger tools that react to Ctrl, such as PowerToys "Find My Mouse".
- Elevated windows don't accept injected input.

## Tests covering conflicts

- **`gestures.test.ts`**, both tap modes:
  - Taps: the delayed or immediate click; taps not nudging the pointer.
  - Double, slow-double and triple taps.
  - Drags: tap-drag carrying its direction, press-think-move, extra fingers during a drag, and a
    cancelled drag still releasing the button. Switching modes while a tap waits.
  - Second touches that land far away or after the window.
  - A tap followed by a two-finger scroll.
  - Two-finger gestures: right click, scroll with converging fingers never zooming, pinch in and
    out, hysteresis, a pinch never turning into a scroll.
  - Scroll zone: vertical scroll, tap, sideways pointing, entering from outside, a second finger,
    extra fingers during a zone scroll, and tap-drag taking precedence.
- **Host tests:** the drag-press planner against the double-click time and rectangle (custom settings,
  boundary tolerance, larger rectangles); drag presses tracked and released like any press, including
  on a dropped connection.
- **Opt-in real-Windows test** (`COMPANION_WIN32_INPUT_TESTS=1`, see development.md). It opens a small
  window under the pointer and clicks only inside it. It checks that a plain second click there *is* a
  double click (so the check means something) and that the Instant drag press right after a click is *not*.
  It passes on the dev PC (Windows 11, 125%, one monitor, default double-click settings). It cannot
  cover multiple monitors, or apps that count clicks themselves.
