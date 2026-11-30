"""Test doubles: a world copy with people and objects, a fake server that
stores scripts, and brains that follow a script instead of a model."""

from __future__ import annotations

from typing import Any

from scripter.permissions import Asker
from scripter.session import NotAllowed, ScriptSession, SessionError
from tvagent.connection import ServerError
from tvagent.world import Avatar, WorldState

ME = "user-scripter"
ADA = "user-ada"   # builder
BOB = "user-bob"   # builder
OLA = "user-ola"   # owner
VIC = "user-vic"   # visitor


def obj(oid: str, owner: str, name: str = "", pos=(0.0, 0.5, 0.0), shape: str = "SHAPE_BOX",
        locked: bool = False, scripted: bool = False, touchable: bool = False) -> dict[str, Any]:
    return {"id": oid, "ownerId": owner,
            "spec": {"name": name, "shape": shape, "position": {"x": pos[0], "y": pos[1], "z": pos[2]},
                     "scale": {"x": 1, "y": 1, "z": 1}, "locked": locked, "solid": True},
            "scripted": scripted, "touchable": touchable}


def world(*objects: dict[str, Any]) -> WorldState:
    s = WorldState()
    s.me = Avatar("1", ME, "Scripter", "CLIENT_KIND_AGENT", "ROLE_OWNER", (0.0, 0.0, 0.0))
    s.limits = {"maxScriptBytes": 16384, "maxChatChars": 500}
    for a in (Avatar("2", ADA, "Ada", "CLIENT_KIND_HUMAN", "ROLE_BUILDER", (1.0, 0.0, 0.0)),
              Avatar("3", BOB, "Bob", "CLIENT_KIND_HUMAN", "ROLE_BUILDER", (1.0, 0.0, 1.0)),
              Avatar("4", OLA, "Ola", "CLIENT_KIND_HUMAN", "ROLE_OWNER", (2.0, 0.0, 0.0)),
              Avatar("5", VIC, "Vic", "CLIENT_KIND_HUMAN", "ROLE_VISITOR", (0.0, 0.0, 2.0))):
        s.avatars[a.id] = a
    for o in objects:
        s.objects[o["id"]] = o
    return s


def asker(state: WorldState, avatar_id: str) -> Asker:
    a = state.avatars[avatar_id]
    return Asker(a.id, a.user_id, a.name, a.role, a.is_agent)


class FakeServer:
    """Answers scriptGet / scriptSet / objectTouch / observe like the server
    does, from memory. A source containing BROKEN does not compile; one
    containing FAILS_LATER is RUNNING when set but has failed by the next
    read (as when on_start raises)."""

    def __init__(self, state: WorldState, scripts: dict[str, str] | None = None) -> None:
        self.state = state
        self.scripts: dict[str, str] = dict(scripts or {})
        self.requests: list[tuple[str, dict[str, Any]]] = []

    def info(self, oid: str, first: bool = False) -> dict[str, Any]:
        src = self.scripts.get(oid, "")
        if not src:
            return {"objectId": oid, "source": "", "state": "SCRIPT_STATE_NONE", "error": "", "errorLine": 0}
        if "BROKEN" in src:
            return {"objectId": oid, "source": src, "state": "SCRIPT_STATE_FAILED",
                    "error": "unexpected symbol near 'BROKEN'", "errorLine": 1}
        if "FAILS_LATER" in src and not first:
            return {"objectId": oid, "source": src, "state": "SCRIPT_STATE_FAILED",
                    "error": "attempt to call a nil value", "errorLine": 2}
        return {"objectId": oid, "source": src, "state": "SCRIPT_STATE_RUNNING", "error": "", "errorLine": 0}

    async def request(self, body: str, payload: dict[str, Any], timeout: float = 10.0):
        self.requests.append((body, payload))
        oid = str(payload.get("objectId", ""))
        if body in ("scriptGet", "scriptSet", "objectTouch") and oid not in self.state.objects:
            raise ServerError("ERROR_CODE_NOT_FOUND", f"not found: object {oid}")
        if body == "scriptGet":
            return "scriptInfo", self.info(oid)
        if body == "scriptSet":
            self.scripts[oid] = payload["source"]
            o = self.state.objects[oid]
            o["scripted"] = bool(payload["source"])
            o["touchable"] = "on_touch" in payload["source"] and "BROKEN" not in payload["source"]
            return "scriptInfo", self.info(oid, first=True)
        if body == "objectTouch":
            return "ack", {}
        if body == "observe":
            return "observation", {"summary": "You are Scripter at (0.0, 0.0, 0.0), facing north."}
        if body == "chat":
            return "chatMessage", {"entry": {"text": payload["text"]}}
        raise AssertionError(f"unexpected request {body}")

    def sets(self) -> list[str]:
        return [p["source"] for b, p in self.requests if b == "scriptSet"]


class SequenceBrain:
    """Tries the given sources in turn until one runs; then claims success.
    If none runs it still claims success, which the code must not believe."""

    def __init__(self, sources: list[str], reply: str = "The lamp now glows when you touch it.",
                 touch: bool = False) -> None:
        self.sources = sources
        self.reply = reply
        self.touch = touch
        self.touched: str | None = None

    async def work(self, req, session: ScriptSession) -> str | None:
        await session.begin()
        for src in self.sources:
            try:
                info = await session.set_script(session.object_id, src)
            except SessionError:
                break
            if info["state"] == "SCRIPT_STATE_RUNNING":
                if self.touch:
                    self.touched = await session.touch()
                return self.reply
        return "All fixed, it works now!"


class PlanBrain:
    """Follows a plan of (object id, source) sets on several objects, then
    claims success. `between` maps a step number to something to do before
    it (lock an object, ...). A refusal of the permission check ends it."""

    def __init__(self, plan, between=None):
        self.plan = plan
        self.between = between or {}

    async def work(self, req, session: ScriptSession) -> str | None:
        await session.begin()
        for i, (oid, src) in enumerate(self.plan):
            if i in self.between:
                self.between[i]()
            try:
                await session.set_script(oid, src)
            except NotAllowed:
                raise
            except SessionError:
                pass
        return "All done, it works!"


class CrashingBrain:
    """Sets a broken script, then fails with an exception."""

    async def work(self, req, session: ScriptSession) -> str | None:
        await session.begin()
        await session.set_script(session.object_id, "BROKEN")
        raise RuntimeError("the brain fell over")
