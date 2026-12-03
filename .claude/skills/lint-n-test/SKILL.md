---
name: lint-n-test
description: Lint the files and run all tests (Rust, Unity, shell and Python), then report what passed and what failed.
model: haiku
disable-model-invocation: true
---

Lint every file in the repository and run every test suite, then report. Do not fix anything: this skill only
checks. If `$ARGUMENTS` names a part (`rust`, `unity`, `scripts`), run only that part.

Run each step from the repository root, even if an earlier step fails, so the report covers everything. Write
logs and temporary files to the repo's `tmp/` directory (pass `TMPDIR="$PWD/tmp"`), never to `/tmp`.

## 1. Rust and the generated C#

Run `scripts/check.sh`. It runs `cargo fmt --check`, `cargo clippy -D warnings` and `cargo test` for the whole
`server/` workspace, then checks that the generated C# in `client/Assets/Tinyverse/Proto/Generated` is current.
It stops at the first failure: if it does, note which stage failed, then run the remaining stages yourself so
they are reported too:

- `cargo clippy --manifest-path server/Cargo.toml --workspace --all-targets -- -D warnings`
- `cargo test --manifest-path server/Cargo.toml --workspace --no-fail-fast`

For failing tests, report the test names and the first lines of each panic, not the whole log.

## 2. Unity client

Only one Unity editor may have the project open. If `client/Temp/UnityLockfile` exists and a Unity process is
running, say the editor is open and skip this part rather than fighting it.

1. `scripts/unity.sh compile`: report any `error CS` lines.
2. `scripts/unity.sh test`: runs EditMode, then PlayMode. Read the totals from `client/Logs/EditMode-results.xml`
   and `client/Logs/PlayMode-results.xml` (`total`, `passed`, `failed` on the root `test-run` element) and list
   each `test-case` whose `result` is `Failed`, with the first line of its message.

`Tinyverse.Host.Tests.ServerLocatorTests.Development_WalksUpAndPrefersReleaseOverDebug` needs a local release
server build (`server/target/release/tinyverse-server`). If it is the only failure and that binary is missing,
report it as a known, environment-only failure.

If the editor rewrote files outside the module folders (it often touches
`client/Assets/Settings/UniversalRenderPipelineGlobalSettings.asset`), check them back out with `git checkout`
and say so.

## 3. Shell scripts and Python

- `git ls-files '*.sh' | xargs shellcheck -S warning`: report warnings and errors by file and line.
- `git ls-files '*.py' | xargs ruff check`: report the findings by file and line.

Both linters are installed in `~/.local/bin`. If one is missing, say so and skip it.

## 4. Report

End with a short table, one row per check (fmt, clippy, cargo test, generated C#, Unity compile, EditMode,
PlayMode, shellcheck, ruff), each marked passed, failed (with a count) or skipped (with the reason). Then list
the failures, most important first: a failing test or a compile error before a lint warning. Say plainly if
everything passed.
