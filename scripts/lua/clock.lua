-- Clock sign
--
-- A sign that shows how long the world has been running, as floating text
-- above it, like "Running 1:05:09" (one hour, five minutes, nine
-- seconds). It updates itself every second.
--
-- How to use it: put this script on a flat box or a post where people
-- will see it, in a square or by a door.
--
-- How to adapt it:
--   * LABEL is the text in front of the time.
--   * Change `show` to write the time another way, for example only the
--     minutes: self:set_text(LABEL .. minutes .. " minutes").
--
-- A few words of Lua for reading this file:
--   * Lines starting with two dashes are comments, for people only.
--   * `..` joins two pieces of text: "a" .. "b" is "ab". Numbers joined to
--     text become text.
--   * `//` divides and throws away what is left over: 125 // 60 is 2.
--     `%` gives what is left over: 125 % 60 is 5.

local LABEL = "Running "

-- Writes a number with at least two digits: 5 becomes "05".
local function two_digits(n)
  return string.format("%02d", n)
end

-- Puts the current running time above the sign.
local function show()
  -- world.time() is the number of seconds since the world started.
  -- math.floor drops the fraction of a second.
  local seconds = math.floor(world.time())
  local hours = seconds // 3600
  local minutes = (seconds // 60) % 60
  seconds = seconds % 60
  self:set_text(LABEL .. hours .. ":" .. two_digits(minutes) .. ":" .. two_digits(seconds))
end

-- Called when a timer runs out. The timer "tick" set below with `every`
-- runs out once every second, again and again.
function on_timer(name)
  if name == "tick" then
    show()
  end
end

show()
every("tick", 1)
