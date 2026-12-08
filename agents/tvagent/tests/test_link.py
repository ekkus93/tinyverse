"""The joined connection against a scripted peer: requests and replies by seq,
refusals, events, pings, closing, the server's five-bad-frames close, being
kicked or dropped, and reconnecting with the same world copy."""

import asyncio
import json

import pytest

from fake_peer import drain, join_sequence, recv, send, serve, welcome
from tvagent import connection, protocol
from tvagent.connection import Connection, ServerError
from tvagent.world import WorldState

MAX_BAD_FRAMES = 5   # tv-server session.rs; AGENT_API.md section 8


def run(coro):
    return asyncio.run(asyncio.wait_for(coro, 10))


async def joined(url, state=None, on_event=None):
    conn = Connection(url, state or WorldState(), on_event=on_event)
    await conn.join(protocol.hello(token="tok"))
    return conn


async def until(pred, timeout=2.0):
    deadline = asyncio.get_running_loop().time() + timeout
    while not pred():
        assert asyncio.get_running_loop().time() < deadline, "timed out"
        await asyncio.sleep(0.01)


def test_replies_are_matched_by_seq_even_out_of_order():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            a, b = await recv(ws), await recv(ws)
            # An event that names no request, and an echo of someone else's seq.
            await send(ws, {"objectCreated": {"object": {"id": "50"}}})
            await send(ws, {"replyTo": 999, "ack": {}})
            await send(ws, {"replyTo": b["seq"], "pong": {"clientTimeMs": b["ping"]["clientTimeMs"]}})
            await send(ws, {"replyTo": a["seq"], "objectCreated": {"object": {"id": "51", "ownerId": "user-agent"}}})
            await drain(ws)

        async with serve(peer) as p:
            conn = await joined(p.url)
            first = asyncio.create_task(conn.request("objectCreate", {"spec": {"name": "a"}}))
            await asyncio.sleep(0.01)
            second = asyncio.create_task(conn.request("ping", {"clientTimeMs": "123"}))
            assert await second == ("pong", {"clientTimeMs": "123"})
            kind, body = await first
            assert (kind, body["object"]["id"]) == ("objectCreated", "51")
            assert set(conn.state.objects) == {"50", "51"}
            assert conn._pending == {}
            await conn.close()

    run(main())


def test_a_refusal_raises_and_the_connection_stays_usable():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            req = await recv(ws)
            await send(ws, {"replyTo": req["seq"], "error": {"code": "ERROR_CODE_PERMISSION_DENIED",
                                                            "message": "not yours"}})
            req = await recv(ws)
            await send(ws, {"replyTo": req["seq"], "ack": {}})
            await drain(ws)

        async with serve(peer) as p:
            conn = await joined(p.url)
            with pytest.raises(ServerError) as e:
                await conn.request("objectDelete", {"id": "10"})
            assert (e.value.code, e.value.message) == ("ERROR_CODE_PERMISSION_DENIED", "not yours")
            assert await conn.request("chat", {"text": "sorry"}) == ("ack", {})
            assert not conn.closed.is_set()
            await conn.close()

    run(main())


def test_an_unanswered_request_times_out_and_is_forgotten():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            await drain(ws)

        async with serve(peer) as p:
            conn = await joined(p.url)
            with pytest.raises(asyncio.TimeoutError):
                await conn.request("observe", {}, timeout=0.1)
            assert conn._pending == {}
            await conn.close()

    run(main())


def test_events_update_the_world_and_reach_the_handler():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws, snapshots=[{"objects": [{"id": "10"}, {"id": "11"}], "last": True}])
            await send(ws, {"objectUpdated": {"object": {"id": "10", "spec": {"name": "lamp"}}}})
            await send(ws, {"objectDeleted": {"id": "11"}})
            await send(ws, {"chatMessage": {"entry": {"senderName": "Ada", "text": "boom"}}})
            await send(ws, {"objectCreated": {"object": {"id": "12"}}})
            await drain(ws)

        seen = []

        async def handler(kind, body, msg):
            seen.append(kind)
            if kind == "chatMessage":
                raise RuntimeError("a broken handler must not stop the reader")

        async with serve(peer) as p:
            conn = await joined(p.url, on_event=handler)
            await until(lambda: "objectCreated" in seen)
            assert seen[-4:] == ["objectUpdated", "objectDeleted", "chatMessage", "objectCreated"]
            assert set(conn.state.objects) == {"10", "12"}
            assert conn.state.objects["10"]["spec"]["name"] == "lamp"
            assert not conn.closed.is_set()
            await conn.close()

    run(main())


def test_pings_carry_the_client_time_as_a_string(monkeypatch):
    monkeypatch.setattr(connection, "PING_INTERVAL_S", 0.02)

    async def main():
        pings = []

        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            async for raw in ws:
                msg = json.loads(raw)
                if "ping" in msg:
                    pings.append(msg)
                    await send(ws, {"replyTo": msg["seq"], "pong": msg["ping"]})

        async with serve(peer) as p:
            conn = await joined(p.url)
            await until(lambda: len(pings) >= 3)
            await conn.close()
        seqs = [m["seq"] for m in pings]
        assert seqs == sorted(seqs) and len(set(seqs)) == len(seqs) and seqs[0] >= 2
        assert all(isinstance(m["ping"]["clientTimeMs"], str) and m["ping"]["clientTimeMs"].isdigit()
                   for m in pings)

    run(main())


def test_close_says_bye_fails_pending_requests_and_is_idempotent():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            await drain(ws)

        async with serve(peer) as p:
            conn = await joined(p.url)
            pending = asyncio.create_task(conn.request("observe", {}))
            await asyncio.sleep(0.02)
            await conn.close()
            with pytest.raises(ConnectionError):
                await pending
            assert conn.closed.is_set()
            with pytest.raises(ConnectionError):
                await conn.request("observe", {})
            await conn.close()
        assert p.close_codes == [1000]
        assert p.close_reasons == ["bye"]

    run(main())


def test_five_bad_frames_in_a_row_close_the_connection():
    async def main():
        async def peer(ws):
            # Mimics tv-server's FrameHandler: an unknown body is a bad frame;
            # the fifth in a row is answered, then the connection is closed 1008.
            await recv(ws)
            await join_sequence(ws)
            bad = 0
            async for raw in ws:
                msg = json.loads(raw)
                if "notAMessage" not in msg:
                    bad = 0
                    await send(ws, {"replyTo": msg["seq"], "ack": {}})
                    continue
                bad += 1
                text = "invalid JSON: unknown field `notAMessage`"
                if bad >= MAX_BAD_FRAMES:
                    text += f" (closing after {MAX_BAD_FRAMES} bad messages in a row)"
                await send(ws, {"replyTo": msg["seq"], "error": {"code": "ERROR_CODE_BAD_REQUEST", "message": text}})
                if bad >= MAX_BAD_FRAMES:
                    await ws.close(1008, "too many bad messages")
                    return

        events = []
        async with serve(peer) as p:
            conn = await joined(p.url, on_event=lambda k, b, m: events.append(k))
            errors = []
            for i in range(MAX_BAD_FRAMES + 3):
                if i == 2:   # a good frame resets the server's count
                    assert await conn.request("chat", {"text": "fine"}) == ("ack", {})
                    continue
                with pytest.raises(ServerError) as e:
                    await conn.request("notAMessage", {})
                errors.append(e.value)
            assert all(e.code == "ERROR_CODE_BAD_REQUEST" for e in errors)
            assert [e.message.endswith("in a row)") for e in errors] == [False] * 6 + [True]
            await asyncio.wait_for(conn.closed.wait(), 2)
            with pytest.raises(ConnectionError):
                await conn.request("chat", {"text": "anyone?"})
            assert conn.kicked_reason is None    # closed, but not kicked: the agent may reconnect
            await conn.close()
        assert p.close_codes == [1008]
        assert events.count("error") == 7

    run(main())


def test_a_drop_fails_the_waiting_request_at_once():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            await recv(ws)
            await ws.close(1013, "dropped")

        async with serve(peer) as p:
            conn = await joined(p.url)
            start = asyncio.get_running_loop().time()
            with pytest.raises(ConnectionError):
                await conn.request("observe", {}, timeout=5)
            assert asyncio.get_running_loop().time() - start < 2
            assert conn.closed.is_set()
            await conn.close()

    run(main())


def test_a_frame_that_is_not_json_ends_the_session():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            await recv(ws)
            await ws.send("this is not json")
            await drain(ws)

        async with serve(peer) as p:
            conn = await joined(p.url)
            with pytest.raises(ConnectionError):
                await conn.request("observe", {}, timeout=5)
            assert conn.closed.is_set()
            await conn.close()
        assert p.close_codes == [1000]

    run(main())


def test_kicked_sets_the_reason_and_closes():
    async def main():
        async def peer(ws):
            await recv(ws)
            await join_sequence(ws)
            await send(ws, {"kicked": {"reason": "be nice"}})
            await ws.close(1000, "kicked")

        async with serve(peer) as p:
            conn = await joined(p.url)
            await asyncio.wait_for(conn.closed.wait(), 2)
            assert conn.kicked_reason == "be nice"
            await conn.close()

    run(main())


def test_reconnecting_rebuilds_the_world_copy_from_the_new_session():
    async def main():
        hellos = []

        async def peer(ws):
            hello = (await recv(ws))["hello"]
            hellos.append(hello)
            n = len(hellos)
            if n == 1:
                await join_sequence(ws, welcome(avatar_id="7"), snapshots=[{
                    "avatars": [{"id": "2", "name": "Ada"}],
                    "objects": [{"id": "10"}, {"id": "11"}], "last": True}])
                await recv(ws)
                await ws.close(1001, "shutting down")
            else:
                await join_sequence(ws, welcome(avatar_id="8"), snapshots=[{
                    "avatars": [{"id": "3", "name": "Ada"}], "objects": [{"id": "11"}], "last": True}])
                await drain(ws)

        state = WorldState()
        async with serve(peer) as p:
            first = await joined(p.url, state)
            with pytest.raises(ConnectionError):
                await first.request("observe", {})
            await first.close()
            assert set(state.objects) == {"10", "11"}     # stale until the next Welcome
            second = await joined(p.url, state)
            assert state.me.id == "8"
            assert set(state.avatars) == {"3"}
            assert set(state.objects) == {"11"}
            assert not second.closed.is_set()
            await second.close()
        assert [h["token"] for h in hellos] == ["tok", "tok"]
        assert all(h["objectOrigin"] is True for h in hellos)

    run(main())
