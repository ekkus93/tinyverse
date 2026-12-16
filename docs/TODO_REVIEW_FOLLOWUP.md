# Tinyverse Review Follow-up TODO

Status: in progress, 2026-12-06. Waves 1 and 2 (U1, U2, P1, P2, T1, E1) are done; wave 2 checks on
`followup-wave2`: Rust 912 passed, 0 failed, 2 ignored; EditMode 860 passed; PlayMode 424 passed,
0 failed, 12 skipped. D1 done. G1 met on 2026-12-07 (60 fps; see TODO_FOLLOWUP_FINDINGS) and confirmed on 2026-12-08 at `6f163be`. Z1 done on 2026-12-08 at `5b8af65` (package sha256 `985a57ff…`). M1 done on 2026-12-08 over RDP from a Chromebook touchpad; it found the windowed player too big for the screen, fixed by `window-fit`. M2 done on 2026-12-13 with two machines and the package from `ca92bf0` (sha256 `7f4ac278…`); see M2 in [TODO_REVIEW_RELIABILITY.md](TODO_REVIEW_RELIABILITY.md). Requirements and baseline are in
[SPEC_REVIEW_FOLLOWUP.md](SPEC_REVIEW_FOLLOWUP.md). This checklist covers A1–A7
from the review at `4bccfe8`. The prior plans retain their dated evidence.

## Work order

Start with U1, P1, P2 and T1. U2 follows U1. E1 can use existing contracts.
D1 follows the approved contract and runtime changes. Profile early in G1, then
run the final rendered benchmark and Z1 against the same integrated revision.
Use the Z1 package for M1 and M2. Use repository `tmp/` for
temporary worlds, fault injection and logs. Each task includes its tests.
Tick an item only after its acceptance evidence is recorded.

## U1 and U2 — Guard history-driven deletion (A1)

- [x] **U1 Define and enforce the guarded delete contract**
  - Owns `proto/tinyverse/v1/`, directly affected generated C#, `tv-world`
    world rules and `tv-server` conversion and wire tests.
  - [x] Establish the request and compatibility behavior in the coordinator
    step. Keep ordinary Delete compatible and make unsupported guarded
    requests fail safely on old servers.
  - [x] Validate the exact member set and edit rights in the authoritative
    world operation before removing any member or emitting a deletion.
  - [x] Test matching solo/group deletion, mismatch, permission refusal and a
    group change after the client snapshot. Assert unchanged membership,
    scripts and events on refusal.
  - Done when clients cannot delete unrecorded group members through the
    guarded request and Rust/codegen checks pass.
  - Evidence (2026-12-06, commit `9048a31`): `ObjectDeleteGuarded { id, expected_ids }` is client
    field 46 (C# regenerated); `Command::ObjectDeleteGuarded` checks, in the one world step that
    deletes, that the object's current group equals the expected set and that the actor may edit
    each member, else `InvalidArgument` ("changed since ... nothing was deleted") with no change.
    It shares ObjectDelete's rate budget; ObjectDelete is unchanged. A server without the message
    decodes it as a message with no body and answers BAD_REQUEST, deleting nothing and keeping the
    session (`a_message_type_the_server_does_not_know_is_refused_and_deletes_nothing`), so a client
    needs no capability flag and must not fall back. Tests: tv-world `linking` (matching loose and
    group, loose object linked by another builder, member added or removed, edit rights, unknown
    object) and tv-server `a_guarded_delete_of_an_object_linked_since_deletes_nothing` (JSON
    sender; no deletion seen by the other client; both scripts kept; whole group then deleted).
    With the group check disabled, the two mismatch world tests and the wire test failed.

- [x] **U2 Use the guard for client undo and redo**
  - Depends on U1. Owns Unity Build, Bootstrap/Net glue and their tests.
  - [x] Record and remap the full expected set from confirmed state. Wait for
    recreated objects and their group to be confirmed before redo.
  - [x] Route history deletes through the guard. Explain changed membership or
    unsupported guard without sending ordinary Delete. Update undo/redo
    history according to actual results.
  - [x] Add two-client coverage for later linking and redo after regrouping.
    Cover unchanged solo/group history, remapped IDs and readable refusal.
  - Done when both Unity suites pass and failed history actions leave unrelated
    objects and their scripts intact.
  - Evidence (2026-12-06, commit `190b656`): each history step records its link group; a unit is the
    batch's steps of one group (or the loose object), remapped to server-assigned ids. Undo of a
    create or duplicate and redo of a delete check the anchor's current group against that set
    and send `ObjectDeleteGuarded`; a differing group, a restore still being relinked, a server
    INVALID_ARGUMENT or an old server's BAD_REQUEST leave the unit where it was with a readable
    message and no entry claiming success. Selections across groups are handled per unit; redo of
    a create relinks a duplicated group. Ordinary Delete still sends `ObjectDelete`. Tests: six
    EditMode (`UndoHistoryTests`), eight fake-server PlayMode (`GuardedUndoSessionTests`) and two
    real-server two-client PlayMode (`GuardedUndoLiveTests`: a builder's box linked by the owner;
    a stranger linked into a restored group). Skipping the check and sending ordinary Delete failed
    4 EditMode and 10 PlayMode tests. Known limits (SPEC_FOLLOWUP_FINDINGS K4-K6): a timed-out
    guarded delete rolls back even if the server deleted; the refusal is recognised by the word
    "changed"; the live tests wait fixed seconds; the server-refusal EditMode test was not shown
    failing.

## P1 and P2 — Make persistence outcomes visible (A2, A3)

- [x] **P1 Persist inventory moves with their member scripts**
  - Owns `tv-store`, server persistence/script and inventory command plumbing,
    and the affected internal world transition paths.
  - [x] Prepare take, place and give with object/item rows, original creator
    and flags, and each member's script source, key and stored values.
  - [x] Save the transition in one transaction. Coordinate with pending world
    and script writes. Apply and publish the successful transition after
    commit. Preserve the previous live and saved state on error.
  - [x] Add scratch SQLite fault tests for a later member's destination
    script/data write. Compare live replies, other clients' events, and the
    database after reopening. Remove the fault and verify retry.
  - [x] Retest normal copy/move paths, all eight permission combinations,
    per-member scripts and asset references across normal restart.
  - Done when a failed transition leaves every source script and stored value
    recoverable and succeeds with all members intact after retry.
  - Evidence (2026-12-06, commit `3834bd2`): a scripted take, place or give runs on a clone of the
    world; the objects, items, each member's script with its values (from `ScriptCopied`) and the
    id counter are written by `Store::save_transition` in one immediate SQLite transaction on the
    store thread, and the result returns on a channel. Only after the commit does the clone become
    the world and the events go out; on failure the clone is dropped, nothing is sent, and the
    sender gets INTERNAL ("nothing was changed, try again"). Store jobs run in order, so older
    flushes precede the transaction and later ones read the committed world; shutdown waits for
    a pending result. Tests in `tv-server/tests/transitions.rs` (SQLite triggers on a later
    member's script, its values, and `inventory_items`): take, place and give as copy and move,
    and a same-run retry; each checks the error, no broadcast to a watcher, the database unchanged
    after reopening, and every member's script and values after retry and restart. All seven
    failed on the old path. The eight-flag and migration tests pass through the new path.
    Decided by the user, 2026-12-06: accepted with the world pausing (no ticks, no client
    messages) while a transition commits, and with `Clone` derived on `World` (additive). Tracked
    as K1-K3 in SPEC_FOLLOWUP_FINDINGS.

- [x] **P2 Return upload success only after storage commits**
  - Owns server asset/hub/store paths, their tests, and the Build panel upload
    request/response glue.
  - [x] Order validation, database writes and cache publication so overlapping
    puts preserve ownership, capacity and the correct bytes.
  - [x] Return the matching error on a failed insert or replacement. Keep prior
    bytes and owner, if any. Keep the Build panel and CLI status accurate.
  - [x] Test failed insert, failed replacement, overlapping puts and successful
    retry. Check `AssetGet` immediately and after reopen. Test the Unity panel
    shows a refusal and clears its busy state.
  - Done when every acknowledged upload is durable and failed writes leave
    both live and saved asset state intact.
  - Evidence (2026-12-06, commit `461ac71`): uploads queue on the hub and are written one at a
    time in arrival order; each is checked against committed assets when its turn comes, written
    on the store thread, and its result comes back on a channel served by the hub loop, so the
    world keeps running. Ack and the cache update follow the commit; a failed write answers
    INTERNAL ("nothing was changed, try again") and keeps any previous bytes and owner. Faults are
    real SQLite triggers in the scratch database. Tests in `tv-server/tests/images.rs`: failed
    first upload, failed replacement, overlapping puts of one name, capacity, ack then AssetGet;
    the first four failed on the old `hub.rs`. Unity PlayMode
    `ImageUploadFailureTests.AFailedStoreIsShownNotCachedAndTheControlsComeBack` failed with the
    busy reset disabled. Known: a write that never reports back (a store-thread panic) would hold
    later uploads.

## T1 and E1 — Close test coverage gaps (A4, A5)

- [x] **T1 Isolate parallel CLI fixture worlds**
  - Owns `server/crates/tv-cli/tests/real_server.rs` and shared test helpers
    only as needed.
  - [x] Use exclusive directory creation and scoped lifetime/cleanup. Keep
    each server tied to its own directory through shutdown.
  - [x] Verify simultaneous fixtures have distinct directories. Repeat the
    CLI real-server integration tests in parallel and run the default Rust gate.
  - Done when the default gate passes without serialisation and the fixture
    isolation check binds under parallel setup.
  - Evidence (2026-12-06, commit `aeec2b2`): `fixture_dir()` uses `tempfile::Builder` (exclusive
    creation); `Server` owns the `TempDir` after its child, and `Drop` stops and waits for the child
    before the directory goes, including when start-up panics. Tests:
    `fixture_dirs_are_distinct_under_parallel_setup_and_removed_on_drop` (16 threads x 50) and
    `simultaneous_servers_use_distinct_worlds_and_clean_up` (4 real servers). The old
    `pid-nanos` names collided under concurrent generation (156, 13 and 1 duplicates in three
    runs of 3200). The CLI real-server tests passed 5 runs by default and 3 with 16 threads; the
    default `scripts/check.sh` passed in integration. One unrelated failure seen during T1,
    `tv-server` `run_self_signed_creates_a_certificate_and_prints_its_pin`, did not reproduce;
    the server now installs its shutdown handlers before its ready line (`c0a1693`) and those
    asserts print the exit status.

- [x] **E1 Verify 100 referenced assets against a real Rust server**
  - Owns Unity Bootstrap PlayMode and scratch world fixture helpers.
  - [x] Prepare a scratch world with at least 100 distinct valid referenced
    image and mesh names. Join the actual Rust process over WebSocket.
  - [x] Verify the initial reference count and every final mesh/texture binding
    within a stated deadline. Keep the objects stationary and unedited.
  - [x] Retain the deterministic fake tests for retry, failure, priority and
    generation changes. Record the real test outcome and its real server
    revision in integration evidence.
  - Done when the new live-server test executes and passes with the normal
    asset request limits.
  - Evidence (2026-12-06, commit `320ba25`): `LiveAssetSessionTests.HundredReferencedAssetsLoadFromTheRealServerWithoutAnyEdit`
    starts the real `tinyverse-server` on a scratch `empty` world, uploads 60 GLB names (one shared
    triangle model) and 40 images (PNG and JPEG) at the server's normal AssetPut rate, creates 100
    objects, and joins a normal `WorldSession` over WebSocket. It checks 100 references in the
    snapshot, then that within 60 s every mesh is the drawn `sharedMesh` and every image is the
    drawn `_MainTex` with `_UseTex` 1, with no ObjectUpdated seen. Loading took about 6 s; the
    test takes about 2 min, mostly seeding. It failed with the deadline cut to 2 s, with textures
    not applied (`ObjectRegistry.RefreshTexture`), and with meshes not bound (`RefreshMesh`). In
    integration it ran and passed against a server built from `followup-wave1`.

## D1 — Correct the API documentation (A6)

- [x] **D1 Reconcile origin and per-member scripts**
  - Owns `docs/AGENT_API.md`, affected portions of `docs/SPEC.md` and relevant
    proto and Rust comments.
  - [x] Describe permission owner versus creator, JSON origin opt-in and legacy
    absence, explicit false flags and the actual validation of unknown JSON
    request fields. Document U1's approved contract.
  - [x] Remove stale single-script statements and explain per-member source and
    stored data through take and place. Regenerate C# if proto comments change.
  - Done when the docs match current protocol and runtime tests and generated
    sources are fresh.
  - Evidence (2026-12-06): AGENT_API now says `ownerId` is the permission owner
    and `origin.creatorId` the creator, and when they differ; documents
    `hello.objectOrigin` (opt-in, legacy JSON without `origin`, binary always,
    an old server refusing the field and closing), real false flags when
    `origin` is present, no origin field on create or update, unknown JSON
    fields refused, and `objectDeleteGuarded` with its errors, shared rate limit
    and no fallback to `objectDelete`. `objectDelete` now says it removes the
    whole group. SPEC 19.10 drops "an item holds at most one script" (dated),
    states who may take, and describes P1's per-member scripts and transaction
    and U1/U2's guarded undo; the stale undo note is corrected. Proto comments
    for take, place, give, ObjectInfo.origin, ObjectOrigin and Hello, and the
    `tv-world` comments on `InventoryItem`, `InventoryTake` and `InventoryPlace`,
    match the code (comments only; C# regenerated, comment-only diff).
    Checked against `object_origin_preserves_false_flags_and_legacy_absence`,
    `malformed_json_gets_a_helpful_error_and_the_session_survives`, the hub's
    origin-stripping test, `tests/transitions.rs` and the U1 tests.
    `scripts/check.sh`: Rust 912 passed, 0 failed, 2 ignored; generated C#
    current.

## G1, M1 and M2 — Rendered and manual acceptance (A7)

- [x] **G1 Meet the 10,000-object rendered performance target**
  - Owns the Unity rendering paths identified by profiling and the existing
    performance harness. Keep any scope changes explicit.
  - [x] Repeat the baseline on hardware with the established scene and settings.
    Validate the harness and identify CPU or GPU costs before changing code.
  - [x] Implement the measured optimization and verify picking, collision,
    materials, image/model rendering and remote edits still work.
  - [x] Measure the final revision under comparable conditions. Record hardware,
    settings, mean throughput, frame-time percentiles and slow-frame count.
  - Done when the rendered scene sustains at least 60 fps over the measured
    interval. Leave this item open if no qualifying run meets the target.
  - Profiling (2026-12-06, commit `5b0d161`, instrumentation only; not ticked): `:0` is gone after a
    reboot and OpenGL on `:10` is llvmpipe, so the AMD GPU was measured through Vulkan (RADV
    RENOIR) in the editor. The R7.3 harness renders twice per frame (its enabled camera has a
    target texture and the test also calls `Render`). With one render, 143 ms mean, CPU-bound:
    about 8,100 draws, each object on its own, because `ObjectRegistry.ApplyProperties` sets
    `_UseTex` (a `UnityPerMaterial` value) per renderer. With only the instanced colour and
    highlight per renderer: 1,665 draws and a 15.1 ms mean (900 frames: median 14.45, p95 19.8,
    p99 21.3, 137 over 16.7 ms). Work to reach 60 fps is in TODO_FOLLOWUP_FINDINGS (H1, H2, B1-B3).
  - Result (2026-12-07, `scripts/bench.sh --runs 3` at `b5c67d8`, merged in `b8849fa`): AMD
    Radeon RENOIR (RADV, Vulkan), development player in batch mode, 1280x720 render texture with 4x MSAA, default client
    settings (SSAO off), 10,000 objects, one render per frame, quiet machine. Means 9.63, 9.54,
    9.51 ms (about 104 fps); p99 11.2–11.8 ms; max 12.2–13.5 ms; 0 of 900 frames over 16.7 ms in
    every run; 351 draw calls, 57 SetPass calls. Baseline under the same setup (`6629f9e`): about
    196 ms and 8,099 draw calls. The mixed variant (1,000 pictured objects, 500 models) also had
    no slow frames (means 10.5–10.7 ms); with SSAO turned on, means are about 11.7 ms. Picking,
    materials, pictures, models and remote edits are covered by the Unity suites (EditMode 867
    passed; PlayMode 428 passed, 0 failed, 18 skipped, with the graphics tests run on the GPU)
    and B1's pixel review. Steps and evidence: TODO_FOLLOWUP_FINDINGS H1, H2, B1–B3.
  - Final (2026-12-08, `6f163be`, after all of TODO_FOLLOWUP_FINDINGS; same setup, quiet machine):
    plain `bench.sh --no-build --runs 3` means 9.72, 9.65, 9.68 ms (about 103 fps), p99 11.3 ms, max
    12.5–14.8 ms, 0 of 900 frames over 16.7 ms in every run, 351 draw calls, 57 SetPass calls; mixed
    means 10.68–10.77 ms, 4 of 2,700 frames over 16.7 ms (max 17.8 ms, all in the first run), 390 draw
    calls. Within 1–2% of the 2026-12-07 result. Evidence: TODO_FOLLOWUP_FINDINGS Z1.

- [x] **M1 Verify physical touchpad controls**
  - Depends on the Z1 package. Covers R7.2.
  - Package for M1 and M2 (rebuilt 2026-12-08 after Z1, with the warning fixes and the worktree
    packaging fix): `scripts/package-linux.sh` at `3376fce` (clean tree; `REVISION` agrees),
    `tinyverse-linux-x86_64.tar.gz`, 80,949,681 bytes, sha256
    `e7a9b268885f7f703fc9d3fb411a8e8e3e921a35e0fc2de1f7949d9f6bd47af6`, kept at `tmp/m2-package/`
    with `SHA256SUMS` (scratch, not committed). Player build 0 errors, 0 warnings. Packaged host on a
    scratch world: `tv-cli smoke --owner-token-file …` 23 passed, 0 failed, 0 skipped; clean exit 0.
  - [x] On a real touchpad exercise orbit, face changes, zoom and reset while
    also checking movement, keyboard text entry and input suppression in panels.
  - [x] Record device, desktop session, player revision, steps and results. If
    a control fails, fix the issue and repeat the affected physical check.
  - Done when the current player passes on real touchpad hardware.
  - Evidence (2026-12-08, the host's own run, accepted by the host as closing M1):
    - Device: Dell Chromebook 11 3180 touchpad; tap-to-click on, reverse ("Australian") scrolling.
      The host reported the Chrome Remote Desktop app; the dev machine's session was xrdp
      (`Xorg :10`, display `rdp0`, 1366 by 768, X11, a 27 px top panel), so the player saw the
      touchpad as remote pointer, button and wheel events, not as a local touchpad device. A run on a
      laptop running Linux natively remains optional, not required.
    - Player: the `3376fce` package above, unpacked and run with `--host` on a scratch world and a
      fresh profile; the window-size recheck ran the `window-fit` player build (0 errors, 0 warnings).
    - Steps and results, all passed: cube drag turns and tilts the view, stops at the tilt limits and
      never goes under the ground, and stays put on release; N, E, S, W, Top and edge clicks ease to
      their views; plus and minus step and, held, zoom to first person and to the maximum distance;
      two-finger scroll zooms; the home button and the Home key reset; cube, face clicks, zoom
      buttons and Q, E, plus and minus all work while walking; with chat open, `qe+-` types into chat
      and the camera does not move; menu, settings, people and build panels block the camera keys
      and the cube moves left of the build panel; "Show the view cube" hides and restores it; taps
      click the cube and home; a two-finger drag in the world orbits. `player.log`: no errors or
      exceptions. Not tested: Page Up, Page Down and Home while typing (the Chromebook has no such
      keys; the RDP app did not provide them).
    - Found and fixed: in windowed mode (the default) the player kept the full-screen size,
      1366 by 768, so under the panel and title bar its bottom 56 px, with the chat box, were off
      the screen, and the window could not be resized. Fullscreen worked around it. `window-fit`:
      `Bootstrap/WindowFit.cs` sizes a window to 90% of the display's work area (the display if the
      work area is unknown) when leaving full screen or when a window is too big at start, leaves a
      smaller or maximised window alone, and `resizableWindow` is on; `WindowFitTests` (5). Checks on
      `window-fit`: EditMode 882, 874 passed, 0 failed, 8 skipped (the real-server tests, no server
      build in the worktree); PlayMode 457, 436 passed, 0 failed, 21 skipped (a first run under
      load 25–39 failed `WearingSessionTests.AWornItemAppears…` once on timing; it passed on the rerun). Rechecked
      on the same setup with that build: the whole window is on the screen, the chat box is visible,
      `qe+-` types into chat without moving the camera, and the window resizes.

- [x] **M2 Verify a fresh Linux host with a second machine**
  - Depends on the Z1 package. Covers R7.3. Rebuild the package from a revision with `window-fit`
    (M1) and record it here; the `3376fce` package under M1 opens too big a window.
  - Package status (2026-12-08): neither earlier archive qualifies. The Z1 archive (`5b8af65`,
    sha256 `985a57ff…`) and the `3376fce` archive (sha256 `e7a9b268…`, used for M1) both predate
    `window-fit`, and both were deleted. The two-machine run uses the I1 package of
    [TODO_REVIEW_RELIABILITY.md](TODO_REVIEW_RELIABILITY.md), which contains `window-fit`; its
    results are recorded there under M2 and linked here.
  - [x] Unpack the recorded package on a fresh supported Linux machine and
    start a new scratch world through the packaged host.
  - [x] Join from a separate machine, edit, reconnect and verify persistence
    after restarting the host. Record package digest, environments and outcomes.
    Where practical, include a picture and a scripted inventory item.
  - Done when both-machine verification passes with the recorded package.
  - Done December 13, 2026, with the package from `ca92bf0` (SHA-256
    `7f4ac278…`; the I1 archive was no longer kept). Host `testbox` (Debian 13,
    Celeron N3060) and a separate Debian 13 client: edits, a picture, a
    scripted object and a scripted inventory item all survived a reconnect
    and a host restart. Results are under M2 in
    [TODO_REVIEW_RELIABILITY.md](TODO_REVIEW_RELIABILITY.md).

## Z1 — Integrate and record the evidence

- [x] **Z1 Verify the integrated revision**
  - [x] Run the default `scripts/check.sh`, both Unity suites and each agent's
    pytest suite. Confirm the new regressions execute. Record counts, skip
    reasons and any build warnings.
  - [x] Build a fresh Linux package for the integrated revision. Record the
    package digest, verify the packaged server and run packaged scratch smoke
    and gallery construction. Check all five persisted gallery model refs.
  - [x] Record separate dispositions for each A1–A7 finding. Link the measured
    result and physical checks when available. Leave unperformed or failed
    acceptance checks open.
  - Done when the automated checks and package smoke pass for the recorded
    revision. G1, M1 and M2 retain their own completion criteria.
  - Evidence (2026-12-08, revision `5b8af65`, two worktrees in parallel):
    - `scripts/check.sh`: all checks passed (fmt, clippy `-D warnings`, tests, generated C#); Rust
      1007 passed, 0 failed, 4 ignored, no build warnings. Ignored: `tick_cost_with_200_clocks` and
      `measure_the_pause_in_a_ten_thousand_object_world_with_terrain` (measurements),
      `write_terrain_consumer_fixture` (fixture writer, run by hand), and the long random
      preview/commit equivalence run (about 90 s, run by hand).
    - Unity EditMode 877 passed, 0 failed. PlayMode 457 total, 436 passed, 0 failed, 21 skipped, all
      opt-in or needing a graphics device: `CompatibilityLiveTests` 3 (`TV_COMPAT_SERVER`),
      `ReviewPictureTests` 4, `AmbientOcclusionTests` 1, `PicturedObjectsReviewTests` 1,
      `TouchScreenshotTests` 1 (`TINYVERSE_REVIEW_DIR`), `ScriptEditorScreenshots` 5 (graphics device
      and `TV_SCREENSHOT_DIR`), `GlassOrderTests` 3 and `PlainObjectBatchingTests` 1 (graphics device
      or review dir), `ScenePerformanceTests` 1 and `ScenePerformanceProfileTests` 1
      (`TINYVERSE_PERF_DIR`). Compile warnings: two CS0618 (`FindObjectsSortMode`, obsolete) in the
      test file `Bootstrap/Tests/PlayMode/ReviewPictureTests.cs:181`.
    - Agents (offline venv with pytest and websockets 16.0, `TINYVERSE_SERVER` set): `tvagent/tests`
      128 passed; greeter 36 passed, 4 skipped (`test_compat.py`, opt-in); scripter 98 passed. Not run:
      both `test_claude_offline.py` files (greeter 5, scripter 12), which need the `anthropic` SDK,
      not installable offline here.
    - Regressions seen running and passing: A1, `tv-world` `linking` guarded-delete tests and
      `tv-server` `a_guarded_delete_of_an_object_linked_since_deletes_nothing`; Unity
      `UndoHistoryTests` (31), `GuardedUndoSessionTests` (8), `GuardedUndoLiveTests` (3),
      `GuardedDeleteOutcomeSessionTests` (7). A2, the seven `tv-server/tests/transitions.rs` storage
      fault tests and `tv-store`'s whole-or-nothing transition test. A3, `tv-server/tests/images.rs`
      failed first upload, failed replacement and overlapping puts; Unity
      `ImageUploadFailureTests`. A4, `tv-cli` `fixture_dirs_are_distinct_under_parallel_setup_and_removed_on_drop`
      and `simultaneous_servers_use_distinct_worlds_and_clean_up` in the default parallel run. A5,
      `LiveAssetSessionTests.HundredReferencedAssetsLoadFromTheRealServerWithoutAnyEdit` against the
      real server, not skipped.
    - Package: `scripts/package-linux.sh` at `5b8af65` (clean tree; `REVISION` agrees):
      `tinyverse-linux-x86_64.tar.gz`, 80,946,271 bytes, sha256
      `985a57ff0522cca8dc5984b368f5c1d5f685bf6019d46ba0095c140b08807772`. Superseded for M1 and M2
      by the `3376fce` package (see M1) and deleted. Bundled release `tinyverse-server` 0.1.0 (sha256
      `ba53cdc5…d334fad`, identical to the player's `StreamingAssets` copy), `tv-cli`, `tv-mcp`. The
      player build had 0 errors and 1 warning, by inference UAC1001: `PrimData.Origin`
      (`PrimOrigin?`) is skipped by Unity serialization because the type is not `[Serializable]`.
    - Packaged host on a scratch world: `/health` ok; `/info` protocol 1, server 0.1.0; packaged
      `tv-cli smoke --owner-token-file …` 23 passed, 0 failed, 0 skipped (the admin check ran, which
      R7.1 skipped).
    - Gallery: `tools/gallery/new-world.sh` and `build.sh` against the packaged server and CLI exit 0,
      no failures: 64 objects, 31 assets. The five model objects (guanyin 109, baboon 111, ting 113,
      owl 115, pieta-figure 127 → `pieta-marble`) refer to stored `glTF` assets that fetch through
      the packaged CLI byte-identical to `tools/gallery/meshes/*.glb`; after a clean stop and restart
      (64 objects, 31 assets loaded) the same ids, refs and hashes, fetched again identical.
    - Dispositions:
      - A1 (history deletion): fixed by U1 and U2; regressions above pass.
      - A2 (inventory move loses a script): fixed by P1; regressions pass.
      - A3 (upload success before commit): fixed by P2; regressions pass.
      - A4 (parallel CLI fixture worlds): fixed by T1; regressions pass in parallel.
      - A5 (100-asset test bypassed the server): fixed by E1; runs against the real server.
      - A6 (API docs): fixed by D1.
      - A7 (acceptance): G1 met and confirmed on 2026-12-08 (plain means 9.65–9.72 ms, see G1);
        M1 (physical touchpad) and M2 (fresh host plus a second machine) are not performed and stay
        open, to be run with the package above.
        - Later (2026-12-08, after Z1 sign-off): M1 accepted by the host from a Dell Chromebook 11
          touchpad over RDP, run with the `3376fce` package; the window and chat checks it failed were
          repeated and passed with `window-fit` (merged at `5ef04cd`). See M1. M2 stays open; its
          package must contain `window-fit` (see M2).
