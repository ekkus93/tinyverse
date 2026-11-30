"""SPEC 17.2a against a fake server: several objects in one request (and the
permission cases that come with it), picking objects by description, and
small talk for everyone."""

import asyncio

from fakes import ADA, BOB, VIC, FakeServer, PlanBrain, asker, obj, world
from scripter import intent, library
from scripter.agent import Options, Scripter
from scripter.brains import Request, RuleBrain
from scripter.session import ScriptSession, SessionError

GOOD = "-- runs\nfunction on_touch(who) end\n"


def run(coro):
    return asyncio.run(coro)


def scripter_with(state, server, brain=None):
    s = Scripter(Options(url="ws://unused"), library.load(), brain=brain or RuleBrain(library.load()))
    s.state, s.conn, s.pacers = state, server, {}
    return s


def ask(s, avatar, text):
    kind = intent.classify(text, "Scripter")
    return run(s.handle(Request(asker(s.state, avatar), text, intent=kind)))


def colour(o, r, g, b):
    o["spec"]["color"] = {"r": r, "g": g, "b": b, "a": 1.0}
    return o


def two(owner_button=ADA, owner_door=ADA, door_locked=False, button_locked=False):
    return world(obj("7", owner_button, "button", pos=(2, 0.5, 0), locked=button_locked),
                 obj("8", owner_door, "door", pos=(4, 1, 0), locked=door_locked))


# ------------------------------------------------- several objects: rules

def test_rule_brain_pairs_a_button_with_a_door():
    state = two()
    server = FakeServer(state, {})
    lib = library.load()
    reply = ask(scripter_with(state, server), "2", "Scripter, make the button open the door")
    assert server.scripts["8"] == lib.pairs["door_on_message"] and "function on_message" in server.scripts["8"]
    assert server.scripts["7"] == lib.button_for("8") and 'send(DOOR, "open")' in server.scripts["7"]
    assert "local DOOR = 8" in server.scripts["7"]
    assert reply.startswith('Done, Ada: touch "button" (id 7) and "door" (id 8) slides open')


def test_pairing_finds_the_door_by_its_name_or_by_what_comes_after_open():
    state = world(obj("7", ADA, "front door", pos=(4, 1, 0)), obj("8", ADA, "lever", pos=(2, 0.5, 0)))
    server = FakeServer(state, {})
    ask(scripter_with(state, server), "2", "Scripter, make the lever open the door")
    assert "local DOOR = 7" in server.scripts["8"] and "on_message" in server.scripts["7"]
    state = world(obj("7", ADA, "vault", pos=(4, 1, 0)), obj("8", ADA, "lever", pos=(2, 0.5, 0)))
    server = FakeServer(state, {})
    ask(scripter_with(state, server), "2", "Scripter, make the lever open the vault")
    assert "local DOOR = 7" in server.scripts["8"]


def test_pairing_objects_of_different_owners_is_explained_not_done():
    state = two(owner_button=BOB)
    server = FakeServer(state, {})
    reply = ask(scripter_with(state, server), "2", "Scripter, make the button open the door")
    assert server.sets() == [] and "different owners" in reply


def test_rule_brain_says_what_it_cannot_do_with_several_objects():
    state = two()
    server = FakeServer(state, {})
    reply = ask(scripter_with(state, server), "2", "Scripter, make the button and the door a lamp")
    assert server.sets() == [] and "one object at a time" in reply


# --------------------------------------- several objects: who may do what

def test_a_set_with_a_locked_object_is_refused_whole():
    state = two(owner_button=BOB, owner_door=ADA, door_locked=True)   # Bob's button, Ada's locked door
    server = FakeServer(state, {"8": "-- Ada's door\n"})
    reply = ask(scripter_with(state, server, PlanBrain([("7", GOOD), ("8", GOOD)])), "3",
                "Scripter, make the button open the door")
    assert server.sets() == [] and server.requests == []
    assert reply.startswith("Sorry Bob") and '"door" (id 8) is locked' in reply and "changed nothing" in reply


def test_a_lock_taken_mid_request_puts_back_what_was_changed():
    state = two(owner_button=ADA, owner_door=ADA)
    server = FakeServer(state, {"7": "-- old button\n", "8": "-- old door\n"})

    def ada_locks():
        state.objects["8"]["spec"]["locked"] = True

    brain = PlanBrain([("7", GOOD), ("8", GOOD)], between={1: ada_locks})
    reply = ask(scripter_with(state, server, brain), "3", "Scripter, make the button open the door")  # Bob asks
    assert server.sets() == [GOOD, "-- old button\n"]            # the door was never touched
    assert server.scripts == {"7": "-- old button\n", "8": "-- old door\n"}
    assert reply.startswith("Sorry Bob") and "locked" in reply and 'put back the old script of "button"' in reply


def test_an_id_outside_the_set_is_refused_and_does_not_count_as_a_change():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)), obj("9", BOB, "safe", pos=(3, 0.5, 0), locked=True))
    server = FakeServer(state, {})
    session = ScriptSession(server, state, asker(state, "2"), ["7"], settle_s=0)
    run(session.begin())
    for bad in ("9", 9, "#9"):
        try:
            run(session.set_script(bad, GOOD))
        except SessionError as e:
            assert "not one of this request's objects" in str(e)
        else:
            raise AssertionError("an id outside the set was accepted")
    assert server.sets() == [] and session.changed == [] and session.refused is None


def test_one_script_that_does_not_run_puts_back_every_object():
    state = two()
    server = FakeServer(state, {"7": "-- old button\n", "8": "-- old door\n"})
    brain = PlanBrain([("8", GOOD)] + [("7", f"BROKEN {i}") for i in range(6)])
    reply = ask(scripter_with(state, server, brain), "2", "Scripter, make the button open the door")
    assert server.scripts == {"7": "-- old button\n", "8": "-- old door\n"}
    assert "put back" in reply and "works" not in reply


def test_a_script_that_fails_after_its_first_tick_is_caught_at_the_end():
    state = two()
    server = FakeServer(state, {})
    brain = PlanBrain([("8", GOOD), ("7", "FAILS_LATER")])
    session_box = {}

    class Keep(PlanBrain):
        async def work(self, req, session):
            session.settle_s = 0              # the failure shows only on the final read
            session_box["s"] = session
            return await super().work(req, session)

    reply = ask(scripter_with(state, server, Keep(brain.plan)), "2", "Scripter, make the button open the door")
    assert server.scripts == {"7": "", "8": ""} and "put back" in reply
    assert session_box["s"].changed == ["8", "7"]


def test_at_most_four_objects_per_request():
    state = world(*(obj(str(i), ADA, n, pos=(i, 0.5, 0)) for i, n in
                    enumerate(["ant", "bee", "cat", "dog", "elk"], start=1)))
    server = FakeServer(state, {})
    reply = ask(scripter_with(state, server), "2", "Scripter, make the ant, bee, cat, dog and elk a lamp")
    assert "more than 4 objects" in reply and server.sets() == []


# ------------------------------------------------------------ descriptions

def test_a_request_by_colour_picks_that_object():
    state = world(colour(obj("7", ADA, pos=(2, 0.5, 0), shape="SHAPE_SPHERE"), 0.9, 0.1, 0.1),
                  colour(obj("8", ADA, pos=(2, 0.5, 0.3), shape="SHAPE_SPHERE"), 0.1, 0.15, 0.55))
    server = FakeServer(state, {})
    lib = library.load()
    reply = ask(scripter_with(state, server), "2", "Scripter, make the dark blue ball a lamp")
    assert server.scripts == {"8": lib.examples["lamp"]} and "(id 8) is now a lamp" in reply
    reply = ask(scripter_with(state, server), "2", "Scripter, make the green ball a lamp")
    assert reply.startswith("Sorry Ada, I can't see a green ball near you")
    reply = ask(scripter_with(state, server), "2", "Scripter, make the ball a lamp")
    assert reply.startswith("Which ball do you mean, Ada") and "a red sphere" in reply and "a dark blue sphere" in reply


# ------------------------------------------------------------ small talk

def test_visitors_get_small_talk_but_no_changes():
    async def go():
        state = world(obj("8", ADA, "door", pos=(0, 1, 3), scripted=True, touchable=True))
        server = FakeServer(state, {"8": "-- secret\n"})
        s = scripter_with(state, server)

        def chat(text):
            s.consider_chat({"senderAvatarId": "5", "senderUserId": VIC, "senderObjectId": "0",
                             "text": text, "channel": "CHAT_CHANNEL_LOCAL"})

        chat("Scripter, make the door a lamp")
        await asyncio.sleep(0.01)
        refused = [p["text"] for b, p in server.requests if b == "chat"]
        assert len(s.queue) == 0 and refused[0].startswith("Sorry Vic, visitors can't change")
        chat("Hello Scripter!")
        assert len(s.queue) == 1
        user, req = await s.queue.get()
        assert req.intent == intent.TALK
        greeting = await s.handle(req)
        s.queue.done(user)
        whatcan = await s.handle(Request(asker(state, "5"), "Scripter, what can you do?", intent=intent.TALK))
        how = await s.handle(Request(asker(state, "5"), "Scripter, how does this door work?", intent=intent.TALK))
        return server, greeting, whatcan, how

    server, greeting, whatcan, how = run(go())
    assert greeting.startswith("Hello Vic! I'm Scripter")
    assert "visitors can't change objects" in whatcan
    assert how == '"door" (id 8) has a script that reacts to touch, Vic: try touching it and see.'
    assert server.sets() == [] and all(b == "chat" for b, _ in server.requests)   # no script read for Vic


def test_builders_get_the_rule_brains_help_when_asking_what_it_can_do():
    state = two()
    s = scripter_with(state, FakeServer(state, {}))
    reply = ask(s, "2", "Scripter, what can you do?")
    assert "make the button open the door" in reply and "remove its script" in reply
