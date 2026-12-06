#!/usr/bin/env python3
"""Regenerates the hostile GLB corpus and manifest.json. Run: python3 -I gen.py

Every file is built from one valid triangle by a small mutation; the manifest
records the expected result of each. See README.md.
"""
import copy
import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
GALLERY = "../../../../../../tools/gallery/meshes/"

BASE = {
    "asset": {"version": "2.0"},
    "buffers": [{"byteLength": 36}],
    "bufferViews": [{"buffer": 0, "byteOffset": 0, "byteLength": 36}],
    "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3"}],
    "meshes": [{"primitives": [{"attributes": {"POSITION": 0}}]}],
}
TRI = struct.pack("<9f", 0, 0, 0, 1, 0, 0, 0, 1, 0)


def pad(b, fill):
    return b + fill * (-len(b) % 4)


def glb(json_text, binary=TRI, length=None):
    j = pad(json_text.encode(), b" ")
    b = pad(binary, b"\0")
    total = 12 + 8 + len(j) + 8 + len(b)
    out = b"glTF" + struct.pack("<III", 2, length if length is not None else total, len(j))
    out += b"JSON" + j + struct.pack("<I", len(b)) + b"BIN\0" + b
    return out


def jpeg(*segments):
    return b"\xff\xd8" + b"".join(segments)


def png(w, h):
    return b"\x89PNG\r\n\x1a\n" + struct.pack(">I", 13) + b"IHDR" + struct.pack(">II", w, h)


def sof(w, h, length=11, marker=0xC0):
    """A start-of-frame segment with the given length field and a full 11-byte body."""
    body = bytes([8]) + struct.pack(">HH", h, w) + bytes([1, 1, 0x11, 0])
    return bytes([0xFF, marker]) + struct.pack(">H", length) + body


def with_image(img):
    r = copy.deepcopy(BASE)
    r["meshes"][0]["primitives"][0]["material"] = 0
    r["materials"] = [{"pbrMetallicRoughness": {"baseColorTexture": {"index": 0}}}]
    r["textures"] = [{"source": 0}]
    r["images"] = [{"bufferView": 1, "mimeType": "image/png"}]
    binary = TRI + img
    r["bufferViews"].append({"buffer": 0, "byteOffset": 36, "byteLength": len(img)})
    r["buffers"][0]["byteLength"] = len(binary)
    return r, binary


def mutate(f):
    r = copy.deepcopy(BASE)
    f(r)
    return r


files = {}  # name -> (bytes, expect, note)


def add(name, data, expect, note):
    files[name + ".glb"] = (data, expect, note)


def add_json(name, root, expect, note, binary=TRI):
    add(name, glb(json.dumps(root, separators=(",", ":")), binary), expect, note)


def img(name, image, expect, note):
    r, b = with_image(image)
    add_json(name, r, expect, note, b)


# --- Admit
add_json("triangle", BASE, "admit", "the minimal valid model")
r = mutate(lambda r: r.update(scene=0, scenes=[{"nodes": [0]}], nodes=[{"children": [1], "scale": [2, 2, 2]}, {"mesh": 0, "translation": [1, 0, 0]}]))
add_json("scene-parent-transform", r, "admit", "a mesh node under a transformed parent")
r = mutate(lambda r: r["bufferViews"][0].update(byteStride=12))
add_json("stride-exact", r, "admit", "stride equal to the element size")
img("png-1024", png(1024, 1024), "admit", "an image exactly at the 1024 px limit")
img("jpeg-normal", jpeg(b"\xff\xe0\x00\x04\x00\x00", sof(300, 200)), "admit", "an APP0 segment, then a normal baseline frame")
img("jpeg-progressive", jpeg(sof(64, 64, marker=0xC2)), "admit", "a progressive frame")

# --- Refuse: node graph
r = mutate(lambda r: r.update(nodes=[{"children": [1]}, {"children": [0]}]))
add_json("cycle-2", r, "refuse", "two nodes that are each other's child")
r = mutate(lambda r: r.update(nodes=[{"children": [1]}, {"children": [2]}, {"children": [0]}]))
add_json("cycle-3", r, "refuse", "a cycle of three nodes")
r = mutate(lambda r: r.update(nodes=[{"children": [0, 0]}]))
add_json("self-child-twice", r, "refuse", "a node that lists itself twice (the exponential case)")
r = mutate(lambda r: r.update(nodes=[{"children": [1, 1]}, {}]))
add_json("child-repeated", r, "refuse", "one node listed twice as a child")
r = mutate(lambda r: r.update(nodes=[{"children": [7]}]))
add_json("child-out-of-range", r, "refuse", "a child index past the node list")
r = mutate(lambda r: r.update(scene=0, scenes=[{"nodes": [0, 0]}], nodes=[{"mesh": 0}]))
add_json("scene-node-twice", r, "refuse", "a node used twice in the scene list")
r = mutate(lambda r: r.update(scene=0, scenes=[{"nodes": [1]}], nodes=[{"children": [1]}, {"mesh": 0}]))
add_json("scene-non-root", r, "refuse", "a scene node that is another node's child")
r = mutate(lambda r: r.update(nodes=[{"children": [i + 1]} if i < 65 else {"mesh": 0} for i in range(66)]))
add_json("depth-66", r, "refuse", "a chain of 66 nodes, over the 64 level limit")
r = mutate(lambda r: r.update(nodes=[{} for _ in range(4097)]))
add_json("nodes-4097", r, "refuse", "4097 nodes, over the 4096 limit")
nested = 0
for _ in range(65):
    nested = [nested]
r = mutate(lambda r: r.update(extras=nested))
add_json("json-depth-65", r, "refuse", "JSON nested 65 levels deep")
r = mutate(lambda r: r.update(nodes=[{"mesh": 0, "scale": [1, "bad", 1]}]))
add_json("transform-not-number", r, "refuse", "a scale with a string in it")
r = mutate(lambda r: r.update(nodes=[{"mesh": 0, "matrix": [1] * 16, "scale": [1, 1, 1]}]))
add_json("matrix-and-trs", r, "refuse", "a node with both a matrix and a scale")

# --- Refuse: accessors and buffer views
def acc(key, value):
    return mutate(lambda r: r["accessors"][0].__setitem__(key, value))
for name, key, value, note in [
    ("accessor-count-0", "count", 0, "count 0"),
    ("accessor-count-huge", "count", 2**64 - 1, "count 2^64-1"),
    ("accessor-count-negative", "count", -1, "count -1"),
    ("accessor-count-overrun", "count", 4, "four vertices where the view holds three"),
    ("accessor-component-short", "componentType", 5123, "positions as unsigned shorts"),
    ("accessor-type-vec2", "type", "VEC2", "type VEC2 for positions"),
    ("accessor-offset-huge", "byteOffset", 2**64 - 1, "a byte offset of 2^64-1"),
    ("accessor-offset-overrun", "byteOffset", 4, "an offset that pushes the last vertex past the view"),
    ("accessor-view-missing", "bufferView", 3, "a buffer view that does not exist"),
    ("accessor-normalized", "normalized", True, "a normalized float accessor"),
]:
    add_json(name, acc(key, value), "refuse", note)
r = mutate(lambda r: r["accessors"][0].pop("bufferView"))
add_json("accessor-no-view", r, "refuse", "an accessor with no buffer view")
for stride in (0, 4, 253, 2**64 - 1):
    r = mutate(lambda r, s=stride: r["bufferViews"][0].__setitem__("byteStride", s))
    add_json(f"stride-{stride}" if stride < 1000 else "stride-huge", r, "refuse", f"byte stride {stride}")
r = mutate(lambda r: r["bufferViews"][0].__setitem__("byteLength", 12))
add_json("view-too-short", r, "refuse", "a buffer view of 12 bytes holding 36")
r = mutate(lambda r: r["bufferViews"][0].__setitem__("byteLength", 0))
add_json("view-empty", r, "refuse", "a buffer view of length 0")
r = mutate(lambda r: r["bufferViews"][0].__setitem__("byteOffset", 2**64 - 1))
add_json("view-offset-huge", r, "refuse", "a buffer view offset of 2^64-1")
r = mutate(lambda r: r["bufferViews"][0].__setitem__("buffer", 1))
add_json("view-other-buffer", r, "refuse", "a buffer view in a second buffer")
add_json("missing-view", mutate(lambda r: r["accessors"][0].pop("bufferView")), "refuse", "the position accessor has no buffer view")
add("nan-position", glb(json.dumps(BASE, separators=(",", ":")), struct.pack("<9f", float("nan"), 0, 0, 1, 0, 0, 0, 1, 0)), "refuse", "a NaN coordinate")
add("inf-position", glb(json.dumps(BASE, separators=(",", ":")), struct.pack("<9f", float("inf"), 0, 0, 1, 0, 0, 0, 1, 0)), "refuse", "an infinite coordinate")

# indexed
def indexed(index_bytes, count=3, comp=5123):
    r = copy.deepcopy(BASE)
    binary = TRI + index_bytes
    r["buffers"][0]["byteLength"] = len(binary)
    r["bufferViews"].append({"buffer": 0, "byteOffset": 36, "byteLength": len(index_bytes)})
    r["accessors"].append({"bufferView": 1, "componentType": comp, "count": count, "type": "SCALAR"})
    r["meshes"][0]["primitives"][0]["indices"] = 1
    return r, binary
r, b = indexed(struct.pack("<3H", 0, 1, 2))
add_json("indexed-ushort", r, "admit", "an indexed triangle, unsigned short indices", b)
r, b = indexed(struct.pack("<3H", 0, 1, 3))
add_json("index-out-of-range", r, "refuse", "an index past the last vertex", b)
r, b = indexed(struct.pack("<2H", 0, 1), count=2)
add_json("index-count-not-triangles", r, "refuse", "two indices are not a triangle list", b)
r = mutate(lambda r: r["meshes"][0]["primitives"][0].__setitem__("mode", 5))
add_json("mode-strip", r, "refuse", "triangle strip mode")

# --- Refuse: file structure
good = glb(json.dumps(BASE, separators=(",", ":")))
add("length-field-short", glb(json.dumps(BASE, separators=(",", ":")), length=40), "refuse", "a length field smaller than the file")
add("truncated", good[:-4], "refuse", "a file cut short")
add("not-a-glb", b"not a glb file at all, just text of enough length to pass", "refuse", "text")
add("buffer-uri", glb(json.dumps(dict(BASE, buffers=[{"byteLength": 36, "uri": "x.bin"}]), separators=(",", ":"))), "refuse", "an external buffer")
add("version-1", good[:4] + struct.pack("<I", 1) + good[8:], "refuse", "glTF version 1")

# --- Images
img("png-2048", png(2048, 1), "refuse", "a PNG 2048 wide")
img("png-1025", png(1025, 16), "refuse", "a PNG one pixel over the limit")
img("png-zero", png(0, 16), "refuse", "a PNG of width 0")
img("jpeg-4000", jpeg(sof(4000, 4000)), "refuse", "a JPEG 4000 by 4000")
img("jpeg-1025", jpeg(sof(1025, 16)), "refuse", "a JPEG one pixel over the limit")
img("jpeg-zero-size", jpeg(sof(0, 16)), "refuse", "a JPEG frame of width 0")
img("jpeg-short-sof-repro", jpeg(bytes.fromhex("FFC0 0006 08 0001 00".replace(" ", "")), sof(4000, 4000)), "refuse", "SPEC 2.1: a short SOF0, then a real one; the server read 255 by 1, the client 4000 by 4000")
img("jpeg-short-sof-alone", jpeg(bytes.fromhex("FFC0 0006 08 0001 00".replace(" ", ""))), "refuse", "a short SOF0 and nothing after it")
img("jpeg-short-sof-small-after", jpeg(bytes.fromhex("FFC0 0006 08 0001 00".replace(" ", "")), sof(16, 16)), "refuse", "a short SOF0, then a small valid one: the short one refuses the file")
img("jpeg-length-1", jpeg(bytes.fromhex("FFE0 0001 0000"), sof(16, 16)), "refuse", "a segment length below 2")
img("jpeg-length-past-end", jpeg(bytes.fromhex("FFE0 FFFF 0000"), sof(16, 16)), "refuse", "a segment that runs past the end of the data")
img("jpeg-no-frame", jpeg(bytes.fromhex("FFE0 0004 0000")), "refuse", "no frame header")
img("not-an-image", b"GIF89a" + b"\0" * 20, "refuse", "an embedded image that is neither PNG nor JPEG")

# --- Duplicate keys (raw text)
raw = json.dumps(BASE, separators=(",", ":"))
add("dup-key-top", glb(raw[:-1] + ',"asset":{"version":"2.0"}}'), "refuse", "a repeated top-level key")
add("dup-key-nested", glb(raw.replace('"count":3', '"count":3,"count":3')), "refuse", "a repeated key inside an accessor")
add("dup-key-deep", glb(raw[:-1] + ',"extras":{"a":[{"b":1,"b":2}]}}'), "refuse", "a repeated key deep inside an array in extras")

# A phrase both validators' refusal messages must contain (case-insensitive), for the rules whose wording is shared.
REASONS = {
    "cycle-2.glb": "its own ancestor",
    "cycle-3.glb": "its own ancestor",
    "self-child-twice.glb": "more than once",
    "child-repeated.glb": "more than once",
    "scene-node-twice.glb": "more than once",
    "depth-66.glb": "deeper than",
    "nodes-4097.glb": "4096 nodes",
    "accessor-count-overrun.glb": "runs past",
    "accessor-offset-overrun.glb": "runs past",
    "view-too-short.glb": "runs past",
    "index-out-of-range.glb": "past the last vertex",
    "mode-strip.glb": "triangles",
    "nan-position.glb": "not finite",
    "png-2048.glb": "over the 1024 px limit",
    "jpeg-4000.glb": "over the 1024 px limit",
    "jpeg-short-sof-repro.glb": "frame header",
    "jpeg-length-1.glb": "segment",
    "jpeg-zero-size.glb": "size of 0",
    "dup-key-top.glb": "duplicate",
    "dup-key-nested.glb": "duplicate",
    "dup-key-deep.glb": "duplicate",
}

# Gallery models.
manifest = []
for name in ("baboon", "guanyin", "owl", "pieta-marble", "ting"):
    manifest.append({"file": GALLERY + name + ".glb", "expect": "admit", "note": "gallery model"})
for name in sorted(files):
    data, expect, note = files[name]
    with open(os.path.join(HERE, name), "wb") as f:
        f.write(data)
    entry = {"file": name, "expect": expect, "note": note}
    if name in REASONS:
        entry["reason"] = REASONS[name]
    manifest.append(entry)
with open(os.path.join(HERE, "manifest.json"), "w") as f:
    json.dump(manifest, f, indent=1)
    f.write("\n")
print(len(manifest), "entries")
