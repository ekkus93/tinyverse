"""Compatibility with earlier server builds and with JSON clients that predate origin
(SPEC_FOLLOWUP_FINDINGS K10, task V2).

Opt-in: skipped unless TV_COMPAT_SERVER names one or more old tinyverse-server binaries
(separated by ':'). `scripts/compat.sh` builds them at pinned revisions and runs this file.

- On each old server, the agent library joins with objectOrigin requested. A server from before
  origin refuses it (BAD_REQUEST, unknown field); the connection reconnects once without it and the
  session then works. A server that knows origin accepts it the first time.
- On each old server, the greeter (a whole agent) joins and greets a visitor.
- On the current server (TINYVERSE_SERVER or server/target), a JSON client that never sends
  objectOrigin receives no `origin` anywhere, while an opted-in client sees it.
"""

from __future__ import annotations

import asyncio
import json
import os
import subprocess
import sys
from pathlib import Path
from typing import Any

import pytest
import websockets

from tvagent import protocol
from tvagent.connection import Connection
from tvagent.testing import Client, find_server, serve_world
from tvagent.world import WorldState

OLD_SERVERS = [Path(p) for p in os.environ.get("TV_COMPAT_SERVER", "").split(":") if p]
pytestmark = pytest.mark.skipif(not OLD_SERVERS, reason="opt-in: set TV_COMPAT_SERVER to old tinyverse-server binaries "
                                                     "(scripts/compat.sh does)")

GREETER_DIR = Path(__file__).resolve().parents[1]


def server_id(path: Path) -> str:
    return path.parent.name[:7] or str(path)


def box(name: str, x: float) -> dict[str, Any]:
    return {"name": name, "shape": "SHAPE_BOX", "position": protocol.vec3(x, 0.5, 4),
            "rotation": {"x": 0, "y": 0, "z": 0, "w": 1}, "scale": protocol.vec3(1, 1, 1),
            "color": {"r": 0.8, "g": 0.4, "b": 0.2, "a": 1}, "material": "MATERIAL_MATTE", "solid": True}


async def probe_origin(url: str, token: str) -> dict[str, Any]:
    """The server's first answer to a JSON Hello that asks for objectOrigin."""
    async with websockets.connect(url) as ws:
        await ws.send(json.dumps(protocol.message(1, "hello", protocol.hello(token=token))))
        return json.loads(await ws.recv())


class RecordingConnection(Connection):
    """A Connection that records every Hello it sends."""

    def __init__(self, *args: Any, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        self.hellos: list[dict[str, Any]] = []

    async def _join(self, hello: dict[str, Any], timeout: float) -> dict[str, Any]:
        self.hellos.append(dict(hello))
        return await super()._join(hello, timeout)


def has_key(value: Any, key: str) -> bool:
    if isinstance(value, dict):
        return key in value or any(has_key(v, key) for v in value.values())
    if isinstance(value, list):
        return any(has_key(v, key) for v in value)
    return False


@pytest.mark.parametrize("server", OLD_SERVERS, ids=server_id)
def test_old_server_agent_joins_with_origin_requested_and_works(server, tmp_path):
    async def run(url, tokens):
        first = await probe_origin(url, tokens["Agent"])
        legacy = "error" in first
        if legacy:
            # The server predates origin: it refuses the unknown field, and nothing else.
            assert first["error"]["code"] == "ERROR_CODE_BAD_REQUEST", first
            assert "unknown field `objectOrigin`" in first["error"]["message"], first
        else:
            assert "welcome" in first, first

        tess = await Client.join(url, "Tess")
        state = WorldState()
        conn = RecordingConnection(url, state)
        welcome = await conn.join(protocol.hello(token=tokens["Agent"]))
        assert welcome["avatarId"]
        if legacy:
            assert len(conn.hellos) == 2, "one reconnect without objectOrigin"
            assert conn.hellos[0]["objectOrigin"] is True
            assert "objectOrigin" not in conn.hellos[1]
            assert conn.hellos[0]["token"] == conn.hellos[1]["token"]
        else:
            assert len(conn.hellos) == 1, "no retry on a server that knows origin"
            assert conn.hellos[0]["objectOrigin"] is True

        # An ordinary session: create, both see it, chat, observe, leave.
        kind, body = await conn.request("objectCreate", {"spec": box("compat box", 1.0)})
        assert kind == "objectCreated", (kind, body)
        oid = body["object"]["id"]
        assert ("origin" in body["object"]) is not legacy, body
        await tess.wait_for(lambda m: m.get("objectCreated", {}).get("object", {}).get("id") == oid)
        for _ in range(100):  # the agent's own copy of the world has it
            if str(oid) in state.objects:
                break
            await asyncio.sleep(0.05)
        assert str(oid) in state.objects, list(state.objects)
        await conn.send("chat", {"channel": "CHAT_CHANNEL_LOCAL", "text": "hello from a current agent"})
        await tess.wait_for(lambda m: any("hello from a current agent" in t for t in tess.chats_from("Agent")))
        kind, body = await conn.request("observe", {"radius": 20})
        assert kind == "observation", (kind, body)
        assert any(o["object"]["id"] == oid for o in body.get("objects", [])), body
        agent_id = welcome["avatarId"]
        await conn.close()
        await tess.wait_for(lambda m: str(m.get("avatarLeft", {}).get("avatarId")) == str(agent_id))
        await tess.close()
        return legacy

    with serve_world(tmp_path, {"Agent": ("builder", "agent")}, server=server) as (url, tokens, _):
        asyncio.run(run(url, tokens))


def test_old_server_list_includes_one_from_before_origin(tmp_path):
    """The case above is only meaningful if one of the old servers refuses objectOrigin."""
    async def legacy(url, token):
        return "error" in await probe_origin(url, token)

    found = []
    for i, server in enumerate(OLD_SERVERS):
        with serve_world(tmp_path / str(i), {"Agent": ("builder", "agent")}, server=server) as (url, tokens, _):
            found.append(asyncio.run(legacy(url, tokens["Agent"])))
    assert any(found), f"no old server refused objectOrigin: {OLD_SERVERS}"


@pytest.mark.parametrize("server", OLD_SERVERS, ids=server_id)
def test_old_server_greeter_greets(server, tmp_path):
    async def run(url, token):
        env = {**os.environ, "PYTHONUNBUFFERED": "1"}
        env.pop("ANTHROPIC_API_KEY", None)
        log = open(tmp_path / "greeter.log", "w")
        greeter = await asyncio.create_subprocess_exec(
            sys.executable, "-m", "greeter", "--url", url, "--token", token, "--no-llm",
            cwd=GREETER_DIR, env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            await asyncio.sleep(2.0)  # let it join and walk to its post
            tess = await Client.join(url, "Tess")
            await tess.wait_for(lambda m: any("Hi Tess" in t for t in tess.chats_from("Greeter")), timeout=15)
            await tess.close()
        finally:
            greeter.terminate()
            await greeter.wait()
            log.close()

    with serve_world(tmp_path, {"Greeter": ("builder", "agent")}, server=server) as (url, tokens, _):
        asyncio.run(run(url, tokens["Greeter"]))


def test_current_server_json_client_without_opt_in_never_receives_origin(tmp_path):
    current = find_server()
    if current is None:
        pytest.skip("the current tinyverse-server is not built (set TINYVERSE_SERVER)")

    async def run(url):
        legacy = await Client.join(url, "Legacy", kind="CLIENT_KIND_AGENT")  # its Hello has no objectOrigin
        modern = await join_opted_in(url, "Modern")

        one = (await legacy.request("objectCreate", {"spec": box("one", 0)}))["objectCreated"]["object"]["id"]
        two = (await legacy.request("objectCreate", {"spec": box("two", 2)}))["objectCreated"]["object"]["id"]
        assert "objectUpdated" in await legacy.request("objectUpdate", {"id": one, "name": "one renamed"})
        assert "objectUpdated" in await legacy.request("objectLink", {"objectIds": [one, two]})
        assert "objectCreated" in await legacy.request("objectDuplicate", {"objectId": one, "offset": protocol.vec3(0, 0, 3)})
        assert "observation" in await legacy.request("observe", {"radius": 30})
        seq = await legacy.send("inventoryTake", {"objectId": two})
        item = (await legacy.wait_for(lambda m: m.get("replyTo") == seq and "inventoryUpdated" in m))["inventoryUpdated"]["item"]
        assert "inventoryList" in await legacy.request("inventoryRequest", {})
        placed = await legacy.request("inventoryPlace", {"itemId": item["id"], "position": protocol.vec3(-3, 0.5, 4)})
        assert "error" not in placed, placed
        await legacy.request("observe", {"radius": 0.01})  # barrier: everything above is in
        await modern.request("observe", {"radius": 0.01})

        # A late joiner without opt-in gets a snapshot of objects, none with origin.
        late = await Client.join(url, "Late", kind="CLIENT_KIND_AGENT")
        await late.request("observe", {"radius": 30})

        kinds = {k for m in legacy.inbox for k in m if k != "replyTo"}
        for k in ("snapshot", "objectCreated", "objectUpdated", "objectDeleted", "observation", "inventoryList"):
            assert k in kinds, kinds
        for c in (legacy, late):
            assert any(m.get("observation", {}).get("objects") for m in c.inbox), "an observation with objects"
            assert not any(has_key(m, "origin") for m in c.inbox), [m for m in c.inbox if has_key(m, "origin")][:3]
        assert any(m.get("snapshot", {}).get("objects") for m in late.inbox), "the late joiner's snapshot had objects"
        # The opted-in client did receive origin for the same objects, so the check above is not vacuous.
        assert any(has_key(m, "origin") for m in modern.inbox), modern.inbox[-5:]
        for c in (legacy, modern, late):
            await c.close()

    with serve_world(tmp_path, {}, server=current) as (url, _, _):
        asyncio.run(run(url))


async def join_opted_in(url: str, name: str) -> Client:
    ws = await websockets.connect(url)
    hello = protocol.hello(name=name)
    assert hello["objectOrigin"] is True
    await ws.send(json.dumps(protocol.message(1, "hello", hello)))
    welcome = json.loads(await ws.recv())["welcome"]
    return Client(ws, welcome)
