"""Unit tests for the parts of the greeter that do not need a server."""

import math
from pathlib import Path

import pytest

from tvagent import protocol
from greeter.brains import Trigger, parse_build_request
from tvagent.policy import Heard, Memory, ReplyPolicy, SpeechLimiter, fit_chat, is_addressed
from greeter.tools import (
    ToolError,
    build_create_object,
    build_delete_object,
    build_edit_object,
    build_look,
    build_move_to,
    build_say,
)
from tvagent.world import Avatar, Proximity, WorldState, heading_from, point_near

ME = "user-me"


def state_with(*others: Avatar) -> WorldState:
    s = WorldState()
    s.apply("welcome", {
        "avatar": {"id": "1", "userId": ME, "name": "Greeter", "kind": "CLIENT_KIND_AGENT",
                   "transform": {"position": {"x": 0, "y": 0, "z": 0}}},
        "world": {"name": "W", "spawnPoint": {"x": 0, "y": 0, "z": 0},
                  "boundsMin": {"x": -10, "y": -1, "z": -10}, "boundsMax": {"x": 10, "y": 10, "z": 10}},
        "limits": {"walkSpeed": 2.0, "runSpeed": 6.0},
    })
    for a in others:
        s.avatars[a.id] = a
    return s


# ------------------------------------------------------------- messages

def test_hello_is_an_agent_hello():
    h = protocol.hello(name="G", token="t", body_color=(1, 0, 0))
    assert h["protocolVersion"] == 1
    assert h["kind"] == "CLIENT_KIND_AGENT"
    assert h["token"] == "t" and h["name"] == "G"
    assert h["appearance"]["bodyColor"] == {"r": 1, "g": 0, "b": 0, "a": 1.0}
    assert protocol.message(7, "hello", h) == {"seq": 7, "hello": h}


def test_body_of_finds_the_body():
    assert protocol.body_of({"replyTo": 3, "ack": {}}) == ("ack", {})
    assert protocol.body_of({"replyTo": 0, "pong": {"clientTimeMs": "1"}})[0] == "pong"
    assert protocol.body_of({"replyTo": 0}) == ("", {})


def test_colours_are_srgb_floats():
    assert protocol.parse_color("#ff8000") == pytest.approx({"r": 1.0, "g": 128 / 255, "b": 0.0, "a": 1.0})
    assert protocol.parse_color("#f00") == {"r": 1.0, "g": 0.0, "b": 0.0, "a": 1.0}
    assert protocol.parse_color("#00000080")["a"] == pytest.approx(128 / 255)
    assert protocol.parse_color("Red")["r"] == pytest.approx(0.86)
    with pytest.raises(ValueError):
        protocol.parse_color("#12")
    with pytest.raises(ValueError):
        protocol.parse_color("mauve-ish")


def test_yaw_quaternion_matches_unity():
    q = protocol.yaw_quat(90)
    assert q == pytest.approx({"x": 0.0, "y": math.sqrt(0.5), "z": 0.0, "w": math.sqrt(0.5)})
    assert protocol.yaw_quat(0) == {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}


def test_enums_and_ids():
    assert protocol.shape_enum("cube") == "SHAPE_BOX"
    assert protocol.shape_enum("Ball") == "SHAPE_SPHERE"
    assert protocol.material_enum("glass") == "MATERIAL_GLASS"
    assert protocol.short_id(12) == "12" and protocol.short_id("12") == "12"
    with pytest.raises(ValueError):
        protocol.shape_enum("torus")


# ------------------------------------------------------------- world copy

def test_world_state_follows_events():
    s = state_with()
    s.apply("snapshot", {"avatars": [{"id": "2", "userId": "u2", "name": "Ada", "kind": "CLIENT_KIND_HUMAN",
                                      "transform": {"position": {"x": 3, "y": 0, "z": 4}}}],
                         "objects": [{"id": "9", "ownerId": ME, "spec": {"shape": "SHAPE_BOX"}}], "last": True})
    assert s.distance_to(s.avatars["2"]) == pytest.approx(5.0)
    s.apply("avatarStates", {"states": [{"avatarId": "2", "transform": {"position": {"x": 0, "y": 0, "z": 1}}},
                                        {"avatarId": "1", "transform": {"position": {"x": 0, "y": 0, "z": 2},
                                                                        "animation": "walk"}}]})
    assert s.avatars["2"].position == (0, 0, 1)
    assert s.me.position == (0, 0, 2) and s.me.animation == "walk"
    assert [o["id"] for o in s.own_objects()] == ["9"]
    s.apply("objectDeleted", {"id": "9"})
    s.apply("avatarLeft", {"avatarId": "2"})
    assert not s.objects and not s.avatars
    assert s.find_by_name("ada") is None


def test_geometry_helpers():
    assert point_near((10, 0, 0), (0, 0, 0), 1.5) == pytest.approx((8.5, 0, 0))
    assert point_near((1, 0, 0), (0, 0, 0), 1.5) == (0, 0, 0)
    assert heading_from((0, 0, 0), (1, 0, 0)) == pytest.approx(90)
    assert heading_from((0, 0, 0), (0, 0, -1)) == pytest.approx(180)


# ---------------------------------------------------------------- proximity

def test_proximity_greets_once_per_visit():
    p = Proximity(greet_radius=4)
    me = (0.0, 0.0, 0.0)
    assert p.update(me, {"2": (10, 0, 0)}) == []
    assert p.update(me, {"2": (3, 0, 0)}) == ["2"]
    assert p.update(me, {"2": (2, 0, 0)}) == []  # still the same visit
    assert p.update(me, {"2": (30, 0, 0)}) == []  # walked away
    assert p.update(me, {"2": (1, 0, 0)}) == []  # and back: same visit
    assert p.update(me, {}) == []  # left the world
    assert p.update(me, {"2": (1, 0, 0)}) == ["2"]  # a new visit


def test_proximity_reports_several_in_id_order():
    p = Proximity(greet_radius=4)
    assert p.update((0, 0, 0), {"10": (1, 0, 0), "9": (0, 0, 1), "11": (5, 0, 0)}) == ["9", "10"]
    assert p.greeted("9") and not p.greeted("11")


# ---------------------------------------------------- being a good guest

def test_speech_limiter():
    lim = SpeechLimiter(per_second=0.25, burst=3, now=0.0)
    assert [lim.allow(0.0) for _ in range(4)] == [True, True, True, False]
    assert not lim.allow(2.0)
    assert lim.allow(4.1)


def test_addressing():
    assert is_addressed("Greeter, come here", "Greeter")
    assert is_addressed("hey @greeter!", "Greeter")
    assert not is_addressed("the greeters are here", "Greeter")
    assert is_addressed("hi Old Tom", "Old Tom")
    assert not is_addressed("anything", "")


def heard(text, agent=False, channel="CHAT_CHANNEL_LOCAL", distance=3.0, user="u2"):
    return Heard(user, "Other", agent, channel, text, distance)


def test_reply_policy_for_humans():
    p = ReplyPolicy(ME, "Greeter", hear_radius=10)
    assert p.should_reply(heard("nice day"))  # local, nearby
    assert not p.should_reply(heard("nice day", distance=15))  # local, too far
    assert not p.should_reply(heard("nice day", channel="CHAT_CHANNEL_WORLD"))
    assert p.should_reply(heard("Greeter?", channel="CHAT_CHANNEL_WORLD", distance=math.inf))
    assert not p.should_reply(Heard(ME, "Greeter", True, "CHAT_CHANNEL_LOCAL", "Greeter", 0))  # myself


def test_reply_policy_stops_agent_loops():
    p = ReplyPolicy(ME, "Greeter", agent_replies=2, agent_window=300)
    assert not p.should_reply(heard("nice day", agent=True), now=0)  # not addressed
    assert p.should_reply(heard("Greeter, hi", agent=True), now=1)
    assert p.should_reply(heard("Greeter, hi", agent=True), now=2)
    assert not p.should_reply(heard("Greeter, hi", agent=True), now=3)
    assert p.should_reply(heard("Greeter, hi", agent=True, user="u3"), now=3)  # another agent
    assert p.should_reply(heard("Greeter, hi", agent=True), now=302)  # window passed


def test_memory_rolls_and_chat_fits():
    m = Memory(max_lines=3)
    assert m.transcript() == "(nothing yet)"
    for i in range(5):
        m.add(f"line {i}\nwith newline")
    assert m.transcript().splitlines() == ["line 2 with newline", "line 3 with newline", "line 4 with newline"]
    assert fit_chat("  a   b ") == "a b"
    assert len(fit_chat("x" * 600)) == 500


# ----------------------------------------------- tools to protocol messages

def test_look_and_say():
    assert build_look({}) == ("observe", {"radius": 0.0})
    assert build_look({"radius": 12}) == ("observe", {"radius": 12.0})
    with pytest.raises(ToolError):
        build_look({"radius": -1})
    assert build_say({"text": " hi  there "}) == ("chat", {"channel": "CHAT_CHANNEL_LOCAL", "text": "hi there"})
    with pytest.raises(ToolError):
        build_say({"text": "   "})


def test_move_to_person_or_point():
    ada = Avatar("2", "u2", "Ada", "CLIENT_KIND_HUMAN", "", position=(10, 0, 0))
    s = state_with(ada)
    body, payload = build_move_to({"person": "ada"}, s)
    assert body == "moveTo"
    assert payload["mode"] == "MOVE_MODE_WALK"
    assert payload["target"] == pytest.approx({"x": 8.5, "y": 0.0, "z": 0.0})
    _, payload = build_move_to({"x": 1, "z": -2, "run": True}, s)
    assert payload == {"target": {"x": 1.0, "y": 0.0, "z": -2.0}, "mode": "MOVE_MODE_RUN"}
    with pytest.raises(ToolError):
        build_move_to({"person": "Nobody"}, s)
    with pytest.raises(ToolError):
        build_move_to({"x": 1}, s)


def test_create_object_fills_a_full_spec():
    body, payload = build_create_object({"shape": "cube", "x": 1, "y": 0.5, "z": 2, "color": "#0000ff",
                                         "scale": {"x": 2, "y": 1, "z": 0.5}, "yaw_deg": 90, "name": "seat"})
    assert body == "objectCreate"
    spec = payload["spec"]
    assert spec["shape"] == "SHAPE_BOX"
    assert spec["position"] == {"x": 1.0, "y": 0.5, "z": 2.0}
    assert spec["scale"] == {"x": 2.0, "y": 1.0, "z": 0.5}
    assert spec["color"] == {"r": 0.0, "g": 0.0, "b": 1.0, "a": 1.0}
    assert spec["rotation"]["y"] == pytest.approx(math.sqrt(0.5))
    assert spec["material"] == "MATERIAL_MATTE" and spec["solid"] is True and spec["locked"] is False
    assert spec["name"] == "seat"
    with pytest.raises(ToolError):
        build_create_object({"shape": "box", "x": 0, "y": 0})
    with pytest.raises(ToolError):
        build_create_object({"shape": "torus", "x": 0, "y": 0, "z": 0})


def test_edit_and_delete_only_own_objects():
    s = state_with()
    s.objects["5"] = {"id": "5", "ownerId": ME, "spec": {"position": {"x": 1, "y": 2, "z": 3}}}
    s.objects["6"] = {"id": "6", "ownerId": "someone", "spec": {"position": {"x": 0, "y": 0, "z": 0}}}
    assert build_edit_object({"id": 5, "color": "white", "x": 4}, s) == ("objectUpdate", {
        "id": "5", "color": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "position": {"x": 4.0, "y": 2.0, "z": 3.0}})
    assert build_delete_object({"id": "5"}, s) == ("objectDelete", {"id": "5"})
    for bad in ({"id": "6"}, {"id": "7"}, {"id": "x"}):
        with pytest.raises(ToolError):
            build_delete_object(bad, s)
    with pytest.raises(ToolError):
        build_edit_object({"id": "5"}, s)  # nothing to change


def test_rule_brain_understands_build_requests():
    assert parse_build_request("Greeter, build a red box please") == {"shape": "box", "color": "red"}
    assert parse_build_request("make me a ball") == {"shape": "sphere"}
    assert parse_build_request("build something") is None
    assert parse_build_request("a red box is nice") is None
    assert Trigger("chat", "Ada", False, "hi").channel == "CHAT_CHANNEL_LOCAL"


# ------------------------------------------------- arrival and connection

def test_walking_arrives_only_on_the_ground():
    from tvagent.movement import arrival_timeout, has_arrived

    target = (1.0, 0.0, 0.0)
    assert not has_arrived((1.0, 3.49, 0.0), target)  # horizontal target reached, still falling
    assert not has_arrived((0.8, 0.0, 0.0), target)
    assert has_arrived((1.0, 0.0002, 0.0), target)
    # With the velocity: on a stage 1 m up and at rest, the walk has arrived; still coming down, not.
    assert has_arrived((1.0, 1.0, 0.0), target, velocity=(0.0, 0.0, 0.0))
    assert not has_arrived((1.0, 3.0, 0.0), target, velocity=(0.0, -10.0, 0.0))
    # 1 m at 2 m/s, with room for a detour (0.75 s), but 10 m down at 10 m/s: the descent decides.
    assert arrival_timeout((0, 10, 0), target, speed=2.0, slack=0) == pytest.approx(1.0)
    assert arrival_timeout((-7, 0, 0), target, speed=2.0, slack=0) == pytest.approx(6.0)


def test_move_to_targets_ground_level_even_from_the_air():
    s = state_with()
    s.me.position = (0.0, 5.0, 0.0)
    _, payload = build_move_to({"x": 3, "z": 4}, s)
    assert payload["target"] == {"x": 3.0, "y": 0.0, "z": 4.0}
    s.bounds_min = (-10, 2, -10)  # a world whose floor is above y = 0
    assert s.ground_y() == 2
    assert build_move_to({"x": 3, "z": 4}, s)[1]["target"]["y"] == 2.0


def test_tls_context_only_for_wss():
    import ssl

    from tvagent.connection import tls_context

    assert tls_context("ws://127.0.0.1:7878/ws") is None
    with pytest.raises(ValueError):
        tls_context("ws://127.0.0.1:7878/ws", ca_file="cert.pem")
    ctx = tls_context("wss://example.org/ws")
    assert ctx.verify_mode == ssl.CERT_REQUIRED and ctx.check_hostname


PIN = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"  # sha256("abc")


def test_pins_split_from_the_url():
    from tvagent.connection import split_pin

    assert split_pin("wss://h:1/ws") == ("wss://h:1/ws", None)
    assert split_pin(f"wss://10.0.0.2:7878/ws#sha256={PIN}") == ("wss://10.0.0.2:7878/ws", PIN)
    colons = ":".join(PIN[i:i + 2] for i in range(0, 64, 2)).upper()
    assert split_pin(f"wss://h/ws#SHA256={colons}") == ("wss://h/ws", PIN)
    for bad, needle in [(f"ws://h/ws#sha256={PIN}", "wss://"), ("wss://h/ws#top", "#sha256="),
                        ("wss://h/ws#sha256=1234", "64 hex digits")]:
        with pytest.raises(ValueError, match=needle):
            split_pin(bad)


def test_a_pinned_url_leaves_the_check_to_the_pin():
    import ssl
    from types import SimpleNamespace

    from tvagent.connection import CertificateMismatch, check_pin, tls_context

    ctx = tls_context(f"wss://192.168.1.20:7878/ws#sha256={PIN}", ca_file="ignored.pem")
    assert ctx.verify_mode == ssl.CERT_NONE and not ctx.check_hostname

    def ws_presenting(der):
        ssl_object = SimpleNamespace(getpeercert=lambda binary_form: der)
        return SimpleNamespace(transport=SimpleNamespace(get_extra_info=lambda key: ssl_object))

    check_pin(ws_presenting(b"abc"), PIN)
    check_pin(ws_presenting(b"anything"), None)
    with pytest.raises(CertificateMismatch) as e:
        check_pin(ws_presenting(b"abd"), PIN)
    assert e.value.expected == PIN and e.value.presented != PIN


def terrain_asset(n, low, high, raw):
    """A terrain asset as the server writes it (SPEC 23.1)."""
    import struct
    body = b"".join(struct.pack("<H", raw(k % n, k // n)) for k in range(n * n))
    return b"TVTR" + struct.pack("<HHff", 1, n, low, high) + body


def test_terrain_heights_match_the_servers():
    from tvagent.terrain import Terrain, decode

    small = Terrain(3, 4.0, [float(k) for k in range(9)])
    for j in range(3):
        for i in range(3):
            assert small.height_at(-2 + 2 * i, -2 + 2 * j) == j * 3 + i
    assert small.height_at(-50, -50) == 0 and small.height_at(50, 50) == 8 and small.height_at(50, 0) == 5
    cell = Terrain(2, 2.0, [0.0, 0.0, 0.0, 4.0])
    assert cell.height_at(0, 0) == pytest.approx(2.0)
    assert cell.height_at(0.5, -0.5) == pytest.approx(1.0)
    assert cell.height_at(-0.5, 0.5) == pytest.approx(1.0)

    ramp = decode(terrain_asset(3, 2.0, 10.0, lambda i, j: i * 65535 // 2), 4.0)
    assert ramp.sample(0, 1) == pytest.approx(2.0) and ramp.sample(2, 1) == pytest.approx(10.0)
    for bad in (b"", b"PNG", terrain_asset(3, 8.0, 0.0, lambda i, j: 0), terrain_asset(3, 0, 8, lambda i, j: 0)[:-1]):
        with pytest.raises(ValueError):
            decode(bad, 4.0)


TERRAIN_FIXTURE = Path(__file__).resolve().parents[3] / "server/crates/tv-server/tests/fixtures/repairs/terrain-consumers.json"


def test_terrain_agrees_with_the_runtime_on_the_shared_fixture():
    """The served bytes of each fixture map sample to the heights the server's runtime terrain gives (SPEC repairs 6)."""
    import json

    from tvagent.terrain import decode

    cases = json.loads(TERRAIN_FIXTURE.read_text())["cases"]
    assert cases, "the fixture has maps"
    for case in cases:
        served = decode(bytes.fromhex(case["served"]), case["size"])
        for x, z, runtime in case["probes"]:
            # 1e-5: the fixture rounds heights to 1e-6 (5e-7 of error), and Python computes in 64-bit floats where
            # the runtime used 32-bit ones (about 1e-6 at heights near 10 m); the largest difference seen on this
            # fixture is 1.5e-6, so 1e-5 leaves a margin of several times without hiding a wrong triangle (the
            # smallest such error on these maps is millimetres).
            assert served.height_at(x, z) == pytest.approx(runtime, abs=1e-5), (case["name"], x, z)


def test_move_to_targets_the_terrain_height():
    from tvagent.terrain import Terrain

    s = state_with()
    s.terrain = Terrain(2, 20.0, [0.0, 4.0, 0.0, 4.0])  # rising 0.2 m per metre along x
    _, payload = build_move_to({"x": 5, "z": 1}, s)
    assert payload["target"] == {"x": 5.0, "y": pytest.approx(3.0), "z": 1.0}
    assert s.ground_y(-10, 0) == 0.0
    assert s.ground_y(10, 0) == 4.0
