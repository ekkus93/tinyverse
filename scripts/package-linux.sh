#!/usr/bin/env bash
# Builds everything in release mode and packages it as dist/tinyverse-linux-x86_64.tar.gz:
#   tinyverse/                      the Unity player (run ./tinyverse.x86_64)
#     tinyverse_Data/StreamingAssets/server/tinyverse-server   bundled for "Host a world"
#     bin/tinyverse-server, bin/tv-cli, bin/tv-mcp             for headless hosting, tests and agents
#     README.txt
#     REVISION                      the git revision built and whether the tree was clean
# Usage: scripts/package-linux.sh
# Honours CARGO_TARGET_DIR (for example a shared target dir when run from a git worktree).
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
# unity.sh, which builds the player, keeps this TMPDIR and explains an IPC socket failure itself.
dist="$root/dist"
# Where cargo puts the release binaries; the player build is told to bundle the server from there.
target_dir="${CARGO_TARGET_DIR:-$root/server/target}"
case "$target_dir" in /*) ;; *) target_dir="$root/server/$target_dir" ;; esac
release="$target_dir/release"
stage="$dist/stage"
name="tinyverse-linux-x86_64"
pkg="$stage/tinyverse"

# The revision being packaged, read before building so release evidence can name it.
# "modified" means tracked files differ from that commit; untracked files are not counted.
revision="$(git -C "$root" rev-parse HEAD)"
if [ -z "$(git -C "$root" status --porcelain --untracked-files=no)" ]; then
  tree="clean"
else
  tree="modified"
fi
echo "== packaging revision $revision ($tree)"

echo "== building the server (release)"
(cd "$root/server" && CARGO_TARGET_DIR="$target_dir" cargo build --release --workspace --bins)
for b in tinyverse-server tv-cli tv-mcp; do
  [ -x "$release/$b" ] || { echo "missing $release/$b" >&2; exit 1; }
done

echo "== building the player"
rm -rf "$stage"
mkdir -p "$pkg"
TINYVERSE_BUILD_OUTPUT="$pkg/tinyverse.x86_64" TINYVERSE_BUNDLE_SERVER="$release/tinyverse-server" \
  "$root/scripts/unity.sh" build
[ -x "$pkg/tinyverse.x86_64" ] || { echo "the player build failed; see client/Logs/build.log" >&2; exit 1; }
cmp -s "$release/tinyverse-server" "$pkg/tinyverse_Data/StreamingAssets/server/tinyverse-server" \
  || { echo "the bundled server is not the release build" >&2; exit 1; }
rm -rf "$pkg"/*_BackUpThisFolder_ButDontShipItWithYourGame "$pkg"/*_BurstDebugInformation_DoNotShip

mkdir -p "$pkg/bin"
cp "$release/"{tinyverse-server,tv-cli,tv-mcp} "$pkg/bin/"
version="$(sed -n 's/^  bundleVersion: //p' "$root/client/ProjectSettings/ProjectSettings.asset")"
cat >"$pkg/README.txt" <<EOF
Tinyverse ${version} for Linux x86_64
=================================
Built from revision ${revision} (${tree} tree).

A small self-hosted virtual world: host one, invite friends and AI agents,
walk, fly, chat and build together.

Play
  ./tinyverse.x86_64
  Join a world by its address (for example 192.168.1.20 or myhost:7878),
  or choose "Host a world" to run your own: the server is bundled and starts
  in the background; friends on your network join with the address shown.

Controls
  WASD move, Shift run, F fly (Space/Ctrl up and down), right-drag to look,
  wheel to zoom, Enter chat, B build mode, P people, Esc menu.

Command line
  --connect <address> [--name <n>] [--password <pw>]   join at start-up
  --host <world-folder> [--port <p>]                    host a world and join it
  --fresh-profile <dir>                                 keep settings and tokens there

Headless hosting and tools (bin/)
  bin/tinyverse-server init <dir> && bin/tinyverse-server run <dir>
  bin/tv-cli --url ws://host:7878/ws connect           a text client and bot
  bin/tv-mcp                                           MCP bridge for AI agents

Worlds you host live in ~/.config/unity3d/Tinyverse/Tinyverse/worlds/
unless you choose another folder.
EOF

printf 'revision %s\ntree %s\n' "$revision" "$tree" >"$pkg/REVISION"

echo "== packaging"
mkdir -p "$dist"
tar -C "$stage" -czf "$dist/$name.tar.gz" tinyverse
rm -rf "$stage"
ls -l "$dist/$name.tar.gz"
echo "revision $revision ($tree)"
