//! The world's objects by id, with what is derived from them: the collision
//! grid, the members of each link group and the number of scripted objects.
//!
//! Every write counts (see [`Entries`]): the container's `changes` counter,
//! which each avatar's `seen_changes` compares to notice "the objects
//! changed", and the written object's revision. The derived data is updated
//! on each write, so it always matches the objects.

use std::collections::{BTreeMap, BTreeSet};
use std::ops::Deref;
#[cfg(test)]
use std::ops::DerefMut;

use super::collision::Grid;
use super::entries::Entries;
use crate::types::{EntityId, Object};

/// The objects by id. Reads go through `Deref` to the map; the only ways to
/// change it are [`ObjectMap::insert`], [`ObjectMap::remove`] and
/// [`ObjectMap::get_mut`], and each counts as a change and keeps the derived
/// data current.
#[derive(Clone, Default)]
pub(super) struct ObjectMap {
    entries: Entries<Object>,
    derived: Derived,
}

/// What an [`ObjectMap`] keeps from its objects, updated object by object.
#[derive(Clone, Default)]
struct Derived {
    /// The blocking objects by place, for the moves the world makes itself.
    grid: Grid,
    /// The ids of the objects of each link group (`link_group` not 0). A
    /// group with no objects has no entry.
    groups: BTreeMap<EntityId, BTreeSet<EntityId>>,
    /// How many objects are `scripted`.
    scripted: usize,
}

impl Derived {
    fn add(&mut self, id: EntityId, object: &Object) {
        self.grid.add(id, object);
        let group = object.spec.link_group;
        if group != 0 {
            self.groups.entry(group).or_default().insert(id);
        }
        if object.scripted {
            self.scripted += 1;
        }
    }

    fn remove(&mut self, id: EntityId, object: &Object) {
        self.grid.remove(id, object);
        let group = object.spec.link_group;
        if group != 0
            && let Some(members) = self.groups.get_mut(&group)
        {
            members.remove(&id);
            if members.is_empty() {
                self.groups.remove(&group);
            }
        }
        if object.scripted {
            self.scripted -= 1;
        }
    }

    /// Built from scratch from `objects`.
    #[cfg(test)]
    fn build(objects: &BTreeMap<EntityId, Object>) -> Self {
        let mut groups: BTreeMap<EntityId, BTreeSet<EntityId>> = BTreeMap::new();
        for (id, object) in objects {
            if object.spec.link_group != 0 {
                groups.entry(object.spec.link_group).or_default().insert(*id);
            }
        }
        Derived {
            grid: Grid::build(objects),
            groups,
            scripted: objects.values().filter(|object| object.scripted).count(),
        }
    }
}

impl ObjectMap {
    /// Holds `objects`, each written once.
    pub(super) fn new(objects: impl IntoIterator<Item = (EntityId, Object)>) -> Self {
        let mut map = ObjectMap::default();
        for (id, object) in objects {
            map.insert(id, object);
        }
        map
    }

    /// How many times the map has been changed, or may have been. Only ever
    /// compared for equality.
    pub(super) fn changes(&self) -> u64 {
        self.entries.changes()
    }

    /// The value of [`ObjectMap::changes`] at the object's last write; 0 if
    /// it is absent.
    pub(super) fn rev(&self, id: EntityId) -> u64 {
        self.entries.rev(id)
    }

    /// The collision grid of the current objects.
    pub(super) fn grid(&self) -> &Grid {
        &self.derived.grid
    }

    /// The ids of the objects whose `link_group` is `group`, ascending. Empty
    /// for group 0 (not linked) and for a group no object is in.
    pub(super) fn group_members(&self, group: EntityId) -> impl Iterator<Item = EntityId> + '_ {
        self.derived.groups.get(&group).into_iter().flatten().copied()
    }

    /// How many objects are `scripted`.
    pub(super) fn scripted_count(&self) -> usize {
        self.derived.scripted
    }

    pub(super) fn insert(&mut self, id: EntityId, object: Object) -> Option<Object> {
        if let Some(old) = self.entries.get(&id) {
            self.derived.remove(id, old);
        }
        self.derived.add(id, &object);
        self.entries.insert(id, object)
    }

    /// Counts as a change even if `id` is absent.
    pub(super) fn remove(&mut self, id: &EntityId) -> Option<Object> {
        let old = self.entries.remove(id);
        if let Some(old) = &old {
            self.derived.remove(*id, old);
        }
        old
    }

    /// Write access to one object, for tests that set up a world directly
    /// (a commit writes whole objects through `insert` and `remove`). Counts
    /// as a change whether or not the caller then changes the object (and
    /// even if it is absent). The derived data follows the object when the
    /// returned guard is dropped.
    #[cfg(test)]
    pub(super) fn get_mut(&mut self, id: &EntityId) -> Option<ObjectMut<'_>> {
        let object = self.entries.get_mut(id)?;
        self.derived.remove(*id, object);
        Some(ObjectMut { id: *id, object, derived: &mut self.derived })
    }

    /// Whether the grid equals one built from scratch from the objects.
    #[cfg(test)]
    pub(super) fn grid_is_current(&self) -> bool {
        self.derived.grid.cells() == Grid::build(&self.entries).cells()
    }

    /// Whether the link groups' members and the scripted count equal those
    /// counted from scratch from the objects.
    #[cfg(test)]
    pub(super) fn index_is_current(&self) -> bool {
        let rebuilt = Derived::build(&self.entries);
        self.derived.groups == rebuilt.groups && self.derived.scripted == rebuilt.scripted
    }
}

impl Deref for ObjectMap {
    type Target = BTreeMap<EntityId, Object>;

    fn deref(&self) -> &Self::Target {
        &self.entries
    }
}

/// Write access to one object of an [`ObjectMap`]. The object is out of the
/// derived data (its grid cells, its group, the scripted count) while the
/// guard lives and goes back, as it is then, when the guard is dropped.
#[cfg(test)]
pub(super) struct ObjectMut<'a> {
    id: EntityId,
    object: &'a mut Object,
    derived: &'a mut Derived,
}

#[cfg(test)]
impl Deref for ObjectMut<'_> {
    type Target = Object;

    fn deref(&self) -> &Object {
        self.object
    }
}

#[cfg(test)]
impl DerefMut for ObjectMut<'_> {
    fn deref_mut(&mut self) -> &mut Object {
        self.object
    }
}

#[cfg(test)]
impl Drop for ObjectMut<'_> {
    fn drop(&mut self) {
        self.derived.add(self.id, self.object);
    }
}

#[cfg(test)]
mod tests {
    use glam::{Quat, Vec3};

    use super::*;
    use crate::types::{ObjectSpec, Shape, UserId};

    /// A few lines of xorshift: deterministic, no dependency.
    struct Rng(u64);

    impl Rng {
        fn next(&mut self) -> u64 {
            self.0 ^= self.0 << 13;
            self.0 ^= self.0 >> 7;
            self.0 ^= self.0 << 17;
            self.0
        }

        fn below(&mut self, n: u64) -> u64 {
            self.next() % n
        }

        /// Uniform in `lo..hi`.
        fn range(&mut self, lo: f32, hi: f32) -> f32 {
            lo + (self.next() >> 40) as f32 / (1u64 << 24) as f32 * (hi - lo)
        }
    }

    fn random_spec(rng: &mut Rng) -> ObjectSpec {
        let shapes = [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Plane];
        ObjectSpec {
            shape: shapes[rng.below(shapes.len() as u64) as usize],
            position: Vec3::new(
                rng.range(-30.0, 30.0),
                rng.range(0.0, 5.0),
                rng.range(-30.0, 30.0),
            ),
            scale: Vec3::new(rng.range(0.1, 12.0), rng.range(0.1, 3.0), rng.range(0.1, 12.0)),
            rotation: Quat::from_rotation_y(rng.range(0.0, 6.3)),
            // Mostly blocking, sometimes not, so writes move objects in and out of the grid.
            solid: rng.below(4) != 0,
            water: rng.below(6) == 0,
            ..Default::default()
        }
    }

    /// An object in one of a few link groups (or none), sometimes scripted.
    fn random_object(rng: &mut Rng, id: EntityId) -> Object {
        let spec = ObjectSpec { link_group: rng.below(5), ..random_spec(rng) };
        let mut object = Object::new(id, UserId::from("o"), spec);
        object.scripted = rng.below(3) == 0;
        object
    }

    #[test]
    fn the_group_index_and_scripted_count_equal_a_rebuild_after_every_write() {
        for seed in 1..=50u64 {
            let mut rng = Rng(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15) | 1);
            let initial: Vec<_> = (1..=20).map(|id| (id, random_object(&mut rng, id))).collect();
            let mut map = ObjectMap::new(initial);
            assert!(map.index_is_current(), "seed {seed}: after loading");
            let mut next_id = 21;
            for step in 0..300 {
                let existing: Vec<EntityId> = map.keys().copied().collect();
                let absent = next_id + 1000;
                let pick = |rng: &mut Rng| {
                    if existing.is_empty() || rng.below(10) == 0 {
                        absent
                    } else {
                        existing[rng.below(existing.len() as u64) as usize]
                    }
                };
                match rng.below(6) {
                    0 | 1 => {
                        let id = next_id;
                        next_id += 1;
                        map.insert(id, random_object(&mut rng, id));
                    }
                    2 => {
                        // Replaced whole: maybe another group, maybe (un)scripted.
                        let id = pick(&mut rng);
                        map.insert(id, random_object(&mut rng, id));
                    }
                    3 => {
                        map.remove(&pick(&mut rng));
                    }
                    4 => {
                        // Regrouped, (un)scripted, or both, in place.
                        let id = pick(&mut rng);
                        let group = rng.below(5);
                        let how = rng.below(3);
                        if let Some(mut object) = map.get_mut(&id) {
                            if how != 1 {
                                object.spec.link_group = group;
                            }
                            if how != 0 {
                                object.scripted = !object.scripted;
                            }
                        }
                    }
                    _ => {
                        // Write access without a change.
                        let _ = map.get_mut(&pick(&mut rng));
                    }
                }
                assert!(map.index_is_current(), "seed {seed}, step {step}");
                assert!(map.grid_is_current(), "seed {seed}, step {step}: grid");
            }
            // What the read methods answer, against a scan.
            for group in 0..5 {
                let scanned: Vec<EntityId> = map
                    .iter()
                    .filter(|(_, o)| group != 0 && o.spec.link_group == group)
                    .map(|(id, _)| *id)
                    .collect();
                assert_eq!(map.group_members(group).collect::<Vec<_>>(), scanned, "seed {seed}");
            }
            let scripted = map.values().filter(|o| o.scripted).count();
            assert_eq!(map.scripted_count(), scripted, "seed {seed}");
        }
    }

    #[test]
    fn the_incremental_grid_equals_a_rebuild_after_every_write() {
        for seed in 1..=50u64 {
            let mut rng = Rng(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15) | 1);
            let initial = (1..=20).map(|id| {
                let object = Object::new(id, UserId::from("o"), random_spec(&mut rng));
                (id, object)
            });
            let mut map = ObjectMap::new(initial.collect::<Vec<_>>());
            assert!(map.grid_is_current(), "seed {seed}: after loading");
            let mut next_id = 21;
            for step in 0..300 {
                let existing: Vec<EntityId> = map.keys().copied().collect();
                let absent = next_id + 1000;
                let pick = |rng: &mut Rng| {
                    if existing.is_empty() || rng.below(10) == 0 {
                        // Sometimes an id that is not there.
                        absent
                    } else {
                        existing[rng.below(existing.len() as u64) as usize]
                    }
                };
                match rng.below(6) {
                    0 | 1 => {
                        let id = next_id;
                        next_id += 1;
                        map.insert(id, Object::new(id, UserId::from("o"), random_spec(&mut rng)));
                    }
                    2 => {
                        // Replaced whole.
                        let id = pick(&mut rng);
                        map.insert(id, Object::new(id, UserId::from("o"), random_spec(&mut rng)));
                    }
                    3 => {
                        map.remove(&pick(&mut rng));
                    }
                    4 => {
                        // Moved, turned, resized or made (non-)blocking in place.
                        let id = pick(&mut rng);
                        let spec = random_spec(&mut rng);
                        if let Some(mut object) = map.get_mut(&id) {
                            match rng.below(4) {
                                0 => object.spec.position = spec.position,
                                1 => object.spec.rotation = spec.rotation,
                                2 => object.spec.scale = spec.scale,
                                _ => object.spec.solid = !object.spec.solid,
                            }
                        }
                    }
                    _ => {
                        // Write access without a change.
                        let _ = map.get_mut(&pick(&mut rng));
                    }
                }
                assert!(map.grid_is_current(), "seed {seed}, step {step}");
            }
        }
    }

    #[test]
    fn every_write_bumps_the_change_count_and_the_object() {
        let object = |id| Object::new(id, UserId::from("o"), ObjectSpec::default());
        let mut map = ObjectMap::new([(1, object(1)), (2, object(2))]);
        assert_eq!((map.changes(), map.rev(1), map.rev(2)), (2, 1, 2));
        map.insert(3, object(3));
        assert_eq!((map.changes(), map.rev(3)), (3, 3));
        map.get_mut(&1).unwrap().spec.name = "one".into();
        assert_eq!((map.changes(), map.rev(1), map[&1].spec.name.as_str()), (4, 4, "one"));
        // Write access counts even without a change, or an object.
        drop(map.get_mut(&2));
        assert_eq!((map.changes(), map.rev(2)), (5, 5));
        assert!(map.get_mut(&9).is_none());
        assert_eq!((map.changes(), map.rev(9)), (6, 0));
        map.remove(&3);
        assert_eq!((map.changes(), map.rev(3)), (7, 0));
        assert_eq!(map.rev(1), 4, "untouched");
    }
}
