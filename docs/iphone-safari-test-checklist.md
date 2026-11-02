# Manual test checklist: iPhone Safari (M0)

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
- [ ] Double-tap = double-click (open a desktop folder).
- [ ] Two-finger tap = right click (context menu appears).
- [ ] Left/Right buttons click; holding **Left** while moving with another finger drags a window.
- [ ] **Drag lock**: lock, move a window with one finger, tap the pad (or Drag lock again) to drop.
- [ ] Long press on the pad does nothing (no text selection, no callout, no context menu).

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
- [ ] "Forget this PC" requires a second tap, then asks to pair again.

## 5. Interruptions (stuck-button checks)

For each case, start a drag (hold Left or use Drag lock), then trigger the interruption, then
check on the PC that **no mouse button is still held** (click elsewhere and see whether a drag continues).

- [ ] Open Control Center mid-drag.
- [ ] Pull down Notification Center mid-drag.
- [ ] Lock the phone mid-drag.
- [ ] Switch to another app mid-drag, then come back (the page should reconnect by itself).
- [ ] Receive a call or alarm mid-drag (if practical).
- [ ] Rotate the phone mid-drag.

## 6. Connection loss and recovery

- [ ] Turn Wi-Fi off on the phone mid-drag → PC releases the button within ~7 s; phone shows "Connection lost".
- [ ] Turn Wi-Fi back on → reconnects automatically (or with "Retry now") without pairing.
- [ ] Quit the host (**Q**) → phone shows reconnecting; restart the host → phone asks to pair again (expected in M0).
- [ ] Open the page in a second Safari tab → first tab shows "Another device took control" and does not grab control back automatically; "Take control" works.
- [ ] **R** on the PC → phone shows "Access revoked".

## 7. Measurements (record numbers, don't estimate)

- [ ] Settings → round-trip time: record **median and p95** after ~1 minute of use, at the desk and from the couch.
- [ ] Compare feel with Windows "Enhance pointer precision" **on** (current setting on this PC) and **off**
      (Settings › Bluetooth & devices › Mouse › Additional mouse settings › Pointer Options). Note which defaults feel right.
- [ ] Optional: film the phone and monitor at 120/240 fps to estimate end-to-end latency (touch → cursor).
- [ ] Note any stutter, bursts or lag spikes, and whether they correlate with idle periods (Wi-Fi power save).

## 8. Security spot checks

- [ ] From another device on the LAN, open `http://<pc-ip>:47615/` and try the old QR URL → it can't be used.
- [ ] With the host stopped, the phone can't do anything.
- [ ] Windows Firewall rule allows Private only (`wf.msc` › Inbound rules).

## 9. Known limits (expected, not failures)

Unencrypted HTTP; pairing lost when the host restarts; a new IP means a new origin (pair again);
no keyboard, media keys, context actions or transfers yet; elevated windows and UAC prompts don't accept injected input.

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
