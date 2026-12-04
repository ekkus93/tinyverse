//! AvatarState speed and bounds checks, MoveTo, Stop and the tick batch.

use super::*;
use crate::error::WorldError;
use crate::event::AvatarStateUpdate;
use crate::types::{Limits, ObjectPatch};
use crate::world::movement::speed;

/// Sends an AvatarState at `now` and says whether it was accepted.
fn report(w: &mut World, id: EntityId, position: Vec3, mode: MoveMode, now: i64) -> bool {
    let events = w.apply(id, Command::AvatarState(transform(position, mode)), now).unwrap();
    match events.as_slice() {
        [] => true,
        [Event { audience: Audience::Only(to), kind: EventKind::AvatarCorrection { .. } }]
            if *to == id =>
        {
            false
        }
        other => panic!("unexpected events {other:?}"),
    }
}

fn states(events: &[Event]) -> Vec<AvatarStateUpdate> {
    match events {
        [] => Vec::new(),
        [Event { audience: Audience::All, kind: EventKind::AvatarStates(updates) }] => {
            updates.clone()
        }
        other => panic!("unexpected tick events {other:?}"),
    }
}

fn moving(w: &mut World, id: EntityId, target: Vec3, mode: MoveMode) {
    let events = w.apply(id, Command::MoveTo { target, mode }, T0).unwrap();
    only_ack(&events, id);
}

// Speed-check arithmetic used below, derived from the default limits so the
// tests follow when the speeds are tuned. With walk 2, run 6, fly 16 m/s:
// * the main budget accrues at speed * 1.5: walk 3, run 9, fly 24 m/s;
// * falling accrues 60 m/s and rising 10 m/s;
// * a new avatar starts with 0.25 s worth of walking (0.75 m, down 15 m, up
//   2.5 m), whatever mode it switches to afterwards;
// * every budget is capped at 2 s worth (walk 6 m, down 120 m, up 20 m).

/// The default speed of `mode`, in m/s.
fn speed_of(mode: MoveMode) -> f32 {
    speed(&Limits::default(), mode)
}

/// The rate at which the main budget accrues in `mode`, in m/s.
fn rate(mode: MoveMode) -> f32 {
    speed_of(mode) * Limits::default().speed_tolerance
}

/// What a new avatar's main budget holds: 0.25 s of walking.
fn start() -> f32 {
    rate(MoveMode::Walk) * 0.25
}

/// The most the main budget can hold in `mode`: 2 s worth.
fn cap(mode: MoveMode) -> f32 {
    rate(mode) * 2.0
}

/// A fresh avatar that has just switched to `mode` with a stationary report
/// at T0, so its main budget is [`start`] and accrues at `mode`'s rate from now on.
fn fresh_in(mode: MoveMode, spawn_y: f32) -> (World, EntityId) {
    let (mut w, id) = high_world(spawn_y);
    assert!(report(&mut w, id, Vec3::new(0.0, spawn_y, 0.0), mode, T0));
    (w, id)
}

/// A world whose avatars spawn at the given height, so there is room to fall.
fn high_world(spawn_y: f32) -> (World, EntityId) {
    let mut w = world_with(|c| c.spawn_point = Vec3::new(0.0, spawn_y, 0.0));
    let id = join(&mut w, "a", Role::Visitor);
    (w, id)
}

/// Reports a path at a steady `speed` along +X every `step_ms`, ignoring
/// corrections, and returns the times (ms after `start`) of the corrections.
fn sustained(
    w: &mut World,
    id: EntityId,
    speed: f32,
    step_ms: i64,
    start: i64,
    ms: i64,
) -> Vec<i64> {
    let mut corrected = Vec::new();
    let origin = w.avatar(id).unwrap().transform.position;
    for t in (step_ms..=ms).step_by(step_ms as usize) {
        let position = origin + Vec3::X * (speed * t as f32 / 1000.0);
        if !report(w, id, position, MoveMode::Walk, start + t) {
            corrected.push(t);
        }
    }
    corrected
}

#[test]
fn legal_walk_run_and_fly_are_accepted() {
    // After one second: the start budget plus a second at the mode's rate.
    for mode in [MoveMode::Walk, MoveMode::Run, MoveMode::Fly] {
        let budget = start() + rate(mode);
        let (ok, too_far) = (budget - 0.1, budget + 0.1);
        let (mut w, id) = fresh_in(mode, 0.0);
        assert!(report(&mut w, id, Vec3::new(ok, 0.0, 0.0), mode, T0 + 1000), "{mode:?}");
        assert_eq!(w.avatar(id).unwrap().transform.position.x, ok);
        assert_eq!(w.avatar(id).unwrap().transform.move_mode, mode);
        let (mut w, id) = fresh_in(mode, 0.0);
        assert!(!report(&mut w, id, Vec3::new(too_far, 0.0, 0.0), mode, T0 + 1000), "{mode:?}");
    }
}

#[test]
fn uneven_reports_at_walking_speed_are_never_corrected() {
    // The logged case: a ~10 fps client walking a little over walk speed (it
    // was 4.1 m/s against 4), with jitter delivering reports alternately 60 ms
    // and 140 ms apart.
    let step = speed_of(MoveMode::Walk) * 1.025 / 10.0;
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    let (mut x, mut now) = (0.0, T0);
    for i in 0..100 {
        now += if i % 2 == 0 { 60 } else { 140 };
        x += step;
        assert!(report(&mut w, id, Vec3::new(x, 0.0, 0.0), MoveMode::Walk, now), "report {i}");
    }
    assert!(approx(w.avatar(id).unwrap().transform.position.x, x));
    assert!(approx(x, 100.0 * step));
    assert_eq!(now, T0 + 10_000);
}

#[test]
fn a_burst_after_a_stall_is_accepted_when_it_covers_legal_distance() {
    // Walking at walk speed, a step per 100 ms.
    let step = speed_of(MoveMode::Walk) / 10.0;
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    assert!(report(&mut w, id, Vec3::new(step, 0.0, 0.0), MoveMode::Walk, T0 + 100));
    // 500 ms of silence, then five reports within one millisecond covering
    // the distance walked meanwhile.
    let mut x = step;
    for i in 0..5 {
        x += step;
        assert!(report(&mut w, id, Vec3::new(x, 0.0, 0.0), MoveMode::Walk, T0 + 600 + i / 4));
    }
    // What is left is the start plus 0.6 s accrued, less six steps walked.
    let left = start() + 0.6 * rate(MoveMode::Walk) - 6.0 * step;
    assert!(!report(&mut w, id, Vec3::new(x + left + 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 601));
}

#[test]
fn time_that_does_not_move_forward_accrues_nothing() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    // The start budget to begin with; going back in time adds nothing.
    let s = start();
    assert!(report(&mut w, id, Vec3::new(0.5 * s, 0.0, 0.0), MoveMode::Walk, T0 - 5000));
    assert!(!report(&mut w, id, Vec3::new(1.2 * s, 0.0, 0.0), MoveMode::Walk, T0));
    assert!(report(&mut w, id, Vec3::new(s, 0.0, 0.0), MoveMode::Walk, T0));
    assert!(!report(&mut w, id, Vec3::new(s + 0.1, 0.0, 0.0), MoveMode::Walk, T0));
    // Time moving on again refills.
    let further = s + 0.05 * rate(MoveMode::Walk);
    assert!(report(&mut w, id, Vec3::new(further, 0.0, 0.0), MoveMode::Walk, T0 + 100));
}

#[test]
fn sustained_speeding_is_corrected_within_two_seconds_and_stays_corrected() {
    // Twice walking speed (4 m/s against 3 m/s tolerated) from a fresh avatar.
    let walk = speed_of(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    let corrected = sustained(&mut w, id, 2.0 * walk, 100, T0, 10_000);
    assert!(corrected[0] <= 2000, "first correction at {} ms", corrected[0]);
    // A client that ignores the corrections gets nowhere: every later report
    // is corrected and its accepted position stays put, where the budget ran
    // out: after 0.75 s, 1.5 s worth of walking from the start.
    assert_eq!(corrected.len(), 100 - corrected[0] as usize / 100 + 1);
    assert!(w.avatar(id).unwrap().transform.position.x < 1.75 * walk);

    // From a full allowance after a long idle gap, twice the tolerated speed.
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    let corrected = sustained(&mut w, id, 2.0 * rate(MoveMode::Walk), 100, T0 + 60_000, 10_000);
    assert!(corrected[0] <= 2000, "first correction at {} ms", corrected[0]);
    assert!(corrected.len() > 80);
}

#[test]
fn a_teleport_is_corrected_at_once_even_after_a_long_idle_gap() {
    for wait in [0, 100, 60_000] {
        let mut w = world();
        let id = join(&mut w, "a", Role::Visitor);
        assert!(!report(&mut w, id, Vec3::new(50.0, 0.0, 0.0), MoveMode::Walk, T0 + wait));
        assert!(!report(&mut w, id, Vec3::new(0.0, 0.0, 50.0), MoveMode::Fly, T0 + wait));
        assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::ZERO);
    }
}

#[test]
fn a_long_idle_gap_allows_at_most_two_seconds_of_travel() {
    // 2 s * 3 m/s = 6 m, however long the avatar stood still.
    let later = T0 + 60_000;
    let cap = cap(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    assert!(report(&mut w, id, Vec3::new(cap - 0.1, 0.0, 0.0), MoveMode::Walk, later));
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    assert!(!report(&mut w, id, Vec3::new(cap + 0.5, 0.0, 0.0), MoveMode::Walk, later));
}

#[test]
fn switching_from_fly_to_walk_does_not_carry_the_allowance() {
    // Two idle seconds in Fly mode, confirmed by a stationary Fly report,
    // fill 48 m; walking from there may keep only 6 m.
    let cap = cap(MoveMode::Walk);
    for (x, accepted) in [(cap + 0.5, false), (cap - 0.1, true)] {
        let (mut w, id) = fresh_in(MoveMode::Fly, 0.0);
        assert!(report(&mut w, id, Vec3::ZERO, MoveMode::Fly, T0 + 2000));
        let walked = report(&mut w, id, Vec3::new(x, 0.0, 0.0), MoveMode::Walk, T0 + 2000);
        assert_eq!(walked, accepted, "{x} m");
    }

    // The interval in which the mode changed accrues at the slower rate: one
    // second of Walk then a switch to Fly earns 0.75 + 3 m, not 0.75 + 24 m.
    let walked = start() + rate(MoveMode::Walk);
    let (mut w, id) = fresh_in(MoveMode::Walk, 0.0);
    assert!(!report(&mut w, id, Vec3::new(walked + 0.5, 0.0, 0.0), MoveMode::Fly, T0 + 1000));
    let (mut w, id) = fresh_in(MoveMode::Walk, 0.0);
    let x = walked - 0.1;
    assert!(report(&mut w, id, Vec3::new(x, 0.0, 0.0), MoveMode::Fly, T0 + 1000));
    // From then on Fly accrues at its own rate.
    let x = x + rate(MoveMode::Fly) - 0.1;
    assert!(report(&mut w, id, Vec3::new(x, 0.0, 0.0), MoveMode::Fly, T0 + 2000));
}

#[test]
fn a_correction_caps_the_allowance_at_a_quarter_second() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    // 3.75 m available after a second, but a metre more is too far ...
    let saved = start() + rate(MoveMode::Walk);
    assert!(!report(&mut w, id, Vec3::new(saved + 1.0, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
    // ... and the correction leaves the start budget, not what was saved up.
    let s = start();
    assert!(!report(&mut w, id, Vec3::new(s + 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
    assert!(report(&mut w, id, Vec3::new(s - 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
}

#[test]
fn walking_falls_are_accepted_up_to_free_fall_speed() {
    // 20 m at 30 m/s, reported every 100 ms (3 m per report).
    let (mut w, id) = high_world(30.0);
    let mut y = 30.0;
    let mut now = T0;
    while y > 10.0 {
        y = (y - 3.0f32).max(10.0);
        now += 100;
        assert!(report(&mut w, id, Vec3::new(0.0, y, 0.0), MoveMode::Walk, now), "y = {y}");
    }
    assert_eq!(w.avatar(id).unwrap().transform.position.y, 10.0);

    // A steady 59 m/s fall for three seconds, in Run mode.
    let (mut w, id) = fresh_in(MoveMode::Run, 250.0);
    for i in 1..=30 {
        let y = 250.0 - 5.9 * i as f32;
        assert!(report(&mut w, id, Vec3::new(0.0, y, 0.0), MoveMode::Run, T0 + i * 100), "{i}");
    }

    // A steady 80 m/s fall is faster than free fall allows (60 m/s, no
    // tolerance) and is caught within two seconds.
    let (mut w, id) = high_world(250.0);
    let caught = (1..=30).find(|i| {
        let y = 250.0 - 8.0 * *i as f32;
        !report(&mut w, id, Vec3::new(0.0, y, 0.0), MoveMode::Walk, T0 + i * 100)
    });
    assert!(caught.is_some_and(|i| i <= 20), "caught at report {caught:?}");
}

#[test]
fn jumps_are_accepted_but_fast_rises_are_not() {
    // A 1.2 m jump at 5 m/s, up then down again.
    let (mut w, id) = high_world(0.0);
    assert!(report(&mut w, id, Vec3::new(0.0, 0.6, 0.0), MoveMode::Walk, T0 + 120));
    assert!(report(&mut w, id, Vec3::new(0.0, 1.2, 0.0), MoveMode::Walk, T0 + 240));
    assert!(report(&mut w, id, Vec3::new(0.0, 0.6, 0.0), MoveMode::Walk, T0 + 360));
    assert!(report(&mut w, id, Vec3::new(0.0, 0.0, 0.0), MoveMode::Walk, T0 + 480));

    for mode in [MoveMode::Walk, MoveMode::Run] {
        // A steady 9.9 m/s rise for three seconds is fine ...
        let (mut w, id) = fresh_in(mode, 0.0);
        for i in 1..=30 {
            let y = 0.99 * i as f32;
            assert!(report(&mut w, id, Vec3::new(0.0, y, 0.0), mode, T0 + i * 100), "{i}");
        }
        // ... but a steady 15 m/s rise exceeds the fixed 10 m/s limit and is
        // caught within a second.
        let (mut w, id) = fresh_in(mode, 0.0);
        let caught = (1..=20).find(|i| {
            let y = 1.5 * *i as f32;
            !report(&mut w, id, Vec3::new(0.0, y, 0.0), mode, T0 + i * 100)
        });
        assert!(caught.is_some_and(|i| i <= 10), "{mode:?} caught at report {caught:?}");
    }
}

#[test]
fn horizontal_limits_are_unchanged_while_falling() {
    for mode in [MoveMode::Walk, MoveMode::Run] {
        let budget = start() + rate(mode);
        let (ok, too_far) = (budget - 0.1, budget + 0.1);
        let (mut w, id) = fresh_in(mode, 100.0);
        // Falling 50 m in the same second does not use up any horizontal budget ...
        assert!(report(&mut w, id, Vec3::new(ok, 50.0, 0.0), mode, T0 + 1000));
        // ... nor does it add any.
        let (mut w, id) = fresh_in(mode, 100.0);
        assert!(!report(&mut w, id, Vec3::new(0.0, 50.0, too_far), mode, T0 + 1000));
    }
}

#[test]
fn a_long_gap_caps_each_component_at_two_seconds() {
    let later = T0 + 60_000;
    let cap = cap(MoveMode::Walk);
    let cases = [
        // Falling: 2 s * 60 m/s = 120 m.
        (200.0, Vec3::new(0.0, 81.0, 0.0), Vec3::new(0.0, 79.0, 0.0)),
        // Rising: 2 s * 10 m/s = 20 m.
        (0.0, Vec3::new(0.0, 19.0, 0.0), Vec3::new(0.0, 21.0, 0.0)),
        // Horizontal: 2 s * 3 m/s = 6 m, even combined with a fall.
        (200.0, Vec3::new(cap - 0.1, 150.0, 0.0), Vec3::new(cap + 0.5, 150.0, 0.0)),
    ];
    for (spawn_y, ok, too_far) in cases {
        let (mut w, id) = high_world(spawn_y);
        assert!(report(&mut w, id, ok, MoveMode::Walk, later), "{ok}");
        let (mut w, id) = high_world(spawn_y);
        assert!(!report(&mut w, id, too_far, MoveMode::Walk, later), "{too_far}");
    }
}

#[test]
fn flying_is_still_judged_in_three_dimensions() {
    // fly 16 m/s * 1.5 = 24 m per second along any direction, plus the start.
    let budget = start() + rate(MoveMode::Fly);
    let diagonal = |length: f32| {
        let d = length / 3f32.sqrt();
        Vec3::new(d, 100.0 + d, d)
    };
    let (mut w, id) = fresh_in(MoveMode::Fly, 100.0);
    assert!(!report(&mut w, id, diagonal(budget + 0.2), MoveMode::Fly, T0 + 1000));
    let (mut w, id) = fresh_in(MoveMode::Fly, 100.0);
    assert!(report(&mut w, id, diagonal(budget - 0.2), MoveMode::Fly, T0 + 1000));
    // No free-fall allowance: dropping 30 m in a second while flying is too fast ...
    let (mut w, id) = fresh_in(MoveMode::Fly, 100.0);
    assert!(!report(&mut w, id, Vec3::new(0.0, 70.0, 0.0), MoveMode::Fly, T0 + 1000));
    // ... but climbing the whole budget is fine, beyond the walking rise limit.
    let (mut w, id) = fresh_in(MoveMode::Fly, 100.0);
    let up = Vec3::new(0.0, 100.0 + budget - 0.1, 0.0);
    assert!(report(&mut w, id, up, MoveMode::Fly, T0 + 1000));
    // `d` along each axis is 1.04 times a walker's one-second budget in 3D:
    // more than the start a fresh flyer has, but fine for a walker after one
    // second (0.85 of the budget across, and well within the rise limit).
    let d = 0.6 * (start() + rate(MoveMode::Walk));
    let (mut w, id) = fresh_in(MoveMode::Fly, 0.0);
    assert!(!report(&mut w, id, Vec3::splat(d), MoveMode::Fly, T0));
    let (mut w, id) = fresh_in(MoveMode::Walk, 0.0);
    assert!(report(&mut w, id, Vec3::splat(d), MoveMode::Walk, T0 + 1000));
}

#[test]
fn too_fast_is_corrected_to_the_last_accepted_state() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    assert!(report(&mut w, id, Vec3::new(1.0, 0.0, 0.0), MoveMode::Walk, T0 + 500));
    w.tick(0.05, T0 + 500);
    let accepted = w.avatar(id).unwrap().transform.clone();

    let events = w
        .apply(
            id,
            Command::AvatarState(transform(Vec3::new(50.0, 0.0, 0.0), MoveMode::Walk)),
            T0 + 1500,
        )
        .unwrap();
    assert_eq!(
        events,
        vec![Event::new(
            Audience::Only(id),
            EventKind::AvatarCorrection { transform: accepted.clone(), reason: "too fast".into() }
        )]
    );
    assert_eq!(w.avatar(id).unwrap().transform, accepted);
    assert!(w.tick(0.05, T0 + 1500).is_empty());
}

#[test]
fn a_server_driven_move_restarts_the_allowance() {
    // Standing still for a long time fills the cap; a MoveTo step replaces
    // that with a fresh start budget.
    let s = start();
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(0.05, T0 + 60_000);
    let x = w.avatar(id).unwrap().transform.position.x;
    assert!(!report(&mut w, id, Vec3::new(x + s + 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 60_000));
    // So does Stop.
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    only_ack(&w.apply(id, Command::Stop, T0 + 60_000).unwrap(), id);
    assert!(!report(&mut w, id, Vec3::new(s + 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 60_000));
    assert!(report(&mut w, id, Vec3::new(s - 0.1, 0.0, 0.0), MoveMode::Walk, T0 + 60_000));
}
#[test]
fn out_of_bounds_is_corrected() {
    // Within half the start budget of the edge, which is all a correction
    // leaves.
    let spawn_x = 10.0 - 0.5 * start();
    let mut w = world_with(|c| {
        c.bounds_min = Vec3::new(-10.0, -1.0, -10.0);
        c.bounds_max = Vec3::new(10.0, 10.0, 10.0);
        c.spawn_point = Vec3::new(spawn_x, 0.0, 0.0);
    });
    let id = join(&mut w, "a", Role::Visitor);
    let events = w
        .apply(
            id,
            Command::AvatarState(transform(Vec3::new(10.5, 0.0, 0.0), MoveMode::Walk)),
            T0 + 1000,
        )
        .unwrap();
    assert!(matches!(
        &events[..],
        [Event { audience: Audience::Only(to), kind: EventKind::AvatarCorrection { reason, transform } }]
            if *to == id && reason == "out of bounds" && transform.position.x == spawn_x
    ));
    // The boundary itself is inside.
    assert!(report(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
}

#[test]
fn non_finite_state_is_an_error_and_changes_nothing() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    let before = w.avatar(id).unwrap().clone();
    let mut bad = vec![
        transform(Vec3::new(f32::NAN, 0.0, 0.0), MoveMode::Walk),
        transform(Vec3::ZERO, MoveMode::Walk),
        transform(Vec3::ZERO, MoveMode::Walk),
    ];
    bad[1].yaw = f32::INFINITY;
    bad[2].velocity = Vec3::new(0.0, f32::NEG_INFINITY, 0.0);
    for t in bad {
        assert!(matches!(
            w.apply(id, Command::AvatarState(t), T0 + 1000),
            Err(WorldError::InvalidArgument(_))
        ));
    }
    assert_eq!(w.avatar(id).unwrap(), &before);
}

#[test]
fn accepted_state_is_reported_once_on_the_next_tick_as_client_driven() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    let other = join(&mut w, "b", Role::Visitor);
    assert!(w.tick(0.05, T0).is_empty(), "joining is not a transform change");

    let mut t = transform(Vec3::new(1.0, 0.0, 1.0), MoveMode::Run);
    t.yaw = 45.0;
    t.velocity = Vec3::new(3.0, 0.0, 3.0);
    t.animation = "x".repeat(40);
    assert!(w.apply(id, Command::AvatarState(t.clone()), T0 + 500).unwrap().is_empty());
    t.animation = "x".repeat(32);
    assert_eq!(w.avatar(id).unwrap().transform, t);

    let updates = states(&w.tick(0.05, T0 + 550));
    assert_eq!(updates, vec![AvatarStateUpdate { id, transform: t.clone(), server_driven: false }]);
    assert!(w.tick(0.05, T0 + 600).is_empty());
    // An unchanged heartbeat is not broadcast.
    w.apply(id, Command::AvatarState(t), T0 + 1500).unwrap();
    assert!(w.tick(0.05, T0 + 1550).is_empty());
    let _ = other;
}

#[test]
fn tick_batches_every_changed_avatar_in_id_order() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Visitor);
    let b = join(&mut w, "b", Role::Visitor);
    let c = join(&mut w, "c", Role::Visitor);
    for id in [c, a, b] {
        assert!(report(&mut w, id, Vec3::new(1.0, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
    }
    w.leave(b, T0 + 1000);
    let ids: Vec<_> = states(&w.tick(0.05, T0 + 1000)).iter().map(|u| u.id).collect();
    assert_eq!(ids, vec![a, c]);
}

#[test]
fn move_to_validates_target() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    assert!(matches!(
        w.apply(
            id,
            Command::MoveTo { target: Vec3::new(500.0, 0.0, 0.0), mode: MoveMode::Walk },
            T0
        ),
        Err(WorldError::OutOfBounds(_))
    ));
    assert!(matches!(
        w.apply(
            id,
            Command::MoveTo { target: Vec3::new(0.0, 1000.0, 0.0), mode: MoveMode::Fly },
            T0
        ),
        Err(WorldError::OutOfBounds(_))
    ));
    assert!(matches!(
        w.apply(
            id,
            Command::MoveTo { target: Vec3::new(0.0, f32::NAN, 0.0), mode: MoveMode::Walk },
            T0
        ),
        Err(WorldError::InvalidArgument(_))
    ));
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
    assert!(w.tick(1.0, T0 + 1000).is_empty());
}

#[test]
fn walking_move_to_advances_at_walk_speed_on_the_ground_and_arrives() {
    let walk = speed_of(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    // 2.5 s away; target.y is ignored for walking, even far out of bounds.
    moving(&mut w, id, Vec3::new(2.5 * walk, 9999.0, 0.0), MoveMode::Walk);

    let updates = states(&w.tick(0.5, T0 + 500));
    assert_eq!(updates.len(), 1);
    let u = &updates[0];
    assert!(u.server_driven);
    assert!(approx_vec(u.transform.position, Vec3::new(0.5 * walk, 0.0, 0.0)));
    assert!(approx_vec(u.transform.velocity, Vec3::new(walk, 0.0, 0.0)));
    assert!(approx(u.transform.yaw, 90.0), "facing +X is yaw 90");
    assert_eq!(u.transform.animation, "walk");
    assert_eq!(u.transform.move_mode, MoveMode::Walk);

    for i in 1..=3 {
        let p = states(&w.tick(0.5, T0 + 500 + i * 500))[0].transform.position;
        assert!(approx(p.x, 0.5 * walk * (1 + i) as f32));
    }
    // 2 s done, 0.5 s left; a 1 s tick would overshoot, so it lands exactly.
    let last = states(&w.tick(1.0, T0 + 3000));
    let t = &last[0].transform;
    assert_eq!(t.position, Vec3::new(2.5 * walk, 0.0, 0.0));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "idle");
    assert!(last[0].server_driven);
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
    assert!(w.tick(1.0, T0 + 4000).is_empty());
}

#[test]
fn running_and_flying_move_to() {
    let run = speed_of(MoveMode::Run);
    let fly = speed_of(MoveMode::Fly);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(0.0, 0.0, -20.0), MoveMode::Run);
    let t = states(&w.tick(1.0, T0 + 1000))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(0.0, 0.0, -run)));
    assert!(approx(t.yaw, 180.0));
    assert_eq!(t.animation, "run");
    assert_eq!(t.move_mode, MoveMode::Run);

    // Fly in 3D: straight up keeps the heading.
    moving(&mut w, id, Vec3::new(0.0, 40.0, -run), MoveMode::Fly);
    let t = states(&w.tick(1.0, T0 + 2000))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(0.0, fly, -run)));
    assert!(approx_vec(t.velocity, Vec3::new(0.0, fly, 0.0)));
    assert!(approx(t.yaw, 180.0));
    assert_eq!(t.animation, "fly");
    assert_eq!(t.move_mode, MoveMode::Fly);

    // Walking from up there comes down to the ground at 10 m/s, here to a
    // point less than a second's walk away.
    let x = -0.75 * speed_of(MoveMode::Walk);
    moving(&mut w, id, Vec3::new(x, 0.0, -run), MoveMode::Walk);
    let t = states(&w.tick(1.0, T0 + 3000))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(x, fly - 10.0, -run)));
    assert!(approx(t.yaw, 270.0), "facing -X is yaw 270");
    let t = states(&w.tick(1.0, T0 + 4000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(x, 0.0, -run));
    assert_eq!(t.animation, "idle");
}

#[test]
fn walking_move_to_from_the_air_reaches_the_ground() {
    let walk = speed_of(MoveMode::Walk);
    let mut w = world_with(|c| c.spawn_point = Vec3::new(0.0, 5.0, 0.0));
    let id = join(&mut w, "a", Role::Visitor);
    // 2 s away; target.y is ignored; ground level is used instead.
    moving(&mut w, id, Vec3::new(2.0 * walk, 5.0, 0.0), MoveMode::Walk);

    // 0.1 s: 0.1 s forward, 1 m down; still well above ground, so "fall".
    let u = states(&w.tick(0.1, T0 + 100))[0].clone();
    assert!(u.server_driven);
    assert!(approx_vec(u.transform.position, Vec3::new(0.1 * walk, 4.0, 0.0)));
    assert!(approx_vec(u.transform.velocity, Vec3::new(walk, -10.0, 0.0)));
    assert_eq!(u.transform.animation, "fall");
    assert!(approx(u.transform.yaw, 90.0));

    // After 0.45 s in total it is 0.5 m up: no longer "fall".
    let t = states(&w.tick(0.35, T0 + 450))[0].transform.clone();
    assert!(approx(t.position.y, 0.5));
    assert_eq!(t.animation, "walk");

    // On the ground the vertical velocity is gone; walking continues.
    let t = states(&w.tick(0.1, T0 + 550))[0].transform.clone();
    assert_eq!(t.position.y, 0.0);
    assert!(approx_vec(t.velocity, Vec3::new(walk, 0.0, 0.0)));
    assert_eq!(t.animation, "walk");

    let t = states(&w.tick(2.0, T0 + 2550))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(2.0 * walk, 0.0, 0.0));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "idle");
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
}

#[test]
fn a_short_hop_from_high_up_keeps_descending_before_arriving() {
    let mut w = world_with(|c| c.spawn_point = Vec3::new(0.0, 30.0, 0.0));
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(0.0, 0.0, 1.0), MoveMode::Run);

    // Horizontally there after the first tick, but 20 m still to fall.
    let t = states(&w.tick(1.0, T0 + 1000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(0.0, 20.0, 1.0));
    assert_eq!(t.velocity, Vec3::new(0.0, -10.0, 0.0));
    assert_eq!(t.animation, "fall");
    assert!(w.avatars.get(&id).unwrap().move_to.is_some());

    let t = states(&w.tick(1.0, T0 + 2000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(0.0, 10.0, 1.0));
    assert!(w.avatars.get(&id).unwrap().move_to.is_some());

    let t = states(&w.tick(1.0, T0 + 3000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(0.0, 0.0, 1.0));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "idle");
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
    assert!(w.tick(1.0, T0 + 4000).is_empty());
}

#[test]
fn walking_move_to_from_below_ground_rises_to_it() {
    let walk = speed_of(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    // Joining puts it on the ground; it got below somehow.
    place(&mut w, id, Vec3::new(0.0, -2.0, 0.0), 0.0);
    // A second's walk away.
    moving(&mut w, id, Vec3::new(walk, -2.0, 0.0), MoveMode::Walk);
    let t = states(&w.tick(0.1, T0 + 100))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(0.1 * walk, -1.0, 0.0)));
    assert!(approx_vec(t.velocity, Vec3::new(walk, 10.0, 0.0)));
    assert_eq!(t.animation, "walk", "below ground is not falling");
    let t = states(&w.tick(0.1, T0 + 200))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(0.2 * walk, 0.0, 0.0)));
    assert!(approx_vec(t.velocity, Vec3::new(walk, 0.0, 0.0)));
    let t = states(&w.tick(1.0, T0 + 1200))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(walk, 0.0, 0.0));
    assert_eq!(t.animation, "idle");
}

#[test]
fn ground_level_is_clamped_into_the_bounds() {
    let mut w = world_with(|c| {
        c.bounds_min = Vec3::new(-50.0, 10.0, -50.0);
        c.bounds_max = Vec3::new(50.0, 100.0, 50.0);
        c.spawn_point = Vec3::new(0.0, 20.0, 0.0);
    });
    let id = join(&mut w, "a", Role::Visitor);
    assert_eq!(w.ground().at(0.0, 0.0), 10.0);
    moving(&mut w, id, Vec3::new(1.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(1.0, T0 + 1000);
    assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::new(1.0, 10.0, 0.0));
    let w = world_with(|c| c.bounds_max.y = -5.0);
    assert_eq!(w.ground().at(0.0, 0.0), -5.0);
}

#[test]
fn walking_target_bounds_use_ground_level() {
    // Bounds that exclude the avatar's current height but include y = 0.
    let mut w = world_with(|c| c.bounds_max.y = 10.0);
    let id = join(&mut w, "a", Role::Visitor);
    place(&mut w, id, Vec3::new(0.0, 50.0, 0.0), 0.0);
    moving(&mut w, id, Vec3::new(3.0, 50.0, 0.0), MoveMode::Walk);
    // Flying to the same point is out of bounds.
    assert!(matches!(
        w.apply(id, Command::MoveTo { target: Vec3::new(3.0, 50.0, 0.0), mode: MoveMode::Fly }, T0),
        Err(WorldError::OutOfBounds(_))
    ));
}

#[test]
fn a_flight_that_ends_in_the_air_hovers_and_one_that_lands_stands() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    // Arriving above the ground: the hint stays "fly", so clients draw a hover.
    moving(&mut w, id, Vec3::new(0.0, 8.0, 0.0), MoveMode::Fly);
    let t = states(&w.tick(1.0, T0 + 1000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(0.0, 8.0, 0.0));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "fly");

    // Stopped half way up: the same.
    moving(&mut w, id, Vec3::new(0.0, 40.0, 0.0), MoveMode::Fly);
    w.tick(0.5, T0 + 1500);
    only_ack(&w.apply(id, Command::Stop, T0 + 1500).unwrap(), id);
    let t = states(&w.tick(0.5, T0 + 2000))[0].transform.clone();
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "fly");

    // Flying down to the ground: standing.
    moving(&mut w, id, Vec3::new(0.0, 0.0, 0.0), MoveMode::Fly);
    let t = states(&w.tick(5.0, T0 + 7000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(0.0, 0.0, 0.0));
    assert_eq!(t.animation, "idle");
}

#[test]
fn stop_during_the_descent_leaves_the_avatar_in_the_air() {
    let mut w = world_with(|c| c.spawn_point = Vec3::new(0.0, 30.0, 0.0));
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(1.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(1.0, T0 + 1000);
    only_ack(&w.apply(id, Command::Stop, T0 + 1000).unwrap(), id);
    let t = states(&w.tick(1.0, T0 + 2000))[0].transform.clone();
    assert_eq!(t.position, Vec3::new(1.0, 20.0, 0.0));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "idle");
    assert!(w.tick(1.0, T0 + 3000).is_empty());
    assert_eq!(w.avatar(id).unwrap().transform.position.y, 20.0);
}

#[test]
fn move_to_the_current_position_arrives_at_once() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::ZERO, MoveMode::Walk);
    assert!(w.tick(0.05, T0 + 50).is_empty(), "nothing changed");
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
}

#[test]
fn stop_halts_where_the_avatar_is() {
    let walk = speed_of(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(0.5, T0 + 500);
    only_ack(&w.apply(id, Command::Stop, T0 + 600).unwrap(), id);
    let updates = states(&w.tick(0.5, T0 + 1000));
    let t = &updates[0].transform;
    assert!(updates[0].server_driven);
    assert!(approx_vec(t.position, Vec3::new(0.5 * walk, 0.0, 0.0)));
    assert_eq!(t.velocity, Vec3::ZERO);
    assert_eq!(t.animation, "idle");
    assert!(w.tick(0.5, T0 + 1500).is_empty());

    // Stop without a MoveTo is a no-op that is still answered.
    only_ack(&w.apply(id, Command::Stop, T0 + 1600).unwrap(), id);
    assert!(w.tick(0.5, T0 + 2000).is_empty());
}

#[test]
fn a_new_move_to_replaces_the_old_one() {
    let half = 0.5 * speed_of(MoveMode::Walk);
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(0.5, T0 + 500);
    // Now at x = half; turn to walk along +Z.
    moving(&mut w, id, Vec3::new(half, 0.0, 10.0), MoveMode::Walk);
    let t = states(&w.tick(0.5, T0 + 1000))[0].transform.clone();
    assert!(approx_vec(t.position, Vec3::new(half, 0.0, half)));
    assert!(approx(t.yaw, 0.0));
}

#[test]
fn avatar_state_cancels_move_to_and_is_checked_from_the_moved_position() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(20.0, 0.0, 0.0), MoveMode::Walk);
    w.tick(1.0, T0 + 1000);
    // A second's walk along now. The server-driven move left a fresh start
    // budget at T0 + 1000; 0.1 s later that plus 0.1 s accrued is allowed.
    let x = w.avatar(id).unwrap().transform.position.x;
    assert!(approx(x, speed_of(MoveMode::Walk)));
    let allowed = start() + 0.1 * rate(MoveMode::Walk);
    let too_far = Vec3::new(x + allowed + 0.4, 0.0, 0.0);
    assert!(!report(&mut w, id, too_far, MoveMode::Walk, T0 + 1100));
    // A rejected report leaves the MoveTo running.
    assert!(w.avatars.get(&id).unwrap().move_to.is_some());
    let accepted = Vec3::new(x + 0.5 * start(), 0.0, 0.0);
    assert!(report(&mut w, id, accepted, MoveMode::Walk, T0 + 1100));
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
    let updates = states(&w.tick(1.0, T0 + 2000));
    assert_eq!(updates[0].transform.position, accepted);
    assert!(!updates[0].server_driven);
}

#[test]
fn tick_ignores_bad_dt() {
    let mut w = world();
    let id = join(&mut w, "a", Role::Visitor);
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    for dt in [f32::NAN, -1.0, f32::INFINITY] {
        w.tick(dt, T0 + 100);
        assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::ZERO);
    }
}

// ---------------------------------------------------------------- obstacles

/// A solid wall 0.2 m thick, 3 m high and 4 m wide, across the x axis at `x`.
fn wall_at(x: f32) -> ObjectSpec {
    ObjectSpec {
        position: Vec3::new(x, 1.5, 0.0),
        scale: Vec3::new(0.2, 3.0, 4.0),
        ..ObjectSpec::default()
    }
}

/// Ticks half a second at a time until the avatar has stopped; returns its
/// last state.
fn walk_until_stopped(w: &mut World, id: EntityId) -> AvatarStateUpdate {
    let mut last = None;
    for i in 1..=40 {
        let updates = states(&w.tick(0.5, T0 + i * 500));
        if let Some(u) = updates.into_iter().find(|u| u.id == id) {
            last = Some(u);
        }
        if w.avatars.get(&id).unwrap().move_to.is_none() {
            break;
        }
    }
    assert!(w.avatars.get(&id).unwrap().move_to.is_none(), "still moving after 20 s");
    last.expect("a state")
}

#[test]
fn a_walk_goes_round_a_wall_and_arrives() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    create(&mut w, id, wall_at(3.0));
    moving(&mut w, id, Vec3::new(6.0, 0.0, 0.0), MoveMode::Walk);
    // The wall runs from z = -2 to 2: the walk passes one of its ends.
    let mut widest = 0.0f32;
    let mut end = None;
    for i in 1..=60 {
        for u in states(&w.tick(0.25, T0 + i * 250)) {
            widest = widest.max(u.transform.position.z.abs());
            end = Some(u);
        }
        if w.avatars.get(&id).unwrap().move_to.is_none() {
            break;
        }
    }
    let end = end.expect("states");
    assert_eq!(end.transform.position, Vec3::new(6.0, 0.0, 0.0), "arrives");
    assert_eq!(end.transform.velocity, Vec3::ZERO);
    assert_eq!(end.transform.animation, "idle");
    assert!(widest > 2.0, "went round the end of the wall, out to |z| = {widest}");
}

#[test]
fn a_walk_with_nowhere_to_go_ends_at_once_and_sends_a_state() {
    // Boxed in by four walls 0.35 m from its middle. Whoever waits for the move (an agent's
    // move_to tool) needs a state to see that it ended.
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    for (x, z, sx, sz) in [
        (-0.45, 0.0, 0.2, 1.1),
        (0.45, 0.0, 0.2, 1.1),
        (0.0, -0.45, 1.1, 0.2),
        (0.0, 0.45, 1.1, 0.2),
    ] {
        let spec = ObjectSpec {
            position: Vec3::new(x, 1.5, z),
            scale: Vec3::new(sx, 3.0, sz),
            ..ObjectSpec::default()
        };
        create(&mut w, id, spec);
    }
    states(&w.tick(0.05, T0));
    moving(&mut w, id, Vec3::new(6.0, 0.0, 0.0), MoveMode::Walk);
    let updates = states(&w.tick(0.05, T0 + 50));
    assert_eq!(updates.len(), 1);
    assert_eq!(updates[0].transform.position, Vec3::ZERO, "it did not move");
    assert_eq!(updates[0].transform.velocity, Vec3::ZERO);
    assert!(w.avatars.get(&id).unwrap().move_to.is_none());
}

#[test]
fn objects_built_or_changed_during_a_walk_are_seen() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    moving(&mut w, id, Vec3::new(8.0, 0.0, 0.0), MoveMode::Walk);
    states(&w.tick(0.5, T0 + 500));
    // Built in its way after it set off.
    let wall = create(&mut w, id, wall_at(4.0));
    let end = walk_until_stopped(&mut w, id);
    assert!(end.transform.position.x < 3.7, "stopped at {}", end.transform.position);

    // Opened (no longer solid, as a scripted door does): the next walk goes through.
    let open = ObjectPatch { solid: Some(false), ..ObjectPatch::default() };
    w.apply(id, Command::ObjectUpdate { id: wall, patch: open }, T0).unwrap();
    moving(&mut w, id, Vec3::new(8.0, 0.0, 0.0), MoveMode::Walk);
    let end = walk_until_stopped(&mut w, id);
    assert_eq!(end.transform.position, Vec3::new(8.0, 0.0, 0.0));

    // Deleted after being made solid again: gone, so no longer in the way back.
    let shut = ObjectPatch { solid: Some(true), ..ObjectPatch::default() };
    w.apply(id, Command::ObjectUpdate { id: wall, patch: shut }, T0).unwrap();
    w.apply(id, Command::ObjectDelete { id: wall }, T0).unwrap();
    moving(&mut w, id, Vec3::ZERO, MoveMode::Walk);
    assert_eq!(walk_until_stopped(&mut w, id).transform.position, Vec3::ZERO);
}

/// Ticks a quarter of a second at a time until the avatar's move ends;
/// returns every position it was sent at, the last one last.
fn track(w: &mut World, id: EntityId, from_ms: i64) -> Vec<Vec3> {
    let mut path = Vec::new();
    for i in 1..=200 {
        for u in states(&w.tick(0.25, from_ms + i * 250)) {
            if u.id == id {
                path.push(u.transform.position);
            }
        }
        if w.avatars.get(&id).unwrap().move_to.is_none() {
            return path;
        }
    }
    panic!("still moving after 50 s");
}

#[test]
fn a_flight_goes_over_a_wall_in_its_way() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    create(&mut w, id, wall_at(3.0));
    // Over it when high enough: straight.
    moving(&mut w, id, Vec3::new(0.0, 5.0, 0.0), MoveMode::Fly);
    track(&mut w, id, T0);
    moving(&mut w, id, Vec3::new(6.0, 5.0, 0.0), MoveMode::Fly);
    assert_eq!(*track(&mut w, id, T0 + 60_000).last().unwrap(), Vec3::new(6.0, 5.0, 0.0));
    // Low down, the wall (3 m high) is in the way: up over it and down again.
    moving(&mut w, id, Vec3::new(6.0, 1.0, 0.0), MoveMode::Fly);
    track(&mut w, id, T0 + 120_000);
    moving(&mut w, id, Vec3::new(0.0, 1.0, 0.0), MoveMode::Fly);
    let path = track(&mut w, id, T0 + 180_000);
    assert_eq!(*path.last().unwrap(), Vec3::new(0.0, 1.0, 0.0), "arrives");
    let highest = path.iter().map(|p| p.y).fold(f32::MIN, f32::max);
    assert!(highest > 3.0, "over the wall: up to {highest}");
    assert_eq!(w.avatar(id).unwrap().transform.animation, "fly", "hovers there");
}

#[test]
fn one_long_tick_follows_a_planned_way_round_its_corners() {
    // Up, across over a 3 m wall, and down, all within one tick: the tick goes on through the
    // legs, and the check for obstacles follows them rather than cutting the corners.
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    create(&mut w, id, wall_at(3.0));
    moving(&mut w, id, Vec3::new(0.0, 1.0, 0.0), MoveMode::Fly);
    track(&mut w, id, T0);
    moving(&mut w, id, Vec3::new(6.0, 1.0, 0.0), MoveMode::Fly);
    let end = states(&w.tick(60.0, T0 + 120_000));
    assert_eq!(end.len(), 1);
    assert_eq!(end[0].transform.position, Vec3::new(6.0, 1.0, 0.0));
    assert!(w.avatars.get(&id).unwrap().move_to.is_none(), "arrived in the one tick");
}

#[test]
fn a_flight_to_below_a_roof_goes_round_its_edge() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    let roof = ObjectSpec {
        position: Vec3::new(8.0, 5.0, 0.0),
        scale: Vec3::new(4.0, 0.2, 4.0),
        ..ObjectSpec::default()
    };
    create(&mut w, id, roof);
    moving(&mut w, id, Vec3::new(8.0, 10.0, 0.0), MoveMode::Fly);
    track(&mut w, id, T0);
    // Straight down is through the roof (x from 6 to 10, z from -2 to 2, at y = 5).
    moving(&mut w, id, Vec3::new(8.0, 0.0, 0.0), MoveMode::Fly);
    let path = track(&mut w, id, T0 + 60_000);
    assert_eq!(*path.last().unwrap(), Vec3::new(8.0, 0.0, 0.0), "arrives under it");
    for p in &path {
        let over_roof = (p.x - 8.0).abs() < 2.0 && p.z.abs() < 2.0;
        // The body (0.4 to 1.8 m above the feet) never cuts through the roof's 4.9 to 5.1.
        assert!(!over_roof || p.y + 0.4 > 5.1 || p.y + 1.8 < 4.9, "through the roof at {p}");
    }
}

#[test]
fn a_flight_is_stopped_by_a_wall_built_after_it_set_off() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    moving(&mut w, id, Vec3::new(0.0, 1.0, 0.0), MoveMode::Fly);
    track(&mut w, id, T0);
    moving(&mut w, id, Vec3::new(10.0, 1.0, 0.0), MoveMode::Fly);
    states(&w.tick(0.05, T0 + 60_050));
    create(&mut w, id, wall_at(6.0));
    let end = *track(&mut w, id, T0 + 60_100).last().unwrap();
    // The flight was planned straight; the wall's near face is at x = 5.9.
    assert!(end.x > 5.0 && end.x < 5.9 - 0.29, "stopped at {end}");
}

// ---------------------------------------------------------------- floors

/// A stage 1 m high (x from 4 to 8, z from -2 to 2) with three 0.25 m steps
/// up to its side at z = 2.
fn stage_with_steps(w: &mut World, builder: EntityId) {
    let stage = ObjectSpec {
        position: Vec3::new(6.0, 0.5, 0.0),
        scale: Vec3::new(4.0, 1.0, 4.0),
        ..ObjectSpec::default()
    };
    create(w, builder, stage);
    for (h, z) in [(0.75f32, 2.3f32), (0.5, 2.9), (0.25, 3.5)] {
        let step = ObjectSpec {
            position: Vec3::new(6.0, h / 2.0, z),
            scale: Vec3::new(1.2, h, 0.6),
            ..ObjectSpec::default()
        };
        create(w, builder, step);
    }
}

#[test]
fn a_walk_climbs_steps_onto_a_stage_and_stands_on_it() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    stage_with_steps(&mut w, id);
    // The stage's edge is 1 m high, too high to step onto: the walk goes round by the steps.
    moving(&mut w, id, Vec3::new(6.0, 0.0, 0.0), MoveMode::Walk);
    let end = walk_until_stopped(&mut w, id);
    assert_eq!(end.transform.position, Vec3::new(6.0, 1.0, 0.0), "on the stage");
    assert_eq!(end.transform.animation, "idle");
}

#[test]
fn walking_off_a_stage_comes_down_to_the_ground() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    stage_with_steps(&mut w, id);
    moving(&mut w, id, Vec3::new(6.0, 0.0, 0.0), MoveMode::Walk);
    walk_until_stopped(&mut w, id);
    // Off the far edge, straight down to the ground: 1 m, so it shows "fall" on the way.
    moving(&mut w, id, Vec3::new(10.0, 0.0, 0.0), MoveMode::Walk);
    let mut animations = Vec::new();
    for i in 1..=200 {
        for u in states(&w.tick(0.02, T0 + 100_000 + i * 20)) {
            animations.push(u.transform.animation.clone());
        }
        if w.avatars.get(&id).unwrap().move_to.is_none() {
            break;
        }
    }
    assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::new(10.0, 0.0, 0.0));
    assert!(animations.iter().any(|a| a == "fall"), "{animations:?}");
}

#[test]
fn a_walk_goes_up_a_ramp() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    // A wedge 4 m long rising 1 m, high at its back (-z, at z = 8) and low at its front (z = 12).
    let ramp = ObjectSpec {
        shape: crate::types::Shape::Wedge,
        position: Vec3::new(0.0, 0.5, 10.0),
        scale: Vec3::new(2.0, 1.0, 4.0),
        ..ObjectSpec::default()
    };
    create(&mut w, id, ramp);
    moving(&mut w, id, Vec3::new(0.0, 0.0, 13.0), MoveMode::Walk);
    walk_until_stopped(&mut w, id);
    moving(&mut w, id, Vec3::new(0.0, 0.0, 8.5), MoveMode::Walk);
    let end = walk_until_stopped(&mut w, id);
    // At z = 8.5 the slope's top is at 0.5 + (10 - 8.5) / 4 = 0.875 m.
    assert!((end.transform.position.y - 0.875).abs() < 0.01, "{}", end.transform.position);
}

// ---------------------------------------------------------------- reports through objects

#[test]
fn a_report_through_a_wall_is_corrected_and_one_beside_it_is_not() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    create(&mut w, id, wall_at(1.5));
    // Up to the wall's face (x = 1.4), stopping 0.3 m short as a client does: accepted.
    assert!(report(&mut w, id, Vec3::new(0.5, 0.0, 0.0), MoveMode::Walk, T0 + 500));
    assert!(report(&mut w, id, Vec3::new(1.1, 0.0, 0.0), MoveMode::Walk, T0 + 1000));
    // Through it, at walking speed: corrected back to where it was.
    let events = w
        .apply(
            id,
            Command::AvatarState(transform(Vec3::new(1.9, 0.0, 0.0), MoveMode::Walk)),
            T0 + 1500,
        )
        .unwrap();
    match events.as_slice() {
        [Event { kind: EventKind::AvatarCorrection { transform, reason }, .. }] => {
            assert_eq!(reason, "through an object");
            assert_eq!(transform.position, Vec3::new(1.1, 0.0, 0.0));
        }
        other => panic!("expected a correction, got {other:?}"),
    }
    assert_eq!(w.avatar(id).unwrap().transform.position, Vec3::new(1.1, 0.0, 0.0));
    // Round its end instead (the wall runs from z = -2 to 2): accepted.
    let round = [(1.1, -1.0), (1.1, -2.4), (2.0, -2.4), (2.0, -1.0), (2.0, 0.0)];
    for (i, (x, z)) in round.into_iter().enumerate() {
        let t = T0 + 2500 + i as i64 * 1000;
        assert!(report(&mut w, id, Vec3::new(x, 0.0, z), MoveMode::Walk, t), "to ({x}, {z})");
    }
}

/// Reports positions from `from` to `to` in 0.2 m steps a fifth of a second
/// apart (1 m/s); returns the reason of the first correction, if any.
fn walk_reports(
    w: &mut World,
    id: EntityId,
    from: Vec3,
    to: Vec3,
    start_ms: i64,
) -> Option<String> {
    let steps = ((to - from).length() / 0.2).ceil().max(1.0) as i64;
    for i in 1..=steps {
        let p = from.lerp(to, i as f32 / steps as f32);
        let events = w
            .apply(id, Command::AvatarState(transform(p, MoveMode::Walk)), start_ms + i * 200)
            .unwrap();
        for e in events {
            if let EventKind::AvatarCorrection { reason, .. } = e.kind {
                return Some(reason);
            }
        }
    }
    None
}

#[test]
fn walking_off_a_chair_through_its_back_is_allowed() {
    // The tea party's rocking chair: a seat, and a back 0.3 m behind its middle. Seated, the client's
    // controller already overlaps the back, and the client walks through it when the player walks
    // backwards off the chair.
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    let seat = ObjectSpec {
        position: Vec3::new(0.0, 0.42, 2.0),
        scale: Vec3::new(0.5, 0.06, 0.48),
        seat: true,
        ..ObjectSpec::default()
    };
    let back = ObjectSpec {
        position: Vec3::new(0.0, 0.82, 1.7),
        scale: Vec3::new(0.5, 0.8, 0.06),
        ..ObjectSpec::default()
    };
    let seat = create(&mut w, id, seat);
    create(&mut w, id, back);
    w.apply(id, Command::Sit { id: seat }, T0).unwrap();
    let on = w.avatar(id).unwrap().transform.position;
    let off = Vec3::new(0.0, 0.0, 1.0);
    assert_eq!(walk_reports(&mut w, id, on, off, T0 + 1000), None);
    assert_eq!(w.avatar(id).unwrap().transform.position, off);
}

#[test]
fn walking_up_to_a_wall_gives_no_way_through_it() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    create(&mut w, id, wall_at(1.5));
    // Right up against its face (x = 1.4): touching, as a client could be.
    assert_eq!(walk_reports(&mut w, id, Vec3::ZERO, Vec3::new(1.12, 0.0, 0.0), T0 + 1000), None);
    assert_eq!(
        walk_reports(&mut w, id, Vec3::new(1.12, 0.0, 0.0), Vec3::new(2.5, 0.0, 0.0), T0 + 5000),
        Some("through an object".to_owned())
    );
}

#[test]
fn a_player_may_walk_out_of_something_built_round_it() {
    let mut w = world();
    let id = join(&mut w, "b", Role::Builder);
    assert_eq!(walk_reports(&mut w, id, Vec3::ZERO, Vec3::new(4.0, 0.0, 0.0), T0 + 1000), None);
    // A box 2 m across, built round where the player stands.
    let block = ObjectSpec {
        position: Vec3::new(4.0, 1.0, 0.0),
        scale: Vec3::new(2.0, 2.0, 2.0),
        ..ObjectSpec::default()
    };
    create(&mut w, id, block);
    assert_eq!(
        walk_reports(&mut w, id, Vec3::new(4.0, 0.0, 0.0), Vec3::new(8.0, 0.0, 0.0), T0 + 5000),
        None
    );
    // Once out, back in is not allowed.
    assert_eq!(
        walk_reports(&mut w, id, Vec3::new(8.0, 0.0, 0.0), Vec3::new(4.0, 0.0, 0.0), T0 + 10_000),
        Some("through an object".to_owned())
    );
}
