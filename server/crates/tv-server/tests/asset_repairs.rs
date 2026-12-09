//! Late asset repairs are tracked until the store confirms them (RELIABILITY R3). An upload the watchdog
//! refused can still commit late; the hub then writes the acknowledged cache state back (the old asset, or a
//! delete). A scratch SQLite trigger makes that first repair fail, as in the audit. The row must be put right
//! once the fault is gone, by the periodic retry or by the final save, and a shutdown that cannot confirm it
//! exits non-zero and names the asset.

mod common;

use std::time::{Duration, Instant};

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_server::hub::HubTiming;
use tv_world::{ClientKind, Role};

const STORE_WAIT: Duration = Duration::from_millis(600);
const RETRY: Duration = Duration::from_millis(150);

fn tuning(final_save: Duration) -> Tuning {
    Tuning {
        hub: HubTiming {
            store_wait: STORE_WAIT,
            repair_retry: RETRY,
            final_save,
            ..HubTiming::default()
        },
        ..Tuning::default()
    }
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

fn jpeg(width: u16, height: u16) -> Vec<u8> {
    let mut v = vec![0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x0B, 0x08];
    v.extend_from_slice(&height.to_be_bytes());
    v.extend_from_slice(&width.to_be_bytes());
    v.extend_from_slice(&[0x01, 0x01, 0x11, 0x00]);
    v
}

fn hex(data: &[u8]) -> String {
    data.iter().map(|b| format!("{b:02x}")).collect()
}

fn db(world: &TestWorld) -> rusqlite::Connection {
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.busy_timeout(Duration::from_secs(5)).unwrap();
    db
}

/// The stored row of `name`: owner, content type and bytes.
fn row(world: &TestWorld, name: &str) -> Option<(String, String, Vec<u8>)> {
    world
        .store()
        .load_assets()
        .unwrap()
        .into_iter()
        .find(|a| a.name == name)
        .map(|a| (a.owner, a.content_type, a.data))
}

async fn put_seq(s: &mut Session, name: &str, data: &[u8]) -> u32 {
    s.send(C::AssetPut(v1::AssetPut { name: name.into(), data: data.to_vec() })).await
}

async fn outcome(s: &mut Session, seq: u32) -> Result<(), v1::Error> {
    let m = s
        .recv_where("Ack or Error", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::Ack(_) | S::Error(_)))
        })
        .await;
    match m.body {
        Some(S::Error(e)) => Err(e),
        _ => Ok(()),
    }
}

async fn get(s: &mut Session, name: &str) -> Result<Vec<u8>, v1::Error> {
    let seq = s.send(C::AssetGet(v1::AssetGet { name: name.into() })).await;
    let m = s.recv_where("AssetData or Error", |m| m.reply_to == seq).await;
    match m.body {
        Some(S::AssetData(d)) => Ok(d.data),
        Some(S::Error(e)) => Err(e),
        other => panic!("{other:?}"),
    }
}

async fn until(what: &str, mut ok: impl FnMut() -> bool) {
    let start = Instant::now();
    while !ok() {
        assert!(start.elapsed() < Duration::from_secs(8), "timed out waiting for {what}");
        tokio::time::sleep(Duration::from_millis(25)).await;
    }
}

/// A world where builder bob owns `brick` (a PNG), an owner session `a`, and a held database lock with
/// triggers in place: deleting `fresh` fails, and so does writing the old `brick` bytes back.
struct Scene {
    world: TestWorld,
    server: tv_server::ServerHandle,
    a: Session,
    b_id: String,
    lock: rusqlite::Connection,
    old: Vec<u8>,
}

async fn scene(final_save: Duration) -> Scene {
    let world = TestWorld::new();
    let (b, b_token) = world.create_token("bob", ClientKind::Human, Role::Builder);
    let server = world.start_with(tuning(final_save)).await;
    let a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let mut bob = join_with(&server, Encoding::Json, with_token("", &b_token)).await;
    let old = png(4, 4);
    let seq = put_seq(&mut bob, "brick", &old).await;
    outcome(&mut bob, seq).await.unwrap();
    drop(bob);
    let lock = db(&world);
    lock.execute_batch(&format!(
        "BEGIN IMMEDIATE; \
         CREATE TRIGGER fault_delete BEFORE DELETE ON assets WHEN OLD.name = 'fresh' \
           BEGIN SELECT RAISE(ABORT, 'injected delete'); END; \
         CREATE TRIGGER fault_old BEFORE UPDATE ON assets WHEN NEW.data = x'{}' \
           BEGIN SELECT RAISE(ABORT, 'injected update'); END;",
        hex(&old)
    ))
    .unwrap();
    Scene { world, server, a, b_id: b.0, lock, old }
}

fn remove_faults(world: &TestWorld) {
    db(world).execute_batch("DROP TRIGGER fault_delete; DROP TRIGGER fault_old").unwrap();
}

/// The owner's replacement of `brick` and first upload of `fresh` are refused by the watchdog, then commit
/// late when the lock goes; their first repair fails on the triggers.
async fn refused_then_committed_late(s: &mut Scene, replacement: &[u8], fresh: &[u8]) {
    let sent = Instant::now();
    let replace = put_seq(&mut s.a, "brick", replacement).await;
    let first = put_seq(&mut s.a, "fresh", fresh).await;
    for seq in [replace, first] {
        let e = outcome(&mut s.a, seq).await.expect_err("the watchdog refuses it");
        assert_eq!(code(&e), ErrorCode::Internal, "{e:?}");
    }
    assert!(sent.elapsed() >= 2 * STORE_WAIT);
    s.lock.execute_batch("COMMIT").unwrap();
    // The late writes commit; the repairs then fail.
    until("the late writes", || row(&s.world, "fresh").is_some()).await;
    tokio::time::sleep(RETRY * 2).await;
}

async fn live_cache_is_unchanged(s: &mut Session, old: &[u8]) {
    assert_eq!(get(s, "brick").await.unwrap(), old, "the acknowledged brick");
    let e = get(s, "fresh").await.expect_err("the refused upload is not served");
    assert_eq!(code(&e), ErrorCode::NotFound);
}

fn check_restored(world: &TestWorld, old: &[u8], b_id: &str) {
    assert_eq!(row(world, "brick"), Some((b_id.to_owned(), "image/png".into(), old.to_vec())));
    assert_eq!(row(world, "fresh"), None);
}

async fn check_after_restart(world: &TestWorld, old: &[u8]) {
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    assert_eq!(get(&mut a, "brick").await.unwrap(), old);
    assert_eq!(code(&get(&mut a, "fresh").await.unwrap_err()), ErrorCode::NotFound);
    drop(a);
    server.shutdown().await.unwrap();
}

/// A refused replacement and a refused first upload that commit late and fail their first repair: the live
/// cache keeps serving the acknowledged state, and once the fault is gone the periodic retry puts the rows
/// right (the previous bytes, owner and content type; no row for the new name).
#[tokio::test]
async fn failed_repairs_are_retried_until_the_rows_match() {
    let mut s = scene(Duration::from_secs(5)).await;
    refused_then_committed_late(&mut s, &jpeg(8, 8), &png(8, 8)).await;
    // The fault is active: disk holds the refused writes, memory the acknowledged state.
    assert_eq!(row(&s.world, "brick").unwrap().1, "image/jpeg");
    live_cache_is_unchanged(&mut s.a, &s.old).await;

    remove_faults(&s.world);
    let (world, old) = (&s.world, s.old.clone());
    until("the retry", || {
        row(world, "fresh").is_none() && row(world, "brick").is_some_and(|r| r.2 == old)
    })
    .await;
    check_restored(&s.world, &s.old, &s.b_id);
    live_cache_is_unchanged(&mut s.a, &s.old).await;
    drop(s.a);
    s.server.shutdown().await.expect("a clean shutdown");
    check_restored(&s.world, &s.old, &s.b_id);
    check_after_restart(&s.world, &s.old).await;
}

/// The same, with the fault removed just before shutdown: the final save keeps retrying the repairs and
/// reports success only once the rows match.
#[tokio::test]
async fn the_final_save_confirms_failed_repairs() {
    let mut s = scene(Duration::from_secs(5)).await;
    refused_then_committed_late(&mut s, &jpeg(8, 8), &png(8, 8)).await;
    live_cache_is_unchanged(&mut s.a, &s.old).await;
    drop(s.a);
    remove_faults(&s.world);
    s.server.shutdown().await.expect("a clean shutdown");
    check_restored(&s.world, &s.old, &s.b_id);
    check_after_restart(&s.world, &s.old).await;
}

/// A newer put of the same name that succeeds while the repair keeps failing: the repair is planned again
/// from the cache, so the older state never overwrites it. The puts are slowed by a lock held for a while, so
/// retries fall due while they are on the store thread.
#[tokio::test]
async fn a_newer_successful_put_is_not_overwritten_by_an_older_repair() {
    let mut s = scene(Duration::from_secs(5)).await;
    refused_then_committed_late(&mut s, &jpeg(8, 8), &png(8, 8)).await;

    let newer = png(16, 16);
    let lock = db(&s.world);
    lock.execute_batch("BEGIN IMMEDIATE").unwrap();
    let brick = put_seq(&mut s.a, "brick", &newer).await;
    let fresh = put_seq(&mut s.a, "fresh", &newer).await;
    // Several retries fall due while the puts wait for the lock.
    tokio::time::sleep(STORE_WAIT / 2).await;
    lock.execute_batch("COMMIT").unwrap();
    outcome(&mut s.a, brick).await.expect("acknowledged after its commit");
    outcome(&mut s.a, fresh).await.expect("acknowledged after its commit");
    assert_eq!(get(&mut s.a, "brick").await.unwrap(), newer);

    remove_faults(&s.world);
    tokio::time::sleep(RETRY * 4).await;
    drop(s.a);
    s.server.shutdown().await.expect("a clean shutdown");
    let brick = row(&s.world, "brick").unwrap();
    assert_eq!((brick.1.as_str(), &brick.2), ("image/png", &newer));
    assert_eq!(row(&s.world, "fresh").unwrap().2, newer);
    let server = s.world.start().await;
    let mut a = join_with(&server, Encoding::Json, with_token("", &s.world.owner_token())).await;
    assert_eq!(get(&mut a, "brick").await.unwrap(), newer);
    assert_eq!(get(&mut a, "fresh").await.unwrap(), newer);
    drop(a);
    server.shutdown().await.unwrap();
}

/// A repair that keeps failing: the shutdown is bounded, non-zero, and names the assets.
#[tokio::test]
async fn a_persistent_repair_failure_fails_the_shutdown_and_names_the_asset() {
    let mut s = scene(Duration::from_secs(2)).await;
    refused_then_committed_late(&mut s, &jpeg(8, 8), &png(8, 8)).await;
    drop(s.a);
    let start = Instant::now();
    let err = s.server.shutdown().await.expect_err("the repairs are unconfirmed");
    assert!(start.elapsed() < Duration::from_secs(6), "{:?}", start.elapsed());
    let text = format!("{err:#}");
    assert!(text.contains("fresh") && text.contains("brick"), "{text}");
    remove_faults(&s.world);
}

/// A repair hung on a lock held elsewhere: the shutdown ends at its deadline, non-zero, naming the asset.
#[tokio::test]
async fn a_hung_repair_fails_the_shutdown_and_names_the_asset() {
    let mut s = scene(Duration::from_secs(2)).await;
    refused_then_committed_late(&mut s, &jpeg(8, 8), &png(8, 8)).await;
    let lock = db(&s.world);
    lock.execute_batch("BEGIN IMMEDIATE").unwrap();
    // A retry falls due and hangs on the lock.
    tokio::time::sleep(RETRY * 3).await;
    drop(s.a);
    let start = Instant::now();
    let err = s.server.shutdown().await.expect_err("the repair is unconfirmed");
    assert!(start.elapsed() < Duration::from_secs(6), "{:?}", start.elapsed());
    let text = format!("{err:#}");
    assert!(text.contains("fresh"), "{text}");
    lock.execute_batch("ROLLBACK").unwrap();
    remove_faults(&s.world);
}

/// An upload still hung at shutdown (its write has not answered): non-zero, naming the asset.
#[tokio::test]
async fn an_unresolved_late_write_fails_the_shutdown_and_names_the_asset() {
    let mut s = scene(Duration::from_secs(2)).await;
    let seq = put_seq(&mut s.a, "fresh", &png(8, 8)).await;
    outcome(&mut s.a, seq).await.expect_err("the watchdog refuses it");
    drop(s.a);
    let err = s.server.shutdown().await.expect_err("the write is unconfirmed");
    let text = format!("{err:#}");
    assert!(text.contains("fresh"), "{text}");
    s.lock.execute_batch("ROLLBACK").unwrap();
}
