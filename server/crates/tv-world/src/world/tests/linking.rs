//! Linked groups: linking, unlinking, deleting and duplicating a group
//! (SPEC 19.2).

use super::*;
use crate::error::WorldError;
use crate::types::{Object, ObjectPatch};

fn link(w: &mut World, actor: EntityId, ids: &[EntityId]) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::ObjectLink { ids: ids.to_vec() }, T0)
}

/// The link group of each object, by id.
fn groups(w: &World, ids: &[EntityId]) -> Vec<EntityId> {
    ids.iter().map(|&id| w.object(id).expect("exists").spec.link_group).collect()
}

fn updated_ids(events: &[Event]) -> Vec<EntityId> {
    let mut ids: Vec<EntityId> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectUpdated { object, .. } => Some(object.id),
            _ => None,
        })
        .collect();
    ids.sort_unstable();
    ids
}

fn deleted_ids(events: &[Event]) -> Vec<EntityId> {
    let mut ids: Vec<EntityId> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectDeleted { id, .. } => Some(*id),
            _ => None,
        })
        .collect();
    ids.sort_unstable();
    ids
}

#[test]
fn linking_puts_objects_in_one_group_and_announces_each() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let events = link(&mut w, b, &[y, x]).unwrap();
    assert_eq!(updated_ids(&events), vec![x, y]);
    let g = groups(&w, &[x, y]);
    assert_ne!(g[0], 0);
    assert_eq!(g[0], g[1]);
}

#[test]
fn linking_needs_two_distinct_objects() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    assert!(matches!(link(&mut w, b, &[x]), Err(WorldError::InvalidArgument(_))));
    assert!(matches!(link(&mut w, b, &[x, x]), Err(WorldError::InvalidArgument(_))));
    assert!(matches!(link(&mut w, b, &[x, 999]), Err(WorldError::NotFound(_))));
}

#[test]
fn linking_checks_edit_rights_on_every_object() {
    let mut w = world();
    let owner_of_locked = join(&mut w, "a", Role::Builder);
    let other = join(&mut w, "c", Role::Builder);
    let mine = create(&mut w, owner_of_locked, spec_at(Vec3::ZERO));
    let locked = create(&mut w, owner_of_locked, ObjectSpec { locked: true, ..spec_at(Vec3::X) });
    let before = groups(&w, &[mine, locked]);
    assert!(matches!(link(&mut w, other, &[mine, locked]), Err(WorldError::PermissionDenied(_))));
    assert_eq!(groups(&w, &[mine, locked]), before, "nothing changes on refusal");
}

#[test]
fn a_group_left_with_one_object_is_unlinked() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let z = create(&mut w, b, spec_at(Vec3::Y));
    link(&mut w, b, &[x, y]).unwrap();
    // Taking y into a new group leaves x alone in the old one.
    let events = link(&mut w, b, &[y, z]).unwrap();
    assert_eq!(updated_ids(&events), vec![x, y, z]);
    assert_eq!(groups(&w, &[x])[0], 0);
    let g = groups(&w, &[y, z]);
    assert_ne!(g[0], 0);
    assert_eq!(g[0], g[1]);
}

#[test]
fn unlink_clears_every_member() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let z = create(&mut w, b, spec_at(Vec3::Y));
    link(&mut w, b, &[x, y, z]).unwrap();
    let events = w.apply(b, Command::ObjectUnlink { id: y }, T0).unwrap();
    assert_eq!(updated_ids(&events), vec![x, y, z]);
    assert_eq!(groups(&w, &[x, y, z]), vec![0, 0, 0]);
}

#[test]
fn unlinking_an_unlinked_object_does_nothing() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let events = w.apply(b, Command::ObjectUnlink { id: x }, T0).unwrap();
    assert!(events.is_empty());
}

#[test]
fn deleting_one_member_deletes_the_group() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let alone = create(&mut w, b, spec_at(Vec3::Y));
    link(&mut w, b, &[x, y]).unwrap();
    let events = w.apply(b, Command::ObjectDelete { id: y }, T0).unwrap();
    assert_eq!(deleted_ids(&events), vec![x, y]);
    assert!(w.object(x).is_none() && w.object(y).is_none());
    assert!(w.object(alone).is_some());
}

#[test]
fn deleting_a_group_is_refused_when_one_member_is_locked_to_someone_else() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let mine = create(&mut w, a, spec_at(Vec3::ZERO));
    let theirs = create(&mut w, c, ObjectSpec { locked: true, ..spec_at(Vec3::X) });
    // c may edit mine only if it is unlocked, so link as the world owner.
    let owner = join(&mut w, "o", Role::Owner);
    link(&mut w, owner, &[mine, theirs]).unwrap();
    assert!(matches!(
        w.apply(a, Command::ObjectDelete { id: mine }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
    assert!(w.object(mine).is_some() && w.object(theirs).is_some());
}

#[test]
fn duplicating_a_group_copies_every_member_offset_and_links_the_copies() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    link(&mut w, b, &[x, y]).unwrap();
    let events = w
        .apply(b, Command::ObjectDuplicate { id: x, offset: Vec3::new(0.0, 0.0, 2.0) }, T0)
        .unwrap();
    assert_eq!(events.len(), 2);
    let copies: Vec<&Object> = events
        .iter()
        .map(|e| match &e.kind {
            EventKind::ObjectCreated { object, .. } => object,
            other => panic!("expected ObjectCreated, got {other:?}"),
        })
        .collect();
    assert_eq!(copies[0].spec.position, Vec3::new(0.0, 0.0, 2.0));
    assert_eq!(copies[1].spec.position, Vec3::new(1.0, 0.0, 2.0));
    assert_ne!(copies[0].spec.link_group, 0);
    assert_eq!(copies[0].spec.link_group, copies[1].spec.link_group);
    assert_ne!(copies[0].spec.link_group, w.object(x).unwrap().spec.link_group);
}

#[test]
fn duplicating_an_unlinked_object_copies_it_alone() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let events = w.apply(b, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0).unwrap();
    assert_eq!(events.len(), 1);
    let EventKind::ObjectCreated { object, .. } = &events[0].kind else { panic!() };
    assert_eq!(object.spec.link_group, 0);
}

#[test]
fn visitors_cannot_duplicate_and_missing_objects_are_not_found() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let v = join(&mut w, "v", Role::Visitor);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    assert!(matches!(
        w.apply(v, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
    assert!(matches!(
        w.apply(b, Command::ObjectDuplicate { id: 999, offset: Vec3::X }, T0),
        Err(WorldError::NotFound(_))
    ));
}

#[test]
fn clients_cannot_set_the_link_group_on_create_or_update() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, ObjectSpec { link_group: 77, ..spec_at(Vec3::ZERO) });
    assert_eq!(w.object(x).unwrap().spec.link_group, 0);
    let y = create(&mut w, b, spec_at(Vec3::X));
    let patch = ObjectPatch { name: Some("n".into()), ..ObjectPatch::default() };
    w.apply(b, Command::ObjectUpdate { id: y, patch }, T0).unwrap();
    assert_eq!(w.object(y).unwrap().spec.link_group, 0);
}

#[test]
fn a_refused_duplicate_is_atomic_at_every_member_and_does_not_consume_ids() {
    for bad_member in 0..3 {
        let mut w = world();
        let b = join(&mut w, "b", Role::Builder);
        let mut ids = Vec::new();
        for i in 0..3 {
            let x = if i == bad_member { w.config().bounds_max.x - 0.5 } else { i as f32 };
            ids.push(create(&mut w, b, spec_at(Vec3::new(x, 0.0, 0.0))));
        }
        link(&mut w, b, &ids).unwrap();
        let before: Vec<_> = w.objects().into_iter().cloned().collect();
        let next = w.next_entity_id();
        assert!(matches!(
            w.apply(b, Command::ObjectDuplicate { id: ids[0], offset: Vec3::X }, T0),
            Err(WorldError::OutOfBounds(_))
        ));
        assert_eq!(
            w.objects().into_iter().cloned().collect::<Vec<_>>(),
            before,
            "member {bad_member}"
        );
        assert_eq!(w.next_entity_id(), next);
    }
}

#[test]
fn invalid_duplicate_offsets_and_capacity_do_not_change_the_world() {
    let mut w = world_with(|c| c.limits.max_objects = 3);
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    for offset in [Vec3::splat(f32::NAN), Vec3::splat(f32::INFINITY)] {
        let before = w.next_entity_id();
        assert!(matches!(
            w.apply(b, Command::ObjectDuplicate { id: x, offset }, T0),
            Err(WorldError::InvalidArgument(_))
        ));
        assert_eq!(w.objects().len(), 1);
        assert_eq!(w.next_entity_id(), before);
    }
    let y = create(&mut w, b, spec_at(Vec3::Z));
    link(&mut w, b, &[x, y]).unwrap();
    let before = w.next_entity_id();
    assert!(matches!(
        w.apply(b, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0),
        Err(WorldError::LimitExceeded(_))
    ));
    assert_eq!(w.objects().len(), 2);
    assert_eq!(w.next_entity_id(), before);
}

#[test]
fn linking_checks_edit_rights_on_the_member_left_alone_in_an_old_group() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let p = create(&mut w, a, spec_at(Vec3::ZERO));
    let q = create(&mut w, a, spec_at(Vec3::X));
    link(&mut w, a, &[p, q]).unwrap();
    let patch = ObjectPatch { locked: Some(true), ..ObjectPatch::default() };
    w.apply(a, Command::ObjectUpdate { id: q, patch }, T0).unwrap();
    // The group is locked as a whole only through q; unlock p so B may edit it.
    let r = create(&mut w, b, spec_at(Vec3::Z));
    let before: Vec<_> = w.objects().into_iter().cloned().collect();
    let next = w.next_entity_id();
    assert!(matches!(link(&mut w, b, &[p, r]), Err(WorldError::PermissionDenied(_))));
    assert_eq!(w.objects().into_iter().cloned().collect::<Vec<_>>(), before);
    assert_eq!(w.next_entity_id(), next, "a refusal allocates nothing");
}

// Guarded delete (review follow-up U1): undo and redo name the members they recorded.

fn guarded(
    w: &mut World,
    actor: EntityId,
    id: EntityId,
    expected: &[EntityId],
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::ObjectDeleteGuarded { id, expected: expected.to_vec() }, T0)
}

/// Every object's id and group, to show a refusal changed nothing.
fn layout(w: &World) -> Vec<(EntityId, EntityId)> {
    let mut all: Vec<_> = w.objects().iter().map(|o| (o.id, o.spec.link_group)).collect();
    all.sort_unstable();
    all
}

#[test]
fn a_guarded_delete_removes_a_loose_object_or_a_whole_group_that_matches() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let loose = create(&mut w, b, spec_at(Vec3::ZERO));
    let x = create(&mut w, b, spec_at(Vec3::X));
    let y = create(&mut w, b, spec_at(Vec3::Y));
    link(&mut w, b, &[x, y]).unwrap();
    let events = guarded(&mut w, b, loose, &[loose]).unwrap();
    assert_eq!(deleted_ids(&events), vec![loose]);
    // The expected set may come in any order and repeat a member.
    let events = guarded(&mut w, b, y, &[y, x, y]).unwrap();
    assert_eq!(deleted_ids(&events), vec![x, y]);
    assert!(w.objects().is_empty());
}

#[test]
fn a_loose_object_linked_by_someone_else_since_is_not_deleted() {
    // Alice records a loose object; Bob links it to his before her undo arrives.
    let mut w = world();
    let alice = join(&mut w, "alice", Role::Builder);
    let bob = join(&mut w, "bob", Role::Builder);
    let hers = create(&mut w, alice, spec_at(Vec3::ZERO));
    let his = create(&mut w, bob, spec_at(Vec3::X));
    link(&mut w, bob, &[hers, his]).unwrap();
    let before = layout(&w);
    let err = guarded(&mut w, alice, hers, &[hers]).unwrap_err();
    assert!(matches!(&err, WorldError::InvalidArgument(m) if m.contains("changed")), "{err}");
    assert_eq!(layout(&w), before, "nothing deleted or unlinked");
    // The ordinary delete still removes the whole group, as before.
    let events = w.apply(alice, Command::ObjectDelete { id: hers }, T0).unwrap();
    assert_eq!(deleted_ids(&events), {
        let mut ids = vec![hers, his];
        ids.sort_unstable();
        ids
    });
}

#[test]
fn a_group_with_a_member_added_or_removed_is_not_deleted() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let z = create(&mut w, b, spec_at(Vec3::Y));
    link(&mut w, b, &[x, y]).unwrap();
    // Added: the group is now x, y, z; the request names only x and y.
    link(&mut w, b, &[x, y, z]).unwrap();
    let before = layout(&w);
    assert!(matches!(guarded(&mut w, b, x, &[x, y]), Err(WorldError::InvalidArgument(_))));
    assert_eq!(layout(&w), before);
    // Removed: the request names a member that has left.
    w.apply(b, Command::ObjectUnlink { id: z }, T0).unwrap();
    let before = layout(&w);
    assert!(matches!(guarded(&mut w, b, x, &[x, y, z]), Err(WorldError::InvalidArgument(_))));
    assert_eq!(layout(&w), before);
    // The request must name the object itself.
    assert!(matches!(guarded(&mut w, b, x, &[y]), Err(WorldError::InvalidArgument(_))));
    assert!(matches!(guarded(&mut w, b, x, &[]), Err(WorldError::InvalidArgument(_))));
    assert_eq!(layout(&w), before);
}

#[test]
fn a_guarded_delete_needs_edit_rights_on_every_member() {
    let mut w = world();
    let alice = join(&mut w, "alice", Role::Builder);
    let bob = join(&mut w, "bob", Role::Builder);
    let mine = create(&mut w, bob, spec_at(Vec3::ZERO));
    let locked = create(&mut w, alice, ObjectSpec { locked: true, ..spec_at(Vec3::X) });
    // Alice links her locked object with Bob's; Bob may not delete hers.
    link(&mut w, alice, &[mine, locked]).unwrap();
    let before = layout(&w);
    let err = guarded(&mut w, bob, mine, &[mine, locked]).unwrap_err();
    assert!(matches!(err, WorldError::PermissionDenied(_)), "{err}");
    assert_eq!(layout(&w), before);
    // Unknown object.
    assert!(matches!(guarded(&mut w, bob, 9999, &[9999]), Err(WorldError::NotFound(_))));
}
