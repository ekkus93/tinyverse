//! Scripts of worn items (SPEC 19.6): `on_wear`, `on_take_off`, touch, and
//! the item seen at its wearer.

use super::*;
use crate::Handlers;
use tv_world::{AttachPoint, EventKind};

const HAT: &str = r#"
function on_wear(who) say("on " .. who.name .. " at " .. self.position[1]) end
function on_take_off(who) say("off " .. who.name) store.set("worn", false) end
function on_touch(who) say("touched by " .. who.name) end
"#;

/// A world where `Ana` (user and name) has taken the scripted object `OBJ`
/// into her inventory. Returns the harness, Ana's avatar and the item id.
fn with_item() -> (Harness, EntityId, EntityId) {
    let mut h = Harness::with(chatty(), vec![("Ana", spec("hat", Vec3::ZERO))]);
    let ana = h.join("Ana", Vec3::new(2.0, 0.0, 0.0));
    h.world.set_script_flags(OBJ, true, false).unwrap();
    let events = h.world.apply(ana, Command::InventoryTake { object_id: OBJ }, h.now).unwrap();
    let item = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        })
        .unwrap();
    (h, ana, item)
}

impl Harness {
    /// Wears `item` and, as the host does, loads its script and tells it.
    fn wear(&mut self, avatar: EntityId, item: EntityId, source: &str) -> ScriptStatus {
        let command = Command::InventoryWear { item_id: item, point: AttachPoint::Head };
        self.world.apply(avatar, command, self.now).expect("wear");
        let status = self.engine.load(item, source, Vec::new(), &self.world, self.now);
        let who = self.world.avatar(avatar).unwrap().clone();
        self.engine.wear(item, &who);
        status
    }

    /// Takes `item` off and, as the host does, runs its last event.
    fn take_off(&mut self, avatar: EntityId, item: EntityId) -> Vec<Action> {
        let who = self.world.avatar(avatar).unwrap().clone();
        self.world.apply(avatar, Command::InventoryTakeOff { item_id: item }, self.now).unwrap();
        self.engine.take_off(item, &who, &self.world, self.now)
    }
}

#[test]
fn on_wear_and_on_take_off_are_handlers() {
    let mut h = Harness::new();
    let status = h.run("function on_wear() end function on_take_off() end");
    assert_eq!(status.handlers, Handlers { wear: true, take_off: true, ..Handlers::default() });
}

#[test]
fn a_worn_script_hears_on_wear_at_its_wearer() {
    let (mut h, ana, item) = with_item();
    let status = h.wear(ana, item, HAT);
    assert_eq!(status.state, ScriptState::Running, "{status:?}");
    assert!(status.handlers.wear && status.handlers.touch);
    assert_eq!(said(&h.tick()), ["on Ana at 2.0"]);
}

#[test]
fn on_take_off_runs_at_once_and_the_script_is_gone() {
    let (mut h, ana, item) = with_item();
    h.wear(ana, item, HAT);
    h.tick();
    let actions = h.take_off(ana, item);
    assert_eq!(said(&actions), ["off Ana"]);
    assert_eq!(data(&actions), Some(vec![("worn".to_owned(), Value::Bool(false))]));
    assert!(h.engine.status(item).is_none(), "the script is unloaded");
    assert!(h.tick().is_empty());
    // A second take-off finds nothing to run.
    let who = h.world.avatar(ana).unwrap().clone();
    assert!(h.engine.take_off(item, &who, &h.world, h.now).is_empty());
}

#[test]
fn on_take_off_runs_when_the_wearer_has_left() {
    let (mut h, ana, item) = with_item();
    h.wear(ana, item, "function on_take_off(who) say('bye ' .. who.name .. ' ' .. self.name) end");
    h.tick();
    let who = h.world.avatar(ana).unwrap().clone();
    let name = h.world.inventory_item(item).unwrap().name.clone();
    h.world.leave(ana, h.now);
    assert!(h.world.script_subject(item).is_none());
    let actions = h.engine.take_off(item, &who, &h.world, h.now);
    assert_eq!(said(&actions), [format!("bye Ana {name}")]);
}

#[test]
fn a_touch_on_a_worn_item_reaches_its_script() {
    let (mut h, ana, item) = with_item();
    h.wear(ana, item, HAT);
    h.tick();
    let bo = h.join("Bo", Vec3::new(3.0, 0.0, 0.0));
    h.touch(item, bo);
    assert_eq!(said(&h.tick()), ["touched by Bo"]);
}

#[test]
fn a_worn_script_hears_chat_near_its_wearer() {
    let (mut h, ana, item) = with_item();
    h.wear(ana, item, "function on_chat(who, text) say(who.name .. ': ' .. text) end");
    h.tick();
    let bo = h.join("Bo", Vec3::new(4.0, 0.0, 0.0));
    h.speak(bo, "nice hat");
    assert_eq!(said(&h.tick()), ["Bo: nice hat"]);
}

#[test]
fn the_world_refuses_to_move_a_worn_item() {
    let (mut h, ana, item) = with_item();
    h.wear(
        ana,
        item,
        "function on_wear() self:set{ position = {1, 2, 3} } self:set{ color = '#ff0000' } end",
    );
    let actions = h.tick();
    let updates: Vec<_> = actions
        .iter()
        .filter_map(|a| match a {
            Action::Update { object, patch } => Some((*object, patch.clone())),
            _ => None,
        })
        .collect();
    assert_eq!(updates.len(), 2);
    assert!(h.world.script_update(item, updates[0].1.clone()).is_err(), "moving is refused");
    assert!(h.world.script_update(item, updates[1].1.clone()).is_ok(), "colour is not");
}

#[test]
fn a_script_of_an_item_that_is_not_worn_does_not_load() {
    let (mut h, _ana, item) = with_item();
    let status = h.engine.load(item, HAT, Vec::new(), &h.world, h.now);
    assert_eq!(status.state, ScriptState::Failed, "an unworn item is no subject");
    // And a worn script whose item is taken off without the host's call is
    // dropped at the next tick.
    let (mut h, ana, item) = with_item();
    h.wear(ana, item, HAT);
    h.world.apply(ana, Command::InventoryTakeOff { item_id: item }, h.now).unwrap();
    assert!(said(&h.tick()).is_empty());
    assert!(h.engine.status(item).is_none());
}
