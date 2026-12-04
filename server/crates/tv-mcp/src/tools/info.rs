//! The tools that describe the world: `who`, `world_info` and `list_objects`.

use super::*;

pub(super) fn who(s: &Session) -> Outcome {
    let me = s.my_transform();
    let here = me.position.unwrap_or_default();
    let mut others: Vec<_> = s
        .avatars
        .values()
        .map(|a| {
            let p = a.transform.as_ref().and_then(|t| t.position).unwrap_or_default();
            (format::distance(&here, &p), a, p)
        })
        .collect();
    others.sort_by(|a, b| a.0.total_cmp(&b.0).then(a.1.id.cmp(&b.1.id)));
    let sitting = |t: Option<&tv_proto::v1::AvatarTransform>| match t.map_or(0, |t| t.seated_on) {
        0 => String::new(),
        seat => format!(", sitting on {}", s.seat_label(seat)),
    };
    let mut out = format!("{} present, including you:\n", others.len() + 1);
    out.push_str(&format!(
        "- you: {} ({}, {}), avatar {}, at {}, facing {}°{}\n",
        s.me.name,
        format::kind_name(s.me.kind),
        format::role_name(s.role),
        s.avatar_id,
        vec3(Some(&here)),
        num(me.yaw),
        sitting(Some(&me))
    ));
    for (d, a, p) in others {
        out.push_str(&format!(
            "- {} ({}, {}), avatar {}: {}, at {}{}\n",
            a.name,
            format::kind_name(a.kind),
            format::role_name(a.role),
            a.id,
            format::where_is(d, format::bearing(&here, me.yaw, &p)),
            vec3(Some(&p)),
            sitting(a.transform.as_ref())
        ));
    }
    Ok(out.trim_end().to_string())
}

pub(super) fn world_info(s: &Session) -> Outcome {
    let w = &s.world;
    let l = &s.limits;
    let mut out = format!("World: {}\n", if w.name.is_empty() { "(unnamed)" } else { &w.name });
    if !w.description.is_empty() {
        out.push_str(&format!("Description: {}\n", w.description));
    }
    match bounds(s) {
        Some((lo, hi)) => out.push_str(&format!(
            "Bounds: {} to {} (everything must stay inside)\n",
            vec3(Some(&lo)),
            vec3(Some(&hi))
        )),
        None => out.push_str("Bounds: not given\n"),
    }
    out.push_str(&format!("Spawn point: {}\n", vec3(w.spawn_point.as_ref())));
    if w.ground_size > 0.0 {
        let look = if w.ground.is_empty() { String::new() } else { format!(" {}", w.ground) };
        if w.terrain.is_empty() {
            out.push_str(&format!(
                "Ground: flat{look}, {0} x {0} m, centred on (0, 0, 0) at y = 0\n",
                num(w.ground_size)
            ));
        } else {
            out.push_str(&format!(
                "Ground: hills{look}, {0} x {0} m, centred on (0, 0, 0); its height varies (your \
                 position's y is the ground where you stand). Walks follow it up slopes of up to \
                 45 degrees and go round steeper ones.\n",
                num(w.ground_size)
            ));
        }
    }
    if !w.sky.is_empty() || w.time_of_day > 0.0 {
        out.push_str(&format!(
            "Sky: {}, time of day {}h\n",
            if w.sky.is_empty() { "default" } else { &w.sky },
            num(w.time_of_day)
        ));
    }
    out.push_str(&format!(
        "{}\nYour user id: {}\nYour role: {} — {}\n",
        s.describe_self(),
        s.user_id,
        format::role_name(s.role),
        match tv_proto::v1::Role::try_from(s.role).unwrap_or_default() {
            tv_proto::v1::Role::Owner => "you may do everything: move, chat, look, build, edit or delete any object, moderate",
            tv_proto::v1::Role::Builder => "you may move, chat, look, create objects, and edit or delete your own objects and unlocked objects of others",
            _ => "you may move, chat and look, but not build",
        }
    ));
    let or = |v: f32, d: f32| if v > 0.0 { v } else { d };
    let ou = |v: u32, d: u32| if v > 0 { v } else { d };
    out.push_str(&format!(
        "Limits: chat {} characters, local chat heard within {} m, names {} characters, \
         object size {}..{} m per axis, at most {} objects in the world, speeds walk {} / run {} / \
         fly {} m/s, look radius up to {} m\n",
        ou(l.max_chat_chars, 500),
        num(or(l.local_chat_radius, 20.0)),
        ou(l.max_name_chars, 64),
        num(or(l.min_scale, 0.01)),
        num(or(l.max_scale, 64.0)),
        ou(l.max_objects, 10_000),
        num(or(l.walk_speed, 2.0)),
        num(or(l.run_speed, 6.0)),
        num(or(l.fly_speed, 16.0)),
        num(l.max_observe_radius),
    ));
    if w.scripts_enabled {
        out.push_str(&format!(
            "Scripting: on. Objects can carry Lua scripts (set_script; script_help explains \
             the API); touch objects within {} m; floating text up to {} characters; scripts \
             up to {} bytes; at most {} scripted objects\n",
            num(or(l.touch_radius, 10.0)),
            ou(l.max_text_chars, 100),
            ou(l.max_script_bytes, 16_384),
            ou(l.max_scripted_objects, 200),
        ));
    } else {
        out.push_str(
            "Scripting: off in this world. Scripts do not run, nothing can be touched, and \
             set_script is refused\n",
        );
    }
    out.push_str(&format!(
        "People present: {}; objects known: {}{}\n",
        s.avatars.len() + 1,
        s.objects.len(),
        if s.objects_dropped { " (more exist; local copy is full)" } else { "" }
    ));
    if !s.server_version.is_empty() {
        out.push_str(&format!("Server version: {}\n", s.server_version));
    }
    Ok(out.trim_end().to_string())
}

pub(super) fn list_objects(s: &Session, a: &ListArgs) -> Outcome {
    let here = s.my_position();
    let yaw = s.my_transform().yaw;
    let mut found: Vec<(f32, &ObjectInfo)> = s
        .objects
        .values()
        .filter(|o| !a.mine || o.owner_id == s.user_id)
        .map(|o| {
            let p = o.spec.as_ref().and_then(|x| x.position).unwrap_or_default();
            (format::distance(&here, &p), o)
        })
        .filter(|(d, _)| a.radius.is_none_or(|r| *d <= r))
        .collect();
    found.sort_by(|x, y| x.0.total_cmp(&y.0).then(x.1.id.cmp(&y.1.id)));
    let total = found.len();
    let whose = if a.mine { "of yours " } else { "" };
    let range = a.radius.map_or(String::new(), |r| format!(" within {} m", num(r)));
    if total == 0 {
        return Ok(format!("No objects {whose}found{range}."));
    }
    let owner = |id: &str| s.name_of_user(id).unwrap_or_else(|| short_user(id));
    let occupant = |seat: u64| s.occupant(seat);
    let mut out = format!("{total} object(s) {whose}found{range}");
    if total > a.limit {
        out.push_str(&format!(", showing the nearest {}", a.limit));
    }
    out.push_str(":\n");
    for (d, o) in found.into_iter().take(a.limit) {
        let p = o.spec.as_ref().and_then(|x| x.position).unwrap_or_default();
        out.push_str(&format!(
            "- {} — {}\n",
            describe_object(o, &owner, &occupant),
            format::where_is(d, format::bearing(&here, yaw, &p))
        ));
    }
    if s.objects_dropped {
        out.push_str("(The world has more objects than the local copy holds; some are missing.)\n");
    }
    Ok(out.trim_end().to_string())
}

pub(super) struct ListArgs {
    radius: Option<f32>,
    mine: bool,
    limit: usize,
}

pub(super) fn list_args(a: &Args) -> Result<ListArgs, String> {
    let radius = match a.f32("radius")? {
        Some(r) if r <= 0.0 => return Err(a.err("`radius` must be more than 0 metres")),
        r => r,
    };
    Ok(ListArgs {
        radius,
        mine: a.choice("owner", &["me", "anyone"])?.as_deref() == Some("me"),
        limit: a.u32("limit", 1, 500)?.unwrap_or(50) as usize,
    })
}

#[cfg(test)]
mod tests {
    use tv_proto::v1::{Welcome, WorldInfo};

    use super::*;

    fn session(terrain: &str) -> Session {
        Session::from_welcome(Welcome {
            world: Some(WorldInfo {
                name: "Hills".into(),
                ground_size: 256.0,
                ground: "grass".into(),
                terrain: terrain.into(),
                ..Default::default()
            }),
            ..Default::default()
        })
    }

    #[test]
    fn world_info_says_whether_the_ground_is_flat_or_hilly() {
        let flat = world_info(&session("")).unwrap();
        assert!(
            flat.contains("Ground: flat grass, 256 x 256 m, centred on (0, 0, 0) at y = 0"),
            "{flat}"
        );
        let hills = world_info(&session("terrain")).unwrap();
        assert!(hills.contains("Ground: hills grass, 256 x 256 m"), "{hills}");
        assert!(hills.contains("45 degrees"), "{hills}");
    }
}
