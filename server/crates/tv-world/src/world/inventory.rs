//! The inventory: taking objects into it, placing items from it, renaming and
//! deleting them (SPEC 19.3).

use glam::Vec3;

use super::World;
use super::objects::{may_take, not_found};
use super::validate;
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{EntityId, InventoryItem, Object, ObjectSpec, Role, UserId};

fn no_item(id: EntityId) -> WorldError {
    WorldError::NotFound(format!("inventory item {id}"))
}

impl World {
    /// Host: gives the world the items loaded from storage. Call once,
    /// right after [`World::new`], before any avatar joins. The items replace
    /// any held so far, and the id counter is moved above every item id.
    pub fn load_inventories(&mut self, items: Vec<InventoryItem>) {
        self.inventories = items.into_iter().map(|item| (item.id, item)).collect();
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
        if members.iter().any(|member| self.objects[member].scripted) {
            return Err(WorldError::InvalidArgument(
                "scripted objects cannot be taken yet".to_owned(),
            ));
        }
        let limits = &self.config.limits;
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
        let creator = first.owner.clone();
        let name = {
            let name = first.spec.name.trim();
            let name = if name.is_empty() { "Object" } else { name };
            validate::truncate_chars(name, limits.max_name_chars)
        };
        let centroid = members.iter().map(|m| self.objects[m].spec.position).sum::<Vec3>()
            / members.len() as f32;
        let objects = members
            .iter()
            .map(|m| {
                let spec = &self.objects[m].spec;
                ObjectSpec { position: spec.position - centroid, link_group: 0, ..spec.clone() }
            })
            .collect();

        let mut events = Vec::new();
        for member in members {
            self.objects.remove(&member);
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectDeleted { id: member, by: actor },
            ));
            events.extend(self.seat_changed(member));
        }
        let id = self.allocate_id();
        let item = InventoryItem {
            id,
            owner: taker.user_id,
            creator,
            name,
            objects,
            copy: true,
            transfer: true,
            modify: true,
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
            .ok_or_else(|| no_item(item_id))?;
        // The flags bind everyone but the creator (SPEC 19.4).
        let bound = item.creator != user;
        // Without modify, the placed objects stay the creator's, and locked so that
        // the placer (a builder, not their owner) cannot edit them (SPEC 19.4).
        let unmodifiable = bound && !item.modify;
        let owner = if unmodifiable { item.creator.clone() } else { user };
        let moves = bound && !item.copy;
        let max = self.config.limits.max_objects;
        if self.objects.len() + item.objects.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} objects"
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
        for spec in specs {
            let id = self.allocate_id();
            let object = Object::new(id, owner.clone(), ObjectSpec { link_group: group, ..spec });
            self.objects.insert(id, object.clone());
            events.push(Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor }));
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
        Ok(vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)),
        ])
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
            events.push(Event::new(
                Audience::Only(actor),
                EventKind::InventoryRemoved { id: item_id },
            ));
            item.clone()
        } else {
            let copy = InventoryItem { owner: recipient, ..item.clone() };
            let id = self.allocate_id();
            let copy = InventoryItem { id, ..copy };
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
        Ok(vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryUpdated(item)),
        ])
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
        self.inventories.remove(&item_id);
        Ok(vec![
            super::ack(actor),
            Event::new(Audience::Only(actor), EventKind::InventoryRemoved { id: item_id }),
        ])
    }
}
