-- "EAT ME" cake: touch it and it opens out like the largest telescope that ever was,
-- then goes back to its proper size a few seconds later.
local FOOT = 0.76                    -- top of the glass table
local BIG = 3
if store.get("sx") == nil then
  local s = self.scale
  store.set("sx", s[1]); store.set("sy", s[2]); store.set("sz", s[3])
end
local S = {store.get("sx"), store.get("sy"), store.get("sz")}
local big = false

local function size(f)
  local p = self.position
  self:set{position = {p[1], FOOT + S[2] * f / 2, p[3]}, scale = {S[1] * f, S[2] * f, S[3] * f}}
end

function on_start() size(1) end

function on_touch(who)
  if big then return end
  big = true
  size(1.8)
  timer("bigger", 0.25)
  timer("back", 5)
  say('"Now I\'m opening out like the largest telescope that ever was! Good-bye, feet!"')
end

function on_timer(name)
  if name == "bigger" then
    size(BIG)
  elseif name == "back" then
    size(1.8)
    timer("done", 0.25)
  elseif name == "done" then
    size(1)
    big = false
    say('"Curiouser and curiouser!" cried Alice (she was so much surprised, that for the moment she quite forgot how to speak good English).')
  end
end
