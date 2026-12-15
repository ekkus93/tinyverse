//! Terrain (SPEC 23) on the host: the `terrain` commands, a template with hills, the terrain in `WorldInfo` and
//! fetched as an asset, and uploads that would pass for terrain refused.

mod common;

use std::process::{Command, Output};

use common::*;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::config::{WorldDir, WorldFile};
use tv_world::{TERRAIN_CONTENT_TYPE, Terrain};

const BIN: &str = env!("CARGO_BIN_EXE_tinyverse-server");

fn run(args: &[&str]) -> Output {
    Command::new(BIN).env_remove("RUST_LOG").args(args).output().unwrap()
}

fn ok(out: &Output) -> String {
    assert!(out.status.success(), "failed: {}", String::from_utf8_lossy(&out.stderr));
    String::from_utf8_lossy(&out.stdout).into_owned()
}

fn terrain_name(world: &TestWorld) -> String {
    WorldFile::load(&WorldDir::new(world.path())).unwrap().terrain
}

/// A greyscale PNG `w` by `h` pixels, 16 bits, with the grey level of pixel (x, y) (row 0 at the top) from `f`.
fn png16(w: u32, h: u32, f: impl Fn(u32, u32) -> u16) -> Vec<u8> {
    let mut out = Vec::new();
    let mut encoder = png::Encoder::new(&mut out, w, h);
    encoder.set_color(png::ColorType::Grayscale);
    encoder.set_depth(png::BitDepth::Sixteen);
    let mut writer = encoder.write_header().unwrap();
    let data: Vec<u8> = (0..h)
        .flat_map(|y| (0..w).map(move |x| (x, y)))
        .flat_map(|(x, y)| f(x, y).to_be_bytes())
        .collect();
    writer.write_image_data(&data).unwrap();
    writer.finish().unwrap();
    out
}

async fn asset(s: &mut Session, name: &str) -> Result<Vec<u8>, v1::Error> {
    let seq = s.send(C::AssetGet(v1::AssetGet { name: name.into() })).await;
    let msg = s
        .recv_where("AssetData or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::AssetData(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::AssetData(a)) => Ok(a.data),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

async fn put(s: &mut Session, name: &str, data: Vec<u8>) -> Result<(), v1::Error> {
    let seq = s.send(C::AssetPut(v1::AssetPut { name: name.into(), data })).await;
    let msg = s
        .recv_where("Ack or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::Ack(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::Ack(_)) => Ok(()),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

#[tokio::test]
async fn a_world_from_the_hills_template_has_terrain_that_clients_fetch() {
    let world = TestWorld::init("hills", |_| {});
    assert_eq!(terrain_name(&world), "terrain");
    let server = world.start().await;
    let mut a = join(&server, "walker").await;
    let info = a.welcome.world.clone().expect("world info");
    assert_eq!(info.terrain, "terrain");
    let bytes = asset(&mut a, "terrain").await.expect("the terrain asset");
    let terrain = Terrain::decode("terrain", &bytes, info.ground_size).expect("a terrain");
    let (low, high) = terrain.range();
    assert!(low >= 0.0 && high > 5.0 && high <= 14.0, "hills up to 14 m: {low}..{high}");
    assert_eq!(terrain.height_at(0.0, 0.0), 0.0, "the meadow is flat");

    // Builders cannot upload terrain, nor replace the world's terrain with anything else.
    let e = put(&mut a, "mine", bytes.clone()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let png = png16(4, 4, |_, _| 0);
    let e = put(&mut a, "terrain", png).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::PermissionDenied);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_world_without_terrain_says_so() {
    let world = TestWorld::new();
    let server = world.start().await;
    let a = join(&server, "walker").await;
    assert_eq!(a.welcome.world.clone().unwrap().terrain, "");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_world_naming_terrain_it_does_not_have_does_not_start() {
    let world = TestWorld::with(|f| f.terrain = "nowhere".into());
    let err = tv_server::start(world.path(), "127.0.0.1:0".parse().unwrap(), Default::default())
        .await
        .err()
        .expect("refused");
    assert!(format!("{err:#}").contains("nowhere"), "{err:#}");
}

#[test]
fn terrain_generate_import_and_clear() {
    let world = TestWorld::new();
    let dir = world.path().to_str().unwrap();

    let said = ok(&run(&[
        "terrain", "generate", dir, "--seed", "9", "--height", "6", "--name", "rolling",
    ]));
    assert!(said.contains("\"rolling\""), "{said}");
    assert_eq!(terrain_name(&world), "rolling");
    let stored = world.store().load_assets().unwrap();
    let rolling = stored.iter().find(|a| a.name == "rolling").expect("stored");
    assert_eq!(rolling.content_type, TERRAIN_CONTENT_TYPE);

    // A ramp picture: black on the left, white on the right, so the ground rises along +x from 2 m to 12 m.
    let picture = png16(65, 33, |x, _| (x * 65535 / 64) as u16);
    let file = world.path().join("ramp.png");
    std::fs::write(&file, picture).unwrap();
    ok(&run(&["terrain", "import", dir, file.to_str().unwrap(), "--height", "10", "--base", "2"]));
    assert_eq!(terrain_name(&world), "terrain");
    let stored = world.store().load_assets().unwrap();
    let data = &stored.iter().find(|a| a.name == "terrain").expect("stored").data;
    let t = Terrain::decode("terrain", data, 256.0).unwrap();
    assert_eq!(t.samples(), 65, "no more samples than the picture has");
    assert!((t.height_at(-128.0, 0.0) - 2.0).abs() < 0.01);
    assert!((t.height_at(128.0, 0.0) - 12.0).abs() < 0.01);
    assert!((t.height_at(0.0, 50.0) - 7.0).abs() < 0.05);

    // Up the picture is +z: a picture white at the top rises along +z.
    let picture = png16(9, 9, |_, y| ((8 - y) * 65535 / 8) as u16);
    std::fs::write(&file, picture).unwrap();
    ok(&run(&["terrain", "import", dir, file.to_str().unwrap(), "--height", "4"]));
    let stored = world.store().load_assets().unwrap();
    let data = &stored.iter().find(|a| a.name == "terrain").unwrap().data;
    let t = Terrain::decode("terrain", data, 256.0).unwrap();
    assert!(t.height_at(0.0, 128.0) > 3.9 && t.height_at(0.0, -128.0) < 0.1);

    let said = ok(&run(&["terrain", "clear", dir]));
    assert!(said.contains("flat"), "{said}");
    assert_eq!(terrain_name(&world), "");

    let refused = run(&["terrain", "generate", dir, "--name", "Not OK"]);
    assert!(!refused.status.success());
    let refused = run(&["terrain", "import", dir, "/no/such.png", "--height", "3"]);
    assert!(!refused.status.success());
}

/// The repairs' F5 case (SPEC repairs 6): a 10 m map under a 3 m ceiling. Every client gets the 3 m surface, the
/// stored map keeps its 10 m, and widening the bounds on a later start brings the original heights back.
#[tokio::test]
async fn a_terrain_above_the_bounds_is_served_at_the_bounds_until_they_widen() {
    let stored = Terrain::new("t", 5, 256.0, vec![10.0; 25]).unwrap().encode();
    let world = TestWorld::with(|f| {
        f.terrain = "t".into();
        f.ground_size = 256.0;
        f.bounds.max = [128.0, 3.0, 128.0];
    });
    world.store().save_asset("t", "", TERRAIN_CONTENT_TYPE, &stored).unwrap();

    let server = world.start().await;
    let mut a = join(&server, "walker").await;
    let served = asset(&mut a, "t").await.expect("the terrain asset");
    let map = Terrain::decode("t", &served, 256.0).expect("a terrain");
    assert_eq!(map.range(), (3.0, 3.0), "served at the ceiling");
    server.shutdown().await.unwrap();

    let kept = world.store().load_assets().unwrap();
    let source = kept.iter().find(|a| a.name == "t").expect("stored");
    assert_eq!(source.data, stored, "the stored map is not rewritten at start-up");

    world.edit(|f| f.bounds.max = [128.0, 10.0, 128.0]);
    let server = world.start().await;
    let mut a = join(&server, "walker again").await;
    let served = asset(&mut a, "t").await.expect("the terrain asset");
    let map = Terrain::decode("t", &served, 256.0).expect("a terrain");
    assert_eq!(map.range(), (10.0, 10.0), "widening the bounds recovers the stored heights");
    server.shutdown().await.unwrap();
}
