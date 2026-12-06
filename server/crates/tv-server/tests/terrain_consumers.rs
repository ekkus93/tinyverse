//! The terrain as every consumer must see it (SPEC 23, review repairs 5 and 6). The canonical runtime terrain of
//! three maps, the bytes they are served as, and the heights at fixed probe points are kept in
//! `tests/fixtures/repairs/terrain-consumers.json`. This suite checks the runtime against that file; the Unity
//! EditMode and agent suites check their own sampling, meshes and colliders against the same file.
//!
//! Regenerate the file with `cargo test -p tv-server --test terrain_consumers -- --ignored write_` after an
//! intended change to the format or the sampling, and review the diff.

use std::path::PathBuf;

use serde_json::{Value, json};
use tv_server::terrain;
use tv_world::Terrain;

const FIXTURE: &str = "tests/fixtures/repairs/terrain-consumers.json";

/// The maps the fixture covers: a clipped map with mixed cells and both ends clipped, a constant map clipped to
/// its ceiling, and an ordinary hill map inside its bounds.
fn cases() -> Vec<(&'static str, Terrain, f32, f32)> {
    let clipped: Vec<f32> = (0..17 * 17)
        .map(|k| {
            let (i, j) = ((k % 17) as f32, (k / 17) as f32);
            6.0 * (i * 0.8).sin() * (j * 0.6).cos() + 4.0 + ((k * 7) % 5) as f32 * 0.5
        })
        .collect();
    let constant = vec![7.5; 5 * 5];
    let hills: Vec<f32> = (0..17 * 17)
        .map(|k| {
            let (i, j) = ((k % 17) as f32, (k / 17) as f32);
            3.0 + 2.5 * (i * 0.5).sin() + 2.0 * (j * 0.45).cos()
        })
        .collect();
    vec![
        ("clipped", Terrain::new("t", 17, 32.0, clipped).unwrap(), -1.5, 3.0),
        ("constant", Terrain::new("t", 5, 8.0, constant).unwrap(), 0.0, 3.0),
        ("hills", Terrain::new("t", 17, 16.0, hills).unwrap(), -2.0, 14.0),
    ]
}

/// Probe points: samples; the middle of every horizontal and vertical cell edge; the middle of every cell (on the
/// diagonal); a point well inside each of the two triangles of every cell (the one the diagonal leaves below and
/// the one above it, so a consumer that splits cells along the other diagonal or uses one triangle's plane for
/// both is caught); pseudo-random points inside the square, and points outside it.
fn probes(size: f32, n: usize) -> Vec<(f32, f32)> {
    let s = size / (n - 1) as f32;
    let at = |i: f32, j: f32| (-size * 0.5 + i * s, -size * 0.5 + j * s);
    let mut out = Vec::new();
    for j in 0..n {
        for i in 0..n {
            out.push(at(i as f32, j as f32));
        }
    }
    for j in 0..n {
        for i in 0..n - 1 {
            out.push(at(i as f32 + 0.5, j as f32)); // middle of a horizontal edge (along x)
        }
    }
    for j in 0..n - 1 {
        for i in 0..n {
            out.push(at(i as f32, j as f32 + 0.5)); // middle of a vertical edge (along z)
        }
    }
    for j in 0..n - 1 {
        for i in 0..n - 1 {
            let (i, j) = (i as f32, j as f32);
            out.push(at(i + 0.5, j + 0.5)); // on the diagonal
            out.push(at(i + 0.75, j + 0.25)); // triangle (i,j) (i+1,j) (i+1,j+1): fu > fv
            out.push(at(i + 0.25, j + 0.75)); // triangle (i,j) (i,j+1) (i+1,j+1): fu < fv
        }
    }
    let mut x = 0.371_f32;
    for k in 0..40 {
        x = (x * 7.31 + 0.61).fract();
        let y = (x * 3.17 + k as f32 * 0.013).fract();
        out.push(((x - 0.5) * size * 0.98, (y - 0.5) * size * 0.98));
    }
    out.extend([(-size, -size), (size, 0.0), (0.0, size * 1.5), (size * 0.6, -size * 0.7)]);
    // Positions to 0.1 mm, so the file reads back as the same points.
    out.into_iter().map(|(x, z)| ((x * 1e4).round() / 1e4, (z * 1e4).round() / 1e4)).collect()
}

fn build() -> Value {
    let cases: Vec<Value> = cases()
        .into_iter()
        .map(|(name, stored, low, high)| {
            let size = stored.size();
            let n = stored.samples();
            // As the server does at start-up: the stored bytes are decoded, then made canonical.
            let stored_bytes = stored.encode();
            let decoded = Terrain::decode(name, &stored_bytes, size).unwrap();
            let (runtime, served) = terrain::canonical(decoded, low, high).unwrap();
            let points: Vec<Value> = probes(size, n)
                .into_iter()
                .map(|(x, z)| {
                    json!([x, z, (f64::from(runtime.height_at(x, z)) * 1e6).round() / 1e6])
                })
                .collect();
            json!({
                "name": name,
                "size": size,
                "bounds": [low, high],
                "stored": hex::encode(stored_bytes),
                "served": hex::encode(served),
                "probes": points,
            })
        })
        .collect();
    json!({ "cases": cases })
}

fn fixture_path() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join(FIXTURE)
}

#[test]
#[ignore = "writes the shared fixture; run by hand after an intended change"]
fn write_terrain_consumer_fixture() {
    let text = serde_json::to_string_pretty(&build()).unwrap() + "\n";
    std::fs::write(fixture_path(), text).unwrap();
}

#[test]
fn the_runtime_terrain_gives_the_fixtures_heights_and_bytes() {
    let text = std::fs::read_to_string(fixture_path()).expect("the terrain consumer fixture");
    let file: Value = serde_json::from_str(&text).unwrap();
    for case in file["cases"].as_array().unwrap() {
        let name = case["name"].as_str().unwrap();
        let size = case["size"].as_f64().unwrap() as f32;
        let (low, high) = (
            case["bounds"][0].as_f64().unwrap() as f32,
            case["bounds"][1].as_f64().unwrap() as f32,
        );
        let stored = hex::decode(case["stored"].as_str().unwrap()).unwrap();
        let stored = Terrain::decode(name, &stored, size).unwrap();
        let (runtime, served) = terrain::canonical(stored, low, high).unwrap();
        assert_eq!(hex::encode(&served), case["served"].as_str().unwrap(), "{name}: served bytes");
        let decoded = Terrain::decode(name, &served, size).unwrap();
        for point in case["probes"].as_array().unwrap() {
            let (x, z, h) = (
                point[0].as_f64().unwrap() as f32,
                point[1].as_f64().unwrap() as f32,
                point[2].as_f64().unwrap() as f32,
            );
            // 1e-5: the fixture stores heights rounded to 1e-6, and the runtime and the writer run the same f32
            // code on the same bytes, so the only difference is that rounding (5e-7) plus one f32 ulp at the
            // largest height here (about 1e-6 near 10 m).
            assert!((runtime.height_at(x, z) - h).abs() <= 1e-5, "{name}: runtime at {x}, {z}");
            assert_eq!(
                decoded.height_at(x, z),
                runtime.height_at(x, z),
                "{name}: served at {x}, {z}"
            );
        }
    }
}
