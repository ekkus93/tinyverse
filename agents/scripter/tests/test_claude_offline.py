"""The Claude tool-use loop against a fake Messages API (no network, no key).

The real `anthropic` SDK builds and sends each request; an httpx mock
transport answers with scripted responses and records what was sent. The
fake server stores the scripts.
"""

import asyncio
import json

import httpx2 as httpx  # the HTTP library the anthropic SDK uses

from fakes import ADA, BOB, FakeServer, asker, obj, world
from scripter import intent, library
from scripter.agent import Options, Scripter
from scripter.brains import ClaudeBrain, Request

GOOD = "function on_touch(who)\n  self:set{ material = 'emissive' }\nend\n"
DOOR = "function on_message(from, text)\n  self:set{ solid = false }\nend\n"
BUTTON = "function on_touch(who)\n  send(8, 'open')\nend\n"
SECRET = "-- the secret door code 1234\nfunction on_touch(who) end\n"


def response(content, stop_reason, tokens=(10, 5)):
    return {"id": "msg_test", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
            "content": content, "stop_reason": stop_reason, "stop_sequence": None,
            "usage": {"input_tokens": tokens[0], "output_tokens": tokens[1]}}


def tool_use(i, name, args):
    return {"type": "tool_use", "id": f"toolu_{i}", "name": name, "input": args}


def text(t):
    return response([{"type": "text", "text": t}], "end_turn")


def run_request(script, monkeypatch, text="Scripter, make the lamp glow when touched", state=None, scripts=None,
                avatar="2", on_call=None, kind=intent.CHANGE, **brain_args):
    monkeypatch.setenv("ANTHROPIC_API_KEY", "test-key")
    sent = []

    def handler(request: httpx.Request) -> httpx.Response:
        sent.append(json.loads(request.content))
        if on_call is not None:
            on_call(len(sent))
        return httpx.Response(200, json=script[min(len(sent), len(script)) - 1])

    lib = library.load()
    brain = ClaudeBrain("Scripter", lib, **brain_args)
    brain.client = brain.anthropic.AsyncAnthropic(
        api_key="test-key", http_client=httpx.AsyncClient(transport=httpx.MockTransport(handler)))
    state = state or world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": "-- old\n"} if scripts is None else scripts)
    s = Scripter(Options(url="ws://unused"), lib, brain=brain)
    s.state, s.conn = state, server
    s.pacers = {}
    reply = asyncio.run(s.handle(Request(asker(state, avatar), text, intent=kind)))
    return sent, server, reply


def test_the_model_fixes_its_script_and_its_reply_is_said(monkeypatch):
    script = [
        response([tool_use(1, "get_script", {"object_id": "7"})], "tool_use"),
        response([tool_use(2, "set_script", {"object_id": "7", "source": "BROKEN"})], "tool_use"),
        response([tool_use(3, "set_script", {"object_id": "7", "source": GOOD})], "tool_use"),
        text("The lamp now glows when you touch it."),
    ]
    sent, server, reply = run_request(script, monkeypatch)
    assert server.sets() == ["BROKEN", GOOD] and server.scripts["7"] == GOOD
    assert reply == "The lamp now glows when you touch it."
    first = sent[0]
    assert first["model"] == "claude-opus-5-5" and first["output_config"] == {"effort": "medium"}
    tools = {t["name"]: t for t in first["tools"]}
    assert set(tools) == {"get_script", "set_script", "touch_object", "look"}
    # Every tool that acts on an object takes its id; all are strict.
    for name in ("get_script", "set_script", "touch_object"):
        assert tools[name]["input_schema"]["required"][0] == "object_id" and tools[name]["strict"] is True
    assert tools["look"]["input_schema"]["properties"] == {}
    # The fixed system prompt carries the reference and the examples, cached.
    system = first["system"][0]
    assert system["cache_control"] == {"type": "ephemeral"}
    assert "## 13." in system["text"] and "door.lua" in system["text"] and "button_opens" in system["text"]
    # The request is quoted as data; the object and its old script are shown.
    user = first["messages"][0]["content"]
    assert '<request>"Scripter, make the lamp glow when touched"</request>' in user and "-- old" in user
    assert '"id": "7"' in user
    # The FAILED result went back to the model with the error and line.
    results = sent[2]["messages"][-1]["content"]
    assert "FAILED at line 1" in results[0]["content"]


def test_a_reply_with_code_is_not_pasted_into_chat(monkeypatch):
    script = [
        response([tool_use(1, "set_script", {"object_id": "7", "source": GOOD})], "tool_use"),
        text("Done! ```lua\nfunction on_touch(who) end\n```"),
    ]
    _, _, reply = run_request(script, monkeypatch)
    assert "function" not in reply and reply.startswith("Done, Ada")


def test_turn_cap_restores_the_old_script(monkeypatch):
    script = [response([tool_use(i, "get_script", {"object_id": "7"})], "tool_use") for i in range(3)]
    script.insert(0, response([tool_use(0, "set_script", {"object_id": "7", "source": "BROKEN"})], "tool_use"))
    sent, server, reply = run_request(script, monkeypatch, max_turns=3)
    assert len(sent) == 3
    assert server.scripts["7"] == "-- old\n" and "put back" in reply


def test_token_cap_stops_the_loop(monkeypatch):
    script = [response([tool_use(i, "set_script", {"object_id": "7", "source": "BROKEN"})], "tool_use",
                       tokens=(60_000, 1_000)) for i in range(5)]
    sent, server, reply = run_request(script, monkeypatch, max_tokens=100_000)
    assert len(sent) == 2                      # 61k after the first, 122k after the second: stop
    assert server.scripts["7"] == "-- old\n" and "put back" in reply


def test_a_refusal_or_api_error_changes_nothing(monkeypatch):
    sent, server, reply = run_request([response([], "refusal")], monkeypatch)
    assert server.sets() == [] and reply.startswith("Sorry Ada, I didn't change")


# ------------------------------------------------------ several objects

def button_and_door(locked_extra=True):
    return world(obj("7", ADA, "button", pos=(2, 0.5, 0)), obj("8", ADA, "door", pos=(4, 1, 0)),
                 obj("9", BOB, "vault", pos=(3, 1, 1), locked=locked_extra))


def test_the_model_scripts_two_objects_and_cannot_reach_a_third(monkeypatch):
    script = [
        response([tool_use(1, "set_script", {"object_id": "9", "source": GOOD}),       # not in the request
                  tool_use(2, "get_script", {"object_id": "#9"}),
                  tool_use(3, "set_script", {"object_id": "8", "source": DOOR})], "tool_use"),
        response([tool_use(4, "set_script", {"object_id": "7", "source": BUTTON})], "tool_use"),
        text("Touch the button and the door opens."),
    ]
    sent, server, reply = run_request(script, monkeypatch, text="Scripter, make the button open the door",
                                      state=button_and_door(), scripts={})
    assert reply == "Touch the button and the door opens."
    assert server.scripts == {"8": DOOR, "7": BUTTON}
    assert all(p["objectId"] != "9" for _, p in server.requests if "objectId" in p)
    user = sent[0]["messages"][0]["content"]
    assert '"id": "7"' in user and '"id": "8"' in user and '"id": "9"' not in user
    assert user.count('"owner": "owner A"') == 2         # same owner, so send() works between them
    results = sent[1]["messages"][-1]["content"]
    assert results[0]["is_error"] and "not one of this request's objects" in results[0]["content"]
    assert results[1]["is_error"] and results[2]["is_error"] is False


def test_one_failing_script_puts_back_both(monkeypatch):
    script = [response([tool_use(1, "set_script", {"object_id": "8", "source": DOOR})], "tool_use")]
    script += [response([tool_use(i, "set_script", {"object_id": "7", "source": f"BROKEN {i}"})], "tool_use")
               for i in range(2, 7)]
    script += [text("It works!")]
    sent, server, reply = run_request(script, monkeypatch, text="Scripter, make the button open the door",
                                      state=button_and_door(),
                                      scripts={"7": "-- old button\n", "8": "-- old door\n"})
    assert server.scripts == {"7": "-- old button\n", "8": "-- old door\n"}
    assert "put back" in reply and '"button"' in reply and '"door"' in reply and "works" not in reply


def test_a_lock_taken_mid_request_stops_it_and_puts_back_what_changed(monkeypatch):
    state = world(obj("7", BOB, "button", pos=(2, 0.5, 0)), obj("8", ADA, "door", pos=(4, 1, 0)))
    script = [
        response([tool_use(1, "set_script", {"object_id": "8", "source": DOOR})], "tool_use"),
        response([tool_use(2, "set_script", {"object_id": "7", "source": BUTTON})], "tool_use"),
        text("Done!"),
    ]

    def bob_locks(n):
        if n == 2:
            state.objects["7"]["spec"]["locked"] = True   # Bob locks his button while Ada's request runs

    sent, server, reply = run_request(script, monkeypatch, text="Scripter, make the button open the door",
                                      state=state, scripts={"8": "-- old door\n"}, on_call=bob_locks)
    assert len(sent) == 2                                  # the refusal ended the loop
    assert server.sets() == [DOOR, "-- old door\n"] and "7" not in server.scripts
    assert reply.startswith("Sorry Ada") and "locked" in reply and "put back" in reply


# ---------------------------------------------------------------- talk

def door_world():
    return world(obj("8", ADA, "door", pos=(1, 1, 1.5), scripted=True, touchable=True))


def test_talk_is_one_call_without_tools_and_hides_sources_from_those_who_may_not_edit(monkeypatch):
    sent, server, reply = run_request([text("It's a door that opens when you touch it; give it a try.")],
                                      monkeypatch, text="Scripter, how does this door work?", state=door_world(),
                                      scripts={"8": SECRET}, avatar="5", kind=intent.TALK)
    assert reply == "It's a door that opens when you touch it; give it a try."
    assert len(sent) == 1 and "tools" not in sent[0]
    assert sent[0]["output_config"] == {"effort": "low"} and sent[0]["max_tokens"] <= 2000
    user = sent[0]["messages"][0]["content"]
    assert "a visitor" in user and '"reacts_to_touch": true' in user
    assert "1234" not in user and "not available" in user
    # The visitor's question caused no script read at all.
    assert [b for b, _ in server.requests] == []


def test_talk_explains_a_script_to_someone_who_may_edit_it(monkeypatch):
    sent, server, reply = run_request([text("It opens when touched.")], monkeypatch,
                                      text="Scripter, how does this door work?", state=door_world(),
                                      scripts={"8": SECRET}, avatar="2", kind=intent.TALK)
    user = sent[0]["messages"][0]["content"]
    assert "a builder" in user and "1234" in user
    assert [b for b, _ in server.requests] == ["scriptGet"] and server.sets() == []


def test_a_local_ollama_model_gets_the_same_request_without_claude_only_fields(monkeypatch):
    script = [response([tool_use(1, "set_script", {"object_id": "7", "source": GOOD})], "tool_use"), text("Done.")]
    sent, server, reply = run_request(script, monkeypatch, model="some-local-model",
                                      base_url="http://127.0.0.1:11434")
    assert sent[0]["model"] == "some-local-model"
    assert "output_config" not in sent[0] and sent[0]["tools"]
    assert server.scripts["7"] == GOOD and reply


def test_ollama_needs_a_model_name_and_no_api_key(monkeypatch, capsys):
    from scripter.__main__ import main
    for name in ("ANTHROPIC_API_KEY", "SCRIPTER_MODEL", "OLLAMA_MODEL"):
        monkeypatch.delenv(name, raising=False)
    assert main(["--ollama"]) == 2
    assert "--ollama needs a model" in capsys.readouterr().err
