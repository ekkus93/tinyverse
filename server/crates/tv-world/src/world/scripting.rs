//! Touching objects, who may read and write scripts, and what a script may
//! do to its own object. The world never sees a script's source: it checks
//! the rules and hands the request to the host.
//!
//! A script is identified by its key: an object's id, or, for a member of
//! an inventory item (SPEC 19.6.1), the key from [`InventoryItem::script_keys`]
//! (the item's own id for its first member).

use super::objects::{may_edit, not_found};
use super::validate::{self, invalid};
use super::{World, ack};
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{
    ChatChannel, ChatEntry, ClientKind, EntityId, InventoryItem, Object, ObjectPatch, ObjectSpec,
};

/// The speaker name of chat from an object that has no name.
const UNNAMED_SPEAKER: &str = "Object";

/// How far `position` is from the surface of `object`, roughly: the distance
/// to its centre less half its largest scale component, never below zero.
pub(super) fn touch_distance(object: &Object, position: glam::Vec3) -> f32 {
    let half_size = object.spec.scale.max_element() / 2.0;
    (position.distance(object.spec.position) - half_size).max(0.0)
}

/// The name a script of member `member` of `item` speaks and is known by:
/// the item's name for its first member, the member's own name otherwise.
fn member_name(item: &InventoryItem, member: u32) -> String {
    if member == 0 {
        return item.name.clone();
    }
    item.objects.get(member as usize).map(|spec| spec.name.clone()).unwrap_or_default()
}

impl World {
    /// The key of member `member` of the inventory item `item` (SPEC 19.6.1),
    /// allocating one for a member other than the first if it has none yet.
    /// `None` for an unknown item or a member the item does not have.
    pub fn item_script_key(&mut self, item: EntityId, member: u32) -> Option<EntityId> {
        let stored = self.inventories.get(&item)?;
        if member as usize >= stored.objects.len() {
            return None;
        }
        if member == 0 {
            return Some(item);
        }
        if let Some(&(_, key)) = stored.script_keys.iter().find(|(m, _)| *m == member) {
            return Some(key);
        }
        let key = self.allocate_id();
        let stored = self.inventories.get_mut(&item).expect("checked above");
        stored.script_keys.push((member, key));
        stored.script_keys.sort_by_key(|(m, _)| *m);
        Some(key)
    }

    /// The item and member a script key belongs to, or `None` for an object's
    /// key and for an unknown one.
    pub fn script_owner(&self, key: EntityId) -> Option<(EntityId, u32)> {
        if self.objects.contains_key(&key) {
            return None;
        }
        if self.inventories.contains_key(&key) {
            return Some((key, 0));
        }
        self.inventories.values().find_map(|item| {
            item.script_keys.iter().find(|(_, k)| *k == key).map(|(m, _)| (item.id, *m))
        })
    }

    /// The keys of the scripted members of an inventory item (SPEC 19.6.1),
    /// as `(member index, key)` in ascending member order. Empty for an
    /// unknown item or one without scripts.
    pub fn item_scripts(&self, item: EntityId) -> Vec<(u32, EntityId)> {
        self.inventories.get(&item).map(super::inventory::script_keys_of).unwrap_or_default()
    }

    pub(super) fn object_touch(
        &mut self,
        actor: EntityId,
        id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let toucher = self.actor(actor)?;
        if !self.objects.contains_key(&id) && self.inventories.contains_key(&id) {
            return self.worn_touch(actor, id, member);
        }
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

    /// A touch on a worn item (SPEC 19.6): within touch range of the wearer.
    /// The script of `member` reacts, if that member's script handles touch.
    fn worn_touch(
        &self,
        actor: EntityId,
        id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let toucher = self.actor(actor)?;
        let item = &self.inventories[&id];
        let wearer = self.avatar_of_user(&item.owner).filter(|_| item.worn_at.is_some());
        let Some(wearer) = wearer else { return Err(not_found(id)) };
        if !(item.touchable_members.contains(&member) && self.worn_script_runs(id)) {
            return Err(invalid(format!("item {id} does not react to touch")));
        }
        let key = item.script_keys.iter().find(|(m, _)| *m == member).map(|(_, k)| *k);
        let key = match (member, key) {
            (0, _) => id,
            (_, Some(key)) => key,
            (_, None) => return Err(invalid(format!("item {id} does not react to touch"))),
        };
        let radius = self.config.limits.touch_radius;
        let distance = toucher.transform.position.distance(wearer.transform.position);
        if distance.is_nan() || distance > radius {
            return Err(invalid(format!(
                "item {id} is too far away to touch (more than {radius} m)"
            )));
        }
        Ok(vec![
            ack(actor),
            Event::new(
                Audience::Host,
                EventKind::ObjectTouched { object: key, by: Box::new(toucher.clone()) },
            ),
        ])
    }

    /// The actor's item `item_id`, if the actor may read and write its
    /// script: the creator always, other owners with the modify flag.
    fn script_item(
        &self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<&InventoryItem, WorldError> {
        let user = &self.actor(actor)?.user_id;
        let item = self
            .inventories
            .get(&item_id)
            .filter(|item| &item.owner == user)
            .ok_or_else(|| WorldError::NotFound(format!("inventory item {item_id}")))?;
        if &item.creator != user && !item.modify {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow changes".to_owned(),
            ));
        }
        Ok(item)
    }

    /// The item's member `member`, checked to exist.
    fn item_member(item: &InventoryItem, member: u32) -> Result<(), WorldError> {
        if member as usize >= item.objects.len() {
            return Err(invalid(format!("item {} has no member {member}", item.id)));
        }
        Ok(())
    }

    pub(super) fn item_script_get(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let item = self.script_item(actor, item_id)?;
        Self::item_member(item, member)?;
        Ok(vec![Event::new(
            Audience::Host,
            EventKind::ItemScriptRequested { item: item_id, member, by: actor },
        )])
    }

    pub(super) fn item_script_set(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        member: u32,
        source: String,
    ) -> Result<Vec<Event>, WorldError> {
        let item = self.script_item(actor, item_id)?;
        Self::item_member(item, member)?;
        if item.worn_at.is_some() {
            return Err(WorldError::PermissionDenied("take it off first".to_owned()));
        }
        if !self.config.scripts_enabled {
            return Err(WorldError::ScriptsDisabled);
        }
        let max = self.config.limits.max_script_bytes;
        if source.len() > max {
            return Err(invalid(format!("the script is longer than {max} bytes")));
        }
        Ok(vec![Event::new(
            Audience::Host,
            EventKind::ItemScriptSubmitted { item: item_id, member, by: actor, source },
        )])
    }

    pub(super) fn item_run_while_worn(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        run_while_worn: bool,
    ) -> Result<Vec<Event>, WorldError> {
        let item = self.script_item(actor, item_id)?;
        let owner = item.owner.clone();
        let was_running = self.worn_script_runs(item_id);
        let item = self.inventories.get_mut(&item_id).expect("checked above");
        let before = item.run_while_worn;
        item.run_while_worn = run_while_worn;
        let running = self.worn_script_runs(item_id);
        if running && !was_running {
            // The count already includes this item's scripts.
            let max = self.config.limits.max_scripted_objects;
            if self.scripted_count() > max {
                self.inventories.get_mut(&item_id).expect("checked above").run_while_worn = before;
                return Err(WorldError::LimitExceeded(format!(
                    "the world already runs {max} scripts"
                )));
            }
        }
        let wearer = self.actor(actor)?.clone();
        let mut events = Vec::new();
        if was_running && !running {
            self.inventories.get_mut(&item_id).expect("checked above").touchable = false;
            events.push(Event::new(
                Audience::Host,
                EventKind::WornScriptStopped { item: item_id, wearer: Box::new(wearer.clone()) },
            ));
        }
        let item = self.inventories[&item_id].clone();
        events.push(ack(actor));
        events.push(Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item.clone())));
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&owner));
        }
        if running && !was_running {
            events.push(Event::new(
                Audience::Host,
                EventKind::WornScriptStarted { item: item_id, wearer: Box::new(wearer) },
            ));
        }
        Ok(events)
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
        if let Some((item, member)) = self.script_owner(object) {
            return Ok(self.item_script_flags(item, member, scripted, touchable));
        }
        let touchable = touchable && scripted && self.config.scripts_enabled;
        let mut stored = self.objects.get_mut(&object).ok_or_else(|| not_found(object))?;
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

    /// `set_script_flags` for the script of member `member` of an item.
    fn item_script_flags(
        &mut self,
        id: EntityId,
        member: u32,
        scripted: bool,
        touchable: bool,
    ) -> Vec<Event> {
        let before = {
            let item = &self.inventories[&id];
            (
                item.scripted,
                item.touchable,
                item.scripted_members.clone(),
                item.touchable_members.clone(),
            )
        };
        let touchable = touchable && scripted && self.config.scripts_enabled;
        {
            let item = self.inventories.get_mut(&id).expect("checked by the caller");
            set_member(&mut item.scripted_members, member, scripted);
            set_member(&mut item.touchable_members, member, touchable);
            item.scripted = !item.scripted_members.is_empty();
        }
        let running = self.worn_script_runs(id);
        let item = self.inventories.get_mut(&id).expect("checked by the caller");
        item.touchable = running && !item.touchable_members.is_empty();
        // A change of members changes the item too, so it is saved with its keys.
        let after = (
            item.scripted,
            item.touchable,
            item.scripted_members.clone(),
            item.touchable_members.clone(),
        );
        if before == after {
            return Vec::new();
        }
        let item = item.clone();
        let mut events = Vec::new();
        if let Some(owner) = self.avatar_of_user(&item.owner) {
            events.push(Event::new(
                Audience::Only(owner.id),
                EventKind::InventoryUpdated(item.clone()),
            ));
        }
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&item.owner));
        }
        events
    }

    /// `script_update` for a worn item's script: only what does not move it.
    fn item_update_by_script(
        &mut self,
        key: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        let Some((id, member)) = self.script_owner(key) else {
            return Err(not_found(key));
        };
        if !self.worn_script_runs(id) {
            return Err(invalid(format!("item {id} is not worn")));
        }
        if patch.position.is_some() || patch.rotation.is_some() || patch.scale.is_some() {
            return Err(invalid("a worn item cannot be moved: its place is the attachment point"));
        }
        if patch.shape.is_some()
            || patch.locked.is_some()
            || patch.seat.is_some()
            || patch.water.is_some()
        {
            return Err(invalid(
                "a worn item's script may change only its name, colour, material, solid and text",
            ));
        }
        // The name a script sees is the name of its member.
        let name = match &patch.name {
            Some(name) => Some(validate::display_name(name, self.config.limits.max_name_chars)?),
            None => None,
        };
        let item = &self.inventories[&id];
        let old = item.objects.get(member as usize).cloned().unwrap_or_default();
        let merged = ObjectSpec {
            color: patch.color.unwrap_or(old.color),
            material: patch.material.unwrap_or(old.material),
            solid: patch.solid.unwrap_or(old.solid),
            text: patch.text.unwrap_or_else(|| old.text.clone()),
            name: name.clone().unwrap_or_else(|| old.name.clone()),
            ..old.clone()
        };
        // Validated where every world accepts a position: the spawn point.
        let at_spawn = ObjectSpec { position: self.config.spawn_point, ..merged.clone() };
        validate::object_spec(&self.config, at_spawn)?;
        let item = self.inventories.get_mut(&id).expect("checked above");
        if let Some(spec) = item.objects.get_mut(member as usize) {
            *spec = merged;
        }
        if let (0, Some(name)) = (member, name) {
            item.name = name;
        }
        let item = item.clone();
        let mut events = Vec::new();
        if let Some(owner) = self.avatar_of_user(&item.owner) {
            events.push(Event::new(
                Audience::Only(owner.id),
                EventKind::InventoryUpdated(item.clone()),
            ));
        }
        events.extend(self.worn_changed(&item.owner));
        Ok(events)
    }

    pub(super) fn object_update_by_script(
        &mut self,
        object: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        if !self.objects.contains_key(&object) && self.script_owner(object).is_some() {
            return self.item_update_by_script(object, patch);
        }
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
        // Who speaks: an object, or a worn item's member through the item.
        let (owner, name, position, sender_object) = match self.objects.get(&object) {
            Some(speaker) => {
                (speaker.owner.clone(), speaker.spec.name.clone(), speaker.spec.position, object)
            }
            None => {
                let (item_id, member) =
                    self.script_owner(object).ok_or_else(|| not_found(object))?;
                let item = &self.inventories[&item_id];
                let wearer = self.avatar_of_user(&item.owner).ok_or_else(|| not_found(object))?;
                (item.owner.clone(), member_name(item, member), wearer.transform.position, item_id)
            }
        };
        let text = validate::chat_text(text, self.config.limits.max_chat_chars)?;
        let name = if name.is_empty() { UNNAMED_SPEAKER.to_owned() } else { name };
        let entry = ChatEntry {
            sender_avatar: 0,
            sender_user: owner,
            sender_name: name,
            sender_kind: ClientKind::Script,
            channel: ChatChannel::Local,
            text: text.to_owned(),
            timestamp_ms: now_ms,
            sender_object: Some(sender_object),
        };
        let audience = self.within_hearing(position);
        Ok(vec![Event::new(audience, EventKind::Chat(entry))])
    }
}

/// Puts `member` into the sorted list `members`, or takes it out.
fn set_member(members: &mut Vec<u32>, member: u32, present: bool) {
    members.retain(|m| *m != member);
    if present {
        members.push(member);
        members.sort_unstable();
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4). None of these
/// commands writes: they read, and hand the host its event.
impl super::draft::Draft<'_> {
    pub(super) fn object_touch(
        &self,
        actor: EntityId,
        id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let toucher = self.actor(actor)?;
        if self.object(id).is_none() && self.item(id).is_some() {
            return self.worn_touch(actor, id, member);
        }
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        let config = self.config();
        if !(object.touchable && config.scripts_enabled) {
            return Err(invalid(format!("object {id} does not react to touch")));
        }
        let radius = config.limits.touch_radius;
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

    /// `World::worn_touch` in a draft: a read of all avatars (the wearer).
    fn worn_touch(
        &self,
        actor: EntityId,
        id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let toucher = self.actor(actor)?;
        let item = self.item(id).expect("checked by the caller");
        let wearer = self.avatar_of_user(&item.owner).filter(|_| item.worn_at.is_some());
        let Some(wearer) = wearer else { return Err(not_found(id)) };
        if !(item.touchable_members.contains(&member) && self.worn_script_runs(id)) {
            return Err(invalid(format!("item {id} does not react to touch")));
        }
        let key = item.script_keys.iter().find(|(m, _)| *m == member).map(|(_, k)| *k);
        let key = match (member, key) {
            (0, _) => id,
            (_, Some(key)) => key,
            (_, None) => return Err(invalid(format!("item {id} does not react to touch"))),
        };
        let radius = self.config().limits.touch_radius;
        let distance = toucher.transform.position.distance(wearer.transform.position);
        if distance.is_nan() || distance > radius {
            return Err(invalid(format!(
                "item {id} is too far away to touch (more than {radius} m)"
            )));
        }
        Ok(vec![
            ack(actor),
            Event::new(
                Audience::Host,
                EventKind::ObjectTouched { object: key, by: Box::new(toucher.clone()) },
            ),
        ])
    }

    /// `World::script_item` in a draft: the actor's item `item_id`, if the
    /// actor may read and write its script.
    pub(super) fn script_item(
        &self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<&InventoryItem, WorldError> {
        let user = &self.actor(actor)?.user_id;
        let item = self
            .item(item_id)
            .filter(|item| &item.owner == user)
            .ok_or_else(|| WorldError::NotFound(format!("inventory item {item_id}")))?;
        if &item.creator != user && !item.modify {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow changes".to_owned(),
            ));
        }
        Ok(item)
    }

    pub(super) fn item_script_get(
        &self,
        actor: EntityId,
        item_id: EntityId,
        member: u32,
    ) -> Result<Vec<Event>, WorldError> {
        let item = self.script_item(actor, item_id)?;
        World::item_member(item, member)?;
        Ok(vec![Event::new(
            Audience::Host,
            EventKind::ItemScriptRequested { item: item_id, member, by: actor },
        )])
    }

    pub(super) fn item_script_set(
        &self,
        actor: EntityId,
        item_id: EntityId,
        member: u32,
        source: String,
    ) -> Result<Vec<Event>, WorldError> {
        let item = self.script_item(actor, item_id)?;
        World::item_member(item, member)?;
        if item.worn_at.is_some() {
            return Err(WorldError::PermissionDenied("take it off first".to_owned()));
        }
        let config = self.config();
        if !config.scripts_enabled {
            return Err(WorldError::ScriptsDisabled);
        }
        let max = config.limits.max_script_bytes;
        if source.len() > max {
            return Err(invalid(format!("the script is longer than {max} bytes")));
        }
        Ok(vec![Event::new(
            Audience::Host,
            EventKind::ItemScriptSubmitted { item: item_id, member, by: actor, source },
        )])
    }

    pub(super) fn script_get(
        &self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let reader = self.actor(actor)?;
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(reader, object)?;
        Ok(vec![Event::new(Audience::Host, EventKind::ScriptRequested { object: id, by: actor })])
    }

    /// A read of all objects and items when it counts the scripts.
    pub(super) fn script_set(
        &self,
        actor: EntityId,
        id: EntityId,
        source: String,
    ) -> Result<Vec<Event>, WorldError> {
        let writer = self.actor(actor)?;
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(writer, object)?;
        let config = self.config();
        if !config.scripts_enabled {
            return Err(WorldError::ScriptsDisabled);
        }
        let limits = &config.limits;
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
}
