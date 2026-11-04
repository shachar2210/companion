# S2b: compact layout test (keyboard and touchpad together)

Status: **run on the owner's iPhone on 2026-11-04** ([results](#results-2026-11-04)); keyboard mode is
built on them ([m1.2-keyboard.md](m1.2-keyboard.md)). Development only; the page stays available
for re-runs.

S2 showed that with the keyboard open, Safari scrolled the touchpad off the screen, so scenario 15
couldn't be tested ([s2-results.md](s2-results.md)). This prototype uses the layout approved for the
experiment:
- **While the text field has the focus**, the whole app is pinned to the area Safari leaves visible
  above the keyboard. The touchpad takes whatever height the text field and the key strip leave.
- **Expected sizes:** about 253 px of touchpad when 365 px are visible, as on your iPhone in S2, and
  about 193 px with the taller emoji keyboard.
- **Too little room:** the pad is hidden below 120 px of pad, and in landscape only the text field stays.

**The question it answers:** can you use a compact touchpad while typing, without the keyboard closing?
- If yes, the keyboard UI keeps it.
- If not, the fallback is the one-tap keyboard/touchpad toggle.

## Results (2026-11-04)

**Your summary:** the touchpad and the iPhone keyboard can be on screen together. Tapping (clicking)
on the touchpad closes the keyboard, which you don't consider a blocker. The prototype layout isn't
polished.

**The recording** (your saved run, kept local in `%LOCALAPPDATA%\Companion\s2-lab`, outside Git):

| What happened | Keyboard |
|---|---|
| Focus: the visible area shrank to 392 px (Safari scrolled 303 px), leaving a 280 px touchpad | opened |
| Two one-finger moves on the pad | stayed open |
| A quick tap (61 ms): the field lost the focus 37 ms after the finger lifted | **closed** |
| After the field was tapped again: four two-finger touches (the scroll and pinch steps) and a 359 ms single touch | stayed open |
| Typing again, and Esc on the key strip | stayed open |
| Emoji keyboard: 305 px visible, Safari's scroll animating from 303 to 327 px; the layout followed frame by frame (193 px pad), then 368 px (256 px pad) | stayed open |
| The close button (⌄) | closed, as intended |

Not recorded: your five yes/no answers. The ⌨ Open keyboard button and landscape weren't tried.

**What it means:**
- **The compact touchpad stays.** Moving, scrolling and pinching work while the keyboard is open.
- **The tap.** Only a quick tap closed the keyboard, after the finger lifted, at the moment iOS emulates
  a mouse after a tap (a press, then a click). That press's default takes the focus. Moves and
  multi-finger touches get no emulation, which matches what you saw. The strip keys cancel that press
  and kept the keyboard open.
  - **The fix:** keyboard mode's touchpad now cancels the emulation too (`touchend` and `mousedown`).
    The gestures run on pointer events, which this doesn't touch.
  - **Unverified on the iPhone:** your device test checks it.
- **The fallback, if a tap still closes the keyboard:** keyboard mode stays, the full touchpad comes
  back with the text field under it, and one tap on the field reopens the keyboard.

A re-run of this page now checks the fix too, because the page uses the app's own touchpad.

## What it does, and what it never does

- **The touchpad works as usual.** It moves the PC pointer, clicks, scrolls and zooms on the PC.
- **The text field and the keys send nothing to the PC.** Typing stays on the phone.
- **The text field follows your iPhone's keyboard settings.** It sets no autocorrect or spell-check
  attribute, and turns off automatic capitalization (your decisions).
- **What it records, between Start and Stop only:**
  - the text field's events, as in S2;
  - when the touchpad is touched and with how many fingers, never where;
  - the key taps and focus changes;
  - the visible-area sizes and the layout applied (the touchpad's height);
  - your five yes/no answers.

  Paste into the field is blocked.
- **Saved only when you tap Save on PC.** It goes over HTTPS to the `--keyboard-lab` folder as
  `s2-layout-<date>-<time>-<n>.json`. The PC console shows a size, never text.

## Before you start (PC, about 2 minutes)

1. Start the host as for S2 (PowerShell, in the repository on branch `m1.2-keyboard`):

   ```powershell
   npm.cmd run dev -- --tls-cert "$env:LOCALAPPDATA\Companion\S1\cert\fullchain.pem" --tls-key "$env:LOCALAPPDATA\Companion\S1\cert\key.pem" --keyboard-lab "$env:LOCALAPPDATA\Companion\s2-lab"
   ```

   The console's `Lab` line now lists the layout test's address as well. If the console says the DNS
   name points to a different address, the PC's IP has changed again; tell me (or run
   `Set-Dynv6Address.ps1`, see [s1-https.md](s1-https.md)).
2. Open **Notepad** with a few dozen lines of any text, click into it, and leave it in front. The
   touchpad's click, scroll and zoom go there. Ctrl+0 resets Notepad's zoom afterwards.

## On the iPhone (about 5–10 minutes)

1. In Safari, open `https://companion-example.dynv6.net:47615/?lab=layout`.
   - You should see **Connected** and **HTTPS**, the touchpad, and a dashed **Layout test · S2b · dev
     only** panel.
   - Hold the phone in portrait, and keep your keyboard settings as you normally use them.
2. Follow the steps. They are also on the panel, and while the keyboard is open a short version is shown
   on the touchpad.
   1. Tap **Start**, then tap the text field. The keyboard opens: **is the touchpad still visible above
      the text field and the keys?**
   2. Type: `hello pad`
   3. Move one finger on the touchpad: the PC pointer moves.
   4. Tap the touchpad once: a click in Notepad.
   5. Scroll with two fingers on the touchpad: Notepad scrolls.
   6. Pinch out, then in, on the touchpad: Notepad zooms in, then out.
   7. Type: `after pad`. **Is the keyboard still open, and does the text still go into the field?**
   8. Tap every key under the field: Esc, Tab, Ctrl, Alt, ⇧, ⊞, ←, ↑, ↓, →. They send nothing.
   9. Switch to the emoji keyboard and back. The touchpad gets shorter, then taller again.
   10. Tap the close button (⌄) right of the text field. The keyboard closes, and the full touchpad
       and the panel come back.
   11. Tap **⌨ Open keyboard** below the keys. Does the keyboard open by itself? If not, tap the text
       field.
   12. Optional: rotate to landscape (only the text field remains), then back to portrait.
   13. Tap the close button (⌄) again, then **Stop**.
3. Tick each of these statements that is true:
   - Touching the touchpad closed the keyboard
   - The touchpad was comfortable to use while typing
   - The screen jumped or flickered (keyboard opening, typing or closing)
   - The text field and the keys were comfortable to tap
   - ⌨ Open keyboard opened the keyboard
4. Tap **Save on PC** and wait for "Saved on the PC."

Made a mistake? Tap **Start** again (or **Discard**) and repeat the run. One good run is enough; a second
one is welcome if the first felt different from normal use.

**Worth noticing**, because the recording can't show it:
- whether the touchpad felt cramped or laggy;
- whether anything jumped when the keyboard opened or closed;
- whether part of the layout ever went under the keyboard or off the top of the screen;
- whether the keys are big enough.

## After the run

1. Stop the host with **Q**.
2. Tell me "S2b done", plus anything the five answers don't capture (for example "usable but cramped",
   or "it jumped when the keyboard opened").
3. I'll read `%LOCALAPPDATA%\Companion\s2-lab\s2-layout-*.json` and report whether the compact touchpad
   kept the keyboard open. The first run decided the keyboard UI ([results](#results-2026-11-04)).

## Troubleshooting

| What you see | Why, and what to do |
|---|---|
| Safari can't open the page | The PC's IP may have changed: check the host console's DNS line (see "Before you start") |
| "Saving needs the secure HTTPS connection to your PC, and a host started with --keyboard-lab" | The page isn't on `https://`, or the host was started without `--keyboard-lab` |
| The text field ignores taps | Tap **Start** first: the field and the keys are disabled until then |
| The touchpad disappears or jumps while typing | This is exactly what the test checks: tick "The screen jumped or flickered", carry on, and tell me when it happened |
| "Another device has control" | Another tab or the Home Screen app has the connection: close it and reload |

## How it works (for the engineering record)

- **`src/web/src/viewport.ts`** (meant to be reused by the keyboard UI):
  - `LayoutStore` follows `visualViewport`'s `resize` and `scroll` events, at most once per frame, and
    holds every change while a finger is on the touchpad. The hold is released after the last
    `pointerup` has reached every listener.
  - `typingLayout` computes the pad's height: the visible height minus 112 px (padding, the 44 px text
    row, the 44 px key row and the gaps). The pad is hidden below 120 px; the key row is hidden when
    less than 106 px is visible.
  - `watchPadGestures` counts fingers on the pad.
  - Unit tests: `viewport.test.ts`.
- **Typing mode is CSS only** (`:root[data-typing]`), so the text field stays the same element and keeps
  its focus while the layout changes.
- **`src/web/src/lab/LayoutLab.tsx`** is the page, loaded only for `?lab=layout`.
  `layoutAnalysis.ts` holds the steps, the questions and the findings shown after Stop; its tests are in
  `layout.test.ts`. The page reuses the S2 lab's recorder, saving and archive; recordings use the same
  file format, with scenario `layout`.
- **The browser check** (headless Chrome, dry-run loopback host, HTTP and HTTPS) plays back S2's
  geometry through a stand-in `visualViewport` on this page only. It checks that:
  - the app is pinned at a 330 px scroll with a 253 px pad;
  - the ten keys and one- and two-finger touches keep the field focused;
  - the pad doesn't resize under a finger, then fits the emoji keyboard (193 px);
  - only the text field remains at 69 px;
  - the close button (⌄) restores the full layout, and ⌨ Open keyboard focuses the field;
  - the findings are right, and Save on PC writes `s2-layout-*.json` with no text in the host output.

  Chrome is not Safari: the iPhone run is the experiment.
