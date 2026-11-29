local SPEAKER = false
-- "DRINK ME" bottle (all parts share this): touch it and it shuts up like a telescope,
-- then grows back to its proper size a few seconds later.
local PIV = {1.58, 0.76, -3.3}      -- the bottle's foot on the glass table
local SMALL = 0.35
if store.get("px") == nil then
  local p, s = self.position, self.scale
  store.set("px", p[1]); store.set("py", p[2]); store.set("pz", p[3])
  store.set("sx", s[1]); store.set("sy", s[2]); store.set("sz", s[3])
end
local P = {store.get("px"), store.get("py"), store.get("pz")}
local S = {store.get("sx"), store.get("sy"), store.get("sz")}
local small = false

local function size(f)
  local pos = {}
  for k = 1, 3 do pos[k] = PIV[k] + (P[k] - PIV[k]) * f end
  self:set{position = pos, scale = {S[1] * f, S[2] * f, S[3] * f}}
end

local function shrink()
  if small then return end
  small = true
  size(0.7)
  timer("smaller", 0.25)
  timer("grow", 5)
end

function on_start() size(1) end

function on_touch(who)
  send("Drink Me bottle", "shrink")
  shrink()
end

function on_message(from, text)
  if text == "shrink" then shrink() end
end

function on_timer(name)
  if name == "smaller" then
    size(SMALL)
  elseif name == "grow" then
    size(0.7)
    timer("full", 0.25)
  elseif name == "full" then
    size(1)
    small = false
  end
end
