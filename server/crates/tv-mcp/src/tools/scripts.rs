//! The script tools: touching an object, and reading, setting and removing its script.

use super::*;

/// ` "door"` for a named object in the local copy, else nothing.
pub(super) fn label_of(bridge: &Bridge, id: u64) -> String {
    let st = bridge.lock();
    st.session
        .as_ref()
        .and_then(|s| s.objects.get(&id))
        .and_then(|o| o.spec.as_ref())
        .filter(|s| !s.name.is_empty())
        .map_or(String::new(), |s| format!(" {:?}", s.name))
}

/// The chat lines object `id` spoke after log position `after`.
pub(super) fn object_lines(bridge: &Bridge, id: u64, after: u64) -> Vec<String> {
    let st = bridge.lock();
    st.log
        .chat
        .iter()
        .filter(|c| c.n > after && c.entry.sender_object_id == id)
        .map(|c| c.entry.text.clone())
        .collect()
}

pub(super) async fn touch(bridge: &Bridge, id: u64) -> Outcome {
    let (before, mark, radius) = {
        let st = bridge.lock();
        let s = st.session.as_ref().ok_or_else(not_connected)?;
        let r = if s.limits.touch_radius > 0.0 { s.limits.touch_radius } else { 10.0 };
        (s.objects.get(&id).cloned(), st.log.latest(), r)
    };
    let mut changed = bridge.subscribe();
    let msg = bridge
        .request(C::ObjectTouch(tv_proto::v1::ObjectTouch { member: 0, object_id: id }))
        .await?;
    if let Some(mut e) = refused(&msg, &format!("let you touch object {id}")) {
        if e.contains("too far") {
            e.push_str(&format!(" Use move_to to get within {} m of it first.", num(radius)));
        } else if e.contains("does not react to touch") {
            e.push_str(
                " Only objects with a running script that defines on_touch react; look and \
                 list_objects mark them \"reacts to touch\".",
            );
        }
        return Err(e);
    }
    // What the script does arrives as ordinary updates and chat: collect
    // what shows within a moment.
    let start = Instant::now();
    let mut first_effect: Option<Instant> = None;
    loop {
        let now_obj = bridge.lock().session.as_ref().and_then(|s| s.objects.get(&id).cloned());
        let effect = now_obj != before || !object_lines(bridge, id, mark).is_empty();
        if effect && first_effect.is_none() {
            first_effect = Some(Instant::now());
        }
        let deadline = match first_effect {
            Some(t) => t + TOUCH_SETTLE,
            None => start + TOUCH_WAIT,
        };
        if Instant::now() >= deadline {
            break;
        }
        tokio::select! {
            r = changed.changed() => if r.is_err() { break },
            _ = tokio::time::sleep_until(deadline) => {}
        }
    }
    let after = bridge.lock().session.as_ref().and_then(|s| s.objects.get(&id).cloned());
    let said = object_lines(bridge, id, mark);
    let mut out = format!("You touched object {id}{}.", label_of(bridge, id));
    if first_effect.is_none() {
        out.push_str(&format!(
            " Nothing visible happened within {} s: the script may only remember the touch, \
             or act later (recent_chat and look show later effects; get_script shows whether \
             it failed).",
            num(TOUCH_WAIT.as_secs_f32())
        ));
        return Ok(out);
    }
    if let Some(o) = after.filter(|o| Some(o) != before.as_ref()) {
        out.push_str(&format!("\nIts script changed it; now: {}", render_own(bridge, &o)));
    }
    for line in said {
        out.push_str(&format!("\nIt said: {line}"));
    }
    Ok(out)
}

/// The line of `source` an error points at, quoted, if there is one.
pub(super) fn error_line_text(source: &str, line: u32) -> Option<String> {
    let text = source.lines().nth((line as usize).checked_sub(1)?)?;
    Some(format!("Line {line} reads: {}", text.trim()))
}

/// The error of a ScriptInfo as `line 3: message`.
pub(super) fn error_text_of(info: &tv_proto::v1::ScriptInfo) -> String {
    if info.error_line > 0 {
        format!("line {}: {}", info.error_line, info.error)
    } else {
        info.error.clone()
    }
}

/// The reply to a ScriptGet or ScriptSet, or why there is none.
pub(super) async fn script_request(
    bridge: &Bridge,
    body: C,
    what: &str,
) -> Result<tv_proto::v1::ScriptInfo, String> {
    let msg = bridge.request(body).await?;
    if let Some(mut e) = refused(&msg, what) {
        if e.contains("ERROR_CODE_SCRIPT") {
            e.push_str(" (Scripting is switched off in this world; ask its host.)");
        }
        return Err(e);
    }
    match msg.body {
        Some(S::ScriptInfo(info)) => Ok(info),
        _ => Err(format!("The world answered with something other than a script ({what}).")),
    }
}

pub(super) async fn get_script(bridge: &Bridge, id: u64) -> Outcome {
    use tv_proto::v1::ScriptState;
    let body = C::ScriptGet(tv_proto::v1::ScriptGet { object_id: id });
    let info = script_request(bridge, body, &format!("show the script of object {id}")).await?;
    let label = format!("object {id}{}", label_of(bridge, id));
    let head = match ScriptState::try_from(info.state) {
        Ok(ScriptState::None) => return Ok(format!("{label} has no script.")),
        Ok(ScriptState::Running) if info.error.is_empty() => {
            format!("The script of {label} is RUNNING.")
        }
        Ok(ScriptState::Running) => format!(
            "The script of {label} is RUNNING, but the world refused its last request: {}.",
            error_text_of(&info)
        ),
        Ok(ScriptState::Failed) => {
            let mut h = format!(
                "The script of {label} FAILED and is not running. Error at {}.",
                error_text_of(&info)
            );
            if let Some(l) = error_line_text(&info.source, info.error_line) {
                h.push_str(&format!("\n{l}"));
            }
            h.push_str("\nFix it and save it again with set_script.");
            h
        }
        Ok(ScriptState::Disabled) => format!(
            "{label} has a script, but scripting is switched off in this world, so it does not \
             run."
        ),
        _ => format!("The script of {label} is in an unknown state ({}).", info.state),
    };
    Ok(format!("{head}\nSource ({} bytes):\n```lua\n{}\n```", info.source.len(), info.source))
}

pub(super) async fn set_script(bridge: &Bridge, id: u64, source: String) -> Outcome {
    use tv_proto::v1::ScriptState;
    {
        let st = bridge.lock();
        let s = st.session.as_ref().ok_or_else(not_connected)?;
        if !s.can_build() {
            return Err(format!(
                "set_script: your role is {}, which may not edit objects or their scripts.",
                format::role_name(s.role)
            ));
        }
        if !s.world.scripts_enabled {
            return Err("set_script: scripting is switched off in this world; scripts cannot \
                        be set."
                .into());
        }
        let max = if s.limits.max_script_bytes > 0 { s.limits.max_script_bytes } else { 16_384 };
        if source.len() > max as usize {
            return Err(format!(
                "set_script: the source is {} bytes; the world allows at most {max}. Make it \
                 shorter.",
                source.len()
            ));
        }
    }
    let touch = source.contains("on_touch");
    let body = C::ScriptSet(tv_proto::v1::ScriptSet { object_id: id, source });
    let info = script_request(bridge, body, &format!("set the script of object {id}")).await?;
    let label = format!("object {id}{}", label_of(bridge, id));
    match ScriptState::try_from(info.state) {
        Ok(ScriptState::Running) => {
            let mut out = format!("The script of {label} is RUNNING.");
            if touch {
                out.push_str(" Test its on_touch with touch_object.");
            }
            out.push_str(
                " If it raises an error later it stops: recent_chat then reports the failure \
                 and get_script shows the error and line.",
            );
            Ok(out)
        }
        Ok(ScriptState::Failed) => {
            let mut out = format!(
                "The script of {label} FAILED and is not running. Error at {}.",
                error_text_of(&info)
            );
            if let Some(l) = error_line_text(&info.source, info.error_line) {
                out.push_str(&format!("\n{l}"));
            }
            out.push_str(
                "\nIt was stored as sent. Fix the source and call set_script again with the \
                 whole corrected script (script_help lists the API).",
            );
            Err(out)
        }
        _ => Ok(format!("The world stored the script of {label}; its state is {}.", info.state)),
    }
}

pub(super) async fn remove_script(bridge: &Bridge, id: u64) -> Outcome {
    let body = C::ScriptSet(tv_proto::v1::ScriptSet { object_id: id, source: String::new() });
    script_request(bridge, body, &format!("remove the script of object {id}")).await?;
    Ok(format!(
        "Removed the script of object {id}{} (and the values it stored). The object stays as \
         it is.",
        label_of(bridge, id)
    ))
}
