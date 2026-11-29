-- The March Hare: cries "No room!" at anyone who comes near (once a minute each),
-- answers "wine", "butter", "tea", "mean" and "room" in chat, and says a line in turn when touched.
local seen = {}
local last = -100
local lines = {
  '"Have some wine," the March Hare said in an encouraging tone.',
  '"Then you should say what you mean," the March Hare went on.',
  '"It was the BEST butter," the March Hare meekly replied.',
  '"Suppose we change the subject," the March Hare interrupted, yawning. "I\'m getting tired of this. I vote the young lady tells us a story."',
  '"Take some more tea," the March Hare said to Alice, very earnestly.',
  '"You might just as well say that \'I like what I get\' is the same thing as \'I get what I like\'!"',
}
local i = store.get("i") or 0

function on_start()
  watch(6)
end

function on_enter(who)
  local now = world.time()
  if seen[who.id] and now - seen[who.id] < 60 then return end
  seen[who.id] = now
  say('"No room! No room!" cried the March Hare when it saw ' .. who.name .. ' coming.')
end

function on_touch(who)
  i = i % #lines + 1
  store.set("i", i)
  say(lines[i])
end

local function has(t, w) return string.find(t, "%f[%a]" .. w) ~= nil end

function on_chat(who, text)
  if world.time() - last < 4 then return end
  local t = string.lower(text)
  local reply
  if has(t, "wine") then
    reply = '"Have some wine," the March Hare said in an encouraging tone.'
    timer("noWine", 3)
  elseif has(t, "butter") then
    reply = '"It was the BEST butter," the March Hare meekly replied.'
  elseif has(t, "tea") then
    reply = '"Take some more tea," the March Hare said to Alice, very earnestly.'
  elseif has(t, "mean") then
    reply = '"Then you should say what you mean," the March Hare went on.'
  elseif has(t, "room") then
    reply = '"No room! No room!"'
  end
  if reply then
    last = world.time()
    say(reply)
  end
end

function on_timer(name)
  if name == "noWine" then
    say('"I don\'t see any wine," Alice remarked. "There isn\'t any," said the March Hare.')
  end
end
