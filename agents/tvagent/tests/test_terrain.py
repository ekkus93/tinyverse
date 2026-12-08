"""The terrain asset and the height lookup, especially at and beyond the edges."""

import base64
import struct

import pytest

from tvagent import terrain
from tvagent.terrain import Terrain


def asset(raw: list[int], low: float = 0.0, high: float = 65.535, version: int = 1, n: int | None = None) -> bytes:
    n = n if n is not None else int(round(len(raw) ** 0.5))
    return terrain.MAGIC + struct.pack("<HHff", version, n, low, high) + struct.pack(f"<{len(raw)}H", *raw)


# A 3 by 3 grid over a 4 m square: samples at x, z in {-2, 0, 2}, heights
# (row j is z, column i is x):
#   z=-2: 0 1 2
#   z= 0: 3 4 5
#   z= 2: 6 7 9
GRID = [0, 1, 2, 3, 4, 5, 6, 7, 9]


@pytest.fixture
def t() -> Terrain:
    return Terrain(3, 4.0, [float(h) for h in GRID])


def test_decode_maps_raw_samples_between_low_and_high():
    t = terrain.decode(asset([0, 65535, 32768, 65535], low=-2.0, high=6.0), 10.0)
    assert (t.samples, t.size, t.spacing) == (2, 10.0, 10.0)
    assert t.heights[0] == -2.0 and t.heights[1] == 6.0
    assert t.heights[2] == pytest.approx(-2.0 + 8.0 * 32768 / 65535)


def test_decode_asset_data_reads_base64():
    data = base64.b64encode(asset([0] * 4, low=1.0, high=1.0)).decode()
    t = terrain.decode_asset_data({"name": "hills", "data": data}, 8.0)
    assert t.height_at(0, 0) == 1.0


@pytest.mark.parametrize("data,size", [
    (b"", 4.0),
    (b"XXXX" + bytes(20), 4.0),
    (asset([0] * 4)[:-1], 4.0),                 # truncated
    (asset([0] * 4, version=2), 4.0),
    (asset([0], n=1), 4.0),                     # one sample is not a grid
    (asset([0] * 4, n=514), 4.0),
    (asset([0] * 4, low=2.0, high=1.0), 4.0),
    (asset([0] * 4, low=0.0, high=float("nan")), 4.0),
    (asset([0] * 4), 0.0),
    (asset([0] * 4), -4.0),
])
def test_decode_refuses_what_is_not_a_terrain(data, size):
    with pytest.raises(ValueError):
        terrain.decode(data, size)


def test_samples_are_exact_at_grid_points(t):
    for j, z in enumerate((-2.0, 0.0, 2.0)):
        for i, x in enumerate((-2.0, 0.0, 2.0)):
            assert t.height_at(x, z) == pytest.approx(t.sample(i, j)), (x, z)


@pytest.mark.parametrize("x,z,h", [
    # The four corners, including the far corner whose cell is the last one.
    (-2.0, -2.0, 0.0), (2.0, -2.0, 2.0), (-2.0, 2.0, 6.0), (2.0, 2.0, 9.0),
    # Along each edge the height is linear between the two samples.
    (1.0, -2.0, 1.5),   # near edge z = -2, between 1 and 2
    (-2.0, 1.0, 4.5),   # left edge x = -2, between 3 and 6
    (2.0, 1.0, 7.0),    # far edge x = 2, between 5 and 9
    (1.0, 2.0, 8.0),    # far edge z = 2, between 7 and 9
])
def test_height_on_the_edges(t, x, z, h):
    assert t.height_at(x, z) == pytest.approx(h)


@pytest.mark.parametrize("x,z,inside", [
    (-100.0, -100.0, (-2.0, -2.0)),
    (100.0, 100.0, (2.0, 2.0)),
    (3.0, 1.0, (2.0, 1.0)),
    (1.0, -7.0, (1.0, -2.0)),
    (-2.5, 0.5, (-2.0, 0.5)),
    (2.000001, -2.000001, (2.0, -2.0)),
])
def test_outside_the_square_takes_the_nearest_edge(t, x, z, inside):
    assert t.height_at(x, z) == pytest.approx(t.height_at(*inside))


def test_cells_split_along_the_i_j_to_i1_j1_diagonal():
    # One cell: only (1, 0) is raised. Below the diagonal (fu >= fv) the
    # triangle (0,0)-(1,0)-(1,1) contains the raised corner; above it,
    # the triangle (0,0)-(0,1)-(1,1) does not, so the height there is 0.
    t = Terrain(2, 2.0, [0.0, 4.0, 0.0, 0.0])
    assert t.height_at(0.5, -0.5) == pytest.approx(4.0 * (0.75 - 0.25))   # fu=.75, fv=.25
    assert t.height_at(-0.5, 0.5) == pytest.approx(0.0)                    # fu=.25, fv=.75
    assert t.height_at(0.0, 0.0) == pytest.approx(0.0)                     # on the diagonal


def test_two_by_two_grid_is_the_smallest():
    t = terrain.decode(asset([0, 65535, 65535, 65535], low=0.0, high=1.0), 2.0)
    assert t.height_at(-1, -1) == 0.0
    assert t.height_at(1, 1) == 1.0
    assert t.height_at(5, 5) == 1.0
