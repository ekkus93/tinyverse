# Tinyverse Android Release Fixes TODO

The [release fixes specification](SPEC_ANDROID_RELEASE_FIXES.md) turns the
December 13, 2026 audit at `e2373d2` into implementation and acceptance work.
The [previous follow-up TODO](TODO_ANDROID_REVIEW_FOLLOWUP.md) holds the
historical 0.2.0 evidence. Record commit, checks and results before closing
each item.

## Work order

Start with AF1 and AF4. Coordinate AF1 and AF3 in the Android packager, and
AF4 and AF6 where Build uses the shared request path. AF2, AF5 and AF7 cover
separate runtime paths. Once AF1–AF7 are integrated, build the AF8 candidate.
Use that signed APK for AF9 and AF10 and attach their results to AF8 before
closing it. Use a separate Unity worktree and arrange the shared A54 with
the host.

## AF1 — Isolate Android package staging (R1, P2)

- [x] **AF1 Publish the verified bytes from each build.**
  - Owns `scripts/package-android.sh` staging, verification, publication and
    cleanup, plus focused shell coverage.
  - [x] Use a unique staging directory for each invocation on the output
    filesystem. Verify and atomically publish that invocation's APK.
  - [x] Test concurrent same-version release and debug builds with stand-in
    tooling. Check path isolation, filenames and hashes of both outputs.
  - [x] Cover development naming, verification failure and build failure
    with an earlier release APK present. Check invocation-local cleanup.
  - Done when each successful build publishes only its own verified APK.
  - Done (December 13, 2026, `1cc9d09`, merged in `af-fixes`).
    - Each run stages in its own `mktemp -d` directory inside `dist/`, keeps
      the APK and the apksigner output there, verifies, names the file from
      the verified signer, renames it into place and re-checks its SHA-256.
      EXIT, INT and TERM traps remove only that run's directory. Test-only
      overrides: `TINYVERSE_ANDROID_PLAYER_DIR` and `TINYVERSE_DIST_DIR`.
    - `scripts/test-package-android.sh` (stand-in Editor, apksigner and aapt):
      40 of 40 checks, including a release and a debug build held at a barrier
      so they overlap, both outputs matching the bytes each verified, and
      four failure kinds leaving an earlier release APK byte-identical.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF2 — Invalidate worn-state memory on a ban (R2, P3)

- [x] **AF2 Honor the ban exception for an absent wearer.**
  - Owns the `tv-world` departure and admin rules, the relevant server
    ban wiring, and worn-state regressions.
  - [x] Invalidate remembered worn entries when a ban takes effect while
    the user is away.
  - [x] Test wear, leave, ban, unban and return before expiry. Check empty
    worn state, saved inventory and fit, and the worn script callbacks.
  - [x] Recheck ordinary quick return, kick and live ban. Add coverage that
    a missing or deleted item is skipped on a quick return.
  - Done when an authorized return after unban starts with the items unworn.
  - Done (December 13, 2026, `44f4386`, merged in `af-fixes`).
    - `World::commit` (`tv-world/src/world/draft.rs`) drops the departure
      memory of any user in a `UserBanned` event. Every ban goes through
      `commit`, from `World::apply` and from the server's preview path. No
      public type changed.
    - New tests: `a_ban_while_away_clears_what_the_user_wore_and_keeps_the_fit`,
      `an_item_deleted_meanwhile_is_skipped_on_a_quick_return` (wearing.rs),
      `a_ban_while_away_stops_the_worn_script_coming_back` (worn_scripts.rs),
      and the wire-level `a_ban_while_away_means_nothing_is_worn_on_the_return_after_an_unban`
      (tv-server). Quick rejoin, kick and live ban keep their existing tests.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF3 — Surface Android Editor diagnostics (R3, P3)

- [x] **AF3 Report Bee IPC failures with sparse Editor logs.**
  - Owns `scripts/package-android.sh` failure reporting and its shell checks.
  - [x] Make the summary filter optional and always run the failure check
    and log-path reporting when the Editor fails.
  - [x] Test Bee-only failure, ordinary failure, sparse successful output,
    and default and spaced `TMPDIR` paths.
  - Done when a socket-path failure prints the explanation and log location.
  - Done (December 13, 2026, `1cc9d09`, with AF1). The summary grep can match
    nothing; a failed Editor exits with its own status and prints the log
    path, and a Bee socket error adds the TMPDIR explanation and a shorter
    repo-local retry. Covered by the same 40-check script: Bee-only failure
    with zero summary lines, ordinary failure, sparse success, default and
    spaced TMPDIR.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF4 — Preserve Undo for newer accepted edits (R4, P2)

- [x] **AF4 Settle Build refusals against the originating request.**
  - Owns `Bootstrap/BuildGlue.cs`, Build's optimistic state and Undo/Redo
    bookkeeping, and the overlapping-edit session tests.
  - [x] Reproduce two outstanding Mesh edits with the older one refused
    and the newer one accepted. Assert Undo sends the original committed
    value and Redo restores the accepted one.
  - [x] Associate settlements with the correct edit and keep newer
    optimistic state and history. Check the panel and world echoes.
  - [x] Recheck rapid clear-and-Undo, the newest-refused case, and normal
    Undo/Redo on the same object.
  - Done when an older refusal cannot remove a newer accepted edit's Undo.
  - Done (December 13, 2026, `4cf6654`, merged in `af-fixes`).
    - Each update gets a ticket (`Build/BuildEdits.cs`) tied to its undo step
      (`UndoHistory.AttachTicket`). `BuildGlue` reports success or refusal by
      ticket (`NotifyUpdateAccepted`, `NotifyUpdateRefused`). A refusal
      removes only its own step and rebases the next newer step's `Before` to
      the committed state; a refused undo or redo puts its step back; a
      refused newest edit shows the next older outstanding one, or the
      server's state.
    - `OverlappingEditSessionTests` (6, fake server). Four failed on the old
      code: older refused before and after the newer echo, newest refused,
      refused undo. `AnUndoBeforeTheClearingEchoStillPutsTheMeshBack` passes.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF5 — Honor the delayed agent join deadline (R5, P3)

- [x] **AF5 Make agent join and leave notices independent of tick order.**
  - Owns `Bootstrap/JoinNotices.cs`, its session dispatch, and notice tests.
  - [x] Check the pending join deadline on leave and emit an expired join
    exactly once before applying the 30-second leave policy.
  - [x] Exercise just before, at and after three seconds in both tick
    orders, including a quick return and a leave that expires.
  - Done when late agent departures are announced and genuinely short visits are quiet.
  - Done (December 13, 2026, `74305af`, merged in `af-fixes`). `JoinNotices.Left`
    compares the leave time with the stored deadline: before it, silent; at
    or after it, the join line once, then the 30-second leave policy.
    `WorldSession.OnAvatarLeft` shows the join before any leave line. Six new
    `JoinNoticesTests` cover just before, at and after 3 s with and without a
    tick, an agent with no user id, a quick return and an expired leave.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF6 — Keep late upload replies with their request (R6, P3)

- [x] **AF6 Preserve timed-out upload ownership under other traffic.**
  - Owns `Bootstrap/SessionSupport.cs`, `UploadGlue.cs`, session error
    routing, relevant Net request lifetime handling, and upload tests.
  - [x] Keep timed-out ownership until the link retires the request or
    closes. Bound pending state and reclaim it after settlement.
  - [x] Time out an upload, settle at least 256 unrelated requests, start a
    retry and send the old Error. Check toast, controls, status and cache.
  - [x] Verify unrelated errors still appear, ordinary paths remain covered,
    and a dropped link frees its reply state.
  - Done when the old reply cannot reach the HUD or alter the retry.
  - Done (December 13, 2026, `4cf6654`, with AF4). `SessionRequests` records a
    seq only when its request timed out or was cancelled, so answered
    requests cannot displace it. The entry goes when its reply arrives (an
    Error in `OnError`, any other reply through `MessageReceived`) or the
    link ends; at most 1,024 are kept. New tests in `UploadTimeoutAndDropTests`:
    270 unrelated uploads, a retry and the old Error (no toast, the retry
    busy until its own Ack); a late Ack ending the claim; ordinary paths
    leaving nothing. The link-drop and earlier late-reply tests pass.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF7 — Suppress taps from overlapping fingers (R7, P3)

- [x] **AF7 Respect contact overlap within one input update.**
  - Owns `World/TouchInput.cs` and touchscreen tap regression coverage.
  - [x] Simulate both finger-slot orders for a two-finger overlap ending
    with one lift in the same update. Assert no world click.
  - [x] Resolve overlap before dispatching a tap. Cover ordinary fast taps,
    separable contacts, drags, cancellation, and existing UI/build ownership.
  - [x] Verify the counter with a real two-finger gesture and a deliberate
    single tap during the AF8 walkthrough.
  - Done when overlap suppresses the world action and deliberate taps still work.
  - Code done (December 13, 2026, `74305af`, merged in `af-fixes`). A54
    check done December 14, 2026 on the signed candidate (APK
    `a10aa041…af87`, with A7 too): the host's two-finger overlap on
    `touch-test` left its count unchanged, and one deliberate tap advanced
    it once ([ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md)).
    - `InputSystemTouchInput` watches `InputState.onChange` and logs contact
      starts and lifts in arrival order (cleared each poll, at most 256). A
      contact another one overlapped in that order is not a tap
      (`TapDetector.Invalidate`). Lifts are judged first, in arrival order,
      so a later landing in the same update is not taken as an overlap.
    - Seven new `TouchscreenTapTests`. Four failed on the old code: the
      overlap in both finger orders (1,2 and 2,1), two overlapping quick
      contacts, and a separate contact after a quick tap in one update.
      The Input System assigns slots in landing order, so "both slot orders"
      is tested as both finger orders.
    - Integrated on `af-fixes` (December 13, 2026) with AF1–AF7: `check.sh` passed (Rust 1,063 passed, 0 failed, 4 ignored; generated C# current); EditMode 1,084 of 1,084; PlayMode 672 passed, 0 failed, 21 opt-in skips (both suites with `-buildTarget Linux64`).

## AF8 — Verify an integrated signed release candidate (E1)

- [x] **AF8 Record a clean gate and signed candidate provenance.**
  - Owns integration, release verification and the dated evidence links.
  - [x] Build the server and run `scripts/check.sh`, `scripts/unity.sh test-edit`
    and `scripts/unity.sh test-play` on the candidate commit. Build the Linux
    package from that commit and run `tv-cli smoke` with its extracted
    server and CLI. Record counts, skips, warnings and the Linux package's
    revision and SHA-256.
  - [x] Build the signed APK and compare its verified signer fingerprint
    with the expected release certificate. Record commit, APK SHA-256, app
    ID, version name/code and signer. Use the commit to identify the build.
  - [x] With the host's A54 available, install the recorded APK. Repeat the
    affected Undo, touch, Fly layout, upload reset and Mobile SSAO checks.
    Record device OS, LAN connection, logcat and affected Linux observations.
  - [x] Attach AF9 and AF10 evidence and link the dated candidate results
    from `TODO_ANDROID.md` and `TODO_ANDROID_REVIEW_FOLLOWUP.md`.
  - Done when the integrated gate, signed artifact and affected device
    checks refer to the same candidate.
  - Done December 14, 2026, after the audit fixes A1–A7: the gate on
    `4bf2a7c` is recorded under AF8 in [TODO_ANDROID_RELEASE_AUDIT_FIXES.md](TODO_ANDROID_RELEASE_AUDIT_FIXES.md#af8af10--verify-and-record-the-repaired-release-candidate); the signed APK from `0c68158`
    (`4bf2a7c` plus docs), `a10aa041…af87`, signer `a9f4145a…ff8a` (a new
    release key, see the [signing guide](ANDROID_RELEASE_SIGNING.md#key-history)),
    and the A54 checks are in [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md).

## AF9 — Verify timed Android reconnect recovery (E2)

- [x] **AF9 Demonstrate the automatic fallback on the signed APK.**
  - Owns the A54 reconnect evidence for the AF8 candidate.
  - [x] Use a scratch LAN world to capture pause, resume, exhaustion, Wi-Fi
    restoration and the fallback. Verify exactly one automatic same-user
    rejoin when the connection is ready for the attempt.
  - [x] Record an expired-window manual Recent worlds join separately.
  - Done when the record identifies the APK and distinguishes the two paths.
  - Done December 14, 2026 on APK `a10aa041…af87`: one automatic same-user
    rejoin (Run C) and a separate manual Recent worlds join after the
    window expired (Run A); see [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md).

## AF10 — Verify scripted touch with a real finger (E3)

- [x] **AF10 Record the counter interaction on the signed APK.**
  - Owns the scripted `town` fixture and the A54/Linux result.
  - [x] Set up `touch-test` per [ANDROID_CHECKLIST.md](ANDROID_CHECKLIST.md)
    and record its ID and starting count.
  - [x] Tap it once with a physical finger on the A54, then click it once
    on Linux. Verify each action increments the count and produces exactly
    one chat line, visible to both clients. Record the APK hash and result.
  - Done when both actions have direct two-client evidence on the candidate.
  - Done December 14, 2026 on APK `a10aa041…af87`: `touch-test` (object
    485) went 0 → 1 on the host's finger tap and 1 → 2 on a Linux click,
    each with one script chat line on both clients; see [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md).
