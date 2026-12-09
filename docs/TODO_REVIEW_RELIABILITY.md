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

- [ ] **R1 Preserve acknowledged scripted inventory moves through restart**
  - Owns the server hub, dirty-batch ordering and focused server and store tests.
  - [ ] Add a regression with a dirty scripted source and a controlled store
    hold that spans a periodic save. Verify the save ordering with a store
    barrier and inspect or reopen the database before a later save can mask
    the result.
  - [ ] Defer dirty-row snapshots during the pending transition. Retain dirty
    work and failed flush batches, and flush from the resolved live state.
    Preserve the order of previously queued writes.
  - [ ] Cover a scripted take and a dirty source item for move-style place or
    give. Assert one destination, the expected source removal, preserved
    member scripts and values, and a matching acknowledgement.
  - [ ] Run the existing transition, store-wait and inventory-fault tests.
    Check rollback, retry and late-result reconciliation after watchdog expiry.
  - Done when no pre-move flush can overwrite the committed move and the
    focused regression passes across reopen.

## R2 — Settle guarded deletes before replay

- [ ] **R2 Block premature Undo and Redo**
  - Owns Unity Build, Bootstrap guarded-delete glue and their tests.
  - [ ] Add delayed-reply reproductions for Undo-create followed by Redo and
    Redo-delete followed by Undo. Exercise buttons and history entry points
    while the original request is still within its reply window.
  - [ ] Mark the affected unit pending before send. Match replies and deletion
    events to the request, and release the unit after confirmation or
    reconciled outcome. Preserve refusal messages and restore stack order.
  - [ ] Test solo and grouped success and refusal, unrelated removal,
    mixed-result batches, and confirmed ID remapping. Assert that premature
    actions send no create or delete and that eligible replay resumes.
  - [ ] Run the bounded timeout, reconnect and older-server cases. Confirm no
    fallback to ordinary Delete and no double settlement from late replies.
  - Done when both Unity suites pass and delayed replies cannot create a
    duplicate or an incorrect history entry.

## R3 — Retry failed late asset repairs

- [ ] **R3 Keep disk and the acknowledged asset cache consistent at shutdown**
  - Owns the server hub asset queue, store job outcomes and shutdown
    diagnostics, plus focused server and CLI tests.
  - [ ] Reproduce late committed first uploads and replacements with a failed
    compensating write. Check the matching timeout reply and current live
    `AssetGet` while the fault is active.
  - [ ] Track repair outcomes per name. Keep failed repairs pending and retry
    from the latest acknowledged cache state at a bounded cadence. Exercise
    ordering with a newer successful put of the same name.
  - [ ] Include unresolved late writes and repairs in the bounded final save.
    Confirm persistent failure and a hung store produce a nonzero shutdown
    with unresolved asset names.
  - [ ] Remove the temporary faults and verify clean shutdown and restart.
    Check that a refused new asset is absent, a refused replacement preserves
    acknowledged bytes, owner and content type, and a newer successful put
    survives. Run the existing upload and shutdown fault suites.
  - Done when a clean shutdown confirms reconciliation and ordinary upload
    success still follows the matching database commit.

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

- [ ] **I1 Verify the integrated revision**
  - [ ] Run `scripts/check.sh` and build the Rust server. Run
    `scripts/unity.sh test-edit` and `scripts/unity.sh test-play` with that
    server, all three Python suites, and the existing `scripts/compat.sh`
    checks. Record counts, skips and the new regressions that executed.
  - [ ] Build a Linux package from the integrated revision with
    `scripts/package-linux.sh`. Record the `REVISION`, archive SHA-256,
    bundled server hash and build warnings. Verify both server copies match.
  - [ ] Run packaged `tv-cli smoke --owner-token-file <file>` on a loopback
    scratch world. Build the gallery with the packaged binaries and verify
    all five model references and bytes before and after a clean restart.
  - Done when the automated regressions and packaged checks pass for the
    recorded revision.

- [ ] **G1 Record the missing benchmark percentiles**
  - [ ] Recover the original per-run results or run
    `scripts/bench.sh --runs 3` on the qualifying quiet GPU setup from
    [BENCHMARK.md](BENCHMARK.md).
  - [ ] Record revision, hardware, workload, settings, warm-up and sample
    counts, and each run's mean, median, p95, p99, maximum and slow-frame count.
    Record the 60 fps verdict and retain the dated historical result.
  - Done when durable evidence includes the missing median and p95 from
    a qualifying run.

- [ ] **M2 Verify a fresh Linux host and separate client**
  - [ ] Use the recorded I1 package with `window-fit` on a fresh supported
    Linux machine and start a scratch world through the packaged host.
  - [ ] Join from a second machine, edit an object, reconnect, and verify the
    edit after restarting the host. Exercise a picture and scripted inventory
    item where practical.
  - [ ] Record the package digest, host and client environments, and observed
    results in this checklist and link them from the original M2 entry.
  - Done when the recorded package passes the two-machine acceptance check.
