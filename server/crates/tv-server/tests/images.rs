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

// ---- Uploads are acknowledged only after the database commits (review follow-up A3) ----

/// Makes SQLite reject every write to `assets` whose owner matches `when` (an SQL condition on `NEW`), in the
/// scratch database of `world`: a real constraint failure, no production hook.
fn inject_fault(world: &TestWorld, when: &str) {
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    for event in ["INSERT", "UPDATE"] {
        db.execute_batch(&format!(
            "CREATE TRIGGER fault_{event} BEFORE {event} ON assets WHEN {when} \
             BEGIN SELECT RAISE(ABORT, 'injected'); END;"
        ))
        .unwrap();
    }
}

fn remove_fault(world: &TestWorld) {
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("DROP TRIGGER fault_INSERT; DROP TRIGGER fault_UPDATE;").unwrap();
}

fn stored(world: &TestWorld, name: &str) -> Option<(String, Vec<u8>)> {
    world
        .store()
        .load_assets()
        .unwrap()
        .into_iter()
        .find(|a| a.name == name)
        .map(|a| (a.owner, a.data))
}

/// Sends a put without waiting for its answer.
async fn put_start(s: &mut Session, name: &str, data: Vec<u8>) -> u32 {
    s.send(C::AssetPut(v1::AssetPut { name: name.into(), data })).await
}

async fn put_finish(s: &mut Session, seq: u32) -> Result<(), v1::Error> {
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
async fn a_failed_first_upload_leaves_the_name_absent_and_a_retry_works() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    inject_fault(&world, "1");
    let image = png(64, 32);
    let e = put(&mut a, "brick", image.clone()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::Internal);
    assert!(e.message.contains("brick"), "{}", e.message);
    // Not cached, not stored.
    assert_eq!(code(&get(&mut a, "brick").await.unwrap_err()), ErrorCode::NotFound);
    assert_eq!(stored(&world, "brick"), None);

    // The world still answers, and with the fault gone the same upload succeeds and is read back at once.
    remove_fault(&world);
    put(&mut a, "brick", image.clone()).await.unwrap();
    assert_eq!(get(&mut a, "brick").await.unwrap(), image);
    assert_eq!(stored(&world, "brick"), Some((a.user_id().to_owned(), image.clone())));
    server.shutdown().await.unwrap();
    let server = world.start().await;
    let mut b = join(&server, "viewer").await;
    assert_eq!(get(&mut b, "brick").await.unwrap(), image);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_failed_replacement_keeps_the_previous_bytes_and_owner() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let (old, new) = (png(64, 32), png(32, 64));
    put(&mut a, "brick", old.clone()).await.unwrap();
    inject_fault(&world, "1");
    let e = put(&mut a, "brick", new.clone()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::Internal);
    assert_eq!(get(&mut a, "brick").await.unwrap(), old, "live copy");
    assert_eq!(stored(&world, "brick"), Some((a.user_id().to_owned(), old.clone())), "database");
    // The owner of the world replacing it fails the same way and does not take it over.
    let mut o =
        join_with(&server, tv_proto::Encoding::Json, with_token("o", &world.owner_token())).await;
    let e = put(&mut o, "brick", new.clone()).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::Internal);
    assert_eq!(stored(&world, "brick").unwrap().0, a.user_id());

    let token = a.welcome.session_token.clone();
    server.shutdown().await.unwrap();
    let server = world.start().await;
    let mut a = join_with(&server, tv_proto::Encoding::Json, with_token("builder", &token)).await;
    assert_eq!(get(&mut a, "brick").await.unwrap(), old, "after reopening");
    remove_fault(&world);
    put(&mut a, "brick", new.clone()).await.unwrap();
    assert_eq!(get(&mut a, "brick").await.unwrap(), new);
    assert_eq!(stored(&world, "brick").unwrap().1, new);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn overlapping_puts_of_one_name_are_written_in_order() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "alice").await;
    let mut b = join(&server, "bob").await;
    // The first upload of the name fails, the second (another user's) was already waiting behind it: it is judged
    // against what was committed, finds the name free, and takes it.
    inject_fault(&world, &format!("NEW.owner = '{}'", a.user_id()));
    let (first, second) = (png(10, 10), png(20, 20));
    let s1 = put_start(&mut a, "shared", first.clone()).await;
    let s2 = put_start(&mut b, "shared", second.clone()).await;
    assert_eq!(code(&put_finish(&mut a, s1).await.unwrap_err()), ErrorCode::Internal);
    put_finish(&mut b, s2).await.unwrap();
    assert_eq!(get(&mut a, "shared").await.unwrap(), second);
    assert_eq!(stored(&world, "shared"), Some((b.user_id().to_owned(), second.clone())));

    // Now bob owns it: alice's overlapping replacement is refused, bob's two in a row end with the later bytes.
    remove_fault(&world);
    let (v2, v3) = (png(30, 30), png(40, 40));
    let s1 = put_start(&mut a, "shared", first.clone()).await;
    let s2 = put_start(&mut b, "shared", v2.clone()).await;
    let s3 = put_start(&mut b, "shared", v3.clone()).await;
    assert_eq!(code(&put_finish(&mut a, s1).await.unwrap_err()), ErrorCode::PermissionDenied);
    put_finish(&mut b, s2).await.unwrap();
    put_finish(&mut b, s3).await.unwrap();
    assert_eq!(get(&mut a, "shared").await.unwrap(), v3);
    assert_eq!(stored(&world, "shared"), Some((b.user_id().to_owned(), v3.clone())));
    server.shutdown().await.unwrap();
    let server = world.start().await;
    let mut c = join(&server, "carol").await;
    assert_eq!(get(&mut c, "shared").await.unwrap(), v3);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn overlapping_puts_respect_the_asset_capacity() {
    let world = TestWorld::new();
    // 199 of the 200 assets the world keeps are already there.
    let mut store = world.store();
    for i in 0..199 {
        store.save_asset(&format!("old{i}"), "someone", "image/png", &png(2, 2)).unwrap();
    }
    drop(store);
    let server = world.start().await;
    let mut a = join(&server, "alice").await;
    inject_fault(&world, "NEW.name = 'one'");
    // The first fails, so the second fits; a third waiting behind it does not.
    let s1 = put_start(&mut a, "one", png(8, 8)).await;
    let s2 = put_start(&mut a, "two", png(9, 9)).await;
    let s3 = put_start(&mut a, "three", png(7, 7)).await;
    assert_eq!(code(&put_finish(&mut a, s1).await.unwrap_err()), ErrorCode::Internal);
    put_finish(&mut a, s2).await.unwrap();
    assert_eq!(code(&put_finish(&mut a, s3).await.unwrap_err()), ErrorCode::LimitExceeded);
    let names: Vec<_> = world.store().load_assets().unwrap().into_iter().map(|a| a.name).collect();
    assert_eq!(names.len(), 200);
    assert!(names.contains(&"two".to_owned()) && !names.contains(&"one".to_owned()));
    assert_eq!(code(&get(&mut a, "one").await.unwrap_err()), ErrorCode::NotFound);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn an_ack_is_followed_by_the_committed_bytes() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "alice").await;
    let mut b = join(&server, "bob").await;
    for i in 1..=20u32 {
        let image = png(i, i);
        let name = format!("img{}", i % 3);
        // alice and bob alternate; whoever is refused (not the owner) just carries on.
        let s = if i % 2 == 0 { &mut a } else { &mut b };
        if put(s, &name, image.clone()).await.is_ok() {
            // From any session, the Ack is followed at once by the committed bytes, which are in the database too.
            assert_eq!(get(&mut a, &name).await.unwrap(), image);
            assert_eq!(stored(&world, &name).unwrap().1, image);
        }
    }
    server.shutdown().await.unwrap();
}

/// Sends an update of one object's mesh and returns the mesh of the `ObjectUpdated` that answers, or the refusal.
async fn set_mesh(s: &mut Session, id: u64, mesh: &str) -> Result<String, v1::Error> {
    let seq = s
        .send(C::ObjectUpdate(v1::ObjectUpdate {
            id,
            mesh: Some(mesh.into()),
            ..Default::default()
        }))
        .await;
    let msg = s
        .recv_where("ObjectUpdated or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectUpdated(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::ObjectUpdated(u)) => Ok(u.object.unwrap().spec.unwrap().mesh),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

#[tokio::test]
async fn an_update_sets_and_clears_the_mesh_and_it_survives_a_restart() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "sculptor").await;
    put(&mut a, "pieta", glb(4096)).await.unwrap();
    let seq = a.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(0.0, 0.5, 4.0)) })).await;
    let created = a
        .recv_where("ObjectCreated", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_)))
        })
        .await;
    let Some(S::ObjectCreated(c)) = created.body else { unreachable!() };
    let id = c.object.unwrap().id;

    assert_eq!(set_mesh(&mut a, id, "pieta").await.unwrap(), "pieta");
    let e = set_mesh(&mut a, id, "Bad Name").await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let token = a.welcome.session_token.clone();
    server.shutdown().await.unwrap();

    let server = world.start().await;
    let mut a = join_with(&server, tv_proto::Encoding::Json, with_token("sculptor", &token)).await;
    let kept = a.snapshot_objects().into_iter().find(|o| o.id == id).unwrap();
    assert_eq!(
        kept.spec.unwrap().mesh,
        "pieta",
        "set and stored, the refused name changed nothing"
    );
    assert_eq!(set_mesh(&mut a, id, "").await.unwrap(), "");
    server.shutdown().await.unwrap();
}
