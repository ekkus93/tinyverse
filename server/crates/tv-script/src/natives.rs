//! The Rust side of the script API: `self`, `say`, timers, `store`,
//! `send`, `watch`, `world`, pattern matching and the instruction charges
//! of the standard library.
//!
//! Every function here returns `true` and its results, or `false` and a
//! message for a mistake by the script, which the Lua wrapper in the prelude
//! raises as an error at the script's line (`error(message, 2)`), or `nil`
//! and a message to raise unchanged. Rust errors are kept for aborts (the
//! instruction budget or memory ran out), which the script cannot catch.

use std::sync::Arc;
use std::sync::atomic::{AtomicU32, Ordering};

use mlua::{Lua, MultiValue, Table, Value as LuaValue};
use tv_world::{ObjectPatch, ObjectSpec, Vec3};

use crate::convert::{self, MATERIALS};
use crate::pattern::{self, GsubResult, MatchError};
use crate::shared::{Inner, Mail, Shared, Target, Timer, entry_bytes};
use crate::{Action, Value};

/// Longest timer name, in bytes.
const MAX_TIMER_NAME_BYTES: usize = 256;
/// Most Rust functions that may call back into Lua (library functions,
/// `gsub` with a function) nested inside each other. Each level costs real
/// stack.
const MAX_NESTED_CALLS: u32 = 32;

/// How a native function ends.
pub(crate) enum Fail {
    /// The script used the function wrongly: an error at its line.
    Misuse(String),
    /// An error from Lua code the function called, raised again unchanged.
    Raise(String),
    /// Out of instructions or memory.
    Abort(mlua::Error),
}

impl From<mlua::Error> for Fail {
    fn from(error: mlua::Error) -> Self {
        Fail::Abort(error)
    }
}

impl From<MatchError> for Fail {
    fn from(error: MatchError) -> Self {
        match error {
            MatchError::Pattern(message) => Fail::Misuse(message),
            MatchError::Abort(error) => Fail::Abort(error),
        }
    }
}

type Out = Result<Vec<LuaValue>, Fail>;
type Native = fn(&Lua, &Shared, &MultiValue) -> Out;

fn misuse(message: impl Into<String>) -> Fail {
    Fail::Misuse(message.into())
}

fn reply(lua: &Lua, out: Out) -> mlua::Result<MultiValue> {
    let (head, rest) = match out {
        Ok(values) => (LuaValue::Boolean(true), values),
        Err(Fail::Misuse(message)) => {
            (LuaValue::Boolean(false), vec![LuaValue::String(lua.create_string(message)?)])
        }
        Err(Fail::Raise(message)) => {
            (LuaValue::Nil, vec![LuaValue::String(lua.create_string(message)?)])
        }
        Err(Fail::Abort(error)) => return Err(error),
    };
    let mut values = Vec::with_capacity(rest.len() + 1);
    values.push(head);
    values.extend(rest);
    Ok(MultiValue::from_vec(values))
}

/// The table of native functions the prelude receives.
pub(crate) fn natives(lua: &Lua, shared: &Arc<Shared>, world_name: &str) -> mlua::Result<Table> {
    let table = lua.create_table()?;
    let list: &[(&str, Native)] = &[
        ("set", set),
        ("set_text", set_text),
        ("say", say),
        ("timer", timer),
        ("every", every),
        ("cancel", cancel),
        ("send", send),
        ("watch", watch),
        ("store_get", store_get),
        ("store_set", store_set),
        ("time", time),
        ("avatars", avatars),
        ("find", find),
        ("match", match_),
        ("gmatch_start", gmatch_start),
        ("gmatch_step", gmatch_step),
        ("gsub", gsub),
    ];
    for &(name, f) in list {
        let shared = shared.clone();
        let function =
            lua.create_function(move |lua, args: MultiValue| reply(lua, f(lua, &shared, &args)))?;
        table.raw_set(name, function)?;
    }
    let s = shared.clone();
    table.raw_set("get", lua.create_function(move |lua, args: MultiValue| get(lua, &s, &args))?)?;
    let s = shared.clone();
    table.raw_set("aborted", lua.create_function(move |_, ()| Ok(s.budget.aborted()))?)?;
    let s = shared.clone();
    table.raw_set(
        "call",
        lua.create_function(move |lua, args: MultiValue| reply(lua, call(lua, &s, args)))?,
    )?;
    let charged = lua.create_table()?;
    for (i, &(lib, name, code)) in CHARGED.iter().enumerate() {
        charged.raw_set(i + 1, lua.create_sequence_from([lib, name])?)?;
        charged.raw_get::<Table>(i + 1)?.raw_set(3, code as i64)?;
    }
    table.raw_set("charged", charged)?;
    table.raw_set("world_name", world_name)?;
    let (a, b) = shared.lock().seed;
    table.raw_set("seed", lua.create_sequence_from([a, b])?)?;
    Ok(table)
}

// ---------------------------------------------------------------------------
// Arguments

fn arg(args: &MultiValue, i: usize) -> LuaValue {
    args.get(i).cloned().unwrap_or(LuaValue::Nil)
}

fn type_name(value: &LuaValue) -> &'static str {
    value.type_name()
}

/// Text from a string or a number, or `None`.
fn text_of(lua: &Lua, value: &LuaValue) -> Result<Option<String>, Fail> {
    Ok(match value {
        LuaValue::String(s) => Some(String::from_utf8_lossy(&s.as_bytes()).into_owned()),
        LuaValue::Integer(_) | LuaValue::Number(_) => lua
            .coerce_string(value.clone())?
            .map(|s| String::from_utf8_lossy(&s.as_bytes()).into_owned()),
        _ => None,
    })
}

fn number_of(value: &LuaValue) -> Option<f64> {
    match *value {
        LuaValue::Integer(n) => Some(n as f64),
        LuaValue::Number(n) => Some(n),
        _ => None,
    }
}

fn finite(value: &LuaValue) -> Option<f32> {
    number_of(value).filter(|n| n.is_finite()).map(|n| n as f32).filter(|n| n.is_finite())
}

fn three(value: &LuaValue) -> Option<[f32; 3]> {
    let LuaValue::Table(t) = value else { return None };
    if t.raw_len() != 3 {
        return None;
    }
    let mut out = [0.0; 3];
    for (i, slot) in out.iter_mut().enumerate() {
        *slot = finite(&t.raw_get::<LuaValue>(i + 1).ok()?)?;
    }
    Some(out)
}

/// The moment and view, which every native needs.
fn with_inner<R>(shared: &Shared, f: impl FnOnce(&mut Inner) -> R) -> Result<R, Fail> {
    let mut inner = shared.try_lock()?;
    Ok(f(&mut inner))
}

fn now(inner: &Inner) -> i64 {
    inner.moment.as_ref().map_or(inner.started_ms, |m| m.now_ms)
}

fn view(inner: &Inner) -> ObjectSpec {
    inner.moment.as_ref().map(|m| m.view.clone()).unwrap_or_default()
}

pub(crate) fn apply_patch(spec: &mut ObjectSpec, patch: &ObjectPatch) {
    if let Some(v) = &patch.name {
        spec.name = v.clone();
    }
    if let Some(v) = patch.shape {
        spec.shape = v;
    }
    if let Some(v) = patch.position {
        spec.position = v;
    }
    if let Some(v) = patch.rotation {
        spec.rotation = v;
    }
    if let Some(v) = patch.scale {
        spec.scale = v;
    }
    if let Some(v) = patch.color {
        spec.color = v;
    }
    if let Some(v) = patch.material {
        spec.material = v;
    }
    if let Some(v) = patch.solid {
        spec.solid = v;
    }
    if let Some(v) = patch.locked {
        spec.locked = v;
    }
    if let Some(v) = &patch.text {
        spec.text = v.clone();
    }
    if let Some(v) = patch.seat {
        spec.seat = v;
    }
    if let Some(v) = patch.water {
        spec.water = v;
    }
}

/// Records an object change: the view, the overlay and the action.
fn change(inner: &mut Inner, patch: ObjectPatch) {
    if let Some(moment) = inner.moment.as_mut() {
        apply_patch(&mut moment.view, &patch);
        inner.overlay = Some(moment.view.clone());
    }
    let object = inner.object;
    inner.actions.push(Action::Update { object, patch });
}

// ---------------------------------------------------------------------------
// self

/// `self.<key>`: a property of the object, or nil.
fn get(lua: &Lua, shared: &Shared, args: &MultiValue) -> mlua::Result<LuaValue> {
    let LuaValue::String(key) = arg(args, 0) else { return Ok(LuaValue::Nil) };
    let (id, spec) = {
        let inner = shared.try_lock()?;
        (inner.object, view(&inner))
    };
    Ok(match &*key.as_bytes() {
        b"id" => LuaValue::Integer(id as i64),
        b"name" => LuaValue::String(lua.create_string(&spec.name)?),
        b"text" => LuaValue::String(lua.create_string(&spec.text)?),
        b"position" => LuaValue::Table(convert::vec_table(lua, spec.position)?),
        b"scale" => LuaValue::Table(convert::vec_table(lua, spec.scale)?),
        b"rotation" => {
            LuaValue::Table(lua.create_sequence_from(convert::yaw_pitch_roll(spec.rotation))?)
        }
        b"color" => LuaValue::String(lua.create_string(convert::color_hex(spec.color))?),
        b"material" => LuaValue::String(lua.create_string(convert::material_name(spec.material))?),
        b"solid" => LuaValue::Boolean(spec.solid),
        b"seat" => LuaValue::Boolean(spec.seat),
        b"water" => LuaValue::Boolean(spec.water),
        _ => LuaValue::Nil,
    })
}

const SETTABLE: &str = "position, rotation, scale, color, material, solid, seat, water, name";

/// `self:set{ ... }`.
fn set(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let LuaValue::Table(table) = arg(args, 0) else {
        return Err(misuse(format!(
            "self:set expects a table of properties, like self:set{{ color = \"#ff0000\" }}, got {}",
            type_name(&arg(args, 0))
        )));
    };
    let max_name_chars = with_inner(shared, |inner| inner.facts.max_name_chars)?;
    let mut patch = ObjectPatch::default();
    let mut count = 0;
    for pair in table.pairs::<LuaValue, LuaValue>() {
        let (key, value) = pair?;
        count += 1;
        if count > 16 {
            return Err(misuse(format!("self:set: too many properties (it takes {SETTABLE})")));
        }
        let key = match &key {
            LuaValue::String(s) => String::from_utf8_lossy(&s.as_bytes()).into_owned(),
            other => {
                return Err(misuse(format!(
                    "self:set: property names must be words like color, got a {}",
                    type_name(other)
                )));
            }
        };
        match key.as_str() {
            "position" => {
                let [x, y, z] = three(&value).ok_or_else(|| {
                    misuse("self:set: position must be {x, y, z}: a table of three numbers")
                })?;
                patch.position = Some(Vec3::new(x, y, z));
            }
            "scale" => {
                let [x, y, z] = three(&value).ok_or_else(|| {
                    misuse("self:set: scale must be {x, y, z}: a table of three numbers")
                })?;
                patch.scale = Some(Vec3::new(x, y, z));
            }
            "rotation" => {
                let [yaw, pitch, roll] = three(&value).ok_or_else(|| {
                    misuse(
                        "self:set: rotation must be {yaw, pitch, roll}: three numbers in degrees",
                    )
                })?;
                patch.rotation = Some(convert::rotation(yaw, pitch, roll));
            }
            "color" => {
                let color = text_of(lua, &value)?
                    .and_then(|t| convert::parse_color(&t))
                    .ok_or_else(|| {
                        misuse("self:set: color must be a colour like \"#ff8800\" (red, green, blue in hex)")
                    })?;
                patch.color = Some(color);
            }
            "material" => {
                let material =
                    text_of(lua, &value)?.and_then(|t| convert::material(&t)).ok_or_else(|| {
                        misuse(format!("self:set: material must be one of {MATERIALS}"))
                    })?;
                patch.material = Some(material);
            }
            "solid" => match value {
                LuaValue::Boolean(b) => patch.solid = Some(b),
                _ => return Err(misuse("self:set: solid must be true or false")),
            },
            "seat" => match value {
                LuaValue::Boolean(b) => patch.seat = Some(b),
                _ => return Err(misuse("self:set: seat must be true or false")),
            },
            "water" => match value {
                LuaValue::Boolean(b) => patch.water = Some(b),
                _ => return Err(misuse("self:set: water must be true or false")),
            },
            "name" => {
                let name =
                    text_of(lua, &value)?.ok_or_else(|| misuse("self:set: name must be text"))?;
                patch.name = Some(convert::truncate(&name, max_name_chars));
            }
            "text" => {
                return Err(misuse("self:set: use self:set_text(text) for floating text"));
            }
            "shape" => return Err(misuse("self:set: a script cannot change the object's shape")),
            "locked" => return Err(misuse("self:set: a script cannot lock or unlock its object")),
            other => {
                return Err(misuse(format!(
                    "self:set: unknown property '{}' (it takes {SETTABLE})",
                    convert::truncate(other, 40)
                )));
            }
        }
    }
    if patch == ObjectPatch::default() {
        return Ok(vec![LuaValue::Boolean(true)]);
    }
    with_inner(shared, |inner| {
        let (rate, at) = (inner.limits.changes_per_second, now(inner));
        if !inner.changes.take(rate, at) {
            return vec![LuaValue::Boolean(false)];
        }
        change(inner, patch);
        vec![LuaValue::Boolean(true)]
    })
}

/// `self:set_text(text)`.
fn set_text(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let value = arg(args, 0);
    let text = match value {
        LuaValue::Nil => String::new(),
        ref v => text_of(lua, v)?
            .ok_or_else(|| misuse(format!("self:set_text expects text, got {}", type_name(v))))?,
    };
    with_inner(shared, |inner| {
        let text = convert::truncate(&text, inner.facts.max_text_chars);
        let (rate, at) = (inner.limits.changes_per_second, now(inner));
        if !inner.changes.take(rate, at) {
            return vec![LuaValue::Boolean(false)];
        }
        change(inner, ObjectPatch { text: Some(text), ..ObjectPatch::default() });
        vec![LuaValue::Boolean(true)]
    })
}

// ---------------------------------------------------------------------------
// say, timers, send, watch

fn say(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let value = arg(args, 0);
    let text = text_of(lua, &value)?
        .ok_or_else(|| misuse(format!("say expects text, got {}", type_name(&value))))?;
    with_inner(shared, |inner| {
        let text = convert::truncate(&text, inner.facts.max_chat_chars);
        let (rate, at) = (inner.limits.chats_per_second, now(inner));
        if !inner.chats.take(rate, at) {
            return vec![LuaValue::Boolean(false)];
        }
        let object = inner.object;
        inner.actions.push(Action::Say { object, text });
        vec![LuaValue::Boolean(true)]
    })
}

fn timer_name(lua: &Lua, value: &LuaValue, function: &str) -> Result<String, Fail> {
    let name = text_of(lua, value)?.ok_or_else(|| {
        misuse(format!(
            "{function} expects a name and a number of seconds, like {function}(\"close\", 5)"
        ))
    })?;
    if name.len() > MAX_TIMER_NAME_BYTES {
        return Err(misuse(format!(
            "{function}: the timer's name is too long (at most {MAX_TIMER_NAME_BYTES} bytes)"
        )));
    }
    Ok(name)
}

fn set_timer(lua: &Lua, shared: &Shared, args: &MultiValue, repeat: bool) -> Out {
    let function = if repeat { "every" } else { "timer" };
    let name = timer_name(lua, &arg(args, 0), function)?;
    let seconds = number_of(&arg(args, 1)).filter(|s| !s.is_nan()).ok_or_else(|| {
        misuse(format!(
            "{function} expects a name and a number of seconds, like {function}(\"close\", 5)"
        ))
    })?;
    with_inner(shared, |inner| {
        let seconds = seconds.max(inner.limits.min_timer_seconds);
        let ms = ((seconds * 1000.0).round() as i64).max(1);
        if !inner.timers.contains_key(&name) && inner.timers.len() >= inner.limits.max_timers {
            return Err(misuse(format!(
                "{function}: too many timers (at most {} at once; cancel one first)",
                inner.limits.max_timers
            )));
        }
        let due_ms = now(inner).saturating_add(ms);
        inner.timers.insert(name, Timer { due_ms, interval_ms: repeat.then_some(ms) });
        Ok(vec![])
    })?
}

fn timer(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    set_timer(lua, shared, args, false)
}

fn every(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    set_timer(lua, shared, args, true)
}

fn cancel(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let value = arg(args, 0);
    let name = text_of(lua, &value)?
        .ok_or_else(|| misuse("cancel expects the name of a timer, like cancel(\"close\")"))?;
    with_inner(shared, |inner| vec![LuaValue::Boolean(inner.timers.remove(&name).is_some())])
}

fn send(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    const USAGE: &str =
        "send expects an object's id or name and some text, like send(\"door\", \"open\")";
    let target = match arg(args, 0) {
        LuaValue::String(s) => Target::Name(String::from_utf8_lossy(&s.as_bytes()).into_owned()),
        ref v => match number_of(v) {
            Some(n) if n >= 1.0 && n.fract() == 0.0 && n < 9.0e15 => Target::Id(n as u64),
            _ => return Err(misuse(USAGE)),
        },
    };
    let text = text_of(lua, &arg(args, 1))?.ok_or_else(|| misuse(USAGE))?;
    with_inner(shared, |inner| {
        if inner.mail.len() >= inner.limits.max_queued_events {
            return vec![LuaValue::Boolean(false)];
        }
        let text = convert::truncate(&text, inner.facts.max_chat_chars);
        let from_name = view(inner).name;
        let mail = Mail { from: inner.object, from_name, owner: inner.owner.clone(), target, text };
        inner.mail.push(mail);
        vec![LuaValue::Boolean(true)]
    })
}

fn watch(_lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let value = arg(args, 0);
    let radius = match value {
        LuaValue::Nil => 0.0,
        ref v => number_of(v).filter(|r| !r.is_nan()).ok_or_else(|| {
            misuse("watch expects a radius in metres, like watch(5), or nothing to stop")
        })?,
    };
    with_inner(shared, |inner| {
        let max = f64::from(inner.facts.local_chat_radius);
        let radius = radius.min(max);
        inner.watch = (radius > 0.0).then_some(radius as f32);
        vec![LuaValue::Number(radius.max(0.0))]
    })
}

// ---------------------------------------------------------------------------
// store

fn store_key(lua: &Lua, value: &LuaValue, function: &str) -> Result<String, Fail> {
    match value {
        LuaValue::String(_) => Ok(text_of(lua, value)?.unwrap_or_default()),
        other => Err(misuse(format!(
            "{function} expects a key: a string, like {function}(\"count\"), got {}",
            type_name(other)
        ))),
    }
}

fn store_get(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let key = store_key(lua, &arg(args, 0), "store.get")?;
    let value = with_inner(shared, |inner| inner.store.get(&key).cloned())?;
    Ok(vec![match value {
        None => LuaValue::Nil,
        Some(Value::Bool(b)) => LuaValue::Boolean(b),
        Some(Value::Number(n)) => {
            if n.fract() == 0.0 && n.abs() < 9.0e15 {
                LuaValue::Integer(n as i64)
            } else {
                LuaValue::Number(n)
            }
        }
        Some(Value::Text(text)) => LuaValue::String(lua.create_string(text)?),
    }])
}

fn store_set(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let key = store_key(lua, &arg(args, 0), "store.set")?;
    let value = match arg(args, 1) {
        LuaValue::Nil => None,
        LuaValue::Boolean(b) => Some(Value::Bool(b)),
        LuaValue::Integer(n) => Some(Value::Number(n as f64)),
        LuaValue::Number(n) => Some(Value::Number(n)),
        LuaValue::String(s) => {
            Some(Value::Text(String::from_utf8_lossy(&s.as_bytes()).into_owned()))
        }
        other => {
            return Err(misuse(format!(
                "store.set can keep text, numbers and true/false, not a {}",
                type_name(&other)
            )));
        }
    };
    with_inner(shared, |inner| {
        let old = inner.store.get(&key).map_or(0, |v| entry_bytes(&key, v));
        let new = value.as_ref().map_or(0, |v| entry_bytes(&key, v));
        let total = inner.stored_bytes() - old + new;
        if new > old && total > inner.limits.max_stored_bytes {
            return Err(misuse(format!(
                "store.set: the store is full ({total} bytes would be kept, at most {})",
                inner.limits.max_stored_bytes
            )));
        }
        match value {
            Some(value) => {
                if inner.store.get(&key) != Some(&value) {
                    inner.store.insert(key, value);
                    inner.store_dirty = true;
                }
            }
            None => {
                if inner.store.remove(&key).is_some() {
                    inner.store_dirty = true;
                }
            }
        }
        Ok(vec![])
    })?
}

// ---------------------------------------------------------------------------
// world

fn time(_lua: &Lua, shared: &Shared, _args: &MultiValue) -> Out {
    with_inner(shared, |inner| {
        vec![LuaValue::Number(now(inner).saturating_sub(inner.started_ms) as f64 / 1000.0)]
    })
}

fn avatars(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let value = arg(args, 0);
    let (near, max) = with_inner(shared, |inner| {
        let max = inner.facts.max_observe_radius;
        let default = inner.facts.local_chat_radius;
        let Some(moment) = inner.moment.as_ref() else { return (Vec::new(), (max, default)) };
        let centre = moment.view.position;
        let mut near: Vec<_> =
            moment.avatars.iter().map(|who| (who.position.distance(centre), who.clone())).collect();
        near.sort_by(|a, b| a.0.total_cmp(&b.0).then(a.1.id.cmp(&b.1.id)));
        (near, (max, default))
    })?;
    let radius = match value {
        LuaValue::Nil => max.1,
        ref v => number_of(v)
            .filter(|r| !r.is_nan())
            .ok_or_else(|| {
                misuse("world.avatars expects a radius in metres, like world.avatars(10)")
            })?
            .min(f64::from(max.0))
            .max(0.0) as f32,
    };
    let list = lua.create_table()?;
    for (distance, who) in near.iter().filter(|(d, _)| *d <= radius) {
        let _ = distance;
        list.raw_push(convert::who_table(lua, who)?)?;
    }
    Ok(vec![LuaValue::Table(list)])
}

// ---------------------------------------------------------------------------
// Patterns

/// Counts a Rust function that may call back into Lua.
struct Nested<'a>(&'a AtomicU32);

impl<'a> Nested<'a> {
    fn enter(counter: &'a AtomicU32) -> Result<Self, Fail> {
        if counter.fetch_add(1, Ordering::Relaxed) >= MAX_NESTED_CALLS {
            counter.fetch_sub(1, Ordering::Relaxed);
            return Err(misuse("library calls nested too deeply"));
        }
        Ok(Nested(counter))
    }
}

impl Drop for Nested<'_> {
    fn drop(&mut self) {
        self.0.fetch_sub(1, Ordering::Relaxed);
    }
}

fn find(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    Ok(as_called(lua, pattern::find(lua, shared, args, true))?.into_vec())
}

fn match_(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    Ok(as_called(lua, pattern::find(lua, shared, args, false))?.into_vec())
}

fn gmatch_start(lua: &Lua, _shared: &Shared, args: &MultiValue) -> Out {
    Ok(as_called(lua, pattern::gmatch_start(lua, args))?.into_vec())
}

fn gmatch_step(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    Ok(pattern::gmatch_step(lua, shared, args)?.into_vec())
}

fn gsub(lua: &Lua, shared: &Shared, args: &MultiValue) -> Out {
    let _nested = Nested::enter(&shared.nested)?;
    let max_bytes = with_inner(shared, |inner| inner.limits.memory_bytes)?;
    match as_called(lua, pattern::gsub(lua, shared, args, max_bytes))? {
        GsubResult::Done(values) => Ok(values.into_vec()),
        GsubResult::Raised(message) => Err(Fail::Raise(message)),
    }
}

/// An argument error worded for the way the script made the call, as
/// `luaL_argerror` does: in the method form, `s:find({})`, the string is
/// not counted, so the port's `#2` is Lua's `#1`, and a bad first argument
/// is "calling 'find' on bad self".
fn as_called<T>(lua: &Lua, result: Result<T, MatchError>) -> Result<T, MatchError> {
    match result {
        Err(MatchError::Pattern(message)) if message.starts_with("bad argument #") => {
            Err(MatchError::Pattern(argument_error_as_called(lua, message)))
        }
        other => other,
    }
}

fn argument_error_as_called(lua: &Lua, message: String) -> String {
    // Level 0 is this native; level 1 is the library's Lua wrapper in
    // `sandbox.rs` (`S.find` and so on), the function the script called.
    let method = lua.inspect_stack(1, |debug| debug.names().name_what == Some("method"));
    if method != Some(true) {
        return message;
    }
    let rest = &message["bad argument #".len()..];
    let digits = rest.bytes().take_while(u8::is_ascii_digit).count();
    let Ok(n) = rest[..digits].parse::<u32>() else { return message };
    let tail = &rest[digits..];
    if n > 1 {
        return format!("bad argument #{}{tail}", n - 1);
    }
    // " to 'find' (string expected, got table)"
    match tail.strip_prefix(" to ").and_then(|t| t.split_once("' (")) {
        Some((name, detail)) => format!("calling {name}' on bad self ({detail}"),
        None => message,
    }
}

// ---------------------------------------------------------------------------
// Charges for the standard library

/// How the cost of a library call is worked out from its arguments.
#[derive(Clone, Copy)]
enum Cost {
    /// One per 8 bytes of the strings passed.
    Bytes,
    /// `string.sub(s, i, j)`: one per 8 bytes of the result.
    Sub,
    /// `string.byte(s, i, j)`, `utf8.codepoint(s, i, j)`: one per value.
    Byte,
    /// `string.rep(s, n, sep)`.
    Rep,
    /// One per argument.
    Args,
    /// `table.concat(t, sep, i, j)`.
    Concat,
    /// `table.insert(t, [pos,] v)`: the elements shifted.
    Insert,
    /// `table.remove(t, pos)`: the elements shifted.
    Remove,
    /// `table.sort(t)`: n log n.
    Sort,
    /// `table.unpack(t, i, j)`: one per value.
    Unpack,
    /// `table.move(a, f, e, t)`: one per element.
    Move,
}

const CHARGED: &[(&str, &str, Cost)] = &[
    ("string", "byte", Cost::Byte),
    ("string", "char", Cost::Args),
    ("string", "format", Cost::Bytes),
    ("string", "lower", Cost::Bytes),
    ("string", "upper", Cost::Bytes),
    ("string", "reverse", Cost::Bytes),
    ("string", "rep", Cost::Rep),
    ("string", "sub", Cost::Sub),
    ("string", "pack", Cost::Bytes),
    ("string", "unpack", Cost::Bytes),
    ("string", "packsize", Cost::Bytes),
    ("table", "concat", Cost::Concat),
    ("table", "insert", Cost::Insert),
    ("table", "remove", Cost::Remove),
    ("table", "sort", Cost::Sort),
    ("table", "unpack", Cost::Unpack),
    ("table", "move", Cost::Move),
    ("table", "pack", Cost::Args),
    ("utf8", "char", Cost::Args),
    ("utf8", "codepoint", Cost::Byte),
    ("utf8", "len", Cost::Bytes),
    ("utf8", "offset", Cost::Bytes),
    ("_G", "tonumber", Cost::Bytes),
];

fn cost_kind(code: i64) -> Option<Cost> {
    CHARGED.iter().find(|entry| entry.2 as i64 == code).map(|entry| entry.2)
}

fn len_of(value: Option<&LuaValue>) -> u64 {
    match value {
        Some(LuaValue::String(s)) => s.as_bytes().len() as u64,
        Some(LuaValue::Integer(_) | LuaValue::Number(_)) => 24,
        _ => 0,
    }
}

/// A count or index as Lua will read it: integers, floats, and numeric
/// strings (`"1e9"`, `" 0x10 "`), which Lua's own library coerces. Reading
/// them any other way lets a script hide the size of its work in a string.
/// A float is truncated, and saturates when out of range.
fn int_of(lua: &Lua, value: Option<&LuaValue>) -> Option<i64> {
    match value {
        Some(LuaValue::Integer(n)) => Some(*n),
        Some(LuaValue::Number(n)) if n.is_finite() => Some(*n as i64),
        Some(v @ LuaValue::String(_)) => {
            if let Ok(Some(n)) = lua.coerce_integer(v.clone()) {
                return Some(n);
            }
            match lua.coerce_number(v.clone()) {
                Ok(Some(n)) if n.is_finite() => Some(n as i64),
                _ => None,
            }
        }
        _ => None,
    }
}

fn raw_len(value: Option<&LuaValue>) -> i64 {
    match value {
        Some(LuaValue::Table(t)) => t.raw_len() as i64,
        _ => 0,
    }
}

/// `posrelat` for a start: 1-based, clipped to 1.
fn start_of(i: i64, len: i64) -> i64 {
    if i > 0 {
        i
    } else if i == 0 || i < -len {
        1
    } else {
        len + i + 1
    }
}

/// `posrelat` for an end: clipped to `len`.
fn end_of(j: i64, len: i64) -> i64 {
    if j > len {
        len
    } else if j >= 0 {
        j
    } else if j < -len {
        0
    } else {
        len + j + 1
    }
}

fn span(i: i64, j: i64) -> u64 {
    if j >= i { (j as i128 - i as i128 + 1).min(u64::MAX as i128) as u64 } else { 0 }
}

/// What every library call costs on top of its work: calling through the
/// engine is slower than a plain Lua instruction.
const CALL_COST: u64 = 4;

/// `call(f, code, ...)`: calls the library function `f` with the arguments
/// after `code`, charging what `code` says the call costs. Calling from Rust
/// keeps Lua's error messages tidy: a library function called from C is
/// named by its library name (`string.rep`) and given no position, so the
/// wrapper can raise the message at the script's line.
fn call(lua: &Lua, shared: &Shared, mut args: MultiValue) -> Out {
    let Some(LuaValue::Function(f)) = args.pop_front() else {
        return Err(misuse("internal: call expects a function"));
    };
    let code = int_of(lua, args.front()).unwrap_or(-1);
    args.pop_front();
    shared.budget.charge(lua, charge_cost(lua, code, &args).saturating_add(CALL_COST))?;
    let _nested = Nested::enter(&shared.nested)?;
    match f.call::<MultiValue>(args) {
        Ok(values) => Ok(values.into_vec()),
        Err(error) if shared.budget.aborted() || crate::errors::is_memory(&error) => {
            Err(Fail::Abort(error))
        }
        Err(error) => {
            let message = crate::errors::passthrough(&error);
            // A message that already has a position came from Lua code the
            // function called (a sort comparator, a metamethod): pass it on.
            if message.starts_with(crate::shared::CHUNK)
                && message[crate::shared::CHUNK.len()..].starts_with(':')
            {
                Err(Fail::Raise(message))
            } else {
                Err(Fail::Misuse(message))
            }
        }
    }
}

/// The cost of a library call with code `code` and arguments `args`.
fn charge_cost(lua: &Lua, code: i64, args: &MultiValue) -> u64 {
    let Some(kind) = cost_kind(code) else { return 1 };
    let rest: Vec<&LuaValue> = args.iter().collect();
    let at = |i: usize| rest.get(i).copied();
    let cost = match kind {
        Cost::Bytes => rest.iter().map(|v| len_of(Some(v))).sum::<u64>() / 8,
        Cost::Sub => {
            let len = len_of(at(0)) as i64;
            let i = start_of(int_of(lua, at(1)).unwrap_or(1), len);
            let j = end_of(int_of(lua, at(2)).unwrap_or(-1), len);
            span(i, j) / 8
        }
        Cost::Byte => {
            let len = len_of(at(0)) as i64;
            let i = start_of(int_of(lua, at(1)).unwrap_or(1), len);
            let j = end_of(int_of(lua, at(2)).unwrap_or(i), len);
            span(i, j)
        }
        Cost::Rep => {
            // A copy per repetition, then the bytes, which copy fast.
            let n = int_of(lua, at(1)).unwrap_or(0).max(0) as u64;
            let bytes = (len_of(at(0)) + len_of(at(2))).saturating_mul(n);
            n / 8 + bytes / 64
        }
        Cost::Args => rest.len() as u64,
        Cost::Concat => {
            let i = int_of(lua, at(2)).unwrap_or(1);
            let j = int_of(lua, at(3)).unwrap_or_else(|| raw_len(at(0)));
            let count = span(i, j);
            let sep = len_of(at(1));
            let mut bytes: u64 = 0;
            if let Some(LuaValue::Table(t)) = at(0) {
                let mut k = i;
                while k <= j && (k - i) < (1 << 20) {
                    match t.raw_get::<LuaValue>(k) {
                        Ok(
                            v @ (LuaValue::String(_) | LuaValue::Integer(_) | LuaValue::Number(_)),
                        ) => {
                            bytes += len_of(Some(&v));
                        }
                        _ => break,
                    }
                    let Some(next) = k.checked_add(1) else { break };
                    k = next;
                }
            }
            count.saturating_add(count.saturating_mul(sep).saturating_add(bytes) / 8)
        }
        Cost::Insert => {
            if rest.len() == 3 {
                let n = raw_len(at(0));
                span(int_of(lua, at(1)).unwrap_or(n + 1), n + 1)
            } else {
                1
            }
        }
        Cost::Remove => {
            let n = raw_len(at(0));
            span(int_of(lua, at(1)).unwrap_or(n), n)
        }
        Cost::Sort => {
            let n = raw_len(at(0)).max(1) as u64;
            n.saturating_mul(u64::from(64 - n.leading_zeros()))
        }
        Cost::Unpack => {
            let i = int_of(lua, at(1)).unwrap_or(1);
            let j = int_of(lua, at(2)).unwrap_or_else(|| raw_len(at(0)));
            span(i, j)
        }
        Cost::Move => {
            let f = int_of(lua, at(1)).unwrap_or(1);
            let e = int_of(lua, at(2)).unwrap_or(0);
            span(f, e)
        }
    };
    cost.saturating_add(1)
}
