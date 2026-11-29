local SPEAKER = false
-- Pouring teapot (all parts share this): touch tips it to pour, then it rights itself.
-- Every part rotates about the same pivot at the spout-side foot.
local PIV = {2.37, 0.83}            -- pivot x, y (z is unchanged)
local ANGLES = {-12, -25, -38, -38, -38, -38, -25, -12, 0}
if store.get("bx") == nil then
  local p, r = self.position, self.rotation
  store.set("bx", p[1]); store.set("by", p[2]); store.set("bz", p[3])
  store.set("yaw", r[1]); store.set("pitch", r[2]); store.set("roll", r[3])
end
local B = {store.get("bx"), store.get("by"), store.get("bz")}
local R = {store.get("yaw"), store.get("pitch"), store.get("roll")}
local step, busy = 0, false

local function pose(a)
  local r = math.rad(a)
  local dx, dy = B[1] - PIV[1], B[2] - PIV[2]
  local x = PIV[1] + dx * math.cos(r) - dy * math.sin(r)
  local y = PIV[2] + dx * math.sin(r) + dy * math.cos(r)
  self:set{position = {x, y, B[3]}, rotation = {R[1], R[2], R[3] + a}}
end

local function pour()
  if busy then return end
  busy = true
  step = 0
  every("tip", 0.2)
  if SPEAKER then
    say('"The Dormouse is asleep again," said the Hatter, and he poured a little hot tea upon its nose.')
    timer("wake", 0.8)
  end
end

function on_start() pose(0) end

function on_touch(who)
  send("Pouring teapot", "pour")
  pour()
end

function on_message(from, text)
  if text == "pour" then pour() end
end

function on_timer(name)
  if name == "tip" then
    step = step + 1
    pose(ANGLES[step] or 0)
    if step >= #ANGLES then cancel("tip"); busy = false end
  elseif name == "wake" then
    send("Dormouse", "wake")
  end
end
