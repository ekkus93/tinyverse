#!/usr/bin/env bash
# Builds the Android APK (SPEC_ANDROID 11) as dist/tinyverse-<version>-arm64.apk, and prints what it holds:
# application id, versionName and versionCode, SDK levels, permissions, ABIs, and whether it is release- or
# debug-signed. Uses the SDK, NDK and JDK that come with Unity's Android module.
#
# Signing: release-signed when ~/.config/tinyverse/android-release.keystore exists and
# TINYVERSE_ANDROID_KEYSTORE_PASS, TINYVERSE_ANDROID_KEY_ALIAS and TINYVERSE_ANDROID_KEY_PASS are set;
# otherwise debug-signed, and the build log says so. Neither the keystore nor its passwords go in the repo.
#
# TINYVERSE_ANDROID_DEVELOPMENT=1 makes a development build instead: debuggable (so `adb shell run-as
# net.tinyverse.app` can read the app's files), always debug-signed. For checks only, never for release.
#
# Usage: scripts/package-android.sh [project-dir]   (default client/)
# Only one editor can open a project: run this in its own git worktree if another editor has client/ open.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export TMPDIR="$root/tmp"
mkdir -p "$TMPDIR"
project="$(cd "${1:-$root/client}" && pwd)"
editor_version="$(sed -n 's/^m_EditorVersion: //p' "$project/ProjectSettings/ProjectVersion.txt")"
unity="${UNITY_EDITOR:-$HOME/Unity/Hub/Editor/$editor_version/Editor/Unity}"
android="$(dirname "$unity")/Data/PlaybackEngines/AndroidPlayer"
[ -x "$unity" ] || { echo "Unity editor $editor_version not found at $unity (set UNITY_EDITOR)" >&2; exit 1; }
[ -d "$android/SDK" ] || { echo "Unity's Android module is not installed at $android" >&2; exit 1; }

version="$(sed -n 's/^  bundleVersion: //p' "$project/ProjectSettings/ProjectSettings.asset")"
dist="$root/dist"
out="$dist/tinyverse-$version-arm64.apk"
mkdir -p "$dist" "$project/Logs"
log="$project/Logs/android-build.log"
rm -f "$out"

echo "== building the APK ($version)"
status=0
TINYVERSE_BUILD_OUTPUT="$out" "$unity" -batchmode -nographics -projectPath "$project" -buildTarget Android \
  -executeMethod Tinyverse.Editor.AndroidBuild.Build -logFile "$log" || status=$?
grep -E '\[AndroidBuild\]|error CS|Error building|BuildFailedException' "$log" | sort -u | head -40
[ $status -eq 0 ] && [ -f "$out" ] || { echo "the Android build failed; see $log" >&2; exit 1; }

aapt="$(ls -d "$android"/SDK/build-tools/*/ | sort -V | tail -1)aapt"
echo "== what the APK holds"
"$aapt" dump badging "$out" | grep -E "^package:|^(min|target)SdkVersion|^uses-permission|^native-code|^launchable-activity|^application-debuggable" || true
ls -l "$out"
sha256sum "$out"
