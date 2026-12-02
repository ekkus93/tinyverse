//! What the world tells the server to deliver.

use crate::types::{
    Avatar, AvatarTransform, ChatEntry, EntityId, InventoryItem, Object, Observation, Role, UserId,
};

/// Who an event is for.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Audience {
    /// Every avatar in the world.
    All,
    /// Every avatar except this one.
    AllExcept(EntityId),
    /// This avatar only.
    Only(EntityId),
    /// These avatars.
    Set(Vec<EntityId>),
    /// Nobody in the world: an instruction for the host process itself
    /// (persist a ban, close a connection, ...).
    Host,
}

/// One avatar's new transform inside an [`EventKind::AvatarStates`] batch.
#[derive(Clone, Debug, PartialEq)]
pub struct AvatarStateUpdate {
    pub id: EntityId,
    pub transform: AvatarTransform,
    /// True if the world itself moved the avatar (`MoveTo`, sitting, standing
    /// up by `Stand`, a moving seat). The server omits
    /// an avatar's own entry when sending the batch to that avatar unless
    /// this is set, because a client simulates its own avatar.
    pub server_driven: bool,
}

/// Something that happened, and who should hear about it.
#[derive(Clone, Debug, PartialEq)]
pub struct Event {
    pub audience: Audience,
    pub kind: EventKind,
}

impl Event {
    pub fn new(audience: Audience, kind: EventKind) -> Self {
        Event { audience, kind }
    }
}

/// What happened. Variants up to `Kicked` map one-to-one to server messages
/// of the protocol; the `User*`, `ObjectTouched`, `AvatarSat`, `AvatarStood`,
/// `Script*`, `ItemScript*` and `WornScript*` variants are
/// always addressed to [`Audience::Host`].
///
/// In `ObjectUpdated`, `by` is 0 when the object's own script or the host
/// made the change rather than an avatar.
#[derive(Clone, Debug, PartialEq)]
pub enum EventKind {
    AvatarJoined(Avatar),
    AvatarLeft {
        id: EntityId,
    },
    /// Avatars whose transform changed since the last tick.
    AvatarStates(Vec<AvatarStateUpdate>),
    /// The actor's reported state was rejected; it must snap to `transform`.
    AvatarCorrection {
        transform: AvatarTransform,
        reason: String,
    },
    /// An avatar's name, role or appearance changed.
    AvatarUpdated(Avatar),
    Chat(ChatEntry),
    /// Retained world chat, oldest first.
    ChatHistory(Vec<ChatEntry>),
    ObjectCreated {
        object: Object,
        by: EntityId,
    },
    /// Carries the full new state of the object.
    ObjectUpdated {
        object: Object,
        by: EntityId,
    },
    ObjectDeleted {
        id: EntityId,
        by: EntityId,
    },
    Observation(Box<Observation>),
    /// The avatar has been removed from the world; the server must tell the
    /// client and close its connection. An `AvatarLeft` for the others is
    /// emitted alongside.
    Kicked {
        reason: String,
    },
    /// The command succeeded and has no more specific result.
    Ack,
    /// The actor's whole inventory (audience `Only`).
    InventoryList(Vec<InventoryItem>),
    /// An item was added to or changed in its owner's inventory (audience
    /// `Only` the owner). The host persists it.
    InventoryUpdated(InventoryItem),
    /// An item left its owner's inventory (audience `Only`). The host
    /// deletes it from storage.
    InventoryRemoved {
        id: EntityId,
    },
    /// What an avatar wears changed (SPEC 19.5): the avatar's full worn list,
    /// each item with its objects, point and fit. Audience `All`. Not
    /// persisted.
    AvatarWorn {
        avatar: EntityId,
        items: Vec<InventoryItem>,
    },
    /// Host: refuse this user from now on.
    UserBanned {
        user_id: UserId,
        reason: String,
    },
    /// Host: allow this user again.
    UserUnbanned {
        user_id: UserId,
    },
    /// Host: remember this user's role.
    UserRoleChanged {
        user_id: UserId,
        role: Role,
    },
    /// Host: an avatar touched a touchable object; tell its script. `by` is
    /// the avatar as it was at that moment.
    ObjectTouched {
        object: EntityId,
        by: Box<Avatar>,
    },
    /// Host: an avatar sat down on `seat`; tell its script. `by` is the
    /// avatar as it was at that moment, seated.
    AvatarSat {
        seat: EntityId,
        by: Box<Avatar>,
    },
    /// Host: an avatar got up from `seat`, for whatever reason: `Stand`,
    /// moving, sitting elsewhere, the seat deleted or no longer a seat, or
    /// the avatar leaving the world. Tell the seat's script (if the seat
    /// still exists). `by` is the avatar after standing up.
    AvatarStood {
        seat: EntityId,
        by: Box<Avatar>,
    },
    /// Host: `by` may read the script of `object`; send it to them.
    ScriptRequested {
        object: EntityId,
        by: EntityId,
    },
    /// Host: `by` may set the script of `object` to `source` (empty removes
    /// it); compile it, store it and answer them.
    ScriptSubmitted {
        object: EntityId,
        by: EntityId,
        source: String,
    },
    /// Host: the script of `from` (an object or an item) goes to `to` (an
    /// item or an object), with a copy of what it stored. With `moved`,
    /// `from` is leaving the world or the inventory and keeps neither;
    /// otherwise it keeps both. Emitted when an object with a script is
    /// taken, an item with a script placed, and such an item given as a copy:
    /// after the events that create `to` and before those that remove `from`.
    ScriptCopied {
        from: EntityId,
        to: EntityId,
        moved: bool,
    },
    /// Host: `by` may read the script of the item `item`; send it to them.
    ItemScriptRequested {
        item: EntityId,
        /// The member whose script is read (SPEC 19.6.1).
        member: u32,
        by: EntityId,
    },
    /// Host: `by` may set the script of the item `item`, which is not worn,
    /// to `source` (empty removes it); store it and answer them.
    ItemScriptSubmitted {
        item: EntityId,
        /// The member whose script is set (SPEC 19.6.1).
        member: u32,
        by: EntityId,
        source: String,
    },
    /// Host: the script of the worn item `item` is to run: load it and tell
    /// it `on_wear(wearer)`. Emitted when the item is worn, or its
    /// `run_while_worn` is switched on while it is worn.
    WornScriptStarted {
        item: EntityId,
        wearer: Box<Avatar>,
    },
    /// Host: the script of the worn item `item` is to stop: tell it
    /// `on_take_off(wearer)` and unload it. Emitted when the item is taken
    /// off or deleted while worn, its `run_while_worn` is switched off, or
    /// the wearer leaves the world (`wearer` is then the avatar as it was
    /// just before it left).
    WornScriptStopped {
        item: EntityId,
        wearer: Box<Avatar>,
    },
}
