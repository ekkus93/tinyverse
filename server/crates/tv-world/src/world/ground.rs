//! The ground under server-driven moves (SPEC 23.2): the terrain's height, or
//! the plane y = 0 without terrain, clamped into the world's bounds.

use glam::{Vec2, Vec3};

use crate::terrain::Terrain;
use crate::types::WorldConfig;

/// Steepest terrain a walking `MoveTo` goes up, as rise over run (45 degrees).
const MAX_SLOPE: f32 = 1.0;
/// Rise allowed beyond the slope, metres: the surface is linear in pieces, so
/// a step can catch a little of the next piece's rise.
const SLOPE_SLACK_M: f32 = 0.02;

/// The ground: a height at every `(x, z)`.
#[derive(Clone, Copy)]
pub(super) struct Ground<'a> {
    terrain: Option<&'a Terrain>,
    low: f32,
    high: f32,
}

impl<'a> Ground<'a> {
    /// The terrain (or the plane y = 0 without one), clamped into `low..=high`.
    pub(super) fn new(terrain: Option<&'a Terrain>, low: f32, high: f32) -> Ground<'a> {
        Ground { terrain, low, high }
    }

    /// The ground of a world: its terrain, or the plane y = 0, within its bounds.
    pub(super) fn of(config: &'a WorldConfig) -> Ground<'a> {
        Ground::new(config.terrain.as_deref(), config.bounds_min.y, config.bounds_max.y)
    }

    /// The plane y = 0, unbounded (tests).
    #[cfg(test)]
    pub(super) fn flat() -> Ground<'static> {
        Ground { terrain: None, low: f32::MIN, high: f32::MAX }
    }

    /// The ground's height at `(x, z)`.
    pub(super) fn at(&self, x: f32, z: f32) -> f32 {
        self.terrain.map_or(0.0, |t| t.height_at(x, z)).clamp(self.low, self.high)
    }

    /// The lowest the ground goes anywhere.
    pub(super) fn lowest(&self) -> f32 {
        self.terrain.map_or(0.0, |t| t.range().0).clamp(self.low, self.high)
    }

    /// The highest the ground rises along the straight line from `from` to `to` (x and z), within `radius` of it.
    pub(super) fn highest_along(&self, from: Vec2, to: Vec2, radius: f32) -> f32 {
        let Some(t) = self.terrain else {
            return self.at(0.0, 0.0);
        };
        let step = (t.spacing() * 0.5).max(0.05);
        let length = (to - from).length();
        let n = (length / step).ceil().max(1.0) as u32;
        let side = (to - from).normalize_or_zero().perp() * radius;
        (0..=n)
            .flat_map(|k| {
                let p = from.lerp(to, k as f32 / n as f32);
                [p, p + side, p - side]
            })
            .map(|p| self.at(p.x, p.y))
            .fold(f32::NEG_INFINITY, f32::max)
    }

    /// Whether a walk from the feet at `from` to `to` (x and z), ending on the floor `floor_y`, would climb terrain
    /// steeper than a walk goes up. Only a rise of the terrain itself counts: a step onto an object is the
    /// floor's business.
    pub(super) fn too_steep(&self, from: Vec3, to: Vec2, floor_y: f32) -> bool {
        if self.terrain.is_none() {
            return false;
        }
        let ground = self.at(to.x, to.y);
        let run = (to - Vec2::new(from.x, from.z)).length();
        floor_y <= ground + 1e-4 && ground - from.y > run * MAX_SLOPE + SLOPE_SLACK_M
    }
}
