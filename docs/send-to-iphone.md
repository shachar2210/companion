# Send to iPhone and notifications (M2.4)

Photos, videos and files from the PC to the iPhone, with as little to do as possible, and a notification on the iPhone
when something is waiting while Companion isn't open there.

## How the owner sends

Three ways in, one path through. On the PC:

- **Drag and drop onto Companion's window.** Anywhere on it: while files are dragged over it, the whole window becomes
  the drop area ("Drop to send to your iPhone"), and the Overview's *Send to your iPhone* card shows them going.
- **File Explorer › Send to › iPhone (Companion).** Right-click files (on Windows 11: *Show more options* first, or
  Shift + right-click). The entry is a shortcut in the owner's own SendTo folder, added from the Overview card or
  *Settings › Send to your iPhone*, removed there too. Explorer starts `Companion.exe --send-to-iphone <files>`; a Companion
  already running gets the files handed over and the second copy exits. A notification in the notification area says what
  happens when the window is closed.
- **The tray menu › Send to iPhone…**, or *Choose files…* on the Overview card: a file dialog.

The files stay where they are and **wait on the PC** (up to 50 at once, up to 256 MB each, for up to 24 hours) until
Companion is open on the iPhone. Then they go, one at a time, to the iPhone in control. A cancel on the PC stops one on
its way; the card lists the latest with what happened to each.

On the iPhone, what arrives shows in **Transfer › From PC**, which opens by itself (unless the owner is busy in Screen
Preview, the keyboard, another panel or a sheet: then the Transfer button shows a dot). Each item has a thumbnail (photos
and videos) or an icon, its name and size, and **Save**: the share sheet, with *Save Image*, *Save Video*, *Save to
Files*, AirDrop… (*Save all* for several). Where there is no share sheet, a download. **×** removes one; *Clear* removes
the finished ones.

## Notifications

When something waits and no session of the iPhone is taking it, the iPhone gets a notification:
**From DESKTOP-ABC — 2 photos are waiting. Tap to receive them.** A tap opens Companion; it connects, and what waits
arrives.

- **Turning them on** is the owner's tap, in Companion's **Settings › Notifications** on the iPhone (the Home Screen app,
  iOS 16.4 or later; Safari tabs can't have them). iOS asks for permission once. *Send a test* asks the PC for one in a
  few seconds (lock the iPhone to see it). *Turn off* is there too.
- **On the PC**, *Settings › Send to your iPhone › Notify iPhones when something waits for them* (on by default) is the
  owner's switch, and the line under it says which iPhones have them on.
- **Not while Companion is open on the iPhone:** what the PC sends then shows in Transfer › From PC at once. One goes when
  Companion is closed or in the background, also when it went there while something was on its way (the PC checks again
  once the iPhone's connection ends or stops answering), and when it stays connected there for its
  [Lock Screen controls](buttons.md#lock-screen-controls-m26). Opening Companion clears it.
- **What they say:** counts and kinds, the PC's name. Never a file name.
- **How they travel:** Web Push. The PC encrypts each notification for that iPhone alone (RFC 8291, aes128gcm) and posts
  it to the iPhone's push service (Apple's, `*.push.apple.com`), identified with VAPID (RFC 8292). Apple sees that a
  notification went, not what it says. No Apple developer account is needed; it costs nothing. The PC needs to be online.
- **Which iPhones:** every paired device that turned them on. Forgetting a device on the PC forgets its subscription.

## The design

### Who may send what

- **Only the owner on the PC chooses what is sent.** A phone can never ask for a file, a path or a folder: the protocol
  has no such message. It can only take, decline and acknowledge what the PC offers.
- The **`files`** and **`notifications`** features are granted like `keyboard`: HTTPS, a device paired over HTTPS, an
  allowed network (or this PC). The development transport never gets them, and a host without an outbox or a push
  service doesn't offer them.

### The transfer

One item at a time, on the session's own WebSocket, to the session in control:

```text
PC                                                              phone
file.offer {id, name, kind, mime, bytes}      ──▶   takes it while the app is open (memory budget 512 MB)
                                              ◀──   file.accept {id, from}   (from: what it holds already) or file.decline
file.data {id, offset, bytes, parts} + parts  ──▶   a chunk: up to 8 binary parts of 32 KB (256 KB)
   … at most 4 chunks (1 MB) unacknowledged
                                              ◀──   file.ack {id, offset}    (each whole chunk)
last chunk                                    ──▶   a File in memory: thumbnail, Save
                                              ◀──   file.ack {id, offset: bytes} → delivered
```

- **The binary sequence.** A chunk's header and parts go out together under the connection's binary lock, like a Screen
  Preview picture or a Live frame: they never interleave (text messages, pongs and acknowledgements may pass between
  parts). A click or a pong waits at most for one 32 KB part.
- **Read when sent.** The PC reads the file from where it is, when it goes, sharing it with any app that has it open; if
  its size changed since the owner chose it, it stops (`file.cancel changed`) rather than send something else.
- **A lost connection.** The item waits again on the PC; the phone keeps the whole chunks it received (in memory, while
  the page lives). The next session offers it again under the same number, and the phone takes it from where it is. One
  the phone had whole is finished at once. An item with no answer for 30 seconds waits for the next session.
- **On the phone, never opened in the page.** What arrives is kept in memory only (Blobs, put together every 4 MB) and
  shown only as a thumbnail: pictures as `<img>`, videos as a muted first frame, never anything a browser could run.
  Saving uses the share sheet or a download, from the owner's tap. Types the phone keeps are an allowlist of photo,
  video and document types; anything else (HTML, SVG …) is saved as a plain file, so no browser ever shows it as a page.
  Names are checked (no path, control or bidi characters) and shown with `dir="auto"`.

### Notifications, step by step

1. After `session.ready` the PC sends `push.state {key, subscribed}`: its VAPID public key, and whether it holds this
   device's subscription.
2. The owner taps *Turn on notifications*: the page calls `pushManager.subscribe({userVisibleOnly: true,
   applicationServerKey: key})` straight from the tap (iOS asks for permission there), and sends the subscription
   (`push.subscribe {endpoint, p256dh, auth}`).
3. The PC keeps it for this device only if the endpoint is a known push service (`*.push.apple.com`,
   `fcm.googleapis.com`, `updates.push.services.mozilla.com`, `*.notify.windows.com`) over HTTPS on port 443, without
   user information, and the key is a point on the P-256 curve; else `unsupported_service`. So a phone can never make
   the PC post to an address of its choosing (the LAN, this PC, anywhere else).
4. Every later session the page hands the subscription over again if the PC lost it (a subscription made for another
   key is let go; the owner turns notifications on again).
5. When items wait: 3 seconds after the last was added (so a drop of ten files is one notification), and again 3 seconds
   after the phone's session ended or stopped answering (30 s) with items still waiting, if no session of the phone is
   taking them and the owner's switch is on, the PC notifies every subscribed, trusted device. Items it already announced
   aren't announced again (also after a restart of the host). The first version checked only once, after an item was
   added: a photo sent while the iPhone was on its way to the background brought nothing (the owner, 2026-12-22). The
   page itself lets go of its connection as soon as it is hidden (`HostConnection.pageHidden`), so a phone in the background
   is never sent anything. The one exception, since M2.6: while its Lock Screen controls run it stays connected, and says
   `file.hold {hold: true}`. The PC then offers nothing new, takes back an offer not yet accepted (an item already on its
   way finishes), and counts that session as not taking files, so what waits is announced; `{hold: false}` when Companion is
   in front again, and the items come.
6. **What goes (alpha.8): a Declarative Web Push message**, `{"web_push": 8030, "notification": {title, body, navigate,
   tag}}`: "navigate" is Companion's own address (`https://name:port/`), and the tag is the notification's own
   (`companion-waiting-<the newest item's number>`, `companion-test-<time>`). On iOS and iPadOS 18.4 and later the system
   reads it and shows the notification itself, and a tap opens Companion; the service worker leaves it be. Elsewhere the
   service worker shows it from the same words (Safari takes the permission back from a page whose pushes show nothing),
   with the PC's words only when they are plain text, and a tap focuses Companion or opens it. It shows the new
   notification first, then closes the older ones of its kind, and only older ones (by their number): two pushes close
   together never close each other. Companion, once connected and taking files, closes the waiting ones.
   The first version tagged every waiting notice `companion-waiting` and, in the service worker, closed the one with
   that tag before showing the new one. On the owner's iPhone (2026-12-27) the test notifications always showed, even with
   Companion swiped away, but no waiting one ever did, though Activity said "was notified" (Apple took it). iOS doesn't
   honor tags (WebKit bug 258922; closing by code misbehaves there too), so nothing relies on them any more, and the test
   notification now goes exactly the way the real ones do.

The VAPID token is a JWT (ES256) naming the push service as its audience, expiring 12 hours ahead (Apple: at most a
day), with the subject `mailto:companion@example.com`: a self-hosted PC has no contact address of its own, and Companion
never sends the owner's e-mail address to a push service. A token is reused until less than an hour of it is left
(Apple: no more often than hourly). Requests carry `TTL: 43200`, `Urgency: high` (Apple: "To attempt to deliver the
notification immediately, specify high"; a lower urgency lets it wait for the phone's power considerations), and
no `Topic` (since alpha.8: every notification is its own, so there is nothing to collapse). A `404` or `410` answer
forgets that subscription; other refusals go to Activity with their status and Apple's reason code.

### Where things are kept

| What | Where | For how long |
|---|---|---|
| What waits to be sent | the PC's memory (the files stay where they are) | until sent, cancelled, 24 hours, or Companion quits |
| The PC's push identity, the subscriptions | `push.dpapi` in the state folder (DPAPI, this Windows user) | until the device is forgotten or notifications are turned off |
| What arrived on the iPhone | the page's memory | until saved and cleared, or the app closes |
| The Send to entry | `iPhone (Companion).lnk` in the user's SendTo folder | until unticked |

Logs, Activity and reports have counts and sizes only: never a file name, a path, an endpoint or a key.

## Limits

| | |
|---|---|
| One item | up to 256 MB (the iPhone keeps what arrives in memory until it is saved) |
| Waiting at once | 50 items, for up to 24 hours |
| On the iPhone at once | 512 MB, and 50 items; saved ones make room for new ones, unsaved ones never go by themselves |
| Notifications | the Home Screen app on iOS 16.4 or later, with the PC online |

## Words on the PC

- Overview › *Send to your iPhone*: how to send, *Waiting for your iPhone: open Companion on it to receive them.* (and
  *Your iPhone was told by a notification.*), *Sending to your iPhone…*, then a line per item (*Holiday.jpg · 2.4 MB ·
  on “iPhone”*). Buttons: *Choose files…*, *Add to Explorer's Send to*, *Cancel sending*, *Clear list*.
- Activity: *Send to iPhone: “iPhone” received 2 photos and a file (4.1 MB).*, *Notifications: “iPhone” was notified.*

## Tried on the owner's iPhone (2026-12-22)

With the alpha.7 candidate, in the Home Screen app:

- **Works:** photos sent from the PC arrive in Transfer › From PC; Explorer's Send to works; the PC's own
  notifications (the notification area) show; the **test notification arrives** (so Apple accepts the PC's VAPID token,
  placeholder subject included).
- **Didn't:** no notification when a photo was sent with Companion in the background. Fixed the same day (step 5 above:
  the PC checks again once the iPhone's connection ends or stops answering; urgent delivery; each notification alerts).
  To check again on the iPhone.
- With Companion open there is no notification, by design: the photo shows at once.

2026-12-27, with alpha.8: still no notification with Companion in the background or swiped away, though the photo was in
Transfer once the owner went back; the test notification came every time, also with Companion swiped away within its 5
seconds. Activity on the PC said "was notified" each time, so the PC sent it and Apple took it: what differed was only how
the phone showed it (step 6). Changed the same day: Declarative Web Push, a notification's own tag, nothing closed before
it shows, no Topic, and the test sent the very same way. Checked here with the real page, the real host and Chrome (the
browser check delivers a declarative message to the service worker through DevTools: it shows); to check again on the
iPhone. (A first guess that day, that iOS kept the app running in the background, was wrong: the page disconnects when
hidden. The message added for it, `file.away`, was taken out again.)

The owner's third look the same day, with the rebuilt candidate: the test notification and the waiting one both arrive,
the waiting one with Companion swiped away.

## What is not verified yet (the owner's iPhone)

The automated checks cover the protocol from both sides, the PC's sessions over real WSS (offers, chunks, the window,
resuming, declines, cancels, a changed file, notifications with a fake push service that decrypts what the PC sends),
the encryption against RFC 8291's own example, the Send to shortcut (written and read in a temporary folder only) and
the hand-over between two launches, and the real web page in headless Chrome (files arriving, Save to a stand-in share
sheet and to a download). They can't show what iOS, Apple's push service and Explorer do. Checklist for the owner:

1. **Drag and drop on the PC:** drag a photo onto Companion's window (Companion open on the iPhone). Does the drop area
   show? Does Transfer › From PC open on the iPhone by itself, with the photo? Does *Save* › *Save Image* put it in
   Photos?
2. **Several, mixed:** drag three photos, a video and a PDF. *Save all*: what does the share sheet offer?
3. **Explorer's Send to:** Settings › Send to your iPhone › tick *Show “iPhone (Companion)” in File Explorer's Send to
   menu* (or the Overview's *Add to Explorer's Send to*). Right-click a photo › *Show more options* › *Send
   to* › *iPhone (Companion)*, with Companion running in the notification area, and once with Companion not running.
4. **Waiting:** close Companion on the iPhone (swipe it away), then send a photo from the PC. Turn notifications on
   first (Settings › Notifications on the iPhone, in the Home Screen app; *Send a test* and lock the iPhone). Does the
   notification arrive? Does a tap open Companion and bring the photo? (It arrives with alpha.8: the owner's third look.)
5. **Away for a while:** lock the iPhone, send three things from the PC a minute apart, then unlock. Each brings a
   notification of its own (iOS doesn't let one replace another), the newest counting all three. Opening Companion: do
   they go?
6. **A lost connection:** send a large video (200 MB) from the PC and switch the iPhone to another app halfway. Back in
   Companion, does it go on (not start over)?
7. **The test copy and the folder:** none needed; but say if anything looks wrong in Settings › Send to your iPhone.

Report what happened in each, with anything Activity said (notifications refused by Apple show a status and a reason
there).

## Not in this milestone

- A native iPhone app (widgets, Control Center, the Dynamic Island) or an iOS Shortcut: the owner passed on them
  (2026-12-22). Notifications are the Home Screen app's own.
- Sending text from the PC by drag and drop (Get from PC covers the clipboard).
- Files over 256 MB to the iPhone.
