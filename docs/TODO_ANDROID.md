# Tinyverse for Android — TODO

Planned on December 9, 2026 at `c36a7ce`. Requirements are in
[SPEC_ANDROID.md](SPEC_ANDROID.md); section numbers below refer to it.

## Work order

```
A0 bare APK ──> A4 uploads, A5 lifecycle, A6 performance ──┐
A1 phone UI ──┐                                            ├──> AI integration
A2 movement ──┴──> A3 build by finger ─────────────────────┤
A4 uploads ──> A7 mesh uploads ────────────────────────────┘
```

- A0, A1 and A2 can start in parallel. A1 and A2 are tested in the editor
  and the Device Simulator; A0 needs the phone.
- A3 starts after A1 and A2 are merged: it uses both the toolbar layout and
  the touchscreen input.
- A4, A5 and A6 need A0's APK and the phone.
- Each Unity task runs in its own worktree. Each worktree holds about 2 GB
  of Unity `Library`, and the Android build cache adds more, so check free
  disk space before starting tasks in parallel.
- At every merge the Linux client stays green: `check.sh`, EditMode and
  PlayMode.
- Device steps need the host and the phone. Record evidence before ticking
  an item.

## A0 — Bare APK

- [x] **A0 Build an APK that joins a world and chats** (integration)
  - Owns `ProjectSettings/` (Android player settings), `Packages/` if
    needed, `Editor/BuildScript.cs` (`BuildAndroid`),
    `scripts/package-android.sh`, `Bootstrap/link.xml`, and the Bootstrap
    and Host glue that hides hosting on Android.
  - [x] Read the phone's Android version with `adb` once the host says the
    phone is free. The application id is `net.tinyverse.app`; the phone is a
    Galaxy A54 (SPEC_ANDROID 2 and 13).
  - [x] Player settings: IL2CPP, `arm64-v8a`, minimum API 26, newest target
    API, landscape only, Vulkan then GLES3, `INTERNET` permission
    (sections 2, 7).
  - [x] `link.xml` for Google.Protobuf and `Tinyverse.Proto` (section 9).
  - [x] Hide "Host a world" and skip window-fit and the command line on
    Android. The Linux client is unchanged.
  - [x] `AndroidBuild.Build` (`Editor/AndroidBuild.cs`) and `scripts/package-android.sh`: debug
    signing by default, release signing from the keystore and environment
    variables (section 11).
  - [x] On the phone: install, launch, join a world on this PC over `ws://`
    on the LAN and over `wss://` with its fingerprint; chat both ways with a
    Linux client; a wrong fingerprint is refused.
  - Done when the checklist passes on the phone with `adb logcat` clean of
    exceptions, and the Linux suites pass.
  - Done on the phone (ticked December 13, 2026, from later records): the
    A54 runs Android 16 (API 36). On the release APK, AR8's walkthrough in
    [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md) joined a pinned `wss://` world
    and a `ws://` world on the LAN, refused a wrong fingerprint, and
    exchanged chat with the Linux player; logcat showed only the refusals
    the walkthrough asked for. The Linux suites passed at each merge.
  - Progress (2026-12-09, `ad7b5d3`, merged at `d60f776`). The first APK is
    built; the phone steps are still open.
    - `AndroidBuild.Configure` sets `net.tinyverse.app`, IL2CPP for
      `arm64-v8a`, minimum API 26, the automatic target API, landscape only,
      Vulkan then GLES3, `INTERNET`, and versionCode from bundleVersion
      (0.2.0 is 200).
    - `ClientPlatform` turns off hosting, window-fit and command-line options
      on a phone.
    - The APK is release-signed from `~/.config/tinyverse/` and environment
      variables when they are set, else debug-signed.
    - `tinyverse-0.2.0-arm64.apk`: 58 MB, debug-signed, sha256 `2eecdecd…`
      (kept in `tmp/android/`). `aapt`: `net.tinyverse.app` 0.2.0 (200), sdk
      26, target 37, `arm64-v8a`, `INTERNET`, label "Tinyverse".
    - The build had 0 errors and 0 warnings, with shaders for Vulkan and GLES3.
    - Linux: EditMode 981/981; PlayMode 536 passed, 21 skipped.
    - No app icon yet. Added later (2026-12-09, `fc58353`, merged at
      `625f3f3`): an adaptive icon drawn from `scripts/appimage/tinyverse.svg`,
      the night sky behind and the world, house and orbit in front.
      `AndroidBuild.Configure` sets it (Unity 6.6 has only the adaptive kind).
      The APK holds `mipmap/ic_launcher_background` and `_foreground` at each
      density.
    - Latest APK (2026-12-09, from `625f3f3`, with A4, A5, A7, the touch
      follow-ups and the icon): 58 MB, debug-signed, sha256 `69fcb207…`, in
      the `a0-apk` worktree's `dist/`. Rebuild from master before the phone
      test.

## A1 — Phone-sized UI

- [x] **A1 Scale the UI by density and fit it to a phone**
  - Owns `UI/Core/` (scaling, safe area, input-mode switch), the USS files,
    and the panel layout code in `UI/`. Shares `UI/Hud/Hud.cs` with A2: A1
    owns layout, A2 adds the control cluster.
  - [x] Density-based `PanelSettings` scale; the desktop stays at its current
    size (section 6).
  - [x] The input-mode switch (section 4.1) as a UI-side state the glue sets.
  - [x] 48 dp minimum targets in touchscreen mode; safe-area insets.
  - [x] Side sheets on screens under 600 dp tall; one panel at a time.
  - [x] The HUD shortcut row (section 4.3) and the back button behaving as
    Esc.
  - [x] The chat box and focused fields stay above the on-screen keyboard.
  - [x] Device Simulator screenshots of every panel at two phone sizes, and
    Linux screenshots showing the desktop unchanged.
  - Done when every panel fits and is usable in the simulator at both
    sizes, the desktop screenshots match, and both suites pass.
  - Evidence (2026-12-09, `9d2d790`, merged with A2 at `24bb061`):
    - Density mode applies on a phone (`Application.isMobilePlatform`) or when
      forced with `--ui-dpi`. Its scale is `clamp(dpi/160, 0.75, 4) × UI-scale
      setting`. Otherwise the scale is exactly the desktop's 1440×810
      reference-resolution scale, proven equal by a unit test.
    - `UIRoot.InputMode` is set by `PhoneUiGlue` from the last input device;
      it puts `tv-touch` or `tv-desktop` on the root.
    - `Touch.uss` gives 48 dp targets, tested.
    - Safe-area insets go on the HUD, overlay and connect layers.
    - `SheetManager` gives one-at-a-time sheets for people, build, inventory
      and appearance; settings opens full screen.
    - `ShortcutRow`: chat, people, build, Items, menu. Back goes through
      `HandleEscape`, tested.
    - Keyboard lift is a pure function, tested with a fake provider.
    - New start-up options: `--input-mode`, `--ui-dpi`, `--ui-safe-area`.
    - Screenshots were Linux player shots under Xvfb, not the Device
      Simulator: 2400×1080 at 400 dpi, 1600×720 at 280 dpi with a safe area,
      and 1366×768 desktop.
    - Branch: EditMode 920/920; PlayMode 475 passed, 21 skipped.
    - Open: targets drop below 48 dp at the 0.75 UI-scale setting; the
      key-hint close button can still be tapped under the hidden hint; the
      Host screen is not adapted (phones do not host).
  - Follow-up (2026-12-09, `e89ee78` and `cf604cb`, merged at `625f3f3`):
    - Targets stay at least 48 dp at every UI-scale setting. In touchscreen
      mode below scale 1 the root gets `tv-touch-s75` to `tv-touch-s95`,
      which set `--tv-touch-min` to 48 ÷ setting (64 points at 0.75);
      `Touch.uss` uses the variable for every minimum. Text and icons still
      shrink, so the setting keeps its effect. Section 6 says so.
    - A hidden key hint and its close button take no taps
      (`HintLine.SetSuppressed`); the hint comes back with the keyboard.
    - Tested at every setting from 0.75 to 1.5. EditMode 999/999; PlayMode
      575 passed, 21 skipped (with the icon, below).
    - Phone check: at 0.75 nothing overflows a sheet, and targets feel as
      easy to hit as at 1.

## A2 — Moving and looking by finger

- [x] **A2 Joystick, look, pinch, fly buttons and tap**
  - Owns new touchscreen input in `Avatar/` (a move source the joystick
    feeds), `Avatar/OrbitCamera.cs` (finger look and pinch),
    `World/TouchInput.cs` (`<Pointer>/press` alongside the mouse button),
    the control widgets under `UI/Hud/`, and the Bootstrap glue.
  - [x] Floating joystick in the left 40%, running past 85% (section 4.2).
  - [x] One-finger look and two-finger pinch zoom, ignoring fingers that start
    on UI.
  - [x] Fly, Up and Down buttons; tap to sit and to touch objects.
  - [x] Walking and looking at once with two fingers.
  - [x] Tests with a simulated `Touchscreen`: joystick vectors, run
    threshold, look, pinch, tap versus drag, fingers on UI.
  - Done when the tests pass, both suites pass, and keyboard and mouse
    behave exactly as before.
  - Evidence (2026-12-09, `8e2e047`, merged with A1 at `24bb061`):
    - Gesture logic is the pure `TouchGestures` class, driven by
      `TouchscreenController`.
    - `ExternalAvatarControls` and `LayeredAvatarInput` add the joystick and
      buttons to the keyboard input without changing it.
    - Fingers are assigned on landing: on UI it is UI's; otherwise the left
      40% is the joystick and the rest look; two looking fingers pinch
      (`OrbitCamera.PinchBy`).
    - The joystick has a 56 dp radius, a 10% dead zone, and runs at 85%.
    - `TouchControls` holds Fly, Up and Down; Down shows only while flying.
    - Taps come from `TapDetector` (0.3 s, 10 dp) rather than
      `<Pointer>/press`, which would sit or touch on every drag.
    - The controls follow `UIRoot.InputMode` unless
      `TouchscreenModeOverride` is set; `TouchscreenModeSessionTests` cover it.
    - Branch: EditMode 917 passed, 8 skipped (0 skipped in my run); PlayMode
      487 passed, 21 skipped.
    - Open: the joystick and buttons are sized in pixels and have not been
      looked at on a device.
  - Follow-up (2026-12-09, `e89ee78`, merged at `625f3f3`): the joystick
    (56 dp ring and hit area), Fly, Up and Down (72 dp) and the tap slop
    (10 dp) now use the UI's own dp scale (`UIDensity.DpScale`, which
    honours `--ui-dpi` and the 0.75–4 clamp) instead of `Screen.dpi`.
    Tested at 160 and 420 dpi with settings 0.75 and 1.5. Still to judge on
    the phone: how they feel.
  - Combined run (`24bb061`):
    - EditMode 955/955.
    - PlayMode 528 total: 506 passed, 21 skipped, 1 failed. The failure is
      the flaky `WearingSessionTests.AWornItemAppears…`, which waits a fixed
      2 frames; it failed the same way before A1 and A2. All 9
      `WearingSessionTests` pass when run alone.

## A3 — Build mode by finger

- [x] **A3 Drive build mode with fingers** (after A1 and A2)
  - Owns `Build/` input and gizmo picking, `UI/Build/`, and the build glue
    in `Bootstrap/`.
  - [x] List every key and modifier build mode uses, and map each to a
    toolbar button or gesture (section 5).
  - [x] Tap to select and clear, the Multi toggle, drag to place.
  - [x] Gizmo handles picked by screen distance with 48 dp targets in
    touchscreen mode.
  - [x] Camera and joystick suspended during build gestures.
  - [x] Tests with a simulated `Touchscreen` for selection, multi-select,
    each gizmo mode, placing, undo and redo.
  - Done when every build action can be done by finger in the simulator,
    the tests and both suites pass, and mouse building is unchanged.
  - Evidence (2026-12-09, `6393874`, merged at `e82a492`):
    - Key map, also in `WorldSession.BuildTouchscreen.cs`:
      - Already had buttons: tools 1–5 (tool row), G (snap toggle), Ctrl+Z
        and Ctrl+Y (undo and redo).
      - New: Delete and Ctrl+D become a quick row of Delete and Duplicate,
        shown in touchscreen mode; Shift+click becomes the Multi toggle,
        shown on desktop too.
      - Gestures: click selects or clears becomes a tap; a left-drag on a
        handle becomes a finger drag; click to place becomes finger down
        for the preview, lift to place. Escape has no finger equivalent:
        lifting ends a drag, Undo reverts it.
    - `InputSystemBuildInput` makes the first lone finger the build finger,
      with A2's `TapDetector`. Taps select on lift only.
    - `GizmoGeometry.PickScreen` is pure: the nearest projected shaft, ring
      or plane within 48 dp × the dp scale. The uniform-scale handle's
      distance counts as half.
    - `BuildController.ClaimsFinger` keeps handle and Place-tool fingers
      from the camera; `TouchscreenController.Suspended` holds the camera
      and joystick still during a build gesture.
    - Branch: EditMode 974/974; PlayMode 555 total, 534 passed, 21 skipped.
      My re-run on the branch gave the same, with no warnings.
    - Open, to judge on the phone:
      - With the Place tool, a finger on the right 60% places rather than
        looks; switch to Select to look around.
      - Only one build finger, so no handle drag while holding the joystick.
      - The PlayMode tests step the controllers after `InputSystem.Update()`
        rather than over real frames, so the device checklist in AI must
        cover finger building.
      - No screenshots of the new buttons yet.

## A4 — Uploads through the file picker

- [x] **A4 Pick pictures and meshes with Android's file picker** (after A0)
  - Owns `Bootstrap/Plugins/Android/` (the Java picker), its C# wrapper in
    `Bootstrap/`, and the Android branch of the upload field in
    `UI/Build/BuildPanel.cs`.
  - [x] Choose… opens the picker for PNG, JPEG and GLB; the file is copied to
    the cache, uploaded through the existing path, then deleted
    (section 8).
  - [x] Cancelling the picker does nothing; an unreadable or oversize file
    shows the existing error.
  - [x] On the phone: upload a picture, and see it on the phone and on a
    Linux client. (Meshes need A7 first: the panel's upload path is
    picture-only on every platform.)
  - Done when the phone check passes and the Linux path field is unchanged.
  - Done on the phone (ticked December 13, 2026, from later records): D3 in
    [TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md) covered Downloads, cancelling,
    app switching, cache cleanup and an octet-stream GLB on December 10 (a
    cloud provider was skipped by the host's choice; the app is landscape
    only, so app switching stands for rotation). On the release APK, AR8's
    walkthrough showed `tv-test-picture.png` on the phone and on Linux and
    refused a 565 KB PNG.
  - Progress (2026-12-09, `00915f5`, merged at `274fc9f`). Built and tested
    in the editor; the phone check is still open.
    - Java: `TinyversePicker.androidlib` with its own manifest, so no
      `ProjectSettings` change. `TinyversePicker.pick` starts a translucent,
      unexported `PickerActivity`, which runs `ACTION_OPEN_DOCUMENT` for
      image/png, image/jpeg, model/gltf-binary and application/octet-stream.
    - The copy goes to `cache/tv-picked/<uuid>/<display name>` on a worker
      thread, capped at 1 MiB + 1 byte. `cleanStale` removes copies left by
      an earlier run.
    - C#: `IFilePicker` and `AndroidFilePicker` in `Bootstrap/`. The
      `AndroidJavaProxy` callback is posted to the main thread.
    - `WorldSession.Picker.cs` deletes the copy after every outcome: success,
      a refusal before or after sending, and the session ending. A second
      Choose… while the picker is open is ignored.
    - `BuildPanel.SetFilePickerMode` shows Choose… in place of the path
      field on Android only.
    - APK built from `00915f5`: 0 errors and 0 warnings. `aapt` shows
      `net.tinyverse.picker.PickerActivity` (not exported), and the dex holds
      the picker classes. Build a fresh APK from master for the phone.
    - 14 PlayMode tests with a fake picker.
    - The phone check must also cover:
      - a picture from Downloads and from a cloud provider such as Drive;
      - cancelling, and a file over 512 KB;
      - `cache/tv-picked` empty after the upload;
      - rotating or switching apps while the picker is open;
      - a GLB offered as application/octet-stream being listed.
    - Found: mesh uploads from the panel do not work on any platform; see
      A7.

## A5 — Background and resume

- [x] **A5 Survive the app going to the background** (after A0)
  - Owns the pause and resume glue in `Bootstrap/`.
  - [x] Save settings on pause; reconnect on resume without asking again
    (section 7).
  - [x] No screen sleep while in a world.
  - [x] On the phone: switch apps for 10 seconds and for 5 minutes, lock and
    unlock the screen, and rotate between the two landscape directions; it
    comes back in the world each time.
  - Done when the phone check passes.
  - Done on the phone (ticked December 13, 2026, from later records): D2 in
    [TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md) (December 10, A54): 10 s and
    5-minute pauses rejoined as the same user, lock and unlock rejoined by
    itself, both landscape rotations kept the connection, Wi-Fi loss gave up
    after 8 attempts and a later rejoin kept the identity, a killed paused
    app relaunched cleanly, and the screen stayed on in a world. AR4 in
    [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md) fixed and rechecked recovery
    after a reconnect, and AR8 saw a lock hours long resume and rejoin.
  - Progress (2026-12-09, `dcb8e5c` and `b20c9b0`, merged at `274fc9f`).
    Built and tested in the editor; the phone check is still open.
    - `AppLifecycle` in `Bootstrap/`; `Bootstrap.cs` forwards
      `OnApplicationPause` and `OnApplicationFocus` to it.
    - Pause: settings are saved, on every platform. Focus loss only saves;
      it never disconnects.
    - Resume, on a phone only:
      - in a world, after a pause of 3 s or more (`MinAway`, measured on the
        wall clock), the connection is forced to reconnect with its token,
        through the existing reconnect path;
      - if the connection gave up while away, `App.Rejoin` joins the last
        world again, but not after a kick or a Leave.
      - No prompts unless the certificate changed or the token was refused.
    - `Net`: one added method, `TinyverseConnection.ForceReconnect`.
    - Screen: `NeverSleep` in a world, `SystemSetting` elsewhere, on a phone
      only.
    - A pause that begins while the file picker is open needs 60 s
      (`MinAwayWhilePicking`) before it forces a reconnect.
    - Tests: 12 EditMode and 7 PlayMode (real server, acting as Android).
    - Open:
      - A forced reconnect waits the first 1 s backoff, so the avatar blinks
        out and back.
      - A pending reconnect backoff (up to 30 s) is not cut short on resume.
      - Tune both thresholds on the phone.
    - The phone check must also cover:
      - the screen staying on in a world;
      - killing the app while paused, then relaunching;
      - Wi-Fi off while away until the reconnect gives up (about 2 min).
  - Linux, after merging A4 and A5: EditMode 993/993; PlayMode 578 total,
    557 passed, 21 skipped; `check.sh` passes.

## A6 — Performance

- [x] **A6 Mobile quality level and budget** (after A0)
  - Owns the URP Mobile asset and quality level (with the integration
    owner's agreement for `Assets/Settings/` and `ProjectSettings/`), and
    shader fixes in the modules that own the shaders.
  - [x] The Mobile quality level and frame caps (section 10).
  - [x] Water, terrain, ambient occlusion and the gizmo on Vulkan and GLES3.
  - [x] Measure `town` and the 10,000-object benchmark on the phone; record
    fps, and report any budget missed.
  - Done when the measurements are recorded and nothing renders wrongly.
  - Done on the phone (ticked December 13, 2026, from later records): AR6 in
    [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md) measured the Mobile level
    (render scale 0.8, MSAA 2) on the A54: `town` at the 60 fps cap and the
    10,000-object benchmark at about 43 fps, on Vulkan and GLES3, both
    budgets met, and repeated on the release APK. Water, terrain and the
    gizmos look right on both APIs. SSAO is not available at the Mobile
    level, so Settings hides that option there (seen on the A54).

## A7 — Mesh uploads from the build panel

- [x] **A7 Upload GLB meshes and give objects a mesh, on Linux and Android**
  (after A4)
  - Found during A4: the build panel's upload is picture-only, and nothing
    in the panel sets `ObjectSpec.mesh` (section 8, SPEC 22).
  - Owns the upload code in `Bootstrap/WorldSession.Assets.cs`, the Mesh
    field in `UI/Build/` and its glue in `Bootstrap/`. Uses `World`'s
    `MeshAssets` as it is. Planned with no proto or server change; the
    Mesh field turned out to need one (below), approved by the host.
  - [x] A file with the GLB magic uploads as a mesh: the 1 MiB limit, the
    mesh cache on Ack, the same naming rules and errors.
  - [x] A Mesh field beside Texture sets the selected object's mesh (a name,
    or empty for the primitive shape), with undo and redo. It is a text
    field like Picture, not a list: the protocol has no way to list a
    world's assets.
  - [x] Tests on the fake server: a GLB upload under and over 1 MiB, a
    broken GLB, and setting, clearing and undoing an object's mesh.
  - [x] On the phone, after A4's device check: choose a GLB, upload it, put
    it on an object, and see it on the phone and on a Linux client.
  - Done on the phone (ticked December 13, 2026, from later records): D3 in
    [TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md) uploaded `tv-owl.glb` (949 KB),
    refused a truncated and a 7.6 MB GLB, and set, cleared, undid and redid
    Mesh on December 10. On the release APK, AR8's walkthrough put
    `tv-test-ting.glb` on a box seen on the phone and on Linux.
  - Done when both suites pass, Linux can upload and use a mesh from the
    panel, and the phone check passes.
  - Progress (2026-12-09, `318409f` and `f8f3446`, merged at `3a6e236`).
    Built and tested on Linux; the phone check is still open.
    - Uploads: `ImageUploadRules.IsGlb` (the `glTF` magic) sends a mesh with
      the 1 MiB limit (`MaxMeshBytes`); on Ack it goes to `MeshAssets`. A
      file the client cannot read says so. The panel's wording now says
      PNG, JPEG or GLB. Android's Choose… reaches the same code.
    - Contract change, approved 2026-12-09: `ObjectUpdate.mesh = 15`
      (added only); `tv-world`'s `ObjectPatch.mesh`, checked like the mesh
      at create; stored and broadcast like `texture`. SPEC 21.2, 22.2, 22.3
      and AGENT_API updated.
    - Client: `ProtoConvert` and `BuildMath.SameState` carry the mesh; a
      Mesh field beside Picture goes through `EditSelected`, so undo and
      redo work as for Picture. `ObjectRegistry` now redraws an object, and
      refreshes its collider, when its mesh changes, not only its shape:
      before, a mesh could be set only at create, so a changed mesh was
      never drawn.
    - Tests: Rust (set, clear, a refused name, a restart); 9 upload and 4
      Mesh-field PlayMode tests on the fake server; real-server tests that
      upload a GLB, and that set it through the panel and see it drawn; an
      `ObjectRegistry` test. `check.sh` passes; EditMode 996/996; PlayMode
      571 passed, 21 skipped.
    - Not done: `tv-cli update --mesh` (it has no `--texture` either).
    - Phone check: a real `.glb` from Downloads and from Drive; one between
      512 KB and 1 MiB is accepted; one over 1 MiB and a broken one show
      errors; typing its name in Mesh changes the object, clearing it brings
      the shape back, and undo and redo work.

## AI — Integration and release

- [x] **AI Integrate and release the first Android APK**
  - **Confirmed December 13, 2026** (the release APK
    `dist/tinyverse-0.2.0-arm64.apk` from revision `59eadd0`, SHA-256
    `dd1f3c2a1ad0ab59eb337ee3af570bc1be9ef8867faea327ec18ad08641bb0e7`, signed
    by `CN=Tinyverse` (certificate SHA-256 `7d0e7bfe…4ec9b`),
    `net.tinyverse.app` 0.2.0 (code 200)). The dated checks, signature check,
    A54 walkthrough, both-client checks and measurements are under AR8, AR7
    and AR6 of
    [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md#ar8--finish-integrated-acceptance).
  - **Release candidate of December 14, 2026:** AF1–AF7 and A1–A7 on master
    `309f596` (gate on `8b121fd`), APK SHA-256 `a10aa041…af87`, signed with
    the new release key `a9f4145a…ff8a` (the December 13 key's password was
    lost; see the signing guide's key history). Gate, A54 checks, reconnect
    and scripted-touch evidence:
    [ANDROID_RELEASE_CANDIDATE_2026-12-14.md](ANDROID_RELEASE_CANDIDATE_2026-12-14.md).
  - [x] Merge everything; `check.sh`, EditMode, PlayMode, the Linux package
    and smoke pass.
    Linux package and smoke from master `84c2195` (December 12, 2026): the
    package built clean (`tinyverse-linux-x86_64.tar.gz`, sha256
    `299b9530a091e815bc73f35445e8688868008bd1ad49fb37226009e25fdf0a15`);
    unpacked, its own `bin/tinyverse-server` hosted a fresh world and its
    `bin/tv-cli smoke --owner-token-file` passed 23 of 23, admin included.
    The code is that of `99b23b7`, whose EditMode (1,059 of 1,059) and
    PlayMode (642 passed, 0 failed, 18 skipped) runs passed; only docs
    changed since. Left open until the release revision, which the review's
    AI repeats these on.
  - [x] A device checklist covering every in-scope item of section 1,
    walked through on the phone by the host. The checklist is
    [ANDROID_CHECKLIST.md](ANDROID_CHECKLIST.md) (drafted December 12, 2026).
    Walked on December 13, 2026 on the release APK, driven over adb by
    Claude with the host's approval rather than by hand. The items that need
    two fingers at once rest on AR7's real-hand session on the same client
    code. See AR8.
  - [x] Two-client check: the phone and a Linux client in one world, each
    seeing the other move, chat, build and upload.
    Done on an emulator on December 12, 2026, while the phone was away: the
    APK from `a41c226` on an Android 15 emulator and the Linux player from
    the same revision (under Xvfb, driven with `xdotool`) in one `town`.
    Each saw the other join and move; chat arrived on both under the
    sender's name; the emulator's cone and box showed on Linux and Linux's
    sphere on the emulator; the emulator picked a PNG with Android's file
    picker, uploaded it and put it on its box, and Linux uploaded a PNG by
    path onto its sphere, and each saw the other's picture. The file pick
    reconnected the emulator, which came back at the same spot with its
    selection kept. Repeated on the A54 with the release APK on December 13,
    2026 (AR8). Noticed, not fixed:
    - On the Connect screen, while the "Enter the address of a world" error
      shows, the RECENT WORLDS heading is drawn over the help line under it
      (seen on the emulator; the desktop not checked). Fixed (branch
      `connect-overlap`): the hint was pinned 56 points from the column's
      top; it now follows the heading in the flow. The phone layout test
      `OnAPhoneAConnectErrorLeavesTheConnectButtonWhereItIs` checks the
      heading lies below the error and the hint below the heading (before
      the fix the hint began 44 points above the heading's end). Seen on the
      emulator on December 12 (APK from `2ac171b`): the error, the heading
      and the hint lay one below the other. Still to see on the A54.
    - The "That is outside the world bounds." notice is drawn over the top
      of the Build sheet, across its SHAPE heading. Fixed (branch
      `toast-over-sheet`): with a sheet open, toasts are centred in the
      world left of it (`UIRoot.UpdateToastRoom`) and are no wider than
      that room (`Touch.uss`). Checked in the phone layout test
      `WithASheetOpenToastsShowLeftOfIt_NotOverIt`. Seen on the emulator on
      December 12 (APK from `2ac171b`): the notice showed whole left of the
      sheet, but now over the shortcut buttons, which wrap onto a second
      line under the status bar beside a sheet. Fixed (branch
      `toast-below-status`): with a sheet open the toasts also start below
      the status bar (`UIRoot.UpdateToastRoom`); the same test, now on a
      790x590-point screen where the status bar shows beside the sheet,
      checks it (before the fix the notice began at 57 points, the buttons
      ended at 102). Seen on the emulator on December 12 (APK from
      `99b23b7`): with the Build sheet open, "That position is outside the
      world bounds." showed whole, left of the sheet and below the shortcut
      buttons, all of which stayed in view. Still to see on the A54.
    - Linux's message arrived as "hello from iinux" for "Hello from Linux";
      most likely `xdotool` typing under Xvfb, since the emulator's text
      arrived exactly. A real keyboard would settle it.
    - One Place tap on the emulator made no box; the next one did. Seen once.
  - [x] A release-signed APK with its sha256 recorded.
  - [x] Update [SPEC.md](SPEC.md) section 1 and the README for Android.
    Done December 12, 2026: SPEC.md section 1 names the Android app in its
    goals (joining only, no hosting); the README covers building and
    installing the APK, signing, the touchscreen controls and the Android
    limitations. Revisited December 13, 2026: the README names the confirmed
    0.2.0 release with its SHA-256 and signer.
  - Done when the device checklist passes and the APK is recorded.

Hosting on the phone is out of scope (section 1) and has no task here.
