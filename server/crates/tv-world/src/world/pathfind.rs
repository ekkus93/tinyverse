//! Planning a walk (SPEC 5.2): the way a walking or running `MoveTo` goes
//! round solid objects, steps up onto floors and comes down from them.
//!
//! A straight walk is used when it is clear. Otherwise A* searches a grid of
//! 0.25 m cells around the start and the target, following the floor from
//! cell to cell (up at most a step, down any height) and keeping the body
//! clear of solid objects, by the same rules as the moves themselves
//! (`collision`). The cells found are then joined into as few straight legs
//! as walk clear. A target that cannot be reached gives a way to the
//! reachable point nearest to it.

use std::cmp::Ordering;
use std::collections::{BTreeMap, BinaryHeap, HashMap, HashSet};

use glam::{Vec2, Vec3};

use super::collision::{self, Grid};
use super::ground::Ground;
use crate::types::{EntityId, Object};

/// Side of a search cell, metres: under the avatar's radius, so a gap the
/// avatar fits through always has a free cell in it.
const CELL_M: f32 = 0.25;
/// How far beyond the start and the target the search may go, metres.
const MARGIN_M: f32 = 20.0;
/// The most cells one search looks at before it settles for the nearest
/// point it has reached.
const MAX_EXPANDED: usize = 20_000;
/// Distance between checks along a straight leg, metres.
const LINE_STEP_M: f32 = 0.1;
/// How much more the search trusts the distance left than the way walked so
/// far. Above 1 it heads for the target instead of searching every equally
/// short way (in a maze of corridors there are very many); the way found may
/// be a little longer than the shortest.
const GREED: f32 = 2.0;

/// Where walking can go: the world's bounds and its ground.
pub(super) struct Area<'a> {
    pub(super) min: Vec3,
    pub(super) max: Vec3,
    pub(super) ground: Ground<'a>,
}

fn xz(v: Vec3) -> Vec2 {
    Vec2::new(v.x, v.z)
}

/// Walks a straight line from `from` to `to` (x and z) as the world's ticks
/// would: stepping up onto floors within a step, coming down onto lower ones,
/// and stopping at solid objects other than those in `exempt` and at terrain
/// too steep to walk up. Returns where the feet end up, or `None` if the way
/// is blocked.
pub(super) fn walk_line(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    to: Vec2,
    exempt: &[EntityId],
    ground: Ground<'_>,
) -> Option<Vec3> {
    let length = (to - xz(from)).length();
    let steps = (length / LINE_STEP_M).ceil().max(1.0) as u32;
    let mut feet = from;
    for i in 1..=steps {
        let p = xz(from).lerp(to, i as f32 / steps as f32);
        let y = collision::floor_at(objects, grid, p.x, p.y, feet.y, ground);
        let next = Vec3::new(p.x, y, p.y);
        if ground.too_steep(feet, p, y) || !collision::fits(objects, grid, next, feet, exempt) {
            return None;
        }
        feet = next;
    }
    Some(feet)
}

/// A search cell, as whole cells from the start.
type Cell = (i32, i32);

#[derive(PartialEq)]
struct Open<C> {
    /// Estimated length of the whole way through this cell.
    f: f32,
    cell: C,
}

impl<C: PartialEq> Eq for Open<C> {}

impl<C: Ord> Ord for Open<C> {
    // A min-heap on `f`; ties go to the lower cell, so the search does not depend on the heap's order.
    fn cmp(&self, other: &Self) -> Ordering {
        other.f.total_cmp(&self.f).then_with(|| other.cell.cmp(&self.cell))
    }
}

impl<C: Ord> PartialOrd for Open<C> {
    fn partial_cmp(&self, other: &Self) -> Option<Ordering> {
        Some(self.cmp(other))
    }
}

/// Plans a walk from the feet at `from` to `target` (x and z). Returns the
/// legs' end points, in order: the last is the target with the floor height
/// there, or the reachable point nearest to it. Empty if the avatar can go
/// nowhere nearer.
pub(super) fn plan(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    target: Vec2,
    area: &Area,
) -> Vec<Vec3> {
    // Objects the avatar already overlaps do not hold it, as in `collision::sweep`.
    let exempt = collision::overlapping(objects, grid, from);
    if let Some(end) = walk_line(objects, grid, from, target, &exempt, area.ground) {
        return vec![end];
    }

    let origin = xz(from);
    let at = |c: Cell| origin + Vec2::new(c.0 as f32, c.1 as f32) * CELL_M;
    let low = origin.min(target) - Vec2::splat(MARGIN_M);
    let high = origin.max(target) + Vec2::splat(MARGIN_M);
    let low = low.max(Vec2::new(area.min.x, area.min.z));
    let high = high.min(Vec2::new(area.max.x, area.max.z));
    let inside = |p: Vec2| p.cmpge(low).all() && p.cmple(high).all();
    let estimate = |c: Cell| (at(c) - target).length();
    let rank = |c: Cell| estimate(c) * GREED;

    let mut height: HashMap<Cell, f32> = HashMap::from([((0, 0), from.y)]);
    let mut cost: HashMap<Cell, f32> = HashMap::from([((0, 0), 0.0)]);
    let mut came: HashMap<Cell, Cell> = HashMap::new();
    let mut closed: HashSet<Cell> = HashSet::new();
    let mut open = BinaryHeap::from([Open { f: rank((0, 0)), cell: (0, 0) }]);
    let (mut best, mut best_left) = ((0, 0), estimate((0, 0)));
    let mut reached = false;

    while let Some(Open { cell, .. }) = open.pop() {
        if !closed.insert(cell) {
            continue;
        }
        let left = estimate(cell);
        if left < best_left {
            (best, best_left) = (cell, left);
        }
        if left <= CELL_M * 0.75 {
            (best, reached) = (cell, true);
            break;
        }
        if closed.len() >= MAX_EXPANDED {
            break;
        }
        let (h, g) = (height[&cell], cost[&cell]);
        for (dx, dz) in [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)] {
            let next = (cell.0 + dx, cell.1 + dz);
            let p = at(next);
            if closed.contains(&next) || !inside(p) {
                continue;
            }
            let y = collision::floor_at(objects, grid, p.x, p.y, h, area.ground);
            let here = Vec3::new(at(cell).x, h, at(cell).y);
            if area.ground.too_steep(here, p, y)
                || !collision::fits(objects, grid, Vec3::new(p.x, y, p.y), here, &exempt)
            {
                continue;
            }
            let diagonal = dx != 0 && dz != 0;
            if diagonal {
                // The middle of a diagonal step must be clear too, so it does not clip a corner.
                let m = (at(cell) + p) * 0.5;
                let my = collision::floor_at(objects, grid, m.x, m.y, h, area.ground);
                if !collision::fits(objects, grid, Vec3::new(m.x, my, m.y), here, &exempt) {
                    continue;
                }
            }
            let step = if diagonal { CELL_M * std::f32::consts::SQRT_2 } else { CELL_M };
            let g_next = g + step;
            if cost.get(&next).is_none_or(|&old| g_next < old) {
                cost.insert(next, g_next);
                height.insert(next, y);
                came.insert(next, cell);
                open.push(Open { f: g_next + rank(next), cell: next });
            }
        }
    }

    if best == (0, 0) {
        return Vec::new();
    }
    // The cells from the start to the best one, without the start.
    let mut cells = vec![best];
    while let Some(&prev) = came.get(cells.last().expect("not empty")) {
        if prev == (0, 0) {
            break;
        }
        cells.push(prev);
    }
    cells.reverse();
    // Only where the grid path turns (or changes height) can a leg need to end.
    let cells: Vec<Cell> = cells
        .iter()
        .enumerate()
        .filter(|&(i, &c)| {
            let (Some(&a), Some(&b)) =
                (i.checked_sub(1).and_then(|j| cells.get(j)), cells.get(i + 1))
            else {
                return true;
            };
            let turns = (c.0 - a.0, c.1 - a.1) != (b.0 - c.0, b.1 - c.1);
            turns || height[&a] != height[&c] || height[&b] != height[&c]
        })
        .map(|(_, &c)| c)
        .collect();
    let mut points: Vec<Vec3> = cells
        .iter()
        .map(|&c| {
            let p = at(c);
            Vec3::new(p.x, height[&c], p.y)
        })
        .collect();
    if reached
        && let Some(end) = walk_line(
            objects,
            grid,
            *points.last().expect("not empty"),
            target,
            &exempt,
            area.ground,
        )
    {
        points.push(end);
    }
    smooth(from, &points, |a, p| walk_line(objects, grid, a, xz(p), &exempt, area.ground))
}

/// Joins the points of a grid path into as few straight legs as `line`
/// finds clear (it returns where a leg from its first point towards its
/// second ends, or `None` if blocked): from each leg's start, the next leg
/// goes to the furthest point it can reach in a straight line.
fn smooth(from: Vec3, points: &[Vec3], line: impl Fn(Vec3, Vec3) -> Option<Vec3>) -> Vec<Vec3> {
    let mut legs = Vec::new();
    let mut start = from;
    let mut i = 0;
    while i < points.len() {
        // The furthest point after `i` that a straight leg reaches; at least point `i` itself.
        let mut end = points[i];
        let mut next = i + 1;
        for (k, p) in points.iter().enumerate().skip(i) {
            match line(start, *p) {
                Some(reached) => (end, next) = (reached, k + 1),
                None if k > i => break,
                None => {}
            }
        }
        legs.push(end);
        start = end;
        i = next;
    }
    legs
}

/// Flies a straight line from `from` to `to`. Returns `to`, or `None` if
/// the body would touch a solid object other than those in `exempt` on the
/// way, or the feet would go into the ground. Stricter than a walk's check: a
/// flight stands on nothing, so nothing is let through for being underfoot.
pub(super) fn fly_line(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    to: Vec3,
    exempt: &[EntityId],
    ground: Ground<'_>,
) -> Option<Vec3> {
    let steps = ((to - from).length() / LINE_STEP_M).ceil().max(1.0) as u32;
    (1..=steps)
        .all(|i| {
            let p = from.lerp(to, i as f32 / steps as f32);
            above_ground(ground, p) && collision::clear(objects, grid, p, exempt)
        })
        .then_some(to)
}

/// How far the feet may dip into the ground on a flight's way, metres: a leg
/// that lands on a slope runs along the surface at its end.
const GROUND_SLACK_M: f32 = 0.02;

/// Whether feet at `p` are not under the ground.
fn above_ground(ground: Ground<'_>, p: Vec3) -> bool {
    p.y >= ground.at(p.x, p.z) - GROUND_SLACK_M
}

/// A flight's search cell, as whole cells from the start.
type Cell3 = (i32, i32, i32);

/// The most cells one flight search looks at. Fewer than a walk's: in three
/// dimensions each cell has more neighbours, and a flight usually goes over
/// what is in its way before it needs a search at all.
const MAX_EXPANDED_FLIGHT: usize = 6_000;

/// Height above the tallest thing in the way at which a flight crosses over
/// it, metres above the feet's clearance.
const OVER_CLEARANCE_M: f32 = 0.5;

/// Plans a flight from the feet at `from` to `target`. Returns the legs' end
/// points, in order: the last is the target, or the reachable point nearest
/// to it. Empty if the avatar can go nowhere nearer. Straight if the way is
/// clear; else up over what is in the way, across and down, if that is clear
/// and within the world's height; else a search of the space round it.
pub(super) fn plan_flight(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    from: Vec3,
    target: Vec3,
    area: &Area,
) -> Vec<Vec3> {
    let exempt = collision::overlapping(objects, grid, from);
    let ground = area.ground;
    let line = |a: Vec3, b: Vec3| fly_line(objects, grid, a, b, &exempt, ground);
    if line(from, target).is_some() {
        return vec![target];
    }

    // Over the top: high enough that the body clears everything near the straight line.
    let r = Vec3::new(collision::AVATAR_RADIUS, 0.0, collision::AVATAR_RADIUS);
    let (low, high) = (from.min(target) - r, from.max(target) + r);
    // The ground counts too: hills under the way.
    let hills = ground.highest_along(xz(from), xz(target), collision::AVATAR_RADIUS);
    let top = collision::tops_between(objects, grid, low, high).map_or(hills, |t| t.max(hills));
    let cruise = (top + OVER_CLEARANCE_M).max(from.y).max(target.y);
    if cruise + collision::AVATAR_HEIGHT <= area.max.y {
        let up = Vec3::new(from.x, cruise, from.z);
        let across = Vec3::new(target.x, cruise, target.z);
        let legs: Vec<Vec3> =
            [up, across, target].into_iter().filter(|p| p.distance(from) > 1e-4).collect();
        let mut at = from;
        if legs.iter().all(|&p| {
            let ok = line(at, p).is_some();
            at = p;
            ok
        }) {
            let mut legs = legs;
            legs.dedup_by(|a, b| a.distance(*b) < 1e-4);
            return legs;
        }
    }

    // A search in three dimensions.
    let at = |c: Cell3| from + Vec3::new(c.0 as f32, c.1 as f32, c.2 as f32) * CELL_M;
    let low = (from.min(target) - Vec3::splat(MARGIN_M)).max(area.min);
    let high = (from.max(target) + Vec3::splat(MARGIN_M))
        .min(area.max - Vec3::Y * collision::AVATAR_HEIGHT);
    let low = Vec3::new(low.x, low.y.max(ground.lowest()), low.z);
    let inside = |p: Vec3| p.cmpge(low).all() && p.cmple(high).all();
    let estimate = |c: Cell3| (at(c) - target).length();
    let rank = |c: Cell3| estimate(c) * GREED;

    let start = (0, 0, 0);
    // Whether the body fits in a cell (or, at doubled coordinates, half way between two), remembered:
    // a flight's check depends on the place alone, and each cell is reached from up to ten others.
    let mut fits_here: HashMap<Cell3, bool> = HashMap::new();
    let mut fits_at = |doubled: Cell3| {
        *fits_here.entry(doubled).or_insert_with(|| {
            let p = from
                + Vec3::new(doubled.0 as f32, doubled.1 as f32, doubled.2 as f32) * (CELL_M / 2.0);
            above_ground(ground, p) && collision::clear(objects, grid, p, &exempt)
        })
    };
    let mut cost: HashMap<Cell3, f32> = HashMap::from([(start, 0.0)]);
    let mut came: HashMap<Cell3, Cell3> = HashMap::new();
    let mut closed: HashSet<Cell3> = HashSet::new();
    let mut open = BinaryHeap::from([Open { f: rank(start), cell: start }]);
    let (mut best, mut best_left) = (start, estimate(start));
    let mut reached = false;
    // Across in the eight horizontal directions, and straight up or down.
    let moves: Vec<Cell3> = (-1..=1)
        .flat_map(|x| (-1..=1).map(move |z| (x, 0, z)))
        .filter(|&(x, _, z)| x != 0 || z != 0)
        .chain([(0, 1, 0), (0, -1, 0)])
        .collect();

    while let Some(Open { cell, .. }) = open.pop() {
        if !closed.insert(cell) {
            continue;
        }
        let left = estimate(cell);
        if left < best_left {
            (best, best_left) = (cell, left);
        }
        if left <= CELL_M * 0.75 {
            (best, reached) = (cell, true);
            break;
        }
        if closed.len() >= MAX_EXPANDED_FLIGHT {
            break;
        }
        let g = cost[&cell];
        for &(dx, dy, dz) in &moves {
            let next = (cell.0 + dx, cell.1 + dy, cell.2 + dz);
            if closed.contains(&next) || !inside(at(next)) {
                continue;
            }
            if !fits_at((next.0 * 2, next.1 * 2, next.2 * 2)) {
                continue;
            }
            let diagonal = dx != 0 && dz != 0;
            if diagonal && !fits_at((cell.0 * 2 + dx, cell.1 * 2 + dy, cell.2 * 2 + dz)) {
                continue;
            }
            let step = if diagonal { CELL_M * std::f32::consts::SQRT_2 } else { CELL_M };
            let g_next = g + step;
            if cost.get(&next).is_none_or(|&old| g_next < old) {
                cost.insert(next, g_next);
                came.insert(next, cell);
                open.push(Open { f: g_next + rank(next), cell: next });
            }
        }
    }

    if best == start {
        return Vec::new();
    }
    let mut cells = vec![best];
    while let Some(&prev) = came.get(cells.last().expect("not empty")) {
        if prev == start {
            break;
        }
        cells.push(prev);
    }
    cells.reverse();
    // Only where the grid path turns can a leg need to end.
    let mut points: Vec<Vec3> = cells
        .iter()
        .enumerate()
        .filter(|&(i, &c)| {
            let (Some(&a), Some(&b)) =
                (i.checked_sub(1).and_then(|j| cells.get(j)), cells.get(i + 1))
            else {
                return true;
            };
            (c.0 - a.0, c.1 - a.1, c.2 - a.2) != (b.0 - c.0, b.1 - c.1, b.2 - c.2)
        })
        .map(|(_, &c)| at(c))
        .collect();
    if reached && let Some(end) = line(*points.last().expect("not empty"), target) {
        points.push(end);
    }
    smooth(from, &points, line)
}

#[cfg(test)]
mod tests {
    use glam::Quat;

    use super::*;
    use crate::types::{ObjectSpec, Shape, UserId};

    fn object(id: EntityId, position: Vec3, scale: Vec3) -> (EntityId, Object) {
        let spec = ObjectSpec { position, scale, solid: true, ..Default::default() };
        (id, Object::new(id, UserId::from("owner"), spec))
    }

    fn setup(objects: Vec<(EntityId, Object)>) -> (BTreeMap<EntityId, Object>, Grid) {
        let objects: BTreeMap<_, _> = objects.into_iter().collect();
        let mut grid = Grid::default();
        grid.refresh(&objects, 1);
        (objects, grid)
    }

    fn area() -> Area<'static> {
        Area { min: Vec3::splat(-100.0), max: Vec3::splat(100.0), ground: Ground::flat() }
    }

    /// Whether every leg of `legs`, from `from`, walks clear.
    fn walkable(
        objects: &BTreeMap<EntityId, Object>,
        grid: &Grid,
        from: Vec3,
        legs: &[Vec3],
    ) -> bool {
        let mut at = from;
        legs.iter().all(|leg| {
            let end = walk_line(objects, grid, at, xz(*leg), &[], Ground::flat());
            at = *leg;
            end.is_some()
        })
    }

    #[test]
    fn a_clear_way_is_one_straight_leg() {
        let (objects, grid) = setup(vec![]);
        let legs = plan(&objects, &grid, Vec3::ZERO, Vec2::new(5.0, 3.0), &area());
        assert_eq!(legs, vec![Vec3::new(5.0, 0.0, 3.0)]);
    }

    #[test]
    fn a_wall_is_walked_round() {
        // A wall 6 m wide across the x axis at x = 3, from z = -3 to 3.
        let wall = object(1, Vec3::new(3.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 6.0));
        let (objects, grid) = setup(vec![wall]);
        let legs = plan(&objects, &grid, Vec3::ZERO, Vec2::new(6.0, 0.0), &area());
        assert!(legs.len() >= 2 && legs.len() <= 4, "{legs:?}");
        assert_eq!(xz(*legs.last().unwrap()), Vec2::new(6.0, 0.0), "arrives");
        assert!(legs.iter().any(|p| p.z.abs() > 3.0), "round an end of the wall: {legs:?}");
        assert!(walkable(&objects, &grid, Vec3::ZERO, &legs));
    }

    #[test]
    fn a_doorway_is_found() {
        // A wall across x = 3 from z = -10 to 10, with a 1.2 m doorway at z = 4.
        let lower = object(1, Vec3::new(3.0, 1.5, -3.2), Vec3::new(0.2, 3.0, 13.6));
        let upper = object(2, Vec3::new(3.0, 1.5, 7.3), Vec3::new(0.2, 3.0, 5.4));
        let (objects, grid) = setup(vec![lower, upper]);
        let legs = plan(&objects, &grid, Vec3::ZERO, Vec2::new(6.0, 0.0), &area());
        assert_eq!(xz(*legs.last().unwrap()), Vec2::new(6.0, 0.0));
        assert!(walkable(&objects, &grid, Vec3::ZERO, &legs));
        // It goes through the doorway, not round the ends 10 m away.
        assert!(legs.iter().all(|p| p.z.abs() < 6.0), "{legs:?}");
    }

    #[test]
    fn a_closed_room_gives_the_nearest_reachable_point() {
        // The target is inside a closed room, 4 m in x by 6 m in z, centred at x = 8: the nearest
        // point outside is in front of its near wall.
        let walls = vec![
            object(1, Vec3::new(6.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 6.2)),
            object(2, Vec3::new(10.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 6.2)),
            object(3, Vec3::new(8.0, 1.5, -3.0), Vec3::new(4.2, 3.0, 0.2)),
            object(4, Vec3::new(8.0, 1.5, 3.0), Vec3::new(4.2, 3.0, 0.2)),
        ];
        let (objects, grid) = setup(walls);
        let legs = plan(&objects, &grid, Vec3::ZERO, Vec2::new(8.0, 0.0), &area());
        let end = *legs.last().expect("somewhere nearer");
        assert!(end.x > 5.0 && end.x < 5.9, "next to the near wall: {end}");
        assert!(walkable(&objects, &grid, Vec3::ZERO, &legs));
    }

    #[test]
    fn nowhere_nearer_is_an_empty_plan() {
        // Boxed in: four walls 0.35 m from the avatar's middle, so it fits but cannot move a cell.
        let walls = vec![
            object(1, Vec3::new(-0.45, 1.5, 0.0), Vec3::new(0.2, 3.0, 1.1)),
            object(2, Vec3::new(0.45, 1.5, 0.0), Vec3::new(0.2, 3.0, 1.1)),
            object(3, Vec3::new(0.0, 1.5, -0.45), Vec3::new(1.1, 3.0, 0.2)),
            object(4, Vec3::new(0.0, 1.5, 0.45), Vec3::new(1.1, 3.0, 0.2)),
        ];
        let (objects, grid) = setup(walls);
        assert!(plan(&objects, &grid, Vec3::ZERO, Vec2::new(8.0, 0.0), &area()).is_empty());
    }

    #[test]
    fn steps_lead_up_onto_a_stage_that_is_too_high_to_step_onto() {
        // A stage 1 m high, x from 4 to 8 and z from -2 to 2, and three steps of 0.25 m leading up to
        // its side at z = 2, each 0.6 m deep.
        let mut things = vec![object(1, Vec3::new(6.0, 0.5, 0.0), Vec3::new(4.0, 1.0, 4.0))];
        for (i, (h, z)) in [(0.75f32, 2.3f32), (0.5, 2.9), (0.25, 3.5)].into_iter().enumerate() {
            things.push(object(10 + i as u64, Vec3::new(6.0, h / 2.0, z), Vec3::new(1.2, h, 0.6)));
        }
        let (objects, grid) = setup(things);
        // Straight at it, the stage's edge is a wall; the way up is round by the steps.
        let target = Vec2::new(6.0, 0.0);
        let legs = plan(&objects, &grid, Vec3::ZERO, target, &area());
        let end = *legs.last().unwrap();
        assert_eq!(xz(end), target, "{legs:?}");
        assert!((end.y - 1.0).abs() < 1e-3, "on the stage: {end}");
        assert!(legs.iter().any(|p| p.z > 3.0), "by the steps: {legs:?}");
    }

    #[test]
    fn a_walk_line_follows_floors_up_and_down() {
        // A low platform (0.3 m) is stepped onto and off again.
        let low = object(1, Vec3::new(3.0, 0.15, 0.0), Vec3::new(2.0, 0.3, 2.0));
        let (objects, grid) = setup(vec![low]);
        let on = walk_line(&objects, &grid, Vec3::ZERO, Vec2::new(3.0, 0.0), &[], Ground::flat())
            .unwrap();
        assert!((on.y - 0.3).abs() < 1e-4, "{on}");
        let off = walk_line(&objects, &grid, on, Vec2::new(6.0, 0.0), &[], Ground::flat()).unwrap();
        assert_eq!(off.y, 0.0);
        // A ramp: a wedge 4 m long rising 1 m (its high back at -z), walked up from its low front.
        let ramp = ObjectSpec {
            shape: Shape::Wedge,
            position: Vec3::new(0.0, 0.5, 10.0),
            scale: Vec3::new(2.0, 1.0, 4.0),
            rotation: Quat::IDENTITY,
            solid: true,
            ..Default::default()
        };
        let (objects, grid) = setup(vec![(1, Object::new(1, UserId::from("o"), ramp))]);
        let top = walk_line(
            &objects,
            &grid,
            Vec3::new(0.0, 0.0, 12.5),
            Vec2::new(0.0, 8.1),
            &[],
            Ground::flat(),
        )
        .expect("up the ramp");
        assert!(top.y > 0.9, "near the top: {top}");
    }

    // ------------------------------------------------------------ flights

    fn flight_clear(
        objects: &BTreeMap<EntityId, Object>,
        grid: &Grid,
        from: Vec3,
        legs: &[Vec3],
    ) -> bool {
        let mut at = from;
        legs.iter().all(|&p| {
            let ok = fly_line(objects, grid, at, p, &[], Ground::flat()).is_some();
            at = p;
            ok
        })
    }

    #[test]
    fn a_clear_flight_is_one_straight_leg() {
        let (objects, grid) = setup(vec![]);
        let target = Vec3::new(5.0, 8.0, 3.0);
        assert_eq!(plan_flight(&objects, &grid, Vec3::ZERO, target, &area()), vec![target]);
    }

    #[test]
    fn a_flight_goes_up_over_a_wall_and_down() {
        // A wall 3 m high and 20 m wide across x = 3.
        let wall = object(1, Vec3::new(3.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 20.0));
        let (objects, grid) = setup(vec![wall]);
        let (from, target) = (Vec3::new(0.0, 1.0, 0.0), Vec3::new(6.0, 1.0, 0.0));
        let legs = plan_flight(&objects, &grid, from, target, &area());
        assert_eq!(legs.len(), 3, "up, across, down: {legs:?}");
        assert!(legs[0].y > 3.0, "above the wall: {legs:?}");
        assert_eq!(*legs.last().unwrap(), target);
        assert!(flight_clear(&objects, &grid, from, &legs));
    }

    #[test]
    fn a_wall_too_tall_to_fly_over_is_flown_round() {
        // The world is 20 m high; the wall 30 m, and 6 m wide.
        let wall = object(1, Vec3::new(3.0, 15.0, 0.0), Vec3::new(0.2, 30.0, 6.0));
        let (objects, grid) = setup(vec![wall]);
        let low = Area { max: Vec3::new(100.0, 20.0, 100.0), ..area() };
        let (from, target) = (Vec3::new(0.0, 1.0, 0.0), Vec3::new(6.0, 1.0, 0.0));
        let legs = plan_flight(&objects, &grid, from, target, &low);
        assert_eq!(*legs.last().unwrap(), target, "{legs:?}");
        assert!(legs.iter().any(|p| p.z.abs() > 3.0), "round an end: {legs:?}");
        assert!(flight_clear(&objects, &grid, from, &legs));
    }

    #[test]
    fn a_flight_into_a_closed_room_goes_as_near_as_it_can() {
        // A closed box room, 4 m in x by 6 m in z and 3 m high, with a roof; the target inside it.
        let walls = vec![
            object(1, Vec3::new(6.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 6.2)),
            object(2, Vec3::new(10.0, 1.5, 0.0), Vec3::new(0.2, 3.0, 6.2)),
            object(3, Vec3::new(8.0, 1.5, -3.0), Vec3::new(4.2, 3.0, 0.2)),
            object(4, Vec3::new(8.0, 1.5, 3.0), Vec3::new(4.2, 3.0, 0.2)),
            object(5, Vec3::new(8.0, 3.1, 0.0), Vec3::new(4.2, 0.2, 6.2)),
        ];
        let (objects, grid) = setup(walls);
        let (from, target) = (Vec3::new(0.0, 1.0, 0.0), Vec3::new(8.0, 1.0, 0.0));
        let started = std::time::Instant::now();
        let legs = plan_flight(&objects, &grid, from, target, &area());
        let took = started.elapsed();
        let end = *legs.last().expect("somewhere nearer");
        assert!(end.distance(target) < 3.5, "near the room: {end}");
        assert!(flight_clear(&objects, &grid, from, &legs));
        // The search gives up after a bounded number of cells; generous for an unoptimised build.
        assert!(took < std::time::Duration::from_secs(5), "took {took:?}");
        println!("closed-room flight plan took {took:?}");
    }
}
