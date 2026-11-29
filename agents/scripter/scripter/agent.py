"""The scripter's main loop: join, listen for chat addressed to it, and work
through requests one at a time."""

from __future__ import annotations

import asyncio
import logging
import signal
import ssl
from dataclasses import dataclass
from typing import Any

import websockets

from tvagent import protocol
from tvagent.connection import FATAL_CODES, CertificateMismatch, Connection, ServerError
from tvagent.policy import SpeechLimiter, fit_chat, is_addressed
from tvagent.world import WorldState

from . import permissions
from .brains import ClaudeBrain, Request, RuleBrain, clean_reply
from .library import Library
from .limits import Full, UserRateLimit, WorkQueue, script_pacers
from .session import NotAllowed, ScriptSession, SessionError
from .targets import choose_target, which_question

log = logging.getLogger("scripter")

#: The most a request may take, model calls and retries included.
REQUEST_TIMEOUT_S = 180.0


@dataclass
class Options:
    url: str
    token: str = ""
    name: str = ""
    password: str = ""
    ca_file: str | None = None
    no_llm: bool = False
    model: str | None = None
    queue_size: int = 3
    rate_requests: int = 3
    rate_window: float = 120.0


class FatalError(Exception):
    """Joining cannot succeed by retrying (bad token, banned, ...)."""


class Scripter:
    def __init__(self, opts: Options, library: Library, brain: Any = None) -> None:
        self.opts = opts
        self.library = library
        self.state = WorldState()
        self.limiter = SpeechLimiter(per_second=0.5, burst=4.0)
        self.rate = UserRateLimit(opts.rate_requests, opts.rate_window)
        self.queue: WorkQueue[Request] = WorkQueue(opts.queue_size)
        self.stop = asyncio.Event()
        self.conn: Connection | None = None
        self.brain = brain
        self.session: ScriptSession | None = None
        self.pacers = script_pacers()
        self.session_token = ""
        self.handled = 0  # requests finished, for tests

    # -------------------------------------------------------------- speaking

    async def speak(self, text: str, channel: str = "CHAT_CHANNEL_LOCAL", wait: float = 0.0) -> bool:
        """Says `text` unless the scripter has been talking too much. With
        `wait`, waits up to that many seconds for its own limit instead (the
        answer to a request someone is waiting for)."""
        text = fit_chat(text, int(self.state.limits.get("maxChatChars", 500) or 500))
        if not text or self.conn is None:
            return False
        loop = asyncio.get_running_loop()
        deadline = loop.time() + wait
        while not self.limiter.allow():
            if loop.time() >= deadline:
                log.info("holding back (own rate limit): %s", text)
                return False
            await asyncio.sleep(0.25)
        try:
            await self.conn.request("chat", {"channel": channel, "text": text})
        except (ServerError, ConnectionError, asyncio.TimeoutError) as e:
            log.warning("could not say %r: %s", text, e)
            return False
        return True

    def say_soon(self, text: str, channel: str) -> None:
        """Speaks from the event handler, which must not wait on requests."""
        asyncio.get_running_loop().create_task(self.speak(text, channel))

    # ---------------------------------------------------------------- events

    def on_event(self, kind: str, body: dict[str, Any], msg: dict[str, Any]) -> None:
        if self.session is not None:
            self.session.observe_event(kind, body)
        if kind == "chatMessage":
            self.consider_chat(body.get("entry", {}))

    def consider_chat(self, e: dict[str, Any]) -> None:
        """Turns chat addressed to the scripter into a queued request. The
        asker's identity comes from this event (as the server reports it),
        never from the text."""
        me = self.state.me
        if me is None or not is_addressed(e.get("text", ""), me.name):
            return
        asker = permissions.asker_from_chat(e, self.state)
        if asker is None or asker.user_id == me.user_id:
            return
        channel = e.get("channel", "CHAT_CHANNEL_LOCAL") or "CHAT_CHANNEL_LOCAL"
        allowed, wait = self.rate.allow(asker.user_id)
        if not allowed:
            if self.rate.should_warn(asker.user_id):
                self.say_soon(f"{asker.name}, that's a lot of requests; please wait {wait:.0f} s.", channel)
            return
        if not permissions.may_ask(asker.role):
            log.info("refusing %s (%s): %r", asker.name, asker.role, e.get("text", ""))
            self.say_soon(permissions.refusal(permissions.Decision(False, "visitor"), asker.name), channel)
            return
        try:
            ahead = self.queue.put(asker.user_id, Request(asker, e.get("text", ""), channel))
        except Full as full:
            msg = (f"{asker.name}, I'm still working on your last request." if full.reason == "pending"
                   else f"Sorry {asker.name}, I'm busy; please ask again in a minute.")
            self.say_soon(msg, channel)
            return
        if ahead:
            self.say_soon(f"{asker.name}, I'll get to it; {ahead} ahead of you.", channel)

    # ---------------------------------------------------------------- worker

    async def _worker(self) -> None:
        while True:
            user_id, req = await self.queue.get()
            try:
                reply = await asyncio.wait_for(self.handle(req), REQUEST_TIMEOUT_S + 15)
                if reply:
                    await self.speak(reply, req.channel, wait=10.0)
            except asyncio.CancelledError:
                raise
            except Exception:  # noqa: BLE001 - one bad request must not stop the scripter
                log.exception("request from %s failed", req.asker.name)
            finally:
                self.queue.done(user_id)
                self.handled += 1

    async def handle(self, req: Request) -> str | None:
        """One request, from choosing the object to the reply."""
        assert self.conn is not None and self.state.me is not None
        name = req.asker.name
        if isinstance(self.brain, RuleBrain) and not self.brain.understands(req.text):
            return self.brain.help_text()
        asker_avatar = self.state.avatars.get(req.asker.avatar_id)
        if asker_avatar is None:
            return None  # they left
        choice = choose_target(req.text, asker_avatar.position, self.state.objects, self.state.me.name)
        if choice.how == "ambiguous":
            return which_question(name, choice)
        if choice.how == "missing-id":
            return f"Sorry {name}, there's no object with that id here."
        if choice.object is None:
            return f"Which object, {name}? Stand next to it, or say its name or id."
        object_id = str(choice.object["id"])
        session = ScriptSession(self.conn, self.state, req.asker, object_id, pacers=self.pacers)
        decision = permissions.check(req.asker, object_id, self.state)
        if not decision.allowed:
            log.info("refusing %s on object %s: %s", name, object_id, decision.reason)
            return permissions.refusal(decision, name, session.label) or None
        log.info("%s asks for object %s (%s): %r", name, object_id, choice.how, req.text)
        self.session = session
        reply: str | None = None
        try:
            reply = await asyncio.wait_for(self.brain.work(req, session), REQUEST_TIMEOUT_S)
        except NotAllowed as e:
            return permissions.refusal(e.decision, name, session.label) or None
        except (SessionError, asyncio.TimeoutError) as e:
            log.warning("request on object %s stopped: %s", object_id, e or "timed out")
        except Exception:  # noqa: BLE001 - restore below, whatever went wrong
            log.exception("brain failed on object %s", object_id)
        finally:
            self.session = None
            outcome = await session.finish()
        log.info("object %s: %s (%d scripts set)", object_id, outcome.result, session.sets)
        if outcome.result == "restored":
            return (f"Sorry {name}, I couldn't get a working script onto {session.label}, "
                    f"so I put back what it had before.")
        if outcome.result == "restore-failed":
            return f"Sorry {name}, the new script for {session.label} doesn't run and I couldn't put the old one back."
        text = clean_reply(reply)
        if outcome.result in ("ok", "removed"):
            return text or f"Done, {name}: {session.label} has its new script, and it runs."
        return text or f"Sorry {name}, I didn't change {session.label}."

    # ------------------------------------------------------------------ main

    async def run(self, install_signals: bool = True) -> int:
        loop = asyncio.get_running_loop()
        if install_signals:
            for sig in (signal.SIGINT, signal.SIGTERM):
                loop.add_signal_handler(sig, self.stop.set)
        backoff = 1.0
        try:
            while not self.stop.is_set():
                try:
                    await self._session()
                    backoff = 1.0
                except FatalError as e:
                    log.error("%s", e)
                    return 2
                except ssl.SSLCertVerificationError as e:
                    log.error("the server's TLS certificate is not trusted (%s); use the pinned address "
                              "(#sha256=...) or --ca-file", e.verify_message)
                    return 2
                except CertificateMismatch as e:
                    log.error("%s", e)
                    return 2
                except websockets.InvalidHandshake as e:
                    log.warning("not a Tinyverse WebSocket at %s: %s", self.opts.url, e)
                except (OSError, ServerError, asyncio.TimeoutError) as e:
                    log.warning("connection failed: %s", e)
                if self.stop.is_set():
                    break
                if self.conn is not None and self.conn.kicked_reason is not None:
                    log.error("removed from the world: %s", self.conn.kicked_reason)
                    return 3
                log.info("reconnecting in %.0f s", backoff)
                try:
                    await asyncio.wait_for(self.stop.wait(), backoff)
                except asyncio.TimeoutError:
                    pass
                backoff = min(30.0, backoff * 2)
        finally:
            if install_signals:
                for sig in (signal.SIGINT, signal.SIGTERM):
                    loop.remove_signal_handler(sig)
        log.info("stopped")
        return 0

    async def _session(self) -> None:
        conn = Connection(self.opts.url, self.state, self.on_event, ca_file=self.opts.ca_file)
        token = self.opts.token or self.session_token
        hello = protocol.hello(name=self.opts.name, token=token, password=self.opts.password,
                               client_name="tinyverse-scripter/0.1", body_color=(0.35, 0.75, 0.95))
        try:
            welcome = await conn.join(hello)
        except ServerError as e:
            if e.code in FATAL_CODES:
                raise FatalError(f"the world refused to let us in: {e}") from e
            raise
        self.conn = conn
        self.session_token = welcome.get("sessionToken") or self.session_token
        me = self.state.me
        assert me is not None
        role = welcome.get("role", "")
        log.info("joined %r as %s (avatar %s, role %s)", self.state.world_name, me.name, me.id, role)
        if role != permissions.OWNER:
            log.warning("my role is %s, not owner: I can only script objects I may edit myself "
                        "(my own and unlocked ones)", role)
        if not (welcome.get("world") or {}).get("scriptsEnabled", True):
            log.warning("scripting is switched off in this world; every request will fail")
        if self.brain is None:
            self.brain = (RuleBrain(self.library) if self.opts.no_llm
                          else ClaudeBrain(me.name, self.library, self.opts.model))
        worker = asyncio.create_task(self._worker())
        try:
            stop = asyncio.create_task(self.stop.wait())
            closed = asyncio.create_task(conn.closed.wait())
            await asyncio.wait({stop, closed}, return_when=asyncio.FIRST_COMPLETED)
            stop.cancel()
            closed.cancel()
        finally:
            worker.cancel()
            try:
                await worker
            except (asyncio.CancelledError, Exception):  # noqa: BLE001
                pass
            await conn.close()

