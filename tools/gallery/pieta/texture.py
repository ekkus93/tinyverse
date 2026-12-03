"""Prepare the scan's texture: fill its unpainted patches, then recolour terracotta to marble.

    python3 texture.py <in.raw> <out.raw>      # 1024x1024 rgb24, see build-pieta.sh

The scan's texture atlas has black and dark-brown patches where nothing was photographed, and parts of the model
map onto them. Pixels darker than DARK are filled from their neighbours, spreading inward. The result is then
turned to a warm white that keeps the carved shading. Needs only numpy.
"""
import sys
import numpy as np

SIDE = 1024
DARK = 85  # mean of r, g, b below which a pixel counts as unpainted

img = np.fromfile(sys.argv[1], dtype=np.uint8).reshape(SIDE, SIDE, 3).astype(np.float32)
valid = img.mean(axis=2) >= DARK
out = img.copy()
for _ in range(SIDE):
    if valid.all():
        break
    acc = np.zeros_like(out)
    cnt = np.zeros((SIDE, SIDE), np.float32)
    for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        src = np.roll(np.roll(out, dy, 0), dx, 1)
        ok = np.roll(np.roll(valid, dy, 0), dx, 1)
        acc += src * ok[..., None]
        cnt += ok
    fill = ~valid & (cnt > 0)
    out[fill] = acc[fill] / cnt[fill][:, None]
    valid |= fill

# Marble: brightness from the scan's shading, lifted so shadows stay pale; a slightly warm tone.
luma = out.mean(axis=2)
lo, hi = np.percentile(luma, 2), np.percentile(luma, 98)
shade = np.clip((luma - lo) / (hi - lo), 0, 1) ** 0.6
v = 125 + 130 * shade
marble = np.stack([v, v * 0.97, v * 0.91], axis=2)
np.clip(marble, 0, 255).astype(np.uint8).tofile(sys.argv[2])
