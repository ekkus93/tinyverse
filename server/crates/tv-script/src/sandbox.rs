//! Building one script's Lua state: the safe libraries, the script API, the
//! instruction hook and the memory limit.

use std::sync::Arc;

use mlua::chunk::ChunkMode;
use mlua::{Lua, LuaOptions, StdLib, Table, Value as LuaValue};

use crate::natives;
use crate::shared::Shared;

/// The globals a script can see. Everything else the libraries define is
/// removed.
const GLOBALS: &[&str] = &[
    "_G",
    "_VERSION",
    "assert",
    "error",
    "getmetatable",
    "ipairs",
    "next",
    "pairs",
    "pcall",
    "rawequal",
    "rawget",
    "rawlen",
    "rawset",
    "select",
    "setmetatable",
    "tonumber",
    "tostring",
    "type",
    "xpcall",
    "print",
    "string",
    "table",
    "math",
    "utf8",
    // The script API.
    "self",
    "say",
    "timer",
    "every",
    "cancel",
    "send",
    "watch",
    "store",
    "world",
];

/// Runs once in each new state, before the script, with the native
/// functions and the global table. Wraps the natives so that a mistake is
/// an error at the script's line, puts the charges on the library functions
/// that do a lot of work per call, and builds `self`, `store` and `world`.
/// Returns the original library tables, which Lua uses to name functions in
/// error messages.
const PRELUDE: &str = r##"
local N, G = ...
local error, type, rawget, rawequal, select, tostring, next, ipairs =
  error, type, rawget, rawequal, select, tostring, next, ipairs
local raw_setmetatable = setmetatable
local call = N.call

local function copy(t)
  local c = {}
  for k, v in next, t do c[k] = v end
  return c
end
local loaded = {
  _G = copy(G), string = copy(string), table = copy(table), math = copy(math), utf8 = copy(utf8),
}

-- true and results; false and a message (an error at the caller's line);
-- nil and a message (an error raised again as it is).
local function finish(ok, ...)
  if ok then return ... end
  if ok == false then error((...), 2) end
  error((...), 0)
end

for _, spec in ipairs(N.charged) do
  local lib, name, code = G[spec[1]], spec[2], spec[3]
  local f = lib[name]
  lib[name] = function(...) return finish(call(f, code, ...)) end
end

local S = string
local find, match, gsub = N.find, N.match, N.gsub
S.find = function(...) return finish(find(...)) end
S.match = function(...) return finish(match(...)) end
S.gsub = function(...) return finish(gsub(...)) end
local gmatch_start, gmatch_step = N.gmatch_start, N.gmatch_step
S.gmatch = function(...)
  local ok, s, p, pos = gmatch_start(...)
  if not ok then error(s, 2) end
  local last = -1
  local function step(fine, np, nl, ...)
    if not fine then
      if fine == false then error(np, 2) end
      error(np, 0)
    end
    pos, last = np, nl
    return ...
  end
  return function() return step(gmatch_step(s, p, pos, last)) end
end
S.dump = nil

G.setmetatable = function(t, mt)
  if type(mt) == "table" and rawget(mt, "__gc") ~= nil then
    error("setmetatable: __gc is not available in scripts", 2)
  end
  return finish(call(raw_setmetatable, 0, t, mt))
end

-- When the budget runs out, the error is raised inside the instruction
-- hook, and Lua calls a message handler from there with hooks switched off:
-- after an abort, the script's handler is not called at all.
local raw_xpcall, aborted = xpcall, N.aborted
G.xpcall = function(f, handler, ...)
  if type(handler) ~= "function" then
    error("bad argument #2 to 'xpcall' (function expected, got " .. type(handler) .. ")", 2)
  end
  return raw_xpcall(f, function(...)
    if aborted() then return ... end
    return handler(...)
  end, ...)
end

local randomseed = math.randomseed
local seed1, seed2 = N.seed[1], N.seed[2]
randomseed(seed1, seed2)
math.randomseed = function(...)
  if select("#", ...) == 0 then return randomseed(seed1, seed2) end
  return finish(call(randomseed, 0, ...))
end

G.print = function() end

local this = {}
local methods = {}
function methods.set(s, t)
  if not rawequal(s, this) then error("write self:set{ ... }, with a colon", 2) end
  return finish(N.set(t))
end
function methods.set_text(s, text)
  if not rawequal(s, this) then error("write self:set_text(text), with a colon", 2) end
  return finish(N.set_text(text))
end
local get = N.get
raw_setmetatable(this, {
  __index = function(_, key)
    local m = rawget(methods, key)
    if m ~= nil then return m end
    return get(key)
  end,
  __newindex = function(_, key)
    local k = tostring(key)
    error("self." .. k .. " cannot be assigned: change it with self:set{ " .. k .. " = ... }", 2)
  end,
  __metatable = false,
})
G.self = this

local function api(f) return function(...) return finish(f(...)) end end
G.say = api(N.say)
G.timer = api(N.timer)
G.every = api(N.every)
G.cancel = api(N.cancel)
G.send = api(N.send)
G.watch = api(N.watch)
G.store = { get = api(N.store_get), set = api(N.store_set) }
G.world = { name = N.world_name, time = api(N.time), avatars = api(N.avatars) }

return loaded
"##;

/// A fresh sandboxed state for one script, with its memory limit and hook
/// in place.
pub(crate) fn new_state(shared: &Arc<Shared>, world_name: &str) -> mlua::Result<Lua> {
    let libs = StdLib::STRING | StdLib::TABLE | StdLib::MATH | StdLib::UTF8;
    let lua = Lua::new_with(libs, LuaOptions::default())?;
    lua.set_app_data(shared.clone());

    let (instructions, memory) = {
        let inner = shared.lock();
        (inner.limits.instructions_per_event, inner.limits.memory_bytes)
    };

    let natives = natives::natives(&lua, shared, world_name)?;
    let globals = lua.globals();
    // Without debug information, so that an error a library function raises
    // through one of the prelude's wrappers names no line of the prelude:
    // the message then carries no position, and the line is found in the
    // user's source instead.
    let compiled =
        lua.load(PRELUDE).set_name("=engine").set_mode(ChunkMode::Text).into_function()?;
    let stripped = compiled.dump(true);
    let prelude =
        lua.load(&stripped[..]).set_name("=engine").set_mode(ChunkMode::Binary).into_function()?;
    let loaded: Table = prelude.call((natives, globals.clone()))?;
    lua.set_named_registry_value("_LOADED", loaded)?;

    let names: Vec<LuaValue> = globals
        .pairs::<LuaValue, LuaValue>()
        .map(|p| p.map(|(k, _)| k))
        .collect::<mlua::Result<_>>()?;
    for name in names {
        let keep = match &name {
            LuaValue::String(s) => GLOBALS.iter().any(|g| g.as_bytes() == &*s.as_bytes()),
            _ => false,
        };
        if !keep {
            globals.raw_set(name, LuaValue::Nil)?;
        }
    }

    shared.install_hook(&lua, instructions)?;
    shared.end();
    lua.set_memory_limit(memory)?;
    Ok(lua)
}
