//! Sitting on seats (SPEC 15): who may sit where, where a seated avatar is
//! placed, and everything that makes it stand up again.
//!
//! A seated avatar is pinned by the world: its transform is the seat's, and
//! every change to it (sitting, standing, the seat moving) is server-driven,
//! so it reaches everyone, the sitter included, in the next tick's
//! `AvatarStates`.

use glam::{Quat, Vec3};

use super::draft::Draft;
use super::movement::heading_of;
use super::objects::not_found;
use super::scripting::touch_distance;
use super::validate::{self, invalid};
use super::{World, ack};
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{EntityId, MoveMode, ObjectSpec, Shape};

/// A client report within this distance of the seat point keeps a seated
/// avatar seated; a report further away stands it up.
pub(super) const SEAT_TOLERANCE_M: f32 = 0.1;

/// The animation hint of a seated avatar.
pub(super) const SIT_ANIMATION: &str = "sit";

/// Where a seated avatar's feet go: the middle of the top of the object, the
/// point of its surface straight above its centre. For an object that is
/// not tilted that is its centre raised by half its y scale; for a tilted
/// one (a log on its side, a reclined deck chair) it is measured on the
/// object's box, so it is still the top. A plane has no thickness, so a flat
/// plane's seat point is its centre.
pub(super) fn seat_point(spec: &ObjectSpec) -> Vec3 {
    let thickness = if spec.shape == Shape::Plane { 0.0 } else { spec.scale.y };
    let half = Vec3::new(spec.scale.x, thickness, spec.scale.z) / 2.0;
    // How far a ray from the centre straight up travels inside the box: the
    // first of its three pairs of faces it reaches.
    let up_in_local = spec.rotation.inverse() * Vec3::Y;
    let mut rise = f32::INFINITY;
    for (extent, along) in
        [(half.x, up_in_local.x), (half.y, up_in_local.y), (half.z, up_in_local.z)]
    {
        if along.abs() > 1e-6 {
            rise = rise.min(extent / along.abs());
        }
    }
    let rise = if rise.is_finite() { rise } else { 0.0 };
    spec.position + Vec3::Y * rise
}

/// The way a seat faces: the yaw of the object's rotation, in degrees
/// 0..360 (0 = +Z). Where the object's forward axis points straight up or
/// down, its right axis decides.
pub(super) fn seat_yaw(rotation: Quat) -> f32 {
    heading_of(rotation * Vec3::Z)
        .or_else(|| heading_of(rotation * Vec3::X).map(|right| (right - 90.0).rem_euclid(360.0)))
        .unwrap_or(0.0)
}

impl World {
    pub(super) fn sit(&mut self, actor: EntityId, id: EntityId) -> Result<Vec<Event>, WorldError> {
        let sitter = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        if !object.spec.seat {
            return Err(invalid(format!("object {id} is not a seat")));
        }
        if sitter.transform.seated_on == Some(id) {
            return Ok(vec![ack(actor)]);
        }
        if let Some(other) = self.occupant(id) {
            return Err(invalid(format!("seat {id} is taken by {}", other.name)));
        }
        let radius = self.config.limits.touch_radius;
        let distance = touch_distance(object, sitter.transform.position);
        if distance.is_nan() || distance > radius {
            return Err(invalid(format!(
                "object {id} is too far away to sit on (more than {radius} m)"
            )));
        }
        let point = seat_point(&object.spec);
        validate::check_bounds(&self.config, point, "the seat point")?;
        let yaw = seat_yaw(object.spec.rotation);

        let mut events = vec![ack(actor)];
        events.extend(self.unseat(actor));
        let presence = self.avatars.get_mut(&actor).ok_or(WorldError::NotJoined)?;
        let transform = &mut presence.avatar.transform;
        presence.seat_previous = Some(transform.position);
        presence.move_to = None;
        transform.position = point;
        transform.yaw = yaw;
        transform.velocity = Vec3::ZERO;
        transform.move_mode = MoveMode::Walk;
        transform.animation = SIT_ANIMATION.to_owned();
        transform.seated_on = Some(id);
        presence.changed = Some(true);
        presence.placed = true;
        events.push(Event::new(
            Audience::Host,
            EventKind::AvatarSat { seat: id, by: Box::new(presence.avatar.clone()) },
        ));
        Ok(events)
    }

    pub(super) fn stand(&mut self, actor: EntityId) -> Vec<Event> {
        let mut events = vec![ack(actor)];
        events.extend(self.unseat(actor));
        events
    }

    /// Stands a seated avatar up where it sits: animation "idle", velocity
    /// zero, no seat. Announced to everyone at the next tick as a
    /// server-driven entry. Returns `AvatarStood` for the host, or nothing if
    /// the avatar is not seated (or not present).
    pub(super) fn unseat(&mut self, avatar: EntityId) -> Option<Event> {
        let presence = self.avatars.get_mut(&avatar)?;
        let seat = presence.avatar.transform.seated_on.take()?;
        presence.seat_previous = None;
        let transform = &mut presence.avatar.transform;
        transform.velocity = Vec3::ZERO;
        transform.animation = "idle".to_owned();
        presence.changed = Some(true);
        presence.placed = true;
        Some(Event::new(
            Audience::Host,
            EventKind::AvatarStood { seat, by: Box::new(presence.avatar.clone()) },
        ))
    }

    /// Decides what a client report means for a seated avatar. `Some(events)`
    /// if the report is used up here: it is at the seat point (or at the
    /// point before the seat point last changed) and changes nothing.
    /// `None` if it is not: the avatar has been stood up, `stood` holds the
    /// host event, and the report must be checked as usual from the seat
    /// point.
    pub(super) fn seated_report(
        &mut self,
        actor: EntityId,
        position: Vec3,
        stood: &mut Vec<Event>,
    ) -> Option<Vec<Event>> {
        let presence = self.avatars.get_mut(&actor)?;
        presence.avatar.transform.seated_on?;
        if position.distance(presence.avatar.transform.position) <= SEAT_TOLERANCE_M {
            // The client has caught up with the seat point.
            presence.seat_previous = None;
            return Some(Vec::new());
        }
        if presence.seat_previous.is_some_and(|p| position.distance(p) <= SEAT_TOLERANCE_M) {
            return Some(Vec::new());
        }
        stood.extend(self.unseat(actor));
        None
    }

    /// After the object `seat` changed: its occupant, if any, follows it to
    /// its new seat point and yaw, or stands up if it is no longer a seat or
    /// its seat point left the world. Returns `AvatarStood` for the host if
    /// the occupant stood up.
    pub(super) fn seat_changed(&mut self, seat: EntityId) -> Option<Event> {
        let occupant = self.occupant(seat)?.id;
        let Some(object) = self.objects.get(&seat) else {
            return self.unseat(occupant);
        };
        let point = seat_point(&object.spec);
        if !object.spec.seat || !validate::in_bounds(&self.config, point) {
            return self.unseat(occupant);
        }
        let yaw = seat_yaw(object.spec.rotation);
        let presence = self.avatars.get_mut(&occupant)?;
        let transform = &mut presence.avatar.transform;
        if transform.position != point || transform.yaw != yaw {
            if transform.position != point {
                presence.seat_previous = Some(transform.position);
            }
            transform.position = point;
            transform.yaw = yaw;
            presence.changed = Some(true);
            presence.placed = true;
        }
        None
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4).
impl Draft<'_> {
    /// `World::unseat` in a draft. Writes the avatar only if it is seated.
    pub(super) fn unseat(&mut self, avatar: EntityId) -> Option<Event> {
        self.presence(avatar)?.avatar.transform.seated_on?;
        let presence = self.presence_mut(avatar)?;
        let seat = presence.avatar.transform.seated_on.take()?;
        presence.seat_previous = None;
        let transform = &mut presence.avatar.transform;
        transform.velocity = Vec3::ZERO;
        transform.animation = "idle".to_owned();
        presence.changed = Some(true);
        presence.placed = true;
        Some(Event::new(
            Audience::Host,
            EventKind::AvatarStood { seat, by: Box::new(presence.avatar.clone()) },
        ))
    }

    /// `World::seat_changed` in a draft: sees the command's own writes (a
    /// moved or removed seat).
    pub(super) fn seat_changed(&mut self, seat: EntityId) -> Option<Event> {
        let occupant = self.occupant(seat)?.id;
        let Some(object) = self.object(seat) else {
            return self.unseat(occupant);
        };
        let point = seat_point(&object.spec);
        if !object.spec.seat || !validate::in_bounds(self.config(), point) {
            return self.unseat(occupant);
        }
        let yaw = seat_yaw(object.spec.rotation);
        let presence = self.presence_mut(occupant)?;
        let transform = &mut presence.avatar.transform;
        if transform.position != point || transform.yaw != yaw {
            if transform.position != point {
                presence.seat_previous = Some(transform.position);
            }
            transform.position = point;
            transform.yaw = yaw;
            presence.changed = Some(true);
            presence.placed = true;
        }
        None
    }

    /// `World::sit` in a draft: a read of the seat, the sitter and all
    /// avatars (who else sits there); writes the sitter.
    pub(super) fn sit(&mut self, actor: EntityId, id: EntityId) -> Result<Vec<Event>, WorldError> {
        let sitter = self.actor(actor)?;
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        if !object.spec.seat {
            return Err(invalid(format!("object {id} is not a seat")));
        }
        if sitter.transform.seated_on == Some(id) {
            return Ok(vec![ack(actor)]);
        }
        if let Some(other) = self.occupant(id) {
            return Err(invalid(format!("seat {id} is taken by {}", other.name)));
        }
        let config = self.config();
        let radius = config.limits.touch_radius;
        let distance = touch_distance(object, sitter.transform.position);
        if distance.is_nan() || distance > radius {
            return Err(invalid(format!(
                "object {id} is too far away to sit on (more than {radius} m)"
            )));
        }
        let point = seat_point(&object.spec);
        validate::check_bounds(config, point, "the seat point")?;
        let yaw = seat_yaw(object.spec.rotation);

        let mut events = vec![ack(actor)];
        events.extend(self.unseat(actor));
        let presence = self.presence_mut(actor).ok_or(WorldError::NotJoined)?;
        let transform = &mut presence.avatar.transform;
        presence.seat_previous = Some(transform.position);
        presence.move_to = None;
        transform.position = point;
        transform.yaw = yaw;
        transform.velocity = Vec3::ZERO;
        transform.move_mode = MoveMode::Walk;
        transform.animation = SIT_ANIMATION.to_owned();
        transform.seated_on = Some(id);
        presence.changed = Some(true);
        presence.placed = true;
        events.push(Event::new(
            Audience::Host,
            EventKind::AvatarSat { seat: id, by: Box::new(presence.avatar.clone()) },
        ));
        Ok(events)
    }

    /// `World::seated_report` in a draft: a read of the actor; writes it only
    /// if the report changes it (the client caught up with the seat point, or
    /// it stands up).
    pub(super) fn seated_report(
        &mut self,
        actor: EntityId,
        position: Vec3,
        stood: &mut Vec<Event>,
    ) -> Option<Vec<Event>> {
        let presence = self.presence(actor)?;
        presence.avatar.transform.seated_on?;
        if position.distance(presence.avatar.transform.position) <= SEAT_TOLERANCE_M {
            // The client has caught up with the seat point.
            if presence.seat_previous.is_some() {
                self.presence_mut(actor)?.seat_previous = None;
            }
            return Some(Vec::new());
        }
        if presence.seat_previous.is_some_and(|p| position.distance(p) <= SEAT_TOLERANCE_M) {
            return Some(Vec::new());
        }
        stood.extend(self.unseat(actor));
        None
    }

    /// `World::stand` in a draft: writes the actor only if it is seated.
    pub(super) fn stand(&mut self, actor: EntityId) -> Vec<Event> {
        let mut events = vec![ack(actor)];
        events.extend(self.unseat(actor));
        events
    }
}
