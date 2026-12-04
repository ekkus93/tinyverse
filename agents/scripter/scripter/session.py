"""One request's work on its objects: read, set, check, touch, and restore.

A `ScriptSession` is bound by the agent's code to the asker (from the chat
event) and to the set of objects the request is about (from
`targets.select_targets`, up to four, each checked against the asker's rights
before the session was made). That set is fixed when the session is made.

The tools take an object id, but only ids in the set are accepted; any other
id is refused before anything is sent to the world. No tool takes an
identity. Every `set_script` checks the asker's rights again first, against
the object as it is at that moment (it may have been locked meanwhile).

If any script of the request does not run when the work ends, or a change
was refused part-way, every object the request changed gets its old script
back. This is done in code by `finish`, whatever the brain said.
"""

from __future__ import annotations

import asyncio
import logging
from collections.abc import Iterable
from dataclasses import dataclass, field
from typing import Any, Protocol

from tvagent import protocol
from tvagent.connection import ServerError
from tvagent.movement import wait_for_arrival
from tvagent.world import WorldState, distance, point_near

from . import permissions
from .limits import Pacer, script_pacers
from .permissions import Asker
from .targets import MAX_OBJECTS, object_label

log = logging.getLogger(__name__)

RUNNING = "SCRIPT_STATE_RUNNING"
FAILED = "SCRIPT_STATE_FAILED"
NONE = "SCRIPT_STATE_NONE"

#: Scripts set per object and request, restoring not counted ("a few times
#: at most").
MAX_SETS = 4
#: Scripts set per request, all objects together.
MAX_TOTAL_SETS = 8
#: After a script is set RUNNING, wait this long and read its state again:
#: `on_start` runs on the next tick and can still fail.
SETTLE_S = 0.35
#: How long to watch what the objects do after touching one.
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


class OutsideRequest(SessionError):
    """An object id that is not one of the request's objects."""


class NotAllowed(SessionError):
    """The asker may not (or no longer) edit an object of the request."""

    def __init__(self, decision: permissions.Decision, object_id: str = "") -> None:
        super().__init__(f"not allowed: {decision.reason}; stop and tell the person you cannot change this object")
        self.decision = decision
        self.object_id = object_id


@dataclass
class Outcome:
    #: "unchanged", "ok", "removed", "restored", "restore-failed"
    result: str
    #: The last ScriptInfo of each object the request changed.
    info: dict[str, dict[str, Any]] = field(default_factory=dict)
    #: The objects whose script did not run (why everything was put back).
    failed: list[str] = field(default_factory=list)
    #: The objects that were given their old script back.
    restored: list[str] = field(default_factory=list)


def describe_info(info: dict[str, Any]) -> str:
    state = info.get("state", NONE)
    if state == FAILED:
        line = info.get("errorLine", 0)
        return f"FAILED at line {line}: {info.get('error', '')}" if line else f"FAILED: {info.get('error', '')}"
    if state == RUNNING:
        return "RUNNING" + (f" (last refused request: {info['error']})" if info.get("error") else "")
    return state.removeprefix("SCRIPT_STATE_")


def normalise_id(object_id: Any) -> str:
    """"12", 12, "#12" and " 12 " are the same id; anything else stays as it
    is (and so matches no object of the request)."""
    text = str(object_id).strip().removeprefix("#").strip()
    return str(int(text)) if text.isdigit() else text


class ScriptSession:
    def __init__(self, conn: Conn, state: WorldState, asker: Asker, object_ids: str | Iterable[str],
                 max_sets: int = MAX_SETS, settle_s: float = SETTLE_S,
                 pacers: dict[str, Pacer] | None = None, max_total_sets: int = MAX_TOTAL_SETS) -> None:
        ids = [object_ids] if isinstance(object_ids, str) else list(object_ids)
        allowed = tuple(dict.fromkeys(normalise_id(i) for i in ids))
        if not 1 <= len(allowed) <= MAX_OBJECTS:
            raise ValueError(f"a request covers 1 to {MAX_OBJECTS} objects, not {len(allowed)}")
        self.conn = conn
        #: Shared by all sessions of one connection, like the server's buckets.
        self.pacers = pacers if pacers is not None else script_pacers()
        self.state = state
        self.asker = asker
        #: The objects of this request, fixed by the caller. Nothing else is
        #: ever read, set or touched.
        self.allowed: tuple[str, ...] = allowed
        self.max_sets = max_sets
        self.max_total_sets = max(max_total_sets, max_sets)
        self.settle_s = settle_s
        self.originals: dict[str, dict[str, Any]] = {}
        self.last: dict[str, dict[str, Any]] = {}
        self.sets_by: dict[str, int] = {}
        #: Objects this request changed, in the order it first changed them.
        self.changed: list[str] = []
        #: The last script set on an object was empty on purpose.
        self.intended_empty: dict[str, bool] = {}
        #: The first refusal of our own check, if any: the request failed.
        self.refused: NotAllowed | None = None
        #: How the request named each object, and where (from the target
        #: selection; informational, for the rule brain's pairing).
        self.heads: dict[str, str] = {}
        self.positions: dict[str, int] = {}
        self._watch: list[str] | None = None

    # ------------------------------------------------------------ helpers

    @property
    def object_id(self) -> str:
        """The first object of the request (the only one, usually)."""
        return self.allowed[0]

    @property
    def sets(self) -> int:
        return sum(self.sets_by.values())

    @property
    def original(self) -> dict[str, Any] | None:
        return self.originals.get(self.object_id)

    def object(self, object_id: str | None = None) -> dict[str, Any] | None:
        return self.state.objects.get(object_id or self.object_id)

    def label(self, object_id: str | None = None) -> str:
        oid = object_id or self.object_id
        o = self.state.objects.get(oid)
        return object_label(o) if o else f"object {oid}"

    def labels(self, ids: Iterable[str] | None = None) -> str:
        """"A", "A and B", "A, B and C"."""
        names = [self.label(i) for i in (self.allowed if ids is None else ids)]
        return names[0] if len(names) == 1 else ", ".join(names[:-1]) + " and " + names[-1]

    def resolve(self, object_id: Any) -> str:
        """The request's own id for `object_id`, or OutsideRequest. This is
        what keeps a tool argument from reaching any other object."""
        oid = normalise_id(object_id)
        if oid not in self.allowed:
            raise OutsideRequest(f"object {object_id!r} is not one of this request's objects; you may only use "
                                 f"the ids {', '.join(self.allowed)}")
        return oid

    def check(self, object_id: str | None = None) -> None:
        oid = object_id or self.object_id
        decision = permissions.check(self.asker, oid, self.state)
        if not decision.allowed:
            refused = NotAllowed(decision, oid)
            if self.refused is None:
                self.refused = refused
            raise refused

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

    async def begin(self) -> dict[str, dict[str, Any]]:
        """Checks the asker's rights on every object and reads the scripts
        there are now (kept for restoring)."""
        for oid in self.allowed:
            self.check(oid)
        for oid in self.allowed:
            if oid not in self.originals:
                self.originals[oid] = await self._request("scriptGet", {"objectId": oid})
                self.last[oid] = self.originals[oid]
        return self.originals

    async def get_script(self, object_id: Any = None) -> dict[str, Any]:
        oid = self.resolve(self.object_id if object_id is None else object_id)
        self.check(oid)
        return await self._request("scriptGet", {"objectId": oid})

    async def set_script(self, object_id: Any, source: str) -> dict[str, Any]:
        """Sets `source` (the whole script) on one object of the request and
        returns its ScriptInfo after it settled. Raises OutsideRequest,
        NotAllowed or SessionError."""
        oid = self.resolve(object_id)
        if not isinstance(source, str):
            raise SessionError("source must be a string")
        if len(self.originals) < len(self.allowed):
            await self.begin()
        if self.sets_by.get(oid, 0) >= self.max_sets:
            raise SessionError(f"no attempts left for object {oid}: at most {self.max_sets} scripts per object")
        if self.sets >= self.max_total_sets:
            raise SessionError(f"no attempts left: at most {self.max_total_sets} scripts per request")
        max_bytes = int(self.state.limits.get("maxScriptBytes", 16384) or 16384)
        if len(source.encode("utf-8")) > max_bytes:
            raise SessionError(f"the script is longer than {max_bytes} bytes; make it shorter")
        self.check(oid)
        self.sets_by[oid] = self.sets_by.get(oid, 0) + 1
        # Keep one scriptSet token per changed object for restoring them.
        reserve = len(set(self.changed) | {oid})
        info = await self._request("scriptSet", {"objectId": oid, "source": source}, reserve=reserve)
        if oid not in self.changed:
            self.changed.append(oid)
        self.intended_empty[oid] = not source.strip()
        self.last[oid] = info
        if info.get("state") == RUNNING and self.settle_s > 0:
            await asyncio.sleep(self.settle_s)
            info = await self._request("scriptGet", {"objectId": oid})
            self.last[oid] = info
        return info

    async def touch(self, object_id: Any = None) -> str:
        """Touches one object of the request (walking closer first if
        needed) and reports what the request's objects did in the next
        moment, then the touched object's script state."""
        oid = self.resolve(self.object_id if object_id is None else object_id)
        obj = self.state.objects.get(oid)
        if obj is None or self.state.me is None:
            raise SessionError("the object is gone")
        if not obj.get("touchable"):
            raise SessionError("the object does not react to touch (its script is not running, or has no on_touch)")
        await self._come_near(obj)
        self._watch = []
        try:
            await self._request("objectTouch", {"objectId": oid})
            await asyncio.sleep(TOUCH_WATCH_S)
            seen = self._watch
        finally:
            self._watch = None
        info = await self._request("scriptGet", {"objectId": oid})
        self.last[oid] = info
        what = "; ".join(seen) if seen else "nothing visible happened"
        return f"After the touch: {what}. Script state of object {oid}: {describe_info(info)}."

    async def look(self) -> str:
        obs = await self._request("observe", {"radius": 30.0})
        return obs.get("summary", "")

    def observe_event(self, kind: str, body: dict[str, Any]) -> None:
        """Fed every server event while a touch is being watched."""
        if self._watch is None:
            return
        if kind == "objectUpdated":
            o = body.get("object", {})
            oid = str(o.get("id"))
            if oid in self.allowed and str(body.get("byAvatarId", "0")) == "0":
                spec = o.get("spec", {})
                p = spec.get("position", {})
                self._watch.append(f"object {oid} changed (position ({p.get('x', 0):.2f}, {p.get('y', 0):.2f}, "
                                   f"{p.get('z', 0):.2f}), solid {spec.get('solid', False)}, material "
                                   f"{spec.get('material', '')}, text {spec.get('text', '')!r})")
        elif kind == "chatMessage":
            e = body.get("entry", {})
            oid = str(e.get("senderObjectId", "0"))
            if oid in self.allowed:
                self._watch.append(f"object {oid} said {e.get('text', '')!r}")

    async def _come_near(self, obj: dict[str, Any]) -> None:
        me = self.state.me
        assert me is not None
        target = protocol.read_vec3(obj["spec"]["position"])
        if distance(me.position, target) <= TOUCH_REACH:
            return
        x, _, z = point_near(target, me.position, gap=2.0)
        ground = self.state.ground_y(x, z)
        await self._request("moveTo", {"target": protocol.vec3(x, ground, z), "mode": "MOVE_MODE_WALK"})
        await wait_for_arrival(self.state, (x, ground, z), tolerance=0.3)

    # ------------------------------------------------------------- finish

    def _works(self, oid: str) -> bool:
        state = (self.last.get(oid) or {}).get("state")
        return state == RUNNING or (state == NONE and self.intended_empty.get(oid, False))

    async def finish(self) -> Outcome:
        """Ends the request. If a script we set does not run, or a change was
        refused part-way, every object we changed gets back the script it had
        before; this is done by code, whatever the brain said."""
        if not self.changed:
            return Outcome("unchanged", dict(self.last))
        # Read each changed object once more: a script can fail after its
        # first tick, or when another object's message reaches it.
        for oid in self.changed:
            try:
                self.last[oid] = await self._request("scriptGet", {"objectId": oid})
            except SessionError as e:
                log.warning("could not read the script of object %s again: %s", oid, e)
        failed = [oid for oid in self.changed if not self._works(oid)]
        if not failed and self.refused is None:
            removed = all(self.intended_empty.get(oid, False) for oid in self.changed)
            return Outcome("removed" if removed else "ok", {o: self.last[o] for o in self.changed})
        # Restoring puts back what was there; the asker's rights were checked
        # for each object when we changed it. A refusal (a rate limit we did
        # not foresee, a dropped connection) is tried again a little later.
        restored: list[str] = []
        lost: list[str] = []
        for oid in reversed(self.changed):
            source = (self.originals.get(oid) or {}).get("source", "")
            for attempt in range(RESTORE_TRIES):
                try:
                    self.last[oid] = await self._request("scriptSet", {"objectId": oid, "source": source})
                except SessionError as e:
                    log.warning("could not restore the script of object %s (try %d): %s", oid, attempt + 1, e)
                    if attempt + 1 < RESTORE_TRIES:
                        await asyncio.sleep(RESTORE_RETRY_S)
                    continue
                restored.append(oid)
                break
            else:
                log.error("gave up restoring the script of object %s", oid)
                lost.append(oid)
        info = {o: self.last.get(o, {}) for o in self.changed}
        return Outcome("restore-failed" if lost else "restored", info, failed=failed, restored=restored[::-1])
