//! The inventory tools against the scripted mock world.

mod common;

use std::time::Duration;

use common::*;
use serde_json::{Value, json};
use tv_proto::v1::{
    ErrorCode, InventoryItem, InventoryList, ObjectCreated, ObjectDeleted, Role,
    client_message::Body as C, server_message::Body as S,
};

const NAMES: [&str; 5] =
    ["inventory_list", "inventory_take", "inventory_place", "inventory_rename", "inventory_delete"];

fn item(id: u64, name: &str, creator: &str, n: usize) -> InventoryItem {
    let spec = object(1, creator, name, v(0.0, 0.0, 0.0)).spec.unwrap();
    InventoryItem {
        id,
        owner_id: ME_USER.into(),
        creator_id: creator.into(),
        name: name.into(),
        objects: vec![spec; n],
        copy: true,
        transfer: true,
        modify: true,
    }
}

fn linked(id: u64, name: &str, group: u64, p: tv_proto::v1::Vec3) -> tv_proto::v1::ObjectInfo {
    let mut o = object(id, ME_USER, name, p);
    o.spec.as_mut().unwrap().link_group = group;
    o
}

#[tokio::test]
async fn inventory_tools_are_listed_with_rules_in_their_descriptions() {
    let mut c = Client::start(config("ws://127.0.0.1:1/ws"));
    c.initialize().await;
    let r = c.request("tools/list", json!({})).await;
    let tools = r["result"]["tools"].as_array().unwrap();
    for name in NAMES {
        let t = tools.iter().find(|t| t["name"] == name).unwrap_or_else(|| panic!("{name}"));
        assert!(t["description"].as_str().unwrap().len() > 40, "{name}");
        assert_eq!(t["inputSchema"]["additionalProperties"], false, "{name}");
    }
    let desc = |n: &str| {
        tools.iter().find(|t| t["name"] == n).unwrap()["description"].as_str().unwrap().to_string()
    };
    let req = |n: &str| -> Vec<String> {
        let t = tools.iter().find(|t| t["name"] == n).unwrap();
        t["inputSchema"]["required"]
            .as_array()
            .map(|a| a.iter().map(|s| s.as_str().unwrap().to_string()).collect())
            .unwrap_or_default()
    };
    let take = desc("inventory_take");
    assert!(take.contains("created it") && take.contains("world owner"), "{take}");
    assert!(take.contains("linked") && take.contains("script"), "{take}");
    let place = desc("inventory_place");
    assert!(place.contains("builder role") && place.contains("stays in your inventory"), "{place}");
    assert!(place.contains("Y-up"), "{place}");
    assert!(desc("inventory_rename").contains("owner"));
    assert!(desc("inventory_delete").contains("owner"));
    assert!(req("inventory_list").is_empty());
    assert_eq!(req("inventory_take"), ["id"]);
    assert_eq!(req("inventory_place"), ["item_id", "position"]);
    assert_eq!(req("inventory_rename"), ["item_id", "name"]);
    assert_eq!(req("inventory_delete"), ["item_id"]);
    c.shutdown().await;
}

#[tokio::test]
async fn inventory_arguments_are_checked_before_sending() {
    let (_world, mut conn, mut c) = connected().await;
    let p = json!({"x": 0, "y": 0, "z": 0});
    let cases: [(&str, Value, &str); 14] = [
        ("inventory_list", json!({"id": 1}), "unknown argument `id`"),
        ("inventory_take", json!({}), "`id` is required"),
        ("inventory_take", json!({"id": -1}), "must be an object id"),
        ("inventory_take", json!({"id": "x"}), "must be an object id"),
        ("inventory_take", json!({"item_id": 3}), "unknown argument `item_id`"),
        ("inventory_place", json!({"position": p}), "`item_id` is required"),
        ("inventory_place", json!({"item_id": 3}), "`position` is required"),
        ("inventory_place", json!({"item_id": 0, "position": p}), "must be an object id"),
        ("inventory_place", json!({"item_id": 3, "position": {"x": 1, "y": 2}}), "\"z\": number"),
        ("inventory_place", json!({"item_id": 3, "position": "here"}), "\"z\": number"),
        (
            "inventory_place",
            json!({"item_id": 3, "position": {"x": 0, "y": 0, "z": 500}}),
            "outside the world bounds",
        ),
        ("inventory_rename", json!({"item_id": 3}), "`name` is required"),
        ("inventory_rename", json!({"item_id": 3, "name": "  "}), "`name` is empty"),
        ("inventory_delete", json!({}), "`item_id` is required"),
    ];
    for (tool, args, want) in cases {
        let text = c.fails(tool, args.clone()).await;
        assert!(text.contains(want), "{tool} {args}: wanted {want:?} in {text:?}");
    }
    conn.expect_silence(Duration::from_millis(200)).await;
    c.shutdown().await;
}

#[tokio::test]
async fn list_shows_items_with_object_counts_and_creators() {
    let (_world, mut conn, mut c) = connected().await;
    let call = c.start_call("inventory_list", json!({})).await;
    let msg = conn.recv().await;
    assert!(matches!(msg.body, Some(C::InventoryRequest(_))), "{msg:?}");
    conn.send(
        msg.seq,
        S::InventoryList(InventoryList {
            items: vec![item(12, "lamp", ME_USER, 1), item(15, "gazebo", ADA_USER, 5)],
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(text.contains("2 of at most 200 items"), "{text}");
    assert!(text.contains("item 12 \"lamp\": 1 object, made by you"), "{text}");
    assert!(text.contains("item 15 \"gazebo\": 5 objects, made by Ada"), "{text}");

    let call = c.start_call("inventory_list", json!({})).await;
    let msg = conn.recv().await;
    conn.send(msg.seq, S::InventoryList(InventoryList { items: vec![] }));
    let (text, err) = c.finish_call(call).await;
    assert!(!err && text.contains("empty"), "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn take_reports_the_linked_group_and_the_new_item() {
    let mut script = Script::default();
    script.snapshot.objects.push(linked(20, "post", 4, v(0.0, 0.0, 1.0)));
    script.snapshot.objects.push(linked(21, "roof", 4, v(0.0, 2.0, 1.0)));
    let (_world, mut conn, mut c) = connected_with(script).await;

    let call = c.start_call("inventory_take", json!({"id": "21"})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryTake(t)) = &msg.body else { panic!("expected InventoryTake: {msg:?}") };
    assert_eq!(t.object_id, 21);
    // As the real server does: each ObjectDeleted carries the seq, then the item.
    conn.send(msg.seq, S::ObjectDeleted(ObjectDeleted { id: 20, by_avatar_id: ME }));
    conn.send(msg.seq, S::ObjectDeleted(ObjectDeleted { id: 21, by_avatar_id: ME }));
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    conn.send(
        msg.seq,
        S::InventoryUpdated(tv_proto::v1::InventoryUpdated {
            item: Some(item(30, "post", ME_USER, 2)),
        }),
    );
    let back = conn.recv().await;
    assert!(matches!(back.body, Some(C::InventoryRequest(_))), "{back:?}");
    conn.send(
        back.seq,
        S::InventoryList(InventoryList {
            items: vec![item(12, "lamp", ME_USER, 1), item(30, "post", ME_USER, 2)],
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(text.contains("2 linked objects (20, 21)"), "{text}");
    assert!(text.contains("item 30 \"post\" (2 objects)"), "{text}");
    let list = c.ok("list_objects", json!({"owner": "me"})).await;
    assert!(!list.contains("object 20") && !list.contains("object 21"), "{list}");
    c.shutdown().await;
}

#[tokio::test]
async fn take_errors_are_reported_plainly() {
    let (_world, mut conn, mut c) = connected().await;
    for (code, message) in [
        (ErrorCode::PermissionDenied, "only the creator or a world owner may take object 7"),
        (ErrorCode::InvalidArgument, "scripted objects cannot be taken yet"),
        (ErrorCode::LimitExceeded, "the inventory already holds 200 items"),
    ] {
        let call = c.start_call("inventory_take", json!({"id": 7})).await;
        let msg = conn.recv().await;
        conn.send(
            msg.seq,
            S::Error(tv_proto::v1::Error { code: code as i32, message: message.into() }),
        );
        let (text, err) = c.finish_call(call).await;
        assert!(err, "{text}");
        assert!(text.starts_with("The world refused to take object 7: ERROR_CODE_"), "{text}");
        assert!(text.ends_with(message), "{text}");
    }
    c.shutdown().await;
}

#[tokio::test]
async fn place_sends_the_position_and_reports_the_new_group() {
    let (_world, mut conn, mut c) = connected().await;
    let call =
        c.start_call("inventory_place", json!({"item_id": 30, "position": [3, 0.5, -2]})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryPlace(p)) = &msg.body else { panic!("expected InventoryPlace: {msg:?}") };
    assert_eq!(p.item_id, 30);
    assert_eq!(p.position.unwrap(), v(3.0, 0.5, -2.0));
    let made = |id, y| ObjectCreated {
        object: Some(linked(id, "post", 9, v(3.0, y, -2.0))),
        by_avatar_id: ME,
    };
    conn.send(msg.seq, S::ObjectCreated(made(40, 0.5)));
    conn.send(0, S::ObjectCreated(made(41, 2.5)));
    let back = conn.recv().await;
    assert!(matches!(back.body, Some(C::InventoryRequest(_))), "{back:?}");
    conn.send(
        back.seq,
        S::InventoryList(InventoryList { items: vec![item(30, "post", ME_USER, 2)] }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(text.starts_with("Placed item 30 \"post\" at (3, 0.5, -2)"), "{text}");
    assert!(text.contains("a linked group of 2 objects (40, 41)"), "{text}");
    assert!(text.contains("stays in your inventory"), "{text}");

    let call = c
        .start_call("inventory_place", json!({"item_id": 99, "position": {"x": 0, "y": 0, "z": 0}}))
        .await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::NotFound as i32,
            message: "inventory item 99 not found".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err);
    assert_eq!(
        text,
        "The world refused to place item 99: ERROR_CODE_NOT_FOUND: inventory item 99 not found"
    );
    c.shutdown().await;
}

#[tokio::test]
async fn visitors_cannot_place_items() {
    let mut script = Script::default();
    script.welcome.role = Role::Visitor as i32;
    let (_world, mut conn, mut c) = connected_with(script).await;
    let text = c.fails("inventory_place", json!({"item_id": 3, "position": [0, 0, 0]})).await;
    assert!(text.contains("may not build"), "{text}");
    conn.expect_silence(Duration::from_millis(200)).await;
    c.shutdown().await;
}

#[tokio::test]
async fn rename_and_delete_send_and_confirm() {
    let (_world, mut conn, mut c) = connected().await;
    let call = c.start_call("inventory_rename", json!({"item_id": 12, "name": " big lamp "})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryRename(r)) = &msg.body else { panic!("expected InventoryRename") };
    assert_eq!((r.item_id, r.name.as_str()), (12, "big lamp"));
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let (text, err) = c.finish_call(call).await;
    assert!(!err);
    assert_eq!(text, "Renamed item 12 to \"big lamp\".");

    let call = c.start_call("inventory_delete", json!({"item_id": "12"})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryDelete(d)) = &msg.body else { panic!("expected InventoryDelete") };
    assert_eq!(d.item_id, 12);
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let (text, err) = c.finish_call(call).await;
    assert!(!err);
    assert!(text.starts_with("Deleted item 12 from your inventory."), "{text}");

    let call = c.start_call("inventory_delete", json!({"item_id": 12})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::NotFound as i32,
            message: "inventory item 12 not found".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err && text.contains("The world refused to delete item 12"), "{text}");
    c.shutdown().await;
}
