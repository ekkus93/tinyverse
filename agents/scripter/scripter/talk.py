"""Small talk and questions (SPEC 17.2a): anyone, visitors included, gets a
short friendly answer. Nothing here can change the world: answering uses no
tool, and the brain only sees what code put in the `TalkContext`.

A script's source is readable only by those who may edit its object
(`ScriptGet`), so code reads a source only for objects the asker may edit.
For the others the context says what anyone can see (name, looks, floating
text, whether it is scripted and reacts to touch), never the source.
"""

from __future__ import annotations

import logging
from dataclasses import dataclass, field
from typing import Any

from tvagent.connection import ServerError
from tvagent.world import WorldState

from . import permissions
from .describe import describe
from .limits import Pacer
from .permissions import Asker
from .targets import object_label, select_targets

log = logging.getLogger(__name__)

#: Objects described in a talk context at most.
MAX_TALK_OBJECTS = 4


@dataclass
class TalkObject:
    object: dict[str, Any]
    may_edit: bool
    #: The ScriptInfo, only when the asker may edit the object.
    script: dict[str, Any] | None = None

    @property
    def label(self) -> str:
        return object_label(self.object)

    def visible(self) -> dict[str, Any]:
        """What anyone in the world can see of the object."""
        o = self.object
        spec = o.get("spec") or {}
        sc = spec.get("scale") or {}
        return {"id": str(o.get("id")), "name": spec.get("name", ""), "looks": describe(o),
                "size_m": [sc.get("x", 1), sc.get("y", 1), sc.get("z", 1)],
                "floating_text": spec.get("text", ""), "scripted": bool(o.get("scripted")),
                "reacts_to_touch": bool(o.get("touchable")), "seat": bool(spec.get("seat", False)),
                "water": bool(spec.get("water", False))}


@dataclass
class TalkContext:
    asker: Asker
    #: The asker may ask for changes at all (owner or builder).
    may_change: bool
    objects: list[TalkObject] = field(default_factory=list)


async def build(conn: Any, state: WorldState, asker: Asker, text: str, my_name: str,
                pacers: dict[str, Pacer] | None = None) -> TalkContext:
    """The objects a question is about (if any it names or means by "this"),
    and the scripts of those the asker may edit."""
    ctx = TalkContext(asker=asker, may_change=permissions.may_ask(asker.role))
    me_avatar = state.avatars.get(asker.avatar_id)
    if me_avatar is None:
        return ctx
    sel = select_targets(text, me_avatar.position, state.objects, my_name)
    objects = sel.objects if sel.how == "found" else (sel.problem.candidates if sel.problem else [])
    for o in objects[:MAX_TALK_OBJECTS]:
        oid = str(o["id"])
        decision = permissions.check(asker, oid, state)
        item = TalkObject(o, decision.allowed)
        if decision.allowed and o.get("scripted"):
            pacer = (pacers or {}).get("scriptGet")
            try:
                if pacer is not None:
                    await pacer.acquire()
                _, item.script = await conn.request("scriptGet", {"objectId": oid})
            except (ServerError, ConnectionError, TimeoutError) as e:
                log.warning("could not read the script of object %s: %s", oid, e)
        ctx.objects.append(item)
    return ctx
