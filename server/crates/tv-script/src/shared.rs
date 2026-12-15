//! State shared between the engine and the Rust functions a Lua state calls.
//!
//! Each script's Lua state holds closures that need to read the world
//! snapshot and record what the script asks for. They reach it through an
//! `Arc<Shared>`: atomics for the instruction budget (touched by the hook,
//! which may fire at any time while Lua runs) and a mutex for the rest. The
//! mutex is never held while Lua code runs, so a callback can always take it.

use std::collections::BTreeMap;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering};
use std::sync::{Mutex, MutexGuard};

use mlua::Lua;
use mlua::debug::{Debug, HookTriggers};
use tv_world::{Avatar, ClientKind, EntityId, ObjectSpec, UserId, Vec3, World};

use crate::{Action, ScriptLimits, Value};

/// The chunk name of the user's source, as Lua reports it in messages.
pub(crate) const CHUNK: &str = "script";
/// The same, as Lua's debug information gives it.
pub(crate) const SOURCE: &str = "=script";

/// How many instructions run between two calls of the budget hook, at most.
const HOOK_STEP: u32 = 1000;

/// An avatar as a script sees it: the `who` table.
#[derive(Clone, Debug, PartialEq)]
pub(crate) struct Who {
    pub id: EntityId,
    pub name: String,
    pub kind: ClientKind,
    pub position: Vec3,
    /// The seat the avatar sits on, if any.
    pub seated_on: Option<EntityId>,
}

impl Who {
    pub fn of(avatar: &Avatar) -> Who {
        Who {
            id: avatar.id,
            name: avatar.name.clone(),
            kind: avatar.kind,
            position: avatar.transform.position,
            seated_on: avatar.transform.seated_on,
        }
    }

    /// Every avatar in the world, by id.
    pub fn all(world: &World) -> Vec<Who> {
        let mut all: Vec<Who> = world.avatars().into_iter().map(Who::of).collect();
        all.sort_by_key(|who| who.id);
        all
    }
}

/// What a script may address with `send`.
#[derive(Clone, Debug, PartialEq)]
pub(crate) enum Target {
    Id(EntityId),
    Name(String),
}

/// A message `send` queued, delivered on the next tick.
#[derive(Clone, Debug, PartialEq)]
pub(crate) struct Mail {
    pub from: EntityId,
    pub from_name: String,
    pub owner: UserId,
    pub target: Target,
    pub text: String,
}

/// A pending timer.
#[derive(Clone, Debug, PartialEq)]
pub(crate) struct Timer {
    pub due_ms: i64,
    /// Set for `every`: the timer is set again this far after it fires.
    pub interval_ms: Option<i64>,
}

/// A token bucket: `rate` per second, a burst of one second's worth.
#[derive(Clone, Debug)]
pub(crate) struct Bucket {
    tokens: f64,
    last_ms: i64,
}

impl Bucket {
    pub fn full(rate: u32, now_ms: i64) -> Bucket {
        Bucket { tokens: f64::from(rate), last_ms: now_ms }
    }

    /// Takes one token if there is one.
    pub fn take(&mut self, rate: u32, now_ms: i64) -> bool {
        let rate = f64::from(rate);
        let elapsed = now_ms.saturating_sub(self.last_ms).max(0) as f64 / 1000.0;
        self.tokens = (self.tokens + elapsed * rate).min(rate);
        self.last_ms = self.last_ms.max(now_ms);
        if self.tokens >= 1.0 {
            self.tokens -= 1.0;
            true
        } else {
            false
        }
    }
}

/// What a script needs to know of the world, fixed when it is loaded.
#[derive(Clone, Debug)]
pub(crate) struct WorldFacts {
    pub local_chat_radius: f32,
    pub max_observe_radius: f32,
    pub max_chat_chars: usize,
    pub max_text_chars: usize,
    pub max_name_chars: usize,
}

impl WorldFacts {
    pub fn of(world: &World) -> WorldFacts {
        let config = world.config();
        WorldFacts {
            local_chat_radius: config.limits.local_chat_radius,
            max_observe_radius: config.limits.max_observe_radius,
            max_chat_chars: config.limits.max_chat_chars,
            max_text_chars: config.limits.max_text_chars,
            max_name_chars: config.limits.max_name_chars,
        }
    }
}

/// The moment a script runs in: set before each event.
#[derive(Clone, Debug)]
pub(crate) struct Moment {
    pub now_ms: i64,
    /// The object as the script sees it: the world's copy plus the changes
    /// the script asked for that the world has not applied yet.
    pub view: ObjectSpec,
    pub avatars: std::sync::Arc<Vec<Who>>,
}

/// Everything a script's callbacks read and write, apart from the budget.
pub(crate) struct Inner {
    pub object: EntityId,
    pub owner: UserId,
    pub limits: ScriptLimits,
    pub facts: WorldFacts,
    /// When the engine started: `world.time()` counts from it.
    pub started_ms: i64,
    pub seed: (i64, i64),
    pub moment: Option<Moment>,
    /// Changes asked for and not yet applied by the world, as a whole spec.
    pub overlay: Option<ObjectSpec>,
    pub timers: BTreeMap<String, Timer>,
    pub store: BTreeMap<String, Value>,
    pub store_dirty: bool,
    pub changes: Bucket,
    pub chats: Bucket,
    /// The radius given to `watch`, if any.
    pub watch: Option<f32>,
    pub actions: Vec<Action>,
    pub mail: Vec<Mail>,
}

/// The size of a stored entry, as counted against `max_stored_bytes`.
pub(crate) fn entry_bytes(key: &str, value: &Value) -> usize {
    key.len()
        + match value {
            Value::Bool(_) => 1,
            Value::Number(_) => 8,
            Value::Text(text) => text.len(),
        }
}

impl Inner {
    pub fn stored_bytes(&self) -> usize {
        self.store.iter().map(|(k, v)| entry_bytes(k, v)).sum()
    }
}

/// The instruction budget of the event that is running.
pub(crate) struct Budget {
    used: AtomicU64,
    limit: AtomicU64,
    /// The budget ran out. Every further instruction raises an error, so the
    /// script cannot catch the abort with `pcall` and carry on.
    aborted: AtomicBool,
    /// The hook fires on every instruction (after an abort).
    fine: AtomicBool,
    step: AtomicU32,
    /// The memory limit of the state, for [`Budget::weight`].
    memory: AtomicU64,
    /// The last line of the user's source the hook saw running, 0 if none.
    last_line: AtomicU32,
}

impl Budget {
    fn new() -> Budget {
        Budget {
            used: AtomicU64::new(0),
            limit: AtomicU64::new(0),
            aborted: AtomicBool::new(false),
            fine: AtomicBool::new(false),
            step: AtomicU32::new(1),
            memory: AtomicU64::new(0),
            last_line: AtomicU32::new(0),
        }
    }

    /// Instructions the current or last run has been charged.
    pub fn used(&self) -> u64 {
        self.used.load(Ordering::Relaxed)
    }

    pub fn aborted(&self) -> bool {
        self.aborted.load(Ordering::Relaxed)
    }

    pub fn last_line(&self) -> Option<u32> {
        match self.last_line.load(Ordering::Relaxed) {
            0 => None,
            line => Some(line),
        }
    }

    fn note_line(&self, line: Option<u32>) {
        if let Some(line) = line {
            self.last_line.store(line, Ordering::Relaxed);
        }
    }

    /// What one instruction counts for while the state holds `used` bytes.
    ///
    /// Some single instructions do work in proportion to the size of their
    /// operands: joining two strings with `..` copies both, comparing two
    /// strings reads both. Such work is only large when the values are, so
    /// a script holding more than a quarter of its memory pays more per
    /// instruction: one more for each sixteenth of the memory limit above
    /// that quarter, up to 13 times at the limit.
    fn weight(&self, used: usize) -> u64 {
        let memory = self.memory.load(Ordering::Relaxed).max(16) as usize;
        let free = memory / 4;
        1 + (used.saturating_sub(free) / (memory / 16)) as u64
    }

    /// Counts `cost` instructions. Errors once the budget is spent.
    pub fn charge(&self, lua: &Lua, cost: u64) -> mlua::Result<()> {
        if self.aborted() {
            return Err(abort_error());
        }
        let used = self.used.fetch_add(cost, Ordering::Relaxed).saturating_add(cost);
        if used > self.limit.load(Ordering::Relaxed) {
            self.abort(lua);
            return Err(abort_error());
        }
        Ok(())
    }

    fn abort(&self, lua: &Lua) {
        self.aborted.store(true, Ordering::Relaxed);
        self.note_line(user_line(lua));
        if !self.fine.swap(true, Ordering::Relaxed) {
            // From now on every instruction raises the error again: a
            // `pcall` that catches it returns into code that fails at once.
            let _ = lua.set_global_hook(HookTriggers::new().every_nth_instruction(1), hook);
        }
    }
}

/// The error the hook raises when an event runs out of instructions. Only
/// its effect matters: the engine knows the reason from [`Budget::aborted`].
fn abort_error() -> mlua::Error {
    mlua::Error::RuntimeError("the script ran too long".to_owned())
}

/// The line of the innermost function of the user's source on the stack.
pub(crate) fn user_line(lua: &Lua) -> Option<u32> {
    for level in 0..32 {
        let found = lua.inspect_stack(level, |debug| {
            let from_script = debug.source().source.as_deref() == Some(SOURCE);
            from_script.then(|| debug.current_line()).flatten()
        });
        match found {
            None => return None,
            Some(Some(line)) if line > 0 => return u32::try_from(line).ok(),
            Some(_) => {}
        }
    }
    None
}

/// The instruction hook: counts instructions against the budget.
fn hook(lua: &Lua, debug: &Debug) -> mlua::Result<mlua::VmState> {
    let Some(shared) = lua.app_data_ref::<std::sync::Arc<Shared>>() else {
        return Ok(mlua::VmState::Continue);
    };
    let budget = &shared.budget;
    if budget.aborted() {
        return Err(abort_error());
    }
    if debug.source().source.as_deref() == Some(SOURCE) {
        budget.note_line(debug.current_line().and_then(|l| u32::try_from(l).ok()));
    }
    let step = u64::from(budget.step.load(Ordering::Relaxed));
    budget.charge(lua, step.saturating_mul(budget.weight(lua.used_memory())))?;
    Ok(mlua::VmState::Continue)
}

/// Shared between the engine and one script's Lua state.
pub(crate) struct Shared {
    pub budget: Budget,
    /// Rust functions that call back into Lua, nested, running now.
    pub nested: AtomicU32,
    inner: Mutex<Inner>,
}

impl Shared {
    pub fn new(inner: Inner) -> Shared {
        Shared { budget: Budget::new(), nested: AtomicU32::new(0), inner: Mutex::new(inner) }
    }

    /// The state, for the engine. Never called while Lua runs.
    pub fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    /// The state, for a callback. Fails instead of waiting if it is taken,
    /// which would be a bug in the engine, not something a script can cause.
    pub fn try_lock(&self) -> mlua::Result<MutexGuard<'_, Inner>> {
        match self.inner.try_lock() {
            Ok(guard) => Ok(guard),
            Err(std::sync::TryLockError::Poisoned(poisoned)) => Ok(poisoned.into_inner()),
            Err(std::sync::TryLockError::WouldBlock) => {
                Err(mlua::Error::RuntimeError("the script engine is busy".to_owned()))
            }
        }
    }

    /// Installs the budget hook on `lua`.
    pub fn install_hook(&self, lua: &Lua, instructions: u32) -> mlua::Result<()> {
        let memory = self.lock().limits.memory_bytes;
        self.budget.memory.store(memory as u64, Ordering::Relaxed);
        let step = (instructions / 10).clamp(1, HOOK_STEP);
        self.budget.step.store(step, Ordering::Relaxed);
        self.budget.fine.store(false, Ordering::Relaxed);
        lua.set_global_hook(HookTriggers::new().every_nth_instruction(step), hook)
    }

    /// Starts a fresh budget of `instructions` for the next run.
    pub fn begin(&self, lua: &Lua, instructions: u32) {
        let budget = &self.budget;
        budget.used.store(0, Ordering::Relaxed);
        budget.limit.store(u64::from(instructions), Ordering::Relaxed);
        budget.aborted.store(false, Ordering::Relaxed);
        budget.last_line.store(0, Ordering::Relaxed);
        if budget.fine.load(Ordering::Relaxed) {
            let _ = self.install_hook(lua, instructions);
        }
    }

    /// Ends the run: nothing more may execute until the next `begin`.
    pub fn end(&self) {
        self.budget.limit.store(0, Ordering::Relaxed);
    }
}
