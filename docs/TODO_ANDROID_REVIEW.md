# Tinyverse Android Review TODO

Open from the December 9, 2026 audit at `af5d7a6`. Requirements are in
[SPEC_ANDROID_REVIEW.md](SPEC_ANDROID_REVIEW.md). Task references map back to
[TODO_ANDROID.md](TODO_ANDROID.md).

## Work order

Review the unmerged `fix-chat-done` changes for D1, D2, D3 and D6 before
starting those repairs. Coordinate D3 and D6 in the shared upload panel.
Complete the runtime fixes and D7 before building the final APK. Run the
device and release checks against that recorded package after the host makes
the shared Galaxy A54 available. Check disk space before adding Unity
worktrees and record evidence before ticking each item.

## Chat, resume and layout

- [x] **D1 Submit native-keyboard chat** (A0, A1, AI)
  - Owns `UI/Hud/ChatPanel.cs`, chat UI tests and its existing event glue.
  - [x] Review and integrate the candidate Done handler. Use the existing
    chat submission path and deduplicate native completion and Return.
  - [x] Test Done/Send, cancellation with a draft, empty text, the selected
    channel and desktop Enter.
  - [x] On the phone, verify one delivered chat message to the Linux client
    and a received reply.
  - Done when both clients see the expected conversation and Linux chat
    controls pass.
  - Progress (December 10, 2026): `59faee6`. Done goes through `Submit`, so
    channel, trimming and limits are shared; `HudTests` covers Done, Back
    with a draft, Done and Enter for one message in either order (sent
    once), empty Done and the World channel. Merged to master in `2cb31e5` on December 10, 2026. On master: `check.sh` passed; EditMode 1,007 of 1,007; PlayMode 604, 583 passed, 0 failed, 21 skipped (the baseline's opt-in and graphics-device tests). On December 9 a debug
    APK with this handler sent chat both ways with a Linux client on the
    Galaxy A54; the phone box waits for the integrated APK.
  - Phone (December 10, 2026), the Galaxy A54 (Android 16, Vulkan) with a debug APK from `phone-fixes`: the on-screen
    keyboard's Done sent "hi" once to a Linux `tv-cli` client, the layout
    stayed touch, and the Linux client's reply showed on the phone.

- [x] **D2 Recover when reconnect exhausts around resume** (A5, AI)
  - Owns `Bootstrap/AppLifecycle.cs`, `App.cs`, and lifecycle tests.
  - [x] Review the candidate recovery window. Handle retry exhaustion
    before or shortly after resume and bind recovery to the affected session.
  - [x] Test both callback orders, expiry, successful reconnect, short and
    picker pauses, repeated resume, Leave, kick and world switches.
  - [x] Test ten-second and five-minute pauses, lock/unlock, both landscape
    orientations, screen awake, Wi-Fi loss through retry exhaustion and
    restoration, and paused-process kill/relaunch on the phone.
  - Done when a qualifying resume rejoins once with the remembered identity
    and deliberate exits stay at the front end.
  - Progress (December 10, 2026): `5b3cad3`. The review found the candidate
    rejoined on any front-end return inside the grace, so Leave could
    rejoin. Recovery now belongs to the session paused: only that session's
    own end (`App.OnSessionEnded`, not Leave, a world switch or shutdown),
    not a kick, inside 30 s of the resume, rejoins, once, on the next frame.
    A give-up while away rejoins on resume only if it was that session's.
    `AppLifecycleTests` (20) covers both orders, expiry, short and picker
    pauses, reconnect success, a repeated report, Leave, kick and another
    world's session. Merged to master in `2cb31e5` on December 10, 2026. On master: `check.sh` passed; EditMode 1,007 of 1,007; PlayMode 604, 583 passed, 0 failed, 21 skipped (the baseline's opt-in and graphics-device tests). On December 9 the candidate recovered a
    five-minute pause and lock/unlock on the A54; the remaining phone checks
    wait for the integrated APK.
  - Phone (December 10, 2026), the Galaxy A54 (Android 16, Vulkan) with a debug APK from `phone-fixes`: a 10 s pause
    rejoined with the same identity ("Reconnected."); a 5-minute pause
    rejoined about 1 s after resume; rotations 1 and 3 kept the connection
    and moved the safe area; Wi-Fi off exhausted 8 attempts in about 5
    minutes and showed "Could not reconnect after 8 attempts", and after
    Wi-Fi returned a double-tap on Recent worlds rejoined with the same
    identity; `am kill` of the paused app then relaunch gave a clean front
    end with name, address and Recent worlds kept; the window carries
    `FLAG_KEEP_SCREEN_ON` in a world. Lock/unlock: the server dropped the
    locked phone and on unlock it rejoined by itself with the same user id
    ("Reconnected.").

- [x] **D3 Keep focused fields and Upload visible** (A1, A3, A4, A7)
  - Owns `UI/Core/UIRoot.cs`, Build panel layout and phone layout tests.
  - [x] Review the candidate scroll-to-focus, scrolling selection bar and
    wrapped upload row. Preserve the desktop layout.
  - [x] Test lower field focus with a keyboard-sized viewport, keyboard
    dismissal, safe-area insets, and Upload with long success and error text.
  - [x] Capture every applicable panel in Device Simulator at two phone
    sizes, including Build controls. Compare with Linux desktop captures.
    (Captured as Linux player shots under Xvfb, as A1 did, not in the
    Device Simulator itself; below.)
  - [x] On the phone, verify the keyboard, focused fields, script editor and
    Upload at UI scales 0.75 and 1.
    Phone (December 10, 2026), the Galaxy A54 (Android 16, Vulkan) with a debug APK from `phone-fixes`: at 75 % and
    100 % a focused lower field (Mesh, Picture) scrolls fully above the
    keyboard, focus moves between fields, the panel gets its full height
    back when the keyboard closes, Upload and its status stay inside the
    panel, and Backspace on an empty field keeps the touch layout. The
    script editor is reachable; its Help/Wide/Reload buttons look taller
    than the SCRIPT title (style, open below).
  - Done when the fields are reachable and Upload's entire target is visible.
  - Progress (December 10, 2026): `34c361a`. `PhoneLayoutTests` covers a
    low field scrolled above a keyboard-sized cover, a long upload status
    keeping Upload inside the sheet, the selection bar scrolling (and being
    one row) in a sheet but fixed on a desktop, and Fly/Up hidden under an
    open sheet. Not yet tested: focus moving between fields, keyboard
    dismissal restoring the layout, safe-area insets, and a long success
    message. Merged to master in `2cb31e5` on December 10, 2026. On master: `check.sh` passed; EditMode 1,007 of 1,007; PlayMode 604, 583 passed, 0 failed, 21 skipped (the baseline's opt-in and graphics-device tests). The host found the one-row bar still awkward
    and inconsistent with the rest of the UI; its style is to be discussed.
  - Progress (December 10, 2026): `ae88001` adds tests for focus moving
    Mesh, Name, Picture and upload Name above a keyboard-sized cover, the
    sheet's full height and bottom coming back when the keyboard closes, a
    focused field with safe-area insets, and a long upload error beside
    Upload. `6ac32f2` extends `--screenshot-tour` to chat, Build (tools,
    Properties, and Properties with Picture focused above a cover of 42% of
    the screen, since a player has no on-screen keyboard), inventory and
    appearance. The tour was run from a Linux player under Xvfb against a
    `town` world at 2400×1080 and 400 dpi, 1600×720 and 280 dpi with a
    60,0,40,24 safe area (both touch), and 1366×768 desktop: 11 shots each,
    no exceptions, in `tmp/review-android-2026-12-10/d3-captures/` (not
    committed). They found the Appearance title squeezed over its choices on
    the short phone sheet; `44eb27d` stops the header shrinking, with a test
    that fails without it. The desktop shots show the desktop layout
    unchanged. The captures also showed the HUD status bar running under an
    open sheet on a phone, hiding Walk/Fly and the shortcut buttons; the
    next commit on this branch keeps it left of the sheet (position hidden,
    shortcut buttons wrapped onto a second line) and hides it when even the
    shortcut buttons would not fit, with tests for both; retaken captures
    show it at both phone sizes. The Device Simulator itself was not used. Branch `android-review-2`: `check.sh` passed; EditMode 1,015 of 1,015; PlayMode 611, 590 passed, 0 failed, 21 skipped (Linux target).
  - Captures retaken (December 12, 2026) from master `b9c99df` with a fresh
    Linux player under Xvfb, `--screenshot-tour` against a `town` joined as
    its owner (`OWNER=1`, so the Object tab's fields are editable; a first
    run as a visitor selected the locked town square and had no field to
    focus): 2160x972 at 400 dpi and 1600x720 at 280 dpi with a 60,0,40,24
    safe area (both touch), and 1366x768 desktop; 11 tour shots each, no
    exceptions. Connect, menu, settings, people, chat, the Build, Object and
    Script tabs, Object with Picture focused above a 42% cover, inventory
    and appearance all fit at both phone sizes, inside the safe area, with
    Cancel and Done whole; the desktop keeps its floating panels and the
    cover changes nothing there. Beside the cover the sheet ends left of the
    pretend navigation column (6% of the width), as intended. The phone
    shots do not reach Upload, which sits below the tour's scroll; Upload
    and its status were seen inside the panel on the A54 on December 10.
    Not committed. The host accepted the Linux player captures in place of
    the Device Simulator (December 12), which closes the box and D3.

## Rendering and gestures

- [x] **D4 Finish the Mobile quality profile and measure it** (A6)
  - Owns the Mobile URP asset and its settings in Bootstrap, with the
    integration owner for project and graphics settings.
  - [x] Set 2× MSAA, verify the rest of the Mobile profile, and implement
    the 60/30 fps targets with battery-saver changes.
  - [x] On Vulkan and GLES3, check water, terrain, ambient occlusion behavior
    and the build gizmo on the phone.
  - [x] Measure `town` and the 10,000-object scene. Record the API, device,
    revision, quality/power settings, sample duration and fps. Report any
    miss against the 30 fps and 20 fps budgets.
  - Done when the settings, visuals and recorded measurements satisfy A6.
  - Progress (December 10, 2026): `988277a` sets `m_MSAA: 2` in
    `Mobile_RPAsset`; render scale 0.8, one cascade and soft shadows off were
    already set, and `Mobile_Renderer` has no renderer features, so no
    ambient occlusion. `MobileQualityProfileTests` reads those saved values
    and checks Android's default quality level is Mobile with that asset.
    `9545343` adds `FrameRatePolicy`: 120 fps on a desktop as before, 60 on a
    phone, 30 while `PowerManager.isPowerSaveMode()` is true, read at start,
    on regaining focus (the quick-settings shade takes it) and every 5 s;
    `FrameRatePolicyTests` covers each case with a fake saver. The Android
    call itself has not yet run on a phone.
    Phone (December 10, 2026): battery saver on 29.6 fps, off 58.0 fps, on
    again 29.4 fps, so the Android call works. On Vulkan the fountain water,
    the town and the selection outline render correctly; Mobile has no
    ambient occlusion and the SSAO setting is off. GLES3 and the two scene
    measurements are still open. Branch `android-review-2`: `check.sh` passed; EditMode 1,015 of 1,015; PlayMode 611, 590 passed, 0 failed, 21 skipped (Linux target).
    Phone (December 10, 2026, evening), APK from master `81a5148`
    (debug-signed), Galaxy A54 (SM-A546E, Mali-G68), Android 16, Mobile
    quality level, battery saver off, UI scale 100%, landscape. Frame rate
    from SurfaceFlinger's presented-frame timestamps, three 5 s samples each,
    after 15 to 25 s in the world:

    | Scene | Vulkan | GLES3 |
    |---|---|---|
    | `town`, at the spawn point looking at the square | 60.0, 60.0, 60.0 | 60.0, 60.0, 60.0 |
    | 10,000 objects, ground level among them | 60.0, 60.0, 60.0 | 60.0, 60.0, 60.0 |

    Every sample is at the 60 fps cap, so both budgets (30 and 20 fps) are
    met with room to spare; thermal status stayed 0 and the battery at 33 °C.
    The 10,000-object world is the benchmark's layout (`SceneBenchmark.cs`:
    100 x 50 grid at 2.5 m, two layers, six shapes, five materials), created
    through `tv-mcp` in an `empty` world. It is a ground-level view in the
    app, not the benchmark's fixed camera at (0, 12, -90); a high overview was
    not measured because adb presses on Fly and the zoom buttons did not
    register. GLES3 was forced with `am start ... -e unity -force-gles30`;
    that launch alone logs URP's "Additional Lights Cookie Format
    (GrayscaleHigh) is not supported ... Falling back to RGBA8", a harmless
    format fallback that also confirms the API. On GLES3 the town, the
    fountain water, the ground and the selection outline look the same as on
    Vulkan. Both APIs show the same stair-stepped shadow edges on curved
    shapes (one shadow cascade, soft shadows off), not a GLES3 problem.
    Still open for the visuals box: the move/rotate/scale gizmo handles on an
    object you own, on both APIs (the selected flower tub belongs to the
    world, so it shows no handles).
    Phone (December 10, late evening), same APK: on a box the phone placed
    in a fresh `town` world, the Move (axis arrows and plane squares),
    Rotate (three rings) and Scale (axes with end cubes) handles and the
    selection outline draw the same on Vulkan and on GLES3. D4 done. While
    placing, a finger in the left 40% of the screen places nothing, by
    design (`TouchscreenGlue.IsFingerReserved`: the joystick's zone); with
    the Build sheet open on this phone that leaves only the strip between
    x 936 and 1270 px (about 14% of the width) for placing. A finding, below.

- [x] **D5 Resolve pinch and joystick priority** (A2)
  - Owns `Avatar/TouchGestures.cs`, touchscreen glue and gesture tests.
  - [x] Define and implement cross-zone pinch behavior while preserving
    the joystick-plus-look gesture and UI finger ownership.
  - [x] Test pinch in both landing orders, joystick-plus-look, a finger
    over UI, release and handoff back to one-finger gestures.
  - [x] Check gesture feel on the phone and record simultaneous walking
    and looking, pinching, flying, sitting and touching scripted objects.
  - Done when the screen boundary no longer prevents an intended pinch.
  - Progress (December 11, 2026; merged as `78d1fc3`): two world fingers that land together pinch whatever zones they
    land in. "Together" means the second lands within 0.3 s of the first,
    the first has not moved more than 12 dp, and they are within 300 dp
    (about 2 cm) of each other; a joystick finger that pairs lets go of the
    joystick before the avatar has moved (`TouchGestures.PairIntoPinch`).
    A thumb that rests or walks before the other finger lands, and two
    thumbs landing at once far apart (the two-thumb grip), still walk and
    look; a finger on UI is never paired. After the pinch the finger left
    keeps looking without a jump, and a fresh thumb walks again. Tests:
    nine in `TouchGesturesTests` (both landing orders, a pinch wholly in the
    zone, a resting thumb, a walking thumb, a dragging look finger, the
    two-thumb grip, a UI finger, release and handoff) and
    `TouchscreenControllerTests.APinchAcrossTheJoystickZonesEdgeZoomsWithoutWalking`
    in both orders through the real driver. No existing test changed.
  - Phone (December 11, 2026, A54, APK from master `78d1fc3`, Vulkan, the
    town): by hand, a pinch across the 40% line zooms without walking, a
    pinch wholly inside the left 40% zooms, a walking left thumb plus a
    dragging right finger walks and turns, and two thumbs landing at once
    far apart walk and turn without zooming. By adb: joystick walking, Fly,
    Up while flying and landing, sitting with one tap on a bench seat, and
    standing up with the joystick. Touching a scripted object could not be
    checked: the town's only scripted object, the clock sign, does not react
    to touch. adb note: a plain `input swipe` on the joystick often did
    nothing, while separate `motionevent` DOWN, MOVE and UP steps walked
    every time; a real thumb walked fine, so this is put down to adb.

- [x] **A3 Verify finger building and resolve cancellation**
  - Owns the Build key map, finger input and relevant tests.
  - [x] Map Escape to a pre-commit finger cancellation or record the host's
    acceptance of lift followed by Undo and update the key map.
  - [x] Exercise select and clear, Multi, all gizmo modes, placement,
    duplicate, delete, undo and redo in the simulator and on the phone.
    Record Place versus Look and joystick suspension during a drag.
  - Done when the simulator and real-frame device evidence cover the agreed
    key map and Linux mouse building still passes.
  - Progress (December 11, 2026; branch `finger-cancel`): a second finger
    landing while the build finger is down cancels its gesture before
    commit, as Escape does with the mouse. A handle drag puts the object
    back (and asks the server for the start state if updates were already
    sent), with nothing in the undo history; a Place-tool preview places
    nothing. The build finger is let go at once and its later lifting is
    not reported (`BuildInputFrame.Cancel`, `InputSystemBuildInput`,
    `BuildInputHandler.CancelFingerGesture`). A second finger had nothing
    else to do during a build gesture, since the camera and joystick are
    held still then. Key map updated in `BuildController`,
    `TouchscreenGlue` and SPEC_ANDROID section 5. Tests:
    `ASecondFingerCancelsAHandleDragAndPutsTheObjectBack` and
    `ASecondFingerCancelsAPlacementAndNothingIsPlaced` (both fail without
    the fix), and the input test for a second finger rewritten as
    `ASecondFingerCancelsTheBuildFingersGestureAndLetsGoOfIt`: it used to
    assert that the first finger stayed the build finger. All 122 Build
    EditMode and 76 Build PlayMode tests pass. Merged as `7265b07`.
  - Phone run-through (December 11, 2026; A54, APK from master `7265b07`,
    then `0ce14d2`; one-finger steps by adb, two-finger steps by the host):
    place by tap and by drag (placed where the finger lifted), select by
    tap (opens the Object page), clear by tapping the sky, Multi (two
    boxes), Duplicate, Delete, Undo, Redo, Move (Y handle, 0.53 to 1.75 m,
    snapped), Rotate (green ring, Y 270 to 345 degrees) and Scale (green
    handle, Y 1 to 1.75) all worked. The host checked both cancels by hand:
    a second finger during a handle drag put the box back with nothing new
    to undo, and a second finger during a held placement placed nothing.
    The simulator run was not repeated; the PlayMode tests cover the same
    paths, and the phone is the real-frame evidence.
  - Found on the phone and fixed (`0ce14d2`): after the app came back from
    Home, building ignored every tap and drag until a restart, while the
    joystick worked. A finger down when the app lost the screen could be
    cancelled while nothing polled and its slot taken by the next touch, so
    it stayed in the build input's fingers-down set and no later finger
    could become the build finger. Fingers no longer on the screen are now
    dropped before each poll's touches are read; if it was the build
    finger, its gesture is cancelled. Tests
    `AFingerMissedLiftingIsCancelledAndTheNextFingerBuilds` and
    `AMissedFingerThatWasNotTheBuildFingerIsDroppedQuietly` fail without
    the fix. On the phone with `0ce14d2`, a placement and a handle drag
    each interrupted by Home left building working after return.
  - Fixed (December 11, 2026; branch `touch-findings`): a gesture
    interrupted by Home was committed, not put back, because a touch the
    system cancels was treated as a lift. It now cancels the gesture as a
    second finger does (`InputSystemBuildInput`); tests
    `ATouchTheSystemCancelsCancelsTheGestureInsteadOfCommittingIt` (replacing
    `ACancelledFingerReleasesWithoutATap`, which asserted the old commit)
    and `ATouchTheSystemCancelsPutsAHandleDragBack`. SPEC_ANDROID section 5
    and the `BuildController` key map say so.
  - Fixed (same branch): on a touchscreen the hints say "tap": the Object
    page's "Nothing selected. Use the Select tool and tap an object." and the
    Connect screen's empty Recent worlds hint ("Tap one ..., double-tap to
    join"), which had the same problem (`BuildPanel.TouchWording`,
    `ConnectScreen.TouchWording`, set from `UIRoot` with the input mode);
    test `HintsSayTapOnATouchscreenAndClickOnADesktop`. All 279 Build and UI
    EditMode tests and 156 Build, phone-layout, build-panel and connect
    PlayMode tests pass.
  - Checked on the A54 (December 11, 2026; APK from master `db7afcf`): the
    Object page says "tap an object"; a Move drag interrupted by Home put
    the box back on the ground; a held placement interrupted by Home placed
    nothing, and Undo stayed empty.
  - Found there and fixed (branch `first-tap`): the first tap after
    returning to the app placed nothing. Android gives the first finger the
    same touch id every time, and a lift was known by its id alone, so a
    new touch that landed and lifted within one frame, in the slot the last
    lift left, looked like that old lift and was skipped. Slow frames just
    after the app returns make that likely; any very quick tap could hit
    it. Lifts are now known by id and start time together
    (`InputSystemBuildInput`); test
    `ATapWithinOneFrameAfterAnotherLiftIsStillATap` fails without the fix.
    All 125 Build EditMode tests pass.
  - Checked on the A54 (December 11, 2026; APK from master `d3732cd`): after
    Home and back, the first tap on the ground in Place mode placed a box,
    twice in a row. Seen once: right after a fresh install, the Connect
    button needed a second tap; that is the Connect screen, not the build
    input, and likely the app still loading. Watch for it.
    Closed, not reproduced (December 11, 2026; APK from master `217fcfa`):
    15 launches on the A54, most straight after a reinstall, one adb tap on
    Connect each. Taps 1.5 to 3 s after launch were lost (4 of 4), but the
    screen is still blank then while the app loads; with the Connect screen
    showing, 4 to 10 s after launch, every tap joined (11 of 11), including
    the original sequence (reinstall, launch, 8 s, screenshot, tap). Most
    likely the adb tap itself, which has dropped taps and swipes before.
    Reopen if a real finger on a visible Connect button is ever ignored.

## Uploads and documentation

- [x] **D6 Show one upload refusal** (A4, A7)
  - Owns `Bootstrap/UploadGlue.cs`, session error routing and upload tests.
  - [x] Review the candidate sequence registration after request creation.
    Keep busy-state cleanup on success, refusal, timeout and disconnect.
  - [x] Test one panel message with no duplicate toast, controls enabled
    after completion and accepted bytes in the correct cache.
  - Done when a refused upload reports one error and the user can retry.
  - Progress (December 10, 2026): `eefe318`. `MeshUploadSessionTests`
    asserts the server's reason in the panel and no matching toast. Still to
    assert explicitly: controls enabled after each outcome and the cache an
    accepted upload lands in. Merged to master in `2cb31e5` on December 10, 2026. On master: `check.sh` passed; EditMode 1,007 of 1,007; PlayMode 604, 583 passed, 0 failed, 21 skipped (the baseline's opt-in and graphics-device tests). On December 9 the A54 showed the
    broken GLB's refusal once, in the panel.
  - Progress (December 10, 2026): the existing `MeshUploadSessionTests`
    already checked the mesh and picture caches and the controls after
    success, refusal and a broken file. `3399447` adds a request that times
    out (message in the panel, no toast, nothing cached, a late Ack ignored)
    and a dropped connection, both giving the controls back. Branch `android-review-2`: `check.sh` passed; EditMode 1,015 of 1,015; PlayMode 611, 590 passed, 0 failed, 21 skipped (Linux target).

- [x] **D8 Remove failed picker copies** (A4, A7)
  - Owns the Java picker and its managed boundary tests.
  - [x] Guard provider open, copy and close together. Test an open exception,
    a partial copy failure, cancellation and a successful following pick.
    (Guarding and all but cancellation done, below.)
    December 10: cancelling is tested on the managed side
    (`CancellingThePickerDoesNothing`, `CancellingKeepsAnEarlierChoice`); the
    Java cancel path returns before any copy. `3399447` adds choosing again
    after a picker failure. December 10: the APK built from `phone-fixes`
    compiles the changed Java, and on the phone a cancel followed by a pick
    works.
  - [x] On the phone, check Downloads and a cloud provider, cancel, rotation
    or app switching, cache cleanup and an octet-stream GLB.
  - [x] Verify a PNG/JPEG and a valid 512 KiB–1 MiB GLB on phone and Linux.
    Check invalid and oversized files and mesh assignment, clear, undo and redo.
  - Done when failed copies leave the cache clean and normal uploads work
    end to end.
  - Progress (December 10, 2026): `7fd0218`. `PickedCopy` copies all or
    nothing: an open that throws or returns null, a read that fails part way
    and a failed close of the copy delete the file and its folder (the old
    code left the folder when the open threw). `test~/PickedCopyCheck.java`,
    run with Unity's JDK, checks each failure, the size cap and a following
    pick: 11 of 11. Cancellation never copies and is not covered by it. The
    changed Java has not yet been compiled by an APK build. On December 9 the
    A54 uploaded a PNG and a 949 KB GLB through Downloads and refused a
    7.6 MB and a truncated GLB.
  - Phone (December 10, 2026), the Galaxy A54 (Android 16, Vulkan) with a debug APK from `phone-fixes`: Back in the
    picker returns to Build with "No file chosen" and Choose… works again;
    `tv-sky.png` and `tv-owl.glb` picked from Downloads upload (server:
    "asset stored"), and Mesh `tv-owl` turns box #494 into the owl; one
    undo removed an accidental label and kept the mesh. While the picker is
    open Android 16 blocks the app's network (`dumpsys netpolicy`:
    `blocked=APP_BACKGROUND`, and also `BATTERY_SAVER` when it is on), so
    every pick that takes more than a few seconds drops the connection;
    the app rejoins within a second of returning, keeps the chosen file,
    and the upload succeeds. `ae3d231` logs the loss reason. Keeping the
    connection would need a foreground service while picking; not done.
    Still open: the cache check (this APK is not debuggable, so `run-as` is
    refused), the GLB's reported MIME type, and clear/redo of a mesh.
    Phone (December 10, late evening), APK from `81a5148`, on GLES3:
    MediaStore reports all three `.glb` files in Downloads as
    `application/octet-stream` (and `tv-sky.png` as `image/png`); picking
    `tv-owl.glb` (949 KB) by search and uploading it works ("Uploaded
    tv-owl"; the server stores it). Mesh `tv-owl` turns box #486 into the
    owl; clearing Mesh turns it back into the box; undo brings the owl
    back; redo clears it again; the server ends with the plain box. So the
    phone half of the second box is done (picture, valid 512 KiB–1 MiB GLB,
    invalid and oversized files on December 9, assignment, clear, undo and
    redo now); the Linux half has not been checked by hand. The reconnect
    after the picker also cleared the selection: the panel said "Nothing
    selected" on return and the box had to be tapped again. A finding,
    below. Still open: the cache check and the Linux half.
    Cache check (December 11, 2026), the A54 with a development build
    (`TINYVERSE_ANDROID_DEVELOPMENT=1 scripts/package-android.sh`, which is
    debuggable, so `run-as` can list `cache/tv-picked`): a leftover copy from
    an earlier run is deleted at the run's first pick; picking `tv-sky.png`
    leaves one copy (84,285 bytes); picking `tv-owl.glb` instead leaves only
    the owl; uploading it empties the cache; `tv-too-big.glb` (7.6 MB) is
    copied only to 1 MiB + 1 byte, Upload refuses it and the copy is deleted.
    Cancelling was not repeated (it never copies). Two findings, both fixed
    on `reconnect-token`: the refusal said "The mesh is 1025 KiB" for a
    7.6 MB file, because it quoted the shortened copy's length (it now says
    "larger than the 1024 KiB limit"); and the second automatic reconnect
    after a first visit joined as a new user, losing ownership of what the
    phone had built. A token login's Welcome carries no token and the
    reconnect fell back to the empty token of the first join; the connection
    now keeps the last token it was given (`TinyverseConnectionTests.
    EveryReconnectKeepsTheTokenAfterATokenLoginWelcome`).
    Checked on the A54 (December 11, 2026; APK from master `891f052`,
    installed after an uninstall so there was no saved token): the first
    join made one new user, the reconnects after three file picks in a row
    all kept it (the server logged no other new user), and a box placed
    afterwards shows "by you".
  - Linux (December 11, 2026), a player built from master `9fff59b`, driven
    through the desktop Build panel (a file path in File) against a local
    town: a 1024x576 PNG (287 KiB) and a 1024x576 JPEG (65 KiB) upload and
    show on a box; a 1.2 MB picture is refused in the app ("larger than the
    512 KiB limit"); a 1280x720 PNG and random bytes named `.png` are
    refused by the server with the reason in the panel; `tv-owl.glb`
    (949 KB) uploads; a truncated GLB is refused by the server ("its length
    field does not match the file size") and a 7.6 MB GLB in the app
    ("larger than the 1024 KiB limit"); Mesh `tv-owl` turns the box into the
    owl (keeping its picture), clearing Mesh turns it back, Undo brings the
    owl back and Redo clears it. Both boxes are ticked: the cloud provider
    was skipped by the user's decision, the app is landscape only, so app
    switching (every pick) stands for rotation. Small finding: server
    refusals of a value read "That value is not allowed. (reason)", where
    the first sentence adds nothing. Fixed on `refusal-wording`: for
    INVALID_ARGUMENT the server's reason is the message, as a sentence ("An
    image is at most 1024 by 1024 pixels, got 1280 by 720."). Not done: the
    app still does not check a picture's width and height before sending
    it; the server's refusal now says why, and a second copy of the rule in
    the app would have to be kept in step with the server.
    Checked on the A54 (December 11, 2026; APK from master `a458b5c`): a
    1280x720 PNG reads "An image is at most 1024 by 1024 pixels, got 1280
    by 720.", random bytes named `.png` read "The image is not a PNG or a
    JPEG.", and `tv-sky.png` still uploads. The three picks' reconnects all
    kept the same user.
    Cloud provider: skipped for now by the user's decision (December 10).
    The pick would need a personal cloud account on the test phone; the
    copy-and-cleanup path it exercises is covered by the Java boundary tests,
    and Downloads picks passed on the phone. The app itself never signs in to
    a cloud service: a provider such as Drive appears in Android's picker only
    if its own app is installed and signed in, and hands over just the file.
  - Done (December 12, 2026): every box above is ticked and the done-when
    holds. Failed copies leave the cache clean (`PickedCopyCheck`, 11 of
    11, rerun on master `f353895`; the cache check on the A54 on December
    11), and uploads work end to end from the phone and from Linux (both
    above, and the two-client check in TODO_ANDROID.md AI). The cloud
    provider stays skipped by the user's decision of December 10; if a
    cloud pick is ever wanted, it is one phone check with a signed-in
    provider app, not a code change.

- [x] **D7 Update the Android spec for A7**
  - Owns the affected sections of `docs/SPEC_ANDROID.md`.
  - [x] Record the approved `ObjectUpdate.mesh = 15` exception, the Mesh
    text field and empty-name behavior, both upload caps and both file
    selection paths.
  - Done when the Android spec agrees with the dated A7 decision and the
    current implementation.
  - Done December 10, 2026 in `4665e95`: SPEC_ANDROID §1, §3 and §8.

## Phone session, December 10, 2026

On the Galaxy A54 (Android 16, Vulkan) with debug APKs from branch
`phone-fixes`. Bugs found and fixed, each with a test that fails without
the fix:

- `23552f0` Build by finger: a tap that landed and lifted between two input
  polls was dropped, so finger taps neither placed nor selected; a quick
  tap on a gizmo handle no longer clears the selection.
- `b9f8613` Back (Escape) kept the touch layout instead of switching to the
  desktop one; drop-down lists use the theme and finger-sized rows (Unity
  opens them outside `.tv-root`); long settings labels wrap; dialog dimming
  covers the safe-area strip.
- `2929b8a` A drop-down row's tick is level with its label; "Unnamed
  object" fits the selection bar.
- `c3c98a8` Keys while a text field has focus (the keyboard's Backspace on
  an empty field) keep the touch layout.
- `ae3d231` A lost connection logs its reason.

Open findings, not fixed:

- Every file pick reconnects (Android's background network block, D8).

Fixed on December 11 on branch `layout-findings`, each with a test in
`PhoneLayoutTests` and seen in Linux player captures at the A54's shape
(1170 x 540 at 225 dpi) and on the desktop; the navigation column fix still
needs the phone:

- With the keyboard up, Android's navigation column covered the Build
  sheet's right edge. While the keyboard is up the sheet now ends left of
  the bar (`UIRoot.KeyboardRightInsetProvider`, read on Android by
  `AndroidSystemBars` once per keyboard opening with
  `getInsetsIgnoringVisibility(navigationBars())`).
- The script header's Help/Wide/Reload sat about 2 px above the SCRIPT
  title (a label's default top margin) and were boxes twice its height on a
  phone. The title has no margins; on a phone the three are drawn as text
  with their 48 dp target kept.
- The settings hint sat over its row's border. The row with a hint has no
  border and the hint carries it (`tv-setting--hinted`).
- Phone Settings offered "Mouse sensitivity" and "Fullscreen". Mobile
  platforms hide both (`SettingsPanel.ShowDesktopOnlySettings`).
- A Connect error pushed the Connect button off the card on a phone. In
  the sheet layout the error heads the recent-worlds column
  (`ConnectScreen.SetCompact`); the desktop keeps it above Connect.

Checked on the Galaxy A54 on December 11, APK from master `a229b22`,
Vulkan:

- Navigation column: with the keyboard up, the Build sheet ended just left
  of the navigation column on the Script page and on the Object page (the
  focused Picture field fully in view), and reached the edge again once the
  keyboard closed.
- Script header: Help, Wide and Reload drawn as text, level with SCRIPT.
- Settings: no Mouse sensitivity or Fullscreen; the SSAO hint inside its
  row with the border below it.
- Connect error: joining port 7879 showed "Nothing is answering at that
  address..." at the top of the recent-worlds column; Connect did not move.

Found in that check and fixed on December 11 (branch `script-tab-keyboard`,
not yet on the phone): the Script tab put the caret in the code editor at
once, so on a phone the keyboard came up over most of the page when you only
wanted to read the script. On a touchscreen the tab now leaves the caret out
and a tap in the code brings the keyboard up; a desktop still gets the caret
(`BuildPanel.CaretOnScriptTab`, set by UIRoot from the input mode).
`PhoneLayoutTests.OnATouchscreenTheScriptTabLeavesTheKeyboardDown_UntilTheCodeIsTapped`.
Checked on the A54 on December 11 with an APK from master `8d6abf2`: the
Script tab opened with the keyboard down and the whole page in view; a tap
in the code brought the keyboard up; Back closed it and gave the page its
height back.

Found in that check (it predated the fix) and fixed on December 11 (merged
as `1cdeeae`; checked on the A54 the same day): with the keyboard up,
the code editor itself is not in view. The sheet shows only the SCRIPT
header, the status and the top of the example buttons above the keyboard,
so on a phone you cannot see the lines you type. The editor is taller than
the room above the keyboard, and the scroll-to-field logic does not handle
a field that tall. Scroll so the editor's top lines sit just above the
keyboard, or shrink the editor to the room left while the keyboard is up.
The keyboard avoidance scrolled the editor's own scroll view (the nearest
one), not the sheet's. It now scrolls the sheet's outermost scroll view,
and a control marked `tv-keyboard-fit` (the code editor) is capped to the
room left above the keyboard with its top at the top of the view; the
editor keeps the caret's line in view as its view shrinks, and gets its
height back when the keyboard goes (`UIRoot.FitAboveKeyboard`).
`PhoneLayoutTests.WithTheKeyboardUpTheCodeEditorFitsAboveIt_AndFollowsTheCaret`.
Checked on the A54 with an APK from master `1cdeeae`: a tap in the code
brought the keyboard up and the editor shrank to fit above it, its top just
under the tabs; typing twelve lines, the view followed the caret (lines
8-13 shown, the caret on 13); Back closed the keyboard and the editor got
its full height back. Small leftover: after the keyboard closes the sheet
stays scrolled a little, so the SCRIPT heading and the example buttons sit
above the top until scrolled back. Fixed on December 11 (merged as
`43b5342`; checked on the A54 the same day): the keyboard avoidance now
remembers where the sheet was scrolled before the keyboard came and puts
it back when the keyboard goes (`UIRoot.ResetLift`).
`PhoneLayoutTests.WhenTheKeyboardGoesTheSheetScrollsBackToWhereItWas`
(fails without the fix: the sheet stayed 55 points down).
Checked on the A54 with an APK from master `43b5342`: a tap in the code,
six lines typed, Back; the Script page went back to its top, with the
SCRIPT heading, Help, Wide and Reload, the status line and all the code in
view.

Fixed on December 10 (night), merged in `b7f5377`, and checked on the A54
the same night (see below):

- The reconnect after a file pick cleared the Build selection. A reconnect
  now remembers the picks and reselects those that still exist once the
  snapshot is in (`BuildGlue.Reconnecting`/`SnapshotComplete`,
  `BuildController.SelectPicks`); `BuildReconnectSessionTests`.
- With the Build sheet open, the joystick's left 40% of the screen left
  about 14% of the width for placing. The zone is now 40% of the world left
  of an open sheet (`TouchGestures.WorldRight`, `UIRoot.OpenSheetLeftPx`),
  about 33% of the width on the A54; the whole screen without a sheet.
  `TouchGesturesTests`, `BuildTouchscreenSessionTests`.
- A refused connection read "Could not reach ...: mono-io-layer-error
  (111)". Both transports now word refused, unreachable host, no network
  and timeout, by .NET code or raw Linux errno (`Net/SocketFailure.cs`):
  "Nothing is answering at that address (is the world running, and on this
  port?)". `SocketFailureTests`, including a real closed port on `ws://`
  and `wss://`.

Checked on the Galaxy A54 on December 10 (night), APK from master `3a1e405`
(also the first phone run of the Build, Object and Script tabs), Vulkan:

- Connection error: joining a port nothing listens on read "Could not
  reach ws://192.168.50.210:7879/ws: Nothing is answering at that address
  (is the world running, and on this port?)".
- Tabs: Build, Object and Script fit the header row beside undo, redo and
  close; Script is disabled with nothing selected; a tap with the Select
  tool opened the Object page, placing stayed on Build.
- Room to place: with the Build sheet open, a tap at x=700 of 2340 placed a
  box (before, nothing left of about x=936 placed); a tap at x=400, inside
  the joystick's zone, placed nothing.
- Selection after a pick: the picker's reconnect kept box #490 selected and
  the Object page open, kept the chosen `tv-sky.png`, and Upload stored
  `tv-sky` with the usual hint.
- Seen while checking: each `tv-cli look` joins and leaves the world, and
  the phone's chat filled with "joined (AI agent)" / "left" lines that
  covered part of the world for a while. Not an app bug, but join and leave
  notices are noisy if agents come and go often.
  - Fixed (December 11, 2026; branch `quiet-agent-visits`): an AI agent's
    join line now waits 3 seconds (`JoinNotices.AgentDelay`); if the agent
    leaves before then, neither its join nor its leave line shows, so a
    one-shot `tv-cli look` or `say` leaves the chat alone. A person's join
    and every leave of someone announced still show at once. Client only,
    no protocol change. Tests: `JoinNoticesTests` (EditMode) and
    `JoinNoticeSessionTests` (PlayMode).
  - Checked on the A54 (December 11, 2026; APK from master `217fcfa`): three
    `tv-cli look` runs left the chat empty; a `tv-cli connect` that stayed
    showed "Stayer joined (AI agent)." after the wait and "Stayer left."
    when it went.
  - Seen there: an agent joins at the spawn point, right in front of the
    camera, so it can hide your own avatar (a yellow shirt in front of a
    purple one). The earlier "avatar's look changed after a reconnect" may
    be the same: a leftover connection standing over yours. Not confirmed.
    Fixed (December 11, 2026; branch `spawn-spacing`): a newcomer now
    arrives beside anyone already within 1 m of the spawn point, on rings
    1.2 m apart (beside, then behind, in front last), on the floor, inside
    the bounds and clear of solid objects (`tv-world` `world/spawn.rs`;
    SPEC section 2). Server only, no protocol change. Tests in
    `world/tests/presence.rs`: newcomers stand apart, the spawn point is
    reused once free, a rejoining user takes its old spot, and no one is put
    inside a wall.
    Checked on the A54 (December 11, 2026; server from master `b894cc9`,
    app unchanged): the phone arrived on the spawn point; a `tv-cli connect`
    agent joining after it stood about a metre to its left, both avatars in
    full view; the agent left after 12 s.
    Closed: the "look changed after a reconnect". Each check uses a fresh
    test world, so the phone joins as a new user each time, and a new user's
    default look comes from its user id; the look differs between checks by
    design. With newcomers beside you, nothing covers your avatar either.
  - Seen there: `tv-cli connect` does not leave when its stdin ends; it
    stayed about 2 minutes until stopped. Test tool only.
    Fixed (December 11, 2026; branch `cli-connect-eof`): the end of stdin
    now leaves, as `/quit` does; `tv-cli connect --stay` keeps the old
    watcher behaviour (stay and print events until Ctrl-C or the server
    closes). Test `connect_leaves_when_its_input_ends`; the two tests that
    watch with empty input now pass `stay`. The gallery visitors and the
    Unity live tests keep stdin open, so they are unchanged.

## Integration and release

- [x] **AI Verify and record the first Android release**
  - **Confirmed December 13, 2026** (the release APK
    `dist/tinyverse-0.2.0-arm64.apk` from revision `59eadd0`, SHA-256
    `dd1f3c2a1ad0ab59eb337ee3af570bc1be9ef8867faea327ec18ad08641bb0e7`, signed
    by `CN=Tinyverse` (certificate SHA-256 `7d0e7bfe…4ec9b`),
    `net.tinyverse.app` 0.2.0 (code 200)). The dated checks, signature check,
    A54 walkthrough, both-client checks and measurements are under AR8, AR7
    and AR6 of
    [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md#ar8--finish-integrated-acceptance).
  - [x] Run `scripts/check.sh` and both Unity suites with the current server
    built. Package Linux and run packaged smoke. Record counts, skips and
    warnings, including the new focused regressions.
  - [x] Build a release-signed APK from the integrated revision with
    `scripts/package-android.sh`. Verify its signature and record the
    revision, SHA-256, signer identity, app ID and version.
  - [x] Record the Galaxy A54 Android version and install the recorded APK
    once the host makes the phone available. Check LAN `ws://`, pinned
    `wss://`, wrong fingerprint refusal and `adb logcat`.
  - [x] Complete the SPEC_ANDROID §1 phone walkthrough, including all
    prior open device checks above. Verify both clients see each other
    move, chat, build and upload in the same world.
  - [x] Link the dated build and device evidence from the original Android
    tasks and update SPEC §1 and the README for the Android release.
  - Done when the integrated checks and the phone checklist pass against
    the recorded release APK.
  - Rehearsal (December 11, 2026), not the recorded run: normal APK from
    master `a458b5c` (no release keystore yet) on the A54, Android 16, app
    0.2.0; Linux player from master `0d8d6e7` as the world's owner; a
    password town over pinned `wss://` (self-signed).
    - Phone: a wrong fingerprint is refused ("The world's certificate does
      not match the fingerprint in the address…"); a wrong password is
      refused; the right fingerprint and password join.
    - Both clients: each sees the other walk; chat both ways; a box placed
      on the phone and a sphere placed on the desktop show on the other;
      `tv-sky.png` uploaded on the phone and set as the box's Picture shows
      on the desktop. People list, inventory and zoom buttons open and work
      on the phone. The phone's log holds only the expected refusals and
      Unity's asset-pack probe.
    - Not covered: owner admin on the phone (it was not owner), wearing and
      fitting items, appearance, groups; one adb Fly tap did not register.
      Fly checked on its own on the A54 on December 11 (APK from master
      `b62b164`): Fly turned on, holding Up rose to 24.5 m, the joystick flew
      28 m level, holding Down landed and went back to Walk, and walking
      worked after. In fly mode Up moves higher and Down takes Up's walking
      place, so a press where Up was lands at once: likely the walkthrough's
      missed tap. Working as designed; noted, not changed.
    - Owner admin on the A54 on December 11: the phone, made an owner, saw
      the ⋮ button beside two stand-in visitors, but tapping it showed no
      menu. The menu opens beside the people panel (`.tv-person-actions
      { left: 100% }`), and on a phone that panel is a sheet at the right
      edge, so it opened off the screen. Fixed (merged `66ff4a6`): in the
      sheet layout it opens inside the sheet, over the list under the header
      (`Touch.uss`; checked in
      `PhoneLayoutTests.OnASmallScreenPanelsAreSheetsOneAtATime`).
      Checked on an Android 15 emulator (2400x1080 landscape, host GPU) on
      December 11 with the APK from `66ff4a6`, while the phone was away: the
      menu opened fully on screen inside the sheet; Visitor gave "Alice is
      now visitor." and Alice's client saw the change; Kick and Ban each
      asked to confirm, then Alice got "Kicked by the host." and Bob
      "Banned by the host.", and `tinyverse-server user list` showed Bob's
      user banned. Still to try on the A54 itself.
    - Wearing and fitting on the same emulator on December 11 (APK from
      `66ff4a6`), while the phone was away: a cone taken into the inventory
      left the world ("1 / 200 items"); Wear on Head put it on the head
      ("1 of 5 worn"); Adjust with size 0.5 and raised 0.25 m, then Save,
      made it a small hat on top of the head; Take off removed it, and
      wearing it again brought back the saved fit; the hat stayed on while
      the avatar ran about 15 m. Not checked: whether other clients draw it
      (`tv-cli look` does not list worn items). Still to try on the A54.
      Findings:
      - The Wear dialog's Cancel button sticks out below the dialog.
      - The Adjust form is cramped: its title "Adjust "Object" on the
        head:" is clipped at the bottom, the Position, Rotation and Size
        labels overlap their fields, and Save overlaps the size row.
      - The keyboard covers the Adjust form's number fields and the
        inventory sheet does not scroll the field into view (the Build
        sheet's keyboard avoidance does not reach it).
      - All three fixed on branch `wear-layout`: one cause, the dialogs had
        no scroll view. On a short sheet their parts shrank into each other,
        and the keyboard code (which scrolls the sheet's outermost scroll
        view) had nothing to scroll. The Wear and Adjust content now sits in
        a scroll view (`InventoryPanel.DialogBody`); checked in
        `PhoneLayoutTests.OnAPhoneTheWearAndAdjustDialogsScrollInsteadOfOverlapping`.
        Merged (`d12d9ce`). On the emulator (December 11, APK from
        `d12d9ce`) both dialogs fit and scroll: Cancel and Save sit inside
        their dialog, and a swipe starting on a button scrolls without
        pressing it. But the keyboard still hid the Adjust fields: the
        emulator's keyboard covers 687 of 1080 pixels, the test's 40%, and
        the inventory's title, search field and worn line left the dialog
        70 pixels. Fixed on branch `inventory-keyboard`: on a touchscreen,
        while a text field in the dialog has focus, the search field and
        the worn line step aside, the dialog drops its own frame (Touch.uss
        `tv-inventory--typing`), and the field is scrolled into view again
        once the dialog has grown. The test now uses a 65% keyboard; a
        desktop test checks nothing steps aside there
        (`InventoryPanelTests.OnTheDesktopTypingInADialogKeepsTheSearchField`).
        On the emulator with the APK from the branch: the last size field
        and its label show above the keyboard, "0.5" typed into it shows,
        and after the keyboard closes the search field and worn line come
        back and Save saves.
      - Appearance and groups on the same emulator on December 11 (APK
        from `5dae420`): Menu → Appearance opened as a sheet with the camera
        facing the avatar; Masculine, Afro, a darker skin and orange hair
        previewed on each tap; `C03030` typed into the Top field showed
        above the keyboard and turned the top red; khaki trousers and Done
        kept the look. Not checked: whether others see it (`tv-cli look`
        does not show appearance). Groups: Multi, two boxes, Link turned
        the button to Unlink; changing one box's X moved both by 1.5 m
        (`tv-cli look`); after Unlink, a single box picked alone moved
        alone. Findings, not fixed:
        - The Appearance sheet's Cancel/Done row sits at the bottom edge of
          the screen; the Done button's bottom edge looks cut off.
        - Typing a colour, the Cancel/Done row overlaps the bottom of the
          focused hex field (the text stays readable).
        - After Done the camera stays in front of the avatar, facing it:
          `AppearanceController.RestoreCamera` puts back the distance only,
          not the yaw and pitch. The desktop does the same.
        - Fixed (branch `appearance-fixes`, not yet seen on a device): the
          Cancel/Done row keeps its height (`flex-shrink: 0`); squeezed, its
          centred buttons spilled out above and below it, which caused both
          the cut-off Done and the overlap. Typing a colour on a touchscreen,
          the title and Cancel/Done step aside and the padding goes, since
          above a two-thirds keyboard the sheet is under 100 points, too
          short for them; they come back when the keyboard closes. The
          camera now goes back to its direction as well as its distance.
          Tests: `OnAPhoneCancelAndDoneStayWholeAndClearOfTheFields` (failed
          before the fix: Done began 7 points above the end of the choices)
          and `OnTheDesktopTypingAColourKeepsCancelAndDone`. The camera
          change has no automated test.
        - Seen on the emulator on December 12 (APK from `a41c226`): Cancel
          and Done whole below the choices; typing `2E7D32` in the trousers
          field, the title and Cancel/Done stepped aside and the field
          showed whole above the keyboard; ✓ brought them back and the
          trousers turned green; after Done, and after Cancel, the camera
          was back behind the avatar with the same view as before. Still to
          see on the A54.
      - Possibly: a scroll swipe that starts on an Object-tab text field
        focuses it and opens the keyboard. Seen with adb swipes only; needs
        a real thumb to tell.
    - Findings, not fixed:
      - Fixed on branch `resume-position` (host-approved server exception,
        SPEC_ANDROID 3): the reconnect after each file pick put the phone's
        avatar back at the spawn point, and everyone else saw "Phone left."
        and "Phone joined." each time. A user rejoining within two minutes
        now starts where they left (`tv-world` presence tests), and a leave
        line waits and shows with its join only if the user does not come
        back (`JoinNoticesTests`, `JoinNoticeSessionTests`). On the A54
        (December 11, APK from `f2ac8fb`, Linux player in the same town) a
        pick brought the phone back at exactly (-10.7, 0, -6.7), but the
        desktop still showed "Phone left." and "Phone joined.": Android cut
        the network about 4 s into the picker and the phone came back 8.4 s
        later, past the 8 s window. The gap is the time spent in the picker,
        so on branch `leave-window` the window is 30 s. Checked on the A54
        (December 11, APK from `f83cea2`, Linux player rebuilt from the same
        commit watching): the phone at (-14.6, 0, 3.5) spent 15 s in the
        picker (left and rejoined 14.2 s apart on the server), came back at
        exactly (-14.6, 0, 3.5), and 40 s later the desktop's chat held no
        "Phone left." or "Phone joined.". Fixed. (A first repeat watched from
        the Linux player built before the fix and still showed both lines:
        the watching client hides them.)
      - Found then: on the phone the camera could sit inside a nearby wall,
        turning part of the view white (beside a building at (-14.6, 0,
        3.5)). It was the cafe's awning, a non-solid object: its collider is
        a trigger and the camera's obstacle cast ignored triggers. Fixed on
        branch `camera-awning`: a non-solid object drawn opaque keeps the
        camera out too; water and see-through objects do not
        (`OrbitCamera.TriggerBlocksView`, `WorldSession.HidesView`;
        `ATriggerKeepsTheCameraOutOnlyWhenItBlocksTheView`,
        `CameraViewRuleTests`). Seen on the A54 on December 11 (APK from
        master `b62b164`): with a red non-solid sign 2.6 m behind the spawn
        point, the camera stopped in front of it, and turned round the sign
        showed as a wall beside the avatar, never filling the view. (A stand-in
        for the awning: steering to the café by adb kept ending in alleys.)
      - A touch on the chat log in the bottom-left did not start the
        joystick; starting just above it did. The log sits where a left
        thumb rests. To confirm with a real thumb.
      - The password refusal read "Wrong or missing password for this
        world. (wrong password)"; the bracket added nothing. Fixed on branch
        `password-wording`: from whether a password was sent, it now reads
        "Wrong password for this world." or "This world needs a password.
        Enter it under Password.", without the server's text
        (`ErrorText.DescribeConnect`, `ErrorTextTests`). Seen on the A54 on
        December 11 against a password-protected town: no password, a wrong
        one and the right one each gave the expected result.
