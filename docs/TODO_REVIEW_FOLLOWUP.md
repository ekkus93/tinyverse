# Tinyverse Review Follow-up TODO

Status: proposed, 2026-12-06. Requirements and baseline are in
[SPEC_REVIEW_FOLLOWUP.md](SPEC_REVIEW_FOLLOWUP.md). This checklist covers A1–A7
from the review at `b7c178f`. The prior plans retain their dated evidence.

## Work order

Start with U1, P1, P2 and T1. U2 follows U1. E1 can use existing contracts.
D1 follows the approved contract and runtime changes. Profile early in G1, then
run the final rendered benchmark and Z1 against the same integrated revision.
Use the Z1 package for M1 and M2. Use repository `tmp/` for
temporary worlds, fault injection and logs. Each task includes its tests.
Tick an item only after its acceptance evidence is recorded.

## U1 and U2 — Guard history-driven deletion (A1)

- [ ] **U1 Define and enforce the guarded delete contract**
  - Owns `proto/tinyverse/v1/`, directly affected generated C#, `tv-world`
    world rules and `tv-server` conversion and wire tests.
  - [ ] Establish the request and compatibility behavior in the coordinator
    step. Keep ordinary Delete compatible and make unsupported guarded
    requests fail safely on old servers.
  - [ ] Validate the exact member set and edit rights in the authoritative
    world operation before removing any member or emitting a deletion.
  - [ ] Test matching solo/group deletion, mismatch, permission refusal and a
    group change after the client snapshot. Assert unchanged membership,
    scripts and events on refusal.
  - Done when clients cannot delete unrecorded group members through the
    guarded request and Rust/codegen checks pass.

- [ ] **U2 Use the guard for client undo and redo**
  - Depends on U1. Owns Unity Build, Bootstrap/Net glue and their tests.
  - [ ] Record and remap the full expected set from confirmed state. Wait for
    recreated objects and their group to be confirmed before redo.
  - [ ] Route history deletes through the guard. Explain changed membership or
    unsupported guard without sending ordinary Delete. Update undo/redo
    history according to actual results.
  - [ ] Add two-client coverage for later linking and redo after regrouping.
    Cover unchanged solo/group history, remapped IDs and readable refusal.
  - Done when both Unity suites pass and failed history actions leave unrelated
    objects and their scripts intact.

## P1 and P2 — Make persistence outcomes visible (A2, A3)

- [ ] **P1 Persist inventory moves with their member scripts**
  - Owns `tv-store`, server persistence/script and inventory command plumbing,
    and the affected internal world transition paths.
  - [ ] Prepare take, place and give with object/item rows, original creator
    and flags, and each member's script source, key and stored values.
  - [ ] Save the transition in one transaction. Coordinate with pending world
    and script writes. Apply and publish the successful transition after
    commit. Preserve the previous live and saved state on error.
  - [ ] Add scratch SQLite fault tests for a later member's destination
    script/data write. Compare live replies, other clients' events, and the
    database after reopening. Remove the fault and verify retry.
  - [ ] Retest normal copy/move paths, all eight permission combinations,
    per-member scripts and asset references across normal restart.
  - Done when a failed transition leaves every source script and stored value
    recoverable and succeeds with all members intact after retry.

- [ ] **P2 Return upload success only after storage commits**
  - Owns server asset/hub/store paths, their tests, and the Build panel upload
    request/response glue.
  - [ ] Order validation, database writes and cache publication so overlapping
    puts preserve ownership, capacity and the correct bytes.
  - [ ] Return the matching error on a failed insert or replacement. Keep prior
    bytes and owner, if any. Keep the Build panel and CLI status accurate.
  - [ ] Test failed insert, failed replacement, overlapping puts and successful
    retry. Check `AssetGet` immediately and after reopen. Test the Unity panel
    shows a refusal and clears its busy state.
  - Done when every acknowledged upload is durable and failed writes leave
    both live and saved asset state intact.

## T1 and E1 — Close test coverage gaps (A4, A5)

- [ ] **T1 Isolate parallel CLI fixture worlds**
  - Owns `server/crates/tv-cli/tests/real_server.rs` and shared test helpers
    only as needed.
  - [ ] Use exclusive directory creation and scoped lifetime/cleanup. Keep
    each server tied to its own directory through shutdown.
  - [ ] Verify simultaneous fixtures have distinct directories. Repeat the
    CLI real-server integration tests in parallel and run the default Rust gate.
  - Done when the default gate passes without serialisation and the fixture
    isolation check binds under parallel setup.

- [ ] **E1 Verify 100 referenced assets against a real Rust server**
  - Owns Unity Bootstrap PlayMode and scratch world fixture helpers.
  - [ ] Prepare a scratch world with at least 100 distinct valid referenced
    image and mesh names. Join the actual Rust process over WebSocket.
  - [ ] Verify the initial reference count and every final mesh/texture binding
    within a stated deadline. Keep the objects stationary and unedited.
  - [ ] Retain the deterministic fake tests for retry, failure, priority and
    generation changes. Record the real test outcome and its real server
    revision in integration evidence.
  - Done when the new live-server test executes and passes with the normal
    asset request limits.

## D1 — Correct the API documentation (A6)

- [ ] **D1 Reconcile origin and per-member scripts**
  - Owns `docs/AGENT_API.md`, affected portions of `docs/SPEC.md` and relevant
    proto and Rust comments.
  - [ ] Describe permission owner versus creator, JSON origin opt-in and legacy
    absence, explicit false flags and the actual validation of unknown JSON
    request fields. Document U1's approved contract.
  - [ ] Remove stale single-script statements and explain per-member source and
    stored data through take and place. Regenerate C# if proto comments change.
  - Done when the docs match current protocol and runtime tests and generated
    sources are fresh.

## G1, M1 and M2 — Rendered and manual acceptance (A7)

- [ ] **G1 Meet the 10,000-object rendered performance target**
  - Owns the Unity rendering paths identified by profiling and the existing
    performance harness. Keep any scope changes explicit.
  - [ ] Repeat the baseline on hardware with the established scene and settings.
    Validate the harness and identify CPU or GPU costs before changing code.
  - [ ] Implement the measured optimization and verify picking, collision,
    materials, image/model rendering and remote edits still work.
  - [ ] Measure the final revision under comparable conditions. Record hardware,
    settings, mean throughput, frame-time percentiles and slow-frame count.
  - Done when the rendered scene sustains at least 60 fps over the measured
    interval. Leave this item open if no qualifying run meets the target.

- [ ] **M1 Verify physical touchpad controls**
  - Depends on the Z1 package. Covers R7.2.
  - [ ] On a real touchpad exercise orbit, face changes, zoom and reset while
    also checking movement, keyboard text entry and input suppression in panels.
  - [ ] Record device, desktop session, player revision, steps and results. If
    a control fails, fix the issue and repeat the affected physical check.
  - Done when the current player passes on real touchpad hardware.

- [ ] **M2 Verify a fresh Linux host with a second machine**
  - Depends on the Z1 package. Covers R7.3.
  - [ ] Unpack the recorded package on a fresh supported Linux machine and
    start a new scratch world through the packaged host.
  - [ ] Join from a separate machine, edit, reconnect and verify persistence
    after restarting the host. Record package digest, environments and outcomes.
    Where practical, include a picture and a scripted inventory item.
  - Done when both-machine verification passes with the recorded package.

## Z1 — Integrate and record the evidence

- [ ] **Z1 Verify the integrated revision**
  - [ ] Run the default `scripts/check.sh`, both Unity suites and each agent's
    pytest suite. Confirm the new regressions execute. Record counts, skip
    reasons and any build warnings.
  - [ ] Build a fresh Linux package for the integrated revision. Record the
    package digest, verify the packaged server and run packaged scratch smoke
    and gallery construction. Check all five persisted gallery model refs.
  - [ ] Record separate dispositions for each A1–A7 finding. Link the measured
    result and physical checks when available. Leave unperformed or failed
    acceptance checks open.
  - Done when the automated checks and package smoke pass for the recorded
    revision. G1, M1 and M2 retain their own completion criteria.
