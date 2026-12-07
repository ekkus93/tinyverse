//! The world's objects by id, with the collision grid built from them.
//!
//! Every write counts (see [`Entries`]): the container's `changes` counter,
//! which each avatar's `seen_changes` compares to notice "the objects
//! changed", and the written object's revision. The grid is updated on each
//! write, so it always matches the objects.

use std::collections::BTreeMap;
use std::ops::Deref;
#[cfg(test)]
use std::ops::DerefMut;

use super::collision::Grid;
use super::entries::Entries;
use crate::types::{EntityId, Object};

/// The objects by id. Reads go through `Deref` to the map; the only ways to
/// change it are [`ObjectMap::insert`], [`ObjectMap::remove`] and
/// [`ObjectMap::get_mut`], and each counts as a change and keeps the grid
/// current.
#[derive(Clone, Default)]
pub(super) struct ObjectMap {
    entries: Entries<Object>,
    /// The blocking objects by place, for the moves the world makes itself.
    grid: Grid,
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
        &self.grid
    }

    pub(super) fn insert(&mut self, id: EntityId, object: Object) -> Option<Object> {
        if let Some(old) = self.entries.get(&id) {
            self.grid.remove(id, old);
        }
        self.grid.add(id, &object);
        self.entries.insert(id, object)
    }

    /// Counts as a change even if `id` is absent.
    pub(super) fn remove(&mut self, id: &EntityId) -> Option<Object> {
        let old = self.entries.remove(id);
        if let Some(old) = &old {
            self.grid.remove(*id, old);
        }
        old
    }

    /// Write access to one object, for tests that set up a world directly
    /// (a commit writes whole objects through `insert` and `remove`). Counts
    /// as a change whether or not the caller then changes the object (and
    /// even if it is absent). The grid follows the object when the returned
    /// guard is dropped.
    #[cfg(test)]
    pub(super) fn get_mut(&mut self, id: &EntityId) -> Option<ObjectMut<'_>> {
        let object = self.entries.get_mut(id)?;
        self.grid.remove(*id, object);
        Some(ObjectMut { id: *id, object, grid: &mut self.grid })
    }

    /// Whether the grid equals one built from scratch from the objects.
    #[cfg(test)]
    pub(super) fn grid_is_current(&self) -> bool {
        self.grid.cells() == Grid::build(&self.entries).cells()
    }
}

impl Deref for ObjectMap {
    type Target = BTreeMap<EntityId, Object>;

    fn deref(&self) -> &Self::Target {
        &self.entries
    }
}

/// Write access to one object of an [`ObjectMap`]. Its cells are out of the
/// grid while it lives and go back, for its new place, when it is dropped.
#[cfg(test)]
pub(super) struct ObjectMut<'a> {
    id: EntityId,
    object: &'a mut Object,
    grid: &'a mut Grid,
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
        self.grid.add(self.id, self.object);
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
