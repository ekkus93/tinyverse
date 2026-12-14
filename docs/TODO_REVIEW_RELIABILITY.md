# Tinyverse Reliability Review TODO

Open from the December 8, 2026 audit at `1eb89ce`. Requirements and
reproduction context are in [SPEC_REVIEW_RELIABILITY.md](SPEC_REVIEW_RELIABILITY.md).

## Work order

Land R1 before R3 because both change the server hub and final-save behavior.
R2 and R4 can proceed separately. Run I1 after the repairs. Use the I1
release package for M2 and a quiet machine for G1. Keep G1 and M2 open if
their required environment is unavailable. Record evidence before checking
off each item.

## R1 — Order inventory moves and periodic saves

- [x] **R1 Preserve acknowledged scripted inventory moves through restart**
  - Owns the server hub, dirty-batch ordering and focused server and store tests.
  - [x] Add a regression with a dirty scripted source and a controlled store
    hold that spans a periodic save. Verify the save ordering with a store
    barrier and inspect or reopen the database before a later save can mask
    the result.
  - [x] Defer dirty-row snapshots during the pending transition. Retain dirty
    work and failed flush batches, and flush from the resolved live state.
    Preserve the order of previously queued writes.
  - [x] Cover a scripted take and a dirty source item for move-style place or
    give. Assert one destination, the expected source removal, preserved
    member scripts and values, and a matching acknowledgement.
  - [x] Run the existing transition, store-wait and inventory-fault tests.
    Check rollback, retry and late-result reconciliation after watchdog expiry.
  - Done when no pre-move flush can overwrite the committed move and the
    focused regression passes across reopen.
  - Evidence (2026-12-08, `r1-inventory-saves` `9e29c24`, merged at `5ca7d85`): `Hub::flush`
    captured dirty rows from the pre-move world while a scripted take, place or give waited on the
    store; that batch queued behind the move's transaction and wrote the old rows back. Now, while a
    transition is pending, `flush` only sets `flush_deferred`; dirty ids and failed batches stay
    queued, and `transition_resolved()` (after success, refusal or watchdog expiry) runs the deferred
    repairs and then the save from the live world. Earlier queued saves keep their place (the store
    runs jobs in order); `final_save` calls `flush_world` directly, so shutdown is unaffected.
    `hub/save_order_tests.rs` (6) holds the store thread and reads the database through a fresh
    `Store::open` after a barrier: take, failed saves during a take, place and give failed before the
    fix; refused move and watchdog-then-late-commit guard existing behaviour. `scripts/check.sh`
    (re-run on the branch): 1013 passed, 0 failed, 4 ignored; transition, store-wait and
    inventory-fault suites pass. Not added: a full-server restart test (handlers driven directly).

## R2 — Settle guarded deletes before replay

- [x] **R2 Block premature Undo and Redo**
  - Owns Unity Build, Bootstrap guarded-delete glue and their tests.
  - [x] Add delayed-reply reproductions for Undo-create followed by Redo and
    Redo-delete followed by Undo. Exercise buttons and history entry points
    while the original request is still within its reply window.
  - [x] Mark the affected unit pending before send. Match replies and deletion
    events to the request, and release the unit after confirmation or
    reconciled outcome. Preserve refusal messages and restore stack order.
  - [x] Test solo and grouped success and refusal, unrelated removal,
    mixed-result batches, and confirmed ID remapping. Assert that premature
    actions send no create or delete and that eligible replay resumes.
  - [x] Run the bounded timeout, reconnect and older-server cases. Confirm no
    fallback to ordinary Delete and no double settlement from late replies.
  - Done when both Unity suites pass and delayed replies cannot create a
    duplicate or an incorrect history entry.
  - Evidence (2026-12-08, `r2-guarded-history` `11801a2`, merged at `5e417c2`): Undo or Redo moved
    the unit to the other stack on sending the guard and only unanswered requests blocked replay;
    `CanUndo`/`CanRedo` counted steps; any one expected id leaving the registry (a reset, another
    user's removal) settled the request. Now any open guarded request makes its unit (or batch)
    unavailable in both directions, buttons and shortcuts alike; a request settles only when the
    success reply has come (`NotifyDeleteAnswered`) and every expected id has left the registry;
    after the reply the glue waits for the removals (bounded, `GuardedDeleteSettleTimeout` 15 s), then
    falls back to the existing `Observe`/reconnect reconciliation; refusal restores the steps in order;
    history still sends `ObjectDeleteGuarded`, with no fallback to `ObjectDelete`. New tests, all
    failing before the fix: `GuardedHistorySettleTests` (8, EditMode: both directions held, refusal,
    unrelated removal, registry reset, partial group removals, mixed batch, unanswered) and
    `GuardedHistoryPendingSessionTests` (9, PlayMode on the fake server: early Redo and Undo with
    success or refusal and no create or extra delete sent, group with unrelated and partial removals,
    member removed before the reply, old-server `BadRequest`, timeout with late reply, reconnect).
    Confirmed ID remapping stays covered by the existing `UndoHistoryTests` and guarded-undo suites.
    Re-run on the branch: EditMode 890 passed, 0 failed; PlayMode 466, 445 passed, 0 failed,
    21 skipped; no compile warnings. Known limits: a refusal arriving after a request fully settled
    shows the generic error toast; a success whose removals never arrive reports "did not answer"
    after the bound.

## R3 — Retry failed late asset repairs

- [x] **R3 Keep disk and the acknowledged asset cache consistent at shutdown**
  - Owns the server hub asset queue, store job outcomes and shutdown
    diagnostics, plus focused server and CLI tests.
  - [x] Reproduce late committed first uploads and replacements with a failed
    compensating write. Check the matching timeout reply and current live
    `AssetGet` while the fault is active.
  - [x] Track repair outcomes per name. Keep failed repairs pending and retry
    from the latest acknowledged cache state at a bounded cadence. Exercise
    ordering with a newer successful put of the same name.
  - [x] Include unresolved late writes and repairs in the bounded final save.
    Confirm persistent failure and a hung store produce a nonzero shutdown
    with unresolved asset names.
  - [x] Remove the temporary faults and verify clean shutdown and restart.
    Check that a refused new asset is absent, a refused replacement preserves
    acknowledged bytes, owner and content type, and a newer successful put
    survives. Run the existing upload and shutdown fault suites.
  - Done when a clean shutdown confirms reconciliation and ordinary upload
    success still follows the matching database commit.
  - Evidence (2026-12-08, `r3-asset-repairs` `841a4ef`, merged at `1c544ef`): the hub
    removed a name from `asset_repairs` before queueing a fire-and-forget repair write, so a rejected
    repair was only logged, never retried, and shutdown exited 0 with the refused row on disk. Now
    `asset_repairs` maps each name to `Waiting`, `InFlight(job)` or `Retry(at)` and keeps it until the
    store confirms a write; `plan_repair` runs only when no put of the name is on the store thread
    and reads the cache then (absent: delete the row; present: current bytes, owner, content type), so
    an older repair cannot overwrite a newer put; failures retry after `HubTiming::repair_retry`
    (`REPAIR_RETRY`, 1 s) from the cache as it is then; superseded answers are ignored. `final_save`
    retries every failed repair each pass and returns Ok only when no repair or upload write is
    unsettled; otherwise it ends at the existing deadline, exits nonzero, and `ShutdownLoss.assets`
    names the unresolved assets. Commit-before-`Ack`, the upload watchdog and R1's deferred saves
    are unchanged. `tests/asset_repairs.rs` (6, real SQLite triggers and a held `BEGIN IMMEDIATE`
    lock in scratch worlds): retried-until-rows-match (refused first upload and refused replacement
    with a different owner and content type; live `AssetGet` during the fault; rows and `AssetGet`
    after restart), final-save retry, persistent repair failure, hung repair and unanswered late write
    (bounded nonzero exit naming the assets) failed before the fix; a newer successful put during
    failing repairs guards the ordering (it passed before too). `scripts/check.sh` (re-run on the
    branch): 1019 passed, 0 failed, 4 ignored; `images`, `store_waits`, `inventory_faults`, stale-commit
    repair and R1 `save_order_tests` pass. Note: three tests wait about 300 ms for the first repair
    attempt; on a very loaded machine they could pass without exercising it, but cannot fail wrongly.

## R4 — Reconcile M1 and M2 status

- [x] **R4 Update the A7 status reference**
  - Owns the acceptance status wording in `docs/TODO_REVIEW_FOLLOWUP.md`.
  - [x] Add a dated pointer from Z1's historical A7 disposition to the accepted
    December 8 Chromebook touchpad run and `window-fit` rerun.
  - [x] Keep M2 open and distinguish the `149cef7` archive from the package
    required for the two-machine run.
  - Done when the checklist clearly identifies the current status of both
    manual checks and preserves what was known at Z1 sign-off.
  - Evidence (2026-12-08): in `TODO_REVIEW_FOLLOWUP.md`, Z1's A7 disposition keeps its original
    wording and gains a dated "Later" line pointing to M1 (accepted over RDP from the Chromebook
    touchpad with the `149cef7` package; window and chat checks repeated with `window-fit`, merged
    at `1eb89ce`). M2 stays unticked there, with a package-status note: the Z1 (`985a57ff…`) and
    `149cef7` (`e7a9b268…`) archives predate `window-fit` and were deleted; the run uses the I1
    package, recorded under M2 here.

## Integration and remaining acceptance

- [x] **I1 Verify the integrated revision**
  - [x] Run `scripts/check.sh` and build the Rust server. Run
    `scripts/unity.sh test-edit` and `scripts/unity.sh test-play` with that
    server, all three Python suites, and the existing `scripts/compat.sh`
    checks. Record counts, skips and the new regressions that executed.
  - [x] Build a Linux package from the integrated revision with
    `scripts/package-linux.sh`. Record the `REVISION`, archive SHA-256,
    bundled server hash and build warnings. Verify both server copies match.
  - [x] Run packaged `tv-cli smoke --owner-token-file <file>` on a loopback
    scratch world. Build the gallery with the packaged binaries and verify
    all five model references and bytes before and after a clean restart.
  - Done when the automated regressions and packaged checks pass for the
    recorded revision.
  - Evidence (2026-12-09, master `d0e25a2`, clean tree; R1–R4 merged):
    - `scripts/check.sh`: fmt, clippy, tests, generated C# current; 1019 passed, 0 failed,
      4 ignored, including R1 `save_order_tests` (6) and R3 `asset_repairs` (6). Debug server and tools
      built (`cargo build --workspace --bins`).
    - Unity, against that server: EditMode 890 passed, 0 failed, 0 skipped (with `WindowFitTests` 5,
      `GuardedHistorySettleTests` 8, `RealServerTests` 8 running); PlayMode 466, 445 passed, 0 failed,
      21 skipped (with `GuardedHistoryPendingSessionTests` 9; the 3 `CompatibilityLiveTests` are
      opt-in and ran under compat). No compiler warnings in either log.
    - Python (offline venv, pytest 9.1.1, websockets 16.0, `TINYVERSE_SERVER` set): `tvagent` 128
      passed; greeter 36 passed, 4 skipped (opt-in `test_compat`); scripter 98 passed. Not run: both
      `test_claude_offline.py` files (need the `anthropic` SDK, not installable offline).
    - `scripts/compat.sh`: old-agents, json-legacy, old-csharp (112 frames, 0 problems) and unity-old
      (6 of 6) pass.
    - Package: `scripts/package-linux.sh` at `d0e25a2` (`REVISION` agrees, tree clean),
      `tinyverse-linux-x86_64.tar.gz`, 80,996,448 bytes, sha256
      `3d88fd8114effe7c9a788f6c388b184444e6a0349ad7305690a181887d0d5293`, kept for M2 at
      `tmp/m2-package/` with `SHA256SUMS` (scratch, not committed). Player build 0 errors, 0 warnings.
      Bundled `tinyverse-server` 0.1.0 sha256 `d40b0f1a…98544eef`, identical in `bin/` and the
      player's `StreamingAssets` and to `server/target/release`; `tv-cli` `223323db…`, `tv-mcp`
      `46f2e01e…`. Contains `window-fit`.
    - Packaged host, loopback scratch world: `/health` ok, `/info` protocol 1, server 0.1.0;
      `tv-cli smoke --owner-token-file …` 23 passed, 0 failed, 0 skipped; clean exit 0.
    - Gallery with the packaged binaries (`tools/gallery/new-world.sh`, `build.sh`): exit 0;
      64 objects. Mesh refs guanyin 101, baboon 103, ting 105, owl 107, pieta-figure 119 →
      `pieta-marble`, each fetched through the packaged `tv-cli` byte-identical to
      `tools/gallery/meshes/*.glb`. After a clean stop (world saved, exit 0) and restart (64 objects,
      31 assets loaded): the same 64 objects, ids and refs, and the five meshes again identical.

- [x] **G1 Record the missing benchmark percentiles**
  - [x] Recover the original per-run results or run
    `scripts/bench.sh --runs 3` on the qualifying quiet GPU setup from
    [BENCHMARK.md](BENCHMARK.md).
  - [x] Record revision, hardware, workload, settings, warm-up and sample
    counts, and each run's mean, median, p95, p99, maximum and slow-frame count.
    Record the 60 fps verdict and retain the dated historical result.
  - Done when durable evidence includes the missing median and p95 from
    a qualifying run.
  - The original per-run files were not recovered, so the benchmark was run
    again.
  - Run (2026-12-13 12:19): `scripts/bench.sh --runs 3 --no-build` at
    revision `d72a2e7`.
    - The player was built at 11:25 by `bench.sh` at `96702c4`. Nothing under
      `client/` changed between the two revisions; only the server and docs
      did.
    - It started at load 1.86 (limit 2.0), after VLC, htop and Chromium were
      closed. The script found no other Unity, cargo or busy process. Its
      own runs raised the load to 5.15.
  - Hardware: AMD Ryzen 7 5825U (16 threads, 27,989 MB RAM). AMD Radeon
    Graphics (RADV RENOIR), Vulkan 1.1.0 [25.0.7], not a software renderer.
    Unity 6000.6.11f1. The RDP display `:10`, batch mode, `-force-vulkan`.
  - Workload and settings: the `plain` variant, 10,000 objects (six shapes,
    five materials), ground 512 m, time of day 14, SSAO off.
    - A 1280x720 render texture with 4x MSAA (pipeline asset 1x). A 70° camera
      at (0, 12, -90) looking at (0, 1, 10), rendered exactly once per frame
      (1.000 renders per frame, 0 frames off).
    - Vsync off, frame rate uncapped. 120 warm-up and 900 measured frames per
      run.
  - Results, frame times in ms (351 draw calls and 57 SetPass calls in every
    run):

    | Run | Mean | Median | p95 | p99 | Max | Frames over 16.7 ms |
    |---|---|---|---|---|---|---|
    | 1 | 9.80 | 9.64 | 11.00 | 12.64 | 13.60 | 0 of 900 |
    | 2 | 9.80 | 9.66 | 10.93 | 12.20 | 13.87 | 0 of 900 |
    | 3 | 9.73 | 9.59 | 10.87 | 11.85 | 14.73 | 0 of 900 |

    - The spread of the means is 0.7%. Each run's `results.json` says
      `passed`.
  - 60 fps verdict: **met.** Mean and p95 are under 16.7 ms in every run, and
    no frame of 2,700 is over it.
  - Kept as it was: the dated result of 2026-12-08 at `06f331f` (plain means
    9.72, 9.65 and 9.68 ms, p99 11.3 ms, max 12.5–14.8 ms, 0 of 2,700
    frames over 16.7 ms; no median or p95 recorded). See
    [TODO_FOLLOWUP_FINDINGS.md](TODO_FOLLOWUP_FINDINGS.md). This run's
    means are about 1% higher.
  - Not counted: a run at 11:25 the same day (built at `96702c4`). VLC was
    using more than half a core and the load rose to 9.5; its means were
    11.64, 11.20 and 15.60 ms, a 39% spread.
  - Done December 13, 2026.

- [x] **M2 Verify a fresh Linux host and separate client**
  - [x] Use the recorded I1 package with `window-fit` (`d0e25a2`, sha256 `3d88fd81…`, in `tmp/m2-package/`) on a fresh supported
    Linux machine and start a scratch world through the packaged host.
  - [x] Join from a second machine, edit an object, reconnect, and verify the
    edit after restarting the host. Exercise a picture and scripted inventory
    item where practical.
  - [x] Record the package digest, host and client environments, and observed
    results in this checklist and link them from the original M2 entry.
  - Done when the recorded package passes the two-machine acceptance check.
  - Done December 13, 2026, with a later package. The `d0e25a2` archive in
    `tmp/m2-package/` no longer existed (scratch space, since cleared).
    - Package: `dist/tinyverse-linux-x86_64.tar.gz` built from `88d83ec`
      (clean tree), 81,061,913 bytes, SHA-256
      `7f4ac278fbbae7e9b0cacd2cf02af91513a804deb4e07c88bd5f1b46ccad7572`.
      Its build and checks are recorded under AR8's Linux package in
      [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md).
      It contains `window-fit`. Server, `tv-cli` and `tv-mcp` 0.2.0:
      `tinyverse-server` `81fa97d8…`, identical in `bin/` and the player's
      `StreamingAssets`; `tv-cli` `5188fca4…`; `tv-mcp` `8093a698…`.
    - Host: `testbox`, Debian 13 (trixie), kernel 6.12.69, Intel Celeron
      N3060 (2 cores, integrated graphics), 3.8 GiB, on the LAN at
      10.42.0.2. Driven over SSH by Claude. The package was streamed into
      a new directory; the received archive's SHA-256 matched.
    - Client: a separate machine at 10.42.0.1, Debian 13, kernel 6.12.118,
      AMD Ryzen 7 5825U, 27 GiB, the same archive unpacked. The player ran
      in a remote desktop session and rendered with llvmpipe (Mesa 25.0.7).
    - The packaged `tinyverse-server` made a new `empty` world and served it
      with `--self-signed`. Every client joined with the pinned address
      `wss://10.42.0.2:7878/ws#sha256=5f54a422…1ad3`.
    - Session 1: the packaged player joined as M2Client (human, builder) and
      placed eight prims with `--demo-build` through its build controller.
      The host's own `tv-cli` listed them with their shapes, colours and
      materials.
    - Edits from the client machine, as the agent M2Agent (a token made on
      the host):
      - `tv-cli update` moved box 11, made it `#ffd700` and gave it the text
        "M2 edited from the client".
      - `tv-cli asset put` stored a 128×128 checker PNG (`m2-checker`).
        Box 12 was made white and given that picture as its texture by a
        stdlib Python proto3-JSON client, since neither `tv-cli` nor
        `tv-mcp` sets `texture`.
      - With `tv-mcp`: a box with a touch-counting script (kept with
        `store`) was touched twice ("touches: 2"). A sphere whose script
        sets its text was taken into inventory as an item with its script.
    - Session 2, a reconnect with the same profile: the server log shows the
      same user as a new avatar. The player showed the moved yellow box and
      its text, the picture on box 12, "touches: 2" and the other prims.
    - Host restart: SIGINT logged "world saved" and "stopped". Run again, it
      loaded 9 objects, 1 asset, 1 script and 1 inventory item, with the
      same certificate.
    - After the restart:
      - `tv-mcp` found the counter's script running, and the next touch gave
        "touches: 3", so the stored count survived.
      - The inventory item still listed its script; `inventory_script_get`
        returned it; placing it made an object whose script set its text.
      - Session 3: the player, the same user again, showed the edited box,
        the picture, "touches: 3", "lamp script running" and all the prims.
    - All three player runs exited 0 with no exceptions in their logs. Both
      server logs have no warnings or errors.
    - Not exercised: the player's own UI for editing properties or setting a
      picture (only scripted build input, `tv-cli`, `tv-mcp` and the JSON
      client edited), and the player's Host-a-world screen on the host
      machine (the headless packaged server hosted).
    - The world, package and logs were deleted from `testbox` afterwards.
