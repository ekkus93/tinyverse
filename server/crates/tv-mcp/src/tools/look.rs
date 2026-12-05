//! The `look` tool: what is around the avatar.

use super::*;

pub(super) fn look_args(a: &Args) -> Result<Option<f32>, String> {
    match a.f32("radius")? {
        Some(r) if r < 0.0 => Err(a.err("`radius` must be 0 or more metres")),
        r => Ok(r),
    }
}

pub(super) async fn look(bridge: &Bridge, radius: Option<f32>) -> Outcome {
    let msg =
        bridge.request(C::Observe(tv_proto::v1::Observe { radius: radius.unwrap_or(0.0) })).await?;
    if let Some(e) = refused(&msg, "describe the surroundings") {
        return Err(e);
    }
    let Some(S::Observation(obs)) = msg.body else {
        return Err("The world answered look with something other than an Observation.".into());
    };
    let st = bridge.lock();
    let session = st.session.as_ref();
    let owner =
        |id: &str| session.and_then(|s| s.name_of_user(id)).unwrap_or_else(|| short_user(id));
    let occupant = |seat: u64| session.and_then(|s| s.occupant(seat));
    let seat_of = |seat: u64| session.map_or(format!("object {seat}"), |s| s.seat_label(seat));
    let mut out = String::new();
    if !obs.summary.trim().is_empty() {
        out.push_str(obs.summary.trim());
        out.push_str("\n\n");
    }
    if let Some(me) = &obs.self_ {
        let t = me.transform.clone().unwrap_or_default();
        out.push_str(&format!(
            "You: {} (avatar {}) at {}, facing {}°{}.\n",
            me.name,
            me.id,
            vec3(t.position.as_ref()),
            num(t.yaw),
            if t.seated_on == 0 {
                String::new()
            } else {
                format!(", sitting on {} (stand_up or move_to to get up)", seat_of(t.seated_on))
            }
        ));
    }
    out.push_str(&format!("Avatars within {} m ({}):\n", num(obs.radius), obs.avatars.len()));
    if obs.avatars.is_empty() {
        out.push_str("- none\n");
    }
    for seen in &obs.avatars {
        let a = seen.avatar.clone().unwrap_or_default();
        let seat = a.transform.as_ref().map_or(0, |t| t.seated_on);
        out.push_str(&format!(
            "- {} ({}, {}), avatar {}: {}, at {}{}\n",
            a.name,
            format::kind_name(a.kind),
            format::role_name(a.role),
            a.id,
            format::where_is(seen.distance, seen.bearing),
            vec3(a.transform.as_ref().and_then(|t| t.position.as_ref())),
            if seat == 0 { String::new() } else { format!(", sitting on {}", seat_of(seat)) }
        ));
    }
    out.push_str(&format!("Objects within {} m ({}):\n", num(obs.radius), obs.objects.len()));
    if obs.objects.is_empty() {
        out.push_str("- none\n");
    }
    for seen in &obs.objects {
        let o = seen.object.clone().unwrap_or_default();
        out.push_str(&format!(
            "- {} — {}\n",
            describe_object(&o, &owner, &occupant),
            format::where_is(seen.distance, seen.bearing)
        ));
    }
    if obs.truncated {
        out.push_str("(The lists were cut short because a lot is nearby; look with a smaller radius for detail.)\n");
    }
    Ok(out.trim_end().to_string())
}

pub(super) fn short_user(id: &str) -> String {
    if id.is_empty() { "unknown".into() } else { format!("user {}", &id[..id.len().min(8)]) }
}

/// One line about an object. `owner` names a user id; `occupant` names who
/// sits on a seat, if anyone.
pub(super) fn describe_object(
    o: &ObjectInfo,
    owner: &dyn Fn(&str) -> String,
    occupant: &dyn Fn(u64) -> Option<String>,
) -> String {
    let s = o.spec.clone().unwrap_or_default();
    let mut parts = vec![format!(
        "object {}{}: {} at {}, size {}",
        o.id,
        if s.name.is_empty() { String::new() } else { format!(" {:?}", s.name) },
        format::shape_name(s.shape),
        vec3(s.position.as_ref()),
        vec3(s.scale.as_ref()),
    )];
    if !format::is_identity(s.rotation.as_ref()) {
        let (x, y, z) = format::quat_to_euler(&s.rotation.unwrap_or_default());
        parts.push(format!("rotation ({}, {}, {})°", num(x), num(y), num(z)));
    }
    parts.push(format!("colour {}", format::colour_hex(s.color.as_ref())));
    parts.push(format::material_name(s.material));
    parts.push(if s.solid { "solid".into() } else { "not solid".into() });
    if s.locked {
        parts.push("locked".into());
    }
    if !s.text.is_empty() {
        parts.push(format!("floating text {:?}", s.text));
    }
    if o.touchable {
        parts.push("scripted, reacts to touch (touch_object)".into());
    } else if o.scripted {
        parts.push("scripted, does not react to touch".into());
    }
    if s.seat {
        parts.push(match occupant(o.id) {
            Some(who) => format!("a seat taken by {who}"),
            None => "a free seat (sit_on)".into(),
        });
    }
    if s.water {
        parts.push("water (avatars swim in it)".into());
    }
    parts.push(format!("owner {}", owner(&o.owner_id)));
    if let Some(origin) = &o.origin {
        parts.push(format!("creator {}", owner(&origin.creator_id)));
        parts.push(format!(
            "permissions copy={}, transfer={}, modify={}",
            origin.copy, origin.transfer, origin.modify
        ));
    }
    parts.join(", ")
}
