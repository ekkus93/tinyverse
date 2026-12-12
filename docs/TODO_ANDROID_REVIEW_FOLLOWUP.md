# Tinyverse Android Review Follow-up TODO

Work from the December 12, 2026 audit of `dea95c2`. See the
[follow-up specification](SPEC_ANDROID_REVIEW_FOLLOWUP.md) for acceptance
criteria and the [previous review TODO](TODO_ANDROID_REVIEW.md) for prior
results. Record the revision and the result before checking off a task.

## Work order

AR1, AR2 and AR4 cover separate runtime paths. Coordinate their Bootstrap
changes before integration. AR3 enables Unity runs in deeper worktrees. AR5
prepares the scripted fixture. Rehearse AR6 and AR7 as hardware is available,
then collect release acceptance on the AR8 candidate. If device checks uncover
a runtime issue, fix it and repeat the affected checks with the rebuilt,
recorded APK. Schedule the shared Galaxy A54 with the host.

## AR1 — Keep late upload replies quiet

- [x] **AR1 Fix reply routing after an upload timeout** (F1, D6)
  - Owns `Bootstrap/UploadGlue.cs`, the matching session error/request
    routing, `Net` if needed, and focused upload tests.
  - [x] Extend `UploadTimeoutAndDropTests` to send a delayed Error for a
    timed-out upload while a retry is pending. Assert one panel outcome per
    request, no delayed toast, and that only the retry's Ack updates its cache.
  - [x] Retain enough connection-scoped reply ownership to settle late
    responses quietly. Reclaim tracking state and keep unrelated errors visible.
  - [x] Run the in-time refusal, late Ack, connection drop, image and mesh
    cache, and picker cleanup regressions. Record the focused results.
  - Done when an old response cannot change a retry's status, cache or controls.
  - Done December 12, 2026 (branch `ar1-late-upload-replies`, fix
    `9c1f1d4`). Full checks: `check.sh` passed; EditMode 1,059 of 1,059;
    PlayMode 641 passed, 0 failed, 21 skipped (opt-in review, performance,
    compatibility and graphics-device tests). Confirmed first: on `7b3e930` the new test failed, the late
    refusal for the timed-out upload showed as a toast ("The upload was too
    slow."); the retry's status, cache and controls were not touched, since
    they follow only the awaited reply.
  - Cause: a request's seq left `SessionRequests.Handled` when it ended, so
    a later Error with that `reply_to` fell through to the generic toast.
    Now requests end with `SessionRequests.Release`, which remembers the
    last 256 ended seqs; `WorldSession.OnError` drops a reply to one of them
    quietly, and the set is cleared when the link goes to Reconnecting or
    Disconnected. Uploads, `SessionRequests.Request`, asset fetches and
    guarded deletes all release this way. Errors that are not replies to an
    ended request still toast.
  - Tests (`UploadTimeoutAndDropTests`): a late Error for the timed-out
    upload while the retry is pending (no toast, retry still Uploading and
    busy, nothing cached; then the retry's Ack ends it and caches it; a
    push Error and a reply to an unknown seq still toast), and ended
    requests forgotten when the link drops. With the upload, mesh, picker,
    asset fetch and guarded-delete suites: 35 of 35.

## AR2 — Enforce the 30-second notice deadline

- [x] **AR2 Announce returns at or past the deadline** (F2)
  - Owns `Bootstrap/JoinNotices.cs`, its `WorldSession` call sites and the
    EditMode and PlayMode join-notice tests.
  - [x] Test a matching return just before, at and after the deadline with
    no intervening notice tick. Reproduce a 31-second return after a tick
    at 29 seconds and compare with a tick at 30 seconds.
  - [x] Apply the deadline at join handling. Show an expired leave before
    the normal join announcement and ensure each appears once.
  - [x] Run the session dispatch test and preserve quick reconnect silence,
    ordinary human notices and quiet short agent visits.
  - Done when the notice result agrees across both tick orders.
  - Done December 12, 2026 (fix `37226dc`). Full checks: `check.sh` passed;
    EditMode 1,069 of 1,069; PlayMode 643 passed, 0 failed, 21 opt-in skips.
    Confirmed first, against the old
    behaviour: returns exactly at and just after the deadline with no tick
    printed nothing (the leave was cancelled silently); a 31-second return
    printed nothing unticked or after a tick at 29 s but both lines after a
    tick at 30 s; an agent returning late was not announced as having left.
  - Cause: `JoinNotices.Joined` cancelled any pending leave of the user
    without comparing the join time with the leave's stored deadline. Now
    a return before the deadline is silent; at or after it, "X left." is
    added first and the join follows the usual rule (at once for a person,
    after 3 s for an agent), with the same `now >= deadline` test as `Tick`.
    `WorldSession.OnAvatarJoined` shows the expired leave before the join.
  - Tests: EditMode `JoinNoticesTests` 13 of 13 (five new); PlayMode
    `SomeoneWhoComesBackAfterTheWindowIsAnnouncedOnceEachInOrder` (joined,
    left, joined). The exact-deadline frame is covered in EditMode only: the
    PlayMode harness cannot place a join in the frame the deadline passes.
    Other leaves that expire in the same frame show on the next tick, just
    after the join line.

## AR3 — Support custom Unity temporary paths

- [x] **AR3 Honor the caller's `TMPDIR` across Unity entry points** (F3)
  - Owns `scripts/unity.sh`, `scripts/package-linux.sh` and
    `scripts/package-android.sh`.
  - [x] Preserve a supplied `TMPDIR` across direct and nested calls. Keep
    the existing project-local default when unset and create the directory.
  - [x] Check default and override handling for all three scripts, with a
    spaced path case. Surface the Bee IPC error if the chosen path is too long.
  - [x] Run Unity tests in a deep isolated worktree using a short repo-local
    override. Record the path used and verify the test result XML was written.
  - Done when a long checkout path no longer prevents a build or test with the override.
  - Done December 12, 2026 (branch `ar3-tmpdir`, fix `23a4d8e`). The three
    scripts use `${TMPDIR:-<checkout>/tmp}`, create it and make it absolute;
    the Linux packager's nested `unity.sh` inherits it. Each warns when
    TMPDIR is over 72 characters, and `unity.sh` (compile, tests, build) and
    the Android packager print "Unity could not create its IPC socket under
    TMPDIR=…: the path is too long" when the log shows the failure.
  - Reproduced first on `5ca97d7` in a worktree whose `tmp/` path is 127
    characters: compile failed with "Scripts have compiler errors" only; the
    log held `ArgumentOutOfRangeException: The path '…/tmp//g5bqks7h.cip/
    ipc_1411702_htc_0' is of an invalid length for use with domain sockets`
    (Bee's IPC socket, about 32 characters below TMPDIR).
  - Handling checked with a stand-in Unity (`UNITY_EDITOR`) that records the
    TMPDIR it gets: unset gives `<checkout>/tmp`; `tmp/ar3x` and
    `tmp/ar3 spaced dir` are kept and created, for `unity.sh`,
    `package-android.sh` and `package-linux.sh` through its nested call.
  - Real Unity in the same deep worktree at `23a4d8e`: the default TMPDIR
    gives the warning and the IPC explanation; with
    `TMPDIR=/home/phil/work/tinyverse/tmp/u` (31 characters) `unity.sh
    test-edit` passed (1,059 total, 1,051 passed, 0 failed, 8 skipped: the
    real-server host tests, as the worktree had no server build) and wrote
    `client/Logs/EditMode-results.xml`. Package and smoke evidence is AR8's.

## AR4 — Clear recovery on a successful reconnect

- [ ] **AR4 Consume the resume grace on recovery** (F4, G2, D2)
  - Owns `Bootstrap/AppLifecycle.cs`, `App.cs`, lifecycle notification glue
    and the lifecycle tests.
  - [x] Add a regression that reconnects after a qualifying resume, then
    ends the same session again inside the old grace. Assert zero fallback rejoins.
  - [x] Clear recovery when the intended link comes back. Verify one rejoin
    for qualifying exhaustion in either callback order, and verify expiry,
    short and picker pauses, Leave, kick, switching and a new connection.
  - [ ] On the recorded A54 candidate, capture the order of pause, resume,
    exhaustion and Wi-Fi restoration. Demonstrate the automatic fallback
    once with the same user. Record the manual Recent worlds case separately.
  - Done when recovery belongs to one interrupted link and the hardware
    evidence covers automatic fallback around resume.
  - Code part done December 12, 2026 (fix `64c4283`); the A54 step waits for
    the phone. Confirmed first: with a no-op stub, the new EditMode tests
    for a second give-up inside the old window after a successful reconnect,
    and for a new session, each saw one rejoin where none was due.
  - Cause: `AppLifecycle` never saw connection state, so the recovery set up
    on a resume while reconnecting stayed armed after that reconnect worked.
    Now `App` forwards the session connection's `StateChanged` to
    `AppLifecycle.OnConnectionState`: Connected for the recovering session
    ends the recovery. A new session (`OnSessionStarted`) and leaving the
    world (Leave, switching) end it too. A qualifying give-up still rejoins
    once: the rejoin is decided before the Connect screen shows.
  - Tests: EditMode `AppLifecycleTests` 25 of 25 (five new); PlayMode
    `AppLifecyclePlayTests` 8 of 8, with the real-server sequence pause,
    forced reconnect, resume, reconnect, close: the app stays on Connect.

## AR5 — Seed the scripted-touch fixture

- [ ] **AR5 Make the scripted-touch walkthrough reproducible** (F5, G3, D5)
  - Owns `docs/ANDROID_CHECKLIST.md` and setup in the scratch test world.
  - [x] Add setup instructions for a named object near spawn with
    `scripts/lua/counter.lua`. Include how to confirm it is running and touchable.
  - [x] Rehearse setup in a fresh `town` and record the object name and ID.
  - [ ] During AR8, tap it on the A54 and click it on Linux. For each action,
    verify exactly one count increment and one chat line on both clients.
  - Done when the documented fixture gives a repeatable real-touch result.
  - Setup done December 12, 2026 (`d51a3d1`). Rehearsed in a fresh `town`
    (spawn (0, 0, -11) facing +Z): `touch-test`, a red cylinder at
    (-1.5, 0.1, -8.5), got id 486 (use the id `create` prints); `script
    set`/`get` said `running`; `look` listed it `scripted touchable`; touches
    gave "Pressed once", "Pressed 2 times", "Pressed 3 times", one step each;
    a watching connection saw `touch-test (object 486, script): owner
    pressed the button. That makes 5.` Not checked: the chat line on the first
    touch from zero.

## AR6 — Record reproducible A54 performance evidence

- [ ] **AR6 Measure the Android rendering budgets** (G1, D4, A6)
  - Owns the test scenes and measurements. Use the AR8 artifact for final evidence.
  - [ ] Set up the `town` and 10,000-object views. For the latter use the
    fixed camera position, look target and field of view from the spec.
  - [ ] On Vulkan and GLES3, document water, terrain, AO and gizmos on an
    owned object. Measure both scenes using the Mobile profile.
  - [ ] Record revision, APK hash, phone and Android version, API, settings,
    camera, power state, sample length and fps. Report the comparison with
    30 fps for `town` and 20 fps for the benchmark, applying the A6 miss policy.
  - Done when all scene/API pairs have traceable results and any misses are recorded.

## AR7 — Check finger building and thumb gestures

- [ ] **AR7 Complete the device input evidence** (G3, G5, A3)
  - Owns the touch tests and device notes. If a defect is confirmed, owns
    the affected touch routing or UI layout and its regression test.
  - [ ] Repeat A3 in Device Simulator or record the host's approval of a
    specific substitute. Capture selection and clear, Multi, each gizmo,
    placement, duplicate, delete, undo and redo.
  - [ ] On the A54, record Place versus Look, joystick suspension during a
    handle drag, and cancellation before commit. Check Linux mouse building.
  - [ ] With a real thumb, record drag behavior starting on and beside the
    chat log and swipe behavior starting on an Object-tab text field. Test
    ordinary chat scrolling and a deliberate tap to edit.
  - [ ] Fix any confirmed input or reachability problem, add focused coverage
    and repeat the physical check. Record the result if the issue does not reproduce.
  - Done when the agreed simulator and physical evidence covers the key map
    and both thumb questions have recorded outcomes.

## AR8 — Finish integrated acceptance

- [ ] **AR8 Verify and record the Android release candidate** (G4, AI)
  - Owns integration, package provenance and the dated release evidence.
  - [ ] Build the server, run `scripts/check.sh`, `scripts/unity.sh test-edit`
    and `scripts/unity.sh test-play`. Build the Linux package with
    `scripts/package-linux.sh` and run `tv-cli smoke` against its extracted
    server and a scratch world. Record counts, skips and warnings.
  - [ ] Build with `scripts/package-android.sh`. Verify the APK with
    `apksigner verify --print-certs` and compare its signer fingerprint with
    the expected release certificate. Record that fingerprint, revision,
    SHA-256, app ID, version name and version code.
  - [ ] With the host's A54 available, record its OS, install that APK, and
    complete [ANDROID_CHECKLIST.md](ANDROID_CHECKLIST.md). Record LAN and
    pinned joins, wrong-fingerprint refusal, and app logcat results.
  - [ ] In one scratch world verify phone-to-Linux and Linux-to-phone
    movement, chat, building and uploads. Complete owner, wear/fit,
    appearance and group checks and attach AR4–AR7 evidence for the candidate.
  - [ ] Link the dated results and artifact identity from `TODO_ANDROID.md`
    and `TODO_ANDROID_REVIEW.md`. Update `SPEC.md` §1 and `README.md` for
    the confirmed Android release.
  - Done when the integrated checks, signed artifact verification and phone
    walkthrough have evidence for the release revision.
