-- Lamp
--
-- Touch the lamp to switch it on, touch it again to switch it off. When it
-- is on it glows in a warm, bright colour; when it is off it is a dull,
-- dark one. The lamp remembers whether it was on, even when the world is
-- stopped and started again.
--
-- How to use it: put this script on a sphere or a small box.
--
-- How to adapt it:
--   * ON_COLOR and OFF_COLOR are colours written as "#rrggbb": two hex
--     digits (00 to ff) each for red, green and blue. "#ff0000" is red,
--     "#00ff00" green, "#ffffff" white, "#000000" black.
--   * ON_MATERIAL and OFF_MATERIAL are surfaces: "matte", "glossy",
--     "metal", "glass" or "emissive" (which glows).
--
-- A few words of Lua for reading this file:
--   * Lines starting with two dashes are comments, for people only.
--   * `true` and `false` are the two answers to a yes-or-no question.
--     `not on` turns one into the other.
--   * `if ... then ... else ... end` does one thing or the other.

local ON_COLOR = "#ffd27f"
local ON_MATERIAL = "emissive"
local OFF_COLOR = "#4a4030"
local OFF_MATERIAL = "matte"

-- `store.get` gives back a value saved earlier with `store.set`, or `nil`
-- (nothing) the very first time. `== true` turns "nothing" into false.
local on = store.get("on") == true

-- Makes the lamp look the way `on` says.
local function show()
  if on then
    self:set{ color = ON_COLOR, material = ON_MATERIAL }
  else
    self:set{ color = OFF_COLOR, material = OFF_MATERIAL }
  end
end

-- Called when an avatar touches the lamp.
function on_touch(who)
  on = not on
  store.set("on", on)
  show()
end

-- Look right from the start.
show()
