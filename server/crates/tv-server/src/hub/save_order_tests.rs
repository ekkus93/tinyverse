//! A periodic save must not overwrite an acknowledged scripted inventory
//! move (R1 of `docs/SPEC_REVIEW_RELIABILITY.md`). The store thread is held
//! with a blocking job, so the move's transaction and anything submitted
//! after it queue up; the hub's handlers are driven directly, as the run
//! loop would. The disk is inspected through a second connection, right
//! after the queue drains and before any later flush could correct it.

use std::path::PathBuf;
use std::sync::mpsc as std_mpsc;

use tv_store::Store;
use tv_world::{Appearance, ClientKind, ObjectPatch, ObjectSpec, WorldConfig};

use super::*;
use crate::assets::Assets;

const SOURCE: &str = "store.set(\"tag\", \"kept\")\nfunction on_touch(who) end";

struct Rig {
    _dir: tempfile::TempDir,
    path: PathBuf,
    hub: Hub,
    store: StoreHandle,
    me: EntityId,
    maker: UserId,
    rx: mpsc::Receiver<Outbound>,
}

fn rig() -> Rig {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("world.db");
    let config = WorldConfig::default();
    let (store, _thread) = StoreHandle::spawn(Store::open(&path).unwrap());
    let mut world = World::new(config.clone(), Vec::new(), 1);
    let maker = UserId::from("maker");
    let request = JoinRequest {
        user_id: maker.clone(),
        name: "maker".into(),
        kind: ClientKind::Human,
        role: Role::Builder,
        appearance: Appearance::default(),
    };
    let me = world.join(request, 0).unwrap().0;
    let scripts = Scripts::new(&config, 0);
    let users = Arc::new(AtomicUsize::new(0));
    let mut hub = Hub::new(world, scripts, Assets::new(Vec::new()), 1, store.clone(), users);
    let (tx, rx) = mpsc::channel(256);
    hub.fanout.insert(me, tx, Encoding::Json);
    Rig { _dir: dir, path, hub, store, me, maker, rx }
}

/// Blocks the store thread until the returned sender fires or drops.
fn hold(store: &StoreHandle) -> std_mpsc::Sender<()> {
    let (tx, rx) = std_mpsc::channel::<()>();
    store.submit(move |_| {
        let _ = rx.recv();
    });
    tx
}

/// Everything the store thread has been given so far has run.
async fn drain(store: &StoreHandle) {
    store.call(|_| ()).await.unwrap();
}

/// What a fresh connection finds on disk.
struct Disk {
    objects: Vec<EntityId>,
    items: Vec<EntityId>,
    object_scripts: Vec<EntityId>,
    item_scripts: Vec<EntityId>,
    item_script_data: Vec<usize>,
}

fn disk(path: &std::path::Path) -> Disk {
    let store = Store::open(path).unwrap();
    let world = store.load_world().unwrap();
    let mut objects: Vec<_> = world.objects.iter().map(|o| o.id).collect();
    objects.sort_unstable();
    let mut items: Vec<_> = world.inventories.iter().map(|i| i.id).collect();
    items.sort_unstable();
    let mut object_scripts: Vec<_> =
        store.load_scripts().unwrap().iter().map(|s| s.object).collect();
    object_scripts.sort_unstable();
    let item_records = store.load_item_scripts().unwrap();
    let mut item_scripts: Vec<_> = item_records.iter().map(|s| s.object).collect();
    item_scripts.sort_unstable();
    Disk {
        objects,
        items,
        object_scripts,
        item_scripts,
        item_script_data: item_records.iter().map(|s| s.data.len()).collect(),
    }
}

/// A saved scripted box with stored data; returns its id. Replies are cleared.
async fn saved_scripted_box(r: &mut Rig) -> EntityId {
    r.hub.apply(r.me, 1, Command::ObjectCreate(ObjectSpec::default()));
    let id = r.hub.world.objects().first().expect("the box").id;
    r.hub.apply(r.me, 2, Command::ScriptSet { id, source: SOURCE.into() });
    r.hub.run_scripts(now_ms());
    assert!(!r.hub.scripts.record(id).unwrap().data.is_empty());
    r.hub.flush();
    drain(&r.store).await;
    while r.rx.try_recv().is_ok() {}
    id
}

/// Waits for the transition's answer and hands it to the hub.
async fn answer(hub: &mut Hub) -> Result<(), String> {
    let (job, result) = hub.transition_rx.recv().await.expect("the store's answer");
    hub.transition_stored(job, result.clone());
    result
}

fn acked(rx: &mut mpsc::Receiver<Outbound>, seq: u32) -> bool {
    let mut ok = false;
    while let Ok(item) = rx.try_recv() {
        let frames = match item {
            Outbound::Frame(f) => vec![f],
            Outbound::Frames(fs) => fs,
            Outbound::Close => continue,
        };
        for frame in frames {
            let m: v1::ServerMessage = tv_proto::decode(&frame).unwrap();
            ok |= m.reply_to == seq && matches!(m.body, Some(S::InventoryUpdated(_) | S::Ack(_)));
        }
    }
    ok
}

fn rename(hub: &mut Hub, me: EntityId, seq: u32, id: EntityId, name: &str) {
    let patch = ObjectPatch { name: Some(name.into()), ..Default::default() };
    hub.apply(me, seq, Command::ObjectUpdate { id, patch });
}

#[tokio::test]
async fn a_periodic_save_during_a_take_does_not_bring_the_source_back() {
    let mut r = rig();
    let id = saved_scripted_box(&mut r).await;
    // The source is dirty when the take starts.
    rename(&mut r.hub, r.me, 3, id, "dirty source");
    let release = hold(&r.store);
    r.hub.apply(r.me, 4, Command::InventoryTake { object_id: id });
    assert!(r.hub.transition.is_some());
    // The periodic save fires while the move waits for the store.
    r.hub.flush();
    release.send(()).unwrap();
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    assert!(acked(&mut r.rx, 4));
    // Inspect the disk before any later flush: only the item is there.
    drain(&r.store).await;
    let d = disk(&r.path);
    assert!(d.objects.is_empty(), "the source came back: {:?}", d.objects);
    assert!(d.object_scripts.is_empty(), "the source's script came back");
    assert_eq!(d.items.len(), 1);
    assert_eq!(d.item_scripts.len(), 1);
    assert_eq!(d.item_script_data, vec![1], "the item keeps its stored value");
}

#[tokio::test]
async fn failed_saves_during_a_take_are_kept_and_flushed_from_the_live_world() {
    let mut r = rig();
    let id = saved_scripted_box(&mut r).await;
    rename(&mut r.hub, r.me, 3, id, "dirty source");
    let release = hold(&r.store);
    r.hub.apply(r.me, 4, Command::InventoryTake { object_id: id });
    // A save queued before the move fails and comes back, as the run loop
    // would put it back into the dirty set.
    let batch = SaveBatch {
        upserts: vec![r.hub.world.object(id).unwrap().clone()],
        deletes: vec![],
        item_upserts: vec![],
        item_deletes: vec![],
        next_entity_id: 0,
    };
    r.hub.failed_tx.send(batch).unwrap();
    let back = r.hub.failed_rx.recv().await.unwrap();
    r.hub.dirty.restore(&back, 0);
    r.hub.flush();
    release.send(()).unwrap();
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    drain(&r.store).await;
    let d = disk(&r.path);
    assert!(d.objects.is_empty() && d.object_scripts.is_empty(), "{:?}", d.objects);
    assert_eq!(d.items.len(), 1);
}

/// The maker takes the scripted box, makes it a no-copy item and gives it to
/// a friend, who now holds a bound, no-copy scripted item (so placing or
/// giving it moves it). The item is dirty: nothing has been flushed since.
async fn friends_item(r: &mut Rig) -> (EntityId, EntityId) {
    let id = saved_scripted_box(r).await;
    r.hub.apply(r.me, 3, Command::InventoryTake { object_id: id });
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    let item = r.hub.world.inventory(&r.maker)[0].id;
    let flags =
        Command::InventorySetFlags { item_id: item, copy: false, transfer: true, modify: true };
    r.hub.apply(r.me, 4, flags);
    let request = JoinRequest {
        user_id: UserId::from("friend"),
        name: "friend".into(),
        kind: ClientKind::Human,
        role: Role::Builder,
        appearance: Appearance::default(),
    };
    let (friend, _) = r.hub.world.join(request, 0).unwrap();
    r.hub.apply(r.me, 5, Command::InventoryGive { item_id: item, avatar_id: friend });
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    let given = r.hub.world.inventory(&UserId::from("friend"))[0].id;
    (friend, given)
}

fn world_items(hub: &Hub) -> Vec<EntityId> {
    let mut items: Vec<_> = ["maker", "friend"]
        .iter()
        .flat_map(|u| {
            hub.world.inventory(&UserId::from(*u)).iter().map(|i| i.id).collect::<Vec<_>>()
        })
        .collect();
    items.sort_unstable();
    items
}

#[tokio::test]
async fn a_dirty_item_in_a_place_is_not_brought_back_by_a_periodic_save() {
    let mut r = rig();
    let (friend, given) = friends_item(&mut r).await;
    let release = hold(&r.store);
    let place =
        Command::InventoryPlace { item_id: given, position: tv_world::Vec3::new(1.0, 0.5, 1.0) };
    r.hub.apply(friend, 6, place);
    assert!(r.hub.transition.is_some());
    r.hub.flush();
    release.send(()).unwrap();
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    drain(&r.store).await;
    let d = disk(&r.path);
    assert!(!d.items.contains(&given), "the placed item came back: {:?}", d.items);
    assert_eq!(d.items, world_items(&r.hub));
    assert_eq!(d.item_scripts, d.items, "the maker's item keeps its script");
    assert_eq!(d.objects.len(), 1, "one destination: {:?}", d.objects);
    assert_eq!(d.object_scripts, d.objects);
}

#[tokio::test]
async fn a_dirty_item_in_a_give_is_not_brought_back_by_a_periodic_save() {
    let mut r = rig();
    let (friend, given) = friends_item(&mut r).await;
    let release = hold(&r.store);
    r.hub.apply(friend, 6, Command::InventoryGive { item_id: given, avatar_id: r.me });
    assert!(r.hub.transition.is_some());
    r.hub.flush();
    release.send(()).unwrap();
    assert_eq!(answer(&mut r.hub).await, Ok(()));
    assert!(acked(&mut r.rx, 6) || r.hub.world.inventory(&UserId::from("friend")).is_empty());
    drain(&r.store).await;
    let d = disk(&r.path);
    // The item moves with its id: the old owner's row must not come back.
    let owner: Vec<_> = Store::open(&r.path)
        .unwrap()
        .load_world()
        .unwrap()
        .inventories
        .iter()
        .filter(|i| i.id == given)
        .map(|i| i.owner.clone())
        .collect();
    assert_eq!(owner, vec![r.maker.clone()], "one destination");
    assert_eq!(d.items, world_items(&r.hub));
    assert_eq!(d.items.len(), 2, "the maker's original and the one moved back");
    assert_eq!(d.item_scripts, d.items);
    assert_eq!(d.item_script_data, vec![1, 1]);
    assert!(r.hub.world.inventory(&UserId::from("friend")).is_empty());
}

#[tokio::test]
async fn a_refused_move_flushes_the_live_world_afterwards() {
    let mut r = rig();
    let id = saved_scripted_box(&mut r).await;
    rename(&mut r.hub, r.me, 3, id, "dirty source");
    let release = hold(&r.store);
    // The next job given to submit_with is the move; it panics.
    r.store.panic_next();
    r.hub.apply(r.me, 4, Command::InventoryTake { object_id: id });
    r.hub.flush();
    release.send(()).unwrap();
    assert!(answer(&mut r.hub).await.is_err());
    assert!(r.hub.world.object(id).is_some());
    drain(&r.store).await;
    // The deferred save ran from the live state: the rename reached disk.
    let on_disk = Store::open(&r.path).unwrap().load_world().unwrap();
    assert_eq!(on_disk.objects.len(), 1);
    assert_eq!(on_disk.objects[0].spec.name, "dirty source");
    assert!(on_disk.inventories.is_empty());
}

#[tokio::test]
async fn after_the_watchdog_the_deferred_save_and_a_late_commit_leave_memory_on_disk() {
    let mut r = rig();
    let id = saved_scripted_box(&mut r).await;
    rename(&mut r.hub, r.me, 3, id, "dirty source");
    let release = hold(&r.store);
    r.hub.apply(r.me, 4, Command::InventoryTake { object_id: id });
    r.hub.flush();
    // The watchdog gives up while the store is still held.
    r.hub.transition_timed_out();
    assert!(r.hub.transition.is_none());
    assert!(r.hub.world.object(id).is_some());
    release.send(()).unwrap();
    // The late commit arrives and is repaired from memory.
    let (job, result) = r.hub.transition_rx.recv().await.unwrap();
    assert_eq!(result, Ok(()));
    r.hub.transition_stored(job, result);
    drain(&r.store).await;
    let d = disk(&r.path);
    assert_eq!(d.objects, vec![id], "memory's box is on disk");
    assert_eq!(d.object_scripts, vec![id]);
    assert!(d.items.is_empty() && d.item_scripts.is_empty());
    let on_disk = Store::open(&r.path).unwrap().load_world().unwrap();
    assert_eq!(on_disk.objects[0].spec.name, "dirty source");
}
