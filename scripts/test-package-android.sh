#!/usr/bin/env bash
# Tests scripts/package-android.sh with stand-in Unity, apksigner and aapt (no Editor, no SDK, no keystore).
# Everything lives under the repo's git-ignored tmp/ and is removed afterwards; the real dist/ is never touched.
# Usage: scripts/test-package-android.sh
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
pkg="$root/scripts/package-android.sh"
mkdir -p "$root/tmp"
T="$(mktemp -d "$root/tmp/test-package-android.XXXXXX")"
trap 'rm -rf "$T"' EXIT

fails=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; fails=$((fails + 1)); }
check() { # name, command...
  local name="$1"; shift
  if "$@"; then pass "$name"; else fail "$name" "$*"; fi
}

# ---- stand-in tools ----
unity_dir="$T/unity/Editor"; android="$T/android/AndroidPlayer"
mkdir -p "$unity_dir" "$android/SDK/build-tools/34.0.0" "$android/OpenJDK/bin" "$T/rec"
cat >"$unity_dir/Unity" <<'STUB'
#!/usr/bin/env bash
# Stand-in Editor. STUB_ID names the run; STUB_MODE is ok | sparse | fail | bee | none (exit 0, no APK);
# STUB_RELEASE=1 logs the release-keystore line; STUB_BARRIER makes two runs wait for each other.
while [ $# -gt 0 ]; do case "$1" in -logFile) log="$2"; shift;; -projectPath) proj="$2"; shift;; esac; shift; done
id="${STUB_ID:-run}"
verbose() { seq 100000 | sed 's/^/error CS0001: distinct failure number /' >>"$log"; }
echo "$TINYVERSE_BUILD_OUTPUT" >"$STUB_REC/$id.out"
echo "$TMPDIR" >"$STUB_REC/$id.tmpdir"
echo "$proj" >"$STUB_REC/$id.proj"
if [ -n "${STUB_BARRIER:-}" ]; then
  mkdir -p "$STUB_BARRIER"; touch "$STUB_BARRIER/$id"
  for _ in $(seq 100); do [ "$(ls "$STUB_BARRIER" | wc -l)" -ge 2 ] && break; sleep 0.1; done
  [ "$(ls "$STUB_BARRIER" | wc -l)" -ge 2 ] || { echo "no overlap" >"$log"; exit 9; }
fi
if [ -n "${STUB_HANG:-}" ]; then echo $$ >"$STUB_REC/$id.pid"; sleep 30; fi
case "${STUB_MODE:-ok}" in
  fail) echo "Something went wrong" >"$log"; [ -z "${STUB_VERBOSE:-}" ] || verbose; exit 3;;
  bee)  echo "Bee: invalid length for use with domain sockets: /very/long/path" >"$log"
        [ -z "${STUB_VERBOSE:-}" ] || verbose; exit 4;;
  none) echo "[AndroidBuild] done" >"$log"; [ -z "${STUB_VERBOSE:-}" ] || verbose; exit 0;;
  sparse) : >"$log";;
  *) { echo "[AndroidBuild] building"; [ -n "${STUB_RELEASE:-}" ] && echo "[AndroidBuild] signing with the release keystore"; } >"$log";;
esac
[ -z "${STUB_VERBOSE:-}" ] || verbose
printf 'apk-bytes-%s\n' "$id" >"$TINYVERSE_BUILD_OUTPUT"
STUB
cat >"$android/SDK/build-tools/34.0.0/apksigner" <<'STUB'
#!/usr/bin/env bash
# Stand-in apksigner: prints the DN the test chose (STUB_DN), or fails (STUB_VERIFY_FAIL=1).
[ -z "${STUB_VERIFY_FAIL:-}" ] || { echo "DOES NOT VERIFY" >&2; exit 1; }
echo "$3" >"$STUB_REC/${STUB_ID:-run}.verified-path"
sha256sum "$3" | cut -d' ' -f1 >"$STUB_REC/${STUB_ID:-run}.verified-sha"
echo "Signer #1 certificate DN: ${STUB_DN:-CN=Tinyverse Release, O=Tinyverse}"
echo "Signer #1 certificate SHA-256: 00"
STUB
cat >"$android/SDK/build-tools/34.0.0/aapt" <<'STUB'
#!/usr/bin/env bash
# Metadata derived from the APK's own content, so a report that came from another run's file is visible.
echo "package: name='net.tinyverse.app' versionName='0.2.0' content='$(sha256sum "$3" | cut -c1-16)'"
STUB
chmod +x "$unity_dir/Unity" "$android/SDK/build-tools/34.0.0/"{apksigner,aapt}

DEBUG_DN="C=US, O=Android, CN=Android Debug"
export UNITY_EDITOR="$unity_dir/Unity" TINYVERSE_ANDROID_PLAYER_DIR="$android" STUB_REC="$T/rec"
unset TINYVERSE_ANDROID_DEVELOPMENT STUB_BARRIER STUB_HANG STUB_MODE STUB_RELEASE STUB_DN STUB_VERIFY_FAIL

mkproject() { # dir
  mkdir -p "$1/ProjectSettings"
  echo "m_EditorVersion: 6000.0.0f1" >"$1/ProjectSettings/ProjectVersion.txt"
  printf 'PlayerSettings:\n  bundleVersion: 0.2.0\n' >"$1/ProjectSettings/ProjectSettings.asset"
}
newcase() { # name -> sets dist, TMPDIR dir, out file
  case_dir="$T/$1"; dist="$case_dir/dist"; mkdir -p "$dist"
  export TINYVERSE_DIST_DIR="$dist" TMPDIR="$case_dir/tmp"
  rm -f "$T"/rec/*
}
nostaging() { ! compgen -G "$1/.package-android.*" >/dev/null; }
files() { (cd "$1" && ls -A); }

# ---- AF1: concurrent same-version builds from different projects ----
newcase concurrent; mkproject "$case_dir/p1"; mkproject "$case_dir/p2"
export STUB_BARRIER="$case_dir/barrier"
STUB_ID=rel STUB_RELEASE=1 STUB_DN="CN=Tinyverse Release, O=Tinyverse" "$pkg" "$case_dir/p1" >"$case_dir/rel.out" 2>&1 & p1=$!
STUB_ID=dbg STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p2" >"$case_dir/dbg.out" 2>&1 & p2=$!
wait $p1; r1=$?; wait $p2; r2=$?
unset STUB_BARRIER
check "concurrent: both runs succeed" test $r1 -eq 0 -a $r2 -eq 0
check "concurrent: distinct staging paths" test "$(cat "$T/rec/rel.out")" != "$(cat "$T/rec/dbg.out")"
check "concurrent: staging inside dist" grep -q "^$dist/" "$T/rec/rel.out"
check "concurrent: release file present" test -f "$dist/tinyverse-0.2.0-arm64.apk"
check "concurrent: debug file present" test -f "$dist/tinyverse-0.2.0-arm64-debug.apk"
check "concurrent: release bytes are the verified bytes" test "$(sha256sum <"$dist/tinyverse-0.2.0-arm64.apk" | cut -d' ' -f1)" = "$(cat "$T/rec/rel.verified-sha")"
check "concurrent: debug bytes are the verified bytes" test "$(sha256sum <"$dist/tinyverse-0.2.0-arm64-debug.apk" | cut -d' ' -f1)" = "$(cat "$T/rec/dbg.verified-sha")"
check "concurrent: each file holds its own run's build" test "$(cat "$dist/tinyverse-0.2.0-arm64.apk")" = apk-bytes-rel -a "$(cat "$dist/tinyverse-0.2.0-arm64-debug.apk")" = apk-bytes-dbg
check "concurrent: only the two APKs remain" test "$(files "$dist" | wc -l)" -eq 2

# ---- A3: two same-version release builds, distinct bytes and metadata, one shared name ----
newcase samename; mkproject "$case_dir/p1"; mkproject "$case_dir/p2"
export STUB_BARRIER="$case_dir/barrier"
STUB_ID=ra STUB_RELEASE=1 "$pkg" "$case_dir/p1" >"$case_dir/ra.out" 2>&1 & p1=$!
STUB_ID=rb STUB_RELEASE=1 "$pkg" "$case_dir/p2" >"$case_dir/rb.out" 2>&1 & p2=$!
wait $p1; r1=$?; wait $p2; r2=$?
unset STUB_BARRIER
check "same name: both runs succeed" test $r1 -eq 0 -a $r2 -eq 0
check "same name: verified bytes differ" test "$(cat "$T/rec/ra.verified-sha")" != "$(cat "$T/rec/rb.verified-sha")"
for id in ra rb; do
  check "same name: $id reports its own sha256" grep -q "^$(cat "$T/rec/$id.verified-sha")  " "$case_dir/$id.out"
  check "same name: $id reports its own aapt metadata" grep -q "content='$(cut -c1-16 "$T/rec/$id.verified-sha")'" "$case_dir/$id.out"
done
check "same name: neither report holds the other's metadata" test -z "$(grep -h "content=" "$case_dir/ra.out" | grep -F "$(cut -c1-16 "$T/rec/rb.verified-sha")")"
ta="$(sed -n 's/^published .* at //p' "$case_dir/ra.out")"; tb="$(sed -n 's/^published .* at //p' "$case_dir/rb.out")"
last=ra; awk -v a="$ta" -v b="$tb" 'BEGIN { exit !(b > a) }' && last=rb
check "same name: final file is the last publisher's bytes ($last)" test "$(sha256sum <"$dist/tinyverse-0.2.0-arm64.apk" | cut -d' ' -f1)" = "$(cat "$T/rec/$last.verified-sha")"
check "same name: only the release APK remains" test "$(files "$dist")" = tinyverse-0.2.0-arm64.apk

# ---- naming ----
newcase development; mkproject "$case_dir/p"
STUB_ID=dev TINYVERSE_ANDROID_DEVELOPMENT=1 STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1
check "development: named -development" test "$(files "$dist")" = tinyverse-0.2.0-arm64-development.apk
check "development: staging removed" nostaging "$dist"

newcase relguard1; mkproject "$case_dir/p"
STUB_ID=g1 STUB_DN="CN=Tinyverse Release" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "guard: non-debug cert without release log line is rejected" test $rc -ne 0 -a -z "$(files "$dist")"
newcase relguard2; mkproject "$case_dir/p"
STUB_ID=g2 STUB_RELEASE=1 STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "guard: debug cert after release log line is rejected" test $rc -ne 0 -a -z "$(files "$dist")"

# ---- failures leave an earlier release APK untouched ----
for mode in verify build bee none; do
  newcase "keep-$mode"; mkproject "$case_dir/p"
  printf 'confirmed release\n' >"$dist/tinyverse-0.2.0-arm64.apk"; before="$(sha256sum <"$dist/tinyverse-0.2.0-arm64.apk")"
  case $mode in
    verify) STUB_ID=k STUB_VERIFY_FAIL=1 STUB_RELEASE=1 "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?;;
    build)  STUB_ID=k STUB_MODE=fail "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?;;
    bee)    STUB_ID=k STUB_MODE=bee "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?;;
    none)   STUB_ID=k STUB_MODE=none "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?;;
  esac
  check "keep-$mode: script fails" test $rc -ne 0
  check "keep-$mode: earlier release APK byte-identical" test "$(sha256sum <"$dist/tinyverse-0.2.0-arm64.apk")" = "$before"
  check "keep-$mode: nothing else left in dist" test "$(files "$dist")" = tinyverse-0.2.0-arm64.apk
done

# ---- interruption cleans up only this run's staging ----
newcase interrupt; mkproject "$case_dir/p"
mkdir "$dist/.package-android.other"   # another run's staging, must survive
STUB_ID=int STUB_HANG=1 "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1 & ipid=$!
for _ in $(seq 100); do [ -f "$T/rec/int.pid" ] && break; sleep 0.1; done
kill -TERM $ipid; kill "$(cat "$T/rec/int.pid")" 2>/dev/null; wait $ipid; rc=$?
check "interrupt: script ends non-zero" test $rc -ne 0
check "interrupt: own staging removed, other kept" test "$(files "$dist")" = .package-android.other

# ---- AF3: failure reporting with zero summary lines ----
newcase bee; mkproject "$case_dir/p"
STUB_ID=b STUB_MODE=bee "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "bee: exit status is the Editor's" test $rc -eq 4
check "bee: prints the IPC explanation" grep -q "could not create its IPC" "$case_dir/out"
check "bee: suggests a shorter TMPDIR" grep -q "shorter repo-local TMPDIR" "$case_dir/out"
check "bee: prints the log path" grep -qF "$case_dir/p/Logs/android-build.log" "$case_dir/out"

newcase plainfail; mkproject "$case_dir/p"
STUB_ID=f STUB_MODE=fail "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "plain failure: exit status is the Editor's" test $rc -eq 3
check "plain failure: prints the log path" grep -qF "$case_dir/p/Logs/android-build.log" "$case_dir/out"
check "plain failure: no IPC explanation" test -z "$(grep "could not create its IPC" "$case_dir/out")"

newcase sparse; mkproject "$case_dir/p"
STUB_ID=s STUB_MODE=sparse STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "sparse output: build succeeds" test $rc -eq 0
check "sparse output: debug APK published" test "$(files "$dist")" = tinyverse-0.2.0-arm64-debug.apk

# ---- A4: verbose logs (100k distinct matching lines) must not change the result ----
newcase vbee; mkproject "$case_dir/p"
STUB_ID=vb STUB_MODE=bee STUB_VERBOSE=1 "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "verbose bee: exit status is the Editor's" test $rc -eq 4
check "verbose bee: prints the log path" grep -qF "$case_dir/p/Logs/android-build.log" "$case_dir/out"
check "verbose bee: suggests a shorter TMPDIR" grep -q "shorter repo-local TMPDIR" "$case_dir/out"
check "verbose bee: summary is bounded" test "$(wc -l <"$case_dir/out")" -lt 80

newcase vfail; mkproject "$case_dir/p"
STUB_ID=vf STUB_MODE=fail STUB_VERBOSE=1 "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "verbose failure: exit status is the Editor's" test $rc -eq 3
check "verbose failure: prints the log path" grep -qF "$case_dir/p/Logs/android-build.log" "$case_dir/out"
check "verbose failure: no IPC explanation" test -z "$(grep "could not create its IPC" "$case_dir/out")"

newcase vok; mkproject "$case_dir/p"
STUB_ID=vo STUB_VERBOSE=1 STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "verbose success: succeeds" test $rc -eq 0
check "verbose success: APK published" test "$(files "$dist")" = tinyverse-0.2.0-arm64-debug.apk
check "verbose success: summary is bounded" test "$(wc -l <"$case_dir/out")" -lt 80

newcase vnone; mkproject "$case_dir/p"
STUB_ID=vn STUB_MODE=none STUB_VERBOSE=1 "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "verbose, no APK: fails" test $rc -ne 0
check "verbose, no APK: prints the log path" grep -qF "$case_dir/p/Logs/android-build.log" "$case_dir/out"

# ---- TMPDIR handling ----
newcase deftmp; mkproject "$case_dir/p"; unset TMPDIR
STUB_ID=t STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "default TMPDIR: succeeds" test $rc -eq 0
check "default TMPDIR: is the repo's tmp/" test "$(cat "$T/rec/t.tmpdir")" = "$root/tmp"

newcase spacetmp; mkproject "$case_dir/p"; export TMPDIR="$case_dir/tmp dir/with space"
STUB_ID=t STUB_DN="$DEBUG_DN" "$pkg" "$case_dir/p" >"$case_dir/out" 2>&1; rc=$?
check "TMPDIR with a space: succeeds" test $rc -eq 0
check "TMPDIR with a space: passed through intact" test "$(cat "$T/rec/t.tmpdir")" = "$case_dir/tmp dir/with space"

echo
if [ $fails -eq 0 ]; then echo "all tests passed"; else echo "$fails test(s) failed"; exit 1; fi
