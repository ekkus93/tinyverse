#!/usr/bin/env bash
# Rebuilds pieta-marble.glb from the scan. The scan is not in the repository (57 MB): download "Pieta" by the
# MSU Broad Art Museum from Sketchfab as glTF (see ../README.md) and unzip it.
#
#   tools/gallery/pieta/build-pieta.sh <unzipped-scan-dir> [out.glb]
#
# Needs blender (4.2 or newer), ffmpeg and python3 with numpy. Takes a few minutes.
set -euo pipefail
[ $# -ge 1 ] || { echo "usage: $0 <unzipped-scan-dir> [out.glb]" >&2; exit 2; }
here="$(cd "$(dirname "$0")" && pwd)"
scan="$(cd "$1" && pwd)"
out="${2:-$here/pieta-marble.glb}"
work="$(mktemp -d "${TMPDIR:-$here/../../../tmp}/pieta.XXXXXX")"
trap 'rm -rf "$work"' EXIT

# The texture: 4096 px down to 1024, patches filled, recoloured to marble.
ffmpeg -loglevel error -y -i "$scan/textures/material_0_baseColor.jpeg" -vf scale=1024:1024 -f rawvideo -pix_fmt rgb24 "$work/base.raw"
python3 "$here/texture.py" "$work/base.raw" "$work/marble.raw"
ffmpeg -loglevel error -y -f rawvideo -pix_fmt rgb24 -s 1024x1024 -i "$work/marble.raw" -q:v 4 "$work/marble.jpg"

# The mesh: 1.6 million triangles down to 30,000, closed, with the node transform baked in.
SRC="$scan/scene.gltf" TEX="$work/marble.jpg" OUT="$out" TARGET=30000 \
  "${BLENDER:-blender}" -b --factory-startup --python-exit-code 1 --python "$here/repair.py" | grep -E "^(STATS|BBOX|WROTE)"
size=$(stat -c %s "$out")
[ "$size" -le 1048576 ] || { echo "the mesh is $size bytes, over the 1 MiB limit" >&2; exit 1; }
echo "wrote $out ($size bytes)"
