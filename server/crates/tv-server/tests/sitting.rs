//! Sitting end to end (SPEC 15): sitting down and being seen seated, one
//! avatar per seat, the three ways of standing up, a seat that moves or is
//! deleted under its occupant, `on_sit` / `on_stand` scripts, JSON clients,
//! and a restart.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_world::{ClientKind, Role};

/// A chair seat whose top is at y = 0.5, at (x, z): seat point (x, 0.5, z).
fn chair(x: f32, z: f32) -> v1::ObjectSpec {
    v1::ObjectSpec {
        name: "chair".into(),
        scale: Some(v(0.5, 0.1, 0.5)),
        seat: true,
        ..box_at(x, 0.45, z)
    }
}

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

/// Sends `body` and waits for its Ack (`Ok`) or Error.
async fn request(s: &mut Session, body: C) -> Result<(), v1::Error> {
    let seq = s.send(body).await;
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

async fn sit(s: &mut Session, seat: u64) -> Result<(), v1::Error> {
    request(s, C::Sit(v1::Sit { object_id: seat })).await
}

/// The transform of `avatar` if `m` is an AvatarStates batch holding it.
fn transform_of(m: &v1::ServerMessage, avatar: u64) -> Option<v1::AvatarTransform> {
    match &m.body {
        Some(S::AvatarStates(s)) => {
            s.states.iter().find(|e| e.avatar_id == avatar).and_then(|e| e.transform.clone())
        }
        _ => None,
    }
}

/// Waits for an AvatarStates entry of `avatar` satisfying `pred`.
async fn state_where(
    s: &mut Session,
    avatar: u64,
    what: &str,
    pred: impl Fn(&v1::AvatarTransform) -> bool,
) -> v1::AvatarTransform {
    let msg = s.recv_where(what, |m| transform_of(m, avatar).is_some_and(|t| pred(&t))).await;
    transform_of(&msg, avatar).unwrap()
}

async fn seated_on(s: &mut Session, avatar: u64, seat: u64) -> v1::AvatarTransform {
    state_where(s, avatar, "seated", |t| t.seated_on == seat).await
}

async fn standing(s: &mut Session, avatar: u64) -> v1::AvatarTransform {
    state_where(s, avatar, "standing", |t| t.seated_on == 0).await
}

fn pos(t: &v1::AvatarTransform) -> v1::Vec3 {
    t.position.unwrap()
}

fn near(a: v1::Vec3, b: v1::Vec3) -> bool {
    (a.x - b.x).abs() < 1e-3 && (a.y - b.y).abs() < 1e-3 && (a.z - b.z).abs() < 1e-3
}

/// No entry for `avatar` with a seat other than `seat` arrives within `d`.
async fn stays_seated(s: &mut Session, avatar: u64, seat: u64, d: Duration) {
    for m in s.collect(d).await {
        if let Some(t) = transform_of(&m, avatar) {
            assert_eq!(t.seated_on, seat, "{t:?}");
        }
    }
}

/// The floating text of the object in an ObjectUpdated.
fn updated_text(m: &v1::ServerMessage) -> Option<String> {
    match &m.body {
        Some(S::ObjectUpdated(u)) => u.object.as_ref()?.spec.as_ref().map(|s| s.text.clone()),
        _ => None,
    }
}

#[tokio::test]
async fn sitting_is_seen_by_everyone_and_a_taken_seat_is_refused() {
    let world = TestWorld::new();
    let (_, visitor_token) = world.create_token("visitor", ClientKind::Human, Role::Visitor);
    let server = world.start().await;
    let mut builder = join_with(&server, Encoding::Binary, hello("builder")).await;
    let mut visitor = join_with(&server, Encoding::Json, with_token("", &visitor_token)).await;
    let mut watcher = join_with(&server, Encoding::Json, hello("watcher")).await;
    let seat = create(
        &mut builder,
        v1::ObjectSpec {
            rotation: Some(v1::Quat { x: 0.0, y: 1.0, z: 0.0, w: 0.0 }),
            ..chair(1.0, 2.0)
        },
    )
    .await;
    let me = builder.avatar_id();

    // The Ack comes first; the seated state follows in the next AvatarStates,
    // to the sitter as well, since the server placed it.
    let seq = builder.send(C::Sit(v1::Sit { object_id: seat })).await;
    let mut acked = false;
    let mine = loop {
        let m = builder.recv().await;
        if m.reply_to == seq {
            assert!(matches!(m.body, Some(S::Ack(_))), "{m:?}");
            acked = true;
        }
        if let Some(t) = transform_of(&m, me).filter(|t| t.seated_on == seat) {
            assert!(acked, "the seated state came before the Ack");
            assert_eq!(m.reply_to, 0);
            break t;
        }
    };
    assert!(near(pos(&mine), v(1.0, 0.5, 2.0)), "{mine:?}");
    assert!((mine.yaw - 180.0).abs() < 1e-3, "faces the way the seat faces: {mine:?}");
    assert_eq!(mine.animation, "sit");
    assert!(near(mine.velocity.unwrap(), v(0.0, 0.0, 0.0)));
    let seen = seated_on(&mut watcher, me, seat).await;
    assert_eq!(seen, mine);

    // One per seat; the visitor may sit, but not here.
    let err = sit(&mut visitor, seat).await.unwrap_err();
    assert_eq!(code(&err), ErrorCode::InvalidArgument);
    assert!(err.message.contains("taken by builder"), "{}", err.message);
    let err = sit(&mut visitor, 99_999).await.unwrap_err();
    assert_eq!(code(&err), ErrorCode::NotFound);
    let not_a_seat = create(&mut builder, box_at(-1.0, 0.5, 0.0)).await;
    let err = sit(&mut visitor, not_a_seat).await.unwrap_err();
    assert!(err.message.contains("not a seat"), "{}", err.message);
    let far = create(&mut builder, chair(0.0, 30.0)).await;
    let err = sit(&mut visitor, far).await.unwrap_err();
    assert!(err.message.contains("too far"), "{}", err.message);
    let other = create(&mut builder, chair(-2.0, 2.0)).await;
    sit(&mut visitor, other).await.unwrap();
    seated_on(&mut watcher, visitor.avatar_id(), other).await;

    // Someone joining later sees both seated in the snapshot.
    let late = join(&server, "late").await;
    let seats: Vec<(u64, u64)> = late
        .snapshot_avatars()
        .iter()
        .map(|a| (a.id, a.transform.as_ref().unwrap().seated_on))
        .filter(|(_, s)| *s != 0)
        .collect();
    assert!(seats.contains(&(me, seat)) && seats.contains(&(visitor.avatar_id(), other)));
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn stand_stands_up_where_the_avatar_sat() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Binary, hello("a")).await;
    let mut watcher = join(&server, "watcher").await;
    let seat = create(&mut a, chair(1.0, 2.0)).await;
    let me = a.avatar_id();
    sit(&mut a, seat).await.unwrap();
    seated_on(&mut a, me, seat).await;
    // Standing when standing is a no-op; standing when seated is announced
    // to everyone, the sitter included.
    request(&mut a, C::Stand(v1::Stand {})).await.unwrap();
    let up = standing(&mut a, me).await;
    assert!(near(pos(&up), v(1.0, 0.5, 2.0)), "{up:?}");
    assert_eq!(up.animation, "idle");
    assert_eq!(standing(&mut watcher, me).await, up);
    request(&mut a, C::Stand(v1::Stand {})).await.unwrap();
    // The seat is free again.
    let mut b = join(&server, "b").await;
    sit(&mut b, seat).await.unwrap();
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn move_to_stands_up_and_walks_off() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "a").await;
    let mut watcher = join_with(&server, Encoding::Binary, hello("watcher")).await;
    let seat = create(&mut a, chair(1.0, 2.0)).await;
    let me = a.avatar_id();
    sit(&mut a, seat).await.unwrap();
    seated_on(&mut watcher, me, seat).await;
    let go =
        C::MoveTo(v1::MoveTo { target: Some(v(1.0, 0.0, 6.0)), mode: v1::MoveMode::Walk as i32 });
    request(&mut a, go).await.unwrap();
    let walking = state_where(&mut watcher, me, "walking off", |t| t.seated_on == 0).await;
    assert!(pos(&walking).z >= 2.0 && pos(&walking).z < 6.0, "{walking:?}");
    state_where(&mut watcher, me, "arrived", |t| near(pos(t), v(1.0, 0.0, 6.0))).await;
    // Free again.
    let mut b = join(&server, "b").await;
    sit(&mut b, seat).await.unwrap();
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn reporting_the_seat_point_stays_seated_and_moving_away_stands_up() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Binary, hello("a")).await;
    let mut watcher = join(&server, "watcher").await;
    let seat = create(&mut a, chair(1.0, 2.0)).await;
    let me = a.avatar_id();
    sit(&mut a, seat).await.unwrap();
    seated_on(&mut watcher, me, seat).await;

    // An idle client goes on reporting where it is: seated, unchanged.
    for _ in 0..5 {
        a.send(state_at(1.0, 0.5, 2.0)).await;
        a.send(state_at(1.02, 0.47, 2.03)).await;
    }
    stays_seated(&mut watcher, me, seat, Duration::from_millis(300)).await;

    // A step away stands it up, checked from the seat point.
    a.send(state_at(1.0, 0.5, 2.4)).await;
    let up = standing(&mut watcher, me).await;
    assert!(near(pos(&up), v(1.0, 0.5, 2.4)), "{up:?}");
    let msgs = a.collect(Duration::from_millis(200)).await;
    assert!(
        !msgs.iter().any(|m| matches!(m.body, Some(S::AvatarCorrection(_)))),
        "the speed check did not trip: {msgs:?}"
    );
    server.shutdown().await.unwrap();
}

/// Moves its object 0.1 m along x every 0.2 s.
const MOVING_SEAT: &str = r#"
every("move", 0.2)
function on_timer()
  local p = self.position
  self:set{ position = { p[1] + 0.1, p[2], p[3] } }
end
"#;

#[tokio::test]
async fn a_seat_moved_by_its_script_carries_its_occupant() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "a").await;
    let mut watcher = join_with(&server, Encoding::Binary, hello("watcher")).await;
    let seat = create(&mut a, chair(1.0, 2.0)).await;
    let me = a.avatar_id();
    sit(&mut a, seat).await.unwrap();
    seated_on(&mut watcher, me, seat).await;
    let seq =
        a.send(C::ScriptSet(v1::ScriptSet { object_id: seat, source: MOVING_SEAT.into() })).await;
    a.recv_where("ScriptInfo", |m| m.reply_to == seq).await;

    let moved =
        state_where(&mut watcher, me, "carried along", |t| t.seated_on == seat && pos(t).x > 1.25)
            .await;
    assert!((pos(&moved).y - 0.5).abs() < 1e-3 && (pos(&moved).z - 2.0).abs() < 1e-3);
    // The sitter's own client hears it too: the server moved it.
    state_where(&mut a, me, "carried along", |t| t.seated_on == seat && pos(t).x > 1.25).await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn deleting_an_occupied_seat_stands_its_occupant_up() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut owner = join(&server, "owner").await;
    let mut sitter = join_with(&server, Encoding::Binary, hello("sitter")).await;
    let seat = create(&mut owner, chair(1.0, 2.0)).await;
    let me = sitter.avatar_id();
    sit(&mut sitter, seat).await.unwrap();
    seated_on(&mut owner, me, seat).await;
    owner.send(C::ObjectDelete(v1::ObjectDelete { id: seat })).await;
    owner.recv_where("ObjectDeleted", |m| matches!(m.body, Some(S::ObjectDeleted(_)))).await;
    let up = standing(&mut owner, me).await;
    assert!(near(pos(&up), v(1.0, 0.5, 2.0)), "{up:?}");
    assert_eq!(standing(&mut sitter, me).await, up);

    // Clearing the seat flag does the same.
    let seat = create(&mut owner, chair(1.0, 2.0)).await;
    sit(&mut sitter, seat).await.unwrap();
    seated_on(&mut owner, me, seat).await;
    let clear = v1::ObjectUpdate { id: seat, seat: Some(false), ..Default::default() };
    owner.send(C::ObjectUpdate(clear)).await;
    standing(&mut owner, me).await;
    server.shutdown().await.unwrap();
}

/// Shows who sat down and who stood up as its floating text (chat would
/// soon hit the script's limit of two lines a second).
const ANNOUNCER: &str = r#"
function on_sit(who) self:set_text("sat " .. who.name .. " " .. tostring(who.seated_on == self.id)) end
function on_stand(who) self:set_text("stood " .. who.name .. " " .. tostring(who.seated_on)) end
"#;

fn heard(text: &'static str) -> impl Fn(&v1::ServerMessage) -> bool {
    move |m| updated_text(m).as_deref() == Some(text)
}

#[tokio::test]
async fn on_sit_and_on_stand_scripts_fire() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut owner = join(&server, "owner").await;
    let seat = create(&mut owner, chair(1.0, 2.0)).await;
    let set = v1::ScriptSet { object_id: seat, source: ANNOUNCER.into() };
    let seq = owner.send(C::ScriptSet(set)).await;
    let info = owner.recv_where("ScriptInfo", |m| m.reply_to == seq).await;
    let Some(S::ScriptInfo(info)) = info.body else { panic!("{info:?}") };
    assert_eq!(info.state, v1::ScriptState::Running as i32, "{info:?}");

    let mut guest = join_with(&server, Encoding::Binary, hello("guest")).await;
    sit(&mut guest, seat).await.unwrap();
    owner.recv_where("on_sit", heard("sat guest true")).await;
    request(&mut guest, C::Stand(v1::Stand {})).await.unwrap();
    owner.recv_where("on_stand", heard("stood guest nil")).await;

    // Moving off, and leaving the world while seated, count as standing up.
    sit(&mut guest, seat).await.unwrap();
    owner.recv_where("on_sit", heard("sat guest true")).await;
    guest.send(state_at(1.0, 0.5, 3.0)).await;
    owner.recv_where("on_stand by moving", heard("stood guest nil")).await;
    sit(&mut guest, seat).await.unwrap();
    owner.recv_where("on_sit", heard("sat guest true")).await;
    guest.client.close().await;
    owner.recv_where("on_stand on leaving", heard("stood guest nil")).await;
    // And the seat is free.
    sit(&mut owner, seat).await.unwrap();
    owner.recv_where("on_sit", heard("sat owner true")).await;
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

/// The JSON transform of `avatar` in an `avatarStates` message, if any.
fn json_state<'a>(v: &'a serde_json::Value, avatar: &str) -> Option<&'a serde_json::Value> {
    v["avatarStates"]["states"]
        .as_array()?
        .iter()
        .find(|e| e["avatarId"] == avatar)
        .map(|e| &e["transform"])
}

#[tokio::test]
async fn agents_sit_and_stand_in_json() {
    let world = TestWorld::new();
    let server = world.start().await;
    let session = join_with(&server, Encoding::Json, v1::Hello { kind: 2, ..hello("agent") }).await;
    let me = session.avatar_id().to_string();
    let mut c = session.client;
    c.send_text(
        r#"{"seq":1,"objectCreate":{"spec":{"name":"bench","shape":"SHAPE_BOX","position":{"x":1,"y":0.25,"z":2},"scale":{"x":1.6,"y":0.5,"z":0.4},"seat":true}}}"#,
    )
    .await;
    let created = json_where(&mut c, |v| v["replyTo"] == 1).await;
    let object = &created["objectCreated"]["object"];
    assert_eq!(object["spec"]["seat"], true, "{created}");
    let id = object["id"].as_str().unwrap().to_owned();

    c.send_text(&format!(r#"{{"seq":2,"sit":{{"objectId":"{id}"}}}}"#)).await;
    let ack = json_where(&mut c, |v| v["replyTo"] == 2).await;
    assert!(ack.get("ack").is_some(), "{ack}");
    let seated =
        json_where(&mut c, |v| json_state(v, &me).is_some_and(|t| t["seatedOn"] == id.as_str()))
            .await;
    let t = json_state(&seated, &me).unwrap();
    assert_eq!(t["animation"], "sit", "{t}");
    assert_eq!(t["position"]["y"], 0.5, "{t}");

    c.send_text(r#"{"seq":3,"stand":{}}"#).await;
    let ack = json_where(&mut c, |v| v["replyTo"] == 3).await;
    assert!(ack.get("ack").is_some(), "{ack}");
    json_where(&mut c, |v| json_state(v, &me).is_some_and(|t| t["seatedOn"] == "0")).await;

    c.send_text(r#"{"seq":4,"sit":{"objectId":"999999"}}"#).await;
    let refused = json_where(&mut c, |v| v["replyTo"] == 4).await;
    assert_eq!(refused["error"]["code"], "ERROR_CODE_NOT_FOUND", "{refused}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_restart_keeps_the_seat_and_nobody_is_seated_afterwards() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "a").await;
    let seat = create(&mut a, chair(1.0, 2.0)).await;
    sit(&mut a, seat).await.unwrap();
    let me = a.avatar_id();
    seated_on(&mut a, me, seat).await;
    server.shutdown().await.unwrap();

    let stored = world.store().load_world().unwrap().objects;
    assert!(stored.iter().any(|o| o.id == seat && o.spec.seat), "{stored:?}");

    let server = world.start().await;
    let mut b = join(&server, "b").await;
    let object = b.snapshot_objects().into_iter().find(|o| o.id == seat).unwrap();
    assert!(object.spec.as_ref().unwrap().seat);
    assert_eq!(b.welcome.avatar.as_ref().unwrap().transform.as_ref().unwrap().seated_on, 0);
    assert!(b.snapshot_avatars().iter().all(|a| a.transform.as_ref().unwrap().seated_on == 0));
    sit(&mut b, seat).await.unwrap();
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn alice_takes_the_armchair_at_the_tea_party() {
    let world = TestWorld::init("teaparty", |f| {
        f.limits.walk_speed = Some(1000.0);
        f.limits.run_speed = Some(1000.0);
    });
    let server = world.start().await;
    let mut alice = join(&server, "Alice").await;
    let seats: Vec<v1::ObjectInfo> =
        alice.snapshot_objects().into_iter().filter(|o| o.spec.as_ref().unwrap().seat).collect();
    assert_eq!(seats.len(), 9, "{seats:?}");
    let chair = seats.iter().find(|o| o.spec.as_ref().unwrap().name == "Alice's armchair").unwrap();
    // Walk up to the end of the table, then sit.
    alice.send(state_at(-3.5, 0.0, 0.0)).await;
    sit(&mut alice, chair.id).await.unwrap();
    let me = alice.avatar_id();
    let t = seated_on(&mut alice, me, chair.id).await;
    assert!((t.yaw - 90.0).abs() < 1e-3, "faces along the table: {t:?}");
    let said = alice
        .recv_where("the armchair's on_sit", |m| match &m.body {
            Some(S::ChatMessage(c)) => c.entry.as_ref().is_some_and(|e| e.text.contains("No room")),
            _ => false,
        })
        .await;
    let Some(S::ChatMessage(c)) = said.body else { unreachable!() };
    assert!(c.entry.unwrap().text.contains("Alice sat down"));
    server.shutdown().await.unwrap();
}
