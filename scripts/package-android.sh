#!/usr/bin/env bash
# Builds the Android APK (SPEC_ANDROID 11) and prints what it holds: application id, versionName and
# versionCode, SDK levels, permissions, ABIs, and the signing certificate. Uses the SDK, NDK and JDK that come
# with Unity's Android module.
#
# Output, named by how the APK is actually signed (apksigner reads the certificate after the build):
#   dist/tinyverse-<version>-arm64.apk               release-signed
#   dist/tinyverse-<version>-arm64-debug.apk         debug-signed
#   dist/tinyverse-<version>-arm64-development.apk   development build (always debug-signed)
# Each run builds and verifies inside its own staging directory (dist/.package-android.XXXXXX, on the same
# filesystem as dist/), keeping the APK and the apksigner output together, then renames the verified file to its
# name under a lock on dist/ (the last publisher owns a shared name) and reports the staged bytes' own
# signature, metadata and hash. A debug build never replaces a release APK, a failed build or verification leaves
# every earlier APK as it was, and concurrent runs do not share any scratch path. The staging directory is removed on exit, failure,
# interrupt or termination.
#
# Signing: release-signed when ~/.config/tinyverse/android-release.keystore exists and
# TINYVERSE_ANDROID_KEYSTORE_PASS, TINYVERSE_ANDROID_KEY_ALIAS and TINYVERSE_ANDROID_KEY_PASS are set;
# otherwise debug-signed, and the build log says so. Neither the keystore nor its passwords go in the repo.
#
# TINYVERSE_ANDROID_DEVELOPMENT=1 makes a development build instead: debuggable (so `adb shell run-as
# net.tinyverse.app` can read the app's files), always debug-signed. For checks only, never for release.
#
# Usage: scripts/package-android.sh [project-dir]   (default client/)
# Overrides (for tests with stand-in tools): UNITY_EDITOR (the Unity binary), TINYVERSE_ANDROID_PLAYER_DIR (the
# AndroidPlayer directory holding SDK/ and OpenJDK/; default: beside the editor), TINYVERSE_DIST_DIR (default dist/).
# Only one editor can open a project: run this in its own git worktree if another editor has client/ open.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Temporary files: the caller's TMPDIR if set, otherwise the repo's own tmp/ (git-ignored) rather than
# the small system /tmp. Unity's build system makes an IPC socket about 32 characters below TMPDIR, and a
# socket path holds at most 107 bytes, so a deep checkout needs a shorter TMPDIR, for example a directory
# in the main checkout's tmp/.
export TMPDIR="${TMPDIR:-$root/tmp}"
mkdir -p "$TMPDIR" || { echo "cannot create TMPDIR=$TMPDIR" >&2; exit 1; }
TMPDIR="$(cd "$TMPDIR" && pwd)"
[ "${#TMPDIR}" -le 72 ] || echo "warning: TMPDIR=$TMPDIR is ${#TMPDIR} characters; Unity's IPC socket" \
  "under it will be too long. Set TMPDIR to a shorter directory." >&2
# Explains a failure caused by a TMPDIR too long for Unity's IPC socket, if the log shows one.
ipc_hint() {
  grep -q 'invalid length for use with domain sockets' "$1" 2>/dev/null || return 0
  echo "Unity's build system (Bee) could not create its IPC socket under TMPDIR=$TMPDIR: the path is too long" \
    "for a Unix-domain socket (107 bytes). Retry with a shorter repo-local TMPDIR, for example" \
    "TMPDIR=<short checkout>/tmp/u scripts/package-android.sh" >&2
}
project="$(cd "${1:-$root/client}" && pwd)"
editor_version="$(sed -n 's/^m_EditorVersion: //p' "$project/ProjectSettings/ProjectVersion.txt")"
unity="${UNITY_EDITOR:-$HOME/Unity/Hub/Editor/$editor_version/Editor/Unity}"
android="${TINYVERSE_ANDROID_PLAYER_DIR:-$(dirname "$unity")/Data/PlaybackEngines/AndroidPlayer}"
[ -x "$unity" ] || { echo "Unity editor $editor_version not found at $unity (set UNITY_EDITOR)" >&2; exit 1; }
command -v flock >/dev/null || { echo "flock (util-linux) is required to order publication into dist/" >&2; exit 1; }
[ -d "$android/SDK" ] || { echo "Unity's Android module is not installed at $android" >&2; exit 1; }

version="$(sed -n 's/^  bundleVersion: //p' "$project/ProjectSettings/ProjectSettings.asset")"
dist="${TINYVERSE_DIST_DIR:-$root/dist}"
mkdir -p "$dist" "$project/Logs"
dist="$(cd "$dist" && pwd)"
base="$dist/tinyverse-$version-arm64"
log="$project/Logs/android-build.log"
# This run's own staging directory, next to the destination so the final rename stays on one filesystem.
stage="$(mktemp -d "$dist/.package-android.XXXXXX")" || { echo "cannot create a staging directory in $dist" >&2; exit 1; }
cleanup() { rm -rf "$stage"; }
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
building="$stage/tinyverse.apk"
evidence="$stage/apksigner.txt"

echo "== building the APK ($version), staging in $stage"
status=0
TINYVERSE_BUILD_OUTPUT="$building" "$unity" -batchmode -nographics -projectPath "$project" -buildTarget Android \
  -executeMethod Tinyverse.Editor.AndroidBuild.Build -logFile "$log" || status=$?
# The summary is optional output: a log with no matching line must not end the script before the failure handling.
# sed (reads to the end, so no SIGPIPE) bounds it, and the status of the whole pipeline is ignored: with
# pipefail, `head` closing early would otherwise kill `sort` and end the script before the failure handling.
{ grep -E '\[AndroidBuild\]|error CS|Error building|BuildFailedException' "$log" 2>/dev/null | sort -u \
  | sed -n '1,40p'; } || true
if [ $status -ne 0 ] || [ ! -f "$building" ]; then
  ipc_hint "$log"
  echo "the Android build failed (exit status $status); Editor log: $log" >&2
  exit "$((status != 0 ? status : 1))"
fi

# The name follows the certificate actually in the APK, not what the build meant to do.
tools="$(ls -d "$android"/SDK/build-tools/*/ | sort -V | tail -1)"
JAVA_HOME="$android/OpenJDK" PATH="$android/OpenJDK/bin:$PATH" "$tools/apksigner" verify --print-certs "$building" \
  >"$evidence" || { echo "apksigner could not verify the APK" >&2; exit 1; }
certs="$(<"$evidence")"
verified_sha="$(sha256sum "$building")"; verified_sha="${verified_sha%% *}"
dn="$(sed -n 's/^Signer #1 certificate DN: //p' <<<"$certs")"
[ -n "$dn" ] || { echo "apksigner printed no signing certificate" >&2; exit 1; }
if [ "${TINYVERSE_ANDROID_DEVELOPMENT:-}" = 1 ]; then
  out="$base-development.apk"
elif [[ "$dn" == *"CN=Android Debug"* ]]; then  # apksigner prints "C=US, O=Android, CN=Android Debug"
  out="$base-debug.apk"
  if grep -q '\[AndroidBuild\] signing with the release keystore' "$log"; then
    echo "the build was meant to be release-signed but the APK carries the debug key ($dn); not kept" >&2
    exit 1
  fi
else
  # Two independent checks before a file takes the release name: the certificate is not the debug key, and the
  # build itself says it signed with the release keystore.
  if ! grep -q '\[AndroidBuild\] signing with the release keystore' "$log"; then
    echo "the APK's certificate ($dn) is not the debug key, but the build did not sign with the release keystore;" \
      "not kept" >&2
    exit 1
  fi
  out="$base.apk"
fi
# Everything reported below comes from this invocation's own verified staged bytes, collected before publishing,
# so a concurrent run that replaces the shared name cannot change what this run reports.
badging="$("$tools/aapt" dump badging "$building" | grep -E "^package:|^(min|target)SdkVersion|^uses-permission|^native-code|^launchable-activity|^application-debuggable" || true)"
signer="$(grep -E "^Signer #1 certificate (DN|SHA-256)" <<<"$certs")"
size="$(stat -c %s "$building")"

# Publish exactly the bytes verified above: an atomic rename within dist/'s filesystem. Publications into dist/ are
# ordered by an exclusive lock on the directory (nothing is left behind), so the last successful publisher owns a
# shared name and each run's report stays its own. The lock is held only for the rename and the integrity check.
exec {lockfd}<"$dist"
flock "$lockfd"
mv -f "$building" "$out"
published_sha="$(sha256sum "$out")"; published_sha="${published_sha%% *}"
published_at="$(date +%s.%N)"
flock -u "$lockfd"
[ "$published_sha" = "$verified_sha" ] || { echo "$out does not hold the verified bytes" >&2; exit 1; }

echo "== what the APK holds"
echo "$badging"
echo "$signer"
echo "published $out at $published_at"
echo "$size bytes: $out"
echo "$verified_sha  $out"
