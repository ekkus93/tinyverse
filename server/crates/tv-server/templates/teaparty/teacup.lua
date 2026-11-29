-- A teacup: on "move" from the bell it hops one place on along the table.
local by = store.get("by")
if by == nil then by = self.position[2]; store.set("by", by) end
local busy = false

function on_start()
  local p = self.position
  local tx = store.get("tx") or p[1]
  self:set{position = {tx, by, p[3]}}
end

function on_message(from, text)
  if text ~= "move" or busy then return end
  busy = true
  local p = self.position
  local tx = p[1] + 1
  if tx > 4.0 then tx = tx - 8 end
  store.set("tx", tx)
  local mid = p[1] + 0.5
  if tx < p[1] then mid = p[1] end
  self:set{position = {mid, by + 0.18, p[3]}}
  timer("land", 0.3)
end

function on_timer(name)
  if name == "land" then
    local p = self.position
    self:set{position = {store.get("tx") or p[1], by, p[3]}}
    busy = false
  end
end
