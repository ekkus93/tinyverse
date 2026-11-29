-- The Hatter's hat: touch for his next line; he also answers riddles, time and hair in chat.
local lines = {
  '"Why is a raven like a writing-desk?"',
  '"Your hair wants cutting," said the Hatter.',
  '"Have you guessed the riddle yet?" the Hatter said, turning to Alice again.',
  '"It\'s always six o\'clock now. It\'s always tea-time, and we\'ve no time to wash the things between whiles."',
  '"Twinkle, twinkle, little bat! How I wonder what you\'re at!"',
  '"If you knew Time as well as I do, you wouldn\'t talk about wasting IT. It\'s HIM."',
  '"You mean you can\'t take LESS," said the Hatter: "it\'s very easy to take MORE than nothing."',
  '"I haven\'t the slightest idea," said the Hatter.',
}
local i = store.get("i") or 0
local by = store.get("by")
if by == nil then by = self.position[2]; store.set("by", by) end
local last = -100

local function at(y)
  local p = self.position
  self:set{position = {p[1], y, p[3]}}
end

local function tip_hat()
  at(by + 0.12)
  timer("down", 0.8)
end

function on_start() at(by) end

function on_touch(who)
  i = i % #lines + 1
  store.set("i", i)
  say(lines[i])
  tip_hat()
end

local function has(t, word)
  return string.find(t, "%f[%a]" .. word) ~= nil
end

function on_chat(who, text)
  if world.time() - last < 4 then return end
  local t = string.lower(text)
  local reply
  if has(t, "riddle") or has(t, "raven") or has(t, "writing") then
    reply = '"Why is a raven like a writing-desk?" asked the Hatter.'
    timer("giveup", 6)
  elseif has(t, "time") or has(t, "o'clock") or has(t, "clock") then
    reply = '"If you knew Time as well as I do," said the Hatter, "you wouldn\'t talk about wasting IT. It\'s HIM." ... "It\'s always six o\'clock now."'
  elseif has(t, "hair") then
    reply = '"Your hair wants cutting," said the Hatter.'
  elseif has(t, "hatter") or has(t, "hat") then
    reply = '"I keep them to sell," the Hatter added as an explanation; "I\'ve none of my own. I\'m a hatter."'
  end
  if reply then
    last = world.time()
    say(reply)
    tip_hat()
  end
end

function on_timer(name)
  if name == "down" then
    at(by)
  elseif name == "giveup" then
    say('"Have you guessed the riddle yet?" ... "No, I give it up," Alice replied. "What\'s the answer?" "I haven\'t the slightest idea," said the Hatter.')
  end
end
