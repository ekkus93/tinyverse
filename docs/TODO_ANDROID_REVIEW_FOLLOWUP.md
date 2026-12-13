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
    `TMPDIR=/home/user/work/tinyverse/tmp/u` (31 characters) `unity.sh
    test-edit` passed (1,059 total, 1,051 passed, 0 failed, 8 skipped: the
    real-server host tests, as the worktree had no server build) and wrote
    `client/Logs/EditMode-results.xml`. Package and smoke evidence is AR8's.

## AR4 — Clear recovery on a successful reconnect

- [x] **AR4 Consume the resume grace on recovery** (F4, G2, D2)
  - Owns `Bootstrap/AppLifecycle.cs`, `App.cs`, lifecycle notification glue
    and the lifecycle tests.
  - [x] Add a regression that reconnects after a qualifying resume, then
    ends the same session again inside the old grace. Assert zero fallback rejoins.
  - [x] Clear recovery when the intended link comes back. Verify one rejoin
    for qualifying exhaustion in either callback order, and verify expiry,
    short and picker pauses, Leave, kick, switching and a new connection.
  - [x] On the recorded A54 candidate, capture the order of pause, resume,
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
  - Phone, December 12, 2026: A54 (SM-A546E), Android 16 (API 36), normal
    APK from `55af7fd` (master `fea4c32` plus the AR6 option, which this
    build does not read), debug-signed, SHA-256 `9e390480…0810`, joined to a
    scratch `town` over ws:// on the LAN as user `8f1ee9f2…`. Wi-Fi switched
    with `cmd wifi set-wifi-enabled`, pause with HOME, resume with `am start`.
    With Wi-Fi off the phone falls back to mobile data, so each reconnect
    attempt runs out its 10 s connect timeout: the give-up comes about 201 s
    after the drop.
    - Run A, window expired: Wi-Fi off; HOME at 5 s, resume at 12 s (a
      qualifying 7 s pause while reconnecting: window to about 42 s). Give-up
      at 201 s: "Could not reconnect after 8 attempts: Connecting timed out
      after 10 s", Connect screen, no automatic rejoin in the 20 s after Wi-Fi
      returned. Manual case: a double-tap on The Town in Recent worlds joined
      at once, same user, new avatar 496.
    - Run B, give-up inside the window: HOME at 187 s, Wi-Fi on at 193 s,
      resume at 194 s. Switching Wi-Fi on killed the 8th attempt at once
      ("Unable to connect to the remote server"); the lifecycle's one rejoin
      ("[App] rejoining …") started 130 ms later, before Wi-Fi had associated,
      failed, and nothing more was tried: one fallback, then the Connect
      screen. With Wi-Fi, the restored link always ends the last attempt
      before it can carry a rejoin, so this order cannot show a successful one.
    - Run C, give-up while away: HOME at 150 s, give-up in the background at
      about 201 s, Wi-Fi on at 210 s, resume at 222 s. The give-up was handled
      on resume (22:08:38.84), "[App] rejoining ws://…:7881/ws" followed at
      22:08:39.04 and the phone was in the world again at 22:08:39.36 as the
      same user (avatar 500). Exactly one rejoin.
  - Findings: a connect that fails just after a network change shows "Could
    not reach …: mono-io-layer-error (103)", Mono's raw socket error. In
    Recent worlds with an error banner showing, the first tap removes the
    banner and the list moves up, so the second tap of a double-tap lands on
    the entry below.

## AR5 — Seed the scripted-touch fixture

- [x] **AR5 Make the scripted-touch walkthrough reproducible** (F5, G3, D5)
  - Owns `docs/ANDROID_CHECKLIST.md` and setup in the scratch test world.
  - [x] Add setup instructions for a named object near spawn with
    `scripts/lua/counter.lua`. Include how to confirm it is running and touchable.
  - [x] Rehearse setup in a fresh `town` and record the object name and ID.
  - [x] During AR8, tap it on the A54 and click it on Linux. For each action,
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
  - Phone and Linux, December 12, 2026 (A54, normal APK `9e3904…0810`, the
    same scratch `town`, fixture id 485 at "Pressed 0 times"): one adb tap
    (`input tap`, an injected touch, not a finger) on the disc gave "Pressed
    once" and one line "touch-test: Phone pressed the button. That makes 1."
    on the phone and on a watching `tv-cli connect`; one `xdotool` click on
    it in the Linux player (Xvfb, `--input-mode desktop`) gave "Pressed 2
    times" and one line "Linux pressed the button. That makes 2." on Linux
    and on the phone. Repeat with a finger on the AR8 artifact.

## AR6 — Record reproducible A54 performance evidence

- [ ] **AR6 Measure the Android rendering budgets** (G1, D4, A6)
  - Owns the test scenes and measurements. Use the AR8 artifact for final evidence.
  - [x] Set up the `town` and 10,000-object views. For the latter use the
    fixed camera position, look target and field of view from the spec.
  - [ ] On Vulkan and GLES3, document water, terrain, AO and gizmos on an
    owned object. Measure both scenes using the Mobile profile.
  - [x] Record revision, APK hash, phone and Android version, API, settings,
    camera, power state, sample length and fps. Report the comparison with
    30 fps for `town` and 20 fps for the benchmark, applying the A6 miss policy.
  - Done when all scene/API pairs have traceable results and any misses are recorded.
  - Phone, December 12, 2026: A54 (SM-A546E, Mali-G68), Android 16 (API 36),
    landscape 2340x1080, Mobile quality (render scale 0.8, MSAA 2, from the
    app's own log line), battery saver off, USB powered, battery 97-98%.
    Frame rate from SurfaceFlinger timestats (`--timestats -enable -clear`,
    then the app layer's `totalFrames` over `displayOnTime`), three 10 s
    samples per run after at least 10 s in the scene. GLES3 forced with
    `-e unity -force-gles30` (URP's GrayscaleHigh cookie fallback warning
    confirms it); Vulkan otherwise (the Vulkan loader runs in the app).

    | Scene | APK | Vulkan | GLES3 | Budget |
    |---|---|---|---|---|
    | `town`, spawn view of the square | normal `9e390480…0810` | 59.8, 59.8, 59.8 | 59.8, 59.8, 59.8 | 30: met (60 cap) |
    | 10,000 objects, benchmark camera | development `ee050cd7…f63f` | 42.6, 43.2, 43.0 | 43.1, 43.1, 42.8 | 20: met |

    No dropped frames, thermal status 0, battery 31.6-33.8 °C throughout.
    The 10,000-object world is the benchmark layout, made through six
    `tv-mcp` agents in an `empty` world (100 x 50 grid at 2.5 m, two layers,
    six shapes, five materials, `SceneBenchmark.cs` colours and sizes). The
    fixed camera comes from the new development-build option
    `--benchmark-view <seconds>` (`55af7fd`): a phone development build reads
    it, and only it, from the launch intent's `tinyverse` extra (`am start
    … -e tinyverse '--benchmark-view 75'`); it holds (0, 12, -90) looking at
    (0, 1, 10) with a 70 degree field of view, the UI hidden, and logs the
    API, screen and camera pixels, quality level, render scale and MSAA.
    Release builds still read no start-up options. Branch checks: `check.sh`
    passed; EditMode 1,071 of 1,071; PlayMode 643 passed, 0 failed, 21 opt-in
    skips. The benchmark numbers are
    from a development build. Visuals today: the town, fountain water and
    ground look the same on both APIs; terrain and the gizmo handles were last
    compared on December 10 (D4) and are still to be repeated on the AR8
    artifact.


## AR7 — Check finger building and thumb gestures

- [x] **AR7 Complete the device input evidence** (G3, G5, A3)
  - Owns the touch tests and device notes. If a defect is confirmed, owns
    the affected touch routing or UI layout and its regression test.
  - [x] Repeat A3 in Device Simulator or record the host's approval of a
    specific substitute. Capture selection and clear, Multi, each gizmo,
    placement, duplicate, delete, undo and redo.
  - [x] On the A54, record Place versus Look, joystick suspension during a
    handle drag, and cancellation before commit. Check Linux mouse building.
  - [x] With a real thumb, record drag behavior starting on and beside the
    chat log and swipe behavior starting on an Object-tab text field. Test
    ordinary chat scrolling and a deliberate tap to edit.
  - [x] Fix any confirmed input or reachability problem, add focused coverage
    and repeat the physical check. Record the result if the issue does not reproduce.
  - Done when the agreed simulator and physical evidence covers the key map
    and both thumb questions have recorded outcomes.
  - The physical steps, for the host with the phone and the agent at the PC:
    [ANDROID_AR7_STEPS.md](ANDROID_AR7_STEPS.md).
  - Physical session (2026-12-12, the host's real thumb and finger): Galaxy
    A54, Android 16, debug APK from `85e15bc` (SHA-256
    `a14f0bb85c34c082944624fc14752f5a0c9c03e5bad3b15f800fa57906758578`),
    a scratch `town` over `ws://` on the LAN, a `Watcher` on `tv-cli`.
    - Chat log: a drag starting on the log scrolls it and the avatar stays
      still; a drag beside it walks. Scrolling to line 1 and back works; "hi"
      reached the watcher. The log is always shown on the HUD and sat in
      the joystick's way, with no way to close it (finding 1).
    - Place versus Look: a tap places; a slide previews under the finger and
      places on lift; a second finger cancels and nothing is placed; with
      Select a drag turns the view. (The guide first described a drag from
      the shape row, which does not exist; corrected.) With chat and the
      Build panel open little world is left in build mode.
    - Handles: without a thumb down, move, rotate and scale work and the
      camera and avatar stay still; a second finger puts the box back. With
      the left thumb resting on the joystick the handles did nothing: the
      thumb was the build finger, so the other hand's finger counted as a
      second finger (finding 2).
    - Toolbar: undo and redo; duplicate selects only the copy and Delete
      removed it; Multi adds and a tap drops one box (a first try that
      cleared both was a missed tap on small, distant boxes); a tap on
      empty ground clears. Selecting switches the panel to the Object tab,
      by design. Far-away objects are hard to hit (minor, not changed).
    - Object tab: a scroll starting on the Name or Text field scrolls the
      page without opening the keyboard; a deliberate tap opens it.
    - Logcat: no exceptions apart from the usual AssetPackManager
      `ClassNotFoundException`.
  - Fixes (branches `fix-chat-collapse` `2a35365` and
    `fix-resting-thumb-builds` `619d342`):
    - Finding 1: on a touchscreen the chat log has a collapse button at its
      top right (`chatCollapse`); collapsed it shows only its newest lines.
      Test `OnAPhoneTheChatLogCollapsesOutOfTheJoysticksWay`.
    - Finding 2: a finger landing in the joystick zone is a resting finger.
      It does not block or cancel the build finger: another finger becomes
      the build finger, and if the resting thumb was the build finger the
      other hand's finger takes over while no gesture is running. During a
      handle drag or placement any other finger, a resting thumb included,
      still cancels. Tests `AThumbRestingOnTheJoystickLetsTheOtherHandsFingerDrive`,
      `DuringAGestureAnyOtherFingerStillCancels` and
      `AThumbLandingOnTheJoystickDuringADragCancelsIt`.
    - Recheck with a real thumb on the A54 (debug APK from both fixes,
      SHA-256 `43afb7289e5db3ebd0968ff22bd81648a6776e221360f5227a46b498f4f14da6`):
      the log collapses and expands, and walking beside it is free; with the
      thumb resting on the joystick, move, rotate and scale work from the
      other hand; a further finger mid-drag puts the box back.
    - Both fixes together: `check.sh` passed; EditMode 1,076 of 1,076;
      PlayMode 644 passed, 0 failed, 22 skipped (opt-in review,
      performance, compatibility and graphics-device tests).
  - Linux mouse (2026-12-13, Linux player from both fixes, under Xvfb with
    xdotool, the same world): a click with Place placed a box, the preview
    following the pointer; click to select; the move arrow moved it 1.5 m in
    0.25 m snaps; Escape during a Y drag put it back; the Y ring turned it
    45°; the Y scale handle took it to 1.5; Ctrl+Z, Ctrl+Y, Ctrl+Shift+Z
    and the panel's undo and redo buttons each undid or redid the scale;
    Ctrl+D duplicated and Delete removed the copy. No exceptions in the
    player log. (xdotool's `ctrl+z` presses and releases Ctrl within one
    frame, which the game does not see as a chord; holding Ctrl across
    frames, as a person does, works.)
  - Device Simulator attempt (2026-12-13): the editor in GUI mode under
    Xvfb, the simulator's Foldable Device folded and turned to landscape
    (2658×960; its device list does not draw under Xvfb, so no closer
    phone), joined to the same world. Touch mode, the chat collapse, the
    Build button and slide-to-place worked (boxes 503 and 506). But the
    editor renders in software there at under 2 frames per second, even at
    the Mobile quality level with render scale 0.3 and no shadows, so a
    touch shorter than a frame is lost and no touch can be a tap (taps are
    0.3 s at most). Selecting, Multi and the toolbar could not be checked
    this way.
  - Substitute (approved by the host, 2026-12-13): in place of the Device
    Simulator, the physical A54 session with a real finger (selection and
    clear, Multi, each gizmo, placement, duplicate, delete, undo and redo,
    above), the Linux mouse run, and the PlayMode tests with a simulated
    `Touchscreen` (selection, multi-select, each gizmo mode, placing, undo
    and redo, and the new resting-thumb cases).
  - Done December 13, 2026.

## AR8 — Finish integrated acceptance

- [ ] **AR8 Verify and record the Android release candidate** (G4, AI)
  - Making the release keystore and signing the APK, done by the host:
    [ANDROID_RELEASE_SIGNING.md](ANDROID_RELEASE_SIGNING.md).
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
