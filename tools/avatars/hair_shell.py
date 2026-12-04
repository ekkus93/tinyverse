"""Hair as a shell: a few hundred triangles that follow the head, with the full-detail hair cards baked onto them.

Short hair and beards are MakeHuman "cards" (strips with a strand texture), thousands of triangles of them. Cut down
to the hair budget they turn jagged, gappy and patchily lit. A shell keeps the cards' look in a texture instead:

1. The shell is a copy of the body's own skin where the cards lie over it (head and neck, not the ears or lips),
   pushed out along its normals to the outside of the hair. It fits the head exactly, its normals are the body's
   (smooth), and its bone weights are the body's.
2. It is decimated to a small budget and unwrapped afresh to fill its rect of the hair atlas.
3. Each texel of the rect is baked by casting a ray from the shell inward to the skin through the undecimated
   cards and compositing the strand texture of every card it crosses, front to back: colour and coverage.

Run inside Blender (generate.py imports it). Deterministic: the same inputs give the same mesh and pixels.
"""

import math

import bmesh
import bpy
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from mathutils.kdtree import KDTree
from mathutils.geometry import barycentric_transform

HEAD_GROUPS = ("head", "neck_01", "neck_02")
# MakeHuman's own groups of skin the hair must not wrap: a shell over an ear stands out as a shard behind it.
EXCLUDE_GROUPS = ("ears", "lips")


def _triangles(obj):
    """World-space vertices, triangles (as vertex index triples) and per-triangle UV triples of a mesh."""
    me = obj.data
    me.calc_loop_triangles()
    mw = obj.matrix_world
    verts = [mw @ v.co for v in me.vertices]
    uv = me.uv_layers.active.data
    tris, uvs = [], []
    for t in me.loop_triangles:
        tris.append(tuple(t.vertices))
        uvs.append(tuple(Vector((uv[li].uv[0], uv[li].uv[1], 0.0)) for li in t.loops))
    return verts, tris, uvs


def _head_vertices(obj):
    """Indices of the vertices bound mostly to the head or the neck bones (the body also has non-bone groups), less
    the ears and lips."""
    wanted = {g.index for g in obj.vertex_groups if g.name in HEAD_GROUPS}
    banned = {g.index for g in obj.vertex_groups if g.name in EXCLUDE_GROUPS}
    return {v.index for v in obj.data.vertices
            if sum(g.weight for g in v.groups if g.group in wanted) >= 0.5
            and not any(g.group in banned and g.weight > 0.0 for g in v.groups)}


def build(body, cards, cfg, log):
    """A shell object over the part of `body` that `cards` cover, pushed out to the outside of the cards.
    cfg: max_height (m, farthest a card may lie off the skin and still count), min_height (m, the shell's least
    lift, at its rim), reach (m, how far beside a skin vertex's normal a card point still covers it; default
    0.012), smooth (iterations of height smoothing)."""
    shell = body.copy()
    shell.data = body.data.copy()
    shell.name = f"Shell:{cards.name}"
    bpy.context.collection.objects.link(shell)
    for m in list(shell.modifiers):
        if m.type != "ARMATURE":
            shell.modifiers.remove(m)

    cverts, ctris, _ = _triangles(cards)
    # Card points: vertices, triangle centres and edge midpoints (cards are narrow strips with gaps between, so a
    # single ray along the skin normal mostly slips through; nearby points do not).
    pts = list(cverts)
    for a, b, c in ctris:
        pts.append((cverts[a] + cverts[b] + cverts[c]) / 3.0)
        pts += [(cverts[a] + cverts[b]) / 2.0, (cverts[b] + cverts[c]) / 2.0, (cverts[c] + cverts[a]) / 2.0]
    kd = KDTree(len(pts))
    for k, q in enumerate(pts):
        kd.insert(q, k)
    kd.balance()
    me = shell.data
    head = _head_vertices(shell)
    max_h, min_h = cfg["max_height"], cfg["min_height"]
    reach = cfg.get("reach", 0.012)
    height = {}
    for v in me.vertices:
        if v.index not in head:
            continue
        n = v.normal
        far = None
        # The card points over this bit of skin: outside it, within `reach` of the normal line. The farthest sets
        # the outside of the hair here.
        for q, _, _ in kd.find_range(v.co, max_h):
            off = q - v.co
            along = off.dot(n)
            if along < -0.002 or (off - n * along).length > reach:
                continue
            far = along if far is None else max(far, along)
        if far is not None:
            height[v.index] = max(far, 0.0)
    # Faces wholly over covered vertices; then only the largest connected piece (no stray bits on the ears).
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    # Heights by vertex now: bmesh.ops.delete renumbers what is left.
    h_of = {v: height.get(v.index, min_h) for v in bm.verts}
    keep = {f.index for f in bm.faces if all(v.index in height for v in f.verts)}
    piece, seen = [], set()
    for start in sorted(keep):
        if start in seen:
            continue
        stack, comp = [start], []
        seen.add(start)
        while stack:
            f = bm.faces[stack.pop()]
            comp.append(f.index)
            for e in f.edges:
                for g in e.link_faces:
                    if g.index in keep and g.index not in seen:
                        seen.add(g.index)
                        stack.append(g.index)
        if len(comp) > len(piece):
            piece = comp
    piece = set(piece)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.index not in piece], context="FACES")
    loose = [v for v in bm.verts if not v.link_faces]
    bmesh.ops.delete(bm, geom=loose, context="VERTS")

    # Smooth the heights over the surface, then land the rim on min_height so the shell meets the skin softly.
    rim = {v for v in bm.verts if v.is_boundary}
    hs = {v: h_of[v] for v in bm.verts}
    for _ in range(cfg.get("smooth", 4)):
        nxt = {}
        for v in bm.verts:
            ring = [e.other_vert(v) for e in v.link_edges]
            nxt[v] = 0.5 * hs[v] + 0.5 * sum(hs[u] for u in ring) / len(ring)
        hs = nxt
    for v in bm.verts:
        h = max(hs[v], min_h)
        if v in rim:
            h = min_h
        v.co = v.co + v.normal * h
    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = True
    log(f"  shell for {cards.name}: {len(me.polygons)} faces over {len(height)} covered vertices")
    return shell


def _rasterise(obj, size):
    """Texels of a (W, H) image covered by the object's UV triangles (UVs in 0..1), with the 3D point and the smooth
    normal there. Returns arrays (ys, xs, points, normals)."""
    me = obj.data
    me.calc_loop_triangles()
    W, H = size
    co = np.array([v.co[:] for v in me.vertices], dtype=np.float64)
    nv = np.array([v.normal[:] for v in me.vertices], dtype=np.float64)
    uvd = me.uv_layers.active.data
    filled = np.zeros((H, W), dtype=bool)
    out_y, out_x, out_p, out_n = [], [], [], []
    for t in me.loop_triangles:
        uv = np.array([[uvd[li].uv[0] * W, uvd[li].uv[1] * H] for li in t.loops])
        lo = np.floor(uv.min(axis=0)).astype(int)
        hi = np.ceil(uv.max(axis=0)).astype(int)
        lo = np.clip(lo, 0, [W - 1, H - 1])
        hi = np.clip(hi, 0, [W - 1, H - 1])
        xs, ys = np.meshgrid(np.arange(lo[0], hi[0] + 1), np.arange(lo[1], hi[1] + 1))
        px = xs.ravel() + 0.5
        py = ys.ravel() + 0.5
        (ax, ay), (bx, by), (cx, cy) = uv
        den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if abs(den) < 1e-12:
            continue
        w0 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / den
        w1 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / den
        w2 = 1.0 - w0 - w1
        inside = (w0 >= -1e-6) & (w1 >= -1e-6) & (w2 >= -1e-6)
        ix, iy = xs.ravel()[inside], ys.ravel()[inside]
        fresh = ~filled[iy, ix]
        ix, iy = ix[fresh], iy[fresh]
        if ix.size == 0:
            continue
        filled[iy, ix] = True
        w = np.stack([w0[inside][fresh], w1[inside][fresh], w2[inside][fresh]], axis=1)
        vi = list(t.vertices)
        out_y.append(iy)
        out_x.append(ix)
        out_p.append(w @ co[vi])
        n = w @ nv[vi]
        out_n.append(n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-9))
    if not out_y:
        return (np.zeros(0, int),) * 2 + (np.zeros((0, 3)),) * 2
    return np.concatenate(out_y), np.concatenate(out_x), np.concatenate(out_p), np.concatenate(out_n)


def soften_underside(obj, keep, log):
    """Normals that face down keep only `keep` of their downward part: under a beard the shell turns back in to the
    neck, and that strip, lit from above, reads as a dark rim along the beard's lower edge."""
    me = obj.data
    normals = []
    for v in me.vertices:
        n = v.normal.copy()
        if n.z < 0.0:
            n.z *= keep
        normals.append(n.normalized())
    for p in me.polygons:
        p.use_smooth = True
    me.normals_split_custom_set_from_vertices(normals)
    log(f"  softened the underside of {obj.name} ({keep})")


def unwrap(obj):
    """Fresh UVs for the shell, filling 0..1: the body's own put the face, scalp and neck in islands far apart."""
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(70), island_margin=0.01, area_weight=0.0,
                             correct_aspect=True, scale_to_bounds=True)
    bpy.ops.object.mode_set(mode="OBJECT")


def bake(shell, cards, skin, strands, size, depth, alpha_gain=1.0):
    """The cards' strand texture as seen through the shell: an RGBA image (size = (w, h)) for the shell's UVs.
    `strands` is the card texture (h, w, 4, greyscale with alpha, row 0 at the bottom). Each covered texel casts a
    ray from just outside the shell inward, at most `depth` metres and never past the skin (`skin`, the body), and
    composites every card it crosses, front to back."""
    w, h = size
    ys, xs, pts, nrm = _rasterise(shell, size)
    cverts, ctris, cuvs = _triangles(cards)
    tree = BVHTree.FromPolygons(cverts, ctris, all_triangles=True)
    sverts, stris, _ = _triangles(skin)
    skin_tree = BVHTree.FromPolygons(sverts, stris, all_triangles=True)
    sh, sw = strands.shape[:2]
    out = np.zeros((h, w, 4), dtype=np.float32)
    covered = np.zeros((h, w), dtype=bool)
    mw = shell.matrix_world
    for k in range(len(ys)):
        p = mw @ Vector(pts[k])
        n = (mw.to_3x3() @ Vector(nrm[k])).normalized()
        o = p + n * 0.004
        d = -n
        hit = skin_tree.ray_cast(o, d, depth + 0.004)
        left = hit[3] if hit[0] is not None else depth + 0.004
        col, acc = 0.0, 0.0
        for _ in range(12):
            loc, _, fi, dist = tree.ray_cast(o, d, left)
            if loc is None:
                break
            a, b, c = ctris[fi]
            uvp = barycentric_transform(loc, cverts[a], cverts[b], cverts[c], *cuvs[fi])
            tx = min(sw - 1, max(0, int(uvp.x * sw)))
            ty = min(sh - 1, max(0, int(uvp.y * sh)))
            s = strands[ty, tx]
            al = float(s[3])
            if al > 0.0:
                col += (1.0 - acc) * al * float(s[0])
                acc += (1.0 - acc) * al
                if acc > 0.995:
                    break
            left -= dist + 1e-4
            o = loc + d * 1e-4
            if left <= 0.0:
                break
        y, x = ys[k], xs[k]
        covered[y, x] = True
        if acc > 0.0:
            out[y, x, :3] = col / acc
        out[y, x, 3] = min(1.0, acc * alpha_gain)
    _finish(out, covered, out[..., 3] > 0.02)
    return out


def _spread(img, filled, steps, channels):
    """Fills the given channels of unfilled texels from their filled neighbours, `steps` texels out."""
    filled = filled.copy()
    for _ in range(steps):
        acc = np.zeros(img.shape[:2] + (len(channels),), dtype=np.float32)
        cnt = np.zeros(img.shape[:2], dtype=np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1)):
            src = np.roll(np.roll(img[..., channels], dy, axis=0), dx, axis=1)
            f = np.roll(np.roll(filled, dy, axis=0), dx, axis=1)
            acc += src * f[..., None]
            cnt += f
        grow = (~filled) & (cnt > 0)
        if not grow.any():
            break
        sub = img[..., channels]
        sub[grow] = acc[grow] / cnt[grow][:, None]
        img[..., channels] = sub
        filled |= grow
    return filled


def _finish(img, covered, hair):
    """Edges that filter cleanly. Colour: every texel without hair takes the colour of the hair nearest it (black
    there would show as a dark rim along the cut-out edge). Alpha: spread a few texels past the UV triangles only,
    so island edges and seams do not open, while holes in the hair stay holes."""
    if hair.any():
        reached = _spread(img, hair, 16, [0, 1, 2])
        img[~reached, :3] = img[hair, :3].mean(axis=0)
    _spread(img, covered, 4, [3])
