-- Alice's armchair: sit in it, or touch it, to take the empty place at the end of the table.
local i = 0
local lines = {
  '"There\'s PLENTY of room!" said Alice indignantly, and she sat down in a large arm-chair at one end of the table.',
  '"Your hair wants cutting," said the Hatter. "You should learn not to make personal remarks," Alice said with some severity.',
  '"I\'ll never go THERE again!" said Alice. "It\'s the stupidest tea-party I ever was at in all my life!"',
}
function on_touch(who)
  i = i % #lines + 1
  say(lines[i])
end

function on_sit(who)
  say('"No room! No room!" cried the Hatter and the March Hare, but ' .. who.name .. ' sat down in the large arm-chair anyway.')
end
