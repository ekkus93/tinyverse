//! A store job that panics (SPEC FOLLOWUP FINDINGS K2): the upload and the
//! transition each get an error at once, not only at the watchdog, and the
//! store thread lives on, so a retry works. The panic is injected with
//! [`StoreHandle::panic_next`], in a scratch world on disk; the test drives
//! the hub's handlers directly, as the run loop would. The hang tests run
//! the whole server: `tests/store_waits.rs`.

use std::time::Duration;

use tv_store::Store;
use tv_world::{Appearance, ClientKind, ObjectSpec, WorldConfig};

use super::*;
use crate::assets::{AssetRequest, Assets};

const SOURCE: &str = "store.set(\"tag\", \"kept\")\nfunction on_touch(who) end";

/// Well before the watchdog: a panic must be reported, not waited out.
const PROMPTLY: Duration = Duration::from_secs(2);

fn png(width: u32, height: u32) -> Vec<u8> {
    let mut v = b"\x89PNG\r\n\x1a\n".to_vec();
    v.extend_from_slice(&13u32.to_be_bytes());
    v.extend_from_slice(b"IHDR");
    v.extend_from_slice(&width.to_be_bytes());
    v.extend_from_slice(&height.to_be_bytes());
    v.extend_from_slice(&[8, 2, 0, 0, 0]);
    v
}

struct Scratch {
    _dir: tempfile::TempDir,
    hub: Hub,
    store: StoreHandle,
    me: EntityId,
    maker: UserId,
    rx: mpsc::Receiver<Outbound>,
}

fn scratch() -> Scratch {
    let dir = tempfile::tempdir().unwrap();
    let config = WorldConfig::default();
    let (store, _thread) = StoreHandle::spawn(Store::open(&dir.path().join("world.db")).unwrap());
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
    let (tx, rx) = mpsc::channel(256);
    hub.fanout.insert(me, tx, Encoding::Json);
    Scratch { _dir: dir, hub, store, me, maker, rx }
}

/// The reply to `seq`: `Ok` for an `Ack` or the item update, `Err` with an error's code and text.
fn reply(rx: &mut mpsc::Receiver<Outbound>, seq: u32) -> Result<(), (i32, String)> {
    let mut found = None;
    while let Ok(item) = rx.try_recv() {
        let frames = match item {
            Outbound::Frame(f) => vec![f],
            Outbound::Frames(fs) => fs,
            Outbound::Close => continue,
        };
        for frame in frames {
            let m: v1::ServerMessage = tv_proto::decode(&frame).unwrap();
            if m.reply_to != seq || found.is_some() {
                continue;
            }
            found = match m.body {
                Some(S::Error(e)) => Some(Err((e.code, e.message))),
                Some(S::Ack(_) | S::InventoryUpdated(_)) => Some(Ok(())),
                _ => None,
            };
        }
    }
    found.unwrap_or_else(|| panic!("no reply to {seq}"))
}

#[tokio::test]
async fn a_panicking_upload_write_is_refused_at_once_and_the_next_one_is_stored() {
    let Scratch { _dir, mut hub, store, me, mut rx, .. } = scratch();
    let put = |name: &str| AssetRequest::Put { name: name.into(), data: png(4, 4) };

    store.panic_next();
    hub.asset(me, 1, put("brick"));
    let stored = tokio::time::timeout(PROMPTLY, hub.stored_rx.recv())
        .await
        .expect("the panic is reported, not waited out")
        .unwrap();
    hub.upload_stored(stored);
    let (code, message) = reply(&mut rx, 1).unwrap_err();
    assert_eq!(code, v1::ErrorCode::Internal as i32);
    assert!(message.contains("could not store the asset brick"), "{message}");
    assert!(hub.assets.get("brick").is_none());
    assert!(hub.upload.is_none(), "the queue moved on");
    assert!(store.call(|s| s.load_assets()).await.unwrap().unwrap().is_empty());

    // The store thread lives on: the retry is stored and published.
    hub.asset(me, 2, put("brick"));
    let stored = tokio::time::timeout(PROMPTLY, hub.stored_rx.recv()).await.unwrap().unwrap();
    hub.upload_stored(stored);
    assert_eq!(reply(&mut rx, 2), Ok(()));
    assert!(hub.assets.get("brick").is_some());
    let on_disk = store.call(|s| s.load_assets()).await.unwrap().unwrap();
    assert_eq!(on_disk.iter().map(|a| a.name.as_str()).collect::<Vec<_>>(), ["brick"]);
}

#[tokio::test]
async fn a_panicking_transition_is_refused_at_once_and_a_retry_moves_it() {
    let Scratch { _dir, mut hub, store, me, maker, mut rx } = scratch();
    // A scripted box with stored data, saved.
    hub.apply(me, 1, Command::ObjectCreate(ObjectSpec::default()));
    let id = hub.world.objects().first().expect("the box").id;
    hub.apply(me, 2, Command::ScriptSet { id, source: SOURCE.into() });
    hub.run_scripts(now_ms());
    hub.flush();
    let before =
        store.call(|s| (s.load_world().unwrap(), s.load_scripts().unwrap())).await.unwrap();
    assert_eq!(before.0.objects.len(), 1);
    assert_eq!(before.1.len(), 1);
    while rx.try_recv().is_ok() {}

    store.panic_next();
    hub.apply(me, 3, Command::InventoryTake { object_id: id });
    assert!(hub.transition.is_some(), "a take of a scripted box is a transition");
    let (job, result) = tokio::time::timeout(PROMPTLY, hub.transition_rx.recv())
        .await
        .expect("the panic is reported, not waited out")
        .unwrap();
    assert!(result.as_ref().is_err_and(|e| e.contains("injected store fault")), "{result:?}");
    hub.transition_stored(job, result);
    assert!(hub.transition.is_none(), "the world goes on");
    let (code, message) = reply(&mut rx, 3).unwrap_err();
    assert_eq!(code, v1::ErrorCode::Internal as i32);
    assert!(message.contains("nothing was changed"), "{message}");
    // Nothing changed, in memory or on disk.
    assert!(hub.world.object(id).is_some());
    assert!(hub.world.inventory(&maker).is_empty());
    let after = store.call(|s| (s.load_world().unwrap(), s.load_scripts().unwrap())).await.unwrap();
    assert_eq!(after.0.objects, before.0.objects);
    assert!(after.0.inventories.is_empty());
    assert_eq!(after.1, before.1);

    // The store thread lives on: the retry is stored and committed.
    hub.apply(me, 4, Command::InventoryTake { object_id: id });
    let (job, result) =
        tokio::time::timeout(PROMPTLY, hub.transition_rx.recv()).await.unwrap().unwrap();
    assert_eq!(result, Ok(()));
    hub.transition_stored(job, result);
    assert_eq!(reply(&mut rx, 4), Ok(()));
    assert!(hub.world.object(id).is_none());
    assert_eq!(hub.world.inventory(&maker).len(), 1);
    let on_disk = store.call(|s| s.load_world()).await.unwrap().unwrap();
    assert!(on_disk.objects.is_empty());
    assert_eq!(on_disk.inventories.len(), 1);
}
