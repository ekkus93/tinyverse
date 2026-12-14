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

- [ ] **A1 Restore the preceding committed Mesh value.**
  - Owns `client/Assets/Tinyverse/Build/` Undo and optimistic edits,
    `Bootstrap/BuildGlue.cs`, and `OverlappingEditSessionTests.cs`.
  - [ ] Add the fake-server regression for `original → blue → Undo pending
    → green accepted` with Undo refused. Check the inspector and world echo.
  - [ ] Preserve pending settlement across Redo clearing. Verify the next
    Undo sends `blue`, and Redo sends `green`. Exercise refusal before
    and after the newer echo.
  - [ ] Run the existing rapid clear-and-Undo and overlapping edit tests.
  - Done when the newer edit remains undoable and redoable with the correct values.

## A2 and A6 — Unify ban-driven worn-memory cleanup

- [ ] **A2 Clear remembered wear for an absent user banned through the CLI.**
  - Owns the relevant `tv-server` moderation and join paths, `tv-world`
    departure handling, related `tv-store` ban persistence if needed,
    and their regression tests. Coordinate A6 in the same change.
  - [ ] Apply invalidation for in-world and CLI bans, including a CLI ban
    and unban while the same scratch server stays running.
  - [ ] Verify empty worn state on the next authorized quick return,
    preserved inventory and fit, and no additional `on_wear` callback.
    Recheck ordinary return, kick, live ban and removed-item handling.
  - Done when both moderation routes enforce the same worn-state rule.
- [ ] **A6 Preserve the valid remembered position and yaw.**
  - Owns the worn-memory part of the same `tv-world` departure change
    and position assertions in the world and server regressions.
  - [ ] Exercise the two ban routes from a non-spawn location and verify
    the authorized quick return uses the remembered place and yaw.
  - [ ] Check the ordinary return and expiry controls and retain existing
    seat and invalid-position coverage.
  - Done when wear is invalidated and quick-return placement still follows
    the existing world contract.

## A3 and A4 — Make APK publication and failure reporting reliable

- [ ] **A3 Report the verified APK from each concurrent invocation.**
  - Owns publication, metadata and cleanup in `scripts/package-android.sh`
    and the related cases in `scripts/test-package-android.sh`.
  - [ ] Bind the report to the verified staged bytes and order publication
    for invocations targeting the same destination.
  - [ ] Overlap two same-version release builds with distinct data. Check
    both exit statuses, both artifact reports and the final file's hash.
  - [ ] Recheck separate release/debug builds, development naming, failed
    verification, failed builds and invocation-local cleanup.
  - Done when each success reports its own artifact and the shared file
    contains the last successful publication.
- [ ] **A4 Preserve Editor failure output with verbose logs.**
  - Owns the summary and failure branch in the same wrapper and shell suite.
  - [ ] Bound summary output without interrupting success or failure handling.
  - [ ] Verify a verbose Bee failure preserves status 4, the log path and
    the short-`TMPDIR` hint. Recheck verbose success, ordinary failure,
    sparse logs, missing APK, and default and spaced `TMPDIR` paths.
  - Done when the optional summary cannot change the package result.

## A5 — Keep timed-out upload replies attributable at capacity

- [ ] **A5 Preserve reply ownership until reply or link retirement.**
  - Owns `Bootstrap/SessionSupport.cs`, `UploadGlue.cs`, session error
    routing, relevant `Net/` request lifetime code, and upload tests.
  - [ ] Bound unresolved request state without evicting a claim on a
    reply that can still arrive. Keep timeout and cancel controls responsive.
  - [ ] Exercise the old 1,024-unanswered-request eviction boundary.
    If capacity is full, settle a newer request to make room for a retry.
    Deliver the oldest late Error during that retry and check toast,
    panel status and cache. Confirm the retry settles on its own reply.
  - [ ] Verify cleanup on a late Ack and link loss, a fresh link, and
    existing ordinary-completion and unrelated-error behavior.
  - Done when capacity pressure can neither surface the stale reply on the
    HUD nor alter the retry.

## A7 — Suppress world taps from buffered drags

- [ ] **A7 Honor the 10-dp tap limit across all movement samples.**
  - Owns `World/TouchInput.cs` and `TouchscreenTapTests.cs`.
  - [ ] Add the one-update out-and-back drag regression and verify no
    world click. Use an excursion beyond 10 dp and an end at the start.
  - [ ] Retain cross-update drag handling, quick taps, separable contacts,
    overlap in both finger orders, cancellation and UI/Build ownership.
  - Done when the tap decision honors the intermediate excursion.

## AF8–AF10 — Verify and record the repaired release candidate

- [ ] **AF8 Produce the integrated candidate and verify it on the A54.**
  - Owns the integrated gate, package provenance and release evidence.
  - [ ] From one clean commit, build the server and run `scripts/check.sh`,
    `scripts/unity.sh test-edit`, `scripts/unity.sh test-play` and
    `scripts/test-package-android.sh`. Record counts, skips and warnings.
  - [ ] Run `scripts/package-linux.sh` and `tv-cli smoke` with the extracted
    server and CLI. Record the archive revision and SHA-256.
  - [ ] Build the signed APK using the
    [signing guide](ANDROID_RELEASE_SIGNING.md). Verify the expected signer
    fingerprint and record commit, APK SHA-256, app ID and version name/code.
  - [ ] Install that APK on the A54 and repeat Undo, touch, Fly layout,
    upload reset and Mobile SSAO checks. Record device OS, LAN and logcat.
  - [ ] Attach AF9 and AF10 evidence and link the dated result from the
    previous release-fixes TODO, `TODO_ANDROID.md` and
    `TODO_ANDROID_REVIEW_FOLLOWUP.md`.
  - Done when the automated gate, signed APK and device evidence identify
    the same candidate.
- [ ] **AF9 Capture timed reconnect recovery on the signed APK.**
  - Owns the A54 fallback evidence for AF8.
  - [ ] Record pause, resume, exhaustion, Wi-Fi restoration and readiness,
    followed by one automatic rejoin with the same world user ID.
  - [ ] Record the expired-window manual Recent worlds join separately.
  - Done when both runs identify the signed candidate and distinguish the two paths.
- [ ] **AF10 Capture one physical tap and one Linux click on the same counter.**
  - Owns the scripted `town` fixture and the paired device evidence.
  - [ ] Set up `touch-test` using the [device checklist](ANDROID_CHECKLIST.md).
    Record the fixture ID and starting count. Check that two-finger
    overlap leaves the count unchanged.
  - [ ] Tap once with a physical finger on the A54, then click once on
    Linux. Record one increment and one script chat line per action,
    visible on both clients, together with the APK hash.
  - Done when both clients have direct counter and chat evidence for
    each input on the candidate.
