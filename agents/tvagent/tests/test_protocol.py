"""Protocol encoding: the messages tvagent builds and how it reads replies."""

import json
import math

import pytest

from tvagent import protocol

U64_MAX = 2**64 - 1


def test_message_has_seq_and_exactly_one_body():
    msg = protocol.message(5, "chat", {"text": "hi"})
    assert msg == {"seq": 5, "chat": {"text": "hi"}}
    assert json.loads(json.dumps(msg)) == msg


def test_hello_writes_every_field_even_when_empty():
    h = protocol.hello()
    assert h == {
        "protocolVersion": 1,
        "kind": "CLIENT_KIND_AGENT",
        "name": "",
        "token": "",
        "password": "",
        "clientName": "tinyverse-agent/0.1",
        "objectOrigin": True,
    }


def test_hello_carries_credentials_name_and_colour():
    h = protocol.hello(name="Greeter", token="tok", password="pw", client_name="x/1",
                       body_color=(0.25, 0.5, 1.0))
    assert (h["name"], h["token"], h["password"], h["clientName"]) == ("Greeter", "tok", "pw", "x/1")
    assert h["appearance"] == {"bodyColor": {"r": 0.25, "g": 0.5, "b": 1.0, "a": 1.0}}
    assert "appearance" not in protocol.hello()


def test_hello_origin_opt_in_values():
    assert protocol.hello()["objectOrigin"] is True
    assert protocol.hello(object_origin=False)["objectOrigin"] is False
    assert "objectOrigin" not in protocol.hello(object_origin=None)


@pytest.mark.parametrize("value,text", [
    (1, "1"),
    ("42", "42"),
    (U64_MAX, "18446744073709551615"),
    ("18446744073709551615", "18446744073709551615"),
    (2**63 + 1, "9223372036854775809"),
])
def test_64_bit_ids_travel_as_exact_decimal_strings(value, text):
    assert protocol.short_id(value) == text
    # A JSON number this big would lose precision in many readers; ours is a string.
    encoded = json.dumps(protocol.message(3, "objectDelete", {"id": protocol.short_id(value)}))
    assert f'"id": "{text}"' in encoded


@pytest.mark.parametrize("bad", ["abc", "", None, "1.5"])
def test_short_id_rejects_non_ids(bad):
    with pytest.raises((ValueError, TypeError)):
        protocol.short_id(bad)


def test_vec3_writes_floats_for_all_three_axes():
    v = protocol.vec3(1, 2, 3)
    assert v == {"x": 1.0, "y": 2.0, "z": 3.0}
    assert all(isinstance(c, float) for c in v.values())


@pytest.mark.parametrize("raw,expected", [
    (None, (0.0, 0.0, 0.0)),
    ({}, (0.0, 0.0, 0.0)),
    ({"x": 1.5}, (1.5, 0.0, 0.0)),          # proto3 JSON omits zero fields
    ({"x": 1, "y": "2", "z": -3}, (1.0, 2.0, -3.0)),
])
def test_read_vec3_fills_omitted_zeros(raw, expected):
    assert protocol.read_vec3(raw) == expected


@pytest.mark.parametrize("yaw,y,w", [
    (0, 0.0, 1.0),
    (90, math.sin(math.radians(45)), math.cos(math.radians(45))),
    (180, 1.0, 0.0),
    (-90, -math.sin(math.radians(45)), math.cos(math.radians(45))),
])
def test_yaw_quat_is_a_unit_rotation_about_y_in_xyzw(yaw, y, w):
    q = protocol.yaw_quat(yaw)
    assert list(q) == ["x", "y", "z", "w"]
    assert q["x"] == 0.0 and q["z"] == 0.0
    assert q["y"] == pytest.approx(y, abs=1e-12)
    assert q["w"] == pytest.approx(w, abs=1e-12)
    assert math.hypot(*q.values()) == pytest.approx(1.0)


@pytest.mark.parametrize("value,expected", [
    ("red", {"r": 0.86, "g": 0.13, "b": 0.13, "a": 1.0}),
    ("  Grey ", {"r": 0.5, "g": 0.5, "b": 0.5, "a": 1.0}),
    ("#fff", {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}),
    ("#FF0000", {"r": 1.0, "g": 0.0, "b": 0.0, "a": 1.0}),
    ("#00ff0080", {"r": 0.0, "g": 1.0, "b": 0.0, "a": 128 / 255}),
    ({"r": 2.0, "g": -1.0, "b": 0.5}, {"r": 1.0, "g": 0.0, "b": 0.5, "a": 1.0}),
])
def test_parse_color(value, expected):
    assert protocol.parse_color(value) == pytest.approx(expected)


@pytest.mark.parametrize("bad", ["octarine", "#12", "#12345", "#gggggg", "#1234567", ""])
def test_parse_color_rejects_unknown(bad):
    with pytest.raises(ValueError):
        protocol.parse_color(bad)


def test_shape_and_material_enums():
    assert protocol.shape_enum("Box") == "SHAPE_BOX"
    assert protocol.shape_enum("cube") == "SHAPE_BOX"
    assert protocol.shape_enum(" ball ") == "SHAPE_SPHERE"
    assert [protocol.shape_enum(s) for s in protocol.SHAPES] == [f"SHAPE_{s.upper()}" for s in protocol.SHAPES]
    assert protocol.material_enum("GLASS") == "MATERIAL_GLASS"
    with pytest.raises(ValueError):
        protocol.shape_enum("torus")
    with pytest.raises(ValueError):
        protocol.material_enum("wood")


def test_scale_vec():
    assert protocol.scale_vec(2) == {"x": 2.0, "y": 2.0, "z": 2.0}
    assert protocol.scale_vec({"y": 3}) == {"x": 1.0, "y": 3.0, "z": 1.0}
    with pytest.raises(ValueError):
        protocol.scale_vec("big")


@pytest.mark.parametrize("name", protocol.SERVER_BODIES)
def test_body_of_finds_every_server_body(name):
    assert protocol.body_of({"replyTo": 3, name: {"k": 1}}) == (name, {"k": 1})


def test_body_of_empty_or_unknown():
    # An empty body (all fields default) is written as {} or null.
    assert protocol.body_of({"pong": None}) == ("pong", {})
    assert protocol.body_of({"ack": {}}) == ("ack", {})
    assert protocol.body_of({"replyTo": 2}) == ("", {})
    assert protocol.body_of({"somethingNew": {"x": 1}}) == ("", {})
