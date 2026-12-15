//! One object's script: its Lua state, its waiting events, and running them.

use std::collections::{BTreeMap, VecDeque};
use std::sync::Arc;

use mlua::chunk::ChunkMode;
use mlua::{Function, Lua, Value as LuaValue};
use tv_world::{EntityId, World};

use crate::convert::who_table;
use crate::errors::{self, Failure};
use crate::sandbox;
use crate::shared::{Bucket, CHUNK, Inner, Mail, Moment, Shared, Who, WorldFacts};
use crate::{Action, Handlers, ScriptError, ScriptLimits, ScriptState, ScriptStatus, Value};

/// Something a script is told about.
#[derive(Clone, Debug, PartialEq)]
pub(crate) enum Event {
    Start,
    Touch(Who),
    Chat(Who, String),
    Timer(String),
    Message { from: EntityId, name: String, text: String },
    Enter(Who),
    Leave(Who),
    Sit(Who),
    Stand(Who),
    Wear(Who),
    TakeOff(Who),
}

impl Event {
    fn handler(&self) -> &'static str {
        match self {
            Event::Start => "on_start",
            Event::Touch(_) => "on_touch",
            Event::Chat(..) => "on_chat",
            Event::Timer(_) => "on_timer",
            Event::Message { .. } => "on_message",
            Event::Enter(_) => "on_enter",
            Event::Leave(_) => "on_leave",
            Event::Sit(_) => "on_sit",
            Event::Stand(_) => "on_stand",
            Event::Wear(_) => "on_wear",
            Event::TakeOff(_) => "on_take_off",
        }
    }

    fn handled(&self, handlers: &Handlers) -> bool {
        match self {
            Event::Start => handlers.start,
            Event::Touch(_) => handlers.touch,
            Event::Chat(..) => handlers.chat,
            Event::Timer(_) => handlers.timer,
            Event::Message { .. } => handlers.message,
            Event::Enter(_) => handlers.enter,
            Event::Leave(_) => handlers.leave,
            Event::Sit(_) => handlers.sit,
            Event::Stand(_) => handlers.stand,
            Event::Wear(_) => handlers.wear,
            Event::TakeOff(_) => handlers.take_off,
        }
    }

    fn args(&self, lua: &Lua) -> mlua::Result<mlua::MultiValue> {
        let string = |s: &str| lua.create_string(s).map(LuaValue::String);
        let who = |w: &Who| who_table(lua, w).map(LuaValue::Table);
        let values = match self {
            Event::Start => vec![],
            Event::Touch(w)
            | Event::Enter(w)
            | Event::Leave(w)
            | Event::Sit(w)
            | Event::Stand(w)
            | Event::Wear(w)
            | Event::TakeOff(w) => vec![who(w)?],
            Event::Chat(w, text) => vec![who(w)?, string(text)?],
            Event::Timer(name) => vec![string(name)?],
            Event::Message { from, name, text } => {
                let sender = lua.create_table()?;
                sender.raw_set("id", *from)?;
                sender.raw_set("name", name.as_str())?;
                vec![LuaValue::Table(sender), string(text)?]
            }
        };
        Ok(mlua::MultiValue::from_vec(values))
    }
}

/// How a run ended.
enum Outcome {
    Clean,
    Aborted(ScriptError),
    Failed(ScriptError),
}

pub(crate) struct Script {
    pub object: EntityId,
    lua: Option<Lua>,
    shared: Arc<Shared>,
    pub status: ScriptStatus,
    queue: VecDeque<Event>,
    strikes: u32,
    /// The avatars inside the `watch` radius at the last tick.
    watched: BTreeMap<EntityId, Who>,
    /// The overlay was returned by a tick, so the world has it now.
    returned: bool,
    /// The object as the script last saw it, for a last event after its
    /// subject has gone (`on_take_off` of a worn item).
    last_view: Option<tv_world::ObjectSpec>,
    /// Instructions the last run charged, for the engine's per-tick budget.
    last_cost: u64,
}

fn failed(error: ScriptError) -> ScriptStatus {
    ScriptStatus { state: ScriptState::Failed, error: Some(error), handlers: Handlers::default() }
}

impl Script {
    /// Compiles `source` for `object` and runs its top level.
    pub fn load(
        object: EntityId,
        source: &str,
        data: Vec<(String, Value)>,
        world: &World,
        now_ms: i64,
        limits: &ScriptLimits,
        started_ms: i64,
    ) -> Script {
        let owner =
            world.script_subject(object).map(|o| o.owner.clone()).unwrap_or_else(|| "".into());
        let inner = Inner {
            object,
            owner,
            limits: limits.clone(),
            facts: WorldFacts::of(world),
            started_ms,
            seed: (object as i64, now_ms),
            moment: None,
            overlay: None,
            timers: BTreeMap::new(),
            store: data.into_iter().collect(),
            store_dirty: false,
            changes: Bucket::full(limits.changes_per_second, now_ms),
            chats: Bucket::full(limits.chats_per_second, now_ms),
            watch: None,
            actions: Vec::new(),
            mail: Vec::new(),
        };
        let mut script = Script {
            object,
            lua: None,
            shared: Arc::new(Shared::new(inner)),
            status: ScriptStatus {
                state: ScriptState::Running,
                error: None,
                handlers: Handlers::default(),
            },
            queue: VecDeque::new(),
            strikes: 0,
            watched: BTreeMap::new(),
            returned: false,
            last_view: None,
            last_cost: 0,
        };
        if let Err(error) = script.start(source, world, now_ms) {
            script.lua = None;
            script.status = failed(error);
        }
        script
    }

    fn start(&mut self, source: &str, world: &World, now_ms: i64) -> Result<(), ScriptError> {
        let limits = self.shared.lock().limits.clone();
        let Some(object) = world.script_subject(self.object) else {
            return Err(errors::tidy(&format!("object {} does not exist", self.object), None));
        };
        if source.len() > limits.max_source_bytes {
            return Err(errors::tidy(
                &format!(
                    "the script is too long: {} bytes, at most {}",
                    source.len(),
                    limits.max_source_bytes
                ),
                None,
            ));
        }
        let name = world.config().name.clone();
        let lua = sandbox::new_state(&self.shared, &name).map_err(|e| {
            if errors::is_memory(&e) {
                errors::tidy("there is not enough memory for a script", None)
            } else {
                errors::tidy("the script engine could not start a script", None)
            }
        })?;
        let chunk = lua
            .load(source)
            .set_name(format!("={CHUNK}"))
            .set_mode(ChunkMode::Text)
            .into_function()
            .map_err(|e| match errors::classify(&e, false) {
                Failure::Error(error) => error,
                Failure::OutOfMemory => {
                    errors::tidy("not enough memory to compile the script", None)
                }
                Failure::TooLong => errors::tidy("the script ran too long", None),
            })?;
        if let Some(line) = crate::source::close_attribute(source) {
            return Err(errors::tidy(
                "to-be-closed variables (<close>) are not available in scripts",
                Some(line),
            ));
        }
        self.lua = Some(lua);
        let avatars = Arc::new(Who::all(world));
        self.last_view = Some(object.spec.clone());
        let moment = Moment { now_ms, view: object.spec.clone(), avatars };
        match self.run(moment, |_lua| chunk.call::<()>(())) {
            Outcome::Clean => {}
            Outcome::Aborted(error) | Outcome::Failed(error) => return Err(error),
        }
        self.status.handlers = self.handlers();
        self.push_data_change();
        if self.status.handlers.start {
            self.queue.push_back(Event::Start);
        }
        Ok(())
    }

    /// Instructions charged by runs since the last call.
    pub fn take_cost(&mut self) -> u64 {
        std::mem::take(&mut self.last_cost)
    }

    pub fn running(&self) -> bool {
        self.status.state == ScriptState::Running && self.lua.is_some()
    }

    /// Queues an event, if the script handles it and has room.
    pub fn queue(&mut self, event: Event, max: usize) {
        if self.running() && event.handled(&self.status.handlers) && self.queue.len() < max {
            self.queue.push_back(event);
        }
    }

    pub fn queued_events(&self) -> usize {
        self.queue.len()
    }

    pub fn max_queue(&self) -> usize {
        self.shared.lock().limits.max_queued_events
    }

    /// Which `on_*` functions the script defines now.
    fn handlers(&self) -> Handlers {
        let Some(lua) = &self.lua else { return Handlers::default() };
        let globals = lua.globals();
        let has =
            |name: &str| matches!(globals.raw_get::<LuaValue>(name), Ok(LuaValue::Function(_)));
        Handlers {
            start: has("on_start"),
            touch: has("on_touch"),
            chat: has("on_chat"),
            timer: has("on_timer"),
            message: has("on_message"),
            enter: has("on_enter"),
            leave: has("on_leave"),
            sit: has("on_sit"),
            stand: has("on_stand"),
            wear: has("on_wear"),
            take_off: has("on_take_off"),
        }
    }

    /// Runs `f` under the budget, with `moment` as what the script sees.
    fn run(&mut self, moment: Moment, f: impl FnOnce(&Lua) -> mlua::Result<()>) -> Outcome {
        let Some(lua) = self.lua.as_ref() else { return Outcome::Clean };
        let instructions = {
            let mut inner = self.shared.lock();
            inner.moment = Some(moment);
            inner.limits.instructions_per_event
        };
        self.shared.begin(lua, instructions);
        let result = f(lua);
        let aborted = self.shared.budget.aborted();
        let last_line = self.shared.budget.last_line();
        self.last_cost = self.shared.budget.used();
        self.shared.end();
        self.shared.lock().moment = None;
        let limits = self.shared.lock().limits.clone();
        match result {
            Ok(()) if !aborted => Outcome::Clean,
            Ok(()) => Outcome::Aborted(too_long(&limits, last_line)),
            Err(error) => match errors::classify(&error, aborted) {
                Failure::TooLong => Outcome::Aborted(too_long(&limits, last_line)),
                Failure::OutOfMemory => Outcome::Aborted(errors::tidy(
                    &format!(
                        "the script ran out of memory (at most {} bytes)",
                        limits.memory_bytes
                    ),
                    last_line,
                )),
                Failure::Error(error) => Outcome::Failed(error),
            },
        }
    }

    /// Runs the next waiting event, if any. False if there was none.
    pub fn run_next(&mut self, world_avatars: &Arc<Vec<Who>>, world: &World, now_ms: i64) -> bool {
        let Some(event) = self.queue.pop_front() else { return false };
        let Some(object) = world.script_subject(self.object) else { return false };
        self.last_view = Some(object.spec.clone());
        let view = self.shared.lock().overlay.clone().unwrap_or_else(|| object.spec.clone());
        self.run_event(event, view, world_avatars.clone(), now_ms);
        true
    }

    /// Runs `event` at once, if the script is running and handles it, with
    /// the object as the script last saw it: its subject may be gone
    /// already. Waiting events are dropped.
    pub fn run_last(&mut self, event: Event, world: &World, now_ms: i64) {
        self.queue.clear();
        if !(self.running() && event.handled(&self.status.handlers)) {
            return;
        }
        let view = match world.script_subject(self.object) {
            Some(object) => object.spec,
            None => self.last_view.clone().unwrap_or_default(),
        };
        let view = self.shared.lock().overlay.clone().unwrap_or(view);
        self.run_event(event, view, Arc::new(Who::all(world)), now_ms);
    }

    fn run_event(
        &mut self,
        event: Event,
        view: tv_world::ObjectSpec,
        avatars: Arc<Vec<Who>>,
        now_ms: i64,
    ) {
        let moment = Moment { now_ms, view, avatars };
        let handler = event.handler();
        let outcome = self.run(moment, |lua| {
            let LuaValue::Function(f) = lua.globals().raw_get::<LuaValue>(handler)? else {
                return Ok(());
            };
            let f: Function = f;
            let args = event.args(lua)?;
            f.call::<()>(args)
        });
        self.after_event(outcome);
    }

    fn after_event(&mut self, outcome: Outcome) {
        match outcome {
            Outcome::Clean => self.strikes = 0,
            Outcome::Aborted(error) => {
                self.strikes += 1;
                let strikes = self.shared.lock().limits.strikes;
                if self.strikes >= strikes {
                    let message = format!(
                        "stopped after {} events in a row were cut short: {}",
                        self.strikes, error.message
                    );
                    self.push_data_change();
                    self.fail(errors::tidy(&message, error.line));
                    return;
                }
            }
            Outcome::Failed(error) => {
                self.push_data_change();
                self.fail(error);
                return;
            }
        }
        self.push_data_change();
        let handlers = self.handlers();
        if handlers != self.status.handlers {
            self.status.handlers = handlers;
            let status = self.status.clone();
            let object = self.object;
            self.shared.lock().actions.push(Action::StatusChanged { object, status });
        }
    }

    fn push_data_change(&mut self) {
        let mut inner = self.shared.lock();
        if inner.store_dirty {
            inner.store_dirty = false;
            let data: Vec<(String, Value)> =
                inner.store.iter().map(|(k, v)| (k.clone(), v.clone())).collect();
            let object = inner.object;
            inner.actions.push(Action::DataChanged { object, data });
        }
    }

    /// Stops the script for good.
    fn fail(&mut self, error: ScriptError) {
        self.lua = None;
        self.queue.clear();
        self.watched.clear();
        self.status = failed(error);
        let status = self.status.clone();
        let object = self.object;
        let mut inner = self.shared.lock();
        inner.timers.clear();
        inner.watch = None;
        inner.actions.push(Action::StatusChanged { object, status });
    }

    /// The world applied what the last tick returned.
    pub fn begin_tick(&mut self) {
        if self.returned {
            self.shared.lock().overlay = None;
        }
    }

    /// Queues the timers that are due.
    pub fn fire_timers(&mut self, now_ms: i64) {
        if !self.running() {
            return;
        }
        let max = self.max_queue();
        let mut due: Vec<(i64, String)> = {
            let mut inner = self.shared.lock();
            let names: Vec<(i64, String)> = inner
                .timers
                .iter()
                .filter(|(_, t)| t.due_ms <= now_ms)
                .map(|(name, t)| (t.due_ms, name.clone()))
                .collect();
            for (_, name) in &names {
                let Some(timer) = inner.timers.get_mut(name) else { continue };
                match timer.interval_ms {
                    Some(interval) => {
                        let next = timer.due_ms.saturating_add(interval);
                        timer.due_ms =
                            if next <= now_ms { now_ms.saturating_add(interval) } else { next };
                    }
                    None => {
                        inner.timers.remove(name);
                    }
                }
            }
            names
        };
        due.sort();
        for (_, name) in due {
            self.queue(Event::Timer(name), max);
        }
    }

    /// Works out `on_enter` and `on_leave` from where the avatars are.
    pub fn watch(&mut self, avatars: &[Who], world: &World) {
        let radius = self.shared.lock().watch;
        let Some(radius) = radius.filter(|_| self.running()) else {
            self.watched.clear();
            return;
        };
        let Some(object) = world.script_subject(self.object) else { return };
        let centre = object.spec.position;
        let inside: BTreeMap<EntityId, Who> = avatars
            .iter()
            .filter(|who| who.position.distance(centre) <= radius)
            .map(|who| (who.id, who.clone()))
            .collect();
        let max = self.max_queue();
        let left: Vec<Who> =
            self.watched.values().filter(|w| !inside.contains_key(&w.id)).cloned().collect();
        let entered: Vec<Who> =
            inside.values().filter(|w| !self.watched.contains_key(&w.id)).cloned().collect();
        for who in left {
            self.queue(Event::Leave(who), max);
        }
        for who in entered {
            self.queue(Event::Enter(who), max);
        }
        self.watched = inside;
    }

    /// Hands over what the script asked for since the last call.
    pub fn take_actions(&mut self) -> Vec<Action> {
        self.returned = true;
        std::mem::take(&mut self.shared.lock().actions)
    }

    pub fn take_mail(&mut self) -> Vec<Mail> {
        std::mem::take(&mut self.shared.lock().mail)
    }

    pub fn refused(&mut self, message: &str) {
        if self.running() {
            self.status.error = Some(errors::tidy(message, None));
        }
    }

    #[cfg(test)]
    pub fn queued(&self) -> usize {
        self.queue.len()
    }

    #[cfg(test)]
    pub fn timers(&self) -> usize {
        self.shared.lock().timers.len()
    }

    /// Evaluates `code` in the script's state, under the budget.
    #[cfg(test)]
    pub fn eval(&self, code: &str) -> mlua::Result<String> {
        let lua = self.lua.as_ref().expect("running");
        let instructions = self.shared.lock().limits.instructions_per_event;
        self.shared.begin(lua, instructions);
        let result = lua.load(code).set_name(format!("={CHUNK}")).eval::<String>();
        self.shared.end();
        result
    }
}

fn too_long(limits: &ScriptLimits, line: Option<u32>) -> ScriptError {
    errors::tidy(
        &format!(
            "the script ran too long (more than {} instructions in one event)",
            limits.instructions_per_event
        ),
        line,
    )
}
