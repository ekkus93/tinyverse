//! Solid objects as the world sees them, for the moves it makes itself
//! (`MoveTo`, SPEC 5.2). Clients still resolve collisions for the avatars they
//! move; this only keeps server-driven avatars from walking through walls.
//!
//! An object blocks when it is solid and not water, as on the client. Its
//! shape is the unit shape the client draws (box, sphere, cylinder, cone,
//! wedge, plane, each fitting the unit cube centred on the origin) scaled per
//! axis, turned and placed. The avatar is a column of spheres the size of the
//! client's character controller (radius 0.3 m, 1.8 m tall), starting above
//! its step height so that it walks over anything up to 0.4 m high, as a
//! player does.
//!
//! Distances are worked out in the object's own unit space and taken back to
//! world space: exact for boxes and planes, close for other shapes unless they
//! are scaled very unevenly.

use std::collections::{BTreeMap, HashMap};

use glam::{Mat3, Vec2, Vec3};

use super::ground::Ground;
use crate::types::{EntityId, Object, Shape};

/// The avatar's radius, as the client's character controller.
pub(super) const AVATAR_RADIUS: f32 = 0.3;
/// Heights above the feet of the spheres that make up the avatar's body: the
/// lowest one clears [`STEP_HEIGHT`], the highest reaches the top of the head
/// (1.8 m).
const BODY: [f32; 4] = [0.7, 1.0, 1.3, 1.5];
/// Anything lower than this under the body is stepped over, as by a player.
pub(super) const STEP_HEIGHT: f32 = BODY[0] - AVATAR_RADIUS;
/// Longest step between two checks along a move, metres: well under the
/// avatar's width, so even a plane (no thickness) is not jumped over.
const SAMPLE_M: f32 = 0.1;
/// Side of a [`Grid`] cell, metres.
const CELL_M: f32 = 4.0;

/// The blocking objects by the square cells of the ground (x and z) that
/// their bounds cover, so a move looks only at the objects near it, not at
/// every object in the world. Owned by `ObjectMap`, which keeps it current:
/// each write takes the old object out and puts the new one in.
#[derive(Clone, Default)]
pub(super) struct Grid {
    /// Only cells that hold an object; each id at most once per cell.
    cells: HashMap<(i32, i32), Vec<EntityId>>,
}

fn cell(v: f32) -> i32 {
    (v / CELL_M).floor() as i32
}

impl Grid {
    /// A grid holding `objects`, built from scratch.
    #[cfg(test)]
    pub(super) fn build(objects: &BTreeMap<EntityId, Object>) -> Self {
        let mut grid = Grid::default();
        for (id, o) in objects {
            grid.add(*id, o);
        }
        grid
    }

    /// The cells `o` covers, if it blocks.
    fn cells_of(o: &Object) -> impl Iterator<Item = (i32, i32)> {
        blocks(o).then(|| bounds(o)).into_iter().flat_map(|(min, max)| {
            (cell(min.x)..=cell(max.x))
                .flat_map(move |x| (cell(min.z)..=cell(max.z)).map(move |z| (x, z)))
        })
    }

    /// Puts object `id`, as `o`, into the cells it covers.
    pub(super) fn add(&mut self, id: EntityId, o: &Object) {
        for c in Self::cells_of(o) {
            self.cells.entry(c).or_default().push(id);
        }
    }

    /// Takes object `id` out of the cells `o` (as it was added) covers.
    pub(super) fn remove(&mut self, id: EntityId, o: &Object) {
        for c in Self::cells_of(o) {
            if let Some(ids) = self.cells.get_mut(&c) {
                if let Some(i) = ids.iter().position(|&other| other == id) {
                    ids.swap_remove(i);
                }
                if ids.is_empty() {
                    self.cells.remove(&c);
                }
            }
        }
    }

    /// The cells and their ids in a fixed order, to compare grids.
    #[cfg(test)]
    pub(super) fn cells(&self) -> BTreeMap<(i32, i32), Vec<EntityId>> {
        self.cells
            .iter()
            .map(|(c, ids)| {
                let mut ids = ids.clone();
                ids.sort_unstable();
                (*c, ids)
            })
            .collect()
    }

    /// The ids of the blocking objects in the cells that the box from `low`
    /// to `high` covers, each once.
    fn near(&self, low: Vec3, high: Vec3) -> Vec<EntityId> {
        let mut ids = Vec::new();
        for x in cell(low.x)..=cell(high.x) {
            for z in cell(low.z)..=cell(high.z) {
                if let Some(c) = self.cells.get(&(x, z)) {
                    ids.extend_from_slice(c);
                }
            }
        }
        ids.sort_unstable();
        ids.dedup();
        ids
    }
}

/// Whether an object stops avatars: solid and not water (SPEC 18).
fn blocks(o: &Object) -> bool {
    o.spec.solid && !o.spec.water
}

/// The object's world-space bounding box, from its turned and scaled unit cube.
fn bounds(o: &Object) -> (Vec3, Vec3) {
    let m = Mat3::from_quat(o.spec.rotation);
    let half = o.spec.scale.abs() * 0.5;
    let abs = Mat3::from_cols(m.x_axis.abs(), m.y_axis.abs(), m.z_axis.abs());
    let extent = abs * half;
    (o.spec.position - extent, o.spec.position + extent)
}

/// The closest point to `q` in the 2D triangle `a b c` (Ericson, Real-Time
/// Collision Detection, 5.1.5); `q` itself when it lies inside.
fn closest_in_triangle(q: Vec2, a: Vec2, b: Vec2, c: Vec2) -> Vec2 {
    let ab = b - a;
    let ac = c - a;
    let ap = q - a;
    let d1 = ab.dot(ap);
    let d2 = ac.dot(ap);
    if d1 <= 0.0 && d2 <= 0.0 {
        return a;
    }
    let bp = q - b;
    let d3 = ab.dot(bp);
    let d4 = ac.dot(bp);
    if d3 >= 0.0 && d4 <= d3 {
        return b;
    }
    let vc = d1 * d4 - d3 * d2;
    if vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0 {
        return a + ab * (d1 / (d1 - d3));
    }
    let cp = q - c;
    let d5 = ab.dot(cp);
    let d6 = ac.dot(cp);
    if d6 >= 0.0 && d5 <= d6 {
        return c;
    }
    let vb = d5 * d2 - d1 * d6;
    if vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0 {
        return a + ac * (d2 / (d2 - d6));
    }
    let va = d3 * d6 - d5 * d4;
    if va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0 {
        return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
    }
    let denom = 1.0 / (va + vb + vc);
    a + ab * (vb * denom) + ac * (vc * denom)
}

/// The closest point to `q` in a unit shape (in its own space, fitting the
/// cube from -0.5 to 0.5); `q` itself when it lies inside.
fn closest_in_unit(shape: Shape, q: Vec3) -> Vec3 {
    const H: f32 = 0.5;
    let clamp = |v: f32| v.clamp(-H, H);
    match shape {
        Shape::Box => Vec3::new(clamp(q.x), clamp(q.y), clamp(q.z)),
        // Flat in its own XZ plane.
        Shape::Plane => Vec3::new(clamp(q.x), 0.0, clamp(q.z)),
        Shape::Sphere => {
            let l = q.length();
            if l <= H { q } else { q * (H / l) }
        }
        // Axis along y: a disc times an interval, so each part is clamped.
        Shape::Cylinder => {
            let radial = Vec2::new(q.x, q.z);
            let l = radial.length();
            let r = if l <= H { radial } else { radial * (H / l) };
            Vec3::new(r.x, clamp(q.y), r.y)
        }
        // Apex up at y = 0.5, base of radius 0.5 at y = -0.5: a solid of
        // revolution, so the closest point lies in the half-plane through the
        // axis and `q`, in the triangle (axis, apex, rim).
        Shape::Cone => {
            let radial = Vec2::new(q.x, q.z);
            let l = radial.length();
            let p = closest_in_triangle(
                Vec2::new(l, q.y),
                Vec2::new(0.0, -H),
                Vec2::new(H, -H),
                Vec2::new(0.0, H),
            );
            let dir = if l > 1e-6 { radial / l } else { Vec2::X };
            Vec3::new(dir.x * p.x, p.y, dir.y * p.x)
        }
        // Full height at the back (-z), sloping down to the bottom front edge:
        // an interval in x times a triangle in (z, y).
        Shape::Wedge => {
            let p = closest_in_triangle(
                Vec2::new(q.z, q.y),
                Vec2::new(-H, -H),
                Vec2::new(H, -H),
                Vec2::new(-H, H),
            );
            Vec3::new(clamp(q.x), p.y, p.x)
        }
    }
}

/// Distance from the point `p` to the object, 0 inside it.
fn distance(o: &Object, p: Vec3) -> f32 {
    distance_scaled(o, p, o.spec.scale)
}

/// Distance from the point `p` to the object as if its size were `scale`.
fn distance_scaled(o: &Object, p: Vec3, scale: Vec3) -> f32 {
    let s = &o.spec;
    let scale = scale.abs().max(Vec3::splat(1e-6));
    let local = s.rotation.inverse() * (p - s.position) / scale;
    let closest = closest_in_unit(s.shape, local);
    let world = s.position + s.rotation * (closest * scale);
    p.distance(world)
}

/// Whether the avatar standing with its feet at `feet` overlaps the object.
fn overlaps(o: &Object, feet: Vec3) -> bool {
    BODY.iter().any(|h| distance(o, feet + Vec3::Y * *h) < AVATAR_RADIUS)
}

/// Moves an avatar from `from` towards `to` along a straight line. Returns
/// `None` if the way is clear, or the last free position before the first
/// solid object in the way. Two kinds of object never stop it, so that it is
/// not caught where it already is: those it overlaps at `from` (one built
/// around it), and those whose top is within a step above or below its feet
/// at `from` (one it stands on, such as a chair it stood up from, while a walk
/// brings it down to the ground). Something further below still stops it on
/// the way down, a roof under a flying avatar for instance. `grid` must be the grid of `objects`.
pub(super) fn sweep(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    to: Vec3,
) -> Option<Vec3> {
    let r = Vec3::splat(AVATAR_RADIUS);
    let low = from.min(to) + Vec3::Y * BODY[0] - r;
    let high = from.max(to) + Vec3::Y * BODY[BODY.len() - 1] + r;
    let standing_on = |top: f32| (top - from.y).abs() <= STEP_HEIGHT;
    let near: Vec<&Object> = grid
        .near(low, high)
        .iter()
        .filter_map(|id| objects.get(id))
        .filter(|o| {
            let (min, max) = bounds(o);
            min.cmple(high).all() && max.cmpge(low).all() && !standing_on(max.y)
        })
        .filter(|o| !overlaps(o, from))
        .collect();
    if near.is_empty() {
        return None;
    }
    let samples = ((to - from).length() / SAMPLE_M).ceil().max(1.0) as u32;
    let mut free = from;
    for i in 1..=samples {
        let p = from.lerp(to, i as f32 / samples as f32);
        if near.iter().any(|o| overlaps(o, p)) {
            return Some(free);
        }
        free = p;
    }
    None
}

/// The point `p` in the object's own unit space.
fn to_local(o: &Object, p: Vec3) -> Vec3 {
    let s = &o.spec;
    s.rotation.inverse() * (p - s.position) / s.scale.abs().max(Vec3::splat(1e-6))
}

/// A direction in the object's own unit space (not normalised).
fn dir_to_local(o: &Object, d: Vec3) -> Vec3 {
    let s = &o.spec;
    s.rotation.inverse() * d / s.scale.abs().max(Vec3::splat(1e-6))
}

/// Whether `q`, in the object's own space, lies inside its unit shape.
fn inside_unit(shape: Shape, q: Vec3) -> bool {
    shape != Shape::Plane && closest_in_unit(shape, q).distance_squared(q) < 1e-10
}

/// Where a ray from `o` along `d` (in unit space) enters the unit box, or
/// `None` if it misses it or starts inside it.
fn enter_unit_box(o: Vec3, d: Vec3) -> Option<f32> {
    let (mut enter, mut exit) = (f32::NEG_INFINITY, f32::INFINITY);
    for i in 0..3 {
        if d[i].abs() < 1e-9 {
            if o[i].abs() > 0.5 {
                return None;
            }
            continue;
        }
        let (a, b) = ((-0.5 - o[i]) / d[i], (0.5 - o[i]) / d[i]);
        enter = enter.max(a.min(b));
        exit = exit.min(a.max(b));
    }
    (enter <= exit && enter >= 0.0).then_some(enter)
}

/// The height of the object's surface straight below `(x, top, z)`: where a
/// ray going down from there first enters it. `None` if the ray misses it, or
/// starts inside it (the object rises above `top`: not something to stand on).
fn surface_below(o: &Object, x: f32, z: f32, top: f32) -> Option<f32> {
    let (min, max) = bounds(o);
    if x < min.x || x > max.x || z < min.z || z > max.z || min.y > top {
        return None;
    }
    let start = Vec3::new(x, top, z);
    let local = to_local(o, start);
    let down = dir_to_local(o, Vec3::NEG_Y);
    match o.spec.shape {
        // `t` is in world metres: the ray's direction is a unit vector in world space.
        Shape::Box => enter_unit_box(local, down).map(|t| top - t),
        Shape::Plane => {
            if down.y.abs() < 1e-9 {
                return None;
            }
            let t = -local.y / down.y;
            let hit = local + down * t;
            (t >= 0.0 && hit.x.abs() <= 0.5 && hit.z.abs() <= 0.5).then_some(top - t)
        }
        shape => {
            // Curved and sloped shapes: walk down through the bounds in small steps, then narrow the
            // first step that lands inside.
            if inside_unit(shape, local) {
                return None;
            }
            let (t0, t1) = ((top - max.y).max(0.0), top - min.y);
            let step = ((max.y - min.y) / 8.0).clamp(0.001, 0.02);
            let at = |t: f32| inside_unit(shape, local + down * t);
            let (mut out, mut t) = (t0, t0);
            while t <= t1 + step {
                if at(t) {
                    let mut inside = t;
                    for _ in 0..16 {
                        let mid = (out + inside) * 0.5;
                        if at(mid) { inside = mid } else { out = mid }
                    }
                    return Some(top - inside);
                }
                out = t;
                t += step;
            }
            None
        }
    }
}

/// The floor under `(x, z)` for an avatar whose feet are at `feet_y`: the
/// highest top of a solid object there that is at most a step above the feet
/// (so it can be stepped onto), or the ground there if there is none (or
/// the ground is higher).
pub(super) fn floor_at(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    x: f32,
    z: f32,
    feet_y: f32,
    ground: Ground<'_>,
) -> f32 {
    let p = Vec3::new(x, 0.0, z);
    let reach = feet_y + STEP_HEIGHT;
    grid.near(p, p)
        .iter()
        .filter_map(|id| objects.get(id))
        .filter_map(|o| surface_below(o, x, z, reach))
        .fold(ground.at(x, z), f32::max)
}

/// The solid objects the avatar overlaps with its feet at `feet`.
pub(super) fn overlapping(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    feet: Vec3,
) -> Vec<EntityId> {
    let r = Vec3::splat(AVATAR_RADIUS);
    grid.near(feet + Vec3::Y * BODY[0] - r, feet + Vec3::Y * BODY[BODY.len() - 1] + r)
        .into_iter()
        .filter(|id| objects.get(id).is_some_and(|o| overlaps(o, feet)))
        .collect()
}

/// Whether the avatar can step to `feet` from `previous`, by the rules of
/// [`sweep`]: it overlaps no solid object there other than those in
/// `exempt`, those it stands on (whose top is within a step of its feet, now
/// or before) and those it already overlapped at `previous`.
pub(super) fn fits(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    feet: Vec3,
    previous: Vec3,
    exempt: &[EntityId],
) -> bool {
    let r = Vec3::splat(AVATAR_RADIUS);
    let standing_on =
        |top: f32| (top - feet.y).abs() <= STEP_HEIGHT || (top - previous.y).abs() <= STEP_HEIGHT;
    grid.near(feet + Vec3::Y * BODY[0] - r, feet + Vec3::Y * BODY[BODY.len() - 1] + r)
        .iter()
        .filter(|id| !exempt.contains(id))
        .filter_map(|id| objects.get(id))
        .all(|o| !overlaps(o, feet) || standing_on(bounds(o).1.y) || overlaps(o, previous))
}

/// Whether the avatar's body, with its feet at `feet`, overlaps no solid
/// object other than those in `exempt`. Nothing is let through for being
/// underfoot or already touched: the check for flights, which stand on
/// nothing.
pub(super) fn clear(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    feet: Vec3,
    exempt: &[EntityId],
) -> bool {
    let r = Vec3::splat(AVATAR_RADIUS);
    grid.near(feet + Vec3::Y * BODY[0] - r, feet + Vec3::Y * BODY[BODY.len() - 1] + r)
        .iter()
        .filter(|id| !exempt.contains(id))
        .filter_map(|id| objects.get(id))
        .all(|o| !overlaps(o, feet))
}

/// The avatar's height, metres: the top of its body above its feet.
pub(super) const AVATAR_HEIGHT: f32 = BODY[BODY.len() - 1] + AVATAR_RADIUS;

/// The highest top of the solid objects whose bounds reach into the box from
/// `low` to `high` in x and z (at any height), or `None` if there are none.
pub(super) fn tops_between(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    low: Vec3,
    high: Vec3,
) -> Option<f32> {
    grid.near(low, high)
        .iter()
        .filter_map(|id| objects.get(id))
        .map(bounds)
        .filter(|(min, max)| min.x <= high.x && max.x >= low.x && min.z <= high.z && max.z >= low.z)
        .map(|(_, max)| max.y)
        .reduce(f32::max)
}

// ------------------------------------------------- reports from clients

/// How close the body may come to a solid object in a client's report,
/// metres, where the client's own collider keeps it 0.3 m away: only a body
/// well inside an object, or one that went through it, is refused. Sampled
/// every [`SAMPLE_M`] along a move, so even an object with no thickness is
/// caught when crossed (some sample is within half a sample of it).
const REPORT_RADIUS: f32 = 0.1;
/// Segments round the client's collision meshes for curved shapes (the
/// client's `PrimMeshes.CollisionSegments`); a sphere has half as many rings.
const CLIENT_SEGMENTS: f32 = 16.0;

/// The size to check a report against: the object's own, but curved shapes
/// shrunk to fit inside the client's collision mesh for them. Those meshes
/// are flat-sided, with their corners on the curve, so their sides lie inside
/// it: a body the client lets touch a side may be inside the true curve.
fn report_scale(o: &Object) -> Vec3 {
    let s = o.spec.scale.abs();
    let around = (std::f32::consts::PI / CLIENT_SEGMENTS).cos();
    let rings = (std::f32::consts::PI / (CLIENT_SEGMENTS / 2.0)).cos();
    match o.spec.shape {
        Shape::Cylinder | Shape::Cone => Vec3::new(s.x * around, s.y, s.z * around),
        // An evenly scaled sphere has an exact sphere collider on the client.
        Shape::Sphere if s.max_element() - s.min_element() <= 0.001 * s.max_element() => s,
        Shape::Sphere => s * around * rings,
        Shape::Box | Shape::Wedge | Shape::Plane => s,
    }
}

/// Whether the body at `feet` is well inside the object, for a report.
fn deep_in(o: &Object, feet: Vec3) -> bool {
    let scale = report_scale(o);
    BODY.iter().any(|h| distance_scaled(o, feet + Vec3::Y * *h, scale) < REPORT_RADIUS)
}

/// The client's character controller, as spheres along it: heights of
/// their centres above the feet, from its bottom to its top.
const CLIENT_BODY: [f32; 5] = [0.3, 0.7, 1.0, 1.3, 1.5];
/// How near an object may be to the client's controller and still count as
/// touching it: its radius and a little more (its skin, 0.03 m).
const TOUCH_RADIUS: f32 = AVATAR_RADIUS + 0.05;

/// The solid objects the client's controller touches or overlaps with its
/// feet at `feet`. The client does not stop the avatar at an object it
/// already overlaps: it walks through it.
pub(super) fn touching(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    feet: Vec3,
) -> Vec<EntityId> {
    let r = Vec3::splat(TOUCH_RADIUS);
    grid.near(
        feet + Vec3::Y * CLIENT_BODY[0] - r,
        feet + Vec3::Y * CLIENT_BODY[CLIENT_BODY.len() - 1] + r,
    )
    .into_iter()
    .filter(|id| {
        objects.get(id).is_some_and(|o| {
            CLIENT_BODY.iter().any(|h| distance(o, feet + Vec3::Y * *h) < TOUCH_RADIUS)
        })
    })
    .collect()
}

/// Checks a move a client reports, from `from` to `to`: the first solid
/// object the body goes well into or through on the way, if any. Objects in
/// `passable` do not count (see `Presence::passable`), nor those it is
/// already well inside at `from`, so it can get out of them.
pub(super) fn passes_through(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    to: Vec3,
    passable: &[EntityId],
) -> Option<EntityId> {
    let r = Vec3::splat(REPORT_RADIUS);
    let low = from.min(to) + Vec3::Y * BODY[0] - r;
    let high = from.max(to) + Vec3::Y * BODY[BODY.len() - 1] + r;
    let near: Vec<&Object> = grid
        .near(low, high)
        .iter()
        .filter(|id| !passable.contains(id))
        .filter_map(|id| objects.get(id))
        .filter(|o| {
            let (min, max) = bounds(o);
            min.cmple(high).all() && max.cmpge(low).all()
        })
        .filter(|o| !deep_in(o, from))
        .collect();
    if near.is_empty() {
        return None;
    }
    let samples = ((to - from).length() / SAMPLE_M).ceil().max(1.0) as u32;
    (1..=samples).find_map(|i| {
        let p = from.lerp(to, i as f32 / samples as f32);
        near.iter().find(|o| deep_in(o, p)).map(|o| o.id)
    })
}

#[cfg(test)]
mod tests {
    use glam::Quat;

    use super::*;
    use crate::types::{ObjectSpec, UserId};

    fn object(id: EntityId, shape: Shape, position: Vec3, scale: Vec3, rotation: Quat) -> Object {
        let spec =
            ObjectSpec { shape, position, scale, rotation, solid: true, ..Default::default() };
        Object::new(id, UserId::from("owner"), spec)
    }

    fn world(objects: Vec<Object>) -> BTreeMap<EntityId, Object> {
        objects.into_iter().map(|o| (o.id, o)).collect()
    }

    /// [`super::sweep`] with a grid built for `objects`.
    fn sweep(objects: &BTreeMap<EntityId, Object>, from: Vec3, to: Vec3) -> Option<Vec3> {
        super::sweep(objects, &Grid::build(objects), from, to)
    }

    /// A wall 4 m wide, 3 m high and 0.2 m thick across the x axis at `x`.
    fn wall(id: EntityId, x: f32) -> Object {
        object(id, Shape::Box, Vec3::new(x, 1.5, 0.0), Vec3::new(0.2, 3.0, 4.0), Quat::IDENTITY)
    }

    #[test]
    fn closest_points_in_the_unit_shapes() {
        let far = Vec3::new(0.0, 5.0, 0.0);
        assert_eq!(closest_in_unit(Shape::Box, far), Vec3::new(0.0, 0.5, 0.0));
        assert_eq!(closest_in_unit(Shape::Sphere, far), Vec3::new(0.0, 0.5, 0.0));
        assert_eq!(closest_in_unit(Shape::Cylinder, far), Vec3::new(0.0, 0.5, 0.0));
        assert_eq!(closest_in_unit(Shape::Cone, far), Vec3::new(0.0, 0.5, 0.0), "the apex");
        assert_eq!(closest_in_unit(Shape::Plane, far), Vec3::ZERO);
        // Inside: the point itself.
        let inside = Vec3::new(0.1, -0.2, 0.1);
        for shape in [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Cone, Shape::Wedge] {
            let c = closest_in_unit(shape, inside);
            assert!((c - inside).length() < 1e-5, "{shape:?}: {c}");
        }
        // The wedge is empty above its slope at the front, full at the back.
        let front_top = Vec3::new(0.0, 0.4, 0.4);
        assert_ne!(closest_in_unit(Shape::Wedge, front_top), front_top);
        let back_top = Vec3::new(0.0, 0.4, -0.45);
        assert!((closest_in_unit(Shape::Wedge, back_top) - back_top).length() < 1e-5);
        // The cone is narrow near its apex: a point at nearly the base radius, halfway up, is
        // outside, and its closest point lies on the slope (from the rim (0.5, -0.5) to the apex).
        let side = Vec3::new(0.45, 0.0, 0.0);
        let c = closest_in_unit(Shape::Cone, side);
        assert!((c - Vec3::new(0.29, -0.08, 0.0)).length() < 0.01, "{c}");
    }

    #[test]
    fn distances_take_the_scale_and_the_turn() {
        // A box 2 m wide in x, turned 90 degrees about y: now 2 m along z.
        let b = object(
            1,
            Shape::Box,
            Vec3::ZERO,
            Vec3::new(2.0, 1.0, 0.2),
            Quat::from_rotation_y(std::f32::consts::FRAC_PI_2),
        );
        assert!((distance(&b, Vec3::new(0.0, 0.0, 3.0)) - 2.0).abs() < 1e-4);
        assert!((distance(&b, Vec3::new(3.0, 0.0, 0.0)) - 2.9).abs() < 1e-4);
        let s =
            object(2, Shape::Sphere, Vec3::new(5.0, 0.0, 0.0), Vec3::splat(2.0), Quat::IDENTITY);
        assert!((distance(&s, Vec3::new(5.0, 3.0, 0.0)) - 2.0).abs() < 1e-4);
        let (min, max) = bounds(&b);
        assert!((min - Vec3::new(-0.1, -0.5, -1.0)).length() < 1e-4, "{min}");
        assert!((max - Vec3::new(0.1, 0.5, 1.0)).length() < 1e-4, "{max}");
    }

    #[test]
    fn a_wall_stops_a_walk_a_body_width_short() {
        let objects = world(vec![wall(1, 3.0)]);
        let stop = sweep(&objects, Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)).expect("blocked");
        // The wall's near face is at x = 2.9; the body stops within one sample of touching it.
        assert!(stop.x < 2.9 - AVATAR_RADIUS && stop.x > 2.9 - AVATAR_RADIUS - 0.11, "{stop}");
        assert_eq!(stop.z, 0.0);
        assert_eq!(sweep(&objects, Vec3::ZERO, Vec3::new(2.0, 0.0, 0.0)), None, "short of it");
        assert_eq!(sweep(&objects, Vec3::ZERO, Vec3::new(0.0, 0.0, 6.0)), None, "along it");
    }

    #[test]
    fn what_does_not_block_lets_the_avatar_through() {
        let mut ghost = wall(1, 3.0);
        ghost.spec.solid = false;
        let mut water = wall(2, 3.0);
        water.spec.water = true;
        let objects = world(vec![ghost, water]);
        assert_eq!(sweep(&objects, Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)), None);
    }

    #[test]
    fn low_things_are_stepped_over_and_overhangs_cleared() {
        let low = Vec3::new(1.0, STEP_HEIGHT - 0.05, 4.0);
        let kerb = object(1, Shape::Box, Vec3::new(3.0, low.y / 2.0, 0.0), low, Quat::IDENTITY);
        let lintel_y = 1.8 + AVATAR_RADIUS + 0.2;
        let lintel = object(
            2,
            Shape::Box,
            Vec3::new(3.0, lintel_y, 0.0),
            Vec3::new(1.0, 0.2, 4.0),
            Quat::IDENTITY,
        );
        let floor = object(3, Shape::Plane, Vec3::ZERO, Vec3::new(20.0, 1.0, 20.0), Quat::IDENTITY);
        let objects = world(vec![kerb, lintel, floor]);
        assert_eq!(sweep(&objects, Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)), None);
    }

    #[test]
    fn every_shape_blocks() {
        let rotation = Quat::IDENTITY;
        let size = Vec3::new(1.0, 3.0, 4.0);
        for shape in [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Cone, Shape::Wedge] {
            let o = object(1, shape, Vec3::new(3.0, 1.0, 0.0), size, rotation);
            let objects = world(vec![o]);
            assert!(sweep(&objects, Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)).is_some(), "{shape:?}");
        }
        // A plane stood on its edge is a wall with no thickness.
        let upright = Quat::from_rotation_z(std::f32::consts::FRAC_PI_2);
        let plane =
            object(1, Shape::Plane, Vec3::new(3.0, 1.5, 0.0), Vec3::new(3.0, 1.0, 4.0), upright);
        assert!(
            sweep(&world(vec![plane]), Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)).is_some(),
            "upright plane"
        );
    }

    #[test]
    fn an_avatar_inside_an_object_can_walk_out() {
        let block = object(
            1,
            Shape::Box,
            Vec3::new(0.0, 1.0, 0.0),
            Vec3::new(2.0, 2.0, 2.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![block, wall(2, 5.0)]);
        // Out of the block it stood in, and on until the wall.
        let stop = sweep(&objects, Vec3::ZERO, Vec3::new(8.0, 0.0, 0.0)).expect("the wall");
        assert!(stop.x > 4.0 && stop.x < 4.9, "{stop}");
    }

    #[test]
    fn the_grid_finds_objects_across_cells_and_follows_changes() {
        // A wall far from the origin and long enough to span several cells.
        let long = object(
            1,
            Shape::Box,
            Vec3::new(41.0, 1.5, 0.0),
            Vec3::new(0.2, 3.0, 30.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![long]);
        let grid = Grid::build(&objects);
        let walk = |grid: &Grid, objects: &BTreeMap<EntityId, Object>, z: f32| {
            super::sweep(objects, grid, Vec3::new(38.0, 0.0, z), Vec3::new(44.0, 0.0, z))
        };
        assert!(walk(&grid, &objects, -12.0).is_some(), "one end");
        assert!(walk(&grid, &objects, 12.0).is_some(), "the other end");
        assert!(walk(&grid, &objects, 20.0).is_none(), "past its end");

        // Removed from the objects but not from the grid: stale ids are skipped.
        assert!(walk(&grid, &BTreeMap::new(), 0.0).is_none(), "stale ids are skipped");
        // Moved: out of the cells it left, into those it reached.
        let mut grid = grid;
        grid.remove(1, &objects[&1]);
        let moved = object(
            2,
            Shape::Box,
            Vec3::new(41.0, 1.5, 20.0),
            Vec3::new(0.2, 3.0, 4.0),
            Quat::IDENTITY,
        );
        grid.add(2, &moved);
        let objects = world(vec![moved]);
        assert!(walk(&grid, &objects, 0.0).is_none(), "left");
        assert!(walk(&grid, &objects, 20.0).is_some(), "reached");
        assert_eq!(grid.cells(), Grid::build(&objects).cells());
    }

    #[test]
    fn a_gap_wider_than_the_avatar_lets_it_through() {
        // Two walls along x with a 1 m doorway between z = -0.5 and 0.5.
        let left = object(
            1,
            Shape::Box,
            Vec3::new(3.0, 1.5, -2.5),
            Vec3::new(0.2, 3.0, 4.0),
            Quat::IDENTITY,
        );
        let right = object(
            2,
            Shape::Box,
            Vec3::new(3.0, 1.5, 2.5),
            Vec3::new(0.2, 3.0, 4.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![left, right]);
        assert_eq!(sweep(&objects, Vec3::ZERO, Vec3::new(6.0, 0.0, 0.0)), None, "through the door");
        assert!(sweep(&objects, Vec3::new(0.0, 0.0, 2.0), Vec3::new(6.0, 0.0, 2.0)).is_some());
    }

    // ------------------------------------------------- reports from clients

    fn through(objects: &BTreeMap<EntityId, Object>, from: Vec3, to: Vec3) -> Option<EntityId> {
        passes_through(objects, &Grid::build(objects), from, to, &[])
    }

    #[test]
    fn a_report_through_a_wall_is_caught_whatever_its_thickness() {
        let thick = world(vec![wall(1, 3.0)]);
        assert_eq!(through(&thick, Vec3::new(2.0, 0.0, 0.0), Vec3::new(4.0, 0.0, 0.0)), Some(1));
        // A wall with no thickness at all: an upright plane across x = 3.
        let upright = Quat::from_rotation_z(std::f32::consts::FRAC_PI_2);
        let plane =
            object(2, Shape::Plane, Vec3::new(3.0, 1.5, 0.0), Vec3::new(3.0, 1.0, 4.0), upright);
        let objects = world(vec![plane]);
        // (A body already within 0.1 m of it counts as inside it, and may leave: a client cannot get
        // that close honestly, and getting there would have been caught.)
        for (a, b) in [(2.6, 3.4), (2.85, 3.15), (2.0, 4.0)] {
            let r = through(&objects, Vec3::new(a, 0.0, 0.0), Vec3::new(b, 0.0, 0.0));
            assert_eq!(r, Some(2), "from x = {a} to {b}");
        }
    }

    #[test]
    fn an_honest_player_beside_a_wall_or_on_a_step_is_never_caught() {
        let mut objects = world(vec![wall(1, 3.0)]);
        // Up against the wall's face (at x = 2.9), where the client's collider stops it (0.3 m).
        assert_eq!(through(&objects, Vec3::ZERO, Vec3::new(2.6, 0.0, 0.0)), None);
        // Along it, at that distance.
        assert_eq!(through(&objects, Vec3::new(2.6, 0.0, -1.5), Vec3::new(2.6, 0.0, 1.5)), None);
        // Up a 0.4 m step (the client's step height), and under a lintel 2 m up.
        let step = object(
            2,
            Shape::Box,
            Vec3::new(6.0, 0.2, 0.0),
            Vec3::new(1.0, 0.4, 1.0),
            Quat::IDENTITY,
        );
        let lintel = object(
            3,
            Shape::Box,
            Vec3::new(9.0, 2.1, 0.0),
            Vec3::new(1.0, 0.2, 2.0),
            Quat::IDENTITY,
        );
        objects.extend([(2, step.clone()), (3, lintel)]);
        assert_eq!(through(&objects, Vec3::new(5.0, 0.0, 3.0), Vec3::new(6.0, 0.4, 3.0)), None);
        assert_eq!(through(&objects, Vec3::new(5.4, 0.0, 0.0), Vec3::new(6.0, 0.4, 0.0)), None);
        assert_eq!(through(&objects, Vec3::new(8.0, 0.0, 0.0), Vec3::new(10.0, 0.0, 0.0)), None);
    }

    #[test]
    fn a_player_already_inside_an_object_may_leave_it() {
        // Something built round the player, or a door that closed on it.
        let block = object(
            1,
            Shape::Box,
            Vec3::new(0.0, 1.0, 0.0),
            Vec3::new(2.0, 2.0, 2.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![block]);
        assert_eq!(through(&objects, Vec3::ZERO, Vec3::new(2.0, 0.0, 0.0)), None);
        // But not walk into one from outside.
        assert_eq!(through(&objects, Vec3::new(2.0, 0.0, 0.0), Vec3::ZERO), Some(1));
    }

    #[test]
    fn the_flat_sides_of_the_clients_curved_colliders_are_allowed_for() {
        // A cylinder 40 m across: the client's 16-sided collider is up to 0.38 m inside the true
        // circle. A player touching the middle of one of its sides (0.3 m from it) stands inside the
        // true circle, and must not be caught.
        let tower = object(
            1,
            Shape::Cylinder,
            Vec3::new(0.0, 5.0, 0.0),
            Vec3::new(40.0, 10.0, 40.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![tower]);
        let side = std::f32::consts::PI / 16.0; // the middle of the first side
        let at = |r: f32| Vec3::new(r * side.cos(), 0.0, r * side.sin());
        let face = 20.0 * side.cos(); // 19.62 m from the axis
        assert!(face + 0.3 < 20.0, "inside the true circle");
        assert_eq!(through(&objects, at(25.0), at(face + 0.3)), None);
        // Well inside the client's collider is caught.
        assert_eq!(through(&objects, at(25.0), at(face - 0.5)), Some(1));
        // A sphere stretched to 40 by 20 by 40 m, as the client's 16 by 8 faced collider.
        let egg = object(
            2,
            Shape::Sphere,
            Vec3::new(100.0, 0.0, 0.0),
            Vec3::new(40.0, 20.0, 40.0),
            Quat::IDENTITY,
        );
        let objects = world(vec![egg]);
        let near = Vec3::new(100.0 + 20.0 * 0.906 + 0.3 - 0.05, -0.7, 0.0);
        assert_eq!(through(&objects, near + Vec3::X * 5.0, near), None);
    }
}
