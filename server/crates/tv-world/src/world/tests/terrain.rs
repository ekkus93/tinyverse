//! Terrain under server-driven moves (SPEC 23.2): standing on it, walking up
//! and down it, going round what is too steep, and flying over it.

use std::sync::Arc;

use super::*;
use crate::event::AvatarStateUpdate;
use crate::terrain::Terrain;

/// A world whose ground is `n` by `n` heights over a 64 m square, the height at each sample given by `f(x, z)`.
fn hilly(n: usize, f: impl Fn(f32, f32) -> f32) -> World {
    let size = 64.0;
    let s = size / (n - 1) as f32;
    let heights = (0..n * n)
        .map(|k| f(-size / 2.0 + (k % n) as f32 * s, -size / 2.0 + (k / n) as f32 * s))
        .collect();
    let terrain = Terrain::new("hills", n, size, heights).expect("terrain");
    world_with(|c| {
        c.ground_size = size;
        c.terrain = Some(Arc::new(terrain));
    })
}

/// A ramp rising 0.3 m per metre along +x (about 17 degrees), flat at y = 0 for x <= 0.
fn ramp() -> World {
    hilly(65, |x, _| (x * 0.3).max(0.0))
}

/// Ticks a quarter second at a time until the avatar stops; returns every state it sent, in order.
fn until_stopped(w: &mut World, id: EntityId) -> Vec<AvatarStateUpdate> {
    let mut seen = Vec::new();
    for i in 1..=200 {
        let events = w.tick(0.25, T0 + i * 250);
        for e in events {
            if let EventKind::AvatarStates(updates) = e.kind {
                seen.extend(updates.into_iter().filter(|u| u.id == id));
            }
        }
        if w.avatars.get(&id).unwrap().move_to.is_none() {
            return seen;
        }
    }
    panic!("still moving after 50 s");
}

fn move_to(w: &mut World, id: EntityId, target: Vec3, mode: MoveMode) {
    let events = w.apply(id, Command::MoveTo { target, mode }, T0).expect("move");
    only_ack(&events, id);
}

#[test]
fn a_new_avatar_stands_on_the_terrain_at_the_spawn_point() {
    let mut w = hilly(65, |_, _| 2.5);
    let id = join(&mut w, "a", Role::Visitor);
    assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::new(0.0, 2.5, 0.0));
}

#[test]
fn a_walk_goes_up_a_slope_and_ends_on_the_ground() {
    let mut w = ramp();
    let id = join_agent(&mut w, "a", Role::Visitor);
    move_to(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    let seen = until_stopped(&mut w, id);
    let end = seen.last().expect("states").transform.clone();
    assert!(
        approx_vec(end.position, Vec3::new(10.0, 3.0, 0.0)),
        "on the slope's surface: {:?}",
        end.position
    );
    assert_eq!(end.animation, "idle");
    // On the way, always on the surface, never in it or above it.
    for u in &seen {
        let p = u.transform.position;
        assert!((p.y - (p.x * 0.3).max(0.0)).abs() < 0.05, "off the ground at {p:?}");
    }
}

#[test]
fn a_walk_comes_down_a_slope() {
    let mut w = ramp();
    let id = join_agent(&mut w, "a", Role::Visitor);
    place(&mut w, id, Vec3::new(10.0, 3.0, 0.0), 0.0);
    move_to(&mut w, id, Vec3::new(-2.0, 5.0, 0.0), MoveMode::Walk);
    let end = until_stopped(&mut w, id).last().expect("states").transform.clone();
    assert!(approx_vec(end.position, Vec3::new(-2.0, 0.0, 0.0)), "at the foot: {:?}", end.position);
}

#[test]
fn a_walk_goes_round_terrain_too_steep_to_climb() {
    // A block 6 m high, 2 m deep and 6 m wide stands across the way: its sides rise 6 m in a metre.
    let mut w =
        hilly(65, |x, z| if (4.0..=6.0).contains(&x) && z.abs() <= 3.0 { 6.0 } else { 0.0 });
    let id = join_agent(&mut w, "a", Role::Visitor);
    move_to(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    let seen = until_stopped(&mut w, id);
    let end = seen.last().expect("states").transform.position;
    assert!(approx_vec(end, Vec3::new(10.0, 0.0, 0.0)), "arrives: {end:?}");
    let widest = seen.iter().map(|u| u.transform.position.z.abs()).fold(0.0, f32::max);
    assert!(widest > 3.0, "went round the block's end, widest {widest}");
    assert!(seen.iter().all(|u| u.transform.position.y < 0.5), "never climbed it");
}

#[test]
fn a_walk_stops_short_of_a_cliff_it_cannot_get_round() {
    // A cliff 5 m high across the whole ground at x = 4.
    let mut w = hilly(65, |x, _| if x >= 4.0 { 5.0 } else { 0.0 });
    let id = join_agent(&mut w, "a", Role::Visitor);
    move_to(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    let end = until_stopped(&mut w, id).last().expect("states").transform.position;
    assert!(end.x < 4.0 && end.y < 0.5, "stays below the cliff: {end:?}");
}

#[test]
fn a_flight_goes_over_a_hill_and_never_into_it() {
    // A ridge 12 m high across the whole ground, between the start and the target.
    let ridge = |x: f32, _: f32| if (6.0..=14.0).contains(&x) { 12.0 } else { 0.0 };
    let mut w = hilly(65, ridge);
    let id = join_agent(&mut w, "a", Role::Visitor);
    place(&mut w, id, Vec3::new(0.0, 1.0, 0.0), 0.0);
    move_to(&mut w, id, Vec3::new(20.0, 1.0, 0.0), MoveMode::Fly);
    let seen = until_stopped(&mut w, id);
    let end = seen.last().expect("states").transform.position;
    assert!(approx_vec(end, Vec3::new(20.0, 1.0, 0.0)), "arrives: {end:?}");
    let ground = w.ground();
    for u in &seen {
        let p = u.transform.position;
        assert!(p.y >= ground.at(p.x, p.z) - 0.05, "into the hill at {p:?}");
    }
    assert!(seen.iter().any(|u| u.transform.position.y > 12.0), "went over the top");
}

#[test]
fn a_flight_to_a_point_under_the_ground_ends_on_it() {
    let mut w = hilly(65, |_, _| 3.0);
    let id = join_agent(&mut w, "a", Role::Visitor);
    move_to(&mut w, id, Vec3::new(4.0, 0.0, 0.0), MoveMode::Fly);
    let end = until_stopped(&mut w, id).last().expect("states").transform.clone();
    assert!(
        approx_vec(end.position, Vec3::new(4.0, 3.0, 0.0)),
        "on the ground: {:?}",
        end.position
    );
    assert_eq!(end.animation, "idle", "landed, not hovering");
}

#[test]
fn objects_on_the_terrain_are_still_floors() {
    // A box 0.3 m high on a slope: walking over it steps up onto it.
    let mut w = ramp();
    let id = join_agent(&mut w, "b", Role::Builder);
    let top = (5.0f32 * 0.3) + 0.3;
    let spec = ObjectSpec {
        position: Vec3::new(5.0, top - 0.5, 0.0),
        scale: Vec3::new(2.0, 1.0, 2.0),
        solid: true,
        ..ObjectSpec::default()
    };
    create(&mut w, id, spec);
    move_to(&mut w, id, Vec3::new(5.0, 0.0, 0.0), MoveMode::Walk);
    let end = until_stopped(&mut w, id).last().expect("states").transform.position;
    assert!(approx(end.y, top), "on the box at {end:?}");
}
