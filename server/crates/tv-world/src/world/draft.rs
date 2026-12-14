//! Preview and commit (DESIGN_PREVIEW_COMMIT 4, 5 and 7).
//!
//! A command is computed against `&World` through a [`Draft`]: a
//! copy-on-write overlay that holds the objects, items and presences the
//! command writes (a removal is `None`), its own id counter and the world chat
//! it retains, and records what it read, with the revision it saw. The draft
//! becomes an owned [`Preview`]; [`World::commit`] checks that nothing it read
//! has changed since and writes it through the world's containers.
//!
//! The rule for reads: the first time a draft touches an entity (to read,
//! write or remove it), it records the entity's revision in the world. Later
//! touches find the entity in the overlay and record nothing more. A scan or
//! count of a whole collection records the collection's change counter, and
//! allocating an id records the world's counter.

use std::cell::RefCell;
use std::collections::BTreeMap;
use std::collections::btree_map::Entry;
use std::iter::Peekable;

use super::collision::Grid;
use super::{Presence, World};
use crate::event::{Event, EventKind};
use crate::types::{Avatar, ChatEntry, EntityId, InventoryItem, Object, UserId, WorldConfig};

/// Something a draft read, with what it saw. `commit` refuses the preview if
/// any of these no longer holds.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub(crate) enum Read {
    /// One object, at this revision (0 = absent).
    Object(EntityId, u64),
    /// One inventory item, at this revision (0 = absent).
    Item(EntityId, u64),
    /// One avatar's presence, at this revision (0 = absent).
    Avatar(EntityId, u64),
    /// The objects as a whole, at this change count.
    Objects(u64),
    /// The inventory items as a whole, at this change count.
    Items(u64),
    /// The avatars as a whole, at this change count.
    Avatars(u64),
    /// The id counter, at this value (the draft allocated ids from it).
    NextId(EntityId),
    /// The retained world chat, at this change count.
    Chat(u64),
}

/// [`World::commit`] refused: something the preview read has changed since.
/// The text names the first stale read, for the log.
#[derive(Clone, Debug, PartialEq, thiserror::Error)]
#[error("the world changed since the preview: {0}")]
pub struct StaleError(pub String);

/// What one command would change, computed from `&World` without changing
/// it ([`World::preview`]). Owns its data: it does not borrow the world.
/// [`World::commit`] writes it if nothing it read has changed since.
#[derive(Clone, Debug)]
pub struct Preview {
    objects: BTreeMap<EntityId, Option<Object>>,
    items: BTreeMap<EntityId, Option<InventoryItem>>,
    avatars: BTreeMap<EntityId, Option<Presence>>,
    next_id: EntityId,
    chat: Vec<ChatEntry>,
    /// When the command ran: retained chat is pruned for this time on commit.
    now_ms: i64,
    /// Sorted, without duplicates.
    reads: Vec<Read>,
    events: Vec<Event>,
}

impl Preview {
    /// The events `commit` will return, in order (identical to what `apply`
    /// returns).
    pub fn events(&self) -> &[Event] {
        &self.events
    }

    /// Objects the command writes: `Some` = new state (created or changed),
    /// `None` = deleted. Ascending id order.
    pub fn objects_written(&self) -> impl Iterator<Item = (EntityId, Option<&Object>)> + '_ {
        self.objects.iter().map(|(id, object)| (*id, object.as_ref()))
    }

    /// Inventory items, likewise.
    pub fn items_written(&self) -> impl Iterator<Item = (EntityId, Option<&InventoryItem>)> + '_ {
        self.items.iter().map(|(id, item)| (*id, item.as_ref()))
    }

    /// The id counter after the commit if the command allocates ids;
    /// otherwise the counter as the preview saw it, and the commit leaves the
    /// world's counter as it is.
    pub fn next_entity_id(&self) -> EntityId {
        self.next_id
    }

    /// What the preview read, sorted.
    #[cfg(test)]
    pub(crate) fn reads(&self) -> &[Read] {
        &self.reads
    }
}

impl World {
    /// Writes a preview if nothing it read has changed; returns its events.
    /// On `StaleError` the world is unchanged and the preview is dropped.
    ///
    /// Every write of the world (commands, host calls, ticks) bumps the
    /// revisions a preview records, so a preview made before any of them
    /// that read what they wrote is refused.
    pub fn commit(&mut self, preview: Preview) -> Result<Vec<Event>, StaleError> {
        if let Some(stale) = preview.reads.iter().find_map(|read| self.stale(*read)) {
            return Err(StaleError(stale));
        }
        let Preview { objects, items, avatars, next_id, chat, now_ms, reads: _, events } = preview;
        for (id, object) in objects {
            match object {
                Some(object) => self.objects.insert(id, object),
                None => self.objects.remove(&id),
            };
        }
        for (id, item) in items {
            match item {
                Some(item) => self.inventories.insert(id, item),
                None => self.inventories.remove(&id),
            };
        }
        for (id, presence) in avatars {
            match presence {
                Some(presence) => self.avatars.insert(id, presence),
                None => self.avatars.remove(&id),
            };
        }
        // Moved only by a preview that allocated ids, whose `NextId` read
        // has just been checked. One that allocated none holds the counter it
        // saw, which ids handed out since have passed: never go back to it.
        self.next_id = self.next_id.max(next_id);
        if !chat.is_empty() {
            for entry in chat {
                self.chat.push(entry);
            }
            self.prune_chat(now_ms);
        }
        // A ban also ends what a user who is away would be remembered as
        // wearing (SPEC 19): after an unban they come back wearing nothing,
        // but at the remembered place.
        for event in &events {
            if let EventKind::UserBanned { user_id, .. } = &event.kind {
                self.forget_worn(user_id);
            }
        }
        Ok(events)
    }

    /// A description of `read` if it no longer holds.
    fn stale(&self, read: Read) -> Option<String> {
        let (what, then, now) = match read {
            Read::Object(id, rev) => (format!("object {id}"), rev, self.objects.rev(id)),
            Read::Item(id, rev) => (format!("inventory item {id}"), rev, self.inventories.rev(id)),
            Read::Avatar(id, rev) => (format!("avatar {id}"), rev, self.avatars.rev(id)),
            Read::Objects(changes) => ("the objects".to_owned(), changes, self.objects.changes()),
            Read::Items(changes) => {
                ("the inventory items".to_owned(), changes, self.inventories.changes())
            }
            Read::Avatars(changes) => ("the avatars".to_owned(), changes, self.avatars.changes()),
            Read::NextId(id) => ("the id counter".to_owned(), id, self.next_id),
            Read::Chat(changes) => ("the retained chat".to_owned(), changes, self.chat.changes()),
        };
        (then != now).then(|| format!("{what} (read at {then}, now {now})"))
    }
}

/// The entries of one kind a draft has written: `Some` = the new value,
/// `None` = removed.
struct Layer<V>(BTreeMap<EntityId, Option<V>>);

impl<V: Clone> Layer<V> {
    fn new() -> Self {
        Layer(BTreeMap::new())
    }

    fn has(&self, id: EntityId) -> bool {
        self.0.contains_key(&id)
    }

    fn get<'a>(&'a self, base: &'a BTreeMap<EntityId, V>, id: EntityId) -> Option<&'a V> {
        match self.0.get(&id) {
            Some(written) => written.as_ref(),
            None => base.get(&id),
        }
    }

    /// Copies the entry into the layer on first use. `None` if it is absent.
    fn get_mut(&mut self, base: &BTreeMap<EntityId, V>, id: EntityId) -> Option<&mut V> {
        match self.0.entry(id) {
            Entry::Occupied(written) => written.into_mut().as_mut(),
            Entry::Vacant(vacant) => vacant.insert(Some(base.get(&id)?.clone())).as_mut(),
        }
    }

    fn insert(&mut self, id: EntityId, value: V) {
        self.0.insert(id, Some(value));
    }

    /// Removes the entry if present, and returns it.
    fn remove(&mut self, base: &BTreeMap<EntityId, V>, id: EntityId) -> Option<V> {
        let old = match self.0.get_mut(&id) {
            Some(written) => written.take(),
            None => base.get(&id).cloned(),
        };
        if old.is_some() {
            self.0.insert(id, None);
        }
        old
    }

    /// How many entries there are with the draft's writes.
    fn len(&self, base: &BTreeMap<EntityId, V>) -> usize {
        let mut len = base.len();
        for (id, written) in &self.0 {
            match (base.contains_key(id), written.is_some()) {
                (false, true) => len += 1,
                (true, false) => len -= 1,
                _ => {}
            }
        }
        len
    }

    /// All entries with the draft's writes, in ascending id order: removed
    /// ones skipped, written ones substituted, created ones added.
    fn iter<'a>(&'a self, base: &'a BTreeMap<EntityId, V>) -> Merged<'a, V> {
        Merged { base: base.iter().peekable(), layer: self.0.iter().peekable() }
    }
}

/// The iterator of [`Layer::iter`].
struct Merged<'a, V> {
    base: Peekable<std::collections::btree_map::Iter<'a, EntityId, V>>,
    layer: Peekable<std::collections::btree_map::Iter<'a, EntityId, Option<V>>>,
}

impl<'a, V> Iterator for Merged<'a, V> {
    type Item = &'a V;

    fn next(&mut self) -> Option<&'a V> {
        loop {
            let from_layer = match (self.base.peek(), self.layer.peek()) {
                (None, None) => return None,
                (Some(_), None) => false,
                (None, Some(_)) => true,
                (Some((base_id, _)), Some((layer_id, _))) => {
                    if base_id == layer_id {
                        // Written over: the layer's value replaces the base's.
                        self.base.next();
                        true
                    } else {
                        layer_id < base_id
                    }
                }
            };
            if !from_layer {
                return self.base.next().map(|(_, value)| value);
            }
            if let Some((_, Some(value))) = self.layer.next() {
                return Some(value);
            }
            // Removed: skip it.
        }
    }
}

/// A copy-on-write overlay over `&World` that a command is computed in.
/// Rules read and write through it; see the module documentation.
pub(super) struct Draft<'w> {
    world: &'w World,
    objects: Layer<Object>,
    items: Layer<InventoryItem>,
    avatars: Layer<Presence>,
    next_id: EntityId,
    chat: Vec<ChatEntry>,
    /// Behind a `RefCell` so that reads take `&self` and can be mixed freely.
    reads: RefCell<Vec<Read>>,
}

impl<'w> Draft<'w> {
    pub(super) fn new(world: &'w World) -> Self {
        Draft {
            world,
            objects: Layer::new(),
            items: Layer::new(),
            avatars: Layer::new(),
            next_id: world.next_id,
            chat: Vec::new(),
            reads: RefCell::new(Vec::new()),
        }
    }

    /// Turns the draft into a preview that returns `events` when committed.
    pub(super) fn finish(self, events: Vec<Event>, now_ms: i64) -> Preview {
        let mut reads = self.reads.into_inner();
        reads.sort_unstable();
        reads.dedup();
        Preview {
            objects: self.objects.0,
            items: self.items.0,
            avatars: self.avatars.0,
            next_id: self.next_id,
            chat: self.chat,
            now_ms,
            reads,
            events,
        }
    }

    /// The world's static configuration. Not a read: it never changes.
    pub(super) fn config(&self) -> &'w WorldConfig {
        &self.world.config
    }

    fn read(&self, read: Read) {
        self.reads.borrow_mut().push(read);
    }

    // --- objects ---

    fn touch_object(&self, id: EntityId) {
        if !self.objects.has(id) {
            self.read(Read::Object(id, self.world.objects.rev(id)));
        }
    }

    pub(super) fn object(&self, id: EntityId) -> Option<&Object> {
        self.touch_object(id);
        self.objects.get(&self.world.objects, id)
    }

    /// Write access to an object. Counts as a write of it (on commit) whether
    /// or not the caller then changes it, as `ObjectMap::get_mut` does.
    pub(super) fn object_mut(&mut self, id: EntityId) -> Option<&mut Object> {
        self.touch_object(id);
        self.objects.get_mut(&self.world.objects, id)
    }

    pub(super) fn insert_object(&mut self, id: EntityId, object: Object) {
        self.touch_object(id);
        self.objects.insert(id, object);
    }

    pub(super) fn remove_object(&mut self, id: EntityId) -> Option<Object> {
        self.touch_object(id);
        self.objects.remove(&self.world.objects, id)
    }

    /// All objects, in ascending id order. A read of the whole collection.
    pub(super) fn objects(&self) -> impl Iterator<Item = &Object> + '_ {
        self.read(Read::Objects(self.world.objects.changes()));
        self.objects.iter(&self.world.objects)
    }

    /// The world's objects and their collision grid, for the moves of a
    /// command that writes no objects (`AvatarState`, `MoveTo`): the base
    /// grid is the right one for them (DESIGN_PREVIEW_COMMIT 6). Also returns
    /// the objects' change count. A read of the whole collection: the moves
    /// look at whatever objects the grid holds along the way.
    pub(super) fn objects_and_grid(&self) -> (&'w BTreeMap<EntityId, Object>, &'w Grid, u64) {
        debug_assert!(
            self.objects.0.is_empty(),
            "a draft with object writes never asks for the grid"
        );
        let changes = self.world.objects.changes();
        self.read(Read::Objects(changes));
        (&self.world.objects, self.world.objects.grid(), changes)
    }

    /// The ids of the objects whose `link_group` is `group` (not 0), with the
    /// draft's writes, ascending: what scanning [`Draft::objects`] for them
    /// gives. A read of the whole collection. Starts from the world's index
    /// of the group and corrects it by the objects the draft wrote, so it
    /// costs the group's size plus the draft's writes, not a scan.
    pub(super) fn group_members(&self, group: EntityId) -> Vec<EntityId> {
        debug_assert_ne!(group, 0, "group 0 is not a group");
        self.read(Read::Objects(self.world.objects.changes()));
        let written = &self.objects.0;
        let mut members: Vec<EntityId> = self
            .world
            .objects
            .group_members(group)
            .filter(|id| !written.contains_key(id))
            .collect();
        let before = members.len();
        members.extend(written.iter().filter_map(|(id, object)| {
            object.as_ref().filter(|object| object.spec.link_group == group).map(|_| *id)
        }));
        if members.len() != before {
            members.sort_unstable();
        }
        members
    }

    /// How many objects are `scripted`, with the draft's writes: what
    /// counting them in [`Draft::objects`] gives. A read of the whole
    /// collection. The world's count corrected by the objects the draft
    /// wrote, without a scan.
    pub(super) fn scripted_objects(&self) -> usize {
        self.read(Read::Objects(self.world.objects.changes()));
        let base = &self.world.objects;
        let mut count = base.scripted_count();
        for (id, written) in &self.objects.0 {
            let was = base.get(id).is_some_and(|object| object.scripted);
            let is = written.as_ref().is_some_and(|object| object.scripted);
            match (was, is) {
                (false, true) => count += 1,
                (true, false) => count -= 1,
                _ => {}
            }
        }
        count
    }

    /// The number of objects. A read of the whole collection.
    pub(super) fn object_count(&self) -> usize {
        self.read(Read::Objects(self.world.objects.changes()));
        self.objects.len(&self.world.objects)
    }

    // --- inventory items ---

    fn touch_item(&self, id: EntityId) {
        if !self.items.has(id) {
            self.read(Read::Item(id, self.world.inventories.rev(id)));
        }
    }

    pub(super) fn item(&self, id: EntityId) -> Option<&InventoryItem> {
        self.touch_item(id);
        self.items.get(&self.world.inventories, id)
    }

    pub(super) fn item_mut(&mut self, id: EntityId) -> Option<&mut InventoryItem> {
        self.touch_item(id);
        self.items.get_mut(&self.world.inventories, id)
    }

    pub(super) fn insert_item(&mut self, id: EntityId, item: InventoryItem) {
        self.touch_item(id);
        self.items.insert(id, item);
    }

    pub(super) fn remove_item(&mut self, id: EntityId) -> Option<InventoryItem> {
        self.touch_item(id);
        self.items.remove(&self.world.inventories, id)
    }

    /// All inventory items, in ascending id order. A read of the whole
    /// collection.
    pub(super) fn items(&self) -> impl Iterator<Item = &InventoryItem> + '_ {
        self.read(Read::Items(self.world.inventories.changes()));
        self.items.iter(&self.world.inventories)
    }

    // --- avatars ---

    fn touch_presence(&self, id: EntityId) {
        if !self.avatars.has(id) {
            self.read(Read::Avatar(id, self.world.avatars.rev(id)));
        }
    }

    pub(super) fn presence(&self, id: EntityId) -> Option<&Presence> {
        self.touch_presence(id);
        self.avatars.get(&self.world.avatars, id)
    }

    pub(super) fn presence_mut(&mut self, id: EntityId) -> Option<&mut Presence> {
        self.touch_presence(id);
        self.avatars.get_mut(&self.world.avatars, id)
    }

    pub(super) fn insert_presence(&mut self, id: EntityId, presence: Presence) {
        self.touch_presence(id);
        self.avatars.insert(id, presence);
    }

    pub(super) fn remove_presence(&mut self, id: EntityId) -> Option<Presence> {
        self.touch_presence(id);
        self.avatars.remove(&self.world.avatars, id)
    }

    /// All presences, in ascending id order. A read of the whole collection.
    pub(super) fn presences(&self) -> impl Iterator<Item = &Presence> + '_ {
        self.read(Read::Avatars(self.world.avatars.changes()));
        self.avatars.iter(&self.world.avatars)
    }

    /// The avatar with this id, if present.
    pub(super) fn avatar(&self, id: EntityId) -> Option<&Avatar> {
        self.presence(id).map(|presence| &presence.avatar)
    }

    /// The avatar of this user, if present. A read of all avatars.
    pub(super) fn avatar_of_user(&self, user: &UserId) -> Option<&Avatar> {
        self.presences().map(|presence| &presence.avatar).find(|avatar| &avatar.user_id == user)
    }

    /// The avatar sitting on `seat`, if any. A read of all avatars.
    pub(super) fn occupant(&self, seat: EntityId) -> Option<&Avatar> {
        self.presences()
            .map(|presence| &presence.avatar)
            .find(|avatar| avatar.transform.seated_on == Some(seat))
    }

    /// The avatar behind `actor`.
    pub(super) fn actor(&self, actor: EntityId) -> Result<&Avatar, crate::error::WorldError> {
        self.avatar(actor).ok_or(crate::error::WorldError::NotJoined)
    }

    // --- ids and chat ---

    /// Hands out the next id from the draft's counter.
    pub(super) fn alloc_id(&mut self) -> EntityId {
        self.read(Read::NextId(self.world.next_id));
        let id = self.next_id;
        self.next_id += 1;
        id
    }

    /// Retains a world chat entry (appended, then pruned, on commit).
    pub(super) fn retain_chat(&mut self, entry: ChatEntry) {
        if self.config().chat_retention_ms > 0 {
            self.chat.push(entry);
        }
    }

    /// `World::retained_chat` of the world under the draft, recorded as a
    /// read of the whole log: an entry added or dropped since makes the
    /// preview stale. The draft's own entries are not included; no command
    /// both retains chat and reads it.
    pub(super) fn retained_chat(&self, since_ms: i64, limit: usize, now_ms: i64) -> Vec<ChatEntry> {
        debug_assert!(self.chat.is_empty(), "a draft that retains chat does not read it");
        self.read(Read::Chat(self.world.chat.changes()));
        self.world.retained_chat(since_ms, limit, now_ms)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn base(entries: &[(EntityId, &'static str)]) -> BTreeMap<EntityId, &'static str> {
        entries.iter().copied().collect()
    }

    fn all<'a>(
        layer: &'a Layer<&'static str>,
        base: &'a BTreeMap<EntityId, &'static str>,
    ) -> Vec<&'static str> {
        layer.iter(base).copied().collect()
    }

    #[test]
    fn a_layer_merges_written_removed_and_created_entries_in_order() {
        let world = base(&[(2, "b"), (4, "d"), (6, "f"), (8, "h")]);
        let mut layer = Layer::new();
        assert_eq!(all(&layer, &world), ["b", "d", "f", "h"]);
        assert_eq!(layer.len(&world), 4);

        layer.insert(1, "a"); // created before the first
        *layer.get_mut(&world, 4).unwrap() = "D"; // written
        assert_eq!(layer.remove(&world, 6), Some("f")); // removed
        layer.insert(7, "g"); // created between
        layer.insert(9, "i"); // created after the last
        assert_eq!(all(&layer, &world), ["a", "b", "D", "g", "h", "i"]);
        assert_eq!(layer.len(&world), 6);
        assert_eq!((layer.get(&world, 4), layer.get(&world, 6)), (Some(&"D"), None));

        // Removing a created entry, and every base entry.
        assert_eq!(layer.remove(&world, 7), Some("g"));
        for id in [2, 4, 8] {
            assert!(layer.remove(&world, id).is_some());
        }
        assert_eq!(all(&layer, &world), ["a", "i"]);
        assert_eq!(layer.len(&world), 2);
        // Removing what is gone, or never was, changes nothing.
        assert_eq!(layer.remove(&world, 6), None);
        assert_eq!(layer.remove(&world, 5), None);
        assert!(!layer.has(5));
        assert!(layer.get_mut(&world, 6).is_none());
        assert!(layer.get_mut(&world, 5).is_none() && !layer.has(5));
        // A removed entry comes back when written again.
        layer.insert(6, "F");
        assert_eq!(all(&layer, &world), ["a", "F", "i"]);
        assert_eq!(layer.len(&world), 3);
        // The base is untouched throughout.
        assert_eq!(world.len(), 4);
    }

    #[test]
    fn a_layer_over_an_empty_base() {
        let world = base(&[]);
        let mut layer = Layer::new();
        assert!(all(&layer, &world).is_empty());
        layer.insert(3, "c");
        layer.insert(1, "a");
        assert_eq!(all(&layer, &world), ["a", "c"]);
        layer.remove(&world, 1);
        assert_eq!((all(&layer, &world), layer.len(&world)), (vec!["c"], 1));
    }

    /// `group_of`, `group_members` and `scripted_objects` (from the world's
    /// index, corrected by the draft's writes) give what scanning the draft's
    /// objects gives, through removed, created, regrouped and (un)scripted
    /// entries, and record the same whole-collection read.
    #[test]
    fn group_members_and_the_scripted_count_equal_a_scan_of_the_draft() {
        use crate::types::{ObjectSpec, UserId};

        let mut state: u64 = 0x9E37_79B9_7F4A_7C15;
        let mut next = move |n: u64| {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            state % n
        };
        let object = |id: EntityId, group: EntityId, scripted: bool| {
            let spec = ObjectSpec { link_group: group, ..Default::default() };
            let mut object = Object::new(id, UserId::from("o"), spec);
            object.scripted = scripted;
            object
        };
        for round in 0..100 {
            let objects: Vec<Object> =
                (1..=next(30)).map(|id| object(id, next(4), next(3) == 0)).collect();
            let world = World::new(WorldConfig::default(), objects, 1);
            let mut d = Draft::new(&world);
            for step in 0..40 {
                let id = 1 + next(40);
                match next(4) {
                    0 => d.insert_object(id, object(id, next(4), next(3) == 0)),
                    1 => {
                        d.remove_object(id);
                    }
                    _ => {
                        let (group, scripted, how) = (next(4), next(2) == 0, next(3));
                        if let Some(o) = d.object_mut(id) {
                            if how != 1 {
                                o.spec.link_group = group;
                            }
                            if how != 0 {
                                o.scripted = scripted;
                            }
                        }
                    }
                }
                let at = format!("round {round}, step {step}");
                let all: Vec<(EntityId, EntityId, bool)> =
                    d.objects().map(|o| (o.id, o.spec.link_group, o.scripted)).collect();
                for group in 1..4 {
                    let scanned: Vec<EntityId> =
                        all.iter().filter(|o| o.1 == group).map(|o| o.0).collect();
                    assert_eq!(d.group_members(group), scanned, "{at}, group {group}");
                }
                for id in 1..=40 {
                    let scanned: Vec<EntityId> = match all.iter().find(|o| o.0 == id) {
                        None => Vec::new(),
                        Some(&(_, 0, _)) => vec![id],
                        Some(&(_, group, _)) => {
                            all.iter().filter(|o| o.1 == group).map(|o| o.0).collect()
                        }
                    };
                    assert_eq!(d.group_of(id), scanned, "{at}, object {id}");
                }
                let scripted = all.iter().filter(|o| o.2).count();
                assert_eq!(d.scripted_objects(), scripted, "{at}");
            }
        }

        // The reads: the whole collection, as a scan records.
        let world = World::new(
            WorldConfig::default(),
            vec![object(1, 7, false), object(2, 7, true), object(3, 0, false)],
            1,
        );
        let changes = world.objects.changes();
        let d = Draft::new(&world);
        assert_eq!(d.group_of(3), [3]);
        assert!(!d.reads.borrow().contains(&Read::Objects(changes)), "a lone object");
        assert_eq!(d.group_of(1), [1, 2]);
        assert_eq!(*d.reads.borrow(), [Read::Object(3, 3), Read::Object(1, 1), Read::Objects(3)]);
        let d = Draft::new(&world);
        assert_eq!(d.scripted_objects(), 1);
        assert_eq!(*d.reads.borrow(), [Read::Objects(changes)]);
    }

    /// Random layers against a plain map that is written directly.
    #[test]
    fn a_layer_matches_writing_the_map_itself() {
        let mut state: u64 = 0x2545_F491_4F6C_DD1D;
        let mut next = move |n: u64| {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            state % n
        };
        for _ in 0..200 {
            let world: BTreeMap<EntityId, u64> =
                (0..next(12)).map(|_| (next(20), next(1000))).collect();
            let mut expected = world.clone();
            let mut layer = Layer::new();
            for _ in 0..30 {
                let id = next(22);
                match next(3) {
                    0 => {
                        let v = next(1000);
                        layer.insert(id, v);
                        expected.insert(id, v);
                    }
                    1 => assert_eq!(layer.remove(&world, id), expected.remove(&id)),
                    _ => {
                        let v = next(1000);
                        let got = layer.get_mut(&world, id).map(|x| {
                            *x = v;
                            v
                        });
                        let want = expected.get_mut(&id).map(|x| {
                            *x = v;
                            v
                        });
                        assert_eq!(got, want);
                    }
                }
                let merged: Vec<u64> = layer.iter(&world).copied().collect();
                assert_eq!(merged, expected.values().copied().collect::<Vec<_>>());
                assert_eq!(layer.len(&world), expected.len());
                for id in 0..22 {
                    assert_eq!(layer.get(&world, id), expected.get(&id));
                }
            }
        }
    }
}
