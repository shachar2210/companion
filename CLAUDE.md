# Companion: notes for Claude Code

Phone-to-PC companion: a Windows host (C#/.NET 10) plus a phone web client (React/TS/Vite) talking over
one WebSocket. Spec: `docs/PRODUCT_SPEC_v0.1.md`. Current state and next steps: `docs/reports/m0-report.md`, `docs/reports/m0.5-report.md`, then `docs/reports/m1.0a-report.md`, `docs/reports/m1.1-report.md`, `docs/m1.2-keyboard.md`, `docs/reports/m1.3-report.md`, `docs/reports/m1.4-report.md`, `docs/reports/m1.5-report.md`, `docs/reports/m1.6-report.md`, `docs/reports/m1.7-report.md`, `docs/reports/m1.8-report.md` (the reliability review: findings, what is still a risk, and a manual checklist) and `docs/reports/m1.9-report.md` (two connection methods, Local HTTPS experimental: `docs/local-https.md`; simpler Settings), then `docs/reports/m2.0-audit.md` (the release-readiness audit: findings, residual risks, what the owner still decides), then `docs/reports/m2.2-report.md` (Screen Preview's tap to click and Live video: completion report, measurements, device checklist), then `docs/reports/m2.3-report.md` (photos from the iPhone to the PC; design and the owner's checklist: `docs/photos.md`), then `docs/reports/m2.4-report.md` (videos to the PC, Send to iPhone and notifications; designs: `docs/photos.md`, `docs/send-to-iphone.md`), then `docs/reports/m2.5-report.md` (the owner's buttons, Now Playing, power, the presentation remote, installing and update checks; design: `docs/buttons.md`, with M2.6's Lock Screen controls) (milestone reports and plans live in `docs/reports`; plan: `docs/reports/m1-plan.md`; later phases: `docs/reports/m1.5-profiles-proposal.md`; the desktop app: `docs/desktop.md`; HTTPS for new users: `docs/https-setup.md`; publishing: `docs/release-checklist.md`; what each release contains and what is still unverified:
`docs/release-notes.md`; the tester's checklist shipped in the ZIP: `docs/release/ALPHA-TEST-CHECKLIST.txt`).

## Commands (run from the repo root)

- In PowerShell the default execution policy blocks `npm.ps1`: use `npm.cmd` (or run from Bash).
- `npm install`: once (npm workspaces; `src/web` is the only workspace).
- `npm test`: all tests (.NET via `scripts/dotnet.mjs`, then web typecheck + oxlint + vitest, then
  `node --test scripts/*.test.mjs`).
- `npm run smoke` / `npm run check:browser`: end-to-end checks of the real host (dry run, loopback).
- `npm run publish:desktop`: the portable desktop app (`dist/companion/Companion.exe`, self-contained);
  `npm run measure:idle` checks it and measures idle CPU and memory (dry run, loopback, temp state).
- `npm run package:release`: the release ZIP for other PCs (`dist/release/Companion-<version>-win-x64.zip`
  and `.sha256`); it fails if `scripts/release-check.mjs` finds keys, settings, logs or personal details.
- `npm run verify:release [-- --with-local]`: checks that ZIP like a new user meets it (M2.0): checksum, a clean
  extraction, the content check, the build identity, and the packaged app started with empty data, with throwaway
  certificate files and (`--with-local`) a throwaway local certificate. Loopback, dry run, temp folders; it never
  reads the owner's certificates (unlike `measure:idle`, which serves the S1 certificate when present).
- `npm run measure:live` (M2.2): what Live costs the host end to end (dry run, loopback, Local HTTPS, a scripted phone;
  synthetic frames, never the real screen): CPU, memory, GPU, flow control on slow and stalled links, start/stop cycles.
- `npm run dev -- --dry-run --address 127.0.0.1`: run locally without moving the real mouse or binding the LAN.
- `npm run dev -- --tls-cert <fullchain.pem> --tls-key <key.pem>`: HTTPS/WSS instead (`docs/s1-https.md`);
  `npm run check:browser -- --tls-cert … --tls-key …` runs the browser check over HTTPS;
  `npm run check:browser -- --local-https` over Local HTTPS (M1.9: a throwaway local certificate, verified with Node's
  TLS and pinned in Chrome by key; no certificate store is touched).
- .NET CLI: `node scripts/dotnet.mjs <args>` (prefers the repo-local SDK in `.dotnet/`, sets `DOTNET_ROOT`).
  Tests use Microsoft.Testing.Platform: `node scripts/dotnet.mjs test --project tests/host/<Project>`.

## Invariants (do not break)

- Motion/scroll are lossy; button transitions are never dropped or reordered. The client flushes
  pending motion before a button; the host closes the session rather than drop a reliable message.
- Every session-ending path releases held buttons (`InputLease` disposal in `InputDispatcher`).
  Gesture drags end (and release) on pointercancel and lost capture; zoom never holds a key between
  messages (one atomic Ctrl+wheel `SendInput` batch).
- The owner confirmed the pointer feel on a real iPhone: don't change pointer math, defaults or the
  one-finger path without evidence (see `docs/diagnostics.md` for freeze investigation).
- Gesture drags start with `input.drag_start`, not a plain left down: right after a click, the host
  presses just outside Windows' double-click rectangle (`DragPressPlanner`: live settings, same monitor),
  or the drag would be a double click. See `docs/gestures.md`.
- Never write to the console from the input path synchronously; use `ConsoleUi` (queued output).
- Protocol changes start in `src/shared/protocol/fixtures/protocol-v1.json`; C# and TS contract tests must pass.
- No unauthenticated input; the first socket message is `pair.request` or `auth.request`.
- The dev transport is HTTP: no clipboard, file or other sensitive features over it, ever. Keep the
  transport gate (`--tls-cert`/`--tls-key` or `--insecure-dev-http`; never fall back silently) and the
  DEV · HTTP label. HTTPS mode exists (`docs/s1-https.md`).
- Feature gating (M1.0a): every client message type has a rule in `MessagePolicy` (budget, max bytes,
  feature) mirrored in the fixtures' `clientMessageTypes`. Sensitive types must declare a feature;
  `FeaturePolicy` grants features only to TLS sessions of devices paired over TLS on approved networks.
  Touchpad types stay ungated. Keep `session.ready.features` empty until a feature really exists.
- Trust: only devices paired over HTTPS are persisted (DPAPI, `--state-dir`); the dev transport never
  touches the store. A full registry refuses pairing; it never evicts a device.
- Approved networks: the LAN listener is gated by the Windows network ID (`LanAccessMonitor`), fail
  closed. Never change firewall rules, router settings or network profiles from code.
- DNS (M1.0b, `DnsAddressKeeper`): the host sets only its `*.dynv6.net` A record to its private LAN
  IPv4, only while LAN access is open on an approved network, with the DPAPI token from
  `Save-Dynv6Token.ps1` (or, M1.7, the managed store). It never writes AAAA or a public address, makes no
  API call when the name already resolves here, and never puts the token in a URL, argument, log or error.
  M1.7 adds only: creating a `*.dynv6.net` name (body: the name alone), and the `_acme-challenge` TXT
  record during a certificate request, removed afterwards (also after a failure). Tests use fakes: never a
  live DNS update from a test.
- Never commit certificates, private keys or DNS tokens. S1 material lives in
  `%LOCALAPPDATA%\Companion\S1` and WSL `~/companion-s1`.
- Never log pointer trajectories, message contents, transferred text or secrets. Transfer results
  carry codes, never text; message records redact text in `ToString`.
- Keyboard (M1.2, `docs/m1.2-keyboard.md`): every keyboard message needs the `keyboard` feature, granted
  like `clipboard` (TLS only; the internal `CompanionServerOptions.Features` lets host tests drop
  features). A key or chord is one atomic `SendInput` batch; only `input.key_hold` leaves a modifier
  down, tracked by the `InputLease` and released (masked with key 0xE8) on every end path. No text,
  Paste on PC or Type on PC while the session holds a modifier. Keyboard input is applied on the receive loop in
  arrival order, pauses console commands first, and is never queued or replayed by the phone. Text and
  key names never reach logs (records redact them in `ToString`; the dry run prints counts).
- Keyboard mode's layout (2026-11-07, `docs/keyboard-palette.md`): one row (field, …, Done), no permanent key
  row. The … palette is a sibling of the touchpad at the top of the pad area (`.pad-area[data-palette]`),
  never an overlay or backdrop: the rest of the area stays a working touchpad, and palette buttons never send
  pointer input. Modifiers in the palette arm the next key only (no lock, no long-press hold); a key, typed
  text, a shortcut, closing the palette, Done or a disconnection disarms them. Start stays the one-tap
  Shortcuts › Start (Win alone, one batch); don't reintroduce a phone button that holds Win.
- Keyboard answers and edit contexts: the host answers every keyboard message exactly once, in order
  (`input.ack` or `input.refused`). `input.text` carries the phone's `ctx`; `InputDispatcher` binds a
  context to the focused window and control and closes it on anything that can move the PC's caret:
  - any mouse button change or drag start;
  - keys, holds, actions and `release_all`;
  - Paste on PC and Type on PC;
  - a focus change, any refusal, and the lease's end.

  Edits of a closed or older context are refused with `context_changed`. A new input path that can
  move the caret must close the context too. The phone (`keyboardController.ts`) starts its line over
  in the same cases, and on a timeout or a disconnection. It never keeps optimistic state.
- Don't design or hard-code the Safari text capture from assumptions. It follows `docs/s2-results.md`
  (approved by the owner on 2026-11-04, with safeguards):
  - reconcile the field's value against what was sent, grapheme-safe;
  - a ZWSP sentinel catches Backspace on an empty line;
  - `ctx` plus `input.ack`: a refused, unanswered or closed context resets, never optimistically;
  - autocorrect follows the iPhone's own settings (never forced on); autocapitalize is off;
  - the `back` unit isn't final until S3 measures what Windows apps delete per Backspace (opt-in, only
    with the owner's permission);
  - S2b (owner's iPhone, 2026-11-04): moving, scrolling and pinching on the pad keep the keyboard open,
    but a quick tap closed it. The touchpad now cancels the tap's mouse emulation (`touchend`,
    `mousedown`), and the owner verified that a tap keeps the keyboard open: keep that. Keyboard
    buttons act on `pointerdown` and cancel it and `mousedown`, so the field keeps the focus. Don't
    refocus the field from code after a touch.
  - Keyboard mode is pinned above the keyboard only while it is visibly open (`LayoutStore` with
    `requireKeyboard`: the visible area is 120 px below the tallest seen at that width). iOS can hide
    the keyboard without a blur, and `window.innerHeight` shrinks with it. A hidden page blurs the
    field and clears the pad's finger count, so nothing can trap the user without the status bar.
  - The Windows emoji Backspace behavior is not verified: don't describe it as verified until the
    owner or S3 has checked it.

  The labs are development only (`?lab` for S2, `?lab=layout` for the S2b layout test,
  `docs/s2b-layout-test.md`; saving needs `--keyboard-lab` + HTTPS). They record only their own field,
  block paste, send no text or keys to the PC, and save only on tap. The typing layout
  (`src/web/src/viewport.ts`) follows `visualViewport`, never changes under a finger on the touchpad,
  and switches by CSS only, so the text field keeps its focus. Raw recordings never enter the repository;
  only curated, sanitized fixtures derived from them do (owner-approved, no timestamps or device data).
- Pairing (M1.3, `docs/protocol.md#pairing-inside-the-app-m13`):
  - **Tickets:** one at a time, single use, 5 minutes. Each has a QR token and an 8-digit typed code,
    and redeeming either uses up both. 5 wrong codes withdraw it. Approval on the PC (Y, after the
    confirmation code) is always required.
  - **Replacement:** `replaces` is verified without recording a use, and swaps the record only on
    approval. A proof that doesn't verify is ignored; a new device id is always issued.
  - **The phone:** a QR link signs in first when a credential exists, and a refusal clears only that
    device's credential.
  - **The in-app scanner** accepts only this origin's `/#pair=` link. It runs the camera only while
    open and keeps no frames. It and its decoder are bundled in the main file, never a lazy chunk: the service worker
    doesn't keep those, and a tap with the PC out of reach left a blank screen (the owner's iPhone, 2026-12-28).
- Connection and pairing answers (M1.4, `docs/protocol.md#why-a-pairing-failed-and-revoked-credentials-m14`):
  - **Refusals:** a `4003` close reason starts with a name from the fixtures' `pairing.refusals`. It
    never carries a token or code, and the limits, single use and approval are unchanged.
  - **Revoked:** the host remembers revoked credentials (id plus secret hash, at most 32) in memory
    only, to answer `4007` instead of `4002`. They never authenticate anything.
  - **The phone, while pairing:**
    - a pairing the user started always ends with an answer; it never silently signs in with an
      older credential instead;
    - it never resends a code that already went out (`pairing_interrupted`).
  - **The phone, while connecting:**
    - an attempt that hasn't opened in 8 s fails, so no state shows an endless "Connecting";
    - network failures never forget a credential;
    - "Pair again" keeps the credential until a new pairing is approved.
  - **Words:** the card's text lives in `connectionView.ts` (tested). Status words come from
    `statusTone.ts` `phase()`, shared by the status bar, the card and Settings.
  - **DNS:** the host only reports a resolver that hides the PC's private address. Nothing changes
    the iPhone's DNS, the router, the firewall or trusted networks (`docs/connection-troubleshooting.md`).
- Home Screen app (M1.3): `public/sw.js` is registered over HTTPS only.
  - It caches only the app shell: the page, `/assets/`, the icons and the manifest.
  - It must never see or keep secrets, credentials, clipboard text or typing; those stay on the
    WebSocket.
  - The page is network-first. The offline copy is marked, and it reloads into a newer version once
    the PC answers.
- Interface (M1.3): touchpad first, with no instructions on the pad. The dock (Keyboard, Transfer,
  Actions, compact mouse buttons) and one panel at a time sit under it. Latency and diagnostics live
  in Settings › Developer. Quick actions are an `ActionSet` (data), the place for app-specific sets
  later. Keep the DEV · HTTP label.
- Interface (M1.4):
  - **Words:** Actions press keys on the PC, and the quick ones show their shortcut (Copy · Ctrl+C).
    Transfer moves text: Get from PC, Copy to iPhone; Copy to PC, Paste on PC, Type on PC.
  - **Settings:** Touchpad, Gestures, Controls, Connection (always present: status, PC, address,
    security, Try again, Pair again, Forget this PC), Developer.
  - **Panels:** Actions and Transfer stay under about half the screen, so the pad stays usable.
  - **Landscape:** the rows get slimmer.
- Contextual profiles (M1.5, `docs/protocol.md#the-app-in-front-m15`, `docs/reports/m1.5-report.md`):
  - **Detection:** the host identifies apps by the program's file name only (`KnownApps`), never a
    window title, document, path or URL. Windows uses an out-of-context WinEvent hook, never polling.
    Detection stays separate from input and UI (`IForegroundApps`); the dry run uses a fake (A).
  - **Disclosure:** `context.app` (an app id, plus Ableton Live's major version) goes only to the
    session in control with the `context` feature. That feature is granted like `keyboard`, and only
    by hosts that can tell the app in front. App names are never logged.
  - **App actions:** `action.run` with `app` needs `context`. The host checks the live foreground under
    the input lock right before pressing, and `wrong_app` presses nothing. A locked profile never
    bypasses this, and a shortcut meant for one app never goes to another.
  - **The phone:**
    - the row runs on a tap (click) and never changes under a finger;
    - actions are never queued, and the app in front is forgotten when a session ends;
    - preferences (`companion.workspace.v1`) stay on the phone and are sanitized on load;
    - labels and profile names are never sent.
  - **Shortcuts:** app entries in `catalog-v1.json` follow the vendors' documentation, and the report
    lists which still need the owner's versions. Never treat one as verified before that, and never
    press real shortcuts into the owner's apps from a test.
- Text transfer (M1.1): only on an explicit tap (no clipboard listener, no polling); every transfer
  message needs the `clipboard` feature; nothing is delivered until a transfer is complete; every
  session end path aborts the `TransferSession` before the lease is disposed. Clipboard work and
  typing never run on a session's receive loop, and parts stay stop-and-wait (at most one ~16 KB
  part ahead of pointer input). The host splits and escapes text exactly like `JSON.stringify`.

- Desktop app (M1.6, `docs/desktop.md`): `Companion.exe` (`src/host/Companion.Desktop`) and the console
  host are front ends over one `HostRuntime` (Companion.Host). There is no second server, pairing system or
  security path.
  - **Changing the host:** change `HostRuntime`; keep the console's output lines (the checks parse them).
  - **Pairing:** requests are decided only by the owner's click (Approve or Deny), never automatically.
  - **HTTPS:** a missing or bad certificate fails visibly, never falling back to HTTP. `--insecure-dev-http`
    only when passed explicitly.
  - **Start with Windows:** off by default; one HKCU Run value, changed only by the user. Tests use their
    own registry key, never the real Run key.
  - **One instance:** per session, a session-local mutex; a port clash is reported, never resolved by
    stopping a process.
  - **No loops:** restarts happen only on the user's request or a settled Windows network change; there
    are no retry loops or polling of its own, and nothing keeps the PC awake.
  - **Errors:** unexpected errors go to Activity and `desktop-errors.log` (type, message, stack), never
    secrets.

- Companion's own HTTPS (M1.7, `docs/https-setup.md`, `src/host/Companion.Host/Https`): Let's Encrypt via
  DNS-01 for the owner's dynv6 name, with the owner's token.
  - **Storage:** certificate+key, ACME account key and dynv6 token are DPAPI files in
    `%LOCALAPPDATA%\Companion\https`; `renewal.json` holds timing only. Never a key or token in plain text,
    a URL, a log or an error.
  - **Rate limits (`RenewalPolicy`):** one attempt at a time; backoff 1/3/6/12/24 h; Retry-After honored;
    a rate limit holds even a manual retry; at most 4 certificates per name per week; "Renew now" renews
    only when due or after a failure. The CA is asked to validate only once dynv6's name servers show the
    proof. ARI renewals name the certificate they replace.
  - **Never HTTP:** no certificate means no start. A renewal is swapped in only for the same name.
  - **Tests:** `FakeAcmeAndDynv6` only. Never Let's Encrypt (production or staging) or dynv6 from a test or
    a check; the owner runs the first real issuance (`--acme-staging` exists for that).
- First-run setup (M1.7, `SetupFlow`): existing installations (a `desktop.json`, the S1 certificate files or
  trusted devices) never see it. Progress is checked against what really exists, so an interrupted setup
  resumes safely. The network is allowed only by the owner's click, Start with Windows stays unticked unless
  the owner ticks it, and the user's words avoid jargon (ACME, DPAPI, DNS-01 stay out of the main screens).
- Desktop UI (M1.7): dark theme from the phone's palette; high contrast uses system colors; dates in English
  (`InvariantCulture`), whatever the PC's region. The window reads and asks through `IDesktopHost` only.
  Devices show names and dates, never ids or paths. UI tests build windows without showing them; only the
  opt-in snapshot test (`COMPANION_UI_SNAPSHOTS`) shows one, off-screen and never activated.
  - **Fits any width** (the owner's window, 2026-12-27: wrapped buttons touching, cut-off options, values and the pairing
    code): everything in a page wraps through `Layouts.Reflow`. A row of buttons (`Ui.Row`) gives its controls the gap
    above them, so wrapped lines keep it; checkboxes and radio buttons wrap (`FitChoice`); buttons wrap within their row;
    words wider than a column (addresses, paths) break after a separator (`WrapLongWords`); `InfoTable` puts each label
    above its value when narrow; QR panels put their text under the code when narrow; bullets are `Ui.Bullet` (wrapped
    lines indented); scrolling areas use Windows' dark scrollbars. Review layout changes with the opt-in
    `Whole_pages_at_this_PCs_scaling_for_review` (run alone, at this PC's scaling, the smallest and the usual width).
- Reliability (M1.8, `docs/reports/m1.8-report.md`):
  - **A stopped host still answers:** `HostRuntime.GetStatus()` is valid after `DisposeAsync` (front ends keep
    a stopped host's last status, and `StatusChanged` fires once more at the end). It must read nothing that
    stopping lets go of: a disposed certificate's dates throw `CryptographicException`, which once broke every
    restart, stop and quit of installations with Companion's own certificate. `HostController` takes the last
    status before it stops a host; a stop that fails is reported (`Faulted`) and never keeps the next start,
    or Quit, from finishing. `ExitThreadCore` always ends the message loop.
  - **Test both certificate kinds:** the owner's PC uses certificate files; every new installation uses
    Companion's own (`Managed`). A desktop or lifecycle change needs a test with `FakeAcmeAndDynv6` too.
  - **A start never throws:** `HostRuntime.StartAsync` returns `HostStartFailure.Unexpected` (its `Error` goes
    to `desktop-errors.log`) and the caller disposes the runtime. A bind on an address that just went away,
    or Windows failing to list adapters, is `Network`: only `Network` failures start again on a network change.
  - **Waiting on this PC only:** a host that started where it couldn't use the LAN (`HostStatus.WaitsForNetwork`:
    not allowed, or not identified yet) restarts once the PC is on an allowed network
    (`HostController.NeedsRestart`), and never anywhere else. Still triggered only by Windows' network events
    and resume: no polling was added.
  - **Sessions:** `SessionManager.Activated` and `Ended` pair up, the device is known when a session is
    announced, and a connection that already ended is never activated.
  - **Idle:** `HostStallMonitor` watches only while a session exists; with nobody connected the host runs no
    timer of its own several times a second. Measure before and after with `npm run measure:idle`
    (`--app <a folder outside dist/companion>`).
  - **Tests:** `FakeNetwork` with `HostPlatform.Listen` (127.0.0.2 stands in for the LAN) runs a host "on the
    LAN" without binding a real adapter; `HostPlatform.ResolveName` keeps name lookups inside the test.
  - **The phone's words** name no console keys (P, Y): `Companion.exe` has New code, Approve and Deny.
- Connection methods and Local HTTPS (M1.9, `docs/local-https.md`, `docs/reports/m1.9-report.md`):
  - **One host, three certificate sources:** `HostRuntimeOptions` takes exactly one of certificate files, `Managed`
    (Trusted HTTPS) or `Local` (Local HTTPS, experimental). Everything after the `TlsCertificate` is shared: no second
    server, pairing system, feature policy or protocol per method. Per method only: the dynv6 DNS upkeep (Trusted) or
    the name announcer and the certificate download (Local).
  - **Settings:** `desktop.json` `https` absent = files, `"managed"`, `"local"`. Switching changes only that field
    (`DesktopSettings.WithMethod`), keeps the other method's setup, and happens only after the owner confirms in the
    window. Existing installations are never migrated; developer options still override the saved method.
  - **Single-use root:** `LocalCertificateAuthority` destroys the root's key right after it signs the server
    certificate; never write, keep or export a root key, and never add a way to sign more certificates with it. The
    server certificate names one `.local` host, no IP address, serverAuth only, at most 825 days (Apple, user-added
    roots; 800 used). Made only when the owner asks; never replaced without a confirmation.
  - **Storage:** one DPAPI file, `%LOCALAPPDATA%\Companion\local-https\certificate.dpapi`; checked at every start
    against its own root in memory (`CustomRootTrust`). Never read or write a Windows certificate store, never send a
    private key to the phone, never install anything on the iPhone from code. No usable certificate: no start, no HTTP.
  - **The certificate download** (`CertificateDownloadServer`) is plain HTTP by necessity: only the public root, at a
    random path, only while the owner has it open (at most 10 minutes), only on the approved network and subnet;
    everything else 404; no page, socket or pairing on it, ever. The window shows the fingerprint to compare and never
    suggests clicking through a certificate warning.
  - **mDNS** (`MdnsResponder`): answers only its own name (A, and NSEC for "no IPv6"), only while LAN access is open,
    only to same-subnet peers; shares UDP 5353 (never exclusive); no timer of its own. Tests use loopback and a random
    port, or a fake `HostPlatform.Announcer`: never port 5353 or the LAN.
  - **Words:** Local HTTPS is "experimental" everywhere, and says how far it was tested: on one iPhone (the owner's,
    2026-11-14: install, full trust, the fingerprint, pairing, use, the Home Screen app). Network changes, replacing
    the certificate, switching methods and expiry are unverified until the owner has run the rest of
    `docs/local-https.md` §9. Trusted HTTPS stays the preselected, recommended choice unless the owner decides
    otherwise. Don't call Local HTTPS safer or easier in general.
- Settings (M1.9; Screen Preview added in M2.1, Photos in M2.3, Send to your iPhone in M2.4, Now Playing and Power in M2.5): General, Screen Preview, Photos and videos, Send to your iPhone, Now Playing, Power, Connection, Network, Advanced. The rail (M2.5): Overview, Pair a phone, Devices, Buttons, Settings, Activity. Each shows one line when all is well; details, paths and
  certificate data only on request (or when something needs the owner). Manage connection and Install on your iPhone
  are pages of Settings (not in the rail). Allowed networks are listed and forgotten one at a time (confirmed).
- Onboarding order (M1.9 polish, `docs/reports/m1.9-report.md` §12): Safari and the Home Screen app keep separate storage on
  iOS, so the phone pairs from the Home Screen app.
  - **Three codes, three labels:** the certificate (Local HTTPS), *Open Companion* (the page only: never a token, see
    `OpenAppPanel`), and the pairing code. Only the pairing code carries a token; approval on the PC stays mandatory.
  - **Safari:** an unpaired iPhone or iPad in a browser over HTTPS (`homeScreenFirst`) shows *Add Companion to your
    Home Screen*. A pairing link that opened the page is held, never sent, until the owner taps *Use in Safari
    instead*. Paired pages, the Home Screen app, other devices and the development transport are unchanged.
  - **Words:** never say Safari's pairing or settings move to the Home Screen app, or that it reconnects by itself,
    unless that is built and verified.
  - **The setup's firewall row** is re-read every 2 s only while Getting ready shows and isn't green; no other polling.
  - **Waits never look stuck** (2026-11-16, the owner's fresh install): every setup wait shows a turning ring
    (`BusyAnimation`) and says what it waits for beside the button; nothing turns when the owner has to act (a red row,
    a pairing request). The ring's timer only repaints, runs only while busy and on screen, and stands still when
    Windows' animations are off.
- Screen Preview (M2.1, `docs/screen-preview.md`): pictures of the PC's screen on the phone, not a stream or a remote
  desktop.
  - **Who:** the `screen` feature is granted like `keyboard`, only by hosts with a screen source, and every capture also
    needs the owner's switch (`ScreenAccess`, Settings › Screen Preview, `desktop.json` `screenPreview`), off by
    default. Never add a message or a path that lets a phone turn it on; turning it off stops everything at once.
  - **Visible:** a capture needs `screen.open` first, and the PC shows who is viewing (Overview, Settings, tray, Activity).
    Keep that true for any new way to get a picture.
  - **Transport:** binary parts (≤ 32 KB) after a `screen.frame` header, on the session's own WebSocket; no HTTP endpoint
    for pictures. Captures run on a worker, never on the receive loop; one at a time, never queued; every session end
    path stops them (`ScreenPreviewSession.Abort`).
  - **Privacy:** pictures live in memory only: never on disk, in a log, a cache or the service worker. Never log anything
    about a picture beyond who started or stopped viewing.
  - **Tests:** fakes (`FakeScreenCapture`) and the dry run's test pattern (`DryRunScreenCapture`). No regular test, check
    or measurement copies the owner's real screen; the opt-in `RealScreenCaptureTests` (`COMPANION_SCREEN_CAPTURE_TESTS=1`)
    does, in memory only, and runs only when the owner asks.
  - **Windows' boundaries:** a locked PC or a secure desktop is `locked`, never captured; never try to capture protected
    content or other sessions.
  - **Quality:** `screen.capture` `quality`: `preview` for Auto Refresh (≤ 1920 px, JPEG 80), `full` for what the owner
    asks for (native up to 4K, JPEG 90). Chosen from measurements (`ScreenQualityBenchmark`, docs §7): change them only
    with new measurements. JPEG only.
  - **Auto Refresh's pace** (docs §12, `ScreenRateBenchmark`): 1, 2 or 4 a second (`autoRefreshRates`; 1 by default),
    the owner's choice on the phone. The next request waits for the previous picture to show, then at least as long as
    pictures recently took (the connection idle at least half the time), so it slows down by itself; never queue,
    overlap or prefetch pictures. The `screen` budget stays at least twice the fastest rate.
  - **Two surfaces in the preview:** the picture's box zooms and pans; the touchpad beside it is the app's own
    `Touchpad` (same settings and actions), its own element. Pan and pinch on the picture never send input.
  - **Tapping the picture (M2.2, docs §15; replaced M2.1's Interact mode):** a deliberate single tap (short, still,
    alone, after the 300 ms double-tap window; any other touch, a pan, a pinch, a cancel, a resize or another picture
    shape cancels it) sends `screen.point` `action: click`; a double tap (second touch within those 300 ms, 40 px)
    `action: double`, and the first tap's click never goes out; a long press (500 ms, still) `action: move`. View only (the
    eye button, `screen.viewOnly` setting) turns taps off, and there a double tap zooms. The PC decides, never the phone: the picture (a still frame
    sent whole, at most `MaxClickAge` 3 s old for a click / `MaxPointAge` 5 s for a move; or a live frame until the
    desktop changed plus `SupersededGrace` 1.5 s), the display's area unchanged, not locked, no button held, and for a
    click the top-level window under the point the same as in the picture (`changed` otherwise). The click is
    `InputDispatcher.ClickAt`: `SetCursorPos` (per-monitor DPI aware, exact) and left down/up (twice for `double`, at
    the same pixel) under one lock. Never
    click when a picture or frame arrives; never replay coordinates later. Pointer positions are never logged.
  - **Live video (M2.2, docs §14):** DXGI Desktop Duplication (GDI fallback when duplication is refused but the desktop
    isn't locked), CPU scaling and NV12, Windows' software H.264 encoder (Constrained Baseline, low latency); frames as
    binary parts on the session's own WebSocket, decoded by WebCodecs on the phone. Nothing exists until `live.start`
    (preview open, switch on, `screen` feature); `live.stop`, closing, the switch, the session's end and a hidden page
    stop it and dispose everything. Never more than `LiveProtocol.MaxInFlight` (3) frames unacknowledged: the loop
    captures nothing meanwhile (no queue). After a burst of changes one settle frame follows (`SettleDelay`, 120 ms):
    some decoders (an iPad's) hold a frame until the next arrives; don't remove it (docs §16). The software encoder
    codes at constant quality (`H264Encoder.Quality`, ≈ QP 25): its bit-rate modes drove QP to 51 after any large
    change and kept it there (docs §17); don't go back to them without `LiveQualityTests` and the browser check. A still picture's parts and a live frame's never interleave (the connection's
    binary sequence lock). Locked: paused, nothing captured. No new port, endpoint, dependency or WebRTC; frames are
    never stored or logged. Hardware encoders only behind `COMPANION_LIVE_HARDWARE_ENCODER=1`: on the dev PC Intel Quick
    Sync failed every `ProcessOutput` (E_UNEXPECTED) in every variant tried and NVIDIA's MFT doesn't activate (docs
    §18); don't turn them on by default without a PC where they demonstrably work and `LiveQualityTests` still pass.
  - **Save/Share** exports the picture as it arrived (a named JPEG `File`, Web Share files only, a download otherwise),
    only from a tap with the file already on the phone; it never claims a save the page can't know about, and never
    exports an older full picture once newer light ones show (unless made for sharing). Turning the switch off lets go
    of the phone's pictures.
- Photos (M2.3, `docs/photos.md`; videos and resuming M2.4): photos and videos from the iPhone, saved on the PC and shown when a send ends.
  - **Who:** the `photos` feature is granted like `keyboard`, only by hosts that keep photos (`CompanionServerOptions.Photos`),
    and every photo also needs the owner's switch (`PhotoAccess`, Settings › Photos and videos, `desktop.json` `photos`), **on** by
    default (a paired phone can already type anything; the switch turns photos off). No message changes it; off stops a
    photo on its way, and `photo.state` tells the phone.
  - **Binary from the phone:** only the parts of a photo the PC accepted (`photo.accept`), 1 to 32 KB each, at most
    `PhotoProtocol.MaxInFlight` (8) unacknowledged, never beyond the size offered (else `4000`). Any other binary message
    still closes the session (`1003`); after the PC stops a photo, up to 8 strays are discarded until the next offer.
  - **Judged by the bytes:** a file is kept only if `MediaFormats.Detect` recognizes its first bytes (JPEG, PNG, HEIC,
    GIF, WebP; M2.4: QuickTime and MP4 by their `ftyp` brand; SVG, RAW, M4A, 3GP, AVIF never), checked as soon as 64
    bytes arrived (`not_image` at once); 64 MiB a photo, 8 GiB a video (`MediaFormats.MaxBytes`). The PC chooses the
    name (`PhotoFileNames`: `Photo …`/`Video …`, time of arrival, ` (2)` …) and the extension (from the format): never a
    name, type or path from the phone, and never overwrite a file.
  - **Nothing partial under a real name (M2.4):** parts are written as they arrive, on the session's worker chain, into a
    hidden temporary file in the destination folder (`PhotoStore`, `.companion-<guid32>.tmp`, `CreateNew`), each acked
    only after it is written; renamed only when whole and judged. Cancel, the 30 s stall, a refusal and the switch delete
    it. Final answers go through the worker queue too, so an ack never follows a result. Folder checks, writing and the
    shell never run on the receive loop.
  - **Resuming (M2.4):** an upload interrupted by a session end is parked (temp file kept, `PhotoService`) for
    `ResumeGrace` (15 min), for the same device id only, under a random 128-bit key (`photo.accept {key}`, never logged);
    a completed one is remembered as long, so a re-offer is answered `ok` without a second save. Sessions closed for a
    protocol error, rate limit, refused feature, revocation, 1009 or 1003 keep nothing (`KeepsUploads`). Parked files go
    on expiry and on stop; stale temps (> 1 day, exactly Companion's name) are deleted when that folder is next used.
  - **Shown only on `photo.end`:** one photo opens in its app, several open in their folder selected (`IPhotoShell`:
    `ShellPhotoViewer`, STA, no error UI), or nothing (the owner's choice); a session that ends first shows nothing.
    The window isn't forced to the front: it comes there by itself except after Win+D, when it flashes on the taskbar,
    and the owner keeps it so (2026-12-22). Don't add input or foreground tricks (`1881dd3`, removed) unless asked.
  - **Tests:** a fake shell (`FakePhotoShell`) and temporary folders only; the dry run's `DryRunPhotoShell` opens nothing,
    and with `--state-dir` photos go to `<state-dir>\Photos`, never the owner's Pictures. Tests may use
    `ShellPhotoViewer.WithItems` (finds items, opens nothing); its `Open` and `Reveal` open windows on the owner's
    desktop: only in the opt-in `ShellPhotoViewerTests` (`COMPANION_SHELL_TESTS=1`), and only when the owner asks.
  - **Privacy:** counts and sizes only in logs, Activity and reports (`PhotoBatchReport`, `PhotoWords`); folders in words
    ("Pictures › Companion"), the full path only in Settings' technical details. The phone keeps the chosen files in
    memory only and never sends their names.
- Send to iPhone (M2.4, `docs/send-to-iphone.md`): the PC offers files to the phone; the phone never asks for one.
  - **Who:** the `files` feature is granted like `keyboard`, only by hosts with an `Outbox`; items go only to the session
    in control. There is no client message that names a file or path: `file.accept`, `file.decline`, `file.ack` and
    (M2.6) `file.hold` only.
  - **The outbox** (`Outbox`) holds paths in memory for the app's lifetime only (50 waiting, 256 MiB each, 24 h); a file is
    read when it goes (`RandomAccess`, shared read), and `changed`/`unreadable` stop it. Chunks (`file.data` + ≤ 8 binary
    parts) go under the connection's binary sequence lock, at most `FileProtocol.MaxInFlight` (4) unacknowledged; an
    interrupted item waits again and resumes from what the phone holds; 30 s without an answer requeues it.
  - **Ways in:** a drop on `MainWindow` (STA, not render-only), the file dialog, and Explorer's Send to: `SendToShortcut`
    writes `iPhone (Companion).lnk` in the user's SendTo folder only on the owner's tick (never from a test copy; tests use
    a temporary folder), and a second launch hands its paths over `SendToHandoff` (named pipe, `CurrentUserOnly`, per
    session, full paths only).
  - **The phone** (`files.ts` `FileInbox`) keeps what arrives in memory only (512 MiB, 50 items; unsaved items are never
    dropped to make room: `no_room`), draws only pictures and videos, keeps a type only from an allowlist (`safeType`:
    HTML, SVG and unknown types become `application/octet-stream`), and saves only from a tap (share sheet or download).
    The service worker never sees a file.
- Notifications (M2.4, `docs/send-to-iphone.md#notifications`): Web Push from the PC (`PushService`, `WebPush.cs`).
  - **Who:** the `notifications` feature, granted like `keyboard`, only with TLS and a push store. A subscription is kept
    per trusted device (`push.dpapi`, DPAPI, with the VAPID key), only for allowlisted push services
    (`PushEndpoints.IsAllowed`: https, 443, no userinfo, `*.push.apple.com` …) and on-curve keys; revoking a device
    forgets it. The HTTP client never follows redirects (`HttpPushTransport.CreateClient`).
  - **What goes:** counts and kinds with the PC's name (`PushWords`), never a file name; encrypted per subscription
    (RFC 8291, tested against the RFC's vectors), VAPID ES256 with a 12 h token and the placeholder subject
    `mailto:companion@example.com`: never the owner's e-mail address. Only when items wait, no session of that phone takes
    files, and the owner's switch (`desktop.json` `send.notify`) is on; 3 s after the last item was added, and again 3 s
    after a session ended or stalled with items still waiting (`SendService.ScheduleNotify`: the owner's 2026-12-22 report,
    a photo sent as the app went to the background brought nothing). Announced items are remembered by the `Outbox`.
    `Urgency: high` (Apple may hold `normal` for the phone's power considerations). No `Topic`.
  - **Declarative Web Push** (alpha.8, the owner's iPhone: tests showed, waiting notices never did though Apple took them):
    `{"web_push": 8030, "notification": {title, body, navigate, tag}}`, "navigate" the host's own `BaseUri`, a tag of its
    own per notification (`companion-waiting-<n>`, `companion-test-<time>`): iOS 18.4+ shows it by itself, and the owner's
    iPhone did (2026-12-27, a photo sent with Companion swiped away). The test notification goes exactly the way the real
    ones do; keep it so.
  - **Tests:** `FakePushTransport` (decrypts what it gets) and loopback stand-ins; the dry run uses
    `DryRunPushTransport`. No test or check reaches a real push service, and the browser check never subscribes.
  - **The service worker** leaves a declarative message to the browser (`event.notification`); otherwise it shows a
    notification for every push (Safari revokes the permission otherwise), first, and only then closes older ones of its
    kind (by their number, never a newer one); plain text from the payload only; a tap only focuses or opens Companion's
    own page. iOS doesn't honor tags and closing by code misbehaves there: never rely on either. The page closes the
    waiting notices once connected with `files`.
    `pushManager.subscribe` is called straight from the owner's tap.
- The owner's buttons (M2.5, `docs/buttons.md`): made and kept on the PC only (the plan's tier 2); the phone presses one by id.
  - **No message names what a button does:** `buttons.run {id, req}` only; `buttons.state` carries labels, kinds, colors,
    icon ids, an app's own icon and a keys button's shortcut, never a path, address, text or chords. Don't add one.
  - **Icons, not emoji** (the owner, 2026-12-27: emoji looked dated): 48 line icons drawn for Companion in
    `src/shared/buttons/icons-v1.json` (24-unit grid, 2-unit round stroke), embedded in Companion.Core (`ButtonIconSet`;
    `IconPath` turns paths, arcs included, into GDI+ curves) and imported by the phone (`buttonIcons.ts`). Both draw them
    in white on a gradient chip of the button's color, on a card. The phone draws only ids from its own copy, never markup
    from the PC; an unknown id read from `buttons.dpapi` falls back to the kind's own. Only app buttons use the shell's icon.
  - **Rules on save and on read** (`ButtonRules`, `ButtonSetFormat`): full paths, http/https with a host and no user name,
    text without controls but line breaks and tabs, 1–4 chords; a broken file gives fewer buttons, never another kind.
    Kept in `buttons.dpapi` (DPAPI). Labels, paths, addresses and texts never reach a log (kinds only).
  - **Pressing:** keys on the receive loop like `action.run`; text in TypingPlan chunks off it, one at a time (`busy`);
    opening through the shell (`Win32ShellLauncher`, STA) off it, after checking the path exists. One answer per press.
    Tests use `FakeShellLauncher`: never open anything on the owner's desktop from a test.
- Now Playing (M2.5): Windows' media session manager and the default output's volume (`WindowsMedia`), by vtable slots read
  from `C:\Windows\System32\WinMetadata` (no CsWinRT/SDK projection), on one MTA thread, async waited by `IAsyncInfo`.
  - **Asked, never pushed:** only `media.get` from an open Media page or running Lock Screen controls (M2.6); no PC timer.
    The owner's switch (`desktop.json` `nowPlaying`, on when absent) is read per request (`disabled`: nothing read). One
    request at a time per session, the latest volume only. Artwork once per session (`media.art`), re-encoded ≤ 300 px.
    Titles never reach a log.
  - **Tests:** `FakeMediaSource` and `DryRunMedia`. The opt-in `RealMediaTests` (`COMPANION_MEDIA_TESTS=1`) only reads and
    prints yes or no; never play, pause, skip, seek or change the volume of the owner's PC from a test.
- Lock Screen controls (M2.6, `docs/buttons.md#lock-screen-controls-m26-1`, `src/web/src/lockScreen.ts`): Now Playing in the
  iPhone's own player, which iOS gives a web app only while it plays sound: two sounds nobody hears, plus the Media Session API.
  - **Rules from WebKit's source** (don't change one without reading it again): the keeper plays all the time, the face only
    while the PC plays, and the face is always touched after the keeper (iOS shows the last one touched in a tap, and takes the
    play/pause icon from it). Never mute them or set volume 0; never `load()` one that plays; never touch them while
    `audioSession.state` is `interrupted` (iOS starts them again itself). Never set `playbackState` on WebKit (a call would press
    pause on the PC). No timeline is `duration: Infinity`; no seekbackward or seekforward (they replace the skip buttons).
  - **Only the owner starts it:** off by default, kept on the phone (`companion.lockscreen.v1`), up only with the Media page open
    (it ends the phone's own music); any other tap only loads the sounds. It ends by itself (30 min paused, 5 min nothing, 2 min
    no PC). Never offered in a browser on the PC, whose Now Playing it would show up in.
  - **Taps there:** play and pause only on a change, never a toggle (an earphone taken out says pause); a seek at most every
    250 ms (the `media` budget closes the session); nothing is queued while the PC is out of reach.
  - **The session in the background** exists only while the controls run (`HostConnection.pageHidden`): everything held is
    released, Live and Screen Preview stop, and `file.hold` makes the PC notify instead of sending. A new feature that sends or
    shows something must decide what it does there.
  - **Tests:** pretend sounds and a pretend player. The browser check starts Chrome with `--mute-audio` and without
    `HardwareMediaKeyHandling`, so nothing reaches this PC's sound or its media session: keep both. What iOS really does comes
    only from the owner (Settings › Developer lists the events; never a title).
- Power (M2.5): `Win32PowerControl`: lock, screen off (with modern standby and the user's desktop in front a black screen,
  `BlackScreen`, gone at the first input; else `SC_MONITORPOWER` sent once to a hidden window of Companion's own, never
  `HWND_BROADCAST`: late copies turned the screen off again, and real display-off on modern standby means standby, where
  Windows pauses Companion; the owner's laptop, 2026-12-27), sleep only with S1–S3 else hibernate when
  on (`GetPwrCapabilities`; the dev PC has modern standby: hibernate), restart/shutdown through `InitiateShutdown` with a
  30 s grace (never forced) and `AbortSystemShutdown`; only Companion's own countdown is cancelled. The owner's switch
  (`desktop.json` `power`, on when absent); the phone asks before sleep, hibernate, restart and shut down; the Overview
  shows the countdown with Cancel. **Never call a real power function from a test** (`FakePowerControl`, `DryRunPower`).
- The presentation remote (M2.5): phone only, keys through the keyboard controller (Page Down/Up, F5, Shift+F5, B, Esc); its
  timer sends nothing; the Screen Wake Lock while open. iOS web apps can't vibrate: warnings are colors.
- Installing (M2.5, `AppInstall.cs`): per user in `%LOCALAPPDATA%\Programs\Companion` with a marker file, a Start menu
  shortcut and an HKCU Apps entry; never administrator. Only the owner's click installs; an older install is replaced whole
  (`.new`, swap) and only with the marker; the installed copy starts with `--installed` and its Overview confirms the install; a folder of nothing but hand-unzipped releases is moved aside whole and sent to
  the Recycle Bin (the card says so first), anything else is never touched; uninstall deletes only a marked folder (and the data folder only when ticked
  and it has `desktop.json`). Start with Windows and Send to follow the installed copy only as part of the owner's install or
  update. A second launch's `LaunchNote` (path, version) only offers an update; `--uninstall` makes the running copy
  quit. Test copies (`Overrides`) never offer or do any of it. Tests use temporary folders and their own registry key.
  - **Opening** (the owner, 2026-12-27: after an install only a notification said it ran): a start by the owner (no
    `--background`) opens the window at once, before the host is up; Start with Windows shows only the icon. A copy
    Companion starts for the owner (install, update) or wakes (a second launch, through the pipe's server process id) gets
    Windows' right to come to the front from the copy the owner used (`Foreground`, `AllowSetForegroundWindow`): that
    hand-over only, never for photos, and no input tricks. Checks start Companion with `--background`: keep it so.
- Update checks (M2.5): off by default (`desktop.json` `updateCheck`); when on, one GET a day to GitHub's releases list of
  this project with only `Companion/<version>`; only this project's github.com release pages are offered; never download
  or run anything. Tests never reach GitHub (a recording handler).
- Test copies (`--state-dir`, `--port`: `DesktopLaunch.MayChangeStartup` false) use only their own folder's
  certificate files and token, and show Start with Windows as unavailable; they never write or delete the Run entry
  or Explorer's Send to entry.
  Each `--state-dir` is its own single instance (`SingleInstance.NameFor`, M2.0), so a second test copy or a
  verification run never wakes or blocks one that is running; options without `--state-dir` share one name.
- Release (M1.7, M2.0): the version is `<Version>` in `Directory.Build.props` (0.1.0-alpha.10, published 2026-12-29 from `9dd37c9`, the M2.6 one, Lock Screen controls and working updates; 0.1.0-alpha.9, published 2026-12-28 from `1beeb40`, the in-app scanner bundled; 0.1.0-alpha.8, published 2026-12-27 from `6d40c18`, the M2.5 one, buttons, Now Playing, power, the presentation remote and installing; 0.1.0-alpha.7, published 2026-12-22 from `a109b4f`, the M2.4 one, videos, Send to iPhone and notifications; 0.1.0-alpha.6, published 2026-12-22 from
  `a75d0e8`, the M2.3 one, photos to the PC; 0.1.0-alpha.5, published 2026-11-23 from `e44d1a0`, the M2.2 one, Screen Preview and Live; 0.1.0-alpha.4, published 2026-11-15 from `f9c8881`, the M2.0 one; 0.1.0-alpha.3 is packaged from `6831dcb`, whose ZIP names its id from before the history rewrite, 0.1.0-alpha.2 is the earlier private Alpha's ZIP;
  never reuse a version for different contents). Packages go to `dist/release`, never `dist/companion`.
  `package-release.mjs` packages only a committed working tree (the ZIP names its commit) and removes the developer
  console host (`Companion.Host.exe`), which `release-check.mjs` refuses.
  `release-check.mjs` refuses any `<label>.dynv6.net` that isn't one of its listed examples. Never commit or ship personal details (the owner's dynv6 name or zone id, user paths,
  e-mail); `docs/release-checklist.md` lists what the owner still decides (license).
- History (2026-11-15): rewritten once, before the first upload, to remove personal details; every commit id
  changed (old ids: `docs/release-notes.md`). Commits use the owner's GitHub noreply address, set in this
  repository's own Git config; a local `pre-push` hook refuses any other address. Never rewrite history again,
  and never push or fetch the pre-rewrite backup into this repository, without the owner's explicit approval.

## Testing on this machine

- Don't run the host on the LAN address yourself: it triggers a Windows Firewall prompt and moves the
  user's real cursor. Use `--dry-run --address 127.0.0.1`, plus `--state-dir <temp dir>` with TLS, so
  test runs never write the owner's trusted devices (the smoke and browser checks do this).
- The opt-in real-Windows tests (`COMPANION_WIN32_INPUT_TESTS=1`) click on the user's desktop: run them
  only when the user asks. Never run real, unattended keyboard input against arbitrary Windows apps;
  the keyboard is tested with the recording controller, the dry run and the owner's own device tests.
- If the owner's host is running, its build output is locked: set `COMPANION_CHECK_ARTIFACTS=<dir>`
  (outside the repository) for `npm test`, the smoke test and the browser check. They then build into
  that folder and serve the web client from it, leaving `bin/`, `obj/` and `wwwroot` alone.
- Never run the published `Companion.exe` against the LAN or port 47615 yourself: use
  `npm run measure:idle -- --app <folder> --skip-handoff` (loopback, dry run, a temp state folder; it ends
  only the process it started; without `--skip-handoff` it opens the running copy's window on the owner's
  desktop), and never register a real Start with Windows entry.
- The owner may be running `Companion.exe` from any folder (`dist\companion`, or a copied release folder):
  check with `Get-Process Companion` before building or measuring. Never stop it, never publish into the
  folder it runs from, and never change its Start with Windows entry. Build releases into `dist/release`.
- **Never touch the user's clipboard.** Tests use `FakeClipboard`; the real `Win32Clipboard` is tested
  only inside the non-interactive window station of `IsolatedClipboardStation` (its guards skip the
  tests rather than write anywhere else); `--dry-run` uses an in-memory clipboard; the browser check
  stubs `navigator.clipboard`, because headless Chrome on Windows would use the real system clipboard.
  Never call `navigator.clipboard` against a real browser profile, and never inject Ctrl+V or typing
  outside an opt-in test.
- Real-iPhone results only come from the user; never claim device testing that didn't happen.
