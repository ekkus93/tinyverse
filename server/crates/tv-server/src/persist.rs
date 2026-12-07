//! Write-behind of world changes.
//!
//! The world task notes which objects the events of each step touched. Every
//! few seconds, and on shutdown, it turns those ids into one
//! [`tv_store::Store::save_world`] batch: the current state of the objects
//! and inventory items that still exist, the ids of those that are gone, and
//! the id counter.
//!
//! A scripted take, place or give is saved apart from that, in one
//! transaction, from its [`Preview`] ([`SaveBatch::from_preview`]).

use std::collections::BTreeSet;

use tv_world::{EntityId, Event, EventKind, InventoryItem, Object, Preview};

/// One `save_world` call.
#[derive(Clone, Debug, PartialEq)]
pub struct SaveBatch {
    pub upserts: Vec<Object>,
    pub deletes: Vec<EntityId>,
    pub item_upserts: Vec<InventoryItem>,
    pub item_deletes: Vec<EntityId>,
    pub next_entity_id: EntityId,
}

impl SaveBatch {
    /// The rows a previewed command writes, straight from the preview: the
    /// objects and items it creates or changes, those it deletes, and the id
    /// counter. Every entry the command wrote is in it, announced by an
    /// event or not.
    pub fn from_preview(preview: &Preview) -> Self {
        let mut batch = SaveBatch {
            upserts: Vec::new(),
            deletes: Vec::new(),
            item_upserts: Vec::new(),
            item_deletes: Vec::new(),
            next_entity_id: preview.next_entity_id(),
        };
        for (id, object) in preview.objects_written() {
            match object {
                Some(object) => batch.upserts.push(object.clone()),
                None => batch.deletes.push(id),
            }
        }
        for (id, item) in preview.items_written() {
            match item {
                Some(item) => batch.item_upserts.push(item.clone()),
                None => batch.item_deletes.push(id),
            }
        }
        batch
    }
}

/// Which objects and inventory items changed since the last flush.
#[derive(Debug)]
pub struct Dirty {
    ids: BTreeSet<EntityId>,
    item_ids: BTreeSet<EntityId>,
    saved_next_id: EntityId,
}

impl Dirty {
    /// `saved_next_id` is the counter as the store already has it.
    pub fn new(saved_next_id: EntityId) -> Self {
        Dirty { ids: BTreeSet::new(), item_ids: BTreeSet::new(), saved_next_id }
    }

    /// Notes the objects an event touched.
    pub fn note(&mut self, event: &Event) {
        match &event.kind {
            EventKind::ObjectCreated { object, .. } | EventKind::ObjectUpdated { object, .. } => {
                self.ids.insert(object.id);
            }
            EventKind::ObjectDeleted { id, .. } => {
                self.ids.insert(*id);
            }
            EventKind::InventoryUpdated(item) => {
                self.item_ids.insert(item.id);
            }
            EventKind::InventoryRemoved { id } => {
                self.item_ids.insert(*id);
            }
            _ => {}
        }
    }

    pub fn note_all<'a>(&mut self, events: impl IntoIterator<Item = &'a Event>) {
        for e in events {
            self.note(e);
        }
    }

    /// The batch to save, or `None` if nothing changed. `lookup` gives the
    /// current state of an object, `lookup_item` that of an inventory item,
    /// or `None` if it no longer exists. Clears
    /// the dirty set: the caller must hand the batch to the store.
    pub fn take(
        &mut self,
        next_entity_id: EntityId,
        lookup: impl Fn(EntityId) -> Option<Object>,
        lookup_item: impl Fn(EntityId) -> Option<InventoryItem>,
    ) -> Option<SaveBatch> {
        if self.is_clean(next_entity_id) {
            return None;
        }
        let mut batch = SaveBatch {
            upserts: Vec::new(),
            deletes: Vec::new(),
            item_upserts: Vec::new(),
            item_deletes: Vec::new(),
            next_entity_id,
        };
        for id in std::mem::take(&mut self.item_ids) {
            match lookup_item(id) {
                Some(item) => batch.item_upserts.push(item),
                None => batch.item_deletes.push(id),
            }
        }
        for id in std::mem::take(&mut self.ids) {
            match lookup(id) {
                Some(object) => batch.upserts.push(object),
                None => batch.deletes.push(id),
            }
        }
        self.saved_next_id = next_entity_id;
        Some(batch)
    }

    /// Puts a batch that could not be saved back, so the next flush retries it.
    pub fn restore(&mut self, batch: &SaveBatch, saved_next_id: EntityId) {
        self.mark(
            batch.upserts.iter().map(|o| o.id).chain(batch.deletes.iter().copied()),
            batch.item_upserts.iter().map(|i| i.id).chain(batch.item_deletes.iter().copied()),
            saved_next_id,
        );
    }

    /// Marks objects and items as changed, so the next batch saves them as
    /// the world then has them (or deletes them). `saved_next_id` is the
    /// counter as the store now has it.
    pub fn mark(
        &mut self,
        ids: impl IntoIterator<Item = EntityId>,
        item_ids: impl IntoIterator<Item = EntityId>,
        saved_next_id: EntityId,
    ) {
        self.ids.extend(ids);
        self.item_ids.extend(item_ids);
        self.saved_next_id = saved_next_id;
    }

    pub fn is_clean(&self, next_entity_id: EntityId) -> bool {
        self.ids.is_empty() && self.item_ids.is_empty() && next_entity_id == self.saved_next_id
    }
}

#[cfg(test)]
mod tests {
    use std::collections::HashMap;

    use tv_world::{Audience, ObjectSpec, UserId};

    use super::*;

    fn object(id: EntityId) -> Object {
        Object::new(id, UserId("u".into()), ObjectSpec::default())
    }

    fn ev(kind: EventKind) -> Event {
        Event::new(Audience::All, kind)
    }

    #[test]
    fn nothing_to_save() {
        let mut d = Dirty::new(5);
        d.note(&ev(EventKind::AvatarLeft { id: 3 }));
        d.note(&ev(EventKind::Ack));
        assert!(d.is_clean(5));
        assert_eq!(d.take(5, |_| None, |_| None), None);
    }

    #[test]
    fn counter_alone_is_saved() {
        let mut d = Dirty::new(5);
        let batch = d.take(6, |_| None, |_| None).unwrap();
        assert_eq!(
            batch,
            SaveBatch {
                upserts: vec![],
                deletes: vec![],
                item_upserts: vec![],
                item_deletes: vec![],
                next_entity_id: 6
            }
        );
        assert_eq!(d.take(6, |_| None, |_| None), None);
    }

    #[test]
    fn current_state_and_deletions() {
        let mut d = Dirty::new(1);
        d.note_all(&[
            ev(EventKind::ObjectCreated { object: object(1), by: 9 }),
            ev(EventKind::ObjectCreated { object: object(2), by: 9 }),
            ev(EventKind::ObjectUpdated { object: object(1), by: 9 }),
            ev(EventKind::ObjectDeleted { id: 2, by: 9 }),
            ev(EventKind::ObjectDeleted { id: 3, by: 9 }),
        ]);
        let mut world = HashMap::new();
        let mut updated = object(1);
        updated.spec.name = "now".into();
        world.insert(1, updated.clone());
        let batch = d.take(10, |id| world.get(&id).cloned(), |_| None).unwrap();
        assert_eq!(batch.upserts, vec![updated]);
        assert_eq!(batch.deletes, vec![2, 3]);
        assert_eq!(batch.next_entity_id, 10);
        assert!(d.is_clean(10));
    }

    #[test]
    fn inventory_items_are_saved_and_deleted() {
        let mut d = Dirty::new(1);
        let item = |id| InventoryItem {
            script_keys: Vec::new(),
            scripted_members: Vec::new(),
            touchable_members: Vec::new(),
            id,
            owner: UserId("u".into()),
            creator: UserId("u".into()),
            name: "n".into(),
            objects: vec![ObjectSpec::default()],
            copy: true,
            transfer: true,
            modify: true,
            worn_at: None,
            fit_position: Default::default(),
            fit_rotation: tv_world::Quat::IDENTITY,
            fit_scale: tv_world::Vec3::ONE,
            run_while_worn: true,
            scripted: false,
            touchable: false,
        };
        d.note_all(&[
            ev(EventKind::InventoryUpdated(item(4))),
            ev(EventKind::InventoryUpdated(item(5))),
            ev(EventKind::InventoryRemoved { id: 5 }),
        ]);
        assert!(!d.is_clean(1));
        let batch = d.take(6, |_| None, |id| (id == 4).then(|| item(4))).unwrap();
        assert_eq!(batch.item_upserts, vec![item(4)]);
        assert_eq!(batch.item_deletes, vec![5]);
        d.restore(&batch, 1);
        assert!(!d.is_clean(6));
        assert_eq!(d.take(6, |_| None, |id| (id == 4).then(|| item(4))), Some(batch));
        assert!(d.is_clean(6));
    }

    #[test]
    fn a_moved_item_is_saved_with_its_new_owner() {
        // Giving a one-of-a-kind item: the giver is told it is removed and the
        // recipient that it is updated, but the item still exists.
        let mut d = Dirty::new(1);
        let moved = InventoryItem {
            script_keys: Vec::new(),
            scripted_members: Vec::new(),
            touchable_members: Vec::new(),
            id: 4,
            owner: UserId("recipient".into()),
            creator: UserId("maker".into()),
            name: "n".into(),
            objects: vec![ObjectSpec::default()],
            copy: false,
            transfer: true,
            modify: false,
            worn_at: None,
            fit_position: Default::default(),
            fit_rotation: tv_world::Quat::IDENTITY,
            fit_scale: tv_world::Vec3::ONE,
            run_while_worn: true,
            scripted: false,
            touchable: false,
        };
        d.note_all(&[
            ev(EventKind::InventoryRemoved { id: 4 }),
            ev(EventKind::InventoryUpdated(moved.clone())),
        ]);
        let batch = d.take(5, |_| None, |_| Some(moved.clone())).unwrap();
        assert_eq!(batch.item_upserts, vec![moved]);
        assert!(batch.item_deletes.is_empty());
    }

    #[test]
    fn a_preview_gives_its_rows_without_lookups() {
        use tv_world::{Appearance, ClientKind, Command, JoinRequest, Role, World, WorldConfig};
        let owner = UserId("maker".into());
        let mut world = World::new(
            WorldConfig::default(),
            vec![Object::new(1, owner.clone(), ObjectSpec::default())],
            2,
        );
        let request = JoinRequest {
            user_id: owner,
            name: "maker".into(),
            kind: ClientKind::Human,
            role: Role::Builder,
            appearance: Appearance::default(),
        };
        let (me, _) = world.join(request, 0).unwrap();
        let next = world.next_entity_id();

        let create = world.preview(me, Command::ObjectCreate(ObjectSpec::default()), 0).unwrap();
        let batch = SaveBatch::from_preview(&create);
        assert_eq!(batch.upserts.len(), 1);
        assert_eq!(batch.upserts[0].id, next);
        assert!(batch.deletes.is_empty() && batch.item_upserts.is_empty());
        assert_eq!(batch.next_entity_id, next + 1);

        let take = world.preview(me, Command::InventoryTake { object_id: 1 }, 0).unwrap();
        let batch = SaveBatch::from_preview(&take);
        assert!(batch.upserts.is_empty());
        assert_eq!(batch.deletes, vec![1]);
        assert_eq!(batch.item_upserts.len(), 1);
        assert_eq!(batch.item_upserts[0].id, next);
        assert!(batch.item_deletes.is_empty());
        // The same rows the committed world has.
        world.commit(take).unwrap();
        assert!(world.object(1).is_none());
        assert_eq!(world.inventory_item(next), Some(&batch.item_upserts[0]));
    }

    #[test]
    fn failed_batch_is_retried() {
        let mut d = Dirty::new(1);
        d.note(&ev(EventKind::ObjectCreated { object: object(4), by: 9 }));
        let batch = d.take(5, |id| Some(object(id)), |_| None).unwrap();
        d.restore(&batch, 1);
        assert!(!d.is_clean(5));
        let again = d.take(5, |id| Some(object(id)), |_| None).unwrap();
        assert_eq!(again, batch);
    }
}
