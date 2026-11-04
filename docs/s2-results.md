# S2 results: what iPhone Safari delivers, and the approved text capture

Status: **findings complete; capture design approved with safeguards** (owner, 2026-11-04; branch
`m1.2-keyboard`). **S2b was run on the owner's iPhone the same day** ([results](s2b-layout-test.md#results-2026-11-04)).
**The capture and the keyboard UI are built** and await the owner's device test
([m1.2-keyboard.md](m1.2-keyboard.md)). Where the built version differs from this design, it says
so in [Built differently](#built-differently-2026-11-04).

## Owner decisions (2026-11-04)

1. **Text capture and context numbers: approved, with safeguards.**
   - Reconciliation from the field's value, the sentinel for Backspace on an empty line, and the
     context number are approved.
   - Unicode is handled by grapheme clusters: emoji, flags, combining characters, surrogate pairs.
   - Reconciliation doesn't assume that one Windows Backspace deletes one UTF-16 code unit.
   - Edits are ordered and acknowledged. A rejected edit resets the context safely; the phone never
     keeps an optimistic state.
   - Stale edits can't apply after any of these:
     - a focus or window change;
     - a touchpad click or a shortcut;
     - a disconnection or a context reset.
   - What Windows apps delete per Backspace on emoji is **tested explicitly (S3) before that part is
     finalized**.
   - How each safeguard is met: [Safeguards](#safeguards-owner-requirements).
2. **Keyboard settings: follow the iPhone's own settings.**
   - Companion doesn't force autocorrect on. The owner normally keeps it off.
   - Autocorrect must work correctly when enabled, but it must never be required.
   - Auto-capitalization is off by default, because the sentinel interferes with it. It should become
     configurable later if practical.
3. **Layout: approved for a short real-device experiment (S2b)** before the full keyboard UI.
   - The touchpad adapts to the actual visible height; there is no fixed size.
   - The text field and the key strip must be comfortable.
   - A compact touchpad while typing is preferred, if it stays usable and doesn't close the keyboard.
     Otherwise the fallback is a fast one-tap keyboard/touchpad toggle.
4. **Fixtures:** curated, sanitized fixtures derived from the recordings may be committed. No raw
   recordings, device metadata, timestamps, identifiers or environment details. The originals stay
   local.
5. **Dictation:** documented as untested for M1.2. It doesn't block the release.
6. **Device:** iPhone 15 Pro, iOS 27.0.
7. **Scenario 16:** only the recorded "Reset field" taps count as verified. The other strip keys are
   tested in S2b.

**Source:** 18 recordings made by the owner on their iPhone with the S2 lab
([s2-keyboard-lab.md](s2-keyboard-lab.md)) on 2026-11-03 and 2026-11-04:
- all 17 core scenarios, with scenario 4 recorded twice;
- dictation skipped by the owner, and the 3 optional scenarios skipped.

**Device:** iPhone 15 Pro, iOS 27.0. Safari reports version 27.0 (its user agent's "iPhone OS 18_7" is a
frozen token). The screen is 393 × 852 pt at 3×.

**Privacy:** the recordings stay in `%LOCALAPPDATA%\Companion\s2-lab`, not in the repository. They hold
only:
- the scenario phrases, with a few typos ("teo", "x", "then");
- Safari's user agent;
- the screen size.

**Fixtures:** `src/web/src/lab/fixtures/s2-ios27.json` is curated from them by
`scripts/s2-fixtures.mjs` (owner-approved).
- **Kept:** 17 scenarios and 1,169 events: the event order, input types, data, field values and
  selections, keys, focus, viewport sizes and touchpad phases.
- **Dropped:** timestamps, the user agent and screen data, file names, `keyup` events, repeated selection
  events, and the field's value at `beforeinput` (the previous event already has it).
- **Tests:** `fixtures.test.ts` checks that the file stays sanitized, pins the behaviors above, and runs
  the lab's analysis over the real event streams. The future reconciler will be replayed over the same
  fixtures.

## Results by scenario

| # | Scenario | What the recordings show |
|---|---|---|
| 1 | English typing | Each key gives one `keydown`, then `beforeinput` and `input` with `insertText` (one character). `key` and `code` are real: `"T"` and `"KeyT"` |
| 2 | Autocorrect on | A correction is one `insertReplacementText`. Its `data` is the new word. It fires on the space's `keydown`, before the space is inserted. At `beforeinput` the field's selection covers the replaced word. WebKit bug 164077 (corrections as plain `insertText`) did not occur. One Backspace after a correction only deleted the space: iOS didn't revert the word |
| 3 | Autocorrect off | No corrections ("Teh recieve" stayed), but auto-capitalization still applied. Not reported: whether the suggestion bar still showed |
| 4 | Predictive text (×2) | A tapped prediction is `insertReplacementText` (the partial word becomes the full word), followed about 15 ms later by an automatic `insertText " "`. Neither has a key event |
| 5 | Selecting and replacing | A double tap selects a word with selection events only. Typing then replaces the selection in one `insertText`. Select All + Backspace is one `deleteContentBackward` that removes 14 characters; its `keydown` reports `shiftKey`, because iOS had auto-shift on |
| 6 | Backspace on an empty field | **No event at all**, whether tapped or held: no `keydown`, no `beforeinput` |
| 7 | Backspace with a zero-width sentinel | Every Backspace is seen: the sentinel was deleted and restored 24 times. After about 2.5 s of holding, iOS switches to `deleteWordBackward`, two events every ~350 ms. Side effect: the first letter after focus wasn't auto-capitalized, but "Again", typed after the field emptied, was |
| 8 | Hebrew | Same events as English. Letters report `code: "Unidentified"` and `keyCode: 0`. A tapped suggestion after "? " arrived as `insertText "מה"` plus an automatic space; one more space came just before it, also with no key event |
| 9 | Mixed languages | Switching keyboards produces no events. The phrase was typed without its spaces, so this recording only shows the switches |
| 10 | Emoji | Each emoji is one `insertText` of 2–4 UTF-16 units (👍, 👍🏻, 🖐🏾, 🇮🇱). Its `keydown` has the emoji as `key`, and `keyup` comes *before* `beforeinput`. The flag came with no key event. One Backspace removes a whole emoji, including the 4 units of 👍🏻 and of 🇮🇱 |
| 11 | Swipe typing | One `insertText` per word, with no key events. The second word includes its leading space (`" world"`) |
| 12 | Dictation | **Not tested** (skipped). Documented as untested for M1.2; it doesn't block the release |
| 13 | Moving the cursor | The space-bar trackpad and taps give only `selectionchange`, one per character. Typing then inserts mid-text |
| 14 | Return key | In a `<textarea>`: `keydown "Enter"`, then `insertLineBreak` |
| 15 | Touchpad while typing | **Not testable in the lab layout** (owner's assessment, confirmed by the recording). The field had the focus, the visible area scrolled 330 px down and the touchpad was off-screen. The owner closed the keyboard, used the pad, then reopened the keyboard. **Neither a pass nor a fail:** the pad was never touched while the keyboard was open |
| 16 | Buttons next to the field | **Verified for "Reset field" only.** It was tapped twice, here and in scenario 10. It acts on `pointerdown`, cancels it, and has `tabIndex -1`. Both times the field kept the focus and the keyboard stayed open. The Esc, Shift and ← buttons don't appear in the recording, so they count as untested (owner's decision); S2b tests the strip keys |
| 17 | Opening and closing the keyboard | The visible height is:<br>• 695 px with the keyboard closed;<br>• 365 px with it open (392 px in the first three recordings and the start of the fourth);<br>• 305–312 px with the emoji keyboard;<br>• **69 px in landscape** |

**Totals:**
- 343 `input` events: 265 `insertText`, 54 `deleteContentBackward`, 16 `deleteWordBackward`, 7
  `insertReplacementText` and 1 `insertLineBreak`.
- Every `input` event changed the field, and no change happened without one. There were no composition
  events.
- All 343 `beforeinput` events were cancelable, and `getTargetRanges()` was always empty.
- 14 inputs came with no key event: swipe, predictions, automatic spaces and the flag.

## What Safari does, in short

1. **Every change comes with an `input` event, and the field's value is reliable; event types are not.**
   - The same edit can arrive as different types. A tapped prediction is `insertReplacementText` mid-word
     but `insertText` after a space.
   - Interpreting types gets selection replacements and mid-text edits wrong. Replayed that way, the
     recordings give the wrong PC text in scenarios 5 and 13.
2. **Key events are optional.**
   - Letters, digits, punctuation, Space, Return and Backspace have a `keydown`.
   - Swipe, predictions, automatic spaces, corrections and some emoji don't.
   - `shiftKey` reflects iOS's auto-shift, not a modifier the user pressed.
3. **Backspace on an empty field is invisible.** With a zero-width space in the field, it is always seen.
4. **The keyboard covers the page instead of resizing it.**
   - `100dvh` and the layout viewport stay at 695 px.
   - About 100 ms after focus (95–140 ms), the visual viewport shrinks to the space above the keyboard.
   - 0.1–0.5 s after focus, Safari scrolls the visible area down by 200–330 px to show the field.
   - Whatever sits at the top of the page, such as the touchpad, leaves the screen: the scenario 15
     problem.
   - After the keyboard closes, the full height is back within 0.05–0.5 s.
5. **Our own buttons and edits keep the keyboard open.**
   - Buttons that act on `pointerdown` and cancel it don't take the focus.
   - Programmatic value changes keep the keyboard open, and typing works right after. This covers the
     lab's Reset and the sentinel restores.

## Remaining uncertainties

| Question | Why it matters | How to settle it |
|---|---|---|
| Does touching the pad (move, tap, scroll, pinch) keep the keyboard open? | Decides between a compact pad above the keyboard and a keyboard/touchpad toggle | **S2b:** moves, two-finger touches and a long press kept it open; a quick tap closed it. Keyboard mode keeps the compact pad and cancels the tap's mouse emulation, which is unverified on the device. If a tap still closes the keyboard, one tap on the field reopens it |
| Does the layout stay stable while it follows the visible area? | Safari scrolls 0.1–0.5 s after focus; a box that follows it might jump | **S2b recording:** the layout followed every change, including the emoji keyboard's animation. Your yes/no answers weren't saved, and you found the prototype not polished |
| Do the strip keys keep the keyboard open? | Only "Reset field" is verified (scenario 16); they use the same handler | **S2b:** the key tapped while typing (Esc) kept it open |
| Does `focus()` from a button open the keyboard? | Needed if the ⌨ button opens the keyboard directly, rather than a tap on the compose line | **Not tried in S2b.** Keyboard mode's ⌨ button focuses the field within the tap; your device test checks it. A tap on the field always works |
| Dictation | Skipped. Reconciliation converges whatever dictation sends, but how revisions look on the PC is unknown | Documented as untested for M1.2 (owner); tested later |
| Composition (Japanese, Chinese), undo gestures, Return in a single-line field | Optional scenarios, skipped | Not needed by the design: it uses a `<textarea>`, holds sending while composing and reconciles undo like any other edit |
| What Backspace deletes in Windows apps for emoji, flags and combining characters | `back` counts graphemes, as iOS deletes them; an app that deletes per code point would leave part of an emoji behind | S3, the opt-in Windows test in an isolated window, run with the owner's permission **before this part is finalized** (owner requirement) |
| Why the open keyboard's visible height went from 392 to 365 px between sessions | Probably a keyboard setting changed while Safari was in the background (scenario 4) | Not needed: the layout uses the live height |

## Text capture (approved 2026-11-04 with safeguards; built)

### Built differently (2026-11-04)

The capture is built as designed below, with these differences:

| Design | Built | Why |
|---|---|---|
| At most 16 edits awaiting an answer; reset after 2 s without one | **48 messages; 3 s** | Neither number protects anything: the PC refuses every edit of a closed context, whatever the phone's window. They only decide when the phone gives up. Smaller values would restart the line during a short Wi-Fi stall while typing fast (S2's peak was 11 messages per second), and a restart loses the word iOS would still correct |
| The line resets after the next space once `sent` passes about 200 characters | **Trimmed:** past 240 UTF-16 units, right after a space with the caret at the end, the line keeps its last words (about 80 units) | iOS keeps context for corrections. Nothing changes on the PC: the trimmed text stays there, outside the line |
| ⌄ next to the compose line closes the keyboard | **⋯ (More) and Done:** Done leaves keyboard mode for the full touchpad and mouse buttons | Done is the predictable way back that you asked for. Safari's own keyboard dismissal still just closes the keyboard, and one tap on the field reopens it |
| The host closes the context on a button press | On **any mouse button change** (press or release) and on a drag start | Simpler, and stricter |

### The compose line

- **Element:** a `<textarea rows="1">` styled as one line. A textarea makes Return arrive as
  `insertLineBreak` (scenario 14).
- **Autocorrect and spell check follow the iPhone's own settings** (owner decision). The compose line
  sets neither `autocorrect` nor `spellcheck`, so iOS applies Settings › General › Keyboard as in any
  other app.
  - Reconciliation works with corrections on (scenario 2, clean replacements) and off (scenario 3).
  - Nothing depends on autocorrect being enabled.
- **Auto-capitalization:** **off** (`autocapitalize="off"`).
  - With the sentinel, iOS capitalizes inconsistently (scenario 7).
  - The phone can't know whether the PC's caret is at the start of a sentence.
  - A setting may come later if practical.
- **Other attributes:** `autocomplete="off"`, `enterkeyhint="enter"`, `dir="auto"`, and a font size of at
  least 16 px, or iOS zooms into the field.

### Reconciliation: one rule for every input type

- **State:** the phone keeps `sent`, the text the PC has received since the last reset. The PC's caret
  is assumed to be at its end.
- **The rule:** after every `input` event outside composition:
  1. `text` is the field without the sentinel.
  2. `p` is the common prefix of `sent` and `text`, cut back to a grapheme boundary.
  3. The phone sends `input.text {back, text}`: `back` is the number of graphemes of `sent` after `p`,
     and `text` is everything in `text` after `p`.
  4. `sent` becomes `text`.
- **Examples:**
  - Typing at the end: `back 0` plus the character.
  - "Teh" autocorrected to "The": `back 2` plus "he".
  - A mid-text edit (cursor moved, selection replaced): Backspace over the tail, then retype it.
- **What this avoids:**
  - The PC's caret never moves, so no arrow keys are sent. Arrows behave differently from app to app.
  - Moving the caret alone sends nothing.
- **Checked against the recordings:** replayed through this rule on a simulated PC, all 18 recordings
  give exactly the field's text.
  - The largest single edit is 14 Backspaces.
  - The peak is 11 messages per second, against a keyboard budget of 60 per second.
- **Unit of `back`:** grapheme clusters (`Intl.Segmenter`), which is what iOS deletes per Backspace
  (scenario 10).

### Backspace past the start of the compose line

- **The sentinel:** a zero-width space (U+200B) always sits at the start of the field.
  - It is removed before diffing and never sent.
  - The caret is kept off position 0, before the sentinel.
- **Backspace on an empty compose line:** a deletion that removes the sentinel while `sent` is empty.
  - The phone sends one `input.key Backspace` and puts the sentinel back.
  - So holding Backspace keeps deleting on the PC: about 10 per second, then about 6 per second in iOS's
    word phase.
  - It is always one Backspace per event, never Ctrl+Backspace, which inserts a box character in
    classic Windows edit controls.
- **Caret at the very start:** if the sentinel is deleted while text follows the caret, the sentinel is
  restored and nothing is sent.
- **Contexts:** like any key, that Backspace ends the current context on both sides. The next edit opens
  a new context with `back 0`, which is correct, because the compose line is empty.

### Resets

A reset empties the compose line, sets `sent` to empty, and sends nothing. It happens:
- after Return, which goes out inside the edit (LF = Enter);
- after any key-strip key or shortcut;
- after a click or drag on the touchpad;
- when the keyboard closes or the page is hidden;
- on disconnection and on `input.refused`.

**What doesn't reset:** pointer movement and scrolling, because neither moves the PC's caret.

**Why no timers:** every reset follows an explicit user action, never a timer mid-word, so iOS's
suggestion state isn't disturbed (WebKit bug 265674).

**Long text:** once `sent` passes about 200 characters, the line resets after the next space. A
Backspace after that still works, through the sentinel.

### Protocol addition: edits bound to a context (approved)

- **Problem:** in two cases `sent` no longer matches the PC, and a later correction would then press
  Backspace in the wrong place, possibly in another window:
  - a refused edit;
  - a window switch on the PC, for example Alt+Tab on the PC's own keyboard, or a pop-up taking the
    focus.
- **Design:** `input.text` gains `ctx`, a number the phone increments at every reset.
  - The host remembers each session's current context and the foreground window it started in.
  - It refuses, with `context_changed`, every later edit in a context that was refused before, that was
    closed, or whose foreground window has changed. The phone then resets.
  - A new context must start with `back 0`.
  - As always, the fixtures change first, then the C# and TypeScript contract tests.
- **Limitation:** the host can't see focus changes inside one window, such as another browser tab or
  another field in the same app. Where Windows reports the focused control (`GetGUIThreadInfo`, for
  classic controls), the host checks that too.

### Safeguards (owner requirements)

| Requirement | How it is met | Tested by |
|---|---|---|
| Grapheme clusters: emoji, flags, combining characters, surrogate pairs | The common prefix is cut back to a grapheme boundary of both texts (`Intl.Segmenter`); `back` counts graphemes; text is never split inside a surrogate pair or a cluster (`planEdit` already guarantees the pair rule) | Unit tests with 👍🏻, 👨‍👩‍👧, 🇮🇱, 1️⃣, e + U+0301, Hebrew with niqqud, 𝒜, plus the replayed S2 fixtures |
| No assumption that one Windows Backspace deletes one UTF-16 unit | `back` is a grapheme count, never a unit count. What each Windows app actually deletes per Backspace is measured before this is finalized | S3: Notepad, Word, Chrome/Edge, VS Code, Windows Terminal and a classic edit control, in an isolated window, run only with the owner's permission. If an app deletes less than a grapheme, the rule is revised then, not guessed now |
| Edits ordered and acknowledged | The host applies keyboard messages on the receive loop in `seq` order and answers **every** keyboard message exactly once, in order: a new `input.ack {seq}` when applied, or `input.refused {seq, error}`. The phone keeps sent-but-unanswered messages as *pending* and allows at most 48 in flight | Contract fixtures; `KeyboardSessionTests.Every_keyboard_message_gets_exactly_one_answer_in_order_with_its_seq_only`; `keyboardController.test.ts` (pending window) |
| A rejected edit resets safely, with no optimistic state | `sent` is only provisional. Each of these discards the context instead of assuming the PC has the text: a refusal in the current context, no answer within 3 s, more than 48 pending messages, a disconnection, a reset. The compose line empties and the next edit opens a new context with `back 0`. Nothing is retried or replayed | `keyboardController.test.ts`, one test per trigger; `KeyboardDispatchTests.A_refused_edit_closes_its_context…`; `KeyboardSessionTests.A_refused_edit_closes_its_context…` |
| No stale edit after a focus or window change, a touchpad click, a shortcut, a disconnection or a reset | Both sides end the context. **The phone** resets on a click or drag, a key or shortcut, a hold, Return, a blur or a disconnection. **The host** closes the context whenever it applies anything that can move the caret or change text outside it: any mouse button change or drag start, `input.key`, `action.run`, `input.key_hold`, `input.release_all`, Paste in PC app or Type it, the session's end, or a change of foreground window or focused control. A closed context's edits are refused with `context_changed` | `KeyboardDispatchTests.Anything_that_can_move_the_caret_closes_the_context`, `…focused_window_or_control…`; `KeyboardSessionTests.A_late_correction_after_a_click_key_or_shortcut_never_deletes_on_the_PC` (one case per closing message), `…window_switch…`, `…reconnected_phone…`; browser check |
| Windows emoji deletion tested before finalizing | See the second row: S3 before the `back` rule is final | **Not run yet:** S3 needs your permission. Until then, the manual checklist covers it ([iphone-safari-test-checklist.md](iphone-safari-test-checklist.md#8g-keyboard-m12)) |

### Modifiers with the iOS keyboard

- **Chords:** with Ctrl, Alt or Win latched on the strip, the next single character typed on the iOS
  keyboard becomes a chord (`input.key`), and the compose line resets.
- **Mapping to keys:**
  - Letters map to their key, ignoring case; Shift is its own latch.
  - Digits and unshifted US punctuation map to their keys.
  - Hebrew letters map to their position on the standard Israeli layout (SI 1452). For example ב
    becomes `KeyC`, so Ctrl+ב copies, as on a PC keyboard with a Hebrew layout.
  - Any other character cancels the latch, with a short notice.
- **Removing the character:** it is removed from the field afterwards, by a programmatic change (shown
  to be safe). Cancelling `beforeinput` would also work in principle, but its effect on iOS is untested.
- **Shift latched alone** just types, since the iOS keyboard has its own Shift.

### Other rules

- **Composition:** nothing is sent while `isComposing`; the result is reconciled on `compositionend`. S2
  saw no composition; Japanese and Chinese are untested.
- **Paste and drop** into the compose line are cancelled, with a hint to use Transfer. Its limits and
  "Type it" stay the only way to type pasted text.
- **Undo gestures** (`historyUndo`, `historyRedo`) are cancelled. If iOS ignores the cancel, the change
  is reconciled like any other edit (optional scenario 19, untested).
- **Not connected:** the compose line is read-only and empty, and nothing is queued.
- **Logging:** nothing here logs text or key names. The dry run prints counts.

## Layout (S2b run 2026-11-04; built as keyboard mode)

The compact touchpad stays: in S2b, moving, scrolling and pinching on it kept the keyboard open. The
diagram is the S2b prototype. In keyboard mode, ⋯ (More) and Done replace ⌄
([Built differently](#built-differently-2026-11-04)).

### Keyboard open, portrait: compact touchpad above the keyboard

```text
┌─────────────────────────────────┐ ← top of the visible area (visualViewport)
│ ┌─────────────────────────────┐ │
│ │                             │ │
│ │  Touchpad: all the height   │ │  computed from the live visible height, e.g.
│ │  that is left               │ │  365 px visible → ≈ 250 px pad; 392 → ≈ 280;
│ │                             │ │  emoji keyboard (305) → ≈ 190
│ └─────────────────────────────┘ │
│ ● [ compose line…▌        ] [⌄] │  44 px; ● connection, ⌄ closes the keyboard
│ Esc Tab Ctrl Alt ⇧ ⊞ ← ↑ ↓ →   │  44 px keys, about the size of iOS keys
├─────────────────────────────────┤  (the final strip adds ⋯ for more keys and shortcuts)
│  Safari's bar and the keyboard  │
└─────────────────────────────────┘
```

The status bar is hidden while typing; the compose row's dot shows the connection, so the pad gets
that height.

- **The app follows the visible area.**
  - While the keyboard is open, the whole app becomes one `position: fixed` box.
  - Its `top` is `visualViewport.offsetTop` and its `height` is `visualViewport.height`, updated at most
    once per frame from the viewport's `resize` and `scroll` events.
  - Safari's own scroll (200–330 px) then just carries the box along. The page itself never scrolls.
- **The compose line and the strip sit next to the keyboard**, and the pad takes the rest.
  - The pad's size changes only when the keyboard opens or closes.
  - If a gesture is in progress, the change waits until it ends (spec UX rule).
- **No room for a pad:** below 120 px of pad, the pad is hidden; below the strip's height too, only the
  compose row stays.
  - This covers landscape (69 px visible) and small phones with the emoji keyboard.
  - Typing still works in landscape; the pad doesn't.
- **Focus:** the compose line is the only focusable control.
  - Strip keys, latches, shortcuts and the status buttons act on `pointerdown`, cancel it and have
    `tabIndex -1`. That is the pattern that kept the keyboard open in scenario 16.
  - The touchpad already cancels `pointerdown`. Whether that also keeps the keyboard open was S2b's
    main question. **Answer:** not for a quick tap. iOS emulates a mouse press after a tap, and the
    press took the focus. Keyboard mode's touchpad now cancels that emulation (`touchend` and
    `mousedown`), as the strip keys do. Whether this keeps the keyboard open on the iPhone is for your
    device test.

### Keyboard closed: full touchpad, one tap back

- **Layout:** the normal layout, with the full pad.
- **Reopening the keyboard:** the keyboard panel stays where the mouse buttons were, like Transfer, with
  the compose line in it. One tap on the compose line reopens the keyboard. ⌨ in the status bar enters
  or leaves keyboard mode.
- **Closing the keyboard:** Safari's own keyboard dismissal blurs the compose line, and keyboard mode
  stays. **Done** leaves keyboard mode.
  - The pad grows back after the keyboard's closing animation (up to about 0.5 s).
  - The compose line resets.

### Fallback: if the pad can't be used with the keyboard open

S2b showed that moves, scrolls and pinches keep the keyboard open; only a quick tap closed it. So
the compact pad stays, and the tap is handled like this:
- The pad cancels the tap's mouse emulation (above).
- If a tap still closes the keyboard on the iPhone, the full touchpad comes back with the compose line
  under it, and one tap on the line reopens the keyboard.
- Re-focusing the field from code after a pad touch isn't an option: the keyboard would flicker.

## Next steps

1. ~~S2b, the layout prototype~~: run on 2026-11-04 ([results](s2b-layout-test.md#results-2026-11-04)).
2. After S2b, **built on the branch**:
   1. protocol `ctx`, `input.ack` and `context_changed`, with the host's context closing and the
      focus check;
   2. the compose-line reconciler (`compose.ts`), with the curated S2 fixtures replayed through it;
   3. keyboard mode, with browser-check coverage;
   4. `keyboard` granted over HTTPS.
3. **Next:**
   1. your device test ([checklist](iphone-safari-test-checklist.md#8g-keyboard-m12));
   2. S3, the opt-in Windows test (emoji and Backspace), only with your permission and before the
      `back` rule is final;
   3. then the merge into `main`.
