//! The world's objects by id, counting every change so that what is built
//! from them (the collision grid) knows when it is out of date.

use std::collections::BTreeMap;
use std::ops::Deref;

use crate::types::{EntityId, Object};

/// The objects by id. Reads go through `Deref` to the map; the only ways to
/// change it are [`ObjectMap::insert`], [`ObjectMap::remove`] and
/// [`ObjectMap::get_mut`], and each counts as a change.
#[derive(Clone, Default)]
pub(super) struct ObjectMap {
    map: BTreeMap<EntityId, Object>,
    changes: u64,
}

impl ObjectMap {
    pub(super) fn new(map: BTreeMap<EntityId, Object>) -> Self {
        ObjectMap { map, changes: 0 }
    }

    /// How many times the map has been changed, or may have been.
    pub(super) fn changes(&self) -> u64 {
        self.changes
    }

    pub(super) fn insert(&mut self, id: EntityId, object: Object) -> Option<Object> {
        self.changes += 1;
        self.map.insert(id, object)
    }

    pub(super) fn remove(&mut self, id: &EntityId) -> Option<Object> {
        self.changes += 1;
        self.map.remove(id)
    }

    /// Counts as a change whether or not the caller then changes the object.
    pub(super) fn get_mut(&mut self, id: &EntityId) -> Option<&mut Object> {
        self.changes += 1;
        self.map.get_mut(id)
    }
}

impl Deref for ObjectMap {
    type Target = BTreeMap<EntityId, Object>;

    fn deref(&self) -> &Self::Target {
        &self.map
    }
}
