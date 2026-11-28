//! What an avatar can ask the world to do.

use glam::Vec3;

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
    /// Checked against the speed limit of its move mode and the world bounds;
    /// on a violation the avatar keeps its last accepted state and the actor
    /// receives [`crate::EventKind::AvatarCorrection`]. This is not an error.
    AvatarState(AvatarTransform),
    /// Move the avatar in a straight line to `target`, advanced by
    /// [`crate::World::tick`]. `Fly` moves in three dimensions. `Walk` and
    /// `Run` ignore `target.y` and go to ground level, the plane y = 0
    /// clamped into the world bounds (the server knows no other floor). They
    /// move horizontally at the mode's speed while bringing y to ground level
    /// at up to 10 m/s, and arrive once both are reached. The bounds check
    /// uses ground level for y.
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
    ObjectDelete {
        id: u64,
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
    ObjectTouch {
        id: EntityId,
    },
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
