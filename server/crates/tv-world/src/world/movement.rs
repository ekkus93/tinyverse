//! Client-reported avatar state, server-driven `MoveTo`, and the per-tick
//! batch of changed transforms.

use std::collections::{BTreeMap, VecDeque};

use glam::{Vec2, Vec3};

use super::allowance::Allowance;
use super::collision::{self, Grid};
use super::draft::Draft;
use super::ground::Ground;
use super::pathfind;
use super::validate::{self, MAX_TAG_CHARS};
use super::{MoveTarget, World, ack};
use crate::error::WorldError;
use crate::event::{Audience, AvatarStateUpdate, Event, EventKind};
use crate::types::{AvatarTransform, EntityId, Limits, MoveMode, Object};

/// Closer than this to a `MoveTo` target counts as arrived.
const ARRIVE_EPSILON_M: f32 = 1e-4;
/// How fast a walking or running `MoveTo` brings the avatar to ground level,
/// up or down, in metres per second.
const GROUND_SETTLE_SPEED: f32 = 10.0;
/// Higher than this above ground, a walking or running `MoveTo` shows "fall".
const FALL_ANIMATION_HEIGHT_M: f32 = 0.5;

/// One tick of a flying `MoveTo` along its planned `legs`: in straight 3D
/// lines at `speed`, on through as many legs as the tick's time allows. The
/// flight arrives at the last leg's end. `None` if there are no legs.
fn fly_legs(legs: &mut VecDeque<Vec3>, here: Vec3, speed: f32, dt: f32) -> Option<Step> {
    legs.front()?;
    let mut budget = speed * dt;
    let mut pos = here;
    let mut corners = Vec::new();
    let mut toward = Vec3::ZERO;
    while let Some(&leg) = legs.front() {
        let d = leg - pos;
        let len = d.length();
        if len >= ARRIVE_EPSILON_M {
            toward = d;
        }
        if len > budget {
            pos += d / len * budget;
            break;
        }
        budget -= len;
        pos = leg;
        legs.pop_front();
        if !legs.is_empty() {
            corners.push(pos);
        }
    }
    let velocity = legs.front().map_or(Vec3::ZERO, |leg| (*leg - pos).normalize_or_zero() * speed);
    if let Some(leg) = legs.front()
        && (*leg - pos).length() >= ARRIVE_EPSILON_M
    {
        toward = *leg - pos;
    }
    Some(Step {
        position: pos,
        velocity,
        toward,
        arrived: legs.is_empty(),
        falling: false,
        corners,
    })
}

/// One tick of a `MoveTo`: where it takes the avatar and how.
struct Step {
    position: Vec3,
    velocity: Vec3,
    /// The horizontal direction the avatar faces while it moves.
    toward: Vec3,
    /// The move ends with this tick.
    arrived: bool,
    /// More than [`FALL_ANIMATION_HEIGHT_M`] above the floor, coming down.
    falling: bool,
    /// The ends of legs passed during the tick, in order: the way to
    /// `position` turns at each.
    corners: Vec<Vec3>,
}

/// Longest horizontal move between two looks at the floor, metres, so that
/// a long tick (or a run) does not pass over a step without stepping onto it.
const WALK_SUBSTEP_M: f32 = 0.1;

/// One tick of a walking or running `MoveTo` along its planned `legs`:
/// horizontally towards the next leg's end at `speed`, standing on the floor
/// under the feet (stepping up at once; coming down, or rising to the ground
/// from below it, at [`GROUND_SETTLE_SPEED`]). The floor is looked at every
/// [`WALK_SUBSTEP_M`] or less. A leg is done when its end is reached; the
/// walk arrives when the last one is, on the floor. `None` if there are no
/// legs. Positions are worked out from where each stretch began, not added up
/// substep by substep, so a tick ends exactly where one long step would.
fn walk_step(
    objects: &BTreeMap<EntityId, Object>,
    grid: &Grid,
    here: Vec3,
    legs: &mut VecDeque<Vec3>,
    speed: f32,
    dt: f32,
    ground: Ground<'_>,
) -> Option<Step> {
    legs.front()?;
    let n = (speed * dt / WALK_SUBSTEP_M).ceil().max(1.0) as u32;
    let time = |k: u32| if k == n { dt } else { dt * k as f32 / n as f32 };
    let mut pos = here;
    // Where and when the current straight stretch, and the current climb or descent, began.
    let mut stretch = (Vec2::new(here.x, here.z), 0.0f32);
    let mut settle_from = (here.y, 0.0f32);
    let mut toward = Vec2::ZERO;
    let mut velocity = Vec3::ZERO;
    let mut falling = false;
    let mut corners = Vec::new();
    for k in 1..=n {
        let Some(&leg) = legs.front() else {
            break;
        };
        let t = time(k);
        let end = Vec2::new(leg.x, leg.z);
        let flat = end - stretch.0;
        let left = flat.length();
        let travelled = speed * (t - stretch.1);
        let reached = travelled >= left || left < ARRIVE_EPSILON_M;
        let xz = if reached { end } else { stretch.0 + flat / left * travelled };
        if left >= ARRIVE_EPSILON_M {
            toward = flat;
        }

        let floor = collision::floor_at(objects, grid, xz.x, xz.y, pos.y, ground);
        let since = t - settle_from.1;
        let (y, vy) = if floor >= pos.y && floor - pos.y <= collision::STEP_HEIGHT {
            (floor, 0.0)
        } else if floor > pos.y {
            let y = (settle_from.0 + GROUND_SETTLE_SPEED * since).min(floor);
            (y, if y < floor { GROUND_SETTLE_SPEED } else { 0.0 })
        } else {
            let y = (settle_from.0 - GROUND_SETTLE_SPEED * since).max(floor);
            (y, if y > floor { -GROUND_SETTLE_SPEED } else { 0.0 })
        };
        let on_floor = y == floor;
        if on_floor {
            settle_from = (y, t);
        }

        let done = reached && (legs.len() > 1 || on_floor);
        if done {
            legs.pop_front();
            stretch = (xz, t);
            if !legs.is_empty() && k < n {
                corners.push(Vec3::new(xz.x, y, xz.y));
            }
        }
        // Moving towards this leg's end; past a corner, towards the next one. Standing on a reached
        // end while still coming down, it moves only down.
        let horizontal = match legs.front() {
            Some(next) if done => {
                toward = Vec2::new(next.x - xz.x, next.z - xz.y);
                toward.normalize_or_zero() * speed
            }
            Some(_) if !reached => flat.normalize_or_zero() * speed,
            _ => Vec2::ZERO,
        };
        pos = Vec3::new(xz.x, y, xz.y);
        velocity = Vec3::new(horizontal.x, vy, horizontal.y);
        falling = y - floor > FALL_ANIMATION_HEIGHT_M;
    }
    Some(Step {
        position: pos,
        velocity,
        toward: Vec3::new(toward.x, 0.0, toward.y),
        arrived: legs.is_empty(),
        falling,
        corners,
    })
}

pub(super) fn speed(limits: &Limits, mode: MoveMode) -> f32 {
    match mode {
        MoveMode::Walk => limits.walk_speed,
        MoveMode::Run => limits.run_speed,
        MoveMode::Fly => limits.fly_speed,
    }
}

/// The animation of an avatar a `MoveTo` has left at rest: one that flew and
/// stopped above the ground (`ground_y`, the height under it) hovers, any
/// other stands.
fn resting_animation(mode: MoveMode, y: f32, ground_y: f32) -> &'static str {
    if mode == MoveMode::Fly && y > ground_y + 0.05 { "fly" } else { "idle" }
}

fn moving_animation(mode: MoveMode) -> &'static str {
    match mode {
        MoveMode::Walk => "walk",
        MoveMode::Run => "run",
        MoveMode::Fly => "fly",
    }
}

/// Heading in degrees, 0..360, of a horizontal direction (clockwise seen from
/// above, 0 = +Z, 90 = +X), or `None` if it has no horizontal component.
pub(super) fn heading_of(direction: Vec3) -> Option<f32> {
    if direction.x.hypot(direction.z) < 1e-6 {
        None
    } else {
        Some(direction.x.atan2(direction.z).to_degrees().rem_euclid(360.0))
    }
}

impl World {
    pub(super) fn avatar_state(
        &mut self,
        actor: EntityId,
        transform: AvatarTransform,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        validate::finite_vec(transform.position, "position")?;
        validate::finite(transform.yaw, "yaw")?;
        validate::finite_vec(transform.velocity, "velocity")?;

        // A seated avatar stays put while the client reports the seat point;
        // a report elsewhere stands it up and is then checked from the seat
        // point like any other.
        let mut stood = Vec::new();
        if let Some(events) = self.seated_report(actor, transform.position, &mut stood) {
            return Ok(events);
        }

        let in_bounds = validate::in_bounds(&self.config, transform.position);
        let changes = self.objects.changes();
        let (objects, grid) = (&*self.objects, self.objects.grid());
        let limits = &self.config.limits;
        let presence = self.avatars.get_mut(&actor).ok_or(WorldError::NotJoined)?;

        // What the client may move the avatar through: the objects it overlapped where the world put
        // it, or that changed (and so may have moved onto it) since its last report, while it still
        // overlaps them. Its own reported moves never add to them.
        let previous = presence.avatar.transform.position;
        let touching = collision::touching(objects, grid, previous);
        if presence.placed || presence.seen_changes != changes {
            for id in &touching {
                if !presence.passable.contains(id) {
                    presence.passable.push(*id);
                }
            }
        }
        presence.passable.retain(|id| touching.contains(id));
        presence.placed = false;
        presence.seen_changes = changes;
        // Through a solid object, or well into one (`collision::passes_through`). Not checked for the
        // report that stands the avatar up from a seat: the client puts it beside the seat, wherever
        // there is room.
        let through = (in_bounds && stood.is_empty())
            .then(|| {
                collision::passes_through(
                    objects,
                    grid,
                    previous,
                    transform.position,
                    &presence.passable,
                )
            })
            .flatten();

        let delta = transform.position - presence.avatar.transform.position;
        let violation = if !in_bounds {
            Some("out of bounds")
        } else if !presence.allowance.try_spend(limits, transform.move_mode, delta, now_ms) {
            Some("too fast")
        } else if through.is_some() {
            Some("through an object")
        } else {
            None
        };
        if let Some(reason) = violation {
            presence.allowance.after_correction(
                limits,
                transform.move_mode,
                presence.avatar.transform.move_mode,
                now_ms,
            );
            let mut events = vec![Event::new(
                Audience::Only(actor),
                EventKind::AvatarCorrection {
                    transform: presence.avatar.transform.clone(),
                    reason: reason.to_owned(),
                },
            )];
            events.extend(stood);
            return Ok(events);
        }

        let transform = AvatarTransform {
            animation: validate::truncate_chars(&transform.animation, MAX_TAG_CHARS),
            // Only the world seats an avatar.
            seated_on: None,
            ..transform
        };
        presence.move_to = None;
        if presence.avatar.transform != transform {
            presence.avatar.transform = transform;
            presence.changed = Some(false);
        }
        Ok(stood)
    }

    pub(super) fn move_to(
        &mut self,
        actor: EntityId,
        target: Vec3,
        mode: MoveMode,
    ) -> Result<Vec<Event>, WorldError> {
        validate::finite_vec(target, "target")?;
        self.actor(actor)?;
        let target = match mode {
            MoveMode::Walk | MoveMode::Run => {
                Vec3::new(target.x, self.ground().at(target.x, target.z), target.z)
            }
            // A flight does not end under the ground.
            MoveMode::Fly => {
                Vec3::new(target.x, target.y.max(self.ground().at(target.x, target.z)), target.z)
            }
        };
        validate::check_bounds(&self.config, target, "the target")?;
        // A seated avatar stands up where it sits and walks off from there.
        let stood = self.unseat(actor);
        let from = self.avatars.get(&actor).ok_or(WorldError::NotJoined)?.avatar.transform.position;
        let area = pathfind::Area {
            min: self.config.bounds_min,
            max: self.config.bounds_max,
            ground: self.ground(),
        };
        let legs = match mode {
            MoveMode::Fly => {
                pathfind::plan_flight(&self.objects, self.objects.grid(), from, target, &area)
            }
            MoveMode::Walk | MoveMode::Run => {
                let to = Vec2::new(target.x, target.z);
                pathfind::plan(&self.objects, self.objects.grid(), from, to, &area)
            }
        }
        .into();
        let presence = self.avatars.get_mut(&actor).ok_or(WorldError::NotJoined)?;
        presence.move_to = Some(MoveTarget { target, mode, legs });
        let mut events = vec![ack(actor)];
        events.extend(stood);
        Ok(events)
    }

    pub(super) fn stop(&mut self, actor: EntityId, now_ms: i64) -> Vec<Event> {
        let ground = Ground::of(&self.config);
        let limits = &self.config.limits;
        if let Some(presence) = self.avatars.get_mut(&actor)
            && presence.move_to.take().is_some()
        {
            let transform = &mut presence.avatar.transform;
            let before = transform.clone();
            transform.velocity = Vec3::ZERO;
            let p = transform.position;
            transform.animation =
                resting_animation(transform.move_mode, p.y, ground.at(p.x, p.z)).to_owned();
            presence.allowance = Allowance::fresh(limits, transform.move_mode, now_ms);
            if *transform != before {
                presence.changed = Some(true);
                presence.placed = true;
            }
        }
        vec![ack(actor)]
    }

    /// The ground for server-driven moves (SPEC 23.2): the terrain, or the
    /// plane y = 0 without one, clamped into the world bounds. Where there is
    /// nothing solid to stand on, walking avatars stand on this.
    pub(super) fn ground(&self) -> Ground<'_> {
        Ground::of(&self.config)
    }

    /// Moves every avatar that follows a `MoveTo` by `dt` seconds. A solid
    /// object in the way ends the move where the avatar meets it (one built
    /// after the walk was planned, or one a flight runs into): the avatar
    /// stops there, at rest, and its state is sent even if it did not move.
    /// So is a walk that can go nowhere at all.
    pub(super) fn advance_moves(&mut self, dt: f32, now_ms: i64) {
        let dt = if dt.is_finite() { dt.max(0.0) } else { 0.0 };
        let ground = Ground::of(&self.config);
        let limits = &self.config.limits;
        let (objects, grid) = (&*self.objects, self.objects.grid());
        let moving: Vec<EntityId> =
            self.avatars.values().filter(|p| p.move_to.is_some()).map(|p| p.avatar.id).collect();
        for id in moving {
            let presence = self.avatars.get_mut(&id).expect("listed above");
            let Some(mv) = presence.move_to.as_mut() else {
                continue;
            };
            let mode = mv.mode;
            let transform = &mut presence.avatar.transform;
            let before = transform.clone();
            let here = transform.position;
            transform.move_mode = mode;
            let step = match mode {
                MoveMode::Fly => fly_legs(&mut mv.legs, here, speed(limits, mode), dt),
                MoveMode::Walk | MoveMode::Run => {
                    walk_step(objects, grid, here, &mut mv.legs, speed(limits, mode), dt, ground)
                }
            };
            // Blocked by a solid object: the move ends where the avatar meets it. A walk with nowhere
            // to go ends where the avatar is.
            // The sweep follows the way the tick went, round the corners it passed.
            let (step, stop) = match step {
                None => (None, here),
                Some(s) => {
                    let mut from = here;
                    let mut blocked = None;
                    for &p in s.corners.iter().chain([&s.position]) {
                        if let Some(free) = collision::sweep(objects, grid, from, p) {
                            blocked = Some(free);
                            break;
                        }
                        from = p;
                    }
                    match blocked {
                        Some(free) => (None, free),
                        None => (Some(s), here),
                    }
                }
            };
            let Some(step) = step else {
                transform.position = stop;
                transform.velocity = Vec3::ZERO;
                transform.animation =
                    resting_animation(mode, stop.y, ground.at(stop.x, stop.z)).to_owned();
                presence.move_to = None;
                presence.allowance = Allowance::fresh(limits, mode, now_ms);
                // Sent even when it did not move, so whoever waits for the move sees it end.
                presence.changed = Some(true);
                presence.placed = true;
                continue;
            };
            if let Some(heading) = heading_of(step.toward) {
                transform.yaw = heading;
            }
            transform.position = step.position;
            transform.velocity = step.velocity;
            transform.animation = if step.arrived {
                presence.move_to = None;
                transform.velocity = Vec3::ZERO;
                let p = step.position;
                resting_animation(mode, p.y, ground.at(p.x, p.z))
            } else if step.falling {
                "fall"
            } else {
                moving_animation(mode)
            }
            .to_owned();
            presence.allowance = Allowance::fresh(limits, mode, now_ms);
            if *transform != before {
                presence.changed = Some(true);
                presence.placed = true;
            }
        }
    }

    /// Every avatar whose transform changed since the last call, once, in
    /// ascending id order.
    pub(super) fn take_changed_states(&mut self) -> Vec<AvatarStateUpdate> {
        let changed: Vec<EntityId> =
            self.avatars.values().filter(|p| p.changed.is_some()).map(|p| p.avatar.id).collect();
        changed
            .into_iter()
            .map(|id| {
                let presence = self.avatars.get_mut(&id).expect("listed above");
                AvatarStateUpdate {
                    id,
                    transform: presence.avatar.transform.clone(),
                    server_driven: presence.changed.take().expect("listed above"),
                }
            })
            .collect()
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4, 6). They write only
/// the actor's presence. `AvatarState` and `MoveTo` read the objects as a
/// whole, through the world's own collision grid: they write no objects, so
/// it is the right one for them.
impl Draft<'_> {
    /// `World::avatar_state` in a draft. A report that keeps a seated avatar
    /// seated reads only the actor; any other reads the objects too (what the
    /// avatar touches, what lies on its way, and their change count, which it
    /// keeps as `seen_changes`).
    pub(super) fn avatar_state(
        &mut self,
        actor: EntityId,
        transform: AvatarTransform,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        validate::finite_vec(transform.position, "position")?;
        validate::finite(transform.yaw, "yaw")?;
        validate::finite_vec(transform.velocity, "velocity")?;

        let mut stood = Vec::new();
        if let Some(events) = self.seated_report(actor, transform.position, &mut stood) {
            return Ok(events);
        }

        let config = self.config();
        let in_bounds = validate::in_bounds(config, transform.position);
        let (objects, grid, changes) = self.objects_and_grid();
        let limits = &config.limits;
        let presence = self.presence_mut(actor).ok_or(WorldError::NotJoined)?;

        let previous = presence.avatar.transform.position;
        let touching = collision::touching(objects, grid, previous);
        if presence.placed || presence.seen_changes != changes {
            for id in &touching {
                if !presence.passable.contains(id) {
                    presence.passable.push(*id);
                }
            }
        }
        presence.passable.retain(|id| touching.contains(id));
        presence.placed = false;
        presence.seen_changes = changes;
        let through = (in_bounds && stood.is_empty())
            .then(|| {
                collision::passes_through(
                    objects,
                    grid,
                    previous,
                    transform.position,
                    &presence.passable,
                )
            })
            .flatten();

        let delta = transform.position - presence.avatar.transform.position;
        let violation = if !in_bounds {
            Some("out of bounds")
        } else if !presence.allowance.try_spend(limits, transform.move_mode, delta, now_ms) {
            Some("too fast")
        } else if through.is_some() {
            Some("through an object")
        } else {
            None
        };
        if let Some(reason) = violation {
            presence.allowance.after_correction(
                limits,
                transform.move_mode,
                presence.avatar.transform.move_mode,
                now_ms,
            );
            let mut events = vec![Event::new(
                Audience::Only(actor),
                EventKind::AvatarCorrection {
                    transform: presence.avatar.transform.clone(),
                    reason: reason.to_owned(),
                },
            )];
            events.extend(stood);
            return Ok(events);
        }

        let transform = AvatarTransform {
            animation: validate::truncate_chars(&transform.animation, MAX_TAG_CHARS),
            seated_on: None,
            ..transform
        };
        presence.move_to = None;
        if presence.avatar.transform != transform {
            presence.avatar.transform = transform;
            presence.changed = Some(false);
        }
        Ok(stood)
    }

    /// `World::move_to` in a draft: plans the way over the world's objects
    /// and grid (a read of the objects as a whole) and writes the actor.
    pub(super) fn move_to(
        &mut self,
        actor: EntityId,
        target: Vec3,
        mode: MoveMode,
    ) -> Result<Vec<Event>, WorldError> {
        validate::finite_vec(target, "target")?;
        self.actor(actor)?;
        let config = self.config();
        let ground = Ground::of(config);
        let target = match mode {
            MoveMode::Walk | MoveMode::Run => {
                Vec3::new(target.x, ground.at(target.x, target.z), target.z)
            }
            MoveMode::Fly => {
                Vec3::new(target.x, target.y.max(ground.at(target.x, target.z)), target.z)
            }
        };
        validate::check_bounds(config, target, "the target")?;
        let stood = self.unseat(actor);
        let from = self.presence(actor).ok_or(WorldError::NotJoined)?.avatar.transform.position;
        let area = pathfind::Area { min: config.bounds_min, max: config.bounds_max, ground };
        let (objects, grid, _) = self.objects_and_grid();
        let legs = match mode {
            MoveMode::Fly => pathfind::plan_flight(objects, grid, from, target, &area),
            MoveMode::Walk | MoveMode::Run => {
                let to = Vec2::new(target.x, target.z);
                pathfind::plan(objects, grid, from, to, &area)
            }
        }
        .into();
        let presence = self.presence_mut(actor).ok_or(WorldError::NotJoined)?;
        presence.move_to = Some(MoveTarget { target, mode, legs });
        let mut events = vec![ack(actor)];
        events.extend(stood);
        Ok(events)
    }

    /// `World::stop` in a draft: a read of the actor; writes it only if it
    /// was following a `MoveTo`.
    pub(super) fn stop(&mut self, actor: EntityId, now_ms: i64) -> Vec<Event> {
        let config = self.config();
        let ground = Ground::of(config);
        let limits = &config.limits;
        if self.presence(actor).is_some_and(|p| p.move_to.is_some())
            && let Some(presence) = self.presence_mut(actor)
            && presence.move_to.take().is_some()
        {
            let transform = &mut presence.avatar.transform;
            let before = transform.clone();
            transform.velocity = Vec3::ZERO;
            let p = transform.position;
            transform.animation =
                resting_animation(transform.move_mode, p.y, ground.at(p.x, p.z)).to_owned();
            presence.allowance = Allowance::fresh(limits, transform.move_mode, now_ms);
            if *transform != before {
                presence.changed = Some(true);
                presence.placed = true;
            }
        }
        vec![ack(actor)]
    }
}
