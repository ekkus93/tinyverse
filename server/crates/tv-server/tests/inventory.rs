//! The inventory over the wire: take, place, rename, delete, request, and
//! persistence across a restart (SPEC 19.3).

mod common;

use common::*;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_world::{ClientKind, Role};

fn created(m: &v1::ServerMessage) -> Option<&v1::ObjectInfo> {
    match &m.body {
        Some(S::ObjectCreated(c)) => c.object.as_ref(),
        _ => None,
    }
}

fn updated_item(m: &v1::ServerMessage) -> Option<&v1::InventoryItem> {
    match &m.body {
        Some(S::InventoryUpdated(u)) => u.item.as_ref(),
        _ => None,
    }
}

async fn build(s: &mut Session, x: f32) -> v1::ObjectInfo {
    s.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(x, 0.5, 0.0)) })).await;
    created(&s.recv_where("created", |m| created(m).is_some()).await).unwrap().clone()
}

async fn list(s: &mut Session) -> Vec<v1::InventoryItem> {
    let seq = s.send(C::InventoryRequest(v1::InventoryRequest {})).await;
    let msg = s.recv_where("InventoryList", |m| matches!(m.body, Some(S::InventoryList(_)))).await;
    assert_eq!(msg.reply_to, seq);
    let Some(S::InventoryList(l)) = msg.body else { unreachable!() };
    l.items
}

#[tokio::test]
async fn take_place_rename_delete_and_restart() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let mut b = join(&server, "watcher").await;
    assert!(list(&mut a).await.is_empty());

    let object = build(&mut a, 3.0).await;
    b.recv_where("created", |m| created(m).is_some()).await;

    // Take: the object leaves the world for everyone; the item reaches the
    // taker only.
    let seq = a.send(C::InventoryTake(v1::InventoryTake { object_id: object.id })).await;
    let msg = a.recv_where("InventoryUpdated", |m| updated_item(m).is_some()).await;
    assert_eq!(msg.reply_to, seq);
    let item = updated_item(&msg).unwrap().clone();
    assert_eq!(item.owner_id, a.user_id());
    assert_eq!(item.creator_id, a.user_id());
    assert_eq!(item.objects.len(), 1);
    let deleted =
        b.recv_where("ObjectDeleted", |m| matches!(m.body, Some(S::ObjectDeleted(_)))).await;
    let Some(S::ObjectDeleted(d)) = deleted.body else { unreachable!() };
    assert_eq!(d.id, object.id);
    let seen = b.collect(std::time::Duration::from_millis(300)).await;
    assert!(
        seen.iter().all(|m| !matches!(m.body, Some(S::InventoryUpdated(_)))),
        "other avatars hear nothing of the inventory"
    );
    assert!(list(&mut b).await.is_empty());
    assert_eq!(list(&mut a).await, vec![item.clone()]);

    // Another user's item is not found; so is a nonexistent one.
    let seq = b
        .send(C::InventoryPlace(v1::InventoryPlace {
            item_id: item.id,
            position: Some(v(0.0, 0.0, 0.0)),
        }))
        .await;
    let (reply_to, e) = b.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::NotFound));
    let seq = b.send(C::InventoryDelete(v1::InventoryDelete { item_id: item.id })).await;
    let (reply_to, e) = b.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::NotFound));

    // Place: a copy appears for everyone, the item stays.
    a.send(C::InventoryPlace(v1::InventoryPlace {
        item_id: item.id,
        position: Some(v(5.0, 0.5, 5.0)),
    }))
    .await;
    let placed = created(&b.recv_where("created", |m| created(m).is_some()).await).unwrap().clone();
    assert_eq!(placed.owner_id, a.user_id());
    assert_eq!(placed.spec.as_ref().unwrap().position, Some(v(5.0, 0.5, 5.0)));
    assert_ne!(placed.id, object.id);
    assert_eq!(list(&mut a).await.len(), 1);

    // An out-of-bounds place is refused whole.
    let seq = a
        .send(C::InventoryPlace(v1::InventoryPlace {
            item_id: item.id,
            position: Some(v(100_000.0, 0.0, 0.0)),
        }))
        .await;
    let (reply_to, e) = a.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::OutOfBounds));

    // Rename.
    let seq = a
        .send(C::InventoryRename(v1::InventoryRename { item_id: item.id, name: "Crate".into() }))
        .await;
    let msg = a.recv_where("InventoryUpdated", |m| updated_item(m).is_some()).await;
    assert_eq!((msg.reply_to, updated_item(&msg).unwrap().name.as_str()), (seq, "Crate"));

    // A second item to delete.
    a.send(C::InventoryTake(v1::InventoryTake { object_id: placed.id })).await;
    let second =
        updated_item(&a.recv_where("item", |m| updated_item(m).is_some()).await).unwrap().clone();
    let seq = a.send(C::InventoryDelete(v1::InventoryDelete { item_id: second.id })).await;
    let msg =
        a.recv_where("InventoryRemoved", |m| matches!(m.body, Some(S::InventoryRemoved(_)))).await;
    assert_eq!(msg.reply_to, seq);
    let Some(S::InventoryRemoved(r)) = msg.body else { unreachable!() };
    assert_eq!(r.item_id, second.id);
    server.shutdown().await.unwrap();

    // The remaining item survives a restart, under the same user and name.
    let server = world.start().await;
    let loaded = world.store().load_world().unwrap();
    assert_eq!(loaded.inventories.len(), 1);
    assert_eq!(loaded.inventories[0].name, "Crate");
    assert!(loaded.next_entity_id > second.id);
    let mut a2 = join_with(
        &server,
        tv_proto::Encoding::Json,
        with_token("builder", &a.welcome.session_token.clone()),
    )
    .await;
    let items = list(&mut a2).await;
    assert_eq!(items.len(), 1);
    assert_eq!(items[0].id, item.id);
    assert_eq!(items[0].name, "Crate");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn take_needs_the_creator_and_visitors_may_only_request_and_delete() {
    let world = TestWorld::new();
    let (_, visitor_token) = world.create_token("visitor", ClientKind::Human, Role::Visitor);
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let mut other = join(&server, "other").await;
    let mut visitor =
        join_with(&server, tv_proto::Encoding::Json, with_token("", &visitor_token)).await;

    let object = build(&mut a, 1.0).await;
    // Another builder may edit it but not take it; a visitor neither.
    for who in [&mut other, &mut visitor] {
        let seq = who.send(C::InventoryTake(v1::InventoryTake { object_id: object.id })).await;
        let (reply_to, e) = who.error().await;
        assert_eq!((reply_to, code(&e)), (seq, ErrorCode::PermissionDenied));
    }
    // Visitors cannot place.
    a.send(C::InventoryTake(v1::InventoryTake { object_id: object.id })).await;
    let item =
        updated_item(&a.recv_where("item", |m| updated_item(m).is_some()).await).unwrap().clone();
    let seq = visitor
        .send(C::InventoryPlace(v1::InventoryPlace {
            item_id: item.id,
            position: Some(v(0.0, 0.0, 0.0)),
        }))
        .await;
    let (reply_to, e) = visitor.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::PermissionDenied));
    assert!(list(&mut visitor).await.is_empty());
    // A missing position is a bad request.
    let seq =
        a.send(C::InventoryPlace(v1::InventoryPlace { item_id: item.id, position: None })).await;
    let (reply_to, e) = a.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::InvalidArgument));
    assert!(e.message.contains("inventory_place.position"), "{}", e.message);
    server.shutdown().await.unwrap();
}

async fn item_reply(s: &mut Session, seq: u32) -> v1::InventoryItem {
    let m = s.recv_where("item reply", |m| m.reply_to == seq && updated_item(m).is_some()).await;
    updated_item(&m).unwrap().clone()
}

async fn ack_reply(s: &mut Session, seq: u32) {
    s.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
}

fn assert_origin_item(item: &v1::InventoryItem, creator: &str, bits: u8) {
    assert_eq!(item.creator_id, creator);
    assert_eq!(
        (item.copy, item.transfer, item.modify),
        (bits & 1 != 0, bits & 2 != 0, bits & 4 != 0)
    );
    assert_eq!(item.objects.len(), 2);
    assert!(item.objects.iter().all(|o| o.texture == "picture" && o.mesh == "model"));
}

#[tokio::test]
async fn every_permission_tuple_survives_give_place_take_and_restart() {
    use tv_proto::Encoding;
    let world = TestWorld::new();
    let (maker_id, maker_token) = world.create_token("maker", ClientKind::Human, Role::Builder);
    let (_, holder_token) = world.create_token("holder", ClientKind::Human, Role::Builder);
    let (_, next_token) = world.create_token("next", ClientKind::Human, Role::Builder);
    let hello_for = |token: &str| v1::Hello { object_origin: Some(true), ..with_token("", token) };
    let server = world.start().await;
    let mut maker = join_with(&server, Encoding::Json, hello_for(&maker_token)).await;
    let mut holder = join_with(&server, Encoding::Json, hello_for(&holder_token)).await;
    let source = "if store.get(\"marker\") == nil then store.set(\"marker\", \"retained\") end\nfunction on_touch(who) end";
    let mut held = Vec::new();
    for bits in 0u8..8 {
        let mut ids = Vec::new();
        for member in 0..2 {
            let seq = maker
                .send(C::ObjectCreate(v1::ObjectCreate {
                    spec: Some(v1::ObjectSpec {
                        texture: "picture".into(),
                        mesh: "model".into(),
                        ..box_at(bits as f32 * 3.0 + member as f32, 0.5, 0.0)
                    }),
                }))
                .await;
            let m = maker.recv_where("create", |m| m.reply_to == seq && created(m).is_some()).await;
            ids.push(created(&m).unwrap().id);
        }
        let seq = maker
            .send(C::ScriptSet(v1::ScriptSet { object_id: ids[0], source: source.into() }))
            .await;
        let reply = maker
            .recv_where("script", |m| {
                m.reply_to == seq && matches!(m.body, Some(S::ScriptInfo(_) | S::Error(_)))
            })
            .await;
        let Some(S::ScriptInfo(info)) = reply.body else {
            panic!("script refused for flags {bits}: {reply:?}")
        };
        assert!(info.error.is_empty(), "{}", info.error);
        // Exercise the normal server script-submission budget, including restarts.
        tokio::time::sleep(std::time::Duration::from_secs(2)).await;
        let seq = maker.send(C::ObjectLink(v1::ObjectLink { object_ids: ids.clone() })).await;
        for _ in 0..2 {
            maker
                .recv_where("linked", |m| {
                    m.reply_to == seq && matches!(m.body, Some(S::ObjectUpdated(_)))
                })
                .await;
        }
        let seq = maker.send(C::InventoryTake(v1::InventoryTake { object_id: ids[0] })).await;
        let item = item_reply(&mut maker, seq).await;
        let seq = maker
            .send(C::InventorySetFlags(v1::InventorySetFlags {
                item_id: item.id,
                copy: bits & 1 != 0,
                transfer: bits & 2 != 0,
                modify: bits & 4 != 0,
            }))
            .await;
        item_reply(&mut maker, seq).await;
        let recipient = holder.avatar_id();
        let seq = maker
            .send(C::InventoryGive(v1::InventoryGive { item_id: item.id, avatar_id: recipient }))
            .await;
        ack_reply(&mut maker, seq).await;
        let m = holder.recv_where("given item", |m| updated_item(m).is_some()).await;
        let given = updated_item(&m).unwrap();
        assert_origin_item(given, maker_id.as_str(), bits);
        held.push((bits, given.id));
    }
    server.shutdown().await.unwrap();
    drop((maker, holder));
    let saved_scripts = world.store().load_item_scripts().unwrap();
    assert_eq!(saved_scripts.len(), 16); // Creator originals and recipient copies.
    assert!(saved_scripts.iter().all(|s| s.source == source
        && s.data == vec![("marker".into(), tv_store::StoredValue::Text("retained".into()))]));

    let server = world.start().await;
    let maker = join_with(&server, Encoding::Json, hello_for(&maker_token)).await;
    let mut holder = join_with(&server, Encoding::Json, hello_for(&holder_token)).await;
    let listed = list(&mut holder).await;
    let mut placed = Vec::new();
    for &(bits, id) in &held {
        assert_origin_item(listed.iter().find(|i| i.id == id).unwrap(), maker_id.as_str(), bits);
        let seq = holder
            .send(C::InventoryPlace(v1::InventoryPlace {
                item_id: id,
                position: Some(v(bits as f32 * 3.0, 0.0, 0.0)),
            }))
            .await;
        let mut ids = Vec::new();
        for _ in 0..2 {
            let m =
                holder.recv_where("placed", |m| m.reply_to == seq && created(m).is_some()).await;
            let object = created(&m).unwrap();
            let origin = object.origin.as_ref().unwrap();
            assert_eq!(origin.creator_id, maker_id.as_str());
            assert_eq!(
                (origin.copy, origin.transfer, origin.modify),
                (bits & 1 != 0, bits & 2 != 0, bits & 4 != 0)
            );
            assert_eq!(object.spec.as_ref().unwrap().locked, bits & 4 == 0);
            ids.push(object.id);
        }
        placed.push((bits, ids));
    }
    server.shutdown().await.unwrap();
    drop((maker, holder));
    let stored = world.store().load_world().unwrap();
    assert_eq!(stored.objects.len(), 16);
    assert!(world.store().load_scripts().unwrap().iter().all(|s| s.source == source
        && s.data == vec![("marker".into(), tv_store::StoredValue::Text("retained".into()))]));

    let server = world.start().await;
    let mut maker = join_with(&server, Encoding::Json, hello_for(&maker_token)).await;
    let mut holder = join_with(&server, Encoding::Json, hello_for(&holder_token)).await;
    let mut next = join_with(&server, Encoding::Json, hello_for(&next_token)).await;
    for (bits, ids) in placed {
        let seq = holder
            .send(C::ObjectDuplicate(v1::ObjectDuplicate {
                object_id: ids[0],
                offset: Some(v(0.0, 0.0, 2.0)),
            }))
            .await;
        if bits & 1 == 0 {
            let (reply, e) = holder.error().await;
            assert_eq!((reply, code(&e)), (seq, ErrorCode::PermissionDenied));
        } else {
            for _ in 0..2 {
                let m = holder
                    .recv_where("duplicate", |m| m.reply_to == seq && created(m).is_some())
                    .await;
                let o = created(&m).unwrap();
                assert!(!o.scripted);
                assert_eq!(o.origin.as_ref().unwrap().creator_id, maker_id.as_str());
                assert_eq!(o.origin.as_ref().unwrap().modify, bits & 4 != 0);
            }
        }
        if bits & 4 == 0 {
            // Unlocking administratively cannot widen the item's permissions.
            let seq = maker
                .send(C::ObjectUpdate(v1::ObjectUpdate {
                    id: ids[0],
                    locked: Some(false),
                    ..Default::default()
                }))
                .await;
            maker
                .recv_where("unlocked", |m| {
                    m.reply_to == seq && matches!(m.body, Some(S::ObjectUpdated(_)))
                })
                .await;
            for body in [
                C::ScriptGet(v1::ScriptGet { object_id: ids[0] }),
                C::ScriptSet(v1::ScriptSet { object_id: ids[0], source: "x = 1".into() }),
                C::ObjectUpdate(v1::ObjectUpdate {
                    id: ids[0],
                    text: Some("mine".into()),
                    ..Default::default()
                }),
                C::InventoryTake(v1::InventoryTake { object_id: ids[0] }),
            ] {
                let seq = holder.send(body).await;
                let (reply, e) = holder.error().await;
                assert_eq!((reply, code(&e)), (seq, ErrorCode::PermissionDenied));
            }
        }
        let taker = if bits & 4 == 0 { &mut maker } else { &mut holder };
        let seq = taker.send(C::InventoryTake(v1::InventoryTake { object_id: ids[0] })).await;
        let item = item_reply(taker, seq).await;
        assert_origin_item(&item, maker_id.as_str(), bits);
        let seq = taker
            .send(C::InventoryGive(v1::InventoryGive {
                item_id: item.id,
                avatar_id: next.avatar_id(),
            }))
            .await;
        if bits & 4 == 0 || bits & 2 != 0 {
            ack_reply(taker, seq).await;
            let m = next.recv_where("forwarded item", |m| updated_item(m).is_some()).await;
            assert_origin_item(updated_item(&m).unwrap(), maker_id.as_str(), bits);
        } else {
            let (reply, e) = taker.error().await;
            assert_eq!((reply, code(&e)), (seq, ErrorCode::PermissionDenied));
        }
    }
    server.shutdown().await.unwrap();
    drop((maker, holder, next));
    let server = world.start().await;
    let mut next = join_with(&server, Encoding::Json, hello_for(&next_token)).await;
    let items = list(&mut next).await;
    assert_eq!(items.len(), 6);
    for item in items {
        let bits = u8::from(item.copy) | u8::from(item.transfer) << 1 | u8::from(item.modify) << 2;
        assert_origin_item(&item, maker_id.as_str(), bits);
    }
    server.shutdown().await.unwrap();
}
