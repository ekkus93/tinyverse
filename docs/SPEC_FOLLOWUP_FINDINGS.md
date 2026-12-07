# Tinyverse Follow-up Findings Specification

Status: proposed, 2026-12-06. Work is tracked in
[TODO_FOLLOWUP_FINDINGS.md](TODO_FOLLOWUP_FINDINGS.md).

## 1. Scope and baseline

This plan covers what was found while carrying out
[TODO_REVIEW_FOLLOWUP.md](TODO_REVIEW_FOLLOWUP.md), up to the integration
branch `followup-wave2` (`1f3439d`: U2, P1 and the G1 profiling test on top of
`master` `5ad1105`). It has three parts:

- **Rendering performance (§2–§4).** What the G1 profiling run found. G1 in
  TODO_REVIEW_FOLLOWUP stays the acceptance item for 60 fps; this plan holds
  the work that gets there.
- **Known limits (§5).** Behaviour accepted while building U2, P1, P2 and E1
  that is safe today but worth tightening.
- **Test coverage (§5.4).** Paths found to have thin or no tests during a
  coverage review on 2026-12-06.
- **Small clean-ups (§6).** Minor items raised in earlier reviews and not yet
  done.

| Id | Finding | Tasks |
| --- | --- | --- |
| F1 | The performance test renders every frame twice | H1 |
| F2 | A per-object `_UseTex` value stops all batching | B1 |
| F3 | Textured, model and glass objects still draw one by one | B2, B3 |
| F4 | No qualifying measurement setup after the reboot | H2 |
| K1 | The world pauses during a scripted inventory save | L1 |
| K2 | A store job that never reports back stalls uploads or the world | L2 |
| K3 | The whole world is cloned for each scripted inventory move | L1 |
| K4 | A timed-out guarded delete gives a misleading message | L3 |
| K5 | U2's error mapping matches server text | L3 |
| K6 | Fixed waits and an unshown failure in U2's tests | L4 |
| K7 | The live asset test uses one model and adds two minutes | L5 |
| K8 | The SIGTERM test failure was not reproduced | L6 |
| K9 | Unscripted inventory moves and worn-script paths have no storage-fault tests | V1 |
| K10 | Old-server compatibility is tested only against fakes | V2 |
| K11 | The `tvagent` library has no tests of its own | V3 |
| K12 | The Lua pattern port is not compared with real Lua | V4 |
| C1–C4 | Test hooks, a duplicate-batch leak, hook placement, picture framing | C1 |

Preserve the frozen contracts (proto schema, `tv-world` public types, Unity
assembly layout); any change to them goes through the coordinator first, as
U1 did. Keep scratch worlds, logs and measurements in the repository `tmp/`.

## 2. The measurement harness — F1, F4

**F1. Double rendering.** `ScenePerformanceTests` gives its camera a target
texture and leaves it enabled (`ScenePerformanceTests.cs:92`), so Unity renders
it at the end of every frame, and the test also calls `cam.Render()`
(`:107`). G1 counted 2.00 camera renders per frame against 1.00 in the player,
so about half of the recorded R7.3 figure (464.83 ms mean) was the harness. The
"CPU 228 ms" figure timed one of the two renders.

Required: the benchmark renders the scene once per frame, as the player does,
and records how many camera renders happened per frame so a regression of this
kind is visible. Keep the warm-up and sample lengths (120 and 900 frames),
the scene (10,000 objects, six shapes, five materials, ground 512 m) and the
view (1280×720, 4× MSAA, 70° camera). Record mean, median, p95, p99, maximum,
the count of frames over 16.7 ms, draw calls and SetPass calls. The R7.3 figure
stays in the history, marked as a double-render measurement.

**F4. Measurement setup.** The console display `:0` used for R7.3 is gone
after a reboot; on the RDP display `:10`, OpenGL is llvmpipe (software) and
must never be used for a verdict. G1 measured the AMD GPU through Vulkan
(`-force-vulkan`, RADV RENOIR), where GPU time is not reported
(`FrameTimingManager` returns 0). Required: decide and document one qualifying
setup, preferably a Linux player build on a physical display with the AMD
driver, else the editor on Vulkan. Every benchmark run records the renderer
and device name and refuses to report a verdict on a software renderer. The
60 fps verdict in G1 uses that setup on a quiet machine (no other Unity or
cargo process), with the load recorded.

## 3. Batching ordinary objects — F2

**Cause.** `ObjectRegistry.ApplyProperties` (`ObjectRegistry.cs:390-400`) puts
`_UseTex` (and, for pictures, `_MainTex`) into every renderer's
`MaterialPropertyBlock`. `_UseTex` is declared in `UnityPerMaterial`
(`Prim.shader:42-51`), not in the instanced buffer `PrimProps` (`:57-60`, which
holds `_PrimColor` and `_Highlight`), so Unity draws each renderer on its own.
The comment above `ApplyProperties` says the opposite. With blocks that set
only the instanced properties, G1 measured 8,099 → 1,665 draw calls, 8,003 → 93
SetPass calls, and a single-render frame of 143 ms → 15.1 ms mean (900 frames:
median 14.45, p95 19.8, p99 21.3, 137 frames over 16.7 ms).

**Required.**
- An object without a picture carries a block with only `_PrimColor` and
  `_Highlight`, so objects of one shape and material batch together.
- An object with a picture is drawn with a material that holds the picture
  (`_MainTex` set, texturing on), shared by every object with the same picture
  and material kind, so objects sharing a picture batch together. These
  materials are created from the existing material assets (no unreferenced
  shader may be stripped), cached by picture and material kind, released when
  no object uses them, and rebuilt when a picture is reloaded.
- A model (mesh asset) with its embedded image follows the same rule.
- The colour still tints a picture; highlight, selection outline, glass,
  two-sided materials, shadow settings and remote edits behave as now. Picture
  refresh (`RefreshTexture`) and mesh refresh (`RefreshMesh`) still update the
  drawn objects.
- The comment matches the code.

**Acceptance.** A test counts draw calls (or batches) for a scene of identical
plain objects and shows they batch; tests show a picture and a model still draw
textured, a colour change and a highlight still show, and a picture reloaded
later replaces the old one. The existing picture, model and live-asset tests
pass. Measure with H1's harness under §2's setup.

## 4. What remains after batching — F3

After F2, about 1,665 draws remain in the benchmark scene, mostly glass, which
URP sorts back to front, and every textured or model object is still a draw of
its own per picture. G1 measured p95 near 20 ms, so 60 fps over the whole
interval is not yet met.

Required, in order, each measured before the next:
1. **Settings check.** `PC_RPAsset` requires a depth texture
   (`m_RequireDepthTexture: 1`). Find what needs it (and whether SSAO or another
   feature is on) and turn off what the client does not use, without visible
   change.
2. **Glass.** Reduce transparent draw cost: for example draw glass in a
   dedicated pass grouped by distance bands, or another approach that keeps
   glass looking right from the benchmark camera and in the review pictures.
3. **Instanced drawing, only if still needed.** A custom path that draws
   plain objects per shape and material with `Graphics.RenderMeshInstanced` or a
   BatchRendererGroup. Picking and colliders stay on the existing colliders;
   selection and hover outlines, per-object state and remote edits must keep
   working. This needs its own design note before any code.

Also add a mixed benchmark variant (a share of objects with pictures and
models) so a scene rich in pictures is measured too. Static batching and
combined meshes are out of scope: they break per-object editing and picking.

## 5. Known limits — K1–K8

### 5.1 Inventory saves and the store thread — K1, K2, K3

**K1.** While a scripted take, place or give is being committed (P1), the hub
runs no ticks and reads no client messages. Accepted on 2026-12-06 because a
commit normally takes milliseconds. Required: record how long each transition
waits (a log line with the duration, and a warning above 100 ms), and add a
soak-style test that measures the pause with a typical world. If pauses show
up, replace the global pause with one scoped to the objects and items involved
(a separate design, through the coordinator if it touches `tv-world`).

**K2.** P2's upload queue and P1's transition each wait for a result the store
thread sends. If a store job never reports back, uploads (P2) or the whole
world (P1) wait forever; P1 maps a store panic to an error, P2 does not say.
Required: a store job that panics reports an error on both paths; and a
watchdog (for example 10 s) after which the requester gets a readable error and
the hub stops waiting. A timed-out job must not later publish or commit as if
it had succeeded: either the store result is discarded with the world kept as
it was, or the outcome is checked against the database before replying.
Test by injecting a panic and a hang in a scratch world.

**K3.** Each scripted inventory move clones the whole `World` (objects,
avatars, terrain). Required: measure the clone in a 10,000-object world with
terrain; if it costs more than a few milliseconds, prepare from a narrower
snapshot of the affected objects, items and counter instead.

### 5.2 Undo and redo — K4, K5, K6

**K4.** When a guarded delete's request times out, U2 rolls the history back
even if the server deleted the objects; the next undo then reports "deleted by
someone else". Required: after a timeout, wait for the registry to settle (the
objects' deletion or a fresh confirmation that they still exist) before
deciding, and say "the server did not answer" rather than blaming another user.

**K5.** U2 decides that a refusal means "the group changed" by finding the
word "changed" in the server's message (`WorldSession.Build.cs:315`).
Required: decide on the error code and the request kind (an INVALID_ARGUMENT
answering an `ObjectDeleteGuarded`), not on message text, and show the
server's message as detail.

**K6.** U2's live tests wait a fixed second to show nothing was deleted, and
its EditMode test "a server refusal returns the unit and leaves no redo entry"
was not shown to fail without the rollback. Required: replace fixed waits with
a server round trip (a request answered after the guarded delete) as the
barrier, and show that test fails when the rollback is removed.

### 5.3 Test coverage — K7, K8

**K7.** The live asset test (E1) uploads one triangle model under 60 names and
adds about two minutes to every PlayMode run, almost all of it seeding at the
server's upload rate. Required: give the meshes distinct content (for example
a different vertex count or colour per name), and shorten the run without
raising the server's limits during the measured join, for example by seeding
through several builder connections in parallel or by a seeding path that does
not go through the session's rate limit. The join and loading phase keeps the
normal limits.

**K8.** A `tv-server` CLI test (`run_self_signed_creates_a_certificate_and_prints_its_pin`)
failed once during T1 and was not reproduced (480 fast SIGTERMs, 48 loaded
runs). The shutdown handlers now install before the ready line, and the
asserts print the exit status. Required: on the next failure, record the exit
status and find the cause; until then, leave a note here, not a retry.

### 5.4 Coverage gaps — K9–K12

These were found by reading the suites, not by a line-coverage tool; none is a
known bug. Each new test must exercise the real code (not a fake of it) and,
where it guards a fix, be shown to fail without that fix.

**K9. Inventory paths outside P1.** P1 commits scripted take, place and give
in one transaction and tests each with a storage fault. Unscripted take, place
and give, delete, rename, flag changes, wear and take off (including a worn
item's script starting and stopping), and the fit, still go through the
write-behind flush, which retries a failed batch. No test rejects those writes
with a SQLite trigger and then checks the database after a restart. Required:
fault tests in the style of `tv-server/tests/transitions.rs` for each path,
asserting that after the fault is removed and the server restarts the source,
the item and any scripts are where the live world said they were, with no
duplicate and no loss. A path that can lose or duplicate data under a fault is
fixed (bringing it into P1's transaction if that is the simplest correct
fix) or reported before it is fixed if it needs a contract change.

**K10. Old servers and old clients.** U1's "an old server answers BAD_REQUEST
and the client never falls back to `ObjectDelete`" and the agents' "reconnect
once without `objectOrigin`" are tested only against fakes and hand-built
bytes. Required: a test harness that builds the server at a pinned earlier
revision (the last before U1, `5ad1105^`, and one before origin existed) into
the repository `tmp/`, caching the binary between runs, and runs against it:
the Unity guarded undo (refused, nothing deleted, no `ObjectDelete` sent), the
Python agents' join with origin requested, and a current client's ordinary
session. Old clients against the current server: a JSON client that never
sends `objectOrigin` receives no `origin`, and a binary client built from the
earlier generated C# still decodes every message. The harness is opt-in
(an environment variable) so the normal suites stay offline and fast, and the
integration task runs it.

**K11. The agent library.** `agents/tvagent` (connection, protocol,
movement, world model, terrain, policy) is exercised only through the greeter
and scripter tests. Required: its own `tests/` with unit tests for the
protocol encoding (64-bit ids as strings, every field written), the
connection's handshake, origin opt-in and the retry without it, refusals,
reconnect and the five-bad-frames close, the world model's handling of
snapshots, creates, updates, deletes and legacy objects without `origin`, and
terrain height lookup at edges. Run them with the existing pytest setup
(no new network dependencies).

**K12. Lua patterns.** `tv-script/src/pattern.rs` ports Lua 5.4's pattern
matching so it can charge the instruction budget. Its tests are a table of
standard cases and runaway-pattern cases. Required: a differential test that
runs many generated patterns and subjects (classes, sets, anchors, captures,
position captures, `%b`, `%f`, back-references, `gsub` with string, table and
function replacements, invalid patterns) through both the port and the stock
`string` library of the same `mlua` Lua, outside the sandbox, and requires
identical results or identical error kinds. Use a fixed seed and a bounded
count so it is deterministic and fast; keep any mismatch found as a fixed
regression case.

## 6. Small clean-ups — C1

- `GlbLoader.TestFault` and `MeshAssets.TestFault` are public static test hooks
  in runtime code. Make them internal to the World assembly with
  `InternalsVisibleTo` for its tests, or remove them for another seam.
- A non-restorable duplicate batch whose copies never arrive stays in
  `nonRestorableDuplicateBatches` until the history is cleared, which the
  session never does. Drop it when the request fails or times out.
- B1's registry hooks are subscribed lazily inside `BuildController.Edits.cs`;
  move them into the constructor and `OnAdded` with the controller's other
  hooks.
- The close review pictures crop the feet, and the slim and standard feminine
  bodies are hard to tell apart; widen the close frame slightly and add the
  preset name to each picture's file name.

## 7. Verification

Run `scripts/check.sh`, both Unity suites and both agents' pytest suites.
Record the performance runs under §2's setup separately from the automated
checks, with hardware, renderer, settings and load, and leave G1 open in
TODO_REVIEW_FOLLOWUP until a qualifying run meets 60 fps over the measured
interval. Every new regression is shown to fail without its fix.
