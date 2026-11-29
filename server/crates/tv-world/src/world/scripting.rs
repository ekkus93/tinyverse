//! Touching objects, who may read and write scripts, and what a script may
//! do to its own object. The world never sees a script's source: it checks
//! the rules and hands the request to the host.

use super::objects::{may_edit, not_found};
use super::validate::{self, invalid};
use super::{World, ack};
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{ChatChannel, ChatEntry, ClientKind, EntityId, Object, ObjectPatch};

/// The speaker name of chat from an object that has no name.
const UNNAMED_SPEAKER: &str = "Object";

/// How far `position` is from the surface of `object`, roughly: the distance
/// to its centre less half its largest scale component, never below zero.
pub(super) fn touch_distance(object: &Object, position: glam::Vec3) -> f32 {
    let half_size = object.spec.scale.max_element() / 2.0;
    (position.distance(object.spec.position) - half_size).max(0.0)
}

impl World {
    pub(super) fn object_touch(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let toucher = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        if !(object.touchable && self.config.scripts_enabled) {
            return Err(invalid(format!("object {id} does not react to touch")));
        }
        let radius = self.config.limits.touch_radius;
        let distance = touch_distance(object, toucher.transform.position);
        if distance.is_nan() || distance > radius {
            return Err(invalid(format!(
                "object {id} is too far away to touch (more than {radius} m)"
            )));
        }
        Ok(vec![
            ack(actor),
            Event::new(
                Audience::Host,
                EventKind::ObjectTouched { object: id, by: Box::new(toucher.clone()) },
            ),
        ])
    }

    pub(super) fn script_get(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let reader = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(reader, object)?;
        Ok(vec![Event::new(Audience::Host, EventKind::ScriptRequested { object: id, by: actor })])
    }

    pub(super) fn script_set(
        &mut self,
        actor: EntityId,
        id: EntityId,
        source: String,
    ) -> Result<Vec<Event>, WorldError> {
        let writer = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(writer, object)?;
        if !self.config.scripts_enabled {
            return Err(WorldError::ScriptsDisabled);
        }
        let limits = &self.config.limits;
        if source.len() > limits.max_script_bytes {
            return Err(invalid(format!(
                "the script is longer than {} bytes",
                limits.max_script_bytes
            )));
        }
        if !source.is_empty() && !object.scripted {
            let max = limits.max_scripted_objects;
            if self.scripted_count() >= max {
                return Err(WorldError::LimitExceeded(format!(
                    "the world already holds {max} scripted objects"
                )));
            }
        }
        Ok(vec![Event::new(
            Audience::Host,
            EventKind::ScriptSubmitted { object: id, by: actor, source },
        )])
    }

    pub(super) fn script_flags(
        &mut self,
        object: EntityId,
        scripted: bool,
        touchable: bool,
    ) -> Result<Vec<Event>, WorldError> {
        let touchable = touchable && scripted && self.config.scripts_enabled;
        let stored = self.objects.get_mut(&object).ok_or_else(|| not_found(object))?;
        if stored.scripted == scripted && stored.touchable == touchable {
            return Ok(Vec::new());
        }
        stored.scripted = scripted;
        stored.touchable = touchable;
        Ok(vec![Event::new(
            Audience::All,
            EventKind::ObjectUpdated { object: stored.clone(), by: 0 },
        )])
    }

    pub(super) fn object_update_by_script(
        &mut self,
        object: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        if !self.objects.contains_key(&object) {
            return Err(not_found(object));
        }
        if patch.shape.is_some() {
            return Err(invalid("a script may not change the shape of its object"));
        }
        if patch.locked.is_some() {
            return Err(invalid("a script may not lock or unlock its object"));
        }
        self.apply_patch(object, patch, 0)
    }

    pub(super) fn object_say(
        &mut self,
        object: EntityId,
        text: &str,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        let speaker = self.objects.get(&object).ok_or_else(|| not_found(object))?;
        let text = validate::chat_text(text, self.config.limits.max_chat_chars)?;
        let name = if speaker.spec.name.is_empty() {
            UNNAMED_SPEAKER.to_owned()
        } else {
            speaker.spec.name.clone()
        };
        let entry = ChatEntry {
            sender_avatar: 0,
            sender_user: speaker.owner.clone(),
            sender_name: name,
            sender_kind: ClientKind::Script,
            channel: ChatChannel::Local,
            text: text.to_owned(),
            timestamp_ms: now_ms,
            sender_object: Some(object),
        };
        let audience = self.within_hearing(speaker.spec.position);
        Ok(vec![Event::new(audience, EventKind::Chat(entry))])
    }
}
