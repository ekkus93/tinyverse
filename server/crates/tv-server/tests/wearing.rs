//! Wearing over the wire: wear, fit, take off, the announcements, the
//! description of a joining avatar, and the fit across a restart (SPEC 19.5).

mod common;

use common::*;
use tv_proto::v1::{
    self, AttachPoint, ErrorCode, client_message::Body as C, server_message::Body as S,
};

fn item_of(m: &v1::ServerMessage) -> Option<&v1::InventoryItem> {
    match &m.body {
        Some(S::InventoryUpdated(u)) => u.item.as_ref(),
        _ => None,
    }
}

fn worn_of(m: &v1::ServerMessage) -> Option<&v1::AvatarWorn> {
    match &m.body {
        Some(S::AvatarWorn(w)) => Some(w),
        _ => None,
    }
}

/// Builds a box and takes it into the inventory; returns the item.
async fn new_item(s: &mut Session) -> v1::InventoryItem {
    s.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(3.0, 0.5, 0.0)) })).await;
    let created = s.recv_where("created", |m| matches!(m.body, Some(S::ObjectCreated(_)))).await;
    let Some(S::ObjectCreated(c)) = created.body else { unreachable!() };
    s.send(C::InventoryTake(v1::InventoryTake { object_id: c.object.unwrap().id })).await;
    item_of(&s.recv_where("item", |m| item_of(m).is_some()).await).unwrap().clone()
}

#[tokio::test]
async fn wear_fit_take_off_and_the_fit_survives_a_restart() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "watcher").await;
    let item = new_item(&mut a).await;
    assert_eq!(item.worn_at, AttachPoint::Unspecified as i32);

    // Wear: Ack and InventoryUpdated for the wearer, AvatarWorn for everyone.
    let seq = a
        .send(C::InventoryWear(v1::InventoryWear {
            item_id: item.id,
            point: AttachPoint::Head as i32,
        }))
        .await;
    let msg = a.recv_where("item", |m| item_of(m).is_some()).await;
    assert_eq!((msg.reply_to, item_of(&msg).unwrap().worn_at), (seq, AttachPoint::Head as i32));
    let heard =
        worn_of(&a.recv_where("AvatarWorn", |m| worn_of(m).is_some()).await).unwrap().clone();
    assert_eq!((heard.avatar_id, heard.items.len()), (a.avatar_id(), 1));
    let heard =
        worn_of(&b.recv_where("AvatarWorn", |m| worn_of(m).is_some()).await).unwrap().clone();
    assert_eq!(heard.items[0].id, item.id);
    assert_eq!(heard.items[0].worn_at, AttachPoint::Head as i32);
    assert_eq!(heard.items[0].objects.len(), 1);

    // The point is taken, and an unspecified point is refused.
    let second = new_item(&mut a).await;
    let seq = a
        .send(C::InventoryWear(v1::InventoryWear {
            item_id: second.id,
            point: AttachPoint::Head as i32,
        }))
        .await;
    let (reply_to, e) = a.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::InvalidArgument));
    let seq = a
        .send(C::InventoryWear(v1::InventoryWear {
            item_id: second.id,
            point: AttachPoint::Unspecified as i32,
        }))
        .await;
    let (reply_to, e) = a.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::InvalidArgument));

    // A joining avatar is told what the wearer wears.
    let late = join(&server, "late").await;
    let described = late
        .snapshot_avatars()
        .into_iter()
        .find(|x| x.id == a.avatar_id())
        .expect("wearer in the snapshot");
    assert_eq!(described.worn.len(), 1);
    assert_eq!(described.worn[0].worn_at, AttachPoint::Head as i32);

    // Fit: out of range is refused, in range is announced and stored.
    let seq = a
        .send(C::InventoryFit(v1::InventoryFit {
            item_id: item.id,
            position: Some(v(2.0, 0.0, 0.0)),
            rotation: None,
            scale: Some(v(1.0, 1.0, 1.0)),
        }))
        .await;
    let (reply_to, e) = a.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::InvalidArgument));
    a.send(C::InventoryFit(v1::InventoryFit {
        item_id: item.id,
        position: Some(v(0.0, 0.25, 0.5)),
        rotation: None,
        scale: Some(v(2.0, 2.0, 2.0)),
    }))
    .await;
    let heard =
        worn_of(&b.recv_where("AvatarWorn", |m| worn_of(m).is_some()).await).unwrap().clone();
    assert_eq!(heard.items[0].fit_position, Some(v(0.0, 0.25, 0.5)));
    assert_eq!(heard.items[0].fit_scale, Some(v(2.0, 2.0, 2.0)));

    // Taking off announces an empty list; wear again, then leave.
    a.send(C::InventoryTakeOff(v1::InventoryTakeOff { item_id: item.id })).await;
    let heard =
        worn_of(&b.recv_where("AvatarWorn", |m| worn_of(m).is_some()).await).unwrap().clone();
    assert!(heard.items.is_empty());
    a.send(C::InventoryWear(v1::InventoryWear {
        item_id: item.id,
        point: AttachPoint::Back as i32,
    }))
    .await;
    b.recv_where("AvatarWorn", |m| worn_of(m).is_some()).await;
    let wearer = a.avatar_id();
    a.client.close().await;
    // The leaver's worn list is cleared for the others, before it is gone.
    let heard = worn_of(
        &b.recv_where("AvatarWorn", |m| {
            worn_of(m).is_some_and(|w| w.avatar_id == wearer && w.items.is_empty())
        })
        .await,
    )
    .unwrap()
    .clone();
    assert_eq!(heard.avatar_id, wearer);
    server.shutdown().await.unwrap();

    // After a restart the fit is kept and nothing is worn.
    let stored = world.store().load_world().unwrap();
    let kept = stored.inventories.iter().find(|i| i.id == item.id).unwrap();
    assert_eq!(kept.fit_position, tv_world::Vec3::new(0.0, 0.25, 0.5));
    assert_eq!(kept.fit_scale, tv_world::Vec3::splat(2.0));
    assert_eq!(kept.worn_at, None);
}

#[tokio::test]
async fn only_the_owner_wears_and_takes_off() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "other").await;
    let item = new_item(&mut a).await;
    let seq = b
        .send(C::InventoryWear(v1::InventoryWear {
            item_id: item.id,
            point: AttachPoint::Chest as i32,
        }))
        .await;
    let (reply_to, e) = b.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::NotFound));
    let seq = b.send(C::InventoryTakeOff(v1::InventoryTakeOff { item_id: item.id })).await;
    let (reply_to, e) = b.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::NotFound));
    server.shutdown().await.unwrap();
}
