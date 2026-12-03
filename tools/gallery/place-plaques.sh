#!/usr/bin/env bash
# Mounts the museum plaques (images/plaque-<name>.png, already uploaded as assets) beside their works: on the
# wall to the right of each painting, and on a stand to the right of each sculpture, facing the door.
# build.sh runs this; it is separate so that plaques can be added to a gallery that is already built.
#
#   tools/gallery/place-plaques.sh <ws-url> <owner-token-file>
set -u
[ $# -eq 2 ] || { echo "usage: $0 <ws-url> <owner-token-file>" >&2; exit 2; }
url="$1"; tok="$2"
here="$(cd "$(dirname "$0")" && pwd)"
tv="${TV:-$here/../../server/target/debug/tv-cli}"
failed=0
c() { "$tv" --url "$url" --token-file "$tok" --name Curator create "$@" >/dev/null || { echo "FAILED: $*" >&2; failed=1; }; }
calc() { python3 -c "print(round($1, 3))"; }

# A plaque is 0.6 x 0.42 m, its centre 1.45 m up. Beside a painting it sits 0.1 m clear of the frame.
wall() { # name aspect(w/h) side(L|R|B) along(z on a side wall, x on the back wall)
  local name=$1 aspect=$2 side=$3 at=$4
  local d; d=$(calc "$aspect + 0.1 + 0.1 + 0.3")   # half the canvas, the frame's edge, the gap, half the plaque
  case "$side" in
    L) c --shape box --pos "-11.98,1.45,$(calc "$at + $d")" --scale 0.03,0.42,0.6 --color '#ffffff' --texture "plaque-$name" --material matte --object-name "plaque-$name" ;;
    R) c --shape box --pos "11.98,1.45,$(calc "$at - $d")" --scale 0.03,0.42,0.6 --color '#ffffff' --texture "plaque-$name" --material matte --object-name "plaque-$name" ;;
    B) c --shape box --pos "$(calc "$at + $d"),1.45,11.98" --scale 0.6,0.42,0.03 --color '#ffffff' --texture "plaque-$name" --material matte --object-name "plaque-$name" ;;
  esac
}
stand() { # name x z: a post with the plaque on its door side
  local name=$1 x=$2 z=$3
  c --shape box --pos "$x,0.6,$z" --scale 0.05,1.2,0.05 --color '#2a2018' --material glossy --object-name plaque-stand
  c --shape box --pos "$x,1.3,$(calc "$z - 0.04")" --scale 0.6,0.42,0.03 --color '#ffffff' --texture "plaque-$name" --material matte --object-name "plaque-$name"
}

wall starry 1.293 L -8
wall pearl 0.844 L 0
wall jatte 1.501 L 8
wall wave 1.463 R -8
wall kiss 0.996 R 0
wall scream 0.805 R 8
wall nightwatch 1.231 B -7
wall sunflowers 0.763 B 0
wall sunrise 1.291 B 7
stand guanyin -3.85 -5.4
stand baboon 6.0 -5.4
stand ting -4.0 4.6
stand owl 6.0 4.6
stand pieta 1.5 -0.9

if [ $failed -ne 0 ]; then echo "finished with failures" >&2; exit 1; fi
echo "plaques placed"
