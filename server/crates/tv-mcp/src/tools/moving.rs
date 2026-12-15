//! The moving tools: `move_to` and `stop`, kept inside the world.

use super::*;

pub(super) struct MoveArgs {
    x: f32,
    y: Option<f32>,
    z: f32,
    mode: MoveMode,
    wait: bool,
    timeout: Option<f32>,
}

pub(super) fn move_args(a: &Args) -> Result<MoveArgs, String> {
    let x = a.f32("x")?.ok_or_else(|| a.missing("x"))?;
    let z = a.f32("z")?.ok_or_else(|| a.missing("z"))?;
    let mode = match a.choice("mode", &["walk", "run", "fly"])?.as_deref() {
        None | Some("walk") => MoveMode::Walk,
        Some("run") => MoveMode::Run,
        _ => MoveMode::Fly,
    };
    Ok(MoveArgs {
        x,
        y: a.f32("y")?,
        z,
        mode,
        wait: a.bool("wait")?.unwrap_or(true),
        timeout: a.seconds("timeout_s", MAX_WAIT_S)?,
    })
}

/// How long to wait for a walk by default. The numbers come from the server
/// (our position, the speeds), so a NaN or an infinity is refused, not
/// turned into a `Duration`, which would panic.
fn default_timeout(travel: f32, settle: f32) -> Result<f32, String> {
    if !travel.is_finite() || !settle.is_finite() || travel < 0.0 || settle < 0.0 {
        return Err("move_to: the server reported a position or speed that is not a usable \
                    number, so the way cannot be worked out. Not moving."
            .into());
    }
    // A walk may go round obstacles, so allow for a way longer than the straight line.
    Ok((travel.max(settle) * 2.0 + 3.0).clamp(5.0, MAX_WAIT_S))
}

pub(super) fn bounds(s: &Session) -> Option<(Vec3, Vec3)> {
    let (lo, hi) = (s.world.bounds_min?, s.world.bounds_max?);
    (hi.x > lo.x && hi.y > lo.y && hi.z > lo.z).then_some((lo, hi))
}

pub(super) fn outside(s: &Session, p: &Vec3, check_y: bool) -> Option<String> {
    let (lo, hi) = bounds(s)?;
    let out = p.x < lo.x
        || p.x > hi.x
        || p.z < lo.z
        || p.z > hi.z
        || (check_y && (p.y < lo.y || p.y > hi.y));
    out.then(|| {
        format!(
            "{} is outside the world bounds, which run from {} to {}; pick a point inside",
            vec3(Some(p)),
            vec3(Some(&lo)),
            vec3(Some(&hi))
        )
    })
}

/// How fast (m/s) the server brings a walking or running avatar down to the
/// ground; only used to size the default timeout.
pub(super) const GROUND_SETTLE_SPEED: f32 = 10.0;

/// Ground level: the plane y = 0, clamped into the world bounds. A walking or
/// running `MoveTo` is sent with this as its y; the walk ends on whatever
/// floor is there (the ground, or the top of something built).
pub(super) fn ground_y(s: &Session) -> f32 {
    match bounds(s) {
        Some((lo, hi)) => 0.0f32.clamp(lo.y, hi.y),
        None => 0.0,
    }
}

pub(super) fn speed(s: &Session, mode: MoveMode) -> f32 {
    let l = &s.limits;
    let v = match mode {
        MoveMode::Run => l.run_speed,
        MoveMode::Fly => l.fly_speed,
        _ => l.walk_speed,
    };
    if v > 0.0 {
        v
    } else {
        match mode {
            MoveMode::Run => 6.0,
            MoveMode::Fly => 16.0,
            _ => 2.0,
        }
    }
}

pub(super) async fn move_to(bridge: &Bridge, m: MoveArgs) -> Outcome {
    let fly = m.mode == MoveMode::Fly;
    let (target, start_updates, start_pos, timeout) = {
        let st = bridge.lock();
        let s = st.session.as_ref().ok_or_else(not_connected)?;
        let here = s.my_position();
        // Walking and running end at ground level: the server brings the
        // avatar down to y = 0 (clamped into the bounds) while it travels.
        let y = if fly { m.y.unwrap_or(here.y) } else { ground_y(s) };
        let target = Vec3 { x: m.x, y, z: m.z };
        if let Some(e) = outside(s, &target, fly) {
            return Err(format!("move_to: {e}."));
        }
        let travel = format::distance_xz(&here, &target) / speed(s, m.mode);
        let settle = if fly { 0.0 } else { (here.y - target.y).abs() / GROUND_SETTLE_SPEED };
        let default = default_timeout(travel, settle)?;
        (target, s.me_updates, here, m.timeout.unwrap_or(default))
    };
    let mut changed = bridge.subscribe();
    let mut pending = bridge
        .send(C::MoveTo(tv_proto::v1::MoveTo { target: Some(target), mode: m.mode as i32 }))?;
    let mode = format::mode_name(m.mode as i32);
    let target_text =
        if fly { vec3(Some(&target)) } else { format!("({}, {})", num(target.x), num(target.z)) };

    if !m.wait {
        confirm(bridge, &mut pending, "move there").await?;
        return Ok(format!(
            "Started to {mode} from {} towards {target_text}. Not waiting: use who or look to \
             check progress, stop to cancel.",
            vec3(Some(&start_pos))
        ));
    }

    let deadline = Instant::now() + Duration::from_secs_f32(timeout);
    // A walk to the spot the avatar already stands on changes nothing, so the server sends nothing;
    // that is only known for sure on the ground, so above it the tool waits this long for a state.
    let grace = (Instant::now() + Duration::from_secs(1)).min(deadline);
    let mut reply_done = false;
    loop {
        {
            let st = bridge.lock();
            let Some(s) = st.session.as_ref() else {
                return Err("The connection to the world was lost while moving.".into());
            };
            let t = s.my_transform();
            let pos = t.position.unwrap_or_default();
            // A walk ends on the floor at the target, whatever its height: only x and z count.
            let left = if fly {
                format::distance(&pos, &target)
            } else {
                format::distance_xz(&pos, &target)
            };
            let speed_now =
                t.velocity.map(|v| (v.x * v.x + v.y * v.y + v.z * v.z).sqrt()).unwrap_or(0.0);
            let stopped = s.me_updates > start_updates && speed_now < 0.05;
            // Already there before the server sent anything: it will send nothing. A walk also needs
            // to stand on the floor there, which the tool cannot see: on the ground it surely does;
            // higher up, once the server has sent nothing for a while.
            let settled = fly || (pos.y - target.y).abs() <= AT_TARGET || Instant::now() >= grace;
            let already = s.me_updates == start_updates && left <= AT_TARGET && settled;
            if already || (stopped && left <= ARRIVE_TOLERANCE) {
                return Ok(format!("Arrived at {} ({mode}).", vec3(Some(&pos))));
            }
            if stopped {
                return Ok(format!(
                    "Stopped at {}, {} m short of {target_text}. The server ended the move early \
                     (for example the target cannot be reached, so the walk went as near as it \
                     could; a solid object put in the way; the world's edge; \
                     or another command cancelled it).",
                    vec3(Some(&pos)),
                    num(left)
                ));
            }
        }
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            let st = bridge.lock();
            let pos = st.session.as_ref().map(|s| s.my_position()).unwrap_or_default();
            let left = if fly {
                format::distance(&pos, &target)
            } else {
                format::distance_xz(&pos, &target)
            };
            return Ok(format!(
                "Not there yet after {} s: now at {}, {} m from {target_text}. The avatar is still \
                 on its way; call move_to again to keep waiting, or stop to cancel.",
                num(timeout),
                vec3(Some(&pos)),
                num(left)
            ));
        }
        tokio::select! {
            r = pending.wait(remaining), if !reply_done => {
                reply_done = true;
                if let Reply::Message(msg) = r
                    && let Some(e) = refused(&msg, "move there") {
                        return Err(e);
                    }
            }
            r = changed.changed() => {
                if r.is_err() {
                    return Err(not_connected());
                }
            }
            _ = tokio::time::sleep_until(deadline) => {}
            _ = tokio::time::sleep_until(grace), if Instant::now() < grace => {}
        }
    }
}

pub(super) async fn stop(bridge: &Bridge) -> Outcome {
    let mut pending = bridge.send(C::Stop(tv_proto::v1::Stop {}))?;
    confirm(bridge, &mut pending, "stop").await?;
    with_session(bridge, |s| Ok(format!("Stopped at {}.", vec3(Some(&s.my_position())))))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_default_timeout_is_clamped() {
        assert_eq!(default_timeout(0.0, 0.0), Ok(5.0));
        assert_eq!(default_timeout(10.0, 0.0), Ok(23.0));
        assert_eq!(default_timeout(1e9, 0.0), Ok(MAX_WAIT_S));
    }

    #[test]
    fn a_nan_or_infinite_distance_is_an_error_not_a_panic() {
        for bad in [f32::NAN, f32::INFINITY, f32::NEG_INFINITY, -1.0] {
            assert!(default_timeout(bad, 0.0).is_err(), "{bad}");
            assert!(default_timeout(0.0, bad).is_err(), "{bad}");
        }
    }
}
