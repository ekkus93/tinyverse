-- Door that a button can open
--
-- Touch the door, or press a button that sends it "open", and it slides
-- aside so that you can walk through it. Five seconds later it slides back
-- and closes by itself. Touching an open door closes it at once.
--
-- The button must have the same owner as the door: `send` only reaches
-- objects of the same owner.
--
-- How to adapt it:
--   * SLIDE says how far the door moves when it opens, in metres along
--     x, y and z. {0, 2, 0} would lift it instead, like a portcullis.
--   * OPEN_SECONDS is how long the door stays open.

local SLIDE = {1, 0, 0}
local OPEN_SECONDS = 5

-- Where the door stands when it is shut. If the world stopped while the
-- door was open, it is still standing aside, one SLIDE from there.
local closed_at = self.position
if store.get("open") then
  closed_at = { closed_at[1] - SLIDE[1], closed_at[2] - SLIDE[2], closed_at[3] - SLIDE[3] }
end

local is_open = false

local function open()
  is_open = true
  store.set("open", true)
  local p = closed_at
  -- Move aside and stop being solid, so that avatars can pass.
  self:set{ position = { p[1] + SLIDE[1], p[2] + SLIDE[2], p[3] + SLIDE[3] }, solid = false }
  timer("close", OPEN_SECONDS)
end

local function close()
  is_open = false
  store.set("open", false)
  self:set{ position = closed_at, solid = true }
  cancel("close")
end

function on_touch(who)
  if is_open then close() else open() end
end

-- Called when another object of the same owner sends this door a message.
function on_message(from, text)
  if text == "open" then
    if is_open then
      timer("close", OPEN_SECONDS)  -- already open: stay open a little longer
    else
      open()
    end
  end
end

function on_timer(name)
  if name == "close" then close() end
end

-- Start closed: this also puts a door that was left open back in place.
close()
