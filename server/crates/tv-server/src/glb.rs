//! Structural validation of the GLB subset the client can draw. All ranges are
//! checked before reading, and both JSON and node traversal have bounded depth.
//! Every refusal names the rule that failed (SPEC review fixes 2.4); the client's
//! `GlbLoader` words the same rules the same way, and `tests/fixtures/glb/` holds
//! the corpus both sides are tested against.
use serde::de::{Deserialize, Deserializer, MapAccess, SeqAccess, Visitor};
use serde_json::Value;
use std::collections::HashSet;

const MAX_DEPTH: usize = 64;
const MAX_NODES: usize = 4096;
const MAX_IMAGE_SIDE: u32 = 1024;
const JSON: u32 = 0x4e4f534a;
const BIN: u32 = 0x004e4942;
type Result<T> = std::result::Result<T, String>;

fn uint(v: &Value, what: &str) -> Result<usize> {
    v.as_u64()
        .and_then(|n| usize::try_from(n).ok())
        .ok_or_else(|| format!("{what} is not a non-negative integer"))
}
fn field(v: &Value, key: &str) -> Result<usize> {
    uint(v.get(key).ok_or_else(|| format!("{key} is missing"))?, key)
}
fn offset(v: &Value, key: &str, default: usize) -> Result<usize> {
    v.get(key).map_or(Ok(default), |x| uint(x, key))
}
fn list<'a>(v: &'a Value, key: &str) -> Result<&'a [Value]> {
    v.get(key)
        .and_then(Value::as_array)
        .map(Vec::as_slice)
        .ok_or_else(|| format!("{key} is missing or not an array"))
}
fn item<'a>(v: &'a Value, key: &str, index: usize) -> Result<&'a Value> {
    list(v, key)?
        .get(index)
        .filter(|x| x.is_object())
        .ok_or_else(|| format!("{key}[{index}] does not exist or is not an object"))
}
fn u32_at(b: &[u8], at: usize) -> Result<u32> {
    let bytes = b.get(at..at + 4).ok_or("the GLB is cut short")?;
    Ok(u32::from_le_bytes(bytes.try_into().unwrap()))
}
fn json_depth(v: &Value, depth: usize) -> Result<()> {
    if depth > MAX_DEPTH {
        return Err("the GLB JSON is nested deeper than 64 levels".into());
    }
    match v {
        Value::Array(a) => {
            for x in a {
                json_depth(x, depth + 1)?;
            }
        }
        Value::Object(o) => {
            for x in o.values() {
                json_depth(x, depth + 1)?;
            }
        }
        _ => {}
    }
    Ok(())
}

/// Reads a JSON text and fails on an object that repeats a key, at any depth:
/// `serde_json::Value` keeps the last one, `MiniJson` on the client refuses it.
struct NoDuplicateKeys;
impl<'de> Deserialize<'de> for NoDuplicateKeys {
    fn deserialize<D: Deserializer<'de>>(d: D) -> std::result::Result<Self, D::Error> {
        struct V;
        impl<'de> Visitor<'de> for V {
            type Value = NoDuplicateKeys;
            fn expecting(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
                f.write_str("JSON")
            }
            fn visit_bool<E>(self, _: bool) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_i64<E>(self, _: i64) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_u64<E>(self, _: u64) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_f64<E>(self, _: f64) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_str<E>(self, _: &str) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_unit<E>(self) -> std::result::Result<Self::Value, E> {
                Ok(NoDuplicateKeys)
            }
            fn visit_seq<A: SeqAccess<'de>>(
                self,
                mut seq: A,
            ) -> std::result::Result<Self::Value, A::Error> {
                while seq.next_element::<NoDuplicateKeys>()?.is_some() {}
                Ok(NoDuplicateKeys)
            }
            fn visit_map<A: MapAccess<'de>>(
                self,
                mut map: A,
            ) -> std::result::Result<Self::Value, A::Error> {
                let mut seen = HashSet::new();
                while let Some(key) = map.next_key::<String>()? {
                    if !seen.insert(key.clone()) {
                        return Err(serde::de::Error::custom(format!(
                            "the GLB JSON has a duplicate key \"{key}\""
                        )));
                    }
                    map.next_value::<NoDuplicateKeys>()?;
                }
                Ok(NoDuplicateKeys)
            }
        }
        d.deserialize_any(V)
    }
}

fn transform(node: &Value, n: usize) -> Result<()> {
    for (key, count) in [("matrix", 16), ("translation", 3), ("rotation", 4), ("scale", 3)] {
        if let Some(v) = node.get(key) {
            let a = v.as_array().ok_or_else(|| format!("node {n}: {key} is not an array"))?;
            if a.len() != count {
                return Err(format!("node {n}: {key} needs {count} numbers, has {}", a.len()));
            }
            if a.iter().any(|x| !x.as_f64().is_some_and(|f| (f as f32).is_finite())) {
                return Err(format!("node {n}: {key} has a value that is not a finite number"));
            }
        }
    }
    if node.get("matrix").is_some()
        && ["translation", "rotation", "scale"].iter().any(|k| node.get(k).is_some())
    {
        return Err(format!("node {n} has both a matrix and a translation, rotation or scale"));
    }
    Ok(())
}
fn visit(nodes: &[Value], i: usize, depth: usize, state: &mut [u8]) -> Result<()> {
    if depth > MAX_DEPTH {
        return Err(format!("the node graph is deeper than {MAX_DEPTH} levels at node {i}"));
    }
    if state[i] == 1 {
        return Err(format!("node {i} is its own ancestor"));
    }
    if state[i] == 2 {
        return Ok(());
    }
    state[i] = 1;
    if nodes[i].get("children").is_some() {
        for child in list(&nodes[i], "children")? {
            visit(nodes, uint(child, "a child index")?, depth + 1, state)?;
        }
    }
    state[i] = 2;
    Ok(())
}
fn mesh(root: &Value) -> Result<usize> {
    let Some(nodes) = root.get("nodes") else { return Ok(0) };
    let nodes = nodes.as_array().ok_or("nodes is not an array")?;
    if nodes.len() > MAX_NODES {
        return Err(format!("the GLB has {} nodes, over the {MAX_NODES} nodes limit", nodes.len()));
    }
    let mut parents: Vec<Option<usize>> = vec![None; nodes.len()];
    for (n, node) in nodes.iter().enumerate() {
        if !node.is_object() {
            return Err(format!("node {n} is not an object"));
        }
        transform(node, n)?;
        if node.get("mesh").is_some() {
            let index = field(node, "mesh").map_err(|e| format!("node {n}: {e}"))?;
            item(root, "meshes", index).map_err(|e| format!("node {n}: {e}"))?;
        }
        if node.get("children").is_some() {
            for child in list(node, "children").map_err(|e| format!("node {n}: {e}"))? {
                let c = uint(child, "a child index").map_err(|e| format!("node {n}: {e}"))?;
                let parent = parents
                    .get_mut(c)
                    .ok_or_else(|| format!("node {n} has child {c}, which does not exist"))?;
                if parent.is_some() {
                    return Err(format!("node {c} is listed as a child more than once"));
                }
                *parent = Some(n);
            }
        }
    }
    let mut state = vec![0; nodes.len()];
    for i in (0..nodes.len()).filter(|&i| parents[i].is_none()) {
        visit(nodes, i, 1, &mut state)?;
    }
    if let Some(start) = state.iter().position(|&s| s == 0) {
        // Everything not reached from a root hangs below a cycle: walking up long enough lands on it.
        let mut on_cycle = start;
        for _ in 0..nodes.len() {
            on_cycle = parents[on_cycle].unwrap_or(on_cycle);
        }
        return Err(format!("node {on_cycle} is its own ancestor"));
    }
    let roots = if root.get("scenes").is_some() {
        let scene = item(root, "scenes", offset(root, "scene", 0)?)?;
        let mut seen = vec![false; nodes.len()];
        let mut roots = Vec::new();
        for node in list(scene, "nodes")? {
            let i = uint(node, "a scene node index")?;
            if i >= nodes.len() {
                return Err(format!("the scene lists node {i}, which does not exist"));
            }
            if seen[i] {
                return Err(format!("the scene lists node {i} more than once"));
            }
            if let Some(parent) = parents[i] {
                return Err(format!(
                    "scene node {i} is not a root: it is a child of node {parent}"
                ));
            }
            seen[i] = true;
            roots.push(i);
        }
        roots
    } else {
        (0..nodes.len()).filter(|&i| parents[i].is_none()).collect()
    };
    let mut pending: Vec<_> = roots.into_iter().rev().collect();
    while let Some(i) = pending.pop() {
        if nodes[i].get("mesh").is_some() {
            return field(&nodes[i], "mesh");
        }
        if nodes[i].get("children").is_some() {
            for child in list(&nodes[i], "children")?.iter().rev() {
                pending.push(uint(child, "a child index")?);
            }
        }
    }
    Ok(0)
}

struct Reader<'a> {
    root: &'a Value,
    bin: &'a [u8],
}
impl Reader<'_> {
    fn view(&self, i: usize) -> Result<(usize, usize)> {
        let view = item(self.root, "bufferViews", i)?;
        let buffer = field(view, "buffer").map_err(|e| format!("bufferViews[{i}]: {e}"))?;
        if buffer != 0 {
            return Err(format!("bufferViews[{i}] is in buffer {buffer}; only buffer 0 exists"));
        }
        let start = offset(view, "byteOffset", 0).map_err(|e| format!("bufferViews[{i}]: {e}"))?;
        let length = field(view, "byteLength").map_err(|e| format!("bufferViews[{i}]: {e}"))?;
        let end = start
            .checked_add(length)
            .ok_or_else(|| format!("bufferViews[{i}] runs past the end of any buffer"))?;
        if length == 0 {
            return Err(format!("bufferViews[{i}] is empty"));
        }
        if end > self.bin.len() {
            return Err(format!(
                "bufferViews[{i}] runs past its buffer (ends at {end}, the buffer has {} bytes)",
                self.bin.len()
            ));
        }
        Ok((start, end))
    }
    fn accessor(
        &self,
        i: usize,
        width: usize,
        indices: bool,
    ) -> Result<(usize, usize, usize, usize)> {
        let acc = item(self.root, "accessors", i)?;
        let ctx = |e: String| format!("accessors[{i}]: {e}");
        let component = field(acc, "componentType").map_err(ctx)?;
        let size = match (indices, component) {
            (false, 5126) | (true, 5125) => 4,
            (true, 5123) => 2,
            (true, 5121) => 1,
            _ => {
                return Err(format!(
                    "accessors[{i}] has componentType {component}, not a supported one"
                ));
            }
        };
        let kind = match width {
            1 => "SCALAR",
            2 => "VEC2",
            _ => "VEC3",
        };
        if acc.get("type").and_then(Value::as_str) != Some(kind) {
            return Err(format!("accessors[{i}] has a type other than {kind}"));
        }
        if acc.get("sparse").is_some() || acc.get("normalized").is_some_and(|v| v != false) {
            return Err(format!("accessors[{i}] is sparse or normalized, which is not supported"));
        }
        let count = field(acc, "count").map_err(ctx)?;
        let view_index = field(acc, "bufferView").map_err(ctx)?;
        let (base, end) = self.view(view_index).map_err(ctx)?;
        let element = width * size;
        let view = item(self.root, "bufferViews", view_index)?;
        let stride = offset(view, "byteStride", element).map_err(ctx)?;
        let start = base
            .checked_add(offset(acc, "byteOffset", 0).map_err(ctx)?)
            .ok_or_else(|| format!("accessors[{i}] runs past its buffer view"))?;
        if count == 0 {
            return Err(format!("accessors[{i}] has a count of 0"));
        }
        if stride < element || stride > 252 || stride % size != 0 {
            return Err(format!(
                "accessors[{i}] has byteStride {stride}: it must be {element} to 252 and a multiple of {size}"
            ));
        }
        if start % size != 0 {
            return Err(format!("accessors[{i}] starts at byte {start}, not a multiple of {size}"));
        }
        let bytes = (count - 1)
            .checked_mul(stride)
            .and_then(|n| n.checked_add(element))
            .ok_or_else(|| format!("accessors[{i}] runs past its buffer view"))?;
        if start.checked_add(bytes).is_none_or(|n| n > end) {
            return Err(format!("accessors[{i}] runs past its buffer view"));
        }
        Ok((start, stride, count, size))
    }
    fn vectors(&self, i: usize, width: usize) -> Result<usize> {
        let (start, stride, count, _) = self.accessor(i, width, false)?;
        for n in 0..count {
            for c in 0..width {
                let at = start + n * stride + c * 4;
                if !f32::from_le_bytes(self.bin[at..at + 4].try_into().unwrap()).is_finite() {
                    return Err(format!("accessors[{i}] has a coordinate that is not finite"));
                }
            }
        }
        Ok(count)
    }
    fn primitive(&self, mesh: usize) -> Result<()> {
        let mesh = item(self.root, "meshes", mesh)?;
        let prim = list(mesh, "primitives")?.first().ok_or("the mesh has no primitives")?;
        let mode = offset(prim, "mode", 4)?;
        if mode != 4 {
            return Err(format!("the primitive's mode is {mode}, not triangles (4)"));
        }
        let attrs = prim
            .get("attributes")
            .filter(|v| v.is_object())
            .ok_or("the primitive has no attributes")?;
        let vertices = self.vectors(field(attrs, "POSITION")?, 3)?;
        for (key, width) in [("NORMAL", 3), ("TEXCOORD_0", 2)] {
            if attrs.get(key).is_some() && self.vectors(field(attrs, key)?, width)? != vertices {
                return Err(format!("{key} does not have one entry per vertex ({vertices})"));
            }
        }
        if prim.get("indices").is_some() {
            let (start, stride, count, size) = self.accessor(field(prim, "indices")?, 1, true)?;
            if count % 3 != 0 {
                return Err(format!("the index count {count} is not a multiple of 3"));
            }
            for i in 0..count {
                let at = start + i * stride;
                let index = match size {
                    1 => self.bin[at] as u32,
                    2 => u16::from_le_bytes(self.bin[at..at + 2].try_into().unwrap()) as u32,
                    _ => u32_at(self.bin, at)?,
                };
                if index as usize >= vertices {
                    return Err(format!(
                        "triangle index {index} is past the last vertex ({vertices} vertices)"
                    ));
                }
            }
        } else if vertices < 3 || vertices % 3 != 0 {
            return Err(format!("{vertices} vertices without indices are not whole triangles"));
        }
        if prim.get("material").is_some() {
            let mat = item(self.root, "materials", field(prim, "material")?)?;
            if let Some(pbr) = mat.get("pbrMetallicRoughness") {
                if !pbr.is_object() {
                    return Err("pbrMetallicRoughness is not an object".into());
                }
                if let Some(tex) = pbr.get("baseColorTexture") {
                    let tex = item(self.root, "textures", field(tex, "index")?)?;
                    let source = field(tex, "source")?;
                    let image = item(self.root, "images", source)?;
                    let (start, end) = self.view(field(image, "bufferView")?)?;
                    let (_, w, h) = crate::assets::image_size(&self.bin[start..end])
                        .map_err(|e| format!("image {source}: {e}"))?;
                    if w == 0 || h == 0 {
                        return Err(format!("image {source} has a size of 0"));
                    }
                    if w > MAX_IMAGE_SIDE || h > MAX_IMAGE_SIDE {
                        return Err(format!(
                            "image {source} is {w} x {h}, over the {MAX_IMAGE_SIDE} px limit"
                        ));
                    }
                }
            }
        }
        Ok(())
    }
}

/// Checks a GLB file; on refusal the message names the rule that failed.
pub(crate) fn validate(data: &[u8]) -> Result<()> {
    check(data).map_err(|e| format!("the GLB is refused: {e}"))
}

fn check(data: &[u8]) -> Result<()> {
    if data.len() < 28 || &data[..4] != b"glTF" {
        return Err("it is too short or lacks the glTF magic word".into());
    }
    if u32_at(data, 4)? != 2 {
        return Err("it is not glTF version 2".into());
    }
    if u32_at(data, 8)? as usize != data.len() {
        return Err("its length field does not match the file size".into());
    }
    let mut chunks = Vec::new();
    let mut at = 12;
    for (name, kind) in [("JSON", JSON), ("BIN", BIN)] {
        let len = u32_at(data, at)? as usize;
        if u32_at(data, at + 4)? != kind {
            return Err(format!("the {name} chunk is missing or out of order"));
        }
        if !len.is_multiple_of(4) {
            return Err(format!("the {name} chunk length {len} is not a multiple of 4"));
        }
        at += 8;
        let end = at.checked_add(len).ok_or("a chunk length overflows")?;
        chunks
            .push(data.get(at..end).ok_or_else(|| format!("the {name} chunk runs past the end"))?);
        at = end;
    }
    if at != data.len() {
        return Err("there is data after the BIN chunk".into());
    }
    let root: Value =
        serde_json::from_slice(chunks[0]).map_err(|e| format!("invalid GLB JSON: {e}"))?;
    json_depth(&root, 0)?;
    serde_json::from_slice::<NoDuplicateKeys>(chunks[0]).map_err(|e| e.to_string())?;
    if root.get("asset").and_then(|a| a.get("version")).and_then(Value::as_str) != Some("2.0") {
        return Err("asset.version is not 2.0".into());
    }
    let buffers = list(&root, "buffers")?;
    if buffers.len() != 1 || buffers[0].get("uri").is_some() {
        return Err("the file needs exactly one buffer, held in the BIN chunk (no uri)".into());
    }
    let len = field(&buffers[0], "byteLength")?;
    if len > chunks[1].len() || chunks[1].len() - len > 3 {
        return Err(format!(
            "the buffer's byteLength {len} does not match the BIN chunk ({} bytes)",
            chunks[1].len()
        ));
    }
    let selected = mesh(&root)?;
    Reader { root: &root, bin: &chunks[1][..len] }.primitive(selected)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    const TRIANGLE: &[u8] = include_bytes!("../tests/fixtures/repairs/triangle.glb");

    fn parts() -> (Value, Vec<u8>) {
        let length = u32_at(TRIANGLE, 12).unwrap() as usize;
        (
            serde_json::from_slice(&TRIANGLE[20..20 + length]).unwrap(),
            TRIANGLE[28 + length..].to_vec(),
        )
    }
    fn pack(root: &Value, bin: &[u8]) -> Vec<u8> {
        pack_text(&serde_json::to_string(root).unwrap(), bin)
    }
    fn pack_text(text: &str, bin: &[u8]) -> Vec<u8> {
        let mut json = text.as_bytes().to_vec();
        while !json.len().is_multiple_of(4) {
            json.push(b' ');
        }
        let mut buffer = bin.to_vec();
        while !buffer.len().is_multiple_of(4) {
            buffer.push(0);
        }
        let mut bytes = b"glTF".to_vec();
        for n in [2, (28 + json.len() + buffer.len()) as u32, json.len() as u32, JSON] {
            bytes.extend(n.to_le_bytes());
        }
        bytes.extend(json);
        bytes.extend((buffer.len() as u32).to_le_bytes());
        bytes.extend(BIN.to_le_bytes());
        bytes.extend(buffer);
        bytes
    }
    /// Every file of the shared corpus (`tests/fixtures/glb/`, also run by the Unity EditMode tests) gives the
    /// result its manifest entry names. All mismatches are reported together.
    #[test]
    fn the_hostile_corpus_gives_the_manifest_results() {
        let dir = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/fixtures/glb");
        let manifest: Value =
            serde_json::from_slice(&std::fs::read(dir.join("manifest.json")).unwrap()).unwrap();
        let mut wrong = Vec::new();
        let entries = manifest.as_array().unwrap();
        for entry in entries {
            let file = entry["file"].as_str().unwrap();
            let data = std::fs::read(dir.join(file)).unwrap();
            let started = std::time::Instant::now();
            let result = validate(&data);
            assert!(started.elapsed().as_secs() < 2, "{file} took {:?}", started.elapsed());
            match (entry["expect"].as_str().unwrap(), &result) {
                ("admit", Ok(())) | ("refuse", Err(_)) => {}
                (expect, _) => wrong.push(format!("{file}: expected {expect}, got {result:?}")),
            }
            if let (Some(reason), Err(message)) = (entry["reason"].as_str(), &result)
                && !message.to_lowercase().contains(reason)
            {
                wrong.push(format!("{file}: \"{message}\" does not mention \"{reason}\""));
            }
        }
        assert!(entries.len() >= 60, "the corpus is missing files");
        assert!(wrong.is_empty(), "{}", wrong.join("\n"));
    }
    #[test]
    fn valid_triangle_and_gallery_models_are_supported() {
        validate(TRIANGLE).unwrap();
        let dir =
            std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../tools/gallery/meshes");
        let mut count = 0;
        for entry in std::fs::read_dir(dir).unwrap() {
            let path = entry.unwrap().path();
            if path.extension().is_some_and(|e| e == "glb") {
                validate(&std::fs::read(&path).unwrap())
                    .unwrap_or_else(|e| panic!("{}: {e}", path.display()));
                count += 1;
            }
        }
        assert_eq!(count, 5);
    }
    #[test]
    fn cyclic_missing_and_repeated_nodes_are_rejected() {
        assert!(validate(include_bytes!("../tests/fixtures/repairs/cyclic-node.glb")).is_err());
        assert!(validate(include_bytes!("../tests/fixtures/repairs/missing-view.glb")).is_err());
        let (mut root, bin) = parts();
        for nodes in [
            json!([{"children":[1]},{"children":[0]}]),
            json!([{"children":[1,1]},{}]),
            json!([{"children":[7]}]),
        ] {
            root["nodes"] = nodes;
            assert!(validate(&pack(&root, &bin)).is_err());
        }
    }
    #[test]
    fn json_graph_depth_and_node_work_are_bounded() {
        let started = std::time::Instant::now();
        let (mut root, bin) = parts();
        root["nodes"] = json!(
            (0..66)
                .map(|i| if i == 65 { json!({"mesh":0}) } else { json!({"children":[i+1]}) })
                .collect::<Vec<_>>()
        );
        assert!(validate(&pack(&root, &bin)).is_err());
        root["nodes"] = json!(vec![json!({}); 4097]);
        assert!(validate(&pack(&root, &bin)).is_err());
        root.as_object_mut().unwrap().remove("nodes");
        let mut nested = json!(0);
        for _ in 0..65 {
            nested = json!([nested]);
        }
        root["extras"] = nested;
        assert!(validate(&pack(&root, &bin)).is_err());
        // 4096 nodes that all name node 0 as their child: refused at the first repeat, not expanded.
        root.as_object_mut().unwrap().remove("extras");
        root["nodes"] = json!(vec![json!({"children": [0]}); 4096]);
        assert!(validate(&pack(&root, &bin)).is_err());
        assert!(started.elapsed().as_secs() < 2, "the refusals take bounded work");
    }
    #[test]
    fn a_repeated_json_key_is_refused_at_any_depth() {
        let (root, bin) = parts();
        let good = serde_json::to_string(&root).unwrap();
        validate(&pack_text(&good, &bin)).unwrap();
        for (what, text) in [
            ("top level", good.replacen('{', "{\"asset\":{\"version\":\"2.0\"},", 1)),
            ("nested", good.replace("\"count\":3", "\"count\":3,\"count\":3")),
            ("in an array", good.replacen('{', "{\"extras\":[{\"a\":{\"b\":1,\"b\":2}}],", 1)),
        ] {
            let e = validate(&pack_text(&text, &bin)).unwrap_err();
            assert!(e.contains("duplicate key"), "{what}: {e}");
        }
    }
    #[test]
    fn a_refusal_names_the_rule_that_failed() {
        let (mut root, bin) = parts();
        root["nodes"] = json!([{"children":[1]},{"children":[2]},{"children":[0]}]);
        assert!(validate(&pack(&root, &bin)).unwrap_err().contains("is its own ancestor"));
        root.as_object_mut().unwrap().remove("nodes");
        root["bufferViews"][0]["byteLength"] = json!(12);
        assert!(validate(&pack(&root, &bin)).unwrap_err().contains("accessors[0] runs past"));
        let (mut root, mut bin) = parts();
        root["meshes"][0]["primitives"][0]["material"] = json!(0);
        root["materials"] = json!([{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]);
        root["textures"] = json!([{"source":0}]);
        root["images"] = json!([{"bufferView":1}]);
        let mut image = b"\x89PNG\r\n\x1a\n".to_vec();
        image.extend(13u32.to_be_bytes());
        image.extend(b"IHDR");
        image.extend(2048u32.to_be_bytes());
        image.extend(1u32.to_be_bytes());
        root["bufferViews"]
            .as_array_mut()
            .unwrap()
            .push(json!({"buffer":0,"byteOffset":36,"byteLength":image.len()}));
        bin.extend(image);
        root["buffers"][0]["byteLength"] = json!(bin.len());
        let e = validate(&pack(&root, &bin)).unwrap_err();
        assert!(e.contains("image 0 is 2048 x 1, over the 1024 px limit"), "{e}");
    }
    #[test]
    fn accessors_are_validated_before_reading() {
        let (root, bin) = parts();
        for (key, value) in [
            ("count", json!(0)),
            ("count", json!(u64::MAX)),
            ("count", json!(-1)),
            ("componentType", json!(5123)),
            ("type", json!("VEC2")),
            ("byteOffset", json!(u64::MAX)),
            ("bufferView", json!(3)),
        ] {
            let mut r = root.clone();
            r["accessors"][0][key] = value;
            assert!(validate(&pack(&r, &bin)).is_err(), "{key}");
        }
        for value in [json!(0), json!(4), json!(253), json!(u64::MAX)] {
            let mut r = root.clone();
            r["bufferViews"][0]["byteStride"] = value;
            assert!(validate(&pack(&r, &bin)).is_err());
        }
        let mut r = root.clone();
        r["bufferViews"][0]["byteLength"] = json!(12);
        assert!(validate(&pack(&r, &bin)).is_err());
        let mut bad = bin;
        bad[0..4].copy_from_slice(&f32::NAN.to_le_bytes());
        assert!(validate(&pack(&root, &bad)).is_err());
    }
    #[test]
    fn triangle_indices_and_mode_are_checked() {
        let (mut root, mut bin) = parts();
        root["buffers"][0]["byteLength"] = json!(42);
        root["bufferViews"]
            .as_array_mut()
            .unwrap()
            .push(json!({"buffer":0,"byteOffset":36,"byteLength":6}));
        root["accessors"]
            .as_array_mut()
            .unwrap()
            .push(json!({"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}));
        root["meshes"][0]["primitives"][0]["indices"] = json!(1);
        bin.extend([0, 0, 1, 0, 2, 0]);
        validate(&pack(&root, &bin)).unwrap();
        bin[40] = 3;
        assert!(validate(&pack(&root, &bin)).is_err());
        bin[40] = 2;
        root["meshes"][0]["primitives"][0]["mode"] = json!(5);
        assert!(validate(&pack(&root, &bin)).is_err());
    }
    #[test]
    fn transforms_references_images_and_chunks_are_checked() {
        let (mut root, mut bin) = parts();
        root["nodes"] = json!([{"mesh":0,"scale":[1,"bad",1]}]);
        assert!(validate(&pack(&root, &bin)).is_err());
        root.as_object_mut().unwrap().remove("nodes");
        root["meshes"][0]["primitives"][0]["material"] = json!(0);
        root["materials"] = json!([{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]);
        root["textures"] = json!([{"source":0}]);
        root["images"] = json!([{"bufferView":1,"mimeType":"image/png"}]);
        let mut image = b"\x89PNG\r\n\x1a\n".to_vec();
        image.extend(13u32.to_be_bytes());
        image.extend(b"IHDR");
        image.extend(2048u32.to_be_bytes());
        image.extend(1u32.to_be_bytes());
        root["bufferViews"]
            .as_array_mut()
            .unwrap()
            .push(json!({"buffer":0,"byteOffset":36,"byteLength":image.len()}));
        bin.extend(image);
        root["buffers"][0]["byteLength"] = json!(bin.len());
        assert!(validate(&pack(&root, &bin)).is_err());
        for at in [4, 8, 12, 16] {
            let mut bad = TRIANGLE.to_vec();
            bad[at] = 0xff;
            assert!(validate(&bad).is_err());
        }
    }
}
