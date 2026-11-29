//! Conversions between world values and what a script sees: colours as
//! `"#rrggbb"`, rotations as yaw, pitch and roll in degrees, vectors as
//! `{x, y, z}`.

use glam::EulerRot;
use mlua::{Lua, Table};
use tv_world::{ClientKind, Color, Material, Quat, Vec3};

use crate::shared::Who;

pub(crate) const MATERIALS: &str = "matte, glossy, metal, glass, emissive";

pub(crate) fn material_name(material: Material) -> &'static str {
    match material {
        Material::Matte => "matte",
        Material::Glossy => "glossy",
        Material::Metal => "metal",
        Material::Glass => "glass",
        Material::Emissive => "emissive",
    }
}

pub(crate) fn material(name: &str) -> Option<Material> {
    Some(match name.trim().to_ascii_lowercase().as_str() {
        "matte" => Material::Matte,
        "glossy" => Material::Glossy,
        "metal" => Material::Metal,
        "glass" => Material::Glass,
        "emissive" => Material::Emissive,
        _ => return None,
    })
}

fn channel(value: f32) -> u8 {
    (value.clamp(0.0, 1.0) * 255.0).round() as u8
}

/// `"#rrggbb"`, or `"#rrggbbaa"` when the colour is not opaque.
pub(crate) fn color_hex(color: Color) -> String {
    let rgb = format!("#{:02x}{:02x}{:02x}", channel(color.r), channel(color.g), channel(color.b));
    if channel(color.a) == 255 { rgb } else { format!("{rgb}{:02x}", channel(color.a)) }
}

/// Parses `"#rrggbb"` or `"#rrggbbaa"` (the `#` may be left out).
pub(crate) fn parse_color(text: &str) -> Option<Color> {
    let hex = text.trim();
    let hex = hex.strip_prefix('#').unwrap_or(hex);
    if !(hex.len() == 6 || hex.len() == 8) || !hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    let channel = |i: usize| -> Option<f32> {
        Some(f32::from(u8::from_str_radix(&hex[i..i + 2], 16).ok()?) / 255.0)
    };
    let a = if hex.len() == 8 { channel(6)? } else { 1.0 };
    Some(Color::new(channel(0)?, channel(2)?, channel(4)?, a))
}

/// A rotation from yaw (about y), pitch (about x) and roll (about z) in
/// degrees, applied in Unity's order: z, then x, then y.
pub(crate) fn rotation(yaw: f32, pitch: f32, roll: f32) -> Quat {
    Quat::from_euler(EulerRot::YXZ, yaw.to_radians(), pitch.to_radians(), roll.to_radians())
}

/// Yaw, pitch and roll in degrees, rounded to a thousandth of a degree.
pub(crate) fn yaw_pitch_roll(rotation: Quat) -> [f64; 3] {
    let (y, x, z) = rotation.normalize().to_euler(EulerRot::YXZ);
    let degrees = |radians: f32| {
        let d = (f64::from(radians.to_degrees()) * 1000.0).round() / 1000.0;
        if d == 0.0 { 0.0 } else { d }
    };
    [degrees(y), degrees(x), degrees(z)]
}

/// A world number as a script should see it: `0.1` rather than
/// `0.10000000149011612`.
pub(crate) fn number(value: f32) -> f64 {
    let text = value.to_string();
    text.parse().unwrap_or(f64::from(value))
}

pub(crate) fn kind_name(kind: ClientKind) -> &'static str {
    match kind {
        ClientKind::Human => "human",
        ClientKind::Agent => "agent",
        ClientKind::Script => "script",
    }
}

pub(crate) fn vec_table(lua: &Lua, v: Vec3) -> mlua::Result<Table> {
    lua.create_sequence_from([number(v.x), number(v.y), number(v.z)])
}

pub(crate) fn who_table(lua: &Lua, who: &Who) -> mlua::Result<Table> {
    let table = lua.create_table()?;
    table.raw_set("id", who.id)?;
    table.raw_set("name", who.name.as_str())?;
    table.raw_set("kind", kind_name(who.kind))?;
    table.raw_set("position", vec_table(lua, who.position)?)?;
    if let Some(seat) = who.seated_on {
        table.raw_set("seated_on", seat)?;
    }
    Ok(table)
}

/// The first `max` characters of `text`.
pub(crate) fn truncate(text: &str, max: usize) -> String {
    match text.char_indices().nth(max) {
        Some((end, _)) => text[..end].to_owned(),
        None => text.to_owned(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn colours_round_trip() {
        let c = parse_color("#ff8000").unwrap();
        assert_eq!(color_hex(c), "#ff8000");
        assert_eq!(color_hex(parse_color("00ff0080").unwrap()), "#00ff0080");
        assert!(parse_color("#ff80").is_none());
        assert!(parse_color("#gg0000").is_none());
        assert!(parse_color("#ffé000").is_none());
    }

    #[test]
    fn rotations_round_trip_in_unity_order() {
        let q = rotation(90.0, 0.0, 0.0);
        assert!((q * Vec3::Z - Vec3::X).length() < 1e-5);
        let [yaw, pitch, roll] = yaw_pitch_roll(rotation(30.0, 20.0, 10.0));
        assert_eq!((yaw, pitch, roll), (30.0, 20.0, 10.0));
        // Unity: Euler(x = 90, y = 90, z = 0) maps +y to +x.
        let q = rotation(90.0, 90.0, 0.0);
        assert!((q * Vec3::Y - Vec3::X).length() < 1e-5);
    }

    #[test]
    fn numbers_look_like_they_were_typed() {
        assert_eq!(number(0.1), 0.1);
        assert_eq!(number(2.5), 2.5);
    }

    #[test]
    fn truncation_counts_characters() {
        assert_eq!(truncate("héllo", 2), "hé");
        assert_eq!(truncate("hi", 5), "hi");
    }
}
