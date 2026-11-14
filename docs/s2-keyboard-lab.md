# S2: iPhone keyboard lab

Status: **run by the owner on 2026-11-03/04** (17 core scenarios; dictation and the optional ones
skipped). Findings, open questions and the proposed capture design: [s2-results.md](s2-results.md).
Scenario 15 (touchpad while typing) was not testable in this layout: the pad was off-screen with the
keyboard open. Development only.

The M1.2 keyboard captures what you type on the iPhone and sends it to the PC. How Safari reports
typing (autocorrect, predictions, swipe, dictation, Hebrew, Backspace on an empty field, emoji) isn't
reliably documented, so the capture design is decided from recordings made on your iPhone, not from
guesses ([m1-plan.md §4.2](reports/m1-plan.md#42-iphone-safari-capturing-text-reliably)). The lab records
exactly what Safari delivers to a test field, scenario by scenario, and saves each recording on your PC.

## What it records, and what it never does

- **Only its own test field**, and only between **Start** and **Stop**: keyboard events (`keydown`,
  `keyup`, `beforeinput`, `input`, composition), the field's text and cursor after each change, focus
  changes, the visible screen size (the keyboard opening and closing), and whether the touchpad was
  touched (when, never where).
- **Dummy phrases only.** Each scenario says exactly what to type. Paste and drop into the field are
  blocked, so nothing from the iPhone clipboard can end up in a recording.
- **Nothing is typed on the PC.** The lab never sends keystrokes. The touchpad above it works as usual.
- **In memory until you tap Save on PC.** Save sends the recording to the host over the existing HTTPS
  connection (as a lab transfer that can only write a file), into the folder you give the host. Nothing
  is stored on the phone; **Discard** or closing the page drops it. Nothing goes anywhere else.
- **The PC never prints the content.** The console says "Keyboard lab recording from "iPhone" saved
  (N characters)". The file name is chosen by the PC (`s2-<scenario>-<date>-<time>-<n>.json`), and an
  existing file is never overwritten.
- **Also in each recording:** Safari's user agent (iPhone model class and iOS version), screen size,
  the field settings, and your two yes/no answers after Stop.

## Before you start (PC, about 2 minutes)

1. On the PC, in the repository on branch `m1.2-keyboard`, start the host with HTTPS and a lab folder
   (PowerShell):

   ```powershell
   npm.cmd run dev -- --tls-cert "$env:LOCALAPPDATA\Companion\S1\cert\fullchain.pem" --tls-key "$env:LOCALAPPDATA\Companion\S1\cert\key.pem" --keyboard-lab "$env:LOCALAPPDATA\Companion\s2-lab"
   ```

   This is the normal host, as in your earlier device tests: the touchpad moves and clicks on the PC.
   The startup lines include:

   ```text
   Lab         keyboard lab (S2): open https://<name>.dynv6.net:47615/?lab on the phone; recordings are saved in C:\Users\…\AppData\Local\Companion\s2-lab
   ```

2. Leave something harmless focused on the PC (an empty Notepad window, or the desktop). The lab
   doesn't type there, but the touchpad scenario clicks.

## On the iPhone

1. In **Safari** (the same browser you paired), open the URL from the console line above:
   `https://<name>.dynv6.net:47615/?lab`. It connects with your existing pairing: you should see
   **Connected** and **HTTPS**, the touchpad, and below it a dashed **Keyboard lab · S2 · dev only** panel.
   If Safari asks to pair, open the normal page once from the QR code, then the `?lab` URL again.
2. Keep the iPhone in **portrait**, and use the **English (US)** and **Hebrew** keyboards as you normally
   do. Leave your keyboard settings (Auto-Correction, Predictive, Slide to Type, Dictation) as they are
   now, and tell me if any of them is off.
3. For each scenario, in order:
   1. Pick it in the list at the top of the panel (it starts at **1. English typing**). Picking a
      scenario also sets the field up for it.
   2. Read the steps, tap **Start**, then follow the steps exactly, typing only the phrase shown.
   3. Tap **Stop**. The keyboard closes and the panel shows what Safari delivered.
   4. Tick **The keyboard closed when I didn't expect it** or **The field showed text I didn't type** if
      either happened.
   5. Tap **Save on PC**. "Saved on the PC." appears. Then tap **Next scenario**.

   Made a mistake? Tap **Discard** (or just Start again) and redo the scenario. The panel scrolls if it
   doesn't fit above the keyboard.

### The scenarios (about 25 minutes)

The panel shows the full steps; this is the overview. Scenarios 18-20 are optional.

| # | Scenario | What you do | Answers |
|---|---|---|---|
| 1 | English typing | Type *The quick brown fox jumps over the lazy dog.* | Event shape of plain typing |
| 2 | Autocorrect on | Type *teh* + space, *recieve* + space; Backspace once after a correction | Is a correction `insertReplacementText` or plain inserts? |
| 3 | Autocorrect off | Same words with autocorrect off; note whether suggestions still show | The setting's effect; the default to choose |
| 4 | Predictive text | *Good mor* → tap "morning"; *See you to* → tap a suggestion | What a tapped prediction delivers |
| 5 | Selecting and replacing | *red apple pie*; double-tap "apple", type *cherry*; Select All + Backspace | Mid-text replacements; large deletions |
| 6 | Backspace and the empty field | *delete me please*; Backspace 3×; hold until empty and beyond; 3 more taps | **Is Backspace on an empty field reported?** |
| 7 | Backspace with a sentinel | Same, with an invisible character kept in the field; then *Again* | Does a sentinel catch it? Side effects on capitals? |
| 8 | Hebrew | *שלום עולם, מה שלומך?*; tap a suggestion if offered; Backspace 2× | Hebrew, RTL punctuation, suggestions |
| 9 | Mixed languages | *Hello* → Hebrew *שלום* → back to English *123 end* | Switching keyboards mid-sentence |
| 10 | Emoji | 👍, 👋🏽 (skin tone), 🇮🇱; Backspace once | Multi-unit characters; what one Backspace removes |
| 11 | Swipe typing | Swipe *hello*, then *world* | One insert per word? Automatic spaces? |
| 12 | Dictation | Dictate *testing one two three* | Composition or inserts; revisions |
| 13 | Moving the cursor | *one two three*; space-bar trackpad to between "one" and "two"; type *and*; tap the end | Cursor moves without text changes |
| 14 | Return key | *line one*, Return, *line two* | What Return delivers in a multi-line field |
| 15 | Touchpad while typing | Keyboard open; move, tap and two-finger scroll on the pad; type *after pad* | **Does the pad close the keyboard or take the focus?** |
| 16 | Buttons next to the field | *abc*; tap the test buttons Esc, Shift, ←, Reset field; type *def* | **Can a key strip keep the keyboard open?** |
| 17 | Opening and closing the keyboard | Open, close (⌄ or Done), open, rotate to landscape and back | Visible-area sizes for the layout |
| 18 | Return in a single-line field *(optional)* | *single line*, Return | Return in a one-line field |
| 19 | Undo gestures *(optional)* | *undo test*; shake to undo; three-finger swipe left | Do undo gestures arrive, and can the page cancel them? |
| 20 | Composition *(optional)* | Only with a Japanese or Chinese keyboard installed: *nihon* + pick a candidate | Marked text |

The test buttons under the field (**Esc**, **Shift**, **←**, **Reset field**) send nothing; they only show
whether our own buttons can be tapped without closing the keyboard. **Reset field** empties the field the
way the M1.2 keyboard would after Enter.

## After the run

1. Stop the host with **Q** in its console (or Ctrl+C).
2. Tell me "S2 done" and, briefly:
   - your iPhone model and iOS version (Settings › General › About);
   - which scenarios you skipped or redid;
   - anything the recordings can't show: whether the suggestion bar was visible with autocorrect off
     (3), whether dictation showed a grey/underlined preview while you spoke (12), and anything that
     surprised you.
3. I'll read the files in `%LOCALAPPDATA%\Companion\s2-lab` and write up the findings and the proposed
   text-capture design for your review **before** building the keyboard UI. If we keep any recording as
   a unit-test fixture, it goes into the repository only after you've confirmed it holds just the dummy
   phrases. You can delete the folder whenever you like.

## Troubleshooting

| What you see | Why, and what to do |
|---|---|
| "Saving needs the secure HTTPS connection to your PC, and a host started with --keyboard-lab" | The page isn't on `https://`, or the host was started without `--keyboard-lab`. Check the URL and the start command |
| "The PC is not accepting lab recordings" | Same as above: the host runs without `--keyboard-lab` |
| "Not connected" / Pair this phone | Start the host, then reload. If asked to pair, pair from the QR code on the normal page, then open `?lab` again |
| "Another device has control" | Another tab or the Home Screen app took over: close it and reload the lab |
| The field ignores taps | Tap **Start** first: the field is read-only while not recording |
| The keyboard hides the steps | Read the steps before tapping Start, or scroll the panel |

## How it works (for the engineering record)

- Phone: `src/web/src/lab/` (`recording.ts`: entry format and limits; `recorder.ts`: listeners, only
  while recording; `analysis.ts`: the summary after Stop; `scenarios.ts`; `LabPanel.tsx`). Loaded only
  for `?lab` (a separate bundle), in place of the mouse buttons, so the touchpad stays live above it.
- A recording is capped at 2,000 entries and 200 KB of events, so a save always fits one transfer
  (256 KB). Field values are clipped to 300 characters.
- PC: `KeyboardLabArchive` validates the JSON (`kind`, `version`) and writes it with `FileMode.CreateNew`
  in the `--keyboard-lab` folder. The `lab` delivery is an ordinary `transfer.text`: TLS, the
  `clipboard` feature (granted only to devices paired over HTTPS on approved networks), the transfer
  limits and stop-and-wait all apply. Without `--keyboard-lab` the host answers `not_available`.
- Checked automatically: unit tests for the format, analysis and scenarios; host tests for the archive
  and the delivery (HTTP refused with 4009, no flag → `not_available`, invalid content, never
  overwriting, nothing printed); the browser check records in real Chrome, taps a test button (the field
  keeps the focus), touches the pad, stops by tap, and over HTTPS saves the file and confirms no lab text
  reached the host output. Chrome is not Safari: the iPhone run is the experiment.
