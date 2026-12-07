//! The inventory: take, place, rename, delete (SPEC 19.3).

use super::*;
use crate::error::WorldError;
use crate::types::InventoryItem;

fn take(w: &mut World, actor: EntityId, id: EntityId) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryTake { object_id: id }, T0)
}

fn place_item(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    at: Vec3,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryPlace { item_id: item, position: at }, T0)
}

fn linked_pair(w: &mut World, actor: EntityId) -> (EntityId, EntityId) {
    let x =
        create(w, actor, ObjectSpec { name: "hat".into(), ..spec_at(Vec3::new(2.0, 0.0, 0.0)) });
    let y = create(w, actor, spec_at(Vec3::new(4.0, 2.0, 0.0)));
    w.apply(actor, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    (x, y)
}

fn the_item(events: &[Event]) -> InventoryItem {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.clone()),
            _ => None,
        })
        .expect("InventoryUpdated")
}

#[test]
fn take_moves_an_object_into_the_inventory() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x =
        create(&mut w, b, ObjectSpec { name: "lamp".into(), ..spec_at(Vec3::new(3.0, 1.0, 3.0)) });
    let events = take(&mut w, b, x).unwrap();
    assert!(w.object(x).is_none());
    assert_eq!(events[0], Event::new(Audience::All, EventKind::ObjectDeleted { id: x, by: b }));
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    let item = the_item(&events);
    assert!(
        events.iter().any(|e| e.kind == EventKind::InventoryUpdated(item.clone())
            && e.audience == Audience::Only(b))
    );
    assert_eq!(item.name, "lamp");
    assert_eq!(item.owner, "b".into());
    assert_eq!(item.creator, "b".into());
    assert_eq!(item.objects.len(), 1);
    assert!(approx_vec(item.objects[0].position, Vec3::ZERO));
    assert!(w.inventory_item(item.id).is_some());
    assert_ne!(item.id, x);
}

#[test]
fn take_takes_the_whole_group_with_positions_relative_to_the_centroid() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (x, y) = linked_pair(&mut w, b);
    let events = take(&mut w, b, y).unwrap();
    assert!(w.object(x).is_none() && w.object(y).is_none());
    let deleted =
        events.iter().filter(|e| matches!(e.kind, EventKind::ObjectDeleted { .. })).count();
    assert_eq!(deleted, 2);
    let item = the_item(&events);
    assert_eq!(item.name, "hat", "named after the first member");
    assert_eq!(item.objects.len(), 2);
    assert!(approx_vec(item.objects[0].position, Vec3::new(-1.0, -1.0, 0.0)));
    assert!(approx_vec(item.objects[1].position, Vec3::new(1.0, 1.0, 0.0)));
    assert!(item.objects.iter().all(|o| o.link_group == 0));
}

#[test]
fn take_needs_the_creator_or_an_owner() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let other = join(&mut w, "c", Role::Builder);
    let visitor = join(&mut w, "v", Role::Visitor);
    let owner = join(&mut w, "o", Role::Owner);
    let x = create(&mut w, a, spec_at(Vec3::ZERO));
    // An unlocked object may be edited by another builder, but not taken.
    assert!(matches!(take(&mut w, other, x), Err(WorldError::PermissionDenied(_))));
    assert!(matches!(take(&mut w, visitor, x), Err(WorldError::PermissionDenied(_))));
    assert!(w.object(x).is_some());
    let events = take(&mut w, owner, x).unwrap();
    let item = the_item(&events);
    assert_eq!(item.owner, "o".into());
    assert_eq!(item.creator, "a".into(), "the creator is the object's creator");
}

#[test]
fn take_refuses_the_group_if_any_member_is_not_the_actors() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let mine = create(&mut w, c, spec_at(Vec3::ZERO));
    let theirs = create(&mut w, a, spec_at(Vec3::X));
    w.apply(c, Command::ObjectLink { ids: vec![mine, theirs] }, T0).unwrap();
    assert!(matches!(take(&mut w, c, mine), Err(WorldError::PermissionDenied(_))));
    assert!(w.object(mine).is_some() && w.object(theirs).is_some());
    assert!(w.inventory(&"c".into()).is_empty());
}

#[test]
fn take_keeps_a_script_for_each_scripted_member() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    w.apply(b, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    w.set_script_flags(x, true, false).unwrap();
    w.set_script_flags(y, true, false).unwrap();
    let events = take(&mut w, b, x).unwrap();
    let item = w.inventory(&"b".into())[0].clone();
    assert_eq!(item.scripted_members, vec![0, 1]);
    assert_eq!(item.script_keys.len(), 1, "the first member's key is the item's id");
    let moved: Vec<EntityId> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ScriptCopied { to, moved: true, .. } => Some(*to),
            _ => None,
        })
        .collect();
    assert_eq!(moved.len(), 2, "one script moves for each member");
    assert!(moved.contains(&item.id) && moved.contains(&item.script_keys[0].1));
    assert!(w.object(x).is_none() && w.object(y).is_none());
    assert!(matches!(take(&mut w, b, 999), Err(WorldError::NotFound(_))));
}

#[test]
fn take_respects_the_limits() {
    let mut w = world_with(|c| c.limits.max_inventory_items = 1);
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    take(&mut w, b, x).unwrap();
    assert!(matches!(take(&mut w, b, y), Err(WorldError::LimitExceeded(_))));
    assert!(w.object(y).is_some());

    let mut w = world_with(|c| c.limits.max_item_objects = 2);
    let b = join(&mut w, "b", Role::Builder);
    let ids: Vec<_> =
        (0..3).map(|i| create(&mut w, b, spec_at(Vec3::new(i as f32, 0.0, 0.0)))).collect();
    w.apply(b, Command::ObjectLink { ids: ids.clone() }, T0).unwrap();
    assert!(matches!(take(&mut w, b, ids[0]), Err(WorldError::LimitExceeded(_))));
    assert_eq!(w.object_count(), 3);
}

#[test]
fn place_copies_the_item_into_the_world_and_keeps_it() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (x, _) = linked_pair(&mut w, b);
    let item = the_item(&take(&mut w, b, x).unwrap());

    let at = Vec3::new(10.0, 0.0, 10.0);
    let events = place_item(&mut w, b, item.id, at).unwrap();
    let created: Vec<_> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectCreated { object, by } => {
                assert_eq!(e.audience, Audience::All);
                assert_eq!(*by, b);
                Some(object.clone())
            }
            _ => None,
        })
        .collect();
    assert_eq!(created.len(), 2);
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    assert!(approx_vec(created[0].spec.position, at + Vec3::new(-1.0, -1.0, 0.0)));
    assert!(approx_vec(created[1].spec.position, at + Vec3::new(1.0, 1.0, 0.0)));
    assert_eq!(created[0].owner, "b".into());
    assert_ne!(created[0].spec.link_group, 0);
    assert_eq!(created[0].spec.link_group, created[1].spec.link_group);
    assert!(w.inventory_item(item.id).is_some(), "the item stays");
    // A second copy is a different group.
    let again = place_item(&mut w, b, item.id, at).unwrap();
    let g2 = match &again[0].kind {
        EventKind::ObjectCreated { object, .. } => object.spec.link_group,
        other => panic!("{other:?}"),
    };
    assert_ne!(g2, created[0].spec.link_group);
}

#[test]
fn place_of_a_single_object_is_not_linked() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::new(5.0, 0.0, 5.0)));
    let item = the_item(&take(&mut w, b, x).unwrap());
    let events = place_item(&mut w, b, item.id, Vec3::new(1.0, 0.0, 1.0)).unwrap();
    match &events[0].kind {
        EventKind::ObjectCreated { object, .. } => {
            assert_eq!(object.spec.link_group, 0);
            assert!(approx_vec(object.spec.position, Vec3::new(1.0, 0.0, 1.0)));
        }
        other => panic!("{other:?}"),
    }
}

#[test]
fn place_checks_ownership_bounds_and_limits() {
    let mut w = world_with(|c| c.limits.max_objects = 2);
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let owner = join(&mut w, "o", Role::Owner);
    let (x, _) = linked_pair(&mut w, b);
    let item = the_item(&take(&mut w, b, x).unwrap());

    // Not c's item: NotFound, even for an owner.
    assert!(matches!(place_item(&mut w, c, item.id, Vec3::ZERO), Err(WorldError::NotFound(_))));
    assert!(matches!(place_item(&mut w, owner, item.id, Vec3::ZERO), Err(WorldError::NotFound(_))));
    assert!(matches!(place_item(&mut w, b, 999, Vec3::ZERO), Err(WorldError::NotFound(_))));

    // Out of bounds rejects the whole item.
    let far = w.config().bounds_max + Vec3::splat(0.5);
    assert!(matches!(place_item(&mut w, b, item.id, far), Err(WorldError::OutOfBounds(_))));
    assert_eq!(w.object_count(), 0);

    // The object limit.
    place_item(&mut w, b, item.id, Vec3::ZERO).unwrap();
    assert!(matches!(
        place_item(&mut w, b, item.id, Vec3::ZERO),
        Err(WorldError::LimitExceeded(_))
    ));
    assert_eq!(w.object_count(), 2);
}

#[test]
fn a_visitor_cannot_place() {
    let mut w = world();
    let b = join(&mut w, "u", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let item = the_item(&take(&mut w, b, x).unwrap());
    // The same user, demoted by an owner.
    let o = join(&mut w, "o", Role::Owner);
    w.apply(o, Command::SetRole { user_id: "u".into(), role: Role::Visitor }, T0).unwrap();
    assert!(matches!(
        place_item(&mut w, b, item.id, Vec3::ZERO),
        Err(WorldError::PermissionDenied(_))
    ));
}

#[test]
fn rename_and_delete_belong_to_the_item_owner() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let item = the_item(&take(&mut w, b, x).unwrap());

    let rename = |w: &mut World, who, name: &str| {
        w.apply(who, Command::InventoryRename { item_id: item.id, name: name.to_owned() }, T0)
    };
    assert!(matches!(rename(&mut w, c, "x"), Err(WorldError::NotFound(_))));
    assert!(matches!(rename(&mut w, b, "  "), Err(WorldError::InvalidArgument(_))));
    assert!(matches!(rename(&mut w, b, &"n".repeat(65)), Err(WorldError::InvalidArgument(_))));
    let events = rename(&mut w, b, "  Chair ").unwrap();
    assert_eq!(events[0], Event::new(Audience::Only(b), EventKind::Ack));
    assert_eq!(the_item(&events).name, "Chair");
    assert_eq!(w.inventory_item(item.id).unwrap().name, "Chair");

    let delete = Command::InventoryDelete { item_id: item.id };
    assert!(matches!(w.apply(c, delete.clone(), T0), Err(WorldError::NotFound(_))));
    let events = w.apply(b, delete.clone(), T0).unwrap();
    assert_eq!(
        events,
        vec![
            Event::new(Audience::Only(b), EventKind::Ack),
            Event::new(Audience::Only(b), EventKind::InventoryRemoved { id: item.id }),
        ]
    );
    assert!(w.inventory_item(item.id).is_none());
    assert_eq!(w.object_count(), 0, "deleting an item leaves the world alone");
    assert!(matches!(w.apply(b, delete, T0), Err(WorldError::NotFound(_))));
}

#[test]
fn request_lists_only_the_actors_items() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let visitor = join(&mut w, "v", Role::Visitor);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, c, spec_at(Vec3::X));
    let ib = the_item(&take(&mut w, b, x).unwrap());
    take(&mut w, c, y).unwrap();
    let events = w.apply(b, Command::InventoryRequest, T0).unwrap();
    assert_eq!(events, vec![Event::new(Audience::Only(b), EventKind::InventoryList(vec![ib]))]);
    let events = w.apply(visitor, Command::InventoryRequest, T0).unwrap();
    assert_eq!(events, vec![Event::new(Audience::Only(visitor), EventKind::InventoryList(vec![]))]);
}

#[test]
fn a_visitor_can_delete_items_it_holds() {
    let mut w = world();
    let v = join(&mut w, "v", Role::Visitor);
    let item = InventoryItem {
        script_keys: Vec::new(),
        scripted_members: Vec::new(),
        touchable_members: Vec::new(),
        id: 50,
        owner: "v".into(),
        creator: "z".into(),
        name: "gift".into(),
        objects: vec![ObjectSpec::default()],
        copy: true,
        transfer: true,
        modify: true,
        worn_at: None,
        fit_position: Default::default(),
        fit_rotation: Quat::IDENTITY,
        fit_scale: Vec3::ONE,
        run_while_worn: true,
        scripted: false,
        touchable: false,
    };
    w.load_inventories(vec![item]);
    assert!(w.next_entity_id() > 50, "ids stay above loaded items");
    assert!(w.apply(v, Command::InventoryDelete { item_id: 50 }, T0).is_ok());
}

#[test]
fn item_ids_come_from_the_world_counter() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let y = create(&mut w, b, spec_at(Vec3::X));
    let i1 = the_item(&take(&mut w, b, x).unwrap()).id;
    let i2 = the_item(&take(&mut w, b, y).unwrap()).id;
    assert!(i1 > y && i2 > i1);
}
// ---- permissions and giving (SPEC 19.4) ----

type Flags = (bool, bool, bool);

fn flags(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    (copy, transfer, modify): Flags,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventorySetFlags { item_id: item, copy, transfer, modify }, T0)
}

fn give(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    to: EntityId,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryGive { item_id: item, avatar_id: to }, T0)
}

/// `maker` takes a fresh object into the inventory and sets the flags.
fn made_item(w: &mut World, maker: EntityId, f: Flags) -> EntityId {
    let spec = ObjectSpec { name: "hat".into(), ..spec_at(Vec3::new(2.0, 0.0, 0.0)) };
    let x = create(w, maker, spec);
    let item = the_item(&take(w, maker, x).unwrap());
    assert!(item.copy && item.transfer && item.modify, "a new item allows everything");
    flags(w, maker, item.id, f).unwrap();
    item.id
}

/// The creator gives a copy of a new item to `to`; returns the recipient's item.
fn gifted(w: &mut World, maker: EntityId, to: EntityId, f: Flags) -> EntityId {
    let id = made_item(w, maker, f);
    the_item(&give(w, maker, id, to).unwrap()).id
}

#[test]
fn only_the_creator_sets_flags() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let id = made_item(&mut w, a, (true, true, true));
    let events = flags(&mut w, a, id, (false, true, false)).unwrap();
    let item = the_item(&events);
    assert_eq!((item.copy, item.transfer, item.modify), (false, true, false));
    assert!(events.contains(&Event::new(Audience::Only(a), EventKind::Ack)));
    assert_eq!(w.inventory_item(id).unwrap(), &item);
    // b holds a copy with the same flags and may not change them.
    let held = the_item(&give(&mut w, a, id, b).unwrap()).id;
    assert!(matches!(
        flags(&mut w, b, held, (true, true, true)),
        Err(WorldError::PermissionDenied(_))
    ));
    assert!(!w.inventory_item(held).unwrap().copy);
    // Items of someone else, and unknown ones, are not found.
    assert!(matches!(flags(&mut w, a, held, (true, true, true)), Err(WorldError::NotFound(_))));
    assert!(matches!(flags(&mut w, a, 9999, (true, true, true)), Err(WorldError::NotFound(_))));
}

#[test]
fn give_with_copy_on_keeps_the_item_and_makes_a_new_one() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Visitor);
    let id = made_item(&mut w, a, (true, true, true));
    let events = give(&mut w, a, id, b).unwrap();
    assert!(events.contains(&Event::new(Audience::Only(a), EventKind::Ack)));
    assert!(!events.iter().any(|e| matches!(e.kind, EventKind::InventoryRemoved { .. })));
    let got = the_item(&events);
    assert!(
        events.iter().any(|e| e.audience == Audience::Only(b)
            && e.kind == EventKind::InventoryUpdated(got.clone()))
    );
    assert_ne!(got.id, id);
    assert_eq!(got.owner, "b".into());
    assert_eq!(got.creator, "a".into());
    assert_eq!(got.name, "hat");
    assert_eq!(got.objects, w.inventory_item(id).unwrap().objects);
    assert_eq!((got.copy, got.transfer, got.modify), (true, true, true));
    assert_eq!(w.inventory(&"a".into()).len(), 1);
    assert_eq!(w.inventory(&"b".into()).len(), 1);
    assert_eq!(w.inventory_item(id).unwrap().owner, "a".into());
}

#[test]
fn give_with_copy_off_moves_the_item() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    // The creator always has the right to copy, so giving makes a copy.
    let id = made_item(&mut w, a, (false, true, true));
    let to_b = the_item(&give(&mut w, a, id, b).unwrap());
    assert_ne!(to_b.id, id);
    assert_eq!(w.inventory_item(id).unwrap().owner, "a".into());
    assert!(!to_b.copy);
    // b is not the creator: with copy off the item moves on.
    let events = give(&mut w, b, to_b.id, c).unwrap();
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    assert!(
        events
            .contains(&Event::new(Audience::Only(b), EventKind::InventoryRemoved { id: to_b.id }))
    );
    let moved = the_item(&events);
    assert_eq!(moved.id, to_b.id);
    assert!(
        events.iter().any(|e| e.audience == Audience::Only(c)
            && e.kind == EventKind::InventoryUpdated(moved.clone()))
    );
    assert_eq!(moved.owner, "c".into());
    assert_eq!(moved.creator, "a".into());
    assert!(w.inventory(&"b".into()).is_empty());
    assert_eq!(w.inventory(&"c".into()).len(), 1);
    assert_eq!(w.inventory_item(to_b.id).unwrap().owner, "c".into());
}

#[test]
fn give_needs_transfer_unless_creator() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let id = made_item(&mut w, a, (true, true, true));
    let early = the_item(&give(&mut w, a, id, b).unwrap()).id;
    flags(&mut w, a, id, (true, false, true)).unwrap();
    assert!(give(&mut w, a, id, c).is_ok(), "the creator may always give");
    let late = the_item(&give(&mut w, a, id, b).unwrap()).id;
    assert!(matches!(give(&mut w, b, late, c), Err(WorldError::PermissionDenied(_))));
    assert_eq!(w.inventory_item(late).unwrap().owner, "b".into());
    assert!(give(&mut w, b, early, c).is_ok(), "the earlier copy still has transfer on");
}

#[test]
fn give_checks_item_recipient_and_limits() {
    let mut w = world_with(|c| c.limits.max_inventory_items = 1);
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let id = made_item(&mut w, a, (true, true, true));
    assert!(matches!(give(&mut w, a, 9999, b), Err(WorldError::NotFound(_))));
    assert!(matches!(give(&mut w, b, id, a), Err(WorldError::NotFound(_))), "not b's item");
    assert!(matches!(give(&mut w, a, id, 9999), Err(WorldError::NotFound(_))));
    assert!(matches!(give(&mut w, a, id, a), Err(WorldError::InvalidArgument(_))));
    assert!(give(&mut w, a, id, b).is_ok());
    assert!(matches!(give(&mut w, a, id, b), Err(WorldError::LimitExceeded(_))));
    assert_eq!(w.inventory(&"b".into()).len(), 1);
}

#[test]
fn place_with_copy_off_moves_the_item_out() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let held = gifted(&mut w, a, b, (false, true, true));
    let events = place_item(&mut w, b, held, Vec3::new(1.0, 0.0, 1.0)).unwrap();
    assert!(
        events.contains(&Event::new(Audience::Only(b), EventKind::InventoryRemoved { id: held }))
    );
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::ObjectCreated { .. })));
    assert!(w.inventory_item(held).is_none());
    assert!(w.inventory(&"b".into()).is_empty());
    assert!(matches!(place_item(&mut w, b, held, Vec3::ZERO), Err(WorldError::NotFound(_))));
}

#[test]
fn place_with_copy_on_keeps_the_item() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let held = gifted(&mut w, a, b, (true, true, true));
    let events = place_item(&mut w, b, held, Vec3::ZERO).unwrap();
    assert!(!events.iter().any(|e| matches!(e.kind, EventKind::InventoryRemoved { .. })));
    assert!(w.inventory_item(held).is_some());
}

#[test]
fn the_creator_is_not_bound_by_the_flags() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = made_item(&mut w, a, (false, false, false));
    assert!(
        the_item(
            &w.apply(a, Command::InventoryRename { item_id: id, name: "x".into() }, T0).unwrap()
        )
        .name
            == "x"
    );
    let events = place_item(&mut w, a, id, Vec3::ZERO).unwrap();
    assert!(!events.iter().any(|e| matches!(e.kind, EventKind::InventoryRemoved { .. })));
    assert!(w.inventory_item(id).is_some(), "the creator keeps a copy-off item when placing");
    let owner = events.iter().find_map(|e| match &e.kind {
        EventKind::ObjectCreated { object, .. } => Some(object.owner.clone()),
        _ => None,
    });
    assert_eq!(owner, Some("a".into()));
}

#[test]
fn place_with_modify_off_credits_the_creator() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let held = gifted(&mut w, a, b, (true, true, false));
    let events = place_item(&mut w, b, held, Vec3::new(1.0, 0.0, 1.0)).unwrap();
    let placed: Vec<_> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectCreated { object, .. } => Some(object.clone()),
            _ => None,
        })
        .collect();
    assert_eq!(placed.len(), 1);
    assert_eq!(placed[0].owner, "a".into());
    // The placer is no longer the owner, so cannot take it back.
    assert!(matches!(take(&mut w, b, placed[0].id), Err(WorldError::PermissionDenied(_))));
    // Nor can the placer edit it: it is locked, and only its owner may unlock it.
    assert!(placed[0].spec.locked);
    let edit = crate::types::ObjectPatch { name: Some("mine".into()), ..Default::default() };
    assert!(matches!(
        w.apply(b, Command::ObjectUpdate { id: placed[0].id, patch: edit.clone() }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
    assert!(w.apply(a, Command::ObjectUpdate { id: placed[0].id, patch: edit }, T0).is_ok());
    // With modify on, the placer owns the objects and may take them.
    let held = gifted(&mut w, a, b, (true, true, true));
    let events = place_item(&mut w, b, held, Vec3::new(5.0, 0.0, 5.0)).unwrap();
    let EventKind::ObjectCreated { object, .. } = &events[0].kind else { panic!() };
    assert_eq!(object.owner, "b".into());
    assert!(take(&mut w, b, object.id).is_ok());
}

#[test]
fn rename_needs_modify_but_delete_is_always_allowed() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let held = gifted(&mut w, a, b, (false, false, false));
    let rename = Command::InventoryRename { item_id: held, name: "mine".into() };
    assert!(matches!(w.apply(b, rename, T0), Err(WorldError::PermissionDenied(_))));
    assert_eq!(w.inventory_item(held).unwrap().name, "hat");
    assert!(w.apply(b, Command::InventoryDelete { item_id: held }, T0).is_ok());
    assert!(w.inventory_item(held).is_none());
}

// Origin is independent from the current permission owner. Every transition
// must retain the original tuple, including explicit false flags.
fn created_objects(events: &[Event]) -> Vec<crate::Object> {
    events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectCreated { object, .. } => Some(object.clone()),
            _ => None,
        })
        .collect()
}

#[test]
fn all_origin_flags_survive_creator_and_recipient_group_lifecycles() {
    use crate::{ObjectOrigin, ObjectPatch};
    for bits in 0..8 {
        for recipient_is_creator in [false, true] {
            let f = (bits & 1 != 0, bits & 2 != 0, bits & 4 != 0);
            let mut w = world();
            let a = join(&mut w, "a", Role::Builder);
            let b = join(&mut w, "b", Role::Builder);
            let c = join(&mut w, "c", Role::Builder);
            let (x, y) = linked_pair(&mut w, a);
            for id in [x, y] {
                let mut o = w.objects.get_mut(&id).unwrap();
                o.spec.texture = "picture".into();
                o.spec.mesh = "model".into();
                drop(o);
                w.set_script_flags(id, true, true).unwrap();
            }
            let original = the_item(&take(&mut w, a, x).unwrap());
            flags(&mut w, a, original.id, f).unwrap();
            let (holder, held) = if recipient_is_creator {
                (a, original.id)
            } else {
                (b, the_item(&give(&mut w, a, original.id, b).unwrap()).id)
            };
            let origin =
                ObjectOrigin { creator: "a".into(), copy: f.0, transfer: f.1, modify: f.2 };
            let placed = created_objects(&place_item(&mut w, holder, held, Vec3::ZERO).unwrap());
            assert_eq!(placed.len(), 2);
            assert!(placed.iter().all(|o| o.origin.as_ref() == Some(&origin)));
            assert_eq!(w.inventory_item(held).is_some(), recipient_is_creator || f.0);
            for o in &placed {
                assert_eq!(
                    o.owner.as_str(),
                    if recipient_is_creator || f.2 {
                        if recipient_is_creator { "a" } else { "b" }
                    } else {
                        "a"
                    }
                );
                assert_eq!(o.spec.locked, !recipient_is_creator && !f.2);
                assert!(o.scripted);
                assert_eq!(o.spec.texture, "picture");
                assert_eq!(o.spec.mesh, "model");
            }
            let before = w.objects().into_iter().cloned().collect::<Vec<_>>();
            let next_id = w.next_id;
            let duplicate =
                w.apply(holder, Command::ObjectDuplicate { id: placed[0].id, offset: Vec3::Z }, T0);
            if recipient_is_creator || f.0 {
                let copies = created_objects(&duplicate.unwrap());
                assert_eq!(copies.len(), 2);
                assert!(copies.iter().all(|o| o.origin.as_ref() == Some(&origin) && !o.scripted));
                for o in copies {
                    assert_eq!(o.owner, placed[0].owner);
                    assert_eq!(o.spec.locked, placed[0].spec.locked);
                }
            } else {
                assert!(matches!(duplicate, Err(WorldError::PermissionDenied(_))));
                assert_eq!(w.objects().into_iter().cloned().collect::<Vec<_>>(), before);
                assert_eq!(w.next_id, next_id);
            }
            let edit = w.apply(
                holder,
                Command::ObjectUpdate {
                    id: placed[0].id,
                    patch: ObjectPatch { text: Some("edited".into()), ..Default::default() },
                },
                T0,
            );
            assert_eq!(edit.is_ok(), recipient_is_creator || f.2);
            let taker = if !recipient_is_creator && !f.2 {
                assert!(matches!(
                    take(&mut w, b, placed[0].id),
                    Err(WorldError::PermissionDenied(_))
                ));
                a // Existing no-modify ownership rule; no new recipient take right.
            } else {
                holder
            };
            let taken = the_item(&take(&mut w, taker, placed[0].id).unwrap());
            assert_eq!(taken.creator, origin.creator);
            assert_eq!((taken.copy, taken.transfer, taken.modify), f);
            assert_eq!(taken.objects.len(), 2);
            assert_eq!(taken.scripted_members, vec![0, 1]);
            assert!(taken.objects.iter().all(|s| s.texture == "picture" && s.mesh == "model"));
            let giving = give(&mut w, taker, taken.id, c);
            if taker == a || f.1 {
                let given = the_item(&giving.unwrap());
                assert_eq!(given.creator.as_str(), "a");
                assert_eq!((given.copy, given.transfer, given.modify), f);
            } else {
                assert!(matches!(giving, Err(WorldError::PermissionDenied(_))));
                assert_eq!(w.inventory_item(taken.id), Some(&taken));
            }
        }
    }
}

#[test]
fn mixed_origin_groups_must_be_unlinked_before_taking() {
    use crate::ObjectOrigin;
    for different_creator in [false, true] {
        let mut w = world();
        let a = join(&mut w, "a", Role::Builder);
        let owner = join(&mut w, "owner", Role::Owner);
        let (x, y) = linked_pair(&mut w, a);
        let origin = ObjectOrigin {
            creator: if different_creator { "b" } else { "a" }.into(),
            copy: different_creator,
            transfer: true,
            modify: true,
        };
        w.objects.get_mut(&y).unwrap().origin = Some(origin.clone());
        let before = w.objects().into_iter().cloned().collect::<Vec<_>>();
        let next = w.next_id;
        let Err(WorldError::InvalidArgument(message)) = take(&mut w, owner, x) else {
            panic!("mixed take must fail")
        };
        assert!(message.contains("unlink"));
        assert_eq!(w.objects().into_iter().cloned().collect::<Vec<_>>(), before);
        assert_eq!(w.next_id, next);
        assert!(w.inventory(&"owner".into()).is_empty());
        w.apply(owner, Command::ObjectUnlink { id: x }, T0).unwrap();
        let first = the_item(&take(&mut w, owner, x).unwrap());
        let second = the_item(&take(&mut w, owner, y).unwrap());
        assert_eq!(first.creator.as_str(), "a");
        assert_eq!(second.creator, origin.creator);
        assert_eq!(
            (second.copy, second.transfer, second.modify),
            (origin.copy, origin.transfer, origin.modify)
        );
    }
}

#[test]
fn unlocked_no_modify_objects_still_refuse_shape_and_script_changes() {
    use crate::ObjectPatch;
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let owner = join(&mut w, "owner", Role::Owner);
    let held = gifted(&mut w, a, b, (true, false, false));
    let placed = created_objects(&place_item(&mut w, b, held, Vec3::ZERO).unwrap()).remove(0);
    let origin = placed.origin.clone();
    let unlock = ObjectPatch { locked: Some(false), ..Default::default() };
    w.apply(a, Command::ObjectUpdate { id: placed.id, patch: unlock }, T0).unwrap();
    for command in [
        Command::ObjectUpdate {
            id: placed.id,
            patch: ObjectPatch { shape: Some(crate::Shape::Sphere), ..Default::default() },
        },
        Command::ScriptGet { id: placed.id },
        Command::ScriptSet { id: placed.id, source: "function on_touch() end".into() },
        Command::ObjectDelete { id: placed.id },
    ] {
        let before = w.objects().into_iter().cloned().collect::<Vec<_>>();
        assert!(matches!(w.apply(b, command.clone(), T0), Err(WorldError::PermissionDenied(_))));
        assert_eq!(w.objects().into_iter().cloned().collect::<Vec<_>>(), before);
        w.apply(owner, command.clone(), T0).unwrap();
        if let Some(o) = w.object(placed.id) {
            assert_eq!(o.origin, origin);
        }
    }
}

#[test]
fn a_forbidden_group_member_refuses_duplicate_without_ids_or_events() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let (x, y) = linked_pair(&mut w, a);
    w.objects.get_mut(&y).unwrap().origin.as_mut().unwrap().copy = false;
    let before = w.objects().into_iter().cloned().collect::<Vec<_>>();
    let next = w.next_id;
    assert!(matches!(
        w.apply(b, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
    assert_eq!(w.objects().into_iter().cloned().collect::<Vec<_>>(), before);
    assert_eq!(w.next_id, next);
    // Creator exemption still permits copying that exact group.
    assert_eq!(
        created_objects(
            &w.apply(a, Command::ObjectDuplicate { id: x, offset: Vec3::Z }, T0).unwrap()
        )
        .len(),
        2
    );
}

#[test]
fn a_third_builder_cannot_take_a_copy_of_a_no_transfer_object() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    // A gives B an item that may be copied and changed but not passed on; B places it.
    let held = gifted(&mut w, a, b, (true, false, true));
    let placed = created_objects(&place_item(&mut w, b, held, Vec3::new(1.0, 0.0, 1.0)).unwrap());
    assert_eq!(placed[0].owner, "b".into());

    // C may copy it (copy is on), but the copy stays B's, so C cannot take it into C's inventory.
    let copies = created_objects(
        &w.apply(c, Command::ObjectDuplicate { id: placed[0].id, offset: Vec3::X }, T0).unwrap(),
    );
    assert_eq!(copies.len(), 1);
    assert_eq!(copies[0].owner, "b".into(), "a no-transfer copy stays with the object's owner");
    assert_eq!(copies[0].origin.as_ref().unwrap().creator, "a".into());
    assert!(matches!(take(&mut w, c, copies[0].id), Err(WorldError::PermissionDenied(_))));
    assert!(w.inventory(&"c".into()).is_empty(), "C holds nothing of A's");
    // B, who holds it, may take the copy back as before.
    assert!(take(&mut w, b, copies[0].id).is_ok());

    // The same when the creator placed it: C's copy is A's.
    let own = made_item(&mut w, a, (true, false, true));
    let placed = created_objects(&place_item(&mut w, a, own, Vec3::new(5.0, 0.0, 5.0)).unwrap());
    let copies = created_objects(
        &w.apply(c, Command::ObjectDuplicate { id: placed[0].id, offset: Vec3::X }, T0).unwrap(),
    );
    assert_eq!(copies[0].owner, "a".into());
    assert!(matches!(take(&mut w, c, copies[0].id), Err(WorldError::PermissionDenied(_))));

    // With transfer on, a copy still belongs to whoever made it, as before.
    let free = gifted(&mut w, a, b, (true, true, true));
    let placed = created_objects(&place_item(&mut w, b, free, Vec3::new(9.0, 0.0, 9.0)).unwrap());
    let copies = created_objects(
        &w.apply(c, Command::ObjectDuplicate { id: placed[0].id, offset: Vec3::X }, T0).unwrap(),
    );
    assert_eq!(copies[0].owner, "c".into());
    assert!(take(&mut w, c, copies[0].id).is_ok());
}

#[test]
fn flag_changes_apply_to_future_placements_and_linking_never_rewrites_origin() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let original = made_item(&mut w, a, (true, true, true));
    let first = created_objects(&place_item(&mut w, a, original, Vec3::ZERO).unwrap()).remove(0);
    flags(&mut w, a, original, (false, false, false)).unwrap();
    let second = created_objects(&place_item(&mut w, a, original, Vec3::X).unwrap()).remove(0);
    assert!(w.object(first.id).unwrap().origin.as_ref().unwrap().copy);
    assert!(!w.object(second.id).unwrap().origin.as_ref().unwrap().copy);
    let origins = (first.origin.clone(), second.origin.clone());
    w.apply(a, Command::ObjectLink { ids: vec![first.id, second.id] }, T0).unwrap();
    assert_eq!(w.object(first.id).unwrap().origin, origins.0);
    assert_eq!(w.object(second.id).unwrap().origin, origins.1);
    assert!(matches!(take(&mut w, a, first.id), Err(WorldError::InvalidArgument(_))));
    w.apply(a, Command::ObjectUnlink { id: first.id }, T0).unwrap();
    assert_eq!(w.object(first.id).unwrap().origin, origins.0);
    assert_eq!(w.object(second.id).unwrap().origin, origins.1);
}

#[test]
fn duplicate_reports_a_forbidden_member_before_the_capacity_limit() {
    let mut w = world_with(|c| c.limits.max_objects = 2);
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let (x, y) = linked_pair(&mut w, a);
    w.objects.get_mut(&y).unwrap().origin.as_mut().unwrap().copy = false;
    // The world is full (2 of 2) and B may not copy: the permission refusal wins.
    assert!(matches!(
        w.apply(b, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
    // A may copy it, so for A the capacity limit is the reason.
    assert!(matches!(
        w.apply(a, Command::ObjectDuplicate { id: x, offset: Vec3::X }, T0),
        Err(WorldError::LimitExceeded(_))
    ));
}

#[test]
fn changing_flags_of_a_worn_item_announces_the_worn_list() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = made_item(&mut w, a, (true, true, true));
    w.apply(a, Command::InventoryWear { item_id: id, point: crate::types::AttachPoint::Head }, T0)
        .unwrap();
    let events = flags(&mut w, a, id, (false, true, true)).unwrap();
    let worn = events.iter().find_map(|e| match &e.kind {
        EventKind::AvatarWorn { avatar, items } => {
            Some((*avatar, items.clone(), e.audience.clone()))
        }
        _ => None,
    });
    let (avatar, items, audience) = worn.expect("AvatarWorn is announced");
    assert_eq!((avatar, audience), (a, Audience::All));
    assert_eq!(items.len(), 1);
    assert!(!items[0].copy, "the announced item carries the new flags");
}
