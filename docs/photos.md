# Photos from the iPhone to the PC (M2.3)

Take a photo from the iPhone's library and have it open on the PC, with as few taps as possible. Two ways in, one path
through:

- **Transfer › Photos › Choose photos**: the iPhone's own picker (photo library, camera, Files). One or several photos.
- **Drag and drop**: hold a photo (or several) in the Photos app, switch to Companion with another finger, and let go
  anywhere on Companion. The drop area ("Drop to send to your PC") shows while photos are dragged over it, and the
  Transfer panel opens on Photos.

The PC saves each photo in the owner's folder (**Pictures › Companion** by default) under a name it chooses
(`Photo 2026-12-21 143205.jpg`), and when the send is over it shows them, as the owner chose in **Settings › Photos**:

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
- **Nothing partial on disk.** A photo stays in memory until all of it arrived and its bytes proved to be a photo; then
  it is written under a temporary name and renamed. Cancel, a stall (30 s), the switch and every end of the session drop
  it. An existing file is never overwritten: a name taken gets " (2)", " (3)" ….
- **The PC chooses names and extensions.** Nothing of the phone's goes into a path: no name, no type. The extension
  comes from the format the bytes are (`.jpg`, `.png`, `.heic`, `.gif`, `.webp`), so nothing a phone sends can become a
  program, a shortcut or a web page on the PC, whatever it is called on the iPhone.
- **The end of a send.** The phone ends every send (`photo.end`), after its last photo, after a cancel, or when the PC
  turned photos off. Only then does the PC show them, so several photos open once, in their folder, not one window each.
  A session that ends before (Wi-Fi, the app in the background) shows nothing; Activity says they were saved.
- **A lost connection.** The photo on its way goes back in line; the rest wait for the connection (30 s while the app
  is in front) and go on as a new send. A photo that had all arrived when the connection dropped isn't sent again by
  itself (it may be saved already): the phone says so, and *Try again* is the owner's choice.
- **Never kept, never logged.** The phone keeps the chosen files in memory only (thumbnails as blob URLs for the first
  24, let go on Clear); the service worker never sees them. The PC logs counts and sizes only: no names, paths or
  contents. Results carry codes.

### Limits

| | |
|---|---|
| One photo | up to 64 MB (a 48-megapixel JPEG is about a third of that) |
| One send | up to 50 photos (more: the rest are listed as not sent; send them in another go) |
| Formats | JPEG, PNG, HEIC, GIF, WebP, judged by the bytes. Not videos, not RAW (DNG), not SVG |
| Folder | must leave 64 MB free on its drive after the photo |

## What the owner sees

- **On the iPhone** (Transfer › Photos): *Choose photos*, a grid of the photos with a progress bar each, then a tick or
  a red mark; a line says what happened (*The photo is on your PC, and open there now.*), why one wasn't sent, and
  offers *Try again* for what a second try can change. A banner says when photos can't go (HTTP, the switch off).
- **On the PC:** the photo or its folder opens; Activity: *Photos: “iPhone” sent 3 photos (7.1 MB); they're selected in
  Pictures › Companion.* Settings › Photos: the switch, what happens when they arrive, the folder (*Change folder…*,
  *Open folder*).

## Tried on the owner's iPhone (2026-12-21)

In the Home Screen app, with alpha.6: one photo arrived and opened on the PC; several opened in their folder, selected;
**dragging photos from the Photos app onto Companion works**. Not tried: Safari (the drop there), and the rest of the
checklist below (the file's extension, the camera, Live Photos, location, large and many, the switch).

**The window stayed behind:** the photo opened, but behind the app in use, as Windows does with windows from an app in
the background. Fixed after that test (`ShellPhotoViewer.LetTheWindowComeToTheFront`): before opening, Companion sends
one empty mouse input (no movement, no button), which makes it the source of the last input, the one Windows lets bring
a window to the front, and passes that on to the app that opens (`AllowSetForegroundWindow`, until the next input).
Checked on the dev PC with a background process started by Task Scheduler (a 1×1 window off-screen): it couldn't come to
the front, and could after the empty input, three times out of three. That the Photos app and Explorer then come to the
front is for the owner's next test (item 5).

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
   on the taskbar? (alpha.6 as packaged: it stayed behind. With the fix above: to check, for one photo and for several.)
6. **Location:** open a received photo's properties on the PC (Details): is there a GPS location? (iOS's picker removes it
   unless *Options › Location* is on.)
7. **Large and many:** a 48 MP photo, a panorama, and 30 photos at once: speed, and the touchpad while they go.
8. **Settings › Photos:** untick the switch while photos are on their way (they stop; the phone says photos are off);
   *Only save them* (a notification, its click opens the folder); *Change folder…*.

Report what happened in each; the HEIC and location answers decide whether the phone should convert or strip anything.

## Not in this milestone

- **PC → iPhone** (send a file or photo from the PC to the phone): the phone would receive it like Screen Preview's
  pictures and save it with the share sheet that Save/Share already uses. Possible next.
- **Videos and other files.**
- **The iPhone's share sheet:** a web app can't appear there; an iOS Shortcut could, but would need its own credential.
