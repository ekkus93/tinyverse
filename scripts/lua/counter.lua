-- Counting button
--
-- A button that counts how many times it has been pressed. The count
-- floats above the button, and every press is announced in chat with the
-- name of whoever pressed it. The count is kept with `store`, so it
-- survives the world being stopped and started again.
--
-- How to use it: put this script on a small, flat cylinder or box.
--
-- How to adapt it:
--   * Change the text in `show` and in `on_touch` to say something else.
--   * To count down instead, start `count` at, say, 10 and write
--     `count = count - 1`; then add `if count == 0 then ... end` to make
--     something happen at zero.
--   * To let a button open a door elsewhere, add `send("door", "open")`
--     to on_touch, and an on_message function to the door's script.
--
-- A few words of Lua for reading this file:
--   * Lines starting with two dashes are comments, for people only.
--   * `a or b` gives `a`, or `b` when `a` is nothing (`nil`). So
--     `store.get("count") or 0` is the saved count, or 0 the first time.
--   * `..` joins pieces of text: "Pressed " .. 3 .. " times".

-- The count saved last time, or 0 if this is the first time.
local count = store.get("count") or 0

-- Shows the count as floating text above the button.
local function show()
  if count == 1 then
    self:set_text("Pressed once")
  else
    self:set_text("Pressed " .. count .. " times")
  end
end

-- Called when an avatar touches the button.
function on_touch(who)
  count = count + 1
  store.set("count", count)
  show()
  say(who.name .. " pressed the button. That makes " .. count .. ".")
end

show()
