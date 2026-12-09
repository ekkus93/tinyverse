#!/usr/bin/env bash
# Wraps the tarball made by scripts/package-linux.sh as one runnable file,
# dist/Tinyverse-<version>-x86_64.AppImage. The AppImage holds the whole package:
# run it to start the player, or give a tool name first to run a bundled tool
# (tinyverse-server, tv-cli or tv-mcp); see scripts/appimage/AppRun.
# Usage: scripts/package-appimage.sh [tarball]   (default dist/tinyverse-linux-x86_64.tar.gz)
#
# Needs appimagetool 1.9.1 and the type-2 runtime 20251108, pinned by sha256 below.
# Download them once into ~/.cache/appimage/ (or point APPIMAGETOOL and
# APPIMAGE_RUNTIME at them):
#   https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage
#     -> ~/.cache/appimage/appimagetool-1.9.1-x86_64.AppImage (chmod +x)
#   https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64
#     -> ~/.cache/appimage/runtime-20251108-x86_64
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export TMPDIR="$root/tmp"
mkdir -p "$TMPDIR"
dist="$root/dist"
tarball="${1:-$dist/tinyverse-linux-x86_64.tar.gz}"

tool="${APPIMAGETOOL:-$HOME/.cache/appimage/appimagetool-1.9.1-x86_64.AppImage}"
runtime="${APPIMAGE_RUNTIME:-$HOME/.cache/appimage/runtime-20251108-x86_64}"
tool_sha=ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0
runtime_sha=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d

[ -f "$tarball" ] || { echo "no package at $tarball; run scripts/package-linux.sh first" >&2; exit 1; }
for f in "$tool" "$runtime"; do
  [ -f "$f" ] || { echo "missing $f; see the download notes at the top of this script" >&2; exit 1; }
done
echo "$tool_sha  $tool" | sha256sum -c --quiet - \
  || { echo "$tool is not appimagetool 1.9.1 (sha256 differs)" >&2; exit 1; }
echo "$runtime_sha  $runtime" | sha256sum -c --quiet - \
  || { echo "$runtime is not runtime 20251108 (sha256 differs)" >&2; exit 1; }

appdir="$(mktemp -d "$TMPDIR/appimage.XXXXXX")/Tinyverse.AppDir"
trap 'rm -rf "$(dirname "$appdir")"' EXIT
mkdir -p "$appdir"
tar -C "$appdir" -xzf "$tarball"
[ -x "$appdir/tinyverse/tinyverse.x86_64" ] || { echo "$tarball has no tinyverse/tinyverse.x86_64" >&2; exit 1; }

version="$(sed -n 's/^Tinyverse \([^ ]*\) for Linux.*/\1/p' "$appdir/tinyverse/README.txt")"
[ -n "$version" ] || { echo "cannot read the version from the package's README.txt" >&2; exit 1; }
cat "$appdir/tinyverse/REVISION"

install -m 755 "$root/scripts/appimage/AppRun" "$appdir/AppRun"
install -m 644 "$root/scripts/appimage/tinyverse.desktop" "$appdir/tinyverse.desktop"
install -m 644 "$root/scripts/appimage/tinyverse.svg" "$appdir/tinyverse.svg"
sed -i "/^Categories=/i X-AppImage-Version=$version" "$appdir/tinyverse.desktop"

out="$dist/Tinyverse-$version-x86_64.AppImage"
rm -f "$out"
# APPIMAGE_EXTRACT_AND_RUN: run appimagetool without FUSE; it unpacks itself under
# TMPDIR, so point that at the scratch folder the trap deletes. --runtime-file: embed
# the pinned runtime instead of downloading the latest one.
TMPDIR="$(dirname "$appdir")" ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 \
  "$tool" --no-appstream --runtime-file "$runtime" "$appdir" "$out"
chmod +x "$out"
ls -l "$out"
sha256sum "$out"
