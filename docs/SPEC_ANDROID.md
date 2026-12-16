# Tinyverse for Android — Spec

Planned on December 9, 2026 at `c36a7ce` (release `v0.2.0`). The task list
is [TODO_ANDROID.md](TODO_ANDROID.md). This spec changes the order in
[SPEC.md](SPEC.md) section 1 ("Mac, Windows and mobile clients come later"):
Android comes first.

A word on names: in Tinyverse, *touch* already means touching a scripted
object (`on_touch`, `TouchController`, `ObjectInfo.touchable`). This spec says
**touchscreen** and **finger** for the input, and keeps *touch* for objects.

## 1. Goal and scope

An Android app that joins Tinyverse worlds hosted elsewhere and does
everything the Linux client does there, by finger, on a phone screen.

In scope for the first Android release:

- Connect by address, with a password, over `ws://` and over `wss://` with a
  pinned self-signed certificate; remembered worlds and tokens.
- Walk, run, fly, look and zoom; sit; touch scripted objects.
- Chat, the people list, owner admin (kick, ban, roles).
- Inventory, wearing and fitting, appearance.
- Build mode: place, select, move, rotate, scale, edit, delete, undo and
  redo, groups, scripts (the script editor with the on-screen keyboard).
- Uploading pictures and meshes picked with Android's file picker.
- Settings, including the view cube and zoom buttons.

Out of scope, later phases:

- **Hosting on the phone.** "Host a world" is hidden on Android. Hosting
  needs the Rust server cross-compiled for Android, a way to start it that
  Android allows, and a plan for Android stopping background apps. Planned
  December 14, 2026 as a separate app:
  [SPEC_ANDROID_SERVER.md](SPEC_ANDROID_SERVER.md). The client's Wi-Fi
  default, planned the same day, is in
  [SPEC_ANDROID_WIFI.md](SPEC_ANDROID_WIFI.md).
- Play Store publishing. The first release is a signed APK installed by hand.
- Tablets get the phone layout scaled up; no tablet-specific layout.
- Game controllers.

A phone is one more client, named `tinyverse-unity/<version>` like the Linux
one. Nothing changes on the server or in the protocol, with two exceptions the
host approved: meshes on December 9, 2026, and the rejoin place on December
11, 2026 (section 3).

## 2. Platform decisions

- **Toolchain:** the Android module of Unity 6000.6.11f1, already installed
  with its own SDK, NDK and OpenJDK. Nothing else to install.
- **Scripting backend:** IL2CPP (required for 64-bit ARM).
- **Architecture:** `arm64-v8a` only. Add `x86_64` only if a Chromebook or
  emulator target is wanted later.
- **Android versions:** minimum API 26 (Android 8.0, already in
  `ProjectSettings.asset`); target the newest API the Unity module supports.
- **Orientation:** landscape only (both landscape directions).
- **Application id:** `net.tinyverse.app` (chosen by the host on December 9,
  2026). It cannot change later without breaking updates.
- **Graphics:** Vulkan first, OpenGL ES 3 as the fallback, both through URP.
- **Permissions:** `INTERNET` only. The file picker needs no storage
  permission.

## 3. Frozen contracts and ownership

- No proto, `tv-world` or server change, with one approved exception
  (December 9, 2026, task A7): `ObjectUpdate` gained `optional string mesh =
  15`, a field added and nothing renumbered, with `ObjectPatch.mesh` in
  `tv-world` and the server copying it. It lets an edit set or clear an
  object's mesh, as `texture` already could (SPEC 22.2).
- A second approved exception (December 11, 2026): a user who rejoins within
  two minutes of leaving starts where they left, not at the spawn point
  (SPEC 2), because every file pick on a phone reconnects (Android blocks a
  backgrounded app's network). It is a rule inside `tv-world`'s `join` and
  `leave`; their signatures, `Command`, `Event` and the proto are unchanged.
  Extended (December 13, 2026, task AR9, approved by the host): the same
  quick return also wears again what the avatar wore, with its fits, and
  starts its worn scripts with `on_wear`. Same place in the code, same
  unchanged contracts.
- **No new assemblies.** Android code goes into the existing ones under the
  existing rules: `Avatar`, `Build`, `World`, `UI` and `Host` reference
  none of the others, and `Bootstrap` holds the glue. Platform checks are
  `Application.platform` at run time where tests need to reach both paths,
  and `#if UNITY_ANDROID` only where an Android-only API would not compile
  elsewhere. A task that finds it needs a new assembly stops and reports.
- The Java code of the file picker (section 8) lives under
  `Bootstrap/Plugins/Android/`. It is not a C# assembly.
- `ProjectSettings/`, `Packages/`, `Assets/Settings/` and the scene belong to
  the integration tasks (A0 and AI), as before.

## 4. Input on a touchscreen

### 4.1 Input modes

The client has two input modes: **desktop** (keyboard and mouse) and
**touchscreen**. The mode follows the last input used: a finger switches to
touchscreen, a key press or mouse move switches back. On Android it starts in
touchscreen mode. The Linux client stays in desktop mode unless a touchscreen
is used. Keyboard bindings stay active in both modes, so a Bluetooth keyboard
works on a phone.

In touchscreen mode the on-screen controls below are shown and hover-only
feedback (the hand cursor) is skipped.

### 4.2 Moving and looking

- **Move:** a floating joystick in the left 40% of the screen. It appears
  where the left thumb lands and follows it. Pushed past 85% of its radius it
  runs (the same as holding Shift). Released, it stops.
- **Look:** a one-finger drag anywhere else that is not on UI orbits the
  camera, the same as a right-drag with the mouse.
- **Zoom:** a two-finger pinch anywhere not on UI. The view cube and its zoom
  buttons stay as they are.
- **Fly, up, down:** a button cluster at the bottom right: **Fly** (toggles,
  as F), **Up** (held, as Space; jumps when walking), **Down** (held, as
  Ctrl). Up and Down show only while flying, apart from the jump. The
  cluster is two buttons tall, so it stays clear of the view cube on a
  short landscape screen: Fly at the bottom, and to its right Up above the
  place Down takes while flying. No button moves when flying starts or
  stops (December 13, 2026).
- **Sit and touch objects:** a tap (down and up within 0.3 s and 10 dp)
  does what a left click does. A tap on a seat sits; a tap on a touchable
  object touches it. Standing up is the existing stand-up button.

Joystick and look drags track separate fingers, so you can walk and look at
once. A finger that starts on UI belongs to the UI.

### 4.3 Shortcuts as buttons

Every keyboard shortcut a phone user needs gets an on-screen button in a HUD
row: chat (Enter), people (P), build (B), inventory, and menu (Esc). The
Android back button does what Esc does: it closes the top panel, or opens the
menu. The number keys 1–5 for build tools become the build toolbar
(section 5).

## 5. Build mode by finger

Build mode keeps its model (selection, gizmo, drag to place, undo history)
and changes only how it is driven:

- **Select:** tap an object. Tap empty ground to clear the selection.
- **Add to the selection:** a **Multi** toggle on the build toolbar replaces
  Shift+click (Ctrl is only the chord key for D, Z and Y). While it is on,
  taps add and remove.
- **Move, rotate, scale:** drag the gizmo handles as with the mouse. On a
  touchscreen the handles' hit areas are at least 48 dp, and the handle under
  the finger is picked by screen distance, not by an exact ray hit.
- **Drag to place:** a new object from the catalogue follows the finger and
  is placed when it is lifted, as a mouse drag does.
- **Cancel:** a second finger landing during a handle drag or a placement
  cancels it before anything is committed, as Escape does with the mouse:
  the object goes back where it was, or nothing is placed. Lifting the
  fingers afterwards does nothing. A touch the system cancels (Home, a call,
  an edge gesture) cancels the gesture the same way instead of committing it.
- **Every other key in build mode** (tools 1–5, delete, duplicate, undo,
  redo, snapping) gets a toolbar button. The first build task lists every key
  and modifier in `Build/` and `UI/Build/` and maps each one.
- While a build gesture is active, camera drags and the joystick are
  suspended, so a slip does not move the view.

## 6. Phone-sized UI

- **Scaling:** on a phone the UI scales by screen density, not pixels: the
  panel scale is `clamp(dpi/160, 0.75, 4)` times the user's UI-scale
  setting, so one UI point is about one Android dp. The desktop keeps its
  existing 1440×810 reference-resolution scale unchanged. Density scaling
  also applies on the desktop when forced with `--ui-dpi`, for testing.
- **Touch targets:** anything tappable is at least 48 dp square in
  touchscreen mode, whatever the UI-scale setting. Below 1 the setting
  shrinks text and icons, but the minimum sizes grow to 48 / setting points
  (a `tv-touch-sNN` class on the root sets `--tv-touch-min`), so hit areas
  stay 48 dp. The joystick, the Fly, Up and Down buttons and the tap slop
  are sized in dp, using the same density scale.
- **Safe area:** the HUD and panels stay inside `Screen.safeArea` (notches
  and rounded corners).
- **Panels:** on a screen less than 600 dp tall, panels open as full-height
  sheets from the side instead of floating windows, one at a time.
- **On-screen keyboard:** text fields (chat, connect, names, the script
  editor) use the system keyboard. The chat box and the focused field move
  above it while it is open.
- **Script editor:** usable with the on-screen keyboard. Its existing size
  limits stay. No code completion or syntax help is added.

## 7. Connecting and lifecycle

- The connect screen is the same, without "Host a world" and without the
  command-line options. The remembered-worlds list and tokens are stored as
  they are on Linux, under `Application.persistentDataPath`.
- Android can open Tinyverse world links with a `ws://` or `wss://` URL and
  the `/ws` path. Opening one fills the Connect address, including any
  certificate fingerprint or invite, and clears any password already in
  the form. The player presses Connect to join. If a connection is active
  or in progress, the link waits until the player returns to Connect.
  A QR scanner that shows the address as plain text can copy it for pasting.
- **Going to the background:** when the app is paused it saves settings. The
  connection is allowed to drop. On resume it reconnects with the same token,
  as after any lost connection, without asking again.
- The screen does not sleep while in a world, and may sleep on the connect
  screen.
- `ws://` to an address on the local network works: .NET sockets are not
  subject to Android's cleartext-traffic rules. A0 confirms this on a device.

## 8. Uploading pictures and meshes

On Android the build panel's path field is replaced by a **Choose…** button
that opens the system file picker (`ACTION_OPEN_DOCUMENT`) for PNG, JPEG and
GLB. The chosen file is copied into the app's cache folder and goes through
the existing upload path from there, so every rule (the size limits, formats
and names below) stays as it is. The copy is deleted after the upload.
Opening the picker clears the message about the last upload, even if the
pick is then cancelled, and a rejoin starts the upload field empty. The picker is a small
Java class under `Bootstrap/Plugins/Android/` with a C# wrapper in
`Bootstrap`; no third-party package.

**Meshes** (task A7, done on December 9, 2026; found during A4). Before A7
the panel's upload handled pictures only, and nothing in the panel could give
an object a mesh. Now, on Linux and Android alike:

- **Uploading.** A file that starts with the GLB magic (`glTF`) is a mesh.
  It is limited to `Limits.max_mesh_bytes`, 1 MiB; a picture (PNG or JPEG)
  stays limited to 512 KB. Both limits are checked before sending, and the
  server checks them again. On the Ack a mesh joins the mesh cache
  (`MeshAssets`) and a picture the picture cache. Names follow the same rules
  for both. A file the server refuses shows its reason once, in the panel.
- **Using.** The Properties section has a **Mesh** text field beside
  **Picture**. Typing a mesh's name sets the selected object's `mesh` through
  `ObjectUpdate.mesh` (section 3); emptying the field clears it, and the
  object is drawn as its primitive shape again. Undo and redo work as they do
  for Picture. It is a text field, not a list, because the protocol has no
  way to list a world's assets.
- **Choosing the file.** Linux keeps its path field. Android replaces it with
  **Choose…**, above. Both reach the same upload code.

Task A7 in the TODO.

## 9. Networking under IL2CPP

IL2CPP strips code it cannot see used. A `link.xml` keeps Google.Protobuf and
the generated `Tinyverse.Proto` types. A0 checks on a device that:

- binary protobuf frames round-trip;
- `ClientWebSocket` connects over `ws://` and `wss://`;
- the certificate-pinning callback in `Net/TlsWebSocket.cs` is called and
  refuses a wrong fingerprint.

## 10. Performance

- A **Mobile** quality level for URP: render scale 0.8, soft shadows off,
  one shadow cascade, ambient occlusion off, MSAA 2x. Android starts on it.
  Its renderer has no SSAO, so Settings hides the ambient-occlusion setting
  wherever the current pipeline has none to switch (December 13, 2026).
- Frame rate cap 60, and 30 when the battery saver is on.
- Budget, checked on the test phone: the `town` template at 30 fps or more,
  and the 10,000-object benchmark scene at 20 fps or more. Missing either is
  a finding to report, not a release blocker for this phase.
- Shaders (water, terrain, ambient occlusion, the gizmo) must compile and
  look right on Vulkan and GLES3.

## 11. Packaging

- `scripts/package-android.sh` builds a release APK through a new
  `BuildScript.BuildAndroid` in the `Editor` assembly. Output:
  `dist/tinyverse-<version>-arm64.apk` when release-signed, otherwise
  `-arm64-debug.apk` (or `-arm64-development.apk` for a development build),
  named by the certificate the APK actually carries. A debug build never
  replaces a release APK, and a failed build replaces nothing.
- **Version:** `versionName` is `bundleVersion` (for example 0.3.0).
  `versionCode` is derived from it as `major*10000 + minor*100 + patch`.
- **Signing:** with a keystore outside the repo, at
  `~/.config/tinyverse/android-release.keystore`, with its passwords read
  from environment variables. The keystore and its passwords are never
  committed or logged. Without them the script builds a debug-signed APK and
  says so.
- **Install:** `adb install -r`, or copy the APK to the phone and open it.

## 12. Testing

- EditMode and PlayMode suites keep running on Linux. Touchscreen logic is
  tested with the Input System's test fixtures and a simulated
  `Touchscreen` device. Layouts are checked in the editor's Device
  Simulator.
- Device checks run on the host's phone over USB with `adb`, from a written
  checklist like the M1 touchpad check, with `adb logcat` for logs.
- The Linux client must not change for keyboard and mouse users: both Unity
  suites, `check.sh`, the Linux package and smoke stay green at every merge.

## 13. Test device

The host's Samsung Galaxy A54: 64-bit ARM (Exynos 1380, Mali-G68, Vulkan),
1080×2340 at about 400 dpi, connected to this PC over USB. Its Android
version is read from the phone in A0. The phone is shared with other work,
so device steps wait until the host says it is free.
