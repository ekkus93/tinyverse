# Tinyverse — Review Fixes TODO

Status: not started, 2026-12-06. Requirements are in
[SPEC_REVIEW_FIXES.md](SPEC_REVIEW_FIXES.md). This follows the review of
[TODO_REPAIRS.md](TODO_REPAIRS.md) at revision `7f9367c`; its permission bypass
was fixed in `487fced` (R3.2) and is not repeated here.

## How to use this plan

Work in the order below. Each task lists the paths it owns; edit nothing
outside them. The proto schema, the public types of `tv-world` and the Unity
assembly layout stay frozen: a task that needs one changed stops and reports
back. Every new regression must fail without its fix; record how that was
checked beside the task. Scratch files go in the repository's `tmp/`.

Tick a task only when every child and its done-when check pass, and record the
commands and results beside it.

| Order | Task | Dependency | Specification |
| --- | --- | --- | --- |
| 1 | V1 Shared hostile corpus | None | §2.3 |
| 2 | V2 JPEG frame headers | V1 | §2.1 |
| 3 | V3 Duplicate JSON keys and small validation fixes | V1 | §2.2, §2.5 |
| 4 | V4 Readable failures | V2, V3 | §2.4 |
| 5 | P1 World rules | None | §3.1–3.3 |
| 6 | P2 Maintainability | P1 | §3.4 |
| 7 | A1 Fetch scheduler | None | §4 |
| 8 | B1 Build mode | None | §5 |
| 9 | E1 R4.2 session evidence | A1 | §6 |
| 10 | T1 Terrain probes | None | §7 |
| 11 | R1 Avatar review evidence | None | §8 |
| 12 | D1 Documentation | All above | §9 |
| 13 | Z1 Integration | All above | §10 |

## V — Model and image validation

- [ ] **V1 Shared hostile corpus**
  - Owns: `server/crates/tv-server/tests/fixtures/glb/` (new), `tv-server` GLB
    tests, `client/Assets/Tinyverse/World/Tests/EditMode/`.
  - [ ] Add the corpus and a manifest of expected results (admit or refuse),
    including the cases listed in SPEC §2.3 and the five gallery models.
  - [ ] Run every file through the Rust validator and through `GlbLoader` in
    EditMode, each checking the manifest. The Unity test reads the files from
    the repository path, not a copy.
  - Done when: both suites run the corpus; any case where the two sides
    disagree today is listed beside this task and fails until V2/V3 fix it.

- [ ] **V2 JPEG frame headers**
  - Owns: `tv-server/src/assets.rs`, `World/GlbLoader.cs`,
    `World/TextureAssets.cs`, their tests, corpus files.
  - [ ] Apply the SPEC §2.1 rule in both parsers: length below 2 or past the
    end refuses; a SOF segment needs a length of at least 8; width or height 0
    refuses.
  - [ ] Check a standalone picture's size before `LoadImage` in
    `TextureAssets`, with the same reader and 1024 px limit.
  - [ ] Add the reproduction `FFD8 FFC0 0006 08 0001 00 | FFC0 000B 08 0FA0
    0FA0 …` to the corpus as "refuse", and a JPEG-in-GLB case of each kind.
  - Done when: both sides refuse the reproduction; gallery models still load;
    `scripts/check.sh` and EditMode pass.

- [ ] **V3 Duplicate JSON keys and small validation fixes**
  - Owns: `tv-server/src/glb.rs`, `tv-server/tests/images.rs` (comment),
    `World/GlbLoader.cs`, `World/MeshAssets.cs`, their tests.
  - [ ] Refuse a GLB whose JSON repeats a key in any object, at any depth
    (server), with a readable message. Add it to the corpus.
  - [ ] `View` takes the caller's checked component size; no silent default.
  - [ ] Release partial resources for any exception in `GlbLoader.Load` and
    `MeshAssets.Put`.
  - [ ] Parser tests assert bounded work (a visit counter or a deadline).
  - [ ] Correct the stale comment at `tests/images.rs:86`.
  - Done when: the corpus agrees on both sides; checks and EditMode pass.

- [ ] **V4 Readable failures**
  - Owns: `tv-server/src/glb.rs`, `World/GlbLoader.cs`,
    `Bootstrap/WorldSession.cs` (the mesh warning only), their tests.
  - [ ] Each server refusal names the rule that failed (SPEC §2.4 examples).
  - [ ] `GlbLoader.Load` returns a reason with its null result; the session's
    single warning includes it.
  - Done when: tests assert the message for at least a cycle, an accessor
    overrun and an oversized image, on both sides.

## P — World rules

- [ ] **P1 World rules**
  - Owns: `tv-world/src/world/objects.rs`, `tv-world/src/world/inventory.rs`,
    their tests; the client's error text for a mixed-origin take
    (`UI` error text or `Bootstrap` glue).
  - [ ] Linking checks `may_edit` on every object whose group changes,
    including the member left alone in an old group; a refusal changes nothing
    (SPEC §3.1).
  - [ ] `inventory_set_flags` returns the worn-change event; `worn_changed` is
    `#[must_use]` (SPEC §3.2).
  - [ ] Duplicate checks each member's permission before the capacity limit.
  - [ ] The client shows the server's explanation for a mixed-origin take.
  - Done when: a regression for each fails on the current code and passes;
    `scripts/check.sh` passes.

- [ ] **P2 Maintainability**
  - Owns: `tv-world/src/world/inventory.rs`, `tv-world/src/world.rs`,
    `tv-store/src/codec.rs`, `tv-server/src/hub.rs` (tests),
    `proto/tinyverse/v1/common.proto` (the `owner_id` comment only).
  - [ ] One helper each way between `InventoryItem` flags and `ObjectOrigin`;
    replace the hand-written copies.
  - [ ] Origin columns read without the literals 27–30.
  - [ ] A test that fails when a server message carrying `ObjectInfo` is
    missing from the legacy-JSON stripping list.
  - [ ] Correct the `owner_id` comment; regenerate C# (`scripts/gen-proto.sh`)
    so the generated files stay current.
  - Done when: `scripts/check.sh` passes, including the codegen check.

## A — Asset fetch scheduler

- [ ] **A1 Fetch scheduler**
  - Owns: `Bootstrap/AssetFetchScheduler.cs`, `Bootstrap/WorldSession.Assets.cs`,
    `Bootstrap/Tests/EditMode/AssetFetchSchedulerTests.cs`.
  - [ ] A connection error reports a retryable failure (SPEC §4.1).
  - [ ] Old-generation requests keep their slots until they settle; a reset on
    the same connection keeps the token bucket (SPEC §4.2).
  - [ ] Each listener isolated; a session ending mid-call stops the rest
    (SPEC §4.3).
  - [ ] Ready entries drop payload bytes; a backwards clock is not credited
    twice; a 200-name test with held replies binds the in-flight limit.
  - Done when: deterministic EditMode tests for each rule fail on the current
    code and pass; EditMode passes.

## B — Build mode

- [ ] **B1 Build mode**
  - Owns: `Build/BuildController.Edits.cs`, `Build/UndoHistory.cs`,
    `Bootstrap/WorldSession.Build.cs` (the `GatedBuildInput` comment only),
    `Build/Tests/`.
  - [ ] Record a create's undo when its origin is known; never clear redo
    silently (SPEC §5).
  - [ ] Drop finished batches from `nonRestorableDuplicateBatches`; clear it
    with the history.
  - [ ] `SelectionDuplicable` applies the creator exemption when
    `CanDuplicate` is not set.
  - [ ] Correct the `GatedBuildInput` summary for R7.6.
  - Done when: tests cover the reply-before-event order and the gating
    fallback; EditMode and PlayMode pass.

## E — Evidence for ticked repair tasks

- [ ] **E1 R4.2 session evidence**
  - Depends on: A1.
  - Owns: `Bootstrap/Tests/PlayMode/` (asset and terrain session tests), the
    fake server fixture.
  - [ ] Timeout once, then load.
  - [ ] Corrupt image keeps its fallback; later events still arrive.
  - [ ] Images in the hundred-asset scene are drawn with their textures.
  - [ ] Terrain requested after many queued names is still sent first.
  - [ ] A stale reply reaching the scheduler across a Welcome is ignored.
  - [ ] A decorative failure on a terrain world: fallback kept, avatar
    released, session Ready.
  - [ ] After the exhausted-terrain failure, the connect screen returns and a
    second join succeeds.
  - Done when: each test fails with its behaviour removed (record how) and
    passes; PlayMode passes. Add a dated note to R4.2 in TODO_REPAIRS.

## T — Terrain fixture

- [ ] **T1 Terrain probes**
  - Owns: `tv-server/tests/terrain_consumers.rs`, `tv-server/src/terrain.rs`
    (tests), `tv-server/tests/fixtures/repairs/terrain-consumers.json`,
    `agents/greeter/tests/test_pure.py`, Unity `TerrainConsumerTests`.
  - [ ] Probes at every cell-edge middle and in both triangles of every cell.
  - [ ] Unit test: a sample below the lower bound reads the lower bound.
  - [ ] Each tolerance stated with its reason; Unity's below half the
    quantisation step, or the reason written down.
  - [ ] Regenerate the fixture; Rust, Python and Unity consumers pass.
  - [ ] Correct the sea-bed depth in R5.2's evidence.
  - Done when: all three consumers pass on the new fixture; add a dated note to
    R5.2 in TODO_REPAIRS.

## R — Avatar review evidence

- [ ] **R1 Avatar review evidence**
  - Owns: `Bootstrap/Tests/PlayMode/ReviewPictureTests.cs`,
    `Avatar/Editor/FlightClipLevels.cs`, `Avatar/Editor/AvatarAssetTool.cs`,
    `Avatar/HumanAnimation.cs` (comments only).
  - [ ] Seated pictures of all 12 outfit bodies; inspect each; open a task for
    any defect.
  - [ ] Rename the outfit test; correct the class summary.
  - [ ] The outfit test asserts each figure's preset and outfit; the pond test
    waits for and asserts swimming before each picture.
  - [ ] A before/after picture pair for R7.5 (`84da896^` and now, same scene and
    time), or reword R7.5 to what the pictures show.
  - [ ] Correct the stale avatar comments (SPEC §8).
  - Done when: pictures recorded in `tmp/` and inspected; PlayMode passes with
    `TINYVERSE_REVIEW_DIR` set; dated notes on R7.4 and R7.5.

## D — Documentation

- [ ] **D1 Documentation**
  - Owns: `docs/TODO_REPAIRS.md`, `docs/TODO.md` (M11.D note only),
    `scripts/package-linux.sh`.
  - [ ] Dated correction to R6 for the M16 build-panel upload.
  - [ ] Reconcile R7.4's fourth child with its second; drop the stale
    "uncommitted" note and the "once the test is fixed" follow-up.
  - [ ] Optionally cite the feminine formal seated picture in M11.D, dated.
  - [ ] The package records the git revision and whether the tree was clean.
  - [ ] A dated note in TODO_REPAIRS that the review's findings are tracked
    here.
  - Done when: the docs match the code; the package script's output names its
    revision.

## Z — Integration

- [ ] **Z1 Integration**
  - [ ] `scripts/check.sh`, `scripts/unity.sh test-edit` and `test-play` pass;
    record counts and skips.
  - [ ] Both agents' pytest suites pass with development dependencies (needs
    the network to install `websockets` and `anthropic`; ask first).
  - [ ] Every regression added here was shown to fail without its fix.
  - Done when: results recorded here; nothing outside the owned paths changed.
