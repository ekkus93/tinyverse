# Tinyverse for Android — TODO

Planned on December 9, 2026 at `9ec9c90`. Requirements are in
[SPEC_ANDROID.md](SPEC_ANDROID.md); section numbers below refer to it.

## Work order

```
A0 bare APK ──> A4 uploads, A5 lifecycle, A6 performance ──┐
A1 phone UI ──┐                                            ├──> AI integration
A2 movement ──┴──> A3 build by finger ─────────────────────┘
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

- [ ] **A0 Build an APK that joins a world and chats** (integration)
  - Owns `ProjectSettings/` (Android player settings), `Packages/` if
    needed, `Editor/BuildScript.cs` (`BuildAndroid`),
    `scripts/package-android.sh`, `Bootstrap/link.xml`, and the Bootstrap
    and Host glue that hides hosting on Android.
  - [ ] Get the application id and the phone's model and Android version from
    the host.
  - [ ] Player settings: IL2CPP, `arm64-v8a`, minimum API 26, newest target
    API, landscape only, Vulkan then GLES3, `INTERNET` permission
    (sections 2, 7).
  - [ ] `link.xml` for Google.Protobuf and `Tinyverse.Proto` (section 9).
  - [ ] Hide "Host a world" and skip window-fit and the command line on
    Android. The Linux client is unchanged.
  - [ ] `BuildScript.BuildAndroid` and `scripts/package-android.sh`: debug
    signing by default, release signing from the keystore and environment
    variables (section 11).
  - [ ] On the phone: install, launch, join a world on this PC over `ws://`
    on the LAN and over `wss://` with its fingerprint; chat both ways with a
    Linux client; a wrong fingerprint is refused.
  - Done when the checklist passes on the phone with `adb logcat` clean of
    exceptions, and the Linux suites pass.

## A1 — Phone-sized UI

- [ ] **A1 Scale the UI by density and fit it to a phone**
  - Owns `UI/Core/` (scaling, safe area, input-mode switch), the USS files,
    and the panel layout code in `UI/`. Shares `UI/Hud/Hud.cs` with A2: A1
    owns layout, A2 adds the control cluster.
  - [ ] Density-based `PanelSettings` scale; the desktop stays at its current
    size (section 6).
  - [ ] The input-mode switch (section 4.1) as a UI-side state the glue sets.
  - [ ] 48 dp minimum targets in touchscreen mode; safe-area insets.
  - [ ] Side sheets on screens under 600 dp tall; one panel at a time.
  - [ ] The HUD shortcut row (section 4.3) and the back button behaving as
    Esc.
  - [ ] The chat box and focused fields stay above the on-screen keyboard.
  - [ ] Device Simulator screenshots of every panel at two phone sizes, and
    Linux screenshots showing the desktop unchanged.
  - Done when every panel fits and is usable in the simulator at both
    sizes, the desktop screenshots match, and both suites pass.

## A2 — Moving and looking by finger

- [ ] **A2 Joystick, look, pinch, fly buttons and tap**
  - Owns new touchscreen input in `Avatar/` (a move source the joystick
    feeds), `Avatar/OrbitCamera.cs` (finger look and pinch),
    `World/TouchInput.cs` (`<Pointer>/press` alongside the mouse button),
    the control widgets under `UI/Hud/`, and the Bootstrap glue.
  - [ ] Floating joystick in the left 40%, running past 85% (section 4.2).
  - [ ] One-finger look and two-finger pinch zoom, ignoring fingers that start
    on UI.
  - [ ] Fly, Up and Down buttons; tap to sit and to touch objects.
  - [ ] Walking and looking at once with two fingers.
  - [ ] Tests with a simulated `Touchscreen`: joystick vectors, run
    threshold, look, pinch, tap versus drag, fingers on UI.
  - Done when the tests pass, both suites pass, and keyboard and mouse
    behave exactly as before.

## A3 — Build mode by finger

- [ ] **A3 Drive build mode with fingers** (after A1 and A2)
  - Owns `Build/` input and gizmo picking, `UI/Build/`, and the build glue
    in `Bootstrap/`.
  - [ ] List every key and modifier build mode uses, and map each to a
    toolbar button or gesture (section 5).
  - [ ] Tap to select and clear, the Multi toggle, drag to place.
  - [ ] Gizmo handles picked by screen distance with 48 dp targets in
    touchscreen mode.
  - [ ] Camera and joystick suspended during build gestures.
  - [ ] Tests with a simulated `Touchscreen` for selection, multi-select,
    each gizmo mode, placing, undo and redo.
  - Done when every build action can be done by finger in the simulator,
    the tests and both suites pass, and mouse building is unchanged.

## A4 — Uploads through the file picker

- [ ] **A4 Pick pictures and meshes with Android's file picker** (after A0)
  - Owns `Bootstrap/Plugins/Android/` (the Java picker), its C# wrapper in
    `Bootstrap/`, and the Android branch of the upload field in
    `UI/Build/BuildPanel.cs`.
  - [ ] Choose… opens the picker for PNG, JPEG and GLB; the file is copied to
    the cache, uploaded through the existing path, then deleted
    (section 8).
  - [ ] Cancelling the picker does nothing; an unreadable or oversize file
    shows the existing error.
  - [ ] On the phone: upload a picture and a mesh, and see both on the phone
    and on a Linux client.
  - Done when the phone check passes and the Linux path field is unchanged.

## A5 — Background and resume

- [ ] **A5 Survive the app going to the background** (after A0)
  - Owns the pause and resume glue in `Bootstrap/`.
  - [ ] Save settings on pause; reconnect on resume without asking again
    (section 7).
  - [ ] No screen sleep while in a world.
  - [ ] On the phone: switch apps for 10 seconds and for 5 minutes, lock and
    unlock the screen, and rotate between the two landscape directions; it
    comes back in the world each time.
  - Done when the phone check passes.

## A6 — Performance

- [ ] **A6 Mobile quality level and budget** (after A0)
  - Owns the URP Mobile asset and quality level (with the integration
    owner's agreement for `Assets/Settings/` and `ProjectSettings/`), and
    shader fixes in the modules that own the shaders.
  - [ ] The Mobile quality level and frame caps (section 10).
  - [ ] Water, terrain, ambient occlusion and the gizmo on Vulkan and GLES3.
  - [ ] Measure `town` and the 10,000-object benchmark on the phone; record
    fps, and report any budget missed.
  - Done when the measurements are recorded and nothing renders wrongly.

## AI — Integration and release

- [ ] **AI Integrate and release the first Android APK**
  - [ ] Merge everything; `check.sh`, EditMode, PlayMode, the Linux package
    and smoke pass.
  - [ ] A device checklist covering every in-scope item of section 1,
    walked through on the phone by the host.
  - [ ] Two-client check: the phone and a Linux client in one world, each
    seeing the other move, chat, build and upload.
  - [ ] A release-signed APK with its sha256 recorded.
  - [ ] Update [SPEC.md](SPEC.md) section 1 and the README for Android.
  - Done when the device checklist passes and the APK is recorded.

Hosting on the phone is out of scope (section 1) and has no task here.
