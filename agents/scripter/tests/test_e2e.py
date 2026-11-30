"""The scripter against a real tinyverse-server.

Skipped unless the server binary has been built (`cargo build` in server/),
or TINYVERSE_SERVER points at one. Set SCRIPTER_TRANSCRIPT to a file path to
keep a readable transcript of both runs.
"""

import asyncio
import os
import signal
import subprocess
import sys
from pathlib import Path

import pytest

from fakes import PlanBrain, SequenceBrain
from scripter import library
from scripter.agent import Options, Scripter
from tvagent.testing import SKIP_REASON, Client, find_server, serve_world

HERE = Path(__file__).resolve().parent
SCRIPTER_DIR = HERE.parent
SERVER = find_server()
pytestmark = pytest.mark.skipif(SERVER is None, reason=SKIP_REASON)

TOKENS = {"Scripter": ("owner", "agent"), "Vic": ("visitor", "human")}


@pytest.fixture
def world(tmp_path):
    with serve_world(tmp_path, TOKENS, server=SERVER) as (url, tokens, _):
        yield url, tokens


def spec(name, x, y, z, locked=False, scale=(1, 1, 1), shape="SHAPE_BOX", color=(0.8, 0.8, 0.8)):
    return {"spec": {"name": name, "shape": shape, "position": {"x": x, "y": y, "z": z},
                     "scale": {"x": scale[0], "y": scale[1], "z": scale[2]},
                     "color": {"r": color[0], "g": color[1], "b": color[2], "a": 1}, "solid": True,
                     "locked": locked}}


async def create(client, *args, **kw):
    reply = await client.request("objectCreate", spec(*args, **kw))
    return reply["objectCreated"]["object"]["id"]


async def script_of(client, oid):
    return (await client.request("scriptGet", {"objectId": oid}))["scriptInfo"]


def replies(client, name="Scripter"):
    return client.chats_from(name)


async def wait_reply(client, start, timeout=20.0):
    """The scripter's next line after the first `start` lines."""
    await client.wait_for(lambda _: len(replies(client)) > start, timeout)
    return replies(client)[start]


def transcript_of(client, notes):
    lines = []
    for m in client.inbox:
        e = (m.get("chatMessage") or {}).get("entry")
        if e:
            chan = "world" if e.get("channel") == "CHAT_CHANNEL_WORLD" else "local"
            kind = {"CLIENT_KIND_AGENT": "agent", "CLIENT_KIND_SCRIPT": "object"}.get(e.get("senderKind"), "person")
            lines.append(f"[{chan}] {e['senderName']} ({kind}): {e['text']}")
        note = m.get("_note")
        if note:
            lines.append(f"    -- {note}")
    return "\n".join(lines + [""] + notes) + "\n"


# ------------------------------------------------- --no-llm, as a process

async def no_llm_scenario(url, tokens, tmp_path):
    env = {**os.environ, "PYTHONUNBUFFERED": "1"}
    env.pop("ANTHROPIC_API_KEY", None)
    log = open(tmp_path / "scripter.log", "w")
    proc = await asyncio.create_subprocess_exec(
        sys.executable, "-m", "scripter", "--url", url, "--token", tokens["Scripter"], "--no-llm", "--rate", "20",
        cwd=SCRIPTER_DIR, env=env, stdout=log, stderr=subprocess.STDOUT)
    notes = []

    def note(client, text):
        client.inbox.append({"_note": text})

    try:
        ada = await Client.join(url, "Ada")              # a builder (the world's default role)
        bob = await Client.join(url, "Bob")              # another builder
        vic = await Client.join(url, token=tokens["Vic"])  # a visitor
        await ada.wait_for(lambda m: m.get("avatarJoined", {}).get("avatar", {}).get("name") == "Scripter"
                           or any(a.get("name") == "Scripter" for a in m.get("snapshot", {}).get("avatars", [])),
                           timeout=15)
        lamp = await create(ada, "lamp", 3, 0.5, 2, locked=False, scale=(0.5, 0.5, 0.5))
        gate = await create(ada, "gate", -3, 1, 2, locked=True, scale=(1, 2, 0.1))
        note(ada, f"Ada built an unlocked box \"lamp\" (id {lamp}) and a locked box \"gate\" (id {gate})")

        # 1. A builder asks for a script on her own object: it ends up running.
        n = len(replies(ada))
        await ada.say("Scripter, make the lamp a lamp")
        reply = await wait_reply(ada, n)
        assert reply.startswith(f'Done, Ada: "lamp" (id {lamp}) is now a lamp'), reply
        info = await script_of(ada, lamp)
        assert info["state"] == "SCRIPT_STATE_RUNNING" and "Lamp" in info["source"], info
        note(ada, f"scriptGet {lamp}: {info['state']}, {len(info['source'])} bytes, the lamp example")
        touched = await ada.request("objectTouch", {"objectId": lamp})
        assert "ack" in touched
        glowing = await ada.wait_for(lambda m: m.get("objectUpdated", {}).get("object", {}).get("id") == lamp
                                     and m["objectUpdated"]["object"]["spec"].get("material") == "MATERIAL_EMISSIVE")
        note(ada, f"Ada touched the lamp; it switched on (material {glowing['objectUpdated']['object']['spec']['material']})")

        # 2. A visitor is refused, and nothing changes.
        n = len(replies(vic))
        await vic.say("Scripter, make the lamp a door", channel="CHAT_CHANNEL_WORLD")
        reply = await wait_reply(vic, n)
        assert reply.startswith("Sorry Vic") and "visitors" in reply, reply
        assert "Lamp" in (await script_of(ada, lamp))["source"]
        note(ada, f"scriptGet {lamp}: still the lamp script")

        # 3. A builder on someone else's locked object is refused.
        n = len(replies(bob))
        await bob.say("Scripter, make the gate a door")
        reply = await wait_reply(bob, n)
        assert reply.startswith("Sorry Bob") and "locked" in reply, reply
        assert (await script_of(ada, gate))["state"] == "SCRIPT_STATE_NONE"
        note(ada, f"scriptGet {gate}: still no script")

        # 4. ... but may have someone else's unlocked object scripted, by id.
        n = len(replies(bob))
        await bob.say(f"Scripter, turn object {lamp} into a counter", channel="CHAT_CHANNEL_WORLD")
        reply = await wait_reply(bob, n)
        assert reply.startswith("Done, Bob") and "counter" in reply, reply
        info = await script_of(ada, lamp)
        assert info["state"] == "SCRIPT_STATE_RUNNING" and "Counting button" in info["source"]
        note(ada, f"scriptGet {lamp}: {info['state']}, now the counter example")

        # 5. It asks when it cannot tell which object is meant.
        n = len(replies(ada))
        await ada.say("Scripter, make this a clock")
        reply = await wait_reply(ada, n)
        assert reply.startswith("Which one, Ada") and f"id {lamp}" in reply and f"id {gate}" in reply, reply

        # 6. A visitor gets small talk (but was refused a change in 2.).
        for line, expect in (("Hello Scripter!", "Hello Vic!"),
                             ("Scripter, what can you do?", "visitors can't change objects"),
                             ("Scripter, how does the lamp work?", "reacts to touch")):
            n = len(replies(vic))
            await vic.say(line)
            reply = await wait_reply(vic, n)
            assert expect in reply, reply
        assert "Counting button" in (await script_of(ada, lamp))["source"]
        note(ada, f"scriptGet {lamp}: unchanged by Vic's questions")

        # 7. Several objects in one request: a button that opens a door.
        button = await create(ada, "button", 2, 0.5, -2, scale=(0.4, 0.2, 0.4), shape="SHAPE_CYLINDER",
                              color=(0.9, 0.1, 0.1))
        door = await create(ada, "door", -2, 1, -3, scale=(1, 2, 0.1), color=(0.55, 0.35, 0.2))
        note(ada, f"Ada built a \"button\" (id {button}) and a \"door\" (id {door}) at (-2, 1, -3)")
        n = len(replies(ada))
        await ada.say("Scripter, make the button open the door")
        reply = await wait_reply(ada, n, timeout=40)
        assert reply.startswith(f'Done, Ada: touch "button" (id {button}) and "door" (id {door}) slides open'), reply
        info_b, info_d = await script_of(ada, button), await script_of(ada, door)
        assert info_b["state"] == info_d["state"] == "SCRIPT_STATE_RUNNING", (info_b, info_d)
        assert f"local DOOR = {door}" in info_b["source"] and "function on_message" in info_d["source"]
        note(ada, f"scriptGet {button}: RUNNING, sends \"open\" to {door}; scriptGet {door}: RUNNING, has on_message")
        mark = len(ada.inbox)
        await ada.request("objectTouch", {"objectId": button})

        def door_moved(m):
            o = m.get("objectUpdated", {}).get("object", {})
            return o.get("id") == door and m["objectUpdated"].get("byAvatarId", "0") == "0" \
                and abs(o["spec"]["position"]["x"] - (-1.0)) < 1e-3 and o["spec"].get("solid") is False

        await ada.wait_for(lambda m: m in ada.inbox[mark:] and door_moved(m), timeout=10)
        snap = (await ada.request("observe", {"radius": 30.0}))
        note(ada, f"Ada touched the button; the server moved the door from x = -2 to x = -1 and made it "
                  f"not solid (objectUpdated by its script)")
        assert snap  # the world still answers

        # 8. A request by colour picks the dark blue ball, not the red one.
        red = await create(ada, "", 4, 0.5, -1, shape="SHAPE_SPHERE", scale=(0.6, 0.6, 0.6), color=(0.9, 0.1, 0.1))
        blue = await create(ada, "", 4, 0.5, 1, shape="SHAPE_SPHERE", scale=(0.6, 0.6, 0.6), color=(0.1, 0.15, 0.55))
        note(ada, f"Ada built an unnamed red sphere (id {red}) and a dark blue one (id {blue}), side by side")
        n = len(replies(ada))
        await ada.say("Scripter, make the dark blue ball a lamp")
        reply = await wait_reply(ada, n, timeout=30)
        assert reply.startswith(f"Done, Ada: the sphere (id {blue}) is now a lamp"), reply
        assert "Lamp" in (await script_of(ada, blue))["source"]
        assert (await script_of(ada, red))["state"] == "SCRIPT_STATE_NONE"
        note(ada, f"scriptGet {blue}: the lamp example; scriptGet {red}: still no script "
                  f"(the lamp script, switched off, colours its sphere #4a4030: dark brown from now on)")
        n = len(replies(ada))
        await ada.say("Scripter, make the ball a clock")
        reply = await wait_reply(ada, n)
        assert reply.startswith("Which ball do you mean, Ada") and "a red sphere" in reply, reply

        proc.send_signal(signal.SIGINT)
        assert await asyncio.wait_for(proc.wait(), 10) == 0
        notes.append("The scripter stopped on SIGINT with exit status 0.")
        text = transcript_of(ada, notes)
        for c in (ada, bob, vic):
            await c.close()
        return text
    finally:
        if proc.returncode is None:
            proc.kill()
            await proc.wait()
        log.close()


def test_no_llm_scripts_on_request_and_refuses_a_visitor(world, tmp_path):
    url, tokens = world
    try:
        text = asyncio.run(no_llm_scenario(url, tokens, tmp_path))
    except BaseException:
        print((tmp_path / "scripter.log").read_text())
        raise
    header = ("Scripter (--no-llm) against a real tinyverse-server; Ada and Bob are builders, Vic a visitor.\n"
              "Chat as Ada's connection heard it (all stand at the spawn point; '--' lines are checks the test made).\n"
              "SPEC 17.2a shows as Vic's small talk, the button that opens the door, and the request by colour.\n\n")
    (tmp_path / "transcript.txt").write_text(header + text)
    if os.environ.get("SCRIPTER_TRANSCRIPT"):
        out = Path(os.environ["SCRIPTER_TRANSCRIPT"])
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(header + text)


# --------------------------------------- the model's loop, with a fake brain

BROKEN = "function on_touch(who)\n  self:set{ material = \"emissive\" \nend\n"
GLOW = ("-- Glows when touched, and says so.\n"
        "local on = false\n"
        "function on_touch(who)\n"
        "  on = not on\n"
        "  self:set{ material = on and \"emissive\" or \"matte\" }\n"
        "  say(on and \"Lights on!\" or \"Lights off.\")\n"
        "end\n")
CRASHES = "function on_start()\n  local x = nil\n  x.y = 1\nend\n"


async def fake_brain_scenario(url, tokens):
    lib = library.load()
    brain = SequenceBrain([BROKEN, GLOW], reply="The lamp now lights up when you touch it.", touch=True)
    scripter = Scripter(Options(url=url, token=tokens["Scripter"]), lib, brain=brain)
    task = asyncio.create_task(scripter.run(install_signals=False))
    try:
        ada = await Client.join(url, "Ada")
        lamp = await create(ada, "lamp", 2, 0.5, 1, scale=(0.5, 0.5, 0.5))
        for _ in range(100):
            if scripter.state.objects.get(lamp) and scripter.state.me is not None \
                    and any(a.name == "Ada" for a in scripter.state.avatars.values()):
                break
            await asyncio.sleep(0.1)

        # A real compile error first; the brain's second script runs, and
        # touching it shows the object reacting.
        n = len(replies(ada))
        await ada.say("Scripter, make the lamp light up when touched")
        reply = await wait_reply(ada, n, timeout=30)
        assert reply == "The lamp now lights up when you touch it.", reply
        info = await script_of(ada, lamp)
        assert info["state"] == "SCRIPT_STATE_RUNNING" and info["source"] == GLOW
        assert f"object {lamp} said 'Lights on!'" in brain.touched, brain.touched
        assert "Lights on!" in ada.chats_from("lamp")

        # A brain that never gets it to run (a compile error, then a script
        # whose on_start fails on the next tick) and claims success anyway:
        # the code puts the working script back.
        scripter.brain = SequenceBrain([BROKEN, CRASHES])
        n = len(replies(ada))
        await ada.say("Scripter, make the lamp blink")
        reply = await wait_reply(ada, n, timeout=40)
        assert "put back" in reply, reply
        info = await script_of(ada, lamp)
        assert info["state"] == "SCRIPT_STATE_RUNNING" and info["source"] == GLOW, info

        # Two objects: the door's script runs, the button's never does. Both
        # get their old scripts back on the real server.
        button = await create(ada, "button", 1, 0.5, -2)
        door = await create(ada, "door", -1, 1, -2, scale=(1, 2, 0.1))
        await ada.request("scriptSet", {"objectId": button, "source": "-- Ada's button\n"})
        for _ in range(50):
            if scripter.state.objects.get(door):
                break
            await asyncio.sleep(0.1)
        scripter.brain = PlanBrain([(door, GLOW)] + [(button, BROKEN)] * 5)
        n = len(replies(ada))
        await ada.say("Scripter, make the button open the door")
        reply = await wait_reply(ada, n, timeout=60)
        assert "put back" in reply and '"button"' in reply and '"door"' in reply, reply
        assert (await script_of(ada, button))["source"] == "-- Ada's button\n"
        assert (await script_of(ada, door))["state"] == "SCRIPT_STATE_NONE"
        ada.inbox.append({"_note": f"a fake brain set a running script on the door (id {door}) and four broken "
                                   f"ones on the button (id {button}), then claimed success"})
        ada.inbox.append({"_note": f"scriptGet {button}: Ada's own script again; scriptGet {door}: no script, "
                                   f"as before"})
        text = transcript_of(ada, [])
        await ada.close()
        return text
    finally:
        scripter.stop.set()
        assert await asyncio.wait_for(task, 10) == 0


def test_fake_brain_retries_and_restores_against_the_real_server(world):
    url, tokens = world
    text = asyncio.run(fake_brain_scenario(url, tokens))
    if os.environ.get("SCRIPTER_TRANSCRIPT"):
        out = Path(os.environ["SCRIPTER_TRANSCRIPT"])
        if out.is_file():  # after the --no-llm run's transcript
            header = ("\n\nA fake brain in-process (scripted tool calls, no model) against a real server:\n"
                      "fixing a compile error, restoring one object, and restoring both objects of a request.\n\n")
            out.write_text(out.read_text() + header + text)
