# Alpha release checklist

For publishing Companion's first public Alpha. Nothing here is automated to publish: each step is the owner's.
Use it in order. For a **private** Alpha with friends only D and "Private Alpha" (below D) are needed.

## A. Decisions only the owner can make

- [ ] **License.** The repository has no `LICENSE` yet, so it isn't open source until one is added. MIT or
      Apache-2.0 are the usual choices for a project like this. Bundled components are MIT and Apache-2.0, so
      both are compatible. `npm run package:release` copies `LICENSE` into the ZIP once it exists.
- [ ] **Commit e-mail.** All commits so far carry the e-mail address from your git config. Pushing them
      publishes it.
  - **Keep it:** nothing to do.
  - **Hide it:** use GitHub's `…@users.noreply.github.com` address for future commits. Rewriting the existing
    commits' author address (e.g. with `git filter-repo --mailmap`) changes every commit id; do it, if at all,
    before the first push.
- [ ] **Repository name, description, and where releases are downloaded** (the README's quick start refers to
      "the release page").
- [ ] **How people report security problems** (SECURITY.md says: GitHub private vulnerability reporting).

## B. Integrate the milestones (safest path)

**State on 2026-11-08:**
- `main` is at M1.2 (`99bcbc9`).
- One straight line of commits sits on top of it:
  - M1.3 → M1.4 → M1.5 → M1.6 → M1.7;
  - then `keyboard-ux-refinement`, then `fix-device-revocation` (the Revoke fix and the alpha.2 release
    preparation).
- `fix-device-revocation` contains all of them.
- There is no remote yet.

**Steps:**
1. Finish the real-device checks you want before integrating:
   - §8h to §8m in [iphone-safari-test-checklist.md](iphone-safari-test-checklist.md);
   - at least §8l's "existing installation" and "fresh PC" parts (the Alpha tester's results count).
2. Fast-forward, with no merge commits and nothing rewritten:
   ```powershell
   git switch main
   git merge --ff-only fix-device-revocation
   ```
   If `main` gained commits meanwhile, `--ff-only` refuses. Then rebase the milestone branch onto `main` (or
   merge), and run all tests again.
3. Optionally tag the milestones on `main` (`git tag m1.6 8d502bf`, …) and the release
   (`git tag v0.1.0-alpha.2` on the commit the ZIP was built from: its README.txt names it).
4. Keep the milestone branches until the release is out; delete them afterwards if you like.

## C. Before pushing anywhere

- [ ] **Run the audit again:**
  - [ ] no private keys, certificates, tokens or DPAPI files in any commit:
    `git log --all -p | Select-String "PRIVATE KEY"` should find nothing;
  - [ ] no tracked files that `.gitignore` excludes: `git ls-files -ci --exclude-standard` should print nothing.
  - The M1.7 report lists what was checked.
- [ ] **Personal details in documents:**
  - **Milestone reports and checklists** (`docs/m*-report.md`, `docs/s*.md`,
    `docs/iphone-safari-test-checklist.md`) describe your own tests: dates, your iPhone, old LAN addresses
    (`192.168.1.x`). Decide whether they stay public.
  - **The personal dynv6 name:** replaced in the current files, but still in older commits. It's already
    public in certificate logs.
- [ ] **No remote is configured.** Create the GitHub repository as **private** first, push, review it in the
  browser, then make it public.

## D. Build and check the release

- [ ] **Tests:** `npm.cmd test` (all green), `npm.cmd run smoke`, `npm.cmd run check:browser`, and the HTTPS
      browser check (see [development.md](development.md)).
- [ ] **Version:** set it in `Directory.Build.props` (`<Version>`). Then:
  - commit;
  - build with `npm.cmd run package:release`;
  - result: `dist\release\Companion-<version>-win-x64.zip` and `.zip.sha256`.
- [ ] **Start the packaged app** (loopback, dry run, a temporary data folder; your own copy isn't touched):
      `npm.cmd run measure:idle -- --app dist\release\Companion-<version>-win-x64 --skip-handoff`. Unit tests
      can't catch a crash in `Program.Main`, so the package must not be shared before this passes.
- [ ] **The packaging step already checked the folder for** keys, certificates, settings, logs, debug symbols,
      this PC's paths and your git e-mail. It stops if anything is found.
- [ ] **On a fresh Windows user account or VM**, without Node, .NET or the repository (§8l "fresh PC"):
  1. extract, start, go through the setup;
  2. pair an iPhone;
  3. restart the PC;
  4. check Start with Windows if enabled.
- [ ] **SmartScreen:** on that PC, note what it shows. The Alpha is unsigned. Say so in the release notes, with
      the SHA-256.

## Private Alpha (friends, no publishing)

1. **Your own test of the ZIP first.** Quit your running Companion, so the two copies don't compete for port
   47615. Then:
   - extract the ZIP to a new folder;
   - start `Companion.exe` from there. It uses your existing settings and phones, so there's no setup;
   - Windows Firewall may ask again (its rules are per folder): Allow, private networks only;
   - check that the iPhone connects and that Settings › Advanced shows the new version;
   - leave Start with Windows alone in this copy: your entry points to your usual copy;
   - quit it, and start your usual copy again.
2. **Send** the ZIP and the `.sha256` through a private channel, not a public link. Send the SHA-256 value
   itself separately too (a message is enough), so your friend can compare.
3. **Your friend** follows `ALPHA-TEST-CHECKLIST.txt` (in the ZIP) and sends back what it asks for.
   Never ask for their dynv6 token.
4. **Record the results** in §8l "fresh PC" of the [iPhone checklist](iphone-safari-test-checklist.md).
   [release-notes.md](release-notes.md) says what is still unverified.

## E. Publish (manual)

- [ ] **Create a GitHub release** `v0.1.0-alpha.2` (or the next version), marked as a pre-release.
  - **Attach:** the ZIP and the `.sha256`.
  - **Notes:**
    - what works;
    - the known limits (README);
    - the dynv6 requirement;
    - "unsigned: SmartScreen will warn";
    - how to report problems.
- [ ] **Afterwards:** download the ZIP from the release page and compare its SHA-256.

## Later (not needed for the first Alpha)

- **Code signing:** so SmartScreen trusts the app over time. A certificate costs money; Azure Trusted Signing
  is the cheapest current route.
- **Packaging and updates:** an installer (MSIX or a small per-user installer) and update notifications.
- **Easier HTTPS:** a second DNS provider; a local-CA option for networks that block private DNS answers.
- **Release automation:** GitHub Actions to build the ZIP from a tag, so anyone can reproduce it.
