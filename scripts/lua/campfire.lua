-- Campfire
--
-- A campfire that says hello to people who come and sit by it. When
-- someone comes within a few metres, the fire greets them by name. It
-- greets each person at most once a minute, so walking around the fire
-- does not make it chatter.
--
-- How to use it: put this script on the fire (a cone or a small pile of
-- boxes, with an "emissive" orange colour looks the part).
--
-- How to adapt it:
--   * RADIUS is how close, in metres, someone must come to be greeted.
--   * QUIET_SECONDS is how long the fire waits before it greets the same
--     person again.
--   * GREETINGS are the lines it says; it picks one at random. `%s` in a
--     line is replaced by the person's name.
--
-- A few words of Lua for reading this file:
--   * Lines starting with two dashes are comments, for people only.
--   * {"a", "b"} is a list; `#list` is how many things are in it.
--   * {} on its own is an empty table. A table can also work like a
--     notebook with names on its pages: `seen[name] = 5` writes 5 on the
--     page for `name`, and `seen[name]` reads it back (`nil`, nothing, if
--     that page is empty).

local RADIUS = 4
local QUIET_SECONDS = 60
local GREETINGS = {
  "Welcome to the fire, %s!",
  "Come and warm yourself, %s.",
  "Ah, %s. Pull up a log and sit down.",
}

-- When we last greeted each person, by name, in seconds of world time.
local last_greeted = {}

-- Ask to be told when avatars come within RADIUS metres of the fire
-- (on_enter) and when they go away again (on_leave).
watch(RADIUS)

-- Called when an avatar comes within RADIUS metres.
function on_enter(who)
  local now = world.time()
  local last = last_greeted[who.name]
  if last == nil or now - last >= QUIET_SECONDS then
    last_greeted[who.name] = now
    -- math.random(n) picks a whole number from 1 to n.
    local line = GREETINGS[math.random(#GREETINGS)]
    -- string.format puts the name where the line has %s.
    say(string.format(line, who.name))
  end
end
