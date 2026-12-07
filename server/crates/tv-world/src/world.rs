//! The world itself. Signatures are frozen; the rules live in the private
//! submodules: `movement` (with `collision` for the moves it makes), `chat`,
//! `objects`, `observe`, `admin`, `scripting` and `sitting`.

mod admin;
mod allowance;
mod chat;
mod collision;
mod draft;
mod entries;
mod ground;
mod inventory;
mod movement;
mod object_map;
mod objects;
mod observe;
mod pathfind;
mod scripting;
mod sitting;
mod validate;

#[cfg(test)]
mod tests;

use std::collections::VecDeque;

use self::allowance::Allowance;
use self::draft::{Draft, Preview};
use self::entries::{AvatarMap, ItemMap};
use self::object_map::ObjectMap;
use crate::command::{Command, JoinRequest};
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{
    Avatar, AvatarTransform, ChatEntry, EntityId, MoveMode, Object, ObjectPatch, UserId,
    WorldConfig,
};

/// The complete state of one world: who is present, what has been built, and
/// recent chat.
///
/// `Clone` lets the host try a command on a copy and keep the copy only if
/// it could store the outcome.
///
/// Avatars, objects and items live in containers that count every write and
/// the revision of each entry (`entries`, `object_map`); the objects' one
/// also keeps the collision grid current.
#[derive(Clone)]
pub struct World {
    config: WorldConfig,
    avatars: AvatarMap,
    /// The objects, and the collision grid built from them.
    objects: ObjectMap,
    /// Inventory items of all users, by id.
    inventories: ItemMap,
    next_id: EntityId,
    /// Retained world chat, oldest first.
    chat: chat::ChatLog,
}

/// An avatar plus the bookkeeping the rules need about it.
#[derive(Clone, Debug, PartialEq)]
struct Presence {
    /// `avatar.transform` is always the last accepted transform.
    avatar: Avatar,
    /// How far the client may still move the avatar (the speed check).
    allowance: Allowance,
    /// A `MoveTo` in progress.
    move_to: Option<MoveTarget>,
    /// `Some(server_driven)` if the transform changed since the last tick.
    changed: Option<bool>,
    /// While seated: where the avatar was before its seat point last changed
    /// (where it stood before sitting down, or where the seat was before it
    /// moved). A client report there was sent before the client heard of the
    /// change, so it keeps the avatar seated too, until the client reports
    /// the current seat point.
    seat_previous: Option<glam::Vec3>,
    /// Solid objects the client may move the avatar through in its reports:
    /// those it overlapped where the world put it, or that moved onto it, as
    /// long as it still overlaps them (`collision::passes_through`). Its own
    /// reported moves never add to them.
    passable: Vec<EntityId>,
    /// The world has placed or moved the avatar since its last report (on
    /// joining, seating it, standing it up, a `MoveTo`).
    placed: bool,
    /// The objects' change count (`ObjectMap::changes`) at its last report.
    seen_changes: u64,
}

#[derive(Clone, Debug, PartialEq)]
struct MoveTarget {
    /// Where the move goes: for walking and running, the target's x and z
    /// with ground level as y (they end on the floor there).
    target: glam::Vec3,
    mode: MoveMode,
    /// The end points of the planned legs, in order (`pathfind`), the last
    /// where the move ends; empty if it can go nowhere.
    legs: VecDeque<glam::Vec3>,
}

const KICK_REASON: &str = "removed by a world owner";
const BAN_REASON: &str = "banned by a world owner";
const REPLACED_REASON: &str = "signed in again from another connection";

impl World {
    /// Creates a world holding the given objects and no avatars, and no
    /// inventory items: pass those loaded from storage to
    /// [`World::load_inventories`] afterwards.
    ///
    /// `next_entity_id` is the first id the world will hand out. It must be
    /// greater than every id in `objects`; a fresh world passes 1.
    pub fn new(config: WorldConfig, objects: Vec<Object>, next_entity_id: EntityId) -> Self {
        let scripts_enabled = config.scripts_enabled;
        let objects: std::collections::BTreeMap<EntityId, Object> = objects
            .into_iter()
            .map(|mut object| {
                // The same rule as `set_script_flags`: only a scripted object
                // in a world that runs scripts can be touchable.
                object.touchable &= object.scripted && scripts_enabled;
                (object.id, object)
            })
            .collect();
        // Loaded in id order, each object one write.
        let objects = ObjectMap::new(objects);
        // Defensive: never hand out 0 or an id that is already taken, even if
        // the caller broke the precondition.
        let above_objects = objects.keys().next_back().map_or(1, |id| id + 1);
        World {
            config,
            avatars: AvatarMap::default(),
            objects,
            inventories: ItemMap::default(),
            next_id: next_entity_id.max(above_objects).max(1),
            chat: chat::ChatLog::default(),
        }
    }

    /// The world's static configuration.
    pub fn config(&self) -> &WorldConfig {
        &self.config
    }

    /// Puts a new avatar at the spawn point and returns its id.
    ///
    /// The events announce the arrival to everyone else
    /// ([`crate::EventKind::AvatarJoined`], audience `AllExcept(new id)`).
    /// The server builds `Welcome`, the snapshot and the chat history for the
    /// newcomer itself from the accessors below.
    ///
    /// If the same user is already present, that older avatar is removed
    /// first: the events then also contain `Kicked` for it and `AvatarLeft`
    /// for the others.
    ///
    /// Errors: [`WorldError::WorldFull`]; [`WorldError::InvalidArgument`] for
    /// an empty or overlong name.
    pub fn join(
        &mut self,
        request: JoinRequest,
        now_ms: i64,
    ) -> Result<(EntityId, Vec<Event>), WorldError> {
        let name = validate::display_name(&request.name, self.config.limits.max_name_chars)?;
        let appearance = validate::appearance(request.appearance)?;
        let previous = self.avatar_of_user(&request.user_id).map(|avatar| avatar.id);
        let staying = self.avatars.len() - usize::from(previous.is_some());
        if staying >= self.config.limits.max_users {
            return Err(WorldError::WorldFull);
        }

        let mut events = Vec::new();
        if let Some(previous) = previous {
            events.extend(self.remove_avatar(previous, Some(REPLACED_REASON.to_owned())));
        }

        let id = self.allocate_id();
        // On the ground there, if the terrain rises above the spawn point (SPEC 23.2).
        let spawn = self.config.spawn_point;
        let spawn =
            glam::Vec3::new(spawn.x, spawn.y.max(self.ground().at(spawn.x, spawn.z)), spawn.z);
        let avatar = Avatar {
            id,
            user_id: request.user_id,
            name,
            kind: request.kind,
            role: request.role,
            appearance,
            transform: AvatarTransform {
                position: spawn,
                yaw: 0.0,
                velocity: glam::Vec3::ZERO,
                move_mode: MoveMode::Walk,
                animation: "idle".to_owned(),
                seated_on: None,
            },
            worn: Vec::new(),
        };
        events.push(Event::new(Audience::AllExcept(id), EventKind::AvatarJoined(avatar.clone())));
        let allowance = Allowance::fresh(&self.config.limits, avatar.transform.move_mode, now_ms);
        self.avatars.insert(
            id,
            Presence {
                avatar,
                allowance,
                move_to: None,
                changed: None,
                seat_previous: None,
                passable: Vec::new(),
                placed: true,
                seen_changes: 0,
            },
        );
        Ok((id, events))
    }

    /// Removes an avatar. Returns `AvatarLeft` for everyone else, or nothing
    /// if the avatar is not present (for example because it was kicked). A
    /// seated avatar frees its seat, and the host also receives
    /// [`crate::EventKind::AvatarStood`].
    pub fn leave(&mut self, avatar: EntityId, now_ms: i64) -> Vec<Event> {
        let _ = now_ms;
        self.remove_avatar(avatar, None)
    }

    /// Applies one command from an avatar.
    ///
    /// On success, returns the events to deliver. Every command that the
    /// protocol answers produces at least one event addressed to the actor
    /// (alone or as part of a wider audience), so the server can set
    /// `reply_to` on it, with two exceptions: `ScriptGet` and `ScriptSet`
    /// produce only a host event ([`crate::EventKind::ScriptRequested`],
    /// [`crate::EventKind::ScriptSubmitted`]), because the host holds the
    /// script source and answers the actor itself. On failure nothing has
    /// changed.
    ///
    /// Errors: [`WorldError::NotJoined`] if `actor` is not present; otherwise
    /// as documented on each [`Command`] variant.
    pub fn apply(
        &mut self,
        actor: EntityId,
        command: Command,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        // During the migration to preview and commit (DESIGN_PREVIEW_COMMIT
        // 10), commands not yet ported keep their old code. All are ported
        // now; `ported` and `legacy_apply` go in step 4.
        if !ported(&command) {
            return self.legacy_apply(actor, command, now_ms);
        }
        let preview = self.preview(actor, command, now_ms)?;
        Ok(self.commit(preview).expect("a preview made just now is current"))
    }

    /// Computes `command` from `actor` without changing the world. Errors
    /// exactly as `apply`.
    pub(crate) fn preview(
        &self,
        actor: EntityId,
        command: Command,
        now_ms: i64,
    ) -> Result<Preview, WorldError> {
        let mut d = Draft::new(self);
        d.actor(actor)?;
        let events = match command {
            Command::AvatarState(transform) => d.avatar_state(actor, transform, now_ms),
            Command::MoveTo { target, mode } => d.move_to(actor, target, mode),
            Command::Stop => Ok(d.stop(actor, now_ms)),
            Command::Chat { channel, text } => d.chat(actor, channel, &text, now_ms),
            Command::ObjectCreate(spec) => d.object_create(actor, spec),
            Command::ObjectUpdate { id, patch } => d.object_update(actor, id, patch),
            Command::ObjectDelete { id } => d.object_delete(actor, id),
            Command::ObjectDeleteGuarded { id, expected } => {
                d.object_delete_guarded(actor, id, expected)
            }
            Command::SetAppearance(appearance) => d.set_appearance(actor, appearance),
            Command::ObjectLink { ids } => d.object_link(actor, ids),
            Command::ObjectUnlink { id } => d.object_unlink(actor, id),
            Command::ObjectDuplicate { id, offset } => d.object_duplicate(actor, id, offset),
            Command::ChatHistory { since_ms, limit } => {
                d.chat_history(actor, since_ms, limit, now_ms)
            }
            Command::Observe { radius } => d.observe(actor, radius),
            Command::Kick { user_id, reason } => d.kick(actor, &user_id, reason),
            Command::Ban { user_id, reason } => d.ban(actor, user_id, reason),
            Command::Unban { user_id } => d.unban(actor, user_id),
            Command::SetRole { user_id, role } => d.set_role(actor, user_id, role),
            Command::ScriptGet { id } => d.script_get(actor, id),
            Command::ScriptSet { id, source } => d.script_set(actor, id, source),
            Command::InventoryScriptGet { item_id, member } => {
                d.item_script_get(actor, item_id, member)
            }
            Command::InventoryScriptSet { item_id, member, source } => {
                d.item_script_set(actor, item_id, member, source)
            }
            Command::ObjectTouch { id, member } => d.object_touch(actor, id, member),
            Command::Sit { id } => d.sit(actor, id),
            Command::Stand => Ok(d.stand(actor)),
            Command::InventoryRequest => d.inventory_request(actor),
            Command::InventoryTake { object_id } => d.inventory_take(actor, object_id),
            Command::InventoryPlace { item_id, position } => {
                d.inventory_place(actor, item_id, position)
            }
            Command::InventoryRename { item_id, name } => d.inventory_rename(actor, item_id, name),
            Command::InventoryDelete { item_id } => d.inventory_delete(actor, item_id),
            Command::InventoryGive { item_id, avatar_id } => {
                d.inventory_give(actor, item_id, avatar_id)
            }
            Command::InventoryWear { item_id, point } => d.inventory_wear(actor, item_id, point),
            Command::InventoryTakeOff { item_id } => d.inventory_take_off(actor, item_id),
            Command::InventoryFit { item_id, position, rotation, scale } => {
                d.inventory_fit(actor, item_id, position, rotation, scale)
            }
            Command::InventorySetFlags { item_id, copy, transfer, modify } => {
                d.inventory_set_flags(actor, item_id, copy, transfer, modify)
            }
            Command::InventoryRunWhileWornSet { item_id, run_while_worn } => {
                d.item_run_while_worn(actor, item_id, run_while_worn)
            }
        }?;
        Ok(d.finish(events, now_ms))
    }

    /// `apply` as it was before preview and commit, for the commands not
    /// ported yet, and for the equivalence test of the ported ones.
    fn legacy_apply(
        &mut self,
        actor: EntityId,
        command: Command,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        if !self.avatars.contains_key(&actor) {
            return Err(WorldError::NotJoined);
        }
        match command {
            Command::AvatarState(transform) => self.avatar_state(actor, transform, now_ms),
            Command::MoveTo { target, mode } => self.move_to(actor, target, mode),
            Command::Stop => Ok(self.stop(actor, now_ms)),
            Command::Chat { channel, text } => self.chat(actor, channel, &text, now_ms),
            Command::ChatHistory { since_ms, limit } => Ok(vec![Event::new(
                Audience::Only(actor),
                EventKind::ChatHistory(self.chat_history(since_ms, limit, now_ms)),
            )]),
            Command::ObjectCreate(spec) => self.object_create(actor, spec),
            Command::ObjectUpdate { id, patch } => self.object_update(actor, id, patch),
            Command::ObjectDelete { id } => self.object_delete(actor, id),
            Command::ObjectDeleteGuarded { id, expected } => {
                self.object_delete_guarded(actor, id, expected)
            }
            Command::ObjectLink { ids } => self.object_link(actor, ids),
            Command::ObjectUnlink { id } => self.object_unlink(actor, id),
            Command::ObjectDuplicate { id, offset } => self.object_duplicate(actor, id, offset),
            Command::InventoryRequest => self.inventory_request(actor),
            Command::InventoryTake { object_id } => self.inventory_take(actor, object_id),
            Command::InventoryPlace { item_id, position } => {
                self.inventory_place(actor, item_id, position)
            }
            Command::InventoryRename { item_id, name } => {
                self.inventory_rename(actor, item_id, name)
            }
            Command::InventoryDelete { item_id } => self.inventory_delete(actor, item_id),
            Command::InventoryGive { item_id, avatar_id } => {
                self.inventory_give(actor, item_id, avatar_id)
            }
            Command::InventoryWear { item_id, point } => self.inventory_wear(actor, item_id, point),
            Command::InventoryTakeOff { item_id } => self.inventory_take_off(actor, item_id),
            Command::InventoryFit { item_id, position, rotation, scale } => {
                self.inventory_fit(actor, item_id, position, rotation, scale)
            }
            Command::InventorySetFlags { item_id, copy, transfer, modify } => {
                self.inventory_set_flags(actor, item_id, copy, transfer, modify)
            }
            Command::InventoryScriptGet { item_id, member } => {
                self.item_script_get(actor, item_id, member)
            }
            Command::InventoryScriptSet { item_id, member, source } => {
                self.item_script_set(actor, item_id, member, source)
            }
            Command::InventoryRunWhileWornSet { item_id, run_while_worn } => {
                self.item_run_while_worn(actor, item_id, run_while_worn)
            }
            Command::ObjectTouch { id, member } => self.object_touch(actor, id, member),
            Command::Sit { id } => self.sit(actor, id),
            Command::Stand => Ok(self.stand(actor)),
            Command::ScriptGet { id } => self.script_get(actor, id),
            Command::ScriptSet { id, source } => self.script_set(actor, id, source),
            Command::Observe { radius } => self.observe(actor, radius),
            Command::SetAppearance(appearance) => self.set_appearance(actor, appearance),
            Command::Kick { user_id, reason } => self.kick(actor, &user_id, reason),
            Command::Ban { user_id, reason } => self.ban(actor, user_id, reason),
            Command::Unban { user_id } => self.unban(actor, user_id),
            Command::SetRole { user_id, role } => self.set_role(actor, user_id, role),
        }
    }

    /// Advances the world by `dt` seconds: moves avatars that are following a
    /// `MoveTo`, drops expired chat, and returns one
    /// [`crate::EventKind::AvatarStates`] event (audience `All`) listing the
    /// avatars whose transform changed since the previous tick, or no event
    /// if none did.
    pub fn tick(&mut self, dt: f32, now_ms: i64) -> Vec<Event> {
        self.prune_chat(now_ms);
        self.advance_moves(dt, now_ms);
        let updates = self.take_changed_states();
        if updates.is_empty() {
            Vec::new()
        } else {
            vec![Event::new(Audience::All, EventKind::AvatarStates(updates))]
        }
    }

    /// Host: records what the script of an object is doing. `scripted` means
    /// the object has a script (running or failed); `touchable` that the
    /// script is running and handles touch. Returns `ObjectUpdated` (audience
    /// `All`, `by` 0) if either flag changed, and nothing otherwise. There is
    /// no permission or limit check: the host calls this after a
    /// `ScriptSubmitted` it accepted, when it loads the scripts at start, and
    /// when a script fails.
    ///
    /// `object` may also be an inventory item (SPEC 19.6): `scripted` is
    /// whether it has a script, `touchable` whether its worn script runs and
    /// handles touch (forced false unless the script runs, see
    /// [`World::worn_script_runs`]). A change returns `InventoryUpdated` to
    /// the owner, if present, and `AvatarWorn` to all if the item is worn.
    ///
    /// Errors: `NotFound`.
    pub fn set_script_flags(
        &mut self,
        object: EntityId,
        scripted: bool,
        touchable: bool,
    ) -> Result<Vec<Event>, WorldError> {
        self.script_flags(object, scripted, touchable)
    }

    /// Host: a change the script of `object` makes to its own object. A
    /// script acts as the object's owner on that one object, so there is no
    /// permission check, and the owner need not be present. Validated exactly
    /// like `ObjectUpdate` (bounds, scale, name and text length). `shape` and
    /// `locked` in the patch are refused with `InvalidArgument`: a script may
    /// not change them. Returns `ObjectUpdated` (audience `All`, `by` 0).
    ///
    /// `object` may also be a worn item whose script runs: the patch applies
    /// to the item's first spec and may change only `name`, `color`,
    /// `material`, `solid` and `text` (a worn item's place is its attachment
    /// point); it returns `InventoryUpdated` to the owner and `AvatarWorn` to
    /// all.
    ///
    /// Errors: `NotFound`, `InvalidArgument`, `OutOfBounds`.
    pub fn script_update(
        &mut self,
        object: EntityId,
        patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        self.object_update_by_script(object, patch)
    }

    /// Host: the script of `object` speaks in local chat. Heard by avatars
    /// within [`crate::Limits::local_chat_radius`] of the object's centre;
    /// never retained. The entry has `sender_avatar` 0, `sender_object`
    /// set, `sender_user` the object's owner, `sender_name` the object's name
    /// ("Object" if empty) and `sender_kind` `Script`. The text is trimmed
    /// and limited like avatar chat.
    ///
    /// `object` may also be an item whose owner is present: it speaks from
    /// the owner's avatar, under the item's name.
    ///
    /// Errors: `NotFound`, `InvalidArgument`.
    pub fn script_say(
        &mut self,
        object: EntityId,
        text: &str,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        self.object_say(object, text, now_ms)
    }

    /// The number of scripts that count towards
    /// [`crate::Limits::max_scripted_objects`]: objects that have a script,
    /// and worn items whose script runs (SPEC 19.6).
    pub fn scripted_count(&self) -> usize {
        self.objects.values().filter(|object| object.scripted).count()
            + self
                .inventories
                .values()
                .filter(|item| self.worn_script_runs(item.id))
                .map(|item| item.scripted_members.len())
                .sum::<usize>()
    }

    /// Whether the script of the item `item` runs: it has a script, is worn,
    /// its `run_while_worn` is on, and the world runs scripts and worn
    /// scripts. False for an unknown id.
    pub fn worn_script_runs(&self, item: EntityId) -> bool {
        self.inventories.get(&item).is_some_and(|item| {
            item.scripted
                && item.worn_at.is_some()
                && item.run_while_worn
                && self.config.scripts_enabled
                && self.config.worn_scripts
        })
    }

    /// What a script sees as its own object: the object `id`, or, for a worn
    /// item whose script runs, an object made up from it: the item's id and
    /// owner, its first spec placed at the wearer's position, its `scripted`
    /// and `touchable`. `None` for anything else.
    pub fn script_subject(&self, id: EntityId) -> Option<Object> {
        if let Some(object) = self.objects.get(&id) {
            return Some(object.clone());
        }
        let (item_id, member) = self.script_owner(id)?;
        if !self.worn_script_runs(item_id) {
            return None;
        }
        let item = &self.inventories[&item_id];
        let wearer = self.avatar_of_user(&item.owner)?;
        let own = item.objects.get(member as usize).cloned().unwrap_or_default();
        let name = if member == 0 { item.name.clone() } else { own.name.clone() };
        let spec = crate::types::ObjectSpec {
            name,
            position: wearer.transform.position,
            link_group: 0,
            ..own
        };
        Some(Object {
            id,
            owner: item.owner.clone(),
            origin: Some(item.origin()),
            spec,
            scripted: item.scripted_members.contains(&member),
            touchable: item.touchable_members.contains(&member),
        })
    }

    /// The avatar with this id, if present.
    pub fn avatar(&self, id: EntityId) -> Option<&Avatar> {
        self.avatars.get(&id).map(|presence| &presence.avatar)
    }

    /// The avatar of this user, if present.
    pub fn avatar_of_user(&self, user: &UserId) -> Option<&Avatar> {
        self.avatars
            .values()
            .map(|presence| &presence.avatar)
            .find(|avatar| &avatar.user_id == user)
    }

    /// All avatars present, in ascending id order.
    pub fn avatars(&self) -> Vec<&Avatar> {
        self.avatars.values().map(|presence| &presence.avatar).collect()
    }

    /// The avatar sitting on `seat`, if any.
    pub fn occupant(&self, seat: EntityId) -> Option<&Avatar> {
        self.avatars
            .values()
            .map(|presence| &presence.avatar)
            .find(|avatar| avatar.transform.seated_on == Some(seat))
    }

    /// The object with this id, if it exists.
    pub fn object(&self, id: EntityId) -> Option<&Object> {
        self.objects.get(&id)
    }

    /// All objects, in ascending id order.
    pub fn objects(&self) -> Vec<&Object> {
        self.objects.values().collect()
    }

    /// The number of objects in the world.
    pub fn object_count(&self) -> usize {
        self.objects.len()
    }

    /// The id the next avatar or object will receive. The store persists this
    /// so ids are never reused across restarts.
    pub fn next_entity_id(&self) -> EntityId {
        self.next_id
    }

    /// Retained world chat newer than `since_ms` (0 = all), oldest first,
    /// keeping at most the newest `limit` entries (0 = no limit). Entries
    /// older than the retention period at `now_ms` are never returned.
    pub fn chat_history(&self, since_ms: i64, limit: usize, now_ms: i64) -> Vec<ChatEntry> {
        self.retained_chat(since_ms, limit, now_ms)
    }

    // --- private helpers shared by the submodules ---

    fn allocate_id(&mut self) -> EntityId {
        let id = self.next_id;
        self.next_id += 1;
        id
    }

    /// The avatar behind `actor`. Callers have checked it is present.
    fn actor(&self, actor: EntityId) -> Result<&Avatar, WorldError> {
        self.avatar(actor).ok_or(WorldError::NotJoined)
    }

    /// Removes an avatar if present. With a reason, the avatar itself is told
    /// it was kicked; everyone else always hears `AvatarLeft`.
    fn remove_avatar(&mut self, id: EntityId, kicked: Option<String>) -> Vec<Event> {
        let stood = self.unseat(id);
        let unworn = self.clear_worn(id);
        if self.avatars.remove(&id).is_none() {
            return Vec::new();
        }
        let mut events = Vec::new();
        if let Some(reason) = kicked {
            events.push(Event::new(Audience::Only(id), EventKind::Kicked { reason }));
        }
        events.extend(unworn);
        events.push(Event::new(Audience::AllExcept(id), EventKind::AvatarLeft { id }));
        events.extend(stood);
        events
    }
}

/// Whether `apply` runs `command` through preview and commit yet.
fn ported(command: &Command) -> bool {
    matches!(
        command,
        Command::AvatarState(_)
            | Command::MoveTo { .. }
            | Command::Stop
            | Command::Chat { .. }
            | Command::ObjectCreate(_)
            | Command::ObjectUpdate { .. }
            | Command::ObjectDelete { .. }
            | Command::ObjectDeleteGuarded { .. }
            | Command::SetAppearance(_)
            | Command::ObjectLink { .. }
            | Command::ObjectUnlink { .. }
            | Command::ObjectDuplicate { .. }
            | Command::ChatHistory { .. }
            | Command::Observe { .. }
            | Command::Kick { .. }
            | Command::Ban { .. }
            | Command::Unban { .. }
            | Command::SetRole { .. }
            | Command::ScriptGet { .. }
            | Command::ScriptSet { .. }
            | Command::InventoryScriptGet { .. }
            | Command::InventoryScriptSet { .. }
            | Command::ObjectTouch { .. }
            | Command::Sit { .. }
            | Command::Stand
            | Command::InventoryRequest
            | Command::InventoryTake { .. }
            | Command::InventoryPlace { .. }
            | Command::InventoryRename { .. }
            | Command::InventoryDelete { .. }
            | Command::InventoryGive { .. }
            | Command::InventoryWear { .. }
            | Command::InventoryTakeOff { .. }
            | Command::InventoryFit { .. }
            | Command::InventorySetFlags { .. }
            | Command::InventoryRunWhileWornSet { .. }
    )
}

impl Draft<'_> {
    /// `World::remove_avatar` in a draft.
    pub(super) fn remove_avatar(&mut self, id: EntityId, kicked: Option<String>) -> Vec<Event> {
        let stood = self.unseat(id);
        let unworn = self.clear_worn(id);
        if self.remove_presence(id).is_none() {
            return Vec::new();
        }
        let mut events = Vec::new();
        if let Some(reason) = kicked {
            events.push(Event::new(Audience::Only(id), EventKind::Kicked { reason }));
        }
        events.extend(unworn);
        events.push(Event::new(Audience::AllExcept(id), EventKind::AvatarLeft { id }));
        events.extend(stood);
        events
    }

    /// `World::scripted_count` in a draft: a read of all objects and items.
    pub(super) fn scripted_count(&self) -> usize {
        self.objects().filter(|object| object.scripted).count()
            + self
                .items()
                .filter(|item| self.worn_script_runs(item.id))
                .map(|item| item.scripted_members.len())
                .sum::<usize>()
    }

    /// `World::worn_script_runs` in a draft.
    pub(super) fn worn_script_runs(&self, item: EntityId) -> bool {
        let config = self.config();
        self.item(item).is_some_and(|item| {
            item.scripted
                && item.worn_at.is_some()
                && item.run_while_worn
                && config.scripts_enabled
                && config.worn_scripts
        })
    }
}

fn ack(actor: EntityId) -> Event {
    Event::new(Audience::Only(actor), EventKind::Ack)
}
