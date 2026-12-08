"""A scripted stand-in for the server: a WebSocket peer on a free loopback
port that speaks proto3 JSON. Needs no tinyverse-server and no network."""

from __future__ import annotations

import contextlib
import json
from typing import Any, AsyncIterator, Awaitable, Callable

import websockets

Handler = Callable[[Any], Awaitable[None]]

AGENT_ID = "7"
AGENT_USER = "user-agent"


def welcome(avatar_id: str = AGENT_ID, user_id: str = AGENT_USER, name: str = "Agent",
            **world: Any) -> dict[str, Any]:
    """A Welcome body as the server writes it (proto3 JSON omits zero values)."""
    w: dict[str, Any] = {
        "name": "Test World", "spawnPoint": {"x": 1.0, "z": 2.0},
        "boundsMin": {"x": -50.0, "y": -5.0, "z": -50.0}, "boundsMax": {"x": 50.0, "y": 40.0, "z": 50.0},
    }
    w.update(world)
    return {"avatarId": avatar_id, "userId": user_id, "role": "ROLE_BUILDER", "sessionToken": "session-1",
            "avatar": {"id": avatar_id, "userId": user_id, "name": name, "kind": "CLIENT_KIND_AGENT",
                       "role": "ROLE_BUILDER", "transform": {"position": w["spawnPoint"]}},
            "world": w, "limits": {"chatMaxChars": 500}}


async def send(ws: Any, msg: dict[str, Any]) -> None:
    await ws.send(json.dumps(msg))


async def recv(ws: Any) -> dict[str, Any]:
    return json.loads(await ws.recv())


async def join_sequence(ws: Any, welcome_body: dict[str, Any] | None = None,
                        snapshots: list[dict[str, Any]] | None = None,
                        between: list[dict[str, Any]] | None = None) -> None:
    """Welcome, the snapshot chunks, any other messages, then ChatHistory
    (the last of the join sequence)."""
    await send(ws, {"replyTo": 1, "welcome": welcome_body or welcome()})
    for chunk in snapshots or [{"last": True}]:
        await send(ws, {"snapshot": chunk})
    for msg in between or []:
        await send(ws, msg)
    await send(ws, {"chatHistory": {}})


async def drain(ws: Any) -> None:
    """Reads until the client goes away."""
    with contextlib.suppress(websockets.ConnectionClosed):
        async for _ in ws:
            pass


class Peer:
    """Serves `handler(ws)` for every connection; counts connections and
    records the close code and reason of each."""

    def __init__(self, handler: Handler) -> None:
        self.handler = handler
        self.connections = 0
        self.close_codes: list[int | None] = []
        self.close_reasons: list[str | None] = []
        self.url = ""

    async def _handle(self, ws: Any) -> None:
        self.connections += 1
        try:
            await self.handler(ws)
        finally:
            with contextlib.suppress(Exception):
                await ws.wait_closed()
            self.close_codes.append(ws.close_code)
            self.close_reasons.append(ws.close_reason)


@contextlib.asynccontextmanager
async def serve(handler: Handler) -> AsyncIterator[Peer]:
    peer = Peer(handler)
    async with websockets.serve(peer._handle, "127.0.0.1", 0) as server:
        peer.url = f"ws://127.0.0.1:{server.sockets[0].getsockname()[1]}/ws"
        yield peer
