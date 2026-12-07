//! The inventory: taking objects into it, placing items from it, renaming and
//! deleting them (SPEC 19.3).

use std::collections::BTreeMap;

use glam::{Quat, Vec3};

use super::World;
use super::draft::Draft;
use super::objects::{may_take, not_found};
use super::validate;
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{AttachPoint, EntityId, InventoryItem, Object, ObjectSpec, Role, UserId};

fn no_item(id: EntityId) -> WorldError {
    WorldError::NotFound(format!("inventory item {id}"))
}

fn take_off_first() -> WorldError {
    WorldError::PermissionDenied("take it off first".to_owned())
}

impl World {
    /// Host: gives the world the items loaded from storage. Call once,
    /// right after [`World::new`], before any avatar joins. The items replace
    /// any held so far, and the id counter is moved above every item id.
    pub fn load_inventories(&mut self, items: Vec<InventoryItem>) {
        // Worn state is never stored: nobody is in the world yet.
        let items: BTreeMap<EntityId, InventoryItem> = items
            .into_iter()
            .map(|item| (item.id, InventoryItem { worn_at: None, touchable: false, ..item }))
            .collect();
        self.inventories.replace_all(items);
        if let Some(max) = self.inventories.keys().next_back() {
            self.next_id = self.next_id.max(max + 1);
        }
    }

    /// The items held by `user`, in ascending id order.
    pub fn inventory(&self, user: &UserId) -> Vec<&InventoryItem> {
        self.inventories.values().filter(|item| &item.owner == user).collect()
    }

    /// The item with this id, whoever holds it.
    pub fn inventory_item(&self, id: EntityId) -> Option<&InventoryItem> {
        self.inventories.get(&id)
    }

    /// The items `user` wears, in ascending id order.
    fn worn_by(&self, user: &UserId) -> Vec<InventoryItem> {
        self.inventories
            .values()
            .filter(|item| &item.owner == user && item.worn_at.is_some())
            .cloned()
            .collect()
    }

    /// Copies the worn list of the avatar of `user` (if present) into the
    /// avatar and returns the event that announces it.
    #[must_use]
    pub(super) fn worn_changed(&mut self, user: &UserId) -> Option<Event> {
        let worn = self.worn_by(user);
        let id = self.avatar_of_user(user)?.id;
        let presence = self.avatars.get_mut(&id).expect("found above");
        presence.avatar.worn = worn.clone();
        Some(Event::new(
            Audience::All,
            EventKind::AvatarWorn { avatar: presence.avatar.id, items: worn },
        ))
    }

    /// When an avatar is leaving: takes off everything it wears (the items
    /// stay in the inventory) and announces the empty list. Call before the
    /// avatar is removed.
    pub(super) fn clear_worn(&mut self, avatar: EntityId) -> Vec<Event> {
        let Some(wearer) = self.avatar(avatar).cloned() else { return Vec::new() };
        let user = wearer.user_id.clone();
        let running: Vec<EntityId> = self
            .inventories
            .values()
            .filter(|item| item.owner == user && self.worn_script_runs(item.id))
            .map(|item| item.id)
            .collect();
        let worn: Vec<EntityId> = self
            .inventories
            .values()
            .filter(|item| item.owner == user && item.worn_at.is_some())
            .map(|item| item.id)
            .collect();
        if worn.is_empty() {
            return Vec::new();
        }
        for id in worn {
            let item = self.inventories.get_mut(&id).expect("listed above");
            item.worn_at = None;
            item.touchable = false;
        }
        let mut events: Vec<Event> = running
            .into_iter()
            .map(|item| {
                Event::new(
                    Audience::Host,
                    EventKind::WornScriptStopped { item, wearer: Box::new(wearer.clone()) },
                )
            })
            .collect();
        events.push(Event::new(Audience::All, EventKind::AvatarWorn { avatar, items: Vec::new() }));
        events
    }

    /// The host event that stops the worn script of `item_id`, if it runs;
    /// clears the item's `touchable`. Call before the change that stops it.
    fn stop_worn_script(&mut self, actor: EntityId, item_id: EntityId) -> Option<Event> {
        if !self.worn_script_runs(item_id) {
            return None;
        }
        self.inventories.get_mut(&item_id).expect("runs, so exists").touchable = false;
        let wearer = self.avatar(actor)?.clone();
        Some(Event::new(
            Audience::Host,
            EventKind::WornScriptStopped { item: item_id, wearer: Box::new(wearer) },
        ))
    }

    /// The answer to a wear command: Ack, `InventoryUpdated` to the actor and
    /// the announcement.
    fn worn_events(&mut self, actor: EntityId, item_id: EntityId) -> Vec<Event> {
        let user = self.avatar(actor).expect("actor is present").user_id.clone();
        let item = self.inventories[&item_id].clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)),
        ];
        events.extend(self.worn_changed(&user));
        events
    }

    pub(super) fn inventory_wear(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        point: AttachPoint,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        let item = self
            .inventories
            .get(&item_id)
            .filter(|item| item.owner == user)
            .ok_or_else(|| no_item(item_id))?;
        if item.worn_at.is_some() {
            return Err(WorldError::InvalidArgument("the item is already worn".to_owned()));
        }
        let worn = self.worn_by(&user);
        if worn.iter().any(|w| w.worn_at == Some(point)) {
            return Err(WorldError::InvalidArgument(format!("{point:?} is already taken")));
        }
        let max = self.config.limits.max_worn_items;
        if worn.len() >= max {
            return Err(WorldError::LimitExceeded(format!("an avatar wears at most {max} items")));
        }
        self.inventories.get_mut(&item_id).expect("checked above").worn_at = Some(point);
        let runs = self.worn_script_runs(item_id);
        // Worn scripts count towards the limit (SPEC 19.6); this one now does.
        let max = self.config.limits.max_scripted_objects;
        if runs && self.scripted_count() > max {
            self.inventories.get_mut(&item_id).expect("checked above").worn_at = None;
            return Err(WorldError::LimitExceeded(format!("the world already runs {max} scripts")));
        }
        let mut events = self.worn_events(actor, item_id);
        if runs {
            let wearer = self.actor(actor)?.clone();
            events.push(Event::new(
                Audience::Host,
                EventKind::WornScriptStarted { item: item_id, wearer: Box::new(wearer) },
            ));
        }
        Ok(events)
    }

    pub(super) fn inventory_take_off(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        let item = self
            .inventories
            .get_mut(&item_id)
            .filter(|item| item.owner == user && item.worn_at.is_some())
            .ok_or_else(|| WorldError::NotFound(format!("worn item {item_id}")))?;
        let _ = item;
        let stopped = self.stop_worn_script(actor, item_id);
        self.inventories.get_mut(&item_id).expect("checked above").worn_at = None;
        let mut events: Vec<Event> = stopped.into_iter().collect();
        events.extend(self.worn_events(actor, item_id));
        Ok(events)
    }

    pub(super) fn inventory_fit(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        position: Vec3,
        rotation: Quat,
        scale: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        if !self
            .inventories
            .get(&item_id)
            .is_some_and(|item| item.owner == user && item.worn_at.is_some())
        {
            return Err(WorldError::NotFound(format!("worn item {item_id}")));
        }
        let limits = &self.config.limits;
        validate::finite_vec(position, "position")?;
        validate::finite_quat(rotation, "rotation")?;
        validate::finite_vec(scale, "scale")?;
        let max = limits.max_fit_offset;
        for (axis, value) in [("x", position.x), ("y", position.y), ("z", position.z)] {
            if value.abs() > max {
                return Err(validate::invalid(format!(
                    "position {axis} = {value} is outside -{max}..{max} m"
                )));
            }
        }
        for (axis, value) in [("x", scale.x), ("y", scale.y), ("z", scale.z)] {
            if !(limits.min_scale..=limits.max_scale).contains(&value) {
                return Err(validate::invalid(format!(
                    "scale {axis} = {value} is outside {}..{} m",
                    limits.min_scale, limits.max_scale
                )));
            }
        }
        let item = self.inventories.get_mut(&item_id).expect("checked above");
        item.fit_position = position;
        item.fit_rotation = validate::normalize_rotation(rotation);
        item.fit_scale = scale;
        Ok(self.worn_events(actor, item_id))
    }

    pub(super) fn inventory_request(&self, actor: EntityId) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        let items = self.inventory(&user).into_iter().cloned().collect();
        Ok(vec![Event::new(Audience::Only(actor), EventKind::InventoryList(items))])
    }

    pub(super) fn inventory_take(
        &mut self,
        actor: EntityId,
        object_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let taker = self.actor(actor)?.clone();
        if !self.objects.contains_key(&object_id) {
            return Err(not_found(object_id));
        }
        let members = self.group_of(object_id);
        for member in &members {
            may_take(&taker, &self.objects[member])?;
        }
        let limits = self.config.limits.clone();
        if members.len() > limits.max_item_objects {
            return Err(WorldError::LimitExceeded(format!(
                "an item holds at most {} objects",
                limits.max_item_objects
            )));
        }
        if self.inventory(&taker.user_id).len() >= limits.max_inventory_items {
            return Err(WorldError::LimitExceeded(format!(
                "the inventory already holds {} items",
                limits.max_inventory_items
            )));
        }

        let first = &self.objects[&members[0]];
        let origin = first.effective_origin();
        if members.iter().any(|m| self.objects[m].effective_origin() != origin) {
            return Err(WorldError::InvalidArgument(
                "the group has different creators or permissions; unlink it and take each item separately".to_owned(),
            ));
        }
        let name = {
            let name = first.spec.name.trim();
            let name = if name.is_empty() { "Object" } else { name };
            validate::truncate_chars(name, limits.max_name_chars)
        };
        let centroid = members.iter().map(|m| self.objects[m].spec.position).sum::<Vec3>()
            / members.len() as f32;
        // Each member keeps its place in the group; its script, if any, is kept
        // with it (SPEC 19.6.1).
        let objects: Vec<ObjectSpec> = members
            .iter()
            .map(|m| {
                let spec = &self.objects[m].spec;
                ObjectSpec { position: spec.position - centroid, link_group: 0, ..spec.clone() }
            })
            .collect();
        let scripted_members: Vec<u32> = members
            .iter()
            .enumerate()
            .filter(|(_, m)| self.objects[m].scripted)
            .map(|(i, _)| i as u32)
            .collect();

        let id = self.allocate_id();
        let mut events = Vec::new();
        // Member 0 keeps the item's id as the key of its script; the others get keys of their own.
        let mut script_keys = Vec::new();
        for &index in &scripted_members {
            let key = if index == 0 {
                id
            } else {
                let key = self.allocate_id();
                script_keys.push((index, key));
                key
            };
            events.push(Event::new(
                Audience::Host,
                EventKind::ScriptCopied { from: members[index as usize], to: key, moved: true },
            ));
        }
        for member in members {
            self.objects.remove(&member);
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectDeleted { id: member, by: actor },
            ));
            events.extend(self.seat_changed(member));
        }
        let (creator, copy, transfer, modify) = origin.item_terms();
        let item = InventoryItem {
            id,
            owner: taker.user_id,
            creator,
            name,
            objects,
            copy,
            transfer,
            modify,
            worn_at: None,
            fit_position: Vec3::ZERO,
            fit_rotation: Quat::IDENTITY,
            fit_scale: Vec3::ONE,
            run_while_worn: true,
            scripted: !scripted_members.is_empty(),
            touchable: false,
            script_keys,
            scripted_members,
            touchable_members: Vec::new(),
        };
        self.inventories.insert(id, item.clone());
        events.push(super::ack(actor));
        events.push(Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)));
        Ok(events)
    }

    pub(super) fn inventory_place(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        position: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let placer = self.actor(actor)?;
        if placer.role < Role::Builder {
            return Err(WorldError::PermissionDenied("visitors cannot build".to_owned()));
        }
        let user = placer.user_id.clone();
        validate::finite_vec(position, "position")?;
        let item = self
            .inventories
            .get(&item_id)
            .filter(|item| item.owner == user)
            .ok_or_else(|| no_item(item_id))?
            .clone();
        // The flags bind everyone but the creator (SPEC 19.4).
        let bound = item.creator != user;
        // Without modify, the placed objects stay the creator's, and locked so that
        // the placer (a builder, not their owner) cannot edit them (SPEC 19.4).
        let unmodifiable = bound && !item.modify;
        let owner = if unmodifiable { item.creator.clone() } else { user };
        let moves = bound && !item.copy;
        if moves && item.worn_at.is_some() {
            return Err(take_off_first());
        }
        let max = self.config.limits.max_objects;
        if self.objects.len() + item.objects.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} objects"
            )));
        }
        // Each scripted member gives its object a script (SPEC 19.6.1).
        let scripts = script_keys_of(&item);
        let max = self.config.limits.max_scripted_objects;
        if !scripts.is_empty() && self.scripted_count() + scripts.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} scripted objects"
            )));
        }
        let mut specs = Vec::with_capacity(item.objects.len());
        for spec in &item.objects {
            let spec = ObjectSpec {
                position: spec.position + position,
                link_group: 0,
                locked: spec.locked || unmodifiable,
                ..spec.clone()
            };
            specs.push(validate::object_spec(&self.config, spec)?);
        }
        let group = if specs.len() > 1 { self.allocate_id() } else { 0 };
        let mut events = Vec::new();
        let mut placed = Vec::with_capacity(specs.len());
        for (index, spec) in specs.into_iter().enumerate() {
            let id = self.allocate_id();
            let scripted = item.scripted_members.contains(&(index as u32));
            let mut object =
                Object::new(id, owner.clone(), ObjectSpec { link_group: group, ..spec });
            object.origin = Some(item.origin());
            // The host compiles the script and reports whether it reacts to touch.
            object.scripted = scripted;
            placed.push((index as u32, id));
            self.objects.insert(id, object.clone());
            events.push(Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor }));
        }
        for (member, key) in scripts {
            if let Some(&(_, to)) = placed.iter().find(|(index, _)| *index == member) {
                events.push(Event::new(
                    Audience::Host,
                    EventKind::ScriptCopied { from: key, to, moved: moves },
                ));
            }
        }
        if moves {
            self.inventories.remove(&item_id);
            events.push(Event::new(
                Audience::Only(actor),
                EventKind::InventoryRemoved { id: item_id },
            ));
        }
        events.push(super::ack(actor));
        Ok(events)
    }

    pub(super) fn inventory_rename(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        name: String,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        let name = validate::display_name(&name, self.config.limits.max_name_chars)?;
        let item = self
            .inventories
            .get_mut(&item_id)
            .filter(|item| item.owner == owner)
            .ok_or_else(|| no_item(item_id))?;
        if item.creator != owner && !item.modify {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow changes".to_owned(),
            ));
        }
        item.name = name;
        let item = item.clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item.clone())),
        ];
        if item.worn_at.is_some() {
            // Others see the name of what is worn.
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }

    pub(super) fn inventory_give(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        avatar_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let giver = self.actor(actor)?.user_id.clone();
        let item = self
            .inventories
            .get(&item_id)
            .filter(|item| item.owner == giver)
            .ok_or_else(|| no_item(item_id))?;
        if item.worn_at.is_some() {
            return Err(take_off_first());
        }
        let recipient = self
            .avatar(avatar_id)
            .ok_or_else(|| WorldError::NotFound(format!("avatar {avatar_id}")))?
            .user_id
            .clone();
        if recipient == giver {
            return Err(WorldError::InvalidArgument("cannot give an item to yourself".to_owned()));
        }
        // The flags bind everyone but the creator (SPEC 19.4).
        let bound = item.creator != giver;
        if bound && !item.transfer {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow giving it away".to_owned(),
            ));
        }
        if self.inventory(&recipient).len() >= self.config.limits.max_inventory_items {
            return Err(WorldError::LimitExceeded(format!(
                "the recipient's inventory already holds {} items",
                self.config.limits.max_inventory_items
            )));
        }
        let mut events = vec![super::ack(actor)];
        let given = if bound && !item.copy {
            // One of a kind: it moves.
            let item = self.inventories.get_mut(&item_id).expect("checked above");
            item.owner = recipient;
            item.fit_position = Vec3::ZERO;
            item.fit_rotation = Quat::IDENTITY;
            item.fit_scale = Vec3::ONE;
            events.push(Event::new(
                Audience::Only(actor),
                EventKind::InventoryRemoved { id: item_id },
            ));
            item.clone()
        } else {
            // The fit is the wearer's: a copy starts unfitted.
            let copy = InventoryItem {
                owner: recipient,
                fit_position: Vec3::ZERO,
                fit_rotation: Quat::IDENTITY,
                fit_scale: Vec3::ONE,
                ..item.clone()
            };
            let sources = script_keys_of(item);
            let id = self.allocate_id();
            // The copy's scripts are copies: its first member keeps the copy's id, the others get keys of their own.
            let mut copy = InventoryItem {
                id,
                touchable: false,
                touchable_members: Vec::new(),
                script_keys: Vec::new(),
                ..copy
            };
            for (member, from) in sources {
                let to = if member == 0 { id } else { self.allocate_id() };
                if member != 0 {
                    copy.script_keys.push((member, to));
                }
                events.push(Event::new(
                    Audience::Host,
                    EventKind::ScriptCopied { from, to, moved: false },
                ));
            }
            self.inventories.insert(id, copy.clone());
            copy
        };
        events.push(Event::new(Audience::Only(avatar_id), EventKind::InventoryUpdated(given)));
        Ok(events)
    }

    pub(super) fn inventory_set_flags(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        copy: bool,
        transfer: bool,
        modify: bool,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        let item = self
            .inventories
            .get_mut(&item_id)
            .filter(|item| item.owner == owner)
            .ok_or_else(|| no_item(item_id))?;
        if item.creator != owner {
            return Err(WorldError::PermissionDenied(
                "only the creator of an item may change its flags".to_owned(),
            ));
        }
        item.copy = copy;
        item.transfer = transfer;
        item.modify = modify;
        let item = item.clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item.clone())),
        ];
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }

    pub(super) fn inventory_delete(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        if !self.inventories.get(&item_id).is_some_and(|item| item.owner == owner) {
            return Err(no_item(item_id));
        }
        let stopped = self.stop_worn_script(actor, item_id);
        let item = self.inventories.remove(&item_id).expect("checked above");
        let mut events: Vec<Event> = stopped.into_iter().collect();
        events.push(super::ack(actor));
        events.push(Event::new(Audience::Only(actor), EventKind::InventoryRemoved { id: item_id }));
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4).
impl Draft<'_> {
    /// `World::worn_by` in a draft: a read of all items.
    fn worn_by(&self, user: &UserId) -> Vec<InventoryItem> {
        self.items().filter(|item| &item.owner == user && item.worn_at.is_some()).cloned().collect()
    }

    /// `World::worn_changed` in a draft: sees the command's own item writes.
    #[must_use]
    pub(super) fn worn_changed(&mut self, user: &UserId) -> Option<Event> {
        let worn = self.worn_by(user);
        let id = self.avatar_of_user(user)?.id;
        let presence = self.presence_mut(id).expect("found above");
        presence.avatar.worn = worn.clone();
        Some(Event::new(
            Audience::All,
            EventKind::AvatarWorn { avatar: presence.avatar.id, items: worn },
        ))
    }

    /// `World::clear_worn` in a draft.
    pub(super) fn clear_worn(&mut self, avatar: EntityId) -> Vec<Event> {
        let Some(wearer) = self.avatar(avatar).cloned() else { return Vec::new() };
        let user = wearer.user_id.clone();
        let running: Vec<EntityId> = self
            .items()
            .filter(|item| item.owner == user && self.worn_script_runs(item.id))
            .map(|item| item.id)
            .collect();
        let worn: Vec<EntityId> = self
            .items()
            .filter(|item| item.owner == user && item.worn_at.is_some())
            .map(|item| item.id)
            .collect();
        if worn.is_empty() {
            return Vec::new();
        }
        for id in worn {
            let item = self.item_mut(id).expect("listed above");
            item.worn_at = None;
            item.touchable = false;
        }
        let mut events: Vec<Event> = running
            .into_iter()
            .map(|item| {
                Event::new(
                    Audience::Host,
                    EventKind::WornScriptStopped { item, wearer: Box::new(wearer.clone()) },
                )
            })
            .collect();
        events.push(Event::new(Audience::All, EventKind::AvatarWorn { avatar, items: Vec::new() }));
        events
    }

    /// The number of items `user` holds. A read of all items.
    fn item_count(&self, user: &UserId) -> usize {
        self.items().filter(|item| &item.owner == user).count()
    }

    /// `World::stop_worn_script` in a draft.
    fn stop_worn_script(&mut self, actor: EntityId, item_id: EntityId) -> Option<Event> {
        if !self.worn_script_runs(item_id) {
            return None;
        }
        self.item_mut(item_id).expect("runs, so exists").touchable = false;
        let wearer = self.avatar(actor)?.clone();
        Some(Event::new(
            Audience::Host,
            EventKind::WornScriptStopped { item: item_id, wearer: Box::new(wearer) },
        ))
    }

    /// `World::worn_events` in a draft.
    fn worn_events(&mut self, actor: EntityId, item_id: EntityId) -> Vec<Event> {
        let user = self.avatar(actor).expect("actor is present").user_id.clone();
        let item = self.item(item_id).expect("the item exists").clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)),
        ];
        events.extend(self.worn_changed(&user));
        events
    }

    pub(super) fn inventory_wear(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        point: AttachPoint,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        let item =
            self.item(item_id).filter(|item| item.owner == user).ok_or_else(|| no_item(item_id))?;
        if item.worn_at.is_some() {
            return Err(WorldError::InvalidArgument("the item is already worn".to_owned()));
        }
        let worn = self.worn_by(&user);
        if worn.iter().any(|w| w.worn_at == Some(point)) {
            return Err(WorldError::InvalidArgument(format!("{point:?} is already taken")));
        }
        let max = self.config().limits.max_worn_items;
        if worn.len() >= max {
            return Err(WorldError::LimitExceeded(format!("an avatar wears at most {max} items")));
        }
        self.item_mut(item_id).expect("checked above").worn_at = Some(point);
        let runs = self.worn_script_runs(item_id);
        // Worn scripts count towards the limit (SPEC 19.6); this one now does.
        // A refusal drops the draft, and with it the write above.
        let max = self.config().limits.max_scripted_objects;
        if runs && self.scripted_count() > max {
            return Err(WorldError::LimitExceeded(format!("the world already runs {max} scripts")));
        }
        let mut events = self.worn_events(actor, item_id);
        if runs {
            let wearer = self.actor(actor)?.clone();
            events.push(Event::new(
                Audience::Host,
                EventKind::WornScriptStarted { item: item_id, wearer: Box::new(wearer) },
            ));
        }
        Ok(events)
    }

    pub(super) fn inventory_take_off(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        self.item_mut(item_id)
            .filter(|item| item.owner == user && item.worn_at.is_some())
            .ok_or_else(|| WorldError::NotFound(format!("worn item {item_id}")))?;
        let stopped = self.stop_worn_script(actor, item_id);
        self.item_mut(item_id).expect("checked above").worn_at = None;
        let mut events: Vec<Event> = stopped.into_iter().collect();
        events.extend(self.worn_events(actor, item_id));
        Ok(events)
    }

    pub(super) fn inventory_fit(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        position: Vec3,
        rotation: Quat,
        scale: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        if !self.item(item_id).is_some_and(|item| item.owner == user && item.worn_at.is_some()) {
            return Err(WorldError::NotFound(format!("worn item {item_id}")));
        }
        let limits = &self.config().limits;
        validate::finite_vec(position, "position")?;
        validate::finite_quat(rotation, "rotation")?;
        validate::finite_vec(scale, "scale")?;
        let max = limits.max_fit_offset;
        for (axis, value) in [("x", position.x), ("y", position.y), ("z", position.z)] {
            if value.abs() > max {
                return Err(validate::invalid(format!(
                    "position {axis} = {value} is outside -{max}..{max} m"
                )));
            }
        }
        for (axis, value) in [("x", scale.x), ("y", scale.y), ("z", scale.z)] {
            if !(limits.min_scale..=limits.max_scale).contains(&value) {
                return Err(validate::invalid(format!(
                    "scale {axis} = {value} is outside {}..{} m",
                    limits.min_scale, limits.max_scale
                )));
            }
        }
        let item = self.item_mut(item_id).expect("checked above");
        item.fit_position = position;
        item.fit_rotation = validate::normalize_rotation(rotation);
        item.fit_scale = scale;
        Ok(self.worn_events(actor, item_id))
    }

    pub(super) fn inventory_request(&self, actor: EntityId) -> Result<Vec<Event>, WorldError> {
        let user = self.actor(actor)?.user_id.clone();
        let items = self.items().filter(|item| item.owner == user).cloned().collect();
        Ok(vec![Event::new(Audience::Only(actor), EventKind::InventoryList(items))])
    }

    /// `World::inventory_take` in a draft: reads the object, the objects as a
    /// whole if it is linked (its group), the items as a whole (the taker's
    /// count), and the id counter.
    pub(super) fn inventory_take(
        &mut self,
        actor: EntityId,
        object_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let taker = self.actor(actor)?.clone();
        if self.object(object_id).is_none() {
            return Err(not_found(object_id));
        }
        let members = self.group_of(object_id);
        let member = |d: &Self, id: &EntityId| -> Object {
            d.object(*id).expect("a member of the group").clone()
        };
        let objects: Vec<Object> = members.iter().map(|m| member(self, m)).collect();
        for object in &objects {
            may_take(&taker, object)?;
        }
        let limits = self.config().limits.clone();
        if members.len() > limits.max_item_objects {
            return Err(WorldError::LimitExceeded(format!(
                "an item holds at most {} objects",
                limits.max_item_objects
            )));
        }
        if self.item_count(&taker.user_id) >= limits.max_inventory_items {
            return Err(WorldError::LimitExceeded(format!(
                "the inventory already holds {} items",
                limits.max_inventory_items
            )));
        }

        let first = &objects[0];
        let origin = first.effective_origin();
        if objects.iter().any(|m| m.effective_origin() != origin) {
            return Err(WorldError::InvalidArgument(
                "the group has different creators or permissions; unlink it and take each item separately".to_owned(),
            ));
        }
        let name = {
            let name = first.spec.name.trim();
            let name = if name.is_empty() { "Object" } else { name };
            validate::truncate_chars(name, limits.max_name_chars)
        };
        let centroid = objects.iter().map(|m| m.spec.position).sum::<Vec3>() / members.len() as f32;
        // Each member keeps its place in the group; its script, if any, is kept
        // with it (SPEC 19.6.1).
        let specs: Vec<ObjectSpec> = objects
            .iter()
            .map(|m| ObjectSpec {
                position: m.spec.position - centroid,
                link_group: 0,
                ..m.spec.clone()
            })
            .collect();
        let scripted_members: Vec<u32> =
            objects.iter().enumerate().filter(|(_, m)| m.scripted).map(|(i, _)| i as u32).collect();

        let id = self.alloc_id();
        let mut events = Vec::new();
        // Member 0 keeps the item's id as the key of its script; the others get keys of their own.
        let mut script_keys = Vec::new();
        for &index in &scripted_members {
            let key = if index == 0 {
                id
            } else {
                let key = self.alloc_id();
                script_keys.push((index, key));
                key
            };
            events.push(Event::new(
                Audience::Host,
                EventKind::ScriptCopied { from: members[index as usize], to: key, moved: true },
            ));
        }
        for member in members {
            self.remove_object(member);
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectDeleted { id: member, by: actor },
            ));
            events.extend(self.seat_changed(member));
        }
        let (creator, copy, transfer, modify) = origin.item_terms();
        let item = InventoryItem {
            id,
            owner: taker.user_id,
            creator,
            name,
            objects: specs,
            copy,
            transfer,
            modify,
            worn_at: None,
            fit_position: Vec3::ZERO,
            fit_rotation: Quat::IDENTITY,
            fit_scale: Vec3::ONE,
            run_while_worn: true,
            scripted: !scripted_members.is_empty(),
            touchable: false,
            script_keys,
            scripted_members,
            touchable_members: Vec::new(),
        };
        self.insert_item(id, item.clone());
        events.push(super::ack(actor));
        events.push(Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)));
        Ok(events)
    }

    /// `World::inventory_place` in a draft: reads the item, the objects as a
    /// whole (their count), all objects and items if the item has scripts
    /// (`scripted_count`), and the id counter.
    pub(super) fn inventory_place(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        position: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let placer = self.actor(actor)?;
        if placer.role < Role::Builder {
            return Err(WorldError::PermissionDenied("visitors cannot build".to_owned()));
        }
        let user = placer.user_id.clone();
        validate::finite_vec(position, "position")?;
        let item = self
            .item(item_id)
            .filter(|item| item.owner == user)
            .ok_or_else(|| no_item(item_id))?
            .clone();
        // The flags bind everyone but the creator (SPEC 19.4).
        let bound = item.creator != user;
        // Without modify, the placed objects stay the creator's, and locked so that
        // the placer (a builder, not their owner) cannot edit them (SPEC 19.4).
        let unmodifiable = bound && !item.modify;
        let owner = if unmodifiable { item.creator.clone() } else { user };
        let moves = bound && !item.copy;
        if moves && item.worn_at.is_some() {
            return Err(take_off_first());
        }
        let max = self.config().limits.max_objects;
        if self.object_count() + item.objects.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} objects"
            )));
        }
        // Each scripted member gives its object a script (SPEC 19.6.1).
        let scripts = script_keys_of(&item);
        let max = self.config().limits.max_scripted_objects;
        if !scripts.is_empty() && self.scripted_count() + scripts.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} scripted objects"
            )));
        }
        let mut specs = Vec::with_capacity(item.objects.len());
        for spec in &item.objects {
            let spec = ObjectSpec {
                position: spec.position + position,
                link_group: 0,
                locked: spec.locked || unmodifiable,
                ..spec.clone()
            };
            specs.push(validate::object_spec(self.config(), spec)?);
        }
        let group = if specs.len() > 1 { self.alloc_id() } else { 0 };
        let mut events = Vec::new();
        let mut placed = Vec::with_capacity(specs.len());
        for (index, spec) in specs.into_iter().enumerate() {
            let id = self.alloc_id();
            let scripted = item.scripted_members.contains(&(index as u32));
            let mut object =
                Object::new(id, owner.clone(), ObjectSpec { link_group: group, ..spec });
            object.origin = Some(item.origin());
            // The host compiles the script and reports whether it reacts to touch.
            object.scripted = scripted;
            placed.push((index as u32, id));
            self.insert_object(id, object.clone());
            events.push(Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor }));
        }
        for (member, key) in scripts {
            if let Some(&(_, to)) = placed.iter().find(|(index, _)| *index == member) {
                events.push(Event::new(
                    Audience::Host,
                    EventKind::ScriptCopied { from: key, to, moved: moves },
                ));
            }
        }
        if moves {
            self.remove_item(item_id);
            events.push(Event::new(
                Audience::Only(actor),
                EventKind::InventoryRemoved { id: item_id },
            ));
        }
        events.push(super::ack(actor));
        Ok(events)
    }

    pub(super) fn inventory_rename(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        name: String,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        let name = validate::display_name(&name, self.config().limits.max_name_chars)?;
        let item = self
            .item_mut(item_id)
            .filter(|item| item.owner == owner)
            .ok_or_else(|| no_item(item_id))?;
        if item.creator != owner && !item.modify {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow changes".to_owned(),
            ));
        }
        item.name = name;
        let item = item.clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item.clone())),
        ];
        if item.worn_at.is_some() {
            // Others see the name of what is worn.
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }

    /// `World::inventory_give` in a draft: reads the item, the recipient, the
    /// items as a whole (the recipient's count), and for a copy the id
    /// counter.
    pub(super) fn inventory_give(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        avatar_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let giver = self.actor(actor)?.user_id.clone();
        let item = self
            .item(item_id)
            .filter(|item| item.owner == giver)
            .ok_or_else(|| no_item(item_id))?
            .clone();
        if item.worn_at.is_some() {
            return Err(take_off_first());
        }
        let recipient = self
            .avatar(avatar_id)
            .ok_or_else(|| WorldError::NotFound(format!("avatar {avatar_id}")))?
            .user_id
            .clone();
        if recipient == giver {
            return Err(WorldError::InvalidArgument("cannot give an item to yourself".to_owned()));
        }
        // The flags bind everyone but the creator (SPEC 19.4).
        let bound = item.creator != giver;
        if bound && !item.transfer {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow giving it away".to_owned(),
            ));
        }
        let max = self.config().limits.max_inventory_items;
        if self.item_count(&recipient) >= max {
            return Err(WorldError::LimitExceeded(format!(
                "the recipient's inventory already holds {max} items"
            )));
        }
        let mut events = vec![super::ack(actor)];
        let given = if bound && !item.copy {
            // One of a kind: it moves.
            let item = self.item_mut(item_id).expect("checked above");
            item.owner = recipient;
            item.fit_position = Vec3::ZERO;
            item.fit_rotation = Quat::IDENTITY;
            item.fit_scale = Vec3::ONE;
            let item = item.clone();
            events.push(Event::new(
                Audience::Only(actor),
                EventKind::InventoryRemoved { id: item_id },
            ));
            item
        } else {
            let sources = script_keys_of(&item);
            let id = self.alloc_id();
            // The fit is the wearer's: a copy starts unfitted. The copy's
            // scripts are copies: its first member keeps the copy's id, the
            // others get keys of their own.
            let mut copy = InventoryItem {
                id,
                owner: recipient,
                fit_position: Vec3::ZERO,
                fit_rotation: Quat::IDENTITY,
                fit_scale: Vec3::ONE,
                touchable: false,
                touchable_members: Vec::new(),
                script_keys: Vec::new(),
                ..item
            };
            for (member, from) in sources {
                let to = if member == 0 { id } else { self.alloc_id() };
                if member != 0 {
                    copy.script_keys.push((member, to));
                }
                events.push(Event::new(
                    Audience::Host,
                    EventKind::ScriptCopied { from, to, moved: false },
                ));
            }
            self.insert_item(id, copy.clone());
            copy
        };
        events.push(Event::new(Audience::Only(avatar_id), EventKind::InventoryUpdated(given)));
        Ok(events)
    }

    pub(super) fn inventory_set_flags(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        copy: bool,
        transfer: bool,
        modify: bool,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        let item = self
            .item_mut(item_id)
            .filter(|item| item.owner == owner)
            .ok_or_else(|| no_item(item_id))?;
        if item.creator != owner {
            return Err(WorldError::PermissionDenied(
                "only the creator of an item may change its flags".to_owned(),
            ));
        }
        item.copy = copy;
        item.transfer = transfer;
        item.modify = modify;
        let item = item.clone();
        let mut events = vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item.clone())),
        ];
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }

    pub(super) fn inventory_delete(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let owner = self.actor(actor)?.user_id.clone();
        if !self.item(item_id).is_some_and(|item| item.owner == owner) {
            return Err(no_item(item_id));
        }
        let stopped = self.stop_worn_script(actor, item_id);
        let item = self.remove_item(item_id).expect("checked above");
        let mut events: Vec<Event> = stopped.into_iter().collect();
        events.push(super::ack(actor));
        events.push(Event::new(Audience::Only(actor), EventKind::InventoryRemoved { id: item_id }));
        if item.worn_at.is_some() {
            events.extend(self.worn_changed(&owner));
        }
        Ok(events)
    }

    /// `World::item_run_while_worn` in a draft. The write is not undone on
    /// refusal: a refusal drops the draft.
    pub(super) fn item_run_while_worn(
        &mut self,
        actor: EntityId,
        item_id: EntityId,
        run_while_worn: bool,
    ) -> Result<Vec<Event>, WorldError> {
        // As `World::script_item`: the actor's item, if the actor may change
        // its script.
        let user = self.actor(actor)?.user_id.clone();
        let item =
            self.item(item_id).filter(|item| item.owner == user).ok_or_else(|| no_item(item_id))?;
        if item.creator != user && !item.modify {
            return Err(WorldError::PermissionDenied(
                "the creator of the item does not allow changes".to_owned(),
            ));
        }
        let owner = item.owner.clone();
        let was_running = self.worn_script_runs(item_id);
        self.item_mut(item_id).expect("checked above").run_while_worn = run_while_worn;
        let running = self.worn_script_runs(item_id);
        if running && !was_running {
            // The count already includes this item's scripts.
            let max = self.config().limits.max_scripted_objects;
            if self.scripted_count() > max {
                return Err(WorldError::LimitExceeded(format!(
                    "the world already runs {max} scripts"
                )));
            }
        }
        let wearer = self.actor(actor)?.clone();
        let mut events = Vec::new();
        if was_running && !running {
            self.item_mut(item_id).expect("checked above").touchable = false;
            events.push(Event::new(
                Audience::Host,
                EventKind::WornScriptStopped { item: item_id, wearer: Box::new(wearer.clone()) },
            ));
        }
        let item = self.item(item_id).expect("checked above").clone();
        events.push(super::ack(actor));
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
}

/// The scripts of an item (SPEC 19.6.1): each scripted member's index and the key its script is kept under.
pub(super) fn script_keys_of(item: &InventoryItem) -> Vec<(u32, EntityId)> {
    item.scripted_members
        .iter()
        .filter_map(|&member| {
            if member == 0 {
                return Some((member, item.id));
            }
            item.script_keys.iter().find(|(m, _)| *m == member).map(|&(m, key)| (m, key))
        })
        .collect()
}
