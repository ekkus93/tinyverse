# Tinyverse Reliability Review Specification

Proposed from the December 8, 2026 audit of [TODO_REVIEW_FOLLOWUP.md](TODO_REVIEW_FOLLOWUP.md)
at `1eb89ce`. Work is tracked in [TODO_REVIEW_RELIABILITY.md](TODO_REVIEW_RELIABILITY.md).

| Finding | Required outcome |
| --- | --- |
| R1 | A periodic save cannot overwrite an acknowledged scripted inventory move. |
| R2 | A history entry becomes replayable only after its guarded delete settles. |
| R3 | A late asset write is reconciled before shutdown reports success. |
| R4 | The A7 disposition reflects the dated M1 closure and the open M2 check. |
| G1 and M2 | Preserve complete rendered timing evidence and verify the release across two machines. |

The audit baseline passed 1,007 Rust tests, 882 EditMode tests, 442 PlayMode
tests and 280 Python suite tests. The `1eb89ce` Linux package passed all 23
loopback smoke checks and preserved all five gallery meshes across restart.
The fault cases below reproduced against that baseline. Preserve the existing
protocol, permission and legacy-world behavior. Use scratch worlds under
`tmp/` for faults and restarts.

## R1 — Order periodic saves with scripted inventory moves

A scripted take previews the move and queues a SQLite transaction. The hub
can then queue a periodic save built from the pre-move world. In the audit, a
short SQLite lock allowed that save to queue behind the move. The server
acknowledged the take, but the next restart loaded both the item and its
original object. The item's script survived and the object came back without
it. A later corrective save can hide this failure.

Keep saves submitted before the move ahead of it on the store thread. While
a scripted take, place or give is pending, defer capturing dirty world rows
until the hub resolves the outcome. Preserve dirty IDs and incoming failed
flush batches during the wait. Build the deferred save from the resulting
live state after success, refusal or watchdog expiry. Keep successful event
delivery after the transaction commits and preserve late-result reconciliation
when a watchdog has already refused a move.

**Acceptance.** Hold a scripted take across a periodic save with a dirty
source object. Release the hold and wait for the matching success. Inspect
the on-disk state after the queued work drains and before any later flush or
graceful shutdown can correct it. Reopen that state and verify that only the
destination contains the moved members, scripts and values. Exercise a dirty
inventory source in a move-style place or give and cover failed saves and
watchdog recovery. The existing scripted transition fault tests must still
pass.

## R2 — Wait for guarded history deletes to settle

Undo of a create can move the history entry to the Redo stack while the guard
is in flight. Redo can then send a create before the server refuses the
guard. A probe against the compiled Unity assemblies reproduced this order.
Redo of a deletion has the corresponding risk when Undo is pressed quickly.

Mark the affected history unit pending before sending the guard. While it
is pending, controls and shortcuts must agree that the affected unit is
unavailable for replay in either direction. Track each request and its
expected member set independently. For a normal success, correlate the
server's deletion events with the request and wait until the expected
removals have reached the registry. An unrelated removal or a registry reset
must leave the request pending. On an explicit refusal, restore the steps in
order and show the reason. Keep the existing bounded `Observe` or reconnect
snapshot reconciliation for unanswered requests, and preserve the existing
unknown-outcome handling and readable message if reconciliation runs out
of time. A late result must settle its own request at most once.

Preserve exact member preflight, confirmed ID remapping and per-group
outcomes for a multi-group selection. Continue using `ObjectDeleteGuarded`
for history and ordinary `ObjectDelete` for the explicit Delete action.
Older servers must continue to refuse the guarded request safely.

**Acceptance.** Hold server replies and try the opposite action before the
request timeout, in both directions. Assert that no recreate or extra
delete is sent. Then deliver success or refusal. Verify stack order, button
state, subsequent valid replay and no duplicates. Include a grouped case,
an unrelated removal, a mixed-result batch, and the timeout, reconnect and
old-server paths.

## R3 — Track and retry late asset repairs

The upload watchdog can refuse a request before its SQLite write finishes.
If the write commits late, the hub schedules a compensating write to match
its committed cache. Today it clears the repair entry before learning the
result. In the audit, SQLite accepted a late insert and rejected the delete
that should have undone it. The fault cleared before shutdown, yet the
server exited 0 and served the refused picture after restart.

Keep each affected asset name pending until the store confirms that its row
matches the latest acknowledged cache state. An absent cache entry requires
a delete. A present entry requires the current bytes, owner and content
type. Keep repair writes ordered with outstanding puts for the same name
and ensure that an older repair cannot overwrite a newer acknowledged put.
Recheck the cache when planning a retry. Keep the live cache and its replies
consistent throughout. Preserve ordinary commit-before-`Ack` behavior and
the upload watchdog.

Retry failures at a bounded cadence and include queued repairs, failed
repairs and unresolved late writes in the existing final-save drain. A
successful shutdown requires confirmation that all relevant writes and
repairs settled. If the store remains unavailable or the deadline expires,
exit nonzero and name the unresolved assets in the existing shutdown
diagnostics. The guarantee is for clean shutdown within the current storage
model. An abrupt process exit can still interrupt reconciliation.

**Acceptance.** Use scratch SQLite faults to test both a refused first
upload and a refused replacement that commit late and then fail their first
repair. Verify live `AssetGet` during the failure, remove the fault, and
verify database rows and `AssetGet` after restart. For a replacement, check
the acknowledged bytes, owner and content type. Cover a newer successful put
of the same name during repair, and a persistent or hung repair that causes
a bounded nonzero shutdown with the affected name.

## R4 — Reconcile the manual acceptance record

Keep the original Z1 observation and add a dated pointer from its A7
disposition to the later M1 sign-off. M1 was accepted on December 8, 2026
using the Chromebook touchpad over RDP. The affected window and chat checks
were repeated with `window-fit`. Keep M2 open until the two-machine run is
recorded. Distinguish the older `149cef7` archive from packages containing
`window-fit`.

## Remaining acceptance evidence

### G1 — Record complete frame timings

The historical 10,000-object GPU runs support the reported 60 fps result.
The December 8 final summary lacks median and p95 values, and the scratch
traces were unavailable during review. Use original results if they can be
recovered and tied to the recorded revision. Otherwise run the existing
[benchmark](BENCHMARK.md) on a quiet machine with a hardware renderer and the
comparable plain scene. Record per-run mean, median, p95, p99, maximum and
slow-frame count in the checklist along with revision, device, render
settings and sample counts. Keep the recorded result and any newer result
dated separately.

### M2 — Verify the packaged host across two machines

Build the integrated Linux release with `window-fit` and record its Git
revision, archive SHA-256 and bundled server identity. Start a scratch world
through the packaged host on a fresh supported Linux machine. From a second
machine, join over the network, edit an object, disconnect and reconnect,
then verify the edit after stopping and restarting the host. Include a
picture and a scripted inventory item across restart where practical. Record
the two environments and results. Loopback smoke remains part of integration.

## Integration

Run the default Rust gate, both Unity suites against the built server, and
the Python suites for `tvagent`, greeter and scripter. Exercise the existing
compatibility checks. Build the integrated Linux release, check its revision
and bundled server copies, and repeat the packaged smoke and the five gallery
model checks across restart. Record focused regression outcomes, counts,
skips and build warnings. Track the GPU and two-machine results separately.
