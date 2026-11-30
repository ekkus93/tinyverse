"""Unit tests for SPEC 17.2a without a server: colour words, picking objects
by description and several at once, and telling talk from a change."""

import pytest

from fakes import ADA, obj
from scripter.describe import canonical_colour, colour_words, describe
from scripter.intent import CHANGE, TALK, classify, is_greeting, is_object_question
from scripter.targets import choose_target, select_targets

ASKER = (1.0, 0.0, 0.0)


def rgb(r, g, b):
    return {"r": r, "g": g, "b": b, "a": 1.0}


def objects(*os):
    return {o["id"]: o for o in os}


def coloured(oid, color, name="", pos=(2, 0.5, 0), shape="SHAPE_BOX", scale=(1, 1, 1), material="", text=""):
    o = obj(oid, ADA, name, pos=pos, shape=shape)
    o["spec"]["color"] = rgb(*color)
    o["spec"]["scale"] = {"x": scale[0], "y": scale[1], "z": scale[2]}
    if material:
        o["spec"]["material"] = material
    if text:
        o["spec"]["text"] = text
    return o


# ---------------------------------------------------------------- colours

@pytest.mark.parametrize("color,expected", [
    ((1.0, 0.0, 0.0), {"red"}),
    ((0.85, 0.12, 0.1), {"red"}),
    ((1.0, 0.55, 0.0), {"orange"}),
    ((0.95, 0.9, 0.1), {"yellow"}),
    ((0.1, 0.7, 0.2), {"green"}),
    ((0.0, 0.8, 0.8), {"cyan"}),
    ((0.0, 0.0, 1.0), {"blue"}),
    ((0.1, 0.2, 0.6), {"blue", "dark blue", "dark"}),
    ((0.0, 0.0, 0.4), {"blue", "dark blue"}),
    ((0.6, 0.8, 1.0), {"blue", "light blue", "light"}),
    ((0.5, 0.1, 0.8), {"purple"}),
    ((1.0, 0.6, 0.8), {"pink"}),
    ((0.55, 0.35, 0.2), {"brown"}),
    ((0.5, 0.5, 0.5), {"grey"}),
    ((0.25, 0.25, 0.27), {"grey", "dark grey"}),
    ((0.8, 0.8, 0.8), {"grey", "light grey"}),
    ((1.0, 1.0, 1.0), {"white"}),
    ((0.97, 0.97, 0.95), {"white"}),
    ((0.0, 0.0, 0.0), {"black"}),
    ((0.05, 0.04, 0.06), {"black"}),
])
def test_colours_get_plain_words(color, expected):
    words = colour_words(rgb(*color))
    assert expected <= words, words


def test_colour_words_are_robust_not_exact():
    # Near a border both names fit, so what people say is likely to match.
    assert {"purple", "pink"} <= colour_words(rgb(0.6, 0.0, 0.6))
    assert {"blue", "cyan"} <= colour_words(rgb(0.0, 0.65, 0.95))
    # Greys are never given a hue; strong colours are never grey.
    assert not colour_words(rgb(0.5, 0.52, 0.5)) & {"green", "blue", "red"}
    assert "grey" not in colour_words(rgb(0.9, 0.1, 0.1))
    # Missing channels (proto3 JSON leaves zeros out) and junk are read as 0.
    assert "red" in colour_words({"r": 1.0}) and colour_words(None) == set()
    assert "black" in colour_words({"r": "x", "g": None})


def test_said_colours_are_canonical():
    assert canonical_colour(None, "gray") == "grey"
    assert canonical_colour("dark", "blue") == "dark blue"
    assert canonical_colour("pale", "green") == "light green"
    assert canonical_colour(None, "navy") == "dark blue"
    assert canonical_colour(None, "dark") == "dark"
    assert canonical_colour("dark", "black") == "black"
    assert canonical_colour(None, "table") is None


def test_describe():
    assert describe(coloured("1", (0.1, 0.2, 0.6), shape="SHAPE_SPHERE")) == "a dark blue sphere"
    assert describe(coloured("1", (1, 0, 0), material="MATERIAL_GLASS")) == "a red glass box"
    assert describe(coloured("1", (1, 0.55, 0), material="MATERIAL_EMISSIVE")) == "an orange glowing box"


# ------------------------------------------------------- by description

def test_by_colour_shape_material_and_size():
    objs = objects(coloured("1", (0.9, 0.1, 0.1), pos=(2, 0.5, 0), shape="SHAPE_SPHERE"),
                   coloured("2", (0.1, 0.2, 0.6), pos=(2, 0.5, 0.5), shape="SHAPE_SPHERE"),
                   coloured("3", (0.1, 0.2, 0.6), pos=(2, 0.5, -0.5), material="MATERIAL_GLASS"),
                   coloured("4", (0.5, 0.5, 0.5), pos=(3, 1, 0), scale=(3, 2, 3)),
                   coloured("5", (0.5, 0.5, 0.5), pos=(3, 0.5, 0.4), scale=(0.3, 0.3, 0.3)))
    pick = lambda t: choose_target(t, ASKER, objs, "Scripter")  # noqa: E731
    assert pick("Scripter, make the red ball bounce").object["id"] == "1"
    assert pick("make the dark blue ball glow").object["id"] == "2"
    assert pick("make the navy sphere glow").object["id"] == "2"
    assert pick("make the glass box glow").object["id"] == "3"
    assert pick("make the blue box glow").object["id"] == "3"
    assert pick("make the big grey box spin").object["id"] == "4"
    assert pick("make the tiny gray box spin").object["id"] == "5"
    assert pick("make the red one blink").object["id"] == "1"
    c = pick("make the green ball glow")
    assert c.how == "no-match" and c.phrase == "green ball"
    c = pick("make the blue thing glow")
    assert c.how == "ambiguous" and {o["id"] for o in c.candidates} == {"2", "3"}


def test_by_floating_text():
    objs = objects(coloured("1", (1, 1, 1), "sign", pos=(2, 1, 0), text="Welcome to the island"),
                   coloured("2", (1, 1, 1), "sign", pos=(2, 1, 0.4), text="Shop: open 9-5"))
    assert choose_target("make the sign that says welcome blink", ASKER, objs).object["id"] == "1"
    assert choose_target('make the "shop: open 9-5" sign blink', ASKER, objs).object["id"] == "2"
    assert choose_target("make the sign blink", ASKER, objs).how == "ambiguous"


def test_a_name_with_a_colour_in_front():
    objs = objects(coloured("1", (0.9, 0.1, 0.1), "door", pos=(2, 1, 0)),
                   coloured("2", (0.1, 0.6, 0.2), "door", pos=(2, 1, 0.3)))
    assert choose_target("Scripter, make the green door open", ASKER, objs, "Scripter").object["id"] == "2"


# ---------------------------------------------------------- several at once

def test_several_objects_in_one_request():
    objs = objects(obj("7", ADA, "button", pos=(4, 0.5, 2)), obj("8", ADA, "front door", pos=(6, 1, 0)),
                   obj("9", ADA, "lamp", pos=(1.5, 0.5, 0.5)))
    sel = select_targets("Scripter, make the button open the door", ASKER, objs, "Scripter")
    assert sel.how == "found" and sel.ids == ["7", "8"]
    assert sel.heads == {"7": "button", "8": "door"} and sel.positions["7"] < sel.positions["8"]
    # "this" stands for the nearest notable object not already named.
    sel = select_targets("Scripter, make this open the front door", ASKER, objs, "Scripter")
    assert sel.ids == ["8", "9"] and sel.heads["9"] == "this"
    # "it" after a named object is that object, not another one.
    sel = select_targets("make the lamp glow when it is touched", ASKER, objs)
    assert sel.ids == ["9"]
    # The same object named twice is one object.
    assert select_targets("make the lamp blink, and the lamp beep", ASKER, objs).ids == ["9"]
    # Ids and names mix.
    assert select_targets("make object 8 open when the lamp is touched", ASKER, objs).ids == ["8", "9"]


def test_one_unclear_mention_makes_it_ask():
    objs = objects(obj("7", ADA, "button", pos=(2, 0.5, 0)), obj("8", ADA, "door", pos=(4, 1, 0)),
                   obj("9", ADA, "door", pos=(4, 1, 0.3)))
    sel = select_targets("make the button open the door", ASKER, objs)
    assert sel.how == "ambiguous" and {o["id"] for o in sel.problem.candidates} == {"8", "9"}
    assert select_targets("make object 99 open the door", ASKER, objs).how == "missing-id"


# ------------------------------------------------------------------ intent

@pytest.mark.parametrize("text,kind", [
    ("Scripter, make this a door", CHANGE),
    ("Scripter, the lamp should glow", CHANGE),
    ("Scripter, can you make the lamp glow?", CHANGE),
    ("Scripter, turn object 5 into a counter", CHANGE),
    ("Scripter, remove the lamp's script", CHANGE),
    ("Scripter, make the button open the door", CHANGE),
    ("I want the lamp to blink, Scripter", CHANGE),
    ("Hello Scripter!", TALK),
    ("hi scripter", TALK),
    ("Scripter, what can you do?", TALK),
    ("Scripter, how does this door work?", TALK),
    ("Scripter, what does the lamp do?", TALK),
    ("Scripter, how do I make a door?", TALK),
    ("thanks Scripter", TALK),
    ("Scripter, who are you?", TALK),
])
def test_talk_or_change(text, kind):
    assert classify(text, "Scripter") == kind


def test_talk_kinds():
    assert is_greeting("Hello Scripter!", "Scripter") and is_greeting("Scripter, good morning", "Scripter")
    assert not is_greeting("Scripter, what can you do?", "Scripter")
    assert is_object_question("Scripter, how does this door work?", "Scripter")
    assert is_object_question("what does the lamp do?")
    assert not is_object_question("Scripter, what can you do?", "Scripter")


def test_what_anyone_sees_says_seat_and_water():
    from scripter.talk import TalkObject
    pond = coloured("7", (0.2, 0.4, 0.9), name="pond")
    pond["spec"]["water"] = True
    seen = TalkObject(pond, may_edit=False).visible()
    assert seen["water"] is True and seen["seat"] is False
    plain = TalkObject(coloured("8", (1, 0, 0)), may_edit=False).visible()
    assert plain["water"] is False
