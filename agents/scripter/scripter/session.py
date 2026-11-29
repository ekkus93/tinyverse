"""One request's work on one object: read, set, check, touch, and restore.

A `ScriptSession` is bound by the agent's code to the asker (from the chat
event) and to the target object (from `targets.choose_target`). Nothing a
brain passes in can change either: the tools below take no object id and no
identity. Every `set_script` checks the asker's rights again first, against
the world as it is at that moment.
"""

from __future__ import annotations

import asyncio
import logging
from dataclasses import dataclass, field
from typing import Any, Protocol

from tvagent import protocol
from tvagent.connection import ServerError
from tvagent.movement import wait_for_arrival
from tvagent.world import WorldState, distance, point_near

from . import permissions
from .limits import Pacer, script_pacers
from .permissions import Asker
from .targets import object_label

log = logging.getLogger(__name__)

RUNNING = "SCRIPT_STATE_RUNNING"
FAILED = "SCRIPT_STATE_FAILED"
NONE = "SCRIPT_STATE_NONE"

#: Scripts set per request, restoring not counted ("a few times at most").
MAX_SETS = 4
#: After a script is set RUNNING, wait this long and read its state again:
#: `on_start` runs on the next tick and can still fail.
SETTLE_S = 0.35
#: How long to watch what the object does after touching it.
TOUCH_WATCH_S = 1.5
#: Restoring is tried this often, this many seconds apart.
RESTORE_TRIES = 3
RESTORE_RETRY_S = 3.5
#: Stand this close to an object to touch it (the server allows 10 m).
TOUCH_REACH = 6.0


class Conn(Protocol):
    async def request(self, body: str, payload: dict[str, Any], timeout: float = 10.0) -> tuple[str, dict[str, Any]]: ...


class SessionError(Exception):
    """A tool call that cannot be carried out; the text is shown to the model."""


class NotAllowed(SessionError):
    """The asker may not (or no longer) edit the object."""

    def __init__(self, decision: permissions.Decision) -> None:
        super().__init__(f"not allowed: {decision.reason}; stop and tell the person you cannot change this object")
        self.decision = decision


@dataclass
class Outcome:
    #: "unchanged", "ok", "removed", "restored", "restore-failed"
    result: str
    info: dict[str, Any] = field(default_factory=dict)


def describe_info(info: dict[str, Any]) -> str:
    state = info.get("state", NONE)
    if state == FAILED:
        line = info.get("errorLine", 0)
        return f"FAILED at line {line}: {info.get('error', '')}" if line else f"FAILED: {info.get('error', '')}"
    if state == RUNNING:
        return "RUNNING" + (f" (last refused request: {info['error']})" if info.get("error") else "")
    return state.removeprefix("SCRIPT_STATE_")


class ScriptSession:
    def __init__(self, conn: Conn, state: WorldState, asker: Asker, object_id: str,
                 max_sets: int = MAX_SETS, settle_s: float = SETTLE_S,
                 pacers: dict[str, Pacer] | None = None) -> None:
        self.conn = conn
        #: Shared by all sessions of one connection, like the server's buckets.
        self.pacers = pacers if pacers is not None else script_pacers()
        self.state = state
        self.asker = asker
        self.object_id = str(object_id)
        self.max_sets = max_sets
        self.settle_s = settle_s
        self.original: dict[str, Any] | None = None
        self.last: dict[str, Any] | None = None
        self.sets = 0
        self.changed = False
        #: The last script set was empty on purpose ("remove the script").
        self.intended_empty = False
        self._watch: list[str] | None = None

    # ------------------------------------------------------------ helpers

    @property
    def object(self) -> dict[str, Any] | None:
        return self.state.objects.get(self.object_id)

    @property
    def label(self) -> str:
        o = self.object
        return object_label(o) if o else f"object {self.object_id}"

    def check(self) -> None:
        decision = permissions.check(self.asker, self.object_id, self.state)
        if not decision.allowed:
            raise NotAllowed(decision)

    async def _request(self, body: str, payload: dict[str, Any], reserve: int = 0) -> dict[str, Any]:
        pacer = self.pacers.get(body)
        if pacer is not None:
            await pacer.acquire(reserve)
        try:
            kind, reply = await self.conn.request(body, payload)
        except ServerError as e:
            raise SessionError(f"the world refused: {e.message or e.code}") from e
        except (ConnectionError, asyncio.TimeoutError) as e:
            raise SessionError(f"no answer from the world: {e}") from e
        return reply

    # -------------------------------------------------------------- tools

    async def begin(self) -> dict[str, Any]:
        """Checks the asker's rights and reads the script there is now (kept
        for restoring)."""
        self.check()
        self.original = await self._request("scriptGet", {"objectId": self.object_id})
        self.last = self.original
        return self.original

    async def get_script(self) -> dict[str, Any]:
        self.check()
        return await self._request("scriptGet", {"objectId": self.object_id})

    async def set_script(self, source: str) -> dict[str, Any]:
        """Sets `source` (the whole script) and returns its ScriptInfo after it
        settled. Raises NotAllowed or SessionError."""
        if self.original is None:
            await self.begin()
        if self.sets >= self.max_sets:
            raise SessionError(f"no attempts left: at most {self.max_sets} scripts per request")
        max_bytes = int(self.state.limits.get("maxScriptBytes", 16384) or 16384)
        if len(source.encode("utf-8")) > max_bytes:
            raise SessionError(f"the script is longer than {max_bytes} bytes; make it shorter")
        self.check()
        self.sets += 1
        # Keep one scriptSet token for restoring the old script.
        info = await self._request("scriptSet", {"objectId": self.object_id, "source": source}, reserve=1)
        self.changed = True
        self.intended_empty = not source.strip()
        self.last = info
        if info.get("state") == RUNNING and self.settle_s > 0:
            await asyncio.sleep(self.settle_s)
            info = await self._request("scriptGet", {"objectId": self.object_id})
            self.last = info
        return info

    async def touch(self) -> str:
        """Touches the object (walking closer first if needed) and reports
        what it did in the next moment, then the script's state."""
        obj = self.object
        if obj is None or self.state.me is None:
            raise SessionError("the object is gone")
        if not obj.get("touchable"):
            raise SessionError("the object does not react to touch (its script is not running, or has no on_touch)")
        await self._come_near(obj)
        self._watch = []
        try:
            await self._request("objectTouch", {"objectId": self.object_id})
            await asyncio.sleep(TOUCH_WATCH_S)
            seen = self._watch
        finally:
            self._watch = None
        info = await self._request("scriptGet", {"objectId": self.object_id})
        self.last = info
        what = "; ".join(seen) if seen else "nothing visible happened"
        return f"After the touch: {what}. Script state: {describe_info(info)}."

    async def look(self) -> str:
        obs = await self._request("observe", {"radius": 30.0})
        return obs.get("summary", "")

    def observe_event(self, kind: str, body: dict[str, Any]) -> None:
        """Fed every server event while a touch is being watched."""
        if self._watch is None:
            return
        if kind == "objectUpdated" and str(body.get("object", {}).get("id")) == self.object_id \
                and str(body.get("byAvatarId", "0")) == "0":
            spec = body["object"].get("spec", {})
            p = spec.get("position", {})
            self._watch.append(f"it changed (position ({p.get('x', 0):.2f}, {p.get('y', 0):.2f}, {p.get('z', 0):.2f}), "
                               f"solid {spec.get('solid', False)}, material {spec.get('material', '')}, "
                               f"text {spec.get('text', '')!r})")
        elif kind == "chatMessage":
            e = body.get("entry", {})
            if str(e.get("senderObjectId", "0")) == self.object_id:
                self._watch.append(f"it said {e.get('text', '')!r}")

    async def _come_near(self, obj: dict[str, Any]) -> None:
        me = self.state.me
        assert me is not None
        target = protocol.read_vec3(obj["spec"]["position"])
        if distance(me.position, target) <= TOUCH_REACH:
            return
        x, _, z = point_near(target, me.position, gap=2.0)
        ground = self.state.ground_y()
        await self._request("moveTo", {"target": protocol.vec3(x, ground, z), "mode": "MOVE_MODE_WALK"})
        await wait_for_arrival(self.state, (x, ground, z), tolerance=0.3)

    # ------------------------------------------------------------- finish

    async def finish(self) -> Outcome:
        """Ends the request. A script we set that does not run is replaced by
        the one that was there before; this is done by code, whatever the
        brain said."""
        if not self.changed:
            return Outcome("unchanged", self.last or {})
        state = (self.last or {}).get("state")
        if state == RUNNING:
            return Outcome("ok", self.last or {})
        if state == NONE and self.intended_empty:
            return Outcome("removed", self.last or {})
        original = self.original or {}
        # Restoring puts back what was there; the asker's rights were checked
        # for this object when we changed it. A refusal (a rate limit we did
        # not foresee, a dropped connection) is tried again a little later.
        for attempt in range(RESTORE_TRIES):
            try:
                info = await self._request("scriptSet", {"objectId": self.object_id,
                                                         "source": original.get("source", "")})
            except SessionError as e:
                log.warning("could not restore the script of object %s (try %d): %s", self.object_id, attempt + 1, e)
                if attempt + 1 < RESTORE_TRIES:
                    await asyncio.sleep(RESTORE_RETRY_S)
                continue
            self.last = info
            return Outcome("restored", info)
        log.error("gave up restoring the script of object %s", self.object_id)
        return Outcome("restore-failed", self.last or {})
