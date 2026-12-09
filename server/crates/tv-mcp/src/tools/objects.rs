//! The building tools: `create_object`, `edit_object` and `delete_object`.

use super::*;

/// Object fields as given by the model; validated against limits later.
#[derive(Default)]
pub(super) struct SpecArgs {
    shape: Option<Shape>,
    position: Option<Vec3>,
    scale: Option<Vec3>,
    rotation: Option<Quat>,
    color: Option<tv_proto::v1::Color>,
    material: Option<Material>,
    name: Option<String>,
    solid: Option<bool>,
    locked: Option<bool>,
    text: Option<String>,
    seat: Option<bool>,
    water: Option<bool>,
}

impl SpecArgs {
    fn is_empty(&self) -> bool {
        self.shape.is_none()
            && self.position.is_none()
            && self.scale.is_none()
            && self.rotation.is_none()
            && self.color.is_none()
            && self.material.is_none()
            && self.name.is_none()
            && self.solid.is_none()
            && self.locked.is_none()
            && self.text.is_none()
            && self.seat.is_none()
            && self.water.is_none()
    }
}

pub(super) fn spec_args(a: &Args, create: bool) -> Result<SpecArgs, String> {
    let shape = a.choice("shape", SHAPES)?.map(|s| match s.as_str() {
        "box" => Shape::Box,
        "sphere" => Shape::Sphere,
        "cylinder" => Shape::Cylinder,
        "cone" => Shape::Cone,
        "wedge" => Shape::Wedge,
        _ => Shape::Plane,
    });
    let material = a.choice("material", MATERIALS)?.map(|m| match m.as_str() {
        "matte" => Material::Matte,
        "glossy" => Material::Glossy,
        "metal" => Material::Metal,
        "glass" => Material::Glass,
        _ => Material::Emissive,
    });
    if a.has("color") && a.has("colour") {
        return Err(a.err("give `color` or `colour`, not both"));
    }
    let colour = match a.string("color")? {
        Some(c) => Some(c),
        None => a.string("colour")?,
    };
    let color = colour.map(|c| format::parse_colour(&c).map_err(|e| a.err(e))).transpose()?;
    let rotation = a.vec3("rotation_euler_deg")?.map(|e| format::euler_to_quat(e.x, e.y, e.z));
    let spec = SpecArgs {
        shape,
        position: a.vec3("position")?,
        scale: a.scale("scale")?,
        rotation,
        color,
        material,
        name: a.string("name")?.map(|n| n.trim().to_string()),
        solid: a.bool("solid")?,
        locked: a.bool("locked")?,
        text: a.string("text")?.map(|t| t.trim().to_string()),
        seat: a.bool("seat")?,
        water: a.bool("water")?,
    };
    if create {
        if spec.shape.is_none() {
            return Err(a.err(format!("`shape` is required: one of {}", SHAPES.join(", "))));
        }
        if spec.position.is_none() {
            return Err(a.missing("position"));
        }
    }
    Ok(spec)
}

/// Checks a spec against the world's limits and the own role.
pub(super) fn check_spec(s: &Session, spec: &SpecArgs, tool: &str) -> Result<(), String> {
    if !s.can_build() {
        return Err(format!(
            "{tool}: your role is {}, which may not build or edit objects. Ask a world owner \
             for the builder role.",
            format::role_name(s.role)
        ));
    }
    let l = &s.limits;
    let (min, max) = (
        if l.min_scale > 0.0 { l.min_scale } else { 0.01 },
        if l.max_scale > 0.0 { l.max_scale } else { 64.0 },
    );
    if let Some(sc) = &spec.scale {
        for (axis, v) in [("x", sc.x), ("y", sc.y), ("z", sc.z)] {
            if v < min || v > max {
                return Err(format!(
                    "{tool}: scale.{axis} is {v} m; each axis must be from {} to {} m",
                    num(min),
                    num(max)
                ));
            }
        }
    }
    if let Some(p) = &spec.position
        && let Some(e) = outside(s, p, true)
    {
        return Err(format!("{tool}: position {e}"));
    }
    if let Some(n) = &spec.name {
        let max = if l.max_name_chars > 0 { l.max_name_chars } else { 64 } as usize;
        if n.chars().count() > max {
            return Err(format!("{tool}: `name` is longer than {max} characters"));
        }
    }
    if let Some(t) = &spec.text {
        let max = if l.max_text_chars > 0 { l.max_text_chars } else { 100 } as usize;
        let len = t.chars().count();
        if len > max {
            return Err(format!(
                "{tool}: `text` is {len} characters; floating text may have at most {max}"
            ));
        }
    }
    Ok(())
}

pub(super) async fn create(bridge: &Bridge, spec: SpecArgs) -> Outcome {
    with_session(bridge, |s| check_spec(s, &spec, "create_object").map(|_| String::new()))?;
    let full = ObjectSpec {
        mesh: String::new(),
        texture: String::new(),
        name: spec.name.unwrap_or_default(),
        shape: spec.shape.unwrap_or(Shape::Box) as i32,
        position: spec.position,
        rotation: Some(spec.rotation.unwrap_or(Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 })),
        scale: Some(spec.scale.unwrap_or(Vec3 { x: 1.0, y: 1.0, z: 1.0 })),
        color: Some(spec.color.unwrap_or(tv_proto::v1::Color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 })),
        material: spec.material.unwrap_or(Material::Matte) as i32,
        solid: spec.solid.unwrap_or(true),
        locked: spec.locked.unwrap_or(false),
        text: spec.text.unwrap_or_default(),
        seat: spec.seat.unwrap_or(false),
        water: spec.water.unwrap_or(false),
        link_group: 0,
    };
    let msg =
        bridge.request(C::ObjectCreate(tv_proto::v1::ObjectCreate { spec: Some(full) })).await?;
    if let Some(e) = refused(&msg, "create the object") {
        return Err(e);
    }
    match msg.body {
        Some(S::ObjectCreated(c)) => {
            let o = c.object.unwrap_or_default();
            Ok(format!("Created {}.", render_own(bridge, &o)))
        }
        _ => Ok("The world accepted the object but did not say its id; use list_objects owner=me."
            .into()),
    }
}

pub(super) fn render_own(bridge: &Bridge, o: &ObjectInfo) -> String {
    let st = bridge.lock();
    let s = st.session.as_ref();
    describe_object(
        o,
        &|id: &str| s.and_then(|s| s.name_of_user(id)).unwrap_or_else(|| short_user(id)),
        &|seat: u64| s.and_then(|s| s.occupant(seat)),
    )
}

pub(super) struct EditArgs {
    id: u64,
    spec: SpecArgs,
}

pub(super) fn edit_args(a: &Args) -> Result<EditArgs, String> {
    let id = a.id("id")?.ok_or_else(|| a.missing("id"))?;
    let spec = spec_args(a, false)?;
    if spec.is_empty() {
        return Err(a.err(
            "nothing to change; give at least one of shape, position, scale, \
             rotation_euler_deg, color, material, name, solid, locked, text, seat, water",
        ));
    }
    Ok(EditArgs { id, spec })
}

pub(super) async fn edit(bridge: &Bridge, e: EditArgs) -> Outcome {
    with_session(bridge, |s| check_spec(s, &e.spec, "edit_object").map(|_| String::new()))?;
    let spec = e.spec;
    let update = tv_proto::v1::ObjectUpdate {
        id: e.id,
        name: spec.name,
        shape: spec.shape.map(|v| v as i32),
        position: spec.position,
        rotation: spec.rotation,
        scale: spec.scale,
        color: spec.color,
        material: spec.material.map(|v| v as i32),
        solid: spec.solid,
        locked: spec.locked,
        text: spec.text,
        seat: spec.seat,
        water: spec.water,
        texture: None,
        mesh: None,
    };
    let msg = bridge.request(C::ObjectUpdate(update)).await?;
    if let Some(err) = refused(&msg, &format!("change object {}", e.id)) {
        return Err(err);
    }
    match msg.body {
        Some(S::ObjectUpdated(u)) => {
            let o = u.object.unwrap_or_default();
            Ok(format!("Updated {}.", render_own(bridge, &o)))
        }
        _ => Ok(format!("The world accepted the change to object {}.", e.id)),
    }
}

pub(super) async fn delete(bridge: &Bridge, id: u64) -> Outcome {
    let msg = bridge.request(C::ObjectDelete(tv_proto::v1::ObjectDelete { id })).await?;
    if let Some(e) = refused(&msg, &format!("delete object {id}")) {
        return Err(e);
    }
    Ok(format!("Deleted object {id}."))
}
