//! Object scripts inside the world task (SPEC 14).
//!
//! [`Scripts`] sits next to the [`World`] in the hub. It owns the
//! [`tv_script::Engine`] (none when scripting is switched off), and keeps in
//! memory the source of every scripted object, including scripts that failed
//! to compile, and the values each script stored last. `ScriptGet` is
//! answered from memory; changes go to the store as fire-and-forget jobs.
//! A job that fails notes its key; the hub's next flush saves those keys
//! again from memory ([`Scripts::resave_unsaved`]), so a script or a value
//! the store once rejected is not lost when it recovers (SPEC FOLLOWUP
//! FINDINGS K9).
//!
//! Every method runs on the world task between two commands, so a
//! submission is compiled, stored and reflected in the object's flags before
//! the next command is applied. That keeps `Limits::max_scripted_objects`,
//! which the world checks against the flags, exact.
//!
//! Inventory items carry scripts too (SPEC 19.6). Objects and items share
//! one id counter, so both live in the same maps and the same store tables,
//! keyed by id. An item's script is held but not run while the item is in
//! the inventory; the engine runs it only between the world's
//! `WornScriptStarted` and `WornScriptStopped`.

use std::collections::{BTreeMap, BTreeSet};
use std::sync::{Arc, Mutex};

use tv_proto::v1;
use tv_script::{Action, Engine, ScriptLimits, ScriptState, ScriptStatus, Value};
use tv_store::{ScriptRecord, Store, StoredValue};
use tv_world::{EntityId, Event, World, WorldConfig, WorldError};

use crate::convert;
use crate::store::StoreHandle;

/// The script limits for a world: the defaults of SPEC 14.5, with the source
/// size the world itself enforces, so the two can never disagree, and the
/// per-tick instruction budget of `world.toml`.
pub fn limits_for(config: &WorldConfig) -> ScriptLimits {
    ScriptLimits {
        max_source_bytes: config.limits.max_script_bytes,
        instructions_per_tick: u64::from(config.script_instructions_per_tick),
        ..ScriptLimits::default()
    }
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
    /// The keys of the scripts of each item's members (SPEC 19.6.1), so that
    /// deleting an item forgets all of them.
    item_keys: BTreeMap<EntityId, Vec<EntityId>>,
    /// Set while the events of an inventory move are delivered whose script
    /// copies the store has already committed (see [`Scripts::copy_records`]):
    /// `copy` then changes only memory.
    copies_committed: bool,
    /// The keys whose last write to the store failed, noted by the store
    /// thread; saved again from memory at the next flush.
    unsaved: Unsaved,
}

/// The keys of scripts whose write failed (see [`Scripts::resave_unsaved`]),
/// and of those with a write still on the store thread.
#[derive(Clone, Default)]
struct Unsaved(Arc<Mutex<UnsavedKeys>>);

#[derive(Default)]
struct UnsavedKeys {
    failed: BTreeSet<EntityId>,
    /// How many writes of each key are queued and not finished.
    queued: BTreeMap<EntityId, usize>,
}

impl Unsaved {
    fn lock(&self) -> std::sync::MutexGuard<'_, UnsavedKeys> {
        self.0.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Queues a write of `key`'s rows on the store thread. Until it has run
    /// the key counts as unconfirmed; if it fails, panics or never runs, the
    /// key is noted for a retry.
    fn write<T, E: std::fmt::Display>(
        &self,
        store: &StoreHandle,
        key: EntityId,
        what: &'static str,
        f: impl FnOnce(&mut Store) -> Result<T, E> + Send + 'static,
    ) {
        *self.lock().queued.entry(key).or_default() += 1;
        let job = QueuedWrite { unsaved: self.clone(), key, stored: false };
        store.submit(move |s| {
            let mut job = job;
            match f(s) {
                Ok(_) => job.stored = true,
                Err(e) => tracing::error!(key, "cannot {what}, will retry: {e}"),
            }
        });
    }

    fn take_failed(&self) -> BTreeSet<EntityId> {
        std::mem::take(&mut self.lock().failed)
    }
}

/// A queued script write. Once it is dropped (run, panicked or never run)
/// it is no longer queued, and unless it stored its rows its key is noted.
struct QueuedWrite {
    unsaved: Unsaved,
    key: EntityId,
    stored: bool,
}

impl Drop for QueuedWrite {
    fn drop(&mut self) {
        let mut keys = self.unsaved.lock();
        if let Some(count) = keys.queued.get_mut(&self.key) {
            *count -= 1;
            if *count == 0 {
                keys.queued.remove(&self.key);
            }
        }
        if !self.stored {
            keys.failed.insert(self.key);
        }
    }
}

impl Scripts {
    /// No scripts yet. The engine runs only if the world allows scripts.
    pub fn new(config: &WorldConfig, now_ms: i64) -> Self {
        let engine = config.scripts_enabled.then(|| Engine::new(limits_for(config), now_ms));
        Scripts {
            engine,
            sources: BTreeMap::new(),
            data: BTreeMap::new(),
            item_keys: BTreeMap::new(),
            copies_committed: false,
            unsaved: Unsaved::default(),
        }
    }

    /// The script rows that the `ScriptCopied` events among `events` will
    /// create, as they stand now (source and data of each `from`), for the
    /// store to commit together with the move. A script that is missing is
    /// left out, as `copy` would.
    pub fn copy_records(&self, events: &[Event]) -> Vec<ScriptRecord> {
        events
            .iter()
            .filter_map(|event| match &event.kind {
                tv_world::EventKind::ScriptCopied { from, to, .. } => {
                    Some(ScriptRecord { object: *to, ..self.record(*from)? })
                }
                _ => None,
            })
            .collect()
    }

    /// The script of `key` with its data, as memory has it, if it has one.
    pub fn record(&self, key: EntityId) -> Option<ScriptRecord> {
        let source = self.sources.get(&key)?.clone();
        let data = self.data.get(&key).map(Vec::as_slice).unwrap_or_default();
        let data = data.iter().map(|(k, v)| (k.clone(), value_to_stored(v))).collect();
        Some(ScriptRecord { object: key, source, data })
    }

    /// Puts the scripts of `keys` back on disk as memory has them: a key with
    /// a script is saved with its data, one without is deleted. Queued on the
    /// store thread. For a stale commit after the store took an inventory
    /// move (see `Hub::transition_stored`): the keys are the `from` and `to`
    /// of its `ScriptCopied` events.
    pub fn resave(&self, keys: impl IntoIterator<Item = EntityId>, store: &StoreHandle) {
        for key in keys {
            match self.record(key) {
                Some(record) => self.unsaved.write(store, key, "re-save a script", move |s| {
                    s.save_script(key, &record.source)
                        .and_then(|()| s.save_script_data(key, &record.data))
                }),
                None => {
                    self.unsaved.write(store, key, "delete a script", move |s| s.delete_script(key))
                }
            }
        }
    }

    /// Saves again, as memory has them now, the scripts whose last write
    /// failed (and deletes those memory no longer has). The hub calls this
    /// at every flush when no inventory move is pending: a pending move's
    /// commit changes those rows itself, and memory catches up only once it
    /// is resolved. The writes queue behind the ones that failed, so the
    /// latest state wins.
    pub fn resave_unsaved(&self, store: &StoreHandle) {
        let keys = self.unsaved.take_failed();
        if !keys.is_empty() {
            tracing::info!(count = keys.len(), "saving scripts again whose write failed");
            self.resave(keys, store);
        }
    }

    /// Whether a script write failed and is not queued again yet
    /// ([`Scripts::resave_unsaved`] queues it).
    pub fn has_failed_writes(&self) -> bool {
        !self.unsaved.lock().failed.is_empty()
    }

    /// The keys whose rows the store has not confirmed: a write failed and
    /// is not queued again yet, or is still on the store thread.
    pub fn unconfirmed_keys(&self) -> BTreeSet<EntityId> {
        let keys = self.unsaved.lock();
        keys.failed.iter().chain(keys.queued.keys()).copied().collect()
    }

    /// Says whether the store already holds the script copies of the events
    /// delivered next (set it before, clear it after).
    pub fn set_copies_committed(&mut self, committed: bool) {
        self.copies_committed = committed;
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

    /// Start-up, after the inventories are in the world: keeps the stored
    /// scripts of items (none runs: nobody wears anything yet) and marks
    /// those items as having a script. Returns how many there are.
    pub fn load_items(&mut self, records: Vec<ScriptRecord>, world: &mut World) -> usize {
        let mut count = 0;
        for record in records {
            let key = record.object;
            let Some((item, _)) = world.script_owner(key) else { continue };
            let data = record.data.into_iter().map(|(k, v)| (k, value_from_stored(v))).collect();
            let _ = world.set_script_flags(key, true, false);
            self.remember_item_key(item, key);
            self.sources.insert(key, record.source);
            self.data.insert(key, data);
            count += 1;
        }
        count
    }

    /// Notes that `key` is a script of the item `item`.
    fn remember_item_key(&mut self, item: EntityId, key: EntityId) {
        let keys = self.item_keys.entry(item).or_default();
        if !keys.contains(&key) {
            keys.push(key);
        }
    }

    /// The stored source of the script of member `member` of an item, empty
    /// if it has none.
    pub fn item_source(&self, world: &mut World, item: EntityId, member: u32) -> String {
        world
            .item_script_key(item, member)
            .and_then(|key| self.sources.get(&key).cloned())
            .unwrap_or_default()
    }

    /// An `InventoryScriptSet` the world accepted: stores `source` as the
    /// script of the item `item` (not worn, so nothing is compiled), or
    /// removes it, with its data, for an empty one. Returns the reply and
    /// the world events (`InventoryUpdated` when the item gains or loses
    /// its script).
    pub fn submit_item(
        &mut self,
        item: EntityId,
        member: u32,
        source: String,
        world: &mut World,
        store: &StoreHandle,
    ) -> Result<(v1::InventoryScript, Vec<Event>), WorldError> {
        if self.engine.is_none() {
            return Err(WorldError::ScriptsDisabled);
        }
        if world.inventory_item(item).is_none() {
            return Err(WorldError::NotFound(format!("inventory item {item}")));
        }
        let key = world
            .item_script_key(item, member)
            .ok_or_else(|| WorldError::NotFound(format!("member {member} of item {item}")))?;
        self.remember_item_key(item, key);
        if source.is_empty() {
            self.data.remove(&key);
            if self.sources.remove(&key).is_some() {
                self.unsaved.write(store, key, "delete the script of an item", move |s| {
                    s.delete_script(key)
                });
            }
            let events = world.set_script_flags(key, false, false)?;
            return Ok((
                v1::InventoryScript { member, item_id: item, source: String::new() },
                events,
            ));
        }
        let saved = source.clone();
        self.unsaved
            .write(store, key, "store the script of an item", move |s| s.save_script(key, &saved));
        self.sources.insert(key, source.clone());
        let events = world.set_script_flags(key, true, false)?;
        Ok((v1::InventoryScript { member, item_id: item, source }, events))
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
                self.unsaved
                    .write(store, object, "delete a script", move |s| s.delete_script(object));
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
        self.unsaved.write(store, object, "store a script", move |s| s.save_script(object, &saved));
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

    /// An event the world produced, in the order it was produced. Local
    /// chat of avatars is heard by the scripts nearby (the engine itself
    /// ignores chat spoken by objects); a deleted object, or an item that
    /// left the world's inventories, takes its script along (the store
    /// deletes the rows with the object or item). Scripts that move between
    /// objects and items, and worn scripts that start and stop, are handled
    /// here too, because their order relative to the deletions matters.
    /// Returns what that leads to.
    pub fn observe(
        &mut self,
        event: &Event,
        world: &mut World,
        store: &StoreHandle,
        now_ms: i64,
    ) -> TickOutcome {
        let mut out = TickOutcome::default();
        match &event.kind {
            tv_world::EventKind::Chat(entry) => {
                if let Some(engine) = &mut self.engine {
                    engine.heard(entry, world);
                }
            }
            tv_world::EventKind::ObjectDeleted { id, .. } => self.forget(*id),
            tv_world::EventKind::InventoryRemoved { id } => {
                // A one-of-a-kind item given away is removed for the giver
                // but still exists.
                if world.inventory_item(*id).is_none() {
                    for key in self.item_keys.remove(id).unwrap_or_default() {
                        self.forget(key);
                    }
                    self.forget(*id);
                }
            }
            tv_world::EventKind::ScriptCopied { from, to, moved } => {
                out.events = self.copy(*from, *to, *moved, world, store, now_ms);
            }
            tv_world::EventKind::WornScriptStarted { item, wearer } => {
                out = self.wear(*item, wearer, world, now_ms);
            }
            tv_world::EventKind::WornScriptStopped { item, wearer } => {
                out = self.take_off(*item, wearer, world, store, now_ms);
            }
            _ => {}
        }
        out
    }

    fn forget(&mut self, id: EntityId) {
        if let Some(engine) = &mut self.engine {
            engine.remove(id);
        }
        self.sources.remove(&id);
        self.data.remove(&id);
    }

    /// `ScriptCopied`: the script of `from`, with a copy of its data, goes
    /// to `to`. The store gets both at once; with `moved`, the rows of
    /// `from` go when `from` itself is deleted. A new object's script is
    /// compiled and started at once.
    fn copy(
        &mut self,
        from: EntityId,
        to: EntityId,
        moved: bool,
        world: &mut World,
        store: &StoreHandle,
        now_ms: i64,
    ) -> Vec<Event> {
        let Some(source) = self.sources.get(&from).cloned() else {
            tracing::warn!(from, to, "a script to copy is missing");
            return world.set_script_flags(to, false, false).unwrap_or_default();
        };
        let data = self.data.get(&from).cloned().unwrap_or_default();
        if moved {
            if let Some(engine) = &mut self.engine {
                engine.remove(from);
            }
            self.sources.remove(&from);
            self.data.remove(&from);
            for keys in self.item_keys.values_mut() {
                keys.retain(|key| *key != from);
            }
        }
        if let (None, Some((item, _))) = (world.object(to), world.script_owner(to)) {
            self.remember_item_key(item, to);
        }
        let stored: Vec<(String, StoredValue)> =
            data.iter().map(|(k, v)| (k.clone(), value_to_stored(v))).collect();
        if !self.copies_committed {
            let saved = source.clone();
            self.unsaved.write(store, to, "store a copied script", move |s| {
                s.save_script(to, &saved).and_then(|()| s.save_script_data(to, &stored))
            });
        }
        let touchable = match (&mut self.engine, world.object(to)) {
            (Some(engine), Some(_)) => {
                engine.load(to, &source, data.clone(), world, now_ms).handlers.touch
            }
            _ => false,
        };
        self.sources.insert(to, source);
        self.data.insert(to, data);
        world.set_script_flags(to, true, touchable).unwrap_or_default()
    }

    /// `WornScriptStarted`: loads each script of the item and tells it
    /// `on_wear(wearer)` (after `on_start`).
    fn wear(
        &mut self,
        item: EntityId,
        wearer: &tv_world::Avatar,
        world: &mut World,
        now_ms: i64,
    ) -> TickOutcome {
        let mut out = TickOutcome::default();
        let Some(engine) = &mut self.engine else { return out };
        for (member, key) in world.item_scripts(item) {
            let Some(source) = self.sources.get(&key) else { continue };
            let data = self.data.get(&key).cloned().unwrap_or_default();
            let status = engine.load(key, source, data, world, now_ms);
            engine.wear(key, wearer);
            if status.state == ScriptState::Failed {
                tracing::info!(item, member, error = ?status.error, "a worn script does not start");
                out.failed.push(item_info(item, member, source, &status));
            }
            out.events.extend(
                world.set_script_flags(key, true, status.handlers.touch).unwrap_or_default(),
            );
        }
        out
    }

    /// `WornScriptStopped`: runs `on_take_off(wearer)` for each script of the
    /// item, carries out what they ask for, and unloads them. Their sources and
    /// data stay with the item.
    fn take_off(
        &mut self,
        item: EntityId,
        wearer: &tv_world::Avatar,
        world: &mut World,
        store: &StoreHandle,
        now_ms: i64,
    ) -> TickOutcome {
        let mut out = TickOutcome::default();
        for (_, key) in world.item_scripts(item) {
            let Some(engine) = &mut self.engine else { return out };
            let actions = engine.take_off(key, wearer, world, now_ms);
            self.carry_out(actions, world, store, now_ms, &mut out);
        }
        if world.inventory_item(item).is_some() {
            for (_, key) in world.item_scripts(item) {
                let scripted = self.sources.contains_key(&key);
                out.events.extend(world.set_script_flags(key, scripted, false).unwrap_or_default());
            }
        }
        out
    }

    /// One engine tick: runs the scripts and carries out what they ask for,
    /// as the object's owner.
    pub fn tick(&mut self, world: &mut World, store: &StoreHandle, now_ms: i64) -> TickOutcome {
        let mut out = TickOutcome::default();
        let Some(engine) = &mut self.engine else { return out };
        let actions = engine.tick(world, now_ms);
        self.carry_out(actions, world, store, now_ms, &mut out);
        out
    }

    /// Carries out what scripts asked for, as the owner of their object.
    fn carry_out(
        &mut self,
        actions: Vec<Action>,
        world: &mut World,
        store: &StoreHandle,
        now_ms: i64,
        out: &mut TickOutcome,
    ) {
        let Some(engine) = &mut self.engine else { return };
        for action in actions {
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
                    self.unsaved.write(store, object, "store script data", move |s| {
                        s.save_script_data(object, &stored)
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
    }
}

/// The `ScriptInfo` of member `member` of the worn item `item`, reported as
/// the item's script (SPEC 19.6.1).
fn item_info(
    item: EntityId,
    member: u32,
    source: &str,
    status: &tv_script::ScriptStatus,
) -> (EntityId, v1::ScriptInfo) {
    let mut info = convert::script_info(item, Some(source), Some(status));
    info.member = member;
    (item, info)
}
