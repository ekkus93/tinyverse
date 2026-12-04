"""Helpers for the agents' end-to-end tests: a real tinyverse-server in a
temporary world on a free port, and a minimal scripted participant.

Needs pytest only where it is imported by tests."""

from __future__ import annotations

import asyncio
import contextlib
import json
import os
import signal
import socket
import ssl
import subprocess
import time
import urllib.request
from pathlib import Path
from typing import Any, Callable, Iterator

import websockets

REPO = Path(__file__).resolve().parents[2]


def find_server() -> Path | None:
    """TINYVERSE_SERVER, else server/target/{debug,release}/tinyverse-server."""
    env = os.environ.get("TINYVERSE_SERVER")
    candidates = [Path(env)] if env else []
    candidates += [REPO / "server/target/debug/tinyverse-server", REPO / "server/target/release/tinyverse-server"]
    return next((c for c in candidates if c.is_file() and os.access(c, os.X_OK)), None)


SKIP_REASON = "tinyverse-server is not built; run `cargo build` in server/ or set TINYVERSE_SERVER"


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def create_token(server: Path, world_dir: Path, name: str, role: str, kind: str = "agent") -> str:
    out = subprocess.run([server, "token", "create", world_dir, "--name", name, "--role", role, "--kind", kind],
                         check=True, capture_output=True, text=True).stdout
    return next(line.split()[-1] for line in out.splitlines() if line.startswith("token:"))


@contextlib.contextmanager
def serve_world(tmp_path: Path, tokens: dict[str, tuple[str, str]], tls: bool = False,
                server: Path | None = None,
                template: str | None = None) -> Iterator[tuple[str, dict[str, str], Path | None]]:
    """A fresh world served on a free port, from `template` if given. `tokens`
    maps a user name to (role, kind). Yields (url, {name: token}, path of the
    self-signed cert.pem or None). Stops the server afterwards."""
    server = server or find_server()
    if server is None:
        raise RuntimeError(SKIP_REASON)
    wdir = tmp_path / "world"
    init = [server, "init", wdir] + (["--template", template] if template else [])
    subprocess.run(init, check=True, capture_output=True)
    made = {name: create_token(server, wdir, name, role, kind) for name, (role, kind) in tokens.items()}
    cert = None
    if tls:
        subprocess.run([server, "tls", "self-signed", wdir], check=True, capture_output=True)
        cert = wdir / "cert.pem"
    port = free_port()
    log = open(tmp_path / "server.log", "w")
    proc = subprocess.Popen([server, "run", wdir, "--port", str(port), "--bind", "127.0.0.1"],
                            stdout=log, stderr=subprocess.STDOUT)
    scheme = "https" if tls else "http"
    context = ssl.create_default_context(cafile=cert) if tls else None
    deadline = time.time() + 10
    try:
        while True:
            try:
                urllib.request.urlopen(f"{scheme}://127.0.0.1:{port}/health", timeout=1, context=context)
                break
            except OSError:
                if time.time() > deadline or proc.poll() is not None:
                    raise RuntimeError("the server did not start; see server.log")
                time.sleep(0.1)
        yield f"{'wss' if tls else 'ws'}://127.0.0.1:{port}/ws", made, cert
    finally:
        proc.send_signal(signal.SIGTERM)
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            proc.kill()
        log.close()


class Client:
    """A minimal participant: records everything it receives."""

    def __init__(self, ws: Any, welcome: dict[str, Any]) -> None:
        self.ws = ws
        self.welcome = welcome
        self.inbox: list[dict[str, Any]] = []
        self.seq = 1
        self.task = asyncio.create_task(self._read())

    @classmethod
    async def join(cls, url: str, name: str = "", kind: str = "CLIENT_KIND_HUMAN", ca_file: Any = None,
                   token: str = "") -> "Client":
        ctx = ssl.create_default_context(cafile=ca_file) if url.startswith("wss://") else None
        ws = await websockets.connect(url, ssl=ctx)
        await ws.send(json.dumps({"seq": 1, "hello": {"protocolVersion": 1, "kind": kind, "name": name,
                                                      "token": token}}))
        welcome = json.loads(await ws.recv())["welcome"]
        return cls(ws, welcome)

    @property
    def avatar_id(self) -> str:
        return str(self.welcome["avatarId"])

    async def _read(self) -> None:
        try:
            async for raw in self.ws:
                self.inbox.append(json.loads(raw))
        except websockets.ConnectionClosed:
            pass

    async def send(self, body: str, payload: dict[str, Any]) -> int:
        self.seq += 1
        await self.ws.send(json.dumps({"seq": self.seq, body: payload}))
        return self.seq

    async def request(self, body: str, payload: dict[str, Any], timeout: float = 10.0) -> dict[str, Any]:
        """Sends and waits for the message that answers it (by replyTo)."""
        seq = await self.send(body, payload)
        return await self.wait_for(lambda m: m.get("replyTo") == seq, timeout)

    async def say(self, text: str, channel: str = "CHAT_CHANNEL_LOCAL") -> None:
        await self.send("chat", {"channel": channel, "text": text})

    def chats_from(self, name: str) -> list[str]:
        return [m["chatMessage"]["entry"]["text"] for m in self.inbox
                if "chatMessage" in m and m["chatMessage"]["entry"]["senderName"] == name]

    async def wait_for(self, pred: Callable[[dict[str, Any]], Any], timeout: float = 10.0) -> dict[str, Any]:
        deadline = asyncio.get_running_loop().time() + timeout
        while asyncio.get_running_loop().time() < deadline:
            for m in self.inbox:
                if pred(m):
                    return m
            await asyncio.sleep(0.05)
        raise AssertionError(f"timed out; last messages: {self.inbox[-5:]}")

    async def close(self) -> None:
        await self.ws.close()
        self.task.cancel()
