"""Who may have an object scripted: the world's own editing rules, checked in
code before every change, never left to the model.

The scripter's token usually has the owner role, so the server would let it
change any object. It must not do for someone what they could not do
themselves, so it checks the *asker's* rights here (SPEC 6 and 14.6):

* a world owner may edit any object;
* a builder needs the creator's modify permission, then ownership or an unlocked object;
* a visitor may edit nothing.

The asker is taken from the chat event the server delivered (its avatar id,
user id and the role the server reports for that avatar), never from chat
text or model output.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any

from tvagent.world import WorldState

OWNER = "ROLE_OWNER"
BUILDER = "ROLE_BUILDER"
VISITOR = "ROLE_VISITOR"


@dataclass(frozen=True)
class Asker:
    """Who asked, as the server identified them."""

    avatar_id: str
    user_id: str
    name: str
    role: str
    is_agent: bool = False


@dataclass(frozen=True)
class Decision:
    allowed: bool
    #: "ok", "visitor", "locked", "no-modify", "gone", "no-object", "unknown-role"
    reason: str


def may_edit(role: str, user_id: str, obj: dict[str, Any] | None) -> Decision:
    """Whether a user with `role` and `user_id` may edit `obj` (an ObjectInfo
    as JSON) under the world's rules."""
    if obj is None:
        return Decision(False, "no-object")
    if role == OWNER:
        return Decision(True, "ok")
    if role == BUILDER:
        origin = obj.get("origin")
        if origin is not None and not origin.get("modify", False) and origin.get("creatorId") != user_id:
            return Decision(False, "no-modify")
        if user_id and obj.get("ownerId") == user_id:
            return Decision(True, "ok")
        if not (obj.get("spec") or {}).get("locked", False):
            return Decision(True, "ok")
        return Decision(False, "locked")
    if role == VISITOR:
        return Decision(False, "visitor")
    return Decision(False, "unknown-role")


def may_ask(role: str) -> bool:
    """Whether someone with `role` could edit any object at all; visitors are
    refused before anything else happens."""
    return role in (OWNER, BUILDER)


def asker_from_chat(entry: dict[str, Any], state: WorldState) -> Asker | None:
    """The avatar that spoke a ChatEntry, with the role the server reports for
    it now; None for lines spoken by objects or by avatars we do not know."""
    if str(entry.get("senderObjectId", "0") or "0") != "0":
        return None  # an object's script speaking, never a person
    avatar = state.avatars.get(str(entry.get("senderAvatarId", "")))
    if avatar is None or not avatar.user_id or avatar.user_id != entry.get("senderUserId"):
        return None
    return Asker(avatar_id=avatar.id, user_id=avatar.user_id, name=avatar.name, role=avatar.role,
                 is_agent=avatar.is_agent)


def check(asker: Asker, object_id: str, state: WorldState) -> Decision:
    """The check made right before each change: the asker must still be in
    the world, and their *current* role (it can change while we work) must
    allow editing the object as it is *now* (it may have been locked)."""
    current = state.avatars.get(asker.avatar_id)
    if current is None or current.user_id != asker.user_id:
        return Decision(False, "gone")
    return may_edit(current.role, current.user_id, state.objects.get(object_id))


REFUSALS = {
    "visitor": "Sorry {name}, visitors can't change scripts in this world, so I can't do it for you either.",
    "no-modify": "Sorry {name}, the creator of {obj} does not allow changes to its script.",
    "locked": "Sorry {name}, {obj} is locked by its owner, so only they (or a world owner) can change its script.",
    "gone": "",
    "no-object": "Sorry {name}, I can't find that object any more.",
    "unknown-role": "Sorry {name}, I can't tell whether you may change {obj}, so I'd rather not.",
}


def refusal(decision: Decision, name: str, obj: str = "that object") -> str:
    return REFUSALS.get(decision.reason, REFUSALS["unknown-role"]).format(name=name, obj=obj)
