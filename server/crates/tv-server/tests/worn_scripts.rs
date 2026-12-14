//! Scripts on items and worn items over the wire (SPEC 19.6): the script
//! moves with take and place, `on_wear` and `on_take_off`, touching a worn
//! item, unworn scripts that do not run, the item settings and the world
//! switch, and item scripts across a restart.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::v1::{
    self, AttachPoint, ErrorCode, client_message::Body as C, server_message::Body as S,
};

/// A hat that says what happens to it and counts its wearings in `store`.
const HAT: &str = r#"
local n = store.get("worn") or 0
function on_wear(who)
  n = n + 1
  store.set("worn", n)
  say("worn by " .. who.name .. " " .. n)
end
function on_take_off(who) say("off " .. who.name) store.set("off", true) end
function on_touch(who) say("touched by " .. who.name) end
"#;

/// Says something as soon as it runs, and then every 0.1 s.
const CHATTY: &str = r#"
function on_start() say("started") every("t", 0.1) end
function on_timer() say("tick") end
"#;

fn item_of(m: &v1::ServerMessage) -> Option<&v1::InventoryItem> {
    match &m.body {
        Some(S::InventoryUpdated(u)) => u.item.as_ref(),
        _ => None,
    }
}

fn said(m: &v1::ServerMessage) -> Option<&str> {
    match &m.body {
        Some(S::ChatMessage(c)) => c.entry.as_ref().map(|e| e.text.as_str()),
        _ => None,
    }
}

async fn hear(s: &mut Session, text: &str) -> v1::ChatEntry {
    let msg = s.recv_where(text, |m| said(m) == Some(text)).await;
    let Some(S::ChatMessage(c)) = msg.body else { unreachable!() };
    c.entry.unwrap()
}

/// Builds a box with `source` as its script and returns its id.
async fn scripted_box(s: &mut Session, source: &str) -> u64 {
    s.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(3.0, 0.5, 0.0)) })).await;
    let created = s.recv_where("created", |m| matches!(m.body, Some(S::ObjectCreated(_)))).await;
    let Some(S::ObjectCreated(c)) = created.body else { unreachable!() };
    let id = c.object.unwrap().id;
    let seq =
        s.send(C::ScriptSet(v1::ScriptSet { object_id: id, source: source.to_owned() })).await;
    s.recv_where("ScriptInfo", |m| m.reply_to == seq && matches!(m.body, Some(S::ScriptInfo(_))))
        .await;
    id
}

/// Takes the object into the inventory and returns the new item.
async fn take(s: &mut Session, object: u64) -> v1::InventoryItem {
    s.send(C::InventoryTake(v1::InventoryTake { object_id: object })).await;
    item_of(&s.recv_where("item", |m| item_of(m).is_some()).await).unwrap().clone()
}

async fn wear(s: &mut Session, item: u64) {
    s.send(C::InventoryWear(v1::InventoryWear { item_id: item, point: AttachPoint::Head as i32 }))
        .await;
}

/// The reply to an item script request: the source, or the error.
async fn script_reply(s: &mut Session, seq: u32) -> Result<String, v1::Error> {
    let msg = s
        .recv_where("InventoryScript or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::InventoryScript(_) | S::Error(_)))
        })
        .await;
    match msg.body {
        Some(S::InventoryScript(x)) => Ok(x.source),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

async fn get_item_script(s: &mut Session, item: u64) -> Result<String, v1::Error> {
    let seq =
        s.send(C::InventoryScriptGet(v1::InventoryScriptGet { member: 0, item_id: item })).await;
    script_reply(s, seq).await
}

async fn set_item_script(s: &mut Session, item: u64, source: &str) -> Result<String, v1::Error> {
    let seq = s
        .send(C::InventoryScriptSet(v1::InventoryScriptSet {
            member: 0,
            item_id: item,
            source: source.to_owned(),
        }))
        .await;
    script_reply(s, seq).await
}

#[tokio::test]
async fn a_worn_script_hears_wear_touch_and_take_off() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "friend").await;
    let object = scripted_box(&mut a, HAT).await;
    let item = take(&mut a, object).await;
    assert!(item.has_script && item.run_while_worn && !item.touchable);
    assert_eq!(get_item_script(&mut a, item.id).await.unwrap(), HAT);

    wear(&mut a, item.id).await;
    // The script handles touch, so the worn item is touchable for all, as
    // soon as it is loaded; on_wear runs at the next tick.
    b.recv_where("touchable", |m| match &m.body {
        Some(S::AvatarWorn(w)) => w.items.iter().any(|i| i.id == item.id && i.touchable),
        _ => false,
    })
    .await;
    let entry = hear(&mut b, "worn by wearer 1").await;
    assert_eq!(entry.sender_object_id, item.id);
    let seq = b.send(C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: item.id })).await;
    b.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
    hear(&mut a, "touched by friend").await;

    // A script says at most two lines a second.
    a.collect(Duration::from_millis(1100)).await;
    a.send(C::InventoryTakeOff(v1::InventoryTakeOff { item_id: item.id })).await;
    hear(&mut b, "off wearer").await;
    // Taken off, it is not touchable any more.
    let seq = b.send(C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: item.id })).await;
    let (reply_to, e) = b.error().await;
    assert_eq!(reply_to, seq);
    assert_ne!(code(&e), ErrorCode::Unspecified);

    // Worn again, the script starts again with what it stored.
    wear(&mut a, item.id).await;
    hear(&mut b, "worn by wearer 2").await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn leaving_runs_on_take_off_and_keeps_what_it_stored() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "friend").await;
    let object = scripted_box(&mut a, HAT).await;
    let item = take(&mut a, object).await;
    wear(&mut a, item.id).await;
    hear(&mut b, "worn by wearer 1").await;
    a.client.close().await;
    // Its wearer is gone, so nobody hears it; but it ran and stored.
    b.recv_where("AvatarLeft", |m| matches!(m.body, Some(S::AvatarLeft(_)))).await;
    server.shutdown().await.unwrap();
    let scripts = world.store().load_item_scripts().unwrap();
    let stored = scripts.iter().find(|s| s.object == item.id).expect("the item keeps its script");
    assert_eq!(stored.source, HAT);
    assert!(stored.data.iter().any(|(k, _)| k == "off"), "{:?}", stored.data);
    assert!(world.store().load_scripts().unwrap().is_empty(), "the object's script moved");
}

#[tokio::test]
async fn a_quick_rejoin_wears_the_hat_again_with_its_fit_and_on_wear() {
    // A phone's file pick: the connection drops and the same user is back
    // within seconds (SPEC 2, 19.5; AR9).
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "friend").await;
    let object = scripted_box(&mut a, HAT).await;
    let item = take(&mut a, object).await;
    wear(&mut a, item.id).await;
    hear(&mut b, "worn by wearer 1").await;
    a.send(C::InventoryFit(v1::InventoryFit {
        item_id: item.id,
        position: Some(v(0.0, 0.1, 0.0)),
        rotation: None,
        scale: Some(v(0.5, 0.5, 0.5)),
    }))
    .await;
    b.recv_where("the fit", |m| match &m.body {
        Some(S::AvatarWorn(w)) => w.items.iter().any(|i| i.fit_scale == Some(v(0.5, 0.5, 0.5))),
        _ => false,
    })
    .await;
    let token = a.welcome.session_token.clone();
    a.client.close().await;
    b.recv_where("AvatarLeft", |m| matches!(m.body, Some(S::AvatarLeft(_)))).await;

    let a = join_with(&server, tv_proto::Encoding::Binary, with_token("wearer", &token)).await;
    // The returning avatar wears the hat in its own Welcome, with the fit,
    // and others see it in the join.
    let me = a.welcome.avatar.as_ref().unwrap();
    assert_eq!(me.worn.len(), 1, "{:?}", me.worn);
    assert_eq!(me.worn[0].id, item.id);
    assert_eq!(me.worn[0].worn_at, AttachPoint::Head as i32);
    assert_eq!(me.worn[0].fit_scale, Some(v(0.5, 0.5, 0.5)));
    let joined = b.recv_where("AvatarJoined", |m| matches!(m.body, Some(S::AvatarJoined(_)))).await;
    let Some(S::AvatarJoined(j)) = joined.body else { unreachable!() };
    assert_eq!(j.avatar.unwrap().worn.len(), 1);
    // And the script hears the wear again, with what it stored.
    hear(&mut b, "worn by wearer 2").await;
    server.shutdown().await.unwrap();
}

/// How a ban is made while the user is away.
#[derive(Clone, Copy, Debug)]
enum Route {
    /// The owner bans and unbans over the protocol.
    Admin,
    /// `tinyverse-server user ban` and `unban` run as a separate process
    /// against the world directory while this server keeps running.
    Cli,
    /// No ban.
    Nothing,
}

const PLACE: (f32, f32, f32) = (12.0, 0.0, -9.0);
const YAW: f32 = 135.0;

fn cli(args: &[&str], dir: &std::path::Path, user: &str) {
    let out = std::process::Command::new(env!("CARGO_BIN_EXE_tinyverse-server"))
        .env_remove("RUST_LOG")
        .args(args)
        .arg(dir)
        .arg(user)
        .output()
        .unwrap();
    assert!(out.status.success(), "{args:?}: {}", String::from_utf8_lossy(&out.stderr));
}

/// A user wears a fitted scripted hat, leaves from `PLACE` facing `YAW`, is
/// banned and unbanned as `route` says, and returns. Returns the Welcome's
/// avatar, the returning session, the host and the item id, with the server.
async fn leave_ban_and_return(
    route: Route,
) -> (v1::AvatarInfo, Session, Session, u64, TestWorld, tv_server::ServerHandle) {
    let world = TestWorld::fast();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut host =
        join_with(&server, tv_proto::Encoding::Json, with_token("host", &world.owner_token()))
            .await;
    let object = scripted_box(&mut a, HAT).await;
    let item = take(&mut a, object).await;
    wear(&mut a, item.id).await;
    hear(&mut host, "worn by wearer 1").await;
    a.send(C::InventoryFit(v1::InventoryFit {
        item_id: item.id,
        position: Some(v(0.0, 0.1, 0.0)),
        rotation: None,
        scale: Some(v(0.5, 0.5, 0.5)),
    }))
    .await;
    host.recv_where("the fit", |m| match &m.body {
        Some(S::AvatarWorn(w)) => w.items.iter().any(|i| i.fit_scale == Some(v(0.5, 0.5, 0.5))),
        _ => false,
    })
    .await;
    a.send(C::AvatarState(v1::AvatarState {
        transform: Some(v1::AvatarTransform {
            position: Some(v(PLACE.0, PLACE.1, PLACE.2)),
            yaw: YAW,
            move_mode: v1::MoveMode::Walk as i32,
            ..Default::default()
        }),
    }))
    .await;
    let avatar = a.welcome.avatar.as_ref().unwrap().id;
    host.recv_where("the move", |m| state_of(m, avatar) == Some(v(PLACE.0, PLACE.1, PLACE.2)))
        .await;
    let token = a.welcome.session_token.clone();
    let user = a.user_id().to_owned();
    a.client.close().await;
    host.recv_where("AvatarLeft", |m| matches!(m.body, Some(S::AvatarLeft(_)))).await;

    match route {
        Route::Admin => {
            for action in [
                v1::admin::Action::Ban(v1::admin::Ban {
                    user_id: user.clone(),
                    reason: String::new(),
                }),
                v1::admin::Action::Unban(v1::admin::Unban { user_id: user.clone() }),
            ] {
                let seq = host.send(C::Admin(v1::Admin { action: Some(action) })).await;
                host.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_))))
                    .await;
            }
        }
        Route::Cli => {
            // The server stays up the whole time.
            cli(&["user", "ban"], world.path(), &user);
            cli(&["user", "unban"], world.path(), &user);
        }
        Route::Nothing => {}
    }
    let a = join_with(&server, tv_proto::Encoding::Binary, with_token("wearer", &token)).await;
    let me = a.welcome.avatar.clone().unwrap();
    (me, a, host, item.id, world, server)
}

async fn check_unworn_at_the_old_place(route: Route) {
    let (me, mut a, mut host, item, _world, server) = leave_ban_and_return(route).await;
    let t = me.transform.as_ref().unwrap();
    assert_eq!(t.position, Some(v(PLACE.0, PLACE.1, PLACE.2)), "{route:?}");
    assert_eq!(t.yaw, YAW, "{route:?}");
    assert!(me.worn.is_empty(), "{route:?}: {:?}", me.worn);
    // Inventory and fit are kept, and the script did not hear a wear.
    a.send(C::InventoryRequest(v1::InventoryRequest {})).await;
    let kept = a
        .recv_where("the item", |m| {
            matches!(&m.body, Some(S::InventoryList(l)) if l.items.iter().any(|i| i.id == item))
        })
        .await;
    let Some(S::InventoryList(list)) = kept.body else { unreachable!() };
    let kept = list.items.iter().find(|i| i.id == item).unwrap();
    assert_eq!(kept.fit_scale, Some(v(0.5, 0.5, 0.5)));
    assert_eq!(kept.worn_at, AttachPoint::Unspecified as i32);
    let heard = host.collect(Duration::from_millis(600)).await;
    assert!(!heard.iter().any(|m| said(m) == Some("worn by wearer 2")), "{heard:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_ban_while_away_means_nothing_is_worn_on_the_return_after_an_unban() {
    // The owner bans a user who has just left; the remembered worn items go
    // with the ban (AF2), the remembered place and yaw stay (A6).
    check_unworn_at_the_old_place(Route::Admin).await;
}

#[tokio::test]
async fn a_cli_ban_and_unban_while_away_means_nothing_is_worn_on_the_return() {
    // `tinyverse-server user ban` then `unban` on the running server's
    // directory, both before the next join (A2).
    check_unworn_at_the_old_place(Route::Cli).await;
}

#[tokio::test]
async fn an_ordinary_quick_return_restores_the_place_and_runs_on_wear() {
    let (me, _a, mut host, _item, _world, server) = leave_ban_and_return(Route::Nothing).await;
    let t = me.transform.as_ref().unwrap();
    assert_eq!((t.position, t.yaw), (Some(v(PLACE.0, PLACE.1, PLACE.2)), YAW));
    assert_eq!(me.worn.len(), 1);
    hear(&mut host, "worn by wearer 2").await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn scripts_of_items_in_the_inventory_do_not_run() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "owner").await;
    let object = scripted_box(&mut a, "x = 1").await;
    let item = take(&mut a, object).await;
    assert_eq!(set_item_script(&mut a, item.id, CHATTY).await.unwrap(), CHATTY);
    let heard = a.collect(Duration::from_millis(400)).await;
    assert!(!heard.iter().any(|m| said(m).is_some()), "{heard:?}");
    assert_eq!(get_item_script(&mut a, item.id).await.unwrap(), CHATTY);
    // Switched off, it does not run when worn either.
    let seq = a
        .send(C::InventoryRunWhileWornSet(v1::InventoryRunWhileWornSet {
            item_id: item.id,
            run_while_worn: false,
        }))
        .await;
    a.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
    wear(&mut a, item.id).await;
    let heard = a.collect(Duration::from_millis(400)).await;
    assert!(!heard.iter().any(|m| said(m).is_some()), "{heard:?}");
    // Switched on while worn, it starts.
    a.send(C::InventoryRunWhileWornSet(v1::InventoryRunWhileWornSet {
        item_id: item.id,
        run_while_worn: true,
    }))
    .await;
    hear(&mut a, "started").await;
    hear(&mut a, "tick").await;
    // A worn item's script cannot be replaced.
    let e = set_item_script(&mut a, item.id, "").await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::PermissionDenied);
    assert!(e.message.contains("take it off first"), "{}", e.message);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_world_switch_keeps_worn_scripts_stopped() {
    let world = TestWorld::with(|f| f.worn_scripts = false);
    let server = world.start().await;
    let mut a = join(&server, "owner").await;
    let object = scripted_box(&mut a, CHATTY).await;
    // The object's own script runs.
    hear(&mut a, "started").await;
    let item = take(&mut a, object).await;
    assert!(item.has_script);
    wear(&mut a, item.id).await;
    let heard = a.collect(Duration::from_millis(400)).await;
    assert!(!heard.iter().any(|m| said(m) == Some("started")), "{heard:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn placing_an_item_gives_the_object_its_script_and_data() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "builder").await;
    let counter = r#"
        local n = store.get("n") or 0
        function on_touch() n = n + 1 store.set("n", n) say("n=" .. n) end
    "#;
    let object = scripted_box(&mut a, counter).await;
    let seq = a.send(C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: object })).await;
    a.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
    hear(&mut a, "n=1").await;
    let item = take(&mut a, object).await;
    a.send(C::InventoryPlace(v1::InventoryPlace {
        item_id: item.id,
        position: Some(v(2.0, 0.5, 0.0)),
    }))
    .await;
    let placed = a
        .recv_where("touchable copy", |m| match &m.body {
            Some(S::ObjectUpdated(u)) => u.object.as_ref().is_some_and(|o| o.touchable),
            _ => false,
        })
        .await;
    let Some(S::ObjectUpdated(u)) = placed.body else { unreachable!() };
    let copy = u.object.unwrap().id;
    let seq = a.send(C::ObjectTouch(v1::ObjectTouch { member: 0, object_id: copy })).await;
    a.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
    hear(&mut a, "n=2").await;
    // The item keeps its own copy of the data.
    assert_eq!(get_item_script(&mut a, item.id).await.unwrap(), counter);
    server.shutdown().await.unwrap();
    let items = world.store().load_item_scripts().unwrap();
    let kept = items.iter().find(|s| s.object == item.id).unwrap();
    assert_eq!(kept.data, vec![("n".to_owned(), tv_store::StoredValue::Number(1.0))]);
}

#[tokio::test]
async fn item_scripts_survive_a_restart_and_belong_to_their_owner() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "owner").await;
    let mut b = join(&server, "other").await;
    let object = scripted_box(&mut a, HAT).await;
    let item = take(&mut a, object).await;
    let e = get_item_script(&mut b, item.id).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::NotFound);
    let long = "x".repeat(16 * 1024 + 1);
    let e = set_item_script(&mut a, item.id, &long).await.unwrap_err();
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let token = a.welcome.session_token.clone();
    server.shutdown().await.unwrap();

    let server = world.start().await;
    let mut a = join_with(&server, tv_proto::Encoding::Json, with_token("owner", &token)).await;
    a.send(C::InventoryRequest(v1::InventoryRequest {})).await;
    let list = a.recv_where("list", |m| matches!(m.body, Some(S::InventoryList(_)))).await;
    let Some(S::InventoryList(list)) = list.body else { unreachable!() };
    let mine = list.items.iter().find(|i| i.id == item.id).expect("the item survives");
    assert!(mine.has_script && mine.run_while_worn);
    assert_eq!(get_item_script(&mut a, item.id).await.unwrap(), HAT);
    // And it runs when worn.
    wear(&mut a, item.id).await;
    hear(&mut a, "worn by owner 1").await;
    server.shutdown().await.unwrap();
    let stored = world.store().load_item_scripts().unwrap();
    assert!(stored.iter().any(|s| s.object == item.id && s.source == HAT));
}

/// The first script says so when worn, the second when worn and when touched.
const FIRST: &str = r#"function on_wear(who) say("first worn " .. who.name) end"#;
const SECOND: &str = r#"
function on_wear(who) say("second worn " .. who.name) end
function on_touch(who) say("second touched by " .. who.name) end
"#;

/// The reply to an item script request for member `member`.
async fn get_member_script(s: &mut Session, item: u64, member: u32) -> Result<String, v1::Error> {
    let seq = s.send(C::InventoryScriptGet(v1::InventoryScriptGet { member, item_id: item })).await;
    script_reply(s, seq).await
}

#[tokio::test]
async fn an_item_of_two_scripted_objects_keeps_and_runs_both_scripts() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut a = join(&server, "wearer").await;
    let mut b = join(&server, "friend").await;
    let first = scripted_box(&mut a, FIRST).await;
    let second = scripted_box(&mut a, SECOND).await;
    a.send(C::ObjectLink(v1::ObjectLink { object_ids: vec![first, second] })).await;
    a.recv_where("linked", |m| match &m.body {
        Some(S::ObjectUpdated(u)) => u.object.as_ref().is_some_and(|o| o.id == second),
        _ => false,
    })
    .await;

    let item = take(&mut a, first).await;
    assert_eq!(item.scripted_members.len(), 2, "each scripted member keeps its script");
    let mut sources = vec![
        get_member_script(&mut a, item.id, 0).await.unwrap(),
        get_member_script(&mut a, item.id, 1).await.unwrap(),
    ];
    // Each member answers with its own script.
    assert_eq!(get_member_script(&mut a, item.id, 0).await.unwrap(), FIRST);
    assert_eq!(get_member_script(&mut a, item.id, 1).await.unwrap(), SECOND);
    sources.sort();
    let mut expected = vec![FIRST.to_owned(), SECOND.to_owned()];
    expected.sort();
    assert_eq!(sources, expected, "every member's script is there");

    wear(&mut a, item.id).await;
    hear(&mut a, "first worn wearer").await;
    hear(&mut a, "second worn wearer").await;

    // Only the second script handles touch: the touch names its member.
    let seq = b.send(C::ObjectTouch(v1::ObjectTouch { member: 1, object_id: item.id })).await;
    b.recv_where("Ack", |m| m.reply_to == seq && matches!(m.body, Some(S::Ack(_)))).await;
    hear(&mut a, "second touched by friend").await;

    // Both scripts, and the key of the second, come back after a restart.
    let token = a.welcome.session_token.clone();
    server.shutdown().await.unwrap();
    let server = world.start().await;
    let mut a = join_with(&server, tv_proto::Encoding::Json, with_token("wearer", &token)).await;
    let mut sources = vec![
        get_member_script(&mut a, item.id, 0).await.unwrap(),
        get_member_script(&mut a, item.id, 1).await.unwrap(),
    ];
    sources.sort();
    assert_eq!(sources, expected, "both scripts survive a restart");
    wear(&mut a, item.id).await;
    hear(&mut a, "first worn wearer").await;
    hear(&mut a, "second worn wearer").await;
    server.shutdown().await.unwrap();
}
