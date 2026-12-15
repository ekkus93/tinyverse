//! Object scripts end to end (SPEC 14): touch, timers, messages, chat,
//! failures, permissions, limits, persistence, scripting switched off, rate
//! limits, JSON clients and the scripted objects of the shipped templates.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_world::{ClientKind, Role};

const DOOR: &str = include_str!("../../../../scripts/lua/door.lua");

/// The example door, closing after half a second instead of five.
fn quick_door() -> String {
    let door = DOOR.replace("local OPEN_SECONDS = 5", "local OPEN_SECONDS = 0.5");
    assert_ne!(door, DOOR, "the door example still has OPEN_SECONDS");
    door
}

/// A script that does nothing but can be touched.
const TOUCHABLE: &str = "function on_touch(who) end";

/// Counts touches in `store`, showing the count as floating text.
const COUNTER: &str = r#"
local n = store.get("n") or 0
function on_touch(who)
  n = n + 1
  store.set("n", n)
  self:set_text("n=" .. n)
end
"#;

fn named(name: &str, x: f32, y: f32, z: f32) -> v1::ObjectSpec {
    v1::ObjectSpec { name: name.into(), ..box_at(x, y, z) }
}

fn state(info: &v1::ScriptInfo) -> v1::ScriptState {
    v1::ScriptState::try_from(info.state).unwrap()
}

/// Creates an object and returns its id.
async fn create(s: &mut Session, spec: v1::ObjectSpec) -> u64 {
    let seq = s.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(spec) })).await;
    let msg = s
        .recv_where("ObjectCreated", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::ObjectCreated(c)) => c.object.unwrap().id,
        other => panic!("create failed: {other:?}"),
    }
}

/// The reply to `seq`: a ScriptInfo, or the Error.
async fn info_reply(s: &mut Session, seq: u32) -> Result<v1::ScriptInfo, v1::Error> {
    let msg = s
        .recv_where("ScriptInfo or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ScriptInfo(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::ScriptInfo(info)) => Ok(info),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

async fn try_set(s: &mut Session, id: u64, source: &str) -> Result<v1::ScriptInfo, v1::Error> {
    let seq =
        s.send(C::ScriptSet(v1::ScriptSet { object_id: id, source: source.to_owned() })).await;
    info_reply(s, seq).await
}

async fn set_script(s: &mut Session, id: u64, source: &str) -> v1::ScriptInfo {
    try_set(s, id, source).await.unwrap_or_else(|e| panic!("ScriptSet refused: {e:?}"))
}

async fn try_get(s: &mut Session, id: u64) -> Result<v1::ScriptInfo, v1::Error> {
    let seq = s.send(C::ScriptGet(v1::ScriptGet { object_id: id })).await;
    info_reply(s, seq).await
}

async fn get_script(s: &mut Session, id: u64) -> v1::ScriptInfo {
    try_get(s, id).await.unwrap_or_else(|e| panic!("ScriptGet refused: {e:?}"))
}

/// Touches an object: `Ok` on Ack, the Error otherwise.
async fn touch(s: &mut Session, id: u64) -> Result<(), v1::Error> {
    let seq = s.send(C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: id })).await;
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

fn updated_object(m: &v1::ServerMessage, id: u64) -> Option<(&v1::ObjectInfo, u64)> {
    match &m.body {
        Some(S::ObjectUpdated(u)) => {
            u.object.as_ref().filter(|o| o.id == id).map(|o| (o, u.by_avatar_id))
        }
        _ => None,
    }
}

/// Waits for an `ObjectUpdated` of `id` that satisfies `pred`; returns the
/// object and `by_avatar_id`.
async fn updated(
    s: &mut Session,
    id: u64,
    what: &str,
    pred: impl Fn(&v1::ObjectInfo) -> bool,
) -> (v1::ObjectInfo, u64) {
    let msg = s.recv_where(what, |m| updated_object(m, id).is_some_and(|(o, _)| pred(o))).await;
    let (object, by) = updated_object(&msg, id).unwrap();
    (object.clone(), by)
}

fn spec(o: &v1::ObjectInfo) -> &v1::ObjectSpec {
    o.spec.as_ref().unwrap()
}

fn pos_x(o: &v1::ObjectInfo) -> f32 {
    spec(o).position.unwrap().x
}

fn chat(m: &v1::ServerMessage) -> Option<&v1::ChatEntry> {
    match &m.body {
        Some(S::ChatMessage(c)) => c.entry.as_ref(),
        _ => None,
    }
}

async fn owner_of(world: &TestWorld, server: &tv_server::ServerHandle) -> Session {
    join_with(server, Encoding::Json, with_token("owner", &world.owner_token())).await
}

fn snapshot_object(s: &Session, name: &str) -> v1::ObjectInfo {
    s.snapshot_objects()
        .into_iter()
        .find(|o| spec(o).name == name)
        .unwrap_or_else(|| panic!("no object {name:?} in the snapshot"))
}

#[tokio::test]
async fn a_visitor_opens_a_door_others_see_it_move_and_it_closes_by_itself() {
    let world = TestWorld::new();
    let (_, visitor_token) = world.create_token("visitor", ClientKind::Human, Role::Visitor);
    let server = world.start().await;
    let mut owner = owner_of(&world, &server).await;
    let mut visitor = join_with(&server, Encoding::Json, with_token("", &visitor_token)).await;
    let mut watcher = join_with(&server, Encoding::Binary, hello("watcher")).await;

    let door = create(
        &mut owner,
        v1::ObjectSpec { scale: Some(v(1.0, 2.0, 0.1)), ..named("door", 2.0, 1.0, 0.0) },
    )
    .await;
    let info = set_script(&mut owner, door, &quick_door()).await;
    assert_eq!(state(&info), v1::ScriptState::Running, "{info:?}");
    assert_eq!(info.object_id, door);
    assert_eq!(info.source, quick_door());
    let (o, by) = updated(&mut watcher, door, "door becomes touchable", |o| o.touchable).await;
    assert!(o.scripted);
    assert_eq!(by, 0);

    touch(&mut visitor, door).await.unwrap();
    let (open, by) =
        updated(&mut watcher, door, "door opens", |o| (pos_x(o) - 3.0).abs() < 1e-4).await;
    assert!(!spec(&open).solid);
    assert_eq!(by, 0, "changed by its script, not an avatar");
    let (closed, _) =
        updated(&mut watcher, door, "door closes", |o| (pos_x(o) - 2.0).abs() < 1e-4).await;
    assert!(spec(&closed).solid);
    assert!(closed.touchable);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_timer_changes_the_text() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let sign = create(&mut a, named("sign", 1.0, 1.0, 0.0)).await;
    let info = set_script(
        &mut a,
        sign,
        "local n = 0\nevery(\"t\", 0.2)\nfunction on_timer(name)\n  n = n + 1\n  \
         self:set_text(\"tick \" .. n)\nend\n",
    )
    .await;
    assert_eq!(state(&info), v1::ScriptState::Running);
    let (o, _) = updated(&mut a, sign, "tick 1", |o| spec(o).text == "tick 1").await;
    assert!(o.scripted && !o.touchable, "no on_touch: not touchable");
    updated(&mut a, sign, "tick 2", |o| spec(o).text == "tick 2").await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_button_opens_a_door_of_the_same_owner_only() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "alice").await;
    let mut b = join(&server, "bob").await;
    let gate_script = "function on_message(from, text)\n  if text == \"open\" then\n    \
                       local p = self.position\n    self:set{ position = { p[1], p[2] + 3, p[3] } }\n  \
                       end\nend\n";
    let button = create(&mut a, named("button", 1.0, 0.5, 0.0)).await;
    let gate = create(&mut a, named("gate", 4.0, 1.0, 0.0)).await;
    let other_gate = create(&mut b, named("gate", -4.0, 1.0, 0.0)).await;
    set_script(&mut a, gate, gate_script).await;
    set_script(&mut b, other_gate, gate_script).await;
    set_script(&mut a, button, "function on_touch(who) send(\"gate\", \"open\") end").await;

    touch(&mut b, button).await.unwrap();
    let (o, by) =
        updated(&mut b, gate, "gate lifts", |o| (spec(o).position.unwrap().y - 4.0).abs() < 1e-4)
            .await;
    assert_eq!(by, 0);
    assert_eq!(o.id, gate);
    // Bob's gate of the same name heard nothing.
    let later = b.collect(Duration::from_millis(500)).await;
    assert!(later.iter().all(|m| updated_object(m, other_gate).is_none()), "{later:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_runtime_failure_is_pushed_to_the_owner_and_repaired_by_saving() {
    let world = TestWorld::new();
    let (_, visitor_token) = world.create_token("visitor", ClientKind::Human, Role::Visitor);
    let server = world.start().await;
    let mut author = join(&server, "author").await;
    let mut visitor = join_with(&server, Encoding::Json, with_token("", &visitor_token)).await;
    let id = create(&mut author, named("trap", 1.0, 1.0, 0.0)).await;
    let broken = "function on_touch(who)\n  error(\"boom\")\nend\n";
    assert_eq!(state(&set_script(&mut author, id, broken).await), v1::ScriptState::Running);

    touch(&mut visitor, id).await.unwrap();
    let pushed =
        author.recv_where("pushed ScriptInfo", |m| matches!(m.body, Some(S::ScriptInfo(_)))).await;
    assert_eq!(pushed.reply_to, 0);
    let Some(S::ScriptInfo(info)) = pushed.body else { unreachable!() };
    assert_eq!(state(&info), v1::ScriptState::Failed);
    assert!(info.error.contains("boom"), "{info:?}");
    assert_eq!(info.error_line, 2);
    assert_eq!(info.source, broken);
    let (o, _) = updated(&mut visitor, id, "no longer touchable", |o| !o.touchable).await;
    assert!(o.scripted, "a failed script is still a script");
    assert_eq!(code(&touch(&mut visitor, id).await.unwrap_err()), ErrorCode::InvalidArgument);

    let got = get_script(&mut author, id).await;
    assert_eq!(state(&got), v1::ScriptState::Failed);
    assert_eq!((got.error.as_str(), got.error_line), (info.error.as_str(), 2));

    let fixed = "function on_touch(who)\n  self:set_text(\"ok\")\nend\n";
    let info = set_script(&mut author, id, fixed).await;
    assert_eq!(state(&info), v1::ScriptState::Running);
    assert!(info.error.is_empty());
    updated(&mut visitor, id, "touchable again", |o| o.touchable).await;
    touch(&mut visitor, id).await.unwrap();
    updated(&mut visitor, id, "the fixed script runs", |o| spec(o).text == "ok").await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_script_that_does_not_compile_is_stored_and_reported_with_its_line() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "author").await;
    let id = create(&mut a, named("thing", 1.0, 1.0, 0.0)).await;
    let source = "-- a comment\nfunction on_touch(who)\n  if then\nend\n";
    let info = set_script(&mut a, id, source).await;
    assert_eq!(state(&info), v1::ScriptState::Failed, "{info:?}");
    assert_eq!(info.error_line, 3, "{info:?}");
    assert!(!info.error.is_empty());
    assert_eq!(info.source, source);
    let (o, _) = updated(&mut a, id, "scripted", |o| o.scripted).await;
    assert!(!o.touchable);
    let got = get_script(&mut a, id).await;
    assert_eq!((state(&got), got.source.as_str()), (v1::ScriptState::Failed, source));
    a.client.close().await;
    server.shutdown().await.unwrap();

    // Still there, still failed, after a restart.
    let stored = world.store().load_scripts().unwrap();
    assert_eq!(stored.len(), 1);
    assert_eq!(stored[0].source, source);
    let server = world.start().await;
    let mut a = join(&server, "author again").await;
    let got = get_script(&mut a, id).await;
    assert_eq!((state(&got), got.error_line), (v1::ScriptState::Failed, 3));
    assert!(snapshot_object(&a, "thing").scripted);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn only_editors_may_read_and_write_scripts() {
    let world = TestWorld::new();
    let (_, visitor_token) = world.create_token("visitor", ClientKind::Human, Role::Visitor);
    let server = world.start().await;
    let mut owner = owner_of(&world, &server).await;
    let mut builder = join(&server, "builder").await;
    let mut visitor = join_with(&server, Encoding::Json, with_token("", &visitor_token)).await;

    let locked =
        create(&mut owner, v1::ObjectSpec { locked: true, ..named("locked", 1.0, 1.0, 0.0) }).await;
    set_script(&mut owner, locked, TOUCHABLE).await;
    let open = create(&mut builder, named("open", 2.0, 1.0, 0.0)).await;
    set_script(&mut builder, open, TOUCHABLE).await;

    for (who, id) in [(0, locked), (1, locked), (1, open)] {
        let who = if who == 0 { &mut builder } else { &mut visitor };
        assert_eq!(code(&try_get(who, id).await.unwrap_err()), ErrorCode::PermissionDenied);
        assert_eq!(
            code(&try_set(who, id, "x = 1").await.unwrap_err()),
            ErrorCode::PermissionDenied
        );
    }
    // The world owner may edit anything; a builder may edit unlocked objects.
    assert_eq!(get_script(&mut owner, open).await.source, TOUCHABLE);
    assert_eq!(get_script(&mut builder, open).await.source, TOUCHABLE);
    assert_eq!(code(&try_get(&mut owner, 9999).await.unwrap_err()), ErrorCode::NotFound);
    assert_eq!(code(&try_set(&mut owner, 9999, "").await.unwrap_err()), ErrorCode::NotFound);
    // An object without a script: SCRIPT_STATE_NONE.
    let plain = create(&mut builder, named("plain", 3.0, 1.0, 0.0)).await;
    let none = get_script(&mut builder, plain).await;
    assert_eq!((state(&none), none.source.as_str()), (v1::ScriptState::None, ""));
    // Visitors may still touch.
    touch(&mut visitor, locked).await.unwrap();
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn touch_refusals() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "toucher").await;
    let plain = create(&mut a, named("plain", 1.0, 1.0, 0.0)).await;
    let deaf = create(&mut a, named("deaf", 2.0, 1.0, 0.0)).await;
    set_script(&mut a, deaf, "function on_timer(name) end").await;
    let far = create(&mut a, named("far", 30.0, 1.0, 0.0)).await;
    set_script(&mut a, far, TOUCHABLE).await;
    for id in [plain, deaf] {
        let e = touch(&mut a, id).await.unwrap_err();
        assert_eq!(code(&e), ErrorCode::InvalidArgument);
        assert!(e.message.contains("touch"), "{}", e.message);
    }
    let e = touch(&mut a, far).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    assert!(e.message.contains("too far"), "{}", e.message);
    assert_eq!(code(&touch(&mut a, 9999).await.unwrap_err()), ErrorCode::NotFound);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn object_chat_is_heard_nearby_and_marked_as_a_script() {
    let world = TestWorld::fast();
    let server = world.start().await;
    let mut toucher = join(&server, "toucher").await;
    let mut near = join(&server, "near").await;
    let mut far = join_with(&server, Encoding::Binary, hello("far")).await;
    move_and_wait(&mut near, &mut toucher, 5.0, 0.0).await;
    move_and_wait(&mut far, &mut toucher, 60.0, 0.0).await;
    let bell = create(&mut toucher, named("bell", 0.0, 1.0, 0.0)).await;
    set_script(&mut toucher, bell, "function on_touch(who) say(\"hello \" .. who.name) end").await;

    touch(&mut toucher, bell).await.unwrap();
    for s in [&mut toucher, &mut near] {
        let msg = s.recv_where("the bell speaks", |m| chat(m).is_some()).await;
        let entry = chat(&msg).unwrap();
        assert_eq!(entry.text, "hello toucher");
        assert_eq!(entry.sender_object_id, bell);
        assert_eq!(entry.sender_avatar_id, 0);
        assert_eq!(entry.sender_kind, v1::ClientKind::Script as i32);
        assert_eq!(entry.sender_name, "bell");
        assert_eq!(entry.channel, v1::ChatChannel::Local as i32);
        assert_eq!(msg.reply_to, 0);
    }
    let heard = far.collect(Duration::from_millis(600)).await;
    assert!(heard.iter().all(|m| chat(m).is_none()), "far away: {heard:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn scripts_hear_avatars_but_not_each_other() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut talker = join(&server, "talker").await;
    let echo = "function on_chat(who, text)\n  say(self.name .. \" heard \" .. who.name .. \": \" .. text)\nend\n";
    let alpha = create(&mut talker, named("alpha", 0.0, 1.0, 1.0)).await;
    let beta = create(&mut talker, named("beta", 2.0, 1.0, 1.0)).await;
    set_script(&mut talker, alpha, echo).await;
    set_script(&mut talker, beta, echo).await;

    talker
        .send(C::Chat(v1::Chat { channel: v1::ChatChannel::Local as i32, text: "hi".into() }))
        .await;
    let mut lines = Vec::new();
    while lines.len() < 3 {
        let msg = talker.recv_where("chat", |m| chat(m).is_some()).await;
        lines.push(chat(&msg).unwrap().text.clone());
    }
    lines.sort();
    assert_eq!(lines, ["alpha heard talker: hi", "beta heard talker: hi", "hi"]);
    // World chat is not heard, and neither is what the scripts said.
    talker
        .send(C::Chat(v1::Chat { channel: v1::ChatChannel::World as i32, text: "loud".into() }))
        .await;
    let rest = talker.collect(Duration::from_millis(1000)).await;
    let texts: Vec<&str> = rest.iter().filter_map(chat).map(|e| e.text.as_str()).collect();
    assert_eq!(texts, ["loud"], "{rest:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_restart_keeps_the_script_its_values_and_the_text() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "counter").await;
    let id = create(&mut a, named("counter", 1.0, 1.0, 0.0)).await;
    set_script(&mut a, id, COUNTER).await;
    for n in 1..=2 {
        touch(&mut a, id).await.unwrap();
        updated(&mut a, id, "count", |o| spec(o).text == format!("n={n}")).await;
    }
    // A replaced script keeps what its predecessor stored.
    let v2 = format!("-- version 2\n{COUNTER}");
    set_script(&mut a, id, &v2).await;
    touch(&mut a, id).await.unwrap();
    updated(&mut a, id, "count 3", |o| spec(o).text == "n=3").await;
    a.client.close().await;
    server.shutdown().await.unwrap();

    let stored = world.store().load_scripts().unwrap();
    assert_eq!(stored.len(), 1);
    assert_eq!(stored[0].source, v2);
    assert_eq!(stored[0].data, [("n".to_owned(), tv_store::StoredValue::Number(3.0))]);

    let server = world.start().await;
    let mut a = join(&server, "counter again").await;
    let o = snapshot_object(&a, "counter");
    assert_eq!(spec(&o).text, "n=3");
    assert!(o.scripted && o.touchable, "{o:?}");
    let info = get_script(&mut a, id).await;
    assert_eq!((state(&info), info.source.as_str()), (v1::ScriptState::Running, v2.as_str()));
    touch(&mut a, id).await.unwrap();
    updated(&mut a, id, "count 4", |o| spec(o).text == "n=4").await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn removing_a_script() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "author").await;
    let id = create(&mut a, named("thing", 1.0, 1.0, 0.0)).await;
    set_script(&mut a, id, COUNTER).await;
    touch(&mut a, id).await.unwrap();
    updated(&mut a, id, "count", |o| spec(o).text == "n=1").await;

    let info = set_script(&mut a, id, "").await;
    assert_eq!((state(&info), info.source.as_str()), (v1::ScriptState::None, ""));
    let (o, _) = updated(&mut a, id, "unscripted", |o| !o.scripted).await;
    assert!(!o.touchable);
    assert_eq!(state(&get_script(&mut a, id).await), v1::ScriptState::None);
    assert_eq!(code(&touch(&mut a, id).await.unwrap_err()), ErrorCode::InvalidArgument);
    // Removing it again is harmless.
    assert_eq!(state(&set_script(&mut a, id, "").await), v1::ScriptState::None);
    // A new script starts from nothing: the old values went with the old one.
    set_script(&mut a, id, COUNTER).await;
    touch(&mut a, id).await.unwrap();
    updated(&mut a, id, "count restarts", |o| spec(o).text == "n=1").await;
    set_script(&mut a, id, "").await;
    a.client.close().await;
    server.shutdown().await.unwrap();

    assert!(world.store().load_scripts().unwrap().is_empty());
    let server = world.start().await;
    let a = join(&server, "author again").await;
    assert!(!snapshot_object(&a, "thing").scripted);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn deleting_a_scripted_object_takes_its_script_along() {
    let world = TestWorld::with(|f| f.limits.max_scripted_objects = Some(1));
    let server = world.start().await;
    let mut a = join(&server, "author").await;
    let busy = create(&mut a, named("busy", 1.0, 1.0, 0.0)).await;
    let busy_script = "local n = 0\nevery(\"t\", 0.1)\nfunction on_timer(name)\n  n = n + 1\n  \
         self:set_text(\"n=\" .. n)\n  store.set(\"n\", n)\nend\n";
    set_script(&mut a, busy, busy_script).await;
    updated(&mut a, busy, "it runs", |o| spec(o).text == "n=2").await;
    let seq = a.send(C::ObjectDelete(v1::ObjectDelete { id: busy })).await;
    a.recv_where("deleted", |m| m.reply_to == seq && matches!(m.body, Some(S::ObjectDeleted(_))))
        .await;
    let after = a.collect(Duration::from_millis(500)).await;
    assert!(after.iter().all(|m| updated_object(m, busy).is_none()), "{after:?}");

    // The limit of one scripted object is free again.
    let next = create(&mut a, named("next", 2.0, 1.0, 0.0)).await;
    assert_eq!(state(&set_script(&mut a, next, TOUCHABLE).await), v1::ScriptState::Running);
    a.client.close().await;
    server.shutdown().await.unwrap();
    let stored = world.store().load_scripts().unwrap();
    assert_eq!(stored.iter().map(|s| s.object).collect::<Vec<_>>(), [next]);
}

#[tokio::test]
async fn rapid_submissions_cannot_exceed_the_scripted_object_limit() {
    let world = TestWorld::with(|f| f.limits.max_scripted_objects = Some(2));
    let server = world.start().await;
    let mut a = join(&server, "fast").await;
    let mut b = join(&server, "slow").await;
    let mut ids = Vec::new();
    for x in 0..4 {
        ids.push(create(&mut a, named("box", x as f32, 1.0, 0.0)).await);
    }
    // Four submissions in a row, before any answer has arrived.
    let mut seqs = Vec::new();
    for &id in &ids {
        seqs.push(
            a.send(C::ScriptSet(v1::ScriptSet { object_id: id, source: TOUCHABLE.into() })).await,
        );
    }
    let mut outcomes = Vec::new();
    for seq in seqs {
        outcomes.push(match info_reply(&mut a, seq).await {
            Ok(info) => Ok(state(&info)),
            Err(e) => Err(code(&e)),
        });
    }
    assert_eq!(
        outcomes,
        [
            Ok(v1::ScriptState::Running),
            Ok(v1::ScriptState::Running),
            Err(ErrorCode::LimitExceeded),
            Err(ErrorCode::LimitExceeded),
        ]
    );
    // Replacing a script is not a new one; removing one makes room.
    assert_eq!(state(&set_script(&mut b, ids[0], TOUCHABLE).await), v1::ScriptState::Running);
    assert_eq!(
        code(&try_set(&mut b, ids[2], TOUCHABLE).await.unwrap_err()),
        ErrorCode::LimitExceeded
    );
    set_script(&mut b, ids[1], "").await;
    assert_eq!(state(&set_script(&mut b, ids[2], TOUCHABLE).await), v1::ScriptState::Running);
    server.shutdown().await.unwrap();
}

/// Checks a world served with scripting off: the stored door is shown as
/// scripted but not touchable, can be read as DISABLED, and cannot be set.
async fn check_scripting_off(world: &TestWorld, server: &tv_server::ServerHandle, door: u64) {
    let mut owner = owner_of(world, server).await;
    assert!(!owner.welcome.world.as_ref().unwrap().scripts_enabled);
    let o = snapshot_object(&owner, "door");
    assert!(o.scripted && !o.touchable, "{o:?}");
    let info = get_script(&mut owner, door).await;
    assert_eq!((state(&info), info.source.as_str()), (v1::ScriptState::Disabled, TOUCHABLE));
    for source in [TOUCHABLE, ""] {
        let e = try_set(&mut owner, door, source).await.unwrap_err();
        assert_eq!(code(&e), ErrorCode::Script, "{e:?}");
    }
    assert_eq!(code(&touch(&mut owner, door).await.unwrap_err()), ErrorCode::InvalidArgument);
    owner.client.close().await;
}

#[tokio::test]
async fn scripting_can_be_switched_off_by_flag_or_world_toml() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut owner = owner_of(&world, &server).await;
    assert!(owner.welcome.world.as_ref().unwrap().scripts_enabled);
    let door = create(&mut owner, named("door", 1.0, 1.0, 0.0)).await;
    set_script(&mut owner, door, TOUCHABLE).await;
    owner.client.close().await;
    server.shutdown().await.unwrap();

    // `run --no-scripts`.
    let server = world.start_with(Tuning { no_scripts: true, ..Tuning::default() }).await;
    check_scripting_off(&world, &server, door).await;
    server.shutdown().await.unwrap();

    // `scripts = false` in world.toml.
    world.edit(|f| f.scripts = false);
    let server = world.start().await;
    check_scripting_off(&world, &server, door).await;
    server.shutdown().await.unwrap();

    // Switched on again, the script was kept and runs.
    world.edit(|f| f.scripts = true);
    assert_eq!(world.store().load_scripts().unwrap().len(), 1);
    let server = world.start().await;
    let mut owner = owner_of(&world, &server).await;
    assert!(snapshot_object(&owner, "door").touchable);
    touch(&mut owner, door).await.unwrap();
    server.shutdown().await.unwrap();
}

/// Sends `count` copies of `body` at once and returns the error messages of
/// those refused as RATE_LIMITED.
async fn burst(s: &mut Session, body: C, count: usize) -> Vec<String> {
    let mut seqs = Vec::new();
    for _ in 0..count {
        seqs.push(s.send(body.clone()).await);
    }
    let mut limited = Vec::new();
    let mut answered = 0;
    while answered < count {
        let msg = s
            .recv_where("an answer", |m| {
                seqs.contains(&m.reply_to)
                    && matches!(m.body, Some(S::Ack(_) | S::Error(_) | S::ScriptInfo(_)))
            })
            .await;
        answered += 1;
        if let Some(S::Error(e)) = &msg.body
            && code(e) == ErrorCode::RateLimited
        {
            limited.push(e.message.clone());
        }
    }
    limited
}

#[tokio::test]
async fn touch_and_scripts_have_their_own_rate_limits() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "eager").await;
    let id = create(&mut a, named("button", 1.0, 1.0, 0.0)).await;
    set_script(&mut a, id, TOUCHABLE).await;

    let limited =
        burst(&mut a, C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: id }), 14).await;
    assert!(
        !limited.is_empty() && limited.iter().all(|m| m.contains("ObjectTouch")),
        "{limited:?}"
    );
    let limited = burst(&mut a, C::ScriptGet(v1::ScriptGet { object_id: id }), 14).await;
    assert!(!limited.is_empty() && limited.iter().all(|m| m.contains("ScriptGet")), "{limited:?}");
    // The burst of ScriptSet is five, and one was spent above.
    let set = C::ScriptSet(v1::ScriptSet { object_id: id, source: TOUCHABLE.into() });
    let limited = burst(&mut a, set, 8).await;
    assert!(!limited.is_empty() && limited.iter().all(|m| m.contains("ScriptSet")), "{limited:?}");
    // Object edits kept their own budget.
    let seq = a
        .send(C::ObjectUpdate(v1::ObjectUpdate {
            id,
            name: Some("still editable".into()),
            ..Default::default()
        }))
        .await;
    let msg = a
        .recv_where("the update", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectUpdated(_) | S::Error(_)))
        })
        .await;
    assert!(matches!(msg.body, Some(S::ObjectUpdated(_))), "{msg:?}");
    server.shutdown().await.unwrap();
}

/// The next JSON message satisfying `pred`.
async fn json_where(
    c: &mut Client,
    pred: impl Fn(&serde_json::Value) -> bool,
) -> serde_json::Value {
    loop {
        let value: serde_json::Value = serde_json::from_str(&c.recv_text().await).unwrap();
        if pred(&value) {
            return value;
        }
    }
}

#[tokio::test]
async fn agents_use_the_same_messages_in_json() {
    let world = TestWorld::new();
    let server = world.start().await;
    let session = join_with(&server, Encoding::Json, v1::Hello { kind: 2, ..hello("agent") }).await;
    let mut c = session.client;
    c.send_text(
        r#"{"seq":40,"objectCreate":{"spec":{"name":"agent box","shape":"SHAPE_BOX","position":{"x":1,"y":1,"z":0}}}}"#,
    )
    .await;
    let created = json_where(&mut c, |v| v["replyTo"] == 40).await;
    let id = created["objectCreated"]["object"]["id"].as_str().unwrap().to_owned();

    let source = "function on_touch(who) say(\"hi \" .. who.name) end";
    let set = serde_json::json!({"seq": 41, "scriptSet": {"objectId": id, "source": source}});
    c.send_text(&set.to_string()).await;
    let info = json_where(&mut c, |v| v["replyTo"] == 41).await;
    assert_eq!(info["scriptInfo"]["state"], "SCRIPT_STATE_RUNNING", "{info}");
    assert_eq!(info["scriptInfo"]["objectId"], id.as_str());
    assert_eq!(info["scriptInfo"]["source"], source);

    c.send_text(&format!(r#"{{"seq":42,"objectTouch":{{"objectId":"{id}"}}}}"#)).await;
    let ack = json_where(&mut c, |v| v["replyTo"] == 42).await;
    assert!(ack.get("ack").is_some(), "{ack}");
    let said = json_where(&mut c, |v| v.get("chatMessage").is_some()).await;
    let entry = &said["chatMessage"]["entry"];
    assert_eq!(entry["text"], "hi agent");
    assert_eq!(entry["senderKind"], "CLIENT_KIND_SCRIPT");
    assert_eq!(entry["senderObjectId"], id.as_str());

    c.send_text(&format!(r#"{{"seq":43,"scriptGet":{{"objectId":"{id}"}}}}"#)).await;
    let got = json_where(&mut c, |v| v["replyTo"] == 43).await;
    assert_eq!(got["scriptInfo"]["source"], source);

    c.send_text(r#"{"seq":44,"scriptSet":{"objectId":"999999","source":"x = 1"}}"#).await;
    let refused = json_where(&mut c, |v| v["replyTo"] == 44).await;
    assert_eq!(refused["error"]["code"], "ERROR_CODE_NOT_FOUND", "{refused}");
    server.shutdown().await.unwrap();
}

// ---------------------------------------------------------------- templates

/// A world made from a shipped template, with speed limits that let a test
/// walk an avatar anywhere in one step.
fn template_world(template: &str) -> TestWorld {
    TestWorld::init(template, |f| {
        f.limits.walk_speed = Some(1000.0);
        f.limits.run_speed = Some(1000.0);
        f.limits.fly_speed = Some(1000.0);
    })
}

#[tokio::test]
async fn the_house_door_opens_when_touched() {
    let world = template_world("house");
    let server = world.start().await;
    let mut visitor = join(&server, "guest").await;
    let door = snapshot_object(&visitor, "front door");
    assert!(door.scripted && door.touchable, "{door:?}");
    let x = pos_x(&door);
    touch(&mut visitor, door.id).await.unwrap();
    let (open, _) =
        updated(&mut visitor, door.id, "the door slides", |o| (pos_x(o) - (x + 1.0)).abs() < 1e-4)
            .await;
    assert!(!spec(&open).solid);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_room_lamp_switches_on_and_off() {
    let world = template_world("room");
    let server = world.start().await;
    let mut guest = join(&server, "guest").await;
    let lamp = snapshot_object(&guest, "bulb");
    assert!(lamp.touchable, "{lamp:?}");
    let emissive = v1::Material::Emissive as i32;
    let on = |o: &v1::ObjectInfo| {
        let c = spec(o).color.unwrap();
        spec(o).material == emissive && (c.g - 0xd2 as f32 / 255.0).abs() < 0.01
    };
    touch(&mut guest, lamp.id).await.unwrap();
    updated(&mut guest, lamp.id, "the lamp switches on", on).await;
    touch(&mut guest, lamp.id).await.unwrap();
    updated(&mut guest, lamp.id, "the lamp switches off", |o| spec(o).material != emissive).await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_town_clock_counts_the_seconds() {
    let world = template_world("town");
    let server = world.start().await;
    let mut guest = join(&server, "guest").await;
    let clock = snapshot_object(&guest, "clock sign");
    assert!(clock.scripted && !clock.touchable);
    let (first, _) =
        updated(&mut guest, clock.id, "clock text", |o| spec(o).text.starts_with("Running ")).await;
    let before = spec(&first).text.clone();
    let (second, _) = updated(&mut guest, clock.id, "the clock moves on", |o| {
        spec(o).text.starts_with("Running ") && spec(o).text != before
    })
    .await;
    assert!(spec(&second).text.starts_with("Running 0:00:"), "{second:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_island_campfire_greets_whoever_walks_up() {
    let world = template_world("island");
    let server = world.start().await;
    let mut walker = join(&server, "Wanderer").await;
    let mut watcher = join(&server, "watcher").await;
    let fire = snapshot_object(&walker, "campfire");
    assert!(fire.scripted);
    // Nobody is greeted at the spawn point, far from the fire.
    let quiet = walker.collect(Duration::from_millis(400)).await;
    assert!(quiet.iter().all(|m| chat(m).is_none()), "{quiet:?}");
    let p = spec(&fire).position.unwrap();
    move_and_wait(&mut walker, &mut watcher, p.x, p.z - 2.0).await;
    let msg = walker
        .recv_where("a greeting", |m| chat(m).is_some_and(|e| e.sender_object_id == fire.id))
        .await;
    let entry = chat(&msg).unwrap();
    assert!(entry.text.contains("Wanderer"), "{entry:?}");
    assert_eq!(entry.sender_name, "campfire");
    server.shutdown().await.unwrap();
}

// ---------------------------------------------------------------- cost

/// The cost of one engine tick with 200 clocks (the default scripted-object
/// limit), all firing in the same tick, including carrying out their object
/// changes in the world. Not a pass/fail test; run it with
/// `cargo test -p tv-server --release --test scripts -- --ignored --nocapture`.
#[test]
#[ignore = "a measurement, not a check"]
fn tick_cost_with_200_clocks() {
    use std::time::Instant;
    use tv_server::scripts::Scripts;
    use tv_server::store::StoreHandle;
    use tv_world::{Object, ObjectSpec, UserId, Vec3, World, WorldConfig};

    const CLOCK: &str = include_str!("../../../../scripts/lua/clock.lua");
    let config = WorldConfig::default();
    let objects: Vec<Object> = (1..=200u64)
        .map(|id| {
            let spec = ObjectSpec {
                name: format!("clock {id}"),
                position: Vec3::new((id % 20) as f32 * 3.0 - 30.0, 1.0, (id / 20) as f32 * 3.0),
                ..ObjectSpec::default()
            };
            Object::new(id, UserId::from("owner"), spec)
        })
        .collect();
    let mut world = World::new(config.clone(), objects, 201);
    let (store, _thread) = StoreHandle::spawn(tv_store::Store::open_in_memory().unwrap());
    let records = (1..=200u64)
        .map(|object| tv_store::ScriptRecord { object, source: CLOCK.to_owned(), data: vec![] })
        .collect();
    let start = 1_000_000;
    let mut scripts = Scripts::new(&config, start);
    assert_eq!(scripts.load_stored(records, &mut world, start), 0);

    let mut busy = Vec::new();
    let mut idle = Vec::new();
    for step in 1..=200i64 {
        let now = start + step * 50;
        let t = Instant::now();
        let outcome = scripts.tick(&mut world, &store, now);
        let took = t.elapsed();
        if outcome.events.is_empty() { idle.push(took) } else { busy.push(took) }
    }
    let ms = |d: &Duration| d.as_secs_f64() * 1000.0;
    let mean = |v: &[Duration]| v.iter().map(ms).sum::<f64>() / v.len().max(1) as f64;
    let max = |v: &[Duration]| v.iter().map(ms).fold(0.0, f64::max);
    println!(
        "200 clocks: {} ticks with updates, mean {:.2} ms, max {:.2} ms; {} quiet ticks, mean {:.3} ms, max {:.3} ms",
        busy.len(),
        mean(&busy),
        max(&busy),
        idle.len(),
        mean(&idle),
        max(&idle)
    );
}

/// The reply to `seq`: the Error, or `None` when the request was carried out.
async fn refusal_of(s: &mut Session, seq: u32) -> Option<v1::Error> {
    let msg = s
        .recv_where("ObjectDeleted or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectDeleted(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::Error(e)) => Some(e),
        _ => None,
    }
}

fn deletions(messages: &[v1::ServerMessage]) -> Vec<u64> {
    let mut ids: Vec<u64> = messages
        .iter()
        .filter_map(|m| match &m.body {
            Some(S::ObjectDeleted(d)) => Some(d.id),
            _ => None,
        })
        .collect();
    ids.sort_unstable();
    ids
}

/// Review follow-up U1: Alice's undo names the loose object she created; Bob linked it to his
/// since. The guarded delete is refused over JSON, nothing is deleted for anyone and both scripts
/// stay; with the whole group named it deletes both.
#[tokio::test]
async fn a_guarded_delete_of_an_object_linked_since_deletes_nothing() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut alice = join_with(&server, Encoding::Json, hello("alice")).await;
    let mut bob = join(&server, "bob").await;
    let hers = create(&mut alice, named("hers", 1.0, 0.5, 0.0)).await;
    set_script(&mut alice, hers, TOUCHABLE).await;
    let his = create(&mut bob, named("his", 2.0, 0.5, 0.0)).await;
    set_script(&mut bob, his, COUNTER).await;
    bob.send(C::ObjectLink(v1::ObjectLink { object_ids: vec![hers, his] })).await;
    bob.recv_where("linked", |m| matches!(m.body, Some(S::ObjectUpdated(_)))).await;
    bob.collect(Duration::from_millis(200)).await;
    alice.collect(Duration::from_millis(200)).await;

    let guarded = |expected_ids: Vec<u64>| {
        C::ObjectDeleteGuarded(v1::ObjectDeleteGuarded { id: hers, expected_ids })
    };
    let seq = alice.send(guarded(vec![hers])).await;
    let error = refusal_of(&mut alice, seq).await.expect("refused");
    assert_eq!(code(&error), ErrorCode::InvalidArgument);
    assert!(error.message.contains("changed"), "{}", error.message);
    assert_eq!(deletions(&bob.collect(Duration::from_millis(300)).await), Vec::<u64>::new());
    assert_eq!(get_script(&mut alice, hers).await.source, TOUCHABLE);
    assert_eq!(get_script(&mut bob, his).await.source, COUNTER);

    let seq = alice.send(guarded(vec![his, hers])).await;
    assert!(refusal_of(&mut alice, seq).await.is_none(), "the whole group is named");
    let mut both = vec![hers, his];
    both.sort_unstable();
    let mut seen = Vec::new();
    while seen.len() < 2 {
        let m =
            bob.recv_where("ObjectDeleted", |m| matches!(m.body, Some(S::ObjectDeleted(_)))).await;
        seen.push(m);
    }
    assert_eq!(deletions(&seen), both);
}

/// What a server older than ObjectDeleteGuarded does with it: the unknown field leaves the
/// message without a body, so it answers BAD_REQUEST, deletes nothing and keeps the session.
#[tokio::test]
async fn a_message_type_the_server_does_not_know_is_refused_and_deletes_nothing() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let id = create(&mut a, named("kept", 1.0, 0.5, 0.0)).await;
    // seq = 7 (field 1), then field 99 (length-delimited, empty): a oneof member this server lacks.
    a.client.send_frame(tv_proto::Frame::Binary(vec![0x08, 0x07, 0x9A, 0x06, 0x00])).await;
    let (reply_to, error) = a.client.error().await;
    assert_eq!(reply_to, 7);
    assert_eq!(code(&error), ErrorCode::BadRequest);
    assert!(error.message.contains("no body"), "{}", error.message);
    assert_eq!(get_script(&mut a, id).await.source, "", "the object is still there");
}
