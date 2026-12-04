#!/usr/bin/env bash
# Creates an empty world for the gallery, with its spawn point in the front aisle (0, 0, -8), facing the
# Pietà, instead of the default origin, where the Pietà stands. Then start a server on it and run build.sh.
#
#   tools/gallery/new-world.sh <world-dir>
#
# Environment: SERVER, the tinyverse-server binary (default: server/target/debug/tinyverse-server).
set -eu
[ $# -eq 1 ] || { echo "usage: $0 <world-dir>" >&2; exit 2; }
dir="$1"
here="$(cd "$(dirname "$0")" && pwd)"
server="${SERVER:-$here/../../server/target/debug/tinyverse-server}"

"$server" init "$dir" --name "The Gallery" --description "Paintings, scanned sculptures and a Pietà"
toml="$dir/world.toml"
grep -q '^spawn_point = ' "$toml" || { echo "no spawn_point line in $toml" >&2; exit 1; }
sed -i 's/^spawn_point = .*/spawn_point = [0.0, 0.0, -8.0]/' "$toml"
echo "spawn point set to (0, 0, -8) in $toml"
