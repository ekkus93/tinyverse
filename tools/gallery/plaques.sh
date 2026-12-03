#!/usr/bin/env bash
# Renders the museum plaques from plaques.tsv into images/plaque-<name>.png (800 x 560, for a 0.6 x 0.42 m
# plaque). Run it after changing plaques.tsv; the images are committed, so building the gallery does not need it.
# Needs pango-view (pango's tools) and ffmpeg.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "${TMPDIR:-$here/../../tmp}"
work="$(mktemp -d "${TMPDIR:-$here/../../tmp}/plaques.XXXXXX")"
trap 'rm -rf "$work"' EXIT
esc() { sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' <<<"$1"; }
while IFS=$'\t' read -r name title maker date place text credit; do
  case "$name" in ''|'#'*) continue ;; esac
  markup="<span size='34pt' weight='bold'>$(esc "$title")</span>
<span size='22pt'>$(esc "$maker")</span>
<span size='16pt' style='italic'>$(esc "$date")</span>
<span size='16pt' style='italic'>$(esc "$place")</span>
<span size='9pt'> </span>
<span size='19pt'>$(esc "$text")</span>
<span size='9pt'> </span>
<span size='15pt' foreground='#4a443b'>$(esc "$credit")</span>"
  pango-view --no-display --markup --font="DejaVu Serif" --dpi=96 --width=540 --wrap=word \
    --background='#f4efe2' --foreground='#1c1a17' --margin=0 -o "$work/$name.png" -t "$markup" 2>/dev/null
  h=$(ffprobe -v error -select_streams v:0 -show_entries stream=height -of csv=p=0 "$work/$name.png")
  [ "$h" -le 480 ] || echo "plaque $name: the text is $h px tall and will be squeezed; shorten it" >&2
  ffmpeg -nostdin -loglevel error -y -i "$work/$name.png" \
    -vf "scale=720:480:force_original_aspect_ratio=decrease,pad=800:560:40:40:color=0xf4efe2" "$here/images/plaque-$name.png"
done < "$here/plaques.tsv"
echo "done"
