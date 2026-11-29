-- The Hatter's watch: tells the day of the month (always wrong), never the hour.
-- Touch it and the Hatter dips it into his cup of tea.
local days = {"1st","2nd","3rd","5th","6th","7th","9th","11th","13th","17th","22nd","29th","31st","32nd"}
if store.get("hx") == nil then
  local p = self.position
  store.set("hx", p[1]); store.set("hy", p[2]); store.set("hz", p[3])
end
local home = {store.get("hx"), store.get("hy"), store.get("hz")}
local CUP = {3.0, 1.0, 1.2}   -- just above the Hatter's teacup
local dipping = false

local function show()
  local d = days[math.random(#days)]
  self:set_text("Day of the month: the " .. d .. "\n(two days wrong)")
end

function on_start()
  self:set{position = home}
  show()
  every("tick", 30)
end

function on_touch(who)
  if dipping then return end
  dipping = true
  say('"Two days wrong!" sighed the Hatter. "I told you butter wouldn\'t suit the works!"')
  self:set{position = {CUP[1], CUP[2] + 0.12, CUP[3]}}
  timer("dip", 0.6)
end

function on_timer(name)
  if name == "tick" then
    if not dipping then show() end
  elseif name == "dip" then
    self:set{position = {CUP[1], CUP[2] - 0.04, CUP[3]}}
    self:set_text("*splash*")
    timer("lift", 0.9)
  elseif name == "lift" then
    self:set{position = {CUP[1], CUP[2] + 0.12, CUP[3]}}
    say("He dipped it into his cup of tea, and looked at it again.")
    timer("home", 0.9)
  elseif name == "home" then
    self:set{position = home}
    show()
    say('"It was the BEST butter," the March Hare meekly replied.')
    dipping = false
  end
end
