//! `commit` refuses a preview whose reads have changed, and changes nothing
//! then; a change to something the preview did not read commits fine
//! (DESIGN_PREVIEW_COMMIT 5, 7 and 9).

use std::collections::BTreeMap;

use super::*;
use crate::types::{AttachPoint, ChatChannel, ChatEntry, InventoryItem, Object, ObjectPatch};
use crate::world::Presence;
use crate::world::draft::{Draft, Preview, Read, StaleError};

/// Everything a commit could change, revisions and change counts included.
/// Entries are `(value, revision)`.
#[derive(Debug, PartialEq)]
pub(super) struct Snapshot {
    pub(super) objects: BTreeMap<EntityId, (Object, u64)>,
    pub(super) items: BTreeMap<EntityId, (InventoryItem, u64)>,
    pub(super) avatars: BTreeMap<EntityId, (Presence, u64)>,
    /// The change counts of the objects, items, avatars and retained chat.
    pub(super) changes: (u64, u64, u64, u64),
    pub(super) next_id: EntityId,
    pub(super) chat: Vec<ChatEntry>,
}

pub(super) fn snapshot(w: &World) -> Snapshot {
    Snapshot {
        objects: w.objects.iter().map(|(id, o)| (*id, (o.clone(), w.objects.rev(*id)))).collect(),
        items: w
            .inventories
            .iter()
            .map(|(id, i)| (*id, (i.clone(), w.inventories.rev(*id))))
            .collect(),
        avatars: w.avatars.iter().map(|(id, p)| (*id, (p.clone(), w.avatars.rev(*id)))).collect(),
        changes: (
            w.objects.changes(),
            w.inventories.changes(),
            w.avatars.changes(),
            w.chat.changes(),
        ),
        next_id: w.next_id,
        chat: w.chat.iter().cloned().collect(),
    }
}

/// Commits `preview`, expecting a refusal naming `what`, and checks the
/// world is unchanged.
fn assert_stale(w: &mut World, preview: Preview, what: &str) {
    let before = snapshot(w);
    let StaleError(message) = w.commit(preview).expect_err("stale");
    assert!(message.contains(what), "{message:?} should name {what:?}");
    assert_eq!(snapshot(w), before, "a refused commit changes nothing");
    assert!(w.objects.grid_is_current());
}

fn update_of(id: EntityId, name: &str) -> Command {
    Command::ObjectUpdate {
        id,
        patch: ObjectPatch { name: Some(name.to_owned()), ..ObjectPatch::default() },
    }
}

/// The id of the item a take or give put into an inventory.
fn item_of(events: &[Event]) -> EntityId {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        })
        .expect("InventoryUpdated")
}

/// A builder and two objects.
fn scene() -> (World, EntityId, EntityId, EntityId) {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let x = create(&mut w, a, spec_at(Vec3::new(2.0, 0.5, 0.0)));
    let y = create(&mut w, a, spec_at(Vec3::new(-2.0, 0.5, 0.0)));
    (w, a, x, y)
}

#[test]
fn an_object_changed_since_makes_its_preview_stale() {
    let (mut w, a, x, _) = scene();
    let preview = w.preview(a, update_of(x, "mine"), T0).unwrap();
    w.apply(a, update_of(x, "theirs"), T0).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));
    assert_eq!(w.objects[&x].spec.name, "theirs");

    // The host changing it counts too.
    let preview = w.preview(a, update_of(x, "mine"), T0).unwrap();
    w.set_script_flags(x, true, false).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));

    // And deleting it.
    let preview = w.preview(a, update_of(x, "mine"), T0).unwrap();
    w.apply(a, Command::ObjectDelete { id: x }, T0).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));
}

#[test]
fn an_object_created_since_where_the_preview_saw_none() {
    // The preview read object `id` as absent (revision 0).
    let (mut w, a, _, _) = scene();
    let id = w.next_id;
    let preview = w.preview(a, update_of(id, "x"), T0);
    assert!(preview.is_err(), "nothing to update yet");
    let d = Draft::new(&w);
    assert!(d.object(id).is_none());
    let preview = d.finish(Vec::new(), T0);
    assert!(preview.reads().contains(&Read::Object(id, 0)));
    create(&mut w, a, ObjectSpec::default());
    assert_stale(&mut w, preview, &format!("object {id}"));
}

#[test]
fn a_change_to_another_object_commits_fine() {
    let (mut w, a, x, y) = scene();
    let preview = w.preview(a, update_of(x, "mine"), T0).unwrap();
    // Only entity reads of objects: object x (and avatars, for its occupant).
    assert!(!preview.reads().iter().any(|r| matches!(r, Read::Objects(_))));
    w.apply(a, update_of(y, "other"), T0).unwrap();
    let events = w.commit(preview).expect("not stale");
    assert!(matches!(&events[0].kind, EventKind::ObjectUpdated { object, .. } if object.id == x));
    assert_eq!(
        (w.objects[&x].spec.name.as_str(), w.objects[&y].spec.name.as_str()),
        ("mine", "other")
    );
    assert!(w.objects.grid_is_current());
}

#[test]
fn any_object_change_makes_a_group_scan_stale() {
    let (mut w, a, x, y) = scene();
    let z = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, 4.0)));
    w.apply(a, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    // Deleting x scans for its group: a read of all objects.
    let preview = w.preview(a, Command::ObjectDelete { id: x }, T0).unwrap();
    assert!(preview.reads().iter().any(|r| matches!(r, Read::Objects(_))));
    let written: Vec<_> = preview.objects_written().map(|(id, o)| (id, o.is_some())).collect();
    assert_eq!(written, [(x, false), (y, false)]);
    // An unrelated object changes (Q2: whole-collection reads are coarse).
    w.apply(a, update_of(z, "z"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert!(w.objects.contains_key(&x) && w.objects.contains_key(&y));
}

#[test]
fn another_allocation_makes_a_create_stale() {
    let (mut w, a, x, _) = scene();
    let preview = w.preview(a, Command::ObjectCreate(ObjectSpec::default()), T0).unwrap();
    assert_eq!(preview.next_entity_id(), w.next_id + 1);
    assert!(preview.reads().contains(&Read::NextId(w.next_id)));
    // The id counter moves without any object changing: an item's script key.
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: x }, T0).unwrap());
    let preview = w.preview(a, Command::ObjectCreate(ObjectSpec::default()), T0).unwrap();
    let objects = w.objects.changes();
    w.inventories.get_mut(&item).unwrap().objects.push(ObjectSpec::default());
    assert!(w.item_script_key(item, 1).is_some());
    assert_eq!(w.objects.changes(), objects, "no object changed");
    assert_stale(&mut w, preview, "the id counter");
}

#[test]
fn two_creates_from_one_world_never_share_an_id() {
    let (w, a, _, _) = scene();
    let mut w = w;
    let first = w.preview(a, Command::ObjectCreate(ObjectSpec::default()), T0).unwrap();
    let second = w.preview(a, Command::ObjectCreate(ObjectSpec::default()), T0).unwrap();
    assert_eq!(first.next_entity_id(), second.next_entity_id());
    w.commit(first).expect("first");
    // The first stale read: the id the second would create exists now.
    assert_stale(&mut w, second, "object");
}

#[test]
fn a_moved_actor_makes_its_preview_stale_but_not_another_avatar() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Visitor);
    let b = join(&mut w, "b", Role::Visitor);
    let blue = Appearance { hair_style: "blue".to_owned(), ..Appearance::default() };
    let preview = w.preview(a, Command::SetAppearance(blue.clone()), T0).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(a, w.avatars.rev(a))]);
    // Another avatar changing commits fine.
    w.apply(b, Command::SetAppearance(Appearance::default()), T0).unwrap();
    w.apply(b, Command::MoveTo { target: Vec3::new(4.0, 0.0, 0.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    w.tick(0.1, T0 + 100);
    w.commit(preview).expect("only b changed");
    assert_eq!(w.avatar(a).unwrap().appearance.hair_style, "blue");

    // A tick that moves the actor.
    let preview = w.preview(a, Command::SetAppearance(Appearance::default()), T0).unwrap();
    w.apply(a, Command::MoveTo { target: Vec3::new(-4.0, 0.0, 0.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    w.tick(0.1, T0 + 200);
    assert_stale(&mut w, preview, &format!("avatar {a}"));
    assert_eq!(w.avatar(a).unwrap().appearance.hair_style, "blue");
}

#[test]
fn a_hearer_leaving_makes_local_chat_stale() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Visitor);
    let b = join(&mut w, "b", Role::Visitor);
    let local = Command::Chat { channel: ChatChannel::Local, text: "hi".to_owned() };
    let preview = w.preview(a, local.clone(), T0).unwrap();
    assert_eq!(preview.events()[0].audience, Audience::Set(vec![a, b]));
    w.leave(b, T0);
    assert_stale(&mut w, preview, "the avatars");

    // Someone arriving, likewise; world chat is not retained by a stale one.
    let world_chat = Command::Chat { channel: ChatChannel::World, text: "all".to_owned() };
    let preview = w.preview(a, world_chat.clone(), T0).unwrap();
    let preview_local = w.preview(a, local, T0).unwrap();
    join(&mut w, "c", Role::Visitor);
    // World chat reads only the actor.
    w.commit(preview).expect("world chat does not depend on who is near");
    assert_eq!(w.chat.len(), 1);
    assert_stale(&mut w, preview_local, "the avatars");
    assert_eq!(w.chat.len(), 1);
}

#[test]
fn a_sitter_standing_up_makes_a_seat_update_stale() {
    let (mut w, a, x, _) = scene();
    w.apply(
        a,
        Command::ObjectUpdate {
            id: x,
            patch: ObjectPatch { seat: Some(true), ..ObjectPatch::default() },
        },
        T0,
    )
    .unwrap();
    let b = join(&mut w, "b", Role::Visitor);
    w.apply(b, Command::Sit { id: x }, T0).unwrap();
    let moved = Command::ObjectUpdate {
        id: x,
        patch: ObjectPatch { position: Some(Vec3::new(3.0, 0.5, 1.0)), ..ObjectPatch::default() },
    };
    let preview = w.preview(a, moved, T0).unwrap();
    // The sitter follows the seat: its presence is written too.
    assert!(preview.reads().contains(&Read::Avatar(b, w.avatars.rev(b))));
    w.apply(b, Command::Stand, T0).unwrap();
    assert_stale(&mut w, preview, "avatar");
    assert_eq!(w.objects[&x].spec.position, Vec3::new(2.0, 0.5, 0.0));
}

#[test]
fn item_reads_go_stale_when_an_item_changes() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let x = create(&mut w, a, spec_at(Vec3::new(2.0, 0.5, 0.0)));
    w.set_script_flags(x, true, false).unwrap();
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: x }, T0).unwrap());
    let y = create(&mut w, a, spec_at(Vec3::new(-2.0, 0.5, 0.0)));
    let other = item_of(&w.apply(a, Command::InventoryTake { object_id: y }, T0).unwrap());
    w.apply(a, Command::InventoryWear { item_id: item, point: AttachPoint::Head }, T0).unwrap();

    // One item read (whether its script runs).
    let d = Draft::new(&w);
    assert!(d.worn_script_runs(item));
    let preview = d.finish(Vec::new(), T0);
    assert_eq!(preview.reads(), [Read::Item(item, w.inventories.rev(item))]);
    w.set_script_flags(item, true, true).unwrap();
    assert_stale(&mut w, preview, &format!("inventory item {item}"));

    // A scan of all items (the worn list), and a write of the wearer.
    let mut d = Draft::new(&w);
    let event = d.worn_changed(&"a".into()).unwrap();
    let preview = d.finish(vec![event], T0);
    assert!(preview.reads().contains(&Read::Items(w.inventories.changes())));
    // Another item, not worn, so the wearer is not written.
    w.apply(a, Command::InventoryRename { item_id: other, name: "box".to_owned() }, T0).unwrap();
    assert_stale(&mut w, preview, "the inventory items");

    // The avatar leaving through the draft: its worn item is written.
    let mut d = Draft::new(&w);
    let events = d.remove_avatar(a, None);
    let preview = d.finish(events, T0);
    let written: Vec<_> =
        preview.items_written().map(|(id, i)| (id, i.map(|i| i.worn_at))).collect();
    assert_eq!(written, [(item, Some(None))]);
    w.commit(preview).expect("current");
    assert!(w.avatars.is_empty() && w.inventories[&item].worn_at.is_none());
}

#[test]
fn a_refused_command_leaves_no_preview_and_apply_is_unchanged() {
    let (mut w, a, x, _) = scene();
    let v = join(&mut w, "v", Role::Visitor);
    let before = snapshot(&w);
    assert!(w.preview(v, update_of(x, "no"), T0).is_err());
    assert!(w.preview(999, update_of(x, "no"), T0).is_err());
    assert!(w.apply(v, Command::ObjectDelete { id: x }, T0).is_err());
    assert_eq!(snapshot(&w), before);
    // A preview is not a change, and applying after it gives its events.
    let preview = w.preview(a, update_of(x, "yes"), T0).unwrap();
    assert_eq!(snapshot(&w), before);
    let events = w.apply(a, update_of(x, "yes"), T0).unwrap();
    assert_eq!(preview.events(), events.as_slice());
    // The preview made before the apply is stale now.
    assert_stale(&mut w, preview, &format!("object {x}"));
}

#[test]
fn commit_writes_every_kind_of_entry_through_the_containers() {
    let (mut w, a, x, y) = scene();
    let b = join(&mut w, "b", Role::Visitor);
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: y }, T0).unwrap());
    let before = snapshot(&w);

    let mut d = Draft::new(&w);
    // Items: one removed, one created under a fresh id.
    let copy = InventoryItem { id: d.alloc_id(), ..d.item(item).unwrap().clone() };
    let copy_id = copy.id;
    d.insert_item(copy_id, copy);
    assert!(d.remove_item(item).is_some());
    assert!(d.remove_item(item).is_none(), "already removed in the draft");
    // Presences: one written whole, one removed.
    let mut renamed = d.presence(a).unwrap().clone();
    renamed.avatar.name = "renamed".to_owned();
    d.insert_presence(a, renamed);
    assert!(d.remove_presence(b).is_some());
    // Objects: one moved, one created, and the draft's view of them all.
    d.object_mut(x).unwrap().spec.position = Vec3::new(7.0, 0.5, 7.0);
    let made = d.alloc_id();
    d.insert_object(made, Object::new(made, "a".into(), spec_at(Vec3::new(-7.0, 0.5, 0.0))));
    assert_eq!(d.object_count(), 2);
    assert_eq!(d.objects().map(|o| o.id).collect::<Vec<_>>(), [x, made]);
    let preview = d.finish(Vec::new(), T0);
    assert_eq!(snapshot(&w), before, "a draft changes nothing");

    w.commit(preview).expect("current");
    assert_eq!(w.inventories.keys().copied().collect::<Vec<_>>(), [copy_id]);
    assert!(w.inventories.rev(copy_id) > before.changes.1);
    assert_eq!(w.avatar(a).unwrap().name, "renamed");
    assert!(w.avatars.rev(a) > before.changes.2 && w.avatar(b).is_none());
    assert_eq!(w.objects[&x].spec.position, Vec3::new(7.0, 0.5, 7.0));
    assert_eq!(w.objects.keys().copied().collect::<Vec<_>>(), [x, made]);
    assert_eq!(w.next_id, made + 1);
    assert!(w.objects.grid_is_current());
}

// --- linking and duplicating (L1a step 3a) ---

fn has_objects_read(preview: &Preview) -> bool {
    preview.reads().iter().any(|r| matches!(r, Read::Objects(_)))
}

#[test]
fn linking_loose_objects_reads_them_and_the_id_counter() {
    let (mut w, a, x, y) = scene();
    let z = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, 4.0)));
    let link = Command::ObjectLink { ids: vec![x, y] };
    let preview = w.preview(a, link.clone(), T0).unwrap();
    assert!(!has_objects_read(&preview), "no old group to scan");
    assert!(preview.reads().contains(&Read::NextId(w.next_id)));
    // Another object changing does not matter.
    w.apply(a, update_of(z, "z"), T0).unwrap();
    w.commit(preview).expect("only z changed");
    assert_eq!(w.objects[&x].spec.link_group, w.objects[&y].spec.link_group);

    // A member changing does; so does another allocation.
    let preview = w.preview(a, Command::ObjectLink { ids: vec![x, z] }, T0).unwrap();
    let preview_too = w.preview(a, Command::ObjectLink { ids: vec![y, z] }, T0).unwrap();
    w.apply(a, update_of(z, "zz"), T0).unwrap();
    assert_stale(&mut w, preview, "object");
    // Two loose objects: only they and the counter are read, so a create
    // elsewhere is noticed through the counter alone.
    let q = create(&mut w, a, spec_at(Vec3::new(4.0, 0.5, 4.0)));
    let preview = w.preview(a, Command::ObjectLink { ids: vec![z, q] }, T0).unwrap();
    assert!(!has_objects_read(&preview));
    w.apply(a, Command::ObjectCreate(ObjectSpec::default()), T0).unwrap();
    assert_stale(&mut w, preview, "the id counter");
    assert_stale(&mut w, preview_too, &format!("object {z}"));
}

#[test]
fn linking_out_of_a_group_scans_it_and_writes_the_leftover() {
    let (mut w, a, x, y) = scene();
    let z = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, 4.0)));
    let far = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, -4.0)));
    w.apply(a, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    // x leaves its group for one with z: y is left alone and unlinked.
    let preview = w.preview(a, Command::ObjectLink { ids: vec![x, z] }, T0).unwrap();
    assert!(has_objects_read(&preview));
    let written: Vec<_> = preview.objects_written().map(|(id, _)| id).collect();
    assert_eq!(written, [x, y, z]);
    w.apply(a, update_of(far, "far"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert_ne!(w.objects[&y].spec.link_group, 0, "y is still linked");
}

#[test]
fn unlinking_scans_the_group_but_a_loose_object_only_itself() {
    let (mut w, a, x, y) = scene();
    let z = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, 4.0)));
    // Not linked: nothing to do, one object read.
    let preview = w.preview(a, Command::ObjectUnlink { id: x }, T0).unwrap();
    assert!(preview.events().is_empty() && !has_objects_read(&preview));
    w.apply(a, update_of(z, "z"), T0).unwrap();
    w.commit(preview).expect("only z changed");

    w.apply(a, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    let preview = w.preview(a, Command::ObjectUnlink { id: x }, T0).unwrap();
    assert!(has_objects_read(&preview));
    w.apply(a, update_of(z, "zz"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert_ne!(w.objects[&x].spec.link_group, 0);
}

#[test]
fn duplicating_counts_the_objects_and_allocates() {
    let (mut w, a, x, y) = scene();
    let preview =
        w.preview(a, Command::ObjectDuplicate { id: x, offset: Vec3::new(0.0, 0.0, 2.0) }, T0);
    let preview = preview.unwrap();
    assert!(has_objects_read(&preview), "the object limit");
    assert!(preview.reads().contains(&Read::NextId(w.next_id)));
    assert_eq!(preview.next_entity_id(), w.next_id + 1);
    w.apply(a, update_of(y, "y"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert_eq!(w.object_count(), 2);
}

// --- chat history, observe and admin (L1a step 3e) ---

#[test]
fn chat_history_goes_stale_when_the_retained_chat_changes() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Visitor);
    let b = join(&mut w, "b", Role::Visitor);
    let history = Command::ChatHistory { since_ms: 0, limit: 0 };
    let say = Command::Chat { channel: ChatChannel::World, text: "hi".to_owned() };
    let preview = w.preview(a, history.clone(), T0).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(a, w.avatars.rev(a)), Read::Chat(w.chat.changes())]);
    // An entry added since: stale, and a fresh preview sees it.
    w.apply(b, say, T0).unwrap();
    assert_stale(&mut w, preview, "the retained chat");
    let events = w.commit(w.preview(a, history.clone(), T0).unwrap()).expect("current");
    let EventKind::ChatHistory(entries) = &events[0].kind else { panic!("{events:?}") };
    assert_eq!(entries.len(), 1);
    // A tick that drops nothing is not a change; one that expires the entry is.
    let preview = w.preview(a, history.clone(), T0).unwrap();
    w.tick(0.05, T0 + 1);
    w.commit(preview).expect("nothing was dropped");
    let preview = w.preview(a, history.clone(), T0).unwrap();
    w.tick(0.05, T0 + w.config().chat_retention_ms + 1);
    assert_stale(&mut w, preview, "the retained chat");
    // The actor changing makes it stale too.
    let preview = w.preview(a, history, T0).unwrap();
    w.apply(a, Command::SetAppearance(Appearance::default()), T0).unwrap();
    assert_stale(&mut w, preview, &format!("avatar {a}"));
}

#[test]
fn observe_reads_all_avatars_and_objects() {
    let (mut w, a, x, _) = scene();
    let b = join(&mut w, "b", Role::Visitor);
    let observe = Command::Observe { radius: 20.0 };
    let preview = w.preview(a, observe.clone(), T0).unwrap();
    assert!(has_objects_read(&preview));
    assert!(preview.reads().contains(&Read::Avatars(w.avatars.changes())));
    assert_eq!(preview.objects_written().count(), 0);
    w.apply(a, update_of(x, "renamed"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");

    let preview = w.preview(a, observe.clone(), T0).unwrap();
    w.apply(b, Command::SetAppearance(Appearance::default()), T0).unwrap();
    assert_stale(&mut w, preview, "the avatars");

    // Nothing changed: it commits and writes nothing.
    let preview = w.preview(a, observe, T0).unwrap();
    let before = snapshot(&w);
    w.commit(preview).expect("current");
    assert_eq!(snapshot(&w), before);
}

#[test]
fn kick_and_ban_scan_the_avatars_for_their_target() {
    let mut w = world();
    let own = join(&mut w, "own", Role::Owner);
    let v = join(&mut w, "v", Role::Visitor);
    let c = join(&mut w, "c", Role::Visitor);
    let kick = Command::Kick { user_id: "v".into(), reason: String::new() };
    let preview = w.preview(own, kick.clone(), T0).unwrap();
    assert!(preview.reads().contains(&Read::Avatars(w.avatars.changes())));
    // Any avatar changing (Q2: whole-collection reads are coarse).
    w.apply(c, Command::SetAppearance(Appearance::default()), T0).unwrap();
    assert_stale(&mut w, preview, "the avatars");
    assert!(w.avatar(v).is_some());

    // A ban of someone absent goes stale when they arrive: the preview did
    // not remove them.
    let ban = Command::Ban { user_id: "ghost".into(), reason: String::new() };
    let preview = w.preview(own, ban.clone(), T0).unwrap();
    assert_eq!(preview.events().len(), 2, "UserBanned and the ack only");
    let ghost = join(&mut w, "ghost", Role::Visitor);
    assert_stale(&mut w, preview, "the avatars");
    let events = w.apply(own, ban, T0).unwrap();
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::Kicked { .. })));
    assert!(w.avatar(ghost).is_none());
}

#[test]
fn set_role_of_someone_absent_goes_stale_when_they_arrive() {
    let mut w = world();
    let own = join(&mut w, "own", Role::Owner);
    let promote = Command::SetRole { user_id: "late".into(), role: Role::Builder };
    let preview = w.preview(own, promote.clone(), T0).unwrap();
    assert_eq!(preview.events().len(), 2, "UserRoleChanged and the ack only");
    let late = join(&mut w, "late", Role::Visitor);
    assert_stale(&mut w, preview, "the avatars");
    assert_eq!(w.avatar(late).unwrap().role, Role::Visitor);
    w.apply(own, promote, T0).unwrap();
    assert_eq!(w.avatar(late).unwrap().role, Role::Builder);
}

#[test]
fn unban_reads_only_the_actor() {
    let mut w = world();
    let own = join(&mut w, "own", Role::Owner);
    let other = join(&mut w, "other", Role::Owner);
    let unban = Command::Unban { user_id: "someone".into() };
    let preview = w.preview(own, unban.clone(), T0).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(own, w.avatars.rev(own))]);
    join(&mut w, "someone", Role::Visitor);
    w.commit(preview).expect("only the actor was read");
    // The actor demoted since: stale.
    let preview = w.preview(own, unban, T0).unwrap();
    w.apply(other, Command::SetRole { user_id: "own".into(), role: Role::Builder }, T0).unwrap();
    assert_stale(&mut w, preview, &format!("avatar {own}"));
}

/// The scene with both objects made seats, and two visitors.
fn seats() -> (World, EntityId, EntityId, EntityId, EntityId, EntityId) {
    let (mut w, a, x, y) = scene();
    for id in [x, y] {
        let seat = ObjectPatch { seat: Some(true), ..ObjectPatch::default() };
        w.apply(a, Command::ObjectUpdate { id, patch: seat }, T0).unwrap();
    }
    let b = join(&mut w, "b", Role::Visitor);
    let c = join(&mut w, "c", Role::Visitor);
    (w, a, x, y, b, c)
}

#[test]
fn another_avatar_sitting_first_makes_a_sit_stale() {
    let (mut w, _, x, _, b, c) = seats();
    let preview = w.preview(b, Command::Sit { id: x }, T0).unwrap();
    // The seat, the sitter, and all avatars (whether someone sits there).
    for read in [
        Read::Object(x, w.objects.rev(x)),
        Read::Avatar(b, w.avatars.rev(b)),
        Read::Avatars(w.avatars.changes()),
    ] {
        assert!(preview.reads().contains(&read), "{read:?} in {:?}", preview.reads());
    }
    w.apply(c, Command::Sit { id: x }, T0).unwrap();
    assert_stale(&mut w, preview, "the avatars");
    assert_eq!(w.occupant(x).map(|o| o.id), Some(c));
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, None);
    // Now the seat is taken, and the command says so.
    assert!(matches!(
        w.apply(b, Command::Sit { id: x }, T0),
        Err(crate::error::WorldError::InvalidArgument(_))
    ));
}

#[test]
fn a_seat_moved_since_makes_a_sit_stale_but_not_another_object() {
    let (mut w, a, x, y, b, _) = seats();
    let preview = w.preview(b, Command::Sit { id: x }, T0).unwrap();
    let moved = Command::ObjectUpdate {
        id: x,
        patch: ObjectPatch { position: Some(Vec3::new(3.0, 0.5, 1.0)), ..ObjectPatch::default() },
    };
    w.apply(a, moved, T0).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, None);

    // A change to the other seat commits fine, and the sitter is on the
    // moved seat's point.
    let preview = w.preview(b, Command::Sit { id: x }, T0).unwrap();
    w.apply(a, update_of(y, "the other seat"), T0).unwrap();
    w.commit(preview).expect("only the other seat changed");
    let sitter = w.avatar(b).unwrap();
    assert_eq!(sitter.transform.seated_on, Some(x));
    assert_eq!(sitter.transform.position, Vec3::new(3.0, 1.0, 1.0));
}

#[test]
fn stand_reads_only_the_actor() {
    let (mut w, a, x, y, b, c) = seats();
    w.apply(b, Command::Sit { id: x }, T0).unwrap();
    let preview = w.preview(b, Command::Stand, T0).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(b, w.avatars.rev(b))]);
    // Someone else sitting down does not matter to it.
    w.apply(c, Command::Sit { id: y }, T0).unwrap();
    let events = w.commit(preview).expect("only c changed");
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::AvatarStood { .. })));
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, None);

    // The sitter carried along by its seat makes a pending stand stale.
    let preview = w.preview(c, Command::Stand, T0).unwrap();
    let moved = Command::ObjectUpdate {
        id: y,
        patch: ObjectPatch { position: Some(Vec3::new(-3.0, 0.5, 1.0)), ..ObjectPatch::default() },
    };
    w.apply(a, moved, T0).unwrap();
    assert_stale(&mut w, preview, &format!("avatar {c}"));
    assert_eq!(w.avatar(c).unwrap().transform.seated_on, Some(y));

    // Standing when not seated writes nothing, but sitting down since makes
    // it stale too.
    let preview = w.preview(b, Command::Stand, T0).unwrap();
    assert_eq!(preview.events().len(), 1);
    assert_eq!(preview.objects_written().count() + preview.items_written().count(), 0);
    w.apply(b, Command::Sit { id: x }, T0).unwrap();
    assert_stale(&mut w, preview, &format!("avatar {b}"));
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, Some(x));
}

#[test]
fn a_new_script_counts_all_scripts_so_any_change_makes_it_stale() {
    let (mut w, a, x, y) = scene();
    let set = |source: &str| Command::ScriptSet { id: x, source: source.to_owned() };
    let preview = w.preview(a, set("say hi"), T0).unwrap();
    assert!(preview.reads().contains(&Read::Objects(w.objects.changes())));
    assert!(preview.reads().contains(&Read::Items(w.inventories.changes())));
    w.apply(a, update_of(y, "elsewhere"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");

    // Clearing a script counts nothing: only the object and the writer.
    let preview = w.preview(a, set(""), T0).unwrap();
    assert_eq!(
        preview.reads(),
        [Read::Object(x, w.objects.rev(x)), Read::Avatar(a, w.avatars.rev(a))]
    );
    w.apply(a, update_of(y, "again"), T0).unwrap();
    let events = w.commit(preview).expect("another object changed");
    assert!(matches!(events[0].kind, EventKind::ScriptSubmitted { .. }));
    // Getting it likewise.
    let preview = w.preview(a, Command::ScriptGet { id: x }, T0).unwrap();
    w.apply(a, update_of(x, "renamed"), T0).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));
}

#[test]
fn a_touch_goes_stale_when_the_object_or_the_wearer_changes() {
    let (mut w, a, x, y) = scene();
    w.set_script_flags(x, true, true).unwrap();
    let b = join(&mut w, "b", Role::Visitor);
    let touch = |id| Command::ObjectTouch { id, member: 0 };
    let preview = w.preview(b, touch(x), T0).unwrap();
    assert_eq!(
        preview.reads(),
        [Read::Object(x, w.objects.rev(x)), Read::Avatar(b, w.avatars.rev(b))]
    );
    w.set_script_flags(x, true, false).unwrap();
    assert_stale(&mut w, preview, &format!("object {x}"));

    // A worn item: whose it is depends on all avatars.
    w.set_script_flags(y, true, true).unwrap();
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: y }, T0).unwrap());
    w.apply(a, Command::InventoryWear { item_id: item, point: AttachPoint::Head }, T0).unwrap();
    w.set_script_flags(item, true, true).unwrap();
    let preview = w.preview(b, touch(item), T0).unwrap();
    assert!(preview.reads().contains(&Read::Item(item, w.inventories.rev(item))));
    assert!(preview.reads().contains(&Read::Avatars(w.avatars.changes())));
    join(&mut w, "c", Role::Visitor);
    assert_stale(&mut w, preview, "the avatars");
    let preview = w.preview(b, touch(item), T0).unwrap();
    w.commit(preview).expect("current");
}

// --- the inventory (L1a step 3b) ---

#[test]
fn a_take_of_a_group_goes_stale_when_any_object_changes() {
    let (mut w, a, x, y) = scene();
    let z = create(&mut w, a, spec_at(Vec3::new(0.0, 0.5, 4.0)));
    w.apply(a, Command::ObjectLink { ids: vec![x, y] }, T0).unwrap();
    w.set_script_flags(y, true, false).unwrap();
    let take = Command::InventoryTake { object_id: x };
    let preview = w.preview(a, take.clone(), T0).unwrap();
    // The group scan, the taker's item count, and the item id and script key.
    let reads = preview.reads();
    assert!(reads.contains(&Read::Objects(w.objects.changes())));
    assert!(reads.contains(&Read::Items(w.inventories.changes())));
    assert!(reads.contains(&Read::NextId(w.next_id)));
    assert_eq!(preview.next_entity_id(), w.next_id + 2, "the item and member 1's script key");
    let written: Vec<_> = preview.objects_written().map(|(id, o)| (id, o.is_some())).collect();
    assert_eq!(written, [(x, false), (y, false)]);
    assert_eq!(preview.items_written().count(), 1);
    // An object outside the group changes.
    w.apply(a, update_of(z, "z"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert!(w.objects.contains_key(&x) && w.inventories.is_empty());

    // A fresh preview commits, with the events of `apply`.
    let preview = w.preview(a, take, T0).unwrap();
    let events = preview.events().to_vec();
    assert_eq!(w.commit(preview).unwrap(), events);
    assert!(!w.objects.contains_key(&x) && w.inventories.len() == 1);
}

#[test]
fn a_take_goes_stale_when_the_takers_items_change() {
    let (mut w, a, x, y) = scene();
    let other = item_of(&w.apply(a, Command::InventoryTake { object_id: y }, T0).unwrap());
    let preview = w.preview(a, Command::InventoryTake { object_id: x }, T0).unwrap();
    // A lone object: no group scan.
    assert!(!preview.reads().iter().any(|r| matches!(r, Read::Objects(_))));
    // Another item changes: the taker's count was read.
    w.apply(a, Command::InventoryRename { item_id: other, name: "box".to_owned() }, T0).unwrap();
    assert_stale(&mut w, preview, "the inventory items");
}

#[test]
fn a_place_goes_stale_when_the_objects_or_the_item_change() {
    let (mut w, a, x, y) = scene();
    w.set_script_flags(x, true, false).unwrap();
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: x }, T0).unwrap());
    let place = Command::InventoryPlace { item_id: item, position: Vec3::new(0.0, 0.5, 3.0) };
    // The object count and `scripted_count` read all objects.
    let preview = w.preview(a, place.clone(), T0).unwrap();
    assert!(preview.reads().contains(&Read::Objects(w.objects.changes())));
    w.apply(a, update_of(y, "y"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");

    // The item itself.
    let preview = w.preview(a, place.clone(), T0).unwrap();
    w.apply(a, Command::InventoryRename { item_id: item, name: "box".to_owned() }, T0).unwrap();
    assert_stale(&mut w, preview, &format!("inventory item {item}"));

    // Another create takes the id it would use.
    let preview = w.preview(a, place, T0).unwrap();
    let id = w.next_id;
    assert_eq!(create(&mut w, a, spec_at(Vec3::new(4.0, 0.5, 4.0))), id);
    assert_stale(&mut w, preview, &format!("object {id}"));
}

#[test]
fn a_give_goes_stale_when_the_recipient_leaves() {
    let (mut w, a, x, _) = scene();
    let b = join(&mut w, "b", Role::Builder);
    let c = join(&mut w, "c", Role::Builder);
    let d = join(&mut w, "d", Role::Builder);
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: x }, T0).unwrap());
    let give = Command::InventoryGive { item_id: item, avatar_id: b };
    let preview = w.preview(a, give.clone(), T0).unwrap();
    assert!(preview.reads().contains(&Read::Avatar(b, w.avatars.rev(b))));
    w.leave(b, T0);
    assert_stale(&mut w, preview, &format!("avatar {b}"));
    assert_eq!(w.inventories.len(), 1);
    assert!(matches!(w.preview(a, give, T0), Err(crate::error::WorldError::NotFound(_))));

    // The copy allocates an id: another allocation makes it stale.
    let give = Command::InventoryGive { item_id: item, avatar_id: c };
    let preview = w.preview(a, give.clone(), T0).unwrap();
    assert!(preview.reads().contains(&Read::NextId(w.next_id)));
    create(&mut w, a, spec_at(Vec3::new(4.0, 0.5, 4.0)));
    assert_stale(&mut w, preview, "the id counter");

    // An avatar it did not read moving does not matter.
    let preview = w.preview(a, give, T0).unwrap();
    w.apply(d, Command::MoveTo { target: Vec3::new(3.0, 0.0, 3.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    w.tick(0.1, T0 + 100);
    let events = w.commit(preview).expect("not stale");
    assert!(events.iter().any(|e| e.audience == Audience::Only(c)));
    assert_eq!(w.inventory(&"c".into()).len(), 1);
}

#[test]
fn a_refused_wear_changes_nothing() {
    // The old code wrote the item, counted scripts and wrote it back; the
    // draft just drops its write.
    let mut w = world_with(|config| config.limits.max_scripted_objects = 1);
    let a = join(&mut w, "a", Role::Builder);
    let x = create(&mut w, a, spec_at(Vec3::new(2.0, 0.5, 0.0)));
    w.set_script_flags(x, true, false).unwrap();
    let item = item_of(&w.apply(a, Command::InventoryTake { object_id: x }, T0).unwrap());
    let y = create(&mut w, a, spec_at(Vec3::new(-2.0, 0.5, 0.0)));
    w.set_script_flags(y, true, false).unwrap();
    let before = snapshot(&w);
    let wear = Command::InventoryWear { item_id: item, point: AttachPoint::Head };
    assert!(matches!(w.apply(a, wear, T0), Err(crate::error::WorldError::LimitExceeded(_))));
    assert_eq!(snapshot(&w), before, "not even a revision moved");
}

// --- movement (L1a step 3d) ---

fn report(at: Vec3) -> Command {
    Command::AvatarState(transform(at, MoveMode::Walk))
}

#[test]
fn a_report_reads_the_actor_and_all_objects_and_writes_only_the_actor() {
    let (mut w, a, x, _) = scene();
    let b = join(&mut w, "b", Role::Visitor);
    let preview = w.preview(a, report(Vec3::new(0.5, 0.0, 0.0)), T0 + 1_000).unwrap();
    assert_eq!(
        preview.reads(),
        [Read::Avatar(a, w.avatars.rev(a)), Read::Objects(w.objects.changes())]
    );
    assert_eq!(preview.objects_written().count() + preview.items_written().count(), 0);
    // Another avatar's report or move does not matter to it.
    w.apply(b, report(Vec3::new(0.0, 0.0, 0.5)), T0 + 1_000).unwrap();
    w.apply(b, Command::MoveTo { target: Vec3::new(0.0, 0.0, 4.0), mode: MoveMode::Walk }, T0)
        .unwrap();
    w.tick(0.1, T0 + 1_100);
    assert!(w.commit(preview).expect("only b changed").is_empty());
    assert_eq!(w.avatar(a).unwrap().transform.position, Vec3::new(0.5, 0.0, 0.0));

    // An object made a thin wall in its way since: the report would pass
    // through it.
    let preview = w.preview(a, report(Vec3::new(1.2, 0.0, 0.0)), T0 + 2_000).unwrap();
    assert!(preview.events().is_empty(), "accepted when previewed");
    let into_the_way = Command::ObjectUpdate {
        id: x,
        patch: ObjectPatch {
            position: Some(Vec3::new(1.0, 1.5, 0.0)),
            scale: Some(Vec3::new(0.1, 3.0, 1.0)),
            ..ObjectPatch::default()
        },
    };
    w.apply(a, into_the_way, T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    assert_eq!(w.avatar(a).unwrap().transform.position, Vec3::new(0.5, 0.0, 0.0));
    // Through `apply`, the same report is refused now.
    let events = w.apply(a, report(Vec3::new(1.2, 0.0, 0.0)), T0 + 2_000).unwrap();
    assert!(matches!(
        &events[0].kind,
        EventKind::AvatarCorrection { reason, .. } if reason == "through an object"
    ));
}

#[test]
fn any_object_change_makes_a_report_stale() {
    // The read of the objects is coarse (Q2): an object far away counts too,
    // and must, since the report keeps their change count (`seen_changes`).
    let (mut w, a, _, y) = scene();
    let preview = w.preview(a, report(Vec3::new(0.5, 0.0, 0.0)), T0 + 1_000).unwrap();
    w.apply(a, update_of(y, "far away"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    // A refused report (too fast) reads the same and goes stale the same.
    let preview = w.preview(a, report(Vec3::new(0.0, 0.0, 9.0)), T0 + 1_000).unwrap();
    assert!(matches!(preview.events()[0].kind, EventKind::AvatarCorrection { .. }));
    create(&mut w, a, spec_at(Vec3::new(9.0, 0.5, 9.0)));
    assert_stale(&mut w, preview, "the objects");
}

#[test]
fn a_report_from_the_seat_reads_only_the_sitter() {
    let (mut w, a, x, _, b, _) = seats();
    w.apply(b, Command::Sit { id: x }, T0).unwrap();
    let at = w.avatar(b).unwrap().transform.position;
    let preview = w.preview(b, report(at), T0 + 1_000).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(b, w.avatars.rev(b))]);
    // An object change does not matter to it.
    create(&mut w, a, spec_at(Vec3::new(9.0, 0.5, 9.0)));
    assert!(w.commit(preview).expect("only the objects changed").is_empty());
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, Some(x));

    // A report elsewhere stands the sitter up, and reads the objects then.
    let preview = w.preview(b, report(at + Vec3::new(0.0, 0.0, 1.0)), T0 + 2_000).unwrap();
    assert!(preview.reads().iter().any(|r| matches!(r, Read::Objects(_))));
    // Its seat moved since, carrying it along.
    let moved = Command::ObjectUpdate {
        id: x,
        patch: ObjectPatch { position: Some(Vec3::new(2.5, 0.5, 0.0)), ..ObjectPatch::default() },
    };
    w.apply(a, moved, T0).unwrap();
    assert_stale(&mut w, preview, &format!("avatar {b}"));
    assert_eq!(w.avatar(b).unwrap().transform.seated_on, Some(x));
}

#[test]
fn a_move_to_goes_stale_when_a_tick_advanced_the_actor_or_an_object_changed() {
    let (mut w, a, _, y) = scene();
    let walk = |x: f32| Command::MoveTo { target: Vec3::new(x, 0.0, 4.0), mode: MoveMode::Walk };
    let preview = w.preview(a, walk(-4.0), T0).unwrap();
    assert_eq!(
        preview.reads(),
        [Read::Avatar(a, w.avatars.rev(a)), Read::Objects(w.objects.changes())]
    );
    // The actor already walking somewhere, advanced by a tick.
    w.apply(a, walk(4.0), T0).unwrap();
    w.tick(0.1, T0 + 100);
    assert_stale(&mut w, preview, &format!("avatar {a}"));
    // An object changed since: the way was planned round the old ones.
    let preview = w.preview(a, walk(-4.0), T0 + 100).unwrap();
    w.apply(a, update_of(y, "renamed"), T0).unwrap();
    assert_stale(&mut w, preview, "the objects");
    // Nothing changed: it commits, and the next ticks follow it.
    let preview = w.preview(a, walk(-4.0), T0 + 100).unwrap();
    w.commit(preview).expect("current");
    let x = w.avatar(a).unwrap().transform.position.x;
    w.tick(0.1, T0 + 200);
    assert!(w.avatar(a).unwrap().transform.position.x < x, "heads for x = -4");
}

#[test]
fn stop_reads_only_the_actor() {
    let (mut w, a, _, y) = scene();
    w.apply(a, Command::MoveTo { target: Vec3::new(0.0, 0.0, 6.0), mode: MoveMode::Run }, T0)
        .unwrap();
    w.tick(0.1, T0 + 100);
    let preview = w.preview(a, Command::Stop, T0 + 100).unwrap();
    assert_eq!(preview.reads(), [Read::Avatar(a, w.avatars.rev(a))]);
    // A tick that moves the actor makes it stale.
    w.tick(0.1, T0 + 200);
    assert_stale(&mut w, preview, &format!("avatar {a}"));
    // An object change does not matter to it.
    let preview = w.preview(a, Command::Stop, T0 + 200).unwrap();
    w.apply(a, update_of(y, "renamed"), T0).unwrap();
    w.commit(preview).expect("only an object changed");
    assert!(w.avatars[&a].move_to.is_none());
    // Stopping when not moving writes nothing.
    let preview = w.preview(a, Command::Stop, T0 + 300).unwrap();
    let before = snapshot(&w);
    w.commit(preview).expect("current");
    assert_eq!(snapshot(&w), before);
}

#[test]
#[cfg(debug_assertions)]
#[should_panic(expected = "never asks for the grid")]
fn a_draft_with_object_writes_never_asks_for_the_grid() {
    let (w, _, x, _) = scene();
    let mut d = Draft::new(&w);
    d.object_mut(x).unwrap().spec.name = "renamed".to_owned();
    let _ = d.objects_and_grid();
}

#[test]
fn a_preview_that_allocates_nothing_keeps_the_ids_handed_out_since() {
    // Found by the random sequences: commit used to set the counter back to
    // the one the preview saw.
    let (mut w, a, x, _) = scene();
    // A change of the actor's own appearance reads only the actor.
    let looks = Command::SetAppearance(Appearance::default());
    let preview = w.preview(a, looks, T0).unwrap();
    let seen = preview.next_entity_id();
    assert_eq!(seen, w.next_id);
    let late = join(&mut w, "late", Role::Visitor);
    let y = create(&mut w, a, ObjectSpec::default());
    assert_eq!(w.next_id, seen + 2);
    w.commit(preview).expect("neither read");
    assert_eq!(w.next_id, seen + 2, "the counter never goes back");
    let z = create(&mut w, a, ObjectSpec::default());
    assert!(![late, y, x].contains(&z));
}

#[test]
fn script_updates_through_the_draft_make_previews_of_the_seat_and_sitter_stale() {
    let (mut w, a, x, _, b, _) = seats();
    w.apply(b, Command::Sit { id: x }, T0).unwrap();
    // A rename of the seat, previewed, then its script moves it: the seat and
    // its sitter are written.
    let preview = w.preview(a, update_of(x, "mine"), T0).unwrap();
    let sitter = w.avatars.rev(b);
    let moved = ObjectPatch { position: Some(Vec3::new(3.0, 0.5, 1.0)), ..ObjectPatch::default() };
    w.script_update(x, moved).unwrap();
    assert_ne!(w.avatars.rev(b), sitter, "the sitter followed its seat");
    assert_stale(&mut w, preview, &format!("object {x}"));
    // A stand previewed before the seat moves again is stale too.
    let stand = w.preview(b, Command::Stand, T0).unwrap();
    let back = ObjectPatch { position: Some(Vec3::new(2.0, 0.5, 0.0)), ..ObjectPatch::default() };
    w.script_update(x, back).unwrap();
    assert_stale(&mut w, stand, &format!("avatar {b}"));
    // A refused script update changes nothing, so the stand commits.
    let stand = w.preview(b, Command::Stand, T0).unwrap();
    let before = snapshot(&w);
    let locked = ObjectPatch { locked: Some(true), ..ObjectPatch::default() };
    assert!(w.script_update(x, locked).is_err());
    assert_eq!(snapshot(&w), before);
    w.commit(stand).expect("nothing changed");
}

#[test]
fn script_say_writes_nothing_and_a_leave_through_the_draft_makes_scans_stale() {
    let (mut w, a, x, _, b, _) = seats();
    w.set_script_flags(x, true, false).unwrap();
    // Local chat of the actor reads all avatars; a script speaking changes
    // nothing it read.
    let say = Command::Chat { channel: ChatChannel::Local, text: "hello".into() };
    let preview = w.preview(a, say.clone(), T0).unwrap();
    let before = snapshot(&w);
    let heard = w.script_say(x, "beep", T0).unwrap();
    assert_eq!(heard.len(), 1);
    assert_eq!(snapshot(&w), before, "script_say writes nothing");
    w.commit(preview).expect("nothing changed");
    // Someone leaving removes an avatar: the same chat, previewed, is stale.
    let preview = w.preview(a, say, T0).unwrap();
    assert!(!w.leave(b, T0).is_empty());
    assert_stale(&mut w, preview, "the avatars");
    // Leaving again writes nothing.
    let before = snapshot(&w);
    assert!(w.leave(b, T0).is_empty());
    assert_eq!(snapshot(&w), before);
}
