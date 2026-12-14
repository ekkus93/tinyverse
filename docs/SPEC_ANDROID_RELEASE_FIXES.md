# Tinyverse Android Release Fixes Specification

This specification follows the December 13, 2026 review of `e2373d2`.
Implementation and sign-off are tracked in the [release fixes TODO](TODO_ANDROID_RELEASE_FIXES.md).
The [previous follow-up TODO](TODO_ANDROID_REVIEW_FOLLOWUP.md) records the
confirmed 0.2.0 release from `32204eb` and the later checks on debug builds.

| Task | Review item | Required outcome |
| --- | --- | --- |
| AF1 | R1 | Concurrent Android builds publish the exact APK each invocation verified. |
| AF2 | R2 | A ban during a user's absence invalidates their remembered worn state. |
| AF3 | R3 | Android packaging explains a Bee IPC failure even when the Editor log has no summary lines. |
| AF4 | R4 | A confirmed object edit stays undoable when an older edit of the same object is refused. |
| AF5 | R5 | Agent visit announcements honor the three-second deadline across frame orderings. |
| AF6 | R6 | Unrelated requests cannot evict ownership of a timed-out upload that can still receive a reply. |
| AF7 | R7 | Overlapping fingers cannot become a single world tap. |
| AF8 | E1 | The repaired candidate has a clean integrated gate, verified signature and traceable device evidence. |
| AF9 | E2 | The A54 demonstrates a same-user fallback after timed reconnect exhaustion on that candidate. |
| AF10 | E3 | A physical finger tap on the A54 triggers the scripted counter once on both clients. |

Work within the protocol, Unity assemblies and world contracts in
[SPEC_ANDROID §3](SPEC_ANDROID.md#3-frozen-contracts-and-ownership). Use
scratch worlds and test or stub artifacts for regressions. Run hardware
checks when the host makes the shared Galaxy A54 available.

## AF1 — Isolate Android package staging

Give every invocation of `scripts/package-android.sh` its own staging
directory on the destination filesystem. Keep that invocation's APK and
signing evidence together. Verify the staged file, choose the output name
from the verified signer and build kind, then atomically publish those exact
bytes. Keep cleanup local to the invocation, including after failure or
interruption. Preserve the release, `-debug` and `-development` filenames.

**Acceptance.** Run two concurrent same-version builds from different Unity
project directories with stub Editor and SDK tools. Confirm their staging
paths are distinct, each published file matches the bytes that invocation
verified, and the release and debug outputs are both present. Exercise a
failed build and a failed verification with an existing APK in place.

## AF2 — Clear remembered worn state on a ban

Apply the worn-state rule in [SPEC §19](SPEC.md#19-inventory-and-wearing)
even when the owner bans a recently departed user. Once an authorized ban
takes effect, discard the user's remembered worn entries. A later unban
allows a normal return and retains the inventory and each item's saved fit.
An ordinary quick rejoin still restores eligible items and runs `on_wear`.

**Acceptance.** Wear an adjusted scripted item, leave, ban while absent,
unban, then rejoin inside two minutes. The returned avatar has an empty worn
list, the item and fit remain in inventory, and `on_wear` has no new
invocation. Cover ordinary quick return, kick, and ban of a present avatar.

## AF3 — Report Editor failures without a summary line

Treat the filtered Android build summary as optional output. On failure,
preserve the failing result and print the Editor log path. When the log
contains Bee's Unix-domain socket error, explain the `TMPDIR` issue and how
to retry with a shorter repo-local path. Retain default and explicit
`TMPDIR` handling, including paths with spaces.

**Acceptance.** A stand-in Editor exits unsuccessfully with a Bee socket
error and zero summary matches. The wrapper fails and prints the specific
IPC explanation and log path. Exercise a separate failure without a Bee
message and a successful build with sparse output.

## AF4 — Reconcile Undo with the edit that received the reply

Match each object update's success or refusal to its originating request
and edit or history action. A refusal settles only the corresponding edit.
Retain newer optimistic state and history for that object while their own
replies are outstanding. If a newer edit succeeds, Undo restores the
preceding committed state and Redo restores the accepted edit. Apply the
same ordering to a refusal received after newer state is already displayed.

**Acceptance.** Send two Mesh edits without waiting for the first reply.
Refuse the older edit and accept the newer edit. Undo sends the committed
original value, and Redo sends the newer value. Check the inspector, server
echo and history after each step. Retain the rapid clear-and-Undo regression
and cover refusal of the newest outstanding edit as a separate case.

## AF5 — Use event time for the agent join delay

An agent that leaves before its three-second pending join deadline is
silent. When it leaves at or after the deadline, announce the join exactly
once, then process the leave under the existing 30-second return policy.
The outcome is the same whether a notice tick ran before the leave or the
network event reached the watcher first.

**Acceptance.** Exercise departures just before, exactly at and after
three seconds, with and without an intervening tick. Include a same-user
return inside the leave window and a visit whose leave expires. Keep the
human and 30-second return deadline tests passing.

## AF6 — Preserve ownership of late upload errors

An upload timeout settles the panel and releases its controls immediately.
The original sequence remains attributable to that upload for as long as
its reply can arrive on the link. Ordinary successful settlements cannot
displace that attribution. Bound tracking by the lifetime and capacity of
unresolved requests, and reclaim it when the reply arrives or the link
ends. Keep unrelated errors and unsolicited notices visible.

**Acceptance.** Time out an upload, complete at least 256 unrelated
requests on that link, start a retry, then deliver the old Error. Check
that there is no extra toast, the retry stays busy until its own reply, and
the correct cache changes only after the retry's Ack. Exercise cleanup on
link loss and retain the ordinary refusal, success, late Ack and unrelated
error cases.

## AF7 — Resolve overlapping touch contacts before dispatching taps

Determine whether contacts overlapped before deciding that a quick world
contact was a tap. A second finger landing before the first lifts suppresses
the tap even when all three events arrive in one input update. Preserve the
existing tap time and movement limits, single-finger quick taps, and UI and
build gesture ownership. Use the order of contact events to distinguish an
overlap from separate contacts within the same update.

**Acceptance.** In a simulated touchscreen update, land a first finger,
land a second finger, and lift the first. Assert that the world input emits
no primary click. Exercise both slot orders and retain the single-finger
quick-tap, non-overlapping, drag and cancellation cases. During the A54
walkthrough, check that a two-finger gesture near the counter leaves its
count in place and a deliberate tap advances it once.

## AF8 — Verify and record one integrated signed candidate

Use the exact candidate commit for `scripts/check.sh`, both Unity suites,
the Linux package and its extracted-server `tv-cli smoke`, and the signed
APK build. Record counts, skips and warnings, APK SHA-256, expected signer
fingerprint, app ID, version name/code and the Linux package revision and
hash. Use [the signing guide](ANDROID_RELEASE_SIGNING.md) and verify the
artifact with `apksigner verify --print-certs`. Use the recorded source
commit as the artifact reference. The local `v0.2.0` tag points to the
earlier version-bump commit `3be959a`; the confirmed 0.2.0 APK was built
from `32204eb`.

**Acceptance.** Collect a green gate and provenance for the new signed
candidate. On the A54 repeat the affected Build Undo, touch, Fly layout,
upload reset and Mobile SSAO checks using the recorded APK, and attach AF9
and AF10 evidence. Use the [Android checklist](ANDROID_CHECKLIST.md) to
record the LAN connection, logcat and any affected two-client checks.
Record and link the dated candidate evidence in the Android release TODOs.
Repeat affected checks if the candidate is rebuilt from a revised commit.

## AF9 — Verify timed reconnect fallback on the signed candidate

In a scratch LAN world, interrupt the A54's network long enough to exhaust
its reconnect attempts. Restore the network in time for the automatic
fallback during a qualifying resume. Capture pause, resume, exhaustion,
network restoration and fallback in order. Verify one automatic rejoin
with the same world user ID. Record an expired-window Recent worlds join
as a separate manual result. Use the A54 timings in the [prior record](TODO_ANDROID_REVIEW_FOLLOWUP.md#L149).

## AF10 — Verify a real-finger scripted touch on the signed candidate

Use the named `touch-test` fixture from the [Android checklist](ANDROID_CHECKLIST.md)
in a fresh `town`. Record the count before and after one physical finger tap
on the A54 and one Linux click on the same object. Each action produces one
increment and one script chat line, visible on both clients. Record the APK
SHA-256 and the fixture ID with the result.
