-- Button that opens a door
--
-- Press (touch) the button and it sends "open" to the door, which slides
-- open for a few seconds. The button says who pressed it.
--
-- The door must have the same owner as the button: `send` only reaches
-- objects of the same owner. DOOR is the door's object id; a name such as
-- "door" works too, and then reaches every door of that owner.

local DOOR = {{DOOR_ID}}
local LABEL = "Press to open the door"

self:set_text(LABEL)

function on_touch(who)
  send(DOOR, "open")
  say(who.name .. " pressed the button.")
  self:set_text("Opening...")
  timer("reset", 2)
end

function on_timer(name)
  if name == "reset" then self:set_text(LABEL) end
end
