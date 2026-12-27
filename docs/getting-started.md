# Getting started on Windows

For someone setting up Companion on their own PC and iPhone. You need 10 to 15 minutes, with the PC and the iPhone
on the same home Wi-Fi. No developer tools.

## 1. Download and start

1. Download `Companion-<version>-win-x64.zip` and its `.sha256`.
2. Check it: in PowerShell, run `Get-FileHash .\Companion-<version>-win-x64.zip`. The value must match the `.sha256`
   file. If it doesn't, don't run it.
3. Right-click the ZIP › **Properties**. If it says the file came from another computer, tick **Unblock** › OK.
4. Extract it anywhere you like, for example your Downloads folder.
5. Double-click **Companion.exe**. Once it runs, the Overview offers **Install Companion on this PC** (M2.5): it copies
   itself to `%LOCALAPPDATA%\Programs\Companion` (no administrator rights), adds a Start menu entry and an entry in
   Windows' Settings › Apps, and starts from there. You can also keep running it from the folder you extracted.
   - **SmartScreen:** "Windows protected your PC" means the Alpha isn't code-signed. Choose **More info › Run
     anyway** only for a ZIP whose SHA-256 matched.
   - **Administrator rights:** Companion never asks for them.

## 2. Choose how the iPhone connects securely

Safari allows the keyboard, the clipboard and a Home Screen app only on a secure (HTTPS) page. Companion offers two
ways to get one. You can switch later in Settings › Connection › **Manage connection**.

| | Trusted HTTPS (recommended) | Local HTTPS (experimental) |
|---|---|---|
| **You need** | A free dynv6 account (an e-mail address) and the internet | Nothing |
| **On the iPhone** | Nothing to install | Install this PC's certificate and turn on full trust, once |
| **Upkeep** | The certificate renews by itself | After about two years, a new certificate to install again |
| **Tested** | Daily on the developer's PC; a brand-new account only against simulated services | On one iPhone |

If you'd rather not create an account, or your router blocks dynv6 addresses, choose Local HTTPS.

## 3. The setup, step by step

| Step | What you do | What Companion does |
|---|---|---|
| Welcome | **Get started** | — |
| Your network | Allow it, if it's your own home network | Remembers it by its Windows ID; phones can't connect on any other |
| Secure connection | Choose a method (below) | Gets or makes the certificate |
| Getting ready | When Windows Firewall asks, choose **Allow** | Starts, and checks that phones can reach it |
| Trust this PC on your iPhone | **Local HTTPS only** (below) | Offers the certificate for 10 minutes |
| Put Companion on your iPhone | Scan the code, add Companion to the Home Screen | Shows a code that only opens Companion |
| Pair your iPhone | Scan the pairing code inside the app, then **Approve** on the PC | Trusts that iPhone |
| You're all set | Optionally tick **Start Companion when I sign in** | — |

**If you stop halfway,** start Companion again. The setup continues where it stopped.

### Trusted HTTPS

1. Create a free account at [dynv6.com](https://dynv6.com) and confirm it from the e-mail.
2. On dynv6's **Keys** page, add an HTTP token, copy it and paste it into Companion. Treat it like a password.
3. Choose **Create a new private name** and agree to Let's Encrypt's terms.
4. Wait 1 to 3 minutes while Companion gets the certificate.

### Local HTTPS

1. Choose **Make this PC's certificate**.
2. On **Trust this PC on your iPhone**, scan the code with the iPhone's Camera and open the link. Safari asks to allow
   a configuration profile: choose **Allow**.
3. On the iPhone, open **Settings** and tap **Profile Downloaded**. Tap **More Details**, then the certificate.
4. **Compare the SHA-256 fingerprint** with the one in Companion's window, every pair. Install the profile only if
   they match.
5. Open Settings › General › About › **Certificate Trust Settings** and turn on full trust for
   *Companion on <your PC>*.

Companion never changes anything on the iPhone by itself. You can turn the trust off, or remove the profile, at any
time under Settings › General › VPN & Device Management.

### Put Companion on the iPhone, then pair

1. Scan the **Open Companion** code with the Camera and open the link in Safari. That code only opens the page; it
   doesn't pair anything.
2. In Safari, tap **Share** (tap **⋯** first if you don't see it), then **Add to Home Screen**, then **Add**.
3. Open Companion from the Home Screen. It says it isn't paired yet.
4. Tap **Scan QR code** and scan the pairing code on the PC, or tap **Enter code** and type it.
5. Compare the code on both screens, then choose **Approve** on the PC.

**Why from the Home Screen app?** On an iPhone, Safari and a Home Screen app keep separate data. A pairing made in
Safari isn't known to the Home Screen app, so pairing there first would mean pairing twice.

**To use Safari only,** tap **Use in Safari instead** on the page and pair there.

## 4. Every day

- **Where it is:** Companion runs in the notification area (^ next to the clock).
  - **Open it from the Start menu:** the window (Companion starts first if it isn't running).
  - **Double-click its icon:** the window.
  - **Right-click:** the menu (Pair a new phone, Quit).
- **The icon:**

  | Look | Meaning |
  |---|---|
  | Plain mark | Ready |
  | Green dot | A phone is connected |
  | Amber dot | Waiting (for example, a network you haven't allowed) |
  | Red dot | Not running; the window says why |
- **The Overview page** shows the network, the phone and the secure connection, plus anything that needs you.
- **Trusted HTTPS:** the certificate renews about every two months, without disconnecting the iPhone. If a renewal
  fails, the Overview says so and retries later by itself.
- **Local HTTPS:** nothing renews. The Overview warns 30 days before the certificate ends.

## 5. Screen Preview (optional)

See the PC's screen on the iPhone or iPad, and click on it.

1. **On the PC:** Settings › Screen Preview › tick *Let paired iPhones see this PC's screen*. It is off until you do;
   untick it to stop everything at once.
2. **On the phone:** the monitor button in the status bar. Choose how the picture keeps up: **Still** (a picture when
   you tap Refresh), **1/s, 2/s, 4/s** (Auto Refresh) or **Live** (video; 720p or 1080p with the chip beside it; needs
   iOS/iPadOS 16.4 or later).
3. **On the picture:** tap = click there, double-tap = double-click, press and hold = move the pointer only, one finger
   = pan when zoomed, two fingers = zoom. The touchpad beside it works as usual. The eye button (**View only**) turns
   taps off, and then a double tap zooms.
4. **Share** saves a full-quality screenshot to Photos (or Files).

While a phone is viewing, the Overview, Settings and the notification area say so. Nothing is captured while the PC is
locked, and pictures and video are never saved on the PC. Details:
[screen-preview.md](screen-preview.md#18-live-at-the-end-of-m22-architecture-cost-devices-and-limits).

## 6. Photos and videos to the PC

1. **On the iPhone:** Transfer › Photos › *Choose photos and videos*, or drag photos from the Photos app onto Companion.
   Each gets a progress bar, then a tick.
2. **On the PC** they're saved in *Pictures › Companion* and open: one photo in its app, several in their folder,
   selected. Settings › *Photos and videos* chooses what happens (open them, show them in their folder, or only save
   them), changes the folder, or turns photos off.

JPEG, PNG, HEIC, GIF and WebP photos (up to 64 MB) and MOV and MP4 videos (up to 8 GB). An interrupted video goes on
where it was when Companion is open again within 15 minutes. Details: [photos.md](photos.md).

## 7. Send to your iPhone, and notifications

1. **On the PC:** drag files onto Companion's window, or right-click them in File Explorer › Send to › *iPhone
   (Companion)* (on Windows 11, under *Show more options*; add the entry once from the Overview's *Send to your
   iPhone* card). *Choose files…* on that card works too.
2. **On the iPhone:** they arrive in Transfer › From PC as soon as Companion is open there. Tap **Save** (Save Image,
   Save Video, Save to Files, AirDrop…). Until you do, they're only in Companion's memory: save them before you close it.
3. **Notifications (optional):** in the Home Screen app, Settings › Notifications › *Turn on notifications*, then
   *Send a test*. When the PC has something waiting and Companion isn't open, the iPhone tells you; a tap opens
   Companion and it arrives. They need iOS 16.4 or later and pass, encrypted, through Apple's push service.

Details: [send-to-iphone.md](send-to-iphone.md).

## 8. Your own buttons

1. **On the PC:** Companion › **Buttons** › *Add a button* (or *Add some examples*). Choose what it does: open an app or a
   file, open a folder, open a website, type a text you use often, or press keys (up to four shortcuts in a row). Give it
   a name, an icon (or the app's own) and a color.
2. **On the iPhone:** Actions › **Buttons**. A tap does it on the PC; the card shows a tick, or says why not.

Up to 24. Only the PC knows what a button does: the iPhone only presses it. Details: [buttons.md](buttons.md).

## 9. Now Playing, power and presenting

- **Now Playing:** Actions › **Media** shows what plays on the PC (Spotify, YouTube in a browser, most players): title,
  artist, artwork and timeline, with play, pause, skip and the PC's volume. Turn it off on the PC in Settings › Now
  Playing.
- **Power:** Actions › **PC**: Lock, Screen off, Sleep or Hibernate (whichever your PC can do on request), Restart and
  Shut down. Sleep, Restart and Shut down ask first; Restart and Shut down wait 30 seconds, and **Cancel** stops them on
  the iPhone or on the PC's Overview. Turn it off on the PC in Settings › Power.
- **Presenting:** Actions › PC › **Presentation remote**: a big Next and Back for PowerPoint, Google Slides or a PDF,
  Start, From here, Black and End, and a timer for your talk (amber near the end, red when over). The iPhone's screen
  stays on meanwhile.

## 10. Updates

- **Turn on** Settings › General › *Tell me when a new version of Companion is out*: Companion then asks GitHub once a day,
  and the Overview says when one is out, with a link to it. Off by default.
- **To update:** download the new ZIP and start its Companion.exe while the old one runs: the old one offers *Update now*
  on its Overview, then the new one installs itself and starts. Settings and pairings stay.

## Troubleshooting

| What you see | What to do |
|---|---|
| The iPhone can't open the page | Is it on the same Wi-Fi, and not a guest network? Did Windows Firewall get an **Allow**? Check Windows Security › Firewall & network protection › Allow an app through firewall. If Windows treats your Wi-Fi as Public, Companion's rule needs the **Public** box. |
| Safari says the connection is not private | Don't continue. With Local HTTPS, the certificate isn't installed or full trust isn't on (Settings › General › About › Certificate Trust Settings). |
| The Home Screen app asks to pair, although Safari was paired | Expected on an iPhone. Pair once from the Home Screen app. |
| "Waiting: this network isn't allowed yet" | You're on a network you haven't allowed. Allow it from the Overview only if it's your own. |
| "Not running: another Companion is using the port" | Another copy is running. Quit it, then choose **Try again**. |
| "Your router's DNS may hide this kind of address" (Trusted HTTPS) | Some routers block public names that point to a home address ("DNS rebinding protection"). Allow `dynv6.net` in the router's DNS settings, or switch to Local HTTPS. Companion never changes these settings itself. |
| "Not running: the HTTPS certificate needs attention" (Trusted HTTPS) | Settings › Connection › **Renew now**. If dynv6 or Let's Encrypt refused, the message says why and when Companion retries. |
| dynv6 says the token is wrong | Create a new token on dynv6's Keys page and set up Trusted HTTPS again in Settings › Connection. |
| The iPhone can't find `companion-….local` (Local HTTPS) | Both devices must be on the same Wi-Fi, and the network must let devices find each other (guest and some office networks don't). Turn the iPhone's Wi-Fi off and on, or restart Companion from Settings › Advanced. |

**More detail:**
- **Activity (in the window):** what happened, in order.
- **`%LOCALAPPDATA%\Companion\desktop-errors.log`:** unexpected errors. It never holds tokens, codes or text you
  typed.
- **Network problems:** [connection-troubleshooting.md](connection-troubleshooting.md).

## Removing Companion

1. **Installed:** Windows' Settings › Apps › Companion › **Uninstall** (or Companion › Settings › Advanced ›
   **Uninstall…**). It quits Companion, asks whether to remove your settings and pairings too, and removes its Start menu
   entry, Start with Windows and Explorer's Send to.
2. **Not installed:** in Settings, untick **Start Companion when I sign in to Windows**, quit Companion (right-click the
   icon › Quit Companion) and delete its folder. To remove your data too, delete `%LOCALAPPDATA%\Companion` (settings,
   trusted phones, certificates, the token).
3. **Trusted HTTPS:** you can delete the name or the account on dynv6.com.
4. **Local HTTPS:** on the iPhone, remove the profile under Settings › General › VPN & Device Management.
