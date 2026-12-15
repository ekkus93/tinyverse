//! Plain data types of the world. They mirror the protocol messages in
//! `proto/tinyverse/v1/common.proto` but use native Rust and `glam` types.
//!
//! Conventions: metres and seconds; left-handed, Y up; yaw in degrees,
//! clockwise seen from above, 0 = facing +Z; timestamps in milliseconds since
//! the Unix epoch.

use glam::{Quat, Vec3};

/// Identifies an avatar or an object. Assigned by the world, starting at 1,
/// never reused. 0 is never a valid id.
pub type EntityId = u64;

/// The stable identity of a user in this world: a UUID string.
#[derive(Clone, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct UserId(pub String);

impl UserId {
    /// The id as a string slice.
    pub fn as_str(&self) -> &str {
        &self.0
    }
}

impl std::fmt::Display for UserId {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.0)
    }
}

impl From<&str> for UserId {
    fn from(value: &str) -> Self {
        UserId(value.to_owned())
    }
}

impl From<String> for UserId {
    fn from(value: String) -> Self {
        UserId(value)
    }
}

/// What sits behind a connection.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum ClientKind {
    Human,
    Agent,
    /// A script speaking through its object. Only ever the
    /// [`ChatEntry::sender_kind`] of chat spoken by an object; never the kind
    /// of an avatar.
    Script,
}

/// What a user may do. Ordered: each role includes the ones before it, so
/// `role >= Role::Builder` is the test for "may build".
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub enum Role {
    /// Move, chat, observe.
    Visitor,
    /// Also create objects; edit and delete own objects and unlocked objects of others.
    Builder,
    /// Everything, plus edit any object, kick, ban, change roles.
    Owner,
}

/// How an avatar is moving. Sets the speed limit.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum MoveMode {
    #[default]
    Walk,
    Run,
    Fly,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum ChatChannel {
    /// Heard within [`Limits::local_chat_radius`] of the speaker. Never retained.
    Local,
    /// Heard by everyone. Retained in memory for [`WorldConfig::chat_retention_ms`].
    World,
}

/// Primitive shapes. Each fits a 1 m cube centred on the origin before scaling.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Shape {
    #[default]
    Box,
    Sphere,
    Cylinder,
    Cone,
    Wedge,
    Plane,
}

/// Surface presets.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Material {
    #[default]
    Matte,
    Glossy,
    Metal,
    Glass,
    Emissive,
}

/// An RGBA colour, each channel 0..1.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Color {
    pub r: f32,
    pub g: f32,
    pub b: f32,
    pub a: f32,
}

impl Color {
    pub const WHITE: Color = Color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 };

    pub const fn new(r: f32, g: f32, b: f32, a: f32) -> Self {
        Color { r, g, b, a }
    }
}

impl Default for Color {
    fn default() -> Self {
        Color::WHITE
    }
}

/// How an avatar looks.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct Appearance {
    pub body_color: Color,
    pub body_preset: String,
    pub skin_color: Color,
    pub hair_color: Color,
    pub hair_style: String,
    pub top_color: Color,
    pub bottom_color: Color,
    /// Name of an outfit shipped with the client; empty means the default of
    /// the body preset.
    pub outfit: String,
}

/// Where an avatar is and how it is moving.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct AvatarTransform {
    /// Position of the avatar's feet.
    pub position: Vec3,
    /// Heading in degrees, clockwise seen from above, 0 = facing +Z.
    pub yaw: f32,
    /// Metres per second, world space.
    pub velocity: Vec3,
    pub move_mode: MoveMode,
    /// Free-form animation hint such as "idle" or "walk".
    pub animation: String,
    /// The seat (an object with [`ObjectSpec::seat`]) the avatar is sitting
    /// on, or `None` when it is standing. Set by the world only: the value in
    /// a [`crate::Command::AvatarState`] is ignored.
    pub seated_on: Option<EntityId>,
}

/// An avatar that is present in the world.
#[derive(Clone, Debug, PartialEq)]
pub struct Avatar {
    pub id: EntityId,
    pub user_id: UserId,
    pub name: String,
    pub kind: ClientKind,
    pub role: Role,
    pub appearance: Appearance,
    pub transform: AvatarTransform,
    /// The items the avatar wears (SPEC 19.5), in ascending id order, each
    /// with `worn_at` set. Empty when it joins, unless it returns quickly
    /// (SPEC 2) and wears again what it wore: worn state is not stored.
    pub worn: Vec<InventoryItem>,
}

/// The editable properties of a primitive object.
#[derive(Clone, Debug, PartialEq)]
pub struct ObjectSpec {
    pub name: String,
    pub shape: Shape,
    /// Centre of the object.
    pub position: Vec3,
    pub rotation: Quat,
    /// Size per axis in metres.
    pub scale: Vec3,
    pub color: Color,
    pub material: Material,
    /// Avatars collide with it.
    pub solid: bool,
    /// Only its owner and world owners may edit or delete it.
    pub locked: bool,
    /// Floating text drawn above the object, at most
    /// [`Limits::max_text_chars`] characters. Empty means none.
    pub text: String,
    /// Avatars can sit on it ([`crate::Command::Sit`]), one at a time.
    pub seat: bool,
    /// Water: never blocks avatars, whatever `solid` says, and avatars swim
    /// in it (SPEC 18). Clients decide who swims; the world only keeps it.
    pub water: bool,
    /// Linked group (SPEC 19.2): objects with the same non-zero id form one
    /// group. 0 means not linked. Set only by [`crate::Command::ObjectLink`]
    /// and [`crate::Command::ObjectUnlink`]; `ObjectCreate` and `ObjectUpdate`
    /// cannot set it.
    pub link_group: EntityId,
    /// The asset on the object's surface (SPEC 21.2); empty for none. The name is
    /// checked by [`asset_name_ok`].
    pub texture: String,
    /// The mesh asset drawn instead of the primitive shape (SPEC 22.2); empty for none.
    pub mesh: String,
}

/// Whether `name` is a valid asset name (SPEC 21.1): 1 to 32 characters of `a-z`, `0-9`, `_` and `-`.
pub fn asset_name_ok(name: &str) -> bool {
    (1..=32).contains(&name.len())
        && name
            .bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'_' || b == b'-')
}

/// Why `name` may not be shown as a display name, if it may not: a control
/// character (category Cc), a format character (Cf: zero-width and
/// direction marks), a line or paragraph separator, or any whitespace but a
/// plain space. Such characters forge log lines and chat lines or make two
/// names look alike. Letters of any script, digits, punctuation and emoji
/// are fine.
pub fn name_char_problem(name: &str) -> Option<&'static str> {
    name.chars().find_map(|c| {
        if c.is_control() {
            Some("must not contain control characters")
        } else if is_format_char(c) {
            Some("must not contain invisible or direction-changing characters")
        } else if c != ' ' && c.is_whitespace() {
            Some("must not contain whitespace other than plain spaces")
        } else {
            None
        }
    })
}

/// Unicode category Cf (format), as of Unicode 15.
fn is_format_char(c: char) -> bool {
    matches!(u32::from(c),
        0xAD | 0x600..=0x605 | 0x61C | 0x6DD | 0x70F | 0x890..=0x891 | 0x8E2 | 0x180E
        | 0x200B..=0x200F | 0x202A..=0x202E | 0x2060..=0x2064 | 0x2066..=0x206F | 0xFEFF
        | 0xFFF9..=0xFFFB | 0x110BD | 0x110CD | 0x13430..=0x1343F | 0x1BCA0..=0x1BCA3
        | 0x1D173..=0x1D17A | 0xE0001 | 0xE0020..=0xE007F)
}

impl Default for ObjectSpec {
    fn default() -> Self {
        ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: String::new(),
            shape: Shape::Box,
            position: Vec3::ZERO,
            rotation: Quat::IDENTITY,
            scale: Vec3::ONE,
            color: Color::WHITE,
            material: Material::Matte,
            solid: true,
            locked: false,
            text: String::new(),
            seat: false,
            water: false,
            link_group: 0,
        }
    }
}

/// The original creator and the permissions carried by a placed inventory item.
/// Absence on an object is the legacy owner with all three flags enabled.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ObjectOrigin {
    pub creator: UserId,
    pub copy: bool,
    pub transfer: bool,
    pub modify: bool,
}

impl ObjectOrigin {
    /// The creator and the copy, transfer and modify flags, in the order
    /// [`InventoryItem`] stores them: the one way from an origin to an item.
    pub(crate) fn item_terms(&self) -> (UserId, bool, bool, bool) {
        (self.creator.clone(), self.copy, self.transfer, self.modify)
    }

    pub fn unrestricted(creator: UserId) -> Self {
        Self { creator, copy: true, transfer: true, modify: true }
    }
}

/// An object that exists in the world.
#[derive(Clone, Debug, PartialEq)]
pub struct Object {
    pub id: EntityId,
    /// The current permission owner.
    pub owner: UserId,
    /// Server-owned provenance, distinct from the current permission owner.
    pub origin: Option<ObjectOrigin>,
    pub spec: ObjectSpec,
    /// The object has a script, running or failed. Never set by a command:
    /// the host reports it with [`crate::World::set_script_flags`]. Not
    /// persisted with the object; the host sets it again when it loads the
    /// scripts.
    pub scripted: bool,
    /// Its script is running and reacts to [`crate::Command::ObjectTouch`].
    /// Set and kept like `scripted`.
    pub touchable: bool,
}

impl Object {
    /// An object without a script.
    pub fn new(id: EntityId, owner: UserId, spec: ObjectSpec) -> Self {
        Object { id, owner, origin: None, spec, scripted: false, touchable: false }
    }

    pub fn effective_origin(&self) -> ObjectOrigin {
        self.origin.clone().unwrap_or_else(|| ObjectOrigin::unrestricted(self.owner.clone()))
    }
}

impl InventoryItem {
    /// The origin objects placed from this item carry: the one way from an item to an origin.
    pub(crate) fn origin(&self) -> ObjectOrigin {
        ObjectOrigin {
            creator: self.creator.clone(),
            copy: self.copy,
            transfer: self.transfer,
            modify: self.modify,
        }
    }
}

/// An item in a user's inventory (SPEC 19.2): one object or a linked group
/// saved together, with a script for each scripted member (SPEC 19.6.1). The
/// world holds no script source or stored values: the host does, keyed by the
/// item's id for member 0 and by [`InventoryItem::script_keys`] for the others.
#[derive(Clone, Debug, PartialEq)]
pub struct InventoryItem {
    /// Allocated from the world's id counter, like object ids.
    pub id: EntityId,
    /// The user who holds it.
    pub owner: UserId,
    /// The user who first made the objects.
    pub creator: UserId,
    /// 1..=[`Limits::max_name_chars`] characters.
    pub name: String,
    /// 1..=[`Limits::max_item_objects`] specs. Positions are relative to the
    /// item's origin (the centroid of the members' positions when taken);
    /// rotations are kept; `link_group` is always 0.
    pub objects: Vec<ObjectSpec>,
    /// Copy flag (SPEC 19.4). The flags bind every owner but the creator.
    /// Without it, placing or giving the item moves it.
    pub copy: bool,
    /// Transfer flag: the owner may give the item away.
    pub transfer: bool,
    /// Modify flag: the owner may rename the item; objects placed from it
    /// belong to the placer, not to the creator.
    pub modify: bool,
    /// Where the item is worn (SPEC 19.5), or `None`. Exists only while the
    /// owner is in the world; the host does not store it.
    pub worn_at: Option<AttachPoint>,
    /// The wearer's fit on the attachment point, kept with the item: a
    /// position offset in metres (each axis within
    /// [`Limits::max_fit_offset`]), a normalised rotation and a scale (each
    /// axis within [`Limits::min_scale`]..=[`Limits::max_scale`]).
    pub fit_position: Vec3,
    pub fit_rotation: Quat,
    pub fit_scale: Vec3,
    /// The item's script runs while the item is worn (SPEC 19.6), if the
    /// world runs worn scripts. True for a new item; stored.
    pub run_while_worn: bool,
    /// The item has a script for at least one member (SPEC 19.6.1): true
    /// when [`InventoryItem::scripted_members`] is not empty. Set by the world
    /// when a scripted object is taken or a scripted item given, and by the
    /// host with [`crate::World::set_script_flags`]. Not stored with the item.
    pub scripted: bool,
    /// The item is worn and one of its scripts runs and handles touch: true
    /// when [`InventoryItem::touchable_members`] is not empty. Set by the
    /// host with [`crate::World::set_script_flags`]; cleared by the world
    /// whenever the script stops. Not stored.
    pub touchable: bool,
    /// The keys under which the members' scripts are kept (SPEC 19.6.1), as
    /// `(member index, key)` in ascending order. The key of member 0 is the
    /// item's own id and is not listed; every other key is allocated from the
    /// world's id counter. Stored with the item.
    pub script_keys: Vec<(u32, EntityId)>,
    /// The indexes in `objects` of the members that have a script, ascending.
    /// Not stored: the host sets them when it loads the scripts.
    pub scripted_members: Vec<u32>,
    /// The indexes in `objects` of the members whose script handles touch,
    /// ascending. Not stored, like `scripted_members`.
    pub touchable_members: Vec<u32>,
}

/// A place on an avatar's body where an item can be worn (SPEC 19.5).
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum AttachPoint {
    Head,
    LeftHand,
    RightHand,
    Back,
    Chest,
}

/// A partial change to an object. `None` leaves the property as it is.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct ObjectPatch {
    pub name: Option<String>,
    pub shape: Option<Shape>,
    pub position: Option<Vec3>,
    pub rotation: Option<Quat>,
    pub scale: Option<Vec3>,
    pub color: Option<Color>,
    pub material: Option<Material>,
    pub solid: Option<bool>,
    pub locked: Option<bool>,
    /// `Some("")` removes the floating text.
    pub text: Option<String>,
    pub seat: Option<bool>,
    pub water: Option<bool>,
    /// `Some("")` removes the picture (SPEC 21.2).
    pub texture: Option<String>,
    /// `Some("")` removes the mesh, back to the primitive shape (SPEC 22.2).
    pub mesh: Option<String>,
}

/// One line of chat.
#[derive(Clone, Debug, PartialEq)]
pub struct ChatEntry {
    /// The avatar that spoke, or 0 when an object spoke.
    pub sender_avatar: EntityId,
    pub sender_user: UserId,
    pub sender_name: String,
    pub sender_kind: ClientKind,
    pub channel: ChatChannel,
    pub text: String,
    pub timestamp_ms: i64,
    /// The object whose script spoke, or `None` for an avatar. For an object,
    /// `sender_user` is the object's owner, `sender_name` the object's name
    /// ("Object" if it has none) and `sender_kind` [`ClientKind::Script`].
    pub sender_object: Option<EntityId>,
}

/// Something seen by an observer.
#[derive(Clone, Debug, PartialEq)]
pub struct Seen<T> {
    pub item: T,
    /// Metres from the observer.
    pub distance: f32,
    /// Degrees relative to the observer's heading: 0 = straight ahead,
    /// positive = to the right, range -180..=180.
    pub bearing: f32,
}

/// What is around an avatar, nearest first.
#[derive(Clone, Debug, PartialEq)]
pub struct Observation {
    pub observer: Avatar,
    pub avatars: Vec<Seen<Avatar>>,
    pub objects: Vec<Seen<Object>>,
    /// A short plain-text description, ready for a language model's context.
    pub summary: String,
    /// True if the lists were cut short because too much is nearby.
    pub truncated: bool,
    /// The radius actually used, in metres.
    pub radius: f32,
}

/// The limits the world enforces.
#[derive(Clone, Debug, PartialEq)]
pub struct Limits {
    /// Most avatars present at once.
    pub max_users: usize,
    pub max_chat_chars: usize,
    /// Longest avatar or object name, in characters.
    pub max_name_chars: usize,
    pub max_objects: usize,
    /// How far local chat carries, in metres.
    pub local_chat_radius: f32,
    /// Smallest and largest object size per axis, in metres.
    pub min_scale: f32,
    pub max_scale: f32,
    /// Speed limits in metres per second.
    pub walk_speed: f32,
    pub run_speed: f32,
    pub fly_speed: f32,
    /// Reported movement may exceed the speed limit by this factor before it
    /// is corrected, to absorb network jitter. 1.5 means 50 % slack.
    pub speed_tolerance: f32,
    /// Radius used by `Observe` when none is given, and the largest accepted.
    pub default_observe_radius: f32,
    pub max_observe_radius: f32,
    /// Most avatars and most objects listed in one observation.
    pub max_observed: usize,
    /// Longest floating text of an object, in characters.
    pub max_text_chars: usize,
    /// Largest script source, in bytes of UTF-8.
    pub max_script_bytes: usize,
    /// Largest asset (an uploaded image), in bytes (SPEC 21.1).
    pub max_asset_bytes: usize,
    /// Largest mesh (a GLB file, SPEC 22.1), in bytes.
    pub max_mesh_bytes: usize,
    /// Most assets the host keeps.
    pub max_assets: usize,
    /// Most objects that may carry a script.
    pub max_scripted_objects: usize,
    /// How close an avatar must be to an object to touch it, in metres.
    pub touch_radius: f32,
    /// Most items one user may keep in the inventory (SPEC 19.3).
    pub max_inventory_items: usize,
    /// Most objects in one inventory item.
    pub max_item_objects: usize,
    /// Most items one avatar may wear at once (SPEC 19.5).
    pub max_worn_items: usize,
    /// Largest fit offset of a worn item, per axis, in metres.
    pub max_fit_offset: f32,
}

impl Default for Limits {
    fn default() -> Self {
        Limits {
            max_users: 16,
            max_chat_chars: 500,
            max_name_chars: 64,
            max_objects: 10_000,
            local_chat_radius: 20.0,
            min_scale: 0.01,
            max_scale: 64.0,
            walk_speed: 2.0,
            run_speed: 6.0,
            fly_speed: 16.0,
            speed_tolerance: 1.5,
            default_observe_radius: 30.0,
            max_observe_radius: 100.0,
            max_observed: 50,
            max_text_chars: 100,
            max_script_bytes: 16 * 1024,
            max_asset_bytes: 512 * 1024,
            max_mesh_bytes: 1024 * 1024,
            max_assets: 200,
            max_scripted_objects: 200,
            touch_radius: 10.0,
            max_inventory_items: 200,
            max_item_objects: 16,
            max_worn_items: 5,
            max_fit_offset: 1.0,
        }
    }
}

/// The static description of a world. Loaded from `world.toml` by the server.
#[derive(Clone, Debug, PartialEq)]
pub struct WorldConfig {
    pub name: String,
    pub description: String,
    /// Axis-aligned box that every avatar and object centre must stay inside.
    pub bounds_min: Vec3,
    pub bounds_max: Vec3,
    /// Where new avatars appear.
    pub spawn_point: Vec3,
    /// Side length of the square ground, centred on the origin: the plane at
    /// y = 0, or the terrain's height map over that square.
    pub ground_size: f32,
    /// Name of a ground preset shipped with the client; empty means the default.
    pub ground: String,
    /// Name of a sky preset shipped with the client.
    pub sky: String,
    /// Hour of the day, 0..24.
    pub time_of_day: f32,
    pub limits: Limits,
    /// How long world chat is kept, in milliseconds. 0 disables history.
    pub chat_retention_ms: i64,
    /// Most world chat messages kept, whatever their age.
    pub chat_history_max: usize,
    /// Scripts run in this world. When false, `ScriptSet` is refused and no
    /// object is touchable.
    pub scripts_enabled: bool,
    /// Scripts of worn items run in this world (SPEC 19.6; `worn_scripts`
    /// in `world.toml`). Only matters when `scripts_enabled` is true.
    pub worn_scripts: bool,
    /// Lua instructions all scripts together may run in one tick (`script_instructions_per_tick`
    /// in `world.toml`); events that do not fit wait for the next tick.
    pub script_instructions_per_tick: u32,
    /// The ground's height map (SPEC 23), or `None` for the plane at y = 0.
    pub terrain: Option<std::sync::Arc<crate::terrain::Terrain>>,
}

/// Default of `WorldConfig::script_instructions_per_tick`: about a quarter of a 50 ms tick in a
/// release build (SPEC 14.5), far above what ordinary scripts spend.
pub const DEFAULT_SCRIPT_INSTRUCTIONS_PER_TICK: u32 = 10_000_000;

impl Default for WorldConfig {
    fn default() -> Self {
        WorldConfig {
            name: "Tinyverse".to_owned(),
            description: String::new(),
            bounds_min: Vec3::new(-128.0, -16.0, -128.0),
            bounds_max: Vec3::new(128.0, 256.0, 128.0),
            spawn_point: Vec3::ZERO,
            ground_size: 256.0,
            ground: String::new(),
            sky: "day".to_owned(),
            time_of_day: 12.0,
            limits: Limits::default(),
            chat_retention_ms: 3 * 60 * 60 * 1000,
            chat_history_max: 1000,
            scripts_enabled: true,
            worn_scripts: true,
            script_instructions_per_tick: DEFAULT_SCRIPT_INSTRUCTIONS_PER_TICK,
            terrain: None,
        }
    }
}
