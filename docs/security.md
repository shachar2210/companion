# Security (M0 → M2.5)

> **Two transports.** With `--tls-cert`/`--tls-key` the host serves HTTPS/WSS with a publicly trusted
> certificate ([s1-https.md](s1-https.md)). With `--insecure-dev-http` it serves the unencrypted
> development transport described in the M0 notes below. It never falls back from one to the other.

> **The development transport is plain HTTP + WebSocket on the local network.** The host refuses
> to start without a transport choice, and both the console and the phone UI label the session as
> insecure. Do not use it on networks you do not trust. It never gets clipboard, keyboard or other
> sensitive features: the host enforces this (feature gating, below), with no exceptions.

## M1.0a: the foundation for sensitive features

| Threat | Mitigation | Tested by |
|---|---|---|
| A credential that crossed the LAN in clear text becomes lasting trust | Only devices paired **over HTTPS** are saved. The development transport never reads or writes the trust store; its trust stays in memory, 12 h from pairing, gone on restart. The phone's HTTP and HTTPS credentials live in different origins anyway | `TrustTests.The_development_transport_never_stores_trust…`, `DeviceRegistryTests.Devices_paired_without_TLS_are_never_stored` |
| Trust file read or changed by someone else | `%LOCALAPPDATA%\Companion\trusted-devices.dpapi`, encrypted with DPAPI for the current Windows user, with a per-file purpose (entropy) so one Companion file can't be swapped for another. It holds id, name, SHA-256 of the secret (never the secret), paired-at and last use. Any change makes decryption fail | `DpapiStoreTests` |
| Damaged or tampered trust file | Nothing is trusted partially: an unreadable file, or one bad entry, means **no device is trusted**, a console warning, and the file moved aside to `.unreadable` | `DpapiStoreTests`, `DeviceStoreFormatTests`, `DeviceRegistryTests` |
| Forgotten devices keep access | Trust ends after **90 days without use**. Last use is saved at most every 12 h (fewer disk writes), so after a restart expiry can come up to 12 h early, never late | `DeviceRegistryTests` (fake clock), `TrustTests.A_stored_device_unused_for_90_days…` |
| A lost phone stays trusted | **X** then the device number revokes one device: it is removed and saved first, then its session is closed with `4007` (releasing its buttons). A session racing to authenticate rechecks trust after activation. **R** still revokes all | `TrustTests.Revoking_one_device…`, smoke test |
| A revocation undone by a restart because it couldn't be saved (SEC-1) | Saves are atomic and durable (temp file, write-through, one `MoveFileEx` replace). "Revoked" is shown only once the save succeeded. If it fails: **all trust is suspended in this process** (every session closed; phones not revoked get `1001` and keep their credential; no pairing), and the old file is made unusable (delete → rename → empty in place), so a restart trusts no one. If all of that fails, the console shows **REVOCATION NOT DURABLE** with a recovery procedure, and Q asks for confirmation. Saving is retried every 10 s; success resumes trust | `DeviceRegistryTests` (failure injection), `RevocationDurabilityTests` (real files held open or blocked, host restarts) |
| Silent eviction of a trusted device | At most **4 devices**. A full PC shows the list and issues no pairing code until one is revoked; approving a pairing that lost the race for the last slot is refused (`4004`) | `TrustTests.A_full_PC…`, `TrustTests.Approving_a_pairing_after…` |
| Keyboard or clipboard over unencrypted HTTP | **Feature gating on the host:** features only for TLS sessions, of devices paired over TLS, from this PC or an approved network. Every message type declares the feature it needs; a message needing a missing feature closes the session (`4009`). No feature exists yet, so `session.ready.features` is always empty | `FeaturePolicyTests`, `MessageGateTests`, contract fixtures |
| Host reachable on a café or hotel network | **Approved networks:** the LAN listener only runs on networks approved on the PC, recognized by the Windows network ID (derived from the network's signature, e.g. the gateway's MAC address), not by its name or Public/Private category. Unapproved or unidentifiable networks: this PC only | `LanAccessPolicyTests`, `ApprovedNetworksTests` |
| The PC moves to another network while the host runs | The host re-verifies on every Windows network event and every 5 s. If the address left its adapter, Windows cannot identify the network, or it is not approved, LAN access closes at once: new LAN connections are dropped **before TLS**, open LAN sessions are closed (`1001`, buttons released). It reopens only on the same address and an approved network ID. No firewall rule, router setting or network profile is changed | `LanAccessMonitorTests`, `LanAccessTests` |
| Floods and oversized messages starving input | 1 KB frames before authentication; afterwards 32 KB frames, but each message must fit its type's limit (1 KB for all current types). Separate budgets for motion (dropped), control, keyboard and transfer (each closes when exceeded) | `MessageLimitTests`, `MessageGateTests`, `SessionTests` |
| Spoofing the console through a network name | Wi-Fi names come from whoever runs the network; control and bidi characters are replaced before display or storage | `DisplayTextTests` |

**Not protected in M1.0a (known limits):**
- **Network IDs are not cryptographic.** An attacker who clones your Wi-Fi name *and* your router's
  MAC address could make Windows treat their network as yours. They would still need a paired
  phone's credential (or your approval at the PC) to do anything, and over HTTPS they can't read it
  from the air.
- **Other software running as you** can read the DPAPI files, like any of your data. Out of scope,
  as before.
- **A revocation that can't be made durable at all.** If writing, renaming, deleting and emptying
  the trust file all fail, a crash, Ctrl+C or a closed console window (which can't ask for
  confirmation) leaves the old file usable. Delete it before starting the host again, as the console
  instructs. Until then the running host trusts no one ([m1.0a-report.md](reports/m1.0a-report.md#sec-1-durable-revocation-found-2026-11-03-fixed-before-the-merge)).
- **Network changes reopen automatically only for the same address.** A new DHCP address, or a new
  network, needs a host restart (and an approval, for a new network).

## M1.1: text and clipboard transfer

| Threat | Mitigation | Tested by |
|---|---|---|
| Clipboard text over the unencrypted development transport | Every transfer message needs the `clipboard` feature, granted only to TLS sessions of devices paired over TLS on an approved network (M1.0a). Otherwise the host closes the session (`4009`) before the message is processed; the page also disables its buttons, but the host does not rely on that | `TransferTests.Transfers_are_refused_over_the_development_transport…`, `…before_authentication…`, smoke test, browser check (HTTP) |
| The PC clipboard leaking without the user knowing | Read only on an explicit tap (`clipboard.get`); no listener, no polling, no background sync. The console shows a line for every transfer ("PC clipboard sent to …"), so the PC user sees each read | `TransferTests.Transfer_reports…`, review |
| Sending content an app marked private | Before reading any text, the host checks the markers Windows defines for clipboard history and cloud sync (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory` = 0, `CanUploadToCloudClipboard` = 0) and the older `Clipboard Viewer Ignore` convention. Marked content is refused (`private`) without being read. **Best effort:** apps that set no marker can't be recognized, which is why the clipboard only leaves the PC on a tap | `ClipboardPrivacyTests`, `Win32ClipboardTests` (real clipboard in an isolated window station) |
| Text from the phone ending up in Windows clipboard history or cloud sync | Text the host writes carries `CanIncludeInClipboardHistory` = 0 and `CanUploadToCloudClipboard` = 0, plus Companion's own marker. The marker plus the clipboard sequence number let that text go back to the phone; another app reusing the marker doesn't bypass the check | `Win32ClipboardTests` |
| A partial or stale transfer reaching the PC | Nothing is delivered until every part arrived and passed the limits; then one clipboard write. Cancel, timeout (30 s), disconnect, replacement, revocation and LAN closure abandon the transfer first; a clipboard write still queued is skipped, and typing stops between chunks | `TransferTests` (cancel, disconnect, revocation while the write waits, disconnect while typing), `InboundTransferTests` |
| Memory or CPU exhaustion | 256 KB per transfer, checked as parts arrive; at most 128 parts of ≤ 16 KB in frames ≤ 32 KB; one transfer per direction per session; the transfer budget (burst 256, 128/s) closes a flooding session. Clipboard text over 256 KB is refused without being copied | `MessageGateTests`, `InboundTransferTests`, `Win32ClipboardTests` |
| Transfers making the touchpad sluggish or delaying a button release | Stop-and-wait parts, the transfer budget separate from motion and control, and the phone holding parts while its socket is backed up. All clipboard work runs on its own thread, never on a session's receive loop | `TransferTests.Pointer_input_keeps_flowing…`, `…button_press_during_a_large_transfer…`, browser check |
| Transferred text in logs | Message records redact text in `ToString`; results carry codes, never text; the console and dry run print sizes only. Canary checks over every path (successful, refused, oversized, out of order) | `TransferTests.Transferred_text_never_appears_in_any_log_output`, `DryRunTextTests`, smoke test, browser check |
| Received text executing in the page | Shown as plain text (React text, never HTML). "Open" appears only for a single `http`/`https` URL and opens it in a new tab with `noopener` | `transfer.test.ts` (`httpUrl`), browser check |
| Pasted or typed text acting as console commands | When Companion's own console has the focus, Ctrl+V or typing would arrive there as key presses (R revokes all, Y approves a pairing, Q quits). The console ignores command keys from just before any injection until 1.5 s after it | `ConsoleCommandPauseTests`, `TransferTests.Paste_and_Type_announce…` |
| Typing into elevated apps or with modifiers held | Paste and Type it check the focused window first: no focus or an app at a higher integrity level (administrator) is reported instead of silently dropped (UIPI). Typing is refused while Ctrl, Alt or Windows is held, so characters can't become shortcuts | `TextInputTests`, `TransferTests` |

**Not protected in M1.1 (known limits):**
- **Unmarked sensitive text.** If the copying app sets no privacy marker, a tap on Get PC clipboard
  sends it.
- **What the user sends.** Paste in PC app and Type it act on whatever window has the focus on the
  PC. Line breaks in Type it press Enter, which can send a message or run a command (the panel says
  so).
- **Memory.** Transferred text passes through process memory (strings and JSON buffers) and is not
  wiped, as before; it is never written to disk or logs by Companion.
- **The phone's clipboard.** Once copied on the iPhone, the text is subject to iOS (Universal
  Clipboard can sync it to the user's other Apple devices).
- **Typing partially.** Cancel or a disconnect stops Type it between chunks; characters already
  typed stay.

## M1.2: keyboard and actions (on the branch, awaiting your device test)

The phone's keyboard mode types on the PC over HTTPS. The `keyboard` feature is granted exactly like
`clipboard`, so the development transport never gets it ([m1.2-keyboard.md](m1.2-keyboard.md)).

| Threat | Mitigation | Tested by |
|---|---|---|
| Keyboard input over the development transport | Every keyboard message needs `keyboard`, gated exactly like `clipboard`: a TLS session, a device paired over TLS, an approved network | `KeyboardSessionTests.A_secure_session_gets_the_keyboard`, `…development_transport…`, `GatingTests`, smoke test |
| A late correction deleting text the phone never typed (after a click, a key or shortcut, a window switch, a refusal, a reconnect) | Every edit belongs to an edit context bound to the focused window and control. The PC closes it on anything that can move its caret and refuses edits of a closed context with `context_changed`. The phone starts its line over on every such event, on any refusal and when an answer is late. Nothing is optimistic or replayed | `KeyboardDispatchTests` (contexts), `KeyboardSessionTests.A_late_correction_after_a_click_key_or_shortcut_never_deletes_on_the_PC`, `…window_switch…`, `…refused_edit…`, `…reconnected_phone…`, `keyboardController.test.ts`, browser check |
| Pasted or dropped text typed into the PC from the compose line | The line blocks paste, drop and the iOS undo gestures; the notice points to Transfer, which has its own limits | `keyboardController.test.ts` |
| A modifier left down on the PC (Ctrl, Alt, Win) | Keys and shortcuts are atomic `SendInput` batches. Only `input.key_hold` leaves a modifier down; the input lease tracks it and releases it on every end path, masked so a lone Win or Alt opens nothing; a release Windows refused is retried | `KeyboardDispatchTests`, `KeyboardSessionTests` (one test per end path), `KeyboardBatchTests.Every_chord_leaves_no_key_down` |
| Text turning into shortcuts | No text, Paste or Type it while the session holds a modifier; Ctrl, Alt or Win held on the PC refuses text | `KeyboardDispatchTests`, `KeyboardSessionTests.Text_is_refused…` |
| Typing replayed into the wrong window after a reconnect | The phone never queues keyboard input; the host keeps nothing between sessions | `connection.test.ts` |
| Actions as a way to run commands | A closed set of action kinds (only `keys`); unknown kinds are a protocol error; no field can name a program, path, command or URL; the built-in catalog is data with no extra rights | Contract fixtures (a `shell` kind is refused), `ActionCatalogTests` |
| Keystrokes landing in Companion's own console | Console commands pause before every keyboard message | `KeyboardSessionTests.Keyboard_input_pauses_the_console…` |
| Typed text or key names in logs | Records redact text and keys in `ToString`; `input.refused` carries codes; the dry run prints counts | `KeyboardSessionTests.Typed_text_and_key_names_never_appear_in_any_log`, `ProtocolContractTests` |
| Flooding | Keyboard budget (burst 120, 60/s) closes the session, releasing everything; every keyboard message ≤ 1 KB | `KeyboardSessionTests.Flooding…`, `ProtocolContractTests.The_largest_keyboard_message_fits…` |
| Keyboard-lab recordings (S2, development only) | Only with `--keyboard-lab`, over TLS with the `clipboard` feature; content validated; the PC chooses the file name and never overwrites; the phone records only its test field, blocks paste and sends only on tap; nothing printed | `KeyboardLabTests`, browser check |

**Not protected (known limits):**
- **Keys held on the PC's own keyboard** combine with the phone's shortcuts, as with a second keyboard.
- **Elevated apps, UAC prompts and the lock screen** don't receive injected input; this is reported
  (`input.refused`) when the focused app's level can be read.
- **The Alt+Tab switcher:** if the connection drops while it's open, releasing Alt picks the highlighted
  window, as on a real keyboard.
- **Typing or clicking on the PC itself, in the same text field,** isn't seen by the host. A focus
  change to another window or control is detected, but a caret moved within the same field is not. The
  phone's next correction (its Backspaces) then applies at the PC's caret.
- **The Backspace unit:** the phone sends one Backspace per character as you see it (a grapheme
  cluster). Some Windows apps may delete only part of an emoji, a flag or an accented letter per
  Backspace. S3 measures this, and it runs only with your permission.

## M1.3 (on the branch, awaiting your device test): pairing inside the app, Home Screen app

| Threat | Mitigation | Tested by |
|---|---|---|
| Guessing the typed pairing code | 8 digits (10⁸), compared in fixed time; 5 wrong codes per ticket withdraw it until the PC shows a new one; approval on the PC still required | `PairingServiceTests`, `PairingFlowTests.A_wrong_code_is_refused…`, browser check |
| A QR code for another origin or another purpose | The in-app scanner accepts only this origin's root with a `#pair=` token; nothing is navigated to | `pairing.test.ts` |
| Taking over or deleting another device's record via `replaces` | Needs that device's secret; verified without recording a use; applied only on approval, with a new device id; an invalid proof is ignored | `DeviceRegistryTests`, `PairingFlowTests` |
| Orphaned records from scanning again | A QR link signs in first when the app holds a credential; pairing again from the same app replaces its record | `connection.test.ts`, browser check (the device list doesn't grow) |
| A refusal wiping a newer credential | Only the refused device's credential is forgotten | `connection.test.ts` |
| The camera | Runs only while the scan view is open; stops on success, Cancel, page hide; frames overwrite one in-memory canvas and leave nothing behind | browser check (the camera stops) |
| The service worker caching something sensitive | HTTPS only; caches only the page, content-hashed assets, icons and manifest; pairing secrets, credentials, clipboard text and typing stay on the WebSocket | browser check (the cache's contents) |
| A stale app after an update | The page is network-first; an offline copy is marked and reloads into a newer version once the PC answers | browser check (offline launch) |

**Not protected (known limits):**
- **Burning tickets.** Anyone on an approved network can send 5 wrong codes and withdraw the current
  ticket. That costs you a press of P; it can't pair anything.
- **Separate storage, separate devices.** Safari and the Home Screen app (and cleared website data)
  pair as separate devices by design. Their names say which; unused ones expire after 90 days.

## M2.1 and M2.2: Screen Preview, Live video and tapping to click

Pictures and video of the PC's screen, and clicks from them, are the most sensitive things Companion does after the
keyboard: they disclose whatever is on screen. Reviewed end to end for 0.1.0-alpha.5 (2026-11-24).

**Who can see the screen.** All four must hold, every time, checked on the PC:

1. The session has the `screen` feature: HTTPS, a device paired over HTTPS, an allowed network (`FeaturePolicy`, as for
   the keyboard). Every `screen.*` and `live.*` message type requires it (`MessagePolicy`); over the development HTTP
   transport there is no Screen Preview at all.
2. The owner's switch on the PC is on (Settings › Screen Preview; `desktop.json` `screenPreview`, **off by default**).
   Only the PC's window changes it; no message can. It is checked for every picture, every Live start and every
   click, and turning it off stops a picture between two of its parts and Live at once.
3. The phone opened the preview (`screen.open`) in this session. A new session never inherits it.
4. The PC isn't locked: the lock screen, the sign-in screen and UAC's secure desktop are never captured (the input
   desktop must be "Default"; when it can't even be opened, that counts as locked). Windows itself blanks windows
   their apps excluded from capture and protected video; nothing works around that.

**Visible on the PC:** while a phone has the preview open, the Overview, Settings and the notification area say who is
viewing, and Activity records when viewing starts and stops (the device's name only).

**Everything stops with the session:** disconnection, the device being forgotten on the PC, another session taking
control, the app going to the background, closing the preview, the switch, the host stopping. Each path ends pictures
in flight and Live's capture and encoder (`ScreenPreviewSession.Abort`; tests for each, including revocation and
replacement during Live).

**Nothing is kept:** pictures and frames exist only in memory, on the PC until their last part is sent, on the phone
as `blob:` URLs (revoked when replaced) and a canvas. They are never written to disk, logged or cached (the service
worker keeps only the app's own files). Save/Share exports a picture only from a tap. Logs and Activity never contain
pointer positions, window titles or anything about a picture beyond who viewed.

**Clicks from the picture** (`screen.point`) need the `screen` feature (stronger than the touchpad, which needs none),
go through the session's own input lease (one controller; released when the session ends), are refused while a mouse
button is held, and are checked by the PC, never trusted from the phone: the picture must be one this session received
whole and fresh (3 s for a still picture; a live frame until the desktop changed, plus 1.5 s), the display exactly where
it was, the PC unlocked, and the top-level window under the point the same as in the picture. A click is never queued
or replayed. A double click is two clicks at one pixel under one hold of the input lock.

**Media and control on one WebSocket.** A deliberate trade-off:

- *For:* no second listener, port, certificate, signaling path or endpoint. The video inherits the session's
  authentication, TLS, the allowed-network gate and its teardown, and there is nothing else to reach it through.
- *Against:* one stream for everything means a large frame could hold up input. Bounded: frames go out in parts of at
  most 32 KB with text messages between them, at most 3 frames unacknowledged (never a queue), input is applied on the
  receive loop independently of sending, and the receive loop never waits on a send (an audit fix in alpha.5, see the
  M2.2 report). Measured: input calls under 0.3 ms and pongs around a millisecond on loopback during full-load Live.
- *Same trust:* a session that may control the mouse could already see the effects of what it does; the screen adds
  disclosure, which is why it has its own switch, off by default, separate from pairing.
- The phone never sends binary messages for the screen: one closes the session. (Since M2.3 the only binary messages a
  phone may send are the parts of a photo the PC accepted; below.)

**Malformed input:** every screen and Live field is range-checked by the host's parser (display 0 to 15, ids at least
1, coordinates fractions in [0, 1), exactly one of `frame` and `live`, known actions and qualities; fixtures for each
rejection). The phone checks the PC's headers too (sizes, part counts), and the PC never sends a frame larger than the
phone accepts.

**Residual risks:**

- **The switch is per PC, not per phone:** while it is on, any trusted phone can open the preview (the PC shows which
  one is viewing). Forget phones you don't use; turn the switch off when you don't need it.
- **Whoever holds your unlocked, paired phone** can see the PC's screen while the switch is on, as they could already
  use its keyboard and mouse.
- **What is on screen is shown,** including notifications and anything typed in clear.
- **Time of check to time of use:** a change *inside* the same window between the picture and the tap (a list
  scrolling) can't be detected; live frames keep that window to about the network delay, still pictures to 3 s.
- **TCP head-of-line:** on lossy Wi-Fi a resent packet delays what follows it, input included, briefly.

## M2.3: photos from the iPhone to the PC

Photos arrive as files on the PC and open there. Reviewed for the M2.3 branch (2026-12-21).

**Who can send a photo.** The session has the `photos` feature (HTTPS, a device paired over HTTPS, an allowed network:
the same rule as the keyboard), every `photo.*` message requires it, and the owner's switch on the PC is on (Settings ›
Photos; `desktop.json` `photos`). The switch is **on by default**, unlike Screen Preview's: a paired phone can already
type anything on the PC, so taking photos it chooses to send adds no power over the PC, and it discloses nothing of the
PC. Turning it off stops a photo on its way at once. No message can change it. Over the development transport there are
no photos at all.

**What reaches the disk, and how.**

- **Only images, judged by their bytes.** The first bytes must be a JPEG, PNG, HEIC, GIF or WebP (`ImageFormats`, the
  fixtures' examples include an EXE, HTML, SVG, PDF, ZIP, MP4, QuickTime, WAV and AVIF, all refused). A name or type
  from the phone is never consulted; none is even sent.
- **The PC chooses the name and the extension:** `Photo <date> <time>.<jpg|png|heic|gif|webp>` in the owner's folder,
  ` (2)` … when taken. So no phone can write outside the folder (no path from the phone), overwrite a file (renamed
  with `overwrite: false`), or leave something Windows would run or render as a page (`.exe`, `.lnk`, `.url`, `.html`,
  `.svg`…): the extension always names an image format.
- **Nothing partial.** A photo stays in memory until every byte arrived and its first bytes checked out; then a
  temporary file is written and renamed. Cancel, a 30 s stall, the switch, and every end of the session drop it.
- **Bounded:** 64 MiB a photo, one photo at a time per session (a second offer is `busy`), the room left on the drive
  checked first (64 MiB must stay free), offers on their own rate budget (64, then 32 a second).

**What opens.** Only when the phone ends a send (`photo.end`), and only the files the PC itself wrote in that send: one
opens with Windows' "open" verb for its image extension (no error dialog: without an app for the format, its folder
opens instead), several open in File Explorer, selected (`SHOpenFolderAndSelectItems`, never a command line). The
owner can choose *Show them in their folder* or *Only save them* instead.

**The phone's binary messages.** Until M2.3 any binary message from a phone closed the session. Now the parts of an
accepted photo are taken: each 1 to 32 KB, never more than offered, at most 8 unacknowledged; an empty or oversized
part, or bytes beyond the size offered, close the session (`4000`, `1009`); any other binary message still does
(`1003`). After the PC stops a photo, at most 8 parts already on their way are discarded, then the rule is strict again.
The receive loop only copies a part into memory and acknowledges it; the folder, the disk and the shell are handled on
a worker, so the touchpad and keyboard never wait for them.

**Privacy.** The phone sends no file names. Logs, Activity and the console carry counts, sizes and the folder in words
("Pictures › Companion"), never a file name or content; results carry codes. On the phone the chosen photos stay in
memory (thumbnails as `blob:` URLs, let go when cleared); the service worker never sees them. Location data inside a
photo travels as the iPhone gives it: iOS's picker removes the location unless the owner turns it on in the picker's
Options (to verify on the owner's iPhone, `photos.md`).

**Residual risks:**

- **Image parsers.** A photo is opened by the owner's photo app (Windows Photos for a JPEG). A crafted image could
  target a flaw in that app or Windows' codecs; only an image the owner's paired phone sent can get there, and that
  phone could already type commands. Choose *Only save them* to keep anything from opening by itself.
- **Disk use:** a paired phone can fill the folder up to 64 MiB short of a full drive, one photo at a time.
- **Whoever holds your unlocked, paired phone** can put pictures on the PC and open them, as they could use its keyboard.

## M2.4: videos to the PC, files to the iPhone, notifications

Reviewed for the M2.4 branch (2026-12-22). Three additions, each behind the same gate as the keyboard (HTTPS, a device
paired over HTTPS, an allowed network); none exists over the development transport.

**Videos and resuming (to the PC).**

- **Still judged by the bytes:** a video is a QuickTime or MP4 file (an ISO `ftyp` box with a brand of the fixtures'
  list, `MediaFormats`); M4A, 3GP, AVIF and anything else are refused (`not_image`). It is saved as
  `Video <date> <time>.mov|.mp4`: the extension still always names a media format the PC detected.
- **Written as it arrives, never under a real name until whole.** A hidden temporary file in the owner's folder
  (`.companion-<32 hex>.tmp`, created new: never an existing file), renamed only once every byte arrived and its
  first bytes were a photo or a video. A refusal, a cancel, the switch and a stall delete it.
- **Resuming is the same device's only.** An interrupted upload is kept for 15 minutes under a random 128-bit key
  (`photo.accept {key}`), tied to the device id that sent it: another device presenting the key starts over, and the
  key never appears in a log (`PhotoOfferMessage.ToString` redacts it). A session closed because the phone broke the
  protocol, flooded it, asked for a refused feature or was revoked keeps nothing. Expired, and on Companion's stop, the
  temporary file is deleted; a crash's leftovers are deleted the next time something arrives in that folder, once a day
  old, and only files with exactly Companion's temporary name.
- **Bounded:** 8 GiB a video, 64 MiB a photo (judged once its first bytes show which it is), one upload at a time per
  session, 64 MiB that must stay free on the drive, at most 8 parts (256 KB) ahead of the disk.

**Files to the iPhone.**

- **Only what the owner chose on the PC goes.** The protocol has no message that asks for a file or names a path; a
  phone can only accept, decline or acknowledge what the PC offers it. The owner chooses with a drop on Companion's
  window, Explorer's Send to, or a file dialog; the outbox lives in memory and holds paths only.
- **What the phone learns:** the file's name (never its folder), a kind and a type from its extension, its size, and
  its bytes. It goes only to the session in control, of a device with the `files` feature.
- **Read when it goes, checked first:** opened for reading only, sharing with other apps; a file whose size changed
  since it was chosen is not sent (`changed`). Folders and links Windows can't read are refused when added.
- **The Send to entry** is a shortcut in the owner's own SendTo folder, written only by the owner's tick (never by a
  test copy), pointing at the running `Companion.exe` with `--send-to-iphone`; a second launch hands its paths to the
  running one over a named pipe only the same Windows user in the same session can open (`CurrentUserOnly`), and only
  full paths are taken.
- **On the iPhone, nothing runs.** What arrives stays in the page's memory as Blobs; only pictures and videos are drawn
  (as `<img>` and a muted `<video>` under `media-src 'self' blob:`), and only types on an allowlist keep their type.
  HTML, SVG, XML, scripts and unknown types are kept as `application/octet-stream`, so the share sheet and a download
  treat them as files, never pages. Names are shown as text (`dir="auto"`), never as markup, and names with path,
  control or bidi characters are refused by the protocol.

**Notifications.**

- **The PC posts only to known push services:** https, port 443, no user information, hosts `*.push.apple.com`,
  `fcm.googleapis.com`, `updates.push.services.mozilla.com`, `*.notify.windows.com` (`PushEndpoints.IsAllowed`). So
  a phone can't use the PC to reach the LAN, the PC itself or any other address (no SSRF), and redirects are not
  followed. A subscription's key must be a valid P-256 point and its auth secret 16 bytes.
- **What a notification says:** the PC's name and counts ("2 photos are waiting"), never a file name, path or content,
  and it is encrypted for that one subscription (RFC 8291; checked against the RFC's own example byte for byte).
  Apple's push service sees that a notification went to a device, when, and its size: not what it says.
- **The PC's identity:** a VAPID key pair (P-256) made on first use, kept DPAPI-encrypted in `push.dpapi` with the
  subscriptions (per state folder). The JWT names a placeholder contact (`mailto:companion@example.com`): Companion
  never sends the owner's e-mail address to a push service.
- **Who gets them:** only trusted devices that subscribed themselves; forgetting a device forgets its subscription, and
  one Apple reports gone (404, 410) is dropped. The owner's switch on the PC turns them off; the phone's *Turn off*
  unsubscribes there too. *Send a test* is limited to one every 30 seconds.
- **The service worker** shows every push it gets as a notification (Safari takes the permission away from a page whose
  pushes show nothing), takes only plain text from the payload, and a tap only focuses or opens Companion's own page.

**Residual risks:**

- **A paired phone can fill the owner's folder** with videos, up to 64 MiB short of a full drive, one at a time; and a
  hidden temporary file may stay up to 15 minutes (a day after a crash) until it is cleaned.
- **Files sent to the iPhone are the owner's choice:** anything sent there can be saved, shared or AirDropped from the
  iPhone by whoever holds it unlocked.
- **Notifications go through Apple** (or another push service, for other browsers): their timing and sizes are visible
  to it, and they need the PC to be online. A stolen `push.dpapi` (with this Windows user's keys) would let someone send
  notifications to the subscribed iPhones, not read anything.
- **Video players and image viewers** on the PC (Media Player, Photos) open what the paired phone sent, like photos in
  M2.3; *Only save them* keeps anything from opening by itself.

## M2.5: the owner's buttons, Now Playing, power, installing and update checks

Reviewed for the M2.5 branch (2026-12-27). The three new features sit behind the same gate as the keyboard (HTTPS, a device
paired over HTTPS, an allowed network); none exists over the development transport. A paired phone could already press any
key, so the bar is: nothing here may do more than the owner set up, or be steered by what a phone sends.

**The owner's buttons.**

- **Made on the PC, pressed by id** (the plan's tier 2): the protocol has no message that names a program, path, address,
  text or keys; `buttons.run` carries an 8-character id that must be one of the owner's buttons (else `unknown`). The phone
  learns only labels, kinds, colors, icon ids (drawn from the phone's own copy of the icon set), the shell's icons and a
  keys button's shortcut.
- **Kept encrypted** (DPAPI, `buttons.dpapi`): a text button may hold an address or a phrase. Checked again when read: a full
  path, an http or https address with a host and no user name (no `file:`, `javascript:` or `ms-settings:`), text without
  control characters, 1–4 chords; a damaged or edited file gives fewer buttons, never another kind. Labels, paths,
  addresses and texts never reach a log (`ButtonDefinition.ToString` and the Activity lines name the kind only).
- **Opening** goes through the shell with the owner's exact path or address (an app the owner chose, its folder as the
  working directory), only after the path still exists; an app that asks for administrator rights still shows Windows'
  own prompt on the PC. **Typing** goes through the same path as Type it (Unicode, no shortcuts), one text at a time.

**Now Playing.**

- **Read only Windows' own media session** (what its volume flyout shows): title, artist, album, artwork, status and
  timeline, and the default output's volume. Nothing about the app or its window, no window titles, no files.
- **Asked for, never pushed:** only while the phone's Media page is open, about once a second, or its Lock Screen controls run,
  less often (M2.6); nothing runs on the PC otherwise. The owner's switch turns it off (answered `disabled`, nothing read). Titles never reach a log; artwork is
  re-encoded on the PC (a JPEG of at most 300 px), so what the phone gets is always a plain picture.
- **Controls** are the session's own (play, pause, skip, seek) and the volume: no more than the media keys already did.
- **Lock Screen controls (M2.6), off until the owner turns them on, on the phone:** the session then goes on while the phone is
  locked or shows another app. Held buttons and keys are released, Live and Screen Preview stop, and nothing but the player's
  own buttons (play, pause, skip, seek) sends anything. It ends by itself when nothing plays, after half an hour paused, or
  when the PC is out of reach.

**Power.**

- **What a paired phone could already do with keys** (Win+L, the power menu), behind the owner's switch (off: `disabled`,
  nothing happens). Sleep, hibernate, restart and shut down **ask on the phone first**; restart and shut down **wait 30
  seconds** in Windows' own countdown, shown on the PC (Overview card, notification, Activity) and cancellable on either
  side; nothing is forced, so apps with unsaved work can still stop it. Only a countdown Companion started is cancelled.
- **Privileges:** Companion enables SeShutdownPrivilege in its own token only for these calls (every user has it). Tests
  never call Windows' power functions: they use stand-ins.

**Installing and update checks.**

- **Per user, no administrator:** `%LOCALAPPDATA%\Programs\Companion`, a Start menu shortcut, and an Apps entry in HKCU.
  An existing folder is replaced only if it has Companion's marker, and only whole (a complete copy first, then a swap).
  Uninstalling deletes only a folder with the marker, and the data folder only when the owner ticks it and it holds
  Companion's `desktop.json`.
- **A second launch's note** (its path and version, over the same per-user, per-session pipe as Send to) only offers an
  update on the Overview: nothing runs until the owner clicks *Update now*, and the path must be a full path to a
  Companion.exe.
- **Update checks are off by default.** When the owner turns them on: one GET a day to GitHub's public releases list of
  this project, with the user agent `Companion/<version>` and nothing else; only this project's release pages on github.com
  are ever offered, and nothing is downloaded or run.

**Residual risks:**

- **A button does what the owner set up** for whoever holds the paired phone, as the keyboard does: a website button opens
  that site, a text button types that text into whatever is in front.
- **What plays on the PC** is visible to the paired phone while Now Playing is on (titles and artwork). With the Lock Screen
  controls on, it also shows on the locked phone, and whoever holds the phone can pause and skip there without unlocking it, as
  with any music app.
- **Power:** a paired phone can lock the PC or put it to sleep at once, and restart or shut it down after 30 seconds unless
  someone cancels.
- **The update check** tells GitHub that a Companion of this version runs at this IP address, once a day, while it is on.

## M0 notes

## What is protected

| Threat | Mitigation | Tested by |
|---|---|---|
| Unknown device on the LAN injects input | No input before authentication; pairing needs a single-use, 5-minute, 128-bit token from the QR **and** approval on the PC | `SessionTests`, `GuardTests`, smoke test |
| Someone races the legitimate phone with a leaked QR | Token is consumed on first use; PC prompt shows device name, IP and a 6-digit code that must match the phone | `PairingServiceTests`, smoke test |
| Replaying an old QR / token | Single use, short expiry, only one valid token at a time | `PairingServiceTests` |
| Guessing a device credential | 256-bit secret, stored as a SHA-256 hash, compared in constant time | `DeviceRegistryTests` |
| Stale or forgotten devices | Development transport: in-memory trust, 12 h expiry, gone on host restart; `R` revokes all and disconnects (HTTPS: see M1.0a above) | `SessionTests` |
| Another web page on the phone drives the socket (cross-site WebSocket hijacking) | `Origin` must be the host's own origin; credential lives in this origin's storage only | `GuardTests` |
| DNS rebinding from a malicious site in a browser on the LAN | `Host` header allowlist (host's own IP/loopback names + port) | `GuardTests`, smoke test |
| Exposure beyond the LAN | Listens only on loopback and the detected private LAN address (never 0.0.0.0); peers must be in the same subnet; private ranges only | `LanAddressingTests` |
| Clickjacking / framing the controller | `X-Frame-Options: DENY`, CSP `frame-ancestors 'none'` | `GuardTests` |
| Script injection into the page | CSP `script-src 'self'` with no inline scripts; device names are rendered as text | smoke test |
| Terminal spoofing through the device name | Control, bidi-override and zero-width characters rejected before display | contract fixtures |
| Oversized or malformed messages, floods | 1 KB messages, depth limit, strict validation, per-connection rate limits, max 8 connections | `GuardTests`, contract fixtures |
| Stuck buttons | Lease-based release on every session end path (see architecture.md) | `InputDispatcherTests`, `SessionTests` |
| Arbitrary command execution | The protocol has no command message; the host only maps validated input to mouse events | contract fixtures (`shell.exec` rejected) |
| Credentials in logs | Records redact secrets in `ToString`; error details never echo client input | `ProtocolContractTests`, `DeviceRegistryTests` |

## What is NOT protected in M0

- **Passive eavesdropping and active tampering on the LAN.** Without TLS, anyone who can observe or
  intercept traffic (shared Wi-Fi, ARP spoofing, a compromised router) can read the pairing token and
  device secret, hijack the session, or **inject code into the page**. This is why M0 is dev-only.
- **Malware on the PC or the phone.** Out of scope.
- **Physical access to an unlocked, paired phone.**
- **Wi-Fi without client isolation is assumed.** Guest networks often isolate clients (the phone can't
  reach the PC); that is a connectivity limit, not a protection.
- **No privilege boundary inside the PC.** The host runs as the user (not elevated, by design).
  Windows blocks injected input into elevated windows (UIPI) and the secure desktop.

## Network exposure

### Why the phone connected on a "Public" Wi-Fi profile (M0.5 review)

On first start, Windows Defender Firewall showed its "Allow access" prompt for `Companion.Host.exe`.
That prompt pre-ticks the profile of the current network, which was Public, so clicking Allow created
two "Query User" inbound allow rules (TCP and UDP) for that exe on the **Public profile only**. No
setting had to be changed.

Consequences:

- Whenever the host runs on *any* network Windows treats as Public (cafés, hotels), devices on that
  network can reach the pairing page and socket. Pairing still needs your approval on the PC, and
  input still needs a paired device. But this build is unencrypted, so only run it on networks you trust.
- If you later mark the home network Private, that rule no longer applies and Windows asks again.
- Rules are per exe path: a Release build or another folder gets its own prompt.

The host now reads its firewall rules and the network profile at startup and says exactly this,
instead of guessing that the firewall "probably blocks" the phone. No change is required. The
optional tighter setup is: home network set to Private, the host allowed on Private only, and the
Public rule removed.

### What is enforced (verified on the dev PC's real LAN, M0.5)

Checked against the real host exe on the LAN address, in dry-run mode:

| Check | Result |
|---|---|
| Listening sockets | Only `127.0.0.1` and the LAN IP (`192.168.1.18`): no `0.0.0.0`, VPN or virtual adapters |
| Page via the LAN IP | 200, with CSP and security headers |
| Foreign `Host` header (DNS rebinding) | 400 |
| WebSocket with a foreign `Origin` | 403; with the host's own Origin: 101 |
| Wrong pairing token / forged credential / input without auth | Closed 4003 / 4002 / 4000; nothing reached the input layer |
| Refuses to start without `--insecure-dev-http` | Exit code 2 |
| Request from WSL 2 (VM address 172.24.x.x) | **Allowed**: Windows NAT rewrites VM traffic to the PC's own LAN address, so the host sees it as the PC itself (see below) |

**What the subnet check means.** It rejects routed traffic from other networks. It cannot tell the PC from
software NAT'd behind it: WSL 2, Docker or Hyper-V NAT VMs, Internet Connection Sharing. That's
acceptable because such software already runs on your PC as you. Authentication, not the subnet
check, is what keeps unknown devices out. It also admits every device on the same subnet by
design. That's why pairing needs a single-use token *and* approval with a matching code.

### Checklist

- Run the host only on networks you trust; this build is unencrypted.
- Optional: home network Private, firewall rule for Private only.
- Third-party security or VPN software may block or reroute LAN traffic.
- Stop the host (`Q`) when you are not using it. Development-transport trust is forgotten on exit;
  HTTPS trust is kept until revoked (X/R) or unused for 90 days.

## Rules for later milestones

1. No sensitive transfer (clipboard, text, files) over a non-secure transport, ever. Enforced by
   feature gating since M1.0a: a new sensitive message type must declare its feature.
2. Persistent device trust only with revocation and an expiry (done in M1.0a: X/R, 90 days).
3. Keep the pairing approval on the PC; never embed a long-lived secret in a shareable QR code.
4. Keep the "no arbitrary commands" rule: only allowlisted actions and user-configured macros.
5. Transferred text is data: never logged, never rendered as HTML, never interpreted by the host,
   and delivered only whole. Clipboard content leaves the PC only on an explicit request (M1.1).
