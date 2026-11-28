-- Door
--
-- Touch the door and it slides aside so that you can walk through it.
-- Five seconds later it slides back and closes by itself. Touching an open
-- door closes it at once.
--
-- How to use it: put this script on a box shaped like a door (for example
-- 1 m wide, 2 m high and 0.1 m thick).
--
-- How to adapt it:
--   * SLIDE says how far the door moves when it opens, in metres along
--     x, y and z. {1, 0, 0} moves it one metre along x; {0, 2, 0} would
--     lift it two metres instead, like a portcullis.
--   * OPEN_SECONDS is how long the door stays open.
--
-- A few words of Lua for reading this file:
--   * Lines starting with two dashes, like this one, are comments: notes
--     for people, which the computer skips.
--   * `local name = value` makes a variable, a named box that holds a value.
--   * {1, 0, 0} is a table: here, a list of three numbers. `p[1]` is the
--     first number in the list `p`, `p[2]` the second, and so on.
--   * `function on_touch(who) ... end` defines what happens when someone
--     touches the object. The world calls it for you.

local SLIDE = {1, 0, 0}
local OPEN_SECONDS = 5

-- Remember where the door stands when it is shut. `self` is the object
-- this script belongs to; `self.position` is its centre as {x, y, z}.
local closed_at = self.position

-- `store` keeps values even when the world is stopped and started again.
-- If the world stopped while the door was open, the door is still standing
-- aside, so the closed position is one SLIDE back from here.
if store.get("open") then
  closed_at = {
    closed_at[1] - SLIDE[1],
    closed_at[2] - SLIDE[2],
    closed_at[3] - SLIDE[3],
  }
end

local is_open = false

local function open()
  is_open = true
  store.set("open", true)
  local p = closed_at
  -- Move aside and stop being solid, so that avatars can pass.
  self:set{
    position = { p[1] + SLIDE[1], p[2] + SLIDE[2], p[3] + SLIDE[3] },
    solid = false,
  }
  -- Ask for on_timer("close") to be called in OPEN_SECONDS seconds.
  timer("close", OPEN_SECONDS)
end

local function close()
  is_open = false
  store.set("open", false)
  self:set{ position = closed_at, solid = true }
  -- If the door was closed by hand, the timer is no longer needed.
  cancel("close")
end

-- Called when an avatar touches the door. `who` says who it was:
-- who.name, who.id, who.kind ("human" or "agent") and who.position.
function on_touch(who)
  if is_open then
    close()
  else
    open()
  end
end

-- Called when a timer set with timer(...) runs out. `name` is the name
-- that was given to timer.
function on_timer(name)
  if name == "close" then
    close()
  end
end

-- Start closed: this also puts a door that was left open back in place.
close()
