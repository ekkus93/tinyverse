"""A world's terrain (SPEC 23): its height map, read from the terrain asset,
and the height of the ground anywhere on it, the same as the server's.

The asset is ``TVTR``, a version (u16, 1), samples per side ``n`` (u16), the
lowest and highest height (two f32), then ``n * n`` heights as u16 (0 = the
lowest, 65535 = the highest), row by row along x, rows in order of z, all
little-endian. Sample ``(i, j)`` lies at ``x = -size/2 + i*s``,
``z = -size/2 + j*s``, ``s = size/(n-1)``, over the world's ground square of
side ``size`` (``groundSize``). Each grid cell is two triangles split along
the diagonal from ``(i, j)`` to ``(i+1, j+1)``.
"""

from __future__ import annotations

import base64
import struct
from dataclasses import dataclass

MAGIC = b"TVTR"
HEADER = 16


@dataclass
class Terrain:
    samples: int
    size: float
    heights: list[float]

    @property
    def spacing(self) -> float:
        return self.size / (self.samples - 1)

    def sample(self, i: int, j: int) -> float:
        return self.heights[j * self.samples + i]

    def height_at(self, x: float, z: float) -> float:
        """The surface's height at (x, z); outside the square, the nearest edge's."""
        s = self.spacing
        last = self.samples - 1
        u = min(max((x + self.size / 2) / s, 0.0), float(last))
        v = min(max((z + self.size / 2) / s, 0.0), float(last))
        i = min(int(u), self.samples - 2)
        j = min(int(v), self.samples - 2)
        fu, fv = u - i, v - j
        h00, h11 = self.sample(i, j), self.sample(i + 1, j + 1)
        if fu >= fv:
            h10 = self.sample(i + 1, j)
            return h00 + (h10 - h00) * fu + (h11 - h10) * fv
        h01 = self.sample(i, j + 1)
        return h00 + (h01 - h00) * fv + (h11 - h01) * fu


def decode(data: bytes, size: float) -> Terrain:
    """Reads a terrain asset laid over a ground square of side `size`. Raises ValueError if it is not one."""
    if len(data) < HEADER or data[:4] != MAGIC:
        raise ValueError("not a terrain asset")
    version, n = struct.unpack_from("<HH", data, 4)
    low, high = struct.unpack_from("<ff", data, 8)
    if version != 1:
        raise ValueError(f"terrain format version {version} is not known")
    if not 2 <= n <= 513 or len(data) != HEADER + n * n * 2:
        raise ValueError(f"a terrain of {n} by {n} does not fit {len(data)} bytes")
    if not (high >= low) or not size > 0:
        raise ValueError("the terrain's heights or size are not usable")
    raw = struct.unpack_from(f"<{n * n}H", data, HEADER)
    return Terrain(n, size, [low + (high - low) * r / 65535.0 for r in raw])


def decode_asset_data(body: dict, size: float) -> Terrain:
    """Reads the terrain from an AssetData body in proto3 JSON (its bytes are base64)."""
    return decode(base64.b64decode(body.get("data", "")), size)
