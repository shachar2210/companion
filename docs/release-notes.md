# Release notes

## 0.1.0-alpha.2: first private Alpha (2026-11-08)

For a few friends, by hand: not published. The ZIP is `Companion-0.1.0-alpha.2-win-x64.zip`, with its SHA-256 in
the `.sha256` file next to it. Testers follow `ALPHA-TEST-CHECKLIST.txt` inside the ZIP.

### What's in it

- **Windows app:**
  - `Companion.exe`, a portable app in the notification area, with a dark window: Overview, Pair a phone,
    Devices, Settings, Activity.
  - It needs no installation, Node.js or .NET.
  - Start with Windows is off unless you tick it.
- **First-run setup:**
  - it allows your home network;
  - it guides you through a free dynv6 account and token;
  - it gets and renews a Let's Encrypt certificate by itself;
  - it pairs your iPhone with a QR code.
  - An interrupted setup resumes where it stopped.
- **Security:**
  - HTTPS/WSS only;
  - phones connect only on networks you allowed;
  - every phone is approved on the PC, at most 4 are trusted, and each can be revoked;
  - secrets are encrypted for your Windows account;
  - no telemetry.
- **iPhone (Safari or Home Screen app):**
  - touchpad and gestures (tap, drag, two-finger scroll and right-click, pinch to zoom);
  - the iPhone's own keyboard, with the compact … palette;
  - text transfer both ways (only when you tap);
  - Actions, and profiles for the app in front (VS Code, Chrome, Ableton Live), which you can customize.

### Changed since 0.1.0-alpha.1

alpha.1 was built only for the developer's own PC, from M1.7. This build also has:
- **Keyboard mode, one row:**
  - text field, …, Done;
  - the … palette opens above a touchpad that still works;
  - Ctrl, Alt, Shift and Win apply to the next key only;
  - Start (the Win key alone) is under Shortcuts.
- **Revoke and Revoke all work again.** In alpha.1, their confirmation dialog failed to open, so nothing was
  revoked.
- **No crash at start.** On 2026-11-08, the alpha.1 build crashed at every start on the developer's PC, before
  showing or logging anything. The cause was the order of two start-up calls. The packaged app is now
  start-checked before release.

### Verified so far

- **On the developer's PC (Windows 11) and iPhone:**
  - the desktop app and its dark window;
  - touchpad, keyboard (including the new palette), text transfer, app profiles;
  - Revoke.
- **Automated:**
  - .NET, web and script tests;
  - end-to-end checks of the real host (dry run, loopback, HTTP and HTTPS);
  - the package content check.

### Not verified yet (the testers decide)

- **Setup on a fresh PC:** the full first-run setup on a PC that never had Companion.
- **The first real certificate:** the issuance for a brand-new dynv6 account has only been tested against
  simulated dynv6 and Let's Encrypt services.
- **The first automatic renewal**, about two months after setup.
- **Windows 10**, and SmartScreen's exact wording on another PC.
- **Routers with DNS rebinding protection:** Companion detects them; the fix is in the router.

### Known limits

- **Unsigned:** SmartScreen warns on first run. Compare the SHA-256 before running.
- **No installer and no auto-update:** to update, quit Companion and replace the folder.
- **dynv6 needed:** a free dynv6 account is required. dynv6 may delete accounts it considers inactive.
- **Platforms:** Windows and iPhone Safari only.
