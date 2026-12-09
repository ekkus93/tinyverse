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

- [ ] **T1 Test the kick, ban and role glue in the session**
  - Owns new Bootstrap PlayMode tests, and fake-peer harness additions if
    they are needed.
  - [ ] Kick and ban: raising the people-list event sends one `Admin` message
    with the right body, user id and reason. A success reply shows the
    toast naming the person, and an error reply shows the refusal without
    it.
  - [ ] Role change: one `SetRole` per change, with the converted role. Check
    each role, the success toast, and the error reply.
  - [ ] Guard cases: a change to the current role sends nothing, and nothing is
    sent after the session ends.
  - [ ] Confirm the tests fail when a subscription is removed or sends the
    wrong body. Run both Unity suites.
  - Done when the glue is covered and EditMode and PlayMode pass.

## T2 — `tv-mcp` argument and refusal paths

- [ ] **T2 Audit and fill the tool error paths**
  - Owns new tests in `server/crates/tv-mcp/tests/` and this checklist's
    audit table.
  - [ ] For each of the 33 tools, list its argument rules and server
    refusals, and mark which ones existing tests already exercise.
  - [ ] Add tests for the real gaps: a violating call per untested rule, and a
    readable tool error per untested refusal.
  - [ ] Record any tool that accepts what it should refuse as a finding. Do
    not change it here.
  - [ ] Run `scripts/check.sh`.
  - Done when the audit table is complete, every gap is covered or recorded
    with a reason, and `check.sh` passes.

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

- [ ] **I1 Verify and record**
  - [ ] Run `scripts/check.sh`, both Unity suites against the built server,
    and the three Python suites.
  - [ ] Record the new counts against the baseline (check 1019, EditMode 890,
    PlayMode 445 with 21 skipped), the new tests by name, and any findings
    from T1 to T3.
  - Done when every suite passes at the recorded revision.
