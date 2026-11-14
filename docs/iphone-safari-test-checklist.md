# Manual test checklist: iPhone Safari (M0, M0.5, S1, M1.0a, M1.1, S2, M1.2, M1.3)

Run on a real iPhone and a real Windows PC on the same trusted Wi-Fi. Record the iOS and Safari
versions, PC model, Windows version and the network (router, 2.4/5 GHz). Mark each item pass, fail
or n/a and note anything odd. **Only items run on the device count as tested.**

Setup: `npm run dev` on the PC (real input). For a first look without moving the mouse, use `npm run dev -- --dry-run`.

## 1. Onboarding and pairing

- [ ] Host prints the insecure-transport warning, the network line and a QR code.
- [ ] iPhone Camera recognizes the QR code and opens Safari. *Count the taps from unlocking to the touchpad.*
- [ ] Safari's address bar shows no `#pair=…` after the page loads.
- [ ] The phone shows "Approve on your PC" with a 6-digit code identical to the PC's prompt.
- [ ] **N** on the PC → phone shows "Pairing was declined". The same QR code then fails ("can't be used").
- [ ] **P** → new QR → pairs with **Y**; status shows "Connected · <PC name>".
- [ ] Waiting more than 60 s before approving → "Pairing timed out".
- [ ] Reloading the page reconnects without pairing again.

## 2. Pointer and clicks

- [ ] One-finger movement moves the cursor smoothly in all directions, with no jumps at the start of a movement.
- [ ] Slow movement allows pixel-precise positioning; fast flicks cross the screen.
- [ ] Tap = left click, without nudging the cursor (try small icons, e.g. window close buttons).
      In the default Settings › Tap and drag › **Instant**, the click comes at once; in **Exact**, ~0.2 s later.
- [ ] Double-tap = double-click (open a desktop folder); also a *slow* double tap; triple-tap selects a line of text.
- [ ] Two-finger tap = right click (context menu appears), without delay.
- [ ] Left/Right buttons click; holding **Left** while moving with another finger drags a window.
- [ ] **Drag lock**: lock, move a window with one finger, tap the pad (or Drag lock again) to drop.
- [ ] Long press on the pad does nothing (no text selection, no callout, no context menu).
- [ ] Settings › Tap and drag › **Off** → taps click immediately; tap-then-move just moves the pointer; double-tap still double-clicks.

## 2b. Tap-and-drag (M0.5)

Run the first three items in **Instant** (default) and again in **Exact**.

- [ ] Tap, then touch again and move: drags a window by its title bar (the window moves, it is **not** maximized).
- [ ] Same on text: selects character by character (not word by word), starting on the line you tapped; lifting the finger ends the selection.
      Known: in Chrome's address bar (and similar Chrome/Edge text boxes) a quick Instant tap-drag may select by word.
- [ ] Drag a desktop or Explorer icon onto a folder; drag a slider or scrollbar thumb, including a thin one.
- [ ] Instant: tap-drag a link, a button and a taskbar icon. Expected: the item is clicked first (a link opens), then the drag.
      Exact: the same drags don't click first. Note how often this matters in practice.
- [ ] Instant, if you have them: with a slower double-click speed (Mouse settings › Additional mouse settings), at a
      display scale other than 100%, and near the edge between two monitors: title bars still move, never maximize.
- [ ] Tap, touch and hold still for ~2 s, then move: still drags.
- [ ] During a tap-drag, put a second finger on the pad: the drag continues; lifting the dragging finger ends it.
- [ ] Tap then quickly start moving the pointer elsewhere (lands far from the tap): just a click, then normal pointing.
- [ ] With Drag lock on, tap-drag: continues the held drag; lifting ends it and Drag lock turns off.

## 2c. Pinch-to-zoom (M0.5)

- [ ] Spread two fingers in a browser page, an Office/PDF document and VS Code: zooms in step by step; pinch: zooms out.
- [ ] Note which apps react and which don't; note that zoom centers on the mouse pointer, not between the fingers.
- [ ] Two-finger scrolling with slightly converging/diverging fingers **never** zooms.
- [ ] The Safari page itself never zooms when pinching on the pad (pinching outside the pad may zoom the page; that's allowed).
- [ ] After zooming, Ctrl is not stuck (typing a letter in a text field types the letter, no shortcut fires).

## 2d. Scroll zone (M0.5)

- [ ] Settings › Scroll zone › **Right**: a faint strip appears along the right edge. Sliding one finger up and down
      in it scrolls a web page and a document; the pointer does not move. Repeat with **Left**.
- [ ] A tap in the strip clicks; sliding sideways out of the strip moves the pointer.
- [ ] A finger that starts outside the strip and slides into it keeps moving the pointer.
- [ ] Two-finger scroll, pinch and tap-and-drag still work everywhere on the pad, including over the strip.
- [ ] Zone width and zone scroll speed change immediately and survive a reload; natural scrolling applies to the strip too.
- [ ] Left strip: swiping in from the screen edge through the strip never triggers Safari's back navigation.

## 3. Scrolling and browser gesture conflicts

- [ ] Two-finger drag scrolls a long web page and a document; direction follows the fingers (natural).
- [ ] Natural scrolling off in Settings inverts the direction.
- [ ] The page itself never scrolls, zooms or rubber-bands while using the pad.
- [ ] Double-tap on buttons does not zoom.
- [ ] Swiping in from the left screen edge on the pad does **not** navigate back (record what happens).
- [ ] Pulling down from the top of the pad does not trigger reload or other Safari gestures.
- [ ] Portrait layout: pad and buttons fit without scrolling; nothing hides under the home indicator or the Safari toolbar.

## 4. Settings

- [ ] Pointer speed, acceleration and scroll speed change the feel immediately and survive a reload.
- [ ] Tap and drag and Scroll zone choices survive a reload; Reset to defaults restores Instant and no scroll zone.
- [ ] "Forget this PC" requires a second tap, then asks to pair again.

## 5. Interruptions (stuck-button checks)

For each case, start a drag (hold Left, use Drag lock, **and** a tap-drag), then trigger the
interruption, then check on the PC that **no mouse button is still held** (click elsewhere and see whether a drag continues).

- [ ] Open Control Center mid-drag.
- [ ] Pull down Notification Center mid-drag.
- [ ] Lock the phone mid-drag.
- [ ] Switch to another app mid-drag, then come back (the page should reconnect by itself).
- [ ] Receive a call or alarm mid-drag (if practical).
- [ ] Rotate the phone mid-drag.

## 6. Connection loss and recovery

- [ ] Turn Wi-Fi off on the phone mid-drag → PC releases the button within ~7 s; phone shows "Connection lost".
- [ ] Turn Wi-Fi back on → reconnects automatically (or with "Retry now") without pairing.
- [ ] Quit the host (**Q**) → phone shows reconnecting; restart the host → phone asks to pair again (expected with the development transport; over HTTPS it reconnects without pairing, see §8c).
- [ ] Open the page in a second Safari tab → first tab shows "Another device took control" and does not grab control back automatically; "Take control" works.
- [ ] **R** on the PC → phone shows "Access revoked".

## 7. Measurements (record numbers, don't estimate)

- [ ] Settings → round-trip time: record **median and p95** after ~1 minute of use, at the desk and from the couch.
- [ ] Compare feel with Windows "Enhance pointer precision" **on** (current setting on this PC) and **off**
      (Settings › Bluetooth & devices › Mouse › Additional mouse settings › Pointer Options). Note which defaults feel right.
- [ ] Optional: film the phone and monitor at 120/240 fps to estimate end-to-end latency (touch → cursor).
- [ ] Note any stutter, bursts or lag spikes, and whether they correlate with idle periods (Wi-Fi power save).
- [ ] **Freezes:** run the host with `npm.cmd run dev -- --diagnostics`, turn on Settings › Diagnostics, use the
      pad until a freeze happens, then screenshot the Diagnostics panel and note the console's `[diag]` lines.
      Note the time of each freeze (are they periodic, e.g. every ~60 s?), whether the laptop was on battery,
      and the Wi-Fi band. See [diagnostics.md](diagnostics.md) for how to read the results.

## 8. Security spot checks

- [ ] From another device on the LAN, open `http://<pc-ip>:47615/` and try the old QR URL → it can't be used.
- [ ] With the host stopped, the phone can't do anything.
- [ ] Windows Firewall rule allows Private only (`wf.msc` › Inbound rules).

## 8b. HTTPS/WSS (S1)

Run the host with the certificate ([s1-https.md](s1-https.md)). The console shows the certificate's
validity and "DNS … points to this PC".

- [ ] The QR code opens `https://<name>:47615/…` with no certificate warning.
- [ ] Pairing works; the status bar shows the green **HTTPS** badge.
- [ ] The touchpad quick pass (§2, §2b, §2c, §2d) feels the same as over HTTP; latency comparable.
- [ ] Reloading reconnects without pairing again.
- [ ] With iCloud Private Relay on, and again off: the page loads and connects.

## 8c. Trust, revocation and approved networks (M1.0a)

Run the host with the certificate, as in §8b. The phone's credential from S1 is not in the new
trust store, so the first connection asks to pair again (expected, once).

- [ ] First start on your home Wi-Fi: the console asks "Allow phones on "<network>" …?". **Y**, then the
      QR code appears and the startup lines say "Phones allowed on the approved network …".
- [ ] Pair; the touchpad quick pass (§2, §2b, §2c, §2d) feels unchanged.
- [ ] Quit the host (**Q**), start it again: **no network question**, and the phone reconnects (reload
      the page or tap Retry) **without pairing**. The status bar shows Connected and the HTTPS badge.
- [ ] **D** lists the phone with a number, "last used" and "trusted until" (about 90 days ahead).
- [ ] **X**, then its number: the phone shows "Access revoked" at once, and reloading it asks to pair
      (it does not reconnect by itself). Pair again.
- [ ] Optional, if you have a second phone or browser: pair it, revoke only one with **X**, and check
      the other keeps working.
- [ ] Optional network change: with the phone connected, switch the PC to another Wi-Fi (or a phone
      hotspot) or turn Wi-Fi off. The console says "Network changed … LAN access is closed" and the
      phone disconnects. Switch back to home Wi-Fi: within a few seconds "Network verified again"
      (same address) and the phone reconnects; or, with a new address, restart the host.
- [ ] Optional: start the host on a network you don't approve (answer **N**): the console says it listens
      on this PC only, and the phone can't connect.

## 8d. Text and clipboard transfer (M1.1)

Run the host with the certificate (HTTPS), as in §8b, **without** `--dry-run`. Open the panel with the
clipboard icon next to ⚙ in the status bar. The touchpad stays usable above it.

**PC → iPhone**
- [ ] On the PC, copy a mixed text (Hebrew and English on separate lines, an emoji, a URL). Tap **Get PC
      clipboard**: the same text appears; Hebrew lines read right to left, English lines left to right.
- [ ] **Copy**, then paste it in Notes on the iPhone: identical, line breaks included. **Share** opens the
      iOS share sheet.
- [ ] Copy just a URL on the PC, Get it: **Open** appears and opens it in a new Safari tab.
- [ ] The PC console shows "PC clipboard sent to …" with a character count, and never the text.
- [ ] If you use a password manager on the PC: copy a password from it, then Get. Expected: "marked as
      private" (if that manager sets the markers; note which manager and the result either way).
- [ ] Copy an image on the PC (or empty the clipboard), then Get: "holds something other than text".

**iPhone → PC** (put the PC's focus in Notepad first)
- [ ] Type a few lines (Hebrew, English, emoji) in the field, **Copy to PC**, then press Ctrl+V on the PC:
      identical text.
- [ ] **Paste from iPhone** (tap Paste in the iOS bubble) fills the field from the iPhone clipboard.
- [ ] **Paste on PC**: the text appears in Notepad at once.
- [ ] **Type on PC** with two lines: typed, and the line break pressed Enter.
- [ ] Repeat Paste on PC into Chrome (a page's text box), Word or another app you use. Note any app
      where it fails.
- [ ] Focus the Companion console window on the PC, then **Paste on PC**: no console command runs (no
      revoke, no quit); the text is simply swallowed.
- [ ] Optional: with an app running as administrator focused (e.g. Task Manager), Paste on PC says the
      text is on the PC clipboard but was not pasted.

**Large text and the touchpad**
- [ ] Paste about 100 KB of text into the field (e.g. a long article), **Copy to PC**, and move the
      touchpad while it shows "Sending…": the pointer keeps moving smoothly and clicks work.
- [ ] Turn Wi-Fi off on the phone during a large transfer: the panel says the connection dropped; the
      PC clipboard is unchanged (check with Ctrl+V on the PC). The text is still in the field.

**Security spot checks**
- [ ] Run the development transport instead (`npm.cmd run dev`, HTTP): the panel says transfer needs
      HTTPS, and all its buttons are disabled.

## 8e. Keyboard lab (S2, development only)

The full procedure, the 20 scenarios and troubleshooting are in [s2-keyboard-lab.md](s2-keyboard-lab.md).
Run the host with HTTPS and `--keyboard-lab`, then open `https://<name>.dynv6.net:47615/?lab` in Safari.

- [ ] The lab page connects with the existing pairing (Connected, HTTPS) and shows the touchpad above the
      dashed **Keyboard lab** panel; the Transfer button is not shown.
- [ ] Every scenario you ran shows "Saved on the PC." after **Save on PC**; the PC console shows one
      "Keyboard lab recording from … saved" line per scenario, with a size and no text.
- [ ] Over the development transport (`npm.cmd run dev`, HTTP) **Save on PC** is disabled and the panel
      says saving needs HTTPS.
- [ ] Note your iPhone model and iOS version, skipped scenarios, and anything surprising (see "After the
      run" in the lab document).

## 8f. Layout test (S2b, development only)

The full procedure is in [s2b-layout-test.md](s2b-layout-test.md). Use the same host command as 8e, then
open `https://<name>.dynv6.net:47615/?lab=layout`.

- [ ] With the keyboard open, the touchpad stays visible above the text field and the keys.
- [ ] Moving, tapping (click), two-finger scrolling and pinching on the touchpad work, and the keyboard
      stays open (or note when it closes).
- [ ] The keys under the field keep the keyboard open.
- [ ] Switching to the emoji keyboard resizes the touchpad.
- [ ] The close button (⌄) closes the keyboard and brings back the full layout.
- [ ] Answer the five questions after Stop, then Save on PC ("Saved on the PC.").

## 8g. Keyboard (M1.2)

Run the host with the certificate (HTTPS), as in §8b, **without** `--dry-run`: the PC really types.
- **Where to type:** a **new, empty Notepad document**, clicked into. Use scratch documents only:
  Return presses Enter, which sends messages in chat apps and runs commands in terminals.
- **The phone:** hold it in portrait unless an item says otherwise, and keep your keyboard settings
  as you normally use them.
- **What to note:** anything marked *note*. Those answers settle what Chrome can't test.

**Opening and leaving keyboard mode**
- [ ] The status bar has a keyboard button next to the clipboard icon. Tap it.
  - The phone shows a text field ("Type for the PC"), a row of keys under it, and a smaller touchpad
    above.
  - *Note:* does the iPhone keyboard open by itself? If not, tap the field.
- [ ] Nothing jumps or flickers when the keyboard opens. The touchpad and the keys stay fully visible:
      not under the keyboard, not off the top.
- [ ] **Done** (right of the field) closes the keyboard and brings back the full touchpad with Left, Drag
      lock and Right.
- [ ] Open keyboard mode again, then close the keyboard the iOS way (swipe down on it, or Safari's ⌄ if
      shown).
  - Keyboard mode stays, with the full-height touchpad and the field under it.
  - One tap on the field reopens the keyboard.
- [ ] **No stuck layout** (fixed 2026-11-04, after you saw it): with the keyboard open, switch to
      another app or lock the phone, then come back.
  - The full layout returns with the status bar.
  - One tap on the field reopens the keyboard.
  - Repeat a few times, also mid-touch on the touchpad. It must never stay in the keyboard layout
    without a keyboard.

**English text in Windows**
- [ ] Type `Hello world`, Return, `second line`. Notepad shows both lines exactly, each character as you
      type it.
- [ ] Backspace a few characters: the same ones disappear on the PC.
- [ ] Backspace once on the empty field: exactly one character disappears on the PC. Holding it keeps
      deleting on the PC, into the previous line.

**Hebrew and mixed text**
- [ ] Switch the iPhone keyboard to Hebrew and type `שלום עולם`: identical in Notepad. Leave the PC's
      input language on English: the text is still Hebrew.
- [ ] Type `abc שלום 123`, then Backspace across the boundary: the PC matches the field.

**Emoji** (the S3 question: *note* each result, per app)
- [ ] Type 😀, 👍🏽, 👨‍👩‍👧, 🇮🇱 and 1️⃣: each appears whole in Notepad.
- [ ] After each one, press Backspace once. *Note* what Notepad deleted: the whole emoji, part of it (a
      leftover symbol, a box or a lone skin tone), or more.
- [ ] An accented letter (long press e › é), then Backspace: the same check.
- [ ] Repeat the emoji items in a browser text box (Chrome or Edge), and in Word if you use it.

**Corrections**
- [ ] Turn autocorrect on for this part (Settings › General › Keyboard). Type `teh ` slowly: the field
      shows `the `, and so does the PC.
- [ ] Tap a word in the predictive bar: the PC gets that word.
- [ ] Long-press the space bar to move the caret into the middle of a word, then change a letter: the PC
      ends with the same text as the field. It may retype the end of the line, which is expected.
- [ ] Back to your usual setting (autocorrect off): typing is exact, nothing is corrected.
- [ ] Paste into the field (long press › Paste): nothing is typed, and a notice says to use Transfer.

**Special keys**
- [ ] Esc, Tab, ←, ↑, ↓ and → work in Notepad. Holding an arrow repeats it.
- [ ] Every key keeps the iPhone keyboard open.
- [ ] ⋯ opens More over the touchpad, and the keyboard stays open. Check each page:
  - **Keys:** Del, Home, End, PgUp and PgDn work in Notepad.
  - **F1–F12:** F5 in a browser reloads the page.
  - **Media:** Play/Pause, Volume +, Volume − and Mute work.
  - **✕** closes the sheet.

**Shortcuts** (⋯ › Shortcuts)
- [ ] Select all, Copy, click at the end with the touchpad, then Paste: Notepad has the text twice.
- [ ] Undo and Redo work, and Find opens Notepad's search.
- [ ] **Switch app** goes to the previous window.
- [ ] **Desktop** shows the desktop; a second tap brings the windows back.
- [ ] **Task view**, **Start** and **Task Mgr** open.

**Modifiers** (tap = next key only, outlined; double tap = locked, filled; long press = held on the
PC, filled and underlined)
- [ ] Tap Ctrl, then type `a` on the iPhone keyboard. Notepad selects all, no `a` is typed, and Ctrl
      turns off after that one key.
- [ ] On the Hebrew keyboard, tap Ctrl and type `ב`: that's Ctrl+C, copy. Hebrew letters work by their
      key position.
- [ ] Double-tap Ctrl to lock it: `c`, then `v`, are both shortcuts. Tap Ctrl to unlock.
- [ ] Tap ⇧, then hold →: it selects as it repeats. Ctrl with ← or → moves by word.
- [ ] Tap ⊞, then type `e`: File Explorer opens.
- [ ] **Alt+Tab switcher:** long-press Alt (it shows as held), then tap Tab a few times. The switcher
      stays open and moves. Tap Alt: the chosen window comes forward.
- [ ] Long-press ⇧ (held) and click in the text with the touchpad: the selection extends (Shift+click).
      Type a letter while ⇧ is held: nothing is typed, and a notice says a modifier is held. Tap ⇧ to
      release.

**Touchpad while typing**
- [ ] With the keyboard open: one-finger moves, two-finger scrolling and pinching work, and the keyboard
      stays open.
- [ ] **Tap the touchpad** (a click). *Note:* does the keyboard stay open now? Either way, the click
      happens on the PC. If the keyboard closed, one tap on the field reopens it.
- [ ] Type a word, then click somewhere else in Notepad with the touchpad. The field empties (the line
      starts over), nothing at the new spot is deleted, and new text goes there.
- [ ] Switch to the emoji keyboard: the touchpad gets shorter but still works. Switch back: it grows
      again.
- [ ] Rotate to landscape with the keyboard open: only the field and Done remain, and typing still
      works. Rotate back: the touchpad returns.

**Disconnection safety**
- [ ] Long-press Ctrl (held), then turn Wi-Fi off on the phone. Within about 7 seconds the PC releases
      Ctrl: typing on the PC's own keyboard gives letters, not shortcuts.
- [ ] While disconnected, the field says **Not connected** and types nothing. Turn Wi-Fi back on: it
      reconnects, and nothing from the outage appears on the PC.
- [ ] Long-press Alt, then go to the Home Screen: Alt is released on the PC. Come back: nothing is
      replayed.
- [ ] Focus the Companion console window on the PC and type a few letters, including `q`, `r` and `y`:
      no console command runs.
- [ ] The PC console never shows what you typed.
- [ ] Over the development transport (`npm.cmd run dev`, HTTP), keyboard mode opens but says **Typing
      needs HTTPS**: the keys are disabled, and nothing reaches the PC.

## 8h. Home Screen app and the new interface (M1.3)

Run the host with the certificate (HTTPS), as in §8b, **without** `--dry-run`. Notepad open with a new,
empty document is enough for the input items.

**Install and pair inside the app**
- [ ] In Safari, open `https://<name>.dynv6.net:47615/`, then Share › **Add to Home Screen**. The icon
      is a blue square with the touchpad glyph; the name is "Companion".
- [ ] Open the Home Screen app: no Safari bars; **Connect to your PC** with **Scan QR code** and
      **Enter code**.
- [ ] **Scan QR code** asks for the camera, shows it full screen, and reads the QR code in the
      Companion window. *Note:* how long it took, and whether glare or distance mattered.
- [ ] The PC console says `Pairing request from "iPhone · Home Screen" … (scanned the QR code)`;
      the phone and the PC show the same 6-digit code; **Y** connects.
- [ ] Cancel in the camera view returns to the Connect screen. The camera indicator (green dot)
      disappears right away.
- [ ] Optional: deny camera access. The app says so and offers **Enter code instead**.

**The typed code**
- [ ] On the PC press **P**, then in the app (Settings › Forget this PC first, to start over) tap
      **Enter code** and type the 8 digits from the console: the numeric keyboard opens; the digits
      group like the PC shows them; **Pair**, then **Y** on the PC.
- [ ] A wrong code: "That code didn't work" with code entry open again; the PC shows no prompt.
- [ ] Five wrong codes: the console says the code no longer works; a new one appears with **P**.

**Staying paired**
- [ ] Close the Home Screen app (swipe it away) and open it again: it reconnects without pairing.
- [ ] Restart the iPhone, open the app: still paired, reconnects.
- [ ] Restart the host on the PC: the app shows **Reconnecting…**, then reconnects by itself.
- [ ] Stop the host (**Q**) and open the app: it opens anyway and says **Can't reach `<PC>`** (M1.4; it said PC unavailable before). Start the
      host again: it reconnects within a few seconds, without tapping anything.
- [ ] On the PC, revoke this device (**X**): the app says **Access revoked** and offers to pair again
      in place, with no need to reinstall the icon.

**No duplicate records**
- [ ] In Safari (not the Home Screen app), scan the console's QR code with the iPhone **Camera** app
      while Safari is already paired: Safari signs in; the PC shows **no** pairing prompt.
- [ ] Press **D** on the PC: "iPhone · Home Screen" and "iPhone · Safari" are separate entries, each with
      when it was paired and last used; no new entry appeared from the scan above.

**The new interface**
- [ ] The main screen is calm: the status line (dot, Connected · PC name, a small lock), Settings, the
      large touchpad with no text on it, and one row at the bottom: Keyboard, Transfer, Actions, and
      Left / lock / Right.
- [ ] The touchpad feels exactly as before: pointer, taps, two-finger scroll, pinch, tap-and-drag.
- [ ] Left, Right and the lock (drag lock) in the bottom row work like the old large buttons. Settings ›
      Mouse buttons › Large brings the big row back; Hidden removes the buttons.
- [ ] **Actions** opens above the bottom row without the keyboard: Quick (Copy, Paste, Undo, Select
      all, Switch app, Desktop) and the other pages work; a second tap on Actions closes it.
- [ ] **Transfer** works as before, and the mouse buttons stay usable while it is open.
- [ ] **Keyboard**: everything in §8g still works. When the keyboard is closed, the bottom row is
      there; while typing, it gives way. *Note:* does the layout ever get stuck without the keyboard?
- [ ] Settings: Touchpad, Mouse buttons, Gestures (the instructions that used to be on the
      touchpad), This PC (paired with, Forget this PC), Developer (latency, diagnostics).
- [ ] Rotate to landscape and back on the main screen: nothing overflows or hides the bottom row.

## 8i. Connection, pairing and polish (M1.4)

Same setup as §8h, in the **Home Screen app**. Nothing here types into an app; Notepad is enough for
the last section.

**Pairing answers** (Settings › Connection › Forget this PC first, to start from the Connect screen)
- [ ] An **old QR code**: press P twice on the PC, then scan a photo or screenshot of the *first*
      code. The app says **That's an older QR code**, and the console says a phone scanned an older
      QR code.
- [ ] A **used code**: pair with a code, Forget this PC, then type the same code again: **This code
      was already used**, the field empties, and the console says the same.
- [ ] An **expired code**: wait 5 minutes after pressing P, then type it: **This code has expired**.
- [ ] A **typo**: **That code doesn't match**, the digits stay to correct. Tap **Pair** again with
      the same typo: the message visibly arrives again (no "nothing happened").
- [ ] **Checking…** shows on the Pair button while the code is checked, with **Cancel** under it.
- [ ] While **Approve on your PC** shows, swipe the app away and reopen it: **Pairing was
      interrupted** (press P for a new code), and no prompt waits on the PC.

**No endless "Connecting"**
- [ ] Stop the host (**Q**) and open the app. It says **Can't reach `<PC>`** within about 10 seconds,
      without a spinner, and offers **Try again**, **Pair again** and **Can't connect?** (the
      checklist). Start the host: it reconnects by itself.
- [ ] Turn the PC's Wi-Fi off, or put the PC to sleep, with the app open: **Reconnecting…**, then
      **Can't reach**. *Note:* how long until it says so.
- [ ] **Try again** shows Connecting… and then Can't reach again (host still off): something
      visibly happens on every tap.
- [ ] **Pair again** shows the ways to pair and **Use the current pairing**. That link reconnects with
      the pairing it had: nothing was forgotten.
- [ ] Revoke this app on the PC (**X**) **while the app is closed**, then open it: **Access revoked**
      (before M1.4 it said "Pair again"). Restart the host and repeat: then it says **Pair again**
      (expected: the PC forgets revocations when it restarts).
- [ ] Settings › Connection: status, PC, Address (`<name>.dynv6.net:47615`), Security; **Try again**
      and **Pair again** when not connected; **Forget this PC**.

**DNS** (only on a network whose router hides private addresses, like your second Wi-Fi)
- [ ] With the iPhone on the router's DNS, the app says **Can't reach**, and the checklist's last item
      names `<name>.dynv6.net`. The PC console shows `this network's DNS still returns no address` about
      3 minutes after start, if the PC uses that router's DNS too. *Note:* whether it did.
- [ ] With the iPhone's DNS for that Wi-Fi set to 1.1.1.1 (Settings › Wi-Fi › ⓘ › Configure DNS),
      it connects. Set it back afterwards if you prefer.

**Polish**
- [ ] **Actions › Quick** shows each action's keys (Copy · Ctrl+C, … Desktop · Win+D).
- [ ] **Transfer:** From PC has **Get from PC**, then **Copy to iPhone**; To PC has **Copy to PC**,
      **Paste on PC** and **Type on PC**. Is the difference from Actions › Copy clear without reading
      the notes?
- [ ] The three dock buttons (Keyboard, Transfer, Actions) highlight the same way when open.
- [ ] Landscape: the status line and the dock get slimmer and the dock shows icons only; the
      touchpad keeps most of the screen; Transfer and Actions scroll inside themselves.
- [ ] Dark mode looks consistent: no bright edges, and the cards and Settings use the same surfaces.
- [ ] Unchanged: pointer feel, taps, tap-and-drag, scrolling, pinch, the keyboard (a tap on the pad
      keeps it open), Transfer.

## 8j. The action row and app profiles (M1.5)

Run the host with the certificate (HTTPS), **without** `--dry-run`, and use the **Home Screen app**.
The console says `Profiles    the phone's action row follows the app in front …`. Each app item below
presses real shortcuts in that app: use a scratch file, a spare browser tab and an empty Live Set.
Nothing here needs real typing.

Open questions from M1.4 (§8i) that are still open are worth a pass too: the pairing answers, Can't
reach, Access revoked while closed, and the DNS case.

**Following the app in front**
- [ ] On the main screen, above the bottom bar: a slim row with **General · Auto** on the left and Copy,
      Paste, Undo, Switch app, Desktop. The touchpad is still large (*Note:* does it feel smaller?).
- [ ] Click into VS Code on the PC: within about half a second the row shows **VS Code · Auto**:
      Terminal, Commands, Go to file, Source, Debug.
- [ ] **Terminal** toggles VS Code's terminal (Ctrl+`). *Note:* your PC's keyboard layout, and whether
      it worked; on some layouts Ctrl+` is another key.
- [ ] **Commands** opens the Command Palette, **Go to file** opens Quick Open, **Source** shows Source
      Control. **Debug** starts debugging (F5); in a folder without a launch configuration VS Code asks
      which debugger to use, which is still right.
- [ ] Click into Chrome: **Chrome · Auto** with ← → ↻, Next tab, New tab, Close tab, Address, Find. The
      row scrolls sideways for the last ones. Try each in a spare window.
- [ ] Alt+Tab quickly through several windows on the PC: the row doesn't flicker, and ends on the app
      you stop at.
- [ ] The desktop (Win+D), File Explorer, Notepad: the row goes back to **General**.
- [ ] An app running as administrator in front: General; its actions are refused as before.

**Ableton Live** (your version: *Note* it)
- [ ] Click into Live: **Live · Auto** with Play/Stop, Record, Metronome, Undo, Redo, View.
- [ ] **Play/Stop** (Space) and **Record** (F9, Arrangement record) do what their names say.
- [ ] **Metronome**:
  - Live 12: it toggles the metronome (Live 12's O). *Note:* does it work with Live's Computer MIDI
    Keyboard on (M)? If not, set Shift+O or your own key (below) and note what worked.
  - Live 11 or older: the button is dashed and tapping it opens the key setup. Map a key in Live (Ctrl+K,
    click the metronome, press the key, Ctrl+K), pick the same key in Companion, then try it.
- [ ] **View** (Tab) switches Session and Arrangement. *Note:* if Live's "Use Tab to Move Focus" is on,
      Tab moves the focus instead.
- [ ] Optional: add **Tap** (tap tempo, no default key) and set it up the same way.

**Locking a profile**
- [ ] Tap the row's profile name: the sheet shows **Automatic** (with what is in front now) and the
      profiles. Pick **Ableton Live**, then Done: the row shows **Live · Locked**.
- [ ] With Chrome in front, the locked Live buttons are dimmed. Tap **Play/Stop**: the phone says
      **Ableton Live isn't in front on the PC, so nothing was pressed**, and Chrome receives nothing
      (no space typed or page scroll).
- [ ] Bring Live to the front: the same buttons work, still locked.
- [ ] Back to **Automatic** in the sheet: the row follows the PC again.

**Customizing**
- [ ] In the sheet, under Buttons, pick **VS Code**: move Debug up (↑), remove Go to file (−), add
      **Stop** (+ Stop) and a general action (+ Copy). The row shows the new order at once.
- [ ] **Reset VS Code to its defaults** (tap twice): the default row comes back.
- [ ] Swipe the app away and open it again; restart the iPhone: the row, its order, the lock and your
      Live keys are all kept.
- [ ] Settings › Controls › **Actions row** off: the row disappears and the touchpad grows; on again.

**Nothing else changed**
- [ ] With a panel open (Keyboard, Transfer, Actions) the row steps aside; it is back when the panel
      closes. Actions opens on the app's page (VS Code, Chrome or Ableton Live) when one is in front.
- [ ] Touchpad feel, taps, scrolling, pinch, drag lock, keyboard mode (a tap on the pad keeps it open),
      Transfer, pairing: as before.
- [ ] Press a row button and, while your finger is still down, switch apps on the PC with the mouse:
      the row doesn't change under your finger, and the action goes only to its own app.
- [ ] Landscape: the row gets slimmer with the rest of the layout.

## 8k. The desktop app (M1.6)

Build it with `npm.cmd run publish:desktop` and quit any console host first (both use port 47615).

**Starting**
- [ ] Double-click `dist\companion\Companion.exe`: no console window. An icon appears in the
      notification area (^ next to the clock). *Note:* how long until it appears.
- [ ] Windows Firewall asks once for this `Companion.exe`: allow Private networks only.
- [ ] Hover the icon: "Companion · Running on “<your network>”". Right-click: the status, "No phone
      connected", Pair a new device…, Settings and devices…, Quit Companion.
- [ ] Double-click `Companion.exe` again: the running copy's window opens; Task Manager shows one
      `Companion.exe`.

**Your iPhone, already paired**
- [ ] Open the Home Screen app: it connects as before (same trusted devices). The icon gets a green
      dot; the menu says "Connected: iPhone · Home Screen".
- [ ] Touchpad, keyboard, Transfer, the action row: as before. Notepad is enough.

**Pairing without a console**
- [ ] Window › Pair a device › New code: a QR code, the 8-digit code and a countdown.
- [ ] On the iPhone (Settings › Connection › Pair again, or another app), Scan QR code: the window comes
      forward with the request, the phone's name, "scanned the QR code", and a 6-digit code that matches
      the iPhone. **Deny**: the iPhone says it was declined.
- [ ] New code, Enter code on the iPhone, **Approve**: paired; Devices lists it.
- [ ] Type an old or wrong code: the window explains it, as the iPhone does.
- [ ] Devices › Revoke… a test entry: it asks first, then disconnects that phone ("Access revoked").

**Settings and lifecycle**
- [ ] Settings › Start with Windows: tick it, sign out and in: the icon appears without a window. Untick
      it: the next sign-in doesn't start Companion.
- [ ] Rename the certificate folder temporarily and Restart the host: red icon, a clear message, no
      HTTP. Put it back, Try again.
- [ ] Start the console host first, then Companion.exe: "another Companion is using the port", nothing
      crashes or gets closed. Quit the console host, Try again.
- [ ] Sleep the PC, wake it: the iPhone reconnects by itself.
- [ ] With a phone connected and Drag lock on, Quit Companion: the PC's mouse button is released and
      the icon disappears.
- [ ] Optional, for an hour: Task Manager › Details › `Companion.exe` CPU and memory. *Note* them.

## 8l. First run, the new window and the release ZIP (M1.7)

Build with `npm.cmd run package:release` (→ `dist\release\Companion-<version>-win-x64.zip`). Your running
`dist\companion` copy isn't touched by the build.

**A. Your existing installation (keep it as it is)**
- [ ] Quit the running Companion. Start the new `Companion.exe` from the release folder (or publish it to
      `dist\companion`): no setup appears. The window opens on Overview, and your iPhone connects with its
      existing pairing (no new pairing).
- [ ] Overview: Running · your network · your phone · "Secure connection: Valid until … (expires …)" for the S1
      files · Start with Windows as you left it.
- [ ] Devices: each phone with its full name, Connected now / Not connected, dates. Revoke a test entry: it
      asks first.
- [ ] Settings: Start with Windows unchanged. If it points to `dist\companion` and you run another folder,
      it says so; nothing changes unless you tick the box.
- [ ] Activity: readable; no typed text, codes or tokens.
- [ ] The window: dark title bar, dark controls, text readable at your display scale. Resize it small: text
      wraps, nothing is cut off. *Note* anything that looks wrong (a screenshot helps).

**B. A genuinely fresh PC** (another PC, a VM, or at least a new Windows user account: no Node, .NET or repo)
- [ ] Copy the ZIP there. Unblock it, extract it, and start `Companion.exe`. *Note* exactly what SmartScreen
      shows.
- [ ] The setup opens on Welcome. Network: "Allow “<your Wi-Fi>”" (check the name).
- [ ] Secure connection, with a new dynv6 account (or your existing one with a new token):
  - [ ] Open dynv6.com, sign up, confirm the e-mail;
  - [ ] Keys › add an HTTP token, paste it, Connect;
  - [ ] "Create a new private name";
  - [ ] tick the agreement, Get certificate.
  - *Note:* how long each step took. This is the first real Let's Encrypt issuance by Companion's own client.
- [ ] Optional first: run `Companion.exe --acme-staging` to see the flow against the staging CA (its
      certificate isn't trusted, so stop after this step, then delete `%LOCALAPPDATA%\Companion\https`).
- [ ] Getting ready: Running, valid until …, phones on “…” can connect, "The name points to this PC" (may
      take a minute). Windows Firewall asks once: allow Private.
- [ ] Pair: scan with the iPhone Camera, open in Safari, codes match, Approve: the setup moves to "You're all
      set" when the phone connects.
- [ ] Quit Companion during the setup (after the certificate) and start it again: it resumes at Getting ready or
      Pair, and doesn't ask for the token again.
- [ ] Finish without ticking Start with Windows. Sign out and in: Companion doesn't start.
- [ ] `%LOCALAPPDATA%\Companion`: `desktop.json` (no token), `https\*.dpapi`, `renewal.json`. Nothing new in the
      app's folder.

**C. iPhone Safari and the Home Screen app** (on the fresh PC's new name)
- [ ] Safari opens `https://pc-….dynv6.net:47615` with no certificate warning; Add to Home Screen; the app
      opens full screen and reconnects after closing it.
- [ ] Touchpad, keyboard, Transfer and the action row work as before.

**D. Network changes and the firewall**
- [ ] Turn Wi-Fi off and on: the icon goes amber and back; the iPhone reconnects.
- [ ] If you can: join another network (hotspot) → "Waiting: on a network you haven't allowed"; no question pops
      up by itself; back home it reopens.
- [ ] Windows Security › Firewall › Allow an app: "Companion" is allowed on Private only.

**E. Start with Windows**
- [ ] Tick it in Settings; sign out and in: only the icon, no window; Overview says On. Untick it.

**F. Certificate renewal and recovery** (can be done later)
- [ ] Settings › Secure connection shows "renewed automatically around …". **Renew now** says "Nothing to do yet"
      when it isn't due.
- [ ] Unplug the internet, Renew now: a clear failure, with when it retries; Overview shows it with "Renew
      now"; plug back in and Renew now works (within Let's Encrypt's limits: don't repeat it many times).
- [ ] Around the renewal date (about two months): the certificate renews by itself while the iPhone stays
      connected (Activity: "New certificate … Phones keep their connection").

## 8m. Keyboard mode: one row and the palette

Build with `npm.cmd run publish:desktop` after quitting Companion (or test with `npm.cmd run dev` over HTTPS).
Notepad in front on the PC.

- [ ] Keyboard: one row only (field, …, Done), no row of Esc/Tab/Ctrl… keys. The row lines up with the
      touchpad's edges, the dot is inside the field, and the gap above the row matches the gap under the
      palette. Type English and Hebrew; Backspace; Return. Same as before.
- [ ] Tap …: the palette appears at the top of the touchpad, as wide as the pad, with no strip of the pad
      showing along its left edge or under it. The iPhone keyboard stays open.
- [ ] With the palette open, move the pointer on the free touchpad below it; tap to click; two-finger scroll;
      tap-and-drag. All work. Switch between Shortcuts, Keys, F1–F12 and Media: the palette changes height,
      the touchpad follows, and keeps working.
- [ ] Tapping palette buttons never moves or clicks the PC's pointer.
- [ ] Keys: Esc, Tab, ← ↑ ↓ → work (and repeat while held, except Esc).
- [ ] Shortcuts › Start opens Start every time (one tap). Tap it again: Start closes.
- [ ] Keys: Ctrl, Alt, Shift, Win are four equal buttons, with no text beside them. Ctrl (outlined; "Ctrl +
      next key" appears under the row and goes away after the key), then type `a` on the iPhone keyboard: Select all in Notepad;
      Ctrl turns off by itself. Ctrl, Shift, then → : selects a word. Win, then ← : snaps Notepad left.
- [ ] Arm Alt and close the palette (✕ or …): reopen it: Alt is off. Arm Ctrl and tap Done: back to the
      touchpad, nothing stays pressed on the PC.
- [ ] Turn the iPhone sideways: the palette stays compact, the touchpad keeps a usable strip, a long page
      scrolls inside the palette. With the keyboard open in landscape (very little room), … is hidden as before.
- [ ] Actions panel (dock): Keys page shows Esc, Tab and the arrows; no Ctrl/Alt/Shift/Win there.
- [ ] Turn Wi-Fi off and on with Ctrl armed: after reconnecting, nothing is armed.

## 8n. Local HTTPS and the simplified Settings (M1.9)

**Local HTTPS (experimental):** the full device checklist is in [local-https.md §9](local-https.md#9-real-iphone-acceptance-checklist)
(trust, Safari and pairing, features, Home Screen app, network and name, replacing and switching back). Use a copy of
this branch's build, not your permanent installation, ideally on a second Windows user or test PC.

**Settings (any installation, including yours):**
- [ ] Settings shows four sections: General, Connection, Network, Advanced. With all well, Connection says "The secure
      connection is working" and the method; no file paths or certificate data until *Show details* / *Show technical
      details*.
- [ ] *Manage connection…*: Trusted HTTPS shows as in use, Local HTTPS as experimental. Back returns to Settings.
- [ ] *Manage allowed networks*: your home network, marked "this network". Don't forget it unless you mean to.
- [ ] Your existing installation: no setup appears, the address and phones are unchanged after updating.

**Onboarding (M1.9 polish), with a test copy:**
- [ ] Getting ready: answer Windows Firewall's prompt; the Windows Firewall row turns green by itself within a few
      seconds (no Back and Continue).
- [ ] Put Companion on your iPhone: the *Open Companion* code opens the page in Safari without pairing; the Home Screen
      card's steps match what Safari shows on your iOS version (Share, or ⋯ then Share).
- [ ] Pair from the Home Screen app; its preferences then stay with it.
- [ ] In the test copy, Start with Windows is greyed out with a short note (no dialog).

## 9. Known limits (expected, not failures)

Development transport: unencrypted HTTP, pairing lost when the host restarts, no text transfer and no
keyboard. A new IP means a new origin (pair again); elevated windows and UAC prompts don't accept
injected input. Get from PC can't recognize sensitive text from apps that set no privacy marker.
Typing or clicking on the PC itself, in the same text field, isn't seen by the phone: its next
correction applies at the PC's caret.

## Report template

```text
Date / tester:
iPhone model, iOS + Safari version:
PC model, Windows version, display scaling:
Network (router, band, guest/isolation?):
Taps from unlock to touchpad:
RTT median / p95 (desk, couch):
Failures (section.item + what happened):
Feel notes (pointer speed, acceleration, scroll, tap accuracy):
```
