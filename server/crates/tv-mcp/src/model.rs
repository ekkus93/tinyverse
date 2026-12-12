//! The bridge's local picture of the world, kept up to date from the snapshot
//! and live events, plus the rolling log of chat and notable events that the
//! assistant reads between turns.

use std::collections::{HashMap, VecDeque};

use tv_proto::v1::{
    AvatarInfo, AvatarTransform, ChatEntry, ClientKind, Limits, ObjectInfo, Role, ServerMessage,
    Vec3, Welcome, WorldInfo, server_message::Body,
};

use crate::format::{self, num, vec3};

/// Chat lines kept in the rolling buffer.
pub const CHAT_CAPACITY: usize = 300;
/// Notable events kept in the rolling buffer.
pub const EVENT_CAPACITY: usize = 200;
/// Objects kept in the local model. The default world limit is 10,000.
pub const OBJECT_CAPACITY: usize = 20_000;

/// Everything known about the current session with the world.
#[derive(Debug)]
pub struct Session {
    pub user_id: String,
    pub avatar_id: u64,
    pub role: i32,
    pub world: WorldInfo,
    pub limits: Limits,
    pub server_version: String,
    pub tick_rate_hz: u32,
    /// The own avatar, transform included.
    pub me: AvatarInfo,
    /// Counts updates of the own transform, so waiters can tell that the
    /// server has moved the avatar since they started.
    pub me_updates: u64,
    /// Other avatars present.
    pub avatars: HashMap<u64, AvatarInfo>,
    pub objects: HashMap<u64, ObjectInfo>,
    /// Objects dropped because the model was full.
    pub objects_dropped: bool,
    pub snapshot_done: bool,
    /// The ChatHistory that follows the snapshot on join has arrived.
    pub history_done: bool,
}

impl Session {
    pub fn from_welcome(w: Welcome) -> Self {
        let mut me = w.avatar.unwrap_or_default();
        if me.id == 0 {
            me.id = w.avatar_id;
        }
        if me.user_id.is_empty() {
            me.user_id = w.user_id.clone();
        }
        me.role = w.role;
        Session {
            user_id: w.user_id,
            avatar_id: w.avatar_id,
            role: w.role,
            world: w.world.unwrap_or_default(),
            limits: w.limits.unwrap_or_default(),
            server_version: w.server_version,
            tick_rate_hz: w.tick_rate_hz,
            me,
            me_updates: 0,
            avatars: HashMap::new(),
            objects: HashMap::new(),
            objects_dropped: false,
            snapshot_done: false,
            history_done: false,
        }
    }

    /// The join sequence (snapshot, then chat history) is complete.
    pub fn is_ready(&self) -> bool {
        self.snapshot_done && self.history_done
    }

    pub fn my_transform(&self) -> AvatarTransform {
        self.me.transform.clone().unwrap_or_default()
    }

    pub fn my_position(&self) -> Vec3 {
        self.my_transform().position.unwrap_or_default()
    }

    /// Display name of a user id, if any avatar present belongs to it.
    pub fn name_of_user(&self, user_id: &str) -> Option<String> {
        if user_id == self.user_id {
            return Some("you".into());
        }
        self.avatars.values().find(|a| a.user_id == user_id).map(|a| a.name.clone())
    }

    fn name_of_avatar(&self, id: u64) -> String {
        if id == self.avatar_id {
            return "you".into();
        }
        match self.avatars.get(&id) {
            Some(a) => a.name.clone(),
            None if id == 0 => "the server".into(),
            None => format!("avatar {id}"),
        }
    }

    fn insert_object(&mut self, obj: ObjectInfo) {
        if self.objects.len() >= OBJECT_CAPACITY && !self.objects.contains_key(&obj.id) {
            self.objects_dropped = true;
            return;
        }
        self.objects.insert(obj.id, obj);
    }

    /// Applies one server message to the model and returns notable events
    /// (text) and chat lines for the log.
    pub fn apply(&mut self, msg: &ServerMessage) -> Vec<Note> {
        let mut notes = Vec::new();
        let Some(body) = &msg.body else { return notes };
        match body {
            Body::Snapshot(s) => {
                for a in &s.avatars {
                    if a.id != self.avatar_id {
                        self.avatars.insert(a.id, a.clone());
                    }
                }
                for o in &s.objects {
                    self.insert_object(o.clone());
                }
                if s.last {
                    self.snapshot_done = true;
                }
            }
            Body::AvatarJoined(j) => {
                if let Some(a) = &j.avatar
                    && a.id != self.avatar_id
                {
                    notes.push(Note::Event(format!(
                        "{} joined ({}, {})",
                        a.name,
                        format::kind_name(a.kind),
                        format::role_name(a.role)
                    )));
                    self.avatars.insert(a.id, a.clone());
                }
            }
            Body::AvatarLeft(l) => {
                if let Some(a) = self.avatars.remove(&l.avatar_id) {
                    notes.push(Note::Event(format!("{} left", a.name)));
                }
            }
            Body::AvatarStates(states) => {
                for e in &states.states {
                    if e.avatar_id == self.avatar_id {
                        self.me.transform = e.transform.clone();
                        self.me_updates += 1;
                    } else if let Some(a) = self.avatars.get_mut(&e.avatar_id) {
                        a.transform = e.transform.clone();
                    }
                }
            }
            Body::AvatarCorrection(c) => {
                self.me.transform = c.transform.clone();
                self.me_updates += 1;
                notes.push(Note::Event(format!(
                    "the server moved you to {}{}",
                    vec3(c.transform.as_ref().and_then(|t| t.position.as_ref())),
                    if c.reason.is_empty() { String::new() } else { format!(": {}", c.reason) }
                )));
            }
            Body::AvatarUpdated(u) => {
                if let Some(a) = &u.avatar {
                    if a.id == self.avatar_id {
                        let transform = self.me.transform.clone();
                        self.me = a.clone();
                        if self.me.transform.is_none() {
                            self.me.transform = transform;
                        }
                        if a.role != self.role {
                            notes.push(Note::Event(format!(
                                "your role is now {}",
                                format::role_name(a.role)
                            )));
                            self.role = a.role;
                        }
                    } else {
                        let transform =
                            self.avatars.get(&a.id).and_then(|old| old.transform.clone());
                        let mut a = a.clone();
                        if a.transform.is_none() {
                            a.transform = transform;
                        }
                        self.avatars.insert(a.id, a);
                    }
                }
            }
            Body::ChatMessage(m) => {
                if let Some(e) = &m.entry {
                    notes.push(Note::Chat(e.clone(), true));
                }
            }
            Body::ChatHistory(h) => {
                self.history_done = true;
                for e in &h.entries {
                    notes.push(Note::Chat(e.clone(), false));
                }
            }
            Body::ObjectCreated(c) => {
                if let Some(o) = &c.object {
                    if c.by_avatar_id != self.avatar_id {
                        notes.push(Note::Event(format!(
                            "{} created object {} ({}{}) at {}",
                            self.name_of_avatar(c.by_avatar_id),
                            o.id,
                            format::shape_name(o.spec.as_ref().map_or(0, |s| s.shape)),
                            o.spec
                                .as_ref()
                                .filter(|s| !s.name.is_empty())
                                .map_or(String::new(), |s| format!(" {:?}", s.name)),
                            vec3(o.spec.as_ref().and_then(|s| s.position.as_ref()))
                        )));
                    }
                    self.insert_object(o.clone());
                }
            }
            Body::ObjectUpdated(u) => {
                if let Some(o) = &u.object {
                    if u.by_avatar_id == 0 {
                        // The object's script, or the server setting its flags.
                        let text = script_change(self.objects.get(&o.id), o);
                        notes.push(Note::ObjectEvent(o.id, 0, text));
                    } else if u.by_avatar_id != self.avatar_id {
                        notes.push(Note::ObjectEvent(
                            o.id,
                            u.by_avatar_id,
                            format!(
                                "{} changed object {}{}",
                                self.name_of_avatar(u.by_avatar_id),
                                o.id,
                                o.spec
                                    .as_ref()
                                    .filter(|s| !s.name.is_empty())
                                    .map_or(String::new(), |s| format!(" {:?}", s.name)),
                            ),
                        ));
                    }
                    self.insert_object(o.clone());
                }
            }
            Body::ObjectDeleted(d) => {
                let old = self.objects.remove(&d.id);
                if d.by_avatar_id != self.avatar_id {
                    let label = old
                        .and_then(|o| o.spec)
                        .filter(|s| !s.name.is_empty())
                        .map_or(String::new(), |s| format!(" {:?}", s.name));
                    notes.push(Note::Event(format!(
                        "{} deleted object {}{label}",
                        self.name_of_avatar(d.by_avatar_id),
                        d.id
                    )));
                }
            }
            Body::Kicked(k) => {
                notes.push(Note::Event(format!("you were kicked: {}", k.reason)));
            }
            // Pushed to the owner of an object whose running script failed.
            Body::ScriptInfo(i) if msg.reply_to == 0 => {
                let at = if i.error_line > 0 {
                    format!(" at line {}", i.error_line)
                } else {
                    String::new()
                };
                notes.push(Note::Event(format!(
                    "the script of object {}{} failed{at} and stopped: {} (get_script shows it; \
                     fix it with set_script)",
                    i.object_id,
                    object_label(self.objects.get(&i.object_id)),
                    i.error
                )));
            }
            Body::Error(e) if msg.reply_to == 0 => {
                notes.push(Note::Event(format!(
                    "the server reported {}: {}",
                    format::error_code_name(e.code),
                    e.message
                )));
            }
            _ => {}
        }
        notes
    }

    /// Who sits on the seat `seat`: "you", another avatar's name, or `None`.
    pub fn occupant(&self, seat: u64) -> Option<String> {
        let on = |t: &Option<AvatarTransform>| t.as_ref().is_some_and(|t| t.seated_on == seat);
        if on(&self.me.transform) {
            return Some("you".into());
        }
        self.avatars.values().find(|a| on(&a.transform)).map(|a| a.name.clone())
    }

    /// `object 7 "chair"`, or `object 7` for an unnamed or unknown object.
    pub fn seat_label(&self, seat: u64) -> String {
        format!("object {seat}{}", object_label(self.objects.get(&seat)))
    }

    /// Distance from the own avatar to a point.
    pub fn distance_to(&self, p: &Vec3) -> f32 {
        format::distance(&self.my_position(), p)
    }

    pub fn is_agent(kind: i32) -> bool {
        kind == ClientKind::Agent as i32
    }

    pub fn can_build(&self) -> bool {
        self.role >= Role::Builder as i32
    }

    pub fn describe_self(&self) -> String {
        let t = self.my_transform();
        format!(
            "You are {} (avatar {}, role {}) at {}, facing {}°{}.",
            self.me.name,
            self.avatar_id,
            format::role_name(self.role),
            vec3(t.position.as_ref()),
            num(t.yaw),
            if t.seated_on != 0 {
                format!(", sitting on {}", self.seat_label(t.seated_on))
            } else if t.velocity.map(|v| v.x.abs() + v.y.abs() + v.z.abs() > 0.01).unwrap_or(false)
            {
                format!(", moving ({})", format::mode_name(t.move_mode))
            } else {
                String::new()
            }
        )
    }
}

/// ` "door"` for a named object, else nothing.
fn object_label(o: Option<&ObjectInfo>) -> String {
    o.and_then(|o| o.spec.as_ref())
        .filter(|s| !s.name.is_empty())
        .map_or(String::new(), |s| format!(" {:?}", s.name))
}

/// What an update made by no avatar (`by_avatar_id` 0) did: the object's
/// script changed it, or setting a script changed whether it is scripted
/// and touchable.
fn script_change(old: Option<&ObjectInfo>, new: &ObjectInfo) -> String {
    let label = format!("object {}{}", new.id, object_label(Some(new)));
    let flags_only = old.is_some_and(|o| o.spec == new.spec);
    if flags_only {
        return if new.touchable {
            format!("{label} now has a running script that reacts to touch")
        } else if new.scripted {
            format!("{label} now has a script that does not react to touch (or that failed)")
        } else {
            format!("{label} no longer has a script")
        };
    }
    let mut text = format!("the script of {label} changed it");
    let old_text = old.and_then(|o| o.spec.as_ref()).map(|s| s.text.as_str());
    let new_text = new.spec.as_ref().map(|s| s.text.as_str()).unwrap_or_default();
    if old_text != Some(new_text) {
        if new_text.is_empty() {
            text.push_str("; it has no floating text now");
        } else {
            text.push_str(&format!("; its floating text is now {new_text:?}"));
        }
    }
    text
}

/// Something worth remembering produced by applying a server message.
#[derive(Debug)]
pub enum Note {
    /// A chat line; the flag is true for live chat, false for history.
    Chat(ChatEntry, bool),
    Event(String),
    /// An update of an object by someone else: object id, actor avatar id,
    /// text. A run of these from one actor collapses into one log line.
    ObjectEvent(u64, u64, String),
}

#[derive(Clone, Debug)]
pub struct ChatLine {
    pub n: u64,
    pub entry: ChatEntry,
    /// Said by this bridge's own user.
    pub own: bool,
}

#[derive(Clone, Debug)]
pub struct EventLine {
    pub n: u64,
    pub ts_ms: i64,
    pub text: String,
    /// For coalescing a stream of updates to one object by one avatar.
    pub object: Option<(u64, u64)>,
}

/// One rendered line of the log, chat or event.
pub enum LogLine<'a> {
    Chat(&'a ChatLine),
    Event(&'a EventLine),
}

impl LogLine<'_> {
    pub fn n(&self) -> u64 {
        match self {
            LogLine::Chat(c) => c.n,
            LogLine::Event(e) => e.n,
        }
    }

    pub fn render(&self) -> String {
        match self {
            LogLine::Chat(c) => {
                let e = &c.entry;
                let who = if e.sender_object_id != 0 {
                    format!("{} (object {}, script)", e.sender_name, e.sender_object_id)
                } else if c.own {
                    format!("{} (you)", e.sender_name)
                } else if Session::is_agent(e.sender_kind) {
                    format!("{} (agent)", e.sender_name)
                } else {
                    e.sender_name.clone()
                };
                format!(
                    "[{}] [{}] {who}: {}",
                    format::clock(e.timestamp_ms),
                    format::channel_name(e.channel),
                    e.text
                )
            }
            LogLine::Event(e) => format!("[{}] * {}", format::clock(e.ts_ms), e.text),
        }
    }
}

/// The rolling buffer of chat and events, with the read cursor used by
/// `recent_chat` and `wait_for_chat`.
#[derive(Debug, Default)]
pub struct Log {
    next: u64,
    pub chat: VecDeque<ChatLine>,
    pub events: VecDeque<EventLine>,
    /// Everything with `n <= cursor` has been returned to the assistant.
    pub cursor: u64,
    /// Counts live chat lines from others, to wake `wait_for_chat`.
    pub heard: u64,
}

impl Log {
    fn bump(&mut self) -> u64 {
        self.next += 1;
        self.next
    }

    pub fn push_chat(&mut self, entry: ChatEntry, live: bool, own_user: &str) {
        // An object speaks with its owner's user id: that is not our own line.
        let own =
            !own_user.is_empty() && entry.sender_user_id == own_user && entry.sender_object_id == 0;
        if !live {
            // History is resent on every join; skip lines already held.
            let dup = self.chat.iter().any(|c| {
                c.entry.timestamp_ms == entry.timestamp_ms
                    && c.entry.sender_user_id == entry.sender_user_id
                    && c.entry.text == entry.text
            });
            if dup {
                return;
            }
        }
        let n = self.bump();
        if live && !own {
            self.heard += 1;
        }
        self.chat.push_back(ChatLine { n, entry, own });
        if self.chat.len() > CHAT_CAPACITY {
            self.chat.pop_front();
        }
    }

    pub fn push_event(&mut self, text: String, object: Option<(u64, u64)>) {
        let ts_ms = format::now_ms();
        // Someone dragging an object sends ~10 updates a second; keep one line.
        if let (Some(key), Some(last)) = (object, self.events.back_mut())
            && last.object == Some(key)
            && last.n > self.cursor
            && ts_ms - last.ts_ms < 5_000
        {
            last.ts_ms = ts_ms;
            last.text = text;
            return;
        }
        let n = self.bump();
        self.events.push_back(EventLine { n, ts_ms, text, object });
        if self.events.len() > EVENT_CAPACITY {
            self.events.pop_front();
        }
    }

    pub fn record(&mut self, notes: Vec<Note>, own_user: &str) {
        for note in notes {
            match note {
                Note::Chat(e, live) => self.push_chat(e, live, own_user),
                Note::Event(t) => self.push_event(t, None),
                Note::ObjectEvent(id, by, t) => self.push_event(t, Some((id, by))),
            }
        }
    }

    /// Lines with `n > after`, oldest first, chat and (optionally) events merged.
    pub fn lines_after(&self, after: u64, events: bool) -> Vec<LogLine<'_>> {
        let mut out: Vec<LogLine<'_>> =
            self.chat.iter().filter(|c| c.n > after).map(LogLine::Chat).collect();
        if events {
            out.extend(self.events.iter().filter(|e| e.n > after).map(LogLine::Event));
        }
        out.sort_by_key(|l| l.n());
        out
    }

    /// Whether there is unread chat from someone else.
    pub fn unread_from_others(&self) -> bool {
        self.chat.iter().any(|c| c.n > self.cursor && !c.own)
    }

    pub fn latest(&self) -> u64 {
        self.next
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tv_proto::v1::{
        AvatarCorrection, AvatarJoined, AvatarLeft, AvatarStates, AvatarUpdated, Error, Kicked,
        ObjectDeleted, ObjectSpec, ScriptInfo, avatar_states::Entry,
    };

    fn session() -> Session {
        Session::from_welcome(Welcome {
            avatar_id: 1,
            user_id: "me".into(),
            role: Role::Builder as i32,
            ..Default::default()
        })
    }

    fn msg(body: Body) -> ServerMessage {
        ServerMessage { reply_to: 0, body: Some(body) }
    }

    fn at(x: f32, z: f32) -> Option<AvatarTransform> {
        Some(AvatarTransform { position: Some(Vec3 { x, y: 0.0, z }), ..Default::default() })
    }

    fn events(notes: Vec<Note>) -> Vec<String> {
        notes
            .into_iter()
            .filter_map(|n| match n {
                Note::Event(e) => Some(e),
                _ => None,
            })
            .collect()
    }

    fn ada() -> AvatarInfo {
        AvatarInfo {
            id: 2,
            user_id: "u-ada".into(),
            name: "Ada".into(),
            kind: ClientKind::Human as i32,
            role: Role::Visitor as i32,
            transform: at(5.0, 0.0),
            ..Default::default()
        }
    }

    #[test]
    fn avatars_join_move_change_and_leave() {
        let mut s = session();
        let joined = s.apply(&msg(Body::AvatarJoined(AvatarJoined { avatar: Some(ada()) })));
        assert_eq!(events(joined), ["Ada joined (human, visitor)"]);
        assert_eq!(s.name_of_user("u-ada").as_deref(), Some("Ada"));
        assert_eq!(s.name_of_user("me").as_deref(), Some("you"));

        // The own avatar joining is not news and is not listed among the others.
        let me = AvatarInfo { id: 1, name: "Me".into(), ..Default::default() };
        assert!(s.apply(&msg(Body::AvatarJoined(AvatarJoined { avatar: Some(me) }))).is_empty());
        assert!(!s.avatars.contains_key(&1));

        let states = AvatarStates {
            states: vec![
                Entry { avatar_id: 1, transform: at(1.0, 1.0) },
                Entry { avatar_id: 2, transform: at(6.0, 2.0) },
                Entry { avatar_id: 9, transform: at(9.0, 9.0) },
            ],
            ..Default::default()
        };
        assert!(s.apply(&msg(Body::AvatarStates(states))).is_empty());
        assert_eq!((s.my_position().x, s.me_updates), (1.0, 1));
        assert_eq!(s.avatars[&2].transform, at(6.0, 2.0));
        assert!(!s.avatars.contains_key(&9), "a state for an unknown avatar adds nobody");

        // An update without a transform keeps the last known position.
        let renamed = AvatarInfo { name: "Ada L".into(), transform: None, ..ada() };
        assert!(
            s.apply(&msg(Body::AvatarUpdated(AvatarUpdated { avatar: Some(renamed) }))).is_empty()
        );
        assert_eq!(
            (s.avatars[&2].name.as_str(), s.avatars[&2].transform.clone()),
            ("Ada L", at(6.0, 2.0))
        );

        let left =
            s.apply(&msg(Body::AvatarLeft(AvatarLeft { avatar_id: 2, ..Default::default() })));
        assert_eq!(events(left), ["Ada L left"]);
        assert!(s.avatars.is_empty());
        assert!(
            s.apply(&msg(Body::AvatarLeft(AvatarLeft { avatar_id: 2, ..Default::default() })))
                .is_empty(),
            "twice is nothing"
        );
    }

    #[test]
    fn corrections_and_own_updates_move_and_tell_the_agent() {
        let mut s = session();
        let c = AvatarCorrection { transform: at(3.0, 4.0), reason: "solid object".into() };
        let notes = events(s.apply(&msg(Body::AvatarCorrection(c))));
        assert_eq!((s.my_position().x, s.my_position().z, s.me_updates), (3.0, 4.0, 1));
        assert_eq!(notes.len(), 1);
        assert!(
            notes[0].starts_with("the server moved you to ")
                && notes[0].ends_with(": solid object"),
            "{notes:?}"
        );
        let quiet = AvatarCorrection { transform: at(0.0, 0.0), reason: String::new() };
        let notes = events(s.apply(&msg(Body::AvatarCorrection(quiet))));
        assert!(!notes[0].contains(':'), "no reason, no colon: {notes:?}");

        // The own avatar promoted: the role changes and is announced; the position stays.
        s.apply(&msg(Body::AvatarCorrection(AvatarCorrection {
            transform: at(7.0, 0.0),
            reason: String::new(),
        })));
        let promoted = AvatarInfo {
            id: 1,
            name: "Me".into(),
            role: Role::Owner as i32,
            transform: None,
            ..Default::default()
        };
        let notes =
            events(s.apply(&msg(Body::AvatarUpdated(AvatarUpdated {
                avatar: Some(promoted.clone()),
            }))));
        assert_eq!(notes, ["your role is now owner"]);
        assert_eq!(
            (s.role, s.me.name.as_str(), s.my_position().x),
            (Role::Owner as i32, "Me", 7.0)
        );
        assert!(
            s.apply(&msg(Body::AvatarUpdated(AvatarUpdated { avatar: Some(promoted) }))).is_empty(),
            "same role, no news"
        );
    }

    #[test]
    fn deletions_kicks_script_failures_and_server_errors_are_logged() {
        let mut s = session();
        s.apply(&msg(Body::AvatarJoined(AvatarJoined { avatar: Some(ada()) })));
        let chair = ObjectInfo {
            id: 7,
            spec: Some(ObjectSpec { name: "chair".into(), ..Default::default() }),
            ..Default::default()
        };
        s.objects.insert(7, chair.clone());
        s.objects.insert(8, ObjectInfo { id: 8, ..Default::default() });
        let del = |id, by| msg(Body::ObjectDeleted(ObjectDeleted { id, by_avatar_id: by }));
        assert_eq!(events(s.apply(&del(7, 2))), ["Ada deleted object 7 \"chair\""]);
        assert_eq!(events(s.apply(&del(8, 0))), ["the server deleted object 8"]);
        s.objects.insert(9, ObjectInfo { id: 9, ..Default::default() });
        assert!(events(s.apply(&del(9, 1))).is_empty(), "own deletions are not news");
        assert!(s.objects.is_empty());

        assert_eq!(
            events(s.apply(&msg(Body::Kicked(Kicked { reason: "spam".into() })))),
            ["you were kicked: spam"]
        );
        s.objects.insert(7, chair);
        let failed = |line| {
            msg(Body::ScriptInfo(ScriptInfo {
                object_id: 7,
                error: "boom".into(),
                error_line: line,
                ..Default::default()
            }))
        };
        let notes = events(s.apply(&failed(3)));
        assert!(
            notes[0]
                .starts_with("the script of object 7 \"chair\" failed at line 3 and stopped: boom"),
            "{notes:?}"
        );
        let notes = events(s.apply(&failed(0)));
        assert!(notes[0].contains("failed and stopped: boom"), "{notes:?}");
        let mut reply = failed(3);
        reply.reply_to = 5;
        assert!(s.apply(&reply).is_empty(), "a reply is the tool's to report");

        let err =
            msg(Body::Error(Error { code: 0, message: "slow down".into(), ..Default::default() }));
        let notes = events(s.apply(&err));
        assert!(
            notes[0].starts_with("the server reported ") && notes[0].ends_with(": slow down"),
            "{notes:?}"
        );
    }
}
