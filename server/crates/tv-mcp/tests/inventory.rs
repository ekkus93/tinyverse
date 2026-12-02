//! The inventory tools against the scripted mock world.

mod common;

use std::time::Duration;

use common::*;
use serde_json::{Value, json};
use tv_proto::v1::{
    AttachPoint, ErrorCode, InventoryItem, InventoryList, ObjectCreated, ObjectDeleted, Role,
    client_message::Body as C, server_message::Body as S,
};

const NAMES: [&str; 13] = [
    "inventory_wear",
    "inventory_take_off",
    "inventory_fit",
    "inventory_list",
    "inventory_take",
    "inventory_place",
    "inventory_rename",
    "inventory_delete",
    "inventory_give",
    "inventory_set_flags",
    "inventory_script_get",
    "inventory_script_set",
    "inventory_run_while_worn_set",
];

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
        ..Default::default()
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
    assert_eq!(req("inventory_give"), ["item_id", "avatar_id"]);
    assert_eq!(req("inventory_set_flags"), ["item_id", "copy", "transfer", "modify"]);
    let give = desc("inventory_give");
    assert!(give.contains("transfer flag") && give.contains("copy flag"), "{give}");
    assert!(give.contains("you keep the item") && give.contains("leaves your inventory"), "{give}");
    assert_eq!(req("inventory_wear"), ["item_id", "point"]);
    assert_eq!(req("inventory_take_off"), ["item_id"]);
    assert_eq!(req("inventory_fit"), ["item_id", "position", "rotation", "scale"]);
    let wear = desc("inventory_wear");
    for want in
        ["head", "left_hand", "right_hand", "back", "chest", "One item per point", "at most 5"]
    {
        assert!(wear.contains(want), "{want}: {wear}");
    }
    assert!(wear.contains("take it off first") && wear.contains("visitors"), "{wear}");
    let fit = desc("inventory_fit");
    assert!(fit.contains("Euler angles in degrees") && fit.contains("-1 to 1"), "{fit}");
    assert!(fit.contains("minimum and maximum scale"), "{fit}");
    assert!(desc("inventory_take_off").contains("stays in your inventory"));
    assert!(desc("inventory_list").contains("worn"));
    let point = &tools.iter().find(|t| t["name"] == "inventory_wear").unwrap()["inputSchema"]["properties"]
        ["point"];
    assert_eq!(point["enum"], json!(["head", "left_hand", "right_hand", "back", "chest"]));
    let flags = desc("inventory_set_flags");
    assert!(flags.contains("Only the item's creator"), "{flags}");
    assert!(desc("inventory_list").contains("flags"));
    let props = &tools.iter().find(|t| t["name"] == "inventory_set_flags").unwrap()["inputSchema"]
        ["properties"];
    for k in ["copy", "transfer", "modify"] {
        assert_eq!(props[k]["type"], "boolean", "{k}");
    }
    let sget = desc("inventory_script_get");
    assert!(sget.contains("owner") && sget.contains("modify flag"), "{sget}");
    let sset = desc("inventory_script_set");
    assert!(sset.contains("Not while worn"), "{sset}");
    assert!(sset.contains("take it off first") && sset.contains("empty source"), "{sset}");
    assert!(sset.contains("modify flag") && sset.contains("owner"), "{sset}");
    assert_eq!(req("inventory_script_get"), ["item_id"]);
    assert_eq!(req("inventory_script_set"), ["item_id", "source"]);
    assert_eq!(req("inventory_run_while_worn_set"), ["item_id", "run_while_worn"]);
    let sw = &tools.iter().find(|t| t["name"] == "inventory_run_while_worn_set").unwrap()["inputSchema"]
        ["properties"]["run_while_worn"];
    assert_eq!(sw["type"], "boolean");
    assert!(desc("inventory_list").contains("script"));
    c.shutdown().await;
}

#[tokio::test]
async fn inventory_arguments_are_checked_before_sending() {
    let (_world, mut conn, mut c) = connected().await;
    let p = json!({"x": 0, "y": 0, "z": 0});
    let one = json!({"x": 1, "y": 1, "z": 1});
    let cases: [(&str, Value, &str); 51] = [
        ("inventory_wear", json!({"point": "head"}), "`item_id` is required"),
        ("inventory_wear", json!({"item_id": 3}), "`point` is required"),
        ("inventory_wear", json!({"item_id": 3, "point": "hat"}), "`point` must be one of head"),
        ("inventory_wear", json!({"item_id": 3, "point": 4}), "`point` must be a string"),
        ("inventory_wear", json!({"item_id": 0, "point": "head"}), "must be an object id"),
        ("inventory_wear", json!({"item_id": 3, "point": "head", "x": 1}), "unknown argument `x`"),
        ("inventory_take_off", json!({}), "`item_id` is required"),
        ("inventory_take_off", json!({"item_id": -1}), "must be an object id"),
        ("inventory_take_off", json!({"item_id": 3, "point": "head"}), "unknown argument `point`"),
        (
            "inventory_fit",
            json!({"position": p, "rotation": p, "scale": one}),
            "`item_id` is required",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "rotation": p, "scale": one}),
            "`position` is required",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": p, "scale": one}),
            "`rotation` is required",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": p, "rotation": p}),
            "`scale` is required",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": {"x": 0, "y": 0}, "rotation": p, "scale": one}),
            "\"z\": number",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": p, "rotation": [0, 90], "scale": one}),
            "`rotation` must be an object",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": p, "rotation": {"x": 0, "y": 0, "z": 0, "w": 1}, "scale": one}),
            "`rotation` has an unknown field `w`",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": p, "rotation": p, "scale": {"x": 1, "y": "NaN", "z": 1}}),
            "`scale` must be an object",
        ),
        ("inventory_script_get", json!({}), "`item_id` is required"),
        ("inventory_script_get", json!({"item_id": 0}), "must be an object id"),
        ("inventory_script_set", json!({"source": "x"}), "`item_id` is required"),
        ("inventory_script_set", json!({"item_id": 3}), "`source` is required"),
        ("inventory_script_set", json!({"item_id": 3, "source": 5}), "`source` must be a string"),
        ("inventory_run_while_worn_set", json!({"run_while_worn": true}), "`item_id` is required"),
        ("inventory_run_while_worn_set", json!({"item_id": 3}), "`run_while_worn` is required"),
        (
            "inventory_run_while_worn_set",
            json!({"item_id": 3, "run_while_worn": 1}),
            "`run_while_worn` must be true or false",
        ),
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
        ("inventory_give", json!({"avatar_id": 3}), "`item_id` is required"),
        ("inventory_give", json!({"item_id": 3}), "`avatar_id` is required"),
        ("inventory_give", json!({"item_id": 3, "avatar_id": 0}), "must be an object id"),
        ("inventory_give", json!({"item_id": "x", "avatar_id": 3}), "must be an object id"),
        ("inventory_give", json!({"item_id": 3, "avatar_id": 3, "x": 1}), "unknown argument `x`"),
        (
            "inventory_set_flags",
            json!({"copy": true, "transfer": true, "modify": true}),
            "`item_id` is required",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": 3, "transfer": true, "modify": true}),
            "`copy` is required",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": 3, "copy": true, "modify": true}),
            "`transfer` is required",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": 3, "copy": true, "transfer": true}),
            "`modify` is required",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": 3, "copy": 1, "transfer": true, "modify": true}),
            "`copy` must be true or false",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": 3, "copy": true, "transfer": "maybe", "modify": true}),
            "`transfer` must be true or false",
        ),
        (
            "inventory_set_flags",
            json!({"item_id": -3, "copy": true, "transfer": true, "modify": true}),
            "must be an object id",
        ),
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

#[tokio::test]
async fn list_shows_the_flags_and_whether_you_are_the_creator() {
    let (_world, mut conn, mut c) = connected().await;
    let mut locked = item(15, "gazebo", ADA_USER, 5);
    locked.copy = false;
    locked.modify = false;
    let call = c.start_call("inventory_list", json!({})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::InventoryList(InventoryList { items: vec![item(12, "lamp", ME_USER, 1), locked] }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(
        text.contains(
            "made by you (you are the creator: the flags do not bind you); \
             flags: copy yes, transfer yes, modify yes"
        ),
        "{text}"
    );
    assert!(text.contains("made by Ada; flags: copy no, transfer yes, modify no"), "{text}");
    assert_eq!(text.matches("you are the creator").count(), 1, "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn give_with_copy_keeps_the_item_and_without_it_moves_it() {
    let (_world, mut conn, mut c) = connected().await;
    let call = c.start_call("inventory_give", json!({"item_id": "12", "avatar_id": 3})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryGive(g)) = &msg.body else { panic!("expected InventoryGive: {msg:?}") };
    assert_eq!((g.item_id, g.avatar_id), (12, ADA));
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let back = conn.recv().await;
    assert!(matches!(back.body, Some(C::InventoryRequest(_))), "{back:?}");
    conn.send(
        back.seq,
        S::InventoryList(InventoryList { items: vec![item(12, "lamp", ME_USER, 1)] }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Gave a copy of item 12 to Ada (avatar 3). You keep the item.");

    let call = c.start_call("inventory_give", json!({"item_id": 12, "avatar_id": 3})).await;
    let msg = conn.recv().await;
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    conn.send(msg.seq, S::InventoryRemoved(tv_proto::v1::InventoryRemoved { item_id: 12 }));
    let back = conn.recv().await;
    conn.send(back.seq, S::InventoryList(InventoryList { items: vec![] }));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Gave item 12 to Ada (avatar 3). It left your inventory.");
    c.shutdown().await;
}

#[tokio::test]
async fn give_reports_the_servers_refusals() {
    let (_world, mut conn, mut c) = connected().await;
    for (code, message, want) in [
        (
            ErrorCode::PermissionDenied,
            "item 12 cannot be transferred",
            "ERROR_CODE_PERMISSION_DENIED",
        ),
        (ErrorCode::NotFound, "no avatar 55 in the world", "ERROR_CODE_NOT_FOUND"),
        (ErrorCode::InvalidArgument, "cannot give to yourself", "ERROR_CODE_INVALID_ARGUMENT"),
    ] {
        let call = c.start_call("inventory_give", json!({"item_id": 12, "avatar_id": 55})).await;
        let msg = conn.recv().await;
        conn.send(
            msg.seq,
            S::Error(tv_proto::v1::Error { code: code as i32, message: message.into() }),
        );
        let (text, err) = c.finish_call(call).await;
        assert!(err, "{text}");
        assert!(text.starts_with("The world refused to give item 12 to avatar 55"), "{text}");
        assert!(text.contains(want) && text.contains(message), "{text}");
    }
    c.shutdown().await;
}

#[tokio::test]
async fn set_flags_sends_all_three_and_reports_the_reply() {
    let (_world, mut conn, mut c) = connected().await;
    let args = json!({"item_id": 12, "copy": false, "transfer": "true", "modify": false});
    let call = c.start_call("inventory_set_flags", args).await;
    let msg = conn.recv().await;
    let Some(C::InventorySetFlags(f)) = &msg.body else {
        panic!("expected InventorySetFlags: {msg:?}")
    };
    assert_eq!((f.item_id, f.copy, f.transfer, f.modify), (12, false, true, false));
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Set the flags of item 12: copy no, transfer yes, modify no.");

    let call = c
        .start_call(
            "inventory_set_flags",
            json!({"item_id": 15, "copy": true, "transfer": true, "modify": true}),
        )
        .await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::PermissionDenied as i32,
            message: "only the creator may set the flags".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err, "{text}");
    assert!(text.contains("The world refused to set the flags of item 15"), "{text}");
    assert!(text.contains("ERROR_CODE_PERMISSION_DENIED"), "{text}");
    assert!(text.contains("only the creator may set the flags"), "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn list_shows_where_an_item_is_worn_and_its_fit_only_then() {
    let (_world, mut conn, mut c) = connected().await;
    let mut cap = item(12, "cap", ME_USER, 1);
    cap.worn_at = AttachPoint::Head as i32;
    cap.fit_position = Some(v(0.0, 0.25, 0.0));
    cap.fit_rotation = Some(tv_proto::v1::Quat { x: 0.0, y: 0.70710677, z: 0.0, w: 0.70710677 });
    cap.fit_scale = Some(v(2.0, 2.0, 2.0));
    let mut cape = item(13, "cape", ME_USER, 1);
    // A fit kept from an earlier wearing is not shown while it is off.
    cape.fit_position = Some(v(0.5, 0.0, 0.0));
    let call = c.start_call("inventory_list", json!({})).await;
    let msg = conn.recv().await;
    conn.send(msg.seq, S::InventoryList(InventoryList { items: vec![cap, cape] }));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(
        text.contains(
            "flags: copy yes, transfer yes, modify yes; worn at head, fit: \
             position (0, 0.25, 0), rotation (0, 90, 0)°, scale (2, 2, 2)"
        ),
        "{text}"
    );
    assert!(text.contains("item 13") && text.contains("modify yes; not worn"), "{text}");
    assert_eq!(text.matches("fit:").count(), 1, "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn wear_and_take_off_send_the_message_and_report_the_reply() {
    let (_world, mut conn, mut c) = connected().await;
    for (name, want) in [
        ("head", AttachPoint::Head),
        ("left_hand", AttachPoint::LeftHand),
        ("right_hand", AttachPoint::RightHand),
        ("back", AttachPoint::Back),
        ("Chest", AttachPoint::Chest),
    ] {
        let call = c.start_call("inventory_wear", json!({"item_id": "12", "point": name})).await;
        let msg = conn.recv().await;
        let Some(C::InventoryWear(w)) = &msg.body else {
            panic!("expected InventoryWear: {msg:?}")
        };
        assert_eq!((w.item_id, w.point), (12, want as i32));
        conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
        let (text, err) = c.finish_call(call).await;
        assert!(!err, "{text}");
        let lower = name.to_lowercase();
        assert!(text.starts_with(&format!("Now wearing item 12 at {lower}.")), "{text}");
    }

    let call = c.start_call("inventory_take_off", json!({"item_id": 12})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryTakeOff(t)) = &msg.body else { panic!("expected InventoryTakeOff") };
    assert_eq!(t.item_id, 12);
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Took off item 12. It stays in your inventory.");
    c.shutdown().await;
}

#[tokio::test]
async fn wear_and_take_off_report_the_servers_refusals_plainly() {
    let (_world, mut conn, mut c) = connected().await;
    let call = c.start_call("inventory_wear", json!({"item_id": 12, "point": "head"})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::InvalidArgument as i32,
            message: "the head is already taken".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err);
    assert_eq!(
        text,
        "The world refused to wear item 12 at head: ERROR_CODE_INVALID_ARGUMENT: \
         the head is already taken"
    );

    let call = c.start_call("inventory_take_off", json!({"item_id": 12})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::NotFound as i32,
            message: "item 12 is not worn".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err);
    assert_eq!(
        text,
        "The world refused to take off item 12: ERROR_CODE_NOT_FOUND: item 12 is not worn"
    );
    c.shutdown().await;
}

#[tokio::test]
async fn fit_sends_position_scale_and_the_quaternion_of_the_euler_degrees() {
    let (_world, mut conn, mut c) = connected().await;
    let args = json!({
        "item_id": 12,
        "position": {"x": 0.1, "y": 0.25, "z": -0.5},
        "rotation": {"x": 0, "y": 90, "z": 0},
        "scale": [2, 1.5, 1]
    });
    let call = c.start_call("inventory_fit", args).await;
    let msg = conn.recv().await;
    let Some(C::InventoryFit(f)) = &msg.body else { panic!("expected InventoryFit: {msg:?}") };
    assert_eq!(f.item_id, 12);
    assert_eq!(f.position.unwrap(), v(0.1, 0.25, -0.5));
    assert_eq!(f.scale.unwrap(), v(2.0, 1.5, 1.0));
    // 90 degrees around Y: (0, sin 45, 0, cos 45).
    let q = f.rotation.unwrap();
    let h = std::f32::consts::FRAC_1_SQRT_2;
    assert!(q.x.abs() < 1e-6 && q.z.abs() < 1e-6, "{q:?}");
    assert!((q.y - h).abs() < 1e-6 && (q.w - h).abs() < 1e-6, "{q:?}");
    conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Fitted item 12. The fit is kept with the item.");

    let args =
        json!({"item_id": 12, "position": [5, 0, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1]});
    let call = c.start_call("inventory_fit", args).await;
    let msg = conn.recv().await;
    let Some(C::InventoryFit(f)) = &msg.body else { panic!("expected InventoryFit: {msg:?}") };
    let q = f.rotation.unwrap();
    assert_eq!((q.x, q.y, q.z, q.w), (0.0, 0.0, 0.0, 1.0));
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::InvalidArgument as i32,
            message: "fit position is out of range (+-1 m)".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err);
    assert_eq!(
        text,
        "The world refused to fit item 12: ERROR_CODE_INVALID_ARGUMENT: \
         fit position is out of range (+-1 m)"
    );
    c.shutdown().await;
}

#[tokio::test]
async fn list_shows_the_script_state_of_every_item() {
    let (_world, mut conn, mut c) = connected().await;
    let plain = item(11, "plain", ME_USER, 1);
    let mut on = item(12, "torch", ME_USER, 1);
    on.has_script = true;
    on.run_while_worn = true;
    let mut off = item(13, "lamp", ME_USER, 1);
    off.has_script = true;
    let call = c.start_call("inventory_list", json!({})).await;
    let msg = conn.recv().await;
    conn.send(msg.seq, S::InventoryList(InventoryList { items: vec![plain, on, off] }));
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    let line = |id: u32| text.lines().find(|l| l.contains(&format!("item {id} "))).unwrap();
    assert!(line(11).ends_with("; not worn; no script"), "{text}");
    assert!(line(12).ends_with("; has script, runs while worn"), "{text}");
    assert!(line(13).ends_with("; has script, does not run while worn"), "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn script_get_set_and_the_switch_send_the_message_and_report_the_reply() {
    use tv_proto::v1::InventoryScript;
    let (_world, mut conn, mut c) = connected().await;

    let call = c.start_call("inventory_script_get", json!({"item_id": "12"})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryScriptGet(g)) = &msg.body else { panic!("expected get: {msg:?}") };
    assert_eq!(g.item_id, 12);
    conn.send(
        msg.seq,
        S::InventoryScript(InventoryScript { member: 0, item_id: 12, source: "say('hi')".into() }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Script of item 12 (9 bytes):\n```lua\nsay('hi')\n```");

    let call = c.start_call("inventory_script_get", json!({"item_id": 13})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::InventoryScript(InventoryScript { member: 0, item_id: 13, source: String::new() }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert_eq!(text, "Item 13 has no script.");

    let call =
        c.start_call("inventory_script_set", json!({"item_id": 12, "source": "say('yo')"})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryScriptSet(s)) = &msg.body else { panic!("expected set: {msg:?}") };
    assert_eq!((s.item_id, s.source.as_str()), (12, "say('yo')"));
    conn.send(
        msg.seq,
        S::InventoryScript(InventoryScript { member: 0, item_id: 12, source: "say('yo')".into() }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(text.starts_with("Saved the script of item 12 (9 bytes)."), "{text}");

    let call = c.start_call("inventory_script_set", json!({"item_id": 12, "source": ""})).await;
    let msg = conn.recv().await;
    let Some(C::InventoryScriptSet(s)) = &msg.body else { panic!("expected set: {msg:?}") };
    assert!(s.source.is_empty());
    conn.send(
        msg.seq,
        S::InventoryScript(InventoryScript { member: 0, item_id: 12, source: String::new() }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(!err, "{text}");
    assert!(text.starts_with("Removed the script of item 12"), "{text}");

    for (arg, on) in [(json!(true), true), (json!("false"), false)] {
        let call = c
            .start_call(
                "inventory_run_while_worn_set",
                json!({"item_id": 12, "run_while_worn": arg}),
            )
            .await;
        let msg = conn.recv().await;
        let Some(C::InventoryRunWhileWornSet(w)) = &msg.body else {
            panic!("expected switch: {msg:?}")
        };
        assert_eq!((w.item_id, w.run_while_worn), (12, on));
        conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
        let (text, err) = c.finish_call(call).await;
        assert!(!err, "{text}");
        let want = if on { "now runs while" } else { "no longer runs while" };
        assert!(text.contains(want), "{text}");
    }
    c.shutdown().await;
}

#[tokio::test]
async fn script_errors_are_reported_plainly() {
    let (_world, mut conn, mut c) = connected().await;
    let call = c.start_call("inventory_script_set", json!({"item_id": 12, "source": "x"})).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error {
            code: ErrorCode::PermissionDenied as i32,
            message: "item 12 is worn; take it off first".into(),
        }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err);
    assert_eq!(
        text,
        "The world refused to set the script of item 12: ERROR_CODE_PERMISSION_DENIED: \
         item 12 is worn; take it off first"
    );
    c.shutdown().await;
}
