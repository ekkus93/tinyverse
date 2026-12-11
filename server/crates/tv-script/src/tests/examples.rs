//! The example scripts in `scripts/lua/`, loaded into the engine with the
//! default limits and driven through their events.

use super::*;
use tv_world::{Color, Material};

const DOOR: &str = include_str!("../../../../../scripts/lua/door.lua");
const LAMP: &str = include_str!("../../../../../scripts/lua/lamp.lua");
const CAMPFIRE: &str = include_str!("../../../../../scripts/lua/campfire.lua");
const CLOCK: &str = include_str!("../../../../../scripts/lua/clock.lua");
const COUNTER: &str = include_str!("../../../../../scripts/lua/counter.lua");

/// A world holding one object at `position`, with the default limits.
fn harness(position: Vec3) -> Harness {
    Harness::with(ScriptLimits::default(), vec![(OWNER, spec("thing", position))])
}

fn load_with(h: &mut Harness, source: &str, data: Vec<(String, Value)>) -> ScriptStatus {
    let status = h.engine.load(OBJ, source, data, &h.world, h.now);
    assert_eq!(status.state, ScriptState::Running, "{status:?}");
    status
}

fn texts(actions: &[Action]) -> Vec<String> {
    patches(actions).into_iter().filter_map(|p| p.text).collect()
}

#[test]
fn every_example_loads_and_starts_cleanly() {
    for (name, source) in [
        ("door", DOOR),
        ("lamp", LAMP),
        ("campfire", CAMPFIRE),
        ("clock", CLOCK),
        ("counter", COUNTER),
    ] {
        assert!(source.starts_with("-- "), "{name} starts with a comment header");
        let mut h = harness(Vec3::new(1.0, 1.0, 1.0));
        h.run(source);
        h.run_for(3000);
        assert_eq!(h.status().state, ScriptState::Running, "{name}: {:?}", h.status());
        assert_eq!(h.status().error, None, "{name}");
    }
}

#[test]
fn the_door_slides_open_and_closes_itself() {
    let mut h = harness(Vec3::new(2.0, 1.0, 0.0));
    let ana = h.join("Ana", Vec3::new(2.0, 0.0, 2.0));
    let status = load_with(&mut h, DOOR, Vec::new());
    assert!(status.handlers.touch && status.handlers.timer);
    let start = patches(&h.tick());
    assert_eq!(start.last().unwrap().solid, Some(true), "it starts closed");

    h.touch(OBJ, ana);
    let actions = h.tick();
    let opened = patches(&actions);
    assert_eq!(opened.len(), 1);
    assert_eq!(opened[0].position, Some(Vec3::new(3.0, 1.0, 0.0)));
    assert_eq!(opened[0].solid, Some(false));
    assert_eq!(data(&actions).unwrap(), [("open".to_owned(), Value::Bool(true))]);

    // Nothing happens for almost five seconds, then it closes.
    assert!(patches(&h.run_for(4800)).is_empty());
    let closed = patches(&h.run_for(300));
    assert_eq!(closed.len(), 1);
    assert_eq!(closed[0].position, Some(Vec3::new(2.0, 1.0, 0.0)));
    assert_eq!(closed[0].solid, Some(true));
}

#[test]
fn touching_an_open_door_closes_it_at_once() {
    let mut h = harness(Vec3::ZERO);
    let ana = h.join("Ana", Vec3::ZERO);
    load_with(&mut h, DOOR, Vec::new());
    h.tick();
    h.touch(OBJ, ana);
    h.tick();
    h.touch(OBJ, ana);
    let closed = patches(&h.tick());
    assert_eq!(closed[0].solid, Some(true));
    // And the timer was cancelled: it does not close again later.
    assert!(patches(&h.run_for(6000)).is_empty());
}

#[test]
fn a_door_left_open_when_the_world_stopped_goes_back_to_its_place() {
    // The world stopped while the door stood one metre aside.
    let mut h = harness(Vec3::new(3.0, 1.0, 0.0));
    load_with(&mut h, DOOR, vec![("open".to_owned(), Value::Bool(true))]);
    let back = patches(&h.tick());
    assert_eq!(back[0].position, Some(Vec3::new(2.0, 1.0, 0.0)));
    assert_eq!(back[0].solid, Some(true));
}

#[test]
fn the_lamp_switches_and_remembers() {
    let on_color = Color::new(1.0, 210.0 / 255.0, 127.0 / 255.0, 1.0);
    let mut h = harness(Vec3::ZERO);
    let ana = h.join("Ana", Vec3::ZERO);
    load_with(&mut h, LAMP, Vec::new());
    let start = patches(&h.tick());
    assert_eq!(start[0].material, Some(Material::Matte), "off at first");

    h.touch(OBJ, ana);
    let actions = h.tick();
    let on = patches(&actions);
    assert_eq!(on[0].material, Some(Material::Emissive));
    assert_eq!(on[0].color, Some(on_color));
    let saved = data(&actions).unwrap();
    assert_eq!(saved, [("on".to_owned(), Value::Bool(true))]);

    h.touch(OBJ, ana);
    assert_eq!(patches(&h.tick())[0].material, Some(Material::Matte));

    // Loaded again with what it saved, it starts on.
    let mut h = harness(Vec3::ZERO);
    load_with(&mut h, LAMP, saved);
    assert_eq!(patches(&h.tick())[0].material, Some(Material::Emissive));
}

#[test]
fn the_campfire_greets_people_who_come_near_once_a_minute() {
    let mut h = harness(Vec3::ZERO);
    let ana = h.join("Ana", Vec3::new(10.0, 0.0, 0.0));
    let bob = h.join("Bob", Vec3::new(30.0, 0.0, 0.0));
    let status = load_with(&mut h, CAMPFIRE, Vec::new());
    assert!(status.handlers.enter);
    assert!(said(&h.tick()).is_empty(), "nobody is near");

    h.place(ana, Vec3::new(3.0, 0.0, 0.0));
    let greeting = said(&h.tick());
    assert_eq!(greeting.len(), 1);
    assert!(greeting[0].contains("Ana"), "{greeting:?}");

    // Stepping away and back within the minute: no second greeting.
    h.place(ana, Vec3::new(8.0, 0.0, 0.0));
    h.tick();
    h.place(ana, Vec3::new(2.0, 0.0, 1.0));
    assert!(said(&h.run_for(1000)).is_empty());

    // Someone else is greeted.
    h.place(bob, Vec3::new(0.0, 0.0, 3.5));
    let greeting = said(&h.tick());
    assert!(greeting.len() == 1 && greeting[0].contains("Bob"), "{greeting:?}");

    // A minute later Ana is welcome again.
    h.place(ana, Vec3::new(8.0, 0.0, 0.0));
    h.run_for(60_000);
    h.place(ana, Vec3::new(1.0, 0.0, 0.0));
    let greeting = said(&h.tick());
    assert!(greeting.len() == 1 && greeting[0].contains("Ana"), "{greeting:?}");
}

#[test]
fn the_clock_shows_the_running_time_every_second() {
    let mut h = harness(Vec3::ZERO);
    h.advance(3_600_000 + 5 * 60_000 + 7_000);
    load_with(&mut h, CLOCK, Vec::new());
    assert_eq!(texts(&h.tick()), ["Running 1:05:07"]);
    let later = texts(&h.run_for(3000));
    assert_eq!(later, ["Running 1:05:08", "Running 1:05:09", "Running 1:05:10"]);
}

#[test]
fn the_counter_counts_touches_and_keeps_the_count() {
    let mut h = harness(Vec3::ZERO);
    let ana = h.join("Ana", Vec3::ZERO);
    // Bob arrives beside Ana (no two avatars share the spawn point) and stays there.
    let bob = h.join("Bob", Vec3::new(0.0, 0.0, -2.0));
    load_with(&mut h, COUNTER, Vec::new());
    assert_eq!(texts(&h.tick()), ["Pressed 0 times"]);

    h.touch(OBJ, ana);
    let actions = h.tick();
    assert_eq!(texts(&actions), ["Pressed once"]);
    assert_eq!(said(&actions), ["Ana pressed the button. That makes 1."]);

    h.touch(OBJ, bob);
    let actions = h.advance(1000);
    assert_eq!(texts(&actions), ["Pressed 2 times"]);
    assert_eq!(said(&actions), ["Bob pressed the button. That makes 2."]);
    let saved = data(&actions).unwrap();
    assert_eq!(saved, [("count".to_owned(), Value::Number(2.0))]);

    let mut h = harness(Vec3::ZERO);
    load_with(&mut h, COUNTER, saved);
    assert_eq!(texts(&h.tick()), ["Pressed 2 times"]);
}
