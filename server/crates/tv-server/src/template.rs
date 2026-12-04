//! World templates: ready-made places a new world can start from.
//!
//! A template is a TOML file under `crates/tv-server/templates/`, compiled
//! into the binary. It holds a title and description (for `template list`),
//! a `[world]` table with defaults for `world.toml`, and a list of
//! `[[object]]` primitives that `init --template` creates, owned by the
//! world's owner. A `[world.terrain]` table (`seed`, `height`, `flat`) asks
//! for rolling hills, made by `init` as `terrain generate` makes them. Objects are checked by the same rules `tv-world` enforces
//! (by actually creating them in a scratch world), so a template that loads
//! is a template the server would have accepted object by object.
//!
//! The format of one object (every key but `shape` and the position is
//! optional):
//!
//! ```toml
//! [[object]]
//! name = "table"                 # up to 64 characters
//! shape = "box"                  # box, sphere, cylinder, cone, wedge, plane
//! position = [0, 0.75, 2]        # centre, metres; or `at = [[x, y, z], ...]`
//! rotation = [0, 90, 0]          # Euler degrees, applied z, x, y (Unity's order)
//! scale = [1.6, 0.05, 0.9]       # metres per axis, 0.01..64
//! color = "#8a6a4a"              # sRGB hex, optionally with alpha (#rrggbbaa)
//! material = "matte"             # matte, glossy, metal, glass, emissive
//! solid = true                   # avatars collide (default true)
//! locked = true                  # only the owner may edit (default true)
//! text = "Open daily"            # floating text above it, up to 100 characters
//! seat = true                    # avatars can sit on it (default false)
//! script = "door"                # an example script it starts with (see below)
//! repeat = 5                     # copies, each `step` further on (default 1)
//! step = [2, 0, 0]
//! ```
//!
//! `at` lists several positions for one otherwise identical object (trees,
//! posts); `repeat` and `step` apply to each of them.
//!
//! `script` names one of the example scripts of the repository's
//! `scripts/lua/` directory, compiled into the binary: `door`, `lamp`,
//! `campfire`, `clock` or `counter` (see [`EXAMPLE_SCRIPTS`]). `init` stores
//! the script with the object, so the world starts with it running; the
//! object's owner can read and change it like any other script. A template
//! with many scripts of its own keeps them in a folder beside it and names
//! them `<template>/<name>` (see [`TEMPLATE_SCRIPTS`]).

use anyhow::{Context, bail};
use glam::{EulerRot, Quat, Vec3};
use serde::Deserialize;
use tv_world::{
    Appearance, ClientKind, Color, Command, EntityId, JoinRequest, Material, Object, ObjectSpec,
    Role, Shape, UserId, World, WorldConfig,
};

use crate::config::{Bounds, WorldFile};

/// The template `init` uses when none is named: today's empty plane.
pub const DEFAULT_TEMPLATE: &str = "empty";

/// Most objects one template may hold. Far below the world's own limit, so a
/// templated world leaves plenty of room to build.
pub const MAX_TEMPLATE_OBJECTS: usize = 1000;

/// The example scripts a template object can start with (`script = "name"`):
/// name and Lua source, from the repository's `scripts/lua/`.
pub const EXAMPLE_SCRIPTS: &[(&str, &str)] = &[
    ("door", include_str!("../../../../scripts/lua/door.lua")),
    ("lamp", include_str!("../../../../scripts/lua/lamp.lua")),
    ("campfire", include_str!("../../../../scripts/lua/campfire.lua")),
    ("clock", include_str!("../../../../scripts/lua/clock.lua")),
    ("counter", include_str!("../../../../scripts/lua/counter.lua")),
];

/// Scripts that belong to one template: `<template>/<name>` and Lua source,
/// from `crates/tv-server/templates/<template>/`. A template object names
/// one the same way as an example script (`script = "teaparty/teacup"`).
pub const TEMPLATE_SCRIPTS: &[(&str, &str)] = &[
    ("teaparty/alice_armchair", include_str!("../templates/teaparty/alice_armchair.lua")),
    ("teaparty/dormouse", include_str!("../templates/teaparty/dormouse.lua")),
    ("teaparty/dormouse_2", include_str!("../templates/teaparty/dormouse_2.lua")),
    ("teaparty/dormouse_3", include_str!("../templates/teaparty/dormouse_3.lua")),
    ("teaparty/drink_me_bottle", include_str!("../templates/teaparty/drink_me_bottle.lua")),
    ("teaparty/drink_me_bottle_2", include_str!("../templates/teaparty/drink_me_bottle_2.lua")),
    ("teaparty/eat_me_cake", include_str!("../templates/teaparty/eat_me_cake.lua")),
    ("teaparty/hatter_hat", include_str!("../templates/teaparty/hatter_hat.lua")),
    ("teaparty/hatter_watch", include_str!("../templates/teaparty/hatter_watch.lua")),
    ("teaparty/march_hare", include_str!("../templates/teaparty/march_hare.lua")),
    (
        "teaparty/move_one_place_on_bell",
        include_str!("../templates/teaparty/move_one_place_on_bell.lua"),
    ),
    ("teaparty/pouring_teapot", include_str!("../templates/teaparty/pouring_teapot.lua")),
    ("teaparty/pouring_teapot_2", include_str!("../templates/teaparty/pouring_teapot_2.lua")),
    ("teaparty/teacup", include_str!("../templates/teaparty/teacup.lua")),
];

/// The source of the script called `name`: an example script, or one of a
/// template's own.
pub fn example_script(name: &str) -> Option<&'static str> {
    EXAMPLE_SCRIPTS
        .iter()
        .chain(TEMPLATE_SCRIPTS)
        .find(|(n, _)| *n == name)
        .map(|(_, source)| *source)
}

/// The built-in templates: file name (the template's name) and contents.
const BUILT_IN: &[(&str, &str)] = &[
    ("empty", include_str!("../templates/empty.toml")),
    ("room", include_str!("../templates/room.toml")),
    ("house", include_str!("../templates/house.toml")),
    ("town", include_str!("../templates/town.toml")),
    ("island", include_str!("../templates/island.toml")),
    ("hills", include_str!("../templates/hills.toml")),
    ("teaparty", include_str!("../templates/teaparty.toml")),
];

/// A loaded, validated template.
#[derive(Clone, Debug, PartialEq)]
pub struct Template {
    /// The name `--template` takes, such as `island`.
    pub name: String,
    /// A short display name, such as "Island".
    pub title: String,
    /// One or two sentences for people choosing a template.
    pub description: String,
    /// `world.toml` as this template starts it (name and description are
    /// defaults that `init --name` and `--description` override).
    pub world: WorldFile,
    /// The objects, normalised the way the world stores them.
    pub objects: Vec<ObjectSpec>,
    /// For each of `objects`, in the same order, the name of the example
    /// script it starts with, if any.
    pub scripts: Vec<Option<String>>,
    /// The hills `init` makes, if the template has any (SPEC 23).
    pub terrain: Option<TerrainSpec>,
}

/// Rolling hills a template asks for: as `terrain generate --seed --height --flat`.
#[derive(Clone, Copy, Debug, PartialEq, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TerrainSpec {
    pub seed: u32,
    /// The highest the hills rise, in metres.
    pub height: f32,
    /// Ground within this many metres of the origin stays flat at y = 0.
    pub flat: f32,
}

#[derive(Debug, Deserialize)]
#[serde(deny_unknown_fields)]
struct TemplateFile {
    title: String,
    description: String,
    #[serde(default)]
    world: WorldDefaults,
    #[serde(default, rename = "object")]
    objects: Vec<ObjectEntry>,
}

/// The keys of `world.toml` a template may set.
#[derive(Debug, Default, Deserialize)]
#[serde(deny_unknown_fields)]
struct WorldDefaults {
    name: Option<String>,
    description: Option<String>,
    spawn_point: Option<[f32; 3]>,
    ground_size: Option<f32>,
    ground: Option<String>,
    sky: Option<String>,
    time_of_day: Option<f32>,
    bounds: Option<Bounds>,
    terrain: Option<TerrainSpec>,
}

#[derive(Debug, Deserialize)]
#[serde(deny_unknown_fields)]
struct ObjectEntry {
    #[serde(default)]
    name: String,
    shape: String,
    position: Option<[f32; 3]>,
    at: Option<Vec<[f32; 3]>>,
    #[serde(default)]
    rotation: [f32; 3],
    #[serde(default = "one")]
    scale: [f32; 3],
    #[serde(default = "white")]
    color: String,
    #[serde(default = "matte")]
    material: String,
    #[serde(default = "yes")]
    solid: bool,
    #[serde(default = "yes")]
    locked: bool,
    #[serde(default)]
    text: String,
    #[serde(default)]
    seat: bool,
    #[serde(default)]
    water: bool,
    script: Option<String>,
    #[serde(default = "single")]
    repeat: u32,
    #[serde(default)]
    step: [f32; 3],
}

fn one() -> [f32; 3] {
    [1.0; 3]
}
fn white() -> String {
    "#ffffff".to_owned()
}
fn matte() -> String {
    "matte".to_owned()
}
fn yes() -> bool {
    true
}
fn single() -> u32 {
    1
}

/// The names of the built-in templates, in the order `template list` shows them.
pub fn names() -> Vec<&'static str> {
    BUILT_IN.iter().map(|(name, _)| *name).collect()
}

/// Every built-in template, loaded and validated.
pub fn all() -> anyhow::Result<Vec<Template>> {
    BUILT_IN.iter().map(|(name, text)| parse(name, text)).collect()
}

/// The built-in template called `name`.
pub fn find(name: &str) -> anyhow::Result<Template> {
    match BUILT_IN.iter().find(|(n, _)| *n == name) {
        Some((n, text)) => parse(n, text),
        None => bail!("there is no template {name:?}; choose one of: {}", names().join(", ")),
    }
}

/// Parses and validates one template.
pub fn parse(name: &str, text: &str) -> anyhow::Result<Template> {
    let file: TemplateFile =
        toml::from_str(text).map_err(|e| anyhow::anyhow!("template {name}: {e}"))?;
    load(name, file).with_context(|| format!("template {name}"))
}

fn load(name: &str, file: TemplateFile) -> anyhow::Result<Template> {
    if file.title.trim().is_empty() {
        bail!("`title` must not be empty");
    }
    let d = file.world;
    let mut world = WorldFile::default();
    if let Some(v) = d.name {
        world.name = v;
    }
    if let Some(v) = d.description {
        world.description = v;
    }
    if let Some(v) = d.spawn_point {
        world.spawn_point = v;
    }
    if let Some(v) = d.ground_size {
        world.ground_size = v;
    }
    if let Some(v) = d.ground {
        world.ground = v;
    }
    if let Some(v) = d.sky {
        world.sky = v;
    }
    if let Some(v) = d.time_of_day {
        world.time_of_day = v;
    }
    if let Some(v) = d.bounds {
        world.bounds = v;
    }
    if let Some(t) = d.terrain {
        if !(t.height.is_finite() && t.height >= 0.0 && t.flat.is_finite() && t.flat >= 0.0) {
            bail!("[world.terrain]: height and flat must be numbers of at least 0");
        }
        world.terrain = crate::terrain::DEFAULT_NAME.to_owned();
    }
    world.validate().context("[world]")?;

    let mut specs = Vec::new();
    let mut scripts = Vec::new();
    for (i, entry) in file.objects.into_iter().enumerate() {
        let label = if entry.name.is_empty() {
            format!("object {}", i + 1)
        } else {
            format!("object {} ({:?})", i + 1, entry.name)
        };
        if let Some(name) = &entry.script
            && example_script(name).is_none()
        {
            let names: Vec<&str> = EXAMPLE_SCRIPTS.iter().map(|(n, _)| *n).collect();
            bail!(
                "{label}: there is no example script {name:?}; choose one of: {}",
                names.join(", ")
            );
        }
        let script = entry.script.clone();
        expand(entry, &mut specs).with_context(|| label.clone())?;
        scripts.resize(specs.len(), script);
        if specs.len() > MAX_TEMPLATE_OBJECTS {
            bail!("more than {MAX_TEMPLATE_OBJECTS} objects");
        }
    }

    // The world's own rules, applied by creating every object in a scratch world.
    let config = world.world_config();
    if specs.len() >= config.limits.max_objects {
        bail!(
            "{} objects do not fit the world's limit of {}",
            specs.len(),
            config.limits.max_objects
        );
    }
    let owner = UserId::from("template-check");
    let (objects, _) = seed_specs(&config, &owner, &specs)?;
    let scripted = scripts.iter().filter(|s| s.is_some()).count();
    if scripted > config.limits.max_scripted_objects {
        bail!(
            "{scripted} objects with a script do not fit the world's limit of {}",
            config.limits.max_scripted_objects
        );
    }
    Ok(Template {
        name: name.to_owned(),
        title: file.title.trim().to_owned(),
        description: file.description.trim().to_owned(),
        world,
        objects: objects.into_iter().map(|o| o.spec).collect(),
        scripts,
        terrain: d.terrain,
    })
}

fn expand(entry: ObjectEntry, out: &mut Vec<ObjectSpec>) -> anyhow::Result<()> {
    let positions = match (entry.position, entry.at) {
        (Some(p), None) => vec![p],
        (None, Some(list)) if !list.is_empty() => list,
        (None, Some(_)) => bail!("`at` is empty"),
        (Some(_), Some(_)) => bail!("give either `position` or `at`, not both"),
        (None, None) => bail!("`position` (or `at`) is missing"),
    };
    if entry.repeat == 0 {
        bail!("`repeat` must be at least 1");
    }
    let [rx, ry, rz] = entry.rotation.map(f32::to_radians);
    let template = ObjectSpec {
        mesh: String::new(),
        texture: String::new(),
        name: entry.name,
        shape: shape(&entry.shape)?,
        position: Vec3::ZERO,
        // Unity's Euler order: z first, then x, then y.
        rotation: Quat::from_euler(EulerRot::YXZ, ry, rx, rz),
        scale: Vec3::from(entry.scale),
        color: color(&entry.color)?,
        material: material(&entry.material)?,
        solid: entry.solid,
        locked: entry.locked,
        text: entry.text,
        seat: entry.seat,
        water: entry.water,
        link_group: 0,
    };
    let step = Vec3::from(entry.step);
    for p in positions {
        for n in 0..entry.repeat {
            out.push(ObjectSpec { position: Vec3::from(p) + step * n as f32, ..template.clone() });
            if out.len() > MAX_TEMPLATE_OBJECTS {
                return Ok(());
            }
        }
    }
    Ok(())
}

fn shape(name: &str) -> anyhow::Result<Shape> {
    Ok(match name {
        "box" => Shape::Box,
        "sphere" => Shape::Sphere,
        "cylinder" => Shape::Cylinder,
        "cone" => Shape::Cone,
        "wedge" => Shape::Wedge,
        "plane" => Shape::Plane,
        other => {
            bail!("unknown shape {other:?} (box, sphere, cylinder, cone, wedge, plane)")
        }
    })
}

fn material(name: &str) -> anyhow::Result<Material> {
    Ok(match name {
        "matte" => Material::Matte,
        "glossy" => Material::Glossy,
        "metal" => Material::Metal,
        "glass" => Material::Glass,
        "emissive" => Material::Emissive,
        other => bail!("unknown material {other:?} (matte, glossy, metal, glass, emissive)"),
    })
}

/// `#rrggbb` or `#rrggbbaa`, sRGB.
fn color(text: &str) -> anyhow::Result<Color> {
    let hex = text.strip_prefix('#').unwrap_or(text);
    if !(hex.len() == 6 || hex.len() == 8) || !hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        bail!("colour {text:?} is not #rrggbb or #rrggbbaa");
    }
    let channel = |i: usize| -> f32 {
        f32::from(u8::from_str_radix(&hex[i..i + 2], 16).unwrap_or(255)) / 255.0
    };
    let a = if hex.len() == 8 { channel(6) } else { 1.0 };
    Ok(Color::new(channel(0), channel(2), channel(4), a))
}

/// Creates `specs` in a fresh world with `config`, as `owner`, by the world's
/// own rules. Returns the objects and the first free entity id.
fn seed_specs(
    config: &WorldConfig,
    owner: &UserId,
    specs: &[ObjectSpec],
) -> anyhow::Result<(Vec<Object>, EntityId)> {
    let mut world = World::new(config.clone(), Vec::new(), 1);
    let (avatar, _) = world
        .join(
            JoinRequest {
                user_id: owner.clone(),
                name: "owner".to_owned(),
                kind: ClientKind::Human,
                role: Role::Owner,
                appearance: Appearance::default(),
            },
            0,
        )
        .map_err(|e| anyhow::anyhow!("{e}"))?;
    for (i, spec) in specs.iter().enumerate() {
        world.apply(avatar, Command::ObjectCreate(spec.clone()), 0).map_err(|e| {
            let name = if spec.name.is_empty() { "unnamed" } else { spec.name.as_str() };
            anyhow::anyhow!("object {} after expansion ({name}): {e}", i + 1)
        })?;
    }
    let objects = world.objects().into_iter().cloned().collect();
    Ok((objects, world.next_entity_id()))
}

impl Template {
    /// The template's objects for a new world with `config`, owned by
    /// `owner`, and the first entity id after them.
    pub fn seed(
        &self,
        config: &WorldConfig,
        owner: &UserId,
    ) -> anyhow::Result<(Vec<Object>, EntityId)> {
        seed_specs(config, owner, &self.objects)
    }

    /// The scripts to store with the objects [`Template::seed`] returned:
    /// object id and Lua source.
    pub fn seed_scripts(&self, objects: &[Object]) -> Vec<(EntityId, &'static str)> {
        objects
            .iter()
            .zip(&self.scripts)
            .filter_map(|(object, name)| Some((object.id, example_script(name.as_deref()?)?)))
            .collect()
    }

    /// How many of the objects start with a script.
    pub fn scripted(&self) -> usize {
        self.scripts.iter().filter(|s| s.is_some()).count()
    }
}

#[cfg(test)]
mod tests;
