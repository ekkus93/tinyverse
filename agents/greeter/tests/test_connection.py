"""Origin negotiation against a strict, legacy-style JSON peer."""

import asyncio
import json

import pytest
import websockets

from tvagent import protocol
from tvagent.connection import Connection, ServerError
from tvagent.world import WorldState


def test_origin_hello_presence_and_explicit_legacy_omission():
    assert protocol.hello()["objectOrigin"] is True
    assert protocol.hello(object_origin=False)["objectOrigin"] is False
    assert "objectOrigin" not in protocol.hello(object_origin=None)


@pytest.mark.parametrize("field", ["objectOrigin", "object_origin"])
def test_explicit_legacy_rejection_retries_without_origin(field):
    async def run():
        hellos = []

        async def peer(ws):
            msg = json.loads(await ws.recv())
            hellos.append(msg["hello"])
            if len(hellos) == 1:
                await ws.send(json.dumps({"replyTo": 1, "error": {
                    "code": "ERROR_CODE_BAD_REQUEST", "message": f"unknown field `{field}`"}}))
                return
            for body in [{"welcome": {"avatarId": "1", "userId": "u"}},
                         {"snapshot": {"last": True}}, {"chatHistory": {}}]:
                await ws.send(json.dumps(body))
            async for _ in ws:
                pass

        async with websockets.serve(peer, "127.0.0.1", 0) as server:
            port = server.sockets[0].getsockname()[1]
            conn = Connection(f"ws://127.0.0.1:{port}", WorldState())
            welcome = await conn.join(protocol.hello(token="same-credential"))
            assert welcome["userId"] == "u"
            assert len(hellos) == 2
            assert hellos[0]["objectOrigin"] is True
            assert "objectOrigin" not in hellos[1]
            assert hellos[0]["token"] == hellos[1]["token"] == "same-credential"
            await conn.close()

    asyncio.run(run())


@pytest.mark.parametrize("code,message", [
    ("ERROR_CODE_AUTH_FAILED", "unknown field `objectOrigin`"),
    ("ERROR_CODE_BAD_REQUEST", "unknown field `password`"),
    ("ERROR_CODE_INVALID_TOKEN", "wrong token"),
])
def test_other_refusals_never_trigger_origin_fallback(code, message):
    async def run():
        count = 0

        async def peer(ws):
            nonlocal count
            count += 1
            await ws.recv()
            await ws.send(json.dumps({"replyTo": 1, "error": {"code": code, "message": message}}))

        async with websockets.serve(peer, "127.0.0.1", 0) as server:
            port = server.sockets[0].getsockname()[1]
            conn = Connection(f"ws://127.0.0.1:{port}", WorldState())
            with pytest.raises(ServerError) as error:
                await conn.join(protocol.hello())
            assert error.value.code == code
            assert count == 1
            await conn.close()

    asyncio.run(run())
