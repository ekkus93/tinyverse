"""The connection's handshake against a scripted peer: the Hello it sends, the
join sequence, the origin opt-in and its one retry, refusals, and the terrain
fetched on joining."""

import asyncio
import base64
import struct

import pytest
import websockets

from fake_peer import drain, join_sequence, recv, send, serve, welcome
from tvagent import protocol, terrain
from tvagent.connection import FATAL_CODES, Connection, ServerError
from tvagent.world import WorldState


def run(coro):
    return asyncio.run(asyncio.wait_for(coro, 10))


def unknown_field(field):
    return {"replyTo": 1, "error": {"code": "ERROR_CODE_BAD_REQUEST",
                                    "message": f"invalid JSON: unknown field `{field}`, expected one of ..."}}


def test_hello_frame_and_the_join_sequence():
    async def main():
        frames = []

        async def peer(ws):
            frames.append(await recv(ws))
            await join_sequence(ws, snapshots=[
                {"avatars": [{"id": "2", "userId": "u-ada", "name": "Ada"}], "objects": [{"id": "10"}]},
                {"objects": [{"id": "11"}], "last": True},
            ], between=[{"avatarJoined": {"avatar": {"id": "3", "name": "Bob"}}}])
            frames.append(await recv(ws))
            await drain(ws)

        events = []
        state = WorldState()
        async with serve(peer) as p:
            conn = Connection(p.url, state, on_event=lambda k, b, m: events.append(k))
            w = await conn.join(protocol.hello(name="Agent", token="tok"))
            assert w["avatarId"] == "7"
            await conn.send("chat", {"text": "hi"}, conn.next_seq())
            while len(frames) < 2:
                await asyncio.sleep(0.01)
            await conn.close()

        hello = frames[0]
        assert hello["seq"] == 1
        assert set(hello) == {"seq", "hello"}
        assert hello["hello"] == protocol.hello(name="Agent", token="tok")
        assert frames[1] == {"seq": 2, "chat": {"text": "hi"}}   # requests continue from 2
        assert state.me.id == "7" and state.world_name == "Test World"
        assert set(state.avatars) == {"2", "3"}
        assert set(state.objects) == {"10", "11"}
        # Welcome is returned; everything after it, up to ChatHistory, is dispatched.
        assert events == ["snapshot", "snapshot", "avatarJoined", "chatHistory"]

    run(main())


@pytest.mark.parametrize("field", ["objectOrigin", "object_origin"])
def test_legacy_server_gets_one_retry_without_origin_then_is_remembered(field):
    async def main():
        hellos = []

        async def peer(ws):
            msg = await recv(ws)
            hellos.append(msg["hello"])
            if "objectOrigin" in msg["hello"]:
                await send(ws, unknown_field(field))
                await ws.close(1008)
                return
            await join_sequence(ws)
            await drain(ws)

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            await conn.join(protocol.hello(token="same"))
            await conn.close()
            assert [("objectOrigin" in h) for h in hellos] == [True, False]
            assert hellos[0]["token"] == hellos[1]["token"] == "same"
            # Joining again on the same Connection skips the refused field.
            await conn.join(protocol.hello(token="same"))
            await conn.close()
            assert [("objectOrigin" in h) for h in hellos] == [True, False, False]
            assert p.connections == 3

    run(main())


def test_retry_is_tried_once_only():
    async def main():
        async def peer(ws):
            await recv(ws)
            await send(ws, unknown_field("objectOrigin" if p.connections == 1 else "clientName"))

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            with pytest.raises(ServerError) as e:
                await conn.join(protocol.hello())
            assert "clientName" in e.value.message
            assert p.connections == 2

    run(main())


@pytest.mark.parametrize("hello,refusal", [
    # Not asked for: nothing to drop, so no retry.
    (protocol.hello(object_origin=None), unknown_field("objectOrigin")),
    # Origin is fine; the refusal is about something else.
    (protocol.hello(), unknown_field("password")),
    # The right words under another code.
    (protocol.hello(), {"replyTo": 1, "error": {"code": "ERROR_CODE_AUTH_FAILED",
                                                "message": "unknown field `objectOrigin`"}}),
])
def test_other_refusals_do_not_retry(hello, refusal):
    async def main():
        async def peer(ws):
            await recv(ws)
            await send(ws, refusal)

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            with pytest.raises(ServerError) as e:
                await conn.join(hello)
            assert e.value.code == refusal["error"]["code"]
            assert p.connections == 1

    run(main())


@pytest.mark.parametrize("code", sorted(FATAL_CODES) + ["ERROR_CODE_WORLD_FULL"])
def test_refusal_raises_server_error_and_closes_the_socket(code):
    async def main():
        async def peer(ws):
            await recv(ws)
            await send(ws, {"replyTo": 1, "error": {"code": code, "message": "no"}})
            await drain(ws)

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            with pytest.raises(ServerError) as e:
                await conn.join(protocol.hello())
            assert (e.value.code, e.value.message) == (code, "no")
            assert str(e.value) == f"{code}: no"
        assert p.connections == 1
        assert p.close_codes == [1000]           # the client closed it

    run(main())


def test_fatal_codes_cover_the_documented_never_retry_refusals():
    assert {"ERROR_CODE_UNSUPPORTED_VERSION", "ERROR_CODE_AUTH_FAILED",
            "ERROR_CODE_INVALID_TOKEN", "ERROR_CODE_BANNED"} <= FATAL_CODES
    assert "ERROR_CODE_WORLD_FULL" not in FATAL_CODES
    assert "ERROR_CODE_BAD_REQUEST" not in FATAL_CODES


def test_no_welcome_times_out():
    async def main():
        async def peer(ws):
            await recv(ws)
            await drain(ws)

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            with pytest.raises(TimeoutError):
                await conn.join(protocol.hello(), timeout=0.3)
            await conn.close()

    run(main())


def test_peer_closing_during_the_join_raises_connection_closed():
    async def main():
        async def peer(ws):
            await recv(ws)
            await send(ws, {"replyTo": 1, "welcome": welcome()})
            await ws.close(1001, "shutting down")

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            with pytest.raises(websockets.ConnectionClosed):
                await conn.join(protocol.hello())

    run(main())


def test_nobody_listening_raises_os_error():
    async def main():
        async with serve(drain) as p:
            url = p.url
        with pytest.raises(OSError):
            await Connection(url, WorldState()).join(protocol.hello(), timeout=2)

    run(main())


def terrain_bytes(n, low, high, raw):
    return terrain.MAGIC + struct.pack("<HHff", 1, n, low, high) + struct.pack(f"<{n * n}H", *raw)


@pytest.mark.parametrize("answer,expect_terrain", [
    ("data", True),
    ("error", False),
    ("garbage", False),
])
def test_terrain_is_fetched_after_joining(answer, expect_terrain):
    async def main():
        asked = []

        async def peer(ws):
            await recv(ws)
            await join_sequence(ws, welcome(groundSize=4.0, terrain="hills"))
            req = await recv(ws)
            asked.append(req)
            if answer == "data":
                data = terrain_bytes(2, 0.0, 2.0, [0, 65535, 0, 65535])
                await send(ws, {"replyTo": req["seq"], "assetData": {
                    "name": "hills", "data": base64.b64encode(data).decode()}})
            elif answer == "error":
                await send(ws, {"replyTo": req["seq"], "error": {"code": "ERROR_CODE_NOT_FOUND", "message": "gone"}})
            else:
                await send(ws, {"replyTo": req["seq"], "assetData": {"name": "hills", "data": "AAAA"}})
            await drain(ws)

        state = WorldState()
        async with serve(peer) as p:
            conn = Connection(p.url, state)
            await conn.join(protocol.hello())
            assert asked[0]["assetGet"] == {"name": "hills"}
            if expect_terrain:
                assert state.terrain is not None
                assert state.ground_y(2.0, 0.0) == pytest.approx(2.0)
                assert state.ground_y(-2.0, 0.0) == pytest.approx(0.0)
            else:
                assert state.terrain is None
                assert state.ground_y(2.0, 0.0) == 0.0
            assert not conn.closed.is_set()     # a missing terrain does not end the visit
            await conn.close()

    run(main())


def test_flat_world_asks_for_no_terrain():
    async def main():
        extra = []

        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            async for raw in ws:
                extra.append(raw)

        async with serve(peer) as p:
            conn = Connection(p.url, WorldState())
            await conn.join(protocol.hello())
            await asyncio.sleep(0.05)
            await conn.close()
        assert extra == []

    run(main())
