//! The Lua API reference that the `script_help` tool returns, so a model can
//! write object scripts without the repository. Keep it in step with
//! `docs/AGENT_API.md` (section "Object scripts") and with what the engine in
//! `tv-script` really does.

/// A compact reference to the script API, as plain text.
pub const LUA_API: &str = r##"TINYVERSE OBJECT SCRIPTS (Lua 5.4, run on the server)

An object can carry one script. Give it one with set_script (the whole source
each time; saving again restarts it), read it with get_script, remove it with
remove_script. You may script objects you may edit. The script runs as the
object's owner and can only change its own object. Its top level runs once
when it is saved and whenever the world starts; then the world calls the
on_* functions it defines.

EVENTS (define any of these as global functions)
  on_start()               once, right after the top level ran
  on_touch(who)            an avatar touched the object (touch_object, or a click).
                           Only objects whose script defines on_touch can be touched.
  on_chat(who, text)       an avatar said `text` in LOCAL chat within the local chat
                           radius (20 m) of the object. World chat and lines spoken
                           by objects are not heard.
  on_timer(name)           a timer set with timer() or every() fired
  on_message(from, text)   another script of the same owner called send(); `from`
                           is {id = <object id>, name = <object name>}
  on_enter(who), on_leave(who)
                           an avatar came within / went out of the radius given to watch()
  on_sit(who)              an avatar sat down on the object (it must be a seat:
                           self.seat is true; see sit_on)
  on_stand(who)            an avatar got up from it: stand_up, moving off, sitting
                           elsewhere, leaving the world, or the object no longer being
                           a seat. (Not when the object itself is deleted.)
  `who` is a table: who.id (avatar id), who.name, who.kind ("human" or "agent"),
  who.position ({x, y, z}), and who.seated_on: the id of the seat the avatar sits
  on, or nil when standing (in on_sit it is the object's own id, in on_stand nil).

THE OBJECT: self
  Read:  self.id, self.name, self.text (floating text), self.position {x, y, z},
         self.rotation {yaw, pitch, roll} in degrees, self.scale {x, y, z},
         self.color "#rrggbb" (or "#rrggbbaa" if not opaque), self.material
         ("matte", "glossy", "metal", "glass", "emissive"), self.solid (boolean),
         self.seat (boolean: avatars can sit on it), self.water (boolean:
         avatars swim in it).
         Vectors are lists: p[1] is x, p[2] is y, p[3] is z. Assigning
         self.x = ... is an error.
  self:set{ position = {x,y,z}, rotation = {yaw,pitch,roll}, scale = {x,y,z},
            color = "#ff8800", material = "glass", solid = false, seat = true,
            water = true, name = "gate" }
         Rotation is Unity's: yaw about y, pitch about x, roll about z.
         Colours may be "#rrggbb" or "#rrggbbaa".
         Change any of these (all at once is one change). Returns true, or
         false when over the rate limit (then nothing changes). shape and
         locked cannot be changed; text goes through set_text. Name is cut to
         64 characters. Use a colon: self:set{...}, not self.set{...}.
  self:set_text(text)      floating text above the object, cut to 100 characters;
                           "" or nil removes it. Returns true, or false when over the rate.
  Whoever sits on the object moves with it when it moves or turns, and stands
  up if seat is set to false. Setting water drains (false) or fills (true) a
  pool: avatars in it stop or start swimming.
  Within one event the script sees its own changes at once (self.position is
  the new position right after self:set{position = ...}).
  The world still checks every change like an edit by the owner (bounds, sizes
  0.01..64 m, no control characters in text but line breaks); a refused change
  does not stop the script, and get_script shows it as "the world refused".

ACTIONS
  say(text)                speak in local chat as the object (others see the object's
                           name, marked as a script). Cut to 500 characters. Returns
                           true, or false when over the rate. Text that is empty
                           once trimmed is not said.
  timer(name, seconds)     call on_timer(name) once after `seconds`. Setting a timer
                           with a name already in use replaces it.
  every(name, seconds)     call on_timer(name) every `seconds` until cancelled.
  cancel(name)             stop a timer; returns true if there was one.
                           Delays shorter than 0.1 s are raised to 0.1 s. A late
                           repeating timer fires once, not in a burst.
  send(target, text)       message another object OF THE SAME OWNER, by id (number)
                           or by name (every object of that owner with that name);
                           delivered on the next tick (1/20 s) to its on_message.
                           Not to itself. Returns true, or false if more than 32
                           messages are waiting.
  watch(radius)            report avatars coming within `radius` metres (at most the
                           local chat radius, 20 m) through on_enter/on_leave; watch(0)
                           or watch() stops. Returns the radius in use.
  store.get(key)           a value kept with store.set, or nil
  store.set(key, value)    keep a string, number or boolean across world restarts
                           (nil deletes). 4096 bytes per object in all (key length +
                           value length; a number counts 8, a boolean 1). Replacing
                           the script keeps the store; remove_script deletes it.
  world.avatars(radius)    list of `who` tables within radius metres (default 20,
                           at most 100), nearest first
  world.time()             seconds since the world started (a float)
  world.name               the world's name
  print(...)               does nothing

LIBRARIES
  Available: string, table, math, utf8 and the base functions assert, error,
  getmetatable, ipairs, next, pairs, pcall, rawequal, rawget, rawlen, rawset,
  select, setmetatable, tonumber, tostring, type, xpcall, _G, _VERSION.
  math.random is seeded per object (math.randomseed() without arguments resets
  to that seed, not the clock).
  Not available: io, os, debug, package, require, load, loadstring, dofile,
  loadfile, collectgarbage, coroutine, string.dump, warn; metatables with __gc;
  to-be-closed variables (local x <close>). There is no clock or file or network
  access, and a script cannot create or delete objects or move avatars.

LIMITS
  Source               16 KB (16384 bytes)
  Work per event       100,000 Lua instructions (big string work counts more);
                       then the event is cut short
  Memory               1 MB per script; then the event is cut short
  Strikes              3 events cut short IN A ROW stop the script (FAILED);
                       a top level cut short fails it at once
  Waiting events       32 per script; more are dropped. At most 4 run per tick.
  Object changes       10 per second (self:set and self:set_text): beyond that
                       they return false and do nothing
  Chat                 2 lines per second: beyond that say returns false
  Timers               16 at once: a 17th is an ERROR (names up to 256 bytes)
  Store                4096 bytes: going over is an ERROR
  Scripted objects     200 per world
  Any runtime error (a bad argument to an API function, indexing nil, error())
  stops the script at once: state FAILED, with the message (cut to 300
  characters) and line, until it is saved again. A script that does not
  compile is stored anyway and reported FAILED. Use pcall around code that may
  fail; it cannot catch running out of instructions or memory.

EXAMPLE: a door that opens when touched and closes after 5 s
  local closed_at = self.position
  local open = false
  local function set_open(value)
    open = value
    local p = closed_at
    if open then p = {p[1] + 1, p[2], p[3]} end
    self:set{ position = p, solid = not open }
  end
  function on_touch(who)
    set_open(not open)
    if open then timer("close", 5) else cancel("close") end
  end
  function on_timer(name)
    if name == "close" then set_open(false) end
  end

EXAMPLE: a chair that greets whoever sits on it
  function on_sit(who) say("Make yourself at home, " .. who.name) end
  function on_stand(who) say("Come back soon") end

EXAMPLE: a button that opens the object named "door" of the same owner
  function on_touch(who)
    send("door", "open")
    say(who.name .. " pressed the button")
  end
  -- and in the door's script:
  function on_message(from, text)
    if text == "open" and not open then set_open(true) timer("close", 5) end
  end
"##;
