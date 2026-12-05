# Tinyverse — Review Repairs Specification

Status: proposed implementation plan, 2026-12-05. No repairs are implemented by
this document. Work is tracked in [TODO_REPAIRS.md](TODO_REPAIRS.md).

## 1. Purpose and scope

Repair the five defects found in the review of revision
`4a29347550977ddcd62331d541fa79b6a9f6bf04`, then establish the remaining
acceptance evidence. [SPEC.md](SPEC.md) describes the existing product;
[TODO.md](TODO.md) retains its historical milestone record. This specification
proposes narrow changes to SPEC 19 and stronger implementation requirements for
SPEC 21–23. It does not replace the rest of that design.

| Finding | Current failure | Required result | Original tasks |
| --- | --- | --- | --- |
| F3 | A small GLB with repeated cyclic children hangs loading | Unsupported or malformed files fail within bounded work | M14.B/D |
| F1 | Place → take resets an item's creator and flags | Creator and restrictions survive the complete item lifecycle | M12.C/F |
| F2 | A later-member duplicate error leaves an earlier copy | Group duplication succeeds or changes nothing | M12.A/F |
| F4 | Snapshot asset requests exhaust the burst limit and remain missing | Every valid referenced asset eventually loads | M14.A/B/D |
| F5 | Changed bounds clamp runtime terrain but not its served asset | Server, clients and agents use the same encoded surface | M15.A/B/D |

Linux remains the target. Live terrain brushes, voice, other platforms, automatic
internet access and money remain outside this repair milestone. Image upload in
the build panel is a separate, still-open UI requirement.

The five cases below include their reproductions so implementation does not
depend on the temporary review directory remaining available.

## 2. Bounded model loading — F3

### 2.1 Behavior

A builder can upload a GLB asset whose header passes the present checks even
though its node graph is invalid. A scene root with `children: [0, 0]` referring
to itself makes the client's depth-limited traversal expand exponentially.
Another input, an accessor without a buffer view, reaches an invalid offset
because an integer sentinel is compared with `null`.

Reject these inputs promptly. An existing invalid asset must leave the object's
fallback box visible and report a useful loading error. The world must remain
interactive. The normal supported subset remains the first supported scene mesh
and primitive, parent transforms, optional normals/UVs and embedded base image.

### 2.2 Parsing rules

- Validate GLB version, total length, chunk ordering, alignment and ranges before
  parsing or allocating from them. Keep the existing 1 MiB upload limit.
- Bound JSON nesting to 64 levels, node count to 4,096 and traversal work to
  4,096 visits. Detect cycles and repeated parent/child references explicitly;
  depth alone is insufficient. Reject unsupported graphs rather than expanding
  them. These are repair limits, to be checked against all committed models.
- Check required keys, JSON value types, scene/node/mesh/accessor indices,
  primitive mode and finite transforms/coordinates. Reject an unusable selected
  primitive instead of continuing with partially decoded data.
- Validate accessor count, component type, vector width, stride, offsets and
  buffer-view bounds before allocation. Use checked arithmetic. A view failure
  is an explicit failure, never an integer compared with `null`. Every triangle
  index must address a decoded vertex and the triangle list must be complete.
- Derive allocation bounds from validated buffer ranges. Embedded PNG/JPEG
  images follow the existing 1,024-by-1,024 image limit; inspect dimensions before
  image decoding. Do not treat compressed file size as decoded memory size.
- Return a structured failure or the existing clean failure result for bad file
  data. Release partial meshes/textures when a load fails. Catching a parser
  exception must not substitute for validating ranges and work budgets.

The server validates the supported structure on new uploads before replacing
an asset. A refusal leaves the previous asset intact. Unity validates independently
because older worlds can already contain files admitted by the old checks.
Neither implementation needs to render to validate structure.

### 2.3 Acceptance

Fixtures cover the repeated self-child case, longer cycles, excessive nesting,
excessive nodes, missing views, negative/overflowing ranges, invalid strides,
oversized counts/images and out-of-range triangle indices. Pure parser tests
assert bounded work. Run any initial hang reproduction in a disposable process
with a timeout so a failing test cannot block the Unity runner.

All five committed gallery meshes and the existing transform, winding, normal,
image and fallback tests must still pass. A session test loads an invalid stored
asset and then successfully processes another world event.

## 3. Item origin and permissions — F1

### 3.1 Persistent origin

Reproduction: creator A gives builder B an item with `copy=false`,
`transfer=false`, `modify=true`. B places it and takes it back. Currently the
new item claims B as creator and enables all three flags.

Introduce server-owned object origin metadata: original creator plus a snapshot
of the copy, transfer and modify flags. Ordinary creation records the actor as
creator and enables all flags. Placing an inventory item copies its creator and
flags onto every member. Taking it back restores those values; it must not infer
creator from the current permission owner or reset the flags.

Origin survives edits, linking/unlinking, allowed duplication, storage flush and
restart. Changing an inventory item's flags affects that item and future copies;
it does not retroactively change previously placed or given copies.

### 3.2 Rules at each transition

- Keep the creator exemption. A later holder cannot bypass copy/transfer limits
  through place, take, duplicate or a client-side create fallback.
- Check every member before duplicating a group; any prohibited member refuses
  the entire operation. Allowed copies retain origin and restrictions. Existing
  object duplication still does not copy scripts.
- A take creates one item with one creator/flag tuple. If group members have
  incompatible origins, refuse the take without mutation and explain that the
  group must be unlinked and taken separately. Linking must never overwrite
  origins to make such a group appear compatible.
- Preserve existing SPEC 19.10 placement ownership: an unmodifiable item placed
  by a non-creator belongs to its creator and is locked. This plan does not add
  a new right for its recipient to retake it. Origin is separate from the
  existing permission owner.
- Check modify restrictions when editing shapes or reading/writing scripts,
  even if a locked flag later changes. Existing world-owner administrative edit
  powers remain; using them never changes creator or widens item flags.
- Client controls and agent tools reflect the server's restrictions and show
  readable refusals. Create-based undo/redo must not erase a restricted object's
  origin. If the existing undo mechanism cannot restore origin authoritatively,
  omit that restricted deletion from undo history with an explanatory message;
  a server restoration feature is separate work.

Taking, placing and giving must continue to preserve each member's own script,
stored values, texture and mesh references. Refused operations preserve them too.

### 3.3 Contract and migration proposal

Add an optional `ObjectInfo.origin` message containing `creator_id`, `copy`,
`transfer` and `modify`. Absence means the legacy owner with all flags enabled;
presence distinguishes explicit false flags from legacy defaults. Allocate new
field numbers only, and do not let `ObjectCreate`/`ObjectUpdate` claim origin.

Extend the public `tv-world` object representation and serializers accordingly.
Append the next SQLite migration (V13 at the reviewed revision), without editing
V1–V12. Existing inventory creator/flags are authoritative. Existing placed
objects lack recoverable origin: initialise their creator to their stored owner
and enable flags, preserving their lock. Do not guess an association with an
inventory item by shape, name or position. Restrictions already lost before the
upgrade cannot be reconstructed automatically.

Older clients may omit the display metadata, but the server still enforces the
rules. Updated clients/agents accept legacy metadata. Preserve current protobuf
binary/JSON compatibility and regenerate C#.

Compatibility detail established during R3.0: existing Rust JSON decoders reject
unknown fields. Add optional `Hello.object_origin` (field 8) to opt into origin
metadata on JSON replies. Without opt-in, omit origin from initial snapshots,
subsequent object events and observations. Binary readers ignore additive fields.
New JSON clients retry once without the optional handshake field only when an
older server explicitly rejects that unknown field; never retry authentication
failures this way. Do not weaken global input validation.

This is the one repair requiring proposed frozen-contract changes. Establish
them in the coordinator task before changing dependent modules; this documentation
change does not itself implement or approve a protocol migration.

### 3.4 Acceptance

Exercise all eight flag combinations through give → place → take → give or
duplicate, for creator and non-creator. Include restart at each persisted state,
linked members, mixed-origin refusal, locked objects, world-owner editing,
script access, and failed operations. Assert original creator and flags as well
as object counts and events. Verify the exact reproduction above stays restricted.

## 4. Atomic group duplication — F2

Link two objects, one near the origin and one 0.5 m inside the positive X bound.
Duplicate with a +1 m X offset. Currently the first copy is inserted before the
second returns `OutOfBounds`, leaving a hidden object after the refusal.

Split duplication into preparation and commit. Resolve members, permissions,
copy rights, limits and every translated spec first. Only after all checks pass
allocate IDs/groups, insert objects and emit the complete event set. An error
must leave object membership, origin, scripts and dirty persistence state
unchanged; preflight must not consume entity IDs.

Test failure at the first, middle and last members, invalid offsets and object
limits. Compare state, next ID, emitted replies and a later joining snapshot.
A successful duplicate contains every member under one new group; each keeps
its validated transform, origin, image and mesh. Test flush/reopen too.

## 5. Reliable asset fetching — F4

The server allows AssetGet at 20 requests/second with burst 60. Snapshot loading
can immediately request up to 200 distinct assets. In the review, 100 immediate
requests produced 60 successes and 40 rate refusals; cache failure handlers did
not arrange another attempt for stationary objects.

Use one session-owned fetch scheduler for textures, meshes and terrain. Deduplicate
by asset name within the current connection generation, sharing the returned
bytes between consumers. Keep at most four requests in flight and pace starts
with a token bucket of 15/second and burst eight. Prioritise terrain while the
local avatar waits for ground, without starving other requests.

Each asset has queued, in-flight, retry-wait, ready or terminal-failed state.
Retry `RATE_LIMITED` and timeouts up to four times after the initial attempt,
with backoff of 0.25, 0.5, 1 and 2 seconds; retries use the same pacing budget.
Missing assets and invalid formats are terminal for that generation. Log a
bounded diagnostic and keep the documented visual fallback. Repeated frames
must not create an endless request loop.

Reconnect, a new Welcome, world change and disposal cancel old work. Old replies
cannot populate the next world's caches, including when it reuses an asset name.
Clear both pending and loaded state appropriately. Replacing a cached resource
must release the previous mesh/texture.

A required terrain load that exhausts retries must end the join with a readable
error and a retry path; do not silently let the player walk on a flat fallback
while the server has hills. Missing decorative assets do not prevent joining.

Acceptance: deterministic clock tests cover pacing, deduplication, bounded
concurrency/retries, priority and cancellation. A real-session PlayMode fixture
contains at least 100 distinct referenced assets, including images and meshes,
and verifies that every valid object leaves fallback without being edited.
Also test 200 queued names, permanent failures, a transient refusal, terrain
priority and two worlds sharing names.

## 6. Canonical terrain at startup — F5

Install a level 10 m map, lower the world's maximum Y to 3 m, then restart.
Currently runtime terrain becomes 3 m while AssetGet still sends the 10 m map.
Unity uses those original bytes for its ground mesh and collider.

Before accepting sessions, derive one canonical in-memory terrain asset:

1. Decode the stored TVTR asset and clamp each sample into the configured bounds.
2. Encode that map using the existing TVTR format, then decode those exact bytes
   for the runtime `WorldConfig.terrain`.
3. Replace the active asset's in-memory bytes with the canonical bytes under its
   existing name. Every AssetGet returns that representation for this run.

Decoding the encoded representation matters: quantisation must not leave the
runtime sampling different numbers. Clamp samples before interpolation; merely
clamping an interpolated height can produce a different surface across a cell.
No new terrain format or protocol message is needed.

Startup canonicalisation does not rewrite the stored source map or `world.toml`.
Restoring wider bounds on a later start can therefore recover the original
heights. Explicit import/generate commands retain their documented save behavior.

Acceptance compares runtime samples and interior-triangle/edge heights with
decoded AssetGet bytes, Unity mesh/collider heights and Python terrain sampling.
Cover clipping above and below bounds, constant maps, mixed-height cells,
quantisation, restart, widened bounds and unchanged ordinary hills/water worlds.

## 7. Documentation and acceptance evidence

Record these proposed clarifications when the corresponding work is verified:

- Agent rate limits remain equal to human limits, as SPEC 9 currently says.
  Remove the conflicting “stricter” claim rather than silently adding new limits.
- Settings currently provide a read-only controls reference. Rebinding remains
  a separate proposal. Keep build-panel image upload explicitly open.
- Explain that Python samples terrain, while tv-mcp delegates walking height to
  the server and currently uses a flat-ground estimate only for timeout sizing.
  Do not claim a demonstrated movement defect from that estimate alone.
- Correct the Pietà's checklist credit to the CC BY 4.0 provenance recorded in
  `tools/gallery/README.md`; the other four listed scans have separate credits.
  Remove the stale M12 “Not started” phrase without rewriting dated evidence.
- Do not manufacture old milestone tags to satisfy historical checkboxes. Record
  whether tags exist locally or remotely, and distinguish implementation from
  historical release evidence.

Run `scripts/check.sh`, the applicable Python agent suites, both Unity suites
and a fresh Linux build after integration. Promote reproductions into permanent
tests in the owning modules. Old test totals are a baseline, not a fixed target.

GPU frame rate, screenshots/visible polish, real input/touchpad use, and a fresh
Linux host joined by another machine are separate acceptance items. A headless
10,000-object timing result does not establish rendered 60 fps. Record hardware,
resolution, scene, measurement interval and results. Leave unavailable checks
unchecked; historical observations and skipped tests do not count as new runs.
