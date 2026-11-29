//! Object scripts inside the world task (SPEC 14).
//!
//! [`Scripts`] sits next to the [`World`] in the hub. It owns the
//! [`tv_script::Engine`] (none when scripting is switched off), and keeps in
//! memory the source of every scripted object, including scripts that failed
//! to compile, and the values each script stored last. `ScriptGet` is
//! answered from memory; changes go to the store as fire-and-forget jobs.
//!
//! Every method runs on the world task between two commands, so a
//! submission is compiled, stored and reflected in the object's flags before
//! the next command is applied. That keeps `Limits::max_scripted_objects`,
//! which the world checks against the flags, exact.

use std::collections::BTreeMap;

use tv_proto::v1;
use tv_script::{Action, Engine, ScriptLimits, ScriptState, ScriptStatus, Value};
use tv_store::{ScriptRecord, StoredValue};
use tv_world::{EntityId, Event, World, WorldConfig, WorldError};

use crate::convert;
use crate::store::StoreHandle;

/// The script limits for a world: the defaults of SPEC 14.5, with the source
/// size the world itself enforces, so the two can never disagree.
pub fn limits_for(config: &WorldConfig) -> ScriptLimits {
    ScriptLimits { max_source_bytes: config.limits.max_script_bytes, ..ScriptLimits::default() }
}

pub fn value_from_stored(value: StoredValue) -> Value {
    match value {
        StoredValue::Bool(b) => Value::Bool(b),
        StoredValue::Number(n) => Value::Number(n),
        StoredValue::Text(t) => Value::Text(t),
    }
}

pub fn value_to_stored(value: &Value) -> StoredValue {
    match value {
        Value::Bool(b) => StoredValue::Bool(*b),
        Value::Number(n) => StoredValue::Number(*n),
        Value::Text(t) => StoredValue::Text(t.clone()),
    }
}

/// What one engine tick produced for the hub to deliver.
#[derive(Debug, Default)]
pub struct TickOutcome {
    /// World events: object changes and chat of scripts, flag changes.
    pub events: Vec<Event>,
    /// Scripts that failed during the tick, with what to push to their
    /// owner (if present).
    pub failed: Vec<(EntityId, v1::ScriptInfo)>,
}

/// The scripts of one world.
pub struct Scripts {
    engine: Option<Engine>,
    /// The source of every object that has a script, as it was saved.
    sources: BTreeMap<EntityId, String>,
    /// What each script stored last; given to the next script of the object.
    data: BTreeMap<EntityId, Vec<(String, Value)>>,
}

impl Scripts {
    /// No scripts yet. The engine runs only if the world allows scripts.
    pub fn new(config: &WorldConfig, now_ms: i64) -> Self {
        let engine = config.scripts_enabled.then(|| Engine::new(limits_for(config), now_ms));
        Scripts { engine, sources: BTreeMap::new(), data: BTreeMap::new() }
    }

    pub fn enabled(&self) -> bool {
        self.engine.is_some()
    }

    /// How many objects have a script.
    pub fn len(&self) -> usize {
        self.sources.len()
    }

    pub fn is_empty(&self) -> bool {
        self.sources.is_empty()
    }

    /// Start-up: takes the stored scripts, compiles each (one that no longer
    /// compiles is kept as failed) and sets the objects' flags. Returns how
    /// many failed. The world has no avatars yet, so the flag events are not
    /// needed.
    pub fn load_stored(
        &mut self,
        records: Vec<ScriptRecord>,
        world: &mut World,
        now_ms: i64,
    ) -> usize {
        let mut failed = 0;
        for record in records {
            let object = record.object;
            if world.object(object).is_none() {
                continue;
            }
            let data: Vec<(String, Value)> =
                record.data.into_iter().map(|(k, v)| (k, value_from_stored(v))).collect();
            let touchable = match &mut self.engine {
                Some(engine) => {
                    let status = engine.load(object, &record.source, data.clone(), world, now_ms);
                    if status.state == ScriptState::Failed {
                        failed += 1;
                        tracing::warn!(
                            object,
                            error = ?status.error,
                            "a stored script does not start; it is kept as failed"
                        );
                    }
                    status.handlers.touch
                }
                None => false,
            };
            let _ = world.set_script_flags(object, true, touchable);
            self.sources.insert(object, record.source);
            self.data.insert(object, data);
        }
        failed
    }

    /// The `ScriptInfo` of `object` as it stands.
    pub fn info(&self, object: EntityId) -> v1::ScriptInfo {
        let source = self.sources.get(&object).map(String::as_str);
        let status = self.engine.as_ref().map(|engine| {
            engine.status(object).unwrap_or_else(|| ScriptStatus {
                // Cannot happen: every stored source was given to the engine.
                state: ScriptState::Failed,
                error: Some(tv_script::ScriptError {
                    message: "the script is not loaded".to_owned(),
                    line: None,
                }),
                handlers: Default::default(),
            })
        });
        convert::script_info(object, source, status.as_ref())
    }

    /// A `ScriptSet` the world accepted: compiles `source` (or removes the
    /// script for an empty one), stores it, sets the object's flags, and
    /// returns the reply for the sender together with the world events.
    pub fn submit(
        &mut self,
        object: EntityId,
        source: String,
        world: &mut World,
        store: &StoreHandle,
        now_ms: i64,
    ) -> Result<(v1::ScriptInfo, Vec<Event>), WorldError> {
        let Some(engine) = &mut self.engine else { return Err(WorldError::ScriptsDisabled) };
        let Some(current) = world.object(object) else {
            return Err(WorldError::NotFound(format!("no object {object}")));
        };
        if source.is_empty() {
            engine.remove(object);
            self.data.remove(&object);
            if self.sources.remove(&object).is_some() {
                store.submit(move |s| {
                    if let Err(e) = s.delete_script(object) {
                        tracing::error!(object, "cannot delete a script: {e}");
                    }
                });
            }
            let events = world.set_script_flags(object, false, false)?;
            return Ok((self.info(object), events));
        }
        // The world checked the limit against the flags; they are always
        // current here, but check again rather than trust it.
        let max = world.config().limits.max_scripted_objects;
        if !current.scripted && world.scripted_count() >= max {
            return Err(WorldError::LimitExceeded(format!(
                "the world already holds {max} scripted objects"
            )));
        }
        let data = self.data.get(&object).cloned().unwrap_or_default();
        let status = engine.load(object, &source, data, world, now_ms);
        let events = world.set_script_flags(object, true, status.handlers.touch)?;
        let saved = source.clone();
        store.submit(move |s| {
            if let Err(e) = s.save_script(object, &saved) {
                tracing::error!(object, "cannot store a script: {e}");
            }
        });
        self.sources.insert(object, source);
        Ok((self.info(object), events))
    }

    /// An avatar touched `object`.
    pub fn touched(&mut self, object: EntityId, by: &tv_world::Avatar) {
        if let Some(engine) = &mut self.engine {
            engine.touch(object, by);
        }
    }

    /// An avatar sat down on the seat `object`.
    pub fn sat(&mut self, object: EntityId, by: &tv_world::Avatar) {
        if let Some(engine) = &mut self.engine {
            engine.sat(object, by);
        }
    }

    /// An avatar got up from the seat `object` (or left the world while
    /// sitting on it).
    pub fn stood(&mut self, object: EntityId, by: &tv_world::Avatar) {
        if let Some(engine) = &mut self.engine {
            engine.stood(object, by);
        }
    }

    /// An event the world produced. Local chat of avatars is heard by the
    /// scripts nearby (the engine itself ignores chat spoken by objects);
    /// a deleted object takes its script along (the store deletes the row
    /// with the object).
    pub fn observe(&mut self, event: &Event, world: &World) {
        match &event.kind {
            tv_world::EventKind::Chat(entry) => {
                if let Some(engine) = &mut self.engine {
                    engine.heard(entry, world);
                }
            }
            tv_world::EventKind::ObjectDeleted { id, .. } => {
                if let Some(engine) = &mut self.engine {
                    engine.remove(*id);
                }
                self.sources.remove(id);
                self.data.remove(id);
            }
            _ => {}
        }
    }

    /// One engine tick: runs the scripts and carries out what they ask for,
    /// as the object's owner.
    pub fn tick(&mut self, world: &mut World, store: &StoreHandle, now_ms: i64) -> TickOutcome {
        let mut out = TickOutcome::default();
        let Some(engine) = &mut self.engine else { return out };
        for action in engine.tick(world, now_ms) {
            match action {
                Action::Update { object, patch } => match world.script_update(object, patch) {
                    Ok(events) => out.events.extend(events),
                    Err(e) => engine.refused(object, &e.to_string()),
                },
                Action::Say { object, text } => match world.script_say(object, &text, now_ms) {
                    Ok(events) => out.events.extend(events),
                    Err(e) => engine.refused(object, &e.to_string()),
                },
                Action::DataChanged { object, data } => {
                    if !self.sources.contains_key(&object) {
                        continue; // removed meanwhile
                    }
                    let stored: Vec<(String, StoredValue)> =
                        data.iter().map(|(k, v)| (k.clone(), value_to_stored(v))).collect();
                    self.data.insert(object, data);
                    store.submit(move |s| {
                        if let Err(e) = s.save_script_data(object, &stored) {
                            tracing::error!(object, "cannot store script data: {e}");
                        }
                    });
                }
                Action::StatusChanged { object, status } => {
                    if !self.sources.contains_key(&object) {
                        continue;
                    }
                    if let Ok(events) = world.set_script_flags(object, true, status.handlers.touch)
                    {
                        out.events.extend(events);
                    }
                    if status.state == ScriptState::Failed {
                        tracing::info!(object, error = ?status.error, "a script failed");
                        let source = self.sources.get(&object).map(String::as_str);
                        out.failed
                            .push((object, convert::script_info(object, source, Some(&status))));
                    }
                }
            }
        }
        out
    }
}
