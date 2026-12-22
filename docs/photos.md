# Photos and videos from the iPhone to the PC (M2.3; videos M2.4)

Take a photo or a video from the iPhone's library and have it open on the PC, with as few taps as possible. Two ways in,
one path through:

- **Transfer › Photos › Choose photos and videos**: the iPhone's own picker (photo library, camera, Files). One or
  several.
- **Drag and drop**: hold a photo (or several) in the Photos app, switch to Companion with another finger, and let go
  anywhere on Companion. The drop area ("Drop to send to your PC") shows while photos are dragged over it, and the
  Transfer panel opens on Photos.

The PC saves each photo in the owner's folder (**Pictures › Companion** by default) under a name it chooses
(`Photo 2026-12-21 143205.jpg`, `Video 2026-12-22 091510.mov`), and when the send is over it shows them, as the owner
chose in **Settings › Photos and videos**:

| Setting | One photo | Several photos |
|---|---|---|
| **Open them** (the default) | Opens in its app (Photos, for a JPEG) | Their folder opens, with them selected |
| **Show them in their folder** | Their folder, it selected | Their folder, them selected |
| **Only save them** | Nothing opens; a notification says where (a click opens the folder) | The same |

If Windows can't open a photo (no app for HEIC, say), its folder opens instead. Activity always says how many arrived
and where, never the names.

## The design

### Who may send a photo

- The **`photos`** feature, granted like `keyboard`: HTTPS, a device paired over HTTPS, an allowed network (or this
  PC). The development transport never gets it.
- The owner's **switch** on the PC, *Let paired iPhones send photos to this PC* (Settings › Photos, `desktop.json`
  `photos`), **on by default**: a paired iPhone can already type anything on the PC, so taking photos it sends adds no
  power; the switch is there to turn it off. Turning it off stops a photo on its way at once; the phone hears every
  change (`photo.state`) and says so in the Photos tab. No message from a phone can change it.
- Only on a tap or a drop: nothing is read from the iPhone's library by itself, and nothing is sent in the background.

### The transfer

One photo at a time, on the session's own WebSocket (no new port, endpoint or service):

```text
phone                                                          PC
photo.offer {id, batch, bytes}          ──▶   one at a time; the switch; ≤ 64 MB; a folder with room (on a worker)
                                        ◀──   photo.accept {id}            (or photo.result {ok: false, error})
binary part 0 (32 KB) … at most 8 ahead ──▶   copied into memory, acknowledged
                                        ◀──   photo.ack {id, part}  (each part)
   …                                          first bytes: a JPEG, PNG, HEIC, GIF or WebP? (else not_image, at once)
last part                               ──▶   all there: written under a name the PC chooses (on a worker)
                                        ◀──   photo.result {id, ok: true, format}
(the next photo of the send …)
photo.end {batch}                       ──▶   shows the send's photos, as the owner chose
                                        ◀──   photo.done {batch, saved, shown}
```

- **Binary from the phone, only here.** Until M2.3 a phone's binary message closed the session (1003). Now the parts
  of a photo the PC accepted are the only exception: any other binary message still closes it, and one that is empty,
  larger than 32 KB or beyond the size offered closes it with 4000. After the PC stops a photo (not a photo, turned
  off, a stall), up to 8 parts the phone had already sent are discarded; the next offer starts clean.
- **Flow control.** The phone never has more than 8 parts (256 KB) unacknowledged, and sends the next part only while
  its socket holds less than 32 KB: a click or a pointer move never waits behind more than about one part. The
  browser check moves the touchpad during a 2 MB photo and checks the pointer moved.
- **Nothing partial under a real name.** Since M2.4 (a video can be gigabytes) what arrives is written as it comes, on
  the session's worker, into a hidden temporary file in the owner's folder (`.companion-<32 hex>.tmp`); a part is
  acknowledged once written, so the phone never runs more than 8 parts ahead of the disk. Only a whole file whose first
  bytes proved to be a photo or a video is renamed to its real name. Cancel, a stall (30 s), a refusal (not a photo, too
  large) and the switch delete the temporary file at once. (M2.3 held a photo in memory and wrote it once whole.) An
  existing file is never overwritten: a name taken gets " (2)", " (3)" ….
- **The PC chooses names and extensions.** Nothing of the phone's goes into a path: no name, no type. The extension
  comes from the format the bytes are (`.jpg`, `.png`, `.heic`, `.gif`, `.webp`, `.mov`, `.mp4`), so nothing a phone
  sends can become a program, a shortcut or a web page on the PC, whatever it is called on the iPhone.
- **The end of a send.** The phone ends every send (`photo.end`), after its last photo, after a cancel, or when the PC
  turned photos off. Only then does the PC show them, so several photos open once, in their folder, not one window each.
  A session that ends before (Wi-Fi, the app in the background) shows nothing; Activity says they were saved.
- **A lost connection (M2.4: resumed).** The PC gives each upload a resume key (`photo.accept {id, key}`). When the
  session ends with one on its way (the app went to the background, the Wi-Fi dropped, the phone reconnected), the PC
  keeps what was written, still hidden under its temporary name, for **15 minutes, for that device only**. The phone
  offers it again in the next session with the key, and the PC answers `from`: where to go on. A video that was 90 %
  there goes on from 90 %. One the PC had already saved when the connection dropped is answered at once
  (`photo.result ok`), never saved twice. A session the PC closed because the phone broke the protocol, flooded it or
  was revoked keeps nothing. After the 15 minutes, or when Companion stops, the temporary file is deleted; one left
  over by a crash is deleted the next time a photo arrives in that folder, once it is a day old (only files with exactly
  Companion's temporary name). An older PC (alpha.6) keeps nothing partial: the phone starts over there.
- **Never kept, never logged.** The phone keeps the chosen files in memory only (thumbnails as blob URLs for the first
  24, let go on Clear); the service worker never sees them. The PC logs counts and sizes only: no names, paths or
  contents. Results carry codes.

### Limits

| | |
|---|---|
| One photo | up to 64 MB (a 48-megapixel JPEG is about a third of that) |
| One video (M2.4) | up to 8 GB (about 20 minutes of the iPhone's 4K HEVC at 30 fps) |
| One send | up to 50 photos and videos (more: the rest are listed as not sent; send them in another go) |
| Formats | JPEG, PNG, HEIC, GIF, WebP photos; QuickTime (MOV) and MP4 videos (M2.4); judged by the bytes. Not RAW (DNG), SVG, AVIF, 3GP or audio |
| Folder | must leave 64 MB free on its drive after the photo or video |
| Resuming | what arrived of an interrupted upload waits 15 minutes for the same iPhone |

## What the owner sees

- **On the iPhone** (Transfer › Photos): *Choose photos and videos*, a grid with a progress bar each (a video shows its
  first frame and a film mark), then a tick or a red mark; a line says what happened (*The photo is on your PC, and open
  there now.*, *2 photos and a video are on your PC, shown in their folder.*), why one wasn't sent, and offers *Try
  again* for what a second try can change. A banner says when photos can't go (HTTP, the switch off). While a send is
  under way the screen doesn't lock (the Screen Wake Lock, where iOS has it), so a long video isn't cut off.
- **On the PC:** the photo or its folder opens; Activity: *Photos: “iPhone” sent 3 photos (7.1 MB); they're selected in
  Pictures › Companion.* Settings › Photos and videos: the switch, what happens when they arrive, the folder (*Change
  folder…*, *Open folder*). A video opens in the app Windows uses for it (Media Player, for MOV and MP4).

## Tried on the owner's iPhone (2026-12-21)

In the Home Screen app, with alpha.6: one photo arrived and opened on the PC; several opened in their folder, selected;
**dragging photos from the Photos app onto Companion works**. The owner, 2026-12-22: the photos arrive on the PC as
**JPEG** (iOS converts HEIC for the picker, as expected), and everything else they tried works. Not tried yet: Safari
(the drop there); location data and the other items below weren't reported one by one.

**The window in front (the owner, 2026-12-22):** the photo's window comes to the front, until the owner shows the
desktop (Win+D); after that it only flashes on the taskbar. The owner finds that good enough and keeps it so: Companion
doesn't force the window forward. A forced version existed briefly (commit `1881dd3`: one empty mouse input and
`AllowSetForegroundWindow(ASFW_ANY)` before opening, which let a background window on the dev PC come to the front) and
was taken out again at the owner's request; don't add it back unless the owner asks.

## What is not verified yet (the owner's iPhone)

Automated checks cover the protocol (C# and TypeScript against the fixtures), the PC's session (real WSS, a fake shell
and temporary folders), the phone's logic, and the real web client in headless Chrome (the picker, a drop, the bytes on
disk, the touchpad during a transfer). They can't show what iOS and Windows do. Checklist for the owner:

1. **The picker:** Transfer › Photos › Choose photos › Photo Library, pick one photo. Does it open on the PC? Note the
   extension of the file in Pictures › Companion: `.jpg` means iOS converted HEIC to JPEG (expected for `accept=image/*`),
   `.heic` means it didn't (then: does Windows open it?).
2. **Several:** pick 3 to 10 photos, including a screenshot (PNG) and a Live Photo. Does their folder open with them
   selected? Did each arrive (the ticks), and how long did it take?
3. **Camera:** Choose photos › Take Photo. Does the new photo arrive?
4. **Drag and drop:** in the Photos app, hold a photo until it lifts, with another finger go to the Home Screen and open
   Companion (or use the App Switcher), move over Companion and let go.
   - Does "Drop to send to your PC" show while over Companion?
   - Does the photo arrive (the Photos tab opens), also when Companion was in the background before?
   - Several photos at once (tap more photos while holding the first)?
   - In Safari and in the Home Screen app?
5. **The window in front:** after a send, does the Photos app (or Explorer) come to the front on the PC, or only flash
   on the taskbar? (Answered above: in front, except after Win+D; kept that way.)
6. **Location:** open a received photo's properties on the PC (Details): is there a GPS location? (iOS's picker removes it
   unless *Options › Location* is on.)
7. **Large and many:** a 48 MP photo, a panorama, and 30 photos at once: speed, and the touchpad while they go.
8. **Settings › Photos:** untick the switch while photos are on their way (they stop; the phone says photos are off);
   *Only save them* (a notification, its click opens the folder); *Change folder…*.

Report what happened in each; the HEIC and location answers decide whether the phone should convert or strip anything.

### Videos and resuming (M2.4): to try on the iPhone

**Tried (the owner, 2026-12-22, alpha.7 candidate):** a video from the picker arrived and opened on the PC, with no
*Compressing* on the iPhone first; switching to another app mid-way and back, it went on where it was. Not reported yet:
a very long video (time, the screen staying on), Wi-Fi off and on, dragging a video from Photos.


9. **A video from the picker:** Choose photos and videos › a 10-second video. Does iOS say *Compressing* or *Preparing*
   first (the picker may convert it)? Does it arrive as `Video ….mov` (or `.mp4`) and open on the PC? Does the tile
   show its first frame?
10. **A long video:** a 2-minute 4K video (about 800 MB). How long does it take, does the screen stay on, and does the
    touchpad still work while it goes?
11. **Resuming:** during a long video, switch to another app for 10 seconds, then come back. Does the bar go on from
    where it was (not from 0)? The same with Wi-Fi off and on again.
12. **Dragging a video** from the Photos app onto Companion.

## Not in this milestone

- **The iPhone's share sheet:** a web app can't appear there; an iOS Shortcut could, but would need its own way into
  the PC (the owner chose not to, 2026-12-22).
- **From the PC to the iPhone** came in M2.4: [send-to-iphone.md](send-to-iphone.md).
