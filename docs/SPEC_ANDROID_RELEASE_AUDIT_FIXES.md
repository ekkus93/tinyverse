# Tinyverse Android Release Audit Fixes Specification

The December 14, 2026 audit of `79a6bc9` found seven issues in the
[Android release fixes](SPEC_ANDROID_RELEASE_FIXES.md). This specification
uses the audit's A1–A7 IDs and carries forward AF8–AF10 from the
[previous TODO](TODO_ANDROID_RELEASE_FIXES.md). Track implementation and
evidence in the [companion TODO](TODO_ANDROID_RELEASE_AUDIT_FIXES.md).

| Finding | Previous task | Required outcome |
| --- | --- | --- |
| A1 | AF4 | Undo of a newer accepted edit restores the preceding committed value after an older Undo is refused. |
| A2 | AF2 | A supported ban while the user is away clears remembered wear, including when the server CLI issues and lifts the ban between joins. |
| A3 | AF1 | Concurrent same-name APK builds publish and report the verified bytes from their own invocation. |
| A4 | AF3 | Verbose Android Editor logs preserve the Editor's exit status, log path and Bee diagnostic. |
| A5 | AF6 | Capacity pressure cannot strip late-reply ownership from a request that can still receive a reply. |
| A6 | AF2 | Clearing worn memory on a ban preserves a valid remembered place and facing for an authorized quick return. |
| A7 | AF7 | An out-and-back drag that crosses the tap limit within one input update suppresses the world click. |

Use the existing protocol, public world contracts and Unity assemblies.
Exercise regressions in scratch worlds, isolated Unity worktrees and
stand-in packaging runs. The candidate walkthrough uses the host's Galaxy A54.

## A1 — Settle pending Undo when a new edit clears Redo

Keep each unresolved history action attributable to its request until it
settles. Clearing the visible Redo stack for a new edit must leave enough
information to reconcile an older Undo and the newer edit's prior state.
Keep the newer optimistic edit visible while its reply is outstanding
and reconcile it against the committed state when replies arrive.

In the fake-server PlayMode regression, accept a Mesh edit from
`original` to `blue`, send Undo, and submit `green` while Undo is pending.
Refuse Undo and accept `green` with its world echo. The next Undo sends
`blue` and Redo sends `green`. Check the panel, object state and outgoing
requests. Also exercise the refusal after the newer echo, and retain
coverage for accepted Undo, rapid clear-and-Undo and ordinary refused edits.

## A2 and A6 — Clear worn memory through both ban paths

An applied ban through in-world Owner/Admin or the local
`tinyverse-server user ban` command invalidates a departed user's
remembered worn entries. The live server must account for a CLI ban even
when the CLI lifts it before the next join. An authorized return within
two minutes starts unworn, with the inventory and each saved fit intact
and with no new `on_wear` callback for the previously worn item. An ordinary
quick return still restores eligible worn items and starts their scripts.

Preserve a departed user's valid saved position and yaw within the
existing return window and apply the current seat, blocked-position and
spawn rules. The ban only changes the worn-state part of that memory.
Keep the existing kick and live-ban policies.
[World return rules](SPEC.md#51-world) · [Wearing](SPEC.md#195-wearing)

For both routes, wear an adjusted scripted item, leave from a safe
non-spawn position with a distinguishable yaw, ban and unban while absent,
and return within two minutes. Check position, yaw, empty worn state,
inventory, fit and the script callback count. Exercise the real CLI with
the scratch server running. Include an ordinary quick return and a
return after expiry as controls.

## A3 — Publish and report one APK per invocation

Keep each staged APK on the destination filesystem and collect its
signature, SHA-256 and metadata from that invocation's verified bytes.
Define a single publication order for the same destination filename.
Each successful invocation atomically publishes its own bytes and
reports their signature, hash and metadata. The last successful
publication owns the shared filename. A later publication must not
falsify an earlier invocation's result. Preserve the release, debug
and development names and invocation-local cleanup.

Use a barrier in the stand-in shell test to overlap two same-version
release builds from different Unity projects, with distinct APK bytes
and metadata. Check that each report matches its own verified APK,
both builds succeed and the final file matches the last publisher.
Keep the release/debug overlap, failed build, failed verification and
interruption checks that protect an earlier APK.

## A4 — Keep Android Editor diagnostics independent of the summary

The optional summary stays bounded even when the Editor log has enough
distinct matches to fill a pipe. On Editor failure, return its exit
status, print the log path and explain a detected Bee socket-path error.
Preserve the shorter repo-local `TMPDIR` retry and support explicit paths
with spaces. When Unity reports success but creates no APK, report the
failure with the log path.

Test a verbose Bee failure with Editor status 4 and enough distinct
matches to reproduce the old pipeline failure. Also exercise verbose
success, ordinary non-Bee failure, missing APK, sparse output and the
existing `TMPDIR` cases.

## A5 — Retain late-reply ownership under capacity pressure

Release upload controls immediately on timeout or cancellation. Keep
the original request's reply attributable to its originating link until
the reply arrives or the link retires it. Bound state at request
admission or through an equivalent link-level mechanism that preserves
ownership for every admitted unresolved request. Late Error and Ack
messages for a settled upload must leave the generic HUD, active retry,
status and cache unaffected. Unrelated errors and notices remain visible.

Drive the request path to its capacity boundary with one timed-out
upload followed by at least 1,024 more unanswered attempts. If a limit
blocks some attempts, verify that it takes effect before those requests
are sent. If the link is full, settle a different request to make room
for the retry while the oldest reply is still outstanding. Deliver that
late Error and verify the retry completes only on its own reply.
Also check ordinary completion traffic, late Ack cleanup, cancellation
and link retirement, including a fresh link with its own request state.

## A7 — Use intermediate touchscreen movement for tap decisions

Use the contact's greatest excursion from its start when applying the
existing 10-dp tap limit. Preserve movement evidence between polls,
including when Begin, Move and End arrive in one Input System update.
Apply it before dispatching the world click. Keep the existing tap time,
contact-overlap, cancellation and UI/Build ownership rules.

Queue a contact that moves beyond 10 dp and returns to its start before
lifting in the same update. Check that it emits no world click. Recheck
movement across updates, a quick single tap, sequential contacts,
overlap in both finger orders and a second contact that is cancelled.

## AF8–AF10 — Sign off one repaired candidate

The recorded signed 0.2.0 release was built from `59eadd0`. Record fresh
package and device evidence for the repaired commit.

After A1–A7 are integrated, build the server, run `scripts/check.sh`,
both Unity suites and the Android wrapper tests on the candidate commit,
then build the Linux archive and run `tv-cli smoke` with its extracted
server and CLI. Record commit, counts, skips, warnings, and the Linux
archive's embedded revision and SHA-256. Build the release APK from the
same commit and verify its certificate against the expected fingerprint.
Record the APK digest, app ID and version name/code alongside the
candidate commit. [Signing guide](ANDROID_RELEASE_SIGNING.md)

On the Galaxy A54, install that APK and record Android version, LAN
connection and logcat. Repeat the affected Undo, touch, Fly layout, upload
reset and Mobile SSAO checks. In a scratch LAN world, capture pause,
resume, reconnect exhaustion, Wi-Fi readiness and exactly one automatic
fallback with the same world user ID. Record the expired-window manual
Recent worlds join separately. In a fresh `town`, record the
`touch-test` counter ID and baseline. A two-finger overlap must leave
the count unchanged. One deliberate physical finger tap and one Linux
click must each produce one increment and one script chat line visible
on both clients. [Device checklist](ANDROID_CHECKLIST.md) ·
[Previous device evidence](TODO_ANDROID_REVIEW_FOLLOWUP.md)

Attach dated AF9 and AF10 evidence to AF8 and link it from
`TODO_ANDROID.md`, `TODO_ANDROID_REVIEW_FOLLOWUP.md` and the previous
release-fixes TODO. Rerun affected gates if the candidate changes.
