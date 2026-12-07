//! A map by id that counts its writes and remembers when each entry was last
//! written: the base of the world's containers ([`super::object_map::ObjectMap`],
//! [`ItemMap`], [`AvatarMap`]).
//!
//! Reads go through `Deref` to the map. The only ways to change it are the
//! methods below, and each one counts as a write: it bumps the container's
//! counter (`changes`) and sets the revision of the entry it touches to the
//! new counter value. Nothing hands out the map itself mutably, so no write
//! can skip the bump.

use std::collections::BTreeMap;
use std::ops::Deref;

use crate::types::{EntityId, InventoryItem};

use super::Presence;

/// The inventory items of all users, by id.
pub(super) type ItemMap = Entries<InventoryItem>;

/// The avatars present, with their bookkeeping, by id.
pub(super) type AvatarMap = Entries<Presence>;

#[derive(Clone)]
pub(super) struct Entries<V> {
    map: BTreeMap<EntityId, V>,
    /// The value of `changes` at each present entry's last write. An absent
    /// entry has none (revision 0).
    revs: BTreeMap<EntityId, u64>,
    changes: u64,
}

impl<V> Default for Entries<V> {
    fn default() -> Self {
        Entries { map: BTreeMap::new(), revs: BTreeMap::new(), changes: 0 }
    }
}

impl<V> Entries<V> {
    /// A container holding `entries`, each written once, in ascending id
    /// order (start-up loading counts as writes like any other).
    #[cfg(test)]
    pub(super) fn new(entries: impl IntoIterator<Item = (EntityId, V)>) -> Self {
        let mut map = Entries::default();
        for (id, value) in entries {
            map.insert(id, value);
        }
        map
    }

    /// How many times the container has been changed, or may have been.
    /// Only ever compared for equality.
    pub(super) fn changes(&self) -> u64 {
        self.changes
    }

    /// The value of [`Entries::changes`] at the entry's last write; 0 if it
    /// is absent.
    pub(super) fn rev(&self, id: EntityId) -> u64 {
        self.revs.get(&id).copied().unwrap_or(0)
    }

    /// Counts one write of `id`: bumps the counter, and the entry's revision
    /// if `present`.
    fn bump(&mut self, id: EntityId, present: bool) {
        self.changes += 1;
        if present {
            self.revs.insert(id, self.changes);
        } else {
            self.revs.remove(&id);
        }
    }

    pub(super) fn insert(&mut self, id: EntityId, value: V) -> Option<V> {
        self.bump(id, true);
        self.map.insert(id, value)
    }

    /// Counts as a change even if `id` is absent.
    pub(super) fn remove(&mut self, id: &EntityId) -> Option<V> {
        self.bump(*id, false);
        self.map.remove(id)
    }

    /// Write access to one entry. Counts as a change (of the container, and
    /// of the entry if present) whether or not the caller then changes it.
    pub(super) fn get_mut(&mut self, id: &EntityId) -> Option<&mut V> {
        let present = self.map.contains_key(id);
        self.bump(*id, present);
        self.map.get_mut(id)
    }

    /// Removes every entry, then inserts `entries`: each removal and
    /// insertion counts as a write.
    pub(super) fn replace_all(&mut self, entries: impl IntoIterator<Item = (EntityId, V)>) {
        let old: Vec<EntityId> = self.map.keys().copied().collect();
        for id in old {
            self.remove(&id);
        }
        for (id, value) in entries {
            self.insert(id, value);
        }
    }
}

impl<V> Deref for Entries<V> {
    type Target = BTreeMap<EntityId, V>;

    fn deref(&self) -> &Self::Target {
        &self.map
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_write_bumps_the_counter_and_the_entry() {
        let mut m: Entries<&str> = Entries::new([(1, "a"), (2, "b")]);
        assert_eq!((m.changes(), m.rev(1), m.rev(2), m.rev(3)), (2, 1, 2, 0));

        m.insert(3, "c");
        assert_eq!((m.changes(), m.rev(3)), (3, 3));
        // Replacing an entry is a write of it.
        m.insert(1, "A");
        assert_eq!((m.changes(), m.rev(1), m.rev(2)), (4, 4, 2));

        // Write access counts whether or not the value changes.
        let _ = m.get_mut(&2);
        assert_eq!((m.changes(), m.rev(2)), (5, 5));
        *m.get_mut(&3).unwrap() = "C";
        assert_eq!((m.changes(), m.rev(3), m[&3]), (6, 6, "C"));
        // An absent entry: the container counts it, the entry stays absent.
        assert!(m.get_mut(&9).is_none());
        assert_eq!((m.changes(), m.rev(9)), (7, 0));

        // A removed entry is absent again: revision 0.
        assert_eq!(m.remove(&1), Some("A"));
        assert_eq!((m.changes(), m.rev(1)), (8, 0));
        assert_eq!(m.remove(&1), None);
        assert_eq!(m.changes(), 9);
        // Untouched entries keep their revision throughout.
        assert_eq!(m.rev(2), 5);
    }

    #[test]
    fn replacing_everything_counts_each_entry() {
        let mut m: Entries<u8> = Entries::new([(1, 1), (2, 2)]);
        m.replace_all([(2, 20), (5, 50)]);
        // Two removals, two insertions.
        assert_eq!(m.changes(), 6);
        assert_eq!((m.rev(1), m.rev(2), m.rev(5)), (0, 5, 6));
        assert_eq!(m.keys().copied().collect::<Vec<_>>(), vec![2, 5]);
    }

    #[test]
    fn revisions_only_move_forward() {
        let mut m: Entries<u32> = Entries::default();
        let mut last = 0;
        for step in 0..100u32 {
            let id = EntityId::from(step % 7);
            match step % 3 {
                0 => {
                    m.insert(id, step);
                }
                1 => {
                    if let Some(v) = m.get_mut(&id) {
                        *v += 1;
                    }
                }
                _ => {
                    m.remove(&id);
                }
            }
            assert!(m.changes() > last);
            last = m.changes();
            for id in m.keys() {
                assert!(m.rev(*id) > 0 && m.rev(*id) <= m.changes());
            }
        }
    }
}
