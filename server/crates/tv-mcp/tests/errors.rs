//! Argument rules and server refusals of the tools, one violating call per
//! rule and one refusal per tool (the T2 audit in docs/TODO_TEST_COVERAGE.md).
//! The tests that already cover a rule live in `mcp.rs` and `inventory.rs`.

mod common;

use std::time::Duration;

use common::*;
use serde_json::{Value, json};
use tv_proto::v1::{ErrorCode, Role, client_message::Body as C, server_message::Body as S};

/// Runs every case: the call must fail with `want` in its text and send nothing.
async fn all_rejected(c: &mut Client, conn: &mut MockConn, cases: Vec<(&str, Value, &str)>) {
    for (tool, args, want) in cases {
        let text = c.fails(tool, args.clone()).await;
        assert!(text.contains(want), "{tool} {args}: wanted {want:?} in {text:?}");
    }
    conn.expect_silence(Duration::from_millis(200)).await;
}

// ------------------------------------------------- look, move, chat, listing

#[tokio::test]
async fn look_move_and_chat_arguments_are_checked_before_sending() {
    let (_world, mut conn, mut c) = connected().await;
    let cases = vec![
        ("look", json!({"radius": "far"}), "`radius` must be a number"),
        ("look", json!({"radius": "NaN"}), "`radius` must be a number"),
        ("look", json!({"range": 5}), "unknown argument `range`"),
        ("move_to", json!({"z": 1}), "`x` is required"),
        ("move_to", json!({"x": 1, "z": 1, "y": "up", "mode": "fly"}), "`y` must be a number"),
        ("move_to", json!({"x": 1, "z": 1, "wait": "maybe"}), "`wait` must be true or false"),
        ("move_to", json!({"x": 1, "z": 1, "mode": 3}), "`mode` must be a string"),
        ("move_to", json!({"x": 1, "z": 1, "timeout_s": 0}), "more than 0"),
        ("move_to", json!({"x": 1, "z": 1, "timeout_s": -5}), "more than 0"),
        ("move_to", json!({"x": 1, "z": 1, "timeout_s": "soon"}), "`timeout_s` must be a number"),
        ("move_to", json!({"x": 1, "z": 1, "speed": 3}), "unknown argument `speed`"),
        ("say", json!({"text": 5}), "`text` must be a string"),
        ("say", json!({"text": "hi", "channel": "shout"}), "`channel` must be one of local, world"),
        ("say", json!({"text": "hi", "to": "Ada"}), "unknown argument `to`"),
        ("recent_chat", json!({"limit": 301}), "whole number from 1 to 300"),
        ("recent_chat", json!({"limit": 1.5}), "whole number from 1 to 300"),
        ("recent_chat", json!({"limit": "many"}), "whole number from 1 to 300"),
        ("recent_chat", json!({"since_last": "maybe"}), "`since_last` must be true or false"),
        ("recent_chat", json!({"include_events": 2}), "`include_events` must be true or false"),
        ("wait_for_chat", json!({"timeout_s": 0}), "more than 0"),
        ("wait_for_chat", json!({"timeout_s": -1}), "more than 0"),
        ("wait_for_chat", json!({"timeout_s": "soon"}), "`timeout_s` must be a number"),
        ("wait_for_chat", json!({"seconds": 5}), "unknown argument `seconds`"),
        ("who", json!({"all": true}), "unknown argument `all`"),
        ("world_info", json!({"verbose": true}), "unknown argument `verbose`"),
        ("list_objects", json!({"radius": 0}), "more than 0"),
        ("list_objects", json!({"radius": -2}), "more than 0"),
        ("list_objects", json!({"radius": "near"}), "`radius` must be a number"),
        ("list_objects", json!({"limit": 0}), "whole number from 1 to 500"),
        ("list_objects", json!({"limit": 501}), "whole number from 1 to 500"),
        ("list_objects", json!({"limit": 2.5}), "whole number from 1 to 500"),
        ("list_objects", json!({"owner": 7}), "`owner` must be a string"),
        ("list_objects", json!({"mine": true}), "unknown argument `mine`"),
    ];
    all_rejected(&mut c, &mut conn, cases).await;
    c.shutdown().await;
}

// ------------------------------------------------------ building and scripts

#[tokio::test]
async fn object_and_script_arguments_gaps_are_rejected_before_sending() {
    let (_world, mut conn, mut c) = connected().await;
    let p = json!({"x": 0, "y": 0.5, "z": 0});
    let cases = vec![
        // create_object
        (
            "create_object",
            json!({"shape": "box", "position": p, "color": "red", "colour": "blue"}),
            "`color` or `colour`, not both",
        ),
        ("create_object", json!({"shape": "box", "position": p, "color": 5}), "must be a string"),
        (
            "create_object",
            json!({"shape": "box", "position": p, "rotation_euler_deg": "up"}),
            "`rotation_euler_deg` must be an object",
        ),
        (
            "create_object",
            json!({"shape": "box", "position": p, "rotation_euler_deg": [0, 90]}),
            "`rotation_euler_deg` must be an object",
        ),
        ("create_object", json!({"shape": "box", "position": p, "scale": 0}), "scale.x is 0 m"),
        (
            "create_object",
            json!({"shape": "box", "position": p, "scale": [1, 1, 0.001]}),
            "scale.z is 0.001 m",
        ),
        (
            "create_object",
            json!({"shape": "box", "position": p, "scale": [1, 2]}),
            "`scale` must be an object",
        ),
        ("create_object", json!({"shape": "box", "position": p, "name": 5}), "must be a string"),
        ("create_object", json!({"shape": "box", "position": p, "text": 5}), "must be a string"),
        (
            "create_object",
            json!({"shape": "box", "position": p, "locked": "yes"}),
            "`locked` must be true or false",
        ),
        (
            "create_object",
            json!({"shape": "box", "position": p, "seat": 1}),
            "`seat` must be true or false",
        ),
        (
            "create_object",
            json!({"shape": "box", "position": p, "water": "wet"}),
            "`water` must be true or false",
        ),
        ("create_object", json!({"shape": 3, "position": p}), "`shape` must be a string"),
        (
            "create_object",
            json!({"shape": "box", "position": {"x": 0, "y": 1000, "z": 0}}),
            "outside the world bounds",
        ),
        // edit_object goes through the same checks, on its own call path
        ("edit_object", json!({"id": 8, "shape": "pyramid"}), "box, sphere, cylinder"),
        ("edit_object", json!({"id": 8, "material": "wood"}), "matte, glossy"),
        ("edit_object", json!({"id": 8, "color": "blurple"}), "#rrggbb"),
        ("edit_object", json!({"id": 8, "color": "red", "colour": "blue"}), "not both"),
        ("edit_object", json!({"id": 8, "scale": 100}), "scale.x is 100 m"),
        ("edit_object", json!({"id": 8, "scale": 0}), "scale.x is 0 m"),
        (
            "edit_object",
            json!({"id": 8, "position": {"x": 500, "y": 0, "z": 0}}),
            "outside the world bounds",
        ),
        ("edit_object", json!({"id": 8, "position": [1, 2]}), "`position` must be an object"),
        ("edit_object", json!({"id": 8, "rotation_euler_deg": "up"}), "must be an object"),
        ("edit_object", json!({"id": 8, "name": "n".repeat(65)}), "longer than 64"),
        ("edit_object", json!({"id": 8, "text": "t".repeat(101)}), "at most 100"),
        ("edit_object", json!({"id": 8, "solid": "no"}), "`solid` must be true or false"),
        ("edit_object", json!({"id": 8, "locked": 0}), "`locked` must be true or false"),
        ("edit_object", json!({"id": 8, "seat": "x"}), "`seat` must be true or false"),
        ("edit_object", json!({"id": 0, "solid": true}), "must be an object id"),
        ("edit_object", json!({"id": 8, "colr": "red"}), "unknown argument `colr`"),
        // ids of the other tools that take only an id
        ("delete_object", json!({"id": "abc"}), "must be an object id"),
        ("delete_object", json!({"id": 0}), "must be an object id"),
        ("delete_object", json!({"id": 1.5}), "must be an object id"),
        ("delete_object", json!({"id": 8, "force": true}), "unknown argument `force`"),
        ("touch_object", json!({"id": "abc"}), "must be an object id"),
        ("touch_object", json!({"id": 0}), "must be an object id"),
        ("sit_on", json!({"id": -1}), "must be an object id"),
        ("sit_on", json!({"id": "chair"}), "must be an object id"),
        ("get_script", json!({}), "`id` is required"),
        ("get_script", json!({"id": "abc"}), "must be an object id"),
        ("get_script", json!({"id": 0}), "must be an object id"),
        ("remove_script", json!({}), "`id` is required"),
        ("remove_script", json!({"id": "abc"}), "must be an object id"),
        ("remove_script", json!({"id": -2}), "must be an object id"),
        ("set_script", json!({"id": "abc", "source": "x = 1"}), "must be an object id"),
        ("set_script", json!({"id": 0, "source": "x = 1"}), "must be an object id"),
        ("set_script", json!({"id": 8, "source": "x = 1", "lang": "lua"}), "unknown argument"),
        ("script_help", json!({"id": 8}), "unknown argument `id`"),
    ];
    all_rejected(&mut c, &mut conn, cases).await;
    c.shutdown().await;
}

#[tokio::test]
async fn visitors_cannot_edit_objects_or_set_scripts() {
    let mut script = Script::default();
    script.welcome.role = Role::Visitor as i32;
    let (_world, mut conn, mut c) = connected_with(script).await;
    let text = c.fails("edit_object", json!({"id": 8, "solid": false})).await;
    assert!(text.contains("your role is visitor") && text.contains("may not build"), "{text}");
    let text = c.fails("set_script", json!({"id": 8, "source": "x = 1"})).await;
    assert!(text.contains("your role is visitor") && text.contains("may not edit"), "{text}");
    conn.expect_silence(Duration::from_millis(200)).await;
    c.shutdown().await;
}

#[tokio::test]
async fn set_script_says_when_scripting_is_off_without_asking_the_world() {
    let mut script = Script::default();
    script.welcome.world.as_mut().unwrap().scripts_enabled = false;
    let (_world, mut conn, mut c) = connected_with(script).await;
    let text = c.fails("set_script", json!({"id": 8, "source": "x = 1"})).await;
    assert!(text.contains("scripting is switched off in this world"), "{text}");
    conn.expect_silence(Duration::from_millis(200)).await;
    c.shutdown().await;
}

// ------------------------------------------------------------- inventory

#[tokio::test]
async fn inventory_member_name_and_id_gaps_are_rejected_before_sending() {
    let (_world, mut conn, mut c) = connected().await;
    let cases = vec![
        (
            "inventory_script_get",
            json!({"item_id": 3, "member": -1}),
            "`member` must be a whole number from 0",
        ),
        (
            "inventory_script_get",
            json!({"item_id": 3, "member": "first"}),
            "`member` must be a whole number from 0",
        ),
        (
            "inventory_script_get",
            json!({"item_id": 3, "member": 1.5}),
            "`member` must be a whole number from 0",
        ),
        (
            "inventory_script_set",
            json!({"item_id": 3, "member": -1, "source": "x"}),
            "`member` must be a whole number from 0",
        ),
        (
            "inventory_script_set",
            json!({"item_id": 3, "member": "x", "source": "x"}),
            "`member` must be a whole number from 0",
        ),
        ("inventory_script_get", json!({"item_id": 3, "slot": 1}), "unknown argument `slot`"),
        ("inventory_script_set", json!({"item_id": 3, "source": "x", "run": 1}), "unknown"),
        ("inventory_rename", json!({"name": "lamp"}), "`item_id` is required"),
        ("inventory_rename", json!({"item_id": 3, "name": 5}), "`name` must be a string"),
        ("inventory_rename", json!({"item_id": "abc", "name": "lamp"}), "must be an object id"),
        ("inventory_rename", json!({"item_id": 0, "name": "lamp"}), "must be an object id"),
        ("inventory_rename", json!({"item_id": 3, "name": "a", "to": "b"}), "unknown argument"),
        ("inventory_delete", json!({"item_id": "abc"}), "must be an object id"),
        ("inventory_delete", json!({"item_id": 0}), "must be an object id"),
        ("inventory_delete", json!({"item_id": 3, "force": true}), "unknown argument `force`"),
        ("inventory_give", json!({"item_id": 3, "avatar_id": "ada"}), "must be an object id"),
        ("inventory_give", json!({"item_id": 3, "avatar_id": -1}), "must be an object id"),
        (
            "inventory_run_while_worn_set",
            json!({"item_id": "abc", "run_while_worn": true}),
            "must be an object id",
        ),
        (
            "inventory_run_while_worn_set",
            json!({"item_id": 3, "run_while_worn": "maybe"}),
            "`run_while_worn` must be true or false",
        ),
        (
            "inventory_fit",
            json!({"item_id": 0, "position": [0, 0, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1]}),
            "must be an object id",
        ),
        (
            "inventory_fit",
            json!({"item_id": 3, "position": "here", "rotation": [0, 0, 0], "scale": [1, 1, 1]}),
            "`position` must be an object",
        ),
        (
            "inventory_place",
            json!({"item_id": 3, "position": {"x": 0, "y": 1000, "z": 0}}),
            "outside the world bounds",
        ),
        ("inventory_take", json!({"id": 0}), "must be an object id"),
        ("inventory_take", json!({"id": 1.5}), "must be an object id"),
    ];
    all_rejected(&mut c, &mut conn, cases).await;
    c.shutdown().await;
}

// ------------------------------------------------------------- refusals

/// Sends the call, answers it with an `Error`, and returns the tool's text,
/// which must be an error.
async fn refused(
    c: &mut Client,
    conn: &mut MockConn,
    tool: &str,
    args: Value,
    code: ErrorCode,
    message: &str,
) -> String {
    let call = c.start_call(tool, args).await;
    let msg = conn.recv().await;
    conn.send(
        msg.seq,
        S::Error(tv_proto::v1::Error { code: code as i32, message: message.into() }),
    );
    let (text, err) = c.finish_call(call).await;
    assert!(err, "{tool}: a refusal must be a tool error: {text}");
    text
}

/// Every tool that waits for a reply and had no refusal test: the world's
/// `Error` becomes "The world refused to ...: ERROR_CODE_...: message".
#[tokio::test]
async fn refusals_of_the_remaining_tools_are_readable_tool_errors() {
    let (_world, mut conn, mut c) =
        connected_with(Script { auto_reply: false, ..Script::default() }).await;
    let object = json!({"shape": "box", "position": [0, 0.5, 0]});
    let cases = [
        ("stop", json!({}), ErrorCode::Internal, "stop", "the avatar is gone"),
        (
            "move_to",
            json!({"x": 1, "z": 1, "wait": false}),
            ErrorCode::InvalidArgument,
            "move there",
            "`move_to.target` is required",
        ),
        ("stand_up", json!({}), ErrorCode::RateLimited, "let you stand up", "too many messages"),
        (
            "create_object",
            object.clone(),
            ErrorCode::LimitExceeded,
            "create the object",
            "the world holds 10000 objects",
        ),
        (
            "create_object",
            object,
            ErrorCode::PermissionDenied,
            "create the object",
            "visitors may not build",
        ),
        (
            "edit_object",
            json!({"id": 7, "solid": false}),
            ErrorCode::PermissionDenied,
            "change object 7",
            "object 7 is locked by Ada",
        ),
        (
            "edit_object",
            json!({"id": 99, "solid": false}),
            ErrorCode::NotFound,
            "change object 99",
            "no object 99",
        ),
        (
            "delete_object",
            json!({"id": 99}),
            ErrorCode::NotFound,
            "delete object 99",
            "no object 99",
        ),
        (
            "touch_object",
            json!({"id": 99}),
            ErrorCode::NotFound,
            "let you touch object 99",
            "no object 99",
        ),
        (
            "sit_on",
            json!({"id": 99}),
            ErrorCode::NotFound,
            "let you sit on object 99",
            "no object 99",
        ),
        (
            "get_script",
            json!({"id": 7}),
            ErrorCode::NotFound,
            "show the script of object 7",
            "no object 7",
        ),
        (
            "remove_script",
            json!({"id": 7}),
            ErrorCode::PermissionDenied,
            "remove the script of object 7",
            "the object is locked by its owner",
        ),
        ("inventory_list", json!({}), ErrorCode::Internal, "list the inventory", "database busy"),
        (
            "inventory_rename",
            json!({"item_id": 12, "name": "lamp"}),
            ErrorCode::PermissionDenied,
            "rename item 12",
            "item 12 cannot be modified",
        ),
        (
            "inventory_script_get",
            json!({"item_id": 12}),
            ErrorCode::PermissionDenied,
            "read the script of item 12",
            "item 12 cannot be modified",
        ),
        (
            "inventory_run_while_worn_set",
            json!({"item_id": 12, "run_while_worn": true}),
            ErrorCode::LimitExceeded,
            "switch the script of item 12",
            "too many scripts are running",
        ),
    ];
    for (tool, args, code, what, message) in cases {
        let text = refused(&mut c, &mut conn, tool, args, code, message).await;
        let want = format!("The world refused to {what}: {}: {message}", code.as_str_name());
        assert_eq!(text, want, "{tool}");
    }
    c.shutdown().await;
}

#[tokio::test]
async fn script_refusals_explain_that_scripting_is_off() {
    let (_world, mut conn, mut c) = connected().await;
    for (tool, args) in [
        ("get_script", json!({"id": 8})),
        ("remove_script", json!({"id": 8})),
        ("set_script", json!({"id": 8, "source": "x = 1"})),
    ] {
        let text = refused(
            &mut c,
            &mut conn,
            tool,
            args,
            ErrorCode::Script,
            "scripting is switched off in this world",
        )
        .await;
        assert!(text.contains("ERROR_CODE_SCRIPT") && text.contains("ask its host"), "{text}");
    }
    c.shutdown().await;
}

/// An answer of the wrong kind is reported, not shown as success or a panic.
#[tokio::test]
async fn an_answer_of_the_wrong_kind_is_a_readable_tool_error() {
    let (_world, mut conn, mut c) = connected().await;
    for (tool, args, want) in [
        ("look", json!({}), "something other than an Observation"),
        ("get_script", json!({"id": 8}), "something other than a script"),
        ("remove_script", json!({"id": 8}), "something other than a script"),
        ("inventory_list", json!({}), "did not answer with the inventory"),
        ("inventory_script_get", json!({"item_id": 12}), "did not answer with the item's script"),
        ("inventory_script_set", json!({"item_id": 12, "source": "x"}), "did not answer with"),
    ] {
        let call = c.start_call(tool, args).await;
        let msg = conn.recv().await;
        assert!(msg.body.is_some() && !matches!(msg.body, Some(C::Ping(_))));
        conn.send(msg.seq, S::Ack(tv_proto::v1::Ack {}));
        let (text, err) = c.finish_call(call).await;
        assert!(err && text.contains(want), "{tool}: {text}");
    }
    c.shutdown().await;
}
