"""A small Tinyverse agent that builds a door, programs it with a Lua script and opens it.

usage: TINYVERSE_TOKEN=... python door_agent.py [ws://127.0.0.1:7878/ws]

It needs a builder token and a world with scripting on. It creates a box called
"door" next to the spawn point, gives it the door script below, touches it and
prints what the world sends back: the door sliding open, and closing again five
seconds later. If the script fails to compile it prints the error and its line.
The door stays in the world when the agent leaves.
"""
import asyncio
import json
import os
import sys
import websockets

URL = sys.argv[1] if len(sys.argv) > 1 else "ws://127.0.0.1:7878/ws"

DOOR = """\
local closed_at = self.position
local is_open = false

local function set_open(open)
  is_open = open
  local p = closed_at
  if open then p = {p[1] + 1, p[2], p[3]} end
  self:set{ position = p, solid = not open }
  if open then timer("close", 5) else cancel("close") end
end

function on_touch(who)
  set_open(not is_open)
  if is_open then say("Come in, " .. who.name .. "!") end
end

function on_timer(name)
  if name == "close" then set_open(false) end
end
"""

async def main():
    async with websockets.connect(URL) as ws:
        seq = 1
        async def request(body, payload):
            """Sends a request and returns its reply (the message with our seq)."""
            nonlocal seq
            seq += 1
            await ws.send(json.dumps({"seq": seq, body: payload}))
            while True:
                msg = json.loads(await ws.recv())
                if msg.get("replyTo") == seq:
                    return msg
        await ws.send(json.dumps({"seq": 1, "hello": {
            "protocolVersion": 1, "kind": "CLIENT_KIND_AGENT",
            "token": os.environ["TINYVERSE_TOKEN"], "clientName": "door-agent/0.1"}}))
        welcome = json.loads(await ws.recv())
        if "error" in welcome:
            sys.exit(f"refused: {welcome['error']}")
        if not welcome["welcome"]["world"].get("scriptsEnabled"):
            sys.exit("scripting is switched off in this world")

        reply = await request("objectCreate", {"spec": {
            "name": "door", "shape": "SHAPE_BOX", "position": {"x": 2, "y": 1, "z": 3},
            "scale": {"x": 1, "y": 2, "z": 0.1}, "solid": True, "text": "Touch me"}})
        if "error" in reply:
            sys.exit(f"could not build: {reply['error']['message']}")
        door = reply["objectCreated"]["object"]["id"]
        print(f"built door {door}")

        info = (await request("scriptSet", {"objectId": door, "source": DOOR})).get("scriptInfo")
        if not info or info["state"] != "SCRIPT_STATE_RUNNING":
            sys.exit(f"the script did not start: {info or 'refused'}")
        print("the door's script is running")

        reply = await request("objectTouch", {"objectId": door})
        if "error" in reply:
            sys.exit(f"could not touch it: {reply['error']['message']}")
        # Watch the script at work for a few seconds.
        try:
            async with asyncio.timeout(7):
                while True:
                    msg = json.loads(await ws.recv())
                    obj = msg.get("objectUpdated", {}).get("object")
                    if obj and obj["id"] == door:
                        p, solid = obj["spec"]["position"], obj["spec"]["solid"]
                        print(f"door at x = {p['x']}, {'closed' if solid else 'open'}")
                    entry = msg.get("chatMessage", {}).get("entry")
                    if entry and entry.get("senderObjectId") == door:
                        print(f"the door says: {entry['text']}")
        except TimeoutError:
            pass

asyncio.run(main())
