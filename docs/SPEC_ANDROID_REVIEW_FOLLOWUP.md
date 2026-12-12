# Tinyverse Android Review Follow-up Specification

Based on the December 12, 2026 audit of `dea95c2`. This specification extends
the [Android specification](SPEC_ANDROID.md) and the [first review specification](SPEC_ANDROID_REVIEW.md).
Track implementation and acceptance in the [follow-up TODO](TODO_ANDROID_REVIEW_FOLLOWUP.md).

| Task | Audit reference | Required outcome |
| --- | --- | --- |
| AR1 | F1, D6 | A delayed upload reply cannot reopen a completed upload or display a second error. |
| AR2 | F2, AI reconnect position | The 30-second presence notice window works even across a delayed frame. |
| AR3 | F3, AI.1–2 | Unity tests and both package scripts accept a short temporary path in deep worktrees. |
| AR4 | F4, G2, D2 | A successful reconnect consumes its resume recovery window. |
| AR5 | F5, G3, D5 and AI.4 | A fresh release test world has a known touch-reactive fixture. |
| AR6 | G1, D4 and A6 | The recorded APK has comparable graphics measurements on both APIs. |
| AR7 | G3, G5, A3 and AI.4 | Finger building and the two unresolved thumb interactions have direct evidence. |
| AR8 | G4, AI | The integrated revision has a verified release APK and a completed Galaxy A54 walkthrough. |

Use scratch worlds for tests. Keep the application join-only with the existing
app ID, arm64 target, API 26 minimum and landscape modes. The existing protocol,
server rules, Unity assembly layout and Linux hosting are baseline contracts for
these repairs. The [previous review TODO](TODO_ANDROID_REVIEW.md) retains the
historical observations and device evidence.

## AR1 — Route late upload replies to the completed request

The Build panel owns the outcome of its upload request by sequence. A reply
received while the request is pending completes the panel once. An Ack can
populate the appropriate picture or mesh cache only while its upload is still
pending. A refusal received on time displays its reason in the panel. Timeout
and disconnect show the existing messages and release the upload controls.

A reply after timeout belongs to the settled request. Discard it before it
can reach the HUD toast, the retry or either cache. Keep the bookkeeping
bounded and scoped to the connection. Errors from other
requests and server notices still reach their existing handlers. The server's
commit-before-Ack contract applies to successful uploads.

**Acceptance.** Extend the fake-session timeout test to deliver an Error for
the first upload while a retry is pending. Check the toast count, panel
status, cache and controls before and after the retry's own Ack. Retain the
late-Ack, in-time refusal and disconnect cases. Cover an unrelated server
error and cleanup on connection teardown.

## AR2 — Enforce the presence notice deadline at event handling

A same-user return before the 30-second deadline cancels the pending leave
and its matching join. At or after the deadline, announce the expired leave
and then process the join by the normal human or agent policy. Base the
decision on the event time and stored deadline even when there has been no
intervening `Tick`. Every announcement should appear once. Preserve immediate
human joins, the three-second agent join delay and quiet one-shot agents.

**Acceptance.** Test a return just before, exactly at and just after the
deadline with no intervening `Tick`. Compare with a return after a `Tick` has
flushed the leave. Exercise network dispatch before notice ticking through
the session, and keep the short-return and agent-visit tests passing.

## AR3 — Respect a caller's temporary path throughout Unity packaging

`scripts/unity.sh`, `scripts/package-linux.sh` and
`scripts/package-android.sh` must honor an explicit `TMPDIR` and retain the
checkout's `tmp/` as the default. The Linux packager must preserve the override
when it invokes `unity.sh`. Prepare the directory before starting Unity and
report a path/setup error clearly if Unity cannot create the Bee IPC socket.
A typical override is a short git-ignored directory in the main checkout's
`tmp/` while the Editor opens a separate nested worktree.

**Acceptance.** Verify unset and explicit `TMPDIR` for all three entry points,
including the nested Linux invocation and a path with spaces. Run Unity tests
in an isolated worktree deep enough to reproduce the former IPC error, using
the short override. Confirm the Editor writes test results. Capture the
normal package and smoke evidence under AR8.

## AR4 — End resume recovery when its reconnect succeeds

Bind the existing 30-second resume recovery to the session and the reconnect
it was set up to recover. A successful reconnect clears that recovery. An
independent disconnection of the same session follows the normal disconnect
path even if it occurs before the old deadline. Preserve one automatic rejoin
for qualifying exhaustion before or shortly after resume, using the
remembered token and certificate pin. Expiry, deliberate Leave, kick, a world
switch and a new connection invalidate the earlier recovery. Surface authentication
and certificate failures through the existing UI and stop after a single fallback.

**Acceptance.** Drive `pause → resume while reconnecting → success → a second
failure inside the old window` and assert zero lifecycle rejoins for that
second failure. Keep the both-callback-orders, one-shot, expiry, short pause,
picker threshold, Leave, kick and switch cases. On the Galaxy A54, time a
local-network interruption so exhaustion occurs during a qualifying resume,
restore connectivity in time for the fallback, and observe one automatic
rejoin with the same identity. Record ordinary manual Recent worlds recovery
after the window as its own case.

## AR5 — Add a known scripted object to the walkthrough setup

Update [ANDROID_CHECKLIST.md](ANDROID_CHECKLIST.md) to place a clearly named
test object near spawn in the scratch `town` and give it
[`counter.lua`](../scripts/lua/counter.lua). The template's only scripted
object is the timer-driven clock sign. The setup should identify the fixture
and how to confirm it is running and touchable before handing over the phone.
An example for an existing object ID is
`tv-cli script set <object-id> scripts/lua/counter.lua` with the test world's
URL and token file supplied through the normal CLI options.

**Acceptance.** Validate setup in a fresh scratch world. Tap the fixture from
the A54 during AR8 and confirm one increment in the floating count and one
script chat line on both clients. Compare with a Linux click on the same
object. Keep the fixture in the walkthrough setup so future runs can recreate it.

## AR6 — Measure comparable phone scenes

Measure the `town` square and the 10,000-object benchmark layout on the
Galaxy A54 on Vulkan and GLES3. Use the fixed benchmark vantage at
`(0, 12, -90)` looking at `(0, 1, 10)` with a 70° field of view for the
10,000-object scene. Use Android's Mobile quality profile for the phone run
and record its actual resolution, render scale and MSAA. The prior
ground-level result is historical evidence for that viewpoint.

**Acceptance.** Record the APK revision and SHA-256, phone model, OS, actual
graphics API, power and quality settings, camera setup, sample duration and
measured fps per run. Document water, terrain, ambient occlusion behavior and
the owned-object Move, Rotate and Scale gizmos on both APIs. Compare `town`
with 30 fps and the benchmark with 20 fps. Apply the existing Android policy
for documenting budget misses. [Performance policy](SPEC_ANDROID.md#10-performance) · [Benchmark camera](../client/Assets/Tinyverse/World/Benchmark/SceneBenchmark.cs)

## AR7 — Close finger-build and thumb evidence gaps

Exercise the agreed Build key map in Device Simulator or use an explicitly
recorded host-approved substitution for A3. Record the A54 run with real
touches for Place versus Look, joystick suspension during a handle drag,
and second-finger cancellation. Include selection and clear, Multi, the
three gizmo modes, placement, duplicate, delete, undo and redo in the
rehearsal and phone evidence.

Use a real thumb to test a drag starting over the chat log, another in the
adjacent movement area, and a scroll starting on an Object-tab text field.
Record which gesture claims the starting touch. If the chat placement makes
movement difficult in ordinary use, adjust the layout or touch routing so
movement is reliably reachable while chat remains scrollable. If a scroll
opens the keyboard, distinguish a deliberate tap from a drag without losing
tap-to-edit. For each confirmed problem, add a focused regression and repeat
the real-thumb check on the candidate with the fix. [Earlier phone notes](TODO_ANDROID_REVIEW.md#L782)

## AR8 — Record the integrated Android release run

Build the server, run `scripts/check.sh` and both Unity suites, and run smoke
using the binaries extracted from the Linux package built at the candidate
revision. Record results, skips, warnings and the Linux package revision.
Build the release-signed APK from that revision with `scripts/package-android.sh`.
Verify the artifact's signature against the expected release signing certificate.
Record revision, SHA-256, signer certificate fingerprint, application ID,
version name and version code. Debug and emulator rehearsals document prior
coverage. Release acceptance uses the recorded APK.

When the host makes the shared A54 available, record the Android version,
install the recorded APK and complete the [Android device checklist](ANDROID_CHECKLIST.md).
Check LAN `ws://`, pinned `wss://`, wrong-fingerprint refusal, remembered
identity, and the app's logcat. In the same world verify both clients see
each other move, chat, build and upload. Include owner actions, inventory
wearing and fitting, appearance seen by the other client, groups, and the
remaining checks in AR4–AR7. A runtime change after device acceptance needs a
new artifact from the revised candidate and a recorded repeat of the affected
checks. Link the dated release evidence from the Android TODOs and record the
release status in [SPEC §1](SPEC.md#1-what-it-is) and the [README](../README.md).
