//! Several scripts in one item (SPEC 19.6.1): each scripted member keeps its
//! script, and each script has its own key.

use super::*;
use crate::error::WorldError;
use crate::types::{AttachPoint, InventoryItem, ObjectSpec};

/// Two linked objects, both scripted, taken as one item. Returns the item.
fn two_scripted_item(w: &mut World, actor: EntityId) -> InventoryItem {
    let x =
        create(w, actor, ObjectSpec { name: "hat".into(), ..spec_at(Vec3::new(2.0, 0.0, 0.0)) });
    let y = create(w, actor, spec_at(Vec3::new(4.0, 2.0, 0.0)));
    w.apply(actor, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    w.set_script_flags(x, true, false).unwrap();
    w.set_script_flags(y, true, true).unwrap();
    w.apply(actor, Command::InventoryTake { object_id: x }, T0).unwrap();
    w.inventory(&w.avatar(actor).unwrap().user_id.clone())[0].clone()
}

fn created(events: &[Event]) -> Vec<EntityId> {
    events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ObjectCreated { object, .. } => Some(object.id),
            _ => None,
        })
        .collect()
}

#[test]
fn an_item_with_two_scripts_has_a_key_for_each_and_the_first_is_the_items_own() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let item = two_scripted_item(&mut w, b);
    assert_eq!(item.scripted_members, vec![0, 1]);
    assert_eq!(item.script_keys.len(), 1);
    assert_ne!(item.script_keys[0].1, item.id);
    assert_eq!(w.item_script_key(item.id, 0), Some(item.id));
    assert_eq!(w.item_script_key(item.id, 1), Some(item.script_keys[0].1));
    assert_eq!(w.item_script_key(item.id, 2), None, "the item has two members");
    assert_eq!(w.script_owner(item.id), Some((item.id, 0)));
    assert_eq!(w.script_owner(item.script_keys[0].1), Some((item.id, 1)));
    assert_eq!(w.script_owner(999_999), None);
}

#[test]
fn placing_gives_each_scripted_member_its_script_back() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let item = two_scripted_item(&mut w, b);
    let events = w
        .apply(
            b,
            Command::InventoryPlace { item_id: item.id, position: Vec3::new(8.0, 0.0, 8.0) },
            T0,
        )
        .unwrap();
    let new_ids = created(&events);
    assert_eq!(new_ids.len(), 2);
    let copies: Vec<(EntityId, EntityId)> = events
        .iter()
        .filter_map(|e| match &e.kind {
            // Placing your own item copies it: the item keeps its scripts.
            EventKind::ScriptCopied { from, to, moved: false } => Some((*from, *to)),
            _ => None,
        })
        .collect();
    assert_eq!(copies.len(), 2, "one script for each member");
    assert!(copies.iter().any(|(from, _)| *from == item.id));
    assert!(copies.iter().any(|(from, _)| *from == item.script_keys[0].1));
    for (_, to) in &copies {
        assert!(new_ids.contains(to), "each script goes to a placed object");
    }
}

#[test]
fn each_running_worn_script_counts_towards_the_limit() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let item = two_scripted_item(&mut w, b);
    assert_eq!(w.scripted_count(), 0);
    w.apply(b, Command::InventoryWear { item_id: item.id, point: AttachPoint::Head }, T0).unwrap();
    assert_eq!(w.scripted_count(), 2, "both scripts run while worn");
    w.apply(b, Command::InventoryTakeOff { item_id: item.id }, T0).unwrap();
    assert_eq!(w.scripted_count(), 0);
}

#[test]
fn a_touch_on_a_worn_item_reaches_only_the_member_touched() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let v = join(&mut w, "v", Role::Visitor);
    let item = two_scripted_item(&mut w, b);
    w.apply(b, Command::InventoryWear { item_id: item.id, point: AttachPoint::Head }, T0).unwrap();
    place(&mut w, b, Vec3::new(10.0, 0.0, 10.0), 0.0);
    place(&mut w, v, Vec3::new(12.0, 0.0, 10.0), 0.0);
    let key = item.script_keys[0].1;
    // Member 0 does not handle touch (only member 1 does, set in the helper).
    w.set_script_flags(key, true, true).unwrap();
    assert!(matches!(
        w.apply(v, Command::ObjectTouch { id: item.id, member: 0 }, T0),
        Err(WorldError::InvalidArgument(_))
    ));
    let events = w.apply(v, Command::ObjectTouch { id: item.id, member: 1 }, T0).unwrap();
    assert!(events.iter().any(|e| matches!(
        &e.kind,
        EventKind::ObjectTouched { object, .. } if *object == key
    )));
}

#[test]
fn a_copy_of_a_scripted_item_gets_keys_of_its_own() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let _v = join(&mut w, "v", Role::Visitor);
    let item = two_scripted_item(&mut w, b);
    let v_avatar = join(&mut w, "v2", Role::Visitor);
    let events =
        w.apply(b, Command::InventoryGive { item_id: item.id, avatar_id: v_avatar }, T0).unwrap();
    let copy = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(copy) if copy.id != item.id => Some(copy.clone()),
            _ => None,
        })
        .expect("the copy");
    assert_eq!(copy.scripted_members, vec![0, 1]);
    assert_eq!(copy.script_keys.len(), 1);
    assert_ne!(copy.script_keys[0].1, item.script_keys[0].1, "the copy has keys of its own");
    let copied: Vec<(EntityId, EntityId)> = events
        .iter()
        .filter_map(|e| match &e.kind {
            EventKind::ScriptCopied { from, to, moved: false } => Some((*from, *to)),
            _ => None,
        })
        .collect();
    assert_eq!(copied.len(), 2);
    assert!(copied.contains(&(item.id, copy.id)));
    assert!(copied.contains(&(item.script_keys[0].1, copy.script_keys[0].1)));
}
