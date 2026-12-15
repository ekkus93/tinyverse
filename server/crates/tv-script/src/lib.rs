//! Tinyverse object scripts.
//!
//! An object can carry one script, written in Lua 5.4. This crate runs those
//! scripts: one sandboxed Lua state per object, with the events and functions
//! of `docs/SPEC.md` section 14 and the limits of section 14.5.
//!
//! Like `tv-world`, the engine is pure and synchronous: no sockets, no disk,
//! no clock, no threads. The server's world task owns one [`Engine`] next to
//! its `World`. It tells the engine what happened ([`Engine::touch`],
//! [`Engine::heard`], [`Engine::sat`], [`Engine::stood`], [`Engine::wear`],
//! [`Engine::take_off`]), calls [`Engine::tick`] once per world tick, and
//! carries out the [`Action`]s the tick returns: object changes and chat go
//! through `World::script_update` and `World::script_say`, stored values to
//! the database. Time is always passed in (`now_ms`, milliseconds since the
//! Unix epoch), so tests are deterministic.
//!
//! Scripts only ever *read* the world directly; everything they change comes
//! back as an [`Action`]. Within one event a script sees its own pending
//! changes: after `self:set{ position = p }`, `self.position` is `p`.
//!
//! A worn item's script (SPEC 19.6) is an ordinary script whose object is
//! the item: the engine sees it through `World::script_subject`, which
//! places it at its wearer, so it hears chat, watches and speaks from there.
//!
//! The public API of this crate is a frozen contract with `tv-server`.

mod convert;
mod errors;
mod natives;
mod pattern;
mod sandbox;
mod script;
mod shared;
mod source;
#[cfg(test)]
mod tests;

use std::collections::BTreeMap;
use std::sync::Arc;

use tv_world::{Avatar, ChatChannel, ChatEntry, EntityId, ObjectPatch, World};

use crate::script::{Event, Script};
use crate::shared::{Mail, Target, Who};

/// The limits every script runs under. See `docs/SPEC.md` section 14.5.
#[derive(Clone, Debug, PartialEq)]
pub struct ScriptLimits {
    /// Largest source, in bytes of UTF-8. Longer sources fail to load.
    pub max_source_bytes: usize,
    /// Lua instructions one event may run before it is aborted.
    pub instructions_per_event: u32,
    /// Memory one script's Lua state may hold, in bytes.
    pub memory_bytes: usize,
    /// Events that may wait for one script; further ones are dropped.
    pub max_queued_events: usize,
    /// Events one script handles in one [`Engine::tick`]; the rest wait.
    pub events_per_tick: usize,
    /// Lua instructions all scripts together may spend in one
    /// [`Engine::tick`]. Once spent, no further event starts that tick; the
    /// rest wait in their scripts' queues (and are dropped only when a queue
    /// is full, see `max_queued_events`). An event that has started always
    /// finishes, so a tick may overshoot by up to `instructions_per_event`.
    pub instructions_per_tick: u64,
    /// Object changes (`self:set`, `self:set_text`) one script may make per
    /// second. Further calls do nothing and return `false` to the script.
    pub changes_per_second: u32,
    /// Chat lines (`say`) one script may speak per second. Further calls do
    /// nothing and return `false`.
    pub chats_per_second: u32,
    /// Timers one script may have pending.
    pub max_timers: usize,
    /// The shortest timer delay and interval, in seconds.
    pub min_timer_seconds: f64,
    /// Bytes one script may keep with `store.set`: the sum of the lengths of
    /// its keys and values (8 for a number, 1 for a boolean).
    pub max_stored_bytes: usize,
    /// Aborted events in a row (instruction budget, memory) after which the
    /// script fails. A runtime error fails it at once.
    pub strikes: u32,
}

impl Default for ScriptLimits {
    fn default() -> Self {
        ScriptLimits {
            max_source_bytes: 16 * 1024,
            instructions_per_event: 100_000,
            memory_bytes: 1024 * 1024,
            max_queued_events: 32,
            events_per_tick: 4,
            instructions_per_tick: 10_000_000,
            changes_per_second: 10,
            chats_per_second: 2,
            max_timers: 16,
            min_timer_seconds: 0.1,
            max_stored_bytes: 4096,
            strikes: 3,
        }
    }
}

/// A value a script keeps with `store.set`. Lua integers and floats are both
/// stored as `Number`.
#[derive(Clone, Debug, PartialEq)]
pub enum Value {
    Bool(bool),
    Number(f64),
    Text(String),
}

/// Whether a script is running.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum ScriptState {
    Running,
    /// It did not compile, raised an error, or kept exceeding its limits. It
    /// receives no more events until it is loaded again.
    Failed,
}

/// Why a script failed, or what went wrong last.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ScriptError {
    /// A message fit to show to the script's author, without the chunk name
    /// or a Rust or Lua stack trace.
    pub message: String,
    /// The line of the source it points at, counted from 1, if known.
    pub line: Option<u32>,
}

/// The events a script handles: the `on_*` functions it defines.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Handlers {
    pub start: bool,
    pub touch: bool,
    pub chat: bool,
    pub timer: bool,
    pub message: bool,
    pub enter: bool,
    pub leave: bool,
    pub sit: bool,
    pub stand: bool,
    /// `on_wear`, for the script of a worn item (SPEC 19.6).
    pub wear: bool,
    /// `on_take_off`, likewise.
    pub take_off: bool,
}

/// What the script of one object is doing.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ScriptStatus {
    pub state: ScriptState,
    /// Set when `state` is `Failed`. On a running script it may hold the
    /// last request the world refused (see [`Engine::refused`]).
    pub error: Option<ScriptError>,
    /// All false when `state` is `Failed`.
    pub handlers: Handlers,
}

/// Something a script asked for, to be carried out by the caller.
#[derive(Clone, Debug, PartialEq)]
pub enum Action {
    /// Change the script's own object: apply with `World::script_update`. If
    /// the world refuses, report it with [`Engine::refused`].
    Update { object: EntityId, patch: ObjectPatch },
    /// Speak in local chat as the object: apply with `World::script_say`.
    Say { object: EntityId, text: String },
    /// The values the script keeps changed. `data` is all of them, sorted by
    /// key; store it in place of what was stored before.
    DataChanged { object: EntityId, data: Vec<(String, Value)> },
    /// The script failed, or the set of events it handles changed. Pass
    /// `scripted = true` and `touchable = status.handlers.touch` to
    /// `World::set_script_flags`, and tell the object's owner on failure.
    StatusChanged { object: EntityId, status: ScriptStatus },
}

/// All scripts of one world.
pub struct Engine {
    limits: ScriptLimits,
    started_ms: i64,
    scripts: BTreeMap<EntityId, Script>,
    /// Messages sent since the last tick, delivered by the next one.
    mail: Vec<Mail>,
    /// The script to serve first next tick: the first that found the tick's
    /// instruction budget spent with events waiting.
    start_at: Option<EntityId>,
}

impl Engine {
    /// An engine with no scripts. `now_ms` is the moment the world started:
    /// `world.time()` in a script counts seconds from it.
    pub fn new(limits: ScriptLimits, now_ms: i64) -> Self {
        Engine {
            limits,
            started_ms: now_ms,
            scripts: BTreeMap::new(),
            mail: Vec::new(),
            start_at: None,
        }
    }

    /// The limits scripts run under.
    pub fn limits(&self) -> &ScriptLimits {
        &self.limits
    }

    /// Gives `object` the script `source`, replacing any script it had
    /// (whose timers and waiting events are dropped), and returns what became
    /// of it. `data` is what the script stored earlier; it is kept when a
    /// script is replaced only if the caller passes it in again.
    ///
    /// The source is compiled and its top level runs at once, under the same
    /// limits as an event. Requests it makes there are returned by the next
    /// [`Engine::tick`], and so is everything `on_start` does: `on_start` is
    /// queued as the script's first event.
    ///
    /// A source that is too long, does not compile, or fails at its top level
    /// is kept as a failed script (`state` `Failed`, `error` set), so
    /// [`Engine::status`] can still report why. `object` must exist in
    /// `world`; if it does not, the script fails with that as its error.
    pub fn load(
        &mut self,
        object: EntityId,
        source: &str,
        data: Vec<(String, Value)>,
        world: &World,
        now_ms: i64,
    ) -> ScriptStatus {
        self.scripts.remove(&object);
        let mut script =
            Script::load(object, source, data, world, now_ms, &self.limits, self.started_ms);
        self.mail.extend(script.take_mail());
        let status = script.status.clone();
        self.scripts.insert(object, script);
        status
    }

    /// Removes the script of `object`, if it has one: when the script is
    /// removed and when the object is deleted. True if there was one.
    pub fn remove(&mut self, object: EntityId) -> bool {
        self.scripts.remove(&object).is_some()
    }

    /// What the script of `object` is doing, or `None` if it has none.
    pub fn status(&self, object: EntityId) -> Option<ScriptStatus> {
        self.scripts.get(&object).map(|script| script.status.clone())
    }

    /// The objects that have a script (running or failed), in ascending order.
    pub fn scripted(&self) -> Vec<EntityId> {
        self.scripts.keys().copied().collect()
    }

    /// An avatar touched `object`: queues `on_touch(who)`. Does nothing if
    /// the object has no running script that handles touch.
    pub fn touch(&mut self, object: EntityId, who: &Avatar) {
        let max = self.limits.max_queued_events;
        if let Some(script) = self.scripts.get_mut(&object) {
            script.queue(Event::Touch(Who::of(who)), max);
        }
    }

    /// An avatar sat down on `object`, a seat: queues `on_sit(who)`. Does
    /// nothing if the object has no running script that handles it.
    pub fn sat(&mut self, object: EntityId, who: &Avatar) {
        let max = self.limits.max_queued_events;
        if let Some(script) = self.scripts.get_mut(&object) {
            script.queue(Event::Sit(Who::of(who)), max);
        }
    }

    /// An avatar got up from `object`, a seat (or a former seat): queues
    /// `on_stand(who)`. Does nothing if the object has no running script
    /// that handles it.
    pub fn stood(&mut self, object: EntityId, who: &Avatar) {
        let max = self.limits.max_queued_events;
        if let Some(script) = self.scripts.get_mut(&object) {
            script.queue(Event::Stand(Who::of(who)), max);
        }
    }

    /// The item `item` was put on by `who` and its script was just loaded
    /// (SPEC 19.6): queues `on_wear(who)`, after `on_start`. Does nothing if
    /// the script does not run or handle it.
    pub fn wear(&mut self, item: EntityId, who: &Avatar) {
        let max = self.limits.max_queued_events;
        if let Some(script) = self.scripts.get_mut(&item) {
            script.queue(Event::Wear(Who::of(who)), max);
        }
    }

    /// The worn item `item` was taken off (or its wearer `who` left): runs
    /// `on_take_off(who)` at once, if the script runs and handles it, drops
    /// its other waiting events, removes the script and returns what it
    /// asked for, as [`Engine::tick`] would. The script sees its item as it
    /// last saw it. Nothing (and no script removed) if `item` has none.
    ///
    /// The returned actions are carried out like those of a tick; the world
    /// refuses an `Update` of an item that is no longer worn, and a `Say`
    /// is heard only while the wearer is present.
    pub fn take_off(
        &mut self,
        item: EntityId,
        who: &Avatar,
        world: &World,
        now_ms: i64,
    ) -> Vec<Action> {
        let Some(mut script) = self.scripts.remove(&item) else { return Vec::new() };
        script.begin_tick();
        script.run_last(Event::TakeOff(Who::of(who)), world, now_ms);
        // Messages it sent are delivered; none can reach it any more.
        self.mail.extend(script.take_mail());
        script
            .take_actions()
            .into_iter()
            // It is gone: a status change would only bring it back.
            .filter(|action| !matches!(action, Action::StatusChanged { .. }))
            .collect()
    }

    /// An avatar spoke. Queues `on_chat(who, text)` for every running script
    /// that handles chat and whose object's centre lies within
    /// `Limits::local_chat_radius` of the speaker. Only local chat spoken by
    /// an avatar present in `world` counts: world chat, and chat spoken by
    /// objects (`sender_object` set), is ignored, so scripts cannot set each
    /// other off.
    pub fn heard(&mut self, entry: &ChatEntry, world: &World) {
        if entry.channel != ChatChannel::Local || entry.sender_object.is_some() {
            return;
        }
        let Some(speaker) = world.avatar(entry.sender_avatar) else { return };
        let who = Who::of(speaker);
        let radius = world.config().limits.local_chat_radius;
        let max = self.limits.max_queued_events;
        for (id, script) in &mut self.scripts {
            let Some(object) = world.script_subject(*id) else { continue };
            if object.spec.position.distance(who.position) <= radius {
                script.queue(Event::Chat(who.clone(), entry.text.clone()), max);
            }
        }
    }

    /// Records that the world refused a request of the script of `object`
    /// (an [`Action`] it returned): `message` becomes the `error` of its
    /// status. The script keeps running.
    pub fn refused(&mut self, object: EntityId, message: &str) {
        if let Some(script) = self.scripts.get_mut(&object) {
            script.refused(message);
        }
    }

    /// Advances all scripts to `now_ms` and returns what they ask for, in
    /// the order they asked.
    ///
    /// For each running script, in ascending object order: fires the timers
    /// that are due, works out `on_enter` / `on_leave` from the avatars in
    /// `world` if the script called `watch`, delivers messages other scripts
    /// sent it during the previous tick, and then runs up to
    /// `events_per_tick` waiting events, as long as the instructions all
    /// scripts used this tick stay under `instructions_per_tick` (events left
    /// over wait for the next tick, in order, the scripts that waited first
    /// served first). A script whose object is no longer
    /// in `world` is removed, as is the script of an item that is no longer
    /// worn with its script running (see `World::script_subject`).
    pub fn tick(&mut self, world: &World, now_ms: i64) -> Vec<Action> {
        let avatars = Arc::new(Who::all(world));
        let deliveries = std::mem::take(&mut self.mail);
        self.scripts.retain(|id, _| world.script_subject(*id).is_some());
        // Pass 1: timers, watching and messages only queue events.
        for (id, script) in &mut self.scripts {
            let Some(object) = world.script_subject(*id) else { continue };
            script.begin_tick();
            if script.running() {
                script.fire_timers(now_ms);
                script.watch(&avatars, world);
                let max = self.limits.max_queued_events;
                for mail in &deliveries {
                    let addressed = match &mail.target {
                        Target::Id(target) => target == id,
                        Target::Name(name) => *name == object.spec.name,
                    };
                    if addressed && mail.from != *id && mail.owner == object.owner {
                        let event = Event::Message {
                            from: mail.from,
                            name: mail.from_name.clone(),
                            text: mail.text.clone(),
                        };
                        script.queue(event, max);
                    }
                }
            }
        }
        // Pass 2: run events under the budget all scripts share. Scripts are
        // visited from the one that ran out of budget last tick, so that the
        // lowest object ids do not always eat it.
        let mut remaining = self.limits.instructions_per_tick;
        let mut next_start = None;
        let order: Vec<EntityId> = {
            let start = self.start_at.unwrap_or_default();
            let (from, before): (Vec<_>, Vec<_>) =
                self.scripts.keys().partition(|id| **id >= start);
            from.into_iter().chain(before).copied().collect()
        };
        for id in order {
            let Some(script) = self.scripts.get_mut(&id) else { continue };
            if !script.running() {
                continue;
            }
            script.take_cost();
            for _ in 0..self.limits.events_per_tick {
                if !script.running() || script.queued_events() == 0 {
                    break;
                }
                if remaining == 0 {
                    next_start.get_or_insert(id);
                    break;
                }
                if !script.run_next(&avatars, world, now_ms) {
                    break;
                }
                remaining = remaining.saturating_sub(script.take_cost());
            }
        }
        self.start_at = next_start;
        // Pass 3: collect what the scripts asked for, in object order.
        let mut actions = Vec::new();
        for script in self.scripts.values_mut() {
            actions.extend(script.take_actions());
            self.mail.extend(script.take_mail());
        }
        actions
    }
}
