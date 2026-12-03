#!/usr/bin/env bash
# Turns a downloaded 3D scan (an unzipped Sketchfab glTF: scene.gltf, scene.bin, textures/) into one GLB within
# the 1 MiB mesh limit (SPEC 22): the texture goes down to 1024 px, and the mesh is welded, closed, decimated,
# and gets its node transforms baked in.
#
#   tools/gallery/scan-to-glb.sh <unzipped-scan-dir> <out.glb>
#
# Environment:
#   TARGET   triangle budget (default 30000); lower it if the result is over the limit
#   MARBLE   1 to fill the texture's unpainted patches and recolour it to marble (marble.py)
#   BLENDER  the Blender binary (default: blender on PATH; 4.2 or newer)
# Needs blender, ffmpeg, and python3 with numpy. Takes a few minutes for a large scan.
set -euo pipefail
[ $# -eq 2 ] || { echo "usage: $0 <unzipped-scan-dir> <out.glb>" >&2; exit 2; }
here="$(cd "$(dirname "$0")" && pwd)"
scan="$(cd "$1" && pwd)"
out="$2"
mkdir -p "${TMPDIR:-$here/../../tmp}"
work="$(mktemp -d "${TMPDIR:-$here/../../tmp}/scan.XXXXXX")"
trap 'rm -rf "$work"' EXIT

# The base colour image is the first image the file names.
image="$(python3 -I -c 'import json,sys; g=json.load(open(sys.argv[1])); print(g["images"][0]["uri"])' "$scan/scene.gltf")"
ffmpeg -loglevel error -y -i "$scan/$image" -vf scale=1024:1024 -f rawvideo -pix_fmt rgb24 "$work/base.raw"
if [ "${MARBLE:-0}" = 1 ]; then
  python3 "$here/marble.py" "$work/base.raw" "$work/marble.raw"
  mv "$work/marble.raw" "$work/base.raw"
fi
ffmpeg -loglevel error -y -f rawvideo -pix_fmt rgb24 -s 1024x1024 -i "$work/base.raw" -q:v 4 "$work/texture.jpg"

SRC="$scan/scene.gltf" TEX="$work/texture.jpg" OUT="$out" TARGET="${TARGET:-30000}" \
  "${BLENDER:-blender}" -b --factory-startup --python-exit-code 1 --python "$here/repair.py" | grep -E "^(STATS|BBOX|WROTE)"
size=$(stat -c %s "$out")
[ "$size" -le 1048576 ] || { echo "the mesh is $size bytes, over the 1 MiB limit: lower TARGET" >&2; exit 1; }
echo "wrote $out ($size bytes)"
