#!/usr/bin/env bash
# Runs the 10,000-object frame-time benchmark (docs/BENCHMARK.md) in a development Linux player on the GPU.
#
# Usage: scripts/bench.sh [--runs N] [--variant plain|mixed] [--force] [--no-build] [--out DIR]
#   --runs N     number of runs (default 1); with more than one, the spread of the means is printed
#   --variant V  plain (default): 10,000 plain objects; mixed: 10% carry one of six pictures, 5% a model with an
#                embedded image (docs/BENCHMARK.md)
#   --force      go ahead although other Unity or cargo processes are running, or the 1-minute load average is
#                above BENCH_MAX_LOAD (default 2.0); the result is marked
#   --no-build   reuse the player built by an earlier run (tmp/bench/player)
#   --out DIR    results folder (default tmp/bench/<date>-<git revision>)
# Environment: DISPLAY and XAUTHORITY default to the RDP display :10; GRAPHICS_API_FLAG defaults to -force-vulkan.
#
# Steps: refuse unless the machine is quiet (no other Unity, player or cargo/rustc process; this script's own
# process tree is excluded); build the benchmark player with the editor (unless --no-build); run it N times in
# batch mode, recording the load average before and after each run; refuse a verdict when the graphics device
# is a software renderer (llvmpipe, softpipe, lavapipe, SwiftShader, "Software") or the run's render-count
# check failed; print one summary line per run. Installs nothing; everything is written under tmp/.
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export TMPDIR="$root/tmp"
mkdir -p "$TMPDIR/bench"
runs=1; force=0; build=1; out=""; variant=plain
while [ $# -gt 0 ]; do
  case "$1" in
    --runs) runs="${2:?--runs N}"; shift 2 ;;
    --variant) variant="${2:?--variant plain|mixed}"; shift 2 ;;
    --force) force=1; shift ;;
    --no-build) build=0; shift ;;
    --out) out="${2:?--out DIR}"; shift 2 ;;
    *) sed -n '2,19p' "${BASH_SOURCE[0]}" >&2; exit 2 ;;
  esac
done

case "$variant" in plain|mixed) ;; *) echo "--variant must be plain or mixed" >&2; exit 2 ;; esac
rev="$(git -C "$root" rev-parse --short HEAD 2>/dev/null || echo unknown)"
git -C "$root" diff --quiet HEAD -- client 2>/dev/null || rev="$rev-dirty"
[ -n "$out" ] || out="$root/tmp/bench/$(date +%Y%m%d-%H%M%S)-$rev"
mkdir -p "$out"
out="$(cd "$out" && pwd)"

# Quiet machine: no other Unity editor or player, no cargo or rustc. Our own ancestors are not counted.
own=" $$ "; p=$$
while [ "$p" -gt 1 ]; do p="$(ps -o ppid= -p "$p" 2>/dev/null | tr -d ' ')"; [ -n "$p" ] || break; own="$own$p "; done
busy="$(ps -eo pid=,args= | grep -E '/Unity/Hub/Editor/|/Editor/Unity |tvbench\.x86_64|tinyverse\.x86_64|(^|[ /])cargo( |$)|(^|[ /])rustc( |$)' \
  | grep -v grep | while read -r pid args; do case "$own" in *" $pid "*) ;; *) echo "$pid $args" | cut -c1-150 ;; esac; done)"
quiet="yes (no other Unity or cargo)"
if [ -n "$busy" ]; then
  echo "Other Unity or cargo processes are running:" >&2
  echo "$busy" | sed 's/^/  /' >&2
  [ "$force" = 1 ] || { echo "refusing to measure on a busy machine (use --force to override)" >&2; exit 3; }
  quiet="NO (forced)"
fi

# Other heavy CPU users are not refused (they may be unrelated), but they bias the numbers, so they are printed
# and the run's load.txt records the load average.
hot="$(ps -eo pid=,pcpu=,args= --sort=-pcpu | awk '$2 > 50 {print}' | cut -c1-110 | head -5)"
if [ -n "$hot" ]; then echo "warning: processes using more than half a core right now (results will be biased):" >&2; echo "$hot" | sed 's/^/  /' >&2; fi

# Any other load counts too (a browser or compiler build from another project biases the numbers as much as
# cargo does): refuse when the 1-minute load average is above BENCH_MAX_LOAD (default 2.0).
max_load="${BENCH_MAX_LOAD:-2.0}"
load_now="$(cut -d' ' -f1 /proc/loadavg)"
if awk -v l="$load_now" -v m="$max_load" 'BEGIN { exit !(l > m) }'; then
  echo "The 1-minute load average is $load_now (limit $max_load, set BENCH_MAX_LOAD to change it)." >&2
  [ "$force" = 1 ] || { echo "refusing to measure on a busy machine (use --force to override)" >&2; exit 3; }
  quiet="NO (forced; load $load_now)"
fi

player="$root/tmp/bench/player/tvbench.x86_64"
version="$(sed -n 's/^m_EditorVersion: //p' "$root/client/ProjectSettings/ProjectVersion.txt")"
unity="${UNITY_EDITOR:-$HOME/Unity/Hub/Editor/$version/Editor/Unity}"
[ -x "$unity" ] || { echo "Unity editor $version not found at $unity (set UNITY_EDITOR)" >&2; exit 1; }
if [ "$build" = 1 ] || [ ! -x "$player" ]; then
  echo "building the benchmark player (log: $out/build.log)"
  TINYVERSE_BENCH_PLAYER="$player" "$unity" -batchmode -nographics -projectPath "$root/client" -buildTarget Linux64 \
    -executeMethod Tinyverse.World.BenchmarkEditor.BenchmarkBuild.Build -logFile "$out/build.log" \
    || { grep -E 'error CS|\[BenchmarkBuild\]' "$out/build.log" | head; echo "player build failed" >&2; exit 1; }
fi
[ -x "$player" ] || { echo "no player at $player" >&2; exit 1; }

export DISPLAY="${DISPLAY:-:10}"
export XAUTHORITY="${XAUTHORITY:-$HOME/.Xauthority}"
api="${GRAPHICS_API_FLAG:--force-vulkan}"
status=0
means=()
for k in $(seq 1 "$runs"); do
  dir="$out/run$k"; rm -rf "$dir"; mkdir -p "$dir"
  load_before="$(cut -d' ' -f1-3 /proc/loadavg)"
  TINYVERSE_GIT_REV="$rev" TINYVERSE_BENCH_VARIANT="$variant" "$player" -batchmode $api -logFile "$dir/player.log" -tv-bench "$dir" >/dev/null 2>&1
  code=$?
  load_after="$(cut -d' ' -f1-3 /proc/loadavg)"
  echo "quiet: $quiet; load before: $load_before; load after: $load_after" > "$dir/load.txt"
  if [ ! -f "$dir/results.json" ]; then
    echo "run $k: no results (player exit $code); see $dir/player.log" >&2; status=1; continue
  fi
  line="$(python3 -I - "$dir/results.json" "$k" "$quiet" "$load_before" "$load_after" <<'PY'
import json, re, sys
r = json.load(open(sys.argv[1]))
soft = r["software_renderer"] or re.search(r"llvmpipe|softpipe|swiftshader|software|lavapipe", r["device_name"], re.I)
head = "run %s: " % sys.argv[2]
if soft:
    print("NOVERDICT " + head + "device %r is a software renderer; no verdict" % r["device_name"]); sys.exit(0)
tag = "OK " if r["passed"] else "FAILED "
print(tag + head + "[" + r.get("variant", "plain") + "] mean %.2f median %.2f p95 %.2f p99 %.2f max %.2f ms, %d of %d frames over 16.7 ms, draw calls %.0f, SetPass %.0f, "
      "renders/frame %.3f, %s (%s), %s, git %s, quiet %s, load %s -> %s%s" % (
      r["mean_ms"], r["median_ms"], r["p95_ms"], r["p99_ms"], r["max_ms"], r["frames_over_16_7ms"], r["measured_frames"],
      r["draw_calls"], r["setpass_calls"], r["camera_renders_per_frame"], r["device_name"], r["device_version"].split(" ")[0],
      r["graphics_api"], r["git_revision"], sys.argv[3], sys.argv[4], sys.argv[5], "" if r["passed"] else " [" + r["failure"] + "]"))
PY
)"
  case "$line" in
    NOVERDICT*) echo "${line#NOVERDICT }" >&2; status=1 ;;
    FAILED*) echo "${line#FAILED }" >&2; status=1 ;;
    *) echo "${line#OK }"; means+=("$(python3 -I -c 'import json,sys;print(json.load(open(sys.argv[1]))["mean_ms"])' "$dir/results.json")") ;;
  esac
done
if [ "${#means[@]}" -gt 1 ]; then
  python3 -I - "${means[@]}" <<'PY'
import sys
m = [float(x) for x in sys.argv[1:]]
print("spread of %d means: min %.2f max %.2f (%.1f%% of the lowest)" % (len(m), min(m), max(m), 100 * (max(m) - min(m)) / min(m)))
PY
fi
echo "results: $out"
exit $status
