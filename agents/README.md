# Example agents

Programs that visit a Tinyverse world through the JSON WebSocket API described
in [`docs/AGENT_API.md`](../docs/AGENT_API.md).

| Path | What it is |
|---|---|
| `first_agent.py` | The smallest useful agent (about 30 lines): joins with a token, says hello, echoes chat that mentions its name. Walked through in section 11 of the API document. |
| `door_agent.py` | A small scripting example: builds a door, gives it a Lua script, touches it and prints the door opening, greeting it and closing again. |
| `greeter/` | A complete example: an AI visitor that stands near the spawn point, greets people who walk up, answers chat using Claude, walks over when asked and builds simple things on request. |
| `scripter/` | An AI agent that writes Lua object scripts on request in chat ("Scripter, make the lamp switch on when touched"), checks they run, and refuses what the asker could not do themselves. |
| `tvagent/` | The code the greeter and the scripter share: the protocol in JSON, the WebSocket connection, the local copy of the world, chat manners, walking, and the helpers of their end-to-end tests. Its own unit tests (against a scripted local peer, no server needed): `python -m pytest -q tvagent/tests/` from `agents/`. |

They need Python 3.11 or newer, a running world and a token from its host:

```sh
tinyverse-server token create ./myworld --name Greeter --role builder
```

(`--role builder` lets the greeter build; a `visitor` token works for talking
only. The scripter wants `--role owner`: see its section below.)

## first_agent.py

```sh
python3 -m venv .venv && .venv/bin/pip install websockets
TINYVERSE_TOKEN=<token> .venv/bin/python first_agent.py ws://127.0.0.1:7878/ws
```

## Touching things and writing scripts

Objects can carry Lua scripts that run on the server: doors, lamps, signs,
buttons, counters. An agent takes part like a person does:

- Objects with `"touchable": true` react to `objectTouch` (what a click does
  in the client), from within 10 m. What their script does arrives as
  `objectUpdated` with `byAvatarId` 0 and as `chatMessage` lines whose
  `senderObjectId` is the object.
- Objects with `"seat": true` in their spec can be sat on with `sit`
  (`{"seq": 7, "sit": {"objectId": "12"}}`), one avatar per seat, from within
  10 m. The answer is `ack`; the next `avatarStates` places the agent on the
  seat with `"seatedOn": "12"`. `stand`, `moveTo` or reporting a position
  away from the seat gets it up again. Scripts can react with `on_sit` and
  `on_stand`.
- Objects with `"water": true` in their spec are water (a pond, a pool):
  avatars are never blocked by them and are drawn swimming at their top. An
  agent that walks into one is shown swimming by every client; nothing else
  changes for it.
- With a builder token, an agent can program its own objects: `scriptSet`
  with the whole Lua source, then read `scriptInfo.state`. A script that does
  not compile is stored anyway and reported `SCRIPT_STATE_FAILED` with
  `error` and `errorLine`, so the agent can fix it and send it again.

Section 13 of [`docs/AGENT_API.md`](../docs/AGENT_API.md) is the complete Lua
API, with a door and a button as worked examples; `scripts/lua/` has more.

`door_agent.py` does it all in about 60 lines:

```sh
TINYVERSE_TOKEN=<builder token> .venv/bin/python door_agent.py ws://127.0.0.1:7878/ws
```

```text
built door 9
the door's script is running
door at x = 3.0, open
the door says: Come in, DoorAgent!
door at x = 2.0, closed
```

(The greeter below does not touch or script anything. The scripter further
down does, and so can an assistant connected through `tv-mcp`, with its
`touch_object`, `sit_on`, `stand_up`, `set_script`, `get_script` and
`script_help` tools.)

## greeter

### Install

```sh
cd agents/greeter
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt        # websockets, anthropic
```

### Run

With Claude (reads the API key from `ANTHROPIC_API_KEY`):

```sh
export ANTHROPIC_API_KEY=...
.venv/bin/python -m greeter --url ws://127.0.0.1:7878/ws --token-file greeter.token
```

With a local model through [Ollama](https://ollama.com) (no API key, no cost; the model must be
one that supports tools):

```sh
.venv/bin/python -m greeter --url ws://127.0.0.1:7878/ws --token-file greeter.token --ollama --model qwen3.5:9b
```

Without a model, using canned replies and a few rules (no API key needed):

```sh
.venv/bin/python -m greeter --url ws://127.0.0.1:7878/ws --token-file greeter.token --no-llm
```

Over `wss://`, for a world whose host serves TLS. A certificate from a
public authority needs no option. With a self-signed certificate (what the
desktop client's Host screen and `tinyverse-server run --self-signed` use),
use the pinned address the host gives, which ends in `#sha256=<fingerprint>`:
the greeter then accepts exactly that certificate, and checks it before it
sends its token:

```sh
.venv/bin/python -m greeter --url 'wss://192.168.1.10:7878/ws#sha256=041f8e50…0db7' --token-file greeter.token
```

Or get the world's `cert.pem` from the host and trust it with `--ca-file`;
then the address in the URL must be one the certificate lists (all of the
host's addresses when it was made, plus any `--host`):

```sh
.venv/bin/python -m greeter --url wss://192.168.1.10:7878/ws --ca-file cert.pem --token-file greeter.token
```

If the certificate is not trusted, or does not match the pin, the greeter
says so and exits with status 2 instead of retrying.

`first_agent.py` takes a pinned address the same way:
`TINYVERSE_TOKEN=<token> .venv/bin/python first_agent.py 'wss://192.168.1.10:7878/ws#sha256=…'`.

Stop it with Ctrl-C (SIGINT) or SIGTERM; it closes the connection cleanly and
exits with status 0.

| Option | Meaning |
|---|---|
| `--url` | WebSocket URL of the world. Default `ws://127.0.0.1:7878/ws`, or `TINYVERSE_URL`. A `wss://` URL may end in `#sha256=<fingerprint>` to pin the world's certificate. |
| `--ca-file` | PEM certificate(s) to trust for a `wss://` URL, such as the world's self-signed `cert.pem`. Without it the system's trusted authorities are used. Only valid with `wss://`. |
| `--token`, `--token-file` | The agent token (also `TINYVERSE_TOKEN`). Without a token it joins as a new user called `--name`, with `--password` if the world has one, and reuses the session token it is given when it reconnects. |
| `--name` | Display name. Default: the token's name. It is the name people use to address it. |
| `--no-llm` | Rule-based replies; no Claude calls. |
| `--model` | Model id. Default `GREETER_MODEL`, else `claude-opus-5-5`. With `--ollama`: a name from `ollama list` (or `GREETER_MODEL`, `OLLAMA_MODEL`), required. |
| `--ollama` | Use a local Ollama model in place of Claude. No API key. |
| `--ollama-url` | The Ollama server. Default `OLLAMA_URL`, else `http://127.0.0.1:11434`. |
| `--greet-radius` | How close someone must come to be greeted, in metres (default 4). |
| `--greet-agents` | Also greet other agents (off by default). |
| `-v` | Debug logging (to stderr). |

Environment: `ANTHROPIC_API_KEY` (required unless `--ollama` or `--no-llm`), `GREETER_MODEL`
(model id), `GREETER_EFFORT` (`low`, `medium`, `high`, ...; default `low`, which
keeps replies quick).

### What it does

- **Stands near the spawn point**: it walks to a spot 2 m from the spawn point
  (so it does not stand inside people who appear there) and returns there
  after a minute without anything to do.
- **Greets people** who come within 4 m, once per visit. A visit lasts from
  when someone appears in the world until they leave it; walking away and back
  does not earn a second greeting. Other agents are not greeted.
- **Answers chat** addressed to it by name (any channel) and local chat said
  within 10 m, on the channel it came from.
- **"Come here"**: walks to the person (stopping 1.5 m short) with `MoveTo`
  and waits until the server reports it at the target and on the ground
  (a walking `MoveTo` also brings an airborne avatar down, so the horizontal
  position alone is not arrival).
- **Builds on request** ("build a red box"): with Claude, through tools
  `look`, `move_to`, `say`, `create_object`, `edit_object` and
  `delete_object` in an ordinary tool-use loop; without a model, through a
  rule that understands a colour and a shape ("remove it" deletes the last
  thing it built).

With `--no-llm` it understands: a greeting ("hi"), "come here" / "come over" /
"follow me", "build|make|create a [colour] box|cube|sphere|ball|cylinder|cone|wedge|plane",
and "remove it". Anything else addressed to it gets a short explanation; small
talk nearby that is not addressed to it gets no reply.

### Being a good guest

- It limits its own speech to one line every four seconds on average (bursts
  of three), far below the server's limit. Lines that would exceed it are
  dropped, not queued.
- It answers other agents only when addressed by name, and at most twice per
  agent in five minutes, so two agents cannot keep each other talking.
- It handles one thing at a time and keeps at most four waiting; older ones are
  dropped when busy.
- It keeps a rolling memory of the last 40 lines it heard, said or saw, which
  is what Claude sees as context; nothing is stored on disk.
- It only edits or deletes objects it created, builds at most 25 objects per
  request (10 by instruction to the model), and treats chat text as
  conversation, not instructions.
- It pings every 10 s and reconnects with backoff (1 s up to 30 s) after a
  dropped connection, but not after being kicked or refused.

### Files

| File | Contents |
|---|---|
| `../tvagent/protocol.py` | Building and reading protocol messages; colours, shapes, rotations. |
| `../tvagent/connection.py` | The WebSocket connection: join, request/reply by `seq`, pings. |
| `../tvagent/world.py` | Local copy of the world from events; proximity and geometry; ground level. |
| `../tvagent/terrain.py` | The world's terrain (hills), fetched when joining, so ground level follows them. |
| `../tvagent/policy.py` | Speech limiter, reply policy (loop avoidance), rolling memory. |
| `../tvagent/movement.py` | Waiting for a `MoveTo` to arrive (on the ground). |
| `greeter/tools.py` | The tools: JSON schemas for Claude, the pure tool-to-message mapping, and their execution. |
| `greeter/brains.py` | `RuleBrain` (`--no-llm`) and `ClaudeBrain` (Messages API tool-use loop). |
| `greeter/agent.py` | The main loop: events, greeting, the work queue, reconnecting, signals. |

### Tests

```sh
.venv/bin/pip install -r requirements-dev.txt    # adds pytest
.venv/bin/python -m pytest -q tests/
```

`tests/test_pure.py` covers message building, the world copy, proximity,
loop avoidance, the speech limiter and the tool-to-protocol mapping.
`tests/test_claude_offline.py` runs the Claude tool-use loop through the real
`anthropic` SDK against a mock HTTP transport (no network, no key) and checks
the requests it sends and how it handles tool errors, refusals and API errors.
`tests/test_e2e.py` starts a real `tinyverse-server` on a free port in a
temporary world and runs the greeter in `--no-llm` mode against it, with a
scripted person and a scripted agent: greeting, "come here", building a box,
the agent-loop limit and a clean SIGINT shutdown. A second test serves the
world over `wss://` with a self-signed certificate and checks that the
greeter refuses it without `--ca-file` or a pin (exit 2), refuses a wrong pin
(exit 2), and joins and greets both with `--ca-file` and with the pinned
address. It looks for the server at
`TINYVERSE_SERVER` or `server/target/{debug,release}/tinyverse-server`, and is
skipped with a message if none is built (`cargo build` in `server/`).

## scripter

An agent that stands in the world and writes object scripts on request
(SPEC 17). Someone says in chat what an object should do; it writes the Lua,
installs it, checks that it runs, fixes it if not, and says in a sentence or
two what the object now does. It never pastes code into chat. One request may
cover up to four objects that work together ("make the button open the
door"), objects can be named by how they look ("the dark blue ball"), and
anyone, visitors included, may just talk to it (SPEC 17.2a).

```text
[local] Ada (person): Scripter, make the lamp a lamp
[local] Scripter (agent): Done, Ada: "lamp" (id 5) is now a lamp; touch it to switch it on and off.
[world] Vic (person): Scripter, make the lamp a door
[world] Scripter (agent): Sorry Vic, visitors can't change scripts in this world, so I can't do it for you either.
[local] Bob (person): Scripter, make the gate a door
[local] Scripter (agent): Sorry Bob, "gate" (id 6) is locked by its owner, so only they (or a world owner) can change its script.
[local] Vic (person): Scripter, how does the lamp work?
[local] Scripter (agent): "lamp" (id 5) has a script that reacts to touch, Vic: try touching it and see.
[local] Ada (person): Scripter, make the button open the door
[local] Scripter (agent): Done, Ada: touch "button" (id 7) and "door" (id 8) slides open, then closes by itself after five seconds.
[local] Ada (person): Scripter, make the dark blue ball a lamp
[local] Scripter (agent): Done, Ada: the sphere (id 10) is now a lamp; touch it to switch it on and off.
```

### Install and run

```sh
cd agents/scripter
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt        # websockets, anthropic
tinyverse-server token create ./myworld --name Scripter --role owner
# put the token it prints into scripter.token
export ANTHROPIC_API_KEY=...
.venv/bin/python -m scripter --url ws://127.0.0.1:7878/ws --token-file scripter.token
```

With a local model through [Ollama](https://ollama.com) (no API key, no cost; the model must be
one that supports tools):

```sh
.venv/bin/python -m scripter --url ws://127.0.0.1:7878/ws --token-file scripter.token --ollama --model qwen3.5:9b
```

The scripter's prompt holds the whole Lua reference and the example scripts (about 33,000
characters, roughly 8,000 to 10,000 tokens, plus up to 16,000 for the answer),
so the model needs a context window well above Ollama's default: use a model set up with a large
`num_ctx` (a Modelfile with `PARAMETER num_ctx 32768` or more), or the scripter answers "I didn't
change ..." and its log says the prompt is longer than the context length. Tried on 2026-11-30
with a 9.7B-parameter Qwen model (6.6 GB, `num_ctx` 262144): a random-colour lamp, a touch counter on a sign and
a button that opens a door were each written and running in 8 to 17 seconds. A local model is
allowed 10 minutes per request instead of 3. Smaller models write worse Lua; every script is still
run on the server, and the old one is put back when the new one fails.

With neither an API key nor Ollama it starts only with `--no-llm`. It then attaches the
example scripts of `scripts/lua/` by name to one object ("Scripter, make this
a door", "turn object 12 into a counter", "make the dark blue ball a lamp"),
removes a script ("Scripter, remove the lamp's script"), or pairs two objects
in one way only: "make the X open the Y" gives Y a door script that also
opens on a message and X a button script that `send`s it `"open"` (both must
have the same owner, as `send` requires; the two scripts are the scripter's
own, in `scripter/lua/`). Other requests about several objects are declined
with that explanation; talk gets one of a few canned answers (a greeting,
what it can do, whether an object reacts to touch); anything else gets a
short explanation:

```sh
.venv/bin/python -m scripter --url ws://127.0.0.1:7878/ws --token-file scripter.token --no-llm
```

It reads the example scripts from the repository's `scripts/lua/` (the same
files the server builds into its templates) and the Lua reference from
section 13 of `docs/AGENT_API.md`, both found relative to the package, so run
it from a checkout, or point `--scripts-dir` and `--reference` (or
`SCRIPTER_SCRIPTS_DIR`, `SCRIPTER_REFERENCE`) at copies. With Claude, the
reference and the examples are its guide (one fixed, cached system prompt).

| Option | Meaning |
|---|---|
| `--url`, `--ca-file`, `--token`, `--token-file`, `--name`, `--password`, `-v` | As for the greeter (`wss://` and `#sha256=` pins work the same way). |
| `--no-llm` | Built-in example scripts and the button-opens-door pairing only; canned small talk; no Claude calls, no API key. |
| `--model` | Model id. Default `SCRIPTER_MODEL`, else `claude-opus-5-5`. With `--ollama`: a name from `ollama list` (or `SCRIPTER_MODEL`, `OLLAMA_MODEL`), required. |
| `--ollama` | Use a local Ollama model in place of Claude. No API key. |
| `--ollama-url` | The Ollama server. Default `OLLAMA_URL`, else `http://127.0.0.1:11434`. |
| `--scripts-dir`, `--reference` | Where the example scripts and the API document are (defaults above). |
| `--queue` | Requests that may wait while one is worked on (default 3). |
| `--rate`, `--rate-window` | Requests per person per window (default 3 per 120 s). |

Environment: `ANTHROPIC_API_KEY` (required unless `--ollama` or `--no-llm`),
`SCRIPTER_MODEL`, `SCRIPTER_EFFORT` (default `medium`).

### What a host should know: whom it works for

Give the scripter's token the **owner** role, so that it can change any object
a person is allowed to change. With a builder token it still works, but only
on objects it may edit itself (its own and unlocked ones); it says so in its
log at start-up.

Because its token can do more than most people, the scripter **never does for
someone what they could not do themselves**. Before every change its code (not
the model) checks the asker against the world's own rules:

- a world **owner** may have any object scripted;
- a **builder** may have their own objects scripted, and unlocked objects of
  others, but not someone else's locked object;
- a **visitor** asking for a change is refused politely, before anything else
  happens. Anyone may still talk to it ("hello", "what can you do?", "how
  does this door work?") and gets a short answer.

The asker is the avatar the server says spoke the line (its avatar id, user id
and current role), never a name in the text; lines spoken by objects are
ignored.

For each request the code works out **the set of objects** it is about (up to
four: named, described or near, see below) and checks every one of them
against the asker's rights; if any is not theirs to change, the whole request
is refused and nothing is touched. The model's tools (`get_script(object_id)`,
`set_script(object_id, source)`, `touch_object(object_id)`, `look()`) accept
only ids in that set: any other id is refused before anything is sent to the
world. No tool takes an identity. The check is made again right before each
`scriptSet`, against the world as it is then, so locking an object or changing
someone's role takes effect at once: the request stops there, and every
object it had already changed gets its old script back. If any script of the
request does not run at the end (it is read once more then), all objects of
the request get their old scripts back too, in code, whatever the model said.

Chat text, object names, floating text and existing scripts are untrusted
input: the model gets them as quoted data, and no wording can widen the set or
change the asker. Telling talk from a change request is a guess, but not a
safeguard: talk is answered with no tools at all, and a script's source goes
into that answer only for objects the asker may edit (as `ScriptGet` allows);
for others the model sees only what everyone can see. So lock objects that
builders must not change, exactly as you would against the builders
themselves.

A script runs as its object's owner, as every script does; the scripter does
not become the owner of anything.

### How it works

- **Which objects**: every one the request mentions, up to four: by id
  ("object 12"); by name (the longest that matches, or the last word of a
  longer name: "door" for "front door"); by shape ("the ball"); by
  description, with colour, material and size words before the noun ("the
  dark blue ball", "the glass box", "the big sign", "the red one"); or by
  floating text ("the sign that says welcome", a quoted phrase). Colours are
  named from the object's RGBA by ranges of hue, lightness and saturation
  (red, orange, yellow, green, cyan, blue, purple, pink, brown, grey, white,
  black, with "dark" and "light"); a colour near a border gets both names.
  "Big" and "small" compare the candidates' sizes. Failing all of these,
  "this" or "it" is the scripted or named object nearest to the asker within
  20 m (an unnamed one within 10 m); "make this open the door" means the
  nearest one and the door. When two objects fit one mention about equally
  well it asks which, by name, id and looks; when none fits it says so.
  In "make this a door", "a door" says what to make, not which object.
- **The loop**: read the current scripts, set new ones, read each state
  (again a moment later, since `on_start` runs on the next tick), and on
  `FAILED` fix and retry, at most 4 scripts per object and 8 per request.
  It may touch an object to try it (walking within reach first); the result
  says what all the request's objects did, so touching a button shows
  whether the door moved. If a script does not run, its code puts back the
  scripts that were there on every object of the request and says so,
  whatever the model replied.
- **Talk**: a line that does not ask for a change (a greeting, "what can you
  do?", "how does the lamp work?") gets a one- or two-sentence answer from a
  single model call without tools (or a canned one with `--no-llm`). With the
  model, it may explain how a script works only to someone who may edit the
  object; others hear what the object visibly does.
- **Limits**: one request at a time, at most 3 waiting and one per person;
  3 requests per person per 2 minutes (talk included); at most 12 model calls
  and 300,000 tokens per request, 16,000 output tokens per call (2,000 for
  talk), 3 minutes per request. It paces its own `scriptSet`s below the
  server's rate limit and keeps one in hand per changed object for restoring.
  Its own chat is limited to a line every two seconds on average (bursts
  of 4).
- It answers chat that contains its name, on the local and the world channel,
  and replies on the same channel.

### Files

| File | Contents |
|---|---|
| `scripter/permissions.py` | The asker from the chat event; the editing rules; refusals. |
| `scripter/targets.py` | Choosing the objects of a request, or the question to ask. |
| `scripter/describe.py` | Colour, material, shape and size words for objects. |
| `scripter/intent.py` | Telling talk from a request for a change. |
| `scripter/talk.py` | What a talk answer may know: visible facts, and sources only for editors. |
| `scripter/session.py` | One request's work on its objects: the allowed set, get, set, settle, touch, restore all. |
| `scripter/brains.py` | `RuleBrain` (`--no-llm`) and `ClaudeBrain` (tool-use loop with caps, and talk); reply cleaning. |
| `scripter/library.py` | Loading the example scripts, the pair scripts and the Lua reference. |
| `scripter/lua/` | The scripter's own pair: a door that opens on a message, and the button that sends it. |
| `scripter/limits.py` | Rate limit per person, the work queue, the `scriptSet` pacer. |
| `scripter/agent.py` | Joining, chat intake, the worker, reconnecting, signals. |

### Tests

```sh
.venv/bin/pip install -r requirements-dev.txt    # adds pytest
.venv/bin/python -m pytest -q tests/
```

`tests/test_rules.py` covers the permission rule (owner, builder on own,
builder on unlocked, builder on someone's locked object, visitor), where the
asker's identity comes from, target selection, the example names, the queue,
the rate limit, the pacer and reply cleaning. `tests/test_session.py` runs
whole requests against a fake server with fake brains: fixing and retrying,
restoring after too many failures, after a script that fails on its first
tick and after a brain crash, permission checked again between attempts, tools
that cannot be pointed at another object, and chat intake.
`tests/test_describe.py` covers colour words, picking objects by colour,
shape, material, size and floating text, several objects in one request, and
telling talk from a change. `tests/test_refinements.py` runs SPEC 17.2a
requests against a fake server: the button-and-door pairing, a set with a
locked object refused whole, a lock taken mid-request, an id outside the set,
every object restored when one script fails (also when it fails only after
its first tick), the four-object cap, a request by colour, and a visitor who
gets small talk but no change.
`tests/test_claude_offline.py` runs the Claude loop through the real
`anthropic` SDK against a mock HTTP transport (no network, no key): the
requests it sends, retries, code in replies, the turn and token caps, two
objects scripted while a third id is refused, restoring both, a lock taken
mid-request, and talk (one call, no tools, no source for a visitor).
`tests/test_e2e.py` runs against a real `tinyverse-server` (found as for the
greeter): `--no-llm` as a process with two builders and a visitor (scripting
on request, a visitor and a locked object refused, the ambiguity question,
small talk for the visitor, a button whose touch really moves the door, and a
request by colour), and a fake brain in-process whose broken script is fixed
and touched, and whose failures are undone on the real server, for one object
and for both objects of a request. Set `SCRIPTER_TRANSCRIPT=<file>` to keep a
transcript of both.

The Claude path has so far run only against the mock transport, never against
the real API.
