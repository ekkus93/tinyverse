# Tinyverse Android Review Follow-up TODO

Work from the December 12, 2026 audit of `34d4618`. See the
[follow-up specification](SPEC_ANDROID_REVIEW_FOLLOWUP.md) for acceptance
criteria and the [previous review TODO](TODO_ANDROID_REVIEW.md) for prior
results. Record the revision and the result before checking off a task.

## Work order

AR1, AR2 and AR4 cover separate runtime paths. Coordinate their Bootstrap
changes before integration. AR3 enables Unity runs in deeper worktrees. AR5
prepares the scripted fixture. Rehearse AR6 and AR7 as hardware is available,
then collect release acceptance on the AR8 candidate. If device checks uncover
a runtime issue, fix it and repeat the affected checks with the rebuilt,
recorded APK. Schedule the shared Galaxy A54 with the host. AR9, found in AR8,
waited on the host's choice of approach; it was chosen and AR9 is done.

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
    `fe9fba9`). Full checks: `check.sh` passed; EditMode 1,059 of 1,059;
    PlayMode 641 passed, 0 failed, 21 skipped (opt-in review, performance,
    compatibility and graphics-device tests). Confirmed first: on `3662706` the new test failed, the late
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
  - Done December 12, 2026 (fix `0678d78`). Full checks: `check.sh` passed;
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
  - Done December 12, 2026 (branch `ar3-tmpdir`, fix `340adcb`). The three
    scripts use `${TMPDIR:-<checkout>/tmp}`, create it and make it absolute;
    the Linux packager's nested `unity.sh` inherits it. Each warns when
    TMPDIR is over 72 characters, and `unity.sh` (compile, tests, build) and
    the Android packager print "Unity could not create its IPC socket under
    TMPDIR=…: the path is too long" when the log shows the failure.
  - Reproduced first on `ffc9be7` in a worktree whose `tmp/` path is 127
    characters: compile failed with "Scripts have compiler errors" only; the
    log held `ArgumentOutOfRangeException: The path '…/tmp//g5bqks7h.cip/
    ipc_1411702_htc_0' is of an invalid length for use with domain sockets`
    (Bee's IPC socket, about 32 characters below TMPDIR).
  - Handling checked with a stand-in Unity (`UNITY_EDITOR`) that records the
    TMPDIR it gets: unset gives `<checkout>/tmp`; `tmp/ar3x` and
    `tmp/ar3 spaced dir` are kept and created, for `unity.sh`,
    `package-android.sh` and `package-linux.sh` through its nested call.
  - Real Unity in the same deep worktree at `340adcb`: the default TMPDIR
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
  - Code part done December 12, 2026 (fix `2d380fe`); the A54 step waits for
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
    APK from `47f208e` (master `2dd3c77` plus the AR6 option, which this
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
  - Setup done December 12, 2026 (`44a3e9e`). Rehearsed in a fresh `town`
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
  - On the AR8 release APK (`dd1f3c2a…b0e7`, 2026-12-13), again by adb
    (80 ms `input swipe` presses), not a finger: the phone made it 2 and
    then 3, and Linux made it 4, one step and one chat line each, seen on
    both clients and by a watching `tv-cli connect`. See AR8.

## AR6 — Record reproducible A54 performance evidence

- [x] **AR6 Measure the Android rendering budgets** (G1, D4, A6)
  - Owns the test scenes and measurements. Use the AR8 artifact for final evidence.
  - [x] Set up the `town` and 10,000-object views. For the latter use the
    fixed camera position, look target and field of view from the spec.
  - [x] On Vulkan and GLES3, document water, terrain, AO and gizmos on an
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
    `--benchmark-view <seconds>` (`47f208e`): a phone development build reads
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
  - AR8 artifact, December 13, 2026: the release APK
    `dd1f3c2a1ad0ab59eb337ee3af570bc1be9ef8867faea327ec18ad08641bb0e7`
    (revision `59eadd0`, version 0.2.0, code 200, Unity build type
    "Release").
    - Phone: the same A54 (SM-A546E), Android 16 (API 36), landscape
      2340x1080.
    - Power: battery saver off, USB powered, battery 95–96%, 33.2–34.9 °C.
      Thermal status 0, rising to 1 (light) during the 10,000-object runs.
    - Quality: Settings shows Graphics quality "Mobile", which is the only
      level offered on Android, and field of view 70°. The release build
      logs no quality line (that came from the development build's
      `--benchmark-view`), so render scale 0.8 and MSAA 2 are the Mobile
      level as built (SPEC_ANDROID 10).
    - Method as before: SurfaceFlinger timestats, the app layer's
      `totalFrames` over `displayOnTime`, three 10 s samples per run, at
      least 10 s in the scene first.
    - API: GLES3 was forced with `-e unity -force-gles30` and confirmed by
      URP's GrayscaleHigh cookie fallback warning, with no Vulkan loader in
      the process. Vulkan otherwise, confirmed by the Vulkan loader in the
      app process.
    - The worlds were served over `ws://` on the LAN from `b1f01fa`:
      - a fresh `town`;
      - the 10,000-object layout of `SceneBenchmark.cs` (100 x 50 grid at
        2.5 m, two layers, six shapes, five materials, its colours, sizes
        and rotations, ground 512 m, time of day 14), written straight into
        a fresh `empty` world's database before its first start, with the
        spawn point at (0, 0, -90);
      - a fresh `hills` for terrain.
    - Camera for the 10,000 objects: a release build reads no start-up
      options, so `--benchmark-view` cannot hold the fixed camera.
      - Instead the avatar arrived at (0, 0, -90) facing +Z and flew straight
        up to y 10.0 (GLES3) and 10.2 (Vulkan). The game's own camera (70°,
        behind and above the avatar) then looks down the grid with all of it
        in view.
      - That is close to, but not exactly, the benchmark vantage of
        (0, 12, -90) looking at (0, 1, 10). The fixed-camera numbers remain
        the development build's above.

    | Scene | Vulkan | GLES3 | Budget |
    |---|---|---|---|
    | `town`, spawn view of the square | 59.8, 59.8, 59.8 | 59.7, 59.7, 59.7 | 30: met (60 cap) |
    | 10,000 objects, avatar at (0, 10, -90) | 43.3, 43.9, 43.8 | 44.0, 44.3, 44.3 | 20: met |

    - No dropped frames in any sample. No budget misses, so the A6 miss
      policy has nothing to record.
    - The 10,000-object numbers match the development build's
      fixed-camera 42.6–43.2 fps.
    - Visual checks on both APIs (screenshots compared side by side):
      - Water: the fountain's water surface and jets look the same on both.
      - Terrain: `hills` renders its shaded slopes, trees and shadows the
        same on both.
      - Gizmos on an owned box (#486): the Move arrows, Rotate rings and
        Scale handles draw in red, green and blue on both.
        - A Scale Y drag on GLES3 took the box to y-scale 2.0 on the
          server.
        - AR8 dragged each handle on Vulkan with this APK.
      - Ambient occlusion: not available on Android, by design. Mobile is
        the only quality level there, and `Mobile_Renderer.asset` has no
        SSAO feature (SPEC_ANDROID 10: AO off).
        - Finding: Settings still offers the "Ambient occlusion (SSAO)"
          checkbox. Ticking it changes nothing: a Vulkan frame with it on
          matched the frame with it off except for moving things (0.5% of
          pixels, the clock text, water and idle avatar).
        - `AmbientOcclusion.Available` is never consulted by the UI. Hiding
          or disabling the setting when the pipeline has no SSAO would fix
          it.
        - Fixed (branch `ssao-setting`): `App.ApplySettings` shows the
          setting only when `AmbientOcclusion.Available` after the quality
          level is applied. `SettingsPanel.ShowAmbientOcclusionSetting`
          hides the row and its hint and keeps the saved choice.
          - Tests: `PhoneLayoutTests.WithoutSsaoTheAmbientOcclusionSettingAndItsHintAreHidden`,
            and `AppTests` checks the row is shown exactly when SSAO is
            available.
          - `check.sh` passed; EditMode 1,076 of 1,076; PlayMode 646 passed,
            0 failed, 21 skipped.
          - Seen on the A54 on December 13, 2026 (debug APK of `a20fbae`):
            Settings' Display section shows Graphics quality and Interface
            size, with no ambient occlusion row or hint. Android offers only
            the Mobile quality level, so the row cannot appear there. The
            release APK was reinstalled afterwards (`dd1f3c2a…b0e7`).
        - The setting was put back to off.
    - Logcat for the app: only Unity's usual AssetPackManager
      `ClassNotFoundException`.
    - On the AR8 touch finding:
      - Fly ignored 80 ms `input swipe` presses but answered an instant
        `input tap`. So some "dead controls" seen by adb are the injection,
        not the app.
      - A joystick drag was still ignored at times, then worked on retry.
      - The view cube stayed usable throughout, so the session was not
        blocking input for a focused text field.
  - Closed as is (approved by the host, 2026-12-13): the release APK's
    10,000-object result at the approximate vantage stands in for the fixed
    camera, backed by the development build's fixed-camera numbers above.
  - Done December 13, 2026.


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
    A54, Android 16, debug APK from `0b62504` (SHA-256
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
  - Fixes (branches `fix-chat-collapse` `1c282cb` and
    `fix-resting-thumb-builds` `c5e8d9e`):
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

- [x] **AR8 Verify and record the Android release candidate** (G4, AI)
  - Making the release keystore and signing the APK, done by the host:
    [ANDROID_RELEASE_SIGNING.md](ANDROID_RELEASE_SIGNING.md).
  - Owns integration, package provenance and the dated release evidence.
  - [x] Build the server, run `scripts/check.sh`, `scripts/unity.sh test-edit`
    and `scripts/unity.sh test-play`. Build the Linux package with
    `scripts/package-linux.sh` and run `tv-cli smoke` against its extracted
    server and a scratch world. Record counts, skips and warnings.
  - [x] Build with `scripts/package-android.sh`. Verify the APK with
    `apksigner verify --print-certs` and compare its signer fingerprint with
    the expected release certificate. Record that fingerprint, revision,
    SHA-256, app ID, version name and version code.
  - [x] With the host's A54 available, record its OS, install that APK, and
    complete [ANDROID_CHECKLIST.md](ANDROID_CHECKLIST.md). Record LAN and
    pinned joins, wrong-fingerprint refusal, and app logcat results.
  - [x] In one scratch world verify phone-to-Linux and Linux-to-phone
    movement, chat, building and uploads. Complete owner, wear/fit,
    appearance and group checks and attach AR4–AR7 evidence for the candidate.
    (All done below; AR6's numbers on this artifact are recorded under AR6.)
  - [x] Link the dated results and artifact identity from `TODO_ANDROID.md`
    and `TODO_ANDROID_REVIEW.md`. Update `SPEC.md` §1 and `README.md` for
    the confirmed Android release.
  - Done when the integrated checks, signed artifact verification and phone
    walkthrough have evidence for the release revision.
  - **Release candidate of December 14, 2026:** AF1–AF7 and A1–A7 on master
    `309f596` (gate on `8b121fd`), APK SHA-256 `a10aa041…af87`, signed with
    the new release key `a9f4145a…ff8a` (the December 13 key's password was
    lost; see the signing guide's key history). Gate, A54 checks, reconnect
    and scripted-touch evidence:
    [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md).
  - **Release confirmed by the host on December 13, 2026:** the release APK `dist/tinyverse-0.2.0-arm64.apk` from revision `59eadd0`, SHA-256 `dd1f3c2a1ad0ab59eb337ee3af570bc1be9ef8867faea327ec18ad08641bb0e7`, signed by `CN=Tinyverse` (certificate SHA-256 `7d0e7bfe…4ec9b`), `net.tinyverse.app` 0.2.0 (code 200).
    - The evidence is the integrated checks, signature check and adb
      walkthrough below, AR7's real-hand session on the same client code,
      and AR6's measurements on this APK.
    - The open findings below do not block it.
    - Linked from the `AI` items of [TODO_ANDROID.md](TODO_ANDROID.md) and
      [TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md). SPEC §1 and the
      README name the release.
    - AR9 changed only the server after this, so the APK is unaffected. A
      host from `b1f01fa` on also keeps worn items through a file pick.
  - Done December 13, 2026.
  - Candidate: revision `59eadd0` (tree clean).
  - Checks at `59eadd0` (2026-12-13):
    - Server build OK. `check.sh` passed: 1,049 Rust tests passed, 0 failed,
      4 ignored; generated C# current.
    - EditMode 1,076 of 1,076.
    - PlayMode 666 tests: 643 passed, 1 failed, 22 skipped (opt-in).
      - The failure: `MeshFieldSessionTests.ClearingTheMeshSendsAnEmptyName_AndUndoAndRedoRestoreAndRepeatIt`
        at line 102, "undo puts the mesh back. Expected "pieta" But was
        empty".
      - It is intermittent. The same code passed 644 in the AR7 run, and
        the class alone passed in 4 of 4 reruns (16 tests).
      - It looks like a race: the test waits for the second update and
        takes it to be the undo. Still to be fixed.
      - Fixed December 13, 2026 (branch `mesh-test-race`). The cause:
        - The test waited for the Mesh field to show each echo. But an edit
          shows in the field at once, before its echo.
        - `BuildGlue.OnBuildUpdate` sends only the fields that differ from
          the world's copy. So when the undo ran before the clear's echo
          arrived, the world's copy still said "pieta" and the undo's
          update carried no mesh at all (`{ "id": "5" }`). The redo
          failure at line 109 is the same race.
        - A temporary test that undid before the echo arrived failed 3 of
          3 runs with that empty update.
        - The test now also waits until no edit of the crate awaits its
          echo (`Echoed`), and passed 3 of 3 runs of its class.
        - `check.sh` passed; EditMode 1,076 of 1,076; PlayMode 646 passed,
          0 failed, 21 skipped.
      - Finding, not fixed: the same thing can happen in the app. An undo
        sent before the server's echo of the edit it undoes, or any edit
        that sets a field back to the value the world's copy still has,
        leaves that field out. The server keeps the earlier edit's value. The inspector shows the undone value until the echo
        times out and then shows the server's again, so the undo is
        silently lost. Comparing with the last state requested, not the
        world's copy, would fix it.
        - Fixed (branch `undo-echo-race`):
          - `BuildGlue` keeps the last update sent for each object until
            the world's copy shows it.
          - Meanwhile each update also carries what differs from that
            unechoed update (`ProtoConvert.ToUpdate(current, next,
            pending)`), so the undo's mesh is sent.
          - A refused update or a new snapshot forgets it.
          - Tests: `GlueTests.Update_AlsoCarriesWhatDiffersFromTheUnechoedUpdate`
            and `MeshFieldSessionTests.AnUndoBeforeTheClearingEchoStillPutsTheMeshBack`,
            the earlier temporary repro, which now passes.
          - `check.sh` passed; EditMode 1,077 of 1,077; PlayMode 647
            passed, 0 failed, 21 skipped.
          - Rechecked on the A54 on December 13, 2026 (debug APK of `2a483d5`): passes.
            - The phone joined through a local relay that held the server's
              replies back 1.5 s, so the undo went out before the clear's
              echo.
            - Clear and Undo were sent 0.17 s apart. A watching `tv-cli`
              saw two updates to the box, and the database kept the mesh
              `tv-test-ting`. The phone showed the mesh again.
  - Linux package: `scripts/package-linux.sh` made
    `dist/tinyverse-linux-x86_64.tar.gz`.
    - 81,064,078 bytes, SHA-256 `d6617c64…74fee`.
    - Its `REVISION` says `59eadd0…` and "tree clean".
    - Extracted into a scratch directory, its own `tinyverse-server` ran a
      fresh `town` world. Its `tv-cli smoke --owner-token-file` gave 23
      passed, 0 failed, 0 skipped. Without the token, admin is the one skip.
    - Rebuilt later on December 13, 2026, from `ca92bf0` (master after the
      AR8 rechecks and the `package-android.sh` naming fix). This archive
      replaced the `59eadd0` one in `dist/`, which is no longer kept.
      - 81,061,913 bytes, SHA-256
        `7f4ac278fbbae7e9b0cacd2cf02af91513a804deb4e07c88bd5f1b46ccad7572`.
      - Its `REVISION` says `ca92bf0…` and "tree clean". The player build
        had 0 errors and 0 warnings, and the bundled server matches
        `bin/tinyverse-server`. Both report version 0.2.0.
      - Extracted into a scratch directory, the player ran with `--host` on
        a fresh `town` world and walked through the screenshot tour. Its
        bundled server listened over TLS, the Host panel showed the
        fingerprinted join address, and the world arrived with 482 objects.
        After 35 s it quit with exit code 0, stopping its server. The log
        has no exceptions.
      - Its own `bin/tinyverse-server` served the same world over `ws://`.
        `bin/tv-cli look` saw the town; `bin/tv-cli smoke` without the
        owner token gave 22 passed, 0 failed, 1 skipped (admin).
      - Its `bin/tv-mcp` was driven over stdin and stdout as an MCP client
        would. The initialize handshake named `tv-mcp` 0.2.0, and it offers
        32 tools. All 32 were called, against fresh `town` and `empty`
        worlds with two agents, and each result was checked:
        - World and chat: `world_info`, `who`, `look`, `say`,
          `recent_chat`, `wait_for_chat` (it returned the other agent's
          line), `move_to`, and `stop` (it halted a walk partway).
        - Objects: `create_object` (a separate `tv-cli` saw the box),
          `edit_object`, `list_objects`, `delete_object`, `sit_on` and
          `stand_up` (the seat's `on_sit` and `on_stand` spoke).
        - Scripts: `script_help`, `set_script`, `get_script` (running, then
          absent after `remove_script`), and `touch_object` (`on_touch`
          spoke and turned the object green).
        - Inventory: `inventory_take`, `_list`, `_rename`, `_script_get`,
          `_script_set`, `_run_while_worn_set`, `_wear` (the worn script's
          `on_start` spoke), `_fit`, `_take_off`, `_place`, `_set_flags`,
          `_give` (the other agent received it, and the creator kept hers as
          the flags do not bind a creator) and `_delete`.
        - Both agents exited with code 0, and the server log has no
          warnings or errors.
  - Release APK `dist/tinyverse-0.2.0-arm64.apk`:
    - Built by the host with `scripts/package-android.sh` and the release
      keystore at 02:44. The build log says
      `[AndroidBuild] signing with the release keystore`.
    - 58,540,635 bytes, SHA-256
      `dd1f3c2a1ad0ab59eb337ee3af570bc1be9ef8867faea327ec18ad08641bb0e7`.
    - App ID `net.tinyverse.app`, version name 0.2.0, version code 200,
      target SDK 36, minimum SDK 26, arm64-v8a.
    - `apksigner verify --print-certs`: verifies with scheme v2, one signer,
      `CN=Tinyverse`, RSA 4096.
    - Signer SHA-256 `7d0e7bfee0d1ed28ff97976da65d0df93113a58154bf60c2b1dc72e815b4ec9b`.
      It matches the fingerprint keytool printed when the host made the key.
    - The keystore and its password stay outside the repo.
  - Phone: Galaxy A54 (SM-A546E), Android 16 (API 36), build
    `BP4A.251205.006.A546EXXSNFZJ3`, security patch 2026-10-05.
    - The debug build was removed and the release APK installed.
    - The installed APK pulled back has the same SHA-256 and signer.
    - It is not debuggable.
  - Walkthrough (2026-12-13), driven over adb by Claude, with the host's
    approval.
    - Touches were injected with `input tap` and `input swipe`, not a
      finger. In-world taps were 80 ms presses, since an instant
      `input tap` is often missed in the world.
    - Each step was checked by screenshot, the server log, a watching
      `tv-cli connect` and the Linux player under Xvfb, joined as `Linux`.
    - Two worlds:
      - a TLS `town` with a password, on the LAN at `192.168.50.210:7882`
        and pinned with `#sha256=`;
      - a plain `ws://` `town` on port 7883.
    - Items that need two fingers at once are covered by AR7's real-hand
      session on the same client code (no client change since `2b79010`):
      - pinch;
      - walking and turning together;
      - jumping while walking;
      - a second finger cancelling a placement or a handle drag.

    Results by checklist section:
    1. Connect, all as expected:
       - There is no Host option.
       - An empty address gives an error, clear of the heading.
       - A wrong `#sha256=` is refused: "The world's certificate does not
         match the fingerprint…".
       - A wrong password is refused: "Wrong password for this world.", and
         the server logs `ERROR_CODE_AUTH_FAILED`.
       - The right password joins with one Connect tap.
       - Leave, then a double-tap on the Recent world with the password field
         empty, rejoins as the same user.
       - The `ws://` world joins.
       - Locked and unlocked hours later, the app resumed and rejoined as the
         same user 1.5 s after the resume (server log 10:08:35).
    2. Moving:
       - The joystick ring appears under the finger.
       - A small push walks (0.5 m in 3 s) and the rim runs (3.7 m/s).
       - A right-side drag turns the camera only.
       - Fly passes:
         - Up rises (to y 15.8).
         - The joystick flies level.
         - Holding Down lands, and the status goes back to Walk.
       - An Up tap jumps (y 1.0).
       - The view cube's +, − and top face work, and home resets.
       - A drag on the chat log does not walk.
    3. Touch: a press on the bench plank sits the avatar, and Up stands it
       up.
       - `touch-test` (id 485), on the AR8 artifact:
         - Pressed on the phone, it went from 1 to 2 (2 to 3 after a rejoin),
           with one line "Phone pressed the button. That makes 3." on the
           phone, on Linux and in the watcher.
         - Clicked on Linux, it went to 4, with one line "Linux pressed the
           button. That makes 4." on Linux, on the phone and in the watcher.
    4. Chat and people:
       - The chat box stays above the keyboard.
       - Phone's line shows on Linux, and Linux's line on the phone.
       - The people list shows Phone (you), Linux and the watcher.
    5. Owner admin, after `user set-role … owner` and a rejoin, with Alice and
       Bob connected through `tv-cli`:
       - The list shows Phone (you) as owner, with ⋮ beside the others.
       - Alice's menu opens inside the sheet.
       - "Alice is now visitor."
       - Kick asks to confirm, then "Alice was kicked."
       - Ban asks to confirm, then "Bob was banned."
       - Both clients were told so ("Kicked by the host." and "Banned by the
         host.").
    6. Inventory, wearing, appearance:
       - Taking a cone into inventory removes it from the world, and Items
         lists it.
       - The Wear dialog's Cancel is inside the dialog.
       - Worn on the head, then Adjust: the size fields sit above the
         keyboard. Set to 0.5, Save makes it a small hat.
       - Taken off and worn again, the small fit is kept.
       - Linux saw the hat.
       - Appearance: Cancel and Done are whole at the bottom.
       - The trousers hex field sits above the keyboard, and the colour
         changes.
       - Done restores the earlier camera view exactly.
       - Linux saw the new colour.
    7. Building:
       - Place by tap works (box 505).
       - Slide-to-place places where the finger lifts (cone 506).
       - The move, rotate and scale handles each changed box 507 (y 0.5 to
         2.0, 45° about X, z scale 2), and the camera stayed still.
       - Undo and Redo work, and Duplicate made 508, which Delete removed.
       - Name "phone-box" (Object tab) and colour #d97c6c (Build tab) both
         reached Linux.
       - Open check: a scroll started on a text field scrolls and does not
         open the keyboard.
       - Multi plus Link moved both boxes together. After Unlink, only one
         moved.
       - Script tab:
         - The keyboard stays down until the code is tapped.
         - The typed line shows above the keyboard.
         - Closing the keyboard scrolls the page back.
       - A tap on empty ground clears the selection (outside the joystick
         zone, see below).
       - Linux saw the boxes, and the phone saw Linux's sphere 511.
    8. Uploading:
       - Every pick reconnects with the box still selected and the file name
         shown.
       - `tv-test-picture.png` shows on box 514 on the phone and on Linux.
       - `tv-test-ting.glb` (877 KB) gives the mesh's shape, and an empty
         Mesh gives a box again.
       - A 565 KB PNG is refused with "The picture is larger than the 512 KiB
         limit."
       - Linux uploaded `linux-pic` onto its sphere, and the phone showed it.
    9. Settings and back:
       - Interface size at 75% shrinks the UI with buttons still about 50 dp.
         It was put back to 100%.
       - Back closes Settings, then the menu. On the bare HUD it opens the
         menu, and it closes the Build panel.
       - The window keeps `FLAG_KEEP_SCREEN_ON`.
    - Logcat: the only app exceptions are the refusals the walkthrough asked
      for:
      - the fingerprint refusal, 02:55;
      - the wrong password, 02:57.
      - The one other exception, `DeadObjectException`, is Android's own
        ActivityManager talking to Google services.
  - Findings, none of them blocking:
    - **A file pick takes worn items off.** Android drops the connection
      during the picker, and SPEC 19's rule "leaving … takes everything off"
      applies. The hat came off at the first upload. The two-minute return
      rule restores the avatar's place but not what it wore. This is a spec
      gap to decide on: task AR9.
    - **One-finger drags sometimes did nothing.** Several joystick pushes or
      camera drags in a row were ignored, then worked again, with no
      pattern found.
      - Attempts to make it happen on demand failed: opening and closing a
        panel, a sideways push, and focusing a field then closing the
        keyboard.
      - Once, opening and closing the people sheet ended a run of failures.
        Tapping home did not.
      - Not seen in AR7's real-thumb session, so it looked like how adb
        injects touches. A thumb recheck or a readout of the touch
        controller's state was planned; the cause was found in the code
        instead, as below.
      - Cause found and fixed December 13, 2026 (branch `touch-began-race`):
        - The Input System overwrites a touch's phase as its events arrive.
          When a finger lands and moves within one input update, the touch
          reads Moved and is never seen Began. When it lands and lifts
          within one, it reads Ended only.
        - The joystick and look controller (`TouchscreenController`) only
          took a finger it saw Began. Others were taken for fingers that
          began while the controls were off, so the whole drag was
          ignored. adb's swipes send their first move within milliseconds
          of landing, so they hit this often; a slower thumb rarely did,
          which fits AR7.
        - The build tools (`BuildInput`) had the same gap for drags (they
          already caught quick taps). World taps (`TouchInput`) lost a tap
          that landed and lifted within one update, perhaps the emulator's
          Place tap that made no box.
        - Now each reader lands such a finger where it started
          (`startPosition`), so it is judged by where it landed (UI,
          joystick zone, build finger).
          - The controller still ignores a finger that was down while the
            controls were off, until it lifts.
          - The build and tap readers still ignore fingers after a gap in
            polling, and count a lift once.
        - Tests that land and move (or lift) in one update failed before
          the fix:
          - `TouchscreenControllerTests.AFingerThatLandsAndMovesInOneUpdateStillDrivesTheJoystick`
          - `ALookDragThatLandsAndMovesInOneUpdateStillTurnsTheCamera`
          - `TouchscreenBuildInputTests.AFingerFirstSeenMovingIsAPressWhereItLandedThenADrag`
          - `TouchscreenTapTests.AQuickTapWithinOneUpdateIsAClickOnce`
        - Two more tests check that nothing new is taken: a finger landing
          on the UI, and one held while the controls were off.
        - `check.sh` passed; EditMode 1,078 of 1,078; PlayMode 652 passed,
          0 failed, 21 skipped.
        - Rechecked on the A54 on December 13, 2026 (debug APK of `2a483d5`): 16 of 16 one-finger joystick drags by
          `adb input swipe` moved the avatar (read by `tv-cli look` after
          each). Look drags were not rechecked separately.
        - Look drags rechecked on an Android 15 emulator (1080x2340, host GPU) on December 13, 2026, with the same APK:
          16 of 16 `adb input swipe` drags on the right side (12 sideways, 4 up and down) turned the camera. The view
          cube changed after each one and stayed still once it settled. One sideways drag turned the view a quarter turn
          (cube S to W), and the avatar stayed where it was.
    - In fly mode the raised Up button covers the bottom of the view cube.
      - Fixed December 13, 2026 (branch `fly-cluster-layout`). The column of
        Up, Down and Fly was three buttons (about 250 points) tall while
        flying. On the A54's 384-point-tall screen that reached the view
        cube.
      - The cluster is now two buttons tall. Fly is at the bottom, and to its
        right Up sits above the place Down takes while flying.
      - No button moves when flying starts or stops, so Down no longer
        takes Up's place, the cause of the missed Up press in the December
        11 rehearsal.
      - Test `PhoneLayoutTests.OnAShortPhoneTheFlyingButtonsStayClearOfTheViewCube_AndUpStaysPut`
        (A54 height):
        - Before the change it failed: Up covered y 139–211 points, and the
          cube spans y 76–168.
        - All 50 phone layout tests pass with it.
      - `check.sh` passed; EditMode 1,078 of 1,078; PlayMode 653 passed,
        0 failed, 21 skipped.
      - Rechecked on the A54 on December 13, 2026 (debug APK of `2a483d5`): in fly mode Up stays where it was, Down
        appears below it, and both are clear of the view cube.
    - The Object tab shows a linked or freshly placed box's Y as 0.501 where
      the server has 0.50.
      - Not a bug; corrected December 13, 2026 (host's choice). The box
        really is at 0.501, on the server too.
        - Placing lifts an object `BuildMath.RestGap` (1 mm) above what it
          rests on, against z-fighting. The server stores the position as
          sent.
        - The "0.50" was `tv-cli`, which printed two decimals.
        - `tv-cli` now adds a third decimal when it is not zero (`0.501`,
          while 0.5 still prints `0.50`), so it agrees with the Object tab.
          Test `format::tests::vectors_show_millimetres_but_keep_round_values_short`.
    - After a later pick, the oversize error stays shown under Upload until
      the next upload.
      - Fixed December 13, 2026. The status was cleared only when a pick
        returned a file, so it stayed after a cancelled pick. A rejoin also
        builds a new session on the same panel, which kept the old message,
        the chosen file (already deleted) and, after a session that ended
        mid-upload, disabled upload controls.
        - Opening the picker now clears the message, even if the pick is
          cancelled.
        - A new session starts the upload field empty, with the controls
          enabled.
        - Tests in `FilePickerSessionTests`:
          `ALaterPickClearsTheOversizeError`,
          `OpeningThePickerClearsTheError_EvenIfThePickIsCancelled` and
          `ARejoinStartsTheUploadFieldAfresh`. The last two failed before
          the fix.
        - Rechecked on the A54 on December 13, 2026 (debug APK of `2a483d5`): passes.
          - After the oversize error, opening the picker and cancelling
            with Back cleared it.
          - After the error again, picking `tv-test-ting.glb` cleared it,
            and that file uploaded.
          - The rejoin case was not driven on the phone. Rechecked on an Android 15 emulator on December 13, 2026,
            with the same APK. Passes:
            - After the oversize error, Leave world and joining again from the Connect screen left the Object tab
              with no message.
            - With `tv-test-big.png` chosen and not uploaded, leaving and joining again showed "No file chosen".
            - Upload stayed enabled both times.
        - The release APK was reinstalled afterwards; the pulled copy has
          SHA-256 `dd1f3c2a…b0e7`.
    - Checklist corrected:
      - Shapes are slide-placed in the world, not dragged from the shape row.
      - Colour is in the Build tab.
      - The oversize message names the limit only.
      - With the panel open, taps in the left 40% are joystick taps.

## AR9 — Keep worn items through a file-pick reconnect

- [x] **AR9 Decide and fix: a file pick takes worn items off** (found in AR8)
  - The problem: Android drops the app's network while the file picker is
    open, so every pick on a phone is a leave and a rejoin.
    - SPEC 19 says "Leaving, being kicked or banned takes everything off".
    - The two-minute return rule (SPEC 2, SPEC_ANDROID's second approved
      exception) brings back where the avatar stood, but not what it wore.
    - Seen in AR8 on `59eadd0`: a hat worn on the head, with its fit
      adjusted, came off at the first upload and stayed off after the
      reconnect. The watching client saw "worn by Phone: 0 items" at the
      leave, and no worn items after the rejoin.
  - Owner: the host decides the approach first. The server-side option
    changes behaviour inside the frozen `tv-world` `join` and `leave`.
    Like the return-place rule, it keeps their signatures, `Command`,
    `Event` and the proto unchanged, but it needs the host's approval as a
    contract exception.
  - [x] Choose one (the host chose Server, with `on_wear` run again, on
    2026-12-13):
    - **Server:** keep a departing user's worn items, and their fits, beside
      the remembered place (`world.rs`, the recent-leaver memory). Put them
      back on when the same user rejoins within two minutes.
      - Not after a kick or a ban.
      - Not when an item has since been deleted, given away or placed.
      - Decide whether `on_take_off` and `on_wear` run again. Probably not
        for a quick return, as the leave line is already hidden for 30 s.
    - **Client:** before a file pick, the client remembers what it wears.
      After the reconnect, it sends the same Wear commands with the saved
      fits.
      - No contract change.
      - But worn scripts see a take-off and a wear, other people may see the
        items blink, and it only covers file picks, not other quick drops.
  - [x] Update SPEC 19 (and SPEC_ANDROID if it is an exception) with the
    rule, and add tests:
    - Server option: rejoin within the window restores items and fits; a
      kick, a ban, a deleted item and a late rejoin do not.
    - Client option: a simulated pick and reconnect re-wears with the same
      fits.
  - [x] On the A54, wear an adjusted hat, upload a picture, and check the
    hat is still on with its fit after the reconnect, on the phone and on
    Linux.
  - Done when a file pick on the phone no longer takes worn items off, and
    the spec says so.
  - Fix (branch `ar9-keep-worn`):
    - `tv-world` (`world.rs`, `world/inventory.rs`): a departure now records
      the worn items and their points as well as the place, and is kept for
      a seated leaver too (items only).
      - `join` puts them back on (`Draft::rewear`), on the old points with
        the fits the items kept, for a return within `REJOIN_WINDOW_MS`, and
        for a sign-in that replaces a present avatar (a phone back before
        the server saw the drop).
      - An item no longer held, a point taken, the worn limit or the script
        limit keeps it off.
      - A kick or a ban records no departure, so nothing comes back.
      - Each item whose worn script runs gets `WornScriptStarted`, so the
        server runs `on_wear` again; the returning avatar's Welcome and
        everyone's `AvatarJoined` carry the worn list.
      - Signatures, `Command`, `Event` and the proto are unchanged.
    - No client change: the client takes its own worn list from Welcome and
      asks for its inventory again after every Welcome.
    - Spec: SPEC 2 (the return rule), SPEC 19 (worn state), the
      SPEC_ANDROID exception, and the `Avatar::worn` doc.
    - Tests:
      - `tv-world` `wearing`:
        `a_quick_rejoin_wears_the_same_items_with_their_fits`,
        `a_new_sign_in_replacing_the_avatar_keeps_what_it_wears`,
        `a_seated_leaver_keeps_its_items_though_not_its_place`,
        `a_kicked_user_comes_back_wearing_nothing`,
        `an_item_given_away_meanwhile_is_not_worn_again`,
        `another_user_does_not_wear_a_leavers_items`; the old
        "back again: nothing is worn" check now rejoins after the window.
      - `tv-world` `worn_scripts`:
        `a_quick_rejoin_starts_the_worn_script_again`,
        `a_quick_rejoin_leaves_a_script_off_past_the_script_limit`.
      - `tv-server` `worn_scripts` (over the wire):
        `a_quick_rejoin_wears_the_hat_again_with_its_fit_and_on_wear`.
    - `check.sh` passed: 1,058 Rust tests passed, 0 failed, 4 ignored.
    - EditMode 1,076 of 1,076; PlayMode 666 tests: 645 passed, 0 failed,
      21 skipped (opt-in), the real-server tests included.
    - A54 (2026-12-13), the installed release APK `dd1f3c2a…b0e7` (the
      client is unchanged) against a `town` world served from this branch
      over `ws://` on the LAN, driven by adb:
      - Built a box, took it into inventory, wore it on the head and
        adjusted its size to 0.4.
      - First pick (`tv-test-picture.png`): the server logged the leave at
        19:50:59 and the same user's join at 19:51:19. "Reconnected.", with
        the hat still on and small; Items says "1 of 5 worn", "Worn on:
        head". The Linux player, joining afterwards, showed Phone wearing
        the small hat.
      - Second pick (`tv-test-ting.glb`), with Linux present throughout:
        leave 19:53:35, join 19:53:48. Linux saw Phone go and come back
        wearing the small hat; the phone showed it too.
      - The hat was not scripted, so `on_wear` on the phone was not
        checked; the wire test covers it.
  - Done December 13, 2026.
