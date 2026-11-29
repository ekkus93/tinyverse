-- "Move one place on!" bell: rings, and every teacup hops one place along.
local busy = false
local swings = {18, -18, 12, -12, 0}
local step = 0

function on_touch(who)
  if busy then return end
  busy = true
  say('"I want a clean cup," interrupted the Hatter: "let\'s all move one place on."')
  send("teacup", "move")
  step = 0
  every("swing", 0.15)
  timer("after", 1.5)
end

function on_timer(name)
  if name == "swing" then
    step = step + 1
    self:set{rotation = {0, 0, swings[step] or 0}}
    if step >= #swings then cancel("swing") end
  elseif name == "after" then
    say("He moved on as he spoke, and the March Hare moved into the Dormouse's place. The Hatter was the only one who got any advantage from the change.")
    busy = false
  end
end
