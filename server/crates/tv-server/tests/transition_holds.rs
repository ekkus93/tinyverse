//! Nothing writes the world while a scripted inventory move waits for its transaction (L1b, Q3 of
//! `docs/DESIGN_PREVIEW_COMMIT.md`). Committing the move writes a preview computed before the transaction, so
//! a write to the live world in the meantime would make it stale. Admin results (`Ban`, `Unban`, `SetRole`, which
//! wait for a user lookup on the store thread) and upload replies (which drop a session they find gone) come
//! back on their own channels; the hub holds them until the move is stored.
//!
//! To make them arrive during the move, a second SQLite connection holds the write lock: an upload's write
//! then blocks the store thread, the admin lookups queue behind it, and so does the move's transaction. When
//! the lock is released all three answer while the move is still pending.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, admin, client_message::Body as C, server_message::Body as S};
use tv_store::StoredValue;
use tv_world::{ClientKind, Object, ObjectSpec, Role, UserId, Vec3};

fn owner_id(world: &TestWorld) -> UserId {
    world.store().users().unwrap().into_iter().find(|u| u.name == "owner").unwrap().id
}

fn admin_body(action: admin::Action) -> C {
    C::Admin(v1::Admin { action: Some(action) })
}

fn png(width: u32, height: u32) -> Vec<u8> {
    let mut v = b"\x89PNG\r\n\x1a\n".to_vec();
    v.extend_from_slice(&13u32.to_be_bytes());
    v.extend_from_slice(b"IHDR");
    v.extend_from_slice(&width.to_be_bytes());
    v.extend_from_slice(&height.to_be_bytes());
    v.extend_from_slice(&[8, 2, 0, 0, 0]);
    v
}

fn left(m: &v1::ServerMessage) -> Option<u64> {
    match &m.body {
        Some(S::AvatarLeft(l)) => Some(l.avatar_id),
        _ => None,
    }
}

/// A linked pair of scripted boxes, stored before the server starts, so taking it is a transition.
fn scripted_pair(world: &TestWorld) -> u64 {
    let owner = owner_id(world);
    let next = world.store().load_world().unwrap().next_entity_id;
    let group = [next, next + 1];
    let objects: Vec<Object> = group
        .iter()
        .enumerate()
        .map(|(i, &id)| {
            let spec = ObjectSpec {
                name: format!("scripted {id}"),
                position: Vec3::new(i as f32, 0.5, 0.0),
                link_group: next,
                ..Default::default()
            };
            Object::new(id, owner.clone(), spec)
        })
        .collect();
    let mut store = world.store();
    store.save_objects(&objects, &[], next + 2).unwrap();
    for &id in &group {
        store
            .save_script(id, &format!("store.set(\"tag\", {id})\nfunction on_touch(who) end"))
            .unwrap();
        store.save_script_data(id, &[("tag".into(), StoredValue::Number(id as f64))]).unwrap();
    }
    group[0]
}

#[tokio::test]
async fn admin_results_and_upload_drops_during_a_transition_are_not_lost() {
    let world = TestWorld::new();
    let pair = scripted_pair(&world);
    let (_, uploader) = world.create_token("uploader", ClientKind::Human, Role::Builder);
    let (_, demoted) = world.create_token("demoted", ClientKind::Human, Role::Builder);
    let (_, banned) = world.create_token("banned", ClientKind::Human, Role::Builder);

    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let mut u = join_with(&server, Encoding::Json, with_token("", &uploader)).await;
    let mut d = join_with(&server, Encoding::Json, with_token("", &demoted)).await;
    let mut b = join_with(&server, Encoding::Json, with_token("", &banned)).await;
    let (u_id, d_user, b_id, b_user) =
        (u.avatar_id(), d.user_id().to_owned(), b.avatar_id(), b.user_id().to_owned());

    // Hold the write lock: the upload's write blocks the store thread, and everything after it queues.
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("BEGIN IMMEDIATE").unwrap();
    u.send(C::AssetPut(v1::AssetPut { name: "brick".into(), data: png(4, 4) })).await;
    tokio::time::sleep(Duration::from_millis(100)).await;
    let demote = a
        .send(admin_body(admin::Action::SetRole(admin::SetRole {
            user_id: d_user.clone(),
            role: v1::Role::Visitor as i32,
        })))
        .await;
    let ban = a
        .send(admin_body(admin::Action::Ban(admin::Ban {
            user_id: b_user.clone(),
            reason: "test".into(),
        })))
        .await;
    let take = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    tokio::time::sleep(Duration::from_millis(200)).await;
    // The move is pending now (the hub read the take; its transaction waits behind the lookups). The
    // uploader goes away, so the upload's reply finds its session closed and drops it.
    u.client.close().await;
    tokio::time::sleep(Duration::from_millis(100)).await;
    db.execute_batch("COMMIT").unwrap();

    // Everything the owner gets from here, in order, until things settle.
    let messages = a.collect(Duration::from_millis(2000)).await;
    let index = |what: &str, pred: &dyn Fn(&v1::ServerMessage) -> bool| {
        messages.iter().position(pred).unwrap_or_else(|| panic!("no {what} in {messages:?}"))
    };
    let is_ack = |seq: u32| {
        move |m: &v1::ServerMessage| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))
    };
    let took =
        index("take", &|m| m.reply_to == take && matches!(m.body, Some(S::InventoryUpdated(_))));
    let demoted = index("demotion ack", &is_ack(demote));
    let banned_at = index("ban ack", &is_ack(ban));
    // The admin results waited for the move.
    assert!(took < demoted && took < banned_at, "{messages:?}");

    // The uploader left exactly once: its drop was not undone by the move (which would bring it back,
    // to leave a second time when its session's own leave arrives).
    let leaves: Vec<u64> = messages.iter().filter_map(left).filter(|&id| id == u_id).collect();
    assert_eq!(leaves.len(), 1, "the uploader's leaves seen by the owner: {messages:?}");

    // The demotion holds in the world, not only in the store.
    let seq = d.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(3.0, 0.5, 3.0)) })).await;
    let (reply_to, e) = d.error().await;
    assert_eq!((reply_to, code(&e)), (seq, v1::ErrorCode::PermissionDenied));
    assert_eq!(world.store().user(&UserId(d_user)).unwrap().unwrap().role, Role::Visitor);

    // The banned user is gone from the world: a newcomer's snapshot has neither of them.
    b.expect_closed().await;
    let watcher = join(&server, "watcher").await;
    let present: Vec<u64> = watcher.snapshot_avatars().iter().map(|a| a.id).collect();
    assert!(!present.contains(&b_id), "the banned avatar is still in the world: {present:?}");
    assert!(!present.contains(&u_id), "the uploader is still in the world: {present:?}");

    drop((a, d, watcher));
    server.shutdown().await.unwrap();
}
