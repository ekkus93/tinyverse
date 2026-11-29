"""Which object a request is about (SPEC 17.2): the one it names; failing
that, the scripted or named object nearest to the asker. When two are about
equally likely, nobody guesses: the scripter asks which, by name and id."""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from typing import Any

from tvagent.protocol import read_vec3
from tvagent.world import Vec, distance

#: Objects further than this from the asker are not picked by "this" or "it".
NEAR_RADIUS = 20.0
#: Unnamed, unscripted objects are picked only when this close.
PLAIN_RADIUS = 10.0

SHAPE_WORDS = {"box": "SHAPE_BOX", "cube": "SHAPE_BOX", "crate": "SHAPE_BOX", "block": "SHAPE_BOX",
               "sphere": "SHAPE_SPHERE", "ball": "SHAPE_SPHERE", "orb": "SHAPE_SPHERE",
               "cylinder": "SHAPE_CYLINDER", "pillar": "SHAPE_CYLINDER", "post": "SHAPE_CYLINDER",
               "cone": "SHAPE_CONE", "wedge": "SHAPE_WEDGE", "ramp": "SHAPE_WEDGE",
               "plane": "SHAPE_PLANE", "tile": "SHAPE_PLANE"}

ID_RE = re.compile(r"(?:#|\b(?:object|id|number|no\.?)\s*#?\s*)(\d{1,19})\b", re.I)
#: A word after one of these describes what the object should become
#: ("make this a door"), so it does not name the object.
ARTICLE_BEFORE = re.compile(r"\b(?:a|an|into|like)\s+$", re.I)


@dataclass
class Choice:
    """The outcome: an object, or a question to ask, or nothing found."""

    object: dict[str, Any] | None = None
    #: When ambiguous: the candidates, most likely first.
    candidates: list[dict[str, Any]] = field(default_factory=list)
    #: "id", "name", "shape", "nearest", "ambiguous", "missing-id", "none"
    how: str = "none"


def object_label(o: dict[str, Any]) -> str:
    """How to call an object in chat: its name and id, or shape and id."""
    spec = o.get("spec") or {}
    name = (spec.get("name") or "").strip()
    if name:
        return f'"{name}" (id {o.get("id")})'
    shape = str(spec.get("shape", "SHAPE_BOX")).removeprefix("SHAPE_").lower()
    return f"the {shape} (id {o.get('id')})"


def _pos(o: dict[str, Any]) -> Vec:
    return read_vec3((o.get("spec") or {}).get("position"))


def _mentions(text: str, phrase: str) -> bool:
    """Whether `phrase` occurs in `text` as whole words, not right after
    "a"/"an"/"into" (where it says what to make, not which object)."""
    for m in re.finditer(r"(?<![\w])" + re.escape(phrase) + r"(?![\w])", text):
        if not ARTICLE_BEFORE.search(text[:m.start()]):
            return True
    return False


def _nearest(cands: list[dict[str, Any]], origin: Vec, how: str) -> Choice:
    if not cands:
        return Choice(how="none")
    ranked = sorted(cands, key=lambda o: (distance(origin, _pos(o)), int(o.get("id", 0))))
    if len(ranked) >= 2:
        d1, d2 = distance(origin, _pos(ranked[0])), distance(origin, _pos(ranked[1]))
        if d2 - d1 < max(0.75, 0.25 * d1):
            return Choice(candidates=ranked[:3], how="ambiguous")
    return Choice(object=ranked[0], how=how)


def choose_target(text: str, asker_position: Vec, objects: dict[str, dict[str, Any]],
                  my_name: str = "") -> Choice:
    """Picks the object `text` is about, for an asker at `asker_position`."""
    lowered = text.lower()
    if my_name:
        lowered = re.sub(r"(?<![\w])@?" + re.escape(my_name.lower()) + r"(?![\w])", " ", lowered)

    # 1. An id: "object 12", "#12", "id 12".
    m = ID_RE.search(lowered)
    if m:
        obj = objects.get(str(int(m.group(1))))
        return Choice(object=obj, how="id") if obj is not None else Choice(how="missing-id")

    # 2. A name, the longest that matches ("lamp post" over "lamp").
    named = [(o, ((o.get("spec") or {}).get("name") or "").strip().lower()) for o in objects.values()]
    hits = [(o, n) for o, n in named if n and _mentions(lowered, n)]
    if hits:
        longest = max(len(n) for _, n in hits)
        return _nearest([o for o, n in hits if len(n) == longest], asker_position, "name")

    # 3. A shape word: "the ball", "that box".
    shapes = {SHAPE_WORDS[w] for w in SHAPE_WORDS if _mentions(lowered, w)}
    if shapes:
        cands = [o for o in objects.values()
                 if (o.get("spec") or {}).get("shape") in shapes
                 and distance(asker_position, _pos(o)) <= NEAR_RADIUS]
        if cands:
            return _nearest(cands, asker_position, "shape")

    # 4. "this", "it": the nearest scripted or named object, else the nearest
    # plain one close by.
    near = [o for o in objects.values() if distance(asker_position, _pos(o)) <= NEAR_RADIUS]
    notable = [o for o in near if o.get("scripted") or ((o.get("spec") or {}).get("name") or "").strip()]
    if notable:
        return _nearest(notable, asker_position, "nearest")
    plain = [o for o in near if distance(asker_position, _pos(o)) <= PLAIN_RADIUS]
    return _nearest(plain, asker_position, "nearest")


def which_question(name: str, choice: Choice) -> str:
    labels = [object_label(o) for o in choice.candidates[:3]]
    listed = ", ".join(labels[:-1]) + " or " + labels[-1] if len(labels) > 1 else labels[0]
    first = choice.candidates[0].get("id")
    return f"Which one, {name}: {listed}? Say its id, like \"object {first}\"."
