//! The hub never waits forever for the store (SPEC FOLLOWUP FINDINGS K2). A hung store job is a second SQLite
//! connection holding the write lock in the scratch world: the store thread blocks on it (for up to its 5 s
//! busy timeout), so the job neither answers nor fails. The watchdog, shortened here to [`STORE_WAIT`], ends
//! each wait: the requester gets INTERNAL and the hub goes on. When the lock is released the job runs late:
//! a late commit is undone on disk from memory, never published or committed; a late failure (a trigger the
//! lock holder adds before releasing) needs nothing. The panics are in `src/hub/store_wait_tests.rs`.

mod common;

use std::time::{Duration, Instant};

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_server::hub::HubTiming;
use tv_store::StoredValue;
use tv_world::{Object, ObjectSpec, UserId, Vec3};

/// The watchdog in these tests.
const STORE_WAIT: Duration = Duration::from_millis(600);

fn tuning() -> Tuning {
    Tuning {
        hub: HubTiming { store_wait: STORE_WAIT, ..HubTiming::default() },
        ..Tuning::default()
    }
}

fn owner_id(world: &TestWorld) -> UserId {
    world.store().users().unwrap().into_iter().find(|u| u.name == "owner").unwrap().id
}

fn png(width: u32, height: u32) -> Vec<u8> {
    let mut v = b"\x89PNG\r\n\x1a\n".to_vec();
    v.extend_from_slice(&13u32.to_be_bytes());
    v.extend_from_slice(b"IHDR");
    v.extend_from_slice(&width.to_be_bytes());
    v.extend_from_slice(&height.to_be_bytes());
    v.extend_from_slice(&[8, 2, 0, 0, 0]);
    v
}

/// A linked pair of scripted boxes with stored values, saved before the server starts, so taking it is a
/// transition.
fn scripted_pair(world: &TestWorld) -> u64 {
    scripted(world, 2)[0]
}

/// `count` scripted boxes with stored values (linked if more than one), saved before the server starts.
fn scripted(world: &TestWorld, count: u64) -> Vec<u64> {
    let owner = owner_id(world);
    let next = world.store().load_world().unwrap().next_entity_id;
    let group: Vec<u64> = (next..next + count).collect();
    let objects: Vec<Object> = group
        .iter()
        .map(|&id| {
            let spec = ObjectSpec {
                name: format!("scripted {id}"),
                position: Vec3::new(id as f32, 0.5, 0.0),
                link_group: if count > 1 { next } else { 0 },
                ..Default::default()
            };
            Object::new(id, owner.clone(), spec)
        })
        .collect();
    let mut store = world.store();
    store.save_objects(&objects, &[], next + count).unwrap();
    for &id in &group {
        store
            .save_script(id, &format!("store.set(\"tag\", {id})\nfunction on_touch(who) end"))
            .unwrap();
        store.save_script_data(id, &[("tag".into(), StoredValue::Number(id as f64))]).unwrap();
    }
    group
}

/// What the database holds of objects, items and scripts, as text.
fn on_disk(world: &TestWorld) -> String {
    let store = world.store();
    let loaded = store.load_world().unwrap();
    format!(
        "objects {:?}\nitems {:?}\nscripts {:?}\nitem scripts {:?}",
        loaded.objects,
        loaded.inventories,
        store.load_scripts().unwrap(),
        store.load_item_scripts().unwrap()
    )
}

/// The answer to `seq`: `Ok` for an `Ack` or an `InventoryUpdated`, or the error.
async fn outcome(s: &mut Session, seq: u32) -> Result<(), v1::Error> {
    let m = s
        .recv_where("the answer", |m| {
            m.reply_to == seq
                && matches!(m.body, Some(S::Ack(_) | S::Error(_) | S::InventoryUpdated(_)))
        })
        .await;
    match m.body {
        Some(S::Error(e)) => Err(e),
        _ => Ok(()),
    }
}

/// Waits for the watchdog's refusal of `seq`, and checks it came from the watchdog: not before
/// [`STORE_WAIT`] and well before SQLite's own 5 s busy timeout.
async fn timed_out(s: &mut Session, seq: u32, sent: Instant) -> v1::Error {
    let e = outcome(s, seq).await.expect_err("the watchdog refuses it");
    let waited = sent.elapsed();
    assert!(waited >= STORE_WAIT && waited < Duration::from_secs(4), "answered after {waited:?}");
    assert_eq!(code(&e), ErrorCode::Internal, "{e:?}");
    assert!(e.message.contains("took too long"), "{}", e.message);
    e
}

/// The world still answers while the store is blocked.
async fn world_answers(s: &mut Session) -> Vec<v1::InventoryItem> {
    let seq = s.send(C::InventoryRequest(v1::InventoryRequest {})).await;
    let m = s.recv_where("InventoryList", |m| m.reply_to == seq).await;
    let Some(S::InventoryList(list)) = m.body else { panic!("{m:?}") };
    list.items
}

/// What the late job does once the lock is released.
#[derive(Clone, Copy, Debug, PartialEq)]
enum Late {
    Commits,
    Fails,
}

async fn a_hung_take(late: Late) {
    let world = TestWorld::new();
    let pair = scripted_pair(&world);
    let before = on_disk(&world);
    let server = world.start_with(tuning()).await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let mut w = join(&server, "watcher").await;

    // Hang the store: the take's transaction waits for the lock.
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("BEGIN IMMEDIATE").unwrap();
    if late == Late::Fails {
        // Added in the lock's transaction, so it is there when the job runs.
        db.execute_batch(
            "CREATE TRIGGER fault_item BEFORE INSERT ON inventory_items \
             BEGIN SELECT RAISE(ABORT, 'injected'); END;",
        )
        .unwrap();
    }
    let sent = Instant::now();
    let take = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    let e = timed_out(&mut a, take, sent).await;
    assert!(e.message.contains("nothing was changed"), "{}", e.message);
    // The world goes on, unchanged, with the store still blocked.
    assert!(world_answers(&mut a).await.is_empty());
    let heard = w.collect(Duration::from_millis(200)).await;
    assert!(
        !heard.iter().any(|m| matches!(m.body, Some(S::ObjectDeleted(_)))),
        "the take was announced: {heard:?}"
    );

    // Let the job run late, then stop: the shutdown waits for the store and settles late answers.
    db.execute_batch("COMMIT").unwrap();
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(world_answers(&mut a).await.is_empty(), "a late result was committed");
    let newcomer = join(&server, "newcomer").await;
    assert_eq!(newcomer.snapshot_objects().len(), 2, "the pair is still in the world");
    drop((a, w, newcomer));
    server.shutdown().await.unwrap();
    db.execute_batch("DROP TRIGGER IF EXISTS fault_item").unwrap();
    drop(db);
    // The disk matches memory again: the pair with its scripts and values, no item.
    assert_eq!(on_disk(&world), before);

    // The next run takes the pair as usual.
    let server = world.start_with(tuning()).await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let take = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    outcome(&mut a, take).await.unwrap();
    drop(a);
    server.shutdown().await.unwrap();
    let store = world.store();
    let loaded = store.load_world().unwrap();
    assert!(loaded.objects.is_empty());
    assert_eq!(loaded.inventories.len(), 1);
    assert!(store.load_scripts().unwrap().is_empty());
    assert_eq!(store.load_item_scripts().unwrap().len(), 2);
}

#[tokio::test]
async fn a_hung_take_is_refused_and_its_late_commit_is_undone_on_disk() {
    a_hung_take(Late::Commits).await;
}

#[tokio::test]
async fn a_hung_take_is_refused_and_its_late_failure_changes_nothing() {
    a_hung_take(Late::Fails).await;
}

/// The late commit of a take arrives while a second take of the same pair is pending. It must not be taken
/// for the second take's answer, and its repair must wait until the second take is committed, or it would
/// save the pair's scripts again after the second take had removed them.
#[tokio::test]
async fn a_late_commit_during_a_newer_take_is_repaired_after_it() {
    let world = TestWorld::new();
    let pair = scripted_pair(&world);
    let server = world.start_with(tuning()).await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;

    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("BEGIN IMMEDIATE").unwrap();
    let sent = Instant::now();
    let first = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    timed_out(&mut a, first, sent).await;
    // The same take again: its transaction queues behind the first one.
    let second = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    tokio::time::sleep(Duration::from_millis(100)).await;
    db.execute_batch("COMMIT").unwrap();
    drop(db);
    // Both commit now, the first late; the second is answered within its own wait.
    outcome(&mut a, second).await.expect("the second take is stored and committed");
    let items = world_answers(&mut a).await;
    assert_eq!(items.len(), 1, "{items:?}");
    let item = items[0].id;
    drop(a);
    server.shutdown().await.unwrap();

    // The disk holds the second take only: one item with both scripts, no pair, no stray script.
    let store = world.store();
    let loaded = store.load_world().unwrap();
    assert!(loaded.objects.is_empty(), "{:?}", loaded.objects);
    assert_eq!(loaded.inventories.iter().map(|i| i.id).collect::<Vec<_>>(), [item]);
    assert!(store.load_scripts().unwrap().is_empty(), "{:?}", store.load_scripts().unwrap());
    assert_eq!(store.load_item_scripts().unwrap().len(), 2);
}

/// The late commit of a take of the pair arrives while a take of another scripted box is pending. Each
/// answer is matched to its own move by its job id: the box's take is committed on its own answer, not on
/// the pair's, and the pair's late commit is repaired after it (the pair back on disk, the box's item and
/// its script kept, though both moves used the same new ids).
#[tokio::test]
async fn a_late_commit_is_not_taken_for_the_answer_of_a_newer_take() {
    let world = TestWorld::new();
    let pair = scripted_pair(&world);
    let other = scripted(&world, 1)[0];
    let server = world.start_with(tuning()).await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;

    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("BEGIN IMMEDIATE").unwrap();
    let sent = Instant::now();
    let first = a.send(C::InventoryTake(v1::InventoryTake { object_id: pair })).await;
    timed_out(&mut a, first, sent).await;
    let second = a.send(C::InventoryTake(v1::InventoryTake { object_id: other })).await;
    tokio::time::sleep(Duration::from_millis(100)).await;
    db.execute_batch("COMMIT").unwrap();
    drop(db);
    outcome(&mut a, second).await.expect("the box's take is stored and committed");
    let items = world_answers(&mut a).await;
    assert_eq!(items.len(), 1, "{items:?}");
    let item = items[0].id;
    let newcomer = join(&server, "newcomer").await;
    let mut present: Vec<u64> = newcomer.snapshot_objects().iter().map(|o| o.id).collect();
    present.sort_unstable();
    assert_eq!(present, [pair, pair + 1], "the pair is in the world, the box is not");
    drop((a, newcomer));
    server.shutdown().await.unwrap();

    // The disk matches memory: the pair with its scripts and values, the box's item with its script.
    let store = world.store();
    let loaded = store.load_world().unwrap();
    assert_eq!(loaded.objects.iter().map(|o| o.id).collect::<Vec<_>>(), [pair, pair + 1]);
    assert_eq!(loaded.inventories.iter().map(|i| i.id).collect::<Vec<_>>(), [item]);
    assert_eq!(loaded.inventories[0].objects.len(), 1, "the box's item: {:?}", loaded.inventories);
    let scripts = store.load_scripts().unwrap();
    assert_eq!(scripts.iter().map(|s| s.object).collect::<Vec<_>>(), [pair, pair + 1]);
    for script in &scripts {
        let tag = StoredValue::Number(script.object as f64);
        assert_eq!(script.data, vec![("tag".to_owned(), tag)]);
    }
    let item_scripts = store.load_item_scripts().unwrap();
    assert_eq!(item_scripts.len(), 1, "{item_scripts:?}");
    assert!(item_scripts[0].source.contains(&format!("store.set(\"tag\", {other})")));
}

/// Uploads queued behind a hung one each get the watchdog's error in turn, and the queue moves on. When the
/// store runs them late, none is published: a replacement that committed late is put back to the asset the
/// server holds, a new asset that committed late is removed, and one that failed late leaves nothing. The
/// upload after them is stored as usual.
#[tokio::test]
async fn hung_uploads_are_refused_in_turn_and_late_commits_are_undone_on_disk() {
    let world = TestWorld::new();
    let server = world.start_with(tuning()).await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let old = png(4, 4);
    let new = png(8, 8);
    let put = |name: &str, data: &Vec<u8>| {
        C::AssetPut(v1::AssetPut { name: name.into(), data: data.clone() })
    };
    let seq = a.send(put("brick", &old)).await;
    outcome(&mut a, seq).await.unwrap();

    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch(
        "BEGIN IMMEDIATE; CREATE TRIGGER fault_asset BEFORE INSERT ON assets \
         WHEN NEW.name = 'broken' BEGIN SELECT RAISE(ABORT, 'injected'); END;",
    )
    .unwrap();
    let sent = Instant::now();
    let replace = a.send(put("brick", &new)).await;
    let fresh = a.send(put("fresh", &new)).await;
    let broken = a.send(put("broken", &new)).await;
    let tile = a.send(put("tile", &new)).await;
    for (seq, name) in [(replace, "brick"), (fresh, "fresh"), (broken, "broken")] {
        let e = timed_out(&mut a, seq, sent).await;
        assert!(e.message.contains(&format!("asset {name}")), "{}", e.message);
    }
    // Each waited its own turn.
    assert!(sent.elapsed() >= 3 * STORE_WAIT, "{:?}", sent.elapsed());
    assert!(world_answers(&mut a).await.is_empty(), "the world goes on");
    db.execute_batch("COMMIT").unwrap();
    // The three late jobs run, then the last upload's, within its own wait.
    outcome(&mut a, tile).await.expect("the upload after them is stored");

    // Nothing late was published.
    for (name, expected) in
        [("brick", Some(&old)), ("fresh", None), ("broken", None), ("tile", Some(&new))]
    {
        let seq = a.send(C::AssetGet(v1::AssetGet { name: name.into() })).await;
        let m = a.recv_where("AssetData or Error", |m| m.reply_to == seq).await;
        match (m.body, expected) {
            (Some(S::AssetData(d)), Some(data)) => assert_eq!(&d.data, data, "{name}"),
            (Some(S::Error(e)), None) => assert_eq!(code(&e), ErrorCode::NotFound, "{name}"),
            (body, _) => panic!("{name}: {body:?}"),
        }
    }
    drop(a);
    server.shutdown().await.unwrap();
    db.execute_batch("DROP TRIGGER fault_asset").unwrap();
    drop(db);

    // The disk matches memory: the old brick, the tile, nothing else.
    let assets: Vec<(String, Vec<u8>)> =
        world.store().load_assets().unwrap().into_iter().map(|a| (a.name, a.data)).collect();
    assert_eq!(assets, vec![("brick".to_owned(), old), ("tile".to_owned(), new)]);
}
