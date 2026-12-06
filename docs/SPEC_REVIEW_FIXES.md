# Tinyverse — Review Fixes Specification

Status: proposed, 2026-12-06. Nothing here is implemented by this document.
Work is tracked in [TODO_REVIEW_FIXES.md](TODO_REVIEW_FIXES.md).

## 1. Purpose and scope

The review of [TODO_REPAIRS.md](TODO_REPAIRS.md) at revision `7f9367c`
(2026-12-06) found one permission bypass, since fixed in `487fced` (R3.2), and
the issues below. This document specifies how to fix each of them.
[SPEC.md](SPEC.md) stays the product design and
[SPEC_REPAIRS.md](SPEC_REPAIRS.md) the repair rules; this document changes
neither except where a section says so.

| Group | Problem | Required result |
| --- | --- | --- |
| V | The server and client validate models and images differently | One set of rules, the same answer on both sides |
| P | World rules: an unchecked link, a lost event, misleading errors | Group rules hold for every member; every change is announced |
| A | The asset fetch scheduler can hold slots, exceed its limits or skip listeners | Its limits hold across resets and failures |
| B | Build-mode undo and duplicate gating have gaps | Undo never drops silently; client gating matches the server |
| E | Ticked repair tasks claim more than their tests show | Each claim has a test that would fail without it |
| T | The terrain fixture misses cell edges and half of each cell | Probes cover what the comment and the TODO say |
| R | Avatar review pictures are incomplete and assert nothing | Every outfit body pictured; tests check the state they picture |
| D | Documentation is out of date | Docs match the code, with dated corrections |

Out of scope: the open acceptance items that need hardware or a decision (R7.2
touchpad, R7.3 frame rate and fresh machine, M4.I `v0.1.0`), the uv cache,
and the port retry for `ParentDeath_RealServerShutsDownByItself` (wait for the
next failure; its diagnostics are in since `7f9367c`).

The frozen contracts in CLAUDE.md hold: no proto field or enum value is added,
renumbered or removed, and the public types of `tv-world` keep their shape. A
fix that seems to need a contract change stops and reports back.

## 2. Model and image validation — V

The server (`tv-server/src/glb.rs`, `assets.rs`) admits a model; the client
(`World/GlbLoader.cs`, `MiniJson.cs`, `TextureAssets.cs`) loads it. A file the
server admits and the client refuses leaves a fallback box for everyone, so
the two must agree. Where they differ today, the stricter rule is adopted on
both sides.

### 2.1 JPEG frame headers (medium)

Today the server reads width and height from the first SOF0–SOF2 marker
whatever its length field says (`assets.rs:184-192`); the client skips a frame
segment whose length is below 7 and reads the next one (`GlbLoader.cs:350-355`).
Reproduction: `FFD8 FFC0 0006 08 0001 00 | FFC0 000B 08 0FA0 0FA0 …`. The
server reads 255 × 1 and admits the model; the client reads 4000 × 4000 and
refuses it.

Rule for both parsers, for every marker segment after SOI:

- A length below 2, or a segment that runs past the end of the data, refuses
  the file.
- A SOF0, SOF1 or SOF2 segment must have a length of at least 8 (precision,
  height, width and component count after the two length bytes). A shorter one
  refuses the file; it is never skipped.
- The first valid SOF gives the size. Width or height 0 refuses the file.

The client also checks a standalone picture's size before decoding it
(`TextureAssets.cs:39` calls `LoadImage` today without a check), with the same
reader and the same 1024 px limit as images inside models.

### 2.2 Duplicate JSON keys (low)

`MiniJson` refuses an object with a repeated key; the server's
`serde_json::Value` keeps the last one. The server must refuse a GLB whose JSON
chunk repeats a key in any object, at any depth, with a readable message.

### 2.3 One hostile corpus for both validators

Add a directory of small hostile and boundary files under
`server/crates/tv-server/tests/fixtures/glb/`, with a manifest giving each
file's expected result (admit, or refuse). Both the Rust tests and the Unity
EditMode tests run every file in it and check the same expected result. It
includes at least: the JPEG cases above, a duplicate key, a cycle of three or
more nodes, a node used twice in the scene list, a non-root scene node, each
accessor boundary already tested, and the five gallery models.

### 2.4 Readable failures

Today nearly every server refusal reads "invalid or unsupported structure",
and the client logs "mesh … could not be read" with no reason. The server's
refusal names the rule that failed (for example "node 3 is its own ancestor",
"accessor 2 runs past its buffer view", "image 0 is 2048 × 2048, over the
1024 px limit"). `GlbLoader.Load` returns the reason with its null result, and
the session's one warning includes it.

### 2.5 Smaller validation fixes

- `GlbLoader` `View` takes the component size its caller already checked,
  instead of working it out again from `componentType` with a silent default
  of 4.
- `GlbLoader.Load` and `MeshAssets.Put` release partial resources for any
  exception, not only `ArgumentException` and `UnityException`.
- Parser tests assert bounded work, as SPEC_REPAIRS §2.3 asks: a counter of
  nodes visited or a fixed wall-clock deadline, not only a null result.
- The stale comment at `tv-server/tests/images.rs:86` ("checks the header, not the contents")
  is corrected.

Acceptance: the hostile corpus gives the same result on both sides; the JPEG
reproduction is refused by both; the gallery models load; `scripts/check.sh`
and EditMode pass.

## 3. World rules — P

### 3.1 Linking edits a member the actor may not edit (low)

`ObjectLink` (`tv-world/src/world/objects.rs:210-222`) unlinks the one member
left behind in an old group (`link_group = 0`) without checking that the actor
may edit it. Reproduction: B links an unlocked member p of A's group {p, q},
where q is locked or not modifiable by B; q is unlinked. Rule: every object
whose `link_group` the command changes, including a leftover member, passes
`may_edit`; otherwise the whole command is refused with no change.

### 3.2 Flag changes on a worn item are not announced (low)

`inventory_set_flags` (`inventory.rs:578-580`) discards the `Option<Event>`
from `worn_changed`, so other clients keep stale worn data. The event is
returned with the others. Add `#[must_use]` to `worn_changed` so a discarded
result fails the build.

### 3.3 The more useful refusal wins

- Duplicate checks permission for each member before the capacity limit, so a
  forbidden copy reports PermissionDenied, not LimitExceeded.
- A take refused because the group has mixed origins keeps its code
  (INVALID_ARGUMENT; the enum is frozen), and the client shows the server's
  explanation ("unlink it and take each item separately") rather than the
  generic text for that code.

### 3.4 Maintainability

- One helper turns an `InventoryItem` into its `ObjectOrigin`, and one builds
  the item's flags from an origin. The hand-written copies
  (`tv-world/src/world/inventory.rs:408`, `tv-world/src/world.rs:424`, and the
  item built at `inventory.rs:322-331`) use them.
- `placed_object_from_row` (`tv-store/src/codec.rs:151-157`) reads origin
  columns by name or by an offset computed from `OBJECT_COLUMNS`, not by the
  literals 27–30.
- The legacy-JSON stripping list in `hub.rs` `encode_for` gets a test that
  fails when a server message carrying `ObjectInfo` is not in the list.
- The proto comment on `ObjectInfo.owner_id` (`common.proto:236`) says it is
  the permission owner, not the creator. Comments are not contract changes.

Acceptance: a regression test for each of 3.1–3.3 that fails on the current
code; `scripts/check.sh` passes.

## 4. Asset fetch scheduler — A

The rules of SPEC_REPAIRS §5 stand. These fixes make them hold in every case.

### 4.1 A connection error ends the request

`FetchAsset` (`Bootstrap/WorldSession.Assets.cs:40`) returns on
`TinyverseConnectionException` without calling `ready` or `failed`, so the
entry keeps its in-flight slot until the next reset. It must report a
retryable failure instead; a later reset or generation change still discards
it as stale.

### 4.2 The in-flight limit holds across a reset

`Clear` (`AssetFetchScheduler.cs:149-158`) sets in-flight to 0 and refills the
burst to 8 while the server is still answering the old requests. Rules:

- A request of an old generation keeps its slot until its reply, its timeout
  or the connection's end, even though its result is discarded.
- A reset on the same connection keeps the token bucket as it is. Only a new
  connection starts with a full burst.

### 4.3 Listener isolation

In `Complete` and `Fail` (`:114-139`), an exception from one listener skips
the rest. Each listener is called in its own try/catch and an exception is
logged once. The listener list is copied before the calls, and a session that
ends during the calls (a terrain failure ends the join) stops the remaining
calls without writing into caches it has cleared.

### 4.4 Smaller fixes

- A ready entry drops its payload bytes once every listener has run; the
  decoded caches already stop a second request.
- If the clock goes backwards, the bucket is not credited for the same
  interval twice (`last` stays at the larger time).
- A test runs 200 names whose replies are held back, so the four-in-flight
  limit binds together with the token bucket.

Acceptance: EditMode tests for each rule above that fail on the current code;
EditMode passes.

## 5. Build mode — B

- **Undo of a new object.** `BuildController.Edits.cs` `NotifyCreated` (~369)
  fills only `OwnerId` from the registry and never the origin. If the reply is
  handled before the object event, `RecordCreate` fails and clears redo without
  a word. The created object's origin is taken from the registry when it
  arrives, and the record is made then; an object whose origin is unknown is
  never recorded as restorable, and the user is told once, as for other
  omissions.
- **Duplicate batches.** `nonRestorableDuplicateBatches` (:204) drops a batch
  once all its copies are accounted for, and is cleared with the history.
- **Gating.** When `CanDuplicate` is not set, `SelectionDuplicable` (:212)
  applies the creator exemption, as `Rules.CanDuplicate` does.
- **Comment.** The `GatedBuildInput` summary (`WorldSession.Build.cs:364`) says
  Escape deselects, else closes build mode, else opens the menu (R7.6).

Acceptance: PlayMode or EditMode tests for the undo and gating cases.

## 6. Evidence for ticked repair tasks — E (R4.2)

R4.2 is ticked, but some of its claims are untested or pass for another
reason. Add PlayMode tests so that each one would fail without the behaviour:

- **Timeout.** A session where an asset request times out once and then loads
  (the `TimeoutException` path in `WorldSession.Assets.cs:35-38`).
- **Corrupt image.** A picture that cannot be read keeps the object's fallback
  and does not block later events.
- **Images drawn.** In `AStationarySceneOfHundredAssetsLoadsWithoutAnyEdit`,
  each image object is drawn with its texture, not only cached.
- **Terrain priority.** The terrain name is requested after the ordinary names
  are queued (for example terrain referenced after a snapshot of many assets),
  and is still sent first.
- **Stale reply in the scheduler.** A reused name across a Welcome where the
  old reply arrives at the scheduler (not dropped by the connection) is
  ignored.
- **Decorative failure.** On a terrain world, a decorative asset that fails for
  good leaves its fallback, and the avatar is released and the session reaches
  Ready.
- **Retry path.** After the exhausted-terrain join failure, the App returns to
  the connect screen and a second join can succeed.

Acceptance: each test passes, and fails when its behaviour is removed (record
how this was checked).

## 7. Terrain consumer fixture — T (R5.2)

`terrain_consumers.rs` `probes` (:40-56) says it includes the middles of cell
edges, but generates none, and its quarter-point probe lands only in one
triangle of each cell. Required:

- Probes at the middle of every horizontal and vertical cell edge, and a point
  in each of the two triangles of every cell.
- A unit test in `src/terrain.rs` asserting that a sample below the lower bound
  reads exactly the lower bound.
- Each consumer's tolerance is stated next to its check with its reason. The
  Unity tolerance is below half the 16-bit quantisation step of the fixture's
  largest height range, or the reason it cannot be is written down.
- The fixture is regenerated with `write_terrain_consumer_fixture` and every
  consumer passes (Rust, Python, Unity).
- The TODO's sea-bed depth matches `SeaTerrainPlayTests`.

## 8. Avatar review evidence — R (R7.4, R7.5)

- **All outfit bodies.** The seated-outfit picture test covers every body in
  `tools/avatars/presets.json`: masculine casual, sweater and formal; feminine
  casual, shorts and formal; masculine heavy casual, sweater and formal;
  feminine slim casual, shorts and formal (12). Each picture is inspected and
  any defect gets its own task.
- **Name and summary.** The test is renamed (for example
  `SeatedAvatarInEachOutfitFromClose`); the `ReviewPictureTests` class summary
  no longer says the outfit is not drawn.
- **Assert what is pictured.** The outfit test asserts each figure carries the
  expected preset and outfit before capturing. The pond test asserts Pat is
  swimming (the player's swim share, or the swim animation) before each
  picture, and waits for it instead of a fixed 0.8 s.
- **R7.5 before and after.** The claim that the swim clips changed the body
  from bobbing to swimming is backed by a pair of pictures of the same scene
  and time from before (`84da896^`) and after, or the claim is reworded to what
  the pictures show.
- **Stale avatar comments.** `Editor/FlightClipLevels.cs:57` and
  `Editor/AvatarAssetTool.cs:162` describe the flying copies only; the
  `HoverClipLevel` and `FlyForwardClipLevel` summary says they are used by the
  editor tool and its test, not at run time.

## 9. Documentation — D

- **R6.** A dated correction: the build-panel upload was built in M16
  (`6c9135f`) and SPEC 21.3 describes it; R6's evidence and its "Unresolved"
  line are updated.
- **R7.4.** Its fourth child is reconciled with the second (the wrong pictures
  came from the viewer's own avatar hiding the seated one, fixed in `37becda`);
  the "uncommitted" note and the open "once the test is fixed" follow-up are
  removed. M11.D in TODO.md (ticked; it describes the masculine outfits) may
  add a dated line citing the feminine formal outfit's seated picture.
- **Package revision.** `scripts/package-linux.sh` writes the git revision
  (and whether the tree was clean) into the package, so release evidence
  identifies it.
- **Review record.** TODO_REPAIRS gets a dated note that the review's findings
  are tracked in TODO_REVIEW_FIXES.

## 10. Verification

- `scripts/check.sh`, `scripts/unity.sh test-edit` and `test-play` pass.
- Both agents' pytest suites run with their development dependencies. They
  need `websockets` and `anthropic` installed, which needs the network; ask
  before installing.
- Every new regression is shown to fail without its fix.
