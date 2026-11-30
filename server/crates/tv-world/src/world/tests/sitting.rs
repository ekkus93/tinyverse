//! Sitting (SPEC 15.2): who may sit where, where a seated avatar goes, what
//! stands it up again, and how it is reported.

use super::*;
use crate::error::WorldError;
use crate::event::AvatarStateUpdate;
use crate::types::{Avatar, Object, ObjectPatch, Observation, Shape};

/// A chair seat: a 0.5 x 0.1 x 0.5 box whose top is at y = 0.5, at (x, z).
fn chair_spec(x: f32, z: f32) -> ObjectSpec {
    ObjectSpec {
        name: "Chair".into(),
        position: Vec3::new(x, 0.45, z),
        scale: Vec3::new(0.5, 0.1, 0.5),
        seat: true,
        ..ObjectSpec::default()
    }
}

/// A world with a builder "b" at the origin and a chair 2 m ahead of it.
fn with_chair() -> (World, EntityId, EntityId) {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let chair = create(&mut w, b, chair_spec(0.0, 2.0));
    (w, b, chair)
}

fn sit(w: &mut World, actor: EntityId, seat: EntityId) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::Sit { id: seat }, T0)
}

fn sat(seat: EntityId, by: &Avatar) -> Event {
    Event::new(Audience::Host, EventKind::AvatarSat { seat, by: Box::new(by.clone()) })
}

fn stood(seat: EntityId, by: &Avatar) -> Event {
    Event::new(Audience::Host, EventKind::AvatarStood { seat, by: Box::new(by.clone()) })
}

fn ack_of(actor: EntityId) -> Event {
    Event::new(Audience::Only(actor), EventKind::Ack)
}

fn avatar(w: &World, id: EntityId) -> Avatar {
    w.avatar(id).expect("present").clone()
}

fn states(w: &mut World) -> Vec<AvatarStateUpdate> {
    match w.tick(0.05, T0).as_slice() {
        [] => Vec::new(),
        [Event { audience: Audience::All, kind: EventKind::AvatarStates(updates) }] => {
            updates.clone()
        }
        other => panic!("unexpected tick events {other:?}"),
    }
}

fn report(w: &mut World, id: EntityId, t: AvatarTransform, now: i64) -> Vec<Event> {
    w.apply(id, Command::AvatarState(t), now).expect("a valid report")
}

fn is_invalid(err: &WorldError) -> bool {
    matches!(err, WorldError::InvalidArgument(_))
}

/// The seated transform on a chair whose top centre is `point`.
fn seated(point: Vec3, yaw: f32, seat: EntityId) -> AvatarTransform {
    AvatarTransform {
        position: point,
        yaw,
        velocity: Vec3::ZERO,
        move_mode: MoveMode::Walk,
        animation: "sit".into(),
        seated_on: Some(seat),
    }
}

fn observe(w: &mut World, id: EntityId) -> Observation {
    match &w.apply(id, Command::Observe { radius: 0.0 }, T0).unwrap()[0].kind {
        EventKind::Observation(o) => (**o).clone(),
        other => panic!("expected Observation, got {other:?}"),
    }
}

fn objects(w: &World) -> Vec<Object> {
    w.objects().into_iter().cloned().collect()
}

// --- sitting down ---

#[test]
fn sitting_places_the_avatar_on_the_seat() {
    let (mut w, b, chair) = with_chair();
    let before = avatar(&w, b);
    let events = sit(&mut w, b, chair).unwrap();
    let after = avatar(&w, b);
    assert_eq!(after.transform, seated(Vec3::new(0.0, 0.5, 2.0), 0.0, chair));
    assert_eq!(events, vec![ack_of(b), sat(chair, &after)]);
    assert_eq!(after.transform.seated_on, Some(chair));
    assert_ne!(before.transform, after.transform);
    assert_eq!(w.occupant(chair).map(|a| a.id), Some(b));

    // Announced once, at the next tick, as a server-driven entry so that the
    // sitter's own client hears it too.
    assert_eq!(
        states(&mut w),
        vec![AvatarStateUpdate { id: b, transform: after.transform.clone(), server_driven: true }]
    );
    assert!(states(&mut w).is_empty());
}

#[test]
fn any_role_may_sit() {
    let (mut w, _, chair) = with_chair();
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();
    assert_eq!(avatar(&w, v).transform.seated_on, Some(chair));
}

#[test]
fn the_avatar_faces_the_way_the_seat_faces() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let cases = [
        (Quat::IDENTITY, 0.0),
        (Quat::from_rotation_y(90f32.to_radians()), 90.0),
        (Quat::from_rotation_y(180f32.to_radians()), 180.0),
        (Quat::from_rotation_y(-90f32.to_radians()), 270.0),
        // Tilted: only the yaw counts.
        (Quat::from_rotation_y(45f32.to_radians()) * Quat::from_rotation_x(0.3), 45.0),
        // Forward straight up: the right axis decides.
        (
            Quat::from_rotation_y(90f32.to_radians()) * Quat::from_rotation_x(-90f32.to_radians()),
            90.0,
        ),
    ];
    for (rotation, yaw) in cases {
        let id = create(&mut w, b, ObjectSpec { rotation, ..chair_spec(1.0, 1.0) });
        sit(&mut w, b, id).unwrap();
        let got = avatar(&w, b).transform.yaw;
        assert!(approx(got, yaw), "{rotation:?}: yaw {got}, expected {yaw}");
    }
}

#[test]
fn the_seat_point_is_the_top_of_the_object() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let bench = create(
        &mut w,
        b,
        ObjectSpec {
            position: Vec3::new(1.0, 2.0, 3.0),
            scale: Vec3::new(2.0, 0.6, 0.5),
            seat: true,
            ..Default::default()
        },
    );
    sit(&mut w, b, bench).unwrap();
    assert!(approx_vec(avatar(&w, b).transform.position, Vec3::new(1.0, 2.3, 3.0)));

    // Tilted: the top straight above the centre, measured on the object's
    // box. A log lying on its side is 0.4 m thick, whatever its y scale.
    let log = create(
        &mut w,
        b,
        ObjectSpec {
            shape: Shape::Cylinder,
            position: Vec3::new(1.0, 0.2, 2.0),
            rotation: Quat::from_rotation_z(90f32.to_radians()),
            scale: Vec3::new(0.4, 1.6, 0.4),
            seat: true,
            ..Default::default()
        },
    );
    sit(&mut w, b, log).unwrap();
    assert!(approx_vec(avatar(&w, b).transform.position, Vec3::new(1.0, 0.4, 2.0)));
    // A board reclined by 14 degrees: a little more than half its thickness.
    let lounger = create(
        &mut w,
        b,
        ObjectSpec {
            position: Vec3::new(1.0, 0.25, 2.0),
            rotation: Quat::from_rotation_x(14f32.to_radians()),
            scale: Vec3::new(0.65, 0.08, 1.6),
            seat: true,
            ..Default::default()
        },
    );
    sit(&mut w, b, lounger).unwrap();
    let y = avatar(&w, b).transform.position.y;
    assert!(approx(y, 0.25 + 0.04 / 14f32.to_radians().cos()), "{y}");

    // A plane has no thickness: its seat point is its centre.
    let rug = create(
        &mut w,
        b,
        ObjectSpec {
            shape: Shape::Plane,
            position: Vec3::new(1.0, 0.0, 1.0),
            scale: Vec3::new(2.0, 1.0, 2.0),
            seat: true,
            ..Default::default()
        },
    );
    sit(&mut w, b, rug).unwrap();
    assert!(approx_vec(avatar(&w, b).transform.position, Vec3::new(1.0, 0.0, 1.0)));
}

#[test]
fn sitting_is_refused_for_what_is_not_a_free_seat_in_reach() {
    let (mut w, b, chair) = with_chair();
    let box_id = create(&mut w, b, spec_at(Vec3::new(1.0, 0.5, 0.0)));
    let far = create(&mut w, b, chair_spec(0.0, 12.0));
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();

    let before = (objects(&w), avatar(&w, b), avatar(&w, v));
    assert!(matches!(sit(&mut w, b, 999), Err(WorldError::NotFound(_))));
    let err = sit(&mut w, b, box_id).unwrap_err();
    assert!(is_invalid(&err) && err.to_string().contains("not a seat"), "{err}");
    let err = sit(&mut w, b, chair).unwrap_err();
    assert!(is_invalid(&err) && err.to_string().contains("taken by v"), "{err}");
    // 12 m away, less half the largest scale (0.25 m): 11.75 m > 10 m.
    let err = sit(&mut w, b, far).unwrap_err();
    assert!(is_invalid(&err) && err.to_string().contains("too far"), "{err}");
    assert_eq!((objects(&w), avatar(&w, b), avatar(&w, v)), before, "nothing changed");

    // Within reach measured as for a touch: 10.2 m less 0.25 m.
    let near = create(&mut w, b, chair_spec(0.0, 10.2));
    sit(&mut w, b, near).unwrap();
}

#[test]
fn a_seat_point_outside_the_world_is_refused() {
    let mut w = world_with(|c| c.bounds_max.y = 10.0);
    let b = join(&mut w, "b", Role::Builder);
    let high = create(
        &mut w,
        b,
        ObjectSpec {
            position: Vec3::new(0.0, 9.5, 0.0),
            scale: Vec3::splat(2.0),
            ..chair_spec(0.0, 0.0)
        },
    );
    assert!(matches!(sit(&mut w, b, high), Err(WorldError::OutOfBounds(_))));
    assert_eq!(avatar(&w, b).transform.seated_on, None);
}

#[test]
fn sitting_again_on_the_same_seat_changes_nothing() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    let events = sit(&mut w, b, chair).unwrap();
    only_ack(&events, b);
    assert!(states(&mut w).is_empty());
}

#[test]
fn sitting_elsewhere_while_seated_moves_the_avatar_there() {
    let (mut w, b, chair) = with_chair();
    let other = create(&mut w, b, chair_spec(3.0, 2.0));
    sit(&mut w, b, chair).unwrap();
    let events = sit(&mut w, b, other).unwrap();
    let now = avatar(&w, b);
    let mut between = now.clone();
    between.transform = AvatarTransform {
        animation: "idle".into(),
        seated_on: None,
        ..seated(Vec3::new(0.0, 0.5, 2.0), 0.0, chair)
    };
    assert_eq!(events, vec![ack_of(b), stood(chair, &between), sat(other, &now)]);
    assert_eq!(now.transform, seated(Vec3::new(3.0, 0.5, 2.0), 0.0, other));
    assert!(w.occupant(chair).is_none());
    assert_eq!(w.occupant(other).map(|a| a.id), Some(b));
}

#[test]
fn sitting_cancels_a_move_to() {
    let (mut w, b, chair) = with_chair();
    w.apply(b, Command::MoveTo { target: Vec3::new(20.0, 0.0, 0.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    for _ in 0..10 {
        assert!(states(&mut w).is_empty(), "the avatar no longer walks");
    }
    assert_eq!(avatar(&w, b).transform, seated(Vec3::new(0.0, 0.5, 2.0), 0.0, chair));
}

// --- standing up ---

/// The standing transform at the chair of [`with_chair`].
fn standing_at_chair() -> AvatarTransform {
    AvatarTransform {
        position: Vec3::new(0.0, 0.5, 2.0),
        yaw: 0.0,
        velocity: Vec3::ZERO,
        move_mode: MoveMode::Walk,
        animation: "idle".into(),
        seated_on: None,
    }
}

#[test]
fn stand_stands_the_avatar_up_where_it_sat() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    let events = w.apply(b, Command::Stand, T0).unwrap();
    let now = avatar(&w, b);
    assert_eq!(now.transform, standing_at_chair());
    assert_eq!(events, vec![ack_of(b), stood(chair, &now)]);
    assert!(w.occupant(chair).is_none());
    assert_eq!(
        states(&mut w),
        vec![AvatarStateUpdate { id: b, transform: standing_at_chair(), server_driven: true }]
    );

    // Standing when not seated is a no-op.
    only_ack(&w.apply(b, Command::Stand, T0).unwrap(), b);
    assert!(states(&mut w).is_empty());
}

#[test]
fn move_to_stands_the_avatar_up_and_walks_off_from_the_seat() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    // A refused MoveTo leaves the avatar seated.
    let bad = Command::MoveTo { target: Vec3::new(1e6, 0.0, 0.0), mode: MoveMode::Walk };
    assert!(w.apply(b, bad, T0).is_err());
    assert_eq!(avatar(&w, b).transform.seated_on, Some(chair));

    let go = Command::MoveTo { target: Vec3::new(0.0, 0.0, 10.0), mode: MoveMode::Walk };
    let events = w.apply(b, go, T0).unwrap();
    let mut standing = avatar(&w, b);
    standing.transform = standing_at_chair();
    assert_eq!(events, vec![ack_of(b), stood(chair, &standing)]);
    let s = states(&mut w);
    assert_eq!(s.len(), 1);
    assert!(s[0].server_driven);
    assert_eq!(s[0].transform.seated_on, None);
    assert_eq!(s[0].transform.animation, "walk");
    // One tick of walking (0.05 s at walk speed) from the seat point towards
    // the target, settling towards the ground on the way.
    let z = 2.0 + 0.05 * crate::types::Limits::default().walk_speed;
    assert!(approx(s[0].transform.position.z, z), "{:?}", s[0].transform.position);
    assert!(w.occupant(chair).is_none());
}

#[test]
fn a_report_at_the_seat_point_keeps_the_avatar_seated() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    let pinned = avatar(&w, b).transform;
    // The client goes on reporting its idle state, a little off the point,
    // with its own yaw, animation and no seat: none of it is taken.
    let idle = AvatarTransform {
        position: Vec3::new(0.05, 0.45, 2.03),
        yaw: 123.0,
        velocity: Vec3::new(0.1, 0.0, 0.0),
        move_mode: MoveMode::Run,
        animation: "idle".into(),
        seated_on: None,
    };
    for i in 0..5 {
        assert!(report(&mut w, b, idle.clone(), T0 + i * 100).is_empty());
    }
    assert_eq!(avatar(&w, b).transform, pinned);
    assert!(states(&mut w).is_empty());
}

#[test]
fn a_report_from_before_sitting_keeps_the_avatar_seated_until_the_client_catches_up() {
    let (mut w, b, chair) = with_chair();
    let start = avatar(&w, b).transform;
    sit(&mut w, b, chair).unwrap();
    // Sent before the client heard it was seated.
    assert!(report(&mut w, b, start.clone(), T0 + 20).is_empty());
    assert_eq!(avatar(&w, b).transform.seated_on, Some(chair));
    // The client snaps to the seat point...
    let at_seat = AvatarTransform { position: Vec3::new(0.0, 0.5, 2.0), ..start.clone() };
    assert!(report(&mut w, b, at_seat, T0 + 100).is_empty());
    // ... after which a report at the old place is a move, and stands it up.
    let events = report(
        &mut w,
        b,
        AvatarTransform { position: Vec3::new(0.0, 0.0, 1.0), ..start },
        T0 + 200,
    );
    assert_eq!(avatar(&w, b).transform.seated_on, None);
    assert!(matches!(events.last().map(|e| &e.kind), Some(EventKind::AvatarStood { .. })));
}

#[test]
fn a_report_away_from_the_seat_stands_the_avatar_up_and_moves_on_from_there() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    report(&mut w, b, seated(Vec3::new(0.0, 0.5, 2.0), 0.0, chair), T0 + 50);
    states(&mut w);

    // A step of 0.3 m off the seat: well within any speed budget measured
    // from the seat point, though 2.3 m from where the avatar stood before.
    let step = AvatarTransform {
        position: Vec3::new(0.3, 0.5, 2.0),
        yaw: 90.0,
        velocity: Vec3::new(3.0, 0.0, 0.0),
        move_mode: MoveMode::Walk,
        animation: "walk".into(),
        // A client cannot keep itself seated by saying so.
        seated_on: Some(chair),
    };
    let events = report(&mut w, b, step.clone(), T0 + 150);
    let now = avatar(&w, b);
    assert_eq!(now.transform, AvatarTransform { seated_on: None, ..step });
    let mut standing = now.clone();
    standing.transform = standing_at_chair();
    assert_eq!(events, vec![stood(chair, &standing)]);
    assert!(w.occupant(chair).is_none());
    // The client moved itself: its entry is not server-driven.
    let s = states(&mut w);
    assert_eq!(s.len(), 1);
    assert!(!s[0].server_driven);
}

#[test]
fn a_jump_away_from_the_seat_is_corrected_to_the_standing_seat_point() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    let jump = AvatarTransform { position: Vec3::new(30.0, 0.0, 2.0), ..standing_at_chair() };
    let events = report(&mut w, b, jump, T0 + 100);
    let now = avatar(&w, b);
    assert_eq!(now.transform, standing_at_chair());
    assert_eq!(
        events,
        vec![
            Event::new(
                Audience::Only(b),
                EventKind::AvatarCorrection {
                    transform: standing_at_chair(),
                    reason: "too fast".into()
                }
            ),
            stood(chair, &now),
        ]
    );
    let s = states(&mut w);
    assert_eq!(s.len(), 1);
    assert!(s[0].server_driven, "everyone, the sitter included, hears it stood up");
}

#[test]
fn a_client_cannot_seat_itself() {
    let (mut w, b, chair) = with_chair();
    let t = AvatarTransform {
        seated_on: Some(chair),
        ..transform(Vec3::new(0.1, 0.0, 0.0), MoveMode::Walk)
    };
    assert!(report(&mut w, b, t, T0 + 100).is_empty());
    assert_eq!(avatar(&w, b).transform.seated_on, None);
    assert!(w.occupant(chair).is_none());
}

#[test]
fn stop_does_not_stand_the_avatar_up() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    only_ack(&w.apply(b, Command::Stop, T0).unwrap(), b);
    assert_eq!(avatar(&w, b).transform.seated_on, Some(chair));
}

// --- the seat changes ---

#[test]
fn the_occupant_follows_a_moving_seat() {
    let (mut w, b, chair) = with_chair();
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();
    states(&mut w);

    let turn = ObjectPatch {
        position: Some(Vec3::new(1.0, 0.45, 2.0)),
        rotation: Some(Quat::from_rotation_y(180f32.to_radians())),
        ..Default::default()
    };
    let events = w.apply(b, Command::ObjectUpdate { id: chair, patch: turn }, T0).unwrap();
    assert_eq!(events.len(), 1, "only ObjectUpdated: the occupant stays seated");
    let t = avatar(&w, v).transform;
    assert!(approx_vec(t.position, Vec3::new(1.0, 0.5, 2.0)));
    assert!(approx(t.yaw, 180.0));
    assert_eq!(t.seated_on, Some(chair));
    let s = states(&mut w);
    assert_eq!(s.len(), 1);
    assert!(s[0].server_driven);
    assert_eq!(s[0].transform, t);

    // A report at the old seat point was in flight: still seated.
    assert!(report(&mut w, v, seated(Vec3::new(0.0, 0.5, 2.0), 0.0, chair), T0 + 50).is_empty());
    assert_eq!(avatar(&w, v).transform.seated_on, Some(chair));

    // The seat's script moves it too, and a taller seat raises the occupant.
    let lift = ObjectPatch { scale: Some(Vec3::new(0.5, 0.5, 0.5)), ..Default::default() };
    w.script_update(chair, lift).unwrap();
    assert!(approx_vec(avatar(&w, v).transform.position, Vec3::new(1.0, 0.7, 2.0)));
    assert!(states(&mut w)[0].server_driven);

    // A change that does not move the seat point changes nothing.
    let paint = ObjectPatch { name: Some("Throne".into()), ..Default::default() };
    w.script_update(chair, paint).unwrap();
    assert!(states(&mut w).is_empty());
}

#[test]
fn a_seat_that_stops_being_a_seat_stands_its_occupant_up() {
    let (mut w, b, chair) = with_chair();
    sit(&mut w, b, chair).unwrap();
    states(&mut w);
    let patch = ObjectPatch { seat: Some(false), ..Default::default() };
    let events = w.apply(b, Command::ObjectUpdate { id: chair, patch }, T0).unwrap();
    let now = avatar(&w, b);
    assert_eq!(now.transform, standing_at_chair());
    assert_eq!(events.len(), 2);
    assert!(matches!(events[0].kind, EventKind::ObjectUpdated { .. }));
    assert_eq!(events[1], stood(chair, &now));
    assert!(states(&mut w)[0].server_driven);

    // A script may make it a seat again, and change nothing else that way.
    let patch = ObjectPatch { seat: Some(true), ..Default::default() };
    let object = &w.script_update(chair, patch).unwrap();
    assert!(matches!(&object[0].kind, EventKind::ObjectUpdated { object, .. } if object.spec.seat));
    sit(&mut w, b, chair).unwrap();
}

#[test]
fn a_seat_moved_too_high_stands_its_occupant_up() {
    let mut w = world_with(|c| c.bounds_max.y = 10.0);
    let b = join(&mut w, "b", Role::Builder);
    let chair = create(&mut w, b, chair_spec(0.0, 2.0));
    sit(&mut w, b, chair).unwrap();
    let up = ObjectPatch { position: Some(Vec3::new(0.0, 9.99, 2.0)), ..Default::default() };
    let events = w.apply(b, Command::ObjectUpdate { id: chair, patch: up }, T0).unwrap();
    assert!(matches!(events.last().map(|e| &e.kind), Some(EventKind::AvatarStood { .. })));
    assert_eq!(avatar(&w, b).transform, standing_at_chair());
}

#[test]
fn deleting_a_seat_stands_its_occupant_up() {
    let (mut w, b, chair) = with_chair();
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();
    states(&mut w);
    let events = w.apply(b, Command::ObjectDelete { id: chair }, T0).unwrap();
    let now = avatar(&w, v);
    assert_eq!(now.transform, standing_at_chair());
    assert_eq!(
        events,
        vec![
            Event::new(Audience::All, EventKind::ObjectDeleted { id: chair, by: b }),
            stood(chair, &now),
        ]
    );
    let s = states(&mut w);
    assert_eq!(s.len(), 1);
    assert!(s[0].server_driven);
}

#[test]
fn leaving_or_being_kicked_frees_the_seat() {
    let (mut w, b, chair) = with_chair();
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();
    let mut standing = avatar(&w, v);
    standing.transform = standing_at_chair();
    let events = w.leave(v, T0);
    assert_eq!(
        events,
        vec![
            Event::new(Audience::AllExcept(v), EventKind::AvatarLeft { id: v }),
            stood(chair, &standing)
        ]
    );
    assert!(w.occupant(chair).is_none());
    sit(&mut w, b, chair).unwrap();

    // Kicked while seated.
    let o = join(&mut w, "o", Role::Owner);
    let events =
        w.apply(o, Command::Kick { user_id: "b".into(), reason: String::new() }, T0).unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(&e.kind, EventKind::AvatarStood { seat, .. } if *seat == chair))
    );
    assert!(w.occupant(chair).is_none());

    // Signing in again from another connection replaces a seated avatar.
    let v2 = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v2, chair).unwrap();
    let (_, events) = w.join(request("v", "v", Role::Visitor), T0).unwrap();
    assert!(
        events
            .iter()
            .any(|e| matches!(&e.kind, EventKind::AvatarStood { seat, .. } if *seat == chair))
    );
    assert!(w.occupant(chair).is_none());
}

#[test]
fn a_freed_seat_can_be_taken_by_someone_else() {
    let (mut w, b, chair) = with_chair();
    let v = join(&mut w, "v", Role::Visitor);
    sit(&mut w, v, chair).unwrap();
    assert!(sit(&mut w, b, chair).is_err());
    w.apply(v, Command::Stand, T0).unwrap();
    sit(&mut w, b, chair).unwrap();
    assert_eq!(w.occupant(chair).map(|a| a.id), Some(b));
}

#[test]
fn a_new_object_may_be_a_seat_and_loaded_seats_are_free() {
    let (w, _, chair) = with_chair();
    assert!(w.object(chair).unwrap().spec.seat);
    let loaded: Vec<Object> = objects(&w);
    let mut w = World::new(WorldConfig::default(), loaded, 1);
    assert!(w.occupant(chair).is_none());
    let b = join(&mut w, "b", Role::Builder);
    assert_eq!(avatar(&w, b).transform.seated_on, None);
    sit(&mut w, b, chair).unwrap();
}

// --- what observers are told ---

#[test]
fn observations_say_which_objects_are_seats_and_who_sits_where() {
    let (mut w, b, chair) = with_chair();
    let stool = create(&mut w, b, ObjectSpec { name: String::new(), ..chair_spec(0.0, -2.0) });
    let ann = join(&mut w, "Ann", Role::Visitor);
    sit(&mut w, ann, chair).unwrap();

    let summary = observe(&mut w, b).summary;
    assert!(summary.starts_with("You are b at (0.0, 0.0, 0.0), facing north.\n"), "{summary}");
    assert!(summary.contains("Ann (human), 2.1 m ahead, sitting on \"Chair\" (id "), "{summary}");
    assert!(summary.contains(&format!("id {chair}, a seat taken by Ann")), "{summary}");
    assert!(summary.contains(&format!("id {stool}, a free seat")), "{summary}");
    assert!(!summary.contains("water"), "{summary}");

    sit(&mut w, b, stool).unwrap();
    let summary = observe(&mut w, b).summary;
    assert!(
        summary.starts_with(&format!(
            "You are b at (0.0, 0.5, -2.0), facing north, sitting on id {stool}.\n"
        )),
        "{summary}"
    );
    assert!(summary.contains(&format!("id {stool}, a seat taken by you")), "{summary}");
    let o = observe(&mut w, b);
    assert_eq!(o.observer.transform.seated_on, Some(stool));
    assert_eq!(
        o.avatars.iter().find(|s| s.item.id == ann).unwrap().item.transform.seated_on,
        Some(chair)
    );
}
