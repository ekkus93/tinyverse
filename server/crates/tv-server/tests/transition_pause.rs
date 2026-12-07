//! How long a scripted inventory move stops the world (SPEC FOLLOWUP FINDINGS K1, K3). The hub logs each
//! transition's pause (from the start of the move, the preview included, to the store's answer) and the
//! preview's share of it, with a warning above 100 ms. These tests read that log line from a capturing
//! `tracing` layer.
//!
//! The measurement in a 10,000-object world with terrain is ignored by default (it takes a while to seed and
//! run). Run it, in release mode as recorded in `docs/TODO_FOLLOWUP_FINDINGS.md` (L1), with
//!
//! ```text
//! cargo test --release -p tv-server --test transition_pause -- --ignored --nocapture
//! ```

mod common;

use std::sync::{Arc, Mutex};
use std::time::Duration;

use common::*;
use tracing::field::{Field, Visit};
use tracing_subscriber::layer::{Context, SubscriberExt};
use tracing_subscriber::{Layer, Registry};
use tv_proto::Encoding;
use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};
use tv_store::StoredValue;
use tv_world::{ClientKind, Color, Material, Object, ObjectSpec, Quat, Role, Shape, UserId, Vec3};

/// One transition log line of the hub.
#[derive(Clone, Debug)]
struct Logged {
    warning: bool,
    pause_ms: f64,
    preview_ms: f64,
    stored: bool,
}

#[derive(Default)]
struct Fields {
    pause_ms: Option<f64>,
    preview_ms: Option<f64>,
    stored: Option<bool>,
}

impl Visit for Fields {
    fn record_f64(&mut self, field: &Field, value: f64) {
        match field.name() {
            "pause_ms" => self.pause_ms = Some(value),
            "preview_ms" => self.preview_ms = Some(value),
            _ => {}
        }
    }

    fn record_bool(&mut self, field: &Field, value: bool) {
        if field.name() == "stored" {
            self.stored = Some(value);
        }
    }

    fn record_debug(&mut self, _: &Field, _: &dyn std::fmt::Debug) {}
}

/// Keeps the hub's transition log lines.
#[derive(Clone, Default)]
struct Capture(Arc<Mutex<Vec<Logged>>>);

impl<S: tracing::Subscriber> Layer<S> for Capture {
    fn on_event(&self, event: &tracing::Event<'_>, _: Context<'_, S>) {
        if event.metadata().target() != "tv_server::hub" {
            return;
        }
        let mut f = Fields::default();
        event.record(&mut f);
        if let (Some(pause_ms), Some(preview_ms), Some(stored)) =
            (f.pause_ms, f.preview_ms, f.stored)
        {
            let warning = *event.metadata().level() == tracing::Level::WARN;
            self.0.lock().unwrap().push(Logged { warning, pause_ms, preview_ms, stored });
        }
    }
}

impl Capture {
    fn take(&self) -> Vec<Logged> {
        std::mem::take(&mut *self.0.lock().unwrap())
    }
}

/// Captures the log lines of everything that runs on this thread. A `#[tokio::test]` runs the server's
/// tasks, the hub among them, on the test's own thread.
fn capture() -> (Capture, tracing::subscriber::DefaultGuard) {
    let capture = Capture::default();
    let guard = tracing::subscriber::set_default(Registry::default().with(capture.clone()));
    (capture, guard)
}

fn hello_for(token: &str) -> v1::Hello {
    v1::Hello { object_origin: Some(true), ..with_token("", token) }
}

fn owner_id(world: &TestWorld) -> UserId {
    world.store().users().unwrap().into_iter().find(|u| u.name == "owner").unwrap().id
}

/// The messages answering `seq` until `want` of them match `pred`. Panics on an error.
async fn replies(
    s: &mut Session,
    seq: u32,
    want: usize,
    pred: impl Fn(&v1::ServerMessage) -> bool,
) -> Vec<v1::ServerMessage> {
    let mut out = Vec::new();
    while out.len() < want {
        let m = s.recv_where("a reply", |m| m.reply_to == seq).await;
        if let Some(S::Error(e)) = &m.body {
            panic!("command {seq} refused: {e:?}");
        }
        if pred(&m) {
            out.push(m);
        }
    }
    out
}

fn item_of(m: &v1::ServerMessage) -> Option<u64> {
    match &m.body {
        Some(S::InventoryUpdated(u)) => u.item.as_ref().map(|i| i.id),
        _ => None,
    }
}

fn created_id(m: &v1::ServerMessage) -> Option<u64> {
    match &m.body {
        Some(S::ObjectCreated(c)) => c.object.as_ref().map(|o| o.id),
        _ => None,
    }
}

async fn take(s: &mut Session, object_id: u64) -> u64 {
    let seq = s.send(C::InventoryTake(v1::InventoryTake { object_id })).await;
    item_of(&replies(s, seq, 1, |m| item_of(m).is_some()).await[0]).unwrap()
}

/// Places `item_id` and returns the ids of the objects it made.
async fn place(s: &mut Session, item_id: u64, members: usize, at: v1::Vec3) -> Vec<u64> {
    let seq = s.send(C::InventoryPlace(v1::InventoryPlace { item_id, position: Some(at) })).await;
    replies(s, seq, members, |m| created_id(m).is_some())
        .await
        .iter()
        .filter_map(created_id)
        .collect()
}

async fn ack(s: &mut Session, seq: u32) {
    replies(s, seq, 1, |m| matches!(m.body, Some(S::Ack(_)))).await;
}

fn script(tag: u64) -> String {
    format!("store.set(\"tag\", {tag})\nfunction on_touch(who) end")
}

/// A scripted object, stored before the server starts.
fn scripted_box(id: u64, owner: &UserId, position: Vec3, link_group: u64) -> Object {
    Object::new(
        id,
        owner.clone(),
        ObjectSpec { name: format!("scripted {id}"), position, link_group, ..Default::default() },
    )
}

fn store_scripts(world: &TestWorld, ids: &[u64]) {
    let mut store = world.store();
    for &id in ids {
        store.save_script(id, &script(id)).unwrap();
        store.save_script_data(id, &[("tag".into(), StoredValue::Number(id as f64))]).unwrap();
    }
}

/// The plumbing: every scripted take, place and give logs its pause and preview time, and a move whose store
/// is held up past 100 ms (a second SQLite connection holds the write lock meanwhile) logs a warning.
#[tokio::test]
async fn each_transition_logs_its_pause_and_a_slow_store_warns() {
    let world = TestWorld::new();
    let owner = owner_id(&world);
    let next = world.store().load_world().unwrap().next_entity_id;
    let group = [next, next + 1];
    let objects: Vec<Object> = group
        .iter()
        .enumerate()
        .map(|(i, &id)| scripted_box(id, &owner, Vec3::new(i as f32, 0.5, 0.0), next))
        .collect();
    world.store().save_objects(&objects, &[], next + 2).unwrap();
    store_scripts(&world, &group);
    let (_, holder) = world.create_token("holder", ClientKind::Human, Role::Builder);

    let (capture, _guard) = capture();
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Json, hello_for(&world.owner_token())).await;
    let mut h = join_with(&server, Encoding::Json, hello_for(&holder)).await;

    // A take, a place and a give at normal speed: three info lines.
    let item = take(&mut a, group[0]).await;
    place(&mut a, item, 2, v(4.0, 0.5, 4.0)).await;
    let seq = a
        .send(C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: h.avatar_id() }))
        .await;
    ack(&mut a, seq).await;
    h.recv_where("given", |m| item_of(m).is_some()).await;
    let logged = capture.take();
    assert_eq!(logged.len(), 3, "{logged:?}");
    for line in &logged {
        assert!(line.stored, "{line:?}");
        assert!(line.pause_ms >= line.preview_ms && line.preview_ms > 0.0, "{line:?}");
        assert_eq!(line.warning, line.pause_ms > 100.0, "{line:?}");
    }

    // The store waits for a lock held 300 ms: the pause covers that wait and is a warning.
    let db = rusqlite::Connection::open(world.path().join("world.db")).unwrap();
    db.execute_batch("BEGIN IMMEDIATE").unwrap();
    let seq = a
        .send(C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: h.avatar_id() }))
        .await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    db.execute_batch("COMMIT").unwrap();
    ack(&mut a, seq).await;
    let logged = capture.take();
    assert_eq!(logged.len(), 1, "{logged:?}");
    assert!(logged[0].warning && logged[0].stored, "{logged:?}");
    assert!(logged[0].pause_ms >= 300.0, "{logged:?}");

    drop((a, h));
    server.shutdown().await.unwrap();
}

/// Mean, 95th percentile and maximum of `xs`, in the same unit.
fn stats(xs: &[f64]) -> (f64, f64, f64) {
    let mut sorted = xs.to_vec();
    sorted.sort_by(f64::total_cmp);
    let mean = sorted.iter().sum::<f64>() / sorted.len() as f64;
    let p95 = sorted[((sorted.len() as f64 * 0.95).ceil() as usize).saturating_sub(1)];
    (mean, p95, *sorted.last().unwrap())
}

const OBJECTS: usize = 10_000;
/// Plain objects taken into the owner's inventory before the run, so the world holds items too.
const ITEMS: usize = 50;
const SCRIPTED: usize = 150;
const CYCLES: usize = 25;

/// The measurement (L1): a world made from the `hills` template with its terrain at the largest normal size
/// (512 m, 513 × 513 heights), filled to 10,000 objects (linked groups of four every tenth place, 150 single
/// scripted objects with stored values, and a linked pair of scripted boxes to move), plus 50 inventory
/// items. Then 25 cycles of take, place and give of the scripted pair (75 transitions), with the giver and
/// the receiver deleting their items between cycles. Prints mean, p95 and max of the pause and the preview.
#[tokio::test]
#[ignore = "a measurement: run with --release -- --ignored --nocapture"]
async fn measure_the_pause_in_a_ten_thousand_object_world_with_terrain() {
    let world = TestWorld::init("hills", |f| {
        f.ground_size = 512.0;
        f.bounds.min = [-256.0, -16.0, -256.0];
        f.bounds.max = [256.0, 256.0, 256.0];
        f.limits.max_objects = Some(OBJECTS + ITEMS + 10);
    });
    let terrain =
        tv_server::terrain::hills(tv_server::terrain::DEFAULT_NAME, 4, 512.0, 14.0, 16.0).unwrap();
    let samples = terrain.samples();
    let ground = terrain.clone();
    tv_server::terrain::install(world.path(), terrain).unwrap();

    let owner = owner_id(&world);
    let loaded = world.store().load_world().unwrap();
    let template = loaded.objects.len();
    let mut next = loaded.next_entity_id;
    let pair = [next, next + 1];
    let mut objects: Vec<Object> = pair
        .iter()
        .enumerate()
        .map(|(i, &id)| scripted_box(id, &owner, Vec3::new(3.0 + i as f32, 0.5, 3.0), pair[0]))
        .collect();
    next += 2;
    let mut scripted = Vec::new();
    let mut plain = Vec::new();
    let shapes = [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Cone, Shape::Wedge];
    let materials = [Material::Matte, Material::Glossy, Material::Metal, Material::Glass];
    let fill = OBJECTS + ITEMS - template - 2;
    let side = (fill as f32).sqrt().ceil() as usize;
    let mut group = 0;
    for i in 0..fill {
        let id = next + i as u64;
        let (gx, gz) = (i % side, i / side);
        let x = -240.0 + 480.0 * gx as f32 / side as f32;
        let z = -240.0 + 480.0 * gz as f32 / side as f32;
        let position = Vec3::new(x, ground.height_at(x, z) + 0.5, z);
        // Every tenth run of four is a linked group.
        if i % 40 < 4 {
            if i % 40 == 0 {
                group = id;
            }
        } else {
            group = 0;
        }
        let spec = ObjectSpec {
            name: format!("thing {i}"),
            shape: shapes[i % shapes.len()],
            material: materials[i % materials.len()],
            position,
            rotation: Quat::from_rotation_y(i as f32),
            scale: Vec3::new(1.0 + (i % 3) as f32, 1.0 + (i % 5) as f32 * 0.5, 1.0),
            color: Color { r: (i % 7) as f32 / 7.0, g: 0.5, b: (i % 11) as f32 / 11.0, a: 1.0 },
            locked: i % 2 == 0,
            text: if i % 50 == 0 { format!("sign {i}") } else { String::new() },
            link_group: group,
            ..Default::default()
        };
        if group == 0 && scripted.len() < SCRIPTED && i % 53 == 7 {
            scripted.push(id);
        } else if group == 0 && plain.len() < ITEMS && i % 13 == 5 {
            // Taken into the owner's inventory once the server runs.
            plain.push(id);
        }
        objects.push(Object::new(id, owner.clone(), spec));
    }
    next += fill as u64;
    assert_eq!(scripted.len(), SCRIPTED);
    assert_eq!(plain.len(), ITEMS);
    world.store().save_objects(&objects, &[], next).unwrap();
    store_scripts(&world, &pair);
    store_scripts(&world, &scripted);
    let (_, holder) = world.create_token("holder", ClientKind::Human, Role::Builder);

    let (capture, _guard) = capture();
    let server = world.start().await;
    let mut a = join_with(&server, Encoding::Json, hello_for(&world.owner_token())).await;
    let mut h = join_with(&server, Encoding::Json, hello_for(&holder)).await;
    for &id in &plain {
        take(&mut a, id).await;
        // Within the building rate (20 a second).
        tokio::time::sleep(Duration::from_millis(60)).await;
    }
    assert!(capture.take().is_empty(), "plain takes are not transitions");

    let mut members = pair.to_vec();
    for cycle in 0..CYCLES {
        let item = take(&mut a, members[0]).await;
        members = place(&mut a, item, 2, v(3.0, 0.5, 3.0 + (cycle % 4) as f32)).await;
        let seq = a
            .send(C::InventoryGive(v1::InventoryGive { item_id: item, avatar_id: h.avatar_id() }))
            .await;
        ack(&mut a, seq).await;
        let given = item_of(&h.recv_where("given", |m| item_of(m).is_some()).await).unwrap();
        let seq = a.send(C::InventoryDelete(v1::InventoryDelete { item_id: item })).await;
        ack(&mut a, seq).await;
        let seq = h.send(C::InventoryDelete(v1::InventoryDelete { item_id: given })).await;
        ack(&mut h, seq).await;
        // Within the rate of deletes (10 a second, burst 10).
        tokio::time::sleep(Duration::from_millis(200)).await;
    }
    drop((a, h));
    server.shutdown().await.unwrap();
    let loaded = world.store().load_world().unwrap();
    assert_eq!(loaded.objects.len(), OBJECTS, "the world held 10,000 objects throughout");

    let logged = capture.take();
    assert_eq!(logged.len(), 3 * CYCLES, "{logged:?}");
    assert!(logged.iter().all(|l| l.stored), "{logged:?}");
    let pauses: Vec<f64> = logged.iter().map(|l| l.pause_ms).collect();
    let previews: Vec<f64> = logged.iter().map(|l| l.preview_ms).collect();
    let (pm, pp, px) = stats(&pauses);
    let (cm, cp, cx) = stats(&previews);
    let warnings = logged.iter().filter(|l| l.warning).count();
    println!(
        "world: {OBJECTS} objects ({SCRIPTED} + 2 scripted, linked groups of 4), {ITEMS} items, \
         terrain {samples}x{samples} over 512 m; {} transitions ({} build)",
        logged.len(),
        if cfg!(debug_assertions) { "debug" } else { "release" },
    );
    println!("pause ms: mean {pm:.3}  p95 {pp:.3}  max {px:.3}  ({warnings} warnings)");
    println!("preview ms: mean {cm:.3}  p95 {cp:.3}  max {cx:.3}");
}
