# Tinyverse Android Review Specification

Proposed from the December 9, 2026 audit at `e03905c`. This follows
[SPEC_ANDROID.md](SPEC_ANDROID.md) and [TODO_ANDROID.md](TODO_ANDROID.md).
Implementation and acceptance are tracked in
[TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md).

| Finding | Required outcome | Original tasks |
| --- | --- | --- |
| D1 | Native keyboard Done or Send submits chat once. | A0, A1, AI |
| D2 | A reconnect that exhausts its retries around resume can rejoin the remembered world. | A5, AI |
| D3 | Focused fields and Upload stay reachable in short Build sheets. | A1, A3, A4, A7 |
| D4 | Android uses the specified quality settings and frame targets, with measured device results. | A6 |
| D5 | A pinch across the joystick boundary zooms while intentional walking and looking still work. | A2 |
| D6 | An upload refusal appears once and the panel becomes usable again. | A4, A7 |
| D7 | The Android spec reflects the approved mesh field, upload limits and protocol change. | A7 |
| D8 | A failed native file copy leaves no temporary file or directory. | A4 |

The audit baseline passed 1,030 Rust tests, 999 EditMode tests, 575 PlayMode
tests and 23 current-server loopback smoke checks. The saved phone captures
and debug APK provide partial device evidence. The separate `fix-chat-done`
worktree has unmerged changes for D1, D2, D3 and D6. Use those changes as
candidates and verify them on the integrated revision. Keep Android
join-only with the existing app ID, arm64 target and minimum API 26.
Preserve Linux controls and hosting and the approved additive mesh
protocol. Use scratch worlds for acceptance.

## D1 — Submit chat with the native keyboard

The Galaxy A54 capture shows the native keyboard closing while a typed
message stays in the chat input. Chat currently submits through Return or
Keypad Enter. Route native Done and Send through the same submission path.
If the keyboard and the input system both deliver a completion for the
same draft, send one message. Keep the selected channel, trimming and
length limits. Preserve the draft when the keyboard is dismissed or loses
focus. Keep existing desktop keyboard behavior.

**Acceptance.** Cover native completion, dismissal, empty input, duplicate
completion and desktop Enter in focused UI tests. On the phone, send through
the native keyboard and verify the message appears once on the Linux client.
Send a reply from Linux and verify it on the phone.

## D2 — Recover from reconnect exhaustion around resume

The current resume callback can observe a session in Reconnecting. If that
session reports exhaustion on a later frame, the app falls back to Connect
without trying the remembered world again. Associate deferred recovery with
the session that was active at pause. Allow one bounded rejoin when its
retry attempts exhaust around a qualifying resume. Reuse the saved session
token and certificate pin. Clear recovery when the player leaves, is
kicked, switches worlds or starts a new connection. Surface authentication
or certificate errors through the existing prompts.

**Acceptance.** Exercise exhaustion before and after resume, healthy short
pauses, successful reconnect, the picker pause threshold and the recovery
deadline. Prove that an intentional Leave or kick cannot trigger a rejoin.
On the phone, check short and five-minute pauses, lock/unlock, both landscape
directions, screen-awake behavior in a world, and recovery after restoring
Wi-Fi following retry exhaustion. Record the outcome of killing and
relaunching the paused app, including access to the remembered world.

## D3 — Keep short sheets usable

Reducing the Build sheet height for the keyboard can leave the focused field
outside the scroll viewport. Scroll focused fields into view after layout
and let the phone selection bar scroll with the sheet where needed. Restore
normal layout when the keyboard closes. Keep the target and its relevant
actions reachable while typing in names, Picture, Mesh and the script editor.
Reserve room for Upload when its status wraps. Preserve the 48 dp target
minimum and safe-area behavior at the supported UI scales.

**Acceptance.** Test focus movement and keyboard closure in a short sheet
and verify Upload remains fully visible with long success and error messages.
Record Device Simulator captures of the panels at two phone sizes, including
the Build toolbar and focused fields. Compare with matching Linux desktop
captures. On the Galaxy A54, compare sheet fit and reachability at scale
0.75 and 1 with the actual keyboard.

## D4 — Configure and measure Android rendering

Configure the Mobile URP level for 0.8 render scale, one shadow cascade,
soft shadows and ambient occlusion off by default, and 2× MSAA. Request a
60 fps target on Android and 30 fps under battery saver. Apply the correct
target when the app starts and after the active power mode changes. Keep
the Linux frame target and render settings.

**Acceptance.** Check the configuration and power-mode transitions, then
run the Galaxy A54 on Vulkan and GLES3. Verify water, terrain, the intended
ambient occlusion behavior and the build gizmo on both APIs. Measure the
`town` template against 30 fps and the 10,000-object scene against 20 fps.
Record the APK digest, phone and OS, API, quality and power settings, scene,
sample duration and measured fps. Report any budget miss under the existing
A6 policy. The graphics checks and measurements are required for sign-off.

## D5 — Resolve cross-zone pinch and preserve build gestures

The left 40% can claim a joystick finger before a second finger establishes
a pinch. Define the gesture priority so a pinch starting in that area can
zoom without moving the avatar. Preserve intentional joystick-plus-look and
keep fingers that start over UI assigned to UI. Exercise both touchdown
orders, gesture transitions and release so the camera and movement settle
cleanly. Preserve finger build actions and desktop mouse building.

A3 maps Escape cancellation to lift followed by Undo, which commits the
drag first. For finger building, either provide cancellation before commit
or record explicit acceptance of the existing workflow and update the key
map. Verify the chosen behavior in the simulator and on the phone.

**Acceptance.** Feed simulated cross-zone pinches and joystick-plus-look
gestures and assert zoom, orbit and movement independently. In actual
device frames, confirm select and clear, Multi, each gizmo, placing,
duplicate, delete, undo and redo. Record Place versus Look behavior and
joystick suspension during a handle drag.

## D6 and D8 — Route upload refusals once and clean picker files

Register the upload's assigned request sequence with the session error
handler. The panel owns matching refusals and clears its busy state after
success, refusal, timeout or disconnect. Keep the current choice on picker
cancel. Preserve the existing commit-before-acknowledgement behavior and
place accepted bytes in the correct image or mesh cache.

Cover the Java provider open, read, close and partial-write paths in one
cleanup lifetime. Delete a failed copy and its per-choice cache directory.
Close open handles and return one outcome so Choose can run again.

**Acceptance.** Assert one panel error with no duplicate toast on a
matching refusal. Force a provider exception when opening a document and
a failure after a partial copy, verify cleanup and show that a later pick
succeeds. On the phone, exercise Downloads and a cloud provider, cancellation,
rotation or app switching while Choose is open, invalid and oversized
files, cache cleanup and a GLB offered as `application/octet-stream`.
Verify a picture and mesh from both clients. Include a GLB between 512 KiB
and 1 MiB, and verify mesh assignment, clear, undo and redo.

## D7 — Reconcile the Android spec with A7

Update the Android spec to record the approved exception
`ObjectUpdate.mesh = 15`. Document the Mesh text field, empty-name clearing,
512 KiB picture and 1 MiB GLB caps, and the Linux path field and Android
Choose entry points. Keep the dated A7 approval and align the remaining
acceptance wording with the implemented contract.

## Integrated acceptance

Run the Rust gate, Linux Unity suites and current Linux package smoke from
the integrated revision. Build an APK from that revision and record its
SHA-256, signing identity, app ID and version. Use the release-signed APK
for final device acceptance. Record the Galaxy A54 Android version when
the host makes the phone available.

Walk through SPEC_ANDROID §1 on the phone, including a LAN join over
`ws://`, a pinned `wss://` join and refusal of a valid-format but
mismatched fingerprint. Check `adb logcat` for app exceptions and verify
both directions of movement, chat, building and uploads with a Linux
client. Record the result against the APK digest, then update the original
Android checklist, SPEC §1 and README with the dated release evidence.
