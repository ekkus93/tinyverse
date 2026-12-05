//! World state and events to server messages.

use super::*;

fn attach_point_to(point: w::AttachPoint) -> v1::AttachPoint {
    match point {
        w::AttachPoint::Head => v1::AttachPoint::Head,
        w::AttachPoint::LeftHand => v1::AttachPoint::LeftHand,
        w::AttachPoint::RightHand => v1::AttachPoint::RightHand,
        w::AttachPoint::Back => v1::AttachPoint::Back,
        w::AttachPoint::Chest => v1::AttachPoint::Chest,
    }
}

pub fn vec3_to(v: w::Vec3) -> v1::Vec3 {
    v1::Vec3 { x: v.x, y: v.y, z: v.z }
}

pub fn quat_to(q: w::Quat) -> v1::Quat {
    v1::Quat { x: q.x, y: q.y, z: q.z, w: q.w }
}

pub fn color_to(c: w::Color) -> v1::Color {
    v1::Color { r: c.r, g: c.g, b: c.b, a: c.a }
}

pub fn client_kind_to(k: w::ClientKind) -> v1::ClientKind {
    match k {
        w::ClientKind::Human => v1::ClientKind::Human,
        w::ClientKind::Agent => v1::ClientKind::Agent,
        w::ClientKind::Script => v1::ClientKind::Script,
    }
}

pub fn role_to(r: w::Role) -> v1::Role {
    match r {
        w::Role::Visitor => v1::Role::Visitor,
        w::Role::Builder => v1::Role::Builder,
        w::Role::Owner => v1::Role::Owner,
    }
}

pub fn move_mode_to(m: w::MoveMode) -> v1::MoveMode {
    match m {
        w::MoveMode::Walk => v1::MoveMode::Walk,
        w::MoveMode::Run => v1::MoveMode::Run,
        w::MoveMode::Fly => v1::MoveMode::Fly,
    }
}

pub fn chat_channel_to(c: w::ChatChannel) -> v1::ChatChannel {
    match c {
        w::ChatChannel::Local => v1::ChatChannel::Local,
        w::ChatChannel::World => v1::ChatChannel::World,
    }
}

pub fn shape_to(s: w::Shape) -> v1::Shape {
    match s {
        w::Shape::Box => v1::Shape::Box,
        w::Shape::Sphere => v1::Shape::Sphere,
        w::Shape::Cylinder => v1::Shape::Cylinder,
        w::Shape::Cone => v1::Shape::Cone,
        w::Shape::Wedge => v1::Shape::Wedge,
        w::Shape::Plane => v1::Shape::Plane,
    }
}

pub fn material_to(m: w::Material) -> v1::Material {
    match m {
        w::Material::Matte => v1::Material::Matte,
        w::Material::Glossy => v1::Material::Glossy,
        w::Material::Metal => v1::Material::Metal,
        w::Material::Glass => v1::Material::Glass,
        w::Material::Emissive => v1::Material::Emissive,
    }
}

pub fn appearance_to(a: &w::Appearance) -> v1::Appearance {
    v1::Appearance {
        body_color: Some(color_to(a.body_color)),
        body_preset: a.body_preset.clone(),
        skin_color: Some(color_to(a.skin_color)),
        hair_color: Some(color_to(a.hair_color)),
        hair_style: a.hair_style.clone(),
        outfit: a.outfit.clone(),
        top_color: Some(color_to(a.top_color)),
        bottom_color: Some(color_to(a.bottom_color)),
    }
}

pub fn transform_to(t: &w::AvatarTransform) -> v1::AvatarTransform {
    v1::AvatarTransform {
        position: Some(vec3_to(t.position)),
        yaw: t.yaw,
        velocity: Some(vec3_to(t.velocity)),
        move_mode: move_mode_to(t.move_mode) as i32,
        animation: t.animation.clone(),
        seated_on: t.seated_on.unwrap_or(0),
    }
}

pub fn avatar_to(a: &w::Avatar) -> v1::AvatarInfo {
    v1::AvatarInfo {
        id: a.id,
        user_id: a.user_id.0.clone(),
        name: a.name.clone(),
        kind: client_kind_to(a.kind) as i32,
        role: role_to(a.role) as i32,
        appearance: Some(appearance_to(&a.appearance)),
        transform: Some(transform_to(&a.transform)),
        worn: a.worn.iter().map(item_to).collect(),
    }
}

pub fn spec_to(s: &w::ObjectSpec) -> v1::ObjectSpec {
    v1::ObjectSpec {
        mesh: s.mesh.clone(),
        texture: s.texture.clone(),
        name: s.name.clone(),
        shape: shape_to(s.shape) as i32,
        position: Some(vec3_to(s.position)),
        rotation: Some(quat_to(s.rotation)),
        scale: Some(vec3_to(s.scale)),
        color: Some(color_to(s.color)),
        material: material_to(s.material) as i32,
        solid: s.solid,
        locked: s.locked,
        text: s.text.clone(),
        seat: s.seat,
        water: s.water,
        link_group: s.link_group,
    }
}

pub fn object_to(o: &w::Object) -> v1::ObjectInfo {
    let origin = o.effective_origin();
    v1::ObjectInfo {
        origin: Some(v1::ObjectOrigin {
            creator_id: origin.creator.0,
            copy: origin.copy,
            transfer: origin.transfer,
            modify: origin.modify,
        }),
        id: o.id,
        owner_id: o.owner.0.clone(),
        spec: Some(spec_to(&o.spec)),
        scripted: o.scripted,
        touchable: o.touchable,
    }
}

pub fn item_to(i: &w::InventoryItem) -> v1::InventoryItem {
    v1::InventoryItem {
        scripted_members: i.scripted_members.clone(),
        touchable_members: i.touchable_members.clone(),
        id: i.id,
        owner_id: i.owner.0.clone(),
        creator_id: i.creator.0.clone(),
        name: i.name.clone(),
        objects: i.objects.iter().map(spec_to).collect(),
        copy: i.copy,
        transfer: i.transfer,
        modify: i.modify,
        worn_at: i.worn_at.map_or(v1::AttachPoint::Unspecified, attach_point_to) as i32,
        fit_position: Some(vec3_to(i.fit_position)),
        fit_rotation: Some(quat_to(i.fit_rotation)),
        fit_scale: Some(vec3_to(i.fit_scale)),
        run_while_worn: i.run_while_worn,
        has_script: i.scripted,
        touchable: i.touchable,
    }
}

pub fn chat_entry_to(e: &w::ChatEntry) -> v1::ChatEntry {
    v1::ChatEntry {
        sender_avatar_id: e.sender_avatar,
        sender_user_id: e.sender_user.0.clone(),
        sender_name: e.sender_name.clone(),
        sender_kind: client_kind_to(e.sender_kind) as i32,
        channel: chat_channel_to(e.channel) as i32,
        text: e.text.clone(),
        timestamp_ms: e.timestamp_ms,
        sender_object_id: e.sender_object.unwrap_or(0),
    }
}

pub fn observation_to(o: &w::Observation) -> v1::Observation {
    v1::Observation {
        self_: Some(avatar_to(&o.observer)),
        avatars: o
            .avatars
            .iter()
            .map(|s| v1::observation::SeenAvatar {
                avatar: Some(avatar_to(&s.item)),
                distance: s.distance,
                bearing: s.bearing,
            })
            .collect(),
        objects: o
            .objects
            .iter()
            .map(|s| v1::observation::SeenObject {
                object: Some(object_to(&s.item)),
                distance: s.distance,
                bearing: s.bearing,
            })
            .collect(),
        summary: o.summary.clone(),
        truncated: o.truncated,
        radius: o.radius,
    }
}

pub fn world_info(c: &WorldConfig) -> v1::WorldInfo {
    v1::WorldInfo {
        name: c.name.clone(),
        description: c.description.clone(),
        bounds_min: Some(vec3_to(c.bounds_min)),
        bounds_max: Some(vec3_to(c.bounds_max)),
        spawn_point: Some(vec3_to(c.spawn_point)),
        ground_size: c.ground_size,
        sky: c.sky.clone(),
        time_of_day: c.time_of_day,
        ground: c.ground.clone(),
        scripts_enabled: c.scripts_enabled,
        worn_scripts: c.worn_scripts,
        terrain: c.terrain.as_ref().map(|t| t.asset.clone()).unwrap_or_default(),
    }
}

fn clamp_u32(v: usize) -> u32 {
    u32::try_from(v).unwrap_or(u32::MAX)
}

pub fn limits_to(c: &WorldConfig) -> v1::Limits {
    let l = &c.limits;
    v1::Limits {
        max_message_bytes: clamp_u32(MAX_MESSAGE_BYTES),
        max_chat_chars: clamp_u32(l.max_chat_chars),
        max_name_chars: clamp_u32(l.max_name_chars),
        max_objects: clamp_u32(l.max_objects),
        local_chat_radius: l.local_chat_radius,
        min_scale: l.min_scale,
        max_scale: l.max_scale,
        walk_speed: l.walk_speed,
        run_speed: l.run_speed,
        fly_speed: l.fly_speed,
        max_observe_radius: l.max_observe_radius,
        max_text_chars: clamp_u32(l.max_text_chars),
        max_script_bytes: clamp_u32(l.max_script_bytes),
        touch_radius: l.touch_radius,
        max_scripted_objects: clamp_u32(l.max_scripted_objects),
        max_inventory_items: clamp_u32(l.max_inventory_items),
        max_item_objects: clamp_u32(l.max_item_objects),
        max_worn_items: clamp_u32(l.max_worn_items),
    }
}

pub fn welcome(
    config: &WorldConfig,
    avatar: &w::Avatar,
    session_token: String,
    now_ms: i64,
) -> v1::Welcome {
    v1::Welcome {
        protocol_version: tv_proto::PROTOCOL_VERSION,
        user_id: avatar.user_id.0.clone(),
        avatar_id: avatar.id,
        role: role_to(avatar.role) as i32,
        session_token,
        world: Some(world_info(config)),
        limits: Some(limits_to(config)),
        tick_rate_hz: TICK_RATE_HZ,
        server_time_ms: now_ms,
        server_version: SERVER_VERSION.to_owned(),
        avatar: Some(avatar_to(avatar)),
    }
}

/// Splits the join-time world into `Snapshot` chunks: all avatars in the
/// first, at most [`SNAPSHOT_CHUNK`] objects in each, `last` on the final
/// one. There is always at least one chunk.
pub fn snapshot_chunks(
    avatars: Vec<v1::AvatarInfo>,
    objects: Vec<v1::ObjectInfo>,
) -> Vec<v1::Snapshot> {
    let mut chunks = Vec::with_capacity(objects.len() / SNAPSHOT_CHUNK + 1);
    let mut avatars = Some(avatars);
    let mut objects = objects.into_iter().peekable();
    loop {
        let batch: Vec<_> = objects.by_ref().take(SNAPSHOT_CHUNK).collect();
        let last = objects.peek().is_none();
        chunks.push(v1::Snapshot {
            avatars: avatars.take().unwrap_or_default(),
            objects: batch,
            last,
        });
        if last {
            return chunks;
        }
    }
}

/// The `AvatarStates` body for one recipient. Leaves out `exclude`'s own
/// entry unless the server is driving it; `None` if nothing is left.
pub fn avatar_states_to(
    updates: &[w::AvatarStateUpdate],
    exclude: Option<w::EntityId>,
    now_ms: i64,
) -> Option<S> {
    let states: Vec<_> = updates
        .iter()
        .filter(|u| u.server_driven || Some(u.id) != exclude)
        .map(|u| v1::avatar_states::Entry {
            avatar_id: u.id,
            transform: Some(transform_to(&u.transform)),
        })
        .collect();
    if states.is_empty() {
        None
    } else {
        Some(S::AvatarStates(v1::AvatarStates { server_time_ms: now_ms, states }))
    }
}

/// The `ScriptInfo` of `object`. `source` is its stored script (`None`: it
/// has none). `status` is what the engine says about it, or `None` when
/// scripting is switched off in this world, which reports a stored script as
/// `SCRIPT_STATE_DISABLED`.
///
/// A running script may carry an error too: the last request of it that the
/// world refused.
pub fn script_info(
    object: w::EntityId,
    source: Option<&str>,
    status: Option<&tv_script::ScriptStatus>,
) -> v1::ScriptInfo {
    let Some(source) = source else {
        return v1::ScriptInfo {
            object_id: object,
            state: v1::ScriptState::None as i32,
            ..Default::default()
        };
    };
    let (state, error) = match status {
        None => (v1::ScriptState::Disabled, None),
        Some(status) => {
            let state = match status.state {
                tv_script::ScriptState::Running => v1::ScriptState::Running,
                tv_script::ScriptState::Failed => v1::ScriptState::Failed,
            };
            (state, status.error.as_ref())
        }
    };
    v1::ScriptInfo {
        member: 0,
        object_id: object,
        source: source.to_owned(),
        state: state as i32,
        error: error.map(|e| e.message.clone()).unwrap_or_default(),
        error_line: error.and_then(|e| e.line).unwrap_or(0),
    }
}

/// The server message body for an event, or `None` for host-only events.
/// `AvatarStates` here carries every entry; use [`avatar_states_to`] per
/// recipient.
pub fn event_body(kind: &EventKind, now_ms: i64) -> Option<S> {
    Some(match kind {
        EventKind::AvatarJoined(a) => {
            S::AvatarJoined(v1::AvatarJoined { avatar: Some(avatar_to(a)) })
        }
        EventKind::AvatarLeft { id } => S::AvatarLeft(v1::AvatarLeft { avatar_id: *id }),
        EventKind::AvatarStates(updates) => return avatar_states_to(updates, None, now_ms),
        EventKind::AvatarCorrection { transform, reason } => {
            S::AvatarCorrection(v1::AvatarCorrection {
                transform: Some(transform_to(transform)),
                reason: reason.clone(),
            })
        }
        EventKind::AvatarUpdated(a) => {
            S::AvatarUpdated(v1::AvatarUpdated { avatar: Some(avatar_to(a)) })
        }
        EventKind::Chat(e) => S::ChatMessage(v1::ChatMessage { entry: Some(chat_entry_to(e)) }),
        EventKind::ChatHistory(entries) => {
            S::ChatHistory(v1::ChatHistory { entries: entries.iter().map(chat_entry_to).collect() })
        }
        EventKind::ObjectCreated { object, by } => S::ObjectCreated(v1::ObjectCreated {
            object: Some(object_to(object)),
            by_avatar_id: *by,
        }),
        EventKind::ObjectUpdated { object, by } => S::ObjectUpdated(v1::ObjectUpdated {
            object: Some(object_to(object)),
            by_avatar_id: *by,
        }),
        EventKind::InventoryList(items) => {
            S::InventoryList(v1::InventoryList { items: items.iter().map(item_to).collect() })
        }
        EventKind::InventoryUpdated(item) => {
            S::InventoryUpdated(v1::InventoryUpdated { item: Some(item_to(item)) })
        }
        EventKind::InventoryRemoved { id } => {
            S::InventoryRemoved(v1::InventoryRemoved { item_id: *id })
        }
        EventKind::AvatarWorn { avatar, items } => S::AvatarWorn(v1::AvatarWorn {
            avatar_id: *avatar,
            items: items.iter().map(item_to).collect(),
        }),
        EventKind::ObjectDeleted { id, by } => {
            S::ObjectDeleted(v1::ObjectDeleted { id: *id, by_avatar_id: *by })
        }
        EventKind::Observation(o) => S::Observation(observation_to(o)),
        EventKind::Kicked { reason } => S::Kicked(v1::Kicked { reason: reason.clone() }),
        EventKind::Ack => S::Ack(v1::Ack {}),
        EventKind::UserBanned { .. }
        | EventKind::UserUnbanned { .. }
        | EventKind::UserRoleChanged { .. }
        | EventKind::ObjectTouched { .. }
        | EventKind::AvatarSat { .. }
        | EventKind::AvatarStood { .. }
        | EventKind::ScriptRequested { .. }
        | EventKind::ScriptSubmitted { .. }
        | EventKind::ScriptCopied { .. }
        | EventKind::ItemScriptRequested { .. }
        | EventKind::ItemScriptSubmitted { .. }
        | EventKind::WornScriptStarted { .. }
        | EventKind::WornScriptStopped { .. } => return None,
    })
}
