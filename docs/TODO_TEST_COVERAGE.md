# Tinyverse Test Coverage TODO

Open from the December 9, 2026 coverage survey at `3a9615a`. Requirements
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
  - Evidence (2026-12-09, `t1-admin-glue` `9dd658c`, merged at `fe1d81d`): new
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
  - Evidence (2026-12-09, `t2-mcp-errors` `20c38e5`, merged at `e926108`): the audit below covers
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

- [ ] **T3 Measure per-file line coverage**
  - [ ] Get the host's approval to install the rustup `llvm-tools` component
    and `cargo-llvm-cov`, at versions matching rustc's LLVM 23. Otherwise
    record T3 as declined.
  - [ ] Run `cargo llvm-cov --workspace` with a private `CARGO_TARGET_DIR`
    under `tmp/`. Record per-crate coverage, per-file coverage for files of
    150 or more lines, and the 10 least-covered production files with what
    their uncovered lines do.
  - [ ] Add follow-up items here, each scoped separately. Delete the private
    target.
  - Done when a dated coverage table with the revision and tool versions is
    recorded, or T3 is declined.

## T4 — Offline Claude tool-loop suites

- [ ] **T4 Run `test_claude_offline.py` for greeter and scripter**
  - [ ] Find an environment with the `anthropic` SDK at each agent's
    `requirements.txt` version, or install it here with the host's
    approval. Do not stub the SDK.
  - [ ] Run both files with the other agent suites. Record the SDK version,
    the environment and the counts (greeter 5, scripter 12).
  - Done when both files pass with their counts recorded, or T4 is deferred
    with the reason.

## Integration

- [x] **I1 Verify and record**
  - [x] Run `scripts/check.sh`, both Unity suites against the built server,
    and the three Python suites.
  - [x] Record the new counts against the baseline (check 1019, EditMode 890,
    PlayMode 445 with 21 skipped), the new tests by name, and any findings
    from T1 to T3.
  - Done when every suite passes at the recorded revision.
  - Evidence (2026-12-09, master `4ad7ff4`, clean tree; T1 and T2 merged, T3 and T4 open):
    `scripts/check.sh` 1027 passed, 0 failed, 4 ignored (baseline 1019, plus T2's 8 in
    `tv-mcp/tests/errors.rs`); debug server built. EditMode 890 passed, 0 failed; PlayMode 478, 457
    passed, 0 failed, 21 skipped (baseline 445, plus T1's 12 `AdminGlueSessionTests` runs); no
    compiler warnings. Python (offline venv, `TINYVERSE_SERVER` set): `tvagent` 128 passed; greeter
    36 passed, 4 skipped; scripter 98 passed; the `test_claude_offline.py` files wait for T4.
    Findings from T1 and T2: none. Rerun this check after T3 or T4 if they add tests.
