//! Inventory commands that the write-behind flush stores (SPEC FOLLOWUP FINDINGS K9): unscripted take, place
//! and give, delete, rename, set flags, wear and take off with a worn script, and fit. Each runs against a
//! real SQLite trigger in the scratch database that rejects its write. The live world goes ahead and says so;
//! the flushes fail and leave the database as it was; once the trigger is dropped the next flush stores the
//! change; and after a restart the world is what the live world reported, with no object, item, script or
//! value lost or duplicated. A shutdown while the trigger is still there, or goes away during the final save,
//! and one with the store hung, are covered too (V1a).
//!
//! Scripted take, place and give are stored in one transaction instead; `transitions.rs` covers them.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, AttachPoint, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_server::hub::{HubTiming, ShutdownLoss};
use tv_store::{ScriptRecord, StoredValue};
use tv_world::{ClientKind, InventoryItem, Object, Role};

/// The write-behind interval in these tests.
const FLUSH: Duration = Duration::from_millis(100);

/// The bound on the final save at shutdown in these tests (V1a).
const FINAL_SAVE: Duration = Duration::from_millis(1500);

fn tuning() -> Tuning {
    let hub = HubTiming { flush: FLUSH, final_save: FINAL_SAVE, ..HubTiming::default() };
    Tuning { hub, ..Tuning::default() }
}

/// A hat that counts its wearings and take-offs in `store` and says so.
const HAT: &str = r#"
local n = store.get("worn") or 0
function on_wear(who) n = n + 1 store.set("worn", n) say("worn " .. n) end
function on_take_off(who) store.set("off", n) say("off " .. n) end
"#;

// The faults. Each is a trigger that rejects one kind of write; `NO_FAULT` drops them all.
const ITEM_INSERT: &str = "CREATE TRIGGER fault_item_insert BEFORE INSERT ON inventory_items \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const ITEM_UPDATE: &str = "CREATE TRIGGER fault_item_update BEFORE UPDATE ON inventory_items \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const ITEM_DELETE: &str = "CREATE TRIGGER fault_item_delete BEFORE DELETE ON inventory_items \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const OBJECT_INSERT: &str = "CREATE TRIGGER fault_object_insert BEFORE INSERT ON objects \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const DATA_INSERT: &str = "CREATE TRIGGER fault_data_insert BEFORE INSERT ON script_data \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const SCRIPT_INSERT: &str = "CREATE TRIGGER fault_script_insert BEFORE INSERT ON scripts \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const NO_FAULT: &str = "DROP TRIGGER IF EXISTS fault_item_insert; \
     DROP TRIGGER IF EXISTS fault_item_update; DROP TRIGGER IF EXISTS fault_item_delete; \
     DROP TRIGGER IF EXISTS fault_object_insert; DROP TRIGGER IF EXISTS fault_data_insert; \
     DROP TRIGGER IF EXISTS fault_script_insert;";

fn inject(world: &TestWorld, sql: &str) {
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch(sql).unwrap();
}

/// What the database holds.
#[derive(Debug)]
struct Stored {
    objects: Vec<Object>,
    items: Vec<InventoryItem>,
    scripts: Vec<ScriptRecord>,
    item_scripts: Vec<ScriptRecord>,
}

impl Stored {
    fn read(world: &TestWorld) -> Stored {
        let store = world.store();
        let loaded = store.load_world().unwrap();
        Stored {
            objects: loaded.objects,
            items: loaded.inventories,
            scripts: store.load_scripts().unwrap(),
            item_scripts: store.load_item_scripts().unwrap(),
        }
    }

    fn text(&self) -> String {
        format!("{self:?}")
    }

    fn item(&self, id: u64) -> &InventoryItem {
        self.items.iter().find(|i| i.id == id).unwrap_or_else(|| panic!("no item {id}: {self:?}"))
    }

    fn values_of(&self, key: u64) -> Vec<(String, StoredValue)> {
        let record = self.item_scripts.iter().find(|r| r.object == key);
        record.unwrap_or_else(|| panic!("no script {key}: {self:?}")).data.clone()
    }
}

/// The trigger rejects every flush: over several intervals the database stays as it was.
async fn held_back(world: &TestWorld, before: &str) {
    for _ in 0..4 {
        tokio::time::sleep(FLUSH).await;
        assert_eq!(Stored::read(world).text(), before, "a write got past the fault");
    }
}

/// Waits until the database holds what `what` describes, as a retried flush stores it.
async fn settled(world: &TestWorld, what: &str, done: impl Fn(&Stored) -> bool) -> Stored {
    let deadline = tokio::time::Instant::now() + WAIT;
    loop {
        let stored = Stored::read(world);
        if done(&stored) {
            return stored;
        }
        assert!(
            tokio::time::Instant::now() < deadline,
            "{what} never reached the database: {stored:?}"
        );
        tokio::time::sleep(Duration::from_millis(20)).await;
    }
}

/// What the live world reports: the objects in it, and each user's inventory. Worn state is not stored
/// (SPEC 19.5), so it is left out.
#[derive(Debug, PartialEq)]
struct View {
    objects: Vec<v1::ObjectInfo>,
    maker: Vec<v1::InventoryItem>,
    holder: Vec<v1::InventoryItem>,
}

async fn inventory(s: &mut Session) -> Vec<v1::InventoryItem> {
    let seq = s.send(C::InventoryRequest(v1::InventoryRequest {})).await;
    let m = s.recv_where("InventoryList", |m| m.reply_to == seq).await;
    let Some(S::InventoryList(list)) = m.body else { panic!("{m:?}") };
    let mut items = list.items;
    for item in &mut items {
        item.worn_at = 0;
        item.touchable = false;
        item.touchable_members.clear();
    }
    items.sort_by_key(|i| i.id);
    items
}

fn hello_for(token: &str) -> v1::Hello {
    v1::Hello { object_origin: Some(true), ..with_token("", token) }
}

struct Fx {
    world: TestWorld,
    maker: String,
    holder: String,
    observer: String,
}

/// A running server with the maker and the holder joined.
struct Run {
    server: tv_server::ServerHandle,
    a: Session,
    h: Session,
}

impl Fx {
    fn new() -> Fx {
        let world = TestWorld::new();
        let (_, maker) = world.create_token("maker", ClientKind::Human, Role::Builder);
        let (_, holder) = world.create_token("holder", ClientKind::Human, Role::Builder);
        let (_, observer) = world.create_token("observer", ClientKind::Human, Role::Builder);
        Fx { world, maker, holder, observer }
    }

    async fn start(&self) -> Run {
        self.start_with(tuning()).await
    }

    async fn start_with(&self, tuning: Tuning) -> Run {
        let server = self.world.start_with(tuning).await;
        let a = join_with(&server, Encoding::Json, hello_for(&self.maker)).await;
        let h = join_with(&server, Encoding::Json, hello_for(&self.holder)).await;
        Run { server, a, h }
    }

    async fn view(&self, run: &mut Run) -> View {
        let o = join_with(&run.server, Encoding::Json, hello_for(&self.observer)).await;
        let mut objects = o.snapshot_objects();
        objects.sort_by_key(|o| o.id);
        o.client.close().await;
        View { objects, maker: inventory(&mut run.a).await, holder: inventory(&mut run.h).await }
    }
}

impl Run {
    /// A clean shutdown; the sessions stay open until the server has stopped, so no leave (which takes
    /// off what is worn) comes in on the way.
    async fn stop(self) {
        let Run { server, a, h } = self;
        server.shutdown().await.unwrap();
        drop((a, h));
    }

    /// A shutdown whose final save cannot store everything: what it reports lost, and how long it took.
    async fn stop_with_loss(self) -> (ShutdownLoss, Duration) {
        let Run { server, a, h } = self;
        let started = tokio::time::Instant::now();
        let failed = server.shutdown().await.expect_err("the final save cannot finish");
        let took = started.elapsed();
        drop((a, h));
        (failed.downcast::<ShutdownLoss>().expect("a ShutdownLoss"), took)
    }
}

/// The shutdown ends within the final save's bound, with some slack for a loaded machine.
fn within_bound(took: Duration) {
    assert!(took < FINAL_SAVE + Duration::from_millis(1500), "the shutdown took {took:?}");
}

fn updated_item(m: &v1::ServerMessage) -> Option<&v1::InventoryItem> {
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

/// Sends `body`, waits for its Ack and returns everything the sender heard with it. The world delivers a
/// command's events together, so they are all in by shortly after the Ack, whichever comes first.
async fn acked(s: &mut Session, body: C) -> Vec<v1::ServerMessage> {
    let seq = s.send(body).await;
    let mut heard = Vec::new();
    loop {
        let m = s.recv().await;
        if m.reply_to == seq {
            match &m.body {
                Some(S::Ack(_)) => break,
                Some(S::Error(e)) => panic!("refused: {e:?}"),
                _ => {}
            }
        }
        heard.push(m);
    }
    heard.extend(s.collect(Duration::from_millis(150)).await);
    heard
}

async fn create_box(s: &mut Session, x: f32) -> u64 {
    let seq = s.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(x, 0.5, 0.0)) })).await;
    let m = s
        .recv_where("created", |m| m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_))))
        .await;
    let Some(S::ObjectCreated(c)) = m.body else { unreachable!() };
    c.object.unwrap().id
}

async fn take(s: &mut Session, object: u64) -> v1::InventoryItem {
    let heard = acked(s, C::InventoryTake(v1::InventoryTake { object_id: object })).await;
    heard.iter().find_map(updated_item).expect("InventoryUpdated").clone()
}

async fn set_flags(s: &mut Session, item: u64, copy: bool) {
    let flags = v1::InventorySetFlags { item_id: item, copy, transfer: true, modify: true };
    acked(s, C::InventorySetFlags(flags)).await;
}

async fn give(a: &mut Session, h: &mut Session, item: u64) -> v1::InventoryItem {
    let to = h.avatar_id();
    acked(a, C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: to })).await;
    updated_item(&h.recv_where("given", |m| updated_item(m).is_some()).await).unwrap().clone()
}

async fn wear(s: &mut Session, item: u64) {
    let point = AttachPoint::Head as i32;
    acked(s, C::InventoryWear(v1::InventoryWear { item_id: item, point })).await;
}

async fn hear(s: &mut Session, text: &str) {
    s.recv_where(text, |m| said(m) == Some(text)).await;
}

/// Restarts on the same database (after the shutdown flush) and checks that the database is what it was
/// before the shutdown and that the world is what the live world reported. Returns what is stored.
async fn restart_matches(fx: &Fx, run: Run, reported: View, before_shutdown: &Stored) -> Stored {
    run.stop().await;
    let stored = Stored::read(&fx.world);
    assert_eq!(stored.text(), before_shutdown.text(), "the shutdown flush changed what was stored");
    let mut run = fx.start().await;
    assert_eq!(
        fx.view(&mut run).await,
        reported,
        "the restarted world differs from the reported one"
    );
    run.stop().await;
    stored
}

/// A box of the maker's in the world, saved.
async fn with_box(fx: &Fx) -> u64 {
    let mut run = fx.start().await;
    let id = create_box(&mut run.a, 1.0).await;
    run.stop().await;
    id
}

/// An unscripted item of the maker's, saved. With `copy` off when not `copy`.
async fn with_item(fx: &Fx, copy: bool) -> u64 {
    let mut run = fx.start().await;
    let id = create_box(&mut run.a, 1.0).await;
    let item = take(&mut run.a, id).await.id;
    if !copy {
        set_flags(&mut run.a, item, false).await;
    }
    run.stop().await;
    item
}

/// An item of the maker's carrying `HAT`, saved.
async fn with_hat(fx: &Fx) -> u64 {
    let mut run = fx.start().await;
    let id = create_box(&mut run.a, 1.0).await;
    let seq =
        run.a.send(C::ScriptSet(v1::ScriptSet { object_id: id, source: HAT.to_owned() })).await;
    run.a
        .recv_where("script", |m| m.reply_to == seq && matches!(m.body, Some(S::ScriptInfo(_))))
        .await;
    let item = take(&mut run.a, id).await.id;
    run.stop().await;
    item
}

#[tokio::test]
async fn an_unscripted_take_that_fails_to_store_is_retried_and_kept_whole() {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let before = Stored::read(&fx.world);
    assert_eq!((before.objects.len(), before.items.len()), (1, 0));
    inject(&fx.world, ITEM_INSERT);
    let mut run = fx.start().await;
    let item = take(&mut run.a, object).await;
    run.h.recv_where("deleted", |m| matches!(m.body, Some(S::ObjectDeleted(_)))).await;
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the take", |s| s.items.len() == 1).await;
    assert!(stored.objects.is_empty(), "the object is gone with the same write: {stored:?}");
    assert!(stored.scripts.is_empty() && stored.item_scripts.is_empty());
    assert_eq!(stored.items[0].id, item.id);
    let view = fx.view(&mut run).await;
    assert!(view.objects.is_empty());
    assert_eq!(view.maker, vec![item]);
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn an_unscripted_place_of_a_copy_that_fails_to_store_is_retried() {
    let fx = Fx::new();
    let item = with_item(&fx, true).await;
    let before = Stored::read(&fx.world);
    assert_eq!((before.objects.len(), before.items.len()), (0, 1));
    inject(&fx.world, OBJECT_INSERT);
    let mut run = fx.start().await;
    let place = v1::InventoryPlace { item_id: item, position: Some(v(5.0, 0.5, 0.0)) };
    acked(&mut run.a, C::InventoryPlace(place)).await;
    run.h.recv_where("created", |m| matches!(m.body, Some(S::ObjectCreated(_)))).await;
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the place", |s| s.objects.len() == 1).await;
    assert_eq!(stored.items.len(), 1, "the copy stays: {stored:?}");
    let view = fx.view(&mut run).await;
    assert_eq!((view.objects.len(), view.maker.len()), (1, 1));
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn an_unscripted_place_of_a_one_of_a_kind_item_that_fails_to_store_neither_loses_nor_doubles_it()
 {
    let fx = Fx::new();
    let original = with_item(&fx, false).await;
    // The holder's copy binds the holder: not the creator, copy off.
    let mut run = fx.start().await;
    let item = give(&mut run.a, &mut run.h, original).await.id;
    acked(&mut run.a, C::InventoryDelete(v1::InventoryDelete { item_id: original })).await;
    run.stop().await;
    let before = Stored::read(&fx.world);
    assert_eq!(before.items.iter().map(|i| i.id).collect::<Vec<_>>(), vec![item]);
    assert!(before.objects.is_empty());

    inject(&fx.world, OBJECT_INSERT);
    let mut run = fx.start().await;
    let place = v1::InventoryPlace { item_id: item, position: Some(v(5.0, 0.5, 0.0)) };
    let heard = acked(&mut run.h, C::InventoryPlace(place)).await;
    assert!(heard.iter().any(|m| matches!(m.body, Some(S::InventoryRemoved(_)))), "{heard:?}");
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the place", |s| s.objects.len() == 1).await;
    assert!(stored.items.is_empty(), "the item moved into the world: {stored:?}");
    let view = fx.view(&mut run).await;
    assert_eq!((view.objects.len(), view.maker.len(), view.holder.len()), (1, 0, 0));
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn an_unscripted_give_of_a_copy_that_fails_to_store_is_retried() {
    let fx = Fx::new();
    let item = with_item(&fx, true).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_INSERT);
    let mut run = fx.start().await;
    let given = give(&mut run.a, &mut run.h, item).await;
    assert_ne!(given.id, item);
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the give", |s| s.items.len() == 2).await;
    let view = fx.view(&mut run).await;
    assert_eq!(view.holder, vec![given]);
    assert_eq!(view.maker.len(), 1);
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn an_unscripted_give_of_a_one_of_a_kind_item_that_fails_to_store_keeps_one_owner() {
    let fx = Fx::new();
    let original = with_item(&fx, false).await;
    // The holder's copy binds the holder; giving it back moves it.
    let mut run = fx.start().await;
    let item = give(&mut run.a, &mut run.h, original).await.id;
    acked(&mut run.a, C::InventoryDelete(v1::InventoryDelete { item_id: original })).await;
    run.stop().await;
    let before = Stored::read(&fx.world);
    let holder_id = before.item(item).owner.clone();

    inject(&fx.world, ITEM_UPDATE);
    let mut run = fx.start().await;
    let to = run.a.avatar_id();
    let heard =
        acked(&mut run.h, C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: to }))
            .await;
    assert!(heard.iter().any(|m| matches!(m.body, Some(S::InventoryRemoved(_)))), "{heard:?}");
    run.a.recv_where("given", |m| updated_item(m).is_some_and(|i| i.id == item)).await;
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the give", |s| s.item(item).owner != holder_id).await;
    assert_eq!(stored.items.len(), 1, "one item, moved: {stored:?}");
    let view = fx.view(&mut run).await;
    assert!(view.holder.is_empty());
    assert_eq!(view.maker.iter().map(|i| i.id).collect::<Vec<_>>(), vec![item]);
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn a_delete_of_a_scripted_item_that_fails_to_store_is_retried_with_its_script() {
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let before = Stored::read(&fx.world);
    assert_eq!((before.items.len(), before.item_scripts.len()), (1, 1));
    inject(&fx.world, ITEM_DELETE);
    let mut run = fx.start().await;
    let heard = acked(&mut run.a, C::InventoryDelete(v1::InventoryDelete { item_id: item })).await;
    assert!(heard.iter().any(|m| matches!(m.body, Some(S::InventoryRemoved(_)))), "{heard:?}");
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the delete", |s| s.items.is_empty()).await;
    assert!(stored.item_scripts.is_empty(), "the script goes with the item: {stored:?}");
    let view = fx.view(&mut run).await;
    assert!(view.maker.is_empty());
    restart_matches(&fx, run, view, &stored).await;
    // No script row is left behind under the item's id either.
    let db = rusqlite::Connection::open(fx.world.path().join("world.db")).unwrap();
    let rows: i64 = db
        .query_row(
            "SELECT (SELECT count(*) FROM scripts) + (SELECT count(*) FROM script_data)",
            [],
            |r| r.get(0),
        )
        .unwrap();
    assert_eq!(rows, 0);
}

#[tokio::test]
async fn a_rename_that_fails_to_store_is_retried() {
    let fx = Fx::new();
    let item = with_item(&fx, true).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_UPDATE);
    let mut run = fx.start().await;
    let rename = v1::InventoryRename { item_id: item, name: "renamed".into() };
    let heard = acked(&mut run.a, C::InventoryRename(rename)).await;
    assert_eq!(heard.iter().find_map(updated_item).unwrap().name, "renamed");
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the rename", |s| s.item(item).name == "renamed").await;
    assert_eq!(stored.items.len(), 1);
    let view = fx.view(&mut run).await;
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn a_flag_change_that_fails_to_store_is_retried() {
    let fx = Fx::new();
    let item = with_item(&fx, true).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_UPDATE);
    let mut run = fx.start().await;
    let flags =
        v1::InventorySetFlags { item_id: item, copy: false, transfer: false, modify: false };
    let heard = acked(&mut run.a, C::InventorySetFlags(flags)).await;
    let told = heard.iter().find_map(updated_item).unwrap();
    assert!(!told.copy && !told.transfer && !told.modify);
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the flags", |s| {
        let i = s.item(item);
        !i.copy && !i.transfer && !i.modify
    })
    .await;
    assert_eq!(stored.items.len(), 1);
    let view = fx.view(&mut run).await;
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn a_fit_that_fails_to_store_is_retried() {
    let fx = Fx::new();
    let item = with_item(&fx, true).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_UPDATE);
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    let fit = v1::InventoryFit {
        item_id: item,
        position: Some(v(0.25, 0.5, -0.125)),
        rotation: Some(v1::Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 }),
        scale: Some(v(2.0, 1.5, 0.5)),
    };
    let heard = acked(&mut run.a, C::InventoryFit(fit)).await;
    let told = heard.iter().find_map(updated_item).unwrap().clone();
    assert_eq!(told.fit_position, Some(v(0.25, 0.5, -0.125)));
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the fit", |s| s.item(item).fit_scale.x == 2.0).await;
    let i = stored.item(item);
    assert_eq!((i.fit_position.x, i.fit_position.y, i.fit_position.z), (0.25, 0.5, -0.125));
    assert_eq!((i.fit_scale.x, i.fit_scale.y, i.fit_scale.z), (2.0, 1.5, 0.5));
    assert_eq!(stored.items.len(), 1);
    let view = fx.view(&mut run).await;
    assert_eq!(view.maker[0].fit_scale, told.fit_scale);
    restart_matches(&fx, run, view, &stored).await;
}

#[tokio::test]
async fn a_worn_script_whose_values_fail_to_store_keeps_them_once_the_store_recovers() {
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let before = Stored::read(&fx.world);
    assert!(before.values_of(item).is_empty());
    inject(&fx.world, &format!("{ITEM_UPDATE} {DATA_INSERT}"));
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    // The script started and stored its first wearing.
    hear(&mut run.h, "worn 1").await;
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the worn script's value", |s| {
        s.values_of(item) == vec![("worn".to_owned(), StoredValue::Number(1.0))]
    })
    .await;
    assert_eq!((stored.items.len(), stored.item_scripts.len()), (1, 1));
    assert_eq!(stored.item_scripts[0].source, HAT);
    let view = fx.view(&mut run).await;
    restart_matches(&fx, run, view, &stored).await;
    // The script goes on from what it stored.
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 2").await;
    run.stop().await;
}

#[tokio::test]
async fn a_take_off_whose_script_values_fail_to_store_keeps_them_once_the_store_recovers() {
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 1").await;
    let worn = settled(&fx.world, "the wearing", |s| !s.values_of(item).is_empty()).await;
    inject(&fx.world, &format!("{ITEM_UPDATE} {DATA_INSERT}"));
    let before = Stored::read(&fx.world);
    assert_eq!(before.text(), worn.text());
    // A script says at most two lines a second.
    tokio::time::sleep(Duration::from_millis(1100)).await;
    acked(&mut run.a, C::InventoryTakeOff(v1::InventoryTakeOff { item_id: item })).await;
    hear(&mut run.h, "off 1").await;
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the take-off's value", |s| {
        s.values_of(item).iter().any(|(k, _)| k == "off")
    })
    .await;
    assert_eq!(
        stored.values_of(item),
        vec![
            ("off".to_owned(), StoredValue::Number(1.0)),
            ("worn".to_owned(), StoredValue::Number(1.0))
        ]
    );
    assert_eq!((stored.items.len(), stored.item_scripts.len()), (1, 1));
    let view = fx.view(&mut run).await;
    restart_matches(&fx, run, view, &stored).await;
}

/// The same retry covers a script's own write: a `ScriptSet` whose row the store rejects is saved again
/// from memory once it recovers.
#[tokio::test]
async fn a_script_whose_source_fails_to_store_is_saved_once_the_store_recovers() {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, SCRIPT_INSERT);
    let mut run = fx.start().await;
    let set = v1::ScriptSet { object_id: object, source: HAT.to_owned() };
    let seq = run.a.send(C::ScriptSet(set)).await;
    let m = run.a.recv_where("ScriptInfo", |m| m.reply_to == seq).await;
    let Some(S::ScriptInfo(info)) = m.body else { panic!("{m:?}") };
    assert_eq!(info.source, HAT);
    held_back(&fx.world, &before.text()).await;

    inject(&fx.world, NO_FAULT);
    let stored = settled(&fx.world, "the script", |s| s.scripts.len() == 1).await;
    assert_eq!((stored.scripts[0].object, stored.scripts[0].source.as_str()), (object, HAT));
    let view = fx.view(&mut run).await;
    assert!(view.objects[0].scripted);
    restart_matches(&fx, run, view, &stored).await;
}

/// The final save is the last chance: it retries for `FINAL_SAVE` (V1a), and with the trigger still in place
/// it fails throughout. The shutdown ends within the bound and reports what is lost: the take's object
/// deleted, its item and the id counter. It is lost whole: the database stays at the last state that was
/// stored, with nothing half-written and nothing doubled (here: the box is back in the world and there is no
/// item, as before the take).
#[tokio::test]
async fn a_shutdown_with_the_fault_in_place_reports_the_loss_and_leaves_the_last_stored_state_whole()
 {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_INSERT);
    let mut run = fx.start().await;
    let item = take(&mut run.a, object).await;
    held_back(&fx.world, &before.text()).await;
    let (loss, took) = run.stop_with_loss().await;
    within_bound(took);
    assert_eq!(loss.deleted_objects, vec![object], "{loss}");
    assert_eq!(loss.items, vec![item.id], "{loss}");
    assert!(loss.objects.is_empty() && loss.deleted_items.is_empty(), "{loss}");
    assert_eq!(loss.next_entity_id, Some(item.id + 1), "{loss}");
    assert!(loss.scripts.is_empty(), "{loss}");
    assert!(loss.cause.contains("refused"), "{loss}");
    assert_eq!(Stored::read(&fx.world).text(), before.text());

    inject(&fx.world, NO_FAULT);
    let mut run = fx.start().await;
    let view = fx.view(&mut run).await;
    assert_eq!(view.objects.iter().map(|o| o.id).collect::<Vec<_>>(), vec![object]);
    assert!(view.maker.is_empty());
    run.stop().await;
}

/// The worn script's values, like the world's rows: a shutdown with the fault in place reports the script's
/// key lost and loses what it stored since the last write that got through, whole. The item and its script
/// stay as they were.
#[tokio::test]
async fn a_shutdown_with_the_fault_in_place_reports_and_keeps_the_worn_scripts_last_stored_values()
{
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let before = Stored::read(&fx.world);
    let key = before.item_scripts[0].object;
    inject(&fx.world, DATA_INSERT);
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 1").await;
    held_back(&fx.world, &before.text()).await;
    let (loss, took) = run.stop_with_loss().await;
    within_bound(took);
    assert_eq!(loss.scripts, vec![key], "{loss}");
    assert_eq!(Stored::read(&fx.world).text(), before.text());

    inject(&fx.world, NO_FAULT);
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 1").await;
    run.stop().await;
}

/// A fault that is still there when the shutdown begins and goes away while the final save retries: the
/// world's rows are stored and the shutdown succeeds (V1a). The trigger is dropped once the sessions are
/// closed (the final save starts right after) and a few attempts have failed.
#[tokio::test]
async fn a_fault_that_clears_during_the_final_save_loses_nothing() {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let before = Stored::read(&fx.world);
    inject(&fx.world, ITEM_INSERT);
    let mut run = fx.start().await;
    let item = take(&mut run.a, object).await;
    held_back(&fx.world, &before.text()).await;
    let view = fx.view(&mut run).await;
    let Run { server, mut a, h } = run;
    let stopping = tokio::spawn(server.shutdown());
    a.expect_closed().await;
    drop(h);
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert_eq!(Stored::read(&fx.world).text(), before.text());
    assert!(!stopping.is_finished(), "the final save gave up at once");
    inject(&fx.world, NO_FAULT);
    stopping.await.unwrap().expect("the final save stores everything");
    let stored = Stored::read(&fx.world);
    assert!(stored.objects.is_empty(), "the take is stored: {stored:?}");
    assert_eq!(stored.items.iter().map(|i| i.id).collect::<Vec<_>>(), vec![item.id]);
    let mut run = fx.start().await;
    assert_eq!(fx.view(&mut run).await, view, "the restarted world differs from the reported one");
    run.stop().await;
}

/// The same for a script's values: the worn hat's `worn` is stored by the final save once the fault goes.
#[tokio::test]
async fn a_script_write_fault_that_clears_during_the_final_save_loses_nothing() {
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let before = Stored::read(&fx.world);
    let key = before.item_scripts[0].object;
    inject(&fx.world, DATA_INSERT);
    let mut run = fx.start().await;
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 1").await;
    held_back(&fx.world, &before.text()).await;
    let Run { server, mut a, h } = run;
    let stopping = tokio::spawn(server.shutdown());
    a.expect_closed().await;
    drop(h);
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(!stopping.is_finished(), "the final save gave up at once");
    inject(&fx.world, NO_FAULT);
    stopping.await.unwrap().expect("the final save stores everything");
    let stored = Stored::read(&fx.world);
    assert_eq!(stored.values_of(key), vec![("worn".to_owned(), StoredValue::Number(1.0))]);
}

/// A hung store at shutdown: another connection holds the write lock for longer than the final save's bound
/// (the store's busy timeout is longer still), so the flush with the take neither stores nor fails. The
/// shutdown still ends within the bound and reports the take's rows, which are on the store thread and not
/// confirmed (V1a; L2 left this wait unbounded).
#[tokio::test]
async fn a_hung_store_at_shutdown_ends_within_the_bound_and_reports_the_loss() {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let mut run = fx.start().await;
    let lock = rusqlite::Connection::open(fx.world.path().join("world.db")).unwrap();
    lock.execute_batch("BEGIN IMMEDIATE").unwrap();
    let locked = tokio::time::Instant::now();
    let item = take(&mut run.a, object).await;
    // A flush has the take and waits for the lock.
    tokio::time::sleep(3 * FLUSH).await;
    let (loss, took) = run.stop_with_loss().await;
    assert!(locked.elapsed() < BUSY_TIMEOUT, "the store was not hung throughout");
    within_bound(took);
    assert!(loss.cause.contains("did not answer"), "{loss}");
    assert_eq!(loss.deleted_objects, vec![object], "{loss}");
    assert_eq!(loss.items, vec![item.id], "{loss}");
    lock.execute_batch("ROLLBACK").unwrap();
}

/// The same for a script's write: the values the worn hat stores are on the hung store thread at shutdown,
/// neither stored nor failed, and are reported by their key.
#[tokio::test]
async fn a_hung_store_at_shutdown_reports_the_script_writes_it_holds() {
    let fx = Fx::new();
    let item = with_hat(&fx).await;
    let key = Stored::read(&fx.world).item_scripts[0].object;
    let mut run = fx.start().await;
    let lock = rusqlite::Connection::open(fx.world.path().join("world.db")).unwrap();
    lock.execute_batch("BEGIN IMMEDIATE").unwrap();
    let locked = tokio::time::Instant::now();
    wear(&mut run.a, item).await;
    hear(&mut run.h, "worn 1").await;
    let (loss, took) = run.stop_with_loss().await;
    assert!(locked.elapsed() < BUSY_TIMEOUT, "the store was not hung throughout");
    within_bound(took);
    assert_eq!(loss.scripts, vec![key], "{loss}");
    lock.execute_batch("ROLLBACK").unwrap();
}

/// How long the store waits for a lock before a write fails (`tv-store`'s busy timeout).
const BUSY_TIMEOUT: Duration = Duration::from_secs(5);

/// A flush that is still on the store thread when the server begins to shut down, and fails there, is
/// retried by the final flush. Here another connection holds the write lock: the flush waits for it until
/// the store's busy timeout ends it with an error, after the hub has started its final flush; the lock is
/// released while the final flush waits its turn, within the default bound of the final save.
#[tokio::test]
async fn a_flush_that_fails_during_the_shutdown_is_retried_by_the_final_flush() {
    let fx = Fx::new();
    let object = with_box(&fx).await;
    let hub = HubTiming { flush: FLUSH, ..HubTiming::default() };
    let mut run = fx.start_with(Tuning { hub, ..Tuning::default() }).await;
    let lock = rusqlite::Connection::open(fx.world.path().join("world.db")).unwrap();
    lock.execute_batch("BEGIN IMMEDIATE").unwrap();
    let locked = tokio::time::Instant::now();
    let item = take(&mut run.a, object).await;
    // A flush has the take and waits for the lock.
    tokio::time::sleep(3 * FLUSH).await;
    let Run { server, mut a, h } = run;
    let stopping = tokio::spawn(server.shutdown());
    // The sessions close just before the final flush.
    a.expect_closed().await;
    drop(h);
    // The waiting flush has failed by then; the final flush waits for the lock.
    tokio::time::sleep_until(locked + BUSY_TIMEOUT + Duration::from_millis(1500)).await;
    lock.execute_batch("COMMIT").unwrap();
    drop(lock);
    stopping.await.unwrap().unwrap();
    let stored = Stored::read(&fx.world);
    assert!(stored.objects.is_empty(), "the take is stored: {stored:?}");
    assert_eq!(stored.items.iter().map(|i| i.id).collect::<Vec<_>>(), vec![item.id]);
}
