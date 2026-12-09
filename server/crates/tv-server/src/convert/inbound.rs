//! Client messages to world commands.
//!
//! Inbound rules: a sub-message the command cannot do without (a position, a
//! target, a spec, a transform) is `INVALID_ARGUMENT` naming the field. Other
//! missing sub-messages take a neutral value: an object's colour white, an
//! appearance colour all-zero ("not set; the client uses its default"),
//! rotation identity (also for an all-zero quaternion), scale one, velocity
//! zero. Unspecified
//! enums take their documented default (walk, local, matte, human); an
//! unspecified shape on create or role in `SetRole` is refused, and so is any
//! enum number the schema does not define.

use super::*;

/// The rate-limit class of a client message body; `None` for `Hello`.
pub fn message_type(body: &C) -> Option<MessageType> {
    Some(match body {
        C::Hello(_) => return None,
        C::AvatarState(_) => MessageType::AvatarState,
        C::MoveTo(_) => MessageType::MoveTo,
        C::Stop(_) => MessageType::Stop,
        C::Chat(_) => MessageType::Chat,
        C::ChatHistoryRequest(_) => MessageType::ChatHistoryRequest,
        C::ObjectCreate(_) => MessageType::ObjectCreate,
        C::ObjectUpdate(_) => MessageType::ObjectUpdate,
        C::ObjectDelete(_) => MessageType::ObjectDelete,
        // Shares ObjectDelete's budget: it is the same edit with a check first.
        C::ObjectDeleteGuarded(_) => MessageType::ObjectDelete,
        C::ObjectLink(_) => MessageType::ObjectLink,
        C::ObjectUnlink(_) => MessageType::ObjectUnlink,
        C::ObjectDuplicate(_) => MessageType::ObjectDuplicate,
        C::Observe(_) => MessageType::Observe,
        C::SetAppearance(_) => MessageType::SetAppearance,
        C::Admin(_) => MessageType::Admin,
        C::Ping(_) => MessageType::Ping,
        C::ObjectTouch(_) => MessageType::ObjectTouch,
        C::AssetPut(_) => MessageType::AssetPut,
        C::AssetGet(_) => MessageType::AssetGet,
        C::Sit(_) => MessageType::Sit,
        C::Stand(_) => MessageType::Stand,
        C::ScriptSet(_) => MessageType::ScriptSet,
        C::ScriptGet(_) => MessageType::ScriptGet,
        C::InventoryRequest(_) => MessageType::InventoryRequest,
        C::InventoryTake(_) => MessageType::InventoryTake,
        C::InventoryPlace(_) => MessageType::InventoryPlace,
        C::InventoryRename(_) => MessageType::InventoryRename,
        C::InventoryDelete(_) => MessageType::InventoryDelete,
        C::InventoryGive(_) => MessageType::InventoryGive,
        C::InventorySetFlags(_) => MessageType::InventorySetFlags,
        C::InventoryWear(_) => MessageType::InventoryWear,
        C::InventoryTakeOff(_) => MessageType::InventoryTakeOff,
        C::InventoryFit(_) => MessageType::InventoryFit,
        // An item's script shares the buckets of an object's script, and its
        // run-while-worn switch those of the other item settings.
        C::InventoryScriptGet(_) => MessageType::ScriptGet,
        C::InventoryScriptSet(_) => MessageType::ScriptSet,
        C::InventoryRunWhileWornSet(_) => MessageType::InventorySetFlags,
    })
}

pub fn vec3_from(v: &v1::Vec3) -> w::Vec3 {
    w::Vec3::new(v.x, v.y, v.z)
}

fn required_vec3(v: Option<&v1::Vec3>, field: &str) -> Result<w::Vec3, Refusal> {
    v.map(vec3_from).ok_or_else(|| Refusal::missing(field))
}

/// A rotation; an all-zero quaternion is identity.
pub fn quat_from(q: &v1::Quat) -> w::Quat {
    if q.x == 0.0 && q.y == 0.0 && q.z == 0.0 && q.w == 0.0 {
        w::Quat::IDENTITY
    } else {
        w::Quat::from_xyzw(q.x, q.y, q.z, q.w)
    }
}

pub fn color_from(c: Option<&v1::Color>) -> w::Color {
    c.map_or(w::Color::WHITE, |c| w::Color::new(c.r, c.g, c.b, c.a))
}

/// The colour that means "not chosen; the client uses its default".
pub const UNSET_COLOR: w::Color = w::Color::new(0.0, 0.0, 0.0, 0.0);

/// An appearance colour: a missing one is [`UNSET_COLOR`], not white, so
/// clients can tell "not chosen" from "white".
pub fn appearance_color_from(c: Option<&v1::Color>) -> w::Color {
    c.map_or(UNSET_COLOR, |c| w::Color::new(c.r, c.g, c.b, c.a))
}

/// An appearance; a missing one has every colour unset and empty presets.
pub fn appearance_from(a: Option<&v1::Appearance>) -> w::Appearance {
    let default = v1::Appearance::default();
    let a = a.unwrap_or(&default);
    w::Appearance {
        body_color: appearance_color_from(a.body_color.as_ref()),
        body_preset: a.body_preset.clone(),
        skin_color: appearance_color_from(a.skin_color.as_ref()),
        hair_color: appearance_color_from(a.hair_color.as_ref()),
        hair_style: a.hair_style.clone(),
        outfit: a.outfit.clone(),
        top_color: appearance_color_from(a.top_color.as_ref()),
        bottom_color: appearance_color_from(a.bottom_color.as_ref()),
    }
}

fn unknown_enum(field: &str, name: &str, value: i32) -> Refusal {
    Refusal::invalid(format!("`{field}`: {value} is not a valid {name}"))
}

pub fn client_kind_from(value: i32, field: &str) -> Result<w::ClientKind, Refusal> {
    match v1::ClientKind::try_from(value) {
        Ok(v1::ClientKind::Unspecified | v1::ClientKind::Human) => Ok(w::ClientKind::Human),
        Ok(v1::ClientKind::Agent) => Ok(w::ClientKind::Agent),
        Ok(v1::ClientKind::Script) => Err(Refusal::invalid(format!(
            "`{field}`: CLIENT_KIND_SCRIPT is not a kind a client may have"
        ))),
        Err(_) => Err(unknown_enum(field, "ClientKind", value)),
    }
}

pub fn move_mode_from(value: i32, field: &str) -> Result<w::MoveMode, Refusal> {
    match v1::MoveMode::try_from(value) {
        Ok(v1::MoveMode::Unspecified | v1::MoveMode::Walk) => Ok(w::MoveMode::Walk),
        Ok(v1::MoveMode::Run) => Ok(w::MoveMode::Run),
        Ok(v1::MoveMode::Fly) => Ok(w::MoveMode::Fly),
        Err(_) => Err(unknown_enum(field, "MoveMode", value)),
    }
}

pub fn attach_point_from(value: i32, field: &str) -> Result<w::AttachPoint, Refusal> {
    match v1::AttachPoint::try_from(value) {
        Ok(v1::AttachPoint::Head) => Ok(w::AttachPoint::Head),
        Ok(v1::AttachPoint::LeftHand) => Ok(w::AttachPoint::LeftHand),
        Ok(v1::AttachPoint::RightHand) => Ok(w::AttachPoint::RightHand),
        Ok(v1::AttachPoint::Back) => Ok(w::AttachPoint::Back),
        Ok(v1::AttachPoint::Chest) => Ok(w::AttachPoint::Chest),
        Ok(v1::AttachPoint::Unspecified) => Err(Refusal::missing(field)),
        Err(_) => Err(unknown_enum(field, "AttachPoint", value)),
    }
}

pub fn chat_channel_from(value: i32, field: &str) -> Result<w::ChatChannel, Refusal> {
    match v1::ChatChannel::try_from(value) {
        Ok(v1::ChatChannel::Unspecified | v1::ChatChannel::Local) => Ok(w::ChatChannel::Local),
        Ok(v1::ChatChannel::World) => Ok(w::ChatChannel::World),
        Err(_) => Err(unknown_enum(field, "ChatChannel", value)),
    }
}

pub fn material_from(value: i32, field: &str) -> Result<w::Material, Refusal> {
    match v1::Material::try_from(value) {
        Ok(v1::Material::Unspecified | v1::Material::Matte) => Ok(w::Material::Matte),
        Ok(v1::Material::Glossy) => Ok(w::Material::Glossy),
        Ok(v1::Material::Metal) => Ok(w::Material::Metal),
        Ok(v1::Material::Glass) => Ok(w::Material::Glass),
        Ok(v1::Material::Emissive) => Ok(w::Material::Emissive),
        Err(_) => Err(unknown_enum(field, "Material", value)),
    }
}

/// A shape; `SHAPE_UNSPECIFIED` is refused because there is no sensible default.
pub fn shape_from(value: i32, field: &str) -> Result<w::Shape, Refusal> {
    match v1::Shape::try_from(value) {
        Ok(v1::Shape::Unspecified) => Err(Refusal::invalid(format!(
            "`{field}` is required (SHAPE_BOX, SHAPE_SPHERE, SHAPE_CYLINDER, SHAPE_CONE, \
             SHAPE_WEDGE or SHAPE_PLANE)"
        ))),
        Ok(v1::Shape::Box) => Ok(w::Shape::Box),
        Ok(v1::Shape::Sphere) => Ok(w::Shape::Sphere),
        Ok(v1::Shape::Cylinder) => Ok(w::Shape::Cylinder),
        Ok(v1::Shape::Cone) => Ok(w::Shape::Cone),
        Ok(v1::Shape::Wedge) => Ok(w::Shape::Wedge),
        Ok(v1::Shape::Plane) => Ok(w::Shape::Plane),
        Err(_) => Err(unknown_enum(field, "Shape", value)),
    }
}

/// A role; `ROLE_UNSPECIFIED` is refused.
pub fn role_from(value: i32, field: &str) -> Result<w::Role, Refusal> {
    match v1::Role::try_from(value) {
        Ok(v1::Role::Unspecified) => Err(Refusal::invalid(format!(
            "`{field}` is required (ROLE_VISITOR, ROLE_BUILDER or ROLE_OWNER)"
        ))),
        Ok(v1::Role::Visitor) => Ok(w::Role::Visitor),
        Ok(v1::Role::Builder) => Ok(w::Role::Builder),
        Ok(v1::Role::Owner) => Ok(w::Role::Owner),
        Err(_) => Err(unknown_enum(field, "Role", value)),
    }
}

pub fn transform_from(
    t: Option<&v1::AvatarTransform>,
    field: &str,
) -> Result<w::AvatarTransform, Refusal> {
    let t = t.ok_or_else(|| Refusal::missing(field))?;
    Ok(w::AvatarTransform {
        position: required_vec3(t.position.as_ref(), &format!("{field}.position"))?,
        yaw: t.yaw,
        velocity: t.velocity.as_ref().map_or(w::Vec3::ZERO, vec3_from),
        move_mode: move_mode_from(t.move_mode, &format!("{field}.move_mode"))?,
        animation: t.animation.clone(),
        // Only the world seats an avatar; a client cannot say it is seated.
        seated_on: None,
    })
}

pub fn spec_from(s: Option<&v1::ObjectSpec>, field: &str) -> Result<w::ObjectSpec, Refusal> {
    let s = s.ok_or_else(|| Refusal::missing(field))?;
    Ok(w::ObjectSpec {
        mesh: s.mesh.clone(),
        texture: s.texture.clone(),
        name: s.name.clone(),
        shape: shape_from(s.shape, &format!("{field}.shape"))?,
        position: required_vec3(s.position.as_ref(), &format!("{field}.position"))?,
        rotation: s.rotation.as_ref().map_or(w::Quat::IDENTITY, quat_from),
        scale: s.scale.as_ref().map_or(w::Vec3::ONE, vec3_from),
        color: color_from(s.color.as_ref()),
        material: material_from(s.material, &format!("{field}.material"))?,
        solid: s.solid,
        locked: s.locked,
        text: s.text.clone(),
        seat: s.seat,
        water: s.water,
        link_group: 0,
    })
}

/// The patch of an `ObjectUpdate`: absent fields stay unchanged.
pub fn patch_from(u: &v1::ObjectUpdate) -> Result<w::ObjectPatch, Refusal> {
    Ok(w::ObjectPatch {
        name: u.name.clone(),
        shape: u.shape.map(|s| shape_from(s, "object_update.shape")).transpose()?,
        position: u.position.as_ref().map(vec3_from),
        rotation: u.rotation.as_ref().map(quat_from),
        scale: u.scale.as_ref().map(vec3_from),
        color: u.color.as_ref().map(|c| color_from(Some(c))),
        material: u.material.map(|m| material_from(m, "object_update.material")).transpose()?,
        solid: u.solid,
        locked: u.locked,
        text: u.text.clone(),
        seat: u.seat,
        water: u.water,
        texture: u.texture.clone(),
        mesh: u.mesh.clone(),
    })
}

fn user_id(id: &str, field: &str) -> Result<w::UserId, Refusal> {
    if id.trim().is_empty() { Err(Refusal::missing(field)) } else { Ok(w::UserId(id.to_owned())) }
}

/// The world command for a client message body. `Hello` and `Ping` are not
/// commands; they are answered by the session and give `BAD_REQUEST` here.
pub fn command_from(body: &C) -> Result<Command, Refusal> {
    Ok(match body {
        C::Hello(_) => return Err(Refusal::bad_request("Hello may only be sent once")),
        C::Ping(_) => return Err(Refusal::bad_request("Ping is not a world command")),
        C::AvatarState(s) => {
            Command::AvatarState(transform_from(s.transform.as_ref(), "avatar_state.transform")?)
        }
        C::MoveTo(m) => Command::MoveTo {
            target: required_vec3(m.target.as_ref(), "move_to.target")?,
            mode: move_mode_from(m.mode, "move_to.mode")?,
        },
        C::Stop(_) => Command::Stop,
        C::Chat(c) => Command::Chat {
            channel: chat_channel_from(c.channel, "chat.channel")?,
            text: c.text.clone(),
        },
        C::ChatHistoryRequest(r) => {
            Command::ChatHistory { since_ms: r.since_ms, limit: r.limit as usize }
        }
        C::ObjectCreate(c) => {
            Command::ObjectCreate(spec_from(c.spec.as_ref(), "object_create.spec")?)
        }
        C::ObjectUpdate(u) => Command::ObjectUpdate { id: u.id, patch: patch_from(u)? },
        C::ObjectDelete(d) => Command::ObjectDelete { id: d.id },
        C::ObjectDeleteGuarded(d) => {
            Command::ObjectDeleteGuarded { id: d.id, expected: d.expected_ids.clone() }
        }
        C::ObjectLink(l) => Command::ObjectLink { ids: l.object_ids.clone() },
        C::ObjectUnlink(u) => Command::ObjectUnlink { id: u.object_id },
        C::ObjectDuplicate(d) => Command::ObjectDuplicate {
            id: d.object_id,
            offset: required_vec3(d.offset.as_ref(), "object_duplicate.offset")?,
        },
        C::InventoryRequest(_) => Command::InventoryRequest,
        C::InventoryTake(t) => Command::InventoryTake { object_id: t.object_id },
        C::InventoryPlace(p) => Command::InventoryPlace {
            item_id: p.item_id,
            position: required_vec3(p.position.as_ref(), "inventory_place.position")?,
        },
        C::InventoryRename(r) => {
            Command::InventoryRename { item_id: r.item_id, name: r.name.clone() }
        }
        C::InventoryDelete(d) => Command::InventoryDelete { item_id: d.item_id },
        C::InventoryGive(g) => {
            Command::InventoryGive { item_id: g.item_id, avatar_id: g.avatar_id }
        }
        C::InventorySetFlags(f) => Command::InventorySetFlags {
            item_id: f.item_id,
            copy: f.copy,
            transfer: f.transfer,
            modify: f.modify,
        },
        C::InventoryWear(x) => Command::InventoryWear {
            item_id: x.item_id,
            point: attach_point_from(x.point, "inventory_wear.point")?,
        },
        C::InventoryTakeOff(x) => Command::InventoryTakeOff { item_id: x.item_id },
        C::InventoryScriptGet(x) => {
            Command::InventoryScriptGet { item_id: x.item_id, member: x.member }
        }
        C::InventoryScriptSet(x) => Command::InventoryScriptSet {
            item_id: x.item_id,
            member: x.member,
            source: x.source.clone(),
        },
        C::InventoryRunWhileWornSet(x) => Command::InventoryRunWhileWornSet {
            item_id: x.item_id,
            run_while_worn: x.run_while_worn,
        },
        C::InventoryFit(x) => Command::InventoryFit {
            item_id: x.item_id,
            position: x.position.as_ref().map_or(w::Vec3::ZERO, vec3_from),
            rotation: x.rotation.as_ref().map_or(w::Quat::IDENTITY, quat_from),
            // An unset scale is 1, 1, 1; an explicit zero is out of range.
            scale: x.scale.as_ref().map_or(w::Vec3::ONE, vec3_from),
        },
        C::Observe(o) => Command::Observe { radius: o.radius },
        C::ObjectTouch(t) => Command::ObjectTouch { id: t.object_id, member: t.member },
        // Images are kept by the hub, not the world: the session sends these to the hub (SPEC 21).
        C::AssetPut(_) | C::AssetGet(_) => {
            return Err(Refusal::bad_request("asset messages are not world commands"));
        }
        C::Sit(s) => Command::Sit { id: s.object_id },
        C::Stand(_) => Command::Stand,
        C::ScriptGet(g) => Command::ScriptGet { id: g.object_id },
        C::ScriptSet(s) => Command::ScriptSet { id: s.object_id, source: s.source.clone() },
        C::SetAppearance(s) => {
            let appearance = s.appearance.as_ref();
            if appearance.is_none() {
                return Err(Refusal::missing("set_appearance.appearance"));
            }
            Command::SetAppearance(appearance_from(appearance))
        }
        C::Admin(a) => {
            use v1::admin::Action;
            match a.action.as_ref() {
                None => {
                    return Err(Refusal::invalid(
                        "`admin` needs one of `kick`, `ban`, `unban` or `set_role`",
                    ));
                }
                Some(Action::Kick(k)) => Command::Kick {
                    user_id: user_id(&k.user_id, "admin.kick.user_id")?,
                    reason: k.reason.clone(),
                },
                Some(Action::Ban(b)) => Command::Ban {
                    user_id: user_id(&b.user_id, "admin.ban.user_id")?,
                    reason: b.reason.clone(),
                },
                Some(Action::Unban(u)) => {
                    Command::Unban { user_id: user_id(&u.user_id, "admin.unban.user_id")? }
                }
                Some(Action::SetRole(s)) => Command::SetRole {
                    user_id: user_id(&s.user_id, "admin.set_role.user_id")?,
                    role: role_from(s.role, "admin.set_role.role")?,
                },
            }
        }
    })
}
