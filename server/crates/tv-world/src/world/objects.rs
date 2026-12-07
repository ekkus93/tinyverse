//! Creating, editing and deleting objects, and who may do so.

use super::World;
use super::draft::Draft;
use super::validate;
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{Avatar, EntityId, Object, ObjectOrigin, ObjectPatch, ObjectSpec, Role};
use glam::Vec3;

fn denied(message: &str) -> WorldError {
    WorldError::PermissionDenied(message.to_owned())
}

/// May `actor` edit or delete `object` at all? Also the rule for reading and
/// setting its script.
pub(super) fn may_edit(actor: &Avatar, object: &Object) -> Result<(), WorldError> {
    match actor.role {
        Role::Visitor => Err(denied("visitors cannot change objects")),
        Role::Owner => Ok(()),
        Role::Builder => {
            let origin = object.effective_origin();
            if !origin.modify && origin.creator != actor.user_id {
                Err(denied("the creator of the item does not allow changes"))
            } else if object.owner == actor.user_id || !object.spec.locked {
                Ok(())
            } else {
                Err(denied("the object is locked by its owner"))
            }
        }
    }
}

/// May `actor` take `object` into their inventory? Only its creator or a
/// world owner; editing rights are not enough (SPEC 19.3). Visitors never.
pub(super) fn may_take(actor: &Avatar, object: &Object) -> Result<(), WorldError> {
    match actor.role {
        Role::Visitor => Err(denied("visitors cannot take objects")),
        Role::Owner => Ok(()),
        Role::Builder if object.owner == actor.user_id => Ok(()),
        Role::Builder => Err(denied("only the creator of an object or a world owner may take it")),
    }
}

/// May `actor` change the `locked` flag of `object`?
fn may_lock(actor: &Avatar, object: &Object) -> Result<(), WorldError> {
    if actor.role == Role::Owner || object.owner == actor.user_id {
        Ok(())
    } else {
        Err(denied("only the object's owner or a world owner may lock or unlock it"))
    }
}

pub(super) fn not_found(id: EntityId) -> WorldError {
    WorldError::NotFound(format!("object {id}"))
}

/// `old` with the changes of `patch`. A patch cannot set the mesh (SPEC 22)
/// or the link group: they are kept. The picture can be set (SPEC 21.2).
fn merge_patch(old: &ObjectSpec, patch: ObjectPatch) -> ObjectSpec {
    ObjectSpec {
        mesh: old.mesh.clone(),
        texture: patch.texture.unwrap_or_else(|| old.texture.clone()),
        name: patch.name.unwrap_or_else(|| old.name.clone()),
        shape: patch.shape.unwrap_or(old.shape),
        position: patch.position.unwrap_or(old.position),
        rotation: patch.rotation.unwrap_or(old.rotation),
        scale: patch.scale.unwrap_or(old.scale),
        color: patch.color.unwrap_or(old.color),
        material: patch.material.unwrap_or(old.material),
        solid: patch.solid.unwrap_or(old.solid),
        locked: patch.locked.unwrap_or(old.locked),
        text: patch.text.unwrap_or_else(|| old.text.clone()),
        seat: patch.seat.unwrap_or(old.seat),
        water: patch.water.unwrap_or(old.water),
        link_group: old.link_group,
    }
}

/// The refusal of a guarded delete whose group is no longer `expected`.
fn group_changed(id: EntityId, members: usize, expected: usize) -> WorldError {
    WorldError::InvalidArgument(format!(
        "object {id} is now in a group of {members} (expected {expected}); it was changed since, so nothing was deleted"
    ))
}

fn object_limit(max: usize) -> WorldError {
    WorldError::LimitExceeded(format!("the world already holds {max} objects"))
}

impl World {
    pub(super) fn object_create(
        &mut self,
        actor: EntityId,
        spec: ObjectSpec,
    ) -> Result<Vec<Event>, WorldError> {
        let creator = self.actor(actor)?;
        if creator.role < Role::Builder {
            return Err(denied("visitors cannot build"));
        }
        let owner = creator.user_id.clone();
        // Groups are made with ObjectLink only.
        let spec = validate::object_spec(&self.config, ObjectSpec { link_group: 0, ..spec })?;
        let max = self.config.limits.max_objects;
        if self.objects.len() >= max {
            return Err(object_limit(max));
        }
        let id = self.allocate_id();
        let mut object = Object::new(id, owner.clone(), spec);
        object.origin = Some(ObjectOrigin::unrestricted(owner));
        self.objects.insert(id, object.clone());
        Ok(vec![Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor })])
    }

    pub(super) fn object_update(
        &mut self,
        actor: EntityId,
        id: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        if patch.locked.is_some_and(|locked| locked != object.spec.locked) {
            may_lock(editor, object)?;
        }

        self.apply_patch(id, patch, actor)
    }

    /// Merges `patch` into the object, validates the result and stores it,
    /// leaving its script flags as they are. Shared by `ObjectUpdate` and
    /// script changes; the caller has checked permissions.
    pub(super) fn apply_patch(
        &mut self,
        id: EntityId,
        patch: ObjectPatch,
        by: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        let spec = validate::object_spec(&self.config, merge_patch(&object.spec, patch))?;

        let mut object = self.objects.get_mut(&id).ok_or_else(|| not_found(id))?;
        object.spec = spec;
        let mut events = vec![Event::new(
            Audience::All,
            EventKind::ObjectUpdated { object: object.clone(), by },
        )];
        // Puts it back into the collision grid before anything else reads the world.
        drop(object);
        // Whoever sits on it moves with it, or stands up.
        events.extend(self.seat_changed(id));
        Ok(events)
    }

    pub(super) fn object_delete(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        let members = self.group_of(id);
        for member in &members {
            may_edit(editor, &self.objects[member])?;
        }
        Ok(self.remove_members(actor, members))
    }

    /// `ObjectDelete` that removes nothing unless the group is exactly
    /// `expected`: undo and redo name what they recorded, so a member linked
    /// in or out by someone else since is never deleted by accident.
    pub(super) fn object_delete_guarded(
        &mut self,
        actor: EntityId,
        id: EntityId,
        expected: Vec<EntityId>,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let mut expected = expected;
        expected.sort_unstable();
        expected.dedup();
        if !expected.contains(&id) {
            return Err(WorldError::InvalidArgument(format!(
                "the expected members must include object {id}"
            )));
        }
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        let mut members = self.group_of(id);
        members.sort_unstable();
        if members != expected {
            return Err(group_changed(id, members.len(), expected.len()));
        }
        for member in &members {
            may_edit(editor, &self.objects[member])?;
        }
        Ok(self.remove_members(actor, members))
    }

    /// Removes checked members and announces each; whoever sat on one stands up.
    fn remove_members(&mut self, actor: EntityId, members: Vec<EntityId>) -> Vec<Event> {
        let mut events = Vec::new();
        for member in members {
            self.objects.remove(&member);
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectDeleted { id: member, by: actor },
            ));
            // Whoever sat on it stands up where it was.
            events.extend(self.seat_changed(member));
        }
        events
    }

    /// The ids of the object's linked group, or just the object if it is not
    /// linked. Sorted; `id` is included when it exists.
    pub(super) fn group_of(&self, id: EntityId) -> Vec<EntityId> {
        let Some(object) = self.objects.get(&id) else {
            return Vec::new();
        };
        let group = object.spec.link_group;
        if group == 0 {
            return vec![id];
        }
        self.objects
            .values()
            .filter(|other| other.spec.link_group == group)
            .map(|other| other.id)
            .collect()
    }

    pub(super) fn object_link(
        &mut self,
        actor: EntityId,
        ids: Vec<EntityId>,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?.clone();
        let mut ids = ids;
        ids.sort_unstable();
        ids.dedup();
        if ids.len() < 2 {
            return Err(WorldError::InvalidArgument(
                "linking needs at least two objects".to_owned(),
            ));
        }
        for &id in &ids {
            let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
            may_edit(&editor, object)?;
        }
        // Groups that lose members here: a group left with one object is
        // unlinked, so the last object does not keep a group of its own.
        let mut left: Vec<EntityId> = Vec::new();
        for &id in &ids {
            let old = self.objects[&id].spec.link_group;
            if old != 0 && !left.contains(&old) {
                left.push(old);
            }
        }
        // The member left alone changes too, so the actor must be able to edit it.
        // Check everything before allocating or mutating: a refusal changes nothing.
        let mut leftovers: Vec<EntityId> = Vec::new();
        for old in left {
            let rest: Vec<EntityId> = self
                .objects
                .values()
                .filter(|o| o.spec.link_group == old && !ids.contains(&o.id))
                .map(|o| o.id)
                .collect();
            if rest.len() == 1 {
                may_edit(&editor, &self.objects[&rest[0]])?;
                leftovers.push(rest[0]);
            }
        }
        let group = self.allocate_id();
        let mut changed: Vec<EntityId> = ids.clone();
        for id in leftovers {
            changed.push(id);
            self.objects.get_mut(&id).expect("listed above").spec.link_group = 0;
        }
        for &id in &ids {
            self.objects.get_mut(&id).expect("checked above").spec.link_group = group;
        }
        changed.sort_unstable();
        changed.dedup();
        Ok(changed
            .into_iter()
            .map(|id| {
                let object = self.objects[&id].clone();
                Event::new(Audience::All, EventKind::ObjectUpdated { object, by: actor })
            })
            .collect())
    }

    pub(super) fn object_unlink(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?.clone();
        let object = self.objects.get(&id).ok_or_else(|| not_found(id))?;
        may_edit(&editor, object)?;
        let members = self.group_of(id);
        if self.objects[&id].spec.link_group == 0 {
            return Ok(Vec::new());
        }
        for member in &members {
            may_edit(&editor, &self.objects[member])?;
        }
        let mut events = Vec::new();
        for member in members {
            let mut object = self.objects.get_mut(&member).expect("listed above");
            object.spec.link_group = 0;
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectUpdated { object: object.clone(), by: actor },
            ));
        }
        Ok(events)
    }

    pub(super) fn object_duplicate(
        &mut self,
        actor: EntityId,
        id: EntityId,
        offset: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let creator = self.actor(actor)?;
        if creator.role < Role::Builder {
            return Err(denied("visitors cannot build"));
        }
        let owner = creator.user_id.clone();
        let members = self.group_of(id);
        if members.is_empty() {
            return Err(not_found(id));
        }
        // Refusals must not allocate ids, mutate the world or emit a partial group.
        let specs: Vec<_> = members
            .iter()
            .map(|member| {
                let object = &self.objects[member];
                let origin = object.effective_origin();
                let bound = origin.creator != owner;
                if bound && !origin.copy {
                    return Err(denied("the creator of an item does not allow copying it"));
                }
                let unmodifiable = bound && !origin.modify;
                let source = object.spec.clone();
                let spec = validate::object_spec(
                    &self.config,
                    ObjectSpec {
                        position: source.position + offset,
                        link_group: 0,
                        locked: source.locked || unmodifiable,
                        ..source
                    },
                )?;
                // Who owns the copy decides who may take it (`may_take`). Without modify it goes to the
                // creator, as placing does. Without transfer it stays with the object's owner: otherwise
                // a third builder could copy someone's no-transfer object and take the copy (SPEC 19.4).
                let copy_owner = if unmodifiable {
                    origin.creator.clone()
                } else if bound && !origin.transfer {
                    object.owner.clone()
                } else {
                    owner.clone()
                };
                Ok((spec, origin, copy_owner))
            })
            .collect::<Result<_, _>>()?;
        let max = self.config.limits.max_objects;
        if self.objects.len() + members.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} objects"
            )));
        }
        let linked = specs.len() > 1;
        let group = if linked { self.allocate_id() } else { 0 };
        let mut events = Vec::new();
        for (spec, origin, copy_owner) in specs {
            let spec = ObjectSpec { link_group: group, ..spec };
            let copy_id = self.allocate_id();
            let mut object = Object::new(copy_id, copy_owner, spec);
            object.origin = Some(origin);
            self.objects.insert(copy_id, object.clone());
            events.push(Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor }));
        }
        Ok(events)
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4).
impl Draft<'_> {
    pub(super) fn object_create(
        &mut self,
        actor: EntityId,
        spec: ObjectSpec,
    ) -> Result<Vec<Event>, WorldError> {
        let creator = self.actor(actor)?;
        if creator.role < Role::Builder {
            return Err(denied("visitors cannot build"));
        }
        let owner = creator.user_id.clone();
        // Groups are made with ObjectLink only.
        let spec = validate::object_spec(self.config(), ObjectSpec { link_group: 0, ..spec })?;
        let max = self.config().limits.max_objects;
        if self.object_count() >= max {
            return Err(object_limit(max));
        }
        let id = self.alloc_id();
        let mut object = Object::new(id, owner.clone(), spec);
        object.origin = Some(ObjectOrigin::unrestricted(owner));
        self.insert_object(id, object.clone());
        Ok(vec![Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor })])
    }

    pub(super) fn object_update(
        &mut self,
        actor: EntityId,
        id: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        if patch.locked.is_some_and(|locked| locked != object.spec.locked) {
            may_lock(editor, object)?;
        }
        self.apply_patch(id, patch, actor)
    }

    /// `World::apply_patch` in a draft.
    pub(super) fn apply_patch(
        &mut self,
        id: EntityId,
        patch: ObjectPatch,
        by: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        let spec = validate::object_spec(self.config(), merge_patch(&object.spec, patch))?;
        let object = self.object_mut(id).ok_or_else(|| not_found(id))?;
        object.spec = spec;
        let mut events = vec![Event::new(
            Audience::All,
            EventKind::ObjectUpdated { object: object.clone(), by },
        )];
        // Whoever sits on it moves with it, or stands up.
        events.extend(self.seat_changed(id));
        Ok(events)
    }

    pub(super) fn object_delete(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        let members = self.group_of(id);
        for member in &members {
            may_edit(editor, self.object(*member).expect("a member of the group"))?;
        }
        Ok(self.remove_members(actor, members))
    }

    pub(super) fn object_delete_guarded(
        &mut self,
        actor: EntityId,
        id: EntityId,
        expected: Vec<EntityId>,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?;
        let mut expected = expected;
        expected.sort_unstable();
        expected.dedup();
        if !expected.contains(&id) {
            return Err(WorldError::InvalidArgument(format!(
                "the expected members must include object {id}"
            )));
        }
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(editor, object)?;
        let mut members = self.group_of(id);
        members.sort_unstable();
        if members != expected {
            return Err(group_changed(id, members.len(), expected.len()));
        }
        for member in &members {
            may_edit(editor, self.object(*member).expect("a member of the group"))?;
        }
        Ok(self.remove_members(actor, members))
    }

    /// `World::remove_members` in a draft.
    fn remove_members(&mut self, actor: EntityId, members: Vec<EntityId>) -> Vec<Event> {
        let mut events = Vec::new();
        for member in members {
            self.remove_object(member);
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectDeleted { id: member, by: actor },
            ));
            // Whoever sat on it stands up where it was.
            events.extend(self.seat_changed(member));
        }
        events
    }

    /// `World::group_of` in a draft: a read of the object, and of all
    /// objects if it is linked.
    pub(super) fn group_of(&self, id: EntityId) -> Vec<EntityId> {
        let Some(object) = self.object(id) else {
            return Vec::new();
        };
        let group = object.spec.link_group;
        if group == 0 {
            return vec![id];
        }
        self.objects()
            .filter(|other| other.spec.link_group == group)
            .map(|other| other.id)
            .collect()
    }

    pub(super) fn object_link(
        &mut self,
        actor: EntityId,
        ids: Vec<EntityId>,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?.clone();
        let mut ids = ids;
        ids.sort_unstable();
        ids.dedup();
        if ids.len() < 2 {
            return Err(WorldError::InvalidArgument(
                "linking needs at least two objects".to_owned(),
            ));
        }
        for &id in &ids {
            let object = self.object(id).ok_or_else(|| not_found(id))?;
            may_edit(&editor, object)?;
        }
        // Groups that lose members here: a group left with one object is
        // unlinked, so the last object does not keep a group of its own.
        let mut left: Vec<EntityId> = Vec::new();
        for &id in &ids {
            let old = self.object(id).expect("checked above").spec.link_group;
            if old != 0 && !left.contains(&old) {
                left.push(old);
            }
        }
        // The member left alone changes too, so the actor must be able to edit it.
        let mut leftovers: Vec<EntityId> = Vec::new();
        for old in left {
            let rest: Vec<EntityId> = self
                .objects()
                .filter(|o| o.spec.link_group == old && !ids.contains(&o.id))
                .map(|o| o.id)
                .collect();
            if rest.len() == 1 {
                may_edit(&editor, self.object(rest[0]).expect("listed above"))?;
                leftovers.push(rest[0]);
            }
        }
        let group = self.alloc_id();
        let mut changed: Vec<EntityId> = ids.clone();
        for id in leftovers {
            changed.push(id);
            self.object_mut(id).expect("listed above").spec.link_group = 0;
        }
        for &id in &ids {
            self.object_mut(id).expect("checked above").spec.link_group = group;
        }
        changed.sort_unstable();
        changed.dedup();
        Ok(changed
            .into_iter()
            .map(|id| {
                let object = self.object(id).expect("written above").clone();
                Event::new(Audience::All, EventKind::ObjectUpdated { object, by: actor })
            })
            .collect())
    }

    pub(super) fn object_unlink(
        &mut self,
        actor: EntityId,
        id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        let editor = self.actor(actor)?.clone();
        let object = self.object(id).ok_or_else(|| not_found(id))?;
        may_edit(&editor, object)?;
        if object.spec.link_group == 0 {
            return Ok(Vec::new());
        }
        let members = self.group_of(id);
        for member in &members {
            may_edit(&editor, self.object(*member).expect("a member of the group"))?;
        }
        let mut events = Vec::new();
        for member in members {
            let object = self.object_mut(member).expect("listed above");
            object.spec.link_group = 0;
            events.push(Event::new(
                Audience::All,
                EventKind::ObjectUpdated { object: object.clone(), by: actor },
            ));
        }
        Ok(events)
    }

    pub(super) fn object_duplicate(
        &mut self,
        actor: EntityId,
        id: EntityId,
        offset: Vec3,
    ) -> Result<Vec<Event>, WorldError> {
        let creator = self.actor(actor)?;
        if creator.role < Role::Builder {
            return Err(denied("visitors cannot build"));
        }
        let owner = creator.user_id.clone();
        let members = self.group_of(id);
        if members.is_empty() {
            return Err(not_found(id));
        }
        let config = self.config();
        let specs: Vec<_> = members
            .iter()
            .map(|member| {
                let object = self.object(*member).expect("a member of the group");
                let origin = object.effective_origin();
                let bound = origin.creator != owner;
                if bound && !origin.copy {
                    return Err(denied("the creator of an item does not allow copying it"));
                }
                let unmodifiable = bound && !origin.modify;
                let source = object.spec.clone();
                let spec = validate::object_spec(
                    config,
                    ObjectSpec {
                        position: source.position + offset,
                        link_group: 0,
                        locked: source.locked || unmodifiable,
                        ..source
                    },
                )?;
                // Who owns the copy: see `World::object_duplicate`.
                let copy_owner = if unmodifiable {
                    origin.creator.clone()
                } else if bound && !origin.transfer {
                    object.owner.clone()
                } else {
                    owner.clone()
                };
                Ok((spec, origin, copy_owner))
            })
            .collect::<Result<_, _>>()?;
        let max = config.limits.max_objects;
        if self.object_count() + members.len() > max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} objects"
            )));
        }
        let linked = specs.len() > 1;
        let group = if linked { self.alloc_id() } else { 0 };
        let mut events = Vec::new();
        for (spec, origin, copy_owner) in specs {
            let spec = ObjectSpec { link_group: group, ..spec };
            let copy_id = self.alloc_id();
            let mut object = Object::new(copy_id, copy_owner, spec);
            object.origin = Some(origin);
            self.insert_object(copy_id, object.clone());
            events.push(Event::new(Audience::All, EventKind::ObjectCreated { object, by: actor }));
        }
        Ok(events)
    }
}
