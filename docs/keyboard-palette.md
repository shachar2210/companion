# Keyboard mode: one row and a palette (after M1.7)

Date: 2026-11-07. Branch `keyboard-ux-refinement`, from `m1.7-first-run-release` (`8a37889`). Phone app only:
no protocol, host, pairing or desktop change.

## What changed

**Before:** keyboard mode had the text field row, plus a permanent row of ten keys:
- Esc, Tab, Ctrl, Alt, Shift, Win and the four arrows;
- modifiers that could stay armed or locked.

The … sheet covered the whole touchpad, inset by 4 px, so strips of the pad showed around it, and the pad
underneath couldn't be used.

**Now:**

```
┌─────────────────────────────┐
│ Shortcuts Keys F1–F12 Media ✕│  ← the palette, only while … is on:
│ [Ctrl] [Alt] [Shift] [Win]   │     as tall as its page, at the top
│      (Ctrl + next key)      │     (the hint only while one is armed)
│ Esc Tab ←  ↑  ↓  →  Del      │
│ Home End PgUp PgDn Ins …     │
├─────────────────────────────┤
│                             │  ← the touchpad: the rest of the area,
│          touchpad           │     working the whole time
│                             │
└─────────────────────────────┘
 ● [● Type for the PC    ][…][Done]   (the row spans the touchpad's width)
```

- **One row:** the text field (with the connection dot inside it), … and Done, all 44 px tall and spanning
  exactly the touchpad's width. No permanent key row.
- **Even spacing:** the palette, the touchpad and the row share one gap (10 px; 6 px while typing or on a
  short screen).
- **The palette (…):** sits at the top of the touchpad's area, a sibling of the touchpad, never over it.
  - **Size:** the pad area becomes a column. The palette is as tall as its page needs, and the touchpad takes
    the rest.
  - **Limit:** the palette never grows past what leaves the touchpad 34 % of the area (at least 64 px, at most
    140 px). A longer page scrolls inside the palette.
  - **Fit:** same width and corners as the touchpad, 6 px between them.
  - **Touches:** no backdrop. A touch on the pad is a pad touch.
- **Typing:** with the keyboard open on a 392 px visible area, the touchpad gets 330 px instead of 280.

## Where the special keys are

| Key | Where |
|---|---|
| Esc, Tab, ← ↑ ↓ →, Del, Home, End, PgUp, PgDn, Ins, PrtSc, Menu | Palette › **Keys** (Esc, Tab and the arrows first; Tab, the arrows and the editing keys repeat while held). Also in the Actions panel's Keys page |
| Ctrl, Alt, Shift, Win for the next key | Palette › **Keys** and **F1–F12**, above the keys (keyboard mode only) |
| F1–F12 | Palette › **F1–F12** |
| Start, Desktop, Task view, Switch app, Task Manager, Copy, Paste… | Palette › **Shortcuts**, one tap each (unchanged) |
| Media keys | Palette › **Media** |
| The app's own actions (VS Code, Chrome, Ableton) | The first palette page, when a profile is active (unchanged) |

## The Win key: what happened, and the fix

**The cause:** the strip's ⊞ key had two hidden behaviors.
- **A tap** armed Win for the next key. Nothing is sent until that key, so on its own a tap "did nothing". It
  then silently turned the next typed letter into a Win shortcut.
- **A long press (500 ms)** held Win down on the PC (`input.key_hold`). The next tap released it. A Win press
  and release with nothing in between is what Windows treats as "open Start". So Start opened only when a
  press lasted longer than half a second.

Neither was a host bug. Every end path still releases held modifiers, masked so that a lone Win or Alt
release never opens Start.

**The fix:**
- **Start** is one tap in Shortcuts, as before. It sends Win pressed and released alone in one batch, which is
  reliable.
- **No button can hold a modifier down any more** (no long press).
- **An armed Win alone** shows the hint "Win + next key (Start: Shortcuts)".

## How modifiers work now

- **Arming:** tap Ctrl, Alt, Shift or Win (four equal buttons) to arm it for the next key; it's outlined, and a
  line under the row says what will happen ("Ctrl+Shift + next key"). That line is there only while something
  is armed. Tap again to disarm. There is no lock and no hold.
- **The next key:**
  - a key pressed in the palette, or a letter typed on the iPhone keyboard, goes out with the armed modifiers
    as one chord;
  - then they all end.
- **With only Shift armed:** typed text goes out as typed (the iPhone has its own Shift), and that ends Shift
  too.
- **What also disarms them:**
  - a shortcut (it never combines with armed modifiers);
  - closing the palette;
  - Done (leaving keyboard mode);
  - losing the connection.
- **Nothing is held on the PC because of them.** The protocol's `input.key_hold` and its release guarantees
  are unchanged; the phone just no longer offers a button for it.

## Tests

- **Web unit tests** (vitest):
  - modifiers toggle with no lock;
  - one key per arming, typed text and shortcuts end it;
  - closing the palette and disconnecting disarm;
  - Start is the lone-Win shortcut, never combined with an armed Win;
  - Win plus a palette key;
  - the Keys page holds every key the strip had, with the same repeat behavior;
  - the modifiers appear on the Keys and F1–F12 pages only;
  - the hint text.
- **Browser check** (headless Chrome, dry-run host on loopback, HTTPS):
  - one row and no key row; the 330 px touchpad above the keyboard;
  - the palette at the top, exactly as wide as the touchpad, with the touchpad below taking the rest;
  - with it open, the touchpad still moves the pointer and clicks;
  - palette buttons send no pointer input;
  - the palette's height follows each page, and the touchpad follows it;
  - Esc, Tab and the arrows reach the PC and keep the field focused;
  - armed Ctrl plus "c" is Ctrl+C once;
  - Start in one tap ends an armed Win;
  - F5 and Media work;
  - closing gives the pad its area back and disarms;
  - landscape: the touchpad keeps its minimum and the page scrolls inside the palette;
  - the Actions panel's Keys page has Esc and no modifiers.

No test injects real input: the host is a dry run.

## Your iPhone (checklist §8m)

See [iphone-safari-test-checklist.md](iphone-safari-test-checklist.md#8m-keyboard-mode-one-row-and-the-palette).
