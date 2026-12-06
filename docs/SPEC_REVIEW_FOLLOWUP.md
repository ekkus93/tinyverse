# Tinyverse Review Follow-up Specification

Status: proposed, 2026-12-06. Work is tracked in [TODO_REVIEW_FOLLOWUP.md](TODO_REVIEW_FOLLOWUP.md).

## 1. Scope and baseline

This plan follows the review of [TODO_REPAIRS.md](TODO_REPAIRS.md) at revision
`b7c178faa362005cbca205012da113a15d4d180c`. It covers all seven findings.
[SPEC.md](SPEC.md), [SPEC_REPAIRS.md](SPEC_REPAIRS.md) and
[SPEC_REVIEW_FIXES.md](SPEC_REVIEW_FIXES.md) remain the reference for existing
behavior. The previous checklists retain their dated evidence.

| Finding | Issue | Tasks |
| --- | --- | --- |
| A1 | Undo or redo can delete members added to a group after the history entry | U1, U2 |
| A2 | An accepted inventory move can lose a script when the destination write fails | P1 |
| A3 | Asset upload can report success after a failed database write | P2 |
| A4 | Parallel CLI tests can initialise the same scratch world | T1 |
| A5 | The 100-asset test bypasses the real Rust server | E1 |
| A6 | API documentation misstates origin, JSON negotiation and member scripts | D1 |
| A7 | Rendered frame rate, physical touchpad and fresh Linux acceptance remain open | G1, M1, M2 |

The review ran 891 Rust tests successfully with serial execution after the
default gate hit the CLI fixture collision. Unity passed 854 EditMode and 412
PlayMode tests with 11 graphics-dependent skips. The two Python suites passed
152 tests, and the existing package passed 23 loopback smoke checks. Those
results establish a baseline. Integration in this plan uses a fresh package.

Use scratch worlds and local services for tests. Preserve supported legacy
worlds, ordinary edit behavior, existing permission rules and additive
protobuf compatibility. Confirm generated sources with `scripts/check.sh`.
U1 is the coordinator task for any proposed change to a frozen contract.
Comment updates in D1 leave the wire schema unchanged.

## 2. Guard destructive undo and redo — A1

**Trigger.** Alice creates an unlocked object. Bob links it to another object
before Alice presses Undo. The history state comparison ignores link membership.
The ordinary delete command then deletes the whole current group. Only Alice's
recorded object is eligible for recreation. Redoing a deletion after restored
objects have been regrouped has the same risk.

**Required behavior.** Undo of creation or duplication and redo of deletion
carry the complete set of members the recorded operation is allowed to delete.
For a loose object, the expected set contains only that object. For a group
restored with new IDs, use the confirmed replacement IDs and group membership.
Preflight the relevant history entries against the current registry. If
membership differs, or restoration or relinking is still pending, give a
readable reason and leave the affected unit untouched. A stale or refused
history action must not create a redo entry that claims deletion succeeded.
For selections spanning separate groups, track successes and refusals by unit.

The server must also compare the expected set with the actual group and check
current edit rights in the same world operation that performs deletion. A
client-only check leaves a race with a link command already in flight.
The proposed coordinator change is an additive guarded delete request with
an anchor ID and an explicit, nonempty set of expected member IDs. A new
client must never fall back to ordinary group deletion when the server lacks
the guard. An old binary server may ignore newly added fields on an existing
command, so a guarded request must either use a distinct command that old
servers refuse or require confirmed capability support before sending it.
Ordinary Delete retains its existing whole-group behavior and old clients
continue to work.

**Acceptance.** Cover a loose object linked by a second builder, an added or
removed member, membership changed after client preflight, a refused deletion,
and redo after restored members were regrouped. Neither the server's object
set nor other clients' views may change on refusal. Also verify ordinary
Delete and unchanged solo/group undo and redo, including server-assigned IDs.

## 3. Persist inventory transitions with their scripts — A2

**Trigger.** A take copies the destination script and stored values through a
separate write. If that write fails, the later world flush can remove the
source object and script while preserving the new item. The review forced
SQLite to reject the destination script write. The client received
`ObjectDeleted` and `InventoryUpdated`. After clean shutdown the database
contained one item, zero objects and zero scripts.

Prepare the affected object and inventory rows, member script keys, script
source, stored values and entity counter together. Commit the transition as
one SQLite transaction, including required source removals. At minimum cover
take, place, and give paths that move or copy scripted items. Keep each
member's data with that member and preserve item origin, flags, asset
references and existing copy/move semantics.

Publish successful events and change live inventory and script state only
after the transaction commits. On failure, keep the source available with its
script and data, roll back any destination rows and return a readable error.
Keep the world responsive while waiting for storage. Order the transaction
with pending world and script writes so an older flush cannot resurrect the
source or overwrite the destination. Apply in-memory script activation and
removal consistently with the committed result so a failed operation has no
script side effects.

**Acceptance.** In a scratch database, reject a later member's destination
script or data write in a group with distinct per-member values. Verify the
error, unchanged live state and no success broadcasts. Reopen the world and
compare source and destination rows. Then retry with the fault removed and
verify each member and its data survive restart. Exercise normal copy and move
branches across take, place and give. Retain the existing eight-flag and
legacy migration coverage.

## 4. Acknowledge uploads after durable storage — A3

**Trigger.** `AssetPut` queues a store write and immediately inserts into the
live cache and returns `Ack`. The review forced SQLite to reject an otherwise
valid picture. The CLI reported success and the database had no asset row
after shutdown.

Keep existing format, ownership, name, size and terrain protections. Return
`Ack` for the matching request only after the database commits and the
server cache reflects the committed value. A failed first upload leaves the
name absent. A failed replacement keeps the previous bytes and owner in the
database and `AssetGet` response. The Build panel and CLI report failure
without caching or describing the rejected upload as stored. Preserve upload
validation and use an existing error code with a helpful message.

Order overlapping uploads so validation, persisted bytes and published cache
state agree. Revalidate same-name replacements and capacity in the chosen
order. A failed write must not stall the world or leave the client upload
controls busy.

**Acceptance.** Inject failed inserts and replacements in scratch worlds.
Assert the matching error, live and reopened asset state, and successful retry
after fault removal. Cover concurrent writes to the same name and the Build
panel failure path. A successful upload immediately followed by `AssetGet`
must return the committed bytes.

## 5. Restore reliable automated acceptance — A4, A5

### 5.1 Isolate parallel CLI worlds

The default Rust gate hit lock and I/O errors when two tests chose the same
process ID and timestamp path. Allocate each scratch directory exclusively
with `tempfile::TempDir` or the existing equivalent. Keep the owner of that
directory alive until its child process exits and clean up on startup failure
as well as success. A parallel fixture check should prove distinct paths,
then the default `scripts/check.sh` must pass without serial test settings.

### 5.2 Exercise the live asset scheduler

Keep the fake-transport tests for deterministic rate refusals, timeouts and
corrupt responses. Add a PlayMode test which starts the actual Rust server on
a fresh loopback world, seeds at least 100 distinct valid referenced asset
names across images and meshes, and joins over the normal WebSocket transport.
Use a deterministic fixture and verify the snapshot contains the intended
reference count before waiting for loads. Within a finite deadline, every
reference must leave fallback. Assert mesh filter bindings and the rendered
texture properties while objects remain stationary and unedited. Exercise
normal server pacing and keep its configured limits. The test must report
missing binaries as a skip and count as acceptance only when it runs.
The existing scheduler unit tests remain the authority for exact backoff and
request budgets.

## 6. Correct public API and source documentation — A6

Document that `ownerId` is the current permission owner and `origin.creatorId`
is the original creator. Explain that clients opt into origin in JSON with
`Hello.objectOrigin`, older clients receive legacy payloads, and the origin
message's presence distinguishes explicit false values from legacy defaults.
Describe the existing binary behavior and strict JSON decode rules, including
that create and update have no origin field. Describe any new guarded history
request approved in U1 in the same protocol reference.

Correct the stale single-script wording in SPEC 19.10, the inventory take/place
proto comments and the Rust inventory item comment. Reference SPEC 19.6.1
and describe the actual per-member source/data behavior and current limits.
Keep historical notes dated. Regenerate any C# affected by proto comments and
check documentation against tests for JSON negotiation and multi-script items.

## 7. Meet rendered and manual acceptance — A7

### 7.1 Rendered performance

The recorded AMD Ryzen 7 5825U Radeon run at 1280×720 and 4× MSAA measured
900 frames after 120 warm-up frames. Mean frame time was 464.83 ms, about
2.15 fps, and all 900 frames exceeded 16.67 ms. This is a measured failure
on that configuration. The review did not identify the bottleneck.

Reproduce the existing 10,000-object scene on a supported integrated GPU or
better. Record exact revision, renderer, hardware, resolution, MSAA, camera,
warm-up and sample length. Profile the main thread, render thread and GPU
before choosing the optimization. Check that the harness's render work
represents the measured workload and separate actual per-frame throughput from
CPU timing. Preserve the representative scene, view, rendering quality and
object behavior when comparing the change. Keep transform updates, selection,
picking, colliders, materials, textures and meshes working.

Acceptance requires a rendered run at or above 60 fps over the measured
interval in a comparable scene on the dev machine. Record median, p95, p99,
and slow-frame count alongside throughput so stalls remain visible. Keep the
measurement and the 60 fps verdict separate. A headless run, reduced scene or
missing graphics capture does not establish this result.

### 7.2 Physical touchpad

On real touchpad hardware with the current Linux player, verify the SPEC 20
view cube's ordinary click/drag orbit, face changes, zoom buttons and reset.
Check camera control while walking and whether text entry or open panels
correctly suppress camera input. Record the device, desktop session, settings,
steps and any problems. Keep this run separate from historical XTest input
and the earlier M13 touchpad approval. If a control fails, retain the observed
case, fix it and repeat the affected steps on physical hardware.

### 7.3 Fresh Linux host and second machine

Build the current release package and record its revision, digest and bundled
server identity. On a fresh supported Linux machine, unpack it and start a new
scratch world using the packaged host flow. From a separate machine join over
the network, edit an object, disconnect and reconnect, then stop and restart
the host and verify persisted edits. Where practical exercise an uploaded
picture and a scripted inventory item across the restart as well. Record the
systems, exact package, steps and outcomes without logging tokens or passwords.
A loopback or two-process check is useful locally. This acceptance item needs
two machines.

## 8. Integration and sign-off

Run the default Rust gate, both Unity suites and both agents' pytest suites.
Build a fresh Linux package, run packaged smoke against a scratch world and
verify the gallery's five model references. Record counts, skips and package
provenance. Review build warnings, including the historical nullable
`PrimData.Origin` serialization warning, and record disposition based on
runtime behavior. Test the fixes at their normal entry points, including the
fault paths. Track performance and manual checks separately from automated
integration. Leave an acceptance item open if it has no qualifying evidence.
