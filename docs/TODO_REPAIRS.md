# Tinyverse — Review Repairs TODO

Status: in progress, 2026-12-05. Completion evidence is recorded per task.
Requirements are in [SPEC_REPAIRS.md](SPEC_REPAIRS.md). The original
[TODO.md](TODO.md) remains the historical milestone record.

Review (2026-12-06): a code review of this plan found further issues, including some in
ticked tasks. They are specified in [SPEC_REVIEW_FIXES.md](SPEC_REVIEW_FIXES.md) and
tracked in [TODO_REVIEW_FIXES.md](TODO_REVIEW_FIXES.md); the dated notes below point there.

Baseline: revision `3e7c831abd042d937c37b791f65f8accbbc000b1`. Review checks
passed 842 Rust cases, 786 Unity EditMode, 383 Unity PlayMode and 144 Python
agent tests. One Rust timing benchmark and six Unity screenshot cases were
skipped. These counts do not establish that the five defects are fixed.

## How to use this plan

Work in the order below. Each task owns its implementation paths and tests;
inspect callers before changing shared types. R3.0 is the coordinator step for
frozen-contract additions. Other tasks must not introduce further contract
changes implicitly. Preserve generated files through code generation and keep
Unity `.meta` files with their assets.

Tick a task only when every required child and its done-when checks pass.
Record commands, results and any manual evidence beside the task. Store scratch
worlds and logs under repository `tmp/`; permanent regressions belong in the
owning test suites. No task here authorises changing a user's existing world.

| Order | Task | Dependency | Specification |
| --- | --- | --- | --- |
| 1 | R0 Baseline and fixtures | None | §1 |
| 2 | R1 Bounded GLB loading | R0 | §2 / F3 |
| 3 | R2 Atomic duplication | R0 | §4 / F2 |
| 4 | R3 Persistent item origin | R2; contracts before consumers | §3 / F1 |
| 5 | R4 Asset fetch scheduler | R1 | §5 / F4 |
| 6 | R5 Canonical terrain | R0; final session test after R4 | §6 / F5 |
| 7 | R6 Documentation | R1–R5 results | §7 |
| 8 | R7 Integration and acceptance | R1–R6 | §7 |

## R0 — Establish the repair baseline

- [x] **R0 Baseline and regression fixtures**
  - Owns: owning module test directories; temporary reproduction inputs in `tmp/`.
  - [x] Record starting revision, working-tree changes and tool versions. Preserve
    unrelated work, including untracked contributor guidance.
  - [x] Reproduce each F1–F5 case from SPEC_REPAIRS; distinguish F4's demonstrated
    server throttling from the client recovery path that still needs a live test.
  - [x] Create small deterministic fixtures for cyclic/malformed GLBs, a boundary
    group, restricted-item transitions, many asset names and clipped terrain.
  - Done when: every defect has a concrete expected/actual result and a fixture
    ready for a permanent regression test. Keep hang probes out of the Unity
    process until bounded parsing is in place.

  - Evidence (2026-12-05): baseline fixtures and observed outcomes are recorded in
    `server/crates/tv-server/tests/fixtures/repairs/README.md`; F1/F2/F5 world API,
    F3 isolated timeout and F4 fresh loopback server probes reproduced the review.

## R1 — Bounded GLB loading (F3)

- [x] **R1.1 Validate new uploads**
  - Owns: `server/crates/tv-server/src/assets.rs`, supporting validation module,
    `server/crates/tv-server/tests/images.rs` and relevant unit tests.
  - [x] Validate chunks, supported graph structure, typed references, accessors,
    arithmetic and embedded image dimensions within the specification's budgets.
  - [x] Refuse cycles, repeated references and work/depth limits before admission;
    failed replacement preserves the old asset.
  - Done when: malformed/budget cases fail readably, current gallery GLBs remain
    accepted, and Rust checks pass.

  - Evidence (2026-12-05): `scripts/check.sh` passed (849 Rust cases); six
    structural-validation regressions include all five gallery GLBs. Upload/restart
    integration proves invalid replacement leaves the previous asset intact.

- [x] **R1.2 Bound and clean up client decoding**
  - Owns: `client/Assets/Tinyverse/World/{GlbLoader,MiniJson,MeshAssets}.cs` and
    `World/Tests/EditMode/`.
  - [x] Enforce parser/traversal budgets; replace invalid-offset/null comparisons
    with explicit failures; validate counts, strides, ranges and triangle indices.
  - [x] Validate image dimensions before decoding and release partial Unity
    resources on failure.
  - [x] Add graph, accessor, image and allocation-boundary regressions alongside
    existing transform/winding/normal tests.
  - Done when: invalid files return a clean failure within bounded work, the
    disposable-process hang reproduction terminates normally, and EditMode passes.

  - Evidence (2026-12-05): all 801 EditMode cases pass, including 15 new
    boundary/gallery/resource regressions. The isolated cyclic-GLB probe now
    returns null immediately within the same three-second process deadline.

- [x] **R1.3 Recover within a session**
  - Owns: `Bootstrap/WorldSession.cs`, relevant `Bootstrap/Tests/PlayMode/` and
    World mesh cache tests.
  - [x] Load an invalid asset already stored by an older server; keep fallback
    geometry, show one useful diagnostic and process a later chat/object event.
  - Done when: PlayMode proves the session stays responsive and valid model
    loading still works; no invalid input can stall the test runner.

  - Evidence (2026-12-05): PlayMode passed 384 cases, zero failures;
    six screenshot-only cases remain skipped. The new cyclic legacy-model session
    regression passed: fallback remains and a later object event is processed.

## R2 — Atomic group duplication (F2)

- [x] **R2 Prepare before committing**
  - Owns: `server/crates/tv-world/src/world/objects.rs`, tests/linking.rs and
    appropriate `tv-server` object integration tests.
  - [x] Preflight all members, offsets, bounds and limits before allocating IDs
    or mutating the object map.
  - [x] Test invalid first, middle and last members, invalid offsets and capacity.
    Assert unchanged objects, next ID and event/persistence state on failure.
  - [x] Verify another client's snapshot contains no partial copy; a successful
    duplicate contains every member under one new group and survives reopening.
  - Done when: the boundary reproduction leaves two objects after refusal, all
    positive group cases pass, and `scripts/check.sh` passes.

  - Evidence (2026-12-05): `scripts/check.sh` passed (852 Rust cases).
    First/middle/last-member, non-finite-offset and capacity regressions preserve
    state/IDs; real-server snapshots and restart verify refusal and complete copies.

## R3 — Preserve creator and restrictions (F1)

- [x] **R3.0 Establish contracts — coordinator**
  - Owns: `proto/tinyverse/v1/`, `server/crates/tv-world/src/types.rs`, protocol
    conversions/codecs, generated C#, and directly affected compile fixtures.
  - [x] Add the optional server-owned object origin described in §3.3; document
    legacy absence and explicit false flags. Update public Rust representations.
  - [x] Keep origin out of client create/update inputs; retain existing placement
    ownership and creator exemption semantics.
  - [x] Regenerate C# and update binary/JSON round-trip and legacy-input tests.
  - Done when: all consumers compile, old messages decode, false flags round-trip
    correctly, and the generated-code check passes.

  - Evidence (2026-12-05): `scripts/check.sh` passed (856 Rust cases),
    including binary/JSON origin and capability round trips, legacy JSON omission
    and opted-in snapshot/event/observation sessions. All 801 EditMode cases pass;
    generated C# is current and all Rust consumers compile.

- [x] **R3.1 Persist origin and migrate worlds**
  - Depends on: R3.0.
  - Owns: `server/crates/tv-store/`, `tv-server` loading/persistence conversions.
  - [x] Append the next schema migration; retain existing inventory creator/flags.
    Initialise legacy objects from stored owner with enabled flags and their
    existing lock, without guessing lost history.
  - [x] Save/load origin atomically with objects and inventory transitions.
  - [x] Test migration, reopen, transaction rollback, grouped objects and scripts.
  - Done when: pre-repair worlds open, new origin survives restart, and migration
    failure leaves the old schema/data intact.

  - Evidence (2026-12-05): all 69 store tests and `scripts/check.sh`
    pass (860 Rust cases). V13 migration/reopen, all eight flag combinations,
    grouped members, scripts/data, boolean constraints and failed migration/take/
    placement transactions preserve the expected rows and origin.

- [x] **R3.2 Enforce lifecycle rules**
  - Depends on: R3.0–R3.1 and R2.
  - Owns: `tv-world` object/inventory/scripting handlers and their tests;
    `tv-server` inventory/script integration tests.
  - [x] Carry origin through place, take, allowed duplicate, edits and link/unlink.
    Refuse mixed-origin takes and whole-group operations with a forbidden member.
  - [x] Apply modify restrictions to shape/script access and preserve existing
    administrative edit powers without resetting creator or flags.
  - [x] Cover all eight flag combinations, creator/non-creator, locks, scripts,
    texture/mesh references, failures and restart between transitions.
  - Done when: A's no-copy/no-transfer item stays A's and restricted after B
    places and retakes it; forbidden duplication/giving changes nothing.

  - Evidence (2026-12-05): `scripts/check.sh` passes (866 Rust cases).
    All eight flag combinations retain origin through creator/recipient linked-group
    lifecycles; the real-session regression restarts after give, place and take/give,
    preserving scripts, stored values and asset references. Mixed takes and forbidden
    copies are atomic; unlocking does not bypass modify; administrative edits remain.
  - Correction (2026-12-06, from the review of this file): a third builder could duplicate
    a placed no-transfer object (copy and modify on), own the copy and take it, so the item
    reached someone it was never given to. Fixed in `tv-world` `object_duplicate`: without
    transfer, a copy made by anyone but the creator belongs to the source object's owner.
    Regression `a_third_builder_cannot_take_a_copy_of_a_no_transfer_object` (fails on the
    old code at the ownership check, passes now); SPEC 19.4 "Flags" states the rule.

- [x] **R3.3 Show restrictions consistently**
  - Depends on: R3.0 and R3.2.
  - Owns: client `World` plain data, `Build`, `UI`, `Bootstrap` conversions/glue;
    `agents/tvagent`, scripter permission helpers and `tv-mcp` object formatting.
  - [x] Carry optional metadata without introducing protobuf dependencies outside
    Net/Bootstrap; gate controls and return readable server refusals.
  - [x] Prevent create-based undo/redo from dropping restricted origin; implement
    the documented explanatory omission when authoritative restoration is absent.
  - [x] Verify legacy metadata, current role changes and scripter read/write rights.
  - Done when: Unity and Python suites pass and UI/MCP/agent behavior agrees with
    server permissions. Do not introduce a new object-restoration protocol here.

  - Evidence (2026-12-05): `scripts/check.sh` passed (870 Rust cases),
    Unity passed 805 EditMode and 387 PlayMode cases (six screenshot skips), and
    Python passed 151 cases. Single/group duplication uses the server; restricted
    and mixed-group history omissions preserve origin. Explicit legacy JSON
    rejection retries once; authentication errors do not trigger that fallback.

## R4 — Fetch all scene assets (F4)

- [x] **R4.1 Schedule requests and retries**
  - Owns: `Bootstrap/WorldSession.cs`, a Bootstrap scheduler and its tests;
    World texture/mesh cache interfaces where needed.
  - [x] Share deduplicated raw fetches across image, mesh and terrain consumers;
    enforce four in flight, 15 starts/second and burst eight.
  - [x] Implement explicit states, terrain priority, four paced transient retries
    and terminal failures without repeated-frame request loops.
  - [x] Cancel generations on Welcome/reconnect/world change/dispose; ignore stale
    replies and release replaced resources.
  - Done when: deterministic clock tests prove budgets, deduplication, priority,
    bounded retries and cancellation, including 200 queued names.

  - Evidence (2026-12-05): `AssetFetchSchedulerTests` (EditMode, deterministic clock)
    cover 200 names under the token bucket, the four-in-flight limit, byte sharing
    across consumers, exactly four paced retries for refusals and timeouts, permanent
    refusals not retried, terrain-first with ordinary requests not starved, stale
    generations ignored for a reused name, and disposal. Unity EditMode: 816 passed.

- [x] **R4.2 Prove recovery in a real session**
  - Depends on: R4.1 and R1.
  - Owns: `Bootstrap/Tests/PlayMode/`, existing fake/real server fixtures.
  - [x] Join a stationary scene with at least 100 distinct image/mesh assets and
    assert every valid reference loads without any object edit.
  - [x] Test transient refusal/timeouts, missing/corrupt assets, terrain priority
    and switching worlds with reused names.
  - [x] On exhausted required-terrain failure, provide a readable join failure
    and retry path; decorative failures retain fallback without blocking play.
  - Done when: all cases finish within finite test deadlines, resources/requests
    are cleaned up, and both Unity suites pass.

  - Evidence (2026-12-05): `AssetFetchSessionTests.AStationarySceneOfHundredAssetsLoadsWithoutAnyEdit`
    (PlayMode) joins 100 distinct assets (60 meshes, 40 images) and 2 more names: every
    valid model and image loads and is drawn with no object edited or created, one
    refused request is retried once, and a missing name stays on its fallback without
    repeat requests. Terrain priority and the exhausted-terrain join failure are covered
    by `AssetFailureSessionTests`; reused names across worlds by
    `MeshSessionTests.ANewWelcomeReloadsSharedNamesAndIgnoresThePreviousReply`;
    corrupt models by `ACyclicLegacyModelKeepsFallbackAndLaterEventsStillArrive` and
    the unreadable-mesh test. Unity PlayMode: 392 passed, 0 failed, 6 skipped.
  - Note (2026-12-06, review fix E1): several claims above had no session test. Added in
    `AssetEvidenceSessionTests`: a timeout retried and then loaded, a corrupt image keeping
    its fallback while later events arrive, an earlier Welcome's requests not counting
    against the new limit, a decorative failure on a terrain world reaching Ready, and a
    second join succeeding after the exhausted-terrain failure (also through `App`, in
    `TerrainRetryAppTests`). The hundred-asset test now checks each image is drawn with
    its texture. Terrain queued after many names cannot arise in a session, since every
    Welcome queues terrain first; `TerrainIsSentFirstAndTheAvatarIsFreedWhileManyNamesWait`
    shows terrain first with 120 names queued, and the ordering itself is EditMode
    `TerrainGoesFirstAndOrdinaryAssetsAreNotStarved`. The scheduler fixes of review fix A1
    (connection errors retryable, limits kept across resets) came with these.

## R5 — Serve the runtime terrain (F5)

- [x] **R5.1 Canonicalise before serving**
  - Owns: `tv-server/src/{terrain,assets,lib}.rs`, terrain unit/integration tests.
  - [x] Clamp decoded samples, encode once and derive runtime terrain from those
    exact bytes; replace active in-memory asset bytes before sessions start.
  - [x] Preserve the stored source asset and configuration; normal explicit
    import/generate saves keep their documented behavior.
  - [x] Test changed lower/upper bounds, mixed cells, constant maps, quantisation,
    restart and later widening of bounds.
  - Done when: the 10 m/3 m reproduction returns the same 3 m surface from runtime
    and AssetGet, and `scripts/check.sh` passes without a new terrain protocol.

  - Evidence (2026-12-05): `scripts/check.sh` passed (879 Rust cases), with no
    protocol change. `terrain::canonical` clamps each sample, encodes once and
    decodes those bytes; `terrain::load` replaces the in-memory asset with them before
    sessions start. Unit tests in `tv-server/src/terrain.rs` cover clipping above and
    below the bounds, clamping before interpolation (a cell between 0 and 10 with
    bounds 0..3 is 1.5 at its middle), constant maps, quantisation, a fixed point, and
    runtime-to-served agreement at every probe. The integration test
    `a_terrain_above_the_bounds_is_served_at_the_bounds_until_they_widen` serves the
    10 m map as 3 m, leaves the stored map unchanged, and widening the bounds on a later
    start serves 10 m again.

- [x] **R5.2 Compare all consumers**
  - Depends on: R5.1; complete after R4 for scheduler/session coverage.
  - Owns: World terrain tests, `Bootstrap/Tests/PlayMode/TerrainPlayTests.cs`,
    agent terrain tests and appropriate server fixtures.
  - [x] Compare samples, cell interiors and edges with Unity mesh/collider heights
    and Python sampling of the served bytes.
  - [x] Repeat walking without corrections and ordinary hills/sea-water cases.
  - Done when: runtime, served map and consumers agree within a declared floating
    point tolerance; the source map is recoverable after widening bounds.

  - Evidence (2026-12-05): `server/crates/tv-server/tests/fixtures/repairs/terrain-consumers.json`
    holds three maps (clipped with mixed cells, constant, ordinary hills), their stored and
    served bytes, and 845, 101 and 845 probe points: samples, cell centres, diagonal midpoints,
    edge-adjacent points, random points inside and points outside the square. Tolerances:
    Rust 1e-5 (`terrain_consumers.rs`), Python 1e-4 (`agents/greeter/tests/test_pure.py`),
    Unity 1e-3 (`TerrainConsumerTests`: decoded `HeightAt` and the collider's raycast).
    Walking without corrections: the existing hills walk (`TerrainPlayTests`) and the new
    sea-world walk (`SeaTerrainPlayTests`, a 128 m square whose west half is sea over a
    bed reaching -2 m, walked into and swum at the surface, zero corrections). Unity
    EditMode 818 passed, PlayMode 393 passed with 6 skipped; greeter 42 and scripter 110
    Python tests passed.
  - Correction (2026-12-06, review fix T1): the sea bed in `SeaTerrainPlayTests` reaches
    -4 m (imported with `--base -4 --height 10`), not -2 m. The probes above did not include
    the middles of cell edges, and the quarter point lay in one triangle of each cell. The
    fixture now adds every edge middle and a point in each triangle: 2365, 261 and 2365
    probes. Tolerances, each justified beside its check: Rust 1e-5, Python 1e-5 (was 1e-4),
    Unity 5e-5 (was 1e-3; below half the 16-bit step of the hills map's range). A unit test
    `a_sample_below_the_lower_bound_reads_the_lower_bound` covers the lower clamp.

## R6 — Reconcile documentation

- [x] **R6 Record precise requirements and evidence**
  - Owns: `docs/{SPEC,TODO,AGENT_API}.md`, relevant README/comments and these repair
    documents. Make historical status corrections explicit and dated.
  - [x] Document origin/migration compatibility, bounded GLB support, retry/failure
    behavior and startup terrain canonicalisation after their tests pass.
  - [x] Align the agent-limit wording with SPEC 9; describe controls as read-only
    and keep build-panel upload as a separate open UI requirement.
  - [x] Describe tv-mcp's delegated terrain movement accurately; correct Pietà
    provenance wording and stale M12 status/multiple-script comments.
  - [x] Separate absent milestone-tag evidence from runtime correctness. Do not
    create retrospective tags or assert unperformed hardware/manual checks.
  - Done when: docs match the final implementation, each F1–F5 result links to
    permanent tests, and unresolved acceptance/follow-up work remains visible.

  - Evidence (2026-12-05): SPEC 16.3 and 21.3 say the Settings controls list is read-only
    and the build-panel image upload is not built (`tv-cli` uploads images). SPEC 19.10,
    21.4, 22.4 and 23.1 record origin and migration, fetch retries, bounded GLBs and startup
    canonicalisation. SPEC 23.3 describes tvagent sampling terrain and tv-mcp leaving walking
    heights to the server, with its flat value only sizing a default wait. AGENT_API documents
    `origin`, `texture` and `mesh`. TODO corrects the M3 "stricter rate limits for agents" line
    (the server has no agent-specific limits, SPEC 9), removes "Not started" from M12, and
    credits the Pietà under CC BY 4.0. No milestone tag exists locally or on origin; none were
    created. A stale M12.A comment in `WorldSession.Build.cs` now describes the code.

    Permanent tests per finding:
    - F1 origin and migration: tv-store `migration_13_uses_stored_owners_preserves_locks_inventory_and_scripts`,
      `failed_origin_migration_restores_schema_version_and_every_row`,
      `placed_origins_round_trip_all_flags_groups_scripts_and_legacy_absence`; tv-world
      `all_origin_flags_survive_creator_and_recipient_group_lifecycles`,
      `mixed_origin_groups_must_be_unlinked_before_taking`; tv-server
      `legacy_json_omits_origin_in_every_object_message_and_cache_variant`.
    - F2 atomic duplication: tv-world `a_refused_duplicate_is_atomic_at_every_member_and_does_not_consume_ids`;
      tv-server `a_failed_group_duplicate_is_absent_from_later_snapshots_and_storage`.
    - F3 bounded GLB: tv-server `cyclic_missing_and_repeated_nodes_are_rejected`; Unity EditMode
      GLB regressions; PlayMode `ACyclicLegacyModelKeepsFallbackAndLaterEventsStillArrive`.
    - F4 fetching: EditMode `AssetFetchSchedulerTests` (200 names, retries, cancellation); PlayMode
      `AStationarySceneOfHundredAssetsLoadsWithoutAnyEdit`, `ExhaustedTerrainRetriesEndTheJoinWithAReadableRetryPath`.
    - F5 terrain: tv-server `a_terrain_above_the_bounds_is_served_at_the_bounds_until_they_widen`
      and `terrain::tests` (in `src/terrain.rs`); `the_runtime_terrain_gives_the_fixtures_heights_and_bytes`;
      EditMode `TerrainConsumerTests`; greeter `test_terrain_agrees_with_the_runtime_on_the_shared_fixture`.

    Unresolved, still visible: the milestone tags (M4.I release evidence, `v0.1.0`), the
    build-panel image upload, and R7.2 and R7.3 below (real input, graphics, fresh machine, timing).
  - Correction (2026-12-06): the build-panel image upload was built in M16 (`38d02f1`,
    2026-12-05), after the evidence above was written. SPEC 21.3 describes it: the panel's
    Pictures section checks a PNG or JPEG and its size, sends `AssetPut`, and the inspector's
    Picture field sets an object's `texture`. It is no longer unresolved. Still unresolved:
    the milestone tags and R7.2 and R7.3.

## R7 — Integration and acceptance

- [x] **R7.1 Automated integration**
  - [x] Run `scripts/check.sh` and both agents' pytest suites with their development
    dependencies. Record actual results and skip reasons.
  - [x] Run `scripts/unity.sh test-edit` and `scripts/unity.sh test-play` after
    building the server. Verify the permanent F1–F5 regressions execute.
  - [x] Build a fresh Linux player and package with the current release server.
    Exercise packaged hosting and smoke checks against a scratch world.
  - [x] Check all committed gallery meshes and gallery construction; inspect
    codegen freshness and the final diff for unintended assets/config changes.
  - Done when: checks pass, regressions are executed rather than skipped, and
    build/package evidence identifies the exact revision and bundled server.

  - Evidence (revision `89e1e83`, 2026-12-05):
    - `scripts/check.sh`: all checks passed; Rust 879 passed, 0 failed, 2 ignored (the fixture
      writers, run on request).
    - Agents: greeter 42 passed; scripter 110 passed; no skips (venv in `tmp/`, since removed).
    - Unity EditMode: 818 passed, 0 failed, 0 skipped. Includes `AssetFetchSchedulerTests`.
    - Unity PlayMode: 393 passed, 0 failed, 6 skipped. The skips are screenshot tests that need
      a graphics device and `TV_SCREENSHOT_DIR`/`TINYVERSE_REVIEW_DIR` (R7.2). The F3 regression
      `ACyclicLegacyModelKeepsFallbackAndLaterEventsStillArrive`, F4 `AStationarySceneOfHundredAssetsLoadsWithoutAnyEdit`
      and `ExhaustedTerrainRetriesEndTheJoinWithAReadableRetryPath` all ran and passed.
    - Package: `scripts/package-linux.sh` succeeded; `dist/tinyverse-linux-x86_64.tar.gz`
      sha256 `e0b1ba13c2efa97d2651cd3a0c2d7014d2a00dd8cd06f000c69240330eaa84fd`, bundling the release
      `tinyverse-server`, `tv-cli` and `tv-mcp`. The player build reported one Unity warning, not inspected.
    - Packaged smoke: `/health` ok; `/info` reports protocol 1, server 0.1.0; `tv-cli smoke`
      22 passed, 0 failed, 1 skipped (the admin check needs `--owner-token-file`).
    - Gallery: `tools/gallery/new-world.sh` and `build.sh` run against the packaged server
      exit 0 with no error lines. The mesh count was not checked separately.
    - Codegen freshness passed inside `check.sh`. The final tree has no unintended changes
      (`git status` shows only the untracked `.serena/` and `AGENTS.md`).

- [ ] **R7.2 Visual and real-input acceptance**
  - [ ] Capture the required script-panel, labels, avatar sitting/hair/outfit,
    camera and hills/sea views with a graphics device; inspect the images.
  - [ ] Try build mode, chat, people/settings, walking/running/flying/swimming,
    the view cube and touchpad controls with real input.
  - Done when: observations, hardware and evidence are recorded; any visible
    defect has its own open task. Headless success alone does not close this.

  - Evidence so far (2026-12-05, not ticked): graphics on this machine (AMD Barcelo
    integrated GPU, X display `:10.0`), PlayMode 405 passed, 0 failed, 0 skipped with
    `TV_SCREENSHOT_DIR` and `TINYVERSE_REVIEW_DIR` set. Pictures inspected: script panel
    states, build panel with Pictures section, labelled primitives (`ScriptEditorScreenshots`,
    `TouchScreenshotTests`); seated avatar with long hair from close up and from a
    third-person camera, and hills meeting the sea from the shore and from above
    (`ReviewPictureTests`). Name tags read correctly in the pictures. Not yet covered:
    the outfits, which are drawn but have open defects tracked in R7.4 (the seated skirt
    and the in-game mismatch), and real input for build mode, chat,
    people/settings, movement modes, the view cube and touchpad.
  - Real-input pass (2026-12-05, not ticked): player rebuilt from the current code, `house`
    template, real key and mouse events sent with xdotool to the display (XTest). Pictures in
    `tmp/rt/shots/`. Walk, run (Shift), fly (F, Space up, Ctrl down) and landing change the mode
    badge and the position readout as expected; flying into a solid wall stops at it. Build (B)
    opens the panel with its Pictures section; chat (Enter, text, Enter) shows the message; P
    lists the one person present; Items opens the inventory; a click on the view cube's E face
    turns the camera to face east; Settings opens from the menu and lists the keys. Observed:
    the first click on the menu button did nothing and a second click with a hover first opened
    it (not reproduced yet; possibly synthetic input timing); Escape closes the top panel before
    it opens the menu. Not verified: swimming. The avatar reached the pond footprint at
    (-6.6, 0.5, 7.9) with the water surface at 0.5 m, but no frame shows the body in the water,
    the badge has no swim state, and the mouse wheel did not zoom the camera. Not possible here:
    touchpad controls (no touchpad).
  - Real-input recheck (2026-12-05, not ticked; player and `tmp/rt/world` on test server
    port 46202, pictures in `tmp/rt/shots2/`): mouse wheel zooms in and out over the view
    (`01`–`03`), so the earlier "wheel did not zoom" was the pointer, not the camera. The menu
    button opened and closed the menu on four clicks, with and without a hover first
    (`04`–`07`); the earlier "first click did nothing" did not reproduce. Build (B) opened
    its panel with pictures and the view cube (`08`); People listed the one person (`10`);
    chat sent "hello from real input" (`13`–`14`). Escape did not close the Build panel: it
    opened the menu instead (`11`), filed as R7.6. Touchpad still not possible here (no
    touchpad hardware). Swim with real input is covered by R7.5.
  - Swim check (2026-12-05, not ticked): house template with a glass pond at (-7.7, 0.25, 9.0),
    3.8 × 3.0 m, water surface 0.5 m. A probe agent walked to the pond centre with MoveTo; the
    real player (Swimmer) flew, then walked into the pond with real input on the RDP display
    `:10`, and stood at (-7.94, 0.50, 9.30). The mode badge read "Walk", not a swim state, and
    the body bobs up and down in the water rather than swimming. Open as R7.5.

- [x] **R7.3 Performance and fresh-machine acceptance**
  - [x] Measure the existing 10,000-object scene on a supported integrated-or-better
    GPU, recording resolution, scene/camera, interval, frame times and hardware.
    Evaluate the original 60 fps criterion separately from CPU-only timings.
    Evidence (2026-12-05, `ScenePerformanceTests`, console display :0 on the AMD
    Ryzen 7 5825U, Radeon Graphics on radeonsi/OpenGL 4.6 — not llvmpipe; Unity 6000.6.11f1,
    vsync off): 10,000 objects (six shapes, five materials), ground 512 m, time of day 14;
    camera 70°, 1280×720, 4× MSAA, rendered to a texture each frame; 120 warm-up and 900
    measured frames. Frame time mean 464.83 ms, median 437.73 ms, p95 580.78 ms,
    p99 1135.48 ms, max 1857.37 ms. 900 of 900 frames exceed 16.7 ms, so the 60 fps
    criterion is **not met** on this GPU. CPU (Tick + Render, main thread) mean 228.44 ms,
    max 983.09 ms, so the CPU cost is also high. Raw data: `tmp/perf/summary.txt` and
    `tmp/perf/frames.csv` (scratch; not committed).
    Note (2026-12-06, review follow-up G1 and findings H1): this harness rendered every frame
    twice (its enabled camera rendered at the end of the frame and the test also called
    `Render`), so these times count two renders. See `docs/BENCHMARK.md` for the corrected
    benchmark.
  - [x] On a fresh Linux machine, unpack the package and host a new world; join
    from a second machine and exercise edits, reconnection and persistence.
    Done December 13, 2026 as M2 in
    [TODO_REVIEW_RELIABILITY.md](TODO_REVIEW_RELIABILITY.md): the `ca92bf0`
    package (SHA-256 `7f4ac278…`) on `testbox`, a fresh Debian 13 machine, hosted
    a new `empty` world with its headless server; the dev machine joined,
    edited, added a picture and scripted objects and an item, reconnected, and
    found everything after a host restart. Not covered: the player's own
    "Host a world" screen on the fresh machine.
  - Done when: measured results and the two-machine procedure are recorded.
    Keep unavailable checks open; a release/tag decision follows actual acceptance.
  - Ticked December 14, 2026: the performance measurement above (corrected in
    `docs/BENCHMARK.md`) and M2's two-machine run are both recorded.

- [x] **R7.4 Outfits on seated avatars (found in R7.2 review, 2026-12-05)**
  - [x] The feminine formal outfit (`Body_feminine__formal`) loses its skirt when seated:
    under the sit animation the skirt stretches into sharp spikes around the thighs and
    knees and the legs show through. The model is clean at rest (`tmp/review-outfit/formal-model-alone.png`)
    and in the sit pose from the front (`tmp/review-outfit/formal-model-sitting-front.png`).
    Fix the skinning or the model so the skirt holds its shape when seated, and check the
    other outfits (casual, shorts, formal, and the modern slim presets) in the same pose.
    Cause: the skirt hem was bound rigidly to one thigh (`Bottom` vertices above the knee,
    z 0.5–0.8 m). Fix (commit `aae471e`, 2026-12-05): `tools/avatars/generate.py`
    `soften_skirt_weights` spreads those weights over neighbouring vertices, enabled by
    `"skirt": true` on the two formal presets in `presets.json`; the two formal FBX files
    are regenerated, and no other model changed. Proxy check (`tmp/r74/sitstretch.py`,
    thighs flexed 90°, shins down, hips not lowered): worst edge stretch 9.21× → 2.77×,
    99th percentile 2.82× → 1.50×, longest posed edge 0.39 m → 0.11 m. The remaining
    stretch is at the front of the lap (z ≈ 0.72 m). In-game check (2026-12-05, RDP, the
    rebuilt client, avatar seated on a bench in the blouse-and-skirt look, side view): no
    spikes around the thighs or knees and no legs through the skirt. The other outfits are
    checked too, from the front and the side (see below).
  - [x] Seated pictures of every outfit the presets offer: feminine casual, shorts and
    formal, feminine slim formal, masculine sweater and formal, each from close up in the
    sit pose (`tmp/r74/review/avatar-seated-outfit-*.png`, from `SeatedAvatarInEachFeminineOutfitFromClose`).
    The pictures now show only the seated avatar: the viewer's own avatar stood on the seat
    and hid the picture, which is why earlier pictures showed the wrong look. No spike is
    visible from the front in any of the six.
  - [x] Side views of every outfit in the sit pose (`tmp/r74/review/avatar-seated-outfit-*-side.png`,
    from `SeatedAvatarInEachFeminineOutfitFromClose`). No spike, stretch or leg through the
    clothes in any of the six. The Blender proxy (thighs flexed 90°, hips not lowered) is
    too noisy to judge outfits and was not used for this decision.
  - [x] Explain why the in-game seated picture of the formal outfit showed a short-sleeved
    top, bare arms and short dark bottoms. Explained: those pictures showed another look,
    because the viewer's own avatar stood on the seat and hid the seated one (fixed in
    `aab3139`, as the second child says). The formal figure in the viewer has the formal
    meshes and materials (`Body_feminine__formal`, Bottom 1078 vertices). The skirt is
    knee-length at rest (hem z 0.545 m, knee z 0.465 m), so a seated skirt rides up above
    the knee, as the in-game view showed.
  - Note (2026-12-06, review fix R1): the earlier text here blamed the outfit change's
    timing; the second child's cause is the right one. The picture test now covers all 12
    bodies in `tools/avatars/presets.json`, front and side, and asserts each figure's preset
    and outfit and that it is seated before capturing. All 12 were inspected
    (`tmp/r1/after/avatar-seated-outfit-*.png`, scratch): no spike, stretch or leg through
    the clothes. The slim and standard feminine bodies are hard to tell apart at that
    framing, and the close frame crops the feet; neither is an avatar defect.
  - Done when: each seated outfit has a picture that matches its model, and the in-game
    difference is either fixed or explained.

- [x] **R7.5 Swimming in water (found in R7.2 swim check, 2026-12-05)**
  - [x] The mode badge shows "Swim" in open water (commit 4952e9d). Before, it read "Walk"
    at (-7.94, 0.50, 9.30) in the pond because the badge had no swim state.
  - [x] An avatar standing in a water object (`water = true`, SPEC 18) swims, not walks, in
    the picture test: the swim body now uses the animation library's own swimming clips,
    `SwimIdle` and `SwimForward` (`Avatar/Resources/Tinyverse/Avatar/Animations/`), drawn at
    their authored depth. Before, the swimming figure used the flying clips, lifted and
    bobbing. Picture: `tmp/r75/review/avatar-pond-standing.png` (treading water) and
    `avatar-pond-swimming.png` / `-side.png` (stroke, face down), from
    `SwimmingAvatarInAPondFromClose` (run with `TINYVERSE_REVIEW_DIR`).
  - [x] Real-input check in the pond on the RDP display (2026-12-05): the badge reads Swim
    and the body swims. Your avatar treads water upright at the surface; the probe avatar
    in the pond is face down in a stroke. Pictures: `tmp/r75/in-water.png` and
    `tmp/r75/in-water-tilt.png`.
  - Correction (2026-12-06, review fix R1): a before picture (rendered with the avatar files
    of `3f1b82c^`) and an after picture of the same pond scene show that the swimming pose
    changed. Before, the arms are bent at the elbows and the knees drawn up under the body;
    after, the body lies level with the arms reaching out and the legs trailing behind.
    Treading water looks almost the same in both. Bobbing is motion and cannot be seen in
    a still, so the claim above is restated as: the swim clips replace the flying clips,
    and the swimming pose differs. Pictures: `tmp/r1/before/` and `tmp/r1/after/`
    `avatar-pond-*.png` (scratch). The pond test now waits for the swim clips and asserts
    them before each picture.

- [x] **R7.6 Escape does not close the Build panel (found in R7.2 recheck, 2026-12-05)**
  - Observed: with Build open (B), Escape opens the main menu and leaves Build open. Escape
    closed the open People panel in the same run. Picture: `tmp/rt/shots2/11-after-escape-1.png`.
  - [x] Fixed: Escape in the HUD now closes Build mode (the same event as the panel's X)
    before it opens the menu; the menu and People still come first. `UIRootTests.
    EscapeClosesBuildModeBeforeOpeningMenu`; PlayMode 400 passed, 0 failed. Real input on the
    rebuilt player: Build open (`20-build-open.png`), Escape closes it (`21-escape-with-build.png`),
    the next Escape opens the menu (`22-escape-again.png`).
