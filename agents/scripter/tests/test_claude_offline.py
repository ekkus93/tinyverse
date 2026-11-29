"""The Claude tool-use loop against a fake Messages API (no network, no key).

The real `anthropic` SDK builds and sends each request; an httpx mock
transport answers with scripted responses and records what was sent. The
fake server stores the scripts.
"""

import asyncio
import json

import httpx2 as httpx  # the HTTP library the anthropic SDK uses

from fakes import ADA, FakeServer, asker, obj, world
from scripter import library
from scripter.agent import Options, Scripter
from scripter.brains import ClaudeBrain, Request

GOOD = "function on_touch(who)\n  self:set{ material = 'emissive' }\nend\n"


def response(content, stop_reason, tokens=(10, 5)):
    return {"id": "msg_test", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
            "content": content, "stop_reason": stop_reason, "stop_sequence": None,
            "usage": {"input_tokens": tokens[0], "output_tokens": tokens[1]}}


def tool_use(i, name, args):
    return {"type": "tool_use", "id": f"toolu_{i}", "name": name, "input": args}


def run_request(script, monkeypatch, text="Scripter, make the lamp glow when touched", **brain_args):
    monkeypatch.setenv("ANTHROPIC_API_KEY", "test-key")
    sent = []

    def handler(request: httpx.Request) -> httpx.Response:
        sent.append(json.loads(request.content))
        return httpx.Response(200, json=script[min(len(sent), len(script)) - 1])

    lib = library.load()
    brain = ClaudeBrain("Scripter", lib, **brain_args)
    brain.client = brain.anthropic.AsyncAnthropic(
        api_key="test-key", http_client=httpx.AsyncClient(transport=httpx.MockTransport(handler)))
    state = world(obj("7", ADA, "lamp", pos=(2, 0.5, 0)))
    server = FakeServer(state, {"7": "-- old\n"})
    s = Scripter(Options(url="ws://unused"), lib, brain=brain)
    s.state, s.conn = state, server
    reply = asyncio.run(s.handle(Request(asker(state, "2"), text)))
    return sent, server, reply


def test_the_model_fixes_its_script_and_its_reply_is_said(monkeypatch):
    script = [
        response([tool_use(1, "get_script", {})], "tool_use"),
        response([tool_use(2, "set_script", {"source": "BROKEN"})], "tool_use"),
        response([tool_use(3, "set_script", {"source": GOOD})], "tool_use"),
        response([{"type": "text", "text": "The lamp now glows when you touch it."}], "end_turn"),
    ]
    sent, server, reply = run_request(script, monkeypatch)
    assert server.sets() == ["BROKEN", GOOD] and server.scripts["7"] == GOOD
    assert reply == "The lamp now glows when you touch it."
    first = sent[0]
    assert first["model"] == "claude-opus-5-5" and first["output_config"] == {"effort": "medium"}
    assert {t["name"] for t in first["tools"]} == {"get_script", "set_script", "touch_object", "look"}
    # The fixed system prompt carries the reference and the examples, cached.
    system = first["system"][0]
    assert system["cache_control"] == {"type": "ephemeral"}
    assert "## 13." in system["text"] and "door.lua" in system["text"]
    # The request is quoted as data; the old script is shown.
    user = first["messages"][0]["content"]
    assert '<request>"Scripter, make the lamp glow when touched"</request>' in user and "-- old" in user
    # The FAILED result went back to the model with the error and line.
    results = sent[2]["messages"][-1]["content"]
    assert "FAILED at line 1" in results[0]["content"]


def test_a_reply_with_code_is_not_pasted_into_chat(monkeypatch):
    script = [
        response([tool_use(1, "set_script", {"source": GOOD})], "tool_use"),
        response([{"type": "text", "text": "Done! ```lua\nfunction on_touch(who) end\n```"}], "end_turn"),
    ]
    _, _, reply = run_request(script, monkeypatch)
    assert "function" not in reply and reply.startswith("Done, Ada")


def test_turn_cap_restores_the_old_script(monkeypatch):
    script = [response([tool_use(i, "get_script", {})], "tool_use") for i in range(3)]
    script.insert(0, response([tool_use(0, "set_script", {"source": "BROKEN"})], "tool_use"))
    sent, server, reply = run_request(script, monkeypatch, max_turns=3)
    assert len(sent) == 3
    assert server.scripts["7"] == "-- old\n" and "put back" in reply


def test_token_cap_stops_the_loop(monkeypatch):
    script = [response([tool_use(i, "set_script", {"source": "BROKEN"})], "tool_use", tokens=(60_000, 1_000))
              for i in range(5)]
    sent, server, reply = run_request(script, monkeypatch, max_tokens=100_000)
    assert len(sent) == 2                      # 61k after the first, 122k after the second: stop
    assert server.scripts["7"] == "-- old\n" and "put back" in reply


def test_a_refusal_or_api_error_changes_nothing(monkeypatch):
    sent, server, reply = run_request([response([], "refusal")], monkeypatch)
    assert server.sets() == [] and reply.startswith("Sorry Ada, I didn't change")
