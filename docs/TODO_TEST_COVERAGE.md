# Tinyverse Test Coverage TODO

Open from the December 9, 2026 coverage survey at `26f3e6f`. Requirements
and the baseline are in [SPEC_TEST_COVERAGE.md](SPEC_TEST_COVERAGE.md).

## Work order

T1 and T2 are independent and can run in parallel: T1 is Unity only, T2 is
Rust only. T3 and T4 wait for the host: T3 needs approval to install
coverage tooling, and T4 needs an environment with the `anthropic` SDK.
Keep them open until then. Tests are only added. A test that exposes a bug
stops and reports it instead of changing production code. Record evidence
before checking off each item.

## T1 — People-list admin glue

- [x] **T1 Test the kick, ban and role glue in the session**
  - Owns new Bootstrap PlayMode tests, and fake-peer harness additions if
    they are needed.
  - [x] Kick and ban: raising the people-list event sends one `Admin` message
    with the right body, user id and reason. A success reply shows the
    toast naming the person, and an error reply shows the refusal without
    it.
  - [x] Role change: one `SetRole` per change, with the converted role. Check
    each role, the success toast, and the error reply.
  - [x] Guard cases: a change to the current role sends nothing, and nothing is
    sent after the session ends.
  - [x] Confirm the tests fail when a subscription is removed or sends the
    wrong body. Run both Unity suites.
  - Done when the glue is covered and EditMode and PlayMode pass.
  - Evidence (2026-12-09, `t1-admin-glue` `ed02f0e`, merged at `f3b6299`): new
    `Bootstrap/Tests/PlayMode/AdminGlueSessionTests.cs` (11 tests, 12 runs) on `FakeSessionHarness`,
    driven through the people list, `PersonActionsMenu` and the confirm dialog as the owner would:
    kick and ban each send one `Admin` with the user id and fixed reason and toast "<name> was
    kicked/banned." only after the `Ack`; a `PermissionDenied` reply shows the refusal and no success
    toast; kick then ban send two distinct messages; role changes (visitor to builder and owner,
    builder to visitor) send one `SetRole` with the converted role and toast "<name> is now <role>.";
    a refused role change shows the refusal; choosing the current role sends nothing; after
    `Dispose` nothing is sent and a late reply adds nothing and throws nothing. Mutation check (kick
    subscription removed, ban reason changed, role hard-coded to builder): 7 of 12 runs failed; the
    refusal tests do not check bodies and the builder case cannot see a builder hard-code. No bug
    found. Re-run on the branch: EditMode 890 passed; PlayMode 478, 457 passed, 0 failed, 21 skipped;
    no compile warnings.

## T2 — `tv-mcp` argument and refusal paths

- [x] **T2 Audit and fill the tool error paths**
  - Owns new tests in `server/crates/tv-mcp/tests/` and this checklist's
    audit table.
  - [x] For each of the 32 tools, list its argument rules and server
    refusals, and mark which ones existing tests already exercise.
  - [x] Add tests for the real gaps: a violating call per untested rule, and a
    readable tool error per untested refusal.
  - [x] Record any tool that accepts what it should refuse as a finding. Do
    not change it here.
  - [x] Run `scripts/check.sh`.
  - Done when the audit table is complete, every gap is covered or recorded
    with a reason, and `check.sh` passes.
  - Evidence (2026-12-09, `t2-mcp-errors` `fab4ee5`, merged at `62be675`): the audit below covers
    all 32 tools (the survey's 33 was a miscount; `TOOLS: [&str; 32]` in `tests/mcp.rs`). Before T2,
    15 of 26 request-making tools had a refusal test and inventory arguments were well covered;
    `tests/errors.rs` adds 8 tests with about 130 violating calls, visitor-role and scripting-off
    checks, 16 untested refusal call sites checked for their exact readable text, script-code
    hints, and wrong-reply-kind cases. No findings: no tool accepts what it should refuse and every
    refusal is readable. Gaps left are limits the server enforces (listed below). No production
    code changed. `scripts/check.sh` (re-run on the branch): 1027 passed, 0 failed, 4 ignored.

  Audit (branch `t2-mcp-errors`). There are 32 tools, not 33: 19 in
  `src/tools/` plus 13 inventory tools. New tests are in
  `server/crates/tv-mcp/tests/errors.rs`. "T" is tested before this task,
  "A" is added here. Shared rules: unknown argument names are refused for
  every tool (T for stop, stand_up, script_help, inventory_*; A for the rest); every
  tool that waits for a reply turns an `Error` into `The world refused to
  <what>: ERROR_CODE_X: message` through one function (`refused`), so the
  refusal column only asks whether the tool's own call site was exercised.

  | Tool | Argument rules | Refusals | New tests |
  |---|---|---|---|
  | look | radius number (A), radius >= 0 (T) | Internal (T); none else | look_move_and_chat_arguments... |
  | move_to | x, z required (z T, x A), x/y number (x T, y A), mode enum (T), wait bool (A), timeout_s number, > 0 (A), <= 120 (T) | wait=true path (T); wait=false path (A) | look_move_and_chat_arguments..., refusals_of_the_remaining_tools... |
  | stop | no arguments (T) | A | refusals_of_the_remaining_tools... |
  | say | text required, non-empty, <= max chars (T), text string (A), channel enum (A) | RateLimited (T) | look_move_and_chat_arguments... |
  | recent_chat | limit 1..300 (0 T; 301, 1.5, string A), since_last bool (A), include_events bool (A) | none: local | look_move_and_chat_arguments... |
  | wait_for_chat | timeout_s > 0 (A), <= 120 (T), number (A) | none: local | look_move_and_chat_arguments... |
  | who | no arguments (A) | none: local | look_move_and_chat_arguments... |
  | world_info | no arguments (A) | none: local | look_move_and_chat_arguments... |
  | list_objects | radius > 0 and number (A), limit 1..500 (A), owner enum (T), owner string (A) | none: local | look_move_and_chat_arguments... |
  | create_object | shape, position required, shape enum, material enum, colour format, scale limits, bounds, name length, text length, solid bool (T); color+colour together, rotation shape, scale 0 / below min / wrong length, string types, locked, seat, water bools, y bound (A); visitor role (T) | LimitExceeded without the text checked (T); readable text for LimitExceeded and PermissionDenied (A) | object_and_script_arguments_gaps..., refusals_of_the_remaining_tools... |
  | edit_object | id required and type, nothing to change, water bool (T); shape, material, colour, scale, bounds, name, text, bool, rotation, position shape, id 0 (A); visitor role (A) | PermissionDenied, NotFound (A) | object_and_script_arguments_gaps..., visitors_cannot_edit..., refusals_of_the_remaining_tools... |
  | delete_object | id required, negative (T); string, 0, 1.5, unknown name (A) | PermissionDenied (T); NotFound (A) | object_and_script_arguments_gaps..., refusals_of_the_remaining_tools... |
  | touch_object | id required (T); string, 0 (A) | too far, no on_touch (T); NotFound (A) | object_and_script_arguments_gaps..., refusals_of_the_remaining_tools... |
  | sit_on | id required (T); negative, string (A) | too far, not a seat, taken (T); NotFound (A) | object_and_script_arguments_gaps..., refusals_of_the_remaining_tools... |
  | stand_up | no arguments (T) | A | refusals_of_the_remaining_tools... |
  | set_script | id and source required, empty source, length, string type (T); id string, id 0, unknown name (A); visitor role, scripting off (A) | Script code with host hint (T) | object_and_script_arguments_gaps..., visitors_cannot_edit..., set_script_says_when_scripting_is_off..., script_refusals_explain... |
  | get_script | id required, string, 0 (A) | PermissionDenied (T); NotFound, Script code hint, wrong reply kind (A) | object_and_script_arguments_gaps..., refusals_of_the_remaining_tools..., script_refusals_explain..., an_answer_of_the_wrong_kind... |
  | remove_script | id required, string, negative (A) | PermissionDenied, Script code hint, wrong reply kind (A) | same as get_script |
  | script_help | no arguments (T) | none: no world | object_and_script_arguments_gaps... (id) |
  | inventory_list | no arguments (T) | Internal, wrong reply kind (A) | refusals_of_the_remaining_tools..., an_answer_of_the_wrong_kind... |
  | inventory_take | id required, negative, string, unknown name (T); 0, 1.5 (A) | PermissionDenied, InvalidArgument, LimitExceeded (T) | inventory_member_name_and_id_gaps... |
  | inventory_place | item_id, position required, 0, bad vector, z bound (T); y bound (A); visitor role (T) | NotFound (T) | inventory_member_name_and_id_gaps... |
  | inventory_rename | item_id and name required, empty name (T); name type, item_id string and 0, unknown name (A) | PermissionDenied (A) | inventory_member_name_and_id_gaps..., refusals_of_the_remaining_tools... |
  | inventory_delete | item_id required (T); string, 0, unknown name (A) | NotFound (T) | inventory_member_name_and_id_gaps... |
  | inventory_give | item_id, avatar_id required, 0, string item_id, unknown name (T); string and negative avatar_id (A) | PermissionDenied, NotFound, InvalidArgument (T) | inventory_member_name_and_id_gaps... |
  | inventory_set_flags | all three required, types, negative id (T) | PermissionDenied (T) | none needed |
  | inventory_wear | item_id, point required, point enum and type, id 0, unknown name (T) | InvalidArgument (T) | none needed |
  | inventory_take_off | item_id required, negative, unknown name (T) | NotFound (T) | none needed |
  | inventory_fit | all four required, vector shape, unknown field, scale NaN (T); item_id 0, position string (A) | InvalidArgument (T) | inventory_member_name_and_id_gaps... |
  | inventory_script_get | item_id required, 0 (T); member -1, string, 1.5, unknown name (A) | PermissionDenied, wrong reply kind (A) | inventory_member_name_and_id_gaps..., refusals_of_the_remaining_tools..., an_answer_of_the_wrong_kind... |
  | inventory_script_set | item_id, source required, source type (T); member -1 and string, unknown name (A) | PermissionDenied (T); wrong reply kind (A) | inventory_member_name_and_id_gaps..., an_answer_of_the_wrong_kind... |
  | inventory_run_while_worn_set | item_id, run_while_worn required, type (T); item_id string, string value (A) | LimitExceeded (A) | inventory_member_name_and_id_gaps..., refusals_of_the_remaining_tools... |

  Gaps left, with reasons (all decided by the server, so a client check would
  duplicate its limits; the refusal is readable and tested):
  - `look` radius above `max_observe_radius` is accepted; the server caps it
    (AGENT_API). `inventory_fit` position range (-1..1) and scale limits, and
    `inventory_rename` name length, `inventory_script_set` source length: the
    tool sends them and the server refuses (fit and script refusals T).
  - `create_object` and `edit_object` check name length client-side but
    `inventory_rename` does not; not wrong by any documentation.
  - A wrong-kind reply is only exercised where the tool inspects the body
    (look, get_script, remove_script, inventory_list, inventory_script_get/set).
  - Timeouts and lost connections while waiting are tested for say, create,
    move_to and wait_for_chat only; they share `confirm` and `request`.

## T3 — Rust line coverage (needs approval)

- [x] **T3 Measure per-file line coverage**
  - [x] Get the host's approval to install the rustup `llvm-tools` component
    and `cargo-llvm-cov`, at versions matching rustc's LLVM 23. Otherwise
    record T3 as declined.
  - [x] Run `cargo llvm-cov --workspace` with a private `CARGO_TARGET_DIR`
    under `tmp/`. Record per-crate coverage, per-file coverage for files of
    150 or more lines, and the 10 least-covered production files with what
    their uncovered lines do.
  - [x] Add follow-up items here, each scoped separately. Delete the private
    target.

### T3 results (December 12, 2026)

Approved by the host on December 12 ("Do T3"). Revision `45cb0e9`, rustc
1.99.1 (LLVM 23.1.1), rustup `llvm-tools` from that toolchain,
`cargo-llvm-cov` 0.9.4 (`cargo install --locked`). `cargo llvm-cov
--workspace --no-report` with `CARGO_TARGET_DIR=tmp/cov-target`: every test
passed. Lines are llvm-cov's executable lines; "production" leaves out
`tests/`, `tests.rs` and `*_tests.rs` files. All files: lines 93.41%,
regions 92.57%, functions 93.05%.

| Crate | Production lines | Covered | Missed |
|---|---:|---:|---:|
| tv-cli | 3,964 | 84.2% | 627 |
| tv-mcp | 3,658 | 92.0% | 292 |
| tv-proto | 29 | 89.7% | 3 |
| tv-script | 2,313 | 96.5% | 80 |
| tv-server | 6,256 | 94.1% | 369 |
| tv-store | 816 | 92.9% | 58 |
| tv-tls | 304 | 90.1% | 30 |
| tv-world | 5,119 | 99.6% | 20 |
| all | 22,459 | 93.4% | 1,479 |

Production files of 150 lines or more (58), lowest first:

| Covered | Lines | File |
|---:|---:|---|
| 74.8% | 412 | tv-cli/src/format.rs |
| 76.8% | 396 | tv-cli/src/smoke/objects.rs |
| 78.1% | 292 | tv-cli/src/smoke/scripts.rs |
| 79.5% | 375 | tv-mcp/src/model.rs |
| 80.3% | 381 | tv-cli/src/client.rs |
| 83.3% | 180 | tv-server/src/ratelimit.rs |
| 83.7% | 196 | tv-cli/src/bots.rs |
| 84.7% | 327 | tv-cli/src/smoke/avatars.rs |
| 85.3% | 163 | tv-cli/src/cli/session.rs |
| 86.4% | 447 | tv-mcp/src/world.rs |
| 86.7% | 180 | tv-cli/src/smoke/session.rs |
| 87.4% | 206 | tv-store/src/codec.rs |
| 87.5% | 367 | tv-cli/src/smoke/mod.rs |
| 88.1% | 226 | tv-mcp/src/rpc.rs |
| 90.1% | 304 | tv-tls/src/lib.rs |
| 90.3% | 207 | tv-mcp/src/tools/info.rs |
| 91.3% | 481 | tv-server/src/session.rs |
| 91.5% | 472 | tv-server/src/scripts.rs |
| 92.2% | 638 | tv-server/src/glb.rs |
| 92.2% | 600 | tv-server/src/hub.rs |
| 92.3% | 246 | tv-mcp/src/format.rs |
| 92.7% | 150 | tv-server/src/hub/transitions.rs |
| 93.3% | 509 | tv-server/src/cli.rs |
| 93.8% | 288 | tv-server/src/tls.rs |
| 94.1% | 289 | tv-server/src/convert/inbound.rs |
| 94.3% | 210 | tv-mcp/src/tools/objects.rs |
| 94.5% | 581 | tv-store/src/lib.rs |
| 94.8% | 267 | tv-server/src/assets.rs |
| 94.8% | 194 | tv-server/src/hub/assets.rs |
| 95.3% | 150 | tv-mcp/src/tools/moving.rs |
| 95.7% | 253 | tv-server/src/terrain.rs |
| 95.7% | 163 | tv-script/src/shared.rs |
| 96.5% | 404 | tv-script/src/script.rs |
| 96.6% | 232 | tv-server/src/template.rs |
| 96.6% | 177 | tv-server/src/hub/fanout.rs |
| 97.1% | 242 | tv-world/src/terrain.rs |
| 97.5% | 678 | tv-script/src/natives.rs |
| 97.6% | 594 | tv-mcp/src/tools/inventory.rs |
| 98.0% | 248 | tv-cli/src/motion.rs |
| 98.1% | 210 | tv-cli/src/repl.rs |
| 98.3% | 177 | tv-server/src/lib.rs |
| 98.6% | 573 | tv-script/src/pattern.rs |
| 98.7% | 450 | tv-mcp/src/tools.rs |
| 98.7% | 384 | tv-server/src/config.rs |
| 98.9% | 190 | tv-mcp/src/tools/scripts.rs |
| 99.1% | 422 | tv-world/src/world/scripting.rs |
| 99.1% | 346 | tv-server/src/convert/outbound.rs |
| 99.2% | 248 | tv-world/src/world/observe.rs |
| 99.4% | 315 | tv-world/src/world/objects.rs |
| 99.6% | 229 | tv-cli/src/parse.rs |
| 99.7% | 601 | tv-world/src/world/collision.rs |
| 99.7% | 341 | tv-world/src/world/movement.rs |
| 99.8% | 503 | tv-world/src/world/pathfind.rs |
| 100% | 239 | tv-server/src/persist.rs |
| 100% | 360 | tv-world/src/world.rs |
| 100% | 460 | tv-world/src/world/draft.rs |
| 100% | 586 | tv-world/src/world/inventory.rs |
| 100% | 254 | tv-world/src/world/object_map.rs |

The 10 least-covered production files of 20 lines or more, and what their
uncovered lines do:

- `tv-cli/src/cli/asset.rs`, 0% of 42: the whole `tv-cli asset put` and
  `asset get` command (read a file, send AssetPut, write AssetData). No test
  runs it. See T5.
- `tv-cli/src/format.rs`, 74.8% of 412: `Roster::apply` for avatar updates,
  corrections, states and object messages, and `describe` lines for
  observations, inventory, worn items, scripts and asset data, which
  `connect` and `watch` print. See T6.
- `tv-mcp/src/main.rs`, 75.4% of 65: startup failures (an empty or
  unreadable token file, a bad `--url`, the runtime not starting), each
  printing one line and exiting.
- `tv-cli/src/main.rs`, 76.2% of 21: the process entry turning a failure
  into an exit status; tests call the library, not the binary's `main`.
- `tv-cli/src/smoke/objects.rs`, 76.8% of 396: the branches that report a
  failed smoke check (wrong reply, missing event, timeout). They run only
  against a misbehaving server.
- `tv-script/src/errors.rs`, 77.6% of 98: wording for errors that do not
  come from Lua code (out of memory, a syntax error reaching the run path,
  mlua's internal errors, "internal error in the script engine").
- `tv-cli/src/smoke/scripts.rs`, 78.1% of 292: as `smoke/objects.rs`, the
  failure reports of the script checks.
- `tv-cli/src/tls.rs`, 79.3% of 82: `describe`'s wording for TLS failures
  other than the tested ones (other certificate errors, an untrusted
  certificate when a CA file was given).
- `tv-mcp/src/model.rs`, 79.5% of 375: the world model's handling of
  AvatarJoined, AvatarLeft, AvatarStates, AvatarCorrection and
  AvatarUpdated, which `look` and `who` report from. See T7.
- `tv-cli/src/client.rs`, 80.3% of 381: `body_name` and `error_code_name`
  for message kinds that no test gets unexpectedly (they name the wrong
  reply in diagnostics), and timeout and closed-connection branches of
  request helpers.

Not worth follow-ups: smoke's failure reports, startup errors that print
and exit, and the engine-bug wording in `errors.rs` and `client.rs`. The
private target (8.4 GB) and the reports were deleted.

  - Done when a dated coverage table with the revision and tool versions is
    recorded, or T3 is declined.

## T5 — `tv-cli asset` (from T3)

- [x] **T5 Test `tv-cli asset put` and `asset get` end to end**
  - [x] Against a real server in a temporary world: put a small PNG, get it
    back to another path, and compare the bytes; get an unknown name and
    check the error and exit status.
  - Done when `tv-cli/src/cli/asset.rs` is covered and `check.sh` passes.
  - Done December 12, 2026: `the_asset_commands_work_against_the_real_server`
    in `tv-cli/tests/real_server.rs` puts a PNG header and gets the same
    bytes back, and checks an unknown name, an unreadable file and a
    non-image fail with exit 1. `asset.rs` lines 0% to 71.4%; left uncovered
    are a reply of the wrong kind and a failed write.

## T6 — `tv-cli` message lines (from T3)

- [x] **T6 Unit-test `format::describe` and `Roster::apply` for every body**
  - [x] One test per server message body not yet covered (observation,
    inventory list, updated and removed, avatar worn, script info with and
    without `reply_to`, inventory script, asset data, avatar updated,
    correction and states), checking the printed line and the roster.
  - Done when every `SBody` arm in `format.rs` is covered.
  - Done December 12, 2026: four tests in `format.rs`; every `describe` arm
    and every `Roster::apply` arm is covered (`format.rs` lines 74.8% to
    97.3%, the file's tests included; left are `Roster::from_client`, an
    unknown move mode, and the chat history lines). They found a bug, fixed
    here: an inventory item with no script printed `[reply to N]` twice.

## T7 — `tv-mcp` world model (from T3)

- [x] **T7 Unit-test the world model's avatar events**
  - [x] Feed `model.rs` AvatarJoined, AvatarLeft, AvatarStates,
    AvatarCorrection and AvatarUpdated, and check what `look` and `who`
    then report (names, positions, the agent's own position after a
    correction, a left avatar gone).
  - Done when those arms of `model.rs` are covered and `check.sh` passes.
  - Done December 12, 2026: three tests in `model.rs` cover AvatarJoined,
    AvatarLeft, AvatarStates, AvatarCorrection and AvatarUpdated (own and
    others'), object deletions, kicks, pushed script failures and server
    errors (`model.rs` lines 79.5% to 87.0%). Measured with
    `cargo llvm-cov -p tv-cli -p tv-mcp`; the real-server tests need
    `tinyverse-server` in `llvm-cov-target/debug/`, or they skip.

## T4 — Offline Claude tool-loop suites

- [x] **T4 Run `test_claude_offline.py` for greeter and scripter**
  - [x] Find an environment with the `anthropic` SDK at each agent's
    `requirements.txt` version, or install it here with the host's
    approval. Do not stub the SDK.
  - [x] Run both files with the other agent suites. Record the SDK version,
    the environment and the counts (greeter 5, scripter 12).
  - Done when both files pass with their counts recorded, or T4 is deferred
    with the reason.
  - Done December 13, 2026, at master `685a84a`. Nothing on the machine had
    the SDK at `>=2.14,<3` (only 0.117.0 in caches), so with the host's
    approval a throwaway venv in `tmp/` got both agents' `requirements.txt`
    and `pytest` from PyPI with `uv`, then was deleted: Python 3.12.14,
    `anthropic` 2.20.0, `websockets` 17.4, `pytest` 9.2.0. The real SDK
    sends every request; the httpx mock transport answers (no network, no
    key).
    - `greeter/tests/test_claude_offline.py`: 6 passed. One more than the
      expected 5: `test_ollama_needs_a_model_name_and_no_api_key` was added
      after T4 was written.
    - `scripter/tests/test_claude_offline.py`: 12 passed.
    - With the other suites (`TINYVERSE_SERVER` set to the debug server):
      `tvagent` 128 passed; greeter 42 passed, 4 skipped (the opt-in
      `test_compat.py` cases); scripter 110 passed.

## Integration

- [x] **I1 Verify and record**
  - [x] Run `scripts/check.sh`, both Unity suites against the built server,
    and the three Python suites.
  - [x] Record the new counts against the baseline (check 1019, EditMode 890,
    PlayMode 445 with 21 skipped), the new tests by name, and any findings
    from T1 to T3.
  - Done when every suite passes at the recorded revision.
  - Evidence (2026-12-09, master `5e90c48`, clean tree; T1 and T2 merged, T3 and T4 open):
    `scripts/check.sh` 1027 passed, 0 failed, 4 ignored (baseline 1019, plus T2's 8 in
    `tv-mcp/tests/errors.rs`); debug server built. EditMode 890 passed, 0 failed; PlayMode 478, 457
    passed, 0 failed, 21 skipped (baseline 445, plus T1's 12 `AdminGlueSessionTests` runs); no
    compiler warnings. Python (offline venv, `TINYVERSE_SERVER` set): `tvagent` 128 passed; greeter
    36 passed, 4 skipped; scripter 98 passed; the `test_claude_offline.py` files wait for T4.
    Findings from T1 and T2: none. Rerun this check after T3 or T4 if they add tests.
