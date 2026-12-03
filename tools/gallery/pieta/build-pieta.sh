#!/usr/bin/env bash
# Rebuilds pieta-marble.glb from the scan. The scan is not in the repository (57 MB): download "Pieta" by the
# MSU Broad Art Museum from Sketchfab as glTF (see ../README.md) and unzip it.
#
#   tools/gallery/pieta/build-pieta.sh <unzipped-scan-dir>
set -euo pipefail
[ $# -eq 1 ] || { echo "usage: $0 <unzipped-scan-dir>" >&2; exit 2; }
here="$(cd "$(dirname "$0")" && pwd)"
MARBLE=1 "$here/../scan-to-glb.sh" "$1" "$here/../meshes/pieta-marble.glb"
