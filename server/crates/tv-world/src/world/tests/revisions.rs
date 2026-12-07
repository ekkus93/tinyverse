//! Every way the world is written bumps the revision of what it writes, and
//! the collision grid follows the objects (DESIGN_PREVIEW_COMMIT 5 and 6).

use super::*;
use crate::types::{AttachPoint, InventoryItem, Object};

/// An item as a take makes it, under another id and owner.
fn item(id: EntityId, owner: &str) -> InventoryItem {
    let mut w = world();
    let a = join(&mut w, "maker", Role::Builder);
    let object = create(&mut w, a, ObjectSpec::default());
    let events = w.apply(a, Command::InventoryTake { object_id: object }, T0).unwrap();
    InventoryItem { id, owner: owner.into(), ..taken(&events) }
}

fn taken(events: &[Event]) -> InventoryItem {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.clone()),
            _ => None,
        })
        .expect("InventoryUpdated")
}

#[test]
fn loading_counts_as_writes() {
    let object = Object::new(5, "o".into(), ObjectSpec { solid: true, ..ObjectSpec::default() });
    let mut w = World::new(WorldConfig::default(), vec![object], 1);
    assert!(w.objects.rev(5) > 0);
    assert!(w.objects.grid_is_current());

    w.load_inventories(vec![item(7, "a"), item(8, "a")]);
    assert!(w.inventories.rev(7) > 0 && w.inventories.rev(8) > w.inventories.rev(7));
    // Loading again replaces the items: the old ones are gone (revision 0).
    let before = w.inventories.changes();
    w.load_inventories(vec![item(9, "a")]);
    assert_eq!((w.inventories.rev(7), w.inventories.rev(8)), (0, 0));
    assert!(w.inventories.rev(9) > before);
}

#[test]
fn joining_moving_and_leaving_bump_the_avatar() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Visitor);
    let b = join(&mut w, "b", Role::Visitor);
    let joined = w.avatars.rev(a);
    assert!(joined > 0 && w.avatars.rev(b) > joined);

    // A report writes the reporting avatar only.
    let b_rev = w.avatars.rev(b);
    w.apply(a, Command::AvatarState(transform(Vec3::new(0.5, 0.0, 0.0), MoveMode::Walk)), T0 + 500)
        .unwrap();
    let reported = w.avatars.rev(a);
    assert!(reported > joined);
    assert_eq!(w.avatars.rev(b), b_rev);

    // The next tick sends the report on (it writes the reporter, to take its
    // change); one with nothing to send and nobody moving writes nobody; one
    // with a move writes the mover.
    w.tick(0.05, T0 + 600);
    assert!(w.avatars.rev(a) > reported, "change taken");
    let sent = w.avatars.rev(a);
    let quiet = w.avatars.changes();
    w.tick(0.05, T0 + 650);
    assert_eq!(w.avatars.changes(), quiet, "nothing to write");
    w.apply(b, Command::MoveTo { target: Vec3::new(5.0, 0.0, 0.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    let planned = w.avatars.rev(b);
    assert!(planned > b_rev);
    w.tick(0.05, T0 + 700);
    assert!(w.avatars.rev(b) > planned, "moved by the tick");
    assert_eq!(w.avatars.rev(a), sent, "not moving");

    w.leave(a, T0);
    assert_eq!(w.avatars.rev(a), 0, "gone");
    assert!(w.avatars.rev(b) > 0);
}

#[test]
fn commands_and_host_calls_bump_what_they_write() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let solid = ObjectSpec { solid: true, ..spec_at(Vec3::new(3.0, 0.5, 0.0)) };
    let id = create(&mut w, a, solid);
    let created = w.objects.rev(id);
    assert!(created > 0);

    w.apply(
        a,
        Command::ObjectUpdate {
            id,
            patch: crate::ObjectPatch {
                position: Some(Vec3::new(9.0, 0.5, 9.0)),
                ..Default::default()
            },
        },
        T0,
    )
    .unwrap();
    let updated = w.objects.rev(id);
    assert!(updated > created);
    assert!(w.objects.grid_is_current());

    w.set_script_flags(id, true, true).unwrap();
    assert!(w.objects.rev(id) > updated, "host call");

    // Taking it: the object goes, an item comes.
    let items_before = w.inventories.changes();
    let events = w.apply(a, Command::InventoryTake { object_id: id }, T0).unwrap();
    assert_eq!(w.objects.rev(id), 0);
    assert!(w.objects.grid_is_current());
    let item_id = taken(&events).id;
    assert!(w.inventories.rev(item_id) > items_before);

    // Wearing it writes the item and the wearer.
    let (item_rev, avatar_rev) = (w.inventories.rev(item_id), w.avatars.rev(a));
    w.apply(a, Command::InventoryWear { item_id, point: AttachPoint::Head }, T0).unwrap();
    assert!(w.inventories.rev(item_id) > item_rev);
    assert!(w.avatars.rev(a) > avatar_rev);

    // Leaving takes it off: the item is written again.
    let item_rev = w.inventories.rev(item_id);
    w.leave(a, T0);
    assert!(w.inventories.rev(item_id) > item_rev);
    assert!(w.inventories[&item_id].worn_at.is_none());
}
