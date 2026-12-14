# Tinyverse Follow-up Findings TODO

Status: done, 2026-12-08, except L6, which is carried forward (no failure seen). Z1's checks passed at
`95ab60a` (Rust 1006, EditMode 877, PlayMode 436 passed with 21 skipped, agents 128 + 36 + 98) and its
final benchmark at `06f331f` matches B2 (plain means 9.65-9.72 ms, 0 slow frames). Requirements are in
[SPEC_FOLLOWUP_FINDINGS.md](SPEC_FOLLOWUP_FINDINGS.md). The 60 fps acceptance
stays with G1 in [TODO_REVIEW_FOLLOWUP.md](TODO_REVIEW_FOLLOWUP.md).

## Work order

H1 and H2 come first, so every later measurement uses one correct harness and
one qualifying setup. B1 follows; B2 and B3 only after B1 is measured. The L
tasks and C1 are independent of the rendering work and of each other, except
that L1 and L2 both touch the hub's store waits (do them in one stream).
V1 touches the same hub and store code as L1 and L2: run it after them or in
the same stream. V2, V3 and V4 are independent of everything else. Take
performance measurements on a quiet machine. Tick an item only after its
evidence is recorded beside it.

## H — Measurement

- [x] **H1 Render once per frame in the benchmark**
  - Owns `World/Tests/PlayMode/ScenePerformanceTests.cs` and
    `ScenePerformanceProfileTests.cs`.
  - [x] Render the scene once per frame, as the player does; record camera
    renders per frame and fail the run if it is not 1.
  - [x] Record mean, median, p95, p99, max, frames over 16.7 ms, draw calls,
    SetPass calls, renderer and device name.
  - [x] Re-measure the current code under H2's setup as the new baseline; note
    in TODO_REPAIRS R7.3 that its figure counted two renders per frame.
  - Done when the benchmark reports one render per frame and a new baseline is
    recorded.
  - Interim baseline (not qualifying: another project's Chromium build kept the load at 6-11):
    three player runs at `d512857` gave means 219.0, 209.5 and 202.9 ms (p95 286.1, 255.6,
    251.8 ms), 8,099 draw calls, 8,003 SetPass calls, 1.000 renders/frame, 900 of 900 frames over
    16.7 ms.
  - Baseline (2026-12-06 20:48, `64b88a6`, `scripts/bench.sh --no-build --runs 3` after a separate
    build run; load 1.75 at the start, 2.6-3.2 during the runs, which is mostly the benchmark itself;
    no other Unity or cargo): means 196.31, 196.25 and 195.91 ms (spread 0.2%); medians 192.78,
    191.76, 190.58 ms; p95 210.62, 210.12, 210.50 ms; p99 226.80, 230.13, 227.86 ms; max 259.68,
    255.63, 257.53 ms; 900 of 900 frames over 16.7 ms in each; 8,099 draw calls, 8,003 SetPass
    calls, 1.000 renders/frame; AMD Radeon Graphics (RADV RENOIR), Vulkan. Raw data:
    `tmp/bench/baseline-quiet/run1..3` (scratch, not committed). This is the figure B1 is
    compared against.

- [x] **H2 Choose a qualifying measurement setup**
  - Owns `scripts/` (a benchmark runner if useful) and the docs' description of
    the setup.
  - [x] Try a Linux player build on a physical display with the AMD driver;
    otherwise document the editor on Vulkan. Record why.
  - [x] Refuse a verdict on a software renderer (llvmpipe) and record the
    machine load for each run.
  - Done when one documented command produces a qualifying run.
  - Evidence (2026-12-06, commit `20383a7` and the load limit after it): the benchmark core is
    `World/Benchmark/SceneBenchmark.cs`, shared by the PlayMode tests and a development Linux player
    started with `-tv-bench <dir>`. It counts renders of its camera and fails unless every measured
    frame had exactly one; an extra render per frame (`TINYVERSE_PERF_EXTRA_RENDERS=1`) gave 2.000
    renders/frame, FAILED and exit 1. It writes `summary.txt`, `results.json` and `frames.csv` with
    the times, draw/SetPass calls, triangles, renderer, API, settings and revision. Qualifying setup
    (`docs/BENCHMARK.md`): `scripts/bench.sh`, the player in batch mode with `-force-vulkan` on the
    AMD GPU (RADV RENOIR); a windowed Vulkan player cannot present on the RDP display and OpenGL
    there is llvmpipe. In batch mode Unity renders no camera by itself, so the benchmark renders it
    once per frame by hand (`render_mode` records it). The runner refuses with another Unity or
    cargo process or a 1-minute load above 2.0 unless forced, and gives no verdict on a software
    renderer or a failed render count. Decided by the user, 2026-12-06: the editor-only assembly
    `Tinyverse.World.Benchmark.Editor` (builds the player; never shipped, referenced by nothing)
    and the inert benchmark runner in the World assembly are accepted. EditMode 860 passed;
    PlayMode 424 passed, 0 failed, 12 skipped.

## B — Batching

- [x] **B1 Batch plain objects; share picture materials**
  - Owns `World/ObjectRegistry.cs`, `World/PrimMaterials.cs`,
    `World/Shaders/Prim.shader`, World tests.
  - [x] Blocks carry only `_PrimColor` and `_Highlight` for objects without a
    picture.
  - [x] Objects with a picture (or a model's image) use a cached material per
    picture and material kind, released when unused and rebuilt on reload.
  - [x] Keep tint, highlight, outline, glass, two-sided materials, shadows and
    remote edits as now; correct the comment above `ApplyProperties`.
  - [x] Tests: identical plain objects batch (draw-call count); picture and
    model objects still draw textured; colour change, highlight and a reloaded
    picture show. Existing picture, model and live-asset tests pass.
  - [x] Measure with H1 under H2's setup and record the result.
  - Done when the tests pass and the measured draw calls fall as G1 predicted
    (about 1,700 or fewer in the benchmark).
  - Evidence (2026-12-06, commits `9444178` and `b90efe5`): property blocks hold only `_PrimColor`
    and `_Highlight`. An object with a picture (texture asset, or a model's embedded image) draws
    with a material from `PrimMaterials.AcquirePicture`: a copy of the kind's asset material (or
    its two-sided copy) with `_MainTex` and `_UseTex` set, cached by (picture, kind, two-sided),
    counted per user, destroyed by the last release, and swapped on every user when a picture
    reloads. The shader is unchanged; the comment above `ApplyProperties` now says why.
    - Tests: six EditMode `PictureMaterialTests` (plain blocks, sharing, model image, reload,
      lifetime; five failed with the old blocks, the colour/highlight guard passes either way);
      PlayMode `IdenticalPlainObjectsBatch` on the AMD GPU (Vulkan, editor): 400 identical
      plain objects draw 11 draw calls, 409 with old-style blocks (limit 100);
      `PicturedObjectsReviewTests` renders plain, pictured, model and highlighted objects in
      every kind and checks pixel colours (plain matte #C25553; checker quadrants #DA7F4F and
      #495AB0; a red tint cuts the picture's other channels; the model shows its own image).
      Old and new renders match within 6 levels on every pixel. The three session asset tests
      now read the picture from the drawn material. I re-ran both graphics tests on the GPU:
      passed with the same readings. EditMode 866 passed; PlayMode 438 total, 424 passed,
      0 failed, 14 skipped (the graphics tests skip under `-nographics`).
    - Benchmark (`bench.sh --runs 3`, `9444178`, quiet): means 15.40, 15.48, 15.37 ms;
      medians 15.34, 15.40, 15.29; p95 16.25, 16.42, 16.29; p99 17.10, 16.95, 16.97; max
      18.54, 21.33, 18.20 ms; 18, 24 and 19 of 900 frames over 16.7 ms; 1,665 draw calls and
      93 SetPass calls (baseline: about 196 ms, 8,099 and 8,003). Not yet 60 fps over the whole
      interval: B2.

- [x] **B2 Trim the remaining cost**
  - Depends on B1. Owns the URP assets in `Assets/Settings/` (integration
    task's approval needed) and any new render feature under `World/`.
  - [x] Find what needs the depth texture (and SSAO, if on); turn off what the
    client does not use, with before/after pictures showing no visible change.
  - [x] Reduce glass draw cost while glass still looks right in the benchmark
    view and the review pictures.
  - [x] Add a mixed benchmark variant with pictures and models.
  - Done when each change is measured and recorded, and the review pictures
    are unchanged or the difference is accepted.
  - Evidence (2026-12-07, commits `e7e3914`–`315dba2`):
    - Depth and opaque textures (`e5f62ed`): nothing in the client reads them; turned off in
      `PC_RPAsset`. No measurable speed change and no visible difference.
    - SSAO (`315dba2`): the user chose to keep it as a client setting, off by default
      ("Ambient occlusion (SSAO)" in Settings → Display; an old settings file reads as off).
      The feature stays active in the renderer asset, because a player built with it inactive
      strips its resources and renders nothing; `AmbientOcclusion.SetEnabled` switches it at
      runtime through the private `m_RendererDataList` and restores the asset on quit. Tests:
      `AmbientOcclusionTests`, `SettingsStoreTests`, `OverlayTests`, `AppTests`. SSAO on costs
      about 2.1 ms (means about 11.7 ms, 466 draw calls).
    - Glass (`3f9e076`): glass is sorted back to front in distance bands per game camera
      (`Renderer.sortingOrder`), so similar glass in one band instances. 300 glass objects take
      18–30 draw calls instead of 222; `GlassOrderTests`. Within a band, glass of different
      shapes is no longer strictly back to front: 2.3% of pixels differ by more than 4 levels
      (max 42) in the dense glass test picture, 0.55% in the benchmark view. Accepted by the
      user on 2026-12-07.
    - Mixed variant (`e7e3914`, `bench.sh --variant mixed`): 1,000 pictured objects and 500
      models; means 10.5–10.7 ms, 0 frames over 16.7 ms, 390 draw calls.
    - Benchmark (`bench.sh --runs 3`, `315dba2`, quiet, defaults): means 9.63, 9.54, 9.51 ms;
      p99 11.2–11.8 ms; max 12.2–13.5 ms; 0 of 900 frames over 16.7 ms in every run; 351 draw
      calls and 57 SetPass calls (B1: 15.4 ms, 1,665 and 93). 60 fps is met over the whole
      interval, so B3 is not needed.
    - Tests: EditMode 867 passed; PlayMode 446 total, 428 passed, 0 failed, 18 skipped (graphics
      tests, run separately on the AMD GPU and passing).

- [x] **B3 Instanced drawing (only if still under 60 fps)**
  - Depends on B2's measurement. Needs a design note approved first.
  - [x] Draw plain objects per shape and material with instanced calls; keep
    picking, colliders, outlines, per-object state and remote edits working.
  - Done when the design is approved and implemented with its tests, or the
    item is closed because B1–B2 met the target.
  - Closed 2026-12-07 without changes: B1–B2 met the target (B2's benchmark at `315dba2`:
    means 9.5–9.6 ms, 0 of 900 frames over 16.7 ms in each of three runs). The instanced-drawing
    sub-item was not done and is not needed; ticked on December 14, 2026 as closed,
    not built.

## L — Known limits

- [x] **L1 Measure the inventory-save pause and the world clone (K1, K3)**
  - Owns `tv-server/src/hub.rs` (transition timing), its tests.
  - [x] Log each transition's wait, with a warning above 100 ms.
  - [x] Measure the pause and the `World` clone in a 10,000-object world with
    terrain; record both.
  - [x] If the clone costs more than a few milliseconds, prepare from a
    narrower snapshot instead; if pauses are noticeable, write up a scoped
    alternative for approval.
  - Done when both are measured and recorded, and any needed change is made
    or proposed.
  - Evidence (2026-12-07, `findings-l1`):
    - Logging: `Hub::transition` times the pause from its start (the clone included) to
      `transition_stored`, and the clone alone; `log_transition` writes `pause_ms` and
      `clone_ms` at info ("inventory move stored"), or as a warning above 100 ms
      (`SLOW_TRANSITION`), for stored and failed moves alike.
      `tests/transition_pause.rs::each_transition_logs_its_pause_and_a_slow_store_warns`
      checks the line for a take, place and give, and that a store held up 300 ms by a second
      SQLite writer logs a warning of at least 300 ms. No change to `tv-store` or `tv-world`.
    - Measurement (`cargo test --release -p tv-server --test transition_pause -- --ignored
      --nocapture`): the `hills` template, its terrain regenerated at 512 m (513 × 513
      heights, the largest), filled to 10,000 objects (linked groups of four in every tenth
      run, 150 single scripted objects with stored values, a linked pair of scripted boxes)
      and 50 inventory items, two users present; 75 transitions (25 × take, place, give of
      the scripted pair), real hub and SQLite store in a tempdir.
      Machine: 16 threads, AMD Ryzen 7 5825U; the load was 8–10 from other projects, so the
      run waited until the 1-minute load was 1.61 (1.36, 1.15 and 0.98 after each run).
      Release, three runs:
      | run | pause mean / p95 / max ms | clone mean / p95 / max ms |
      |-----|---------------------------|---------------------------|
      | 1 | 3.90 / 4.85 / 8.60 | 3.40 / 4.31 / 7.34 |
      | 2 | 4.08 / 5.12 / 8.27 | 3.50 / 4.54 / 6.98 |
      | 3 | 4.00 / 4.77 / 8.82 | 3.42 / 4.27 / 7.46 |
      Debug (load 0.84): pause 6.68 / 7.71 / 10.72 ms, clone 5.00 / 5.68 / 8.62 ms.
      No warnings. The clone is about 85% of the pause; the rest (applying the command,
      the store's transaction, the hand-back) is about 0.6 ms.
      The terrain sits behind an `Arc` in `WorldConfig`, so its size does not add to the clone;
      the objects, their collision grid and the items do.
    - Decision: the pause (about 4 ms, under 9 ms at worst, well inside one 50 ms tick) is
      not noticeable, so no scoped pause is proposed. The clone is at the "few milliseconds"
      line (mean 3.4 ms, max 7.5 ms). A narrower snapshot cannot be built in the hub without a
      new public `World` method (a frozen contract), so it is proposed, not made; the
      sub-item stays open until the user decides. Proposed design, either of:
      (a) `World::preview(&self, actor, &Command, now) -> Result<(Vec<Event>, Preview), WorldError>`
      plus `World::commit(&mut self, Preview)`, where `Preview` holds only the objects, items and
      id counter the command changes; the hub keeps the `Preview` instead of a world copy.
      (b) No API change: inside `tv-world`, keep objects and items in `Arc`s (or a persistent
      map) so `World::clone` copies pointers, not strings; owned by a `tv-world` task.
      (b) keeps the frozen contract and helps every clone; (a) is the narrower snapshot K3 asks
      for. At today's 3–4 ms neither is needed for the frame budget.
    - Closed by the host on December 14, 2026: no snapshot change for now. Proposals (a)
      and (b) stay on record here for if the clone grows.
    - User decision (2026-12-07): option (a), approved as a change to the frozen `tv-world`
      contract, built so that `World::apply` is itself preview then commit (one path for every
      command) and `commit` refuses a preview whose reads have changed. A design note comes
      first, for approval, before any code: task L1a below.

- [x] **L1a Preview and commit in `tv-world` (K3, approved contract change)**
  - Depends on L1. Owns `server/crates/tv-world/`, the hub's transition path,
    the scripts' and the store's transition handling. Approved by the user on
    2026-12-07 as a `tv-world` contract change.
  - [x] Write a design note (`docs/DESIGN_PREVIEW_COMMIT.md`) and get it approved.
    - Approved by the user on 2026-12-07, with the decisions in its section 12.
  - [x] Implement it: `World::apply` becomes preview then commit for every
    command; the hub keeps a `Preview` instead of a world copy; the store saves
    from the `Preview`; `commit` refuses a stale preview.
    - Step 1 of the note's migration plan done (2026-12-07, `findings-l1a-step1`): `ItemMap`
      and `AvatarMap` (`world/entries.rs`) and `ObjectMap` count every write and keep each
      entry's revision; the collision grid lives in `ObjectMap` and is updated on each object
      write (`Grid::refresh` and its call sites are gone; object write access is a guard that
      puts the object back into the grid when dropped). No behaviour change: the 284 existing
      tv-world tests pass (one test line and one grid unit test adapted to the new grid API).
      New tests: incremental grid equals a rebuild (50 seeds × 300 random writes), revision
      bumping per container and per world write path. `scripts/check.sh`: 922 passed,
      0 failed, 3 ignored. `perf.rs` (release): 10,000 creates 12.6 → 17.8 ms (they now
      maintain the grid and revisions; the later full rebuild is gone), observe 1.04 →
      1.06 ms, tick 4.5 → 4.8 µs.
    - Step 2 done (2026-12-07, `findings-l1a-step2`): `world/draft.rs` has the crate-private
      `Draft` (copy-on-write overlay over `&World`; the first touch of an entity records its
      revision, a scan or count records the collection's change count, an id allocation the
      counter), `Read`, `Preview`, `StaleError`, `World::preview` (command by value) and
      `World::commit` (checks every read, then writes through the containers, then chat
      append + prune). The old `apply` is kept whole as `legacy_apply`; `apply` sends
      `SetAppearance`, `Chat`, `ObjectCreate`, `ObjectUpdate`, `ObjectDelete` and
      `ObjectDeleteGuarded` through preview + commit, the rest to `legacy_apply`. Helpers
      ported to the draft: `group_of`, `apply_patch`, `seat_changed`, `unseat`,
      `within_hearing`, `worn_changed`, `clear_worn`, `remove_avatar`, `scripted_count`,
      `worn_script_runs`. Tests: `tests/equivalence.rs` (seeded xorshift; all 36 command kinds,
      ticks, `set_script_flags`, `script_update`, `script_say`, `item_script_key`, `join`, and the
      unported draft helpers; compares results, objects, items, presences, id counter, chat,
      grid vs rebuild, and whether the objects changed; 50 seeds × 500 steps by default,
      about 5 s debug; 200 × 500 `#[ignore]`d, about 25 s; no differences found),
      `tests/stale.rs` (12 tests, one per kind of read, plus unrelated changes committing),
      merge-iterator unit tests in `draft.rs`. tv-world: 309 passed, 1 ignored.
      `scripts/check.sh`: 939 passed, 0 failed, 4 ignored. `perf.rs` (release, 3 runs):
      10,000 creates 19 → 30 ms (about 1 µs more per create for the draft and commit),
      observe 1.08 → 1.08 ms, tick 4.9 → 4.9 µs (neither ported).
    - Step 3a + 3e done (2026-12-07, `findings-l1a-3a`): `ObjectLink`, `ObjectUnlink`,
      `ObjectDuplicate`, `ChatHistory`, `Observe`, `Kick`, `Ban`, `Unban`, `SetRole` run through
      preview + commit. (Retained chat was not a recorded read at first; the user chose to
      check it: see the next line.)
      Equivalence: case tallies for these commands (leftover unlinked, group duplicated, limit,
      absent targets, taken seats seen) and a fixed legacy-vs-new check of kicking and banning a
      seated wearer of running scripts; 50 × 500 and 200 × 500 found no differences. 9 new stale
      tests. tv-world: 319 passed, 1 ignored. `scripts/check.sh`: 944 passed, 0 failed,
      4 ignored. `perf.rs` (release, 3 runs): creates 29 → 29 ms, observe 1.15 → 1.08 ms,
      tick 5.4 → 4.8 µs (noise).
    - Step 3c done (2026-12-07, `findings-l1a-3c`): `ScriptGet`, `ScriptSet`,
      `InventoryScriptGet`, `InventoryScriptSet`, `ObjectTouch` (worn items too), `Sit` and
      `Stand` run through preview + commit (draft code in `scripting.rs`, `sitting.rs`).
      `InventoryRunWhileWornSet` is left to the inventory family. The equivalence generator
      touches worn items' members, the random worlds have a two-member worn item and scripts
      off now and then, and the coverage checks each sitting, touch and script situation; 50 ×
      500 and 200 × 500 found no differences. 5 new stale tests (sit, stand, script set, touch).
      tv-world: 314 passed, 1 ignored. `scripts/check.sh`: 944 passed, 0 failed, 4 ignored.
      `perf.rs` unchanged (creates 30 → 29 ms, observe 1.14 → 1.06 ms, tick 4.9 → 4.8 µs).
    - Step 3b done (2026-12-07, `findings-l1a-3b`): the eleven inventory commands (all but
      `InventoryScriptGet`/`Set`) run through preview + commit (`impl Draft` in `inventory.rs`);
      wear and run-while-worn refuse by dropping the draft instead of writing back. The
      equivalence test aims inventory commands at the actor's own items and covers take of a
      linked group with a sitter and script keys, place and give moving or copying scripts,
      both place limits, give to an absent avatar, the worn-script limit, worn deletes; plus
      a fixed case test and 5 stale tests. 50 × 500 and 200 × 500 equal; tv-world 315 passed.
    - Steps 3a, 3c and 3b merged in that order (2026-12-07); after each, `scripts/check.sh` and
      the 200 × 500 equivalence run passed on master (949, 954, then 960 passed, 0 failed).
      Parallel agents shared one target dir, and debug `tv-world` test binaries have the same
      name in every worktree, so their own tv-world runs may have run another branch's tests;
      the post-merge runs on master are the ones that count. Next time: a private target dir
      per agent for tv-world. Retained chat is now a `ChatLog` that counts its changes, and
      `ChatHistory` records a `Read::Chat` (user's decision, 2026-12-07), so a history preview
      goes stale when an entry is added or expires; run-while-worn uses 3c's `script_item`.
      Left for step 3: movement (`AvatarState`, `MoveTo`, `Stop`).
    - Step 3d done (2026-12-07, `findings-l1a-3d`): `AvatarState`, `MoveTo` and `Stop` run through
      preview + commit (`impl Draft` in `movement.rs`, `Draft::seated_report` in `sitting.rs`); every
      command now does. They write only the actor's presence. A report that keeps a sitter seated
      and `Stop` read only the actor; any other report and `MoveTo` also read the objects as a whole
      (`Draft::objects_and_grid`: the world's grid, with a debug check that the draft wrote no
      objects), since collision and pathfinding look at whatever the grid holds and the report keeps
      the change count as `seen_changes`. Equivalence: reports refused for each reason, into objects,
      while seated, changing what is passable, `MoveTo` round things and from a seat, `Stop` after
      ticks, plus a fixed case (boxed in, through a wall, a wall moved onto the avatar); 50 × 500 and
      200 × 500 equal. 6 new stale tests. tv-world 337 passed, 1 ignored; `scripts/check.sh` 967
      passed, 0 failed, 4 ignored. `perf.rs` (release, load
      about 2): an avatar report 6.5 → 7.3 µs (the draft adds about 0.8 µs: one presence copy, two
      reads, the commit), creates 29 ms, observe 1.12 ms, tick 4.9 µs.
    - Step 4 done (2026-12-07, `findings-l1a-step4`): `apply` is preview + commit only;
      `legacy_apply`, `ported` and the old `impl World` command code are gone (about 1,960
      lines of `tv-world` source deleted, 315 added; `ObjectMap::get_mut` and `World::ground` are
      test-only now). The host calls run their rules in a draft and commit at once
      (`World::host_write`): `join` (one `Draft::join`, with `remove_avatar`), `leave`,
      `set_script_flags`, `script_update` (`apply_patch`, `seat_changed`), `script_say` and
      `item_script_key`; `tick` writes directly. `World::preview`, `World::commit`, `Preview`
      (`events`, `objects_written`, `items_written`, `next_entity_id`) and `StaleError` are
      public and re-exported; SPEC 7 and 19.10 say so. Fix found by the new test: `commit`
      set the id counter back to the one a preview saw even when it allocated nothing; it now
      only moves it forward. The random-sequence test (no legacy copy; 50 × 500 about 23 s
      debug, 200 × 500 `#[ignore]`d about 90 s) checks after every step that `apply` equals
      `preview` + `commit` on a copy (result and state, revisions included), the grid equals a
      rebuild, revisions only move forward (and every changed entry has a newer one), worn
      lists name what is worn, and that a preview made before the step (every third step) is
      refused with the world unchanged or else commits to what the same command does now; it
      tallies host-call and stale outcomes too. The fixed legacy-vs-new tests now assert the
      events and states legacy produced. 3 new stale tests. tv-world 340 passed, 1 ignored;
      `scripts/check.sh` 970 passed, 0 failed, 4 ignored. `perf.rs` (release, 3 runs, before →
      after): creates 29.3 → 29.3 ms, observe 1.13 → 1.14 ms, tick 4.8 → 4.8 µs, avatar report
      7.25 → 7.27 µs (the old code measured 6.49 µs; that comparison is gone).
    - Step 5 done (2026-12-07, `findings-l1a-step5`): the hub keeps a `Preview` instead of a
      cloned world. `Hub::transition` calls `World::preview` (refusing on error as before), saves
      `SaveBatch::from_preview` (rows straight from `objects_written`, `items_written`,
      `next_entity_id`; the event-driven batch building in `transition` is gone, `Dirty::take`
      stays for flushes) with `copy_records(preview.events())`; `transition_stored(Ok)` runs
      `World::commit` instead of the swap. A stale commit after the store succeeded (Q4) logs the
      stale read, refuses the sender with INTERNAL, marks the preview's objects and items dirty and
      flushes at once, then re-saves or deletes from `Scripts`' memory the scripts of the `from` and
      `to` keys of its `ScriptCopied` events (`Scripts::resave`), and then `debug_assert!`s. Test
      `hub/stale_tests.rs` injects one by calling the hub's handlers directly (a take, then a
      rename of the box while it is pending): the debug build panics (caught), the take is refused
      with INTERNAL, and objects, items, scripts and data on disk equal memory after; it fails
      without the repair or without the script re-save. A temporary check over the transition,
      inventory and script tests (67 moves) found `from_preview` gives the same rows as the old
      batch. `log_transition` reports `preview_ms`; `transition_pause.rs` follows the name. Q3
      was done by L1b. `scripts/check.sh`: 972 passed, 0 failed, 4 ignored. One informal release
      run of the measurement (load about 5): pause mean 0.75 ms, p95 1.13, max 1.65; preview mean
      0.25 ms, p95 0.45, max 0.50.
  - [x] Re-run L1's measurement and record the pause and the preview cost.
    - Step 6 done (2026-12-07, `findings-l1a-step6`): L1's measurement (`cargo test --release
      -p tv-server --test transition_pause -- --ignored --nocapture`, same world and 75
      transitions), on master after step 5. Same machine; the 1-minute load fell from about 9
      to 4.9 before run 1 and was 4.9, 4.3 and 3.8 at the start of runs 1–3 (other projects;
      higher than L1's 1.0–1.6):
      | run | load | pause mean / p95 / max ms | preview mean / p95 / max ms |
      |-----|------|---------------------------|-----------------------------|
      | 1 | 4.9 | 0.74 / 1.10 / 1.61 | 0.23 / 0.41 / 0.51 |
      | 2 | 4.3 | 0.75 / 1.22 / 1.65 | 0.25 / 0.52 / 0.62 |
      | 3 | 3.8 | 0.73 / 1.21 / 1.63 | 0.25 / 0.49 / 0.66 |
      No warnings. Against L1 (pause 3.9–4.1 / 4.8–5.1 / 8.3–8.8 ms, clone 3.4–3.5 ms mean):
      the pause is about 5× shorter (mean 0.74 ms, matching the design's "about 0.6 ms" plus
      the preview) and its max 5× lower; the preview replaces a 3.4 ms clone at 0.24 ms
      (14× cheaper), but is not "well under 0.1 ms" as the design expected.
    - Why the preview costs 0.24 ms: two of the three transitions scan every object. A
      temporary release-mode bench in tv-world (removed before commit) ran the same scripted
      pair take / place / give, 200 cycles, on worlds of 1k, 10k and 50k objects built like
      L1's (linked groups of four, 150 scripted, 2 users), timing each preview and each draft
      helper on its own:
      | objects | take | place | give | `group_of` | `scripted_count` | raw `BTreeMap` scan |
      |---------|------|-------|------|------------|------------------|---------------------|
      | 1,000 | 16 µs | 15 µs | 1.7 µs | 12 µs | 12 µs | 3 µs |
      | 10,000 | 135 µs | 137 µs | 1.8 µs | 129 µs | 134 µs | 62 µs |
      | 50,000 | 950 µs | 840 µs | 3.6 µs | 930 µs | 880 µs | 390 µs |
      (means, caches warm; with a 64 MB cache flush before each preview, as the hub's are
      after socket work and 200 ms sleeps, take and place are 250 and 210 µs at 10k, which is
      the server's 0.24 ms mean: about 0.35 ms for take and place, 3 µs for give.)
      - `InventoryTake` of a linked object: `Draft::group_of` (`world/objects.rs`) walks
        `Draft::objects()`, the merged `Layer` iterator over all 10,000 objects, to find the
        two members with the same `link_group`. 95% of the take.
      - `InventoryPlace` of an item with scripts: `Draft::scripted_count` (`world.rs`) walks
        all objects (`filter(scripted)`) for the `max_scripted_objects` limit. 97% of the
        place. `object_count` is O(layer) and the items scans (50 items) are under 0.2 µs.
      - `InventoryGive` scans nothing big: 2–4 µs at any size.
      Linear in the object count (about 13 ns an object warm, 25 ns cold; the merged
      iterator's peeks double a raw scan of the base map). The same scans run in every
      `ObjectDelete`/`ObjectUpdate`/link/duplicate of a linked object and in every scripted
      place or `ScriptSet` through `apply`, so they cost the same outside transitions.
    - Follow-up: L1c below proposes keeping both answers in `ObjectMap` instead of scanning.
  - Done when the note is approved, the code and its tests pass, and the
    measurement is recorded.

- [x] **L1c Group members and the scripted count without a scan (from L1a step 6)**
  - Owns `server/crates/tv-world/` (`world/object_map.rs`, `world/draft.rs`,
    `world/objects.rs`, `world.rs`), its tests. Needs the user's go-ahead first
    (it is a performance change only, no contract change).
  - Found by L1a step 6: a scripted take or place previews in 0.24 ms mean in a
    10,000-object world because `Draft::group_of` and `Draft::scripted_count` scan
    every object (about 0.13 ms warm, 0.35 ms cold at 10k, 0.9–1.5 ms at 50k,
    linear). A give, which scans nothing, takes 2–4 µs.
  - Proposed fix: `ObjectMap` keeps, beside the grid it already maintains on each
    write, an index `link_group → members` (`BTreeMap<EntityId, BTreeSet<EntityId>>`)
    and a count of scripted objects, both updated in the write guard and `insert`/
    `remove`. In the draft, `group_of` takes the base members of the group, then
    corrects them by the draft's object `Layer` (drop removed or regrouped ids, add
    written ones now in the group; the layer holds a handful of entries), and
    `scripted_count` takes the base count plus the layer's difference
    (written-scripted minus base-scripted for each layer entry) plus the worn items'
    members as today. Expected gain: take and place previews down to a few µs
    (like give), so the preview is well under 0.1 ms and the pause about 0.5 ms at
    any object count; every `apply` of a linked-object edit or scripted place gets
    the same saving. Cost: a set insert/remove per object write whose group
    changes, a counter bump when `scripted` changes; `perf.rs` creates should stay
    within noise.
  - Reads and staleness: unchanged if both helpers keep recording
    `Read::Objects` (Q2's whole-collection read), which is the proposal; a group or
    count read could later be narrowed (e.g. a per-group change count) by a
    narrower-pause design, not here.
  - Tests: the index and the count equal a rebuild after random writes (beside the
    grid-vs-rebuild test); draft `group_of`/`scripted_count` with removed, created and
    regrouped entries equal a scan; the random-sequence test and L1's measurement
    re-run (preview mean expected well under 0.1 ms).
  - Done when the tests pass and the measurement is recorded.
  - Evidence (2026-12-07, `findings-l1c`): `ObjectMap` keeps, beside the grid, in one
    private `Derived` (grid, `groups: BTreeMap<EntityId, BTreeSet<EntityId>>` for
    `link_group` ≠ 0, an empty group dropped, and `scripted: usize`), updated by the same
    `add`/`remove` pair on `insert`, `remove` and the test-only `get_mut` guard (out on
    taking the guard, back on drop). Read methods `group_members(group)` (ascending) and
    `scripted_count()`. `Draft::group_members(group)` takes the base members not in the
    object layer, adds the layer's written objects now in the group, and sorts only if it
    added any; `Draft::scripted_objects()` is the base count plus, for each layer entry,
    written-scripted minus base-scripted. Both record `Read::Objects` exactly as the scans
    did (a test checks the reads of a linked and a lone `group_of`), so staleness is
    unchanged. `Draft::group_of` and `object_link`'s "rest of the old group" use
    `group_members`; `Draft::scripted_count` and `World::scripted_count` use the count (the
    worn items' members are still added from the items, as before). No public API change;
    `tv-server` and `tv-store` untouched.
    - Not switched: `Hub::moves_scripts` (`tv-server/src/hub.rs`) still scans
      `World::objects()` for a scripted member of a taken object's group, once per take of a
      linked object, outside the preview. Using the index there needs a public `World`
      accessor (a contract change), so it is left; it scans the base map (at least the
      62 µs of a raw scan at 10k objects, linear), before `Hub::transition` starts its clock,
      so it is in neither `pause_ms` nor `preview_ms`.
    - Tests: `object_map` random writes (50 seeds × 300 steps: creates, whole replacements
      into another group or (un)scripted, removes, in-place regroup / scripted toggle through
      the guard, empty guards) check the index and count against a rebuild after every write,
      and `group_members`/`scripted_count` against a scan at the end; a draft test (100
      worlds × 40 random draft writes: create, remove, regroup, (un)script) checks
      `group_members`, `group_of` of every id and `scripted_objects` against a scan of the
      draft's objects after each write (it fails if the layer's removed/regrouped ids are not
      dropped, or if an unscripted entry is not subtracted); the random-sequence test checks
      the index and count against a rebuild after every step and after each late commit and
      each `apply`-vs-`preview`+`commit` comparison, and `World::scripted_count` against a scan.
    - `perf.rs` (release, 3 runs, before → after): creates 28.7 / 29.3 / 29.5 → 28.9 / 29.8 /
      29.4 ms, observe 1.14 → 1.13 ms, tick 4.85 → 4.85 µs, avatar report 7.2–8.8 → 7.2–7.3 µs.
      Within noise.
    - Previews (a temporary release bench in `tv-world`, removed before commit: L1's layout of
      linked groups of four and 150 scripted objects, a linked scripted pair taken, placed and
      given 200 times through `preview` + `commit`; means of 3 runs, load about 0.5–1.4):
      | objects | take before → after | place before → after | give before → after |
      |---------|---------------------|----------------------|---------------------|
      | 1,000 | 15.3 → 3.6 µs | 13.4 → 2.3 µs | 1.9 → 1.6 µs |
      | 10,000 | 132 → 3.8 µs | 125 → 2.6 µs | 2.0 → 1.6 µs |
      | 50,000 | 886 → 4.1 µs | 878 → 2.5 µs | 3.1 → 1.6 µs |
      Flat in the object count now. No perf guard kept: a bound that separates a scan from the
      index in an unoptimised build on a slow machine would not be stable.
    - L1's measurement (`cargo test --release -p tv-server --test transition_pause --
      --ignored --nocapture`, same world, 75 transitions, 0 warnings):
      | run | load | pause mean / p95 / max ms | preview mean / p95 / max ms |
      |-----|------|---------------------------|-----------------------------|
      | before (master) | 4.2 | 0.81 / 1.38 / 2.21 | 0.28 / 0.67 / 0.69 |
      | 1 | 4.2 | 0.55 / 0.84 / 1.24 | 0.033 / 0.056 / 0.149 |
      | 2 | 3.6 | 0.59 / 1.00 / 1.43 | 0.032 / 0.053 / 0.090 |
      | 3 | 3.4 | 0.56 / 0.89 / 1.26 | 0.033 / 0.052 / 0.059 |
      Against step 6 (pause 0.74 ms, preview 0.24 ms mean, load 3.8–4.9): preview 0.033 ms
      mean (7× cheaper, well under 0.1 ms), pause 0.57 ms mean (the design's "about 0.6 ms"),
      p95 and max about 25% lower. The preview's remaining 33 µs in the server against 2–4 µs
      in the bench is cold caches after socket work and sleeps.
    - tv-world 342 passed (2 new), 1 ignored; the ignored long random-sequence run (200 × 500) passed
      in 90 s; `scripts/check.sh`: 974 passed, 0 failed, 4 ignored.

- [x] **L1b Nothing writes the world while a transition is pending (Q3 of L1a)**
  - Found while designing L1a: during a pending transition the hub still applies
    `checked_admin` results (`Ban`, `Unban`, `SetRole`) and, through
    `upload_stored`, `drop_avatar`'s `World::leave`; swapping in the trial world
    then loses them (a departed avatar returns to the world without a session;
    a role change is undone in memory but kept in the store).
  - Owns `tv-server/src/hub.rs` and its tests.
  - [x] Hold those results and leaves while a transition is pending; run them,
    in arrival order, after `transition_stored` (and before shutdown's final flush).
  - [x] Tests: a ban, a role change and an upload-reply drop arriving during a
    held-up transition are all applied after it, and none is lost.
  - Done when the tests pass, failing without the fix.
  - Evidence (2026-12-07, `findings-l1b`): `Hub::run`'s `checked_rx` and `stored_rx` arms are
    gated on `self.transition.is_none()`, like ticks and client messages, so admin results and
    upload replies wait in their channels, in arrival order, and run after `transition_stored`.
    At shutdown the hub stops without reading them, as it already did for anything left unread.
    - Test `tests/transition_holds.rs`: a second SQLite connection holds the write lock, so an
      upload's write blocks the store thread and a `SetRole`, a `Ban` and a scripted take queue
      behind it; the uploader disconnects while the take is pending; then the lock is released.
      With the fix the take answers first, then the demotion and ban; the uploader leaves once;
      the demoted user's create is refused; the banned user and the uploader are not in a
      newcomer's snapshot. Without the fix it failed three times out of three, and each check
      fails on its own: the uploader left twice (brought back by the swap), and the demoted
      user could still create objects (the role was undone in memory).
    - `scripts/check.sh`: 914 passed, 0 failed, 3 ignored. The new test passed 6 runs of 6.

- [x] **L2 Never wait forever for the store (K2)**
  - Owns `tv-server/src/hub.rs` (upload and transition waits), `tv-store` if
    needed, their tests. Same stream as L1.
  - [x] A store job that panics reports an error to the upload and the
    transition paths.
  - [x] A watchdog ends a wait with a readable error; a late result never
    publishes or commits as success.
  - [x] Tests inject a panic and a hang in a scratch world for both paths.
  - Done when neither path can stall the hub and both tests pass.
  - Evidence (2026-12-07, `findings-l2`):
    - Panics: `StoreHandle` (`tv-server/src/store.rs`) runs every job under `catch_unwind`; a panic is
      logged at error level and the thread goes on (before, it died and every later `call`/`submit` failed).
      `call` returns `StoreFailed::Panicked`; the new `submit_with(f, done)` hands `done` the result or the
      panic on the store thread. The upload write (which used `submit` and so never answered on a panic) and
      the transition both use `submit_with`, so their answers reach the hub's channels before the next job
      runs. Store soundness: every multi-statement write in `tv-store` (`save_transition`, `save_world`,
      script writes) is a `rusqlite::Transaction`, which rolls back on drop during the unwind; `save_asset`
      is one autocommit statement. `tv-store` test `a_panic_inside_a_transaction_rolls_it_back_and_leaves_the_store_usable`
      checks it on a file database: nothing written, autocommit back, the write lock free for another
      connection, cached statements usable.
    - Watchdog: `hub::STORE_WAIT` (10 s), `HubTiming::store_wait` (tests set 600 ms through `Tuning`). Each
      upload and transition job has an id and a deadline; two `select!` arms after the answer arms fire
      `transition_timed_out` (refuse INTERNAL "the server took too long to store the change; nothing was
      changed, try again", keep `StaleRepair::of(&preview)` under the id, drop the preview, resume) and
      `upload_timed_out` (INTERNAL "…took too long to store the asset NAME; it was not stored…", next upload
      starts; gated on no pending transition like the upload replies, since the refusal can drop a session).
      Shutdown waits for a pending transition only up to its deadline, then settles late answers after the
      final flush.
    - Late answers, matched by id: a late transition failure needs nothing; a late commit logs an error and
      runs the Q4 repair (`Hub::repair`), deferred until any pending transition is resolved so it saves what
      memory holds after it; no `debug_assert!`. A late upload is never published; a late commit (the uploader
      was told it is not stored, and assets are reloaded by name at start, the terrain among them) is put back
      as memory has it (`save_asset` of the held asset, or the new `Store::delete_asset`), queued only once no
      write of that name is left on the store thread.
    - Tests: `src/hub/store_wait_tests.rs` (panic injected by the test-only `StoreHandle::panic_next`, file
      database in a tempdir): a panicking upload write and a panicking take are each refused with INTERNAL
      within 2 s, nothing changes in memory or on disk, and a retry is stored. `tests/store_waits.rs` (hang:
      a second connection holds the SQLite write lock): a hung take is refused by the watchdog (after 600 ms,
      well under the 5 s busy timeout) while the world answers; on release a late commit is undone on disk
      (pair, scripts and values back, no item) and the next run takes it; a late failure (trigger added in
      the lock's transaction) leaves the disk as it was; a late commit arriving while a retake, or a take of
      another box, is pending is neither taken for its answer nor repaired before it; four uploads behind a
      hung one are refused in turn and the queue moves on: a late replacement is put back to the old image, a
      late new asset removed, a late failure leaves nothing, and the next upload is acked.
      Each fails without its fix: no catching (both panic tests), no watchdog arms (all five hang tests), no
      transition repair, no deferral, no id check, no upload repair (each at least one test).
    - `scripts/check.sh`: 984 passed, 0 failed, 4 ignored. SPEC 7, 19 (take/place/give) and 21.1 say so.
    - Left as is: the final flush at shutdown still waits for the store without a limit (out of scope).
      Fixed by V1a: every store wait of the final save ends at its bound (10 s), a hung store included.

- [x] **L3 Clearer guarded-delete outcomes (K4, K5)**
  - Owns `Bootstrap/WorldSession.Build.cs`, `Build/` undo code, their tests.
  - [x] After a timeout, wait for the registry to settle before deciding; say
    the server did not answer.
  - [x] Decide a "group changed" refusal by error code and request kind, not
    message text; show the server's message as detail.
  - Done when tests cover the timeout and the refusal mapping.
  - Evidence (2026-12-07, branch `findings-l3`):
    - Unanswered: a guarded delete that times out, or whose connection drops after it was sent, is
      marked unanswered in `UndoHistory` (`NotifyDeleteUnanswered`): its steps stay where the request
      put them, cannot be replayed (Busy, "waiting for the server"), and removals seen meanwhile do not
      decide it (a reconnect empties the registry too). A request that was never sent (not connected)
      is put back at once.
    - Settling (`WorldSession.SettleGuardedDelete`): on the same connection the session sends an
      `Observe` (radius 0.01 m) and waits for its answer. Observe goes through the world task, which
      handles one connection's commands in order and queues their events and replies on that
      session's one outbound queue, so the delete's `ObjectDeleted` events (or its refusal) arrive
      first. `Ping` is not usable: the session answers it without the world. A RATE_LIMITED answer
      (given before the world) is retried. After a reconnect the new snapshot, once complete, is the
      confirmation. Bound: `GuardedDeleteSettleTimeout`, 15 s, which also bounds the Observe.
    - Decision: all expected objects gone → the history stands ("The server did not answer in time,
      but the objects were deleted: the undo went through."); any left → steps put back ("... and the
      objects are still there: nothing was deleted. You can undo again."); a refusal that arrives
      late is shown as that refusal (no generic error toast too); bound reached → put back, "it is
      not known whether the objects were deleted", saying "the connection was lost" when it was.
      No outcome blames another user.
    - Mapping (`WorldSession.GuardedDeleteRefusal(kind, code, message)`): INVALID_ARGUMENT answering
      `ObjectDeleteGuarded` → "the objects' link group changed since ..." with the server's message
      in parentheses; BAD_REQUEST answering it → the old-server text with the message; any other code
      or kind → "Nothing was deleted: " + the code's sentence and message. Server side
      (`tv-world/src/world/objects.rs`, `object_delete_guarded`), INVALID_ARGUMENT has two causes: the
      group differs from the expected set (including expected ids that do not exist), and an
      expected set without the anchor. The client never sends the second (checked before sending), so
      the code and kind map exactly; no schema change. BAD_REQUEST could also be the world's
      NotJoined, which cannot happen after Welcome. NOT_FOUND (anchor gone) and PERMISSION_DENIED get
      the generic text.
    - Tests: EditMode `UnansweredGuardedDeleteTests` (4: deleted after all, still there after a
      registry reset, unanswered redo, deletion seen before the timeout) and
      `GuardedDeleteRefusalTests` (3); fake-server PlayMode `GuardedDeleteOutcomeSessionTests` (7:
      timeout then deleted, timeout and still there, late refusal, connection lost then deleted or
      still there by the new snapshot, no answer within the bound, group change by code and kind).
      The barrier in the tests is the client's own Observe reaching the fake server; no fixed waits.
    - Each fails without its fix: rolling back at once on timeout (the old code) failed all 7
      PlayMode tests; sending the Observe without waiting for its answer failed the 4 barrier tests
      ("nothing decided before the barrier is answered"); matching "changed" in the message (the old
      code) failed 2 EditMode mapping tests and the PlayMode code-and-kind test; letting removals
      settle an unanswered delete failed 2 EditMode tests; allowing replay while unanswered failed
      the EditMode deleted-after-all test.
    - `scripts/unity.sh`: EditMode 874 passed, 0 failed; PlayMode 435 passed, 0 failed, 18 skipped
      (opt-in screenshots and profiles); `GuardedUndoLiveTests` passed against a real server.

- [x] **L4 Tighten U2's tests (K6)**
  - Owns `Bootstrap/Tests/PlayMode/GuardedUndoLiveTests.cs`,
    `Build/Tests/EditMode/UndoHistoryTests.cs`.
  - [x] Replace fixed one-second waits with a server round trip as the barrier.
  - [x] Show the server-refusal EditMode test fails with the rollback removed.
  - Done when both are recorded.
  - Evidence (2026-12-07, branch `findings-l4`):
    - Waits replaced: the two `Wait.Seconds(1f)` after `Build.Undo()` / `Build.Redo()` in
      `GuardedUndoLiveTests` are now `Settled()`: an `Observe` (radius 0.01 m) on Mason's connection,
      then one on the owner's, each awaited until answered (RATE_LIMITED is retried). Mason's answer
      comes after the guarded delete's reply and events (one connection's commands in order, one
      outbound queue); the await resumes through the main thread's synchronization context, after the
      session's own continuation for the refusal. The world is one task, so the owner's Observe, sent
      after Mason's was answered, is handled after the delete and its answer follows any
      `ObjectDeleted` sent to the owner. The setup's `Wait.Seconds(0.5f)` lets the camera settle
      behind the avatar; it is not a server barrier and stays. No production code changed.
    - Found: both existing live tests are refused by the client's own check (Mason's view already
      shows the owner's link), so nothing reaches the server and the old one-second wait proved
      nothing about the server's guard. With the barrier removed altogether both still pass. Added
      `UndoIsRefusedByTheServerWhenMasonsViewIsBehind`: Mason's pump (`Driver`) is held back while the
      owner links, so Mason's registry is stale, the client check passes and the guarded delete is
      sent (asserted: one redo entry); the server refuses it. After `Settled()`: 2 objects on the
      server and in Mason's view, the server's text ("Can't undo or redo this: the objects' link group
      changed ...") shown, the step back on the undo stack, no redo entry, the link now in Mason's view.
    - Live mutations (new test): barrier removed → fails "the server's refusal is shown: Expected:
      True But was: False" (the refusal had not arrived). Owner's link skipped so the guard lets the
      delete through → fails "nothing was deleted on the server Expected: 2 But was: 1" right after
      the barrier (the barrier shows a deletion, so it is not vacuous). Same with the owner's round
      trip also removed → same failure: the owner's view had caught up anyway in that run, so the
      owner's round trip is kept on reasoning, not shown necessary. Polling Mason's raw Observe task
      instead of the awaited one also passed (the owner's round trip adds frames), so the
      synchronization-context ordering is likewise kept on reasoning.
    - EditMode mutations of the rollback in `UndoHistory.NotifyDeleteRefused` (restored after each).
      Original test `AServerRefusalReturnsTheUnitToWhereItWasAndLeavesNoRedoEntry`: rollback loop
      removed → failed "Expected: 2 But was: 0" (UndoCount); steps added back without leaving the redo
      stack → failed "Expected: 0 But was: 2" (RedoCount); put back at the bottom of the undo stack
      (`Insert(0, …)`) → passed; put back in reverse order → passed. Strengthened (same name): an
      unrelated earlier step lies below the refused unit, and the undo stack must read the same ids in
      the same order (and the same step objects) after the refusal, the redo stack empty, the retry
      taking the same unit. Now every mutation fails: removed → "the unit is back on top of the
      earlier step, in its order Expected: "100,101,102" But was: "100""; not taken off redo → "no
      redo entry claims the deletion Expected: <empty> But was: "102,101""; at the bottom → "Expected:
      "100,101,102" But was: "102,101,100""; reversed → "Expected: "100,101,102" But was:
      "100,102,101"".
    - `scripts/unity.sh`: compile ok; EditMode 874 passed, 0 failed; PlayMode 436 passed, 0 failed, 18 skipped (opt-in screenshots and profiles; one more test than L3).
      `GuardedUndoLiveTests` (3 tests) passed against a real server in the full run and in 3 more runs of the fixture alone (3/3 each).

- [x] **L5 Faster, more varied live asset test (K7)**
  - Owns `Bootstrap/Tests/PlayMode/LiveAssetSessionTests.cs` and its helpers.
  - [x] Give each mesh name distinct model content.
  - [x] Shorten seeding without raising limits for the measured join (for
    example parallel seeding connections); record the new run time.
  - Done when the test still fails for broken image and mesh binding and runs
    noticeably faster.
  - Evidence (2026-12-07, branch `findings-l5`):
    - The limit: `ratelimit.rs` keeps one token bucket per message type per connection (`FrameHandler` in
      `session.rs` makes a `RateLimiter` for each connection); AssetPut is a burst of 5, then 1 a second. Nothing
      limits uploads per user or globally (the hub writes uploads one at a time, which is fast). But a second
      connection of the same user removes the first (`World::join`), so parallel seeding needs distinct users, and
      the world holds 16 avatars at most.
    - Seeding: `SetUp` makes 12 builder users with `tinyverse-server token create` (the host's own tool, before the
      server starts). The test joins all 12 at once and sends asset j and then the object naming it on connection
      j % 12; each connection keeps under its own limit (5 uploads at once, then one per 1.1 s; at most 9 creates,
      under the ObjectCreate burst of 60). Seeding takes 4.9–5.2 s instead of about 113 s. The seeders then leave; the
      owner's watcher (counting ObjectUpdated) and the visitor make 14 of 16 places even if the seeders' are not yet
      given back. The visitor joins with no token and the server's normal limits: no server limit or production
      code changed. Writing the database before start was not used: it would need a SQLite writer in the test and
      would skip the server's asset checks.
    - Distinct content: mesh-i is i + 1 triangles (3(i + 1) vertices, a count no other name has) with heights and
      depths that depend on i and k. For each name the test asserts the drawn `sharedMesh` is `MeshAssets.Get(name)`,
      its vertex count is that name's, and every vertex is within 1e-4 of the position worked out in the test (x
      mirrored, each axis fitted to the unit cube, SPEC 22.2), not by the loader. Images already had their own
      colours (any two differ by at least 0.15 in some channel); the test now also reads the drawn texture's left half and
      asserts it is that image's colour within 0.05.
    - Times (test case duration from the NUnit XML): before 119.2 s in the full run, 121.5 s and 121.5 s alone;
      after 13.3 s in the full run, 14.3 s, 14.4 s and 14.4 s alone. Loading after the snapshot is unchanged, 6.1 s.
      Whole PlayMode run: before 321.4 s (356 s wall clock including editor start), after 234.0 s (266 s wall).
    - Mutations (client code, restored after each; all reach the asserts after a full seed and load):
      image binding swapped for image-3/image-4 in `ObjectRegistry.ImageFor` → "image-3 Expected: same as
      <image-3 (UnityEngine.Texture2D)> But was: <image-4 (UnityEngine.Texture2D)>"; image binding skipped
      (`RefreshTexture` applies nothing) → "image-0 is drawn textured Expected: 1.0f But was: 0.0f"; mesh binding
      swapped for mesh-3/mesh-4 in `ObjectRegistry.MeshFor` → "mesh-3 is the drawn mesh (drawn: 15 vertices; mesh-3's
      model has 12)"; mesh binding skipped (`RefreshMesh` binds nothing) → "mesh-0 is the drawn mesh (drawn: 24
      vertices; mesh-0's model has 3) ... But was: <PrimBox (UnityEngine.Mesh)>".
    - Swapped content, which the old test could not see: the client storing mesh-3's and mesh-4's bytes under each
      other's names (`WorldSession.RequestMesh`), and image-3's and image-4's (`RequestImage`), passed the old test
      (121.5 s, every object still drawn with "its" cache entry). The new test fails: mesh swap → "mesh-3 is drawn
      with its own model's vertex count Expected: 12 But was: 15"; image swap alone → "image-3 is drawn with its own
      picture: expected RGBA(0.110, 0.770, 0.510, 1.000), drawn RGBA(0.478, 0.361, 0.678, 1.000)" (image-4's colour).
      Seeding mesh-3 and mesh-4 with each other's models → "mesh-3 is drawn with its own model's vertex count
      Expected: 12 But was: 15".
    - `scripts/unity.sh`: compile ok; EditMode 874 passed, 0 failed; PlayMode 436 passed, 0 failed, 18 skipped. The
      fixture alone passed 3 more times (3/3) against a real server built from this branch.

- [ ] **L6 Diagnose the SIGTERM test failure if it recurs (K8)**
  - Owns `tv-server/tests/cli.rs` and `tv-server/src/cli.rs`.
  - [ ] On the next failure, record the printed exit status and find the cause.
  - Done when the cause is found and fixed, or after the Z-style integration
    runs of two later plans pass without it (record them here).
  - Observation (2026-12-08, Z1 of this plan, `95ab60a`): no failure. In Z1's one `scripts/check.sh` run
    (1006 passed, 0 failed, 4 ignored; 1-minute load about 10-13 from another project's build)
    `run_self_signed_creates_a_certificate_and_prints_its_pin` and `run_serves_until_sigterm` passed. The
    earlier task runs of this plan recorded no failure either. This run is an observation only: it is
    the integration run of this plan, not of a later one, so it does not count toward the done-when.
  - Disposition: carried forward, open. Nothing to diagnose yet; it is closed by a recorded failure's
    cause and fix, or by the Z-style integration runs of the next two plans passing without it.

## V — Coverage gaps

- [x] **V1 Storage-fault tests for the other inventory paths (K9)**
  - Owns `tv-server/tests/` (a new test file), and `tv-server/src/hub.rs`,
    `persist.rs`, `scripts.rs` and `tv-store` only if a test exposes a bug.
  - [x] Inject SQLite trigger faults for unscripted take, place and give,
    delete, rename, set flags, wear and take off (with a worn script) and fit.
  - [x] After removing the fault and restarting, the database matches what
    the live world reported: no lost or duplicated objects, items or scripts.
  - [x] Fix or report any path that loses or duplicates data; show each fix's
    test failing without it.
  - Done when every path has a passing fault test and any bug found is fixed
    or reported.
  - Evidence (2026-12-07, `findings-v1`):
    - `tv-server/tests/inventory_faults.rs`, flush shortened to 100 ms through `Tuning`. Each test saves its
      setup, adds a trigger to the scratch database (`RAISE(ABORT)`), runs the command (the client gets its
      Ack and events), checks the database is unchanged over four flush intervals, drops the trigger, waits
      until the retried flush has stored the change (no further client action), takes the live world's view
      (objects from a fresh join's snapshot, each user's `InventoryList`, worn state cleared as it is not
      stored), shuts down, checks the shutdown wrote nothing else, restarts and compares the view.
      Paths and faults: unscripted take (insert on `inventory_items`: object gone and item there in one
      write), place of a copy and of a one-of-a-kind item (insert on `objects`: one object, the item kept /
      gone), give of a copy (insert on `inventory_items`: two items) and of a one-of-a-kind item (update on
      `inventory_items`: one item, new owner), delete of a scripted item (delete on `inventory_items`: item,
      script and values gone, no row left in `scripts`/`script_data`), rename, set flags, fit (update on
      `inventory_items`), wear and take off of an item with a worn script (update on `inventory_items` and
      insert on `script_data`: the values `on_wear` / `on_take_off` stored), and a `ScriptSet` (insert on
      `scripts`). After the restart the hat says "worn 2": it goes on from what it stored.
    - Bug found and fixed: script writes (`ScriptSet`, `InventoryScriptSet`, script copies, the values a
      running or worn script stores, re-saves) were fire-and-forget with no retry, so a value rejected once
      was lost for good even after the store recovered (the wear and take-off tests failed: `worn` / `off`
      never reached the database). Now a failed job notes its key in `Scripts` and each flush (when no
      transition is pending) re-saves those keys from memory (`Scripts::resave_unsaved`), as does the final
      flush. Without the flush hook the wear, take-off and `ScriptSet` tests fail.
    - Bug found and fixed: a periodic flush still on the store thread when the shutdown began, and failing
      there, was never retried (the final flush drained only failures already reported). `final_flush` now
      waits for the queued jobs first. Test: another connection holds the write lock so the flush fails on
      the busy timeout (5 s) during the shutdown; the lock is released while the final flush waits. Without
      the fix the box is back in the world and the item gone after the shutdown.
    - Shutdown with the fault still in place (reported here, fixed by V1a below: option 1, a bounded retry
      and a non-zero exit listing what was lost): the final flush fails too and what was
      not stored since the last good write is lost, though the clients were told it happened (the take is
      undone: the box is back, no item; a worn script's values go back to the last stored). It is lost
      whole: nothing half-written or doubled, which the tests check. A fix is a design choice: retry the
      final flush for a bounded time (helps only transient faults), write the unsaved batch and script
      records to a recovery file loaded at start, and/or make `run` exit non-zero so an operator notices.
    - `scripts/check.sh`: 999 passed, 0 failed, 4 ignored. The new file passed 5 runs of 5 (about 7.3 s each).

- [x] **V1a Bounded final save; exit non-zero on loss**
  - User's decision 2026-12-07: option 1 of V1's report (retry for a bounded time, exit non-zero).
  - Owns `tv-server/src/hub.rs`, `scripts.rs`, `lib.rs`, `cli.rs`, `tests/inventory_faults.rs`,
    `tests/cli.rs`.
  - [x] The final save retries failed writes with a backoff until all is stored or the bound passes.
  - [x] Every store wait at shutdown is bounded, a hung store included (closes L2's "left as is").
  - [x] What is still unsaved at the bound is logged in one error message and `run` exits 1.
  - Done when tests cover a temporary fault, a persistent fault, a hung store and the exit code.
  - Evidence (2026-12-07, `findings-v1a`):
    - `Hub::final_save` replaces `final_flush` and `settle_late`'s unbounded wait. Each attempt handles
      late transition/upload answers, puts failed batches back into `Dirty` and takes them again as the
      world now has them, queues the failed script keys again (`resave_unsaved`) and the world batch, then
      waits until the store has run every job queued so far (`store.call(|_| ())` under
      `tokio::time::timeout_at`), so script jobs that fail again have re-noted their keys before the check.
      Nothing failed and nothing new: done. Something failed: pause (50 ms doubling to 1 s) and try again.
      The bound is `HubTiming::final_save`, default `FINAL_SAVE` = 10 s (twice the store's 5 s busy timeout,
      so a write that waits out a held lock still gets a second full attempt; well inside systemd's 90 s
      stop timeout), and `run --final-save-secs`. The wait for a pending transition before it keeps its own
      `STORE_WAIT` watchdog, so the worst case is `STORE_WAIT` + `FINAL_SAVE`.
    - On the bound (or a store that is gone) the hub returns `hub::ShutdownLoss` from `Hub::run`, logged at
      error level and passed out of the server task as its error: `ServerHandle::shutdown` and `run_until`
      return it, `cli::run` returns it, and `main` (unchanged) prints it and exits 1. A clean shutdown
      exits 0. No frozen contract changes. It lists the objects and items to save and to delete, the id
      counter and the script keys, including writes still on a hung store thread: world batches are tracked
      in `Hub::flushing` until they finish, and script writes in `Unsaved`'s queued counts. Example:
      `the world was not saved at shutdown (the store still refused the writes when time ran out); these
      changes are lost: objects to save [4], objects to delete [], items to save [], items to delete [], id
      counter 5, scripts []`.
    - A queued world batch or script write that panics or never runs now counts as failed and is retried
      (drop guards `FlushJob` and `QueuedWrite`); before, a panicking periodic flush lost its batch.
    - Tests (`tests/inventory_faults.rs`, bound shortened to 1.5 s): a trigger present at shutdown and
      dropped 300 ms into the final save, for a take (world rows) and for a worn script's values: the
      shutdown succeeds and everything is stored, the restarted world is the reported one. A persistent
      fault (V1's two tests, adapted): the shutdown ends within the bound, the loss lists the deleted box,
      the item and the counter / the script key, and the database is unchanged and whole. A hung store
      (second connection holding the write lock, under the 5 s busy timeout): the shutdown ends within the
      bound and lists the take's rows / the worn script's key from the jobs still on the store thread.
      V1's lock test now runs with the default bound. `tests/cli.rs`: the real binary with
      `--final-save-secs 1` exits 0 after a clean shutdown, and exits 1 within the bound with the lost
      object's id on stderr when a trigger rejects it.
    - Each fails without its fix (mutations, each run then reverted): a single attempt fails both
      temporary-fault tests (and V1's lock test); no barrier before the check fails both temporary-fault
      tests and the persistent and hung ones; an unbounded barrier fails the hung test (it waits out the
      busy timeout); dropping the outcome in `lib.rs` fails the persistent, hung and binary tests; not
      putting failed batches back fails the temporary and persistent take tests; leaving out in-flight
      batches or queued script keys fails the matching hung test; leaving out script keys fails the
      persistent worn-script test.
    - Clippy asked for the loss to be boxed: `Hub::run` returns `Result<(), Box<ShutdownLoss>>`; the
      server task's error is the unboxed `ShutdownLoss` (tests downcast to it).
    - `scripts/check.sh`: 1004 passed, 0 failed, 4 ignored. `inventory_faults.rs` (19), `store_waits.rs` (5)
      and `cli.rs` (14) passed 5 runs of 5 (about 7.3 s, 2.0 s and 7.6-9.0 s each).

- [x] **V2 Compatibility tests against earlier builds (K10)**
  - Owns a new script under `scripts/`, an opt-in test fixture in
    `Bootstrap/Tests/PlayMode/`, and the agents' e2e tests.
  - [x] Build the server at `5ad1105^` (before U1) and at a revision before
    origin existed into `tmp/`, cached between runs.
  - [x] Against them: Unity guarded undo is refused with nothing deleted and no
    `ObjectDelete` sent; the agents join after retrying without
    `objectOrigin`; an ordinary session works.
  - [x] Against the current server: a JSON client that never opts in gets no
    `origin`; a binary client built from the earlier generated C# decodes
    every message.
  - [x] Opt-in by environment variable; the normal suites stay offline.
  - Done when the harness runs from one command and every case passes.
  - Evidence (2026-12-07, branch `findings-v2`): `scripts/compat.sh [--build-only] [--no-unity]`.
    - Revisions. `5ad1105^` is `39968e3`, the merge that brought U1 in: it already has
      `ObjectDeleteGuarded` (client field 46), so it cannot show an old server's refusal. The harness pins
      `1734a96` (`746df0b^`, the last revision before U1's commit; it has origin) and `e617703`
      (`f647e74^`, the last before `Hello.object_origin` and `ObjectInfo.origin`; checked in its proto).
      Each is extracted with `git archive <sha> server proto scripts` into the main checkout's
      `tmp/compat/src-<sha>`, built with `cargo build --offline --locked -p tv-server` (every crate was in
      the local cache) into `tmp/compat/target-<sha>`, and only `tmp/compat/<sha>/tinyverse-server` is
      kept (about 140 MB each). The cache is in the main checkout's `tmp/`, so every worktree shares it.
      With an empty cache the whole run took 2 min 30 s (builds 47 s and 48 s); with the cache 53 s.
    - `old-agents` (`agents/greeter/tests/test_compat.py`, both old servers): a raw JSON Hello with
      `objectOrigin` is refused by `e617703` with BAD_REQUEST "unknown field `objectOrigin`" and accepted by
      `1734a96`; `tvagent.Connection.join` sends two Hellos (the second without `objectOrigin`, same token)
      on the first and one on the second; then create (with `origin` only on `1734a96`), a second client
      sees the object, the agent's world copy has it, chat, Observe, leave (the other client sees
      `avatarLeft`). The greeter process (`--no-llm`) greets a visitor on each. A further test requires
      that at least one listed server refuses `objectOrigin`.
    - `json-legacy` (current server): a JSON client that never sends `objectOrigin` creates, updates,
      links, duplicates, observes, takes into inventory and places back; a late joiner gets a snapshot
      and an observation; no message either receives has an `origin` key anywhere, while an opted-in
      client in the same world does receive `origin`. With `encode_for`'s stripping disabled, it failed.
    - `old-csharp` (`scripts/compat/old-client.sh`, `OldClient.cs`): `e617703`'s generated C# (namespace
      renamed to `Tinyverse.ProtoOld`) and the current generated C# are compiled together with Unity's
      bundled .NET 8 SDK (`csc.dll`, the reference pack, the repo's `Google.Protobuf.dll`; no NuGet) and
      run against the current server. Connection A builds every request from the old types (owner: chat,
      objects, link, duplicate, scripts and touch, appearance, an illegal jump, inventory take, place,
      wear, take off, rename, delete, assets, an error, delete, kick); connection B uses current types
      (guarded delete refused and accepted). All 112 received frames (A 69, B 43; all 24 ServerMessage
      kinds; 29 carrying `ObjectInfo.origin`) parse with the old types, give the same body case,
      re-encode to a message equal to the current decoding, and give the same proto3 JSON as the current
      decoding with `origin` cleared. With the clearing removed, the 29 origin frames were reported.
    - `unity-old` (`CompatibilityLiveTests`, PlayMode, run with `-testFilter`, both old servers; 6 passed):
      undo of a create and redo of a linked group's delete each send `ObjectDeleteGuarded` (counted at a
      recording transport), are refused, show "This server is too old to undo or redo", keep the objects
      on the server and in the client, keep the step, never send `ObjectDelete` (twice for the undo), and
      keep the session; an ordinary session (place, see it, Delete, leave) works. "Nothing happened" is
      checked after an Observe round trip on both connections (old servers have Observe). Pointed at the
      current server instead, both guarded tests failed ("nothing was deleted on the server").
    - Opt-in: `TV_COMPAT_SERVER` (old binaries, ':'-separated). Unset, the Unity fixture's tests are
      ignored and the pytest file's are skipped (4 skipped); `scripts/check.sh` runs no new test.
      `scripts/check.sh`: 1004 passed, 0 failed, 4 ignored. `test-edit`: 874 passed. `test-play`: 436
      passed, 0 failed, 21 skipped (the 3 compat tests, ignored as opt-in, and the existing skips).
    - Python: the agents need `pytest` and `websockets`; set `PYTHON` to an interpreter that has them.
      `anthropic` was not available offline, so `test_claude_offline.py` was not run here; greeter 36
      passed, 4 skipped (the compat tests), scripter 98 passed.

- [x] **V3 Unit tests for the agent library (K11)**
  - Owns `agents/tvagent/tests/` (new) and `agents/tvagent/` if a test exposes
    a bug.
  - [x] Protocol encoding, handshake, origin opt-in and retry, refusals,
    reconnect and the bad-frame close.
  - [x] World model: snapshot, create, update, delete, legacy objects without
    `origin`; terrain height at the edges.
  - Done when the suite runs with the existing pytest setup and passes.
  - Evidence (2026-12-07, branch `findings-v3`): `python -m pytest -q tvagent/tests/` from `agents/`
    (same conftest pattern as greeter and scripter): 128 passed in about 1 s, five runs alike. The
    connection tests run against `tests/fake_peer.py`, a scripted proto3 JSON WebSocket peer on a free
    loopback port; no server, no network.
    - `test_protocol.py` (56): every Hello field written even when empty, origin opt-in values, 64-bit ids
      as exact decimal strings (up to 2^64-1), vectors with omitted zeros, yaw quaternions (x y z w),
      colours, shapes, materials, scale, `body_of` for every server body.
    - `test_join.py` (21): the Hello frame (seq 1) and join sequence (Welcome returned, the rest
      dispatched, chunks applied), the retry without `objectOrigin` for both field spellings and its
      memory on a rejoin, only one retry, no retry for other refusals, every fatal code (and WORLD_FULL)
      raised with the socket closed 1000, no Welcome (timeout), a close mid-join, nobody listening, and
      the terrain fetch (loaded; an error or bad bytes leave flat ground and the session open).
    - `test_link.py` (11): replies matched by seq out of order, a refusal leaves the connection usable,
      timeouts, events into the world copy past a failing handler, pings, `close` (1000 "bye", pending
      requests fail, idempotent), the five-bad-frames close (a peer mimicking `FrameHandler`: a good frame
      resets the count; the fifth error is raised, then 1008, `closed` set, not kicked), a drop or a
      non-JSON frame failing the waiting request at once, kicked, and a reconnect with the same world copy
      and token rebuilding it from the new Welcome and snapshot.
    - `test_world_model.py` (11) and `test_terrain.py` (29): Welcome defaults and reset, snapshot chunks,
      create, whole-object update, delete, 64-bit ids, objects with and without `origin` (own objects,
      legacy updates), avatar moves and corrections; terrain decode refusals, exact samples, the four
      corners and each edge, clamping outside the square, the diagonal split, ground level clamped to bounds.
    - Ten single-line mutations of `tvagent` (no legacy memory, pending requests not failed, no edge clamp,
      no reset on Welcome, `short_id` without `int`, diagonal swapped, kicked reason dropped, retry on any
      code, Hello without `password`, socket left open on refusal) were each caught. No bug was found;
      `agents/tvagent/` is unchanged.
    - Greeter 36 passed, 4 skipped (the opt-in compat tests); scripter 98 passed (both with
      `TINYVERSE_SERVER` set to a built server; `test_claude_offline.py` not run, `anthropic` unavailable).

- [x] **V4 Differential tests for Lua patterns (K12)**
  - Owns `tv-script/src/tests/` and `tv-script/src/pattern.rs` if a mismatch
    is found.
  - [x] Compare the port with stock Lua `string` functions on generated
    patterns and subjects (fixed seed, bounded count): results or error kinds
    must match.
  - [x] Keep every mismatch found as a regression case after fixing it.
  - Done when the differential test passes in `scripts/check.sh` within a few
    seconds.
  - Evidence (2026-12-08, branch `findings-v4`): `server/crates/tv-script/src/tests/pattern_diff.rs`.
    - `generated_patterns_match_stock_lua`: 12,000 calls (30 batches of 400, SplitMix64, fixed seed, no new
      dependency) of `find` (start position, plain flag), `match`, `gmatch` (start position; every
      iteration) and `gsub` (string, table and function replacements; count) run in a fresh
      `mlua::Lua` with the stock `string` library and in a script (the port, through the sandbox's
      wrappers, with the instruction and memory limits raised so only the matching is compared). Every
      result must be identical, values and types (subjects escaped byte by byte); errors are compared
      by their whole message, since the port copies Lua's wording. Patterns mix literals, `.`, every
      `%` class and its complement, escapes, sets (negated, ranges, `]` first, classes inside),
      `* + - ?`, anchors, captures, position captures, `%b`, `%f`, back-references and invalid
      fragments; 1 % are long runs near the nesting limit (200) and the capture limit (32). Arguments
      of the wrong type, numbers without an integer value and the method form `s:find(p)` are
      included. The run must reach all 16 error kinds (each malformed-pattern message, invalid capture
      index, invalid pattern capture, unfinished capture, too many captures, pattern too complex,
      invalid `%` in a replacement, invalid replacement value, an error raised by the replacement
      function, and the four argument errors). About 2–4 s in a debug build.
    - Mismatches found, fixed in `pattern.rs` and kept as named cases in `regressions_match_stock_lua`
      (each failed before its fix):
      - `a_float_position_has_no_integer_representation`: a start position or count such as `2.5`,
        `"2.5"`, `1e300`, `math.huge` or NaN raised "number expected, got number"; Lua raises "number
        has no integer representation". `int_arg` now tells them apart as `interror` does.
      - `gsub_checks_its_count_before_its_replacement`: with both a bad replacement and a bad count,
        the port reported the replacement (#3); `str_gsub` reads the count (#4) first. Found only in
        a 400,000-call run with another seed.
    - One known difference was accepted by the test at first: in the method form Lua does not count
      `self` in an argument error (`("x"):find({})` is `bad argument #1`); the port said `#2`, because
      the sandbox calls it through a wrapper. Fixed afterwards (2026-12-08, on the user's request):
      `natives.rs` reads how the script called the wrapper (`namewhat` "method", as `luaL_argerror`
      does) and renumbers the argument, or says "calling 'find' on bad self" for the first. The
      test's allowance is removed; regression `a_method_call_does_not_count_its_string` and test
      `a_method_call_on_a_bad_self_matches_stock_lua` both fail without the fix.
    - Twelve single-line mutations of `pattern.rs` (set range bound, `%p`, `%s`, negative start
      position, gsub anchor, `%f` at the start, the nesting and capture limits, gmatch's empty-match
      rule, position capture offset, plain `find`, `%b` start) were each caught. Further one-off runs
      of 400,000 and 800,000 calls with other seeds (release build) found nothing else.
    - `scripts/check.sh` passed: 1006 passed, 0 failed, 4 ignored (master had 1004; the two new tests);
      the tv-script suite (129 tests) took 4.4 s there.

## C — Clean-ups

- [x] **C1 Small clean-ups**
  - Owns the files named in SPEC §6 and their tests.
  - [x] Make `GlbLoader.TestFault` and `MeshAssets.TestFault` internal (or
    replace them with another seam).
  - [x] Drop a non-restorable duplicate batch when its request fails or times
    out.
  - [x] Move B1's registry hooks into the controller's constructor and
    `OnAdded`.
  - [x] Widen the close review frame and name each picture after its preset.
  - Done when each is done with its test or picture evidence.
  - Evidence (2026-12-08, branch `findings-c1`):
    - Test hooks: both `TestFault` fields are `internal`; `World/AssemblyInfo.cs` gives
      `InternalsVisibleTo` to `Tinyverse.World.Tests.EditMode` and `.PlayMode` (only World's EditMode
      tests use them). No `.asmdef` changed.
    - Failed duplicates: the controller now keeps, for a non-restorable batch, how many copies each
      request (unit) makes; `BuildController.NotifyDuplicateFailed(batch, unit)` takes that unit's
      copies off the count and drops the batch when none are left to come. The glue
      (`WorldSession.Build.cs`, `OnBuildDuplicate`) calls it from the request's error path, which
      covers a refusal, a timeout and a lost connection, and forgets the request's seq. New EditMode
      tests `Build/Tests/EditMode/FailedDuplicateTests.cs`: `AFailedRequestDropsItsBatch` and
      `OneFailedUnitOfSeveralKeepsTheBatchForTheOthers` both failed with the method's body disabled
      (batch count 1, expected 0); `AFailureOfAnUnknownBatchChangesNothing` guards the lookups. A
      request that times out but whose copies still arrive later is no longer held back by the batch.
    - Hooks: `history.Cleared += OnHistoryCleared` is in `Init` with the other history hooks, and
      `OnAdded` calls `RecordAwaitedCreate` (after its selection work, the order the lazy handler ran
      in); `EnsureEditHooks`, `HookAdded`, `UnhookAdded` and their flags are gone. Existing tests
      (`ACreateRepliedToBeforeItsObjectArrivesIsRecordedWithTheServersOrigin`,
      `ClearingTheHistoryForgetsNonRestorableDuplicateBatches` and the rest) pass unchanged.
    - Review pictures (`ReviewPictureTests.SeatedAvatarInEachFeminineOutfitFromClose`): the close and
      side cameras stand 2.9 m from the head (was 2.4 m, 0.1 m higher) and aim at 0.4 m above the
      avatar's position (was 0.7 m); every file is `avatar-seated-outfit-<preset>-<outfit>[-side].png`
      (the standard feminine preset had no preset in its name). All 24 rendered on display :10 into
      `tmp/c1-review/` (scratch) and inspected: the feet and shoes are inside the frame with a margin
      in every front and side picture, and the slim and standard feminine bodies are told apart by
      the file name.
    - `scripts/unity.sh test-edit`: 877 passed, 0 failed (master 874; the three new tests).
      `test-play`: 436 passed, 0 failed, 21 skipped (as master).

## Z — Integration

- [x] **Z1 Verify and record**
  - [x] Run `scripts/check.sh`, both Unity suites and both agents' pytest
    suites; record counts and skips.
  - [x] Record the final benchmark under H2's setup and update G1 in
    TODO_REVIEW_FOLLOWUP with it.
  - Done when the automated checks pass and every finding has a recorded
    disposition.
  - Evidence (2026-12-08, branch `findings-z1`, at master `95ab60a`; the 1-minute load was about 9-13
    during the suites, from another project's Chromium build):
    - `scripts/check.sh`: all checks passed; Rust 1006 passed, 0 failed, 4 ignored; no build warnings;
      generated C# current. The CLI SIGTERM tests passed (L6).
    - `scripts/unity.sh test-edit`: 877 passed, 0 failed, 0 skipped. `test-play`: 457 total, 436 passed,
      0 failed, 21 skipped, all opt-in or GPU-only: `CompatibilityLiveTests` 3 (V2, needs
      `TV_COMPAT_SERVER`), `ReviewPictureTests` 4, `ScriptEditorScreenshots` 5, `TouchScreenshotTests` 1
      (opt-in pictures), `ScenePerformanceTests` 1 and `ScenePerformanceProfileTests` 1 (opt-in
      measurement), and the graphics tests `AmbientOcclusionTests` 1, `GlassOrderTests` 3,
      `PicturedObjectsReviewTests` 1, `PlainObjectBatchingTests` 1 (skip under `-nographics`). The editor
      rewrote `UniversalRenderPipelineGlobalSettings.asset`; checked back out.
    - Agents (from `agents/`, an offline venv with pytest 9.1.1 and websockets 16.0, `TINYVERSE_SERVER`
      set to the server `check.sh` had just built): `tvagent/tests` 128 passed; greeter 36 passed,
      4 skipped (`test_compat.py`, opt-in: needs `TV_COMPAT_SERVER`); scripter 98 passed.
      `test_claude_offline.py` was excluded in both (`--ignore`): it needs the `anthropic` SDK, which is
      not installed and cannot be installed offline (greeter 5 tests, scripter 12, not run).
    - Benchmark (2026-12-08, `06f331f`, the docs-only merge after `95ab60a`; AMD Radeon RENOIR, RADV,
      Vulkan, H2's setup, default settings): the machine was quiet once the other project's build had
      finished. A build run then `bench.sh --runs 3` started at load 1.97, just under the limit, and
      measured means 10.50-10.62 ms with 3 of 2,700 frames over 16.7 ms (max 21.9 ms); its own runs
      raised the load to about 4, so `--variant mixed` refused (exit 3). Waiting each time for a load
      under 1.0: `bench.sh --variant mixed --no-build --runs 3` means 10.77, 10.73, 10.68 ms, p99
      12.3-14.2 ms, max 13.7-17.8 ms, 4 of 2,700 frames over 16.7 ms (all in run 1), 390 draw calls,
      99 SetPass calls; then `bench.sh --no-build --runs 3` means 9.72, 9.65, 9.68 ms (spread 0.8%),
      p99 11.3 ms, max 12.5-14.8 ms, 0 of 2,700 frames over 16.7 ms, 351 draw calls, 57 SetPass calls,
      1.000 renders/frame. Against B2 (`315dba2`: plain 9.51-9.63 ms, mixed 10.5-10.7 ms, 0 slow
      frames, same draw and SetPass calls): within 1-2%, no regression. The first, slower plain set is
      put down to the load at its start. G1 updated. Raw data: `tmp/bench/20261208-*` (scratch).
    - Dispositions: every finding of SPEC_FOLLOWUP_FINDINGS' table maps to a task here with a recorded
      outcome. F1 → H1, F4 → H2, F2 → B1, F3 → B2 (B3 closed as not needed), K1 and K3 → L1, L1a, L1c
      (with L1b found on the way), K2 → L2 (V1a closed its "left as is"), K4 and K5 → L3, K6 → L4,
      K7 → L5, K9 → V1 and V1a, K10 → V2, K11 → V3, K12 → V4, C1–C4 → C1: all ticked with evidence.
      K8 → L6: open and carried forward (no failure in this run; see L6). Two unticked sub-items sit
      under ticked tasks by decision: L1's "narrower snapshot" became L1a (done), and B3's instanced
      drawing was not needed.
    - Still open elsewhere (not part of this plan): M1 (physical touchpad) and M2 (fresh host with a
      second machine) in TODO_REVIEW_FOLLOWUP, which need hardware and a person.
