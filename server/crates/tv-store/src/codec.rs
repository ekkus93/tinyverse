//! Conversions between rows and world types.
//!
//! Enums are stored as stable lowercase names (the same words the protocol
//! and the CLI use), never as Rust discriminants, so reordering a Rust enum
//! cannot change what a stored row means.

use rusqlite::Row;
use tv_world::{
    ClientKind, Color, EntityId, Material, Object, ObjectOrigin, ObjectSpec, Quat, Role, Shape,
    Vec3,
};

use crate::{StoreError, StoredValue, UserRecord};

pub(crate) fn shape_name(shape: Shape) -> &'static str {
    match shape {
        Shape::Box => "box",
        Shape::Sphere => "sphere",
        Shape::Cylinder => "cylinder",
        Shape::Cone => "cone",
        Shape::Wedge => "wedge",
        Shape::Plane => "plane",
    }
}

fn parse_shape(name: &str) -> Option<Shape> {
    Some(match name {
        "box" => Shape::Box,
        "sphere" => Shape::Sphere,
        "cylinder" => Shape::Cylinder,
        "cone" => Shape::Cone,
        "wedge" => Shape::Wedge,
        "plane" => Shape::Plane,
        _ => return None,
    })
}

pub(crate) fn material_name(material: Material) -> &'static str {
    match material {
        Material::Matte => "matte",
        Material::Glossy => "glossy",
        Material::Metal => "metal",
        Material::Glass => "glass",
        Material::Emissive => "emissive",
    }
}

fn parse_material(name: &str) -> Option<Material> {
    Some(match name {
        "matte" => Material::Matte,
        "glossy" => Material::Glossy,
        "metal" => Material::Metal,
        "glass" => Material::Glass,
        "emissive" => Material::Emissive,
        _ => return None,
    })
}

pub(crate) fn role_name(role: Role) -> &'static str {
    match role {
        Role::Visitor => "visitor",
        Role::Builder => "builder",
        Role::Owner => "owner",
    }
}

pub(crate) fn parse_role(name: &str) -> Option<Role> {
    Some(match name {
        "visitor" => Role::Visitor,
        "builder" => Role::Builder,
        "owner" => Role::Owner,
        _ => return None,
    })
}

pub(crate) fn kind_name(kind: ClientKind) -> &'static str {
    match kind {
        ClientKind::Human => "human",
        ClientKind::Agent => "agent",
        // Never the kind of a user; only chat spoken by an object carries it.
        ClientKind::Script => "script",
    }
}

fn parse_kind(name: &str) -> Option<ClientKind> {
    Some(match name {
        "human" => ClientKind::Human,
        "agent" => ClientKind::Agent,
        _ => return None,
    })
}

/// Columns read by [`object_from_row`], in order.
pub(crate) const OBJECT_COLUMNS: &str = "id, owner, name, shape, \
     pos_x, pos_y, pos_z, rot_x, rot_y, rot_z, rot_w, scale_x, scale_y, scale_z, \
     color_r, color_g, color_b, color_a, material, solid, locked, text, seat, water, \
     link_group, texture, mesh";

/// Decodes one `objects` row selected with [`OBJECT_COLUMNS`].
pub(crate) fn object_from_row(row: &Row<'_>) -> Result<Object, StoreError> {
    let raw_id: i64 =
        row.get(0).map_err(|e| StoreError::Corrupt(format!("object with unreadable id: {e}")))?;
    let corrupt = |what: String| StoreError::Corrupt(format!("object {raw_id}: {what}"));
    let id = positive_id(raw_id).ok_or_else(|| corrupt("id is not positive".to_owned()))?;
    let text = |i: usize| row.get::<_, String>(i).map_err(|e| corrupt(e.to_string()));
    let texture: String = row.get(25).map_err(|e| corrupt(e.to_string()))?;
    let mesh: String = row.get(26).map_err(|e| corrupt(e.to_string()))?;
    let real =
        |i: usize| row.get::<_, f64>(i).map(|v| v as f32).map_err(|e| corrupt(e.to_string()));
    let flag = |i: usize| row.get::<_, bool>(i).map_err(|e| corrupt(e.to_string()));
    let link_group: i64 = row.get(24).map_err(|e| corrupt(e.to_string()))?;
    let link_group = u64::try_from(link_group)
        .map_err(|_| corrupt(format!("link group {link_group} is negative")))?;

    let shape = text(3)?;
    let shape = parse_shape(&shape).ok_or_else(|| corrupt(format!("unknown shape {shape:?}")))?;
    let material = text(18)?;
    let material = parse_material(&material)
        .ok_or_else(|| corrupt(format!("unknown material {material:?}")))?;

    Ok(Object::new(
        id,
        text(1)?.into(),
        ObjectSpec {
            texture,
            mesh,
            name: text(2)?,
            shape,
            position: Vec3::new(real(4)?, real(5)?, real(6)?),
            rotation: Quat::from_xyzw(real(7)?, real(8)?, real(9)?, real(10)?),
            scale: Vec3::new(real(11)?, real(12)?, real(13)?),
            color: Color::new(real(14)?, real(15)?, real(16)?, real(17)?),
            material,
            solid: flag(19)?,
            locked: flag(20)?,
            text: text(21)?,
            seat: flag(22)?,
            water: flag(23)?,
            link_group,
        },
    ))
}

/// Additional columns selected only for placed objects, not inventory members.
pub(crate) const ORIGIN_COLUMNS: &str =
    "origin_creator, origin_copy, origin_transfer, origin_modify";

pub(crate) fn placed_object_from_row(row: &Row<'_>) -> Result<Object, StoreError> {
    let mut object = object_from_row(row)?;
    let corrupt = |e| StoreError::Corrupt(format!("object {} origin: {e}", object.id));
    let creator: Option<String> = row.get("origin_creator").map_err(corrupt)?;
    if let Some(creator) = creator {
        object.origin = Some(ObjectOrigin {
            creator: creator.into(),
            copy: row.get("origin_copy").map_err(corrupt)?,
            transfer: row.get("origin_transfer").map_err(corrupt)?,
            modify: row.get("origin_modify").map_err(corrupt)?,
        });
    }
    Ok(object)
}

/// The `kind` column of a `script_data` row.
pub(crate) fn value_kind(value: &StoredValue) -> &'static str {
    match value {
        StoredValue::Bool(_) => "bool",
        StoredValue::Number(_) => "number",
        StoredValue::Text(_) => "text",
    }
}

/// The `value` column of a `script_data` row. A NaN binds as NULL.
pub(crate) fn value_sql(value: &StoredValue) -> rusqlite::types::Value {
    use rusqlite::types::Value;
    match value {
        StoredValue::Bool(b) => Value::Integer(i64::from(*b)),
        StoredValue::Number(n) if n.is_nan() => Value::Null,
        StoredValue::Number(n) => Value::Real(*n),
        StoredValue::Text(t) => Value::Text(t.clone()),
    }
}

/// Columns read by [`script_data_from_row`], in order.
pub(crate) const SCRIPT_DATA_COLUMNS: &str = "d.object, d.key, d.kind, d.value";

/// Decodes one `script_data` row selected with [`SCRIPT_DATA_COLUMNS`] into
/// its object id, key and value.
pub(crate) fn script_data_from_row(
    row: &Row<'_>,
) -> Result<(EntityId, String, StoredValue), StoreError> {
    use rusqlite::types::ValueRef;
    let raw_id: i64 = row
        .get(0)
        .map_err(|e| StoreError::Corrupt(format!("script data with unreadable object id: {e}")))?;
    let corrupt =
        |what: String| StoreError::Corrupt(format!("script data of object {raw_id}: {what}"));
    let id = positive_id(raw_id).ok_or_else(|| corrupt("object id is not positive".to_owned()))?;
    let key: String = row.get(1).map_err(|e| corrupt(e.to_string()))?;
    let kind: String = row.get(2).map_err(|e| corrupt(format!("key {key:?}: {e}")))?;
    let raw = row.get_ref(3).map_err(|e| corrupt(format!("key {key:?}: {e}")))?;
    let value = match (kind.as_str(), raw) {
        ("bool", ValueRef::Integer(0)) => StoredValue::Bool(false),
        ("bool", ValueRef::Integer(1)) => StoredValue::Bool(true),
        ("number", ValueRef::Real(n)) => StoredValue::Number(n),
        ("number", ValueRef::Null) => StoredValue::Number(f64::NAN),
        ("text", ValueRef::Text(bytes)) => StoredValue::Text(
            String::from_utf8(bytes.to_vec())
                .map_err(|_| corrupt(format!("key {key:?}: text is not UTF-8")))?,
        ),
        (kind, raw) => {
            return Err(corrupt(format!(
                "key {key:?}: a {:?} value is not a valid {kind:?}",
                raw.data_type()
            )));
        }
    };
    Ok((id, key, value))
}

/// A stored id as an [`EntityId`], if it is positive.
pub(crate) fn positive_id(raw: i64) -> Option<EntityId> {
    u64::try_from(raw).ok().filter(|&id| id > 0)
}

/// Columns read by [`user_from_row`], in order.
pub(crate) const USER_COLUMNS: &str = "id, name, kind, role, created_ms, last_seen_ms, banned, token_sha256 IS NOT NULL, last_banned_ms, token_sha256";

/// Decodes one `users` row selected with [`USER_COLUMNS`].
pub(crate) fn user_from_row(row: &Row<'_>) -> Result<UserRecord, StoreError> {
    let id: String =
        row.get(0).map_err(|e| StoreError::Corrupt(format!("user with unreadable id: {e}")))?;
    let corrupt = |what: String| StoreError::Corrupt(format!("user {id}: {what}"));
    let kind: String = row.get(2).map_err(|e| corrupt(e.to_string()))?;
    let kind = parse_kind(&kind).ok_or_else(|| corrupt(format!("unknown kind {kind:?}")))?;
    let role: String = row.get(3).map_err(|e| corrupt(e.to_string()))?;
    let role = parse_role(&role).ok_or_else(|| corrupt(format!("unknown role {role:?}")))?;
    Ok(UserRecord {
        name: row.get(1).map_err(|e| corrupt(e.to_string()))?,
        kind,
        role,
        created_ms: row.get(4).map_err(|e| corrupt(e.to_string()))?,
        last_seen_ms: row.get(5).map_err(|e| corrupt(e.to_string()))?,
        banned: row.get(6).map_err(|e| corrupt(e.to_string()))?,
        has_token: row.get(7).map_err(|e| corrupt(e.to_string()))?,
        last_banned_ms: row.get(8).map_err(|e| corrupt(e.to_string()))?,
        token_id: row
            .get::<_, Option<String>>(9)
            .map_err(|e| corrupt(e.to_string()))?
            .map(|digest| crate::token_id(&digest)),
        id: id.into(),
    })
}
