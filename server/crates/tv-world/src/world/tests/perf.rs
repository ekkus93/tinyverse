//! A full world stays fast. The bounds are generous so the test also passes
//! in unoptimised builds on a slow machine.

use std::time::{Duration, Instant};

use super::*;
use crate::error::WorldError;

#[test]
fn ten_thousand_objects_observe_and_tick_stay_fast() {
    let mut w = world();
    let builder = join(&mut w, "b", Role::Builder);
    let max = w.config().limits.max_objects;
    assert_eq!(max, 10_000);

    let started = Instant::now();
    for i in 0..max {
        // A 100 x 100 grid, 2 m apart, centred on the origin.
        let x = (i % 100) as f32 * 2.0 - 99.0;
        let z = (i / 100) as f32 * 2.0 - 99.0;
        w.apply(builder, Command::ObjectCreate(spec_at(Vec3::new(x, 0.5, z))), T0).unwrap();
    }
    let creates = started.elapsed();
    eprintln!("perf: {max} creates took {creates:?}");
    assert!(creates < Duration::from_secs(10));
    assert_eq!(w.object_count(), max);
    assert!(matches!(
        w.apply(builder, Command::ObjectCreate(ObjectSpec::default()), T0),
        Err(WorldError::LimitExceeded(_))
    ));

    // A crowd, half of them walking somewhere.
    for i in 0..15 {
        let id = join(&mut w, &format!("u{i}"), Role::Visitor);
        if i % 2 == 0 {
            w.apply(
                id,
                Command::MoveTo { target: Vec3::new(100.0, 0.0, i as f32), mode: MoveMode::Run },
                T0,
            )
            .unwrap();
        }
    }

    let runs = 100;
    let started = Instant::now();
    for _ in 0..runs {
        let events = w.apply(builder, Command::Observe { radius: 100.0 }, T0).unwrap();
        let EventKind::Observation(o) = &events[0].kind else {
            panic!("expected Observation");
        };
        assert!(o.truncated);
        assert_eq!(o.objects.len(), w.config().limits.max_observed);
    }
    let per_observe = started.elapsed() / runs;
    eprintln!("perf: observe took {per_observe:?}");
    assert!(per_observe < Duration::from_millis(50), "observe took {per_observe:?}");

    let ticks = 1000;
    let started = Instant::now();
    for i in 0..ticks {
        w.tick(0.05, T0 + i * 50);
    }
    let per_tick = started.elapsed() / ticks as u32;
    eprintln!("perf: tick took {per_tick:?}");
    assert!(per_tick < Duration::from_millis(1), "tick took {per_tick:?}");

    avatar_reports_stay_cheap(&w, T0 + ticks * 50);
}

/// The most frequent command: every client reports its avatar many times a
/// second. Each visitor steps to and fro between the objects, through
/// `apply` and through the old code (L1a: the cost the draft adds), best of
/// three runs each on a fresh copy.
fn avatar_reports_stay_cheap(w: &World, now: i64) {
    let mut base = w.clone();
    let visitors: Vec<EntityId> =
        base.avatars().into_iter().filter(|a| a.role == Role::Visitor).map(|a| a.id).collect();
    for (i, id) in visitors.iter().enumerate() {
        // Between the objects, which stand on odd coordinates.
        place(&mut base, *id, Vec3::new(i as f32 * 2.0 - 14.0, 0.0, 0.0), 0.0);
    }
    let rounds = 200;
    let reports = |w: &mut World, legacy: bool| -> (Duration, Vec<usize>) {
        let mut results = Vec::new();
        let started = Instant::now();
        for r in 0..rounds {
            let now = now + 1_000 + r * 100;
            for (i, id) in visitors.iter().enumerate() {
                let x = i as f32 * 2.0 - 14.0 + (r % 2) as f32 * 0.1;
                let command =
                    Command::AvatarState(transform(Vec3::new(x, 0.0, 0.0), MoveMode::Walk));
                let got = if legacy {
                    w.legacy_apply(*id, command, now)
                } else {
                    w.apply(*id, command, now)
                };
                results.push(got.expect("a report").len());
            }
        }
        (started.elapsed() / (rounds as u32 * visitors.len() as u32), results)
    };
    let (mut legacy, mut new) = (Duration::MAX, Duration::MAX);
    for _ in 0..3 {
        let (took, expected) = reports(&mut base.clone(), true);
        legacy = legacy.min(took);
        let (took, got) = reports(&mut base.clone(), false);
        new = new.min(took);
        assert_eq!(got, expected);
    }
    eprintln!("perf: avatar report took {new:?} (old code {legacy:?})");
    assert!(new < Duration::from_millis(1), "avatar report took {new:?}");
}
