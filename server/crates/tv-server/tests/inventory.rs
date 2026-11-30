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
