//! The seat tools: `sit` and `stand`.

use super::*;

/// Waits until the own transform satisfies `done` (the server reports it at
/// its next tick), up to the reply timeout. `None` if it never did.
pub(super) async fn own_state(
    bridge: &Bridge,
    done: impl Fn(&tv_proto::v1::AvatarTransform) -> bool,
) -> Result<Option<tv_proto::v1::AvatarTransform>, String> {
    let mut changed = bridge.subscribe();
    let deadline = Instant::now() + bridge.config().reply_timeout;
    loop {
        let t = bridge.lock().session.as_ref().map(|s| s.my_transform());
        match t {
            None => return Err(not_connected()),
            Some(t) if done(&t) => return Ok(Some(t)),
            Some(_) => {}
        }
        if Instant::now() >= deadline {
            return Ok(None);
        }
        tokio::select! {
            r = changed.changed() => if r.is_err() { return Err(not_connected()) },
            _ = tokio::time::sleep_until(deadline) => {}
        }
    }
}

pub(super) async fn sit_on(bridge: &Bridge, id: u64) -> Outcome {
    let (mark, radius) = {
        let st = bridge.lock();
        let s = st.session.as_ref().ok_or_else(not_connected)?;
        let r = if s.limits.touch_radius > 0.0 { s.limits.touch_radius } else { 10.0 };
        (st.log.latest(), r)
    };
    let msg = bridge.request(C::Sit(tv_proto::v1::Sit { object_id: id })).await?;
    if let Some(mut e) = refused(&msg, &format!("let you sit on object {id}")) {
        if e.contains("too far") {
            e.push_str(&format!(" Use move_to to get within {} m of it first.", num(radius)));
        } else if e.contains("not a seat") {
            e.push_str(
                " Only objects marked as seats can be sat on; look and list_objects call them \
                 \"a free seat\" (whoever may edit an object can make it one with edit_object \
                 seat=true).",
            );
        } else if e.contains("taken") {
            e.push_str(" Pick another seat, or wait until they get up.");
        }
        return Err(e);
    }
    let Some(seated) = own_state(bridge, |t| t.seated_on == id).await? else {
        return Err(format!(
            "The world accepted sitting on object {id} but did not place you on it within {} s.",
            num(bridge.config().reply_timeout.as_secs_f32())
        ));
    };
    // Give the seat's script a moment to react (on_sit).
    tokio::time::sleep(SIT_SETTLE).await;
    let mut out = format!(
        "You are sitting on object {id}{} at {}, facing {}°. You stay seated until you \
         stand_up or move_to.",
        label_of(bridge, id),
        vec3(seated.position.as_ref()),
        num(seated.yaw)
    );
    for line in object_lines(bridge, id, mark) {
        out.push_str(&format!("\nIt said: {line}"));
    }
    Ok(out)
}

pub(super) async fn stand_up(bridge: &Bridge) -> Outcome {
    let seat = {
        let st = bridge.lock();
        st.session.as_ref().ok_or_else(not_connected)?.my_transform().seated_on
    };
    let mut pending = bridge.send(C::Stand(tv_proto::v1::Stand {}))?;
    confirm(bridge, &mut pending, "let you stand up").await?;
    if seat == 0 {
        return with_session(bridge, |s| {
            Ok(format!("You were not sitting; you stand at {}.", vec3(Some(&s.my_position()))))
        });
    }
    match own_state(bridge, |t| t.seated_on == 0).await? {
        Some(t) => Ok(format!(
            "You stood up from object {seat}{} and stand at {}.",
            label_of(bridge, seat),
            vec3(t.position.as_ref())
        )),
        None => Ok("The world accepted standing up but has not reported you standing yet; look \
                    shows where you are."
            .into()),
    }
}
