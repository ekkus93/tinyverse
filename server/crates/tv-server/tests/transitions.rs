//! Inventory moves of scripted things are stored whole or not at all (review follow-up A2): a take, place
//! or give that moves a group of members with their own scripts and values commits all its rows, scripts and
//! values in one SQLite transaction before anyone hears of it. The faults are real SQLite triggers in the
//! scratch database.

mod common;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_store::{ScriptRecord, StoredValue};
use tv_world::{ClientKind, Role};

const FIRST: &str = "store.set(\"tag\", \"first-data\")\nfunction on_touch(who) end";
const SECOND: &str =
    "store.set(\"tag\", \"second-data\")\nstore.set(\"n\", 2)\nfunction on_touch(who) end";

#[derive(Clone, Copy, Debug, PartialEq)]
enum Op {
    Take,
    PlaceCopy,
    PlaceMove,
    GiveCopy,
    GiveMove,
}

struct Fixture {
    world: TestWorld,
    maker: String,
    holder: String,
    maker_id: tv_world::UserId,
    group: Vec<u64>,
    item: u64,
}

fn hello_for(token: &str) -> v1::Hello {
    v1::Hello { object_origin: Some(true), ..with_token("", token) }
}

fn is_ok(m: &v1::ServerMessage, seq: u32) -> bool {
    m.reply_to == seq && matches!(m.body, Some(S::Ack(_) | S::Error(_)))
}

async fn outcome(s: &mut Session, seq: u32) -> Result<(), v1::Error> {
    match s.recv_where("Ack or Error", |m| is_ok(m, seq)).await.body {
        Some(S::Ack(_)) => Ok(()),
        Some(S::Error(e)) => Err(e),
        _ => unreachable!(),
    }
}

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

/// Two linked, differently scripted boxes, and for the other ops the item taken from them (and, for
/// `PlaceMove`, given to the holder as a one-of-a-kind item). Ends with a clean shutdown, so the database
/// holds all of it.
async fn setup(op: Op) -> Fixture {
    let world = TestWorld::new();
    let (maker_id, maker) = world.create_token("maker", ClientKind::Human, Role::Builder);
    let (_, holder) = world.create_token("holder", ClientKind::Human, Role::Builder);
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Json, hello_for(&maker)).await;
    let mut h = join_with(&server, Encoding::Json, hello_for(&holder)).await;
    let mut group = Vec::new();
    for (i, source) in [FIRST, SECOND].into_iter().enumerate() {
        let seq = a
            .send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(i as f32, 0.5, 0.0)) }))
            .await;
        let m = a.recv_where("created", |m| m.reply_to == seq && created(m).is_some()).await;
        let id = created(&m).unwrap().id;
        let seq =
            a.send(C::ScriptSet(v1::ScriptSet { object_id: id, source: source.into() })).await;
        a.recv_where("script", |m| m.reply_to == seq && matches!(m.body, Some(S::ScriptInfo(_))))
            .await;
        // The normal budget for script submissions.
        tokio::time::sleep(std::time::Duration::from_secs(2)).await;
        group.push(id);
    }
    let seq = a.send(C::ObjectLink(v1::ObjectLink { object_ids: group.clone() })).await;
    for _ in 0..2 {
        a.recv_where("linked", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectUpdated(_)))
        })
        .await;
    }
    let mut item = 0;
    if op != Op::Take {
        let seq = a.send(C::InventoryTake(v1::InventoryTake { object_id: group[0] })).await;
        let m = a.recv_where("item", |m| m.reply_to == seq && updated_item(m).is_some()).await;
        item = updated_item(&m).unwrap().id;
    }
    let original = item;
    if op == Op::PlaceMove || op == Op::GiveMove {
        let seq = a
            .send(C::InventorySetFlags(v1::InventorySetFlags {
                item_id: item,
                copy: false,
                transfer: true,
                modify: true,
            }))
            .await;
        a.recv_where("flags", |m| m.reply_to == seq && updated_item(m).is_some()).await;
    }
    if op == Op::PlaceMove || op == Op::GiveMove {
        // The holder gets a copy that binds them (not the creator, no copy right); the maker drops the original.
        let seq = a
            .send(C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: h.avatar_id() }))
            .await;
        outcome(&mut a, seq).await.unwrap();
        item =
            updated_item(&h.recv_where("given", |m| updated_item(m).is_some()).await).unwrap().id;
        let seq = a.send(C::InventoryDelete(v1::InventoryDelete { item_id: original })).await;
        outcome(&mut a, seq).await.unwrap();
    }
    drop((a, h));
    server.shutdown().await.unwrap();
    let fixture = Fixture { world, maker, holder, maker_id, group, item };
    // Both members of the source have their own script and values saved.
    let sources = if op == Op::Take {
        fixture.world.store().load_scripts().unwrap()
    } else {
        fixture.world.store().load_item_scripts().unwrap()
    };
    assert_members(&sources, 1);
    fixture
}

/// `copies` of each member's script, each with that member's own values.
fn assert_members(records: &[ScriptRecord], copies: usize) {
    assert_eq!(records.len(), 2 * copies, "{records:?}");
    for record in records {
        let tag = record.data.iter().find(|(k, _)| k == "tag").map(|(_, v)| v.clone());
        if record.source == FIRST {
            assert_eq!(record.data, vec![("tag".into(), StoredValue::Text("first-data".into()))]);
        } else {
            assert_eq!(record.source, SECOND, "{record:?}");
            assert_eq!(tag, Some(StoredValue::Text("second-data".into())));
            assert_eq!(
                record.data,
                vec![
                    ("n".into(), StoredValue::Number(2.0)),
                    ("tag".into(), StoredValue::Text("second-data".into()))
                ]
            );
        }
    }
    assert_eq!(records.iter().filter(|r| r.source == FIRST).count(), copies);
}

/// What the database holds, as text, to compare before and after.
fn snapshot(world: &TestWorld) -> String {
    let store = world.store();
    let loaded = store.load_world().unwrap();
    format!(
        "{:?}\n{:?}\n{:?}\n{:?}",
        loaded.objects,
        loaded.inventories,
        store.load_scripts().unwrap(),
        store.load_item_scripts().unwrap()
    )
}

fn inject(world: &TestWorld, sql: &str) {
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch(sql).unwrap();
}

/// Rejects the destination script of the second member.
const SCRIPT_FAULT: &str = "CREATE TRIGGER fault_script BEFORE INSERT ON scripts \
     WHEN NEW.source LIKE '%second-data%' BEGIN SELECT RAISE(ABORT, 'injected'); END;";
/// Rejects the destination value of the second member.
const DATA_FAULT: &str = "CREATE TRIGGER fault_data BEFORE INSERT ON script_data \
     WHEN NEW.key = 'n' BEGIN SELECT RAISE(ABORT, 'injected'); END;";
/// Rejects any write of an inventory item.
const ITEM_FAULT: &str = "CREATE TRIGGER fault_item BEFORE INSERT ON inventory_items \
     BEGIN SELECT RAISE(ABORT, 'injected'); END; \
     CREATE TRIGGER fault_item_owner BEFORE UPDATE ON inventory_items \
     BEGIN SELECT RAISE(ABORT, 'injected'); END;";
const NO_FAULT: &str = "DROP TRIGGER IF EXISTS fault_script; DROP TRIGGER IF EXISTS fault_data; \
     DROP TRIGGER IF EXISTS fault_item; DROP TRIGGER IF EXISTS fault_item_owner;";

/// Runs `op` as the right user, with the other one watching. Returns the outcome and what the watcher
/// heard of it.
async fn run(fx: &Fixture, op: Op) -> (Result<(), v1::Error>, Vec<v1::ServerMessage>) {
    let server = fx.world.start().await;
    let mut a = join_with(&server, Encoding::Json, hello_for(&fx.maker)).await;
    let mut h = join_with(&server, Encoding::Json, hello_for(&fx.holder)).await;
    let (actor, watcher) = if matches!(op, Op::PlaceMove | Op::GiveMove) {
        (&mut h, &mut a)
    } else {
        (&mut a, &mut h)
    };
    let seq = match op {
        Op::Take => {
            actor.send(C::InventoryTake(v1::InventoryTake { object_id: fx.group[0] })).await
        }
        Op::PlaceCopy | Op::PlaceMove => {
            actor
                .send(C::InventoryPlace(v1::InventoryPlace {
                    item_id: fx.item,
                    position: Some(v(10.0, 0.0, 0.0)),
                }))
                .await
        }
        Op::GiveCopy | Op::GiveMove => {
            let to = watcher.avatar_id();
            actor
                .send(C::InventoryGive(v1::InventoryGive { item_id: fx.item, avatar_id: to }))
                .await
        }
    };
    let result = outcome(actor, seq).await;
    let mut heard = watcher.collect(std::time::Duration::from_millis(500)).await;
    if result.is_err() {
        // The actor itself hears nothing but the error either.
        let own = actor.collect(std::time::Duration::from_millis(300)).await;
        heard.extend(own);
        // The world still answers.
        let seq = actor.send(C::InventoryRequest(v1::InventoryRequest {})).await;
        actor.recv_where("InventoryList", |m| m.reply_to == seq).await;
    }
    drop((a, h));
    server.shutdown().await.unwrap();
    (result, heard)
}

fn announces_a_change(m: &v1::ServerMessage) -> bool {
    matches!(
        m.body,
        Some(
            S::ObjectDeleted(_)
                | S::ObjectCreated(_)
                | S::InventoryUpdated(_)
                | S::InventoryRemoved(_)
        )
    )
}

async fn fails_then_retries(op: Op, fault: &str) {
    let fx = setup(op).await;
    let before = snapshot(&fx.world);
    inject(&fx.world, fault);
    let (result, heard) = run(&fx, op).await;
    let e = result.unwrap_err();
    assert_eq!(code(&e), ErrorCode::Internal, "{e:?}");
    assert!(e.message.contains("nothing was changed"), "{}", e.message);
    assert!(heard.iter().all(|m| !announces_a_change(m)), "{heard:?}");
    // Source and destination rows are as they were, including after the shutdown flush.
    assert_eq!(snapshot(&fx.world), before);

    inject(&fx.world, NO_FAULT);
    let (result, heard) = run(&fx, op).await;
    result.unwrap();
    assert!(heard.iter().any(announces_a_change), "the retry is announced: {heard:?}");
    let store = fx.world.store();
    let loaded = store.load_world().unwrap();
    match op {
        Op::Take => {
            assert!(loaded.objects.is_empty());
            assert_eq!(loaded.inventories.len(), 1);
            assert!(store.load_scripts().unwrap().is_empty());
            assert_members(&store.load_item_scripts().unwrap(), 1);
        }
        Op::PlaceCopy => {
            assert_eq!(loaded.objects.len(), 2);
            assert_eq!(loaded.inventories.len(), 1);
            assert_members(&store.load_scripts().unwrap(), 1);
            assert_members(&store.load_item_scripts().unwrap(), 1);
        }
        Op::PlaceMove => {
            assert_eq!(loaded.objects.len(), 2);
            assert!(loaded.inventories.is_empty());
            assert_members(&store.load_scripts().unwrap(), 1);
            assert!(store.load_item_scripts().unwrap().is_empty());
        }
        Op::GiveCopy => {
            assert_eq!(loaded.inventories.len(), 2);
            assert_members(&store.load_item_scripts().unwrap(), 2);
        }
        Op::GiveMove => {
            assert_eq!(loaded.inventories.len(), 1);
            assert_eq!(loaded.inventories[0].owner, fx.maker_id);
            assert_members(&store.load_item_scripts().unwrap(), 1);
        }
    }
}

#[tokio::test]
async fn a_failed_take_keeps_the_group_with_each_script_and_value_and_a_retry_moves_all() {
    fails_then_retries(Op::Take, SCRIPT_FAULT).await;
}

#[tokio::test]
async fn a_failed_value_write_of_a_later_member_keeps_the_group_taken_apart_never() {
    fails_then_retries(Op::Take, DATA_FAULT).await;
}

#[tokio::test]
async fn a_failed_place_of_a_copy_leaves_the_item_and_no_objects() {
    fails_then_retries(Op::PlaceCopy, SCRIPT_FAULT).await;
}

#[tokio::test]
async fn a_failed_place_of_a_one_of_a_kind_item_keeps_the_item_and_its_scripts() {
    fails_then_retries(Op::PlaceMove, SCRIPT_FAULT).await;
}

#[tokio::test]
async fn a_failed_give_of_a_copy_gives_nothing() {
    fails_then_retries(Op::GiveCopy, SCRIPT_FAULT).await;
}

#[tokio::test]
async fn a_failed_give_of_a_one_of_a_kind_item_keeps_it_with_the_giver() {
    fails_then_retries(Op::GiveMove, ITEM_FAULT).await;
}

#[tokio::test]
async fn a_take_that_failed_can_be_retried_at_once_in_the_same_run() {
    let fx = setup(Op::Take).await;
    inject(&fx.world, SCRIPT_FAULT);
    let server = fx.world.start().await;
    let mut a = join_with(&server, Encoding::Json, hello_for(&fx.maker)).await;
    let mut h = join_with(&server, Encoding::Json, hello_for(&fx.holder)).await;
    let take = C::InventoryTake(v1::InventoryTake { object_id: fx.group[0] });
    let seq = a.send(take.clone()).await;
    assert_eq!(code(&outcome(&mut a, seq).await.unwrap_err()), ErrorCode::Internal);
    // The group is still in the world, its scripts still there for the owner to read.
    for (id, source) in fx.group.iter().zip([FIRST, SECOND]) {
        let seq = a.send(C::ScriptGet(v1::ScriptGet { object_id: *id })).await;
        let m = a.recv_where("script", |m| m.reply_to == seq).await;
        let Some(S::ScriptInfo(info)) = m.body else { panic!("{m:?}") };
        assert_eq!(info.source, source);
    }
    inject(&fx.world, NO_FAULT);
    let seq = a.send(take).await;
    outcome(&mut a, seq).await.unwrap();
    let m = a.recv_where("item", |m| updated_item(m).is_some()).await;
    assert_eq!(updated_item(&m).unwrap().scripted_members.len(), 2);
    h.recv_where("deleted", |m| matches!(m.body, Some(S::ObjectDeleted(_)))).await;
    drop((a, h));
    server.shutdown().await.unwrap();
    let store = fx.world.store();
    assert!(store.load_world().unwrap().objects.is_empty());
    assert_members(&store.load_item_scripts().unwrap(), 1);
    assert!(store.load_scripts().unwrap().is_empty());
}
