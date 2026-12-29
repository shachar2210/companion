Companion for Windows {{VERSION}} (build {{COMMIT}}) - early Alpha
===================================================================

Companion turns your iPhone into a touchpad and keyboard for this PC. Your iPhone
talks to this PC directly over your home Wi-Fi: mouse movements, typing and text
transfers never go through the internet, and every phone must be approved on the PC.

This is an early Alpha: expect rough edges, and use it on your own home network.


WHAT YOU NEED
-------------
- Windows 10 or 11 (64-bit; this Alpha has been tested on Windows 11). Nothing else
  to install: .NET is included.
- An iPhone (or iPad) with Safari, on the same home Wi-Fi as this PC. Screen
  Preview's Live video needs iOS/iPadOS 16.4 or later.
- 10 to 15 minutes.


INSTALL
-------
1. Right-click the downloaded ZIP > Properties. If you see "This file came from
   another computer...", tick Unblock and choose OK. (This only stops Windows from
   asking about every file inside; it doesn't change any security setting.)
2. Right-click the ZIP > Extract All, for example to your Downloads folder. Not into
   AppData\Local\Programs\Companion: Companion installs itself there (step 5).
3. Double-click Companion.exe.

   Windows SmartScreen may say "Windows protected your PC", because this Alpha isn't
   signed with a code-signing certificate yet. Compare the ZIP's SHA-256 with the one
   published next to it (PowerShell: Get-FileHash <zip>). If it matches, choose
   More info > Run anyway. If it doesn't, or you're unsure where the file came from,
   don't run it.

4. Follow the setup in Companion's window:
   - allow your home network (phones can connect only on networks you allow);
   - choose how the iPhone connects securely (see below);
   - when Windows Firewall asks, choose Allow;
   - put Companion on your iPhone's Home Screen, then pair from there and approve
     the iPhone on the PC.
5. On the Overview, choose Install (Install Companion on this PC). Companion copies
   itself to AppData\Local\Programs\Companion, for your Windows account only (no
   administrator rights), adds a Start menu entry and an entry in Windows Settings >
   Apps, and opens again from there. The folder you extracted can go afterwards.

Companion then lives in the notification area, next to the clock. Open it from the
Start menu (or double-click the icon); closing its window keeps it running;
right-click the icon > Quit Companion stops it.


TWO WAYS TO CONNECT SECURELY
----------------------------
Safari allows the keyboard, the clipboard and a Home Screen app only on a secure
(HTTPS) page. The setup offers two ways; you can switch later in Settings > Connection.

Trusted HTTPS (recommended)
  A certificate every iPhone already trusts, for a free name from dynv6.
  You need a free dynv6 account (an e-mail address) and the internet. Nothing to
  install on the iPhone. Companion renews the certificate by itself.

Local HTTPS (experimental)
  Companion makes a certificate for this PC alone: no account, no internet.
  On each iPhone you install it and turn on full trust for it, once. Before you
  install it, compare its SHA-256 fingerprint with the one Companion shows.
  Tested on one iPhone so far.


SCREEN PREVIEW (OPTIONAL, OFF UNTIL YOU TURN IT ON)
--------------------------------------------------
Shows this PC's screen on your iPhone: sharp pictures, Auto Refresh (1, 2 or 4 a
second) or Live video (720p or 1080p, up to 30 frames a second). Tap the picture to
click there, double-tap to double-click, press and hold to move the pointer only.
The eye button (View only) turns taps off.
- Turn it on in Companion's Settings > Screen Preview. Untick it to stop everything
  at once.
- While a phone is looking, Companion's Overview, Settings and its icon say so.
- Never while the PC is locked. Pictures and video are never saved or logged.
- Live uses Windows' own video encoder: a still desktop costs almost nothing, a
  full-screen video about one processor core at 1080p. With the PC's display off,
  Live is slower (about 8 frames a second).
- Windows "N" editions need Microsoft's Media Feature Pack for Live.


WHERE YOUR DATA LIVES
---------------------
%LOCALAPPDATA%\Companion (only for your Windows account):
- desktop.json: settings (no secrets);
- https\: Trusted HTTPS: the certificate, its key, the dynv6 token and the Let's
  Encrypt account;
- local-https\: Local HTTPS: this PC's certificate and its key;
- trusted-devices.dpapi and approved-networks.dpapi.
Everything except desktop.json is encrypted with Windows (DPAPI), so only your
account on this PC can read it.
Nothing is sent anywhere, except by Trusted HTTPS: DNS updates and certificate
requests to dynv6 and Let's Encrypt. No telemetry, no update checks.


UPDATE OR REMOVE
----------------
Update: extract the new version and start its Companion.exe while Companion runs: the
Overview offers Update now. Your settings and paired phones stay.
From 0.1.0-alpha.9 or older: quit Companion first (right-click its icon next to the
clock, Quit Companion), start the new Companion.exe and choose Install.

Remove: Windows Settings > Apps > Companion > Uninstall (it asks whether your settings
and pairings go too). If you never chose Install: in Companion's Settings, untick
Start with Windows; quit Companion; delete the folder. To remove your data too,
delete %LOCALAPPDATA%\Companion.
Trusted HTTPS: you can also delete the dynv6 name (and account) on dynv6.com.
Local HTTPS: on the iPhone, remove the profile under Settings > General > VPN &
Device Management.


IF SOMETHING DOESN'T WORK
-------------------------
- The iPhone can't open the page: is it on the same Wi-Fi (not a guest network)?
  Did Windows Firewall get an "Allow"? If Windows treats your Wi-Fi as Public,
  Companion's firewall rule needs the Public box.
- Safari shows a certificate warning: don't continue. With Local HTTPS, the
  certificate isn't installed, or full trust isn't turned on yet.
- Trusted HTTPS: some routers block addresses like pc-....dynv6.net that point into
  your home network ("DNS rebinding protection"); Companion's setup says so when it
  notices. Local HTTPS doesn't depend on that.
- Companion's window, Activity page, lists what happened.
- Errors are also written to %LOCALAPPDATA%\Companion\desktop-errors.log
  (never passwords, tokens, codes or typed text).

Testing this Alpha: ALPHA-TEST-CHECKLIST.txt, next to this file, goes through every
step and says what to send back.

Security, privacy and known limits: see the project's README and SECURITY.md.
