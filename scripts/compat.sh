#!/usr/bin/env bash
# Compatibility tests against earlier builds (SPEC_FOLLOWUP_FINDINGS K10, task V2).
#
# Usage: scripts/compat.sh [--build-only] [--no-unity]
#   --build-only  build (or find cached) old servers and the current server, then stop
#   --no-unity    skip the Unity PlayMode case (the slowest)
#
# Builds tinyverse-server at two pinned earlier revisions, offline, and caches each binary in
# <main checkout>/tmp/compat/<sha>/tinyverse-server (shared by every worktree; delete it to rebuild).
# Only the binary is kept: the source copy and the build directory are deleted after each build.
# Then it runs every case and prints pass/fail per case; it exits non-zero if any case fails.
#
#   old-agents     Python agents (tvagent) join the old servers with objectOrigin requested: the pre-origin
#                  server refuses it, the agent reconnects once without it, and both servers then serve an
#                  ordinary session (join, create, see it, leave; the greeter greets).
#   json-legacy    A JSON client that never sends objectOrigin gets no `origin` anywhere from the current server.
#   old-csharp     A binary client built from the pre-origin generated C# talks to the current server and
#                  decodes every message it receives (scripts/compat/OldClient.cs).
#   unity-old      Unity PlayMode CompatibilityLiveTests against both old servers: the guarded undo is refused,
#                  nothing is deleted and no ObjectDelete is sent; an ordinary session works.
#
# Needs: cargo with the crates already in the local cache (nothing is downloaded), protoc, a Python with
# pytest and websockets ($PYTHON, default python3), and the Unity editor (its bundled .NET SDK compiles the
# old C# client). The cases are opt-in elsewhere: they only run when TV_COMPAT_SERVER (Unity, pytest) is set.
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Temporary files go in the repo's own tmp/ (git-ignored), not the system /tmp.
export TMPDIR="$root/tmp"
mkdir -p "$TMPDIR"

build_only=0
unity_case=1
for a in "$@"; do
  case "$a" in
    --build-only) build_only=1 ;;
    --no-unity) unity_case=0 ;;
    *) sed -n '2,7p' "${BASH_SOURCE[0]}" >&2; exit 2 ;;
  esac
done

# The pinned revisions. Full SHAs: a cached binary is only ever the build of exactly this revision.
#   pre-guard:  746df0b^, the last revision before U1 added ObjectDeleteGuarded (client field 46). Note that
#               5ad1105^ (39968e3) is the merge that brought U1 in, so it already has the guard.
#   pre-origin: f647e74^, the last revision before Hello.object_origin and ObjectInfo.origin existed.
pre_guard=1734a9671d655143db49722328b66749f90d0f19
pre_origin=e61770311bf507a2e896ea529087e375e347113c

# The cache lives in the main checkout's tmp/, so every worktree shares it.
common="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)"
cache="${TV_COMPAT_CACHE:-$(dirname "$common")/tmp/compat}"
mkdir -p "$cache"

say() { printf '%s\n' "$*"; }

# Builds tinyverse-server at revision $1 into $cache/$1/tinyverse-server unless it is there already.
build_old() {
  local sha="$1" bin="$cache/$1/tinyverse-server"
  if [ -x "$bin" ]; then
    say "== server at ${sha:0:7}: cached ($bin)"
    return 0
  fi
  local src="$cache/src-$sha" target="$cache/target-$sha" start=$SECONDS status
  say "== server at ${sha:0:7}: building (offline)"
  find "$src" "$target" -delete 2>/dev/null
  mkdir -p "$src" "$target"
  # The server needs proto/ (tv-proto's build.rs) and scripts/lua (the world template's scripts).
  git -C "$root" archive "$sha" server proto scripts | tar -x -C "$src"
  CARGO_TARGET_DIR="$target" cargo build --offline --locked --manifest-path "$src/server/Cargo.toml" \
    -p tv-server --bin tinyverse-server >"$cache/build-$sha.log" 2>&1
  status=$?
  if [ $status -eq 0 ]; then
    mkdir -p "$cache/$sha"
    cp "$target/debug/tinyverse-server" "$bin.part" && mv "$bin.part" "$bin"
    rm -f "$cache/build-$sha.log"
    say "   built in $((SECONDS - start)) s"
  else
    say "   build failed (exit $status); last lines of the log:"
    tail -20 "$cache/build-$sha.log"
    say "   (if crates are missing from the local cargo cache, this script does not download them)"
  fi
  # Keep only the binary.
  find "$src" "$target" -delete 2>/dev/null
  return $status
}

build_old "$pre_guard" || exit 1
build_old "$pre_origin" || exit 1
old_guard="$cache/$pre_guard/tinyverse-server"
old_origin="$cache/$pre_origin/tinyverse-server"

# The current server, built where cargo normally builds it (or CARGO_TARGET_DIR).
target="${CARGO_TARGET_DIR:-$root/server/target}"
say "== current server: cargo build (offline)"
CARGO_TARGET_DIR="$target" cargo build --offline --manifest-path "$root/server/Cargo.toml" \
  -p tv-server --bin tinyverse-server -q || exit 1
current="$target/debug/tinyverse-server"

[ $build_only -eq 1 ] && { say "built: $old_guard $old_origin $current"; exit 0; }

declare -A result
order=()
record() { order+=("$1"); result[$1]="$2"; }

work="$(mktemp -d "$TMPDIR/compat-run.XXXXXX")"
trap 'find "$work" -delete 2>/dev/null' EXIT

# --- Python cases ---------------------------------------------------------------------------------------------
python="${PYTHON:-python3}"
if ! "$python" -c 'import pytest, websockets' 2>/dev/null; then
  say "$python lacks pytest or websockets: set PYTHON to one that has them"
  record old-agents FAIL; record json-legacy FAIL
else
  for case in old-agents json-legacy; do
    case "$case" in
      old-agents) k="old_server" ;;
      json-legacy) k="current_server" ;;
    esac
    say "== $case"
    start=$SECONDS
    if TV_COMPAT_SERVER="$old_guard:$old_origin" TINYVERSE_SERVER="$current" \
      "$python" -m pytest -q -p no:cacheprovider -rs "$root/agents/greeter/tests/test_compat.py" -k "$k" \
      --basetemp "$work/pytest-$case"; then
      record "$case" "pass ($((SECONDS - start)) s)"
    else
      record "$case" FAIL
    fi
  done
fi

# --- Old generated C# against the current server ----------------------------------------------------------------
say "== old-csharp"
start=$SECONDS
if "$root/scripts/compat/old-client.sh" "$pre_origin" "$current" "$work/old-client"; then
  record old-csharp "pass ($((SECONDS - start)) s)"
else
  record old-csharp FAIL
fi

# --- Unity against the old servers ------------------------------------------------------------------------------
if [ $unity_case -eq 1 ]; then
  say "== unity-old"
  start=$SECONDS
  project="$root/client"
  version="$(sed -n 's/^m_EditorVersion: //p' "$project/ProjectSettings/ProjectVersion.txt")"
  unity="${UNITY_EDITOR:-$HOME/Unity/Hub/Editor/$version/Editor/Unity}"
  xml="$project/Logs/compat-results.xml"
  log="$project/Logs/compat.log"
  mkdir -p "$project/Logs"
  rm -f "$xml"
  TV_COMPAT_SERVER="$old_guard:$old_origin" "$unity" -batchmode -nographics -projectPath "$project" \
    -runTests -testPlatform PlayMode -testFilter 'Tinyverse.Bootstrap.Tests.CompatibilityLiveTests' \
    -testResults "$xml" -logFile "$log"
  status=$?
  totals="$(grep -o '<test-run [^>]*' "$xml" 2>/dev/null | grep -oE '(total|passed|failed|skipped)="[0-9]+"' | tr '\n' ' ')"
  say "   $totals"
  grep -oE '<test-case [^>]*result="Failed"[^>]*' "$xml" 2>/dev/null | grep -oE 'fullname="[^"]*"'
  passed="$(grep -o '<test-run [^>]*' "$xml" 2>/dev/null | grep -oE 'passed="[0-9]+"' | grep -oE '[0-9]+')"
  others="$(grep -o '<test-run [^>]*' "$xml" 2>/dev/null | grep -oE '(failed|skipped)="[0-9]+"' | grep -oE '[0-9]+' | awk '{s+=$1} END {print s+0}')"
  if [ $status -eq 0 ] && [ "${passed:-0}" -gt 0 ] && [ "${others:-1}" -eq 0 ]; then
    record unity-old "pass ($((SECONDS - start)) s, $passed tests)"
  else
    say "   log: $log"
    record unity-old FAIL
  fi
else
  record unity-old "skipped (--no-unity)"
fi

say ""
say "== compatibility results"
failed=0
for c in "${order[@]}"; do
  printf '  %-12s %s\n' "$c" "${result[$c]}"
  [ "${result[$c]}" = FAIL ] && failed=1
done
exit $failed
