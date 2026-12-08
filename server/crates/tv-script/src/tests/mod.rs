//! Unit tests of the engine, one file per area. Shared fixtures live here.

mod api;
mod errors;
mod events;
mod examples;
mod hostile;
mod limits;
mod pattern_diff;
mod patterns;
mod sitting;
mod water;
mod wearing;

use std::time::{Duration, Instant};

use tv_world::{
    Appearance, ClientKind, Command, EntityId, JoinRequest, MoveMode, Object, ObjectPatch,
    ObjectSpec, Role, Vec3, World, WorldConfig,
};

use crate::{Action, Engine, ScriptLimits, ScriptState, ScriptStatus, Value};

/// A plausible "now" so that time arithmetic is realistic.
const T0: i64 = 1_700_000_000_000;
/// The owner of the objects the fixtures make.
const OWNER: &str = "owner";
/// The first object the fixtures make.
const OBJ: EntityId = 1;

/// The default limits with high chat and change rates.
fn chatty() -> ScriptLimits {
    ScriptLimits { chats_per_second: 1000, changes_per_second: 1000, ..ScriptLimits::default() }
}

/// A world, an engine and a clock.
struct Harness {
    world: World,
    engine: Engine,
    now: i64,
}

fn spec(name: &str, position: Vec3) -> ObjectSpec {
    ObjectSpec { name: name.to_owned(), position, ..ObjectSpec::default() }
}

impl Harness {
    /// A world with one object, `door` at the origin, owned by `OWNER`,
    /// and generous chat and change rates so that tests can say a lot.
    fn new() -> Harness {
        Harness::with(chatty(), vec![(OWNER, spec("door", Vec3::ZERO))])
    }

    fn with_limits(limits: ScriptLimits) -> Harness {
        Harness::with(limits, vec![(OWNER, spec("door", Vec3::ZERO))])
    }

    /// Objects get ids 1, 2, ... in order.
    fn with(limits: ScriptLimits, objects: Vec<(&str, ObjectSpec)>) -> Harness {
        let count = objects.len() as EntityId;
        let objects = objects
            .into_iter()
            .enumerate()
            .map(|(i, (owner, spec))| Object::new(i as EntityId + 1, owner.into(), spec))
            .collect();
        let config = WorldConfig { name: "Testland".to_owned(), ..WorldConfig::default() };
        let world = World::new(config, objects, count + 1);
        Harness { world, engine: Engine::new(limits, T0), now: T0 }
    }

    fn load(&mut self, object: EntityId, source: &str) -> ScriptStatus {
        self.engine.load(object, source, Vec::new(), &self.world, self.now)
    }

    /// Loads a script into `OBJ` and asserts it runs.
    fn run(&mut self, source: &str) -> ScriptStatus {
        let status = self.load(OBJ, source);
        assert_eq!(status.state, ScriptState::Running, "{status:?}");
        status
    }

    /// One tick, 100 ms after the last.
    fn tick(&mut self) -> Vec<Action> {
        self.advance(100)
    }

    fn advance(&mut self, ms: i64) -> Vec<Action> {
        self.now += ms;
        self.engine.tick(&self.world, self.now)
    }

    /// Ticks until `ms` have passed, collecting the actions.
    fn run_for(&mut self, ms: i64) -> Vec<Action> {
        let mut all = Vec::new();
        let end = self.now + ms;
        while self.now < end {
            all.extend(self.tick());
        }
        all
    }

    /// Joins a human called `name` at `position` and returns its id.
    fn join(&mut self, name: &str, position: Vec3) -> EntityId {
        self.join_kind(name, position, ClientKind::Human)
    }

    fn join_kind(&mut self, name: &str, position: Vec3, kind: ClientKind) -> EntityId {
        let request = JoinRequest {
            user_id: name.into(),
            name: name.to_owned(),
            kind,
            role: Role::Builder,
            appearance: Appearance::default(),
        };
        let (id, _) = self.world.join(request, self.now).expect("join");
        self.place(id, position);
        id
    }

    /// Moves an avatar to `position` at once.
    fn place(&mut self, id: EntityId, position: Vec3) {
        let command = Command::MoveTo { target: position, mode: MoveMode::Fly };
        self.world.apply(id, command, self.now).expect("move");
        self.world.tick(10_000.0, self.now);
        let at = self.world.avatar(id).expect("present").transform.position;
        assert!(at.distance(position) < 1e-3, "avatar at {at}, not {position}");
    }

    fn touch(&mut self, object: EntityId, avatar: EntityId) {
        let who = self.world.avatar(avatar).expect("present").clone();
        self.engine.touch(object, &who);
    }

    /// The avatar speaks in local chat.
    fn speak(&mut self, avatar: EntityId, text: &str) {
        let command =
            Command::Chat { channel: tv_world::ChatChannel::Local, text: text.to_owned() };
        let events = self.world.apply(avatar, command, self.now).expect("chat");
        for event in events {
            if let tv_world::EventKind::Chat(entry) = &event.kind {
                self.engine.heard(entry, &self.world);
                return;
            }
        }
        panic!("no chat event");
    }

    fn status(&self) -> ScriptStatus {
        self.engine.status(OBJ).expect("has a script")
    }

    fn queued(&self, object: EntityId) -> usize {
        self.engine.scripts[&object].queued()
    }
}

/// Everything the script said, in order.
fn said(actions: &[Action]) -> Vec<String> {
    actions
        .iter()
        .filter_map(|a| match a {
            Action::Say { text, .. } => Some(text.clone()),
            _ => None,
        })
        .collect()
}

/// Every object change, in order.
fn patches(actions: &[Action]) -> Vec<ObjectPatch> {
    actions
        .iter()
        .filter_map(|a| match a {
            Action::Update { patch, .. } => Some(patch.clone()),
            _ => None,
        })
        .collect()
}

/// The last stored data.
fn data(actions: &[Action]) -> Option<Vec<(String, Value)>> {
    actions.iter().rev().find_map(|a| match a {
        Action::DataChanged { data, .. } => Some(data.clone()),
        _ => None,
    })
}

fn statuses(actions: &[Action]) -> Vec<ScriptStatus> {
    actions
        .iter()
        .filter_map(|a| match a {
            Action::StatusChanged { status, .. } => Some(status.clone()),
            _ => None,
        })
        .collect()
}

/// Asserts the script failed, and returns its message and line.
fn failure(status: &ScriptStatus) -> (String, Option<u32>) {
    assert_eq!(status.state, ScriptState::Failed, "{status:?}");
    let error = status.error.clone().expect("an error");
    (error.message, error.line)
}

/// Runs `f` and asserts it took less than `limit`: nothing a script does
/// may hold up the world.
fn quick<R>(limit_ms: u64, f: impl FnOnce() -> R) -> R {
    let start = Instant::now();
    let result = f();
    let took = start.elapsed();
    assert!(took < Duration::from_millis(limit_ms), "took {took:?}");
    result
}

/// Loads `source` into `OBJ` of a fresh harness and returns what one tick
/// says.
fn say_once(source: &str) -> Vec<String> {
    let mut h = Harness::new();
    h.run(source);
    said(&h.tick())
}
