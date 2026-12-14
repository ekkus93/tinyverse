//! Scripts on items and worn items (SPEC 19.6).

use super::*;
use crate::error::WorldError;
use crate::types::{AttachPoint, Avatar, Color, InventoryItem, ObjectPatch};

/// A scripted object of `actor`'s, taken into the inventory. Returns the
/// item id and the events of the take.
fn scripted_item(w: &mut World, actor: EntityId) -> (EntityId, Vec<Event>) {
    let x = create(w, actor, spec_at(Vec3::new(3.0, 0.5, 3.0)));
    w.set_script_flags(x, true, true).unwrap();
    let events = w.apply(actor, Command::InventoryTake { object_id: x }, T0).unwrap();
    (item_of(&events).id, events)
}

fn item_of(events: &[Event]) -> InventoryItem {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.clone()),
            _ => None,
        })
        .expect("InventoryUpdated")
}

fn wear(w: &mut World, actor: EntityId, item: EntityId) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryWear { item_id: item, point: AttachPoint::Head }, T0)
}

fn run_while_worn(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    on: bool,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryRunWhileWornSet { item_id: item, run_while_worn: on }, T0)
}

fn started(events: &[Event]) -> Option<(EntityId, Avatar)> {
    events.iter().find_map(|e| match &e.kind {
        EventKind::WornScriptStarted { item, wearer } => {
            assert_eq!(e.audience, Audience::Host);
            Some((*item, (**wearer).clone()))
        }
        _ => None,
    })
}

fn stopped(events: &[Event]) -> Option<(EntityId, Avatar)> {
    events.iter().find_map(|e| match &e.kind {
        EventKind::WornScriptStopped { item, wearer } => {
            assert_eq!(e.audience, Audience::Host);
            Some((*item, (**wearer).clone()))
        }
        _ => None,
    })
}

fn copied(events: &[Event]) -> Option<(EntityId, EntityId, bool)> {
    events.iter().find_map(|e| match &e.kind {
        EventKind::ScriptCopied { from, to, moved } => {
            assert_eq!(e.audience, Audience::Host);
            Some((*from, *to, *moved))
        }
        _ => None,
    })
}

fn position_of(events: &[Event], kind: fn(&EventKind) -> bool) -> usize {
    events.iter().position(|e| kind(&e.kind)).expect("event present")
}

// --- a quick rejoin ---

#[test]
fn a_quick_rejoin_starts_the_worn_script_again() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let (item, _) = scripted_item(&mut w, a);
    wear(&mut w, a, item).unwrap();
    let left = w.leave(a, T0 + 1_000);
    assert_eq!(stopped(&left).map(|(i, _)| i), Some(item), "on_take_off at the leave");
    let (a2, events) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    let (started_item, wearer) = started(&events).expect("WornScriptStarted");
    assert_eq!((started_item, wearer.id), (item, a2));
    assert_eq!(wearer.worn.len(), 1, "the wearer already wears it");
    assert!(w.worn_script_runs(item));
}

#[test]
fn a_quick_rejoin_leaves_a_script_off_past_the_script_limit() {
    let mut w = world_with(|c| c.limits.max_scripted_objects = 1);
    let a = join(&mut w, "a", Role::Builder);
    let (item, _) = scripted_item(&mut w, a);
    wear(&mut w, a, item).unwrap();
    w.leave(a, T0 + 1_000);
    // Meanwhile another scripted object takes the only slot.
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::new(-3.0, 0.5, 3.0)));
    w.set_script_flags(x, true, false).unwrap();
    let (a2, events) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert!(started(&events).is_none());
    assert!(w.avatar(a2).unwrap().worn.is_empty(), "stays off");
    assert_eq!(w.inventory_item(item).unwrap().worn_at, None);
}

// --- take and place move the script ---

#[test]
fn taking_a_scripted_object_moves_its_script_into_the_item() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let mut named = spec_at(Vec3::X);
    named.name = "lamp".into();
    let y = create(&mut w, b, named);
    w.apply(b, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    w.set_script_flags(y, true, true).unwrap();
    let events = w.apply(b, Command::InventoryTake { object_id: x }, T0).unwrap();
    let item = item_of(&events);
    assert!(item.scripted && item.run_while_worn && !item.touchable);
    assert_eq!(item.objects[1].name, "lamp", "members keep their order in the item");
    assert_eq!(item.scripted_members, vec![1], "only the lamp has a script");
    // The first member's script is kept under the item's id; the lamp's under a key of its own (SPEC 19.6.1).
    let key = item.script_keys[0].1;
    assert_ne!(key, item.id);
    assert_eq!(copied(&events), Some((y, key, true)));
    let copy_at = position_of(&events, |k| matches!(k, EventKind::ScriptCopied { .. }));
    let deleted_at = position_of(&events, |k| matches!(k, EventKind::ObjectDeleted { .. }));
    assert!(copy_at < deleted_at, "the script moves before its object goes");
    assert_eq!(w.scripted_count(), 0, "an item in the inventory runs nothing");
}

#[test]
fn taking_an_unscripted_object_copies_no_script() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let events = w.apply(b, Command::InventoryTake { object_id: x }, T0).unwrap();
    assert!(!item_of(&events).scripted);
    assert_eq!(copied(&events), None);
}

#[test]
fn placing_a_scripted_item_copies_its_script_to_the_first_object() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let place = Command::InventoryPlace { item_id: item, position: Vec3::new(1.0, 0.5, 1.0) };
    let events = w.apply(b, place, T0).unwrap();
    let created = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::ObjectCreated { object, .. } => Some(object.clone()),
            _ => None,
        })
        .unwrap();
    assert!(created.scripted, "counted at once; the host sets touchable");
    assert_eq!(copied(&events), Some((item, created.id, false)));
    assert!(w.inventory_item(item).is_some_and(|i| i.scripted), "the item keeps its script");
    assert_eq!(w.scripted_count(), 1);
}

#[test]
fn placing_a_one_of_a_kind_item_moves_its_script() {
    let mut w = world();
    let maker = join(&mut w, "maker", Role::Builder);
    let (item, _) = scripted_item(&mut w, maker);
    w.apply(
        maker,
        Command::InventorySetFlags { item_id: item, copy: false, transfer: true, modify: true },
        T0,
    )
    .unwrap();
    let b = join(&mut w, "b", Role::Builder);
    // The creator gives a copy; for its new owner it is one of a kind.
    let given = w.apply(maker, Command::InventoryGive { item_id: item, avatar_id: b }, T0);
    let item = item_of(&given.unwrap()).id;
    let events =
        w.apply(b, Command::InventoryPlace { item_id: item, position: Vec3::ONE }, T0).unwrap();
    let (from, _, moved) = copied(&events).unwrap();
    assert!(from == item && moved);
    let copy_at = position_of(&events, |k| matches!(k, EventKind::ScriptCopied { .. }));
    let removed_at = position_of(&events, |k| matches!(k, EventKind::InventoryRemoved { .. }));
    assert!(copy_at < removed_at);
    assert!(w.inventory_item(item).is_none());
}

#[test]
fn placing_a_scripted_item_respects_the_scripted_object_limit() {
    let mut w = world_with(|c| c.limits.max_scripted_objects = 1);
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let other = create(&mut w, b, spec_at(Vec3::ZERO));
    w.set_script_flags(other, true, false).unwrap();
    let place = Command::InventoryPlace { item_id: item, position: Vec3::ONE };
    assert!(matches!(w.apply(b, place, T0), Err(WorldError::LimitExceeded(_))));
    assert_eq!(w.object_count(), 1);
}

#[test]
fn giving_a_copy_copies_the_script() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, a);
    let events = w.apply(a, Command::InventoryGive { item_id: item, avatar_id: b }, T0).unwrap();
    let given = item_of(&events);
    assert!(given.scripted && given.id != item);
    assert_eq!(copied(&events), Some((item, given.id, false)));
}

// --- the setting and the world switch ---

#[test]
fn the_owner_switches_run_while_worn() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let events = run_while_worn(&mut w, b, item, false).unwrap();
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    assert!(!item_of(&events).run_while_worn);
    assert_eq!(started(&events), None);
    assert_eq!(stopped(&events), None, "nothing ran");
    let other = join(&mut w, "c", Role::Builder);
    assert!(matches!(run_while_worn(&mut w, other, item, true), Err(WorldError::NotFound(_))));
}

#[test]
fn run_while_worn_needs_modify_unless_creator() {
    let mut w = world();
    let maker = join(&mut w, "maker", Role::Builder);
    let (item, _) = scripted_item(&mut w, maker);
    w.apply(
        maker,
        Command::InventorySetFlags { item_id: item, copy: true, transfer: true, modify: false },
        T0,
    )
    .unwrap();
    assert!(run_while_worn(&mut w, maker, item, false).is_ok(), "the creator is exempt");
    let b = join(&mut w, "b", Role::Builder);
    let events =
        w.apply(maker, Command::InventoryGive { item_id: item, avatar_id: b }, T0).unwrap();
    let theirs = item_of(&events).id;
    assert!(matches!(
        run_while_worn(&mut w, b, theirs, true),
        Err(WorldError::PermissionDenied(_))
    ));
    assert!(matches!(
        w.apply(b, Command::InventoryScriptGet { member: 0, item_id: theirs }, T0),
        Err(WorldError::PermissionDenied(_))
    ));
}

#[test]
fn switching_run_while_worn_starts_and_stops_a_worn_script() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    assert!(started(&wear(&mut w, b, item).unwrap()).is_some());
    w.set_script_flags(item, true, true).unwrap();
    let events = run_while_worn(&mut w, b, item, false).unwrap();
    assert_eq!(stopped(&events).map(|(i, a)| (i, a.id)), Some((item, b)));
    assert!(!w.inventory_item(item).unwrap().touchable);
    assert_eq!(w.scripted_count(), 0);
    let events = run_while_worn(&mut w, b, item, true).unwrap();
    assert_eq!(started(&events).map(|(i, a)| (i, a.id)), Some((item, b)));
    assert_eq!(w.scripted_count(), 1);
}

#[test]
fn wearing_starts_the_script_and_taking_off_stops_it() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let events = wear(&mut w, b, item).unwrap();
    assert_eq!(started(&events).map(|(i, a)| (i, a.id)), Some((item, b)));
    assert!(w.worn_script_runs(item));
    assert_eq!(w.scripted_count(), 1);
    let subject = w.script_subject(item).expect("a running worn script has a subject");
    assert_eq!(subject.owner, "b".into());
    assert_eq!(subject.spec.position, w.avatar(b).unwrap().transform.position);
    let events = w.apply(b, Command::InventoryTakeOff { item_id: item }, T0).unwrap();
    assert_eq!(stopped(&events).map(|(i, a)| (i, a.id)), Some((item, b)));
    assert!(!w.worn_script_runs(item));
    assert!(w.script_subject(item).is_none());
    assert_eq!(w.scripted_count(), 0);
}

#[test]
fn an_unscripted_or_switched_off_item_starts_nothing() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let plain = item_of(&w.apply(b, Command::InventoryTake { object_id: x }, T0).unwrap()).id;
    assert_eq!(started(&wear(&mut w, b, plain).unwrap()), None);
    let (item, _) = scripted_item(&mut w, b);
    run_while_worn(&mut w, b, item, false).unwrap();
    let events = w
        .apply(b, Command::InventoryWear { item_id: item, point: AttachPoint::Chest }, T0)
        .unwrap();
    assert_eq!(started(&events), None);
    assert!(!w.worn_script_runs(item));
}

#[test]
fn the_world_switch_turns_worn_scripts_off() {
    for (scripts, worn) in [(true, false), (false, true)] {
        let mut w = world_with(|c| {
            c.scripts_enabled = scripts;
            c.worn_scripts = worn;
        });
        let b = join(&mut w, "b", Role::Builder);
        let (item, _) = scripted_item(&mut w, b);
        assert_eq!(started(&wear(&mut w, b, item).unwrap()), None);
        assert!(!w.worn_script_runs(item));
        assert!(w.script_subject(item).is_none());
    }
}

// --- the limit ---

#[test]
fn wearing_over_the_scripted_object_limit_is_refused() {
    let mut w = world_with(|c| c.limits.max_scripted_objects = 1);
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let other = create(&mut w, b, spec_at(Vec3::ZERO));
    w.set_script_flags(other, true, false).unwrap();
    assert!(matches!(wear(&mut w, b, item), Err(WorldError::LimitExceeded(_))));
    assert!(w.inventory_item(item).unwrap().worn_at.is_none(), "nothing changed");
    // Without its script running, the item may be worn.
    run_while_worn(&mut w, b, item, false).unwrap();
    wear(&mut w, b, item).unwrap();
    assert!(matches!(run_while_worn(&mut w, b, item, true), Err(WorldError::LimitExceeded(_))));
    assert!(!w.inventory_item(item).unwrap().run_while_worn, "nothing changed");
    // The worn script counts against objects too.
    w.set_script_flags(other, false, false).unwrap();
    run_while_worn(&mut w, b, item, true).unwrap();
    let another = create(&mut w, b, spec_at(Vec3::X));
    assert!(matches!(
        w.apply(b, Command::ScriptSet { id: another, source: "x = 1".into() }, T0),
        Err(WorldError::LimitExceeded(_))
    ));
}

// --- leaving and deleting ---

#[test]
fn leaving_takes_off_and_stops_worn_scripts() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let watcher = join(&mut w, "w", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    wear(&mut w, b, item).unwrap();
    w.set_script_flags(item, true, true).unwrap();
    let events = w.leave(b, T0);
    assert_eq!(stopped(&events).map(|(i, a)| (i, a.id)), Some((item, b)));
    let left_at = position_of(&events, |k| matches!(k, EventKind::AvatarLeft { .. }));
    let stop_at = position_of(&events, |k| matches!(k, EventKind::WornScriptStopped { .. }));
    assert!(stop_at < left_at);
    let item = w.inventory_item(item).unwrap();
    assert!(item.worn_at.is_none() && !item.touchable && item.scripted);
    assert_eq!(w.scripted_count(), 0);
    let _ = watcher;
}

#[test]
fn deleting_a_worn_item_stops_its_script() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    wear(&mut w, b, item).unwrap();
    let events = w.apply(b, Command::InventoryDelete { item_id: item }, T0).unwrap();
    assert_eq!(stopped(&events).map(|(i, _)| i), Some(item));
    assert_eq!(w.scripted_count(), 0);
}

// --- touch ---

#[test]
fn a_touchable_worn_item_is_touched_within_range_of_the_wearer() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let v = join(&mut w, "v", Role::Visitor);
    let (item, _) = scripted_item(&mut w, b);
    wear(&mut w, b, item).unwrap();
    let touch = || Command::ObjectTouch { member: 0, id: item };
    assert!(matches!(w.apply(v, touch(), T0), Err(WorldError::InvalidArgument(_))));
    let events = w.set_script_flags(item, true, true).unwrap();
    assert!(w.inventory_item(item).unwrap().touchable);
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::AvatarWorn { .. })));
    place(&mut w, b, Vec3::new(10.0, 0.0, 10.0), 0.0);
    place(&mut w, v, Vec3::new(12.0, 0.0, 10.0), 0.0);
    let events = w.apply(v, touch(), T0).unwrap();
    assert!(events.iter().any(|e| matches!(
        &e.kind,
        EventKind::ObjectTouched { object, by } if *object == item && by.id == v
    )));
    let radius = w.config().limits.touch_radius;
    place(&mut w, v, Vec3::new(10.0 + radius + 0.5, 0.0, 10.0), 0.0);
    assert!(matches!(w.apply(v, touch(), T0), Err(WorldError::InvalidArgument(_))));
}

#[test]
fn touchable_is_only_kept_while_the_script_runs() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    w.set_script_flags(item, true, true).unwrap();
    assert!(!w.inventory_item(item).unwrap().touchable, "not worn");
    assert!(matches!(
        w.apply(b, Command::ObjectTouch { member: 0, id: item }, T0),
        Err(WorldError::NotFound(_))
    ));
}

// --- what a worn script may do ---

#[test]
fn a_worn_script_changes_colour_and_text_but_cannot_move_the_item() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let unworn = ObjectPatch { text: Some("hi".into()), ..Default::default() };
    assert!(matches!(w.script_update(item, unworn), Err(WorldError::InvalidArgument(_))));
    wear(&mut w, b, item).unwrap();
    let red = Color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 };
    let patch = ObjectPatch { color: Some(red), text: Some("hi".into()), ..Default::default() };
    let events = w.script_update(item, patch).unwrap();
    assert_eq!(item_of(&events).objects[0].color, red);
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::AvatarWorn { .. })));
    assert_eq!(w.inventory_item(item).unwrap().objects[0].text, "hi");
    let moving = ObjectPatch { position: Some(Vec3::ONE), ..Default::default() };
    match w.script_update(item, moving) {
        Err(WorldError::InvalidArgument(m)) => assert!(m.contains("cannot be moved")),
        other => panic!("{other:?}"),
    }
}

#[test]
fn a_worn_script_speaks_from_its_wearer_under_the_item_name() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    wear(&mut w, b, item).unwrap();
    let events = w.script_say(item, "hello", T0).unwrap();
    match &events[0].kind {
        EventKind::Chat(entry) => {
            assert_eq!(entry.sender_object, Some(item));
            assert_eq!(entry.sender_name, w.inventory_item(item).unwrap().name);
            assert_eq!(entry.sender_user, "b".into());
        }
        other => panic!("{other:?}"),
    }
    assert!(matches!(&events[0].audience, Audience::Set(set) if set.contains(&b)));
}

// --- reading and setting an item's script ---

#[test]
fn item_scripts_are_read_and_set_through_the_host() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let events = w.apply(b, Command::InventoryScriptGet { member: 0, item_id: item }, T0).unwrap();
    assert_eq!(
        events,
        vec![Event::new(Audience::Host, EventKind::ItemScriptRequested { member: 0, item, by: b })]
    );
    let set = |source: &str| Command::InventoryScriptSet {
        member: 0,
        item_id: item,
        source: source.into(),
    };
    let events = w.apply(b, set("x = 1"), T0).unwrap();
    assert_eq!(
        events,
        vec![Event::new(
            Audience::Host,
            EventKind::ItemScriptSubmitted { member: 0, item, by: b, source: "x = 1".into() }
        )]
    );
    let long = "x".repeat(w.config().limits.max_script_bytes + 1);
    assert!(matches!(w.apply(b, set(&long), T0), Err(WorldError::InvalidArgument(_))));
    wear(&mut w, b, item).unwrap();
    match w.apply(b, set("x = 2"), T0) {
        Err(WorldError::PermissionDenied(m)) => assert_eq!(m, "take it off first"),
        other => panic!("{other:?}"),
    }
    let other = join(&mut w, "c", Role::Owner);
    assert!(matches!(
        w.apply(other, Command::InventoryScriptGet { member: 0, item_id: item }, T0),
        Err(WorldError::NotFound(_))
    ));
}

#[test]
fn item_scripts_cannot_be_set_with_scripting_off() {
    let mut w = world_with(|c| c.scripts_enabled = false);
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let item = item_of(&w.apply(b, Command::InventoryTake { object_id: x }, T0).unwrap()).id;
    let set = Command::InventoryScriptSet { member: 0, item_id: item, source: "x = 1".into() };
    assert!(matches!(w.apply(b, set, T0), Err(WorldError::ScriptsDisabled)));
}

#[test]
fn the_host_sets_whether_an_item_has_a_script() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let x = create(&mut w, b, spec_at(Vec3::ZERO));
    let item = item_of(&w.apply(b, Command::InventoryTake { object_id: x }, T0).unwrap()).id;
    let events = w.set_script_flags(item, true, false).unwrap();
    assert!(item_of(&events).scripted);
    assert!(w.set_script_flags(item, true, false).unwrap().is_empty(), "no change, no event");
}

#[test]
fn loaded_items_keep_scripted_and_run_while_worn_but_not_touchable() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let (item, _) = scripted_item(&mut w, b);
    let loaded = InventoryItem {
        touchable: true,
        run_while_worn: false,
        ..w.inventory_item(item).unwrap().clone()
    };
    let mut fresh = world();
    fresh.load_inventories(vec![loaded]);
    let got = fresh.inventory_item(item).unwrap();
    assert!(got.scripted && !got.run_while_worn && !got.touchable);
}

#[test]
fn a_ban_while_away_stops_the_worn_script_coming_back() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let owner = join(&mut w, "owner", Role::Owner);
    let (item, _) = scripted_item(&mut w, a);
    wear(&mut w, a, item).unwrap();
    w.leave(a, T0 + 1_000);
    let ban = Command::Ban { user_id: "a".into(), reason: String::new() };
    w.apply(owner, ban, T0 + 2_000).unwrap();
    w.apply(owner, Command::Unban { user_id: "a".into() }, T0 + 3_000).unwrap();
    let (a2, events) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert!(started(&events).is_none(), "no new on_wear");
    assert!(w.avatar(a2).unwrap().worn.is_empty());
    assert!(!w.worn_script_runs(item));
    assert!(w.inventory_item(item).is_some());
}
