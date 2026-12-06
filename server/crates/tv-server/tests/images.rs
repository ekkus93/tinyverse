//! Images over the wire (SPEC 21): an upload is stored and read back, an object names it, and the image survives a
//! restart. Refusals come as errors.

mod common;

use common::*;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};

/// A PNG of the given size: the signature and the header, which is all the server reads.
fn png(width: u32, height: u32) -> Vec<u8> {
    let mut v = b"\x89PNG\r\n\x1a\n".to_vec();
    v.extend_from_slice(&13u32.to_be_bytes());
    v.extend_from_slice(b"IHDR");
    v.extend_from_slice(&width.to_be_bytes());
    v.extend_from_slice(&height.to_be_bytes());
    v.extend_from_slice(&[8, 2, 0, 0, 0]);
    v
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

async fn get(s: &mut Session, name: &str) -> Result<Vec<u8>, v1::Error> {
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

#[tokio::test]
async fn an_image_is_stored_read_back_and_named_by_an_object() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let image = png(64, 32);
    put(&mut a, "brick", image.clone()).await.unwrap();
    assert_eq!(get(&mut a, "brick").await.unwrap(), image);

    let mut spec = box_at(0.0, 0.5, 4.0);
    spec.texture = "brick".into();
    let seq = a.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(spec) })).await;
    let created = a
        .recv_where("ObjectCreated", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_)))
        })
        .await;
    let Some(S::ObjectCreated(c)) = created.body else { unreachable!() };
    assert_eq!(c.object.unwrap().spec.unwrap().texture, "brick");

    let e = get(&mut a, "missing").await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::NotFound);
    let e = put(&mut a, "Bad Name", image.clone()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let e = put(&mut a, "notimage", b"GIF89a....".to_vec()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let e = put(&mut a, "huge", png(4096, 4096)).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument, "a side over 1024 pixels");
    let token = a.welcome.session_token.clone();
    server.shutdown().await.unwrap();

    // The image is still there after a restart.
    let server = world.start().await;
    let mut a = join_with(&server, tv_proto::Encoding::Json, with_token("builder", &token)).await;
    assert_eq!(get(&mut a, "brick").await.unwrap(), image);
    server.shutdown().await.unwrap();
}

/// A GLB file: the valid triangle with its JSON padded to `total` bytes. The server validates the structure
/// (`glb.rs`), not just the header, so the padding is whitespace inside the JSON chunk.
fn glb(total: usize) -> Vec<u8> {
    let mut v = include_bytes!("fixtures/repairs/triangle.glb").to_vec();
    let json = u32::from_le_bytes(v[12..16].try_into().unwrap()) as usize;
    let padding = total.saturating_sub(v.len());
    v.splice(20 + json..20 + json, std::iter::repeat_n(b' ', padding));
    v[12..16].copy_from_slice(&((json + padding) as u32).to_le_bytes());
    v[8..12].copy_from_slice(&(total as u32).to_le_bytes());
    v
}

#[tokio::test]
async fn a_mesh_is_stored_and_named_by_an_object() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "sculptor").await;
    put(&mut a, "pieta", glb(4096)).await.unwrap();
    assert_eq!(get(&mut a, "pieta").await.unwrap(), glb(4096));

    let e = put(&mut a, "badmesh", {
        let mut bad = glb(64);
        bad[4] = 1; // version 1
        bad
    })
    .await
    .unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let e = put(&mut a, "toobig", glb(1_200_000)).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::LimitExceeded);

    let mut spec = box_at(0.0, 0.5, 4.0);
    spec.mesh = "pieta".into();
    let seq = a.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(spec) })).await;
    let created = a
        .recv_where("ObjectCreated", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_)))
        })
        .await;
    let Some(S::ObjectCreated(c)) = created.body else { unreachable!() };
    assert_eq!(c.object.unwrap().spec.unwrap().mesh, "pieta");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn an_invalid_mesh_cannot_replace_a_working_asset() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "sculptor").await;
    let triangle = include_bytes!("fixtures/repairs/triangle.glb").to_vec();
    put(&mut a, "triangle", triangle.clone()).await.unwrap();
    for invalid in [
        include_bytes!("fixtures/repairs/cyclic-node.glb").as_slice(),
        include_bytes!("fixtures/repairs/missing-view.glb").as_slice(),
    ] {
        let error = put(&mut a, "triangle", invalid.to_vec()).await.unwrap_err();
        assert_eq!(code(&error), ErrorCode::InvalidArgument);
        assert_eq!(get(&mut a, "triangle").await.unwrap(), triangle);
    }
    server.shutdown().await.unwrap();
    let server = world.start().await;
    let mut a = join(&server, "viewer").await;
    assert_eq!(get(&mut a, "triangle").await.unwrap(), triangle);
    server.shutdown().await.unwrap();
}
