local SPEAKER, EYE = true, false
-- Dormouse (head group): asleep; touch, a pour of tea or "dormouse"/"wake"/"treacle" in chat
-- wakes it for a moment: the head lifts, eyes open, it mumbles, nods and drops off again.
local LIFT, BACK = 0.07, 0.05
local lines = {
  '"Twinkle, twinkle, little bat! How I wonder what you\'re at!" ... "Twinkle, twinkle, twinkle, twinkle..."',
  '"I wasn\'t asleep," it said in a hoarse, feeble voice: "I heard every word you fellows were saying."',
  '"Once upon a time there were three little sisters... and they lived at the bottom of a well..."',
  '"It was a treacle-well." ... "They were in the well, well in."',
  '"...everything that begins with an M, such as mouse-traps, and the moon, and memory, and muchness..."',
  '"You might just as well say that \'I breathe when I sleep\' is the same thing as \'I sleep when I breathe\'!"',
}
if store.get("px") == nil then
  local p, s = self.position, self.scale
  store.set("px", p[1]); store.set("py", p[2]); store.set("pz", p[3])
  store.set("sx", s[1]); store.set("sy", s[2]); store.set("sz", s[3])
end
local P = {store.get("px"), store.get("py"), store.get("pz")}
local S = {store.get("sx"), store.get("sy"), store.get("sz")}
local awake = false
local n = store.get("n") or 0

local function pose(f)
  local s = S
  if EYE then s = {S[1] * (1 - 0.3 * f), S[2] + (0.045 - S[2]) * f, S[3]} end
  self:set{position = {P[1], P[2] + LIFT * f, P[3] + BACK * f}, scale = s}
end

local function wake()
  if awake then return end
  awake = true
  pose(1)
  if SPEAKER then
    n = n % #lines + 1
    store.set("n", n)
    say(lines[n])
    self:set_text("*yawn*")
  end
  timer("nod", 2.5)
end

function on_start()
  pose(0)
  if SPEAKER then self:set_text("Zzz...") end
end

function on_touch(who)
  send("Dormouse", "wake")
  wake()
end

function on_message(from, text)
  if text == "wake" then wake() end
end

function on_chat(who, text)
  local t = string.lower(text)
  if t:find("dormouse") or t:find("wake") or t:find("treacle") then wake() end
end

function on_timer(name)
  if name == "nod" then
    pose(0.35); timer("up", 0.5)
  elseif name == "up" then
    pose(1); timer("sleep", 1.8)
  elseif name == "sleep" then
    pose(0)
    awake = false
    if SPEAKER then self:set_text("Zzz...") end
  end
end
