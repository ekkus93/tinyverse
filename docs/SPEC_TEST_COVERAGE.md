# Tinyverse Test Coverage Specification

Proposed from the December 9, 2026 coverage survey at `3a9615a`. Work is
tracked in [TODO_TEST_COVERAGE.md](TODO_TEST_COVERAGE.md).

| Item | Required outcome |
| --- | --- |
| T1 | The people-list admin glue is tested from UI event to admin message and toast. |
| T2 | Each `tv-mcp` tool's argument and refusal paths are audited, and real gaps get tests. |
| T3 | Rust line coverage is measured per file, if the host approves the tooling. |
| T4 | The offline Claude tool-loop suites run and pass on a machine with the `anthropic` SDK. |

## Baseline

The survey could not measure line coverage. `cargo-llvm-cov` and the
`llvm-tools` component are not installed; the system `llvm-profdata` is
LLVM 19 while rustc uses LLVM 23, so the raw profile formats do not match;
and Unity's Code Coverage package is not installed. It used test density and
reachability instead.

| Area | Code lines | Tests | Tests per 1,000 lines |
| --- | ---: | ---: | ---: |
| `tv-mcp` | 5,107 | 74 | 14.5 |
| `tv-tls` | 368 | 6 | 16.3 |
| `tv-cli` | 5,019 | 87 | 17.3 |
| Unity `Net` | 2,179 | 41 | 18.8 |
| Unity `UI` | 7,681 | 213 | 27.7 |
| `tv-server` | 7,870 | 302 | 38.4 |
| `tv-script` | 3,191 | 130 | 40.7 |
| `tv-world` | 5,033 | 343 | 68.2 |
| `tv-store` | 549 | 72 | 131 |

The low-density areas were checked by hand and are mostly sound:
- **`tv-mcp`:** every one of its 32 tools is called in at least one test, and
  about a dozen tests cover errors.
- **`tv-cli`:** mostly the `smoke` checker and debugging commands.
- **Unity `Net`:** 29 connection tests cover the handshake, timeouts,
  requests, ping, dead-server detection, reconnect and close, and TLS has
  its own tests.
- **The `hub/` submodules:** they have no inline tests but are covered by
  `asset_repairs`, the transition suites and `save_order_tests`.

The baseline suites stay as they are: `scripts/check.sh` 1019 passed, 0
failed, 4 ignored; EditMode 890 passed; PlayMode 445 passed, 21 skipped.
Tests are only added. No production behavior, protocol or frozen contract
changes. A test that exposes a real bug stops and reports it, with the
failing test, instead of fixing production code under this plan.

## T1 — People-list admin glue

`Bootstrap/WorldSession.Hud.cs` subscribes to the people list's
`KickRequested`, `BanRequested` and `RoleChangeRequested` events and sends
an `Admin` message (`Kick` or `Ban` with the fixed reason, or `SetRole`
with the converted role), then shows a toast naming the person and the
outcome. The UI events are tested in `UI/Tests/PlayMode/HudTests.cs`, and
the connection's encoding of `SetRole` in `TinyverseConnectionTests`.
Nothing tests the step between them.

Add a Bootstrap PlayMode test on the existing fake-peer session harness.
For each of kick, ban and each role change, raise the people-list event
for a listed person and assert the following:
- exactly one `Admin` message is sent, with the right body, user id,
  reason or role;
- on the server's success reply, the toast names the person and outcome;
- on an error reply, the existing refusal message is shown and no success
  toast appears.

Include a role change to the person's current role, which the menu ignores,
and make sure the glue sends nothing when the session is gone.

**Acceptance.** The new tests fail if any of the three subscriptions is
removed or sends the wrong body, and both Unity suites pass.

## T2 — `tv-mcp` argument and refusal paths

Existing error tests include the following:
- `protocol_errors_follow_json_rpc`
- `move_to_checks_arguments_and_reports_server_errors`
- `server_errors_become_tool_errors`
- `unreachable_world_gives_errors_then_connects_when_it_appears`
- `refusal_is_explained`
- `sit_on_refusals_come_with_what_to_do`
- the take, give, wear and script refusal tests in `tests/inventory.rs`
- the TLS error tests in `tests/real_server.rs`

Audit every tool in `src/tools/` against two questions:
1. Is each argument rule it enforces (required, type, range, enum) exercised
   by a test that sends a violating call?
2. Is each server refusal it can receive mapped to a readable tool error by a
   test?

Record the audit as a per-tool table in the TODO: the tool, its argument
rules, which are tested, its refusals, and which are tested. Add tests only
for real gaps, grouped by tool module, following the style of the existing
`tests/mcp.rs` and `tests/inventory.rs`. A missing rule (a tool that
accepts a value it should refuse) is a finding to report, not a change to
make here.

**Acceptance.** The audit table is complete for all 32 tools, every gap it
lists is either covered by a new test or recorded with a reason, and
`scripts/check.sh` passes.

## T3 — Measure Rust line coverage (needs approval)

This needs software from the network: the rustup `llvm-tools` component
and `cargo-llvm-cov`, at versions matching rustc's LLVM 23. Install
nothing until the host approves. If approved:
1. Run `cargo llvm-cov --workspace` with a private `CARGO_TARGET_DIR` under
   `tmp/`.
2. Record per-crate and per-file line coverage for files of 150 or more
   lines.
3. List the 10 least-covered production files with what their uncovered
   lines do.

Measurement only: follow-up tests become new items in the TODO, each
scoped and approved separately. Delete the private target afterwards.

**Acceptance.** A dated coverage table with the revision, the tool
versions, and the least-covered list is recorded in the TODO, or T3 is
recorded as declined.

## T4 — Offline Claude tool-loop suites

`agents/greeter/tests/test_claude_offline.py` (5 tests) and
`agents/scripter/tests/test_claude_offline.py` (12 tests) drive the real
`anthropic` SDK against a mocked HTTP layer, with no network or key at test
time. They cannot run here because the SDK is not installed and cannot be
installed offline. Do not stub the SDK: the tests exist to check the real
SDK's request building.

Run both files on a machine or environment that has the SDK versions from
each agent's `requirements.txt`, with the other agent suites, and record
the SDK version, the environment and the counts. If the SDK is installed on
this machine with the host's approval, run them here.

**Acceptance.** Both files run, with their counts recorded, or T4 is
recorded as deferred with the reason.

## Integration

Run `scripts/check.sh`, both Unity suites against the built server, and the
three Python suites. Record the new test counts against the baseline above,
and any findings raised by T1–T3.
