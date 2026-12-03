# Repair the Begarelli scan (CC BY 4.0, MSU Broad Art Museum) into a GLB within the mesh limit (SPEC 22):
# weld exact duplicates, fill open holes, decimate to a triangle budget, and close what the decimation opened.
import bpy, bmesh, os
from mathutils import kdtree
SRC, ATLAS, OUT = os.environ["SRC"], os.environ["TEX"], os.environ["OUT"]
TARGET = int(os.environ.get("TARGET", "30000"))
WELD = float(os.environ.get("WELD", "0.000001"))
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
bpy.ops.object.select_all(action="DESELECT")
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.object.join()
fig = bpy.context.active_object
fig.name = "begarelli-pieta"
# The scan's parts hang under a rotated parent node. The Tinyverse loader reads raw mesh coordinates and ignores
# node transforms, so bake the parent's transform into the mesh.
bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
xs = [v.co.x for v in fig.data.vertices]; ys = [v.co.y for v in fig.data.vertices]; zs = [v.co.z for v in fig.data.vertices]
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
        zero = sum(1 for f in bm.faces for l in f.loops if l[uvl].uv.length < 1e-6)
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
        for l in f.loops:
            if l[uvl].uv.length < 1e-6:
                _, i, _ = kd.find(l.vert.co)
                l[uvl].uv = uvs[i]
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
mat = bpy.data.materials.new("begarelli")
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
