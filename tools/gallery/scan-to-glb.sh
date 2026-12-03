#!/usr/bin/env bash
# Turns a downloaded 3D scan (an unzipped Sketchfab glTF: scene.gltf, scene.bin, textures/) into one GLB within
# the 1 MiB mesh limit (SPEC 22): the texture goes down to 1024 px, and the mesh is welded, closed, decimated,
# and gets its node transforms baked in. A scan with several materials gets one texture, its base colour images
# side by side; an animation is dropped, keeping the pose of its first frame.
#
#   tools/gallery/scan-to-glb.sh <unzipped-scan-dir> <out.glb>
#
# Environment:
#   TARGET   triangle budget to start from (default 30000); lowered by itself until the file fits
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

# The base colour images, one per material that has one, in material order and without repeats. They go side by
# side into one 1024 px texture; repair.py moves each part's texture coordinates into its own column.
mapfile -t images < <(python3 -I -c '
import json, sys
g = json.load(open(sys.argv[1]))
seen = []
for m in g.get("materials", []):
    t = m.get("pbrMetallicRoughness", {}).get("baseColorTexture")
    if t is None:
        continue
    uri = g["images"][g["textures"][t["index"]]["source"]]["uri"]
    if uri not in seen:
        seen.append(uri)
print("\n".join(seen))' "$scan/scene.gltf")
n=${#images[@]}
[ "$n" -ge 1 ] && [ "$n" -le 4 ] || { echo "the scan has $n base colour images; 1 to 4 are supported" >&2; exit 1; }
inputs=(); filter=""; names=""
for i in "${!images[@]}"; do
  inputs+=(-i "$scan/${images[$i]}")
  filter+="[$i]scale=$((1024 / n)):1024[s$i];"
  names+="${names:+|}$(basename "${images[$i]}")"
done
if [ "$n" -eq 1 ]; then filter+="[s0]null[o]"; else filter+="$(printf '[s%s]' "${!images[@]}")hstack=inputs=${n}[o]"; fi
ffmpeg -loglevel error -y "${inputs[@]}" -filter_complex "$filter" -map "[o]" -f rawvideo -pix_fmt rgb24 "$work/base.raw"
if [ "${MARBLE:-0}" = 1 ]; then
  python3 "$here/marble.py" "$work/base.raw" "$work/marble.raw"
  mv "$work/marble.raw" "$work/base.raw"
fi
ffmpeg -loglevel error -y -f rawvideo -pix_fmt rgb24 -s 1024x1024 -i "$work/base.raw" -q:v 4 "$work/texture.jpg"

# Decimate to the budget; if the file is still over the limit, try again with 15% fewer triangles.
target="${TARGET:-30000}"
while :; do
  SRC="$scan/scene.gltf" TEX="$work/texture.jpg" IMAGES="$names" OUT="$out" TARGET="$target" \
    "${BLENDER:-blender}" -b --factory-startup --python-exit-code 1 --python "$here/repair.py" | grep -E "^(STATS|BBOX|WROTE)"
  size=$(stat -c %s "$out")
  [ "$size" -le 1048576 ] && break
  echo "$size bytes at $target triangles is over the 1 MiB limit; trying fewer"
  target=$((target * 85 / 100))
  [ "$target" -ge 2000 ] || { echo "the scan does not fit the 1 MiB limit" >&2; exit 1; }
done
echo "wrote $out ($size bytes, $target triangles)"
