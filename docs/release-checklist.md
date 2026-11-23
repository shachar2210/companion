# Release checklist

For putting Companion on GitHub as a **private** repository and publishing a downloadable Alpha there. Nothing here
runs by itself: every step is the owner's. Written for M2.0 ([audit](reports/m2.0-audit.md)); sections B to E updated
on 2026-11-24 for 0.1.0-alpha.5 (the repository and alpha.4's release already exist).

## A. Decisions only the owner can make

- [ ] **Which method the setup recommends.** Today Trusted HTTPS is preselected. It has never been set up for real
      with a new dynv6 account; Local HTTPS has worked from a first run on one iPhone. Keep, or swap the two.
- [ ] **License.** There is no `LICENSE`, so all rights are reserved. That is fine while the repository is private.
      Before it goes public, choose one:
  - **MIT:** the shortest; matches every bundled component.
  - **Apache-2.0:** adds a patent grant; common when outside contributors are expected.

  Both are compatible with what Companion ships. `npm run package:release` copies `LICENSE` into the ZIP once it
  exists.
- [x] **The commit e-mail** (done 2026-11-15): every commit now carries your GitHub noreply address, which is also
      this repository's own `user.email`. Optional: turn on "Keep my email addresses private" and "Block command
      line pushes that expose my email" in GitHub's e-mail settings.
- [ ] **Old builds in `dist/`:** `dist/companion` (2026-11-07) and the alpha.1 to alpha.3 folders and ZIPs. Git
      ignores them; delete what you no longer want.

## B. Integrate (no merge commits, nothing rewritten)

`main` (published) is at `5a588a1`, after alpha.4's tag (`f9c8881`). `m2.1-screen-preview` and `m2.2-live-screen` lie on
one straight line after it, so `main` only moves forward:

```powershell
git switch main
git merge --ff-only m2.2-live-screen
git tag -a v0.1.0-alpha.5 <the commit named in the ZIP's README.txt> -m "Companion 0.1.0-alpha.5"
```

- If `--ff-only` refuses, `main` gained commits meanwhile: stop and look, don't force anything.
- The tag goes on the commit the ZIP was built from, not on a later documentation commit.
- Keep the milestone branches locally until the release is out. Don't push them: only `main` and the tag are needed.

## C. Push (the private repository exists since alpha.4)

- [ ] **Check once more that nothing secret is tracked:**
  - `git log --all -p | Select-String "PRIVATE KEY"` finds only the release check's own search words;
  - `git ls-files -ci --exclude-standard` prints nothing;
  - `git log --all --format="%ae %ce" | sort -u` shows only your noreply address.
- [ ] **Create the repository on GitHub as Private,** empty: no README, no license, no `.gitignore`.
- [ ] **Push `main` and the tag only** (the remote exists since alpha.4):
  ```powershell
  git push origin main
  git push origin v0.1.0-alpha.5
  ```
- [ ] **Look at it in the browser:** the README renders with its pictures, and Actions ran (section F).
- [ ] **Repository settings:** turn on private vulnerability reporting and secret scanning if your plan offers them.

## D. Build and check a release

M2.0 did this for `0.1.0-alpha.4`; repeat it for every later version.

- [ ] **Version:** set `<Version>` in `Directory.Build.props`. Never reuse a version for different contents.
- [ ] **Tests:** `npm.cmd test`, `npm.cmd run smoke`, `npm.cmd run check:browser`, and
      `npm.cmd run check:browser -- --local-https`.
- [ ] **Commit everything, then package:** `npm.cmd run package:release`. It refuses a working tree with uncommitted
      changes, removes the developer console host, and stops if the folder holds keys, certificates, settings, logs,
      debug symbols, this PC's paths, your Git e-mail or a real dynv6 name.
  - Result: `dist\release\Companion-<version>-win-x64.zip` and `.zip.sha256`.
- [ ] **Verify the ZIP as a new user meets it:** `npm.cmd run verify:release -- --with-local`. It checks the
      checksum, extracts the ZIP into a new folder, checks the contents and the build name, and starts the packaged
      app with empty data, with throwaway certificate files and with a throwaway local certificate (loopback, dry
      run; your own copy, certificates and data aren't touched). Unit tests can't catch a crash at start, so no
      package is shared before this passes.
- [ ] **On another PC or a fresh Windows user account,** without Node, .NET or the repository: follow
      `ALPHA-TEST-CHECKLIST.txt` from the ZIP. This has never been done yet.

## E. Publish the release on GitHub

- [ ] **Create a release** for the tag `v0.1.0-alpha.5`, marked **pre-release**.
  - **Attach** the ZIP and the `.sha256`.
  - **Notes:** the version's section of [release-notes.md](release-notes.md), including "Not verified yet".
- [ ] **Download it again** from the release page on the other PC and compare its SHA-256.

With the GitHub CLI, after `gh auth login`:

```powershell
gh release create v0.1.0-alpha.5 --prerelease --title "Companion 0.1.0-alpha.5" --notes-file <notes.md> `
  dist\release\Companion-0.1.0-alpha.5-win-x64.zip dist\release\Companion-0.1.0-alpha.5-win-x64.zip.sha256
```

## F. Continuous integration

`.github/workflows/ci.yml` runs `npm test` and the smoke test on a Windows runner for every push to `main` and every
pull request. It has passed on every push so far (alpha.4 and the 2026-11-17 commit; 0.1.0-alpha.5's `e44d1a0`: .NET
1162 passed, 0 failed, 23 skipped; web 22 files; smoke test).

Skipped there, as expected: the 13 `Win32ClipboardTests` (the runner can't give them an isolated window station, so
they skip rather than touch a clipboard that may be shared) and the 10 opt-in tests that also skip on a developer's PC
(real input and screen, UI snapshots, benchmarks, the hardware H.264 encoder: the runner has none). The software H.264
encoder is available there, so `LiveEncoderTests` and `LiveQualityTests` run.

- On a private repository it uses your plan's Actions minutes, and Windows minutes count double. A run takes a few
  minutes. To stop it, disable the workflow under the repository's Actions tab.
- It builds no release: packages are still made and checked by hand (section D).

## G. Before the repository becomes public

- [ ] **A license** (section A).
- [x] **The history** (done 2026-11-15, before the first upload): the commit e-mail, the real dynv6 name and zone id,
      and this PC's Windows name were rewritten out of every commit and branch ([M2.0 report,
      §11](reports/m2.0-report.md#11-the-history-privacy-rewrite-2026-11-15)). No key, token or certificate was ever
      committed. The original history is kept only in a backup outside the repository: never push it.
- [ ] **Personal details in documents:** the reports under `docs/reports` and the test checklists describe your own
      tests (dates, your iPhone model and iOS version, old LAN addresses). Decide whether they stay.
- [ ] **How people report security problems:** SECURITY.md points at GitHub's private vulnerability reporting.

## Later (not needed for this Alpha)

- **Code signing,** so SmartScreen stops warning. Azure Trusted Signing is the cheapest current route.
- **An installer and update notices.**
- **Building the ZIP in Actions from a tag,** so anyone can reproduce it.
