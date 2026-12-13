//! Turning server messages into readable lines, and tracking who and what is
//! present so the lines can use names instead of ids.

use std::collections::BTreeMap;

use tv_proto::v1::{
    AvatarInfo, AvatarTransform, ChatChannel, ChatEntry, ObjectInfo, Observation, ScriptInfo,
    ScriptState, ServerMessage, Vec3, server_message::Body as SBody,
};

use crate::{
    client::{Client, error_code_name},
    parse::{color_hex, kind_name, material_name, mode_name, role_name, shape_name},
};

/// Formats a vector as `(1.00, 0.501, -2.50)`: see [`num`].
pub fn vec(v: &Option<Vec3>) -> String {
    let v = v.unwrap_or_default();
    format!("({}, {}, {})", num(v.x), num(v.y), num(v.z))
}

/// Two decimals, and a third when it is not zero: millimetres show (a placed
/// object rests 1 mm above what it stands on, so a 1 m box on the ground is at
/// 0.501, as the client's Object tab shows), and round values stay short.
pub fn num(x: f32) -> String {
    let s = format!("{x:.3}");
    match s.strip_suffix('0') {
        Some(short) => short.to_string(),
        None => s,
    }
}

/// The avatars and objects this client knows about.
#[derive(Clone, Debug, Default)]
pub struct Roster {
    pub self_id: u64,
    pub avatars: BTreeMap<u64, AvatarInfo>,
    pub objects: BTreeMap<u64, ObjectInfo>,
}

impl Roster {
    /// Starts from the join-time state of a client.
    pub fn from_client(client: &Client) -> Self {
        let mut r = Roster { self_id: client.avatar_id(), ..Default::default() };
        if let Some(me) = &client.welcome().avatar {
            r.avatars.insert(client.avatar_id(), me.clone());
        }
        for a in &client.snapshot().avatars {
            r.avatars.insert(a.id, a.clone());
        }
        for o in &client.snapshot().objects {
            r.objects.insert(o.id, o.clone());
        }
        r
    }

    /// The display name of an avatar, or `avatar <id>` when unknown.
    pub fn name(&self, id: u64) -> String {
        match self.avatars.get(&id) {
            Some(a) if !a.name.is_empty() => a.name.clone(),
            _ => format!("avatar {id}"),
        }
    }

    /// Updates the roster from a server message.
    pub fn apply(&mut self, msg: &ServerMessage) {
        match &msg.body {
            Some(SBody::Snapshot(s)) => {
                for a in &s.avatars {
                    self.avatars.insert(a.id, a.clone());
                }
                for o in &s.objects {
                    self.objects.insert(o.id, o.clone());
                }
            }
            Some(SBody::AvatarJoined(j)) => {
                if let Some(a) = &j.avatar {
                    self.avatars.insert(a.id, a.clone());
                }
            }
            Some(SBody::AvatarUpdated(u)) => {
                if let Some(a) = &u.avatar {
                    self.avatars.insert(a.id, a.clone());
                }
            }
            // AvatarLeft: the name is kept for the "left" line and removed by
            // `forget_left` after printing.
            Some(SBody::AvatarStates(s)) => {
                for e in &s.states {
                    if let Some(a) = self.avatars.get_mut(&e.avatar_id) {
                        a.transform = e.transform.clone();
                    }
                }
            }
            Some(SBody::AvatarCorrection(c)) => {
                let id = self.self_id;
                if let Some(a) = self.avatars.get_mut(&id) {
                    a.transform = c.transform.clone();
                }
            }
            Some(SBody::ObjectCreated(c)) => {
                if let Some(o) = &c.object {
                    self.objects.insert(o.id, o.clone());
                }
            }
            Some(SBody::ObjectUpdated(u)) => {
                if let Some(o) = &u.object {
                    self.objects.insert(o.id, o.clone());
                }
            }
            Some(SBody::ObjectDeleted(d)) => {
                self.objects.remove(&d.id);
            }
            _ => {}
        }
    }

    /// Removes avatars that a message says have left. Call after printing.
    pub fn forget_left(&mut self, msg: &ServerMessage) {
        if let Some(SBody::AvatarLeft(l)) = &msg.body {
            self.avatars.remove(&l.avatar_id);
        }
    }

    /// One line per present avatar, for `/who`.
    pub fn who(&self) -> Vec<String> {
        self.avatars
            .values()
            .map(|a| {
                let me = if a.id == self.self_id { " (you)" } else { "" };
                format!("{}{me}", avatar_line(a))
            })
            .collect()
    }
}

/// `Ada (avatar 3, human, builder) at (1.00, 0.00, -2.50)`, with
/// `sitting on object 7` at the end while seated.
pub fn avatar_line(a: &AvatarInfo) -> String {
    let pos = a.transform.as_ref().map(|t| vec(&t.position)).unwrap_or_else(|| "?".into());
    let mut line = format!(
        "{} (avatar {}, {}, {}, user {}) at {pos}",
        a.name,
        a.id,
        kind_name(a.kind),
        role_name(a.role),
        a.user_id
    );
    if let Some(seat) = a.transform.as_ref().map(|t| t.seated_on).filter(|s| *s != 0) {
        line += &format!(" sitting on object {seat}");
    }
    line
}

/// `object 7 box "door" at (..) rot (..) scale (..) #ff0000 glossy solid locked
/// scripted touchable seat owner u text "Open me"`. `scripted` means the
/// object has a script (running or failed), `touchable` that touching it does
/// something, `seat` that avatars can sit on it; the floating text comes
/// last, quoted with escapes.
pub fn object_line(o: &ObjectInfo) -> String {
    let s = o.spec.clone().unwrap_or_default();
    let mut line = format!("object {} {}", o.id, shape_name(s.shape));
    if !s.name.is_empty() {
        line += &format!(" \"{}\"", s.name);
    }
    let r = s.rotation.unwrap_or_default();
    line += &format!(
        " at {} rot ({:.3}, {:.3}, {:.3}, {:.3}) scale {} {} {}",
        vec(&s.position),
        r.x,
        r.y,
        r.z,
        r.w,
        vec(&s.scale),
        s.color.map(|c| color_hex(&c)).unwrap_or_else(|| "nocolor".into()),
        material_name(s.material),
    );
    if s.solid {
        line += " solid";
    }
    if s.locked {
        line += " locked";
    }
    if o.scripted {
        line += " scripted";
    }
    if o.touchable {
        line += " touchable";
    }
    if s.seat {
        line += " seat";
    }
    if s.water {
        line += " water";
    }
    line += &format!(" owner {}", o.owner_id);
    if let Some(origin) = &o.origin {
        line += &format!(
            " creator {} copy={} transfer={} modify={}",
            origin.creator_id, origin.copy, origin.transfer, origin.modify
        );
    }
    if !s.text.is_empty() {
        line += &format!(" text {:?}", s.text);
    }
    line
}

/// `running`, `failed`, `none` or `disabled`.
pub fn script_state_name(state: i32) -> String {
    ScriptState::try_from(state)
        .map(|s| s.as_str_name().trim_start_matches("SCRIPT_STATE_").to_lowercase())
        .unwrap_or(format!("state {state}"))
}

/// One line saying what the script of an object is doing:
/// `script of object 7: failed at line 3: unexpected symbol near 'then'`.
pub fn script_status(info: &ScriptInfo) -> String {
    let head = format!("script of object {}: ", info.object_id);
    let at =
        if info.error_line > 0 { format!(" at line {}", info.error_line) } else { String::new() };
    match ScriptState::try_from(info.state) {
        Ok(ScriptState::Failed) => format!("{head}failed{at}: {}", info.error),
        Ok(ScriptState::None) => format!("{head}none (the object has no script)"),
        Ok(ScriptState::Disabled) => {
            format!("{head}disabled (scripting is switched off in this world)")
        }
        Ok(ScriptState::Running) if !info.error.is_empty() => {
            format!("{head}running (the world refused its last request{at}: {})", info.error)
        }
        _ => format!("{head}{}", script_state_name(info.state)),
    }
}

/// The source with line numbers, `  3 | if then`, for reading on a terminal.
pub fn numbered_source(source: &str) -> Vec<String> {
    let width = source.lines().count().max(1).to_string().len();
    source.lines().enumerate().map(|(i, l)| format!("  {:>width$} | {l}", i + 1)).collect()
}

/// The line of the source an error points at, numbered, if there is one.
pub fn error_context(info: &ScriptInfo) -> Option<String> {
    let n = info.error_line as usize;
    let line = info.source.lines().nth(n.checked_sub(1)?)?;
    Some(format!("  {n} | {line}"))
}

fn transform_line(t: &Option<AvatarTransform>) -> String {
    let t = t.clone().unwrap_or_default();
    let mut s = format!("{} yaw {:.0} {}", vec(&t.position), t.yaw, mode_name(t.move_mode));
    if !t.animation.is_empty() {
        s += &format!(" \"{}\"", t.animation);
    }
    if t.seated_on != 0 {
        s += &format!(" sitting on object {}", t.seated_on);
    }
    s
}

/// `[world] Ada (agent): hello`, or `[local] door (object 12, script): hi`
/// for a line spoken by an object's script.
pub fn chat_line(e: &ChatEntry) -> String {
    let channel = match ChatChannel::try_from(e.channel) {
        Ok(ChatChannel::Local) => "local",
        Ok(ChatChannel::World) => "world",
        _ => "?",
    };
    if e.sender_object_id != 0 {
        return format!(
            "[{channel}] {} (object {}, script): {}",
            e.sender_name, e.sender_object_id, e.text
        );
    }
    format!("[{channel}] {} ({}): {}", e.sender_name, kind_name(e.sender_kind), e.text)
}

/// The lines for an `Observation`: summary first, then the lists.
pub fn observation_lines(o: &Observation) -> Vec<String> {
    let mut lines = vec![format!(
        "observation within {:.1} m{}: {}",
        o.radius,
        if o.truncated { " (truncated)" } else { "" },
        o.summary
    )];
    for a in &o.avatars {
        if let Some(info) = &a.avatar {
            lines.push(format!(
                "  avatar {:6.1} m {:+5.0}°  {}",
                a.distance,
                a.bearing,
                avatar_line(info)
            ));
        }
    }
    for s in &o.objects {
        if let Some(obj) = &s.object {
            lines.push(format!(
                "  object {:6.1} m {:+5.0}°  {}",
                s.distance,
                s.bearing,
                object_line(obj)
            ));
        }
    }
    lines
}

fn inventory_line(item: &tv_proto::v1::InventoryItem) -> String {
    format!("item {} {:?} ({} objects)", item.id, item.name, item.objects.len())
}

/// The readable form of a server message. Most messages are one line; chat
/// history and observations are one line per entry.
pub fn describe(msg: &ServerMessage, roster: &Roster) -> Vec<String> {
    let reply =
        if msg.reply_to != 0 { format!(" [reply to {}]", msg.reply_to) } else { String::new() };
    let one = |s: String| vec![format!("{s}{reply}")];
    let Some(body) = &msg.body else { return one("(empty message)".into()) };
    match body {
        SBody::Welcome(w) => one(format!(
            "welcome: avatar {} user {} role {}",
            w.avatar_id,
            w.user_id,
            role_name(w.role)
        )),
        SBody::Snapshot(s) => one(format!(
            "snapshot: {} avatars, {} objects{}",
            s.avatars.len(),
            s.objects.len(),
            if s.last { " (last)" } else { "" }
        )),
        SBody::AvatarJoined(j) => match &j.avatar {
            Some(a) => one(format!("+ joined: {}", avatar_line(a))),
            None => one("+ joined: (no avatar info)".into()),
        },
        SBody::AvatarLeft(l) => {
            one(format!("- left: {} (avatar {})", roster.name(l.avatar_id), l.avatar_id))
        }
        SBody::AvatarStates(s) => {
            let parts: Vec<String> = s
                .states
                .iter()
                .map(|e| format!("{} {}", roster.name(e.avatar_id), transform_line(&e.transform)))
                .collect();
            one(format!("states: {}", parts.join("; ")))
        }
        SBody::AvatarCorrection(c) => {
            one(format!("! correction: {} ({})", transform_line(&c.transform), c.reason))
        }
        SBody::AvatarUpdated(u) => match &u.avatar {
            Some(a) => one(format!("~ updated: {}", avatar_line(a))),
            None => one("~ updated: (no avatar info)".into()),
        },
        SBody::ChatMessage(c) => match &c.entry {
            Some(e) => one(chat_line(e)),
            None => one("(empty chat)".into()),
        },
        SBody::ChatHistory(h) => {
            let mut lines = vec![format!("chat history: {} messages{reply}", h.entries.len())];
            lines.extend(h.entries.iter().map(|e| format!("  {}", chat_line(e))));
            lines
        }
        SBody::ObjectCreated(c) => one(format!(
            "+ {} (by {})",
            c.object.as_ref().map(object_line).unwrap_or_default(),
            roster.name(c.by_avatar_id)
        )),
        SBody::ObjectUpdated(u) => one(format!(
            "~ {} (by {})",
            u.object.as_ref().map(object_line).unwrap_or_default(),
            roster.name(u.by_avatar_id)
        )),
        SBody::ObjectDeleted(d) => {
            one(format!("- object {} deleted (by {})", d.id, roster.name(d.by_avatar_id)))
        }
        SBody::Observation(o) => {
            let mut lines = observation_lines(o);
            lines[0] += &reply;
            lines
        }
        SBody::Error(e) => one(format!("error {}: {}", error_code_name(e.code), e.message)),
        SBody::Kicked(k) => one(format!("kicked: {}", k.reason)),
        SBody::Pong(p) => {
            let rtt = crate::client::now_ms() - p.client_time_ms;
            one(format!("pong: round trip {rtt} ms"))
        }
        SBody::Ack(_) => one("ok".into()),
        // A push (reply_to 0) tells the owner that a running script failed;
        // a reply (to /script) also shows the source, numbered.
        SBody::ScriptInfo(s) if msg.reply_to == 0 => one(format!("! {}", script_status(s))),
        SBody::ScriptInfo(s) => {
            let mut lines = vec![format!("{}{reply}", script_status(s))];
            lines.extend(numbered_source(&s.source));
            lines
        }
        SBody::InventoryList(l) => {
            let mut lines = vec![format!("inventory: {} items{reply}", l.items.len())];
            lines.extend(l.items.iter().map(|i| format!("  {}", inventory_line(i))));
            lines
        }
        SBody::InventoryUpdated(u) => match &u.item {
            Some(i) => one(format!("~ inventory: {}", inventory_line(i))),
            None => one("~ inventory: (no item)".into()),
        },
        SBody::InventoryRemoved(r) => one(format!("- inventory item {} removed", r.item_id)),
        SBody::AvatarWorn(w) => one(format!(
            "~ worn by {} (avatar {}): {} items",
            roster.name(w.avatar_id),
            w.avatar_id,
            w.items.len()
        )),
        SBody::AssetData(a) => one(format!("asset {}: {} bytes", a.name, a.data.len())),
        SBody::InventoryScript(s) if s.source.is_empty() => {
            one(format!("inventory item {}: no script", s.item_id))
        }
        SBody::InventoryScript(s) => {
            let mut lines = vec![format!("inventory item {} script:{reply}", s.item_id)];
            lines.extend(s.source.lines().map(|l| format!("  {l}")));
            lines
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tv_proto::v1::{ClientKind, ObjectSpec};

    #[test]
    fn vectors_show_millimetres_but_keep_round_values_short() {
        let v = |x, y, z| Some(Vec3 { x, y, z });
        assert_eq!(vec(&v(1.0, 0.501, -2.5)), "(1.00, 0.501, -2.50)");
        assert_eq!(vec(&v(0.0, 0.5, 12.25)), "(0.00, 0.50, 12.25)");
        assert_eq!(vec(&v(0.0004, -0.0016, 3.9996)), "(0.00, -0.002, 4.00)");
        assert_eq!(vec(&None), "(0.00, 0.00, 0.00)");
    }

    fn info(state: ScriptState, source: &str, error: &str, line: u32) -> ScriptInfo {
        ScriptInfo {
            member: 0,
            object_id: 7,
            source: source.into(),
            state: state as i32,
            error: error.into(),
            error_line: line,
        }
    }

    #[test]
    fn script_states_read_plainly() {
        let failed = info(ScriptState::Failed, "a\nb = = 1\n", "unexpected symbol near '='", 2);
        assert_eq!(
            script_status(&failed),
            "script of object 7: failed at line 2: unexpected symbol near '='"
        );
        assert_eq!(error_context(&failed).as_deref(), Some("  2 | b = = 1"));
        let no_line = info(ScriptState::Failed, "x", "the script is too long", 0);
        assert_eq!(script_status(&no_line), "script of object 7: failed: the script is too long");
        assert_eq!(error_context(&no_line), None);
        assert_eq!(
            script_status(&info(ScriptState::Running, "x", "", 0)),
            "script of object 7: running"
        );
        assert_eq!(
            script_status(&info(ScriptState::Running, "x", "out of bounds", 0)),
            "script of object 7: running (the world refused its last request: out of bounds)"
        );
        assert!(
            script_status(&info(ScriptState::None, "", "", 0))
                .ends_with("none (the object has no script)")
        );
        assert!(script_status(&info(ScriptState::Disabled, "x", "", 0)).contains("disabled"));
        let source = (1..=10).map(|i| format!("l{i}")).collect::<Vec<_>>().join("\n");
        let numbered = numbered_source(&source);
        assert_eq!((numbered[0].as_str(), numbered[9].as_str()), ("   1 | l1", "  10 | l10"));
    }

    #[test]
    fn replies_show_the_source_and_pushes_a_warning() {
        let roster = Roster::default();
        let s = info(ScriptState::Running, "x = 1\ny = 2", "", 0);
        let reply = ServerMessage { reply_to: 4, body: Some(SBody::ScriptInfo(s.clone())) };
        assert_eq!(
            describe(&reply, &roster),
            ["script of object 7: running [reply to 4]", "  1 | x = 1", "  2 | y = 2"]
        );
        let f = info(ScriptState::Failed, "boom()", "attempt to call a nil value", 1);
        let push = ServerMessage { reply_to: 0, body: Some(SBody::ScriptInfo(f)) };
        assert_eq!(
            describe(&push, &roster),
            ["! script of object 7: failed at line 1: attempt to call a nil value"]
        );
    }

    #[test]
    fn seated_avatars_say_where_they_sit() {
        let mut a = AvatarInfo {
            id: 3,
            name: "Ada".into(),
            transform: Some(AvatarTransform {
                animation: "sit".into(),
                seated_on: 7,
                ..Default::default()
            }),
            ..Default::default()
        };
        assert!(avatar_line(&a).ends_with(" sitting on object 7"), "{}", avatar_line(&a));
        assert!(transform_line(&a.transform).ends_with("\"sit\" sitting on object 7"));
        a.transform.as_mut().unwrap().seated_on = 0;
        assert!(!avatar_line(&a).contains("sitting"));
        assert!(!transform_line(&a.transform).contains("sitting"));
    }

    #[test]
    fn objects_speak_as_scripts_and_show_text_and_flags() {
        let e = ChatEntry {
            sender_name: "door".into(),
            sender_kind: ClientKind::Script as i32,
            channel: ChatChannel::Local as i32,
            text: "creak".into(),
            sender_object_id: 12,
            ..Default::default()
        };
        assert_eq!(chat_line(&e), "[local] door (object 12, script): creak");
        let o = ObjectInfo {
            origin: None,
            id: 12,
            owner_id: "u".into(),
            spec: Some(ObjectSpec {
                name: "door".into(),
                text: "Push\n\"me\"".into(),
                ..Default::default()
            }),
            scripted: true,
            touchable: true,
        };
        let line = object_line(&o);
        assert!(line.ends_with(" scripted touchable owner u text \"Push\\n\\\"me\\\"\""), "{line}");
        let mut seat = o.clone();
        seat.spec.as_mut().unwrap().seat = true;
        assert!(object_line(&seat).contains(" touchable seat owner u"), "{}", object_line(&seat));
        let mut pond = seat.clone();
        pond.spec.as_mut().unwrap().water = true;
        assert!(object_line(&pond).contains(" seat water owner u"), "{}", object_line(&pond));
        let plain = ObjectInfo { scripted: false, touchable: false, ..o };
        let mut plain = plain;
        plain.spec.as_mut().unwrap().text.clear();
        assert!(object_line(&plain).ends_with(" owner u"), "{}", object_line(&plain));
    }
    #[test]
    fn object_origin_format_keeps_creator_and_explicit_false_flags() {
        let object = ObjectInfo {
            owner_id: "holder".into(),
            origin: Some(tv_proto::v1::ObjectOrigin {
                creator_id: "maker".into(),
                copy: false,
                transfer: true,
                modify: false,
            }),
            ..Default::default()
        };
        assert!(
            object_line(&object)
                .contains("owner holder creator maker copy=false transfer=true modify=false")
        );
    }

    fn msg(reply_to: u32, body: SBody) -> ServerMessage {
        ServerMessage { reply_to, body: Some(body) }
    }

    fn at(x: f32, y: f32, z: f32) -> Option<AvatarTransform> {
        Some(AvatarTransform { position: Some(Vec3 { x, y, z }), ..Default::default() })
    }

    fn item(id: u64, name: &str, objects: usize) -> tv_proto::v1::InventoryItem {
        tv_proto::v1::InventoryItem {
            id,
            name: name.into(),
            objects: vec![ObjectSpec::default(); objects],
            ..Default::default()
        }
    }

    #[test]
    fn the_roster_follows_avatar_and_object_messages() {
        use tv_proto::v1::{
            AvatarCorrection, AvatarJoined, AvatarLeft, AvatarStates, AvatarUpdated, ObjectCreated,
            ObjectDeleted, ObjectInfo, ObjectUpdated, Snapshot, avatar_states::Entry,
        };
        let mut r = Roster { self_id: 1, ..Default::default() };
        let ada = AvatarInfo { id: 2, name: "Ada".into(), ..Default::default() };
        let me = AvatarInfo { id: 1, name: "Me".into(), ..Default::default() };
        let obj = |id: u64, name: &str| ObjectInfo {
            id,
            spec: Some(ObjectSpec { name: name.into(), ..Default::default() }),
            ..Default::default()
        };
        r.apply(&msg(
            0,
            SBody::Snapshot(Snapshot {
                avatars: vec![me.clone()],
                objects: vec![obj(5, "box")],
                ..Default::default()
            }),
        ));
        assert_eq!((r.avatars.len(), r.objects.len()), (1, 1));
        r.apply(&msg(0, SBody::AvatarJoined(AvatarJoined { avatar: Some(ada.clone()) })));
        assert_eq!(r.name(2), "Ada");
        let renamed = AvatarInfo { name: "Ada L".into(), ..ada.clone() };
        r.apply(&msg(0, SBody::AvatarUpdated(AvatarUpdated { avatar: Some(renamed) })));
        assert_eq!(r.name(2), "Ada L");
        r.apply(&msg(
            0,
            SBody::AvatarStates(AvatarStates {
                states: vec![
                    Entry { avatar_id: 2, transform: at(3.0, 0.0, 4.0) },
                    Entry { avatar_id: 99, transform: at(9.0, 9.0, 9.0) },
                ],
                ..Default::default()
            }),
        ));
        assert_eq!(r.avatars[&2].transform, at(3.0, 0.0, 4.0));
        assert!(!r.avatars.contains_key(&99), "a state for an unknown avatar adds nobody");
        r.apply(&msg(
            0,
            SBody::AvatarCorrection(AvatarCorrection {
                transform: at(1.0, 2.0, 3.0),
                reason: "blocked".into(),
            }),
        ));
        assert_eq!(r.avatars[&1].transform, at(1.0, 2.0, 3.0), "a correction moves this client");
        r.apply(&msg(
            0,
            SBody::ObjectCreated(ObjectCreated {
                object: Some(obj(6, "cone")),
                ..Default::default()
            }),
        ));
        r.apply(&msg(
            0,
            SBody::ObjectUpdated(ObjectUpdated {
                object: Some(obj(5, "big box")),
                ..Default::default()
            }),
        ));
        assert_eq!(
            (
                r.objects[&5].spec.as_ref().unwrap().name.as_str(),
                r.objects[&6].spec.as_ref().unwrap().name.as_str()
            ),
            ("big box", "cone")
        );
        r.apply(&msg(0, SBody::ObjectDeleted(ObjectDeleted { id: 6, ..Default::default() })));
        assert!(!r.objects.contains_key(&6));
        let left = msg(0, SBody::AvatarLeft(AvatarLeft { avatar_id: 2 }));
        r.apply(&left);
        assert_eq!(r.name(2), "Ada L", "kept until the left line is printed");
        r.forget_left(&left);
        assert_eq!(r.name(2), "avatar 2");
        assert_eq!(r.who().len(), 1);
        assert!(r.who()[0].contains("(you)"), "{:?}", r.who());
    }

    #[test]
    fn every_avatar_message_reads_as_one_line() {
        use tv_proto::v1::{
            AvatarCorrection, AvatarJoined, AvatarStates, AvatarUpdated, AvatarWorn,
            avatar_states::Entry,
        };
        let mut roster = Roster::default();
        roster.avatars.insert(2, AvatarInfo { id: 2, name: "Ada".into(), ..Default::default() });
        let d = |m: ServerMessage| describe(&m, &roster);
        assert_eq!(
            d(msg(0, SBody::AvatarJoined(AvatarJoined { avatar: None }))),
            ["+ joined: (no avatar info)"]
        );
        assert_eq!(
            d(msg(0, SBody::AvatarUpdated(AvatarUpdated { avatar: None }))),
            ["~ updated: (no avatar info)"]
        );
        let ada = AvatarInfo {
            id: 2,
            name: "Ada".into(),
            transform: at(1.0, 0.0, 0.0),
            ..Default::default()
        };
        let line = &d(msg(0, SBody::AvatarUpdated(AvatarUpdated { avatar: Some(ada) })))[0];
        assert!(
            line.starts_with("~ updated: Ada") && line.contains("(1.00, 0.00, 0.00)"),
            "{line}"
        );
        let states = AvatarStates {
            states: vec![
                Entry { avatar_id: 2, transform: at(1.0, 2.0, 3.0) },
                Entry { avatar_id: 8, transform: None },
            ],
            ..Default::default()
        };
        let line = &d(msg(0, SBody::AvatarStates(states)))[0];
        assert!(line.starts_with("states: Ada (1.00, 2.00, 3.00)"), "{line}");
        assert!(line.contains("; avatar 8 (0.00, 0.00, 0.00)"), "{line}");
        let line = &d(msg(
            0,
            SBody::AvatarCorrection(AvatarCorrection {
                transform: at(0.5, 0.0, 0.0),
                reason: "solid".into(),
            }),
        ))[0];
        assert!(
            line.starts_with("! correction: (0.50, 0.00, 0.00)") && line.ends_with("(solid)"),
            "{line}"
        );
        assert_eq!(
            d(msg(
                0,
                SBody::AvatarWorn(AvatarWorn { avatar_id: 2, items: vec![item(1, "hat", 1)] })
            )),
            ["~ worn by Ada (avatar 2): 1 items"]
        );
    }

    #[test]
    fn inventory_asset_and_observation_messages_read_plainly() {
        use tv_proto::v1::{
            AssetData, InventoryList, InventoryRemoved, InventoryScript, InventoryUpdated,
            Observation,
        };
        let roster = Roster::default();
        let d = |m: ServerMessage| describe(&m, &roster);
        assert_eq!(
            d(msg(
                3,
                SBody::InventoryList(InventoryList {
                    items: vec![item(4, "hat", 1), item(5, "house", 12)]
                })
            )),
            [
                "inventory: 2 items [reply to 3]",
                "  item 4 \"hat\" (1 objects)",
                "  item 5 \"house\" (12 objects)"
            ]
        );
        assert_eq!(
            d(msg(0, SBody::InventoryUpdated(InventoryUpdated { item: Some(item(4, "hat", 1)) }))),
            ["~ inventory: item 4 \"hat\" (1 objects)"]
        );
        assert_eq!(
            d(msg(0, SBody::InventoryUpdated(InventoryUpdated { item: None }))),
            ["~ inventory: (no item)"]
        );
        assert_eq!(
            d(msg(0, SBody::InventoryRemoved(InventoryRemoved { item_id: 4 }))),
            ["- inventory item 4 removed"]
        );
        assert_eq!(
            d(msg(6, SBody::AssetData(AssetData { name: "tile".into(), data: vec![0; 24] }))),
            ["asset tile: 24 bytes [reply to 6]"]
        );
        assert_eq!(
            d(msg(7, SBody::InventoryScript(InventoryScript { item_id: 4, ..Default::default() }))),
            ["inventory item 4: no script [reply to 7]"]
        );
        assert_eq!(
            d(msg(
                8,
                SBody::InventoryScript(InventoryScript {
                    item_id: 4,
                    source: "a = 1\nb = 2".into(),
                    member: 0
                })
            )),
            ["inventory item 4 script: [reply to 8]", "  a = 1", "  b = 2"]
        );
        let obs = Observation { summary: "quiet".into(), truncated: true, ..Default::default() };
        let lines = d(msg(9, SBody::Observation(obs)));
        assert!(
            lines[0].contains("(truncated): quiet") && lines[0].ends_with("[reply to 9]"),
            "{lines:?}"
        );
        assert_eq!(d(ServerMessage { reply_to: 0, body: None }), ["(empty message)"]);
    }

    #[test]
    fn join_object_and_error_messages_read_plainly() {
        use tv_proto::v1::{
            Ack, ChatMessage, Error, Kicked, ObjectCreated, ObjectDeleted, ObjectInfo,
            ObjectUpdated, Pong, Snapshot, Welcome,
        };
        let mut roster = Roster::default();
        roster.avatars.insert(2, AvatarInfo { id: 2, name: "Ada".into(), ..Default::default() });
        let d = |m: ServerMessage| describe(&m, &roster);
        let w = Welcome { avatar_id: 5, user_id: "u5".into(), role: 2, ..Default::default() };
        let line = &d(msg(0, SBody::Welcome(w)))[0];
        assert!(line.starts_with("welcome: avatar 5 user u5 role "), "{line}");
        let snap =
            Snapshot { avatars: vec![AvatarInfo::default()], last: true, ..Default::default() };
        assert_eq!(d(msg(0, SBody::Snapshot(snap))), ["snapshot: 1 avatars, 0 objects (last)"]);
        assert_eq!(
            d(msg(0, SBody::Snapshot(Snapshot::default()))),
            ["snapshot: 0 avatars, 0 objects"]
        );
        assert_eq!(d(msg(0, SBody::ChatMessage(ChatMessage { entry: None }))), ["(empty chat)"]);
        let obj = ObjectInfo {
            id: 7,
            spec: Some(ObjectSpec { name: "bell".into(), ..Default::default() }),
            ..Default::default()
        };
        let created = ObjectCreated { object: Some(obj.clone()), by_avatar_id: 2 };
        let line = &d(msg(0, SBody::ObjectCreated(created)))[0];
        assert!(
            line.starts_with("+ object 7")
                && line.contains("\"bell\"")
                && line.ends_with("(by Ada)"),
            "{line}"
        );
        let updated = ObjectUpdated { object: Some(obj), by_avatar_id: 9 };
        let line = &d(msg(0, SBody::ObjectUpdated(updated)))[0];
        assert!(line.starts_with("~ object 7") && line.ends_with("(by avatar 9)"), "{line}");
        assert_eq!(
            d(msg(0, SBody::ObjectDeleted(ObjectDeleted { id: 7, by_avatar_id: 2 }))),
            ["- object 7 deleted (by Ada)"]
        );
        let line = &d(msg(4, SBody::Error(Error { code: 999, message: "odd".into() })))[0];
        assert_eq!(line, "error code 999: odd [reply to 4]");
        assert_eq!(d(msg(0, SBody::Kicked(Kicked { reason: "spam".into() }))), ["kicked: spam"]);
        assert_eq!(d(msg(3, SBody::Ack(Ack::default()))), ["ok [reply to 3]"]);
        let line = &d(msg(
            0,
            SBody::Pong(Pong { client_time_ms: crate::client::now_ms(), ..Default::default() }),
        ))[0];
        assert!(line.starts_with("pong: round trip ") && line.ends_with(" ms"), "{line}");
    }
}
