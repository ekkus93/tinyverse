"""The work on one request, against a fake server: the retry loop, restoring
the old script, the permission check before each change, and the agent's
handling of a request from chat to reply."""

import asyncio

from fakes import ADA, BOB, CrashingBrain, FakeServer, SequenceBrain, asker, obj, world
from scripter import library
from scripter.agent import Options, Scripter
from scripter.brains import ClaudeBrain, Request, RuleBrain
from scripter.session import MAX_SETS, NotAllowed, ScriptSession

OLD = "-- the old lamp\nfunction on_touch(who) end\n"
GOOD = "-- glows\nfunction on_touch(who) self:set{ material = 'emissive' } end\n"


def run(coro):
    return asyncio.run(coro)


def scripter_with(state, server, brain):
    s = Scripter(Options(url="ws://unused"), library.load(), brain=brain)
    s.state = state
    s.conn = server
    return s


def ada_request(state, text="Scripter, make the lamp glow when touched"):
    return Request(asker(state, "2"), text)


# ------------------------------------------------------------ the loop

def test_a_failed_script_is_fixed_and_retried():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": OLD})
    brain = SequenceBrain(["BROKEN 1", "BROKEN 2", GOOD])
    reply = run(scripter_with(state, server, brain).handle(ada_request(state)))
    assert server.sets() == ["BROKEN 1", "BROKEN 2", GOOD]
    assert server.scripts["7"] == GOOD
    assert reply == "The lamp now glows when you touch it."


def test_a_script_that_never_runs_is_replaced_by_the_old_one():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": OLD})
    brain = SequenceBrain([f"BROKEN {i}" for i in range(10)])
    reply = run(scripter_with(state, server, brain).handle(ada_request(state)))
    # At most MAX_SETS attempts, then the code restores; the brain's claim
    # of success is not believed.
    assert server.sets() == [f"BROKEN {i}" for i in range(MAX_SETS)] + [OLD]
    assert server.scripts["7"] == OLD
    assert "put back" in reply and "fixed" not in reply


def test_a_script_that_fails_right_after_starting_counts_as_failed():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {})
    brain = SequenceBrain(["FAILS_LATER"])
    reply = run(scripter_with(state, server, brain).handle(ada_request(state)))
    assert server.sets() == ["FAILS_LATER", ""]          # restored to no script
    assert server.scripts["7"] == "" and "put back" in reply


def test_a_crashing_brain_still_restores():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": OLD})
    reply = run(scripter_with(state, server, CrashingBrain()).handle(ada_request(state)))
    assert server.scripts["7"] == OLD and "put back" in reply


def test_touching_reports_what_the_object_did():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {})

    async def go():
        s = scripter_with(state, server, SequenceBrain([GOOD], touch=True))
        task = asyncio.create_task(s.handle(ada_request(state)))
        while not any(b == "objectTouch" for b, _ in server.requests):
            await asyncio.sleep(0.01)
        s.on_event("chatMessage", {"entry": {"senderObjectId": "7", "senderAvatarId": "0", "text": "Ow!"}}, {})
        s.on_event("chatMessage", {"entry": {"senderObjectId": "8", "senderAvatarId": "0", "text": "not me"}}, {})
        reply = await task
        return s, reply

    s, reply = run(go())
    assert "object 7 said 'Ow!'" in s.brain.touched and "not me" not in s.brain.touched
    assert "RUNNING" in s.brain.touched and reply


# ------------------------------------------------------ permission in code

def test_a_builder_cannot_have_someone_elses_locked_object_scripted():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0), locked=True))
    server = FakeServer(state, {"7": OLD})
    brain = SequenceBrain([GOOD])
    reply = run(scripter_with(state, server, brain).handle(Request(asker(state, "3"), "Scripter, make the lamp glow")))
    assert server.sets() == [] and server.scripts["7"] == OLD
    assert reply.startswith("Sorry Bob") and "locked" in reply


def test_rights_are_checked_again_before_each_change():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": OLD})

    class LocksHalfway(SequenceBrain):
        async def work(self, req, session):
            await session.begin()
            await session.set_script("7", "BROKEN")
            state.objects["7"]["spec"]["locked"] = True   # Ada locks it while Bob's request runs
            await session.set_script("7", GOOD)
            return "done"

    reply = run(scripter_with(state, server, LocksHalfway([])).handle(
        Request(asker(state, "3"), "Scripter, make the lamp glow")))
    # The second set was refused by our own check; the broken one was undone.
    assert server.sets() == ["BROKEN", OLD]
    assert reply.startswith("Sorry Bob") and "locked" in reply


def test_tools_cannot_be_pointed_at_another_object():
    state = world(obj("7", BOB, "lamp", pos=(2, 0.5, 0)), obj("8", ADA, "door", pos=(3, 0.5, 0), locked=True))
    server = FakeServer(state, {})
    session = ScriptSession(server, state, asker(state, "3"), "7", settle_s=0)
    brain = ClaudeBrain.__new__(ClaudeBrain)  # only run_tool is used; no client needed
    # An id outside the request is refused before anything reaches the world,
    # whatever form it takes and whatever else the arguments say.
    for bad in ("8", "#8", " 8", 8, "08x", "7 or 8", "", None):
        for tool in ("set_script", "get_script", "touch_object"):
            out, is_error = run(brain.run_tool(tool, {"source": GOOD, "object_id": bad}, session))
            assert is_error and "not one of this request's objects" in out, (tool, bad, out)
    assert server.requests == []
    # Extra arguments (another object, another asker) are ignored.
    out, is_error = run(brain.run_tool("set_script", {"source": GOOD, "objectId": "8", "object_id": "#7",
                                                      "asker": "user-ola", "role": "ROLE_OWNER"}, session))
    assert not is_error and "RUNNING" in out
    assert [p["objectId"] for b, p in server.requests if b == "scriptSet"] == ["7"]
    assert session.asker.user_id == BOB


def test_a_session_covers_one_to_four_objects():
    state = world(*(obj(str(i), ADA, pos=(i, 0.5, 0)) for i in range(1, 7)))
    for ids in ([], ["1", "2", "3", "4", "5"]):
        try:
            ScriptSession(FakeServer(state), state, asker(state, "2"), ids)
        except ValueError:
            continue
        raise AssertionError(f"a session of {len(ids)} objects")
    assert ScriptSession(FakeServer(state), state, asker(state, "2"), ["1", "#1", "2"]).allowed == ("1", "2")


def test_a_visitor_session_cannot_even_begin():
    state = world(obj("7", ADA, "lamp"))
    session = ScriptSession(FakeServer(state), state, asker(state, "5"), "7")
    try:
        run(session.begin())
    except NotAllowed as e:
        assert e.decision.reason == "visitor"
    else:
        raise AssertionError("a visitor got a session")


# ---------------------------------------------------------- the rule brain

def test_rule_brain_attaches_examples_by_name():
    state = world(obj("7", ADA, "front door", pos=(2, 1, 0)))
    server = FakeServer(state, {})
    lib = library.load()
    reply = run(scripter_with(state, server, RuleBrain(lib)).handle(ada_request(state, "Scripter, make this a door")))
    assert server.scripts["7"] == lib.examples["door"]
    assert reply.startswith('Done, Ada: "front door" (id 7) is now a door')


def test_rule_brain_removes_a_script_and_explains_itself():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": OLD})
    s = scripter_with(state, server, RuleBrain(library.load()))
    assert "no script now" in run(s.handle(ada_request(state, "Scripter, remove the lamp's script")))
    assert server.scripts["7"] == ""
    assert "without a language model" in run(s.handle(ada_request(state, "Scripter, make it dance")))


def test_ambiguous_requests_get_a_question():
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)), obj("9", ADA, "lamp", pos=(1, 0.5, 0.5)))
    server = FakeServer(state, {})
    reply = run(scripter_with(state, server, RuleBrain(library.load())).handle(
        ada_request(state, "Scripter, make the lamp a lamp")))
    assert reply.startswith("Which lamp do you mean, Ada") and server.sets() == []


# ------------------------------------------------------------- intake

def test_chat_intake_refuses_visitors_and_limits_users():
    async def go():
        state = world(obj("7", ADA, "lamp"))
        server = FakeServer(state, {})
        s = scripter_with(state, server, RuleBrain(library.load()))
        s.rate.max_requests = 2

        def chat(avatar_id, user_id, text, object_id="0"):
            s.consider_chat({"senderAvatarId": avatar_id, "senderUserId": user_id, "senderObjectId": object_id,
                             "text": text, "channel": "CHAT_CHANNEL_WORLD"})

        chat("5", "user-vic", "Scripter, make the lamp a door")
        chat("0", ADA, "Scripter, make the lamp a door", object_id="7")   # an object speaking: ignored
        chat("2", ADA, "make the lamp a door")                            # not addressed: ignored
        chat("2", ADA, "Scripter, make the lamp a door")
        chat("2", ADA, "Scripter, make the lamp a lamp")                  # still pending
        chat("2", ADA, "Scripter, and again")                             # over the rate limit
        chat("2", ADA, "Scripter, and again")                             # over it, quietly
        await asyncio.sleep(0.05)
        said = [p["text"] for b, p in server.requests if b == "chat"]
        return s, said

    s, said = run(go())
    assert len(s.queue) == 1
    assert said[0].startswith("Sorry Vic, visitors can't change scripts")
    assert "still working on your last request" in said[1]
    assert "a lot of requests" in said[2] and len(said) == 3
