//! The chat tools: `say`, `recent_chat` and `wait_for_chat`.

use super::*;

pub(super) struct SayArgs {
    text: String,
    channel: ChatChannel,
}

pub(super) fn say_args(a: &Args) -> Result<SayArgs, String> {
    let text = a.string("text")?.ok_or_else(|| a.missing("text"))?;
    let text = text.trim().to_string();
    if text.is_empty() {
        return Err(a.err("`text` is empty; say something"));
    }
    let channel = match a.choice("channel", &["local", "world"])?.as_deref() {
        Some("world") => ChatChannel::World,
        _ => ChatChannel::Local,
    };
    Ok(SayArgs { text, channel })
}

pub(super) async fn say(bridge: &Bridge, a: SayArgs) -> Outcome {
    let (max, radius) = {
        let st = bridge.lock();
        let s = st.session.as_ref().ok_or_else(not_connected)?;
        let max = if s.limits.max_chat_chars > 0 { s.limits.max_chat_chars } else { 500 };
        let r = if s.limits.local_chat_radius > 0.0 { s.limits.local_chat_radius } else { 20.0 };
        (max as usize, r)
    };
    let len = a.text.chars().count();
    if len > max {
        return Err(format!(
            "say: `text` is {len} characters; the world allows at most {max}. Shorten it or \
             split it into several messages."
        ));
    }
    let mut pending = bridge
        .send(C::Chat(tv_proto::v1::Chat { channel: a.channel as i32, text: a.text.clone() }))?;
    // The server answers with our own ChatMessage (reply_to set) or an Error.
    confirm(bridge, &mut pending, "pass on your message").await?;
    Ok(match a.channel {
        ChatChannel::World => format!("You said to the whole world: {}", a.text),
        _ => format!("You said (heard within {} m): {}", num(radius), a.text),
    })
}

pub(super) struct RecentArgs {
    since_last: bool,
    limit: usize,
    events: bool,
}

pub(super) fn recent_args(a: &Args) -> Result<RecentArgs, String> {
    Ok(RecentArgs {
        since_last: a.bool("since_last")?.unwrap_or(true),
        limit: a.u32("limit", 1, 300)?.unwrap_or(50) as usize,
        events: a.bool("include_events")?.unwrap_or(true),
    })
}

/// Renders log lines after `after`, keeping the newest `limit`, and moves the cursor.
pub(super) fn take_lines(
    bridge: &Bridge,
    after: u64,
    limit: usize,
    events: bool,
) -> (Vec<String>, usize) {
    let mut st = bridge.lock();
    let lines = st.log.lines_after(after, events);
    let skipped = lines.len().saturating_sub(limit);
    let kept: Vec<&LogLine> = lines.iter().skip(skipped).collect();
    let rendered = kept.iter().map(|l| l.render()).collect();
    // Everything up to the newest line shown counts as returned. With events
    // included that is everything in the log.
    let last = if events { st.log.latest() } else { kept.last().map(|l| l.n()).unwrap_or(0) };
    drop(kept);
    drop(lines);
    if last > st.log.cursor {
        st.log.cursor = last;
    }
    (rendered, skipped)
}

pub(super) fn recent_chat(bridge: &Bridge, a: RecentArgs) -> String {
    let after = if a.since_last { bridge.lock().log.cursor } else { 0 };
    let (lines, skipped) = take_lines(bridge, after, a.limit, a.events);
    if lines.is_empty() {
        return if a.since_last {
            "No new chat since you last checked.".into()
        } else {
            "No chat heard yet.".into()
        };
    }
    let mut out = if a.since_last {
        format!("{} new line(s) since you last checked, oldest first:\n", lines.len())
    } else {
        format!("Last {} line(s), oldest first:\n", lines.len())
    };
    if skipped > 0 {
        out.push_str(&format!("({skipped} older line(s) not shown; raise limit to see more)\n"));
    }
    out.push_str(&lines.join("\n"));
    out
}

pub(super) async fn wait_for_chat(bridge: &Bridge, timeout: Option<f32>) -> String {
    let timeout = timeout.unwrap_or(30.0);
    let deadline = Instant::now() + Duration::from_secs_f32(timeout);
    let mut changed = bridge.subscribe();
    let heard_at_start = bridge.lock().log.heard;
    let mut timed_out = false;
    loop {
        {
            let st = bridge.lock();
            if st.log.heard > heard_at_start || st.log.unread_from_others() {
                break;
            }
        }
        tokio::select! {
            r = changed.changed() => if r.is_err() { break },
            _ = tokio::time::sleep_until(deadline) => { timed_out = true; break }
        }
    }
    let after = bridge.lock().log.cursor;
    let (lines, skipped) = take_lines(bridge, after, 300, true);
    let mut out = if timed_out {
        format!("No one said anything you could hear in {} s.", num(timeout))
    } else {
        "New chat:".to_string()
    };
    if !lines.is_empty() {
        if timed_out {
            out.push_str(" Other new lines:");
        }
        if skipped > 0 {
            out.push_str(&format!("\n({skipped} older line(s) not shown)"));
        }
        out.push('\n');
        out.push_str(&lines.join("\n"));
    }
    if !bridge.is_connected() {
        out.push_str("\n(Not connected to the world at the moment; it will reconnect.)");
    }
    out
}
