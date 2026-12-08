//! A stale commit after the store took an inventory move (Q4 of
//! `docs/DESIGN_PREVIEW_COMMIT.md`). The run loop makes it unreachable, so the
//! test injects it by calling the hub's handlers directly: it starts a take,
//! writes the world while the take is pending (what the loop's gates prevent),
//! and hands the store's answer to `transition_stored`.

use std::panic::{AssertUnwindSafe, catch_unwind};

use tv_store::Store;
use tv_world::{Appearance, ClientKind, ObjectPatch, ObjectSpec, WorldConfig};

use super::*;
use crate::assets::Assets;

const SOURCE: &str = "store.set(\"tag\", \"kept\")\nfunction on_touch(who) end";

/// Objects as `(id, owner, spec)`, the part the store keeps.
fn rows(
    objects: impl IntoIterator<Item = tv_world::Object>,
) -> Vec<(EntityId, UserId, ObjectSpec)> {
    let mut rows: Vec<_> = objects.into_iter().map(|o| (o.id, o.owner, o.spec)).collect();
    rows.sort_by_key(|row| row.0);
    rows
}

#[tokio::test]
async fn a_stale_commit_repairs_the_database_from_memory() {
    let config = WorldConfig::default();
    let (store, _thread) = StoreHandle::spawn(Store::open_in_memory().unwrap());
    let mut world = World::new(config.clone(), Vec::new(), 1);
    let maker = UserId::from("maker");
    let request = JoinRequest {
        user_id: maker.clone(),
        name: "maker".into(),
        kind: ClientKind::Human,
        role: Role::Builder,
        appearance: Appearance::default(),
    };
    let (me, _) = world.join(request, 0).unwrap();
    let scripts = Scripts::new(&config, 0);
    let users = Arc::new(AtomicUsize::new(0));
    let mut hub = Hub::new(world, scripts, Assets::new(Vec::new()), 1, store.clone(), users);
    let (tx, mut rx) = mpsc::channel(64);
    hub.fanout.insert(me, tx, Encoding::Json);

    // A scripted box with stored data, saved.
    hub.apply(me, 1, Command::ObjectCreate(ObjectSpec::default()));
    let id = hub.world.objects().first().expect("the box").id;
    hub.apply(me, 2, Command::ScriptSet { id, source: SOURCE.into() });
    hub.run_scripts(now_ms());
    let script = hub.scripts.record(id).expect("the box's script");
    assert!(!script.data.is_empty(), "the script stored its data");
    hub.flush();

    // Take it; the store commits the move.
    hub.apply(me, 3, Command::InventoryTake { object_id: id });
    assert!(hub.transition.is_some(), "a take of a scripted box is a transition");
    // The bug: something writes the box while the take is pending.
    let patch = ObjectPatch { name: Some("renamed".into()), ..Default::default() };
    hub.apply(me, 4, Command::ObjectUpdate { id, patch });
    let (job, result) = hub.transition_rx.recv().await.expect("the store's answer");
    assert_eq!(result, Ok(()));
    let on_disk = store.call(|s| s.load_world()).await.unwrap().unwrap();
    assert!(on_disk.objects.is_empty(), "the store took the box");
    assert_eq!(on_disk.inventories.len(), 1, "into an item");
    drop(drain(&mut rx));

    // The commit is stale: the repair runs, then debug builds panic.
    let outcome = catch_unwind(AssertUnwindSafe(|| hub.transition_stored(job, result)));
    assert_eq!(outcome.is_err(), cfg!(debug_assertions));
    assert!(hub.transition.is_none());

    // The sender is refused with INTERNAL, and memory still has the box.
    let refused = drain(&mut rx).into_iter().filter_map(Result::ok).any(|m| {
        m.reply_to == 3
            && matches!(&m.body, Some(S::Error(e)) if e.code == v1::ErrorCode::Internal as i32)
    });
    assert!(refused, "the take is refused with INTERNAL");
    assert_eq!(hub.world.object(id).map(|o| o.spec.name.as_str()), Some("renamed"));
    assert!(hub.world.inventory(&maker).is_empty());

    // The database matches memory again: objects, items, scripts and data.
    let on_disk = store.call(|s| s.load_world()).await.unwrap().unwrap();
    assert_eq!(rows(on_disk.objects), rows(hub.world.objects().into_iter().cloned()));
    assert!(on_disk.inventories.is_empty());
    assert!(on_disk.next_entity_id >= hub.world.next_entity_id());
    let scripts = store.call(|s| s.load_scripts()).await.unwrap().unwrap();
    assert_eq!(scripts, vec![hub.scripts.record(id).unwrap()]);
    assert_eq!(scripts, vec![script]);
    let item_scripts = store.call(|s| s.load_item_scripts()).await.unwrap().unwrap();
    assert!(item_scripts.is_empty());
}

fn drain(rx: &mut mpsc::Receiver<Outbound>) -> Vec<Result<v1::ServerMessage, &'static str>> {
    let mut out = Vec::new();
    while let Ok(item) = rx.try_recv() {
        match item {
            Outbound::Frame(f) => out.push(Ok(tv_proto::decode(&f).unwrap())),
            Outbound::Frames(fs) => out.extend(fs.iter().map(|f| Ok(tv_proto::decode(f).unwrap()))),
            Outbound::Close => out.push(Err("close")),
        }
    }
    out
}
