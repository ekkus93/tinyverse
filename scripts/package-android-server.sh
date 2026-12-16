#!/usr/bin/env bash
# Builds the Tinyverse Server APK (SPEC_ANDROID_SERVER 8): the Rust library with cargo-ndk, then the Gradle
# app, then aligns, signs and verifies it. Prints what the APK holds and writes
#   dist/tinyverse-server-<version>-arm64.apk         release-signed
#   dist/tinyverse-server-<version>-arm64-debug.apk   debug-signed
# Uses the SDK, NDK and JDK that come with Unity's Android module (as package-android.sh does).
#
# Signing, as the client's: release-signed when ~/.config/tinyverse/android-release.keystore exists and
# TINYVERSE_ANDROID_KEYSTORE_PASS, TINYVERSE_ANDROID_KEY_ALIAS and TINYVERSE_ANDROID_KEY_PASS are set;
# otherwise debug-signed with ~/.android/debug.keystore, and the log says so. The script reads the keystore
# and passwords only from the environment of whoever runs it; the passwords go to apksigner through
# environment variables, never on a command line. A debug build never replaces a release APK, a failed build
# or verification leaves every earlier APK as it was, and the staging directory
# (dist/.package-android-server.XXXXXX) is removed on exit.
#
# Needs: cargo-ndk and the aarch64-linux-android Rust target. Overrides: UNITY_EDITOR (the Unity binary, only to
# locate the module), TINYVERSE_ANDROID_PLAYER_DIR (AndroidPlayer directory holding SDK/, NDK/ and OpenJDK/),
# TINYVERSE_DIST_DIR (default dist/).
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export TMPDIR="${TMPDIR:-$root/tmp}"
mkdir -p "$TMPDIR" || { echo "cannot create TMPDIR=$TMPDIR" >&2; exit 1; }
TMPDIR="$(cd "$TMPDIR" && pwd)"

editor_version="$(sed -n 's/^m_EditorVersion: //p' "$root/client/ProjectSettings/ProjectVersion.txt")"
unity="${UNITY_EDITOR:-$HOME/Unity/Hub/Editor/$editor_version/Editor/Unity}"
android="${TINYVERSE_ANDROID_PLAYER_DIR:-$(dirname "$unity")/Data/PlaybackEngines/AndroidPlayer}"
[ -d "$android/SDK" ] && [ -d "$android/NDK" ] && [ -x "$android/OpenJDK/bin/java" ] \
  || { echo "Unity's Android module (SDK, NDK, OpenJDK) is not installed at $android" >&2; exit 1; }
command -v flock >/dev/null || { echo "flock (util-linux) is required to order publication into dist/" >&2; exit 1; }
command -v cargo-ndk >/dev/null || { echo "cargo-ndk is not installed (cargo install cargo-ndk)" >&2; exit 1; }

app="$root/android-server"
version="$(sed -n 's/^ *versionName = "\(.*\)"$/\1/p' "$app/app/build.gradle.kts")"
[ -n "$version" ] || { echo "no versionName in $app/app/build.gradle.kts" >&2; exit 1; }
dist="${TINYVERSE_DIST_DIR:-$root/dist}"
mkdir -p "$dist"
dist="$(cd "$dist" && pwd)"
base="$dist/tinyverse-server-$version-arm64"
stage="$(mktemp -d "$dist/.package-android-server.XXXXXX")" || { echo "cannot create a staging directory in $dist" >&2; exit 1; }
trap 'rm -rf "$stage"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

export JAVA_HOME="$android/OpenJDK"
export PATH="$JAVA_HOME/bin:$PATH"
tools="$(ls -d "$android"/SDK/build-tools/*/ | sort -V | tail -1)"

echo "== building the native library"
export ANDROID_NDK_HOME="$android/NDK"
(cd "$root/server" && cargo ndk -t arm64-v8a -P 26 build --release -p tv-server-android)
lib="$root/server/target/aarch64-linux-android/release/libtv_server_android.so"
[ -f "$lib" ] || { echo "the native library was not built: $lib" >&2; exit 1; }
jni="$app/app/src/main/jniLibs/arm64-v8a"
mkdir -p "$jni"
strip="$(ls "$android"/NDK/toolchains/llvm/prebuilt/*/bin/llvm-strip | head -1)"
cp "$lib" "$jni/libtv_server_android.so"
"$strip" --strip-unneeded "$jni/libtv_server_android.so"

echo "== building the app ($version)"
echo "sdk.dir=$android/SDK" >"$app/local.properties"
(cd "$app" && ./gradlew --no-daemon -q assembleRelease)
unsigned="$app/app/build/outputs/apk/release/app-release-unsigned.apk"
[ -f "$unsigned" ] || { echo "Gradle did not produce $unsigned" >&2; exit 1; }

echo "== signing"
aligned="$stage/aligned.apk"
building="$stage/tinyverse-server.apk"
"$tools/zipalign" -p -f 4 "$unsigned" "$aligned"
keystore="$HOME/.config/tinyverse/android-release.keystore"
if [ -f "$keystore" ] && [ -n "${TINYVERSE_ANDROID_KEYSTORE_PASS:-}" ] && [ -n "${TINYVERSE_ANDROID_KEY_ALIAS:-}" ] \
   && [ -n "${TINYVERSE_ANDROID_KEY_PASS:-}" ]; then
  echo "signing with the release keystore"
  signing=release
  ksp="$TINYVERSE_ANDROID_KEYSTORE_PASS" kp="$TINYVERSE_ANDROID_KEY_PASS" \
    "$tools/apksigner" sign --ks "$keystore" --ks-key-alias "$TINYVERSE_ANDROID_KEY_ALIAS" \
      --ks-pass env:ksp --key-pass env:kp --out "$building" "$aligned"
else
  echo "no release keystore or passwords in the environment: DEBUG-SIGNING (the APK is named -debug)"
  signing=debug
  debugks="$HOME/.android/debug.keystore"
  [ -f "$debugks" ] || keytool -genkeypair -keystore "$debugks" -storepass android -keypass android \
    -alias androiddebugkey -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Android Debug,O=Android,C=US"
  ksp=android kp=android "$tools/apksigner" sign --ks "$debugks" --ks-key-alias androiddebugkey \
    --ks-pass env:ksp --key-pass env:kp --out "$building" "$aligned"
fi

evidence="$stage/apksigner.txt"
"$tools/apksigner" verify --print-certs "$building" >"$evidence" || { echo "apksigner could not verify the APK" >&2; exit 1; }
certs="$(<"$evidence")"
dn="$(sed -n 's/^Signer #1 certificate DN: //p' <<<"$certs")"
[ -n "$dn" ] || { echo "apksigner printed no signing certificate" >&2; exit 1; }
if [[ "$dn" == *"CN=Android Debug"* ]]; then
  [ "$signing" = debug ] || { echo "meant to be release-signed but the APK carries the debug key; not kept" >&2; exit 1; }
  out="$base-debug.apk"
else
  [ "$signing" = release ] || { echo "the APK's certificate ($dn) is not the debug key but the build did not use the release keystore; not kept" >&2; exit 1; }
  out="$base.apk"
fi
# The listing goes to a file first: `unzip | grep -q` under `pipefail` reports the SIGPIPE
# (141) that grep's early close leaves on unzip, even when the entry is there.
listing="$stage/listing.txt"
unzip -l "$building" >"$listing" || { echo "could not list the APK's entries" >&2; exit 1; }
grep -q 'lib/arm64-v8a/libtv_server_android.so' "$listing" \
  || { echo "the APK does not hold lib/arm64-v8a/libtv_server_android.so" >&2; exit 1; }

verified_sha="$(sha256sum "$building")"; verified_sha="${verified_sha%% *}"
size="$(stat -c %s "$building")"
badging="$("$tools/aapt" dump badging "$building" | grep -E "^package:|^(min|target)SdkVersion|^uses-permission|^native-code|^launchable-activity|^application-label:" || true)"
services="$("$tools/aapt2" dump xmltree --file AndroidManifest.xml "$building" 2>/dev/null \
  | grep -E 'foregroundServiceType|PROPERTY_SPECIAL_USE' || true)"
signer="$(grep -E "^Signer #1 certificate (DN|SHA-256)" <<<"$certs")"

exec {lockfd}<"$dist"
flock "$lockfd"
mv -f "$building" "$out"
published_sha="$(sha256sum "$out")"; published_sha="${published_sha%% *}"
flock -u "$lockfd"
[ "$published_sha" = "$verified_sha" ] || { echo "$out does not hold the verified bytes" >&2; exit 1; }

echo "== what the APK holds"
echo "$badging"
echo "$services"
echo "$signer"
echo "$size bytes: $out"
echo "$verified_sha  $out"
