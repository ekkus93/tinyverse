# Handoff to Codex — December 15, 2026

Read `CLAUDE.md`, `docs/SPEC.md` and `docs/TODO.md` first. This file says where
the previous agent (Claude Code) stopped and what is left.

## Read this before running any git command

A history rewrite is **finished locally and not yet pushed**. It removes the
owner's personal details (addresses, machine and network names, a MAC address,
a home path, carrier details, two screenshots) from the whole history of this
public repo.

- **Do not `git pull`, merge or rebase from `origin`.** GitHub still has the old
  history (`master` at `5745285`, tag `v0.2.0` at old commit `3be959a`). Merging
  it would bring the personal details back.
- **Never `git push --all` or `--mirror`**, and never push `refs/original/*` or
  the bundle described below. They hold the old history.
- Local `master` and the other local branches are rewritten. Local tag `v0.2.0`
  is moved to the rewritten copy of the same commit (`277340d`).
- A scan of the history of local `master` and `v0.2.0` against the private word
  list found nothing.

## Task 1: finish and publish the cleanup (the owner asked for this)

The owner approved cleaning the current files and the history, including the
force push.

Done:
- History rewritten; tag moved locally.
- New `scripts/privacy-scan.py` and `scripts/privacy-allow.txt`, called at the
  end of `scripts/check.sh`. It also reads a word list kept outside the repo at
  `~/.config/tinyverse/private-words.txt`. **Never copy that list, or anything
  in it, into the repo, a commit message or a push.**
- New `docs/COMMIT_MAP.md` (old to current commit ids, replacing
  `COMMIT_MAP_2026-12-15.md`), and cited commit ids updated in the docs.
- Passed on the new tree: `scripts/check.sh` (1,203 Rust tests and the scan),
  Unity EditMode (1,167), the Kotlin `NetworkChoiceTest` (19).

Left:
1. **PlayMode: done.** The rerun passed (713 passed, 21 skipped, 0 failed).
   The one failure in the first run,
   `CircleBot_AppearsAndMovesSmoothlyAlongTheCircle`, was a timing flake on a
   loaded machine. Nothing blocks the commit and push; start at step 2.
2. **Commit** the working-tree changes, staging files by name: the modified
   docs, `README.md`,
   `server/crates/tv-server/tests/fixtures/repairs/README.md`,
   `scripts/check.sh`, the two new `scripts/privacy-*` files,
   `docs/COMMIT_MAP.md`, the already staged deletion of the old map, and this
   file. Stage before running the scan: it only reads tracked files.
3. **Force-push master and the tag together**, with leases on the old values:

   ```sh
   git push --atomic \
     --force-with-lease=refs/heads/master:5745285a03d90d9defea909b67f09297a910b345 \
     --force-with-lease=refs/tags/v0.2.0:3c2a23e252a24d3ebb76daef4b4fd1b4d5e61440 \
     origin master refs/tags/v0.2.0
   ```

   At last check GitHub had only these two refs, no forks and no pull requests.
4. **Verify from a fresh clone** of GitHub (in `tmp/`): for each word in the
   private list, `git log --all -i -S <word>` and `git log --all -i -F
   --grep=<word>` should find nothing.
5. **Then remove the local copies of the old history:** the
   `refs/original/*` refs, `tmp/pre-scrub.bundle` (the only backup, so keep it
   until step 4 passes), then
   `git reflog expire --expire=now --all && git gc --prune=now`.
6. **Tell the owner** that GitHub may serve the old commits by exact id until
   its own cleanup runs; only GitHub Support can purge them sooner. Any other
   clone must be re-cloned. Commit author name and email were not changed by
   the rewrite and are public in the history, in case they care about that.

## Task 2: remaining project work (after Task 1)

Details and evidence are in the TODO files named.

- **Release APKs** (`docs/ANDROID_RELEASE_SIGNING.md`). The owner builds these
  in their own terminal with the keystore variables exported; without them the
  scripts silently produce debug-signed APKs. Do not create the keystore or
  handle its passwords. Installing release builds over the debug ones requires
  uninstalling first, which deletes app data.
- **Phone server app, AS6** (`docs/TODO_ANDROID_SERVER.md`): a second device
  joining through the phone's hotspot; import, export and QR-scan pickers with
  the owner tapping; the Linux → phone → Linux world move. The unplugged
  30-minute and screen-off tests are done.
- **Phone Wi-Fi rules, WF** (`docs/TODO_ANDROID_WIFI.md`): the case of a Wi-Fi
  network with no internet is untested for lack of such a network.
- **Internet hosting** (`docs/TODO_INTERNET.md`): IN7 needs the owner to read
  `docs/HOSTING_INTERNET.md`. Section 5 of that guide is stale: the leave
  dialog's button is now **Keep running**, not Cancel.
- Re-read the unchecked boxes in the three TODO files; they are authoritative.

## How the owner likes to work

- Work lands on `master`; no pull requests. Ask before merging a branch. Push
  only when asked (Task 1's force push is already approved).
- No `Co-Authored-By` trailer in commits (a hook rejects it). Leave `.serena/`
  and `AGENTS.md` untracked. No `--no-verify`.
- Run `scripts/check.sh` before merging. Don't run Unity suites alongside it in
  the same checkout. Use the repo's `tmp/` for temporary files.
- **The repo is public.** No real network names, IP or MAC addresses, host
  names, device serials, home paths, carrier details, passwords, tokens or
  invite links in files, tests, commit messages or screenshots. Use
  placeholders in test notes; pixelate screenshots. Scan before every push.
- **Never change this PC's network configuration**, and never connect it to the
  phone's hotspot: it would lose its only internet connection.
- The test phone is not needed for Task 1. Ask before using it. When using it,
  screenshot only Tinyverse's own windows, never enter a PIN or accept legal
  terms, and restore any setting you change.
- Ask before installing anything from the network. Stop only processes you
  started; other sessions run on this machine.
