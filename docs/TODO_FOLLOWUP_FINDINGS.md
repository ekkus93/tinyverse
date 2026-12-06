# Tinyverse Follow-up Findings TODO

Status: proposed, 2026-12-06. Requirements are in
[SPEC_FOLLOWUP_FINDINGS.md](SPEC_FOLLOWUP_FINDINGS.md). The 60 fps acceptance
stays with G1 in [TODO_REVIEW_FOLLOWUP.md](TODO_REVIEW_FOLLOWUP.md).

## Work order

H1 and H2 come first, so every later measurement uses one correct harness and
one qualifying setup. B1 follows; B2 and B3 only after B1 is measured. The L
tasks and C1 are independent of the rendering work and of each other, except
that L1 and L2 both touch the hub's store waits (do them in one stream). Take
performance measurements on a quiet machine. Tick an item only after its
evidence is recorded beside it.

## H — Measurement

- [ ] **H1 Render once per frame in the benchmark**
  - Owns `World/Tests/PlayMode/ScenePerformanceTests.cs` and
    `ScenePerformanceProfileTests.cs`.
  - [ ] Render the scene once per frame, as the player does; record camera
    renders per frame and fail the run if it is not 1.
  - [ ] Record mean, median, p95, p99, max, frames over 16.7 ms, draw calls,
    SetPass calls, renderer and device name.
  - [ ] Re-measure the current code under H2's setup as the new baseline; note
    in TODO_REPAIRS R7.3 that its figure counted two renders per frame.
  - Done when the benchmark reports one render per frame and a new baseline is
    recorded.

- [ ] **H2 Choose a qualifying measurement setup**
  - Owns `scripts/` (a benchmark runner if useful) and the docs' description of
    the setup.
  - [ ] Try a Linux player build on a physical display with the AMD driver;
    otherwise document the editor on Vulkan. Record why.
  - [ ] Refuse a verdict on a software renderer (llvmpipe) and record the
    machine load for each run.
  - Done when one documented command produces a qualifying run.

## B — Batching

- [ ] **B1 Batch plain objects; share picture materials**
  - Owns `World/ObjectRegistry.cs`, `World/PrimMaterials.cs`,
    `World/Shaders/Prim.shader`, World tests.
  - [ ] Blocks carry only `_PrimColor` and `_Highlight` for objects without a
    picture.
  - [ ] Objects with a picture (or a model's image) use a cached material per
    picture and material kind, released when unused and rebuilt on reload.
  - [ ] Keep tint, highlight, outline, glass, two-sided materials, shadows and
    remote edits as now; correct the comment above `ApplyProperties`.
  - [ ] Tests: identical plain objects batch (draw-call count); picture and
    model objects still draw textured; colour change, highlight and a reloaded
    picture show. Existing picture, model and live-asset tests pass.
  - [ ] Measure with H1 under H2's setup and record the result.
  - Done when the tests pass and the measured draw calls fall as G1 predicted
    (about 1,700 or fewer in the benchmark).

- [ ] **B2 Trim the remaining cost**
  - Depends on B1. Owns the URP assets in `Assets/Settings/` (integration
    task's approval needed) and any new render feature under `World/`.
  - [ ] Find what needs the depth texture (and SSAO, if on); turn off what the
    client does not use, with before/after pictures showing no visible change.
  - [ ] Reduce glass draw cost while glass still looks right in the benchmark
    view and the review pictures.
  - [ ] Add a mixed benchmark variant with pictures and models.
  - Done when each change is measured and recorded, and the review pictures
    are unchanged or the difference is accepted.

- [ ] **B3 Instanced drawing (only if still under 60 fps)**
  - Depends on B2's measurement. Needs a design note approved first.
  - [ ] Draw plain objects per shape and material with instanced calls; keep
    picking, colliders, outlines, per-object state and remote edits working.
  - Done when the design is approved and implemented with its tests, or the
    item is closed because B1–B2 met the target.

## L — Known limits

- [ ] **L1 Measure the inventory-save pause and the world clone (K1, K3)**
  - Owns `tv-server/src/hub.rs` (transition timing), its tests.
  - [ ] Log each transition's wait, with a warning above 100 ms.
  - [ ] Measure the pause and the `World` clone in a 10,000-object world with
    terrain; record both.
  - [ ] If the clone costs more than a few milliseconds, prepare from a
    narrower snapshot instead; if pauses are noticeable, write up a scoped
    alternative for approval.
  - Done when both are measured and recorded, and any needed change is made
    or proposed.

- [ ] **L2 Never wait forever for the store (K2)**
  - Owns `tv-server/src/hub.rs` (upload and transition waits), `tv-store` if
    needed, their tests. Same stream as L1.
  - [ ] A store job that panics reports an error to the upload and the
    transition paths.
  - [ ] A watchdog ends a wait with a readable error; a late result never
    publishes or commits as success.
  - [ ] Tests inject a panic and a hang in a scratch world for both paths.
  - Done when neither path can stall the hub and both tests pass.

- [ ] **L3 Clearer guarded-delete outcomes (K4, K5)**
  - Owns `Bootstrap/WorldSession.Build.cs`, `Build/` undo code, their tests.
  - [ ] After a timeout, wait for the registry to settle before deciding; say
    the server did not answer.
  - [ ] Decide a "group changed" refusal by error code and request kind, not
    message text; show the server's message as detail.
  - Done when tests cover the timeout and the refusal mapping.

- [ ] **L4 Tighten U2's tests (K6)**
  - Owns `Bootstrap/Tests/PlayMode/GuardedUndoLiveTests.cs`,
    `Build/Tests/EditMode/UndoHistoryTests.cs`.
  - [ ] Replace fixed one-second waits with a server round trip as the barrier.
  - [ ] Show the server-refusal EditMode test fails with the rollback removed.
  - Done when both are recorded.

- [ ] **L5 Faster, more varied live asset test (K7)**
  - Owns `Bootstrap/Tests/PlayMode/LiveAssetSessionTests.cs` and its helpers.
  - [ ] Give each mesh name distinct model content.
  - [ ] Shorten seeding without raising limits for the measured join (for
    example parallel seeding connections); record the new run time.
  - Done when the test still fails for broken image and mesh binding and runs
    noticeably faster.

- [ ] **L6 Diagnose the SIGTERM test failure if it recurs (K8)**
  - Owns `tv-server/tests/cli.rs` and `tv-server/src/cli.rs`.
  - [ ] On the next failure, record the printed exit status and find the cause.
  - Done when the cause is found and fixed, or after the Z-style integration
    runs of two later plans pass without it (record them here).

## C — Clean-ups

- [ ] **C1 Small clean-ups**
  - Owns the files named in SPEC §6 and their tests.
  - [ ] Make `GlbLoader.TestFault` and `MeshAssets.TestFault` internal (or
    replace them with another seam).
  - [ ] Drop a non-restorable duplicate batch when its request fails or times
    out.
  - [ ] Move B1's registry hooks into the controller's constructor and
    `OnAdded`.
  - [ ] Widen the close review frame and name each picture after its preset.
  - Done when each is done with its test or picture evidence.

## Z — Integration

- [ ] **Z1 Verify and record**
  - [ ] Run `scripts/check.sh`, both Unity suites and both agents' pytest
    suites; record counts and skips.
  - [ ] Record the final benchmark under H2's setup and update G1 in
    TODO_REVIEW_FOLLOWUP with it.
  - Done when the automated checks pass and every finding has a recorded
    disposition.
