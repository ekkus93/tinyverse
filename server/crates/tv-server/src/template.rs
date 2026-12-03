//! World templates: ready-made places a new world can start from.
//!
//! A template is a TOML file under `crates/tv-server/templates/`, compiled
//! into the binary. It holds a title and description (for `template list`),
//! a `[world]` table with defaults for `world.toml`, and a list of
//! `[[object]]` primitives that `init --template` creates, owned by the
//! world's owner. Objects are checked by the same rules `tv-world` enforces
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
mod tests {
    use super::*;

    #[test]
    fn every_built_in_template_loads_and_validates() {
        let all = all().unwrap();
        assert_eq!(all.len(), BUILT_IN.len());
        for t in &all {
            assert!(!t.description.is_empty(), "{} has no description", t.name);
            let config = t.world.world_config();
            assert!(
                t.objects.len() * 10 <= config.limits.max_objects,
                "{} has {} objects; keep templates well under the limit of {}",
                t.name,
                t.objects.len(),
                config.limits.max_objects
            );
            let (objects, next) = t.seed(&config, &UserId::from("owner")).unwrap();
            assert_eq!(objects.len(), t.objects.len());
            assert!(objects.iter().all(|o| o.owner.as_str() == "owner"));
            assert!(
                objects.iter().all(|o| o.spec.locked),
                "{}: template objects are locked",
                t.name
            );
            assert!(next > objects.iter().map(|o| o.id).max().unwrap_or(0));
            for o in &objects {
                assert!(!o.spec.name.is_empty(), "{}: every object has a name", t.name);
            }
        }
    }

    #[test]
    fn empty_is_the_default_and_changes_nothing() {
        assert_eq!(DEFAULT_TEMPLATE, "empty");
        let t = find("empty").unwrap();
        assert!(t.objects.is_empty());
        assert_eq!(t.world, WorldFile::default());
    }

    #[test]
    fn places_have_things_in_them() {
        for name in ["room", "house", "town", "island"] {
            let t = find(name).unwrap();
            assert!(t.objects.len() >= 20, "{name}: only {} objects", t.objects.len());
            // The spawn point is on the ground and not inside a solid object.
            let spawn = Vec3::from(t.world.spawn_point);
            assert!(spawn.y.abs() < 0.05, "{name}: spawn at height {}", spawn.y);
            for o in t.objects.iter().filter(|o| o.solid) {
                let local = o.rotation.inverse() * (spawn + Vec3::Y * 0.9 - o.position);
                let half = o.scale * 0.5 + Vec3::splat(0.3);
                assert!(
                    !(local.abs().cmplt(half).all()),
                    "{name}: the spawn point is inside {:?}",
                    o.name
                );
            }
        }
    }

    /// The scripted objects of a template: name and script.
    fn scripted(t: &Template) -> Vec<(&str, &str)> {
        t.objects
            .iter()
            .zip(&t.scripts)
            .filter_map(|(o, s)| Some((o.name.as_str(), s.as_deref()?)))
            .collect()
    }

    #[test]
    fn the_places_have_their_scripted_objects() {
        assert_eq!(scripted(&find("empty").unwrap()), []);
        assert_eq!(scripted(&find("house").unwrap()), [("front door", "door")]);
        assert_eq!(scripted(&find("room").unwrap()), [("bulb", "lamp")]);
        assert_eq!(scripted(&find("island").unwrap()), [("campfire", "campfire")]);
        assert_eq!(scripted(&find("town").unwrap()), [("clock sign", "clock")]);
        let party = find("teaparty").unwrap();
        assert_eq!(party.scripted(), 37);
        assert_eq!(scripted(&party).iter().filter(|(_, s)| *s == "teaparty/teacup").count(), 16);
        for (name, _) in EXAMPLE_SCRIPTS {
            assert!(example_script(name).unwrap().starts_with("-- "), "{name}");
        }
        assert_eq!(example_script("castle"), None);
    }

    #[test]
    fn every_template_script_starts_on_its_object() {
        for t in all().unwrap() {
            let config = t.world.world_config();
            let owner = UserId::from("owner");
            let (objects, next) = t.seed(&config, &owner).unwrap();
            let world = World::new(config.clone(), objects.clone(), next);
            let mut engine = tv_script::Engine::new(crate::scripts::limits_for(&config), 1_000_000);
            let seeded = t.seed_scripts(&objects);
            assert_eq!(seeded.len(), t.scripted(), "{}", t.name);
            for (id, source) in seeded {
                let status = engine.load(id, source, Vec::new(), &world, 1_000_000);
                assert_eq!(status.state, tv_script::ScriptState::Running, "{}: {status:?}", t.name);
                for step in 1..=40 {
                    let actions = engine.tick(&world, 1_000_000 + step * 50);
                    for action in actions {
                        if let tv_script::Action::Update { object, patch } = action {
                            // Everything the script does at start is allowed.
                            let mut scratch = World::new(config.clone(), objects.clone(), next);
                            scratch.script_update(object, patch).unwrap();
                        }
                    }
                }
                assert_eq!(engine.status(id).unwrap().state, tv_script::ScriptState::Running);
            }
        }
    }

    /// The world-space box around an object, rotation included.
    fn bounds(o: &ObjectSpec) -> (Vec3, Vec3) {
        let m = glam::Mat3::from_quat(o.rotation);
        let half = o.scale * 0.5;
        let extent =
            Vec3::new(m.row(0).abs().dot(half), m.row(1).abs().dot(half), m.row(2).abs().dot(half));
        (o.position - extent, o.position + extent)
    }

    fn overlap(a: (Vec3, Vec3), b: (Vec3, Vec3)) -> bool {
        a.0.cmplt(b.1).all() && b.0.cmplt(a.1).all()
    }

    #[test]
    fn the_house_door_covers_the_doorway_and_slides_clear_of_the_walls() {
        let t = find("house").unwrap();
        let door = t.objects.iter().find(|o| o.name == "front door").unwrap();
        // The door script slides it by SLIDE = {1, 0, 0}.
        assert!(example_script("door").unwrap().contains("local SLIDE = {1, 0, 0}"));
        let closed = bounds(door);
        let open = (closed.0 + Vec3::X, closed.1 + Vec3::X);
        // Closed, it covers the doorway between the wall pieces at x = ±0.6.
        assert!(closed.0.x <= -0.6 && closed.1.x >= 0.6, "{closed:?}");
        for other in t.objects.iter().filter(|o| o.name != "front door") {
            let b = bounds(other);
            if other.solid {
                assert!(!overlap(closed, b), "closed door overlaps {:?}", other.name);
                assert!(!overlap(open, b), "open door overlaps {:?}", other.name);
            }
        }
        // Open, it leaves most of a metre of the doorway free.
        assert!(open.0.x >= 0.3, "{open:?}");
    }

    /// Is `p` inside the box of `o`, rotation included?
    fn inside(o: &ObjectSpec, p: Vec3) -> bool {
        let local = o.rotation.inverse() * (p - o.position);
        local.abs().cmplt(o.scale * 0.5).all()
    }

    /// The way an avatar faces, as a horizontal unit vector.
    fn facing(yaw: f32) -> Vec3 {
        let r = yaw.to_radians();
        Vec3::new(r.sin(), 0.0, r.cos())
    }

    /// Sits an avatar on every seat of `t` and returns the seats with where
    /// the avatar ended up: object, position and yaw.
    fn sit_everywhere(t: &Template) -> Vec<(ObjectSpec, Vec3, f32)> {
        let config = t.world.world_config();
        let owner = UserId::from("owner");
        let (objects, next) = t.seed(&config, &owner).unwrap();
        let mut world = World::new(config, objects.clone(), next);
        let request = JoinRequest {
            user_id: "sitter".into(),
            name: "sitter".into(),
            kind: ClientKind::Human,
            role: Role::Visitor,
            appearance: Appearance::default(),
        };
        let (me, _) = world.join(request, 0).unwrap();
        let mut out = Vec::new();
        for o in objects.iter().filter(|o| o.spec.seat) {
            // Fly to just above the seat, then sit.
            let target = o.spec.position + Vec3::Y * 1.5;
            world.apply(me, Command::MoveTo { target, mode: tv_world::MoveMode::Fly }, 0).unwrap();
            world.tick(10_000.0, 0);
            world
                .apply(me, Command::Sit { id: o.id }, 0)
                .unwrap_or_else(|e| panic!("{}: cannot sit on {:?}: {e}", t.name, o.spec.name));
            let a = world.avatar(me).unwrap().transform.clone();
            assert_eq!(a.seated_on, Some(o.id));
            out.push((o.spec.clone(), a.position, a.yaw));
            world.apply(me, Command::Stand, 0).unwrap();
        }
        out
    }

    #[test]
    fn every_seat_can_be_sat_on() {
        for t in all().unwrap() {
            let config = t.world.world_config();
            let seats = sit_everywhere(&t);
            if t.name != "empty" {
                assert!(!seats.is_empty(), "{} has no seats", t.name);
            }
            for (seat, point, yaw) in &seats {
                let name = format!("{}: {:?}", t.name, seat.name);
                // Above the ground, inside the world, on top of the seat.
                assert!(point.y > 0.15, "{name}: seat point at height {}", point.y);
                assert!(
                    point.cmpge(config.bounds_min).all() && point.cmple(config.bounds_max).all(),
                    "{name}: seat point {point} outside the world"
                );
                assert!(!inside(seat, *point + Vec3::Y * 0.01), "{name}: seat point inside it");
                assert!(inside(seat, *point - Vec3::Y * 0.01), "{name}: seat point above it");
                // Nothing solid where the sitter's body goes.
                for rise in [0.05, 0.4, 0.8] {
                    let body = *point + Vec3::Y * rise;
                    for other in t.objects.iter().filter(|o| o.solid && *o != seat) {
                        assert!(
                            !inside(other, body),
                            "{name}: {:?} is in the way {rise} m above the seat",
                            other.name
                        );
                    }
                }
                // A seat with a back faces away from it.
                let back = t
                    .objects
                    .iter()
                    .filter(|o| o.name.to_lowercase().contains("back") && o.position.y > point.y)
                    .map(|o| (o, Vec3::new(o.position.x - point.x, 0.0, o.position.z - point.z)))
                    .filter(|(_, d)| d.length() < 0.6)
                    .min_by(|a, b| a.1.length().total_cmp(&b.1.length()));
                if let Some((back, towards)) = back {
                    assert!(
                        facing(*yaw).dot(towards.normalize()) < -0.9,
                        "{name} faces yaw {yaw}, not away from its back {:?}",
                        back.name
                    );
                }
            }
        }
    }

    #[test]
    fn the_tea_party_seats_face_the_table() {
        let t = find("teaparty").unwrap();
        let table = t.objects.iter().find(|o| o.name == "Table top").unwrap();
        let (lo, hi) = bounds(table);
        let seats = sit_everywhere(&t);
        assert!(seats.len() >= 9, "{} seats", seats.len());
        for (seat, point, yaw) in seats {
            // Towards the nearest point of the table: z = 1 from either long
            // side, the middle from the ends.
            let nearest = Vec3::new(point.x.clamp(lo.x, hi.x), point.y, point.z.clamp(lo.z, hi.z));
            let towards = (nearest - point).normalize();
            assert!(
                facing(yaw).dot(towards) > 0.95,
                "{:?} at {point} faces yaw {yaw}, not the table",
                seat.name
            );
        }
    }

    #[test]
    fn the_places_mark_their_seats() {
        let count = |name: &str| find(name).unwrap().objects.iter().filter(|o| o.seat).count();
        assert_eq!(count("empty"), 0);
        // Two sofa cushions, four dining and two terrace chairs.
        assert_eq!(count("room"), 8);
        // The sofa, two kitchen chairs and the garden bench.
        assert_eq!(count("house"), 4);
        assert_eq!(count("town"), 5);
        // Two logs by the fire, the deck chair and the boat's seat.
        assert_eq!(count("island"), 4);
        // Every free place at the table, Alice's armchair included; the
        // Hatter, the March Hare and the Dormouse keep theirs.
        let party = find("teaparty").unwrap();
        let seats: Vec<&str> =
            party.objects.iter().filter(|o| o.seat).map(|o| o.name.as_str()).collect();
        assert_eq!(seats.len(), 9, "{seats:?}");
        assert!(seats.contains(&"Alice's armchair"));
        assert!(
            !seats
                .iter()
                .any(|s| s.contains("Hatter") || s.contains("Hare") || s.contains("Dormouse"))
        );
    }

    #[test]
    fn template_objects_may_carry_text_and_a_script() {
        let t = one_object(
            "name = \"sign\"\nshape = \"box\"\nposition = [0, 1, 0]\ntext = \"Hello\"\n\
             script = \"counter\"\nrepeat = 2\nstep = [2, 0, 0]",
        )
        .unwrap();
        assert_eq!(t.objects.len(), 2);
        assert!(t.objects.iter().all(|o| o.text == "Hello"));
        assert_eq!(t.scripts, [Some("counter".to_owned()), Some("counter".to_owned())]);
        let (objects, _) = t.seed(&t.world.world_config(), &UserId::from("o")).unwrap();
        let ids: Vec<EntityId> = t.seed_scripts(&objects).into_iter().map(|(id, _)| id).collect();
        assert_eq!(ids, objects.iter().map(|o| o.id).collect::<Vec<_>>());

        let err = format!(
            "{:#}",
            one_object("name = \"x\"\nshape = \"box\"\nposition = [0, 0, 0]\nscript = \"robot\"")
                .unwrap_err()
        );
        assert!(err.contains("robot") && err.contains("door"), "{err}");
        let long = format!("shape = \"box\"\nposition = [0, 0, 0]\ntext = \"{}\"", "x".repeat(101));
        assert!(format!("{:#}", one_object(&long).unwrap_err()).contains("text"));
    }

    #[test]
    fn unknown_template_names_the_choices() {
        let err = find("castle").unwrap_err().to_string();
        assert!(err.contains("castle") && err.contains("island"), "{err}");
    }

    fn one_object(object: &str) -> anyhow::Result<Template> {
        parse("t", &format!("title = \"T\"\ndescription = \"d\"\n[[object]]\n{object}\n"))
    }

    #[test]
    fn object_keys_are_parsed() {
        let t = one_object(
            "name = \"post\"\nshape = \"cylinder\"\nat = [[0, 0.5, 0], [4, 0.5, 0]]\n\
             repeat = 3\nstep = [0, 0, 2]\nrotation = [0, 90, 0]\nscale = [0.1, 1, 0.1]\n\
             color = \"#ff800080\"\nmaterial = \"glass\"\nsolid = false\nseat = true\nwater = true",
        )
        .unwrap();
        assert_eq!(t.objects.len(), 6);
        let o = &t.objects[2];
        assert_eq!(o.position, Vec3::new(0.0, 0.5, 4.0));
        assert_eq!(t.objects[3].position, Vec3::new(4.0, 0.5, 0.0));
        assert_eq!(o.shape, Shape::Cylinder);
        assert_eq!(o.material, Material::Glass);
        assert!(!o.solid && o.locked && o.seat && o.water);
        let plain = one_object("shape = \"box\"\nposition = [0, 1, 0]").unwrap();
        assert!(!plain.objects[0].seat, "not a seat unless it says so");
        assert!(!plain.objects[0].water, "not water unless it says so");
        assert!((o.color.r - 1.0).abs() < 1e-6 && (o.color.a - 128.0 / 255.0).abs() < 1e-6);
        // 90 degrees about y turns +z into +x.
        assert!((o.rotation * Vec3::Z - Vec3::X).length() < 1e-5);
    }

    #[test]
    fn euler_order_matches_unity() {
        // Unity applies z, then x, then y: Euler(90, 90, 0) maps +y to +x...
        let t = one_object(
            "name = \"w\"\nshape = \"box\"\nposition = [0, 1, 0]\nrotation = [90, 90, 0]",
        )
        .unwrap();
        let q = t.objects[0].rotation;
        assert!((q * Vec3::Y - Vec3::X).length() < 1e-5, "{:?}", q * Vec3::Y);
        // ...and +z to -y.
        assert!((q * Vec3::Z - Vec3::NEG_Y).length() < 1e-5, "{:?}", q * Vec3::Z);
    }

    #[test]
    fn bad_templates_are_refused_with_a_reason() {
        for (object, needle) in [
            ("shape = \"torus\"\nposition = [0, 0, 0]", "torus"),
            ("shape = \"box\"", "position"),
            ("shape = \"box\"\nposition = [0, 0, 0]\nat = [[1, 1, 1]]", "either"),
            ("shape = \"box\"\nposition = [0, 0, 0]\nscale = [100, 1, 1]", "scale"),
            ("shape = \"box\"\nposition = [0, 0, 500]", "outside"),
            ("shape = \"box\"\nposition = [0, 0, 0]\ncolor = \"red\"", "colour"),
            ("shape = \"box\"\nposition = [0, 0, 0]\nmaterial = \"wood\"", "wood"),
            ("shape = \"box\"\nposition = [0, 0, 0]\nrepeat = 0", "repeat"),
            ("shape = \"box\"\nposition = [0, 0, 0]\nrepeat = 5000", "1000"),
            ("shape = \"box\"\nposition = [0, 0, 0]\ncolour = \"#fff\"", "colour"),
        ] {
            let err = format!("{:#}", one_object(object).unwrap_err());
            assert!(err.contains(needle), "{object:?} gave {err}");
        }
        let long = format!("name = \"{}\"\nshape = \"box\"\nposition = [0, 0, 0]", "x".repeat(65));
        assert!(format!("{:#}", one_object(&long).unwrap_err()).contains("64"));
        let err =
            parse("t", "title = \"T\"\ndescription = \"\"\n[world]\nspawn_point = [0, 0, 999]\n")
                .unwrap_err();
        assert!(format!("{err:#}").contains("spawn_point"), "{err:#}");
        assert!(parse("t", "title = \"\"\ndescription = \"d\"\n").is_err());
    }
}
