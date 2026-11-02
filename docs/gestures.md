# Touchpad gestures

Implemented by the pure recognizer in [`src/web/src/gestures.ts`](../src/web/src/gestures.ts) (unit
tests in `gestures.test.ts`) and checked in real Chromium by `npm run check:browser`.

| Gesture | Result on the PC |
|---|---|
| One finger moves | Pointer motion (speed and acceleration from Settings; unchanged since M0) |
| Tap | Left click, sent once the double-tap window (220 ms) has passed |
| Tap, tap | Double click (a triple tap gives three clicks) |
| Tap, then touch and **move** | Drag: left button pressed, held while the finger moves, released when it lifts |
| Two-finger tap | Right click (immediately) |
| Two fingers move together | Scroll, locked to the dominant axis |
| Two fingers spread / pinch | Zoom in / out in whole steps |
| Three or more fingers | Ignored |

The Left and Right buttons and **Drag lock** still work as before. A tap while drag lock is on ends the
drag lock. A tap-drag that starts while drag lock holds the button takes over that hold.

## Double-tap-and-drag: the timing tradeoff

A drag has to start as a **single** press. If the first tap had already clicked, Windows would see
click + press as a *double click*. A title-bar drag would then maximize the window instead of moving it,
and a text drag would select whole words.

So with **Double-tap to drag** on (the default), a single tap's click waits up to 220 ms in case a
second touch follows:

- **No second touch:** one click, about 0.2 s after the tap.
- **Second touch nearby, lifted without moving:** a double click, so double clicks still work, even with a slow second tap.
- **Second touch moves past the 8 px tap slop:** press, drag, then release when the finger lifts. The press
  happens at the original position, before any motion.
- **Second touch lands far away (more than 48 px), or two fingers land:** the first tap is a plain click, then normal handling.

Turning **Double-tap to drag** off in Settings restores instant clicks; Drag lock and the buttons remain for dragging.

Safety: cancelling a touch (`pointercancel`, for example Control Center) during a drag ends it and
releases the button. Lost pointer capture is treated the same. Disconnect, page hide and window blur
release everything, as in M0.

## Pinch-to-zoom: the Windows mapping

A pinch becomes zoom **steps**: each time the finger spread changes by 20%, one step is sent. The
host turns each step into **Ctrl + one mouse-wheel notch**, the zoom shortcut of browsers, Office,
VS Code, Explorer, PDF and image viewers. Implementation details:

- **Atomic batch.** Each message is one `SendInput` batch: Ctrl↓, one notch per step, Ctrl↑. Windows never
  interleaves a batch with other input, and no key stays held between messages, so zoom cannot leave Ctrl stuck.
  If Ctrl is already down (e.g. on the keyboard), it is left alone.
- **One notch per step.** Some apps (Chromium-based ones) zoom one level per wheel *event* whatever its
  size, so fractional notches would zoom erratically.
- **Hysteresis.** The spread must move a full step past the last emitted level, so finger jitter at a
  boundary cannot flicker the zoom in and out.
- **Pinch vs scroll** is decided once, when the fingers start moving: a pinch when the distance between
  the fingers changes at least 1.5 times as much as their common position. The decision holds until the
  fingers lift, so scrolling never zooms by accident and a pinch never scrolls. The page itself never
  zooms: `touch-action: none` on the pad, and Safari's `gesturestart`/`gesturechange` events are cancelled there.

**Limitations of Ctrl+wheel**

- Zoom is stepwise (app-defined steps, e.g. 100 → 110 → 125%), not continuous like a precision touchpad pinch.
- The zoom centers on the **mouse pointer** (or the app's own choice), not between your fingers.
- Only apps that implement Ctrl+wheel zoom react. Some use it for something else: Explorer changes icon
  size, and a few apps ignore it.
- Each step briefly presses Ctrl. Tools that react to a lone or double Ctrl press can trigger, for example
  PowerToys "Find My Mouse" or the Windows option "Show location of pointer when I press the CTRL key".
- Elevated (admin) windows don't accept injected input (UIPI).

Continuous, finger-centered zoom would need Windows touch injection (`InjectTouchInput`) or a virtual
precision-touchpad driver. Both are much larger changes with their own side effects (synthetic touch
visuals, moving the real cursor), so they're left for later.

## Tests covering conflicts

`gestures.test.ts` covers:

- Taps: a delayed click, instant clicks when the setting is off, and taps not nudging the pointer.
- Double, slow-double and triple taps.
- Drags: tap-drag, press-and-think-then-move, extra fingers during a drag, and a cancelled drag still
  releasing the button.
- A second touch far away, or after the window has passed.
- A tap followed by a two-finger scroll.
- The two-finger family: right click, scroll, scroll with converging fingers (never zooms), pinch
  in and out, hysteresis, pinch never turning into scroll, lifting one finger after a scroll.
- Pointing then adding a finger, and three fingers.
