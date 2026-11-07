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
- An iPhone with Safari, on the same home Wi-Fi as this PC.
- About 10 minutes, and an e-mail address for a free dynv6 account (it gives
  Companion a secure HTTPS address; Companion gets the certificate and renews it).


INSTALL
-------
1. Right-click the downloaded ZIP > Properties. If you see "This file came from
   another computer...", tick Unblock and choose OK. (This only stops Windows from
   asking about every file inside; it doesn't change any security setting.)
2. Extract the ZIP to a folder of your own, for example
   %LOCALAPPDATA%\Programs\Companion  (paste that into Explorer's address bar).
   Companion doesn't need administrator rights and doesn't write into this folder.
3. Double-click Companion.exe.

   Windows SmartScreen may say "Windows protected your PC", because this Alpha isn't
   signed with a code-signing certificate yet. If you downloaded it from the project's
   own release page, choose More info > Run anyway. If you're unsure where the file
   came from, don't run it. You can compare the ZIP's SHA-256 with the one published
   next to it (PowerShell: Get-FileHash <zip>).

4. Follow the setup in Companion's window:
   - allow your home network (phones can connect only on networks you allow);
   - create a free dynv6 account and paste a token (for the secure address);
   - when Windows Firewall asks, choose Allow (private networks);
   - scan the code with your iPhone's Camera and approve it on the PC.
   Tip: on the iPhone, Safari > Share > Add to Home Screen gives a full-screen app.

Companion then lives in the notification area, next to the clock. Closing its window
keeps it running; right-click the icon > Quit Companion stops it.


WHERE YOUR DATA LIVES
---------------------
%LOCALAPPDATA%\Companion (only for your Windows account):
- desktop.json: settings (no secrets);
- https\: the certificate, its key, the dynv6 token and the Let's Encrypt account,
  encrypted with Windows (DPAPI) so only your account on this PC can read them;
- trusted-devices.dpapi and approved-networks.dpapi: also encrypted.
Nothing is sent anywhere except: DNS updates and certificate requests to dynv6 and
Let's Encrypt. No telemetry, no update checks.


UPDATE OR REMOVE
----------------
Update: quit Companion, replace the folder with the new version, start it again.
Your settings and paired phones stay.

Remove: in Companion's Settings, untick Start with Windows; quit Companion; delete
the folder. To remove your data too, delete %LOCALAPPDATA%\Companion. You can also
delete the dynv6 name (and account) on dynv6.com.


IF SOMETHING DOESN'T WORK
-------------------------
- The iPhone can't open the page: is it on the same Wi-Fi (not a guest network)?
  Did Windows Firewall get an "Allow"? Some routers block addresses like
  pc-....dynv6.net that point into your home network ("DNS rebinding protection");
  Companion's setup says so when it notices.
- Companion's window, Activity page, lists what happened.
- Errors are also written to %LOCALAPPDATA%\Companion\desktop-errors.log
  (never passwords, tokens, codes or typed text).

Testing this Alpha: ALPHA-TEST-CHECKLIST.txt, next to this file, goes through every
step and says what to send back.

Security, privacy and known limits: see the project's README and SECURITY.md.
