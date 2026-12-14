# Tinyverse Android Release Audit Fixes TODO

See the [audit fixes specification](SPEC_ANDROID_RELEASE_AUDIT_FIXES.md)
for expected behavior. A1–A7 refer to the December 14, 2026 audit of
`b3fe20a`. AF8–AF10 retain their IDs from the
[previous release-fixes TODO](TODO_ANDROID_RELEASE_FIXES.md).
Record the commit, commands and observed results before checking an item.

## Work order

Start with A1 (P2). Handle A2 and A6 together in the server and A3 and A4
together in the packager. Coordinate A1 and A5 at the shared request
boundary. A7 owns input and its tests. Integrate all seven findings,
then build the AF8 candidate. Use that signed APK for AF9 and AF10
before closing AF8. Use separate Unity worktrees and arrange the shared
Galaxy A54 with the host.

## A1 — Reconcile a refused Undo across a new accepted edit

- [x] **A1 Restore the preceding committed Mesh value.**
  - Owns `client/Assets/Tinyverse/Build/` Undo and optimistic edits,
    `Bootstrap/BuildGlue.cs`, and `OverlappingEditSessionTests.cs`.
  - [x] Add the fake-server regression for `original → blue → Undo pending
    → green accepted` with Undo refused. Check the inspector and world echo.
  - [x] Preserve pending settlement across Redo clearing. Verify the next
    Undo sends `blue`, and Redo sends `green`. Exercise refusal before
    and after the newer echo.
  - [x] Run the existing rapid clear-and-Undo and overlapping edit tests.
  - Done when the newer edit remains undoable and redoable with the correct values.
  - Done (December 14, 2026, `f7d60fc`, merged in `audit-fixes`).
    - `UndoHistory.ClearRedo` (from `Record` and `InvalidateRedo`) keeps a
      redo step whose Undo is unanswered in a hidden `orphans` list, with the
      newer step that cleared it as its anchor. `FindTicket`, `Remap` and
      `Clear` cover orphans; an accepted Undo drops the orphan. A refused one
      goes back on the undo stack below its anchor (`RestoreOrphan`), and the
      newer Modify step's `Before` becomes the edit's value (`blue`). The
      newer optimistic edit stays shown: a refusal that is not the newest
      outstanding one only settles history (`BuildEdits.Settle`).
    - Four new `OverlappingEditSessionTests`: the refusal before and after
      `green`'s echo, an accepted Undo, and both the Undo and `green`
      refused. Three failed on the old code. Each checks the panel, the
      object, the history and the requests sent; the next Undo sends `blue`
      and Redo `green`. The earlier six and the rapid clear-and-Undo pass.
    - Handled in code but not tested directly: an anchor that has itself
      moved to the redo stack, and batched steps.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).

## A2 and A6 — Unify ban-driven worn-memory cleanup

- [x] **A2 Clear remembered wear for an absent user banned through the CLI.**
  - Owns the relevant `tv-server` moderation and join paths, `tv-world`
    departure handling, related `tv-store` ban persistence if needed,
    and their regression tests. Coordinate A6 in the same change.
  - [x] Apply invalidation for in-world and CLI bans, including a CLI ban
    and unban while the same scratch server stays running.
  - [x] Verify empty worn state on the next authorized quick return,
    preserved inventory and fit, and no additional `on_wear` callback.
    Recheck ordinary return, kick, live ban and removed-item handling.
  - Done when both moderation routes enforce the same worn-state rule.
  - Done (December 14, 2026, `63077af` and `2f0a019`, merged in `audit-fixes`).
    - The CLI writes SQLite directly, so the store now records each ban's
      time: migration V14 adds `users.last_banned_ms`, set by `Store::ban`
      (both routes) and kept after an unban. `admit` passes it to
      `Hub::join`, which calls the new `World::forget_worn_since` before
      `World::join`: a user who left at or before the last ban comes back
      wearing nothing. No frozen type or proto change.
    - `a_cli_ban_and_unban_while_away_means_nothing_is_worn_on_the_return`
      (tv-server) runs the real `tinyverse-server user ban` and `unban` on
      the world directory while the server runs; it fails with the
      `Hub::join` call removed. The Admin-route test checks place and yaw
      too; `an_ordinary_quick_return_restores_the_place_and_runs_on_wear` is
      the control. tv-world adds `a_ban_before_the_departure_does_not_clear_what_was_worn`.
    - Migration tests: the three older ones now check each old `users` row
      survives with V14's column appended (`2f0a019`), not skip the table.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).
- [x] **A6 Preserve the valid remembered position and yaw.**
  - Owns the worn-memory part of the same `tv-world` departure change
    and position assertions in the world and server regressions.
  - [x] Exercise the two ban routes from a non-spawn location and verify
    the authorized quick return uses the remembered place and yaw.
  - [x] Check the ordinary return and expiry controls and retain existing
    seat and invalid-position coverage.
  - Done when wear is invalidated and quick-return placement still follows
    the existing world contract.
  - Done (December 14, 2026, `63077af`, with A2). A committed `UserBanned`
    calls `World::forget_worn`, which clears only the departure's worn items
    and keeps its place (the entry goes only if it had no place). Join's
    seat, blocked-position and spawn rules are unchanged.
    `a_ban_while_away_keeps_the_place_and_yaw_but_not_the_worn_items` covers
    both routes from (7, 0, −6) at yaw 135 and failed with the whole-entry
    removal restored; `an_ordinary_quick_return_restores_place_yaw_and_items_and_expiry_forgets_them`
    is the control.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).

## A3 and A4 — Make APK publication and failure reporting reliable

- [x] **A3 Report the verified APK from each concurrent invocation.**
  - Owns publication, metadata and cleanup in `scripts/package-android.sh`
    and the related cases in `scripts/test-package-android.sh`.
  - [x] Bind the report to the verified staged bytes and order publication
    for invocations targeting the same destination.
  - [x] Overlap two same-version release builds with distinct data. Check
    both exit statuses, both artifact reports and the final file's hash.
  - [x] Recheck separate release/debug builds, development naming, failed
    verification, failed builds and invocation-local cleanup.
  - Done when each success reports its own artifact and the shared file
    contains the last successful publication.
  - Done (December 14, 2026, `3f2f921` and `80d76e2`, merged in `audit-fixes`).
    - The aapt details, signer, size and SHA-256 are collected from the
      staged APK before publishing and printed from those values. Publishing
      holds `flock` on `dist/` for the rename and its integrity check and
      prints `published <path> at <time>`; the last publisher owns the name.
      `flock` (util-linux) is now required, with a clear error if missing.
    - `test-package-android.sh` (61 checks): two same-version release
      builds from different projects with distinct bytes and metadata,
      overlapped at a barrier; both succeed, each report matches its own
      APK, and the final file is the later publisher's. On the old script
      one of them failed. The earlier overlap, naming, failure and
      interruption checks pass.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).
- [x] **A4 Preserve Editor failure output with verbose logs.**
  - Owns the summary and failure branch in the same wrapper and shell suite.
  - [x] Bound summary output without interrupting success or failure handling.
  - [x] Verify a verbose Bee failure preserves status 4, the log path and
    the short-`TMPDIR` hint. Recheck verbose success, ordinary failure,
    sparse logs, missing APK, and default and spaced `TMPDIR` paths.
  - Done when the optional summary cannot change the package result.
  - Done (December 14, 2026, `3f2f921`, with A3). The summary is
    `{ grep … | sort -u | sed -n '1,40p'; } || true`: `sed` reads to the end,
    so nothing gets SIGPIPE, and the status is ignored. New checks with
    100,000 distinct matching lines: a Bee failure keeps status 4, the log
    path and the short-`TMPDIR` hint; an ordinary failure keeps status 3;
    success and a missing APK behave. On the old script these exited 141
    and lost the log path and hint.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).

## A5 — Keep timed-out upload replies attributable at capacity

- [x] **A5 Preserve reply ownership until reply or link retirement.**
  - Owns `Bootstrap/SessionSupport.cs`, `UploadGlue.cs`, session error
    routing, relevant `Net/` request lifetime code, and upload tests.
  - [x] Bound unresolved request state without evicting a claim on a
    reply that can still arrive. Keep timeout and cancel controls responsive.
  - [x] Exercise the old 1,024-unanswered-request eviction boundary.
    If capacity is full, settle a newer request to make room for a retry.
    Deliver the oldest late Error during that retry and check toast,
    panel status and cache. Confirm the retry settles on its own reply.
  - [x] Verify cleanup on a late Ack and link loss, a fresh link, and
    existing ordinary-completion and unrelated-error behavior.
  - Done when capacity pressure can neither surface the stale reply on the
    HUD nor alter the retry.
  - Done (December 14, 2026, `f7d60fc`, with A1). `SessionRequests` no longer
    evicts: `CanAdmit` allows a send only while claimed plus abandoned
    requests number fewer than `MaxUnresolved` (1,024), checked before the
    send in `Request`, `UploadGlue`, `AssetGlue` and `GuardedDeleteGlue`.
    A blocked upload shows a panel message and leaves the controls usable; a
    blocked asset fetch is retried with backoff (terminal after 4). Every
    claim is released in a `finally`; abandoned claims go on reply or link
    end. No Net change.
    - `UploadCapacitySessionTests` (3): attempts past the limit send nothing
      and leave the controls enabled; settling another request makes room
      for a retry, the oldest late Error then shows no toast, and the retry
      ends only on its own Ack; a dropped link clears every claim and a
      fresh link starts empty. The first two failed on the old code.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).

## A7 — Suppress world taps from buffered drags

- [x] **A7 Honor the 10-dp tap limit across all movement samples.**
  - Owns `World/TouchInput.cs` and `TouchscreenTapTests.cs`.
  - [x] Add the one-update out-and-back drag regression and verify no
    world click. Use an excursion beyond 10 dp and an end at the start.
  - [x] Retain cross-update drag handling, quick taps, separable contacts,
    overlap in both finger orders, cancellation and UI/Build ownership.
  - Done when the tap decision honors the intermediate excursion.
  - Done (December 14, 2026, `9fedd00`, merged in `audit-fixes`). The
    `InputState.onChange` handler records each live contact's greatest
    distance from its start on every state change; a lift carries it in its
    log entry, and `TapDetector.FingerExcursion` makes a contact beyond
    10 dp (the same dp scale) no tap before any click is dispatched.
    - New `TouchscreenTapTests`: Began, Moved 40 px out and Ended at the
      start in one update, with and without an earlier poll, and a drag
      followed by a separate quick tap (all three failed on the old code);
      a drag out and back across updates, a 6 px wobble that still taps,
      and a cancelled second contact.
    - Known limit: the Input System merges consecutive Moved events of one
      touch within an update before the device state changes, so a move
      out and a move back in the same update (then a lift) shows only the
      final position. Moved out then Ended at the start, as specified, is
      caught.
    - Integrated on `audit-fixes` (December 14, 2026): `check.sh` passed (Rust 1,068 passed, 0 failed, 4 ignored; generated C# current); `test-package-android.sh` 61 of 61; EditMode 1,084 of 1,084; PlayMode 685 passed, 0 failed, 21 opt-in skips (both suites on the Linux target).

## AF8–AF10 — Verify and record the repaired release candidate

- [x] **AF8 Produce the integrated candidate and verify it on the A54.**
  - Owns the integrated gate, package provenance and release evidence.
  - [x] From one clean commit, build the server and run `scripts/check.sh`,
    `scripts/unity.sh test-edit`, `scripts/unity.sh test-play` and
    `scripts/test-package-android.sh`. Record counts, skips and warnings.
  - [x] Run `scripts/package-linux.sh` and `tv-cli smoke` with the extracted
    server and CLI. Record the archive revision and SHA-256.
  - [x] Build the signed APK using the
    [signing guide](ANDROID_RELEASE_SIGNING.md). Verify the expected signer
    fingerprint and record commit, APK SHA-256, app ID and version name/code.
  - [x] Install that APK on the A54 and repeat Undo, touch, Fly layout,
    upload reset and Mobile SSAO checks. Record device OS, LAN and logcat.
  - [x] Attach AF9 and AF10 evidence and link the dated result from the
    previous release-fixes TODO, `TODO_ANDROID.md` and
    `TODO_ANDROID_REVIEW_FOLLOWUP.md`.
  - Done when the automated gate, signed APK and device evidence identify
    the same candidate.
  - Automated gate (December 14, 2026) on master `4bf2a7c`, clean tree:
    - `scripts/check.sh`: Rust 1,068 passed, 0 failed, 4 ignored, no
      warnings; generated C# current.
    - `scripts/test-package-android.sh`: 61 of 61.
    - `scripts/unity.sh test-edit`: 1,084 of 1,084. The first run, made
      while `check.sh` ran beside it, failed one test,
      `ParentDeath_RealServerShutsDownByItself`: its server could not bind
      the free port it was given ("Address already in use"), taken by a
      test server of the parallel run. Run on its own: 1,084 of 1,084.
    - `scripts/unity.sh test-play`: 685 passed, 0 failed, 21 opt-in skips
      (Linux64 target).
    - `scripts/package-linux.sh`: player built with 0 errors and 0
      warnings; `dist/tinyverse-linux-x86_64.tar.gz`, 81,071,260 bytes,
      SHA-256 `31eccc5fe084caa6e58fa9d79d0ce04b8978a1fe94e25d26bb91cc488f3ae879`;
      `REVISION`: `4bf2a7cc800c3ea7587d7b59af3fb1e3d30aaf88`, tree clean.
    - Extracted: its `bin/tinyverse-server` initialised a fresh `empty`
      world (schema migrated to version 14) and served it on `ws://` port
      7891; its `bin/tv-cli smoke --owner-token-file` passed 23 of 23, admin
      included; SIGINT saved the world and stopped the server.
  - Signed candidate and A54 checks (December 14, 2026), all in [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md):
    - APK from master `0c68158` (`4bf2a7c` plus this file only),
      `a10aa041c6ed1a7d420ae1577c97b6aae91c6fbe34ad7c85e2482b816f51af87`,
      `net.tinyverse.app` 0.2.0 (200), verified signer `CN=Tinyverse`
      `a9f4145ab3de06375cad48f528c05df420f87df47d0313d6de5c67e8e626ff8a`:
      the new release key, as the December 13 key's password was lost (see
      the [signing guide's key history](ANDROID_RELEASE_SIGNING.md#key-history)).
    - A54 (SM-A546E, Android 16) on the LAN over pinned `wss://` with a
      password: Undo (single and back-to-back edits, server echo each step),
      touch, Fly layout, upload refusal reset and retry, and Mobile SSAO
      pass; logcat has no crash, ANR or Unity exception.
    - Linked from [TODO_ANDROID_RELEASE_FIXES.md](TODO_ANDROID_RELEASE_FIXES.md),
      [TODO_ANDROID.md](TODO_ANDROID.md) and
      [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md).
    - Chat-box findings from the walkthrough go to branch `chat-box-fixes`;
      that makes a new candidate, on which the affected checks are repeated.
- [x] **AF9 Capture timed reconnect recovery on the signed APK.**
  - Owns the A54 fallback evidence for AF8.
  - [x] Record pause, resume, exhaustion, Wi-Fi restoration and readiness,
    followed by one automatic rejoin with the same world user ID.
  - [x] Record the expired-window manual Recent worlds join separately.
  - Done when both runs identify the signed candidate and distinguish the two paths.
  - Done (December 14, 2026, APK `a10aa041…af87`; [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md)). Run C: pause while
    reconnecting, give-up in the background, Wi-Fi back, resume, then one
    `[App] rejoining` and the same user `978be392…` in the world 1.3 s
    after the resume. Run A: the window expired, the Connect screen stayed
    after Wi-Fi returned, and a Recent worlds double-tap joined as the same
    user.
- [x] **AF10 Capture one physical tap and one Linux click on the same counter.**
  - Owns the scripted `town` fixture and the paired device evidence.
  - [x] Set up `touch-test` using the [device checklist](ANDROID_CHECKLIST.md).
    Record the fixture ID and starting count. Check that two-finger
    overlap leaves the count unchanged.
  - [x] Tap once with a physical finger on the A54, then click once on
    Linux. Record one increment and one script chat line per action,
    visible on both clients, together with the APK hash.
  - Done when both clients have direct counter and chat evidence for
    each input on the candidate.
  - Done (December 14, 2026, APK `a10aa041…af87`; [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md)). `touch-test` is
    object 485, from 0. The host's two-finger overlap left it at 0; one
    finger tap made it 1 and one Linux click 2, each with one script chat
    line on both clients. At the checklist's position the disc was hidden
    behind the phone's own avatar, so it was moved into view first.

## C1 — Fix the phone chat box found in the December 14 walkthrough

Found on the A54 during AF8 ([record](ANDROID_RELEASE_CANDIDATE_2026-12-14.md#findings)).
The fix makes a new candidate, so the gate and the affected A54 checks are
repeated on it.

- [x] **C1 Fix the chat box on phones and verify the new candidate.**
  - Owns `UI/Hud/ChatPanel.cs`, `UI/Core/Icon.cs`, `UI/Core/UIRoot.cs`,
    `Hud.uss` and their tests.
  - [x] Collapsed, show the whole newest message: its text wraps under the
    time, badge and name, and the log is as tall as that line, at most
    110 px (about four lines).
  - [x] Keep the log, its scrollbar included, clear of the collapse button.
  - [x] Show ▲ ("Show more chat") while collapsed and ▼ ("Show less chat")
    while expanded, as the host asked; the zoom rail keeps + and −.
  - [x] Android Back with the chat keyboard up only closes the chat input:
    an open input takes the press even after its field lost focus, and on
    a touchscreen an Escape within 0.35 s of a text field losing focus is
    ignored. A second Back opens the menu as before.
  - [x] Run the gate on the merged commit.
  - [x] Build the signed APK from it and verify its signer.
  - [x] On the A54, check the chat box collapsed and expanded with a long
    object message, Back with the keyboard up, and repeat touch, Undo and
    upload. Record the result in the candidate record.
  - Done when the signed APK with the fix passes those checks on the A54.
  - Not reproduced, so not changed: the host once got the soft keyboard
    with no chat box above it. Nothing in the chat log focuses a text
    field; if it happens again, take logcat at once.
  - Code (December 14, 2026, `6248bab`, merged as `952d567`). New PlayMode
    tests: `PhoneLayoutTests.TheCollapseButtonShowsTrianglesNotPlusAndMinus`,
    `NoChatTextRunsUnderTheCollapseButton` and
    `ACollapsedChatBoxShowsTheWholeNewestLongMessageOnAnA54` (at the A54's
    400 dpi and 374 dp chat width), and
    `UIRootTests.BackWithTheChatKeyboardUpDoesNotOpenTheMenu`.
  - Gate (December 14, 2026) on master `952d567`, clean tree, steps run one
    after another:
    - `scripts/check.sh`: Rust 1,068 passed, 0 failed, 4 ignored, no
      warnings; generated C# current.
    - `scripts/test-package-android.sh`: 61 of 61.
    - `scripts/unity.sh test-edit`: 1,084 of 1,084.
    - `scripts/unity.sh test-play`: 689 passed, 0 failed, 21 opt-in skips
      (Linux64 target); the four new tests account for the rise from 685.
    - `scripts/package-linux.sh`: 0 errors, 0 warnings;
      `dist/tinyverse-linux-x86_64.tar.gz`, 81,069,047 bytes, SHA-256
      `8b581bb58e930cda030617e0f1d435a5092d9e8e46f7aa5dd1086d53d0743d57`;
      `REVISION` `952d5676c8a6910e725d7f0917fb98332ade5352`, tree clean.
    - Extracted: its server ran a fresh `empty` world on `ws://` port 7895
      and its `tv-cli smoke --owner-token-file` passed 23 of 23; SIGINT
      saved the world and stopped it.
  - Candidate (December 14, 2026): the host built the signed APK from master
    `2a1c661` (`952d567` plus docs), SHA-256 `00f950c6…`, signed by the
    December 14 release key. On the A54 it passed every check above; see
    [the record](ANDROID_RELEASE_CANDIDATE_2026-12-14.md#c1-candidate-recheck).
