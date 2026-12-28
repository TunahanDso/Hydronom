//! Minimal glTF 2.0 reader (`.glb`, and `.gltf` with embedded or neighbouring buffers) for user vehicle geometry.
//! It reads static triangles, normals and base colours. The result is a picture: physics never sees it.
use crate::math::*;
use crate::model::Vertex;
use serde_json::Value;
use std::path::Path;

pub const MAX_FILE_BYTES: u64 = 256 * 1024 * 1024;
pub const MAX_TRIANGLES: usize = 1_000_000;

/// Triangles in vehicle axes: x forward, y left, z up. Unscaled.
#[derive(Debug, Clone, PartialEq)]
pub struct ImportedMesh {
    pub vertices: Vec<Vertex>,
    pub min: V3,
    pub max: V3,
    pub warnings: Vec<String>,
}

type Fail<T> = Result<T, String>;

pub fn load(path: &Path) -> Fail<ImportedMesh> {
    let size = std::fs::metadata(path).map_err(|e| format!("{}: {e}", path.display()))?.len();
    if size > MAX_FILE_BYTES {
        return Err(format!("File is larger than {} MB", MAX_FILE_BYTES / 1024 / 1024));
    }
    let bytes = std::fs::read(path).map_err(|e| e.to_string())?;
    let (json, binary) = if bytes.starts_with(b"glTF") { split_glb(&bytes)? } else { (&bytes[..], None) };
    let doc: Value = serde_json::from_slice(json).map_err(|e| format!("Not a glTF document: {e}"))?;
    Reader { doc: &doc, buffers: buffers(&doc, binary, path.parent().unwrap_or(Path::new(".")))?, out: vec![], warnings: vec![] }.read()
}

fn u32_at(b: &[u8], at: usize) -> Fail<usize> {
    b.get(at..at + 4).map(|s| u32::from_le_bytes([s[0], s[1], s[2], s[3]]) as usize).ok_or_else(|| "Truncated file".into())
}

fn split_glb(b: &[u8]) -> Fail<(&[u8], Option<&[u8]>)> {
    if u32_at(b, 4)? != 2 {
        return Err("Only glTF 2.0 files are supported".into());
    }
    let (mut at, mut json, mut binary) = (12, None, None);
    while at + 8 <= b.len() {
        let (len, kind) = (u32_at(b, at)?, u32_at(b, at + 4)?);
        let chunk = b.get(at + 8..(at + 8).saturating_add(len)).ok_or("Truncated GLB chunk")?;
        match kind {
            0x4E4F_534A if json.is_none() => json = Some(chunk),
            0x004E_4942 if binary.is_none() => binary = Some(chunk),
            _ => {}
        }
        at += 8 + len;
    }
    Ok((json.ok_or("GLB has no JSON chunk")?, binary))
}

fn list<'a>(v: &'a Value, name: &str) -> &'a [Value] {
    v[name].as_array().map(Vec::as_slice).unwrap_or(&[])
}

fn index(v: &Value) -> Option<usize> {
    v.as_u64().map(|i| i as usize)
}

fn buffers(doc: &Value, binary: Option<&[u8]>, folder: &Path) -> Fail<Vec<Vec<u8>>> {
    list(doc, "buffers").iter().enumerate().map(|(i, b)| match b["uri"].as_str() {
        None if i == 0 => binary.map(<[u8]>::to_vec).ok_or_else(|| "The binary buffer is missing".into()),
        None => Err("A buffer has no data".into()),
        Some(uri) if uri.starts_with("data:") => decode_base64(uri.split_once(";base64,").ok_or("Unsupported data URI")?.1),
        // A file beside the document. Paths that leave its folder and web addresses are refused.
        Some(uri) if !uri.contains(':') && Path::new(uri).components().all(|c| matches!(c, std::path::Component::Normal(_))) => {
            let file = folder.join(uri);
            match std::fs::metadata(&file) {
                Ok(m) if m.len() <= MAX_FILE_BYTES => std::fs::read(&file).map_err(|e| e.to_string()),
                Ok(_) => Err(format!("{uri} is too large")),
                Err(e) => Err(format!("{uri}: {e}")),
            }
        }
        Some(uri) => Err(format!("Buffer address '{uri}' is not allowed")),
    }).collect()
}

fn decode_base64(text: &str) -> Fail<Vec<u8>> {
    let (mut out, mut hold, mut bits) = (Vec::with_capacity(text.len() * 3 / 4), 0u32, 0);
    for c in text.bytes().filter(|c| *c != b'=') {
        let v = match c {
            b'A'..=b'Z' => c - b'A',
            b'a'..=b'z' => c - b'a' + 26,
            b'0'..=b'9' => c - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            _ => return Err("Invalid base64 data".into()),
        };
        hold = hold << 6 | v as u32;
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((hold >> bits) as u8);
        }
    }
    Ok(out)
}

struct Reader<'a> {
    doc: &'a Value,
    buffers: Vec<Vec<u8>>,
    out: Vec<Vertex>,
    warnings: Vec<String>,
}

impl Reader<'_> {
    fn read(mut self) -> Fail<ImportedMesh> {
        if self.doc["asset"]["version"].as_str().map_or(true, |v| !v.starts_with("2.")) {
            return Err("Only glTF 2.0 files are supported".into());
        }
        if let Some(e) = list(self.doc, "extensionsRequired").first() {
            return Err(format!("The file needs the unsupported extension {e}"));
        }
        if !list(self.doc, "images").is_empty() {
            self.warn("Textures are not drawn; base colours are used.");
        }
        if !list(self.doc, "animations").is_empty() || !list(self.doc, "skins").is_empty() {
            self.warn("Animations and skins are ignored.");
        }
        let nodes = list(self.doc, "nodes");
        let scene = &list(self.doc, "scenes").get(index(&self.doc["scene"]).unwrap_or(0)).cloned().unwrap_or(Value::Null);
        let roots: Vec<usize> = if scene.is_null() { (0..nodes.len()).collect() } else { list(scene, "nodes").iter().filter_map(index).collect() };
        for r in roots {
            self.node(r, &IDENTITY, 0)?;
        }
        if self.out.is_empty() {
            return Err("The file has no triangles".into());
        }
        let (mut min, mut max) = ([f32::MAX; 3], [f32::MIN; 3]);
        for v in &self.out {
            for k in 0..3 {
                min[k] = min[k].min(v[k]);
                max[k] = max[k].max(v[k]);
            }
        }
        if (0..3).any(|k| !min[k].is_finite() || !max[k].is_finite()) {
            return Err("The geometry has invalid coordinates".into());
        }
        Ok(ImportedMesh { vertices: self.out, min, max, warnings: self.warnings })
    }

    fn warn(&mut self, text: &str) {
        if !self.warnings.iter().any(|w| w == text) {
            self.warnings.push(text.into());
        }
    }

    fn node(&mut self, i: usize, parent: &Mat4, depth: usize) -> Fail<()> {
        let n = list(self.doc, "nodes").get(i).ok_or("Invalid node index")?.clone();
        if depth > 64 {
            return Err("The node tree is too deep".into());
        }
        let m = mul(parent, &node_matrix(&n));
        if let Some(mesh) = index(&n["mesh"]) {
            let mesh = list(self.doc, "meshes").get(mesh).ok_or("Invalid mesh index")?.clone();
            for p in list(&mesh, "primitives") {
                self.primitive(p, &m)?;
            }
        }
        for c in list(&n, "children").iter().filter_map(index) {
            self.node(c, &m, depth + 1)?;
        }
        Ok(())
    }

    fn primitive(&mut self, p: &Value, m: &Mat4) -> Fail<()> {
        if p["mode"].as_u64().unwrap_or(4) != 4 {
            self.warn("Lines, points and strips are ignored.");
            return Ok(());
        }
        let position = self.floats(index(&p["attributes"]["POSITION"]).ok_or("A mesh has no positions")?)?;
        let normal = match index(&p["attributes"]["NORMAL"]) {
            Some(a) => Some(self.floats(a)?).filter(|n| n.len() == position.len()),
            None => None,
        };
        let order = match index(&p["indices"]) {
            Some(a) => self.indices(a)?,
            None => (0..position.len()).collect(),
        };
        if self.out.len() / 3 + order.len() / 3 > MAX_TRIANGLES {
            return Err(format!("More than {MAX_TRIANGLES} triangles"));
        }
        let material = index(&p["material"]).and_then(|i| list(self.doc, "materials").get(i)).map(|m| &m["pbrMetallicRoughness"]);
        let factor = |name: &str, i: usize, other: f64| material.and_then(|m| if i < 9 { m[name].get(i) } else { m.get(name) }).and_then(Value::as_f64).unwrap_or(other) as f32;
        // Factors are linear and vertex colours are display referred.
        let c = [0, 1, 2].map(|k| factor("baseColorFactor", k, 0.8).clamp(0., 1.).powf(1. / 2.2));
        let gloss = 1. - factor("roughnessFactor", 9, 0.6).clamp(0., 1.);
        // A mirrored node reverses the winding.
        let mirrored = dot(cross(transform_dir(m, [1., 0., 0.]), transform_dir(m, [0., 1., 0.])), transform_dir(m, [0., 0., 1.])) < 0.;
        for t in order.chunks_exact(3) {
            let mut p3 = [[0.; 3]; 3];
            for (k, i) in t.iter().enumerate() {
                p3[k] = to_body(transform_point(m, *position.get(*i).ok_or("Vertex index out of range")?));
            }
            if mirrored {
                p3.swap(1, 2);
            }
            let face = cross(sub(p3[1], p3[0]), sub(p3[2], p3[0]));
            if length(face) < 1e-14 {
                continue;
            }
            let face = normalize(face);
            for k in 0..3 {
                let source = t[if mirrored { [0, 2, 1][k] } else { k }];
                let mut n = normal.as_ref().map_or(face, |n| normalize(to_body(transform_dir(m, n[source]))));
                if dot(n, face) < 0. {
                    n = scale(n, -1.);
                }
                self.out.push([p3[k][0], p3[k][1], p3[k][2], n[0], n[1], n[2], c[0], c[1], c[2], gloss]);
            }
        }
        Ok(())
    }

    /// Byte slices of an accessor's elements.
    fn elements(&self, accessor: usize, width: usize) -> Fail<(usize, Vec<&[u8]>)> {
        let a = list(self.doc, "accessors").get(accessor).ok_or("Invalid accessor index")?;
        if !a["sparse"].is_null() {
            return Err("Sparse accessors are not supported".into());
        }
        let v = list(self.doc, "bufferViews").get(index(&a["bufferView"]).ok_or("An accessor has no data")?).ok_or("Invalid buffer view")?;
        let data = self.buffers.get(index(&v["buffer"]).ok_or("Invalid buffer index")?).ok_or("Invalid buffer index")?;
        let kind = a["componentType"].as_u64().unwrap_or(0) as usize;
        let size = match kind { 5121 => 1, 5123 => 2, 5125 | 5126 => 4, _ => return Err("Unsupported component type".into()) } * width;
        let stride = index(&v["byteStride"]).unwrap_or(size).max(1);
        let start = index(&v["byteOffset"]).unwrap_or(0).saturating_add(index(&a["byteOffset"]).unwrap_or(0));
        let count = index(&a["count"]).ok_or("An accessor has no count")?;
        if count > data.len() || start.saturating_add(count.saturating_sub(1).saturating_mul(stride)).saturating_add(size) > data.len() {
            return Err("An accessor reads past its buffer".into());
        }
        Ok((kind, (0..count).map(|i| &data[start + i * stride..start + i * stride + size]).collect()))
    }

    fn floats(&self, accessor: usize) -> Fail<Vec<V3>> {
        if list(self.doc, "accessors").get(accessor).and_then(|a| a["type"].as_str()) != Some("VEC3") {
            return Err("Positions and normals must be VEC3".into());
        }
        let (kind, rows) = self.elements(accessor, 3)?;
        if kind != 5126 {
            return Err("Quantized vertices are not supported".into());
        }
        Ok(rows.into_iter().map(|b| [0, 4, 8].map(|o| f32::from_le_bytes([b[o], b[o + 1], b[o + 2], b[o + 3]]))).collect())
    }

    fn indices(&self, accessor: usize) -> Fail<Vec<usize>> {
        let (kind, rows) = self.elements(accessor, 1)?;
        if kind == 5126 {
            return Err("Indices must be integers".into());
        }
        Ok(rows.into_iter().map(|b| b.iter().rev().fold(0usize, |v, x| v << 8 | *x as usize)).collect())
    }
}

/// glTF is y up, z forward and x left. Vehicles are x forward, y left and z up. This is a pure rotation.
fn to_body(v: V3) -> V3 {
    [v[2], v[0], v[1]]
}

fn node_matrix(n: &Value) -> Mat4 {
    let read = |name: &str, i: usize, other: f64| n[name].get(i).and_then(Value::as_f64).unwrap_or(other) as f32;
    if n["matrix"].is_array() {
        return [0, 1, 2, 3].map(|c| [0, 1, 2, 3].map(|r| read("matrix", c * 4 + r, if c == r { 1. } else { 0. })));
    }
    let (x, y, z, w) = (read("rotation", 0, 0.), read("rotation", 1, 0.), read("rotation", 2, 0.), read("rotation", 3, 1.));
    let s = [read("scale", 0, 1.), read("scale", 1, 1.), read("scale", 2, 1.)];
    let axes = [
        [1. - 2. * (y * y + z * z), 2. * (x * y + z * w), 2. * (x * z - y * w)],
        [2. * (x * y - z * w), 1. - 2. * (x * x + z * z), 2. * (y * z + x * w)],
        [2. * (x * z + y * w), 2. * (y * z - x * w), 1. - 2. * (x * x + y * y)],
    ];
    let column = |k: usize| [axes[k][0] * s[k], axes[k][1] * s[k], axes[k][2] * s[k], 0.];
    [column(0), column(1), column(2), [read("translation", 0, 0.), read("translation", 1, 0.), read("translation", 2, 0.), 1.]]
}

#[cfg(test)]
pub mod tests {
    use super::*;

    /// One quad in the glTF ground plane: 2 m along z (forward), 1 m along x (left), raised to y = 0.5 by its node.
    pub fn sample_glb() -> Vec<u8> {
        let mut data = vec![];
        for p in [[0f32, 0., 0.], [0., 0., 2.], [1., 0., 2.], [1., 0., 0.]] {
            p.iter().for_each(|v| data.extend(v.to_le_bytes()));
        }
        [0u16, 1, 2, 0, 2, 3].iter().for_each(|i| data.extend(i.to_le_bytes()));
        let mut json = format!(
            r#"{{"asset":{{"version":"2.0"}},"scene":0,"scenes":[{{"nodes":[0]}}],"nodes":[{{"mesh":0,"translation":[0,0.5,0]}}],
            "meshes":[{{"primitives":[{{"attributes":{{"POSITION":0}},"indices":1,"material":0}}]}}],"materials":[{{"pbrMetallicRoughness":{{"baseColorFactor":[1,0,0,1]}}}}],
            "accessors":[{{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"}},{{"bufferView":1,"componentType":5123,"count":6,"type":"SCALAR"}}],
            "bufferViews":[{{"buffer":0,"byteLength":48}},{{"buffer":0,"byteOffset":48,"byteLength":12}}],"buffers":[{{"byteLength":{}}}]}}"#,
            data.len()
        ).into_bytes();
        while json.len() % 4 != 0 {
            json.push(b' ');
        }
        let mut out = b"glTF".to_vec();
        out.extend(2u32.to_le_bytes());
        out.extend(((12 + 8 + json.len() + 8 + data.len()) as u32).to_le_bytes());
        for (kind, chunk) in [(0x4E4F_534Au32, &json), (0x004E_4942, &data)] {
            out.extend((chunk.len() as u32).to_le_bytes());
            out.extend(kind.to_le_bytes());
            out.extend(chunk);
        }
        out
    }

    fn with_file<T>(name: &str, bytes: &[u8], body: impl FnOnce(&Path) -> T) -> T {
        let file = std::env::temp_dir().join(format!("hydronom-{}-{name}", std::process::id()));
        std::fs::write(&file, bytes).unwrap();
        let result = body(&file);
        std::fs::remove_file(&file).unwrap();
        result
    }

    #[test]
    fn reads_triangles_into_vehicle_axes_with_node_transform_and_colour() {
        let mesh = with_file("ok.glb", &sample_glb(), load).unwrap();
        assert_eq!(mesh.vertices.len(), 6);
        assert_eq!((mesh.min, mesh.max), ([0., 0., 0.5], [2., 1., 0.5]));
        assert!(mesh.vertices.iter().all(|v| v[6] > 0.9 && v[7] < 0.1 && v[5].abs() > 0.99));
    }

    #[test]
    fn rejects_damaged_or_unsupported_files_with_a_reason() {
        let good = sample_glb();
        assert!(with_file("cut.glb", &good[..good.len() - 20], load).is_err());
        assert!(with_file("text.gltf", b"hello", load).unwrap_err().contains("glTF"));
        let outside = br#"{"asset":{"version":"2.0"},"buffers":[{"uri":"../secret.bin","byteLength":4}]}"#;
        assert!(with_file("outside.gltf", outside, load).unwrap_err().contains("not allowed"));
        let draco = br#"{"asset":{"version":"2.0"},"extensionsRequired":["KHR_draco_mesh_compression"]}"#;
        assert!(with_file("draco.gltf", draco, load).unwrap_err().contains("draco"));
        assert!(with_file("empty.gltf", br#"{"asset":{"version":"2.0"}}"#, load).unwrap_err().contains("no triangles"));
    }

    #[test]
    fn base64_matches_known_text() {
        assert_eq!(decode_base64("SHlkcm9ub20=").unwrap(), b"Hydronom");
        assert!(decode_base64("a*b").is_err());
    }
}
