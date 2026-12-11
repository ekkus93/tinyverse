//! Where a newcomer stands when it joins (SPEC 2): the spawn point, unless
//! another avatar already stands there, so two arrivals never share one spot
//! and an agent never appears inside your own avatar in front of the camera.

use std::f32::consts::FRAC_1_SQRT_2 as D;

use glam::{Vec2, Vec3};

use super::collision;
use super::draft::Draft;
use super::ground::Ground;
use super::validate;

/// Closer than this, horizontally, two avatars stand in the same spot, metres.
const SPACING_M: f32 = 1.0;
/// How far apart the rings of free spots around the spawn point are, metres.
const RING_M: f32 = 1.2;
/// How many rings are tried before falling back to the spawn point itself.
const RINGS: usize = 4;
/// Directions around the spawn point, in the order they are tried: beside it
/// first, then behind it, and in front (where templates put their scene,
/// since the spawn point faces +Z) last.
const AROUND: [(f32, f32); 8] =
    [(-1.0, 0.0), (1.0, 0.0), (-D, -D), (D, -D), (0.0, -1.0), (-D, D), (D, D), (0.0, 1.0)];
/// A free spot's floor may be at most this far above or below the spawn
/// point's, metres: no landing on a roof or at the foot of a drop.
const MAX_RISE_M: f32 = 0.5;

impl Draft<'_> {
    /// Whether an avatar may start with its feet at `feet`: inside the bounds
    /// and clear of solid objects (a rejoin, where the user left).
    pub(super) fn fit_to_stand(&self, feet: Vec3) -> bool {
        let (objects, grid, _) = self.objects_and_grid();
        validate::in_bounds(self.config(), feet) && collision::clear(objects, grid, feet, &[])
    }

    /// Where a newcomer's feet go: `spawn` (the spawn point on the ground) if
    /// no other avatar stands there, else the first free spot on rings around
    /// it, on the floor there, inside the bounds and clear of solid objects.
    /// If every spot is taken, `spawn` after all.
    pub(super) fn arrival(&self, spawn: Vec3) -> Vec3 {
        let others: Vec<Vec3> = self.presences().map(|p| p.avatar.transform.position).collect();
        let taken = |at: Vec3| {
            others.iter().any(|o| {
                Vec2::new(o.x - at.x, o.z - at.z).length() < SPACING_M && (o.y - at.y).abs() < 2.0
            })
        };
        if !taken(spawn) {
            return spawn;
        }
        let config = self.config();
        let ground = Ground::of(config);
        let (objects, grid, _) = self.objects_and_grid();
        for ring in 1..=RINGS {
            let r = RING_M * ring as f32;
            for (dx, dz) in AROUND {
                let (x, z) = (spawn.x + dx * r, spawn.z + dz * r);
                let y = collision::floor_at(objects, grid, x, z, spawn.y, ground);
                let feet = Vec3::new(x, y, z);
                if (y - spawn.y).abs() <= MAX_RISE_M
                    && validate::in_bounds(config, feet)
                    && collision::clear(objects, grid, feet, &[])
                    && !taken(feet)
                {
                    return feet;
                }
            }
        }
        spawn
    }
}
