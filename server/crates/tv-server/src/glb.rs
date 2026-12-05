//! Structural validation of the GLB subset the client can draw. All ranges are
//! checked before reading, and both JSON and node traversal have bounded depth.
use serde_json::Value;

const MAX_DEPTH: usize = 64;
const MAX_NODES: usize = 4096;
const JSON: u32 = 0x4e4f534a;
const BIN: u32 = 0x004e4942;
type Result<T> = std::result::Result<T, String>;

fn bad() -> String {
    "the GLB has invalid or unsupported structure".into()
}
fn uint(v: &Value) -> Result<usize> {
    v.as_u64().and_then(|n| usize::try_from(n).ok()).ok_or_else(bad)
}
fn field(v: &Value, key: &str) -> Result<usize> {
    uint(v.get(key).ok_or_else(bad)?)
}
fn offset(v: &Value, key: &str, default: usize) -> Result<usize> {
    v.get(key).map(uint).unwrap_or(Ok(default))
}
fn list<'a>(v: &'a Value, key: &str) -> Result<&'a [Value]> {
    v.get(key).and_then(Value::as_array).map(Vec::as_slice).ok_or_else(bad)
}
fn item<'a>(v: &'a Value, key: &str, index: usize) -> Result<&'a Value> {
    list(v, key)?.get(index).filter(|x| x.is_object()).ok_or_else(bad)
}
fn u32_at(b: &[u8], at: usize) -> Result<u32> {
    Ok(u32::from_le_bytes(b.get(at..at + 4).ok_or_else(bad)?.try_into().unwrap()))
}
fn json_depth(v: &Value, depth: usize) -> Result<()> {
    if depth > MAX_DEPTH {
        return Err("the GLB JSON exceeds 64 nesting levels".into());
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
fn transform(node: &Value) -> Result<()> {
    for (key, count) in [("matrix", 16), ("translation", 3), ("rotation", 4), ("scale", 3)] {
        if let Some(v) = node.get(key) {
            let a = v.as_array().ok_or_else(bad)?;
            if a.len() != count
                || a.iter().any(|x| !x.as_f64().is_some_and(|f| (f as f32).is_finite()))
            {
                return Err(bad());
            }
        }
    }
    if node.get("matrix").is_some()
        && ["translation", "rotation", "scale"].iter().any(|k| node.get(k).is_some())
    {
        return Err(bad());
    }
    Ok(())
}
fn visit(nodes: &[Value], i: usize, depth: usize, state: &mut [u8]) -> Result<()> {
    if depth > MAX_DEPTH || state[i] == 1 {
        return Err("the GLB node graph is cyclic or too deep".into());
    }
    if state[i] == 2 {
        return Ok(());
    }
    state[i] = 1;
    if nodes[i].get("children").is_some() {
        for child in list(&nodes[i], "children")? {
            visit(nodes, uint(child)?, depth + 1, state)?;
        }
    }
    state[i] = 2;
    Ok(())
}
fn mesh(root: &Value) -> Result<usize> {
    let Some(nodes) = root.get("nodes") else { return Ok(0) };
    let nodes = nodes.as_array().ok_or_else(bad)?;
    if nodes.len() > MAX_NODES {
        return Err("the GLB exceeds 4096 nodes".into());
    }
    let mut parents = vec![false; nodes.len()];
    for node in nodes {
        if !node.is_object() {
            return Err(bad());
        }
        transform(node)?;
        if node.get("mesh").is_some() {
            item(root, "meshes", field(node, "mesh")?)?;
        }
        if node.get("children").is_some() {
            for child in list(node, "children")? {
                let parent = parents.get_mut(uint(child)?).ok_or_else(bad)?;
                if *parent {
                    return Err("the GLB repeats a child node".into());
                }
                *parent = true;
            }
        }
    }
    let mut state = vec![0; nodes.len()];
    for i in (0..nodes.len()).filter(|&i| !parents[i]) {
        visit(nodes, i, 1, &mut state)?;
    }
    if state.contains(&0) {
        return Err("the GLB node graph is cyclic".into());
    }
    let roots = if root.get("scenes").is_some() {
        let scene = item(root, "scenes", offset(root, "scene", 0)?)?;
        let mut seen = vec![false; nodes.len()];
        let mut roots = Vec::new();
        for node in list(scene, "nodes")? {
            let i = uint(node)?;
            if i >= nodes.len() || seen[i] || parents[i] {
                return Err(bad());
            }
            seen[i] = true;
            roots.push(i);
        }
        roots
    } else {
        (0..nodes.len()).filter(|&i| !parents[i]).collect()
    };
    let mut pending: Vec<_> = roots.into_iter().rev().collect();
    while let Some(i) = pending.pop() {
        if nodes[i].get("mesh").is_some() {
            return field(&nodes[i], "mesh");
        }
        if nodes[i].get("children").is_some() {
            for child in list(&nodes[i], "children")?.iter().rev() {
                pending.push(uint(child)?);
            }
        }
    }
    Ok(0)
}

struct Reader<'a> {
    root: &'a Value,
    bin: &'a [u8],
}
impl<'a> Reader<'a> {
    fn view(&self, i: usize) -> Result<(usize, usize)> {
        let view = item(self.root, "bufferViews", i)?;
        if field(view, "buffer")? != 0 {
            return Err(bad());
        }
        let (start, length) = (offset(view, "byteOffset", 0)?, field(view, "byteLength")?);
        let end = start.checked_add(length).ok_or_else(bad)?;
        if length == 0 || end > self.bin.len() {
            return Err(bad());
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
        let component = field(acc, "componentType")?;
        let size = match (indices, component) {
            (false, 5126) | (true, 5125) => 4,
            (true, 5123) => 2,
            (true, 5121) => 1,
            _ => return Err(bad()),
        };
        let kind = match width {
            1 => "SCALAR",
            2 => "VEC2",
            _ => "VEC3",
        };
        if acc.get("type").and_then(Value::as_str) != Some(kind)
            || acc.get("sparse").is_some()
            || acc.get("normalized").is_some_and(|v| v != false)
        {
            return Err(bad());
        }
        let count = field(acc, "count")?;
        let view_index = field(acc, "bufferView")?;
        let (base, end) = self.view(view_index)?;
        let element = width * size;
        let view = item(self.root, "bufferViews", view_index)?;
        let stride = offset(view, "byteStride", element)?;
        let start = base.checked_add(offset(acc, "byteOffset", 0)?).ok_or_else(bad)?;
        let bytes = count
            .checked_sub(1)
            .and_then(|n| n.checked_mul(stride))
            .and_then(|n| n.checked_add(element))
            .ok_or_else(bad)?;
        if stride < element
            || stride > 252
            || stride % size != 0
            || start % size != 0
            || start.checked_add(bytes).is_none_or(|n| n > end)
        {
            return Err(bad());
        }
        Ok((start, stride, count, size))
    }
    fn vectors(&self, i: usize, width: usize) -> Result<usize> {
        let (start, stride, count, _) = self.accessor(i, width, false)?;
        for n in 0..count {
            for c in 0..width {
                let at = start + n * stride + c * 4;
                if !f32::from_le_bytes(self.bin[at..at + 4].try_into().unwrap()).is_finite() {
                    return Err(bad());
                }
            }
        }
        Ok(count)
    }
    fn primitive(&self, mesh: usize) -> Result<()> {
        let mesh = item(self.root, "meshes", mesh)?;
        let prim = list(mesh, "primitives")?.first().ok_or_else(bad)?;
        if offset(prim, "mode", 4)? != 4 {
            return Err("the GLB primitive is not triangles".into());
        }
        let attrs = prim.get("attributes").filter(|v| v.is_object()).ok_or_else(bad)?;
        let vertices = self.vectors(field(attrs, "POSITION")?, 3)?;
        for (key, width) in [("NORMAL", 3), ("TEXCOORD_0", 2)] {
            if attrs.get(key).is_some() && self.vectors(field(attrs, key)?, width)? != vertices {
                return Err(bad());
            }
        }
        if prim.get("indices").is_some() {
            let (start, stride, count, size) = self.accessor(field(prim, "indices")?, 1, true)?;
            if count % 3 != 0 {
                return Err(bad());
            }
            for i in 0..count {
                let at = start + i * stride;
                let index = match size {
                    1 => self.bin[at] as u32,
                    2 => u16::from_le_bytes(self.bin[at..at + 2].try_into().unwrap()) as u32,
                    _ => u32_at(self.bin, at)?,
                };
                if index as usize >= vertices {
                    return Err(bad());
                }
            }
        } else if vertices < 3 || vertices % 3 != 0 {
            return Err(bad());
        }
        if prim.get("material").is_some() {
            let mat = item(self.root, "materials", field(prim, "material")?)?;
            if let Some(pbr) = mat.get("pbrMetallicRoughness") {
                if !pbr.is_object() {
                    return Err(bad());
                }
                if let Some(tex) = pbr.get("baseColorTexture") {
                    let tex = item(self.root, "textures", field(tex, "index")?)?;
                    let image = item(self.root, "images", field(tex, "source")?)?;
                    let (start, end) = self.view(field(image, "bufferView")?)?;
                    let (_, w, h) = crate::assets::image_size(&self.bin[start..end])?;
                    if w == 0 || h == 0 || w > 1024 || h > 1024 {
                        return Err(bad());
                    }
                }
            }
        }
        Ok(())
    }
}

pub(crate) fn validate(data: &[u8]) -> Result<()> {
    if data.len() < 28
        || &data[..4] != b"glTF"
        || u32_at(data, 4)? != 2
        || u32_at(data, 8)? as usize != data.len()
    {
        return Err(bad());
    }
    let mut chunks = Vec::new();
    let mut at = 12;
    for kind in [JSON, BIN] {
        let len = u32_at(data, at)? as usize;
        if u32_at(data, at + 4)? != kind || !len.is_multiple_of(4) {
            return Err(bad());
        }
        at += 8;
        let end = at.checked_add(len).ok_or_else(bad)?;
        chunks.push(data.get(at..end).ok_or_else(bad)?);
        at = end;
    }
    if at != data.len() {
        return Err(bad());
    }
    let root: Value =
        serde_json::from_slice(chunks[0]).map_err(|e| format!("invalid GLB JSON: {e}"))?;
    json_depth(&root, 0)?;
    if root.get("asset").and_then(|a| a.get("version")).and_then(Value::as_str) != Some("2.0") {
        return Err(bad());
    }
    let buffers = list(&root, "buffers")?;
    if buffers.len() != 1 || buffers[0].get("uri").is_some() {
        return Err(bad());
    }
    let len = field(&buffers[0], "byteLength")?;
    if len > chunks[1].len() || chunks[1].len() - len > 3 {
        return Err(bad());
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
        let mut json = serde_json::to_vec(root).unwrap();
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
