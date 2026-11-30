"""Words for what objects look like (SPEC 17.2a): colour, shape, material and
size, so that "the dark blue box" or "the big glass ball" can pick an object.

Colours arrive as sRGB floats 0..1 (`ObjectInfo.spec.color`). They are named
by ranges of hue, lightness and saturation, never by exact values, and a
colour near the border between two names gets both ("purple" and "pink"), so
that what a person calls it is likely to match.
"""

from __future__ import annotations

import colorsys
from typing import Any

#: Hue ranges in degrees, [start, end). Red wraps around 0.
HUES: list[tuple[str, float, float]] = [
    ("red", 345.0, 15.0),
    ("orange", 15.0, 45.0),
    ("yellow", 45.0, 70.0),
    ("green", 70.0, 165.0),
    ("cyan", 165.0, 195.0),
    ("blue", 195.0, 260.0),
    ("purple", 260.0, 300.0),
    ("pink", 290.0, 345.0),
]
#: A hue this close to a range also gets that range's name.
HUE_SLACK = 8.0
#: Below this chroma (max - min channel) a colour is grey, white or black.
GREY_CHROMA = 0.1
DARK_BELOW = 0.4
LIGHT_ABOVE = 0.65

BASE_COLOURS = {name for name, _, _ in HUES} | {"brown", "grey", "white", "black"}
#: What people say, mapped to the names above.
COLOUR_SYNONYMS = {
    "gray": "grey", "silver": "grey", "violet": "purple", "lilac": "purple", "magenta": "pink",
    "teal": "cyan", "turquoise": "cyan", "aqua": "cyan", "lime": "green", "crimson": "red",
    "scarlet": "red", "gold": "yellow", "golden": "yellow", "navy": "dark blue",
}
MODIFIERS = {"dark": "dark", "deep": "dark", "light": "light", "pale": "light", "bright": ""}

MATERIAL_WORDS: dict[str, set[str]] = {
    "glass": {"MATERIAL_GLASS"}, "glassy": {"MATERIAL_GLASS"}, "transparent": {"MATERIAL_GLASS"},
    "metal": {"MATERIAL_METAL"}, "metallic": {"MATERIAL_METAL"}, "steel": {"MATERIAL_METAL"},
    "iron": {"MATERIAL_METAL"},
    "shiny": {"MATERIAL_GLOSSY", "MATERIAL_METAL"}, "glossy": {"MATERIAL_GLOSSY"},
    "polished": {"MATERIAL_GLOSSY", "MATERIAL_METAL"},
    "matte": {"MATERIAL_MATTE", "MATERIAL_UNSPECIFIED"}, "dull": {"MATERIAL_MATTE", "MATERIAL_UNSPECIFIED"},
    "glowing": {"MATERIAL_EMISSIVE"}, "emissive": {"MATERIAL_EMISSIVE"}, "lit": {"MATERIAL_EMISSIVE"},
    "luminous": {"MATERIAL_EMISSIVE"},
}
SIZE_WORDS = {
    "big": "big", "bigger": "big", "biggest": "big", "large": "big", "larger": "big", "largest": "big",
    "huge": "big", "giant": "big", "tall": "big", "taller": "big", "tallest": "big",
    "small": "small", "smaller": "small", "smallest": "small", "little": "small", "tiny": "small",
    "mini": "small", "short": "small",
}


def _channel(c: dict[str, Any], k: str) -> float:
    try:
        return min(1.0, max(0.0, float(c.get(k, 0.0) or 0.0)))
    except (TypeError, ValueError):
        return 0.0


def _hue_names(hue: float) -> list[str]:
    out = []
    for name, start, end in HUES:
        lo, hi = (start - HUE_SLACK) % 360.0, (end + HUE_SLACK) % 360.0
        inside = lo <= hue < hi if lo < hi else (hue >= lo or hue < hi)
        if inside:
            out.append(name)
    return out


def colour_words(color: dict[str, Any] | None) -> set[str]:
    """Plain words for an RGBA colour: base names ("blue"), with "dark" or
    "light" in front where it fits ("dark blue"), and "dark"/"light" alone.
    Alpha is ignored. Empty for a missing colour."""
    if not color:
        return set()
    r, g, b = (_channel(color, k) for k in "rgb")
    hue, light, _ = colorsys.rgb_to_hls(r, g, b)
    chroma = max(r, g, b) - min(r, g, b)
    bases: set[str] = set()
    if chroma < GREY_CHROMA:
        if light < 0.18:
            bases.add("black")
        elif light > 0.86:
            bases.add("white")
        else:
            bases.add("grey")
            if light < 0.25:
                bases.add("black")
            if light > 0.8:
                bases.add("white")
    else:
        degrees = hue * 360.0
        bases.update(_hue_names(degrees))
        if 5.0 <= degrees < 50.0 and light < 0.45:
            bases.add("brown")
        if (degrees >= 330.0 or degrees < 10.0) and light > 0.7:
            bases.add("pink")
        if light < 0.12:
            bases.add("black")
        if light > 0.93:
            bases.add("white")
    mods = []
    if light < DARK_BELOW:
        mods.append("dark")
    if light > LIGHT_ABOVE:
        mods.append("light")
    words = set(bases) | set(mods)
    for m in mods:
        words.update(f"{m} {b}" for b in bases if b not in ("black", "white"))
    return words


def canonical_colour(modifier: str | None, word: str) -> str | None:
    """A colour as said ("navy", "dark", "light grey") as one of the words
    `colour_words` produces, or None."""
    base = COLOUR_SYNONYMS.get(word, word)
    if " " in base:  # "navy" -> "dark blue"
        return base
    mod = MODIFIERS.get(modifier or "", "")
    if base in MODIFIERS:  # "the dark box"
        return MODIFIERS[base] or None
    if base not in BASE_COLOURS:
        return None
    return f"{mod} {base}" if mod and base not in ("black", "white") else base


def is_colour_word(word: str) -> bool:
    return word in BASE_COLOURS or word in COLOUR_SYNONYMS or word in MODIFIERS


def volume(o: dict[str, Any]) -> float:
    spec = o.get("spec") or {}
    sc = spec.get("scale") or {}
    x, y, z = (abs(float(sc.get(k, 1.0) or 0.0)) for k in "xyz")
    if spec.get("shape") == "SHAPE_PLANE":
        return x * z
    return x * y * z


def shape_word(o: dict[str, Any]) -> str:
    return str((o.get("spec") or {}).get("shape", "SHAPE_BOX") or "SHAPE_BOX").removeprefix("SHAPE_").lower()


def main_colour(o: dict[str, Any]) -> str:
    """One colour phrase for an object, for chat ("dark blue")."""
    words = colour_words((o.get("spec") or {}).get("color"))
    two = sorted((w for w in words if " " in w), key=len)
    if two:
        return two[0]
    one = sorted(w for w in words if w in BASE_COLOURS)
    return one[0] if one else ""


def describe(o: dict[str, Any]) -> str:
    """"a dark blue glass box" - how it looks, for questions and the model."""
    spec = o.get("spec") or {}
    material = str(spec.get("material", "") or "").removeprefix("MATERIAL_").lower()
    material = {"unspecified": "", "matte": "", "emissive": "glowing"}.get(material, material)
    words = [w for w in (main_colour(o), material, shape_word(o)) if w]
    text = " ".join(words)
    return ("an " if text[:1] in "aeiou" else "a ") + text
