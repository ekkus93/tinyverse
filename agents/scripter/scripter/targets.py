"""Which objects a request is about (SPEC 17.2 and 17.2a).

A request names up to four objects: by id ("object 12"), by name (the
longest that matches, or the last word of a longer name: "door" for "front
door"), by shape ("the ball"), or by description: colour, material and size
words before the noun ("the big dark blue box", "the glass ball", "the red
one") and floating text ("the sign that says welcome", or a quoted phrase).
Failing all of these, "this" or "it" is the scripted or named object nearest
to the asker. When two objects are about equally likely for one mention,
nobody guesses: the scripter asks which, by name and id.

This is code, not the model: it decides which objects the model may see and
script at all (see `session.ScriptSession`).
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from typing import Any

from tvagent.protocol import read_vec3
from tvagent.world import Vec, distance

from .describe import (MATERIAL_WORDS, SIZE_WORDS, canonical_colour, colour_words, describe, is_colour_word,
                       volume)

#: Objects further than this from the asker are not picked by "this" or "it",
#: nor by shape or description alone.
NEAR_RADIUS = 20.0
#: Unnamed, unscripted objects are picked only when this close.
PLAIN_RADIUS = 10.0
#: At most this many objects per request.
MAX_OBJECTS = 4

SHAPE_WORDS = {"box": "SHAPE_BOX", "cube": "SHAPE_BOX", "crate": "SHAPE_BOX", "block": "SHAPE_BOX",
               "sphere": "SHAPE_SPHERE", "ball": "SHAPE_SPHERE", "orb": "SHAPE_SPHERE",
               "cylinder": "SHAPE_CYLINDER", "pillar": "SHAPE_CYLINDER", "post": "SHAPE_CYLINDER",
               "cone": "SHAPE_CONE", "wedge": "SHAPE_WEDGE", "ramp": "SHAPE_WEDGE",
               "plane": "SHAPE_PLANE", "tile": "SHAPE_PLANE"}
#: Nouns that stand for any object, when a description comes with them.
GENERIC_WORDS = {"one", "thing", "object"}

ID_RE = re.compile(r"(?:#|\b(?:object|id|number|no\.?)\s*#?\s*)(\d{1,19})\b", re.I)
#: A word after one of these describes what the object should become
#: ("make this a door"), so it does not name the object.
ARTICLE_BEFORE = re.compile(r"\b(?:a|an|into|like)\s+$", re.I)
WORD_RE = re.compile(r"[\w'-]+")
TEXT_AFTER_RE = re.compile(r"^\s*(?:that|which)?\s*(?:says|said|reads|saying|reading|labell?ed|"
                           r"with (?:the )?(?:text|words?|sign))\s+[\"“']?([^\"”.,!?;]+)", re.I)
QUOTED_RE = re.compile(r"[\"“]([^\"”]{2,100})[\"”]")
PRONOUN_RE = re.compile(r"\b(?:this|it)\b")


@dataclass
class Choice:
    """One mention's outcome (kept for single-object callers)."""

    object: dict[str, Any] | None = None
    #: When ambiguous: the candidates, most likely first.
    candidates: list[dict[str, Any]] = field(default_factory=list)
    #: "id", "name", "shape", "description", "text", "nearest", "ambiguous",
    #: "missing-id", "no-match", "none"
    how: str = "none"
    #: The words that named it, as said ("the big red ball").
    phrase: str = ""


@dataclass
class Mention:
    start: int
    end: int
    head: str
    kind: str  # "id", "name", "nameword", "shape", "generic", "text", "this"
    pool: list[dict[str, Any]]
    colours: list[str] = field(default_factory=list)
    materials: list[set[str]] = field(default_factory=list)
    size: str = ""
    text: str = ""
    phrase: str = ""


@dataclass
class Selection:
    """All the objects a request is about, in the order they were mentioned,
    or the reason there are none."""

    objects: list[dict[str, Any]] = field(default_factory=list)
    #: For each object, the head word that named it ("door", "ball", "this").
    heads: dict[str, str] = field(default_factory=dict)
    #: Where in the request each object was mentioned (for "X opens Y").
    positions: dict[str, int] = field(default_factory=dict)
    #: "found", "ambiguous", "missing-id", "no-match", "too-many", "none"
    how: str = "none"
    #: The mention that is ambiguous or matches nothing.
    problem: Choice | None = None
    #: How each object was found ("name", "description", ...).
    found_by: dict[str, str] = field(default_factory=dict)

    @property
    def ids(self) -> list[str]:
        return [str(o["id"]) for o in self.objects]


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


def _name(o: dict[str, Any]) -> str:
    return ((o.get("spec") or {}).get("name") or "").strip().lower()


def _mentions(text: str, phrase: str) -> bool:
    """Whether `phrase` occurs in `text` as whole words, not right after
    "a"/"an"/"into" (where it says what to make, not which object)."""
    return any(True for _ in _occurrences(text, phrase))


def _occurrences(text: str, phrase: str):
    for m in re.finditer(r"(?<![\w])" + re.escape(phrase) + r"(?![\w])", text):
        if not ARTICLE_BEFORE.search(text[:m.start()]):
            yield m


def _nearest(cands: list[dict[str, Any]], origin: Vec, how: str) -> Choice:
    if not cands:
        return Choice(how="none")
    ranked = sorted(cands, key=lambda o: (distance(origin, _pos(o)), int(o.get("id", 0))))
    if len(ranked) >= 2:
        d1, d2 = distance(origin, _pos(ranked[0])), distance(origin, _pos(ranked[1]))
        if d2 - d1 < max(0.75, 0.25 * d1):
            return Choice(candidates=ranked[:3], how="ambiguous")
    return Choice(object=ranked[0], how=how)


def _clean(text: str, my_name: str) -> str:
    lowered = text.lower()
    if my_name:
        # Blank the scripter's own name out, keeping every other offset.
        lowered = re.sub(r"(?<![\w])@?" + re.escape(my_name.lower()) + r"(?![\w])",
                         lambda m: " " * len(m.group(0)), lowered)
    return lowered


def _free(spans: list[tuple[int, int]], start: int, end: int) -> bool:
    return all(end <= s or start >= e for s, e in spans)


def _descriptors(text: str, m: Mention) -> None:
    """Fills in the colour, material and size words right before the head,
    and floating text said right after it."""
    words = list(WORD_RE.finditer(text[:m.start]))
    taken: list[str] = []
    i = len(words) - 1
    edge = m.start
    while i >= 0 and len(taken) < 5:
        w = words[i].group(0)
        # Only adjectives right in front, with nothing but spaces between
        # ("make red, green ..." does not make "green" red).
        if text[words[i].end():edge].strip() or not (is_colour_word(w) or w in MATERIAL_WORDS or w in SIZE_WORDS):
            break
        taken.insert(0, w)
        edge = words[i].start()
        i -= 1
    if taken:
        m.start = words[i + 1].start()
    j = 0
    while j < len(taken):
        w = taken[j]
        nxt = taken[j + 1] if j + 1 < len(taken) else None
        if w in SIZE_WORDS:
            m.size = SIZE_WORDS[w]
        elif w in MATERIAL_WORDS:
            m.materials.append(MATERIAL_WORDS[w])
        elif nxt is not None and w in ("dark", "deep", "light", "pale", "bright") and is_colour_word(nxt):
            c = canonical_colour(w, nxt)
            if c:
                m.colours.append(c)
            j += 1
        else:
            c = canonical_colour(None, w)
            if c:
                m.colours.append(c)
        j += 1
    after = TEXT_AFTER_RE.match(text[m.end:])
    if after:
        m.text = " ".join(after.group(1).split()).strip()
        m.end += after.end()
    m.phrase = " ".join(taken + [m.head]) + (f" that says \"{m.text}\"" if m.text else "")


def _matches(o: dict[str, Any], m: Mention) -> bool:
    spec = o.get("spec") or {}
    words = colour_words(spec.get("color"))
    if any(c not in words for c in m.colours):
        return False
    material = spec.get("material") or "MATERIAL_UNSPECIFIED"
    if any(material not in ms for ms in m.materials):
        return False
    if m.text and _text_score(o, m.text) == 0:
        return False
    return True


def _text_score(o: dict[str, Any], phrase: str) -> int:
    """How many words from the start of `phrase` occur together in the
    object's floating text ("says welcome blink" still finds "Welcome to
    the island": the request goes on after the quote)."""
    shown = " " + " ".join(re.findall(r"[\w'-]+", str((o.get("spec") or {}).get("text", "")).lower())) + " "
    words = re.findall(r"[\w'-]+", phrase.lower())
    best = 0
    for k in range(1, len(words) + 1):
        if f" {' '.join(words[:k])} " in shown:
            best = k
        else:
            break
    return best


def _by_size(cands: list[dict[str, Any]], size: str) -> list[dict[str, Any]]:
    if not size or len(cands) < 2:
        return cands
    vols = [volume(o) for o in cands]
    if size == "big":
        top = max(vols)
        return [o for o, v in zip(cands, vols) if v * 1.5 >= top]
    low = min(vols)
    return [o for o, v in zip(cands, vols) if v <= low * 1.5]


def _find_mentions(text: str, origin: Vec, objects: dict[str, dict[str, Any]]) -> list[Mention]:
    spans: list[tuple[int, int]] = []
    found: list[Mention] = []
    near = [o for o in objects.values() if distance(origin, _pos(o)) <= NEAR_RADIUS]

    def add(m: Mention) -> None:
        spans.append((m.start, m.end))
        found.append(m)

    # 1. Ids: "object 12", "#12", "id 12".
    for mm in ID_RE.finditer(text):
        obj = objects.get(str(int(mm.group(1))))
        add(Mention(mm.start(), mm.end(), mm.group(0).strip(), "id", [obj] if obj else []))
    # 2. Quoted floating text or name: the "Welcome" sign.
    for mm in QUOTED_RE.finditer(text):
        q = " ".join(mm.group(1).split())
        pool = [o for o in objects.values()
                if q in " ".join(str((o.get("spec") or {}).get("text", "")).lower().split()) or q == _name(o)]
        if pool and _free(spans, mm.start(), mm.end()):
            add(Mention(mm.start(), mm.end(), f'"{q}"', "text", pool))
    # 3. Whole names, the longest first ("lamp post" over "lamp").
    names = sorted({_name(o) for o in objects.values() if _name(o)}, key=len, reverse=True)
    for n in names:
        for mm in _occurrences(text, n):
            if _free(spans, mm.start(), mm.end()):
                add(Mention(mm.start(), mm.end(), n, "name", [o for o in objects.values() if _name(o) == n]))
    # 4. The last word of a longer name: "door" for "front door".
    last_words: dict[str, list[dict[str, Any]]] = {}
    for o in objects.values():
        parts = _name(o).split()
        if len(parts) > 1 and len(parts[-1]) >= 3:
            last_words.setdefault(parts[-1], []).append(o)
    for w, pool in last_words.items():
        for mm in _occurrences(text, w):
            if _free(spans, mm.start(), mm.end()):
                add(Mention(mm.start(), mm.end(), w, "nameword", pool))
    # 5. Shape words, and "one"/"thing" when described.
    for w, shape in SHAPE_WORDS.items():
        for mm in _occurrences(text, w):
            if _free(spans, mm.start(), mm.end()):
                add(Mention(mm.start(), mm.end(), w, "shape",
                            [o for o in near if (o.get("spec") or {}).get("shape") == shape]))
    for w in GENERIC_WORDS:
        for mm in re.finditer(r"(?<![\w])" + w + r"(?![\w])", text):
            if _free(spans, mm.start(), mm.end()):
                m = Mention(mm.start(), mm.end(), w, "generic", list(near))
                _descriptors(text, m)
                if (m.colours or m.materials or m.size or m.text) and not ARTICLE_BEFORE.search(text[:m.start]):
                    found.append(m)
                    spans.append((m.start, m.end))
    for m in found:
        if m.kind != "generic":
            _descriptors(text, m)
    # A description in front of "a"/"an" says what to make: drop it.
    found = [m for m in found if m.kind in ("id", "text") or not ARTICLE_BEFORE.search(text[:m.start])]
    found.sort(key=lambda m: m.start)
    # The "Welcome" sign: a quote right next to a noun is one mention.
    merged: list[Mention] = []
    for m in found:
        prev = merged[-1] if merged else None
        if prev is not None and "text" in (prev.kind, m.kind) and prev.kind != m.kind \
                and not text[prev.end:m.start].strip():
            quote, noun = (prev, m) if prev.kind == "text" else (m, prev)
            ids = {str(o.get("id")) for o in noun.pool}
            quote.pool = [o for o in quote.pool if str(o.get("id")) in ids] or quote.pool
            quote.start, quote.end = min(prev.start, m.start), max(prev.end, m.end)
            merged[-1] = quote
            continue
        merged.append(m)
    return merged


def _resolve(m: Mention, origin: Vec) -> Choice:
    if m.kind == "id":
        return Choice(object=m.pool[0], how="id", phrase=m.head) if m.pool else Choice(how="missing-id", phrase=m.head)
    described = bool(m.colours or m.materials or m.size or m.text)
    pool = m.pool
    cands = [o for o in pool if _matches(o, m)]
    if not cands:
        return Choice(how="no-match" if pool else "none", phrase=m.phrase)
    if m.text:
        best = max(_text_score(o, m.text) for o in cands)
        cands = [o for o in cands if _text_score(o, m.text) == best]
    cands = _by_size(cands, m.size)
    how = {"name": "name", "nameword": "name", "shape": "shape", "text": "text", "generic": "description"}[m.kind]
    if described and how in ("shape", "name"):
        how = "description" if how == "shape" else how
    choice = _nearest(cands, origin, how)
    choice.phrase = m.phrase
    return choice


def _nearest_notable(origin: Vec, objects: dict[str, dict[str, Any]], exclude: set[str]) -> Choice:
    near = [o for o in objects.values()
            if distance(origin, _pos(o)) <= NEAR_RADIUS and str(o.get("id")) not in exclude]
    notable = [o for o in near if o.get("scripted") or _name(o)]
    if notable:
        return _nearest(notable, origin, "nearest")
    plain = [o for o in near if distance(origin, _pos(o)) <= PLAIN_RADIUS]
    return _nearest(plain, origin, "nearest")


def select_targets(text: str, asker_position: Vec, objects: dict[str, dict[str, Any]],
                   my_name: str = "", max_objects: int = MAX_OBJECTS) -> Selection:
    """All the objects `text` is about, for an asker at `asker_position`."""
    lowered = _clean(text, my_name)
    mentions = _find_mentions(lowered, asker_position, objects)
    sel = Selection()

    def take(o: dict[str, Any], head: str, pos: int, how: str) -> None:
        oid = str(o["id"])
        if oid in sel.heads:
            return
        sel.objects.append(o)
        sel.heads[oid] = head
        sel.positions[oid] = pos
        sel.found_by[oid] = how

    for m in mentions:
        c = _resolve(m, asker_position)
        if c.object is None:
            sel.how, sel.problem = ("none" if c.how == "none" else c.how), c
            if c.how == "none":
                sel.how = "no-match"
                sel.problem = Choice(how="no-match", phrase=m.phrase)
            return sel
        take(c.object, m.head, m.start, c.how)
    # "this"/"it" stand for the nearest notable object, when they do not
    # come right before a mention ("this button" is the button).
    starts = {m.start for m in mentions}
    for pm in PRONOUN_RE.finditer(lowered):
        rest = lowered[pm.end():]
        if any(pm.end() + (len(rest) - len(rest.lstrip())) == s for s in starts):
            continue
        if sel.objects and pm.group(0) == "it":
            continue  # "make the lamp glow when it is touched"
        c = _nearest_notable(asker_position, objects, set(sel.heads))
        if c.object is None:
            if c.how == "ambiguous" or not sel.objects:
                sel.how, sel.problem = c.how, c
                return sel
            continue
        take(c.object, pm.group(0), pm.start(), "nearest")
        break
    if not sel.objects:
        c = _nearest_notable(asker_position, objects, set())
        if c.object is None:
            sel.how, sel.problem = c.how, c
            return sel
        take(c.object, "", 0, "nearest")
    if len(sel.objects) > max_objects:
        sel.how = "too-many"
        return sel
    sel.how = "found"
    return sel


def choose_target(text: str, asker_position: Vec, objects: dict[str, dict[str, Any]],
                  my_name: str = "") -> Choice:
    """The one object `text` is about (the first one mentioned), or why
    there is none."""
    sel = select_targets(text, asker_position, objects, my_name, max_objects=10**6)
    if sel.how != "found":
        return sel.problem or Choice(how=sel.how)
    o = sel.objects[0]
    return Choice(object=o, how=sel.found_by[str(o["id"])])


def candidate_label(o: dict[str, Any]) -> str:
    return f"{object_label(o)}, {describe(o)}"


def which_question(name: str, choice: Choice) -> str:
    labels = [candidate_label(o) for o in choice.candidates[:3]]
    listed = "; ".join(labels[:-1]) + "; or " + labels[-1] if len(labels) > 1 else labels[0]
    first = choice.candidates[0].get("id")
    if choice.phrase and choice.phrase not in ("this", "it"):
        return f"Which {choice.phrase} do you mean, {name}: {listed}? Say its id, like \"object {first}\"."
    return f"Which one, {name}: {listed}? Say its id, like \"object {first}\"."


def problem_reply(name: str, sel: Selection) -> str:
    """What to say when the selection found no usable set of objects."""
    if sel.how == "ambiguous" and sel.problem is not None:
        return which_question(name, sel.problem)
    if sel.how == "missing-id":
        return f"Sorry {name}, there's no object with that id here."
    if sel.how == "no-match" and sel.problem is not None and sel.problem.phrase:
        return f"Sorry {name}, I can't see {_article(sel.problem.phrase)} near you. Say its name or id?"
    if sel.how == "too-many":
        return f"Sorry {name}, that's more than {MAX_OBJECTS} objects for one request; please split it up."
    return f"Which object, {name}? Stand next to it, or say its name or id."


def _article(phrase: str) -> str:
    return phrase if phrase.startswith('"') else ("an " if phrase[:1] in "aeiou" else "a ") + phrase
