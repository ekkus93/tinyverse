"""The local copy of the world, fed one server message body at a time."""

import math

import pytest

from fake_peer import welcome
from tvagent.terrain import Terrain
from tvagent.world import WorldState

BIG = "18446744073709551615"


def avatar(aid, user, name, kind="CLIENT_KIND_HUMAN", pos=(0.0, 0.0, 0.0)):
    return {"id": aid, "userId": user, "name": name, "kind": kind, "role": "ROLE_VISITOR",
            "transform": {"position": {"x": pos[0], "y": pos[1], "z": pos[2]}}}


def obj(oid, owner="user-agent", name="", origin=None, **spec):
    o = {"id": oid, "ownerId": owner, "spec": {"name": name, "shape": "SHAPE_BOX", **spec}}
    if origin is not None:
        o["origin"] = origin
    return o


@pytest.fixture
def state():
    s = WorldState()
    s.apply("welcome", welcome())
    return s


def test_welcome_sets_me_and_the_world():
    s = WorldState()
    s.apply("welcome", welcome(groundSize=64.0, terrain="hills"))
    assert s.me is not None
    assert (s.me.id, s.me.user_id, s.me.name, s.me.is_agent) == ("7", "user-agent", "Agent", True)
    assert s.me.position == (1.0, 0.0, 2.0)
    assert s.world_name == "Test World"
    assert s.spawn == (1.0, 0.0, 2.0)          # y omitted in JSON: 0
    assert s.bounds_min == (-50.0, -5.0, -50.0)
    assert s.bounds_max == (50.0, 40.0, 50.0)
    assert (s.ground_size, s.terrain_name) == (64.0, "hills")
    assert s.limits == {"chatMaxChars": 500}


def test_welcome_defaults_for_omitted_ground_and_terrain(state):
    assert state.ground_size == 256.0
    assert state.terrain_name == ""
    s = WorldState()
    s.apply("welcome", welcome(groundSize=0))
    assert s.ground_size == 256.0


def test_a_new_welcome_forgets_the_previous_session(state):
    state.apply("snapshot", {"avatars": [avatar("2", "u-ada", "Ada")], "objects": [obj("10")]})
    state.terrain = Terrain(2, 4.0, [1.0] * 4)
    state.apply("welcome", welcome(avatar_id="9"))
    assert state.me.id == "9"
    assert state.avatars == {} and state.objects == {}
    assert state.terrain is None


def test_snapshot_chunks_accumulate(state):
    state.apply("snapshot", {"avatars": [avatar("2", "u-ada", "Ada")], "objects": [obj("10"), obj("11")]})
    state.apply("snapshot", {"objects": [obj(12, name="int id")], "last": True})
    assert set(state.avatars) == {"2"}
    assert set(state.objects) == {"10", "11", "12"}   # keys are strings whatever the JSON type
    assert state.objects["12"]["spec"]["name"] == "int id"


def test_create_update_delete(state):
    state.apply("objectCreated", {"object": obj("10", name="box", position={"x": 1.0})})
    assert state.objects["10"]["spec"]["name"] == "box"
    # An update carries the whole object and replaces the copy; proto3 omits
    # defaults, so a field gone from the update is back to its default.
    state.apply("objectUpdated", {"object": obj("10", name="crate")})
    assert state.objects["10"]["spec"] == {"name": "crate", "shape": "SHAPE_BOX"}
    state.apply("objectDeleted", {"id": "10"})
    assert state.objects == {}
    state.apply("objectDeleted", {"id": "999"})       # unknown id: nothing happens
    state.apply("objectUpdated", {"object": obj("11")})  # update before create: kept
    assert set(state.objects) == {"11"}


def test_64_bit_ids_round_trip_as_strings(state):
    state.apply("objectCreated", {"object": obj(BIG)})
    assert BIG in state.objects
    state.apply("objectDeleted", {"id": BIG})
    assert state.objects == {}
    state.apply("avatarJoined", {"avatar": avatar(BIG, "u-x", "X")})
    assert BIG in state.avatars
    state.apply("avatarLeft", {"avatarId": BIG})
    assert state.avatars == {}


def test_objects_with_and_without_origin(state):
    origin = {"creatorId": "user-agent", "copy": True, "modify": True}
    state.apply("snapshot", {"objects": [obj("10", origin=origin), obj("11"), obj("12", owner="u-ada")]})
    state.apply("objectCreated", {"object": obj("13")})
    assert state.objects["10"]["origin"] == origin
    assert "origin" not in state.objects["11"] and "origin" not in state.objects["13"]
    assert sorted(o["id"] for o in state.own_objects()) == ["10", "11", "13"]
    # A legacy server's update (no origin) replaces the copy like any other.
    state.apply("objectUpdated", {"object": obj("10", name="legacy")})
    assert state.objects["10"]["spec"]["name"] == "legacy"
    state.apply("objectDeleted", {"id": "11"})
    assert sorted(state.objects) == ["10", "12", "13"]


def test_avatars_join_move_update_and_leave(state):
    state.apply("avatarJoined", {"avatar": avatar("2", "u-ada", "Ada", pos=(3.0, 0.0, 4.0))})
    state.apply("avatarStates", {"states": [
        {"avatarId": "2", "transform": {"position": {"x": 6.0, "z": 8.0}, "yaw": 90.0,
                                        "velocity": {"x": 1.0}, "animation": "walk"}},
        {"avatarId": "404", "transform": {"position": {"x": 1.0}}},        # unknown: ignored
        {"avatarId": "7", "transform": {"position": {"x": 1.0, "z": 2.0}, "yaw": 45.0}},
    ]})
    ada = state.avatars["2"]
    assert (ada.position, ada.yaw, ada.velocity, ada.animation) == ((6.0, 0.0, 8.0), 90.0, (1.0, 0.0, 0.0), "walk")
    assert state.me.yaw == 45.0
    assert "404" not in state.avatars
    state.apply("avatarCorrection", {"transform": {"position": {"x": -3.0, "y": 1.0}}})
    assert state.me.position == (-3.0, 1.0, 0.0)
    state.apply("avatarUpdated", {"avatar": avatar("2", "u-ada", "Ada Lovelace")})
    assert state.avatars["2"].name == "Ada Lovelace"
    state.apply("avatarUpdated", {"avatar": avatar("7", "user-agent", "Renamed", kind="CLIENT_KIND_AGENT")})
    assert state.me.name == "Renamed" and "7" not in state.avatars
    state.apply("avatarLeft", {"avatarId": "2"})
    state.apply("avatarLeft", {"avatarId": "2"})
    assert state.avatars == {}


def test_unknown_and_reply_bodies_change_nothing(state):
    before = (dict(state.avatars), dict(state.objects), state.me)
    for kind in ("", "pong", "ack", "chatMessage", "error", "kicked", "somethingNew"):
        state.apply(kind, {"object": obj("10"), "avatar": avatar("2", "u", "U")})
    assert (dict(state.avatars), dict(state.objects), state.me) == before


def test_queries(state):
    state.apply("snapshot", {"avatars": [avatar("2", "u-ada", "Ada", pos=(4.0, 0.0, 5.0)),
                                         avatar("3", "u-adam", "Adam")]})
    assert state.find_by_name("ADA").id == "2"         # exact beats prefix
    assert state.find_by_name("adam").id == "3"
    assert state.find_by_name("Ad").id in ("2", "3")
    assert state.find_by_name("Bob") is None
    assert state.distance_to(state.avatars["2"]) == pytest.approx(math.dist((1, 0, 2), (4, 0, 5)))
    assert WorldState().distance_to(state.avatars["2"]) == math.inf
    assert WorldState().own_objects() == []
    assert state.clamp_to_bounds((100.0, -10.0, -51.0)) == (50.0, -5.0, -50.0)


def test_ground_y_flat_terrain_and_bounds(state):
    assert state.ground_y(10.0, 10.0) == 0.0
    state.terrain = Terrain(2, 4.0, [0.0, 2.0, 4.0, 100.0])
    assert state.ground_y(-2.0, -2.0) == 0.0
    assert state.ground_y(2.0, -2.0) == 2.0
    assert state.ground_y(-9.0, 9.0) == 4.0           # beyond the edge: the nearest edge's height
    assert state.ground_y(2.0, 2.0) == 40.0           # clamped to the world's top
    s = WorldState()
    s.apply("welcome", welcome(boundsMin={"x": -5.0, "y": 1.0, "z": -5.0}))
    assert s.ground_y() == 1.0                        # flat ground below the bounds: clamped up
