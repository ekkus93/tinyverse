//! What an avatar can ask the world to do.

use glam::{Quat, Vec3};

use crate::types::{
    Appearance, AvatarTransform, ChatChannel, ClientKind, EntityId, MoveMode, ObjectPatch,
    ObjectSpec, Role, UserId,
};

/// Everything needed to put a new avatar into the world. The server has
/// already authenticated the user and looked up their role.
#[derive(Clone, Debug, PartialEq)]
pub struct JoinRequest {
    pub user_id: UserId,
    pub name: String,
    pub kind: ClientKind,
    pub role: Role,
    pub appearance: Appearance,
}

/// A request from an avatar that is present in the world. One variant per
/// client message of the protocol, except `Hello` (see [`crate::World::join`])
/// and `Ping` (answered by the server itself).
#[derive(Clone, Debug, PartialEq)]
pub enum Command {
    /// The client's own simulated state. Cancels a `MoveTo` in progress.
    /// `seated_on` is ignored. A seated avatar stays seated, unchanged, if
    /// the position is within 0.1 m of its seat point (or of the point it
    /// had before the seat point last changed, until it reports the new
    /// one); otherwise it stands up at the seat point and the state is
    /// checked from there, as below.
    /// Checked against the speed limit of its move mode and the world bounds;
    /// on a violation the avatar keeps its last accepted state and the actor
    /// receives [`crate::EventKind::AvatarCorrection`]. This is not an error.
    AvatarState(AvatarTransform),
    /// Move the avatar to `target`, advanced by [`crate::World::tick`], on a
    /// way planned round solid objects (solid and not water) when the command
    /// is applied. `Fly` moves in three dimensions: straight if clear, else up
    /// over what is in the way and down, else round it. `Walk` and
    /// `Run` ignore `target.y`. They move
    /// horizontally at the mode's speed, standing on the solid object under
    /// them or else on ground level (the plane y = 0 clamped into the world
    /// bounds): up at once by at most a step (0.4 m), down at up to 10 m/s.
    /// They arrive on the floor at the target, or as near as the way allows.
    /// The bounds check uses ground level for y. Either kind arrives at the
    /// target, or as near as the way allows. A solid object in the way that
    /// the plan did not know of ends the move where the avatar meets it, at
    /// rest.
    MoveTo {
        target: Vec3,
        mode: MoveMode,
    },
    /// Cancel a `MoveTo` in progress. A no-op otherwise.
    Stop,
    Chat {
        channel: ChatChannel,
        text: String,
    },
    /// Ask for retained world chat newer than `since_ms` (0 = all), keeping
    /// at most the newest `limit` (0 = no limit).
    ChatHistory {
        since_ms: i64,
        limit: usize,
    },
    ObjectCreate(ObjectSpec),
    ObjectUpdate {
        id: u64,
        patch: ObjectPatch,
    },
    /// Remove an object. If it is linked, its whole group is removed.
    ObjectDelete {
        id: u64,
    },
    /// Remove an object only if its group is exactly `expected` (which must
    /// include `id`; just `id` for an object that is not linked). The group
    /// and the actor's edit rights on every member are checked in this one
    /// step, so a group changed by someone else since the request was made is
    /// refused with `InvalidArgument` and nothing is removed. Otherwise as
    /// `ObjectDelete`. Errors: `InvalidArgument`, `NotFound`, `PermissionDenied`.
    ObjectDeleteGuarded {
        id: u64,
        expected: Vec<u64>,
    },
    /// Link objects into one group ([`crate::ObjectSpec::link_group`]), which
    /// is then duplicated and deleted as a whole (SPEC 19.2). The actor must
    /// be able to edit every object, as for `ObjectUpdate`; objects already
    /// in another group leave it, and a group left with one member is
    /// unlinked. Errors: `InvalidArgument` with fewer than two distinct
    /// objects; `NotFound`; `PermissionDenied`.
    ObjectLink {
        ids: Vec<EntityId>,
    },
    /// Take the object's whole group apart. The actor must be able to edit
    /// every member. Errors: `NotFound`; `PermissionDenied`.
    ObjectUnlink {
        id: EntityId,
    },
    /// Copy the object's whole group (or the object alone) and move the copy
    /// by `offset`. Needs the builder role, as `ObjectCreate`. Scripts are not
    /// copied. Copies of a linked group are linked under a new group id.
    /// Errors: `PermissionDenied`; `NotFound`; `LimitExceeded` if the copies
    /// would not fit in [`crate::Limits::max_objects`].
    ObjectDuplicate {
        id: EntityId,
        offset: Vec3,
    },
    /// Ask for the actor's inventory. Any role. The only event is
    /// [`crate::EventKind::InventoryList`] to the actor (no `Ack`).
    InventoryRequest,
    /// Move an object, with its whole linked group, into the actor's
    /// inventory (SPEC 19.3). The actor must be the creator
    /// ([`crate::Object::owner`]) of every member, or hold [`Role::Owner`];
    /// editing rights are not enough, and visitors never may. The item's
    /// positions are relative to the centroid of the members' positions. The
    /// members are removed (`ObjectDeleted` to all); the actor receives `Ack`
    /// and [`crate::EventKind::InventoryUpdated`].
    ///
    /// Every member with a script takes it, with its stored values, into the
    /// item (SPEC 19.6.1): each member keeps its index, the item's `scripted`
    /// is set, and the host receives one [`crate::EventKind::ScriptCopied`]
    /// (`moved` true) per scripted member, keyed by the item's id for member 0
    /// and by a new key in `script_keys` for the others, before the
    /// `ObjectDeleted` events. Allowed for a world owner, and for a builder who
    /// is the permission owner (`Object::owner`) of every member.
    ///
    /// Errors: `NotFound`; `PermissionDenied` (nothing changes if any member
    /// fails); `InvalidArgument` if the members have different origins
    /// (creator or flags); `LimitExceeded` if
    /// the inventory is full or the group has more than
    /// [`crate::Limits::max_item_objects`] objects.
    InventoryTake {
        object_id: EntityId,
    },
    /// Put a copy of the actor's item into the world with its origin at
    /// `position`. Needs the builder role. The objects belong to the actor,
    /// or to the item's creator (and locked) when the modify flag binds the
    /// actor; they carry the item's origin; two or more are linked under a new
    /// group. The item stays in the inventory unless the copy flag binds the
    /// actor. Events: `ObjectCreated` to all for each, and `Ack`.
    /// Each scripted member makes its new object `scripted`, and the host
    /// receives one [`crate::EventKind::ScriptCopied`] per member from that
    /// member's key to its new object (`moved` when the item leaves the
    /// inventory), after the `ObjectCreated` events and before
    /// `InventoryRemoved` (SPEC 19.6.1).
    ///
    /// Errors: `NotFound` (no such item of the actor); `PermissionDenied`;
    /// `InvalidArgument`/`OutOfBounds` if any object would be invalid, in
    /// which case nothing is placed; `LimitExceeded` for
    /// [`crate::Limits::max_objects`], or for
    /// [`crate::Limits::max_scripted_objects`] if the item's scripts would
    /// pass it (each scripted member counts).
    InventoryPlace {
        item_id: EntityId,
        position: Vec3,
    },
    /// Rename an item of the actor's. Events: `Ack`, then `InventoryUpdated`
    /// to the actor. Errors: `NotFound`; `InvalidArgument` for an empty or
    /// overlong name.
    InventoryRename {
        item_id: EntityId,
        name: String,
    },
    /// Delete an item of the actor's. Events: `Ack`, then `InventoryRemoved`
    /// to the actor. Any role. Always allowed for the owner, whatever the
    /// flags. Errors: `NotFound`.
    InventoryDelete {
        item_id: EntityId,
    },
    /// Give an item of the actor's to the avatar `avatar_id` (SPEC 19.4). Any
    /// role. If the actor is not the item's creator, its transfer flag must be
    /// on. If the copy flag is on, or the actor is the creator, the actor
    /// keeps the item and the recipient gets a new one (new id; same creator,
    /// objects, name and flags). Otherwise the item moves: same id, the
    /// recipient owns it. Events: `Ack` to the actor; `InventoryUpdated` to
    /// the recipient (`Audience::Only` of `avatar_id`); `InventoryRemoved` to
    /// the actor if the item moved. A copy of an item with a script gets the
    /// script too: the host receives [`crate::EventKind::ScriptCopied`]
    /// (`moved` false) before the recipient's `InventoryUpdated`.
    ///
    /// Errors: `NotFound` (no such item of the actor, or no such avatar);
    /// `InvalidArgument` (the recipient is the actor's own user);
    /// `PermissionDenied` (transfer off); `LimitExceeded` (the recipient's
    /// inventory is full).
    InventoryGive {
        item_id: EntityId,
        avatar_id: EntityId,
    },
    /// Set the flags of an item of the actor's. Only the item's creator may.
    /// Events: `Ack`, then `InventoryUpdated` to the actor. Errors:
    /// `NotFound`; `PermissionDenied`.
    InventorySetFlags {
        item_id: EntityId,
        copy: bool,
        transfer: bool,
        modify: bool,
    },
    /// Wear an item of the actor's on `point` (SPEC 19.5). Any role. The item
    /// sits at the point's default place with the fit stored with it. Events:
    /// `Ack`, `InventoryUpdated` to the actor, and
    /// [`crate::EventKind::AvatarWorn`] to all. If the item's script is to
    /// run (see [`crate::World::worn_script_runs`]), the host also receives
    /// [`crate::EventKind::WornScriptStarted`].
    ///
    /// Errors: `NotFound` (no such item of the actor); `InvalidArgument` (the
    /// item is already worn, or the point is taken); `LimitExceeded`
    /// ([`crate::Limits::max_worn_items`] reached, or the script would run
    /// and [`crate::Limits::max_scripted_objects`] scripts already do).
    InventoryWear {
        item_id: EntityId,
        point: crate::AttachPoint,
    },
    /// Take off an item the actor wears; it stays in the inventory. Events as
    /// for `InventoryWear`; a running script ends with
    /// [`crate::EventKind::WornScriptStopped`] for the host. Errors:
    /// `NotFound` (not the actor's, or not worn).
    InventoryTakeOff {
        item_id: EntityId,
    },
    /// Fit a worn item of the actor's: `position` per axis within
    /// [`crate::Limits::max_fit_offset`], `rotation` (all-zero means none;
    /// otherwise normalised), `scale` per axis within
    /// [`crate::Limits::min_scale`]..=[`crate::Limits::max_scale`]. Events as
    /// for `InventoryWear`. Errors: `NotFound` (not the actor's, or not
    /// worn); `InvalidArgument` (not finite or out of range).
    InventoryFit {
        item_id: EntityId,
        position: Vec3,
        rotation: Quat,
        scale: Vec3,
    },
    /// Read the script of an item of the actor's (SPEC 19.6). Unless the
    /// actor is the item's creator, the modify flag must be on. The only
    /// event is [`crate::EventKind::ItemScriptRequested`] for the host,
    /// which holds the source and answers the actor.
    ///
    /// Errors: `NotFound` (no such item of the actor); `PermissionDenied`.
    InventoryScriptGet {
        item_id: EntityId,
        /// The index in the item's `objects` of the member whose script to read (SPEC 19.6.1).
        member: u32,
    },
    /// Give an item of the actor's a script, replace it, or (empty `source`)
    /// remove it. Permission as for `InventoryScriptGet`. The only event is
    /// [`crate::EventKind::ItemScriptSubmitted`] for the host, which stores
    /// the source, answers the actor and reports whether the item has a
    /// script with [`crate::World::set_script_flags`].
    ///
    /// Errors: `NotFound`; `PermissionDenied` ("take it off first" while
    /// worn, or modify off); `ScriptsDisabled`; `InvalidArgument` if `source`
    /// is longer than [`crate::Limits::max_script_bytes`].
    InventoryScriptSet {
        item_id: EntityId,
        /// The index in the item's `objects` of the member whose script to set (SPEC 19.6.1).
        member: u32,
        source: String,
    },
    /// Set whether an item's script runs while worn
    /// ([`crate::InventoryItem::run_while_worn`]). Permission as for
    /// `InventoryScriptGet`. Events: `Ack`, `InventoryUpdated` to the actor,
    /// `AvatarWorn` to all if the item is worn, and
    /// [`crate::EventKind::WornScriptStarted`] or
    /// [`crate::EventKind::WornScriptStopped`] if that starts or stops its
    /// script.
    ///
    /// Errors: `NotFound`; `PermissionDenied`; `LimitExceeded` if the script
    /// would start and [`crate::Limits::max_scripted_objects`] scripts
    /// already run.
    InventoryRunWhileWornSet {
        item_id: EntityId,
        run_while_worn: bool,
    },
    /// Touch an object, as a click does. Any role. The actor receives `Ack`
    /// and the host receives [`crate::EventKind::ObjectTouched`], which it
    /// passes to the object's script.
    ///
    /// Errors: `NotFound`; `InvalidArgument` if the object is not touchable
    /// ([`crate::Object::touchable`]) or the avatar is too far away. The
    /// distance is measured from the avatar's position to the object's
    /// centre, less half the object's largest scale component (never below
    /// zero), and must not exceed [`crate::Limits::touch_radius`].
    ///
    /// `id` may also be a worn item that is touchable
    /// ([`crate::InventoryItem::touchable`]); the distance is then from the
    /// actor to the wearer, and the host event carries the item's id.
    ObjectTouch {
        id: EntityId,
        /// For a worn item: the index in its `objects` of the member touched (SPEC 19.6.1).
        /// Ignored for an object.
        member: u32,
    },
    /// Sit on a seat (an object with [`crate::ObjectSpec::seat`]). Any role.
    /// The actor receives `Ack`; at the next [`crate::World::tick`] the
    /// avatar's new transform goes to everyone, the sitter included, as a
    /// server-driven entry of [`crate::EventKind::AvatarStates`]: its position
    /// is the seat point (the middle of the object's top: its centre raised
    /// by half its y scale, or for a tilted object the point of its box
    /// straight above the centre), its
    /// yaw the object's yaw, its velocity zero, its move mode `Walk`, its
    /// animation `"sit"` and `seated_on` the seat. The host receives
    /// [`crate::EventKind::AvatarSat`]. A `MoveTo` in progress is cancelled.
    /// Sitting on another seat while seated moves the avatar there (the old
    /// seat's script hears [`crate::EventKind::AvatarStood`] first); sitting
    /// again on the seat the avatar is on is a no-op answered by `Ack`.
    ///
    /// The avatar stands up again on [`Command::Stand`], on a `MoveTo`, on an
    /// `AvatarState` more than 0.1 m from the seat point, when the seat stops
    /// being a seat or is deleted, and when it leaves the world. While seated,
    /// an `AvatarState` at the seat point changes nothing.
    ///
    /// Errors: `NotFound`; `InvalidArgument` if the object is not a seat, is
    /// taken by another avatar, or is too far away (measured as for
    /// `ObjectTouch`, within [`crate::Limits::touch_radius`]); `OutOfBounds`
    /// if the seat point lies outside the world.
    Sit {
        id: EntityId,
    },
    /// Stand up from a seat, where the avatar sat. The actor receives `Ack`;
    /// at the next tick the standing transform (animation `"idle"`,
    /// `seated_on` `None`) goes to everyone as a server-driven entry, and the
    /// host receives [`crate::EventKind::AvatarStood`]. A no-op answered by
    /// `Ack` when the avatar is not seated.
    Stand,
    /// Ask to read the script of an object. Allowed for whoever may edit the
    /// object (the rule of `ObjectUpdate`). The world holds no script source:
    /// on success the only event is [`crate::EventKind::ScriptRequested`] for
    /// the host, which answers the actor itself. Works when scripting is
    /// switched off too.
    ///
    /// Errors: `NotFound`, `PermissionDenied`.
    ScriptGet {
        id: EntityId,
    },
    /// Give an object a script, replace it, or (empty `source`) remove it.
    /// Allowed for whoever may edit the object. On success the only event is
    /// [`crate::EventKind::ScriptSubmitted`] for the host, which compiles and
    /// stores the script, answers the actor, and reports the outcome with
    /// [`crate::World::set_script_flags`].
    ///
    /// Errors: `NotFound`; `PermissionDenied`; `ScriptsDisabled` if
    /// [`crate::WorldConfig::scripts_enabled`] is false;
    /// `InvalidArgument` if `source` is longer than
    /// [`crate::Limits::max_script_bytes`]; `LimitExceeded` if `source` is
    /// not empty, the object has no script yet, and
    /// [`crate::Limits::max_scripted_objects`] objects already have one.
    ScriptSet {
        id: EntityId,
        source: String,
    },
    /// Describe what is within `radius` metres (0 = the default radius).
    Observe {
        radius: f32,
    },
    SetAppearance(Appearance),
    /// Owner only. Removes the user's avatar if present.
    Kick {
        user_id: UserId,
        reason: String,
    },
    /// Owner only. Removes the user's avatar if present and asks the host to
    /// refuse them from now on.
    Ban {
        user_id: UserId,
        reason: String,
    },
    /// Owner only.
    Unban {
        user_id: UserId,
    },
    /// Owner only. Applies at once if the user is present, and asks the host
    /// to remember it.
    SetRole {
        user_id: UserId,
        role: Role,
    },
}
