#!/usr/bin/env bash
# Builds the gallery world: a white room, public-domain paintings on three walls, sculptures that wear images
# (SPEC 21), and a Pietà as a mesh (SPEC 22) in the middle. Run it once against an empty world.
#
#   tools/gallery/build.sh <ws-url> <owner-token-file>
#
# Environment: TV, the tv-cli binary (default: server/target/debug/tv-cli).
set -u
[ $# -eq 2 ] || { echo "usage: $0 <ws-url> <owner-token-file>" >&2; exit 2; }
url="$1"; tok="$2"
here="$(cd "$(dirname "$0")" && pwd)"
tv="${TV:-$here/../../server/target/debug/tv-cli}"
failed=0
cli() { "$tv" --url "$url" --token-file "$tok" --name Curator "$@" >/dev/null || { echo "FAILED: $*" >&2; failed=1; }; }
c() { cli create "$@"; }

# Assets: every image and every mesh (a GLB file) is named after its file.
for f in "$here"/images/* "$here"/meshes/*.glb; do
  name="$(basename "${f%.*}")"
  cli asset put "$name" "$f"
done

# Frame and canvas for a picture on a wall: side L (x = -12) or R (x = +12), or B (back wall, z = +12).
# Canvas height 2.0 m; width from the picture's own proportions, so no picture is squeezed.
pic() { # name aspect(w/h) x y z side label
  local name=$1 aspect=$2 x=$3 y=$4 z=$5 side=$6 label=$7
  local w; w=$(python3 -c "print(round(2.0*$aspect,3))")
  local fw; fw=$(python3 -c "print(round($w+0.2,3))")
  if [ "$side" = B ]; then
    c --shape box --pos "$x,$y,11.9" --scale "$fw,2.2,0.08" --color '#2a2018' --material glossy --object-name frame
    c --shape box --pos "$x,$y,11.85" --scale "$w,2.0,0.05" --color '#ffffff' --texture "$name" --material matte --object-name "painting-$name" --text "$label"
  else
    local px cx
    if [ "$side" = L ]; then px=-11.9; cx=-11.85; else px=11.9; cx=11.85; fi
    c --shape box --pos "$px,$y,$z" --scale "0.08,2.2,$fw" --color '#2a2018' --material glossy --object-name frame
    c --shape box --pos "$cx,$y,$z" --scale "0.05,2.0,$w" --color '#ffffff' --texture "$name" --material matte --object-name "painting-$name" --text "$label"
  fi
}

# Floor, ceiling, walls with a door gap at the front
c --shape plane --pos 0,0.01,0 --scale 24,1,24 --color '#c8b59c' --material matte --object-name floor
c --shape plane --pos 0,4.5,0 --scale 24,1,24 --color '#fafafa' --material matte --object-name ceiling
c --shape box --pos 0,2.25,12.1 --scale 24,4.5,0.2 --color '#eeeeea' --material matte --object-name wall-back
c --shape box --pos -12.1,2.25,0 --scale 0.2,4.5,24 --color '#eeeeea' --material matte --object-name wall-left
c --shape box --pos 12.1,2.25,0 --scale 0.2,4.5,24 --color '#eeeeea' --material matte --object-name wall-right
c --shape box --pos -7,2.25,-12.1 --scale 10,4.5,0.2 --color '#eeeeea' --material matte --object-name wall-front-left
c --shape box --pos 7,2.25,-12.1 --scale 10,4.5,0.2 --color '#eeeeea' --material matte --object-name wall-front-right
c --shape box --pos 0,3.8,-12.0 --scale 4,0.6,0.1 --color '#1c1c1c' --material glossy --object-name sign --text "The Gallery"
for p in -6,4.4,-6 6,4.4,-6 -6,4.4,6 6,4.4,6; do c --shape box --pos $p --scale 2,0.05,2 --color '#fff8e0' --material emissive --object-name light; done

# Left wall (x = -12)
pic starry 1.293 -11.85 2.2 -8 L "The Starry Night, Van Gogh (1889)"
pic pearl 0.844 -11.85 2.2 0 L "Girl with a Pearl Earring, Vermeer (c. 1665)"
pic jatte 1.501 -11.85 2.2 8 L "A Sunday on La Grande Jatte, Seurat (1884)"
# Right wall (x = +12)
pic wave 1.463 11.85 2.2 -8 R "The Great Wave, Hokusai (c. 1831)"
pic kiss 0.996 11.85 2.2 0 R "The Kiss, Klimt (1907-08)"
pic scream 0.805 11.85 2.2 8 R "The Scream, Munch (1893)"
# Back wall (z = 12)
pic nightwatch 1.231 -7 2.2 0 B "The Night Watch, Rembrandt (1642)"
pic sunflowers 0.763 0 2.2 0 B "Sunflowers, Van Gogh (1888)"
pic sunrise 1.291 7 2.2 0 B "Impression, Sunrise, Monet (1872)"

# Sculptures that wear images: a column, a sphere, and a stack of canvases; and a bronze vessel as a mesh
c --shape box --pos -5,0.5,-5 --scale 1,1,1 --color '#e8e8e8' --material matte --object-name plinth
c --shape cylinder --pos -5,2.1,-5 --scale 0.8,2.2,0.8 --color '#ffffff' --texture starry --material glossy --object-name column --text "Column: The Starry Night"
c --shape box --pos 5,0.5,-5 --scale 1,1,1 --color '#e8e8e8' --material matte --object-name plinth
c --shape sphere --pos 5,1.5,-5 --scale 1.0,1.0,1.0 --color '#ffffff' --texture wave --material glossy --object-name sphere --text "Sphere: The Great Wave"
c --shape box --pos -5,0.5,5 --scale 1,1,1 --color '#e8e8e8' --material matte --object-name plinth
# The vessel is 36 cm tall; it is shown at twice its size.
c --shape box --mesh ting --pos -5,1.36,5 --scale 0.58,0.72,0.58 --color '#ffffff' --material matte --object-name ting --text "Ting food vessel, China, 12th c. BCE (Minneapolis Institute of Art, CC0)"
c --shape box --pos 5,0.5,5 --scale 1,1,1 --color '#e8e8e8' --material matte --object-name plinth
c --shape box --pos 5,1.4,5 --scale 0.8,0.8,0.8 --color '#ffffff' --texture grid --material matte --object-name canvas-grid
c --shape box --pos 5,2.15,5 --scale 0.7,0.7,0.7 --color '#ffffff' --texture circles --material matte --object-name canvas-circles
c --shape box --pos 5,2.8,5 --scale 0.6,0.6,0.6 --color '#ffffff' --texture opart --material matte --object-name canvas-opart --text "Stack: three canvases"

# The Pietà in the middle: a marble plinth and step, a marble backdrop with green pilasters, and the figure.
# The figure is a mesh, turned to face the door. The label carries both credits (see README.md); floating text
# is at most 100 characters.
c --shape cylinder --pos 0,0.22,0 --scale 1.1,0.44,1.1 --color '#ffffff' --texture pieta-plinth --material glossy --object-name pieta-plinth \
  --text "Pietà, Begarelli (c.1525): MSU Broad Art Museum, CC BY 4.0, recoloured. Marble: Sonse, CC BY 2.0"
c --shape cylinder --pos 0,0.48,0 --scale 1.25,0.08,1.25 --color '#ffffff' --texture pieta-plinth --material glossy --object-name pieta-step
c --shape box --pos 0,1.3,0.95 --scale 3.2,2.6,0.08 --color '#ffffff' --texture pieta-backdrop --material matte --object-name pieta-backdrop
for x in -1.75 1.75; do c --shape box --pos $x,1.1,0.9 --scale 0.35,2.2,0.35 --color '#ffffff' --texture pieta-green --material glossy --object-name pieta-pilaster; done
c --shape box --mesh pieta-marble --pos 0,1.52,0 --rot 0,180,0 --scale 1.5,2.0,1.18 --color '#ffffff' --material matte --object-name pieta-figure

# A bench to sit on, facing the Pietà
c --shape box --pos 0,0.25,-4 --scale 4,0.5,0.8 --color '#6b4a2b' --material matte --object-name bench --seat true

if [ $failed -ne 0 ]; then echo "finished with failures" >&2; exit 1; fi
echo "done"
