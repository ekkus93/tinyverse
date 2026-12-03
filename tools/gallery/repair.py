# Repairs a 3D scan into a GLB within the mesh limit (SPEC 22); run by scan-to-glb.sh. Welds exact duplicates,
# fills open holes, decimates to a triangle budget, closes what the decimation opened, and bakes parent node
# transforms into the mesh (the Tinyverse loader fits a mesh by its own bounding box).
import bpy
import bmesh
import os
from mathutils import kdtree
SRC, ATLAS, OUT = os.environ["SRC"], os.environ["TEX"], os.environ["OUT"]
TARGET = int(os.environ.get("TARGET", "30000"))
WELD = float(os.environ.get("WELD", "0.000001"))
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]

# An animation is dropped: every object keeps the place it has now, at the first frame.
bpy.context.view_layer.update()
placed = [(o, o.matrix_world.copy()) for o in bpy.data.objects]
for o, _ in placed:
    o.animation_data_clear()
for o, m in placed:
    o.matrix_world = m
    bpy.context.view_layer.update()

# Several base colour images sit side by side in the one texture (scan-to-glb.sh): move each face's texture
# coordinates into the column of its own material's image.
IMAGES = [n for n in os.environ.get("IMAGES", "").split("|") if n]


def column(material):
    if material is None or not material.use_nodes:
        return 0
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None:
            name = bpy.path.basename(node.image.filepath) or node.image.name
            if name in IMAGES:
                return IMAGES.index(name)
    return 0


if len(IMAGES) > 1:
    for o in meshes:
        cols = [column(s.material) for s in o.material_slots] or [0]
        uv = o.data.uv_layers.active.data
        for poly in o.data.polygons:
            c = cols[min(poly.material_index, len(cols) - 1)]
            for li in poly.loop_indices:
                uv[li].uv.x = (c + min(1.0, max(0.0, uv[li].uv.x))) / len(IMAGES)
        print("COLUMN", o.name, cols)

bpy.ops.object.select_all(action="DESELECT")
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.object.join()
fig = bpy.context.active_object
fig.name = "scan"
# A scan's parts often hang under a rotated parent node: bake it into the mesh.
bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
xs = [v.co.x for v in fig.data.vertices]
ys = [v.co.y for v in fig.data.vertices]
zs = [v.co.z for v in fig.data.vertices]
print("BBOX", round(max(xs)-min(xs),2), round(max(ys)-min(ys),2), round(max(zs)-min(zs),2))


def stats(tag):
    bm = bmesh.new()
    bm.from_mesh(fig.data)
    bnd = sum(1 for e in bm.edges if e.is_boundary)
    nm = sum(1 for e in bm.edges if not e.is_manifold and not e.is_boundary)
    tris = sum(len(f.verts) - 2 for f in bm.faces)
    zero = 0
    uvl = bm.loops.layers.uv.active
    if uvl:
        zero = sum(1 for f in bm.faces for loop in f.loops if loop[uvl].uv.length < 1e-6)
    print(f"STATS {tag} tris={tris} verts={len(bm.verts)} boundary_edges={bnd} nonmanifold={nm} zero_uv_loops={zero}")
    bm.free()


def snapshot(bm):
    """A KD-tree of the mesh's vertices, with a UV for each (from its first loop)."""
    uvl = bm.loops.layers.uv.active
    kd = kdtree.KDTree(len(bm.verts))
    uvs = []
    for v in bm.verts:
        if v.link_loops:
            kd.insert(v.co, len(uvs))
            uvs.append(v.link_loops[0][uvl].uv.copy())
    kd.balance()
    return kd, uvs


def repair_uv(bm, kd, uvs):
    """Give loops with no UV (new faces from hole filling) the UV of the nearest original vertex."""
    uvl = bm.loops.layers.uv.active
    n = 0
    for f in bm.faces:
        for loop in f.loops:
            if loop[uvl].uv.length < 1e-6:
                _, i, _ = kd.find(loop.vert.co)
                loop[uvl].uv = uvs[i]
                n += 1
    print("UV_REPAIRED", n)


def fill_with_uv():
    bm = bmesh.from_edit_mesh(fig.data)
    kd, uvs = snapshot(bm)
    bpy.ops.mesh.select_all(action="DESELECT")
    bpy.ops.mesh.select_non_manifold()
    bpy.ops.mesh.fill_holes(sides=0)
    bm = bmesh.from_edit_mesh(fig.data)
    bm.faces.ensure_lookup_table()
    repair_uv(bm, kd, uvs)
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.normals_make_consistent(inside=False)
    bmesh.update_edit_mesh(fig.data)


stats("raw")
bpy.context.view_layer.objects.active = fig
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.mesh.remove_doubles(threshold=WELD)
bpy.ops.object.mode_set(mode="OBJECT")
bpy.ops.object.mode_set(mode="EDIT")
fill_with_uv()
bpy.ops.object.mode_set(mode="OBJECT")
stats("filled")
for _ in range(8):
    tris = sum(len(p.vertices) - 2 for p in fig.data.polygons)
    if tris <= TARGET:
        break
    dec = fig.modifiers.new("dec", "DECIMATE")
    dec.decimate_type = "COLLAPSE"
    dec.ratio = max(0.05, min(0.9, TARGET / tris))
    bpy.ops.object.modifier_apply(modifier=dec.name)
stats("decimated")
bpy.ops.object.mode_set(mode="EDIT")
fill_with_uv()
bpy.ops.object.mode_set(mode="OBJECT")
stats("closed")
mat = bpy.data.materials.new("scan")
mat.use_nodes = True
img = bpy.data.images.load(ATLAS)
img.pack()
nt = mat.node_tree
bsdf = nt.nodes["Principled BSDF"]
tex = nt.nodes.new("ShaderNodeTexImage")
tex.image = img
nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
fig.data.materials.clear()
fig.data.materials.append(mat)
bpy.ops.object.select_all(action="DESELECT")
fig.select_set(True)
bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", use_selection=True)
print("WROTE", os.path.getsize(OUT))
