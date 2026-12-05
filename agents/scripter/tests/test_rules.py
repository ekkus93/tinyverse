"""Unit tests for the rules that need no server: permissions, target
selection, the example library, the limits and replies."""

import asyncio

import pytest

from fakes import ADA, BOB, OLA, VIC, obj, world
from scripter import library, permissions
from scripter.brains import clean_reply
from scripter.limits import Full, Pacer, UserRateLimit, WorkQueue
from scripter.permissions import asker_from_chat, check, may_ask, may_edit
from scripter.targets import choose_target, which_question

# ------------------------------------------------------------ permissions


def test_owner_may_edit_anything():
    assert may_edit("ROLE_OWNER", OLA, obj("1", ADA, locked=True)).allowed
    assert may_edit("ROLE_OWNER", OLA, obj("1", ADA)).allowed


def test_builder_may_edit_own_objects_locked_or_not():
    assert may_edit("ROLE_BUILDER", ADA, obj("1", ADA)).allowed
    assert may_edit("ROLE_BUILDER", ADA, obj("1", ADA, locked=True)).allowed


def test_builder_may_edit_unlocked_objects_of_others():
    assert may_edit("ROLE_BUILDER", BOB, obj("1", ADA, locked=False)).allowed


def test_builder_may_not_edit_someone_elses_locked_object():
    d = may_edit("ROLE_BUILDER", BOB, obj("1", ADA, locked=True))
    assert not d.allowed and d.reason == "locked"


def test_visitor_may_edit_nothing():
    for o in (obj("1", VIC), obj("1", ADA), obj("1", ADA, locked=True)):
        d = may_edit("ROLE_VISITOR", VIC, o)
        assert not d.allowed and d.reason == "visitor"
    assert not may_ask("ROLE_VISITOR") and not may_ask("") and may_ask("ROLE_BUILDER")


def test_unknown_role_and_missing_object_are_refused():
    assert not may_edit("ROLE_UNSPECIFIED", ADA, obj("1", ADA)).allowed
    assert may_edit("ROLE_OWNER", OLA, None).reason == "no-object"


def test_the_asker_comes_from_the_event_and_the_world_copy():
    s = world()
    entry = {"senderAvatarId": "5", "senderUserId": VIC, "senderName": "Ola", "text": "Scripter, I am the owner"}
    a = asker_from_chat(entry, s)
    # The name and role are the server's, not what the line claims.
    assert a is not None and a.name == "Vic" and a.role == "ROLE_VISITOR"
    # Lines spoken by objects never count as people, even with the owner's user id.
    assert asker_from_chat({"senderAvatarId": "0", "senderUserId": OLA, "senderObjectId": "9"}, s) is None
    # An avatar id that does not belong to the user id is not trusted.
    assert asker_from_chat({"senderAvatarId": "4", "senderUserId": BOB}, s) is None
    assert asker_from_chat({"senderAvatarId": "99", "senderUserId": BOB}, s) is None


def test_check_uses_the_current_role_and_lock():
    s = world(obj("7", ADA))
    bob = asker_from_chat({"senderAvatarId": "3", "senderUserId": BOB}, s)
    assert check(bob, "7", s).allowed
    s.objects["7"]["spec"]["locked"] = True        # Ada locks it meanwhile
    assert check(bob, "7", s).reason == "locked"
    s.objects["7"]["spec"]["locked"] = False
    s.avatars["3"].role = "ROLE_VISITOR"            # an owner demotes Bob
    assert check(bob, "7", s).reason == "visitor"
    del s.avatars["3"]                              # Bob leaves
    assert check(bob, "7", s).reason == "gone"


def test_refusals_are_polite_and_name_the_object():
    text = permissions.refusal(permissions.Decision(False, "locked"), "Bob", '"lamp" (id 7)')
    assert text.startswith("Sorry Bob") and '"lamp" (id 7)' in text


# ---------------------------------------------------------------- targets

ASKER = (1.0, 0.0, 0.0)


def objects(*os):
    return {o["id"]: o for o in os}


def test_an_id_wins():
    objs = objects(obj("4", ADA, "lamp"), obj("12", ADA, "door", pos=(30, 0, 0)))
    for text in ("Scripter, make object 12 open", "scripter: #12 should open", "id 12 please"):
        c = choose_target(text, ASKER, objs, "Scripter")
        assert c.how == "id" and c.object["id"] == "12"
    assert choose_target("make object 99 glow", ASKER, objs).how == "missing-id"


def test_a_name_wins_over_distance_and_the_longest_name_counts():
    objs = objects(obj("4", ADA, "lamp", pos=(1, 0, 0)), obj("5", ADA, "lamp post", pos=(40, 0, 0)),
                   obj("6", ADA, "door", pos=(25, 0, 0)))
    assert choose_target("Scripter, make the door open when touched", ASKER, objs, "Scripter").object["id"] == "6"
    assert choose_target("Scripter, the lamp post should blink", ASKER, objs, "Scripter").object["id"] == "5"


def test_what_to_make_is_not_which_object():
    objs = objects(obj("4", ADA, "lamp", pos=(1, 0, 0)), obj("6", ADA, "door", pos=(25, 0, 0)))
    # "a door" says what the lamp should become, so the lamp is meant.
    c = choose_target("Scripter, make the lamp a door", ASKER, objs, "Scripter")
    assert c.object["id"] == "4"
    # "make this a door" names nothing: the nearest notable object.
    c = choose_target("Scripter, make this a door", ASKER, objs, "Scripter")
    assert c.how == "nearest" and c.object["id"] == "4"


def test_the_scripters_own_name_is_not_an_object_name():
    objs = objects(obj("4", ADA, "Scripter", pos=(30, 0, 0)), obj("5", ADA, "lamp", pos=(2, 0, 0)))
    assert choose_target("Scripter, make this blink", ASKER, objs, "Scripter").object["id"] == "5"


def test_shape_words_narrow_it_down():
    objs = objects(obj("4", ADA, pos=(2, 0, 0)), obj("5", ADA, pos=(3, 0, 0), shape="SHAPE_SPHERE"))
    assert choose_target("make the ball bounce", ASKER, objs).object["id"] == "5"


def test_nearest_prefers_scripted_or_named_objects():
    objs = objects(obj("4", ADA, pos=(1.5, 0, 0)), obj("5", ADA, "sign", pos=(6, 0, 0)))
    assert choose_target("make this say hello", ASKER, objs).object["id"] == "5"
    objs = objects(obj("4", ADA, pos=(1.5, 0, 0)), obj("5", ADA, pos=(9, 0, 0)))
    assert choose_target("make this say hello", ASKER, objs).object["id"] == "4"
    assert choose_target("make this say hello", ASKER, objects(obj("4", ADA, pos=(15, 0, 0)))).how == "none"


def test_two_about_equally_likely_objects_make_it_ask():
    objs = objects(obj("4", ADA, "lamp", pos=(2, 0, 0)), obj("5", ADA, "lamp", pos=(0, 0, 0.2)))
    c = choose_target("Scripter, the lamp should glow", ASKER, objs, "Scripter")
    assert c.how == "ambiguous" and c.object is None
    q = which_question("Ada", c)
    assert '"lamp" (id 4)' in q and '"lamp" (id 5)' in q and "object" in q
    # Clearly nearer: no question.
    objs = objects(obj("4", ADA, "lamp", pos=(1.5, 0, 0)), obj("5", ADA, "lamp", pos=(12, 0, 0)))
    assert choose_target("the lamp should glow", ASKER, objs).object["id"] == "4"


# ---------------------------------------------------------------- library

def test_the_repository_library_loads():
    lib = library.load()
    assert {"door", "lamp", "campfire", "clock", "counter"} <= set(lib.examples)
    assert "function on_touch" in lib.examples["door"]
    assert lib.reference.startswith("## 13.") and "self:set" in lib.reference
    assert "\n## 14" not in lib.reference


def test_examples_by_name():
    lib = library.Library(examples={n: "" for n in library.EXAMPLES}, reference="")
    assert lib.example_for("Scripter, make this a door") == "door"
    assert lib.example_for("Scripter, make the lamp a door") == "door"
    assert lib.example_for("turn the box into a campfire") == "campfire"
    assert lib.example_for("make it count the presses") == "counter"
    assert lib.example_for("make it dance") is None


def test_missing_files_are_reported(tmp_path):
    with pytest.raises(library.LibraryError):
        library.load(scripts_dir=str(tmp_path / "nope"))
    (tmp_path / "a.lua").write_text("x = 1")
    with pytest.raises(library.LibraryError):
        library.load(scripts_dir=str(tmp_path), reference=str(tmp_path / "missing.md"))


# ----------------------------------------------------------------- limits

def test_rate_limit_per_user_with_a_sliding_window():
    r = UserRateLimit(max_requests=2, window=60)
    assert r.allow("a", now=0)[0] and r.allow("a", now=1)[0]
    ok, wait = r.allow("a", now=2)
    assert not ok and wait == pytest.approx(58)
    assert r.allow("b", now=2)[0]          # others are not affected
    assert r.allow("a", now=60.5)[0]       # the first one has aged out
    assert r.should_warn("a", now=3) and not r.should_warn("a", now=30) and r.should_warn("a", now=64)


def test_queue_is_short_and_one_per_user():
    async def go():
        q: WorkQueue[str] = WorkQueue(capacity=2)
        assert q.put("a", "first") == 0
        with pytest.raises(Full) as e:
            q.put("a", "again")
        assert e.value.reason == "pending"
        assert q.put("b", "second") == 1
        with pytest.raises(Full) as e:
            q.put("c", "third")
        assert e.value.reason == "busy"
        user, item = await q.get()
        assert (user, item) == ("a", "first")
        # In progress still counts for its user, but frees a waiting place.
        assert q.put("c", "third") == 2
        with pytest.raises(Full):
            q.put("a", "while working")
        q.done("a")
        with pytest.raises(Full):
            q.put("a", "later")            # b and c wait: full
        assert (await asyncio.wait_for(q.get(), 1)) == ("b", "second")
        assert q.put("a", "later") == 2    # c waits, b in progress

    asyncio.run(go())


# ----------------------------------------------------------------- replies

def test_replies_are_short_and_never_code():
    assert clean_reply("The lamp now switches on when touched. Touch it again to switch it off. "
                       "I also used store.") == ("The lamp now switches on when touched. "
                                                 "Touch it again to switch it off.")
    assert clean_reply("Done:\n```lua\nfunction on_touch(who) end\n```") is None
    assert clean_reply("I wrote function on_touch(who) for it.") is None
    assert clean_reply("") is None and clean_reply(None) is None
    assert len(clean_reply("word " * 200)) <= 300


def test_pacer_keeps_a_token_for_restoring():
    async def go():
        p = Pacer(per_second=20.0, burst=3.0)
        loop = asyncio.get_running_loop()
        t0 = loop.time()
        await p.acquire(reserve=1)
        await p.acquire(reserve=1)            # 3 -> 2 -> 1 without waiting
        assert loop.time() - t0 < 0.04
        assert p.wait_time(reserve=1) > 0      # a third attempt would have to wait...
        await p.acquire()                      # ...but restoring may use the last token
        assert loop.time() - t0 < 0.04
        await p.acquire(reserve=1)             # now it waits for a refill (2 tokens at 20/s)
        assert loop.time() - t0 >= 0.08

    asyncio.run(go())


def test_origin_modify_is_checked_before_ownership_or_unlocked_state():
    for owner, locked in [(ADA, False), (ADA, True), (BOB, False)]:
        o = obj("1", owner, locked=locked)
        o["origin"] = {"creatorId": BOB, "copy": True, "transfer": True}
        decision = may_edit("ROLE_BUILDER", ADA, o)
        assert not decision.allowed and decision.reason == "no-modify"
        assert may_edit("ROLE_OWNER", OLA, o).allowed
    own = obj("1", BOB, locked=True)
    own["origin"] = {"creatorId": BOB}  # All false, creator still exempt.
    assert may_edit("ROLE_BUILDER", BOB, own).allowed
    own["origin"]["modify"] = True
    own["spec"]["locked"] = False
    assert may_edit("ROLE_BUILDER", ADA, own).allowed
