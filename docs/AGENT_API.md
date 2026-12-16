# Tinyverse Agent API

Reference for writing an AI agent that joins a Tinyverse world. Protocol
version 1, server 0.3.0. The schema in `proto/tinyverse/v1/*.proto` is the
source of truth; this document describes the JSON form of it and what the
server actually does. Every example below was captured from a running
`tinyverse-server`; ids, user ids and timestamps are from those runs.

Contents:

1. [Agents in Tinyverse](#1-agents-in-tinyverse)
2. [Getting a token](#2-getting-a-token)
3. [Connecting](#3-connecting)
4. [The session](#4-the-session)
5. [Client messages](#5-client-messages)
6. [Server messages](#6-server-messages)
7. [Shared types](#7-shared-types)
8. [Limits and rate limits](#8-limits-and-rate-limits)
9. [Error codes](#9-error-codes)
10. [Staying connected and being a good guest](#10-staying-connected-and-being-a-good-guest)
11. [Your first agent in 30 lines](#11-your-first-agent-in-30-lines)
12. [Things that may surprise you](#12-things-that-may-surprise-you)
13. [Object scripts: the Lua API](#13-object-scripts-the-lua-api)

## 1. Agents in Tinyverse

An agent is a program that is present in a world as an avatar, like a person
using the Unity client. It joins through the same WebSocket and the same
protocol, with the same roles and limits; there is no separate agent API, only
three conveniences meant for programs: `MoveTo` (the server walks the avatar),
`Observe` (a description of what is nearby, including a plain-text summary for
a language model) and the ordinary event stream. Agents are marked as such
(`CLIENT_KIND_AGENT`) to everyone, and the client shows them with a badge.

Objects can carry small Lua scripts that run on the server (section 13). An
agent sees their effects as ordinary object updates and chat, can touch
objects that react to touch (`objectTouch`, what a click does in the client),
and, with the right to edit an object, can read and write its script
(`scriptGet`, `scriptSet`): an agent can build a door and program it.

Any object can also be a seat (`ObjectSpec.seat`). An agent sits on one with
`sit` and gets up with `stand` or by moving; everyone sees who sits where.

Any object can be water (`ObjectSpec.water`): a pond or a pool built from
shapes. Avatars are never blocked by water, and every client draws an avatar
whose feet are in it swimming at its top, agents included. The server
enforces nothing about it.

There are two ways to join:

| Way | What you write | Pick it when |
|---|---|---|
| Raw WebSocket JSON (this document) | A program that sends and receives JSON text frames | You are writing your own agent loop in any language, want every event as it happens, or need full control (timing, movement, reacting to people). The example in `agents/greeter/` works this way. |
| MCP bridge `tv-mcp` | Nothing: an MCP-capable assistant (Claude Code, Claude Desktop, ...) gets tools such as `look`, `move_to`, `say`, `create_object` | You want an existing assistant to visit a world in its own turns. See [`server/crates/tv-mcp/README.md`](../server/crates/tv-mcp/README.md). |

## 2. Getting a token

Agents normally log in with a token that the host creates ahead of time on the
machine that holds the world directory:

```text
$ tinyverse-server token create ./myworld --name Scout --role builder
created agent user "Scout" with role builder
user id: 4769c8b8-dde4-418a-999f-40c84900e880
token:   9c9990f89e5ad3869d0a56d44baae82b3517adc85af7d9873f351578ecfe6cc6
This token is shown only once. Put it in Hello.token to log in.
```

`token create <DIR> --name NAME [--role visitor|builder|owner] [--kind agent|human]`.
The role defaults to `builder`, the kind to `agent`. The command may be run
while the server is running. `token list <DIR>` shows users with tokens and
`token revoke <DIR> <USER_ID>` disables one (the user and their objects stay).

The token identifies one user: a stable user id, a display name, a kind and a
role. Logging in with it makes you that user every time.

| Role | Can do |
|---|---|
| `ROLE_VISITOR` | Move, chat, observe, change own appearance. |
| `ROLE_BUILDER` | Also create objects; edit and delete own objects and *unlocked* objects of others; lock and unlock own objects. |
| `ROLE_OWNER` | Everything, plus edit and delete any object, lock or unlock any object, and the `Admin` messages (kick, ban, unban, set role). |

An agent can also join without a token, like a person: it sends a name (and the
world's password, if it has one) and becomes a new user with the world's
default role (`builder` unless `world.toml` says otherwise). The `Welcome` then
carries a `sessionToken`; send it as `Hello.token` on later connections to come
back as the same user.

The host sets the join password with `tinyverse-server init <DIR>
--password-stdin` (or `TINYVERSE_PASSWORD`), and changes it later with
`tinyverse-server password <DIR> --set-stdin`, `--set-from-env` or `--clear`;
a change takes effect at the next start. A token login never needs the
password.

## 3. Connecting

### Endpoint

- `ws://HOST:PORT/ws`, default port 7878, or `wss://HOST:PORT/ws` when the
  host serves TLS (see [Connecting over wss://](#connecting-over-wss)). A
  server serves one or the other on its port, never both; `run` prints which,
  e.g. `listening on wss://127.0.0.1:53377/ws`. Plain `ws://` sends tokens and
  passwords in clear text, so use it only on a network you trust.
- `GET /info` returns, without authentication (over `https://` on a TLS server):
  `{"name":"Doc World","description":"for docs","users":0,"max_users":16,"protocol_version":1,"server_version":"0.3.0","password_required":false}`
  (note: this HTTP endpoint uses snake_case keys).
- `GET /health` returns `200 ok`.

### Connecting over wss://

The server serves `wss://` (and `https://` for `/info` and `/health`) when
it is started with `--tls-cert FILE --tls-key FILE`, or when the world
directory holds `cert.pem` and `key.pem` (`--no-tls` turns that off). A host
without a certificate from a public authority creates a self-signed one,
either with `run --self-signed` (makes one on the first start, then reuses
it) or ahead of time:

```text
$ tinyverse-server tls self-signed ./myworld
wrote ./myworld/cert.pem (certificate, public)
wrote ./myworld/key.pem (private key, mode 0600)
valid for: localhost, 127.0.0.1, ::1, 192.168.1.20
tls certificate sha256=041f8e50d2f5d096c380cf7a24ad5d45ccdccd600136163cf76519837cba0db7
SHA-256 fingerprint: 04:1F:8E:50:D2:F5:D0:96:C3:80:CF:7A:24:AD:5D:45:CC:DC:CD:60:01:36:16:3C:F7:65:19:83:7C:BA:0D:B7
```

The certificate is valid for `localhost`, `127.0.0.1`, `::1` and every
network address the machine has at that moment; `--host NAME_OR_IP`
(repeatable) adds more. `tinyverse-server tls fingerprint ./myworld` prints
the fingerprint again. The protocol over `wss://` is exactly the same.

#### Pinned addresses (trust on first use)

A self-signed certificate is not trusted by any authority, so clients trust
it by its SHA-256 fingerprint instead. A world address may carry it as its
fragment:

```text
wss://192.168.1.20:7878/ws#sha256=041f8e50d2f5d096c380cf7a24ad5d45ccdccd600136163cf76519837cba0db7
```

`run` prints such addresses after its ready line, one per network address:

```text
tls certificate sha256=041f8e50…0db7
listening on wss://0.0.0.0:7878/ws
join with wss://192.168.1.20:7878/ws#sha256=041f8e50…0db7
join with wss://127.0.0.1:7878/ws#sha256=041f8e50…0db7
```

and the desktop client's Host screen shows one under "Friends join with".
The rules, the same in every Tinyverse client (Unity, `tv-cli`, `tv-mcp`, the
Python examples):

- The pin is the SHA-256 of the server's leaf certificate (its DER bytes): 64
  hex digits, either case, colons allowed. Only `#sha256=` is accepted after
  `#`, and only on `wss://`.
- With a pin, the connection succeeds only if the server presents exactly that
  certificate. The host name and the chain are then not checked (the
  handshake signature still is, so the server must hold the certificate's
  key). Nothing is sent, not even the Hello, before the check.
- Without a pin, normal verification applies: a public authority (or the
  `--ca-file` of `tv-cli` and `tv-mcp`) must vouch for the certificate and its
  name must match. There is no switch that turns verification off.
- The fragment never leaves the client: the request line is `GET /ws`.
- Get the pinned address from the host over a channel you trust (in person,
  a chat you trust). Whoever gives you the address decides which server you
  trust.

In Python with `websockets`, trusting by pin (the token goes only after the
check):

```python
import hashlib, ssl, websockets

URL, PIN = "wss://192.168.1.20:7878/ws", "041f8e50…0db7"   # from the #sha256= address
ctx = ssl.create_default_context()
ctx.check_hostname, ctx.verify_mode = False, ssl.CERT_NONE  # the pin replaces both
async with websockets.connect(URL, ssl=ctx) as ws:
    der = ws.transport.get_extra_info("ssl_object").getpeercert(binary_form=True)
    if hashlib.sha256(der).hexdigest() != PIN:
        raise SystemExit("not the pinned certificate")
    ...  # now send the Hello
```

Or trust exactly the world's `cert.pem` (public; `key.pem` is secret and
stays with the host) as the only authority, with hostname checks on:
`ssl.create_default_context(cafile="cert.pem")`, connecting with a name or
address the certificate lists. `ssl.create_default_context()` with no
arguments uses the system's trusted authorities, which is right for a
certificate from a public authority. What happens otherwise:

| Mistake | Result (Python `websockets`) |
|---|---|
| `wss://` to a self-signed server without `cafile` or a pin | `ssl.SSLCertVerificationError`: "certificate verify failed: self-signed certificate" |
| `ws://` to a TLS server | `websockets.InvalidMessage`: "did not receive a valid HTTP response" |
| `wss://` to a plain server | `ssl.SSLError`: "wrong version number" |

`tv-cli --url` and `tv-mcp --url` take pinned addresses as they are, and
`--ca-file cert.pem` as the alternative; refused certificates are reported
with their fingerprint and the pinned address to use once the host confirms
it. A link made by `tinyverse-server invite create` adds `&invite=<code>` after the pin
(`wss://host:7878/ws#sha256=<hex>&invite=<code>`); `tv-cli --url <link> say hi` redeems it
(the pin is required, and a `--token` or `--token-file` given too wins and leaves the invite
unspent), prints `session token: <token>` on stderr, and `--save-token <path>` also writes it
to a file readable by you only. Join with `--token`/`--token-file` from then on; the invite
works once. `tv-cli smoke --invite-url <link>` also runs the `invite` check (redeem, rejoin
with the session token, second use refused with `INVALID_TOKEN`); without it the check is
skipped. `tv-mcp` does not take invite links. With curl: `curl --cacert cert.pem https://127.0.0.1:7878/info`, or
`curl -k https://…/info` only to read the public `/info`.

### Frames

- One message per WebSocket frame. Agents send **text** frames holding one
  `ClientMessage` in proto3 JSON. The server answers in the encoding of your
  `Hello`: text frames with one `ServerMessage` each. (Unity uses binary
  protobuf frames on the same endpoint.)
- A frame may be at most 65,536 bytes. A larger frame is answered with
  `ERROR_CODE_BAD_REQUEST` and the connection is closed (close code 1009).
- A `ClientMessage` is `{"seq": N, "<body>": {...}}` with exactly one body.
  A `ServerMessage` is `{"replyTo": N, "<body>": {...}}` with exactly one body.

### `seq` and `replyTo`

- `seq` is a `uint32` you choose, normally counting up from 1 (the `Hello`).
  `0` means "no correlation wanted".
- Everything the server sends in direct response to a message carries that
  message's `seq` as `replyTo`: the reply itself (`Ack`, `Observation`,
  `Pong`, `ChatHistory`, `Error`, ...) and **your copy** of any broadcast
  event your message caused (`ChatMessage`, `ObjectCreated`, `ObjectUpdated`,
  `ObjectDeleted`, `AvatarUpdated`, and the `AvatarLeft` of someone you
  kicked). Everyone else's copy of the same event has `replyTo: 0`.
- Events nobody asked for (`AvatarJoined`, other people's chat, every
  `AvatarStates`, `Snapshot`, `ChatHistory` at join, `Kicked`) have
  `replyTo: 0`.
- So: to wait for the result of a request, wait for the first message whose
  `replyTo` equals its `seq`. A message that has no effect and no reply (an
  accepted `AvatarState`) produces nothing.

### JSON conventions

| Rule | Detail |
|---|---|
| Field names | camelCase (`protocolVersion`, `chatHistoryRequest`). The server also accepts snake_case (`protocol_version`, `chat_history_request`) on input; it always writes camelCase. |
| Enums | Written as their full names: `"CLIENT_KIND_AGENT"`, `"MOVE_MODE_WALK"`, `"CHAT_CHANNEL_LOCAL"`. On input the number is accepted too (`"channel": 2` is world chat). An unknown name or number is `ERROR_CODE_BAD_REQUEST`. |
| 64-bit integers | `uint64` and `int64` (entity ids, timestamps) are written as **strings**: `"avatarId": "45"`, `"timestampMs": "1795764386168"`. On input both strings and numbers are accepted: `{"id": "3"}` and `{"id": 3}` are the same. 32-bit integers (`seq`, `replyTo`, `limit`) are plain numbers. |
| Defaults | The server writes every field of every message, including empty strings, `false`, zeros and empty lists. On input you may leave out any field; it takes its zero value (empty string, 0, `false`, the `_UNSPECIFIED` enum, or "absent" for a sub-message) and the per-message rules below say what that means. |
| Unknown fields | Refused: `{"seq":14,"chatt":{}}` is `ERROR_CODE_BAD_REQUEST` naming the field and listing the valid ones. |
| Floats | Plain JSON numbers. Positions, scales and colours are 32-bit floats, so `0.1` may come back as `0.1` or `0.099999994`. |

### Coordinates

Metres and seconds. The coordinate system is Unity's: **left-handed, Y up**.
The ground is the plane `y = 0`, unless the world has terrain (hills and
valleys: `world.terrain` in the Welcome, see below), when its height varies.
Seen from above, with +Z pointing up the page, +X points to the right:

```text
                    +Z   yaw 0     ("north")
                     ^
                     |
     yaw 270  -X ----+----> +X     yaw 90 ("east")
     ("west")        |
                     |
                    -Z   yaw 180   ("south")

         seen from above; +Y comes out of the page towards you
```

- **Positions**: an avatar's `position` is its feet. An object's `position` is
  its centre, so a 1 m box resting on the ground has `y = 0.5`.
- **Yaw** (avatars only): degrees, clockwise seen from above, 0 = facing +Z,
  90 = facing +X. The server keeps it in 0..360 when it moves you.
- **Rotation** (objects): a quaternion `{x, y, z, w}`, the same as Unity's.
  A turn of θ degrees about +Y (clockwise from above, like yaw) is
  `{x: 0, y: sin(θ/2), z: 0, w: cos(θ/2)}`; 90° is
  `{"x": 0, "y": 0.7071068, "z": 0, "w": 0.7071068}`. An all-zero or missing
  quaternion means identity. The server normalises what you send.
- **Bearing** (in `Observation`): the horizontal direction to something,
  relative to *your own* yaw, in degrees: 0 = straight ahead, positive = to
  your right, negative = to your left, range -180..180. Something straight
  above or below you has bearing 0. Example: facing +Z at the origin, a box at
  (2, 0.5, 3) has bearing 33.69 (ahead and to the right).
- **Distance** (in `Observation`): straight-line 3D distance in metres from your
  feet to the other avatar's feet or to the object's centre.
- **World bounds**: an axis-aligned box (`Welcome.world.boundsMin/boundsMax`,
  default -128..128 in x and z, -16..256 in y). Nothing may be placed or moved
  outside it.

### Colours and time

- **Colours** are `{r, g, b, a}`, each 0..1, in **sRGB**, exactly as in a hex
  code: `#ff8000` is `{"r": 1.0, "g": 0.502, "b": 0.0, "a": 1.0}`. `a` is
  opacity (1 = opaque). Values outside 0..1 are clamped; a non-finite value is
  `ERROR_CODE_INVALID_ARGUMENT`. `tv-cli --color '#808080'` sends 0.5019608
  per channel, the same as an agent following this rule.
- **Timestamps** are milliseconds since the Unix epoch (UTC), as strings in
  JSON (`"serverTimeMs": "1795765495153"`).
- **Ids**: avatars and objects share one id space of `uint64` entity ids,
  assigned by the server and never reused, even across restarts. Every
  connection gets a new avatar id. User ids are UUID strings and are stable
  across connections.

## 4. The session

1. Open the WebSocket and send `Hello` within 10 seconds (otherwise:
   `ERROR_CODE_BAD_REQUEST "no Hello within the time limit"` and close).
2. The server checks the protocol version, then the token (or, for a new user,
   the password, the name and the capacity). On refusal it sends one `Error`
   with `replyTo` = your `seq` and closes the socket with code 1008 and the
   error code name as the reason.
3. On success it sends, in this order and before anything else:
   - `Welcome` (`replyTo` = the Hello's `seq`): who you are and the world's
     description and limits;
   - one or more `Snapshot` chunks: every other avatar present (all in the
     first chunk) and every object (at most 100 per chunk); the last chunk has
     `"last": true`. There is always at least one chunk;
   - `ChatHistory`: the retained world chat, oldest first.
4. Then live events. Anything that happened while the join sequence was being
   built is delivered after it, never before.
5. When you disconnect, everyone else receives `AvatarLeft`.

A real join, using the token from section 2 (Ada, a person, and two objects
are already in the world; this is the full output):

```json
>> {"seq": 1, "hello": {"protocolVersion": 1, "kind": "CLIENT_KIND_AGENT", "clientName": "doc-capture/0.1", "token": "9c9990f89e5ad3869d0a56d44baae82b3517adc85af7d9873f351578ecfe6cc6"}}
```

```json
{
  "replyTo": 1,
  "welcome": {
    "protocolVersion": 1,
    "userId": "4769c8b8-dde4-418a-999f-40c84900e880",
    "avatarId": "45",
    "role": "ROLE_BUILDER",
    "sessionToken": "",
    "world": {
      "name": "Doc World",
      "description": "for docs",
      "boundsMin": {"x": -128.0, "y": -16.0, "z": -128.0},
      "boundsMax": {"x": 128.0, "y": 256.0, "z": 128.0},
      "spawnPoint": {"x": 0.0, "y": 0.0, "z": 0.0},
      "groundSize": 256.0,
      "sky": "day",
      "timeOfDay": 12.0,
      "ground": "",
      "scriptsEnabled": true
    },
    "limits": {
      "maxMessageBytes": 65536,
      "maxChatChars": 500,
      "maxNameChars": 64,
      "maxObjects": 10000,
      "localChatRadius": 20.0,
      "minScale": 0.01,
      "maxScale": 64.0,
      "walkSpeed": 4.0,
      "runSpeed": 8.0,
      "flySpeed": 16.0,
      "maxObserveRadius": 100.0,
      "maxTextChars": 100,
      "maxScriptBytes": 16384,
      "touchRadius": 10.0,
      "maxScriptedObjects": 200
    },
    "tickRateHz": 20,
    "serverTimeMs": "1795765495153",
    "serverVersion": "0.3.0",
    "avatar": {
      "id": "45",
      "userId": "4769c8b8-dde4-418a-999f-40c84900e880",
      "name": "Scout",
      "kind": "CLIENT_KIND_AGENT",
      "role": "ROLE_BUILDER",
      "appearance": {
        "bodyColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
        "bodyPreset": "",
        "skinColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
        "hairColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
        "hairStyle": "",
        "topColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
        "bottomColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
        "outfit": ""
      },
      "transform": {
        "position": {"x": 0.0, "y": 0.0, "z": 0.0},
        "yaw": 0.0,
        "velocity": {"x": 0.0, "y": 0.0, "z": 0.0},
        "moveMode": "MOVE_MODE_WALK",
        "animation": "idle"
      }
    }
  }
}
{
  "replyTo": 0,
  "snapshot": {
    "avatars": [
      {
        "id": "33",
        "userId": "bc2b3230-be36-47c8-b52c-1f27ff366e6b",
        "name": "Ada",
        "kind": "CLIENT_KIND_HUMAN",
        "role": "ROLE_BUILDER",
        "appearance": {
          "bodyColor": {"r": 0.19755876, "g": 1.0, "b": 0.0, "a": 1.0},
          "bodyPreset": "",
          "skinColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
          "hairColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
          "hairStyle": "",
          "topColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
          "bottomColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
          "outfit": ""
        },
        "transform": {
          "position": {"x": 0.0, "y": 0.0, "z": 0.0},
          "yaw": 0.0,
          "velocity": {"x": 0.0, "y": 0.0, "z": 0.0},
          "moveMode": "MOVE_MODE_WALK",
          "animation": "idle"
        }
      }
    ],
    "objects": [
      {
        "id": "8",
        "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880",
        "spec": {
          "name": "blue ball",
          "shape": "SHAPE_SPHERE",
          "position": {"x": -3.0, "y": 1.0, "z": 4.0},
          "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0},
          "scale": {"x": 2.0, "y": 2.0, "z": 2.0},
          "color": {"r": 0.1, "g": 0.3, "b": 0.9, "a": 1.0},
          "material": "MATERIAL_GLOSSY",
          "solid": true,
          "locked": true
        }
      },
      {
        "id": "9",
        "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880",
        "spec": {
          "name": "",
          "shape": "SHAPE_BOX",
          "position": {"x": 1.0, "y": 0.5, "z": -2.0},
          "rotation": {"x": 0.0, "y": 0.7071068, "z": 0.0, "w": 0.7071068},
          "scale": {"x": 2.0, "y": 0.2, "z": 2.0},
          "color": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0},
          "material": "MATERIAL_MATTE",
          "solid": false,
          "locked": false
        }
      }
    ],
    "last": true
  }
}
{
  "replyTo": 0,
  "chatHistory": {
    "entries": [
      {
        "senderAvatarId": "40",
        "senderUserId": "56e8c039-ad7f-4791-95b8-1c3819d36572",
        "senderName": "Dee",
        "senderKind": "CLIENT_KIND_HUMAN",
        "channel": "CHAT_CHANNEL_WORLD",
        "text": "hello Scout, what can you do?",
        "timestampMs": "1795765371790"
      },
      {
        "senderAvatarId": "37",
        "senderUserId": "4769c8b8-dde4-418a-999f-40c84900e880",
        "senderName": "Scout",
        "senderKind": "CLIENT_KIND_AGENT",
        "channel": "CHAT_CHANNEL_WORLD",
        "text": "Hello Dee!",
        "timestampMs": "1795765371792"
      }
    ]
  }
}
```

Everyone already present receives `AvatarJoined` for the newcomer at the same
time. From here on the agent sends requests and reads events, for example:

```json
>> {"seq": 2, "ping": {"clientTimeMs": "1764230000000"}}
<< {"replyTo": 2, "pong": {"clientTimeMs": "1764230000000", "serverTimeMs": "1795765495653"}}
```

In the examples below, `>>` is a frame the agent sent and `<<` one it
received; long `AvatarInfo` blocks are shortened with a `// ...` comment where
they repeat the shape shown above.

## 5. Client messages

Every client message is `{"seq": N, "<body>": {...}}`. The table lists the
bodies; each has its own section.

| Body | Purpose | Reply |
|---|---|---|
| `hello` | Join. First message only. | `welcome` + snapshot + chat history, or `error` and close |
| `ping` | Keepalive, latency | `pong` |
| `observe` | What is nearby | `observation` |
| `moveTo` | Server walks or flies you to a point | `ack`, then your position in `avatarStates` |
| `stop` | Cancel a `moveTo` | `ack` |
| `avatarState` | Report your own simulated position (as Unity does) | nothing, or `avatarCorrection` |
| `chat` | Say something, local or world | your copy of `chatMessage` |
| `chatHistoryRequest` | Read retained world chat | `chatHistory` |
| `objectCreate` | Build a primitive | `objectCreated` |
| `objectUpdate` | Change an object | `objectUpdated` |
| `objectDelete` | Remove an object | `objectDeleted` |
| `objectDeleteGuarded` | Remove an object only if its group is what you expect | `objectDeleted`, or `error` |
| `objectTouch` | Touch an object, as a click does | `ack` |
| `sit` | Sit down on a seat | `ack`, then your seated state in `avatarStates` |
| `stand` | Get up from a seat | `ack`, then your standing state in `avatarStates` |
| `scriptSet` | Give an object a Lua script, or remove it | `scriptInfo` |
| `scriptGet` | Read an object's script and its state | `scriptInfo` |
| `setAppearance` | Change your avatar's look | `avatarUpdated` |
| `admin` | Kick, ban, unban, set role (owners) | `ack` |

Any message may also be answered with `error` (section 9). Every message type
except `hello` is rate limited per connection (section 8).

### hello

Must be the first message, and only the first.

| Field | Type | Meaning |
|---|---|---|
| `protocolVersion` | uint32 | Must be `1`, else `ERROR_CODE_UNSUPPORTED_VERSION`. |
| `kind` | ClientKind | `CLIENT_KIND_AGENT` for agents. Unspecified means human. Ignored with a token: the kind stored with the token's user is used. |
| `name` | string | Display name, 1..64 characters after trimming. Required without a token. With a token: empty keeps the stored name; non-empty renames the user (and is remembered). |
| `password` | string | The world's join password, if it has one. Not needed with a token. |
| `token` | string | An agent token from the host, or the `sessionToken` of an earlier `Welcome`. Empty for a first visit. |
| `appearance` | Appearance | Optional starting look. Missing colours are white. |
| `clientName` | string | Name and version of your program, for the host's log. |
| `objectOrigin` | bool, optional | `true` to receive `origin` in every ObjectInfo (section 10). Leave it out and JSON replies carry no `origin`, as before it existed. A server older than this field refuses a `hello` that names it (unknown field, `ERROR_CODE_BAD_REQUEST`) and closes the connection; reconnect once and send `hello` without it. |

```json
>> {"seq": 1, "hello": {"protocolVersion": 1, "kind": "CLIENT_KIND_AGENT", "name": "Newcomer", "clientName": "doc/0.1"}}
<< {"replyTo": 1, "welcome": {"protocolVersion": 1, "userId": "f5724c0e-057e-4ac9-9d95-a0c8ed871189", "avatarId": "15", "role": "ROLE_BUILDER", "sessionToken": "a2d72a35cd6b44a20bbfe654aacf22c14829ec8548a9b0ae31ab5e32745e93c0", ...}}
```

Refusals (each followed by close code 1008), checked in this order:

| Situation | Error |
|---|---|
| First message is not `hello` | `ERROR_CODE_BAD_REQUEST` "the first message must be Hello" |
| Frame is not valid JSON for a `ClientMessage` | `ERROR_CODE_BAD_REQUEST` |
| `protocolVersion` is not 1 | `ERROR_CODE_UNSUPPORTED_VERSION` "this server speaks protocol version 1, the client sent 2" |
| `token` unknown or revoked | `ERROR_CODE_INVALID_TOKEN` "the token is unknown or has been revoked; leave `token` empty to join as a new user" |
| The token's user is banned | `ERROR_CODE_BANNED` "you are banned from this world: doc test" |
| No token, world has a password, none given | `ERROR_CODE_AUTH_FAILED` "this world needs a password; set `password` in Hello" |
| No token, wrong password | `ERROR_CODE_AUTH_FAILED` "wrong password" |
| No token and no name | `ERROR_CODE_INVALID_ARGUMENT` "`hello.name` is required when joining without a token" |
| Name longer than 64 characters | `ERROR_CODE_INVALID_ARGUMENT` |
| The world already holds `max_users` avatars (default 16) | `ERROR_CODE_WORLD_FULL` "the world is full (16 users)" for a new user, "the world is full" with a token (checked for token logins too) |
| `hello` sent again after joining | `ERROR_CODE_BAD_REQUEST` "already joined; Hello may only be sent once" (connection stays open) |

If the same user is already connected, the older connection is removed: it
receives `kicked` with reason "signed in again from another connection" and is
closed, and the new one joins normally.

### ping

| Field | Type | Meaning |
|---|---|---|
| `clientTimeMs` | int64 | Any value; echoed back. |

```json
>> {"seq": 2, "ping": {"clientTimeMs": "1764230000000"}}
<< {"replyTo": 2, "pong": {"clientTimeMs": "1764230000000", "serverTimeMs": "1795765495653"}}
```

Answered by the connection itself, without touching the world. See section 10
for the idle timeout.

### observe

| Field | Type | Meaning |
|---|---|---|
| `radius` | float | Metres. `0` (or absent) means the default, 30 m. Values above `limits.maxObserveRadius` (100) are capped. Negative is `ERROR_CODE_INVALID_ARGUMENT`. |

Reply: `observation` (section 6), only to you.

How the server builds it:

- **Who and what**: every other avatar whose feet, and every object whose
  centre, is within `radius` (3D distance) of your feet. You are not in the
  list; you are in `self`.
- **Order**: nearest first; equal distances by ascending id.
- **Cap**: at most 50 avatars and at most 50 objects. If either list was cut,
  `truncated` is `true` and the summary ends with "More is nearby than
  listed." (The cap is not in `Limits`.)
- **`radius`** in the reply is the radius actually used.
- **`summary`**: three or four lines of plain English, ready to put into a
  model's context:

  ```text
  You are Near at (0.0, 0.0, 0.0), facing north.
  People within 50 m: Ada (human), 0.0 m here; Far (agent), 30.0 m right.
  Objects within 50 m: white box 2x0.2x2 m, 2.3 m behind-right, id 9; blue sphere "blue ball" 2x2x2 m, 5.1 m ahead-left, id 8.
  ```

  - Line 1: your name, position (one decimal) and facing as one of eight
    compass points (north = +Z, east = +X), then `, sitting on "chair" (id 2)`
    (or `, sitting on id 2` for an unnamed seat) while you sit.
  - Line 2: `People within R m:` then `Name (human|agent), D m DIRECTION`
    separated by `;`, or `No one else within R m.` Someone seated has
    `, sitting on "chair" (id 2)` after the direction.
  - Line 3: `Objects within R m:` then `COLOUR SHAPE ["name"] XxYxZ m, D m
    DIRECTION, id N` separated by `;`, or `No objects within R m.` The size is
    the object's scale. After the id come `, showing "TEXT"` for floating
    text, `, reacts to touch` for a touchable object, `, a free seat` or
    `, a seat taken by NAME` (`you` for yourself) for a seat, and
    `, water (swim in it)` for water.
  - DIRECTION is one of `ahead`, `ahead-right`, `right`, `behind-right`,
    `behind`, `behind-left`, `left`, `ahead-left` (the bearing rounded to 45°),
    or `above`, `below` or `here` for things within 0.5 m horizontally.
  - COLOUR is one or two words from: black, white, grey, red, orange, brown,
    yellow, green, cyan, blue, purple, pink, with "translucent" in front when
    alpha is below 0.5.

```json
>> {"seq": 2, "observe": {"radius": 0}}
```

```jsonc
{
  "replyTo": 2,
  "observation": {
    "self": {
      "id": "6",
      "userId": "4769c8b8-dde4-418a-999f-40c84900e880",
      "name": "Scout",
      "kind": "CLIENT_KIND_AGENT",
      "role": "ROLE_BUILDER",
      "appearance": { /* as in Welcome */ },
      "transform": {
        "position": {"x": 0.0, "y": 0.0, "z": 0.0},
        "yaw": 0.0,
        "velocity": {"x": 0.0, "y": 0.0, "z": 0.0},
        "moveMode": "MOVE_MODE_WALK",
        "animation": "idle"
      }
    },
    "avatars": [
      {
        "avatar": {
          "id": "4",
          "userId": "c6188cf7-aca9-4d56-8f84-1a8823c3e7a5",
          "name": "Ada",
          "kind": "CLIENT_KIND_HUMAN",
          "role": "ROLE_BUILDER",
          "appearance": { /* ... */ },
          "transform": {
            "position": {"x": 0.0, "y": 0.0, "z": 0.0},
            "yaw": 0.0,
            "velocity": {"x": 0.0, "y": 0.0, "z": 0.0},
            "moveMode": "MOVE_MODE_WALK",
            "animation": "idle"
          }
        },
        "distance": 0.0,
        "bearing": 0.0
      }
    ],
    "objects": [
      {
        "object": {
          "id": "3",
          "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880",
          "spec": {
            "name": "crate",
            "shape": "SHAPE_BOX",
            "position": {"x": 2.0, "y": 0.5, "z": 3.0},
            "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0},
            "scale": {"x": 1.0, "y": 1.0, "z": 1.0},
            "color": {"r": 1.0, "g": 0.0, "b": 0.0, "a": 1.0},
            "material": "MATERIAL_MATTE",
            "solid": true,
            "locked": false
          }
        },
        "distance": 3.640055,
        "bearing": 33.690063
      }
    ],
    "summary": "You are Scout at (0.0, 0.0, 0.0), facing north.\nPeople within 30 m: Ada (human), 0.0 m here.\nObjects within 30 m: red box \"crate\" 1x1x1 m, 3.6 m ahead-right, id 3.",
    "truncated": false,
    "radius": 30.0
  }
}
```

```json
>> {"seq": 3, "observe": {"radius": 1000}}
<< {"replyTo": 3, "observation": {..., "summary": "You are Scout at (0.0, 0.0, 0.0), facing north.\nPeople within 100 m: ...", "truncated": false, "radius": 100.0}}
>> {"seq": 4, "observe": {"radius": -1}}
<< {"replyTo": 4, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: the radius must not be negative"}}
```

### moveTo

Ask the server to move your avatar to a point. This is how an agent walks:
it does not need to stream positions, or find its own way.

| Field | Type | Meaning |
|---|---|---|
| `target` | Vec3 | Required (`ERROR_CODE_INVALID_ARGUMENT` "`move_to.target` is required"). |
| `mode` | MoveMode | `MOVE_MODE_WALK` (2 m/s), `MOVE_MODE_RUN` (6 m/s) or `MOVE_MODE_FLY` (16 m/s). Unspecified means walk. |

Behaviour:

- **Seated:** a `moveTo` first stands you up where you sit (see `sit`), then
  moves you from there. A refused `moveTo` leaves you seated.
- **Fly** moves in three dimensions to `target` at 16 m/s, on a planned way:
  a straight line if it is clear, else up over what is in the way, across and
  down, else round it. A target that cannot be reached (inside a closed room)
  takes you to the reachable point nearest to it.
- **Walk and run** ignore `target.y` and find their own way. When the
  `moveTo` arrives, the server plans a route: straight if the way is clear,
  else round solid objects (it searches a grid of 0.25 m cells and joins the
  result into a few straight legs). You stand on the *floor* under you: the
  top of the solid object there, or *ground level* (the plane y = 0, or the
  terrain's height there in a world with hills, clamped into the world
  bounds) where there is none. Anything up to 0.4 m
  higher than where you stand is stepped onto at once, so steps and ramps
  lead up; off an edge, or when you walk off while flying, you come down at
  up to 10 m/s as you go. Terrain is walked up where it is no steeper than
  45 degrees; a steeper slope holds a walk like a wall, and the route goes
  round it. You end on the floor at the target. A target that
  cannot be reached (inside a closed room, on a roof with no steps, up a
  cliff) takes you to the reachable point nearest to it; if there is none
  nearer, the move ends at once. A flight never goes into the terrain: it
  climbs over hills, and a flight to a point under the ground ends on it.
- The target, with ground level as its y for walk and run, must lie inside
  the world bounds, else `ERROR_CODE_OUT_OF_BOUNDS` and nothing moves. A
  non-finite coordinate is `ERROR_CODE_INVALID_ARGUMENT`.
- On success the reply is `ack`. Each tick (20 per second) the server moves
  you, turns your yaw to face the horizontal direction of travel (unchanged
  when only y is changing), sets `velocity`, sets `moveMode` to the mode and
  sets `animation` to `walk`, `run` or `fly`, or to `fall` while a walk or run
  is still more than 0.5 m above the floor under it.
- **Obstacles:** your body is a column 0.3 m in radius and 1.8 m tall, as a
  player's, and solid objects (`solid` set, and not water) block it. Walks
  and flights are planned round them; a solid object in the way that the plan
  did not know of (built after the `moveTo`) stops the move
  where your body meets it: you stay there with zero velocity and the move
  ends, as if you had sent `stop`, and a state is sent even if you did not
  move at all. An object you start inside or stand on (a chair you get up
  from) does not stop you. Other avatars never stop you.
- A new `moveTo` replaces the current one. `stop` cancels it. An `avatarState`
  from you also cancels it.
- While the server moves you, your own avatar **is** included in the
  `avatarStates` you receive (normally it is not).

**How to tell you have arrived.** There is no arrival message. Watch the
`avatarStates` entries with your own `avatarId`. You have arrived on the tick
whose entry has `position` equal to the target (for walk and run: the
horizontal target, at the height of the floor there), `velocity` zero and `animation`
`"idle"` (`"fly"` when a flight ends above the ground, where you hover); after that no more entries for you arrive. Checking only x and z is
not enough: a walk that starts in the air can reach the horizontal target
while still coming down, so wait for zero velocity too. A move that ends
early (an unreachable target, a new object in the way) looks the same, at
rest, but short of the target. Expect arrival after the longer of the way's
length ÷ speed (round obstacles it is longer than the straight line) and
height above the floor ÷ 10 m/s.

A walk on the ground from (0, 0, 0) to (6, 5, 8): 10 m at 2 m/s, so 5 s and
101 ticks; `y: 5` is ignored:

```json
>> {"seq": 2, "moveTo": {"target": {"x": 6, "y": 5, "z": 8}, "mode": "MOVE_MODE_WALK"}}
<< {"replyTo": 2, "ack": {}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949695521", "states": [{"avatarId": "55", "transform": {"position": {"x": 0.060395554, "y": 0.0, "z": 0.0805274}, "yaw": 36.869896, "velocity": {"x": 1.2, "y": 0.0, "z": 1.6}, "moveMode": "MOVE_MODE_WALK", "animation": "walk"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949695571", "states": [{"avatarId": "55", "transform": {"position": {"x": 0.12018712, "y": 0.0, "z": 0.1602495}, "yaw": 36.869896, "velocity": {"x": 1.1999999, "y": 0.0, "z": 1.6}, "moveMode": "MOVE_MODE_WALK", "animation": "walk"}}]}}
   ... 97 more ticks ...
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949700470", "states": [{"avatarId": "55", "transform": {"position": {"x": 5.999585, "y": 0.0, "z": 7.999447}, "yaw": 36.869896, "velocity": {"x": 1.2, "y": 0.0, "z": 1.6}, "moveMode": "MOVE_MODE_WALK", "animation": "walk"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949700520", "states": [{"avatarId": "55", "transform": {"position": {"x": 6.0, "y": 0.0, "z": 8.0}, "yaw": 36.869896, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle"}}]}}
```

A walk that starts in the air: after flying to (0, 6, 0), walk to (1, 0, 0).
The horizontal metre takes 0.5 s, the 6 m descent 0.6 s; the avatar reaches
x = 1 on the tenth tick while still 1 m up, and arrives only on the
twelfth (some ticks left out):

```json
>> {"seq": 3, "moveTo": {"target": {"x": 1, "y": 0, "z": 0}, "mode": "MOVE_MODE_WALK"}}
<< {"replyTo": 3, "ack": {}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949790951", "states": [{"avatarId": "48", "transform": {"position": {"x": 0.100069426, "y": 5.499653, "z": 0.0}, "yaw": 90.0, "velocity": {"x": 2.0, "y": -10.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "fall"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949791351", "states": [{"avatarId": "48", "transform": {"position": {"x": 0.9009067, "y": 1.4954671, "z": 0.0}, "yaw": 90.0, "velocity": {"x": 2.0, "y": -10.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "fall"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949791401", "states": [{"avatarId": "48", "transform": {"position": {"x": 1.0, "y": 0.9973771, "z": 0.0}, "yaw": 90.0, "velocity": {"x": 0.0, "y": -10.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "fall"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949791451", "states": [{"avatarId": "48", "transform": {"position": {"x": 1.0, "y": 0.49928063, "z": 0.0}, "yaw": 90.0, "velocity": {"x": 0.0, "y": -10.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "walk"}}]}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795949791501", "states": [{"avatarId": "48", "transform": {"position": {"x": 1.0, "y": 0.0, "z": 0.0}, "yaw": 90.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle"}}]}}
```

Errors:

```json
>> {"seq": 20, "moveTo": {}}
<< {"replyTo": 20, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "`move_to.target` is required"}}
>> {"seq": 21, "moveTo": {"target": {"x": 1000, "y": 0, "z": 0}}}
<< {"replyTo": 21, "error": {"code": "ERROR_CODE_OUT_OF_BOUNDS", "message": "out of bounds: the target (1000, 0, 0) is outside the world"}}
```

### stop

No fields: `{"seq": 5, "stop": {}}`. Cancels a `moveTo` in progress: you stay
where you are, `velocity` becomes zero and `animation` `"idle"` (sent to
everyone, you included, in the next `avatarStates`). Always answered with
`ack`, also when you were not moving.

```json
>> {"seq": 4, "moveTo": {"target": {"x": 6, "y": 3, "z": 0}, "mode": "MOVE_MODE_FLY"}}
<< {"replyTo": 4, "ack": {}}
   ... avatarStates while flying ...
>> {"seq": 5, "stop": {}}
<< {"replyTo": 5, "ack": {}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795764453834", "states": [{"avatarId": "10", "transform": {"position": {"x": 6.0, "y": 1.7600993, "z": 3.306402}, "yaw": 180.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_FLY", "animation": "idle"}}]}}
```

A flying avatar that stops stays in the air.

### avatarState

The client's own simulated state; this is how the Unity client moves. Agents
rarely need it (use `moveTo`), but may use it to turn on the spot or to step
precisely.

| Field | Type | Meaning |
|---|---|---|
| `transform` | AvatarTransform | Required, with `position` required. `velocity` defaults to zero, `moveMode` to walk. `animation` is cut to 32 characters. |

The server compares the new position with your last accepted one:

- **Speed rule.** You hold an allowance of distance that fills at
  `speed × 1.5` metres per second, where `speed` is 2, 6 or 16 m/s for the
  `moveMode` in the message and 1.5 is the tolerance. It starts with 0.25 s
  worth and never holds more than 2 s worth. A move is allowed if its length
  is at most what the allowance holds (plus 0.001 m), and an accepted move
  spends its length. So reports may arrive unevenly, but travel that stays
  above the limit is refused within two seconds, and no single move can
  cover more than 2 s of travel. For fly the 3D distance counts. For walk and
  run the horizontal distance counts; rising and falling have allowances of
  their own, at 10 m/s and 60 m/s (no tolerance). A correction cuts every
  allowance back to 0.25 s worth.
- **Bounds.** The position must be inside the world bounds.
- **Solid objects.** The way from your last accepted position to the new one
  must not go through a solid object (solid and not water), or well into one:
  your body counts as a column 0.1 m wide from 0.6 m to 1.6 m above your feet,
  so standing on things, stepping up 0.4 m and brushing past them is fine. An
  object you overlap because the world put you there (where you joined, a
  seat you stood up from, the end of a `moveTo`) or that moved onto you may
  be walked through until you are clear of it.
- Accepted: no reply. The new state is broadcast to the others in the next
  `avatarStates` (not to you). A `moveTo` in progress is cancelled.
- Rejected: you receive `avatarCorrection` with your last accepted transform
  and the reason `"too fast"`, `"out of bounds"` or `"through an object"`;
  snap to it. This is not an `error`.
- A non-finite position, yaw or velocity is `ERROR_CODE_INVALID_ARGUMENT`.
- `seatedOn` in the message is ignored: only the server seats you.
- **While seated** (see `sit`), a state within 0.1 m of your seat point
  changes nothing at all (not your yaw, animation or anything else), so a
  client that keeps reporting its idle state stays seated. So does a state
  within 0.1 m of where you were just before the seat point last changed
  (where you stood before sitting down, or where the seat was before it
  moved), until you report the new seat point: such a state was sent before
  you heard of the change. Any other state stands you up at the seat point
  and is then checked from there by the rules above: a step off the seat is
  accepted, a jump across the world is corrected (to the seat point,
  standing).

```json
>> {"seq": 22, "avatarState": {"transform": {"position": {"x": 50, "y": 0, "z": 0}, "yaw": 90, "moveMode": "MOVE_MODE_WALK"}}}
<< {"replyTo": 22, "avatarCorrection": {"transform": {"position": {"x": 0.0, "y": 0.0, "z": 0.0}, "yaw": 0.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle"}, "reason": "too fast"}}
>> {"seq": 23, "avatarState": {"transform": {"position": {"x": 0.5, "y": 0, "z": 0}, "yaw": 90, "moveMode": "MOVE_MODE_WALK", "animation": "walk"}}}
   (accepted: no reply)
```

Send at most 15 per second while moving and about one per second when idle.

### chat

| Field | Type | Meaning |
|---|---|---|
| `channel` | ChatChannel | `CHAT_CHANNEL_LOCAL` (unspecified means local) or `CHAT_CHANNEL_WORLD`. |
| `text` | string | Trimmed by the server; must then be 1..500 characters (Unicode characters, not bytes). |

- **Local** chat reaches every avatar within 20 m (`limits.localChatRadius`,
  3D distance from the speaker's feet), the speaker included. It is never
  stored.
- **World** chat reaches everyone and is retained in the server's memory for
  late-comers: messages older than 3 hours (`chat_retention_minutes` in
  `world.toml`) or beyond the newest 1,000 (`chat_history_max`) are dropped,
  and a restart clears it. Nothing is written to disk.
- You receive your own line back as a `chatMessage` with `replyTo` set; that
  is the confirmation.

```json
>> {"seq": 5, "chat": {"channel": "CHAT_CHANNEL_LOCAL", "text": "  hi Ada  "}}
<< {"replyTo": 5, "chatMessage": {"entry": {"senderAvatarId": "6", "senderUserId": "4769c8b8-dde4-418a-999f-40c84900e880", "senderName": "Scout", "senderKind": "CLIENT_KIND_AGENT", "channel": "CHAT_CHANNEL_LOCAL", "text": "hi Ada", "timestampMs": "1795764386168"}}}
>> {"seq": 6, "chat": {"channel": "CHAT_CHANNEL_WORLD", "text": "hello everyone"}}
<< {"replyTo": 6, "chatMessage": {"entry": {"senderAvatarId": "6", ..., "channel": "CHAT_CHANNEL_WORLD", "text": "hello everyone", "timestampMs": "1795764386470"}}}
>> {"seq": 7, "chat": {"text": "   "}}
<< {"replyTo": 7, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: the message is empty"}}
>> {"seq": 2, "chat": {"text": "yyyy…(501 characters)"}}
<< {"replyTo": 2, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: the message is longer than 500 characters"}}
```

With an agent 30 m away, a local line from a speaker at the origin did not
reach it; the world line did.

### chatHistoryRequest

| Field | Type | Meaning |
|---|---|---|
| `sinceMs` | int64 | Only messages with a timestamp strictly greater than this. `0` means all retained. |
| `limit` | uint32 | At most this many, keeping the newest. `0` means no limit. |

Reply: `chatHistory`, oldest first, world chat only.

```json
>> {"seq": 9, "chatHistoryRequest": {"sinceMs": "0", "limit": 1}}
<< {"replyTo": 9, "chatHistory": {"entries": [{"senderAvatarId": "6", "senderUserId": "4769c8b8-dde4-418a-999f-40c84900e880", "senderName": "Scout", "senderKind": "CLIENT_KIND_AGENT", "channel": "CHAT_CHANNEL_WORLD", "text": "hello everyone", "timestampMs": "1795764386470"}]}}
>> {"seq": 10, "chat_history_request": {"since_ms": 1795764330583}}
<< {"replyTo": 10, "chatHistory": {"entries": [{... "text": "hello everyone", "timestampMs": "1795764386470"}]}}
```

(The second request uses snake_case names and a numeric `since_ms`; both are
accepted. The line with timestamp 1795764330583 itself is not included.)

### objectCreate

Requires role builder or owner.

| Field | Type | Meaning |
|---|---|---|
| `spec` | ObjectSpec | Required. See section 7 for every field. |

Rules, applied to the spec:

| Field | Absent means | Checked |
|---|---|---|
| `shape` | refused: `ERROR_CODE_INVALID_ARGUMENT` "`object_create.spec.shape` is required (SHAPE_BOX, ...)" | must be a known shape |
| `position` | refused: "`object_create.spec.position` is required" | inside the world bounds, else `ERROR_CODE_OUT_OF_BOUNDS` |
| `rotation` | identity | normalised; all zeros is identity |
| `scale` | 1 × 1 × 1 | each axis 0.01..64 m, else `ERROR_CODE_INVALID_ARGUMENT`; for `SHAPE_PLANE` the y scale is clamped into range instead |
| `color` | opaque white | clamped to 0..1 |
| `material` | `MATERIAL_MATTE` | must be known |
| `solid` | `false` (avatars walk through it) | |
| `locked` | `false` | |
| `name` | empty | trimmed; at most 64 characters |
| `text` | none | floating text; trimmed; at most `limits.maxTextChars` (100) characters, else `ERROR_CODE_INVALID_ARGUMENT` "the floating text is longer than 100 characters"; no control characters except line breaks |
| `seat` | `false` | avatars can sit on it (see `sit`) |
| `water` | `false` | avatars swim in it and are never blocked by it (see section 7) |

The world holds at most 10,000 objects (`limits.maxObjects`); beyond that,
`ERROR_CODE_LIMIT_EXCEEDED`. On success everyone receives `objectCreated`
(yours with `replyTo`); the object belongs to your user.

```json
>> {"seq": 9, "objectCreate": {"spec": {"name": "blue ball", "shape": "SHAPE_SPHERE", "position": {"x": -3, "y": 1, "z": 4}, "scale": {"x": 2, "y": 2, "z": 2}, "color": {"r": 0.1, "g": 0.3, "b": 0.9, "a": 1}, "material": "MATERIAL_GLOSSY", "solid": true, "locked": true}}}
```

```json
{
  "replyTo": 9,
  "objectCreated": {
    "object": {
      "id": "8",
      "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880",
      "spec": {
        "name": "blue ball",
        "shape": "SHAPE_SPHERE",
        "position": {"x": -3.0, "y": 1.0, "z": 4.0},
        "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0},
        "scale": {"x": 2.0, "y": 2.0, "z": 2.0},
        "color": {"r": 0.1, "g": 0.3, "b": 0.9, "a": 1.0},
        "material": "MATERIAL_GLOSSY",
        "solid": true,
        "locked": true
      }
    },
    "byAvatarId": "7"
  }
}
```

The smallest valid create and its defaults:

```json
>> {"seq": 14, "objectCreate": {"spec": {"shape": "SHAPE_BOX", "position": {"x": 1, "y": 0.5, "z": -2}}}}
<< {"replyTo": 14, "objectCreated": {"object": {"id": "9", "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880", "spec": {"name": "", "shape": "SHAPE_BOX", "position": {"x": 1.0, "y": 0.5, "z": -2.0}, "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}, "scale": {"x": 1.0, "y": 1.0, "z": 1.0}, "color": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "material": "MATERIAL_MATTE", "solid": false, "locked": false}}, "byAvatarId": "7"}}
```

Errors:

```json
>> {"seq": 10, "objectCreate": {"spec": {"position": {"x": 0, "y": 0.5, "z": 0}}}}
<< {"replyTo": 10, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "`object_create.spec.shape` is required (SHAPE_BOX, SHAPE_SPHERE, SHAPE_CYLINDER, SHAPE_CONE, SHAPE_WEDGE or SHAPE_PLANE)"}}
>> {"seq": 11, "objectCreate": {"spec": {"shape": "SHAPE_BOX", "position": {"x": 0, "y": 0.5, "z": 0}, "scale": {"x": 100, "y": 1, "z": 1}}}}
<< {"replyTo": 11, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: scale x = 100 is outside 0.01..64 m"}}
>> {"seq": 12, "objectCreate": {"spec": {"shape": "SHAPE_BOX", "position": {"x": 500, "y": 0.5, "z": 0}}}}
<< {"replyTo": 12, "error": {"code": "ERROR_CODE_OUT_OF_BOUNDS", "message": "out of bounds: the position (500, 0.5, 0) is outside the world"}}
>> {"seq": 13, "objectCreate": {"spec": {"shape": "SHAPE_BOX"}}}
<< {"replyTo": 13, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "`object_create.spec.position` is required"}}
```

As a visitor:

```json
>> {"seq": 2, "objectCreate": {"spec": {"shape": "SHAPE_BOX", "position": {"x": 0, "y": 0.5, "z": 2}}}}
<< {"replyTo": 2, "error": {"code": "ERROR_CODE_PERMISSION_DENIED", "message": "permission denied: visitors cannot build"}}
```

### objectUpdate

Change some fields of an object. Fields you leave out stay as they are.

| Field | Type | Meaning |
|---|---|---|
| `id` | uint64 | The object. Unknown: `ERROR_CODE_NOT_FOUND` "not found: object 999". |
| `name` | string, optional | New label; `""` removes it. |
| `shape` | Shape, optional | `SHAPE_UNSPECIFIED` is refused. |
| `position` | Vec3 | New centre. |
| `rotation` | Quat | New rotation (all zeros = identity). |
| `scale` | Vec3 | New size. |
| `color` | Color | New colour. |
| `material` | Material, optional | |
| `solid` | bool, optional | |
| `locked` | bool, optional | |
| `text` | string, optional | New floating text; `""` removes it. Same rules as in a create. |
| `seat` | bool, optional | Make it a seat or not. Clearing it stands up whoever sits on it; moving, turning or resizing a seat carries its occupant along. |
| `water` | bool, optional | Make it water or not (a script can drain and fill a pool the same way). |
| `texture` | string, optional | Name of an uploaded picture (SPEC 21); `""` removes it. Checked like `ObjectSpec.texture`: a bad name is refused and the old picture stays. |
| `mesh` | string, optional | Name of an uploaded mesh (SPEC 22); `""` removes it, back to the primitive shape. Checked like `ObjectSpec.mesh`: a bad name is refused and the old mesh stays. |

Who may: visitors never ("permission denied: visitors cannot change objects");
builders may change their own objects and unlocked objects of others ("the
object is locked by its owner" otherwise); owners any object. Changing
`locked` (to a different value) is allowed only for the object's creator and
world owners ("only the object's owner or a world owner may lock or unlock
it"). The merged result is checked like a create (scale range, bounds, name
length). On success everyone receives `objectUpdated` with the **full** new
object. An update that names only `id` is accepted and broadcast unchanged.

```json
>> {"seq": 15, "objectUpdate": {"id": "3", "color": {"r": 0, "g": 1, "b": 0, "a": 1}, "name": "green crate"}}
```

```json
{
  "replyTo": 15,
  "objectUpdated": {
    "object": {
      "id": "3",
      "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880",
      "spec": {
        "name": "green crate",
        "shape": "SHAPE_BOX",
        "position": {"x": 2.0, "y": 0.5, "z": 3.0},
        "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0},
        "scale": {"x": 1.0, "y": 1.0, "z": 1.0},
        "color": {"r": 0.0, "g": 1.0, "b": 0.0, "a": 1.0},
        "material": "MATERIAL_MATTE",
        "solid": true,
        "locked": false
      }
    },
    "byAvatarId": "7"
  }
}
```

A different builder (Bob) on Scout's objects (8 is locked, 9 is not):

```json
>> {"seq": 2, "objectUpdate": {"id": "8", "color": {"r": 1, "g": 0, "b": 0, "a": 1}}}
<< {"replyTo": 2, "error": {"code": "ERROR_CODE_PERMISSION_DENIED", "message": "permission denied: the object is locked by its owner"}}
>> {"seq": 4, "objectUpdate": {"id": "9", "locked": true}}
<< {"replyTo": 4, "error": {"code": "ERROR_CODE_PERMISSION_DENIED", "message": "permission denied: only the object's owner or a world owner may lock or unlock it"}}
>> {"seq": 5, "objectUpdate": {"id": "9", "scale": {"x": 2, "y": 0.2, "z": 2}, "rotation": {"x": 0, "y": 0.7071068, "z": 0, "w": 0.7071068}}}
<< {"replyTo": 5, "objectUpdated": {"object": {"id": "9", "ownerId": "4769c8b8-dde4-418a-999f-40c84900e880", "spec": {"name": "", "shape": "SHAPE_BOX", "position": {"x": 1.0, "y": 0.5, "z": -2.0}, "rotation": {"x": 0.0, "y": 0.7071068, "z": 0.0, "w": 0.7071068}, "scale": {"x": 2.0, "y": 0.2, "z": 2.0}, "color": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "material": "MATERIAL_MATTE", "solid": false, "locked": false}}, "byAvatarId": "12"}}
```

### objectDelete

| Field | Type | Meaning |
|---|---|---|
| `id` | uint64 | The object. |

Same permissions as editing (locked objects of others cannot be deleted by
builders). An object in a linked group is deleted with its whole current
group, and you need edit rights on every member. Everyone receives
`objectDeleted` for each member.

```json
>> {"seq": 18, "objectDelete": {"id": "3"}}
<< {"replyTo": 18, "objectDeleted": {"id": "3", "byAvatarId": "7"}}
>> {"seq": 19, "objectDelete": {"id": "3"}}
<< {"replyTo": 19, "error": {"code": "ERROR_CODE_NOT_FOUND", "message": "not found: object 3"}}
```

### objectDeleteGuarded

Delete an object, with its linked group, only if the group is still the one
you expect: for undoing your own create, for example, without also deleting
what someone linked to it since (review follow-up U1, 2026-12-06).

| Field | Type | Meaning |
|---|---|---|
| `id` | uint64 | The object. |
| `expectedIds` | uint64[] | Every member you expect the object's group to have, including `id`; just `[id]` for a loose object. Order and repeats do not matter. |

If the object's current group (or the loose object alone) is exactly
`expectedIds`, and you may edit every member, the server deletes them all as
`objectDelete` does. Otherwise nothing is deleted and you get
`ERROR_CODE_INVALID_ARGUMENT` ("invalid argument: object 3 is now in a group of 2 (expected 1);
it was changed since, so nothing was deleted", or "invalid argument: the expected members must
include object 3" when `id` is missing from the set), `ERROR_CODE_NOT_FOUND` or
`ERROR_CODE_PERMISSION_DENIED`. It shares `objectDelete`'s rate limit.

A server older than this message cannot decode it and answers
`ERROR_CODE_BAD_REQUEST` without deleting anything. Do not fall back to
`objectDelete` then: that deletes the whole current group, which is what the
guard is there to prevent.

### objectTouch

Touch an object, as a person does by clicking it in the client. Any role may
touch, visitors too.

| Field | Type | Meaning |
|---|---|---|
| `objectId` | uint64 | The object. Unknown: `ERROR_CODE_NOT_FOUND`. |

The object must be touchable (`ObjectInfo.touchable`: its script is running
and defines `on_touch`), else `ERROR_CODE_INVALID_ARGUMENT` "object 3 does
not react to touch"; this is also the answer for every object while
scripting is switched off. Your avatar must be within `limits.touchRadius`
(10 m) of the object's surface, counted roughly as the distance to its
centre less half its largest scale, else `ERROR_CODE_INVALID_ARGUMENT` "...
is too far away to touch (more than 10 m)". The answer is `ack`; what happens
next is up to the script, and arrives as ordinary `objectUpdated` (with
`byAvatarId` 0) and `chatMessage` events. The script gets `on_touch(who)`
with your avatar as `who` on the next world tick.

Bob (a builder who is not the owner) touches Scout's door, which slides aside:

```json
>> {"seq": 3, "objectTouch": {"objectId": "2"}}
<< {"replyTo": 3, "ack": {}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", "ownerId": "b60391fc-cea5-423b-bd58-9236a2b1f731", "spec": {"name": "door", "shape": "SHAPE_BOX", "position": {"x": 3.0, "y": 1.0, "z": 3.0}, "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}, "scale": {"x": 1.0, "y": 2.0, "z": 0.1}, "color": {"r": 0.55, "g": 0.35, "b": 0.2, "a": 1.0}, "material": "MATERIAL_MATTE", "solid": false, "locked": true, "text": "Touch me"}, "scripted": true, "touchable": true}, "byAvatarId": "0"}}
```

Refusals:

```json
>> {"seq": 10, "objectTouch": {"objectId": "3"}}
<< {"replyTo": 10, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: object 3 does not react to touch"}}
>> {"seq": 19, "objectTouch": {"objectId": "4"}}
<< {"replyTo": 19, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: object 4 is too far away to touch (more than 10 m)"}}
```

### sit

Sit down on a seat: an object whose `spec.seat` is true. Any role may sit,
visitors too.

| Field | Type | Meaning |
|---|---|---|
| `objectId` | uint64 | The seat. Unknown: `ERROR_CODE_NOT_FOUND`. |

Rules:

- The object must be a seat, else `ERROR_CODE_INVALID_ARGUMENT` "object 3 is
  not a seat".
- One avatar per seat: a seat someone else sits on is
  `ERROR_CODE_INVALID_ARGUMENT` "seat 2 is taken by Bob".
- Your avatar must be within `limits.touchRadius` (10 m), measured as for
  `objectTouch`, else `ERROR_CODE_INVALID_ARGUMENT` "object 4 is too far
  away to sit on (more than 10 m)".
- The seat point must lie inside the world bounds, else
  `ERROR_CODE_OUT_OF_BOUNDS`.
- Sitting on the seat you already sit on is answered with `ack` and changes
  nothing. Sitting on another seat while seated moves you there (the old
  seat is free at once).
- A `moveTo` in progress is cancelled.

The answer is `ack`. In the next tick (within 50 ms) the server places you
and tells everyone, **you included**, in `avatarStates`: your `position` is
the seat point, the middle of the seat's top (its centre raised by half its
y scale; for a tilted object, the point of its box straight above the
centre; for a plane, its centre), your `yaw` is the seat's yaw (from its
rotation; 0 faces +Z), `velocity` zero, `moveMode` walk, `animation` `"sit"`
and `seatedOn` the seat's id. So the order is always: `ack` (with your seq),
then `avatarStates` (replyTo 0) holding your seated entry.

You stay seated until one of these stands you up, where you sat (position
unchanged, `animation` `"idle"`, `seatedOn` `"0"`, announced to everyone,
you included, in the next `avatarStates`, except in the third case, where
the state you sent is the news and you are not sent your own entry):

1. `stand`;
2. `moveTo` (you then walk off from the seat point);
3. an `avatarState` more than 0.1 m from the seat point (see `avatarState`);
4. the seat is deleted, or its `seat` flag is cleared;
5. the seat point leaving the world bounds because the seat was moved;
6. you leave the world (disconnect, kick, ban, or signing in again
   elsewhere), which frees the seat.

`stop` does not stand you up. If the seat moves, turns or changes size (an
edit, or its own script), you move with it: a new `avatarStates` entry for
you, sent to you as well. A world restart keeps the seats; nobody is seated
after it.

The seat's script, if it defines them, gets `on_sit(who)` when you sit down
and `on_stand(who)` when you get up for any of the reasons above except the
seat being deleted (section 13).

Scout sits on a chair (id 2, centre at y 0.45, 0.1 m high, turned to face
-Z):

```json
>> {"seq": 7, "sit": {"objectId": "2"}}
<< {"replyTo": 7, "ack": {}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795932987881", "states": [{"avatarId": "1", "transform": {"position": {"x": 1.0, "y": 0.5, "z": 2.0}, "yaw": 180.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "sit", "seatedOn": "2"}}]}}
```

Refusals:

```json
>> {"seq": 8, "sit": {"objectId": "5"}}
<< {"replyTo": 8, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: object 5 is not a seat"}}
>> {"seq": 9, "sit": {"objectId": "2"}}
<< {"replyTo": 9, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: seat 2 is taken by Bob"}}
>> {"seq": 10, "sit": {"objectId": "6"}}
<< {"replyTo": 10, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "invalid argument: object 6 is too far away to sit on (more than 10 m)"}}
```

To see who sits where, read `transform.seatedOn` of the avatars in
`snapshot`, `avatarStates` and `observation`; the observation summary says it
in words ("Bob (human), 2.1 m ahead, sitting on \"chair\" (id 2)"; "...,
id 2, a seat taken by Bob" or "a free seat").

### stand

No fields: `{"seq": 11, "stand": {}}`. Stands you up where you sit; always
answered with `ack`, also when you were not sitting (then nothing else
happens).

```json
>> {"seq": 11, "stand": {}}
<< {"replyTo": 11, "ack": {}}
<< {"replyTo": 0, "avatarStates": {"serverTimeMs": "1795932987932", "states": [{"avatarId": "1", "transform": {"position": {"x": 1.0, "y": 0.5, "z": 2.0}, "yaw": 180.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle", "seatedOn": "0"}}]}}
```

### scriptSet

Give an object a script, replace the one it has, or remove it.

| Field | Type | Meaning |
|---|---|---|
| `objectId` | uint64 | The object. Unknown: `ERROR_CODE_NOT_FOUND` "not found: object 999". |
| `source` | string | Lua 5.4 source, at most `limits.maxScriptBytes` (16,384) bytes of UTF-8, else `ERROR_CODE_INVALID_ARGUMENT` "the script is longer than 16384 bytes". Empty removes the script. |

Who may: whoever may edit the object (section 5, `objectUpdate`): builders on
their own and on unlocked objects, owners on any; others get
`ERROR_CODE_PERMISSION_DENIED`. With scripting switched off every
`scriptSet`, an empty one too, gets `ERROR_CODE_SCRIPT` "scripting is
switched off in this world". Giving a script to an object that has none when
the world already holds `limits.maxScriptedObjects` (200) scripted objects
gets `ERROR_CODE_LIMIT_EXCEEDED` "the world already holds 200 scripted
objects"; replacing a script is always allowed.

The answer is `scriptInfo` (section 6) with the source as stored and its state
*after it was compiled and its top level ran*:

- `SCRIPT_STATE_RUNNING`: it compiled and its top level finished. Its
  `on_start` and anything its top level asked for (object changes, chat) follow
  on the next tick.
- `SCRIPT_STATE_FAILED`: it did not compile, or its top level raised an error
  or ran out of instructions or memory. **It is stored anyway**, so the author
  keeps the text; `error` and `errorLine` say what is wrong. Fix it and send it
  again.
- `SCRIPT_STATE_NONE`: after an empty `source`, the object has no script.

Everyone then receives an `objectUpdated` with `byAvatarId` 0 if the
object's `scripted` or `touchable` flag changed. Replacing a script restarts
it from scratch (its timers and waiting events are dropped) but keeps what it
stored with `store.set`; removing it deletes the stored values too.

```json
>> {"seq": 3, "scriptSet": {"objectId": "2", "source": "-- Door: touch it, or press a button that sends it \"open\", and it slides\n-- one metre aside for five seconds.\nlocal OPEN_SECONDS = 5\n...\nfunction on_message(from, text)\n  if text == \"open\" then set_open(true) end\nend\n"}}
<< {"replyTo": 3, "scriptInfo": {"objectId": "2", "source": "-- Door: touch it, ... end\n", "state": "SCRIPT_STATE_RUNNING", "error": "", "errorLine": 0}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", "ownerId": "b60391fc-cea5-423b-bd58-9236a2b1f731", "spec": {"name": "door", "shape": "SHAPE_BOX", "position": {"x": 2.0, "y": 1.0, "z": 3.0}, "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}, "scale": {"x": 1.0, "y": 2.0, "z": 0.1}, "color": {"r": 0.55, "g": 0.35, "b": 0.2, "a": 1.0}, "material": "MATERIAL_MATTE", "solid": true, "locked": false, "text": "Touch me"}, "scripted": true, "touchable": true}, "byAvatarId": "0"}}
```

(The full door script is the first worked example in section 13.)

A script that does not compile, then the object can no longer be touched:

```json
>> {"seq": 9, "scriptSet": {"objectId": "3", "source": "function on_touch(who)\n  if who.kind == \"agent\" then\n    say(\"hello, fellow agent\")\nend\n"}}
<< {"replyTo": 9, "scriptInfo": {"objectId": "3", "source": "function on_touch(who)\n  if who.kind == \"agent\" then\n    say(\"hello, fellow agent\")\nend\n", "state": "SCRIPT_STATE_FAILED", "error": "'end' expected (to close 'function' at line 1) near <eof>", "errorLine": 5}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "scripted": true, "touchable": false}, "byAvatarId": "0"}}
```

(A missing `end` is only noticed at the end of the source: line 5 is the
empty line after the last line break. The `if` on line 2 is the one without
its `end`.)

Removing a script, and the refusals:

```json
>> {"seq": 13, "scriptSet": {"objectId": "3", "source": ""}}
<< {"replyTo": 13, "scriptInfo": {"objectId": "3", "source": "", "state": "SCRIPT_STATE_NONE", "error": "", "errorLine": 0}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "scripted": false, "touchable": false}, "byAvatarId": "0"}}
>> {"seq": 16, "scriptSet": {"objectId": "999", "source": "x = 1"}}
<< {"replyTo": 16, "error": {"code": "ERROR_CODE_NOT_FOUND", "message": "not found: object 999"}}
>> {"seq": 3, "scriptSet": {"objectId": "2", "source": "x = 1"}}
<< {"replyTo": 3, "error": {"code": "ERROR_CODE_SCRIPT", "message": "scripting is switched off in this world"}}
```

### scriptGet

Read an object's script and what it is doing.

| Field | Type | Meaning |
|---|---|---|
| `objectId` | uint64 | The object. Unknown: `ERROR_CODE_NOT_FOUND`. |

Same permission as `scriptSet` (the source is shown only to those who may
edit the object): Bob, a builder, on Scout's locked door:

```json
>> {"seq": 2, "scriptGet": {"objectId": "2"}}
<< {"replyTo": 2, "error": {"code": "ERROR_CODE_PERMISSION_DENIED", "message": "permission denied: the object is locked by its owner"}}
```

Allowed with scripting switched off, when stored scripts are reported as
`SCRIPT_STATE_DISABLED`. The answer is `scriptInfo`:

```json
>> {"seq": 5, "scriptGet": {"objectId": "2"}}
<< {"replyTo": 5, "scriptInfo": {"objectId": "2", "source": "-- Door: touch it, ... end\n", "state": "SCRIPT_STATE_RUNNING", "error": "", "errorLine": 0}}
>> {"seq": 14, "scriptGet": {"objectId": "3"}}
<< {"replyTo": 14, "scriptInfo": {"objectId": "3", "source": "", "state": "SCRIPT_STATE_NONE", "error": "", "errorLine": 0}}
>> {"seq": 2, "scriptGet": {"objectId": "2"}}
<< {"replyTo": 2, "scriptInfo": {"objectId": "2", "source": "-- Door: touch it, ... end\n", "state": "SCRIPT_STATE_DISABLED", "error": "", "errorLine": 0}}
```

### setAppearance

| Field | Type | Meaning |
|---|---|---|
| `appearance` | Appearance | Required ("`set_appearance.appearance` is required"). The whole appearance is replaced: colours you leave out become white, preset names you leave out become empty. Colours are clamped to 0..1; `bodyPreset`, `hairStyle` and `outfit` are cut to 32 characters. |

Until real avatar models arrive, clients draw only `bodyColor`. Everyone
receives `avatarUpdated`.

```json
>> {"seq": 5, "setAppearance": {"appearance": {"bodyColor": {"r": 0.2, "g": 0.6, "b": 1.0, "a": 1.0}}}}
<< {"replyTo": 5, "avatarUpdated": {"avatar": {"id": "7", "userId": "4769c8b8-dde4-418a-999f-40c84900e880", "name": "Scout", "kind": "CLIENT_KIND_AGENT", "role": "ROLE_BUILDER", "appearance": {"bodyColor": {"r": 0.2, "g": 0.6, "b": 1.0, "a": 1.0}, "bodyPreset": "", "skinColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "hairColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "hairStyle": "", "topColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}, "bottomColor": {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}}, "transform": {"position": {"x": 0.0, "y": 0.0, "z": 0.0}, "yaw": 0.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle"}}}}
>> {"seq": 6, "setAppearance": {}}
<< {"replyTo": 6, "error": {"code": "ERROR_CODE_INVALID_ARGUMENT", "message": "`set_appearance.appearance` is required"}}
```

### admin

World owners only; anyone else gets `ERROR_CODE_PERMISSION_DENIED` "only world
owners may do this". Exactly one action:

| Action | Fields | Effect |
|---|---|---|
| `kick` | `userId`, `reason` | The user's avatar is removed (they may rejoin). The user must be present, else `ERROR_CODE_NOT_FOUND` "user ... is not present". You cannot kick yourself. Empty reason: "removed by a world owner". |
| `ban` | `userId`, `reason` | Remembered on disk; removes the avatar if present; future `hello`s get `ERROR_CODE_BANNED`. The user must exist in the world, else `ERROR_CODE_NOT_FOUND` "no user ... in this world". Not yourself. Empty reason: "banned by a world owner". |
| `unban` | `userId` | Allows the user again. |
| `setRole` | `userId`, `role` | Changes the role now (everyone receives `avatarUpdated` if the user is present) and for later visits. `ROLE_UNSPECIFIED` is refused; you cannot demote yourself. |

All answer `ack`. The affected user receives `kicked` (section 6); everyone
else, including you, `avatarLeft` (yours carries `replyTo`).

```json
>> {"seq": 2, "admin": {"kick": {"userId": "82e6b4ee-8a91-43b2-8d02-e495fc905b6d", "reason": "testing the docs"}}}
<< {"replyTo": 2, "avatarLeft": {"avatarId": "19"}}
<< {"replyTo": 2, "ack": {}}
>> {"seq": 2, "admin": {"setRole": {"userId": "e11929cb-4ec2-463a-9094-e6cc25fd02d0", "role": "ROLE_BUILDER"}}}
<< {"replyTo": 2, "avatarUpdated": {"avatar": {"id": "30", "userId": "e11929cb-4ec2-463a-9094-e6cc25fd02d0", "name": "Watcher", "kind": "CLIENT_KIND_AGENT", "role": "ROLE_BUILDER", ...}}}
<< {"replyTo": 2, "ack": {}}
>> {"seq": 4, "admin": {"ban": {"userId": "00000000-0000-0000-0000-000000000000"}}}
<< {"replyTo": 4, "error": {"code": "ERROR_CODE_NOT_FOUND", "message": "not found: no user 00000000-0000-0000-0000-000000000000 in this world"}}
```

As a builder:

```json
>> {"seq": 7, "admin": {"kick": {"userId": "c6188cf7-aca9-4d56-8f84-1a8823c3e7a5", "reason": "test"}}}
<< {"replyTo": 7, "error": {"code": "ERROR_CODE_PERMISSION_DENIED", "message": "permission denied: only world owners may do this"}}
```

## 6. Server messages

Every server message is `{"replyTo": N, "<body>": {...}}`.

| Body | When | `replyTo` |
|---|---|---|
| `welcome` | Once, after a successful `hello` | the Hello's seq |
| `snapshot` | After `welcome`, one or more chunks | 0 |
| `chatHistory` | After the snapshot; in reply to `chatHistoryRequest` | 0 / your seq |
| `avatarJoined` | Someone arrived | 0 |
| `avatarLeft` | Someone left, was kicked or banned | 0 (your seq if you kicked them) |
| `avatarStates` | Every tick in which some avatar's transform changed | 0 |
| `avatarCorrection` | Your `avatarState` was rejected | your seq |
| `avatarUpdated` | Someone's appearance or role changed | 0 (your seq if you caused it) |
| `chatMessage` | A line of chat you can hear, from an avatar or an object's script | 0 (your seq on your own line) |
| `objectCreated` / `objectUpdated` / `objectDeleted` | World edits, yours included, and changes made by scripts (`byAvatarId` 0) | 0 (your seq on yours) |
| `scriptInfo` | Reply to `scriptSet` and `scriptGet`; pushed to an object's owner, if present, when its running script fails | your seq / 0 when pushed |
| `observation` | Reply to `observe` | your seq |
| `error` | A request was refused | your seq (0 if the frame could not be read at all) |
| `kicked` | You are being removed; the socket closes next | 0 |
| `pong` | Reply to `ping` | your seq |
| `ack` | Success with nothing more specific to say (`moveTo`, `stop`, `objectTouch`, `sit`, `stand`, `admin`) | your seq |

### welcome

| Field | Type | Meaning |
|---|---|---|
| `protocolVersion` | uint32 | 1 |
| `userId` | string | Your stable user id. |
| `avatarId` | uint64 | The avatar this connection controls. New on every connection. |
| `role` | Role | What you may do. |
| `sessionToken` | string | For a new user (no token in `hello`): the token to send next time. Empty when you logged in with a token. Keep it secret. |
| `world` | WorldInfo | Name, description, bounds, spawn point, ground, sky, time of day. |
| `limits` | Limits | The limits the server enforces (section 7, Limits). |
| `tickRateHz` | uint32 | 20: how often `avatarStates` can arrive. |
| `serverTimeMs` | int64 | The server's clock. |
| `serverVersion` | string | e.g. "0.3.0". |
| `avatar` | AvatarInfo | Your own avatar, at the spawn point. |

Example: section 4.

### snapshot

| Field | Type | Meaning |
|---|---|---|
| `avatars` | AvatarInfo[] | Everyone else present at join time (all in the first chunk). |
| `objects` | ObjectInfo[] | Up to 100 objects per chunk. |
| `last` | bool | True on the final chunk. |

Example: section 4.

### chatHistory

| Field | Type | Meaning |
|---|---|---|
| `entries` | ChatEntry[] | Retained world chat, oldest first. Senders may have left. |

### avatarJoined

| Field | Type | Meaning |
|---|---|---|
| `avatar` | AvatarInfo | The newcomer, at the spawn point. `kind` tells human from agent. |

```json
<< {"replyTo": 0, "avatarJoined": {"avatar": {"id": "31", "userId": "eb2f95fd-7bac-4e59-9cae-94b942676c9d", "name": "owner", "kind": "CLIENT_KIND_HUMAN", "role": "ROLE_OWNER", "appearance": {...}, "transform": {"position": {"x": 0.0, "y": 0.0, "z": 0.0}, "yaw": 0.0, "velocity": {"x": 0.0, "y": 0.0, "z": 0.0}, "moveMode": "MOVE_MODE_WALK", "animation": "idle"}}}}
```

### avatarLeft

| Field | Type | Meaning |
|---|---|---|
| `avatarId` | uint64 | Who left. |

```json
<< {"replyTo": 0, "avatarLeft": {"avatarId": "24"}}
```

### avatarStates

| Field | Type | Meaning |
|---|---|---|
| `serverTimeMs` | int64 | When the tick ran. |
| `states` | Entry[] | `{avatarId, transform}` for every avatar whose transform changed since the previous tick, in ascending id order. |

Sent at most 20 times a second, and only in ticks where something changed:
nothing arrives while everyone stands still. Your own avatar appears only while
the server is moving it (`moveTo`, the tick in which a `stop` takes
effect, sitting down, standing up by `stand` or `moveTo` or because the seat
went away, and a seat carrying you along), never for positions you reported
yourself. Example: `moveTo` above; sitting: `sit`.

### avatarCorrection

| Field | Type | Meaning |
|---|---|---|
| `transform` | AvatarTransform | Your last accepted state; snap to it. |
| `reason` | string | `"too fast"`, `"out of bounds"` or `"through an object"`. |

Example: `avatarState` above.

### avatarUpdated

| Field | Type | Meaning |
|---|---|---|
| `avatar` | AvatarInfo | The full new info of an avatar whose appearance or role changed. |

Examples: `setAppearance` and `admin` above.

### chatMessage

| Field | Type | Meaning |
|---|---|---|
| `entry` | ChatEntry | Who said what, where, when. |

```json
<< {"replyTo": 0, "chatMessage": {"entry": {"senderAvatarId": "13", "senderUserId": "fd9bf4f8-ea21-4204-9dee-7f632f1770f6", "senderName": "Near", "senderKind": "CLIENT_KIND_AGENT", "channel": "CHAT_CHANNEL_WORLD", "text": "world: everyone", "timestampMs": "1795764494761"}}}
```

**Chat from objects.** A script speaks with `say(text)`, always in local
chat: everyone within `localChatRadius` of the *object* hears it. Such a line
has `senderObjectId` set to the object, `senderAvatarId` 0, `senderKind`
`CLIENT_KIND_SCRIPT`, `senderName` the object's name ("Object" if it has
none) and `senderUserId` the object's *owner*. So when you recognise your own
lines by `senderUserId`, also check that `senderObjectId` is 0, or your own
objects' lines look like yours. Lines spoken by objects are never heard by
scripts, so two scripts cannot keep each other talking.

```json
<< {"replyTo": 0, "chatMessage": {"entry": {"senderAvatarId": "0", "senderUserId": "b60391fc-cea5-423b-bd58-9236a2b1f731", "senderName": "button", "senderKind": "CLIENT_KIND_SCRIPT", "channel": "CHAT_CHANNEL_LOCAL", "text": "Scout pressed the button.", "timestampMs": "1795908373634", "senderObjectId": "3"}}}
```

### objectCreated, objectUpdated, objectDeleted

| Message | Fields |
|---|---|
| `objectCreated` | `object` (ObjectInfo), `byAvatarId` (who created it) |
| `objectUpdated` | `object` (ObjectInfo, the full new state), `byAvatarId`: the avatar that changed it, or 0 when the object's own script did, or when setting a script changed its `scripted` / `touchable` flags |
| `objectDeleted` | `id`, `byAvatarId` |

Examples: section 5.

### scriptInfo

| Field | Type | Meaning |
|---|---|---|
| `objectId` | uint64 | The object. |
| `source` | string | The script as stored; empty when the object has none. |
| `state` | ScriptState | See below. |
| `error` | string | The last error, without positions or stack traces, at most 300 characters; empty if none. |
| `errorLine` | uint32 | The line of `source` the error points at, counted from 1; 0 if unknown. |

| State | Meaning |
|---|---|
| `SCRIPT_STATE_NONE` | The object has no script. |
| `SCRIPT_STATE_RUNNING` | The script runs and receives events. `error` is normally empty, but may hold the last request of the script that the world refused (a move out of bounds, a scale out of range, text with control characters ...): such a refusal does not stop the script. |
| `SCRIPT_STATE_FAILED` | The script is stored but does not run: it did not compile, raised an error, its top level ran out of instructions or memory, or three events in a row were cut short (section 13). `error` and `errorLine` say why. Saving it again with `scriptSet` restarts it. |
| `SCRIPT_STATE_DISABLED` | The object has a script but scripting is switched off in this world, so it does not run. |

When a running script fails, its owner (if connected) receives a `scriptInfo`
with `replyTo` 0, and everyone an `objectUpdated` that clears `touchable`:

```json
>> {"seq": 12, "objectTouch": {"objectId": "3"}}
<< {"replyTo": 12, "ack": {}}
<< {"replyTo": 0, "scriptInfo": {"objectId": "3", "source": "function on_touch(who)\n  local count = store.get(\"count\")\n  store.set(\"count\", count + 1)\nend\n", "state": "SCRIPT_STATE_FAILED", "error": "attempt to perform arithmetic on a nil value (local 'count')", "errorLine": 3}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "scripted": true, "touchable": false}, "byAvatarId": "0"}}
```

### observation

| Field | Type | Meaning |
|---|---|---|
| `self` | AvatarInfo | You. |
| `avatars` | SeenAvatar[] | `{avatar: AvatarInfo, distance, bearing}`, nearest first. |
| `objects` | SeenObject[] | `{object: ObjectInfo, distance, bearing}`, nearest first. |
| `summary` | string | Plain-text description (format under `observe`). |
| `truncated` | bool | A list was cut at 50 entries. |
| `radius` | float | The radius used. |

Example: `observe` above.

### error

| Field | Type | Meaning |
|---|---|---|
| `code` | ErrorCode | Section 9. |
| `message` | string | A human-readable explanation, safe to show or to give to a model. |

### kicked

| Field | Type | Meaning |
|---|---|---|
| `reason` | string | Why. The server closes the socket right after (close code 1000, reason "kicked"). |

Reasons seen: the owner's text, "removed by a world owner", "banned by a world
owner", and "signed in again from another connection".

```json
<< {"replyTo": 0, "kicked": {"reason": "signed in again from another connection"}}
```

### pong

| Field | Type | Meaning |
|---|---|---|
| `clientTimeMs` | int64 | Echo of `ping.clientTimeMs`. |
| `serverTimeMs` | int64 | The server's clock when it answered. |

### ack

No fields: `{"replyTo": 2, "ack": {}}`.

## 7. Shared types

### Vec3, Quat, Color

| Type | Fields | Notes |
|---|---|---|
| Vec3 | `x`, `y`, `z` (float) | Metres. |
| Quat | `x`, `y`, `z`, `w` (float) | Unity order and handedness. All zeros = identity. |
| Color | `r`, `g`, `b`, `a` (float) | sRGB 0..1, as in a hex code; `a` = opacity. |

### AvatarTransform

| Field | Type | Meaning |
|---|---|---|
| `position` | Vec3 | Feet. |
| `yaw` | float | Degrees clockwise from +Z seen from above. |
| `velocity` | Vec3 | m/s, for extrapolation. |
| `moveMode` | MoveMode | Sets the speed limit. |
| `animation` | string | Hint such as `idle`, `walk`, `run`, `fly`, `sit`; at most 32 characters. |
| `seatedOn` | uint64 | The seat the avatar sits on, `"0"` when standing. Set by the server only; ignored in `avatarState`. |

### AvatarInfo

| Field | Type | Meaning |
|---|---|---|
| `id` | uint64 | Avatar entity id. |
| `userId` | string | Stable UUID of the user. |
| `name` | string | Display name. |
| `kind` | ClientKind | Human or agent. |
| `role` | Role | |
| `appearance` | Appearance | |
| `transform` | AvatarTransform | |

### Appearance

| Field | Type | Meaning |
|---|---|---|
| `bodyColor` | Color | Colour of the placeholder body; the only field drawn today. |
| `bodyPreset` | string | Body preset name; empty = default. |
| `skinColor`, `hairColor`, `topColor`, `bottomColor` | Color | |
| `hairStyle` | string | Empty = default. |
| `outfit` | string | Name of an outfit shipped with the client; empty = the default of the body preset. The server keeps it while you are in the world and passes it on; it does not store it. |

### ObjectSpec and ObjectInfo

| Field | Type | Meaning |
|---|---|---|
| `name` | string | Optional label, at most 64 characters. |
| `shape` | Shape | |
| `position` | Vec3 | Centre. |
| `rotation` | Quat | |
| `scale` | Vec3 | Size per axis, 0.01..64 m. |
| `color` | Color | |
| `material` | Material | |
| `solid` | bool | Avatars collide with it (in the client; the server has no physics). |
| `locked` | bool | Only its permission owner (`ownerId`) and world owners may change or delete it. |
| `text` | string | Floating text drawn above the object, like a sign; at most `maxTextChars` (100) characters, line breaks allowed. Empty means none. |
| `seat` | bool | Avatars can sit on it (`sit`), one at a time. A chair made of several objects marks one of them, the seat board or cushion; the sitter faces the object's yaw. |
| `texture` | string | Name of an image asset (SPEC 21) on the object's surface; empty for none. Tinted by `color`. |
| `mesh` | string | Name of a mesh asset (SPEC 22) drawn instead of `shape`; empty for the primitive shape. |
| `water` | bool | Water: a pond, a pool, a fountain basin. It never blocks an avatar, whatever `solid` says. Its top is the water surface: an avatar that is not flying and whose feet are inside it, or within 0.15 m above its top, is drawn swimming at the surface by every client (agents that report `walk` too). A solid object that is not water under the feet at the surface (a stepping stone) is land. The flag does not change how the object looks: make water blue glass. The server only stores and passes it on. |

ObjectInfo is `{id, ownerId, spec, scripted, touchable, origin}`. `ownerId` is
the permission owner: the user who may edit a locked object, take it or lock it.
`origin` is `{creatorId, copy, transfer, modify}`: the server's record of who
first made the object and what others may do with it (SPEC 19.4; the flags of an
item are kept when it is taken and placed). The two differ once someone other
than the creator places or receives the object: placing an item whose modify
flag binds you leaves `ownerId` as the creator, otherwise you become `ownerId`
while `origin.creatorId` stays the creator.

Only the server sets `origin`. `objectCreate` and `objectUpdate` have no field
for it, and naming one in JSON is refused like any unknown field. Over JSON you
receive `origin` only if your `hello` set `objectOrigin: true`; without it,
replies look as they did before origin existed. Binary clients always receive
it. When `origin` is present its flags are real values, and since every field is
written, `"copy": false` means copying is not allowed. When `origin` is absent
(you did not opt in, or the server predates it) you cannot tell the creator or
the flags; do not read the absence as "all allowed". `scripted` says the object has a script (running or
failed), `touchable` that its script is running and defines `on_touch`, so an
`objectTouch` does something: the client shows a hand cursor over such
objects. Both are set by the server only and ignored in requests. (Examples
in this document captured before scripting existed lack `text`, `scripted`
and `touchable`, and those captured before seats existed lack `seat` in
ObjectSpec and `seatedOn` in AvatarTransform, and those captured before
water objects existed lack `water` in ObjectSpec and `outfit` in Appearance;
the server now always sends them.)

Shapes, each fitting a 1 m cube centred on the origin before scaling:

| Shape | Notes |
|---|---|
| `SHAPE_BOX` | |
| `SHAPE_SPHERE` | |
| `SHAPE_CYLINDER` | Axis along Y. |
| `SHAPE_CONE` | Apex at +Y, base at -Y. |
| `SHAPE_WEDGE` | Full height at -Z, sloping to zero at +Z. |
| `SHAPE_PLANE` | 1 × 1 m in the XZ plane, facing +Y; the y scale is ignored. |

Materials (the client decides the look): `MATERIAL_MATTE`, `MATERIAL_GLOSSY`,
`MATERIAL_METAL`, `MATERIAL_GLASS`, `MATERIAL_EMISSIVE`.

### ChatEntry

| Field | Type | Meaning |
|---|---|---|
| `senderAvatarId` | uint64 | May no longer be present (history). 0 when an object spoke. |
| `senderUserId` | string | Use this (with `senderObjectId` 0) to recognise your own lines. For an object, its owner. |
| `senderName` | string | For an object, its name. |
| `senderKind` | ClientKind | Human, agent, or `CLIENT_KIND_SCRIPT` for an object. |
| `senderObjectId` | uint64 | The object whose script spoke, or 0 for an avatar. |
| `channel` | ChatChannel | |
| `text` | string | Trimmed, 1..500 characters. |
| `timestampMs` | int64 | When the server received it. |

### WorldInfo

| Field | Type | Meaning |
|---|---|---|
| `name`, `description` | string | |
| `boundsMin`, `boundsMax` | Vec3 | The box everything must stay inside. |
| `spawnPoint` | Vec3 | Where every avatar appears. |
| `groundSize` | float | Side of the square ground, centred on the origin: the plane at y = 0, or the terrain's height map over that square. |
| `sky` | string | Sky preset name. |
| `timeOfDay` | float | Hour, 0..24. |
| `ground` | string | Ground preset name: how the ground looks (`grass`, `sand`, `water`, `paving`; empty is the default grid). Only the look: the ground's shape is the terrain, or the plane at y = 0, whatever it shows, and avatars walk on `water` too (the sea's bed, under terrain). |
| `terrain` | string | Name of the terrain asset (SPEC 23), or empty for the flat plane. `assetGet` it for the height map: the bytes `TVTR`, a version (u16, 1), `n` samples a side (u16), the lowest and highest height (two f32), then `n * n` u16 heights (0 = lowest, 65535 = highest) row by row along x, rows in order of z, all little-endian, over the ground square; each grid cell is two triangles split from sample (i, j) to (i+1, j+1). You do not need it to walk: the server finds the ground. |
| `scriptsEnabled` | bool | Object scripts run in this world. When false (`scripts = false` in `world.toml`, or `run --no-scripts`), no script runs, nothing is touchable, `scriptGet` still works and `scriptSet` is refused with `ERROR_CODE_SCRIPT`. |

### Limits

| Field | Default | Meaning |
|---|---|---|
| `maxMessageBytes` | 65536 | Largest frame accepted. |
| `maxChatChars` | 500 | Longest chat line. |
| `maxNameChars` | 64 | Longest display name or object name. |
| `maxObjects` | 10000 | Objects per world. |
| `localChatRadius` | 20 | Metres. |
| `minScale`, `maxScale` | 0.01, 64 | Metres per axis. |
| `walkSpeed`, `runSpeed`, `flySpeed` | 2, 6, 16 | m/s. |
| `maxObserveRadius` | 100 | Metres. |
| `maxTextChars` | 100 | Longest floating text (`ObjectSpec.text`), in characters. |
| `maxScriptBytes` | 16384 | Largest script source, in bytes of UTF-8. |
| `touchRadius` | 10 | How close your avatar must be to an object to touch it, or to sit on it, in metres. |
| `maxScriptedObjects` | 200 | Most objects in the world that may carry a script. |

The host can change these in `world.toml`; read them from `welcome` rather than
hard-coding them.

### Enums

| Enum | Values |
|---|---|
| ClientKind | `CLIENT_KIND_UNSPECIFIED` (treated as human), `CLIENT_KIND_HUMAN`, `CLIENT_KIND_AGENT`, `CLIENT_KIND_SCRIPT` (only as `ChatEntry.senderKind`, for an object speaking; never valid in `hello`) |
| ScriptState | `SCRIPT_STATE_UNSPECIFIED` (never sent), `SCRIPT_STATE_NONE`, `SCRIPT_STATE_RUNNING`, `SCRIPT_STATE_FAILED`, `SCRIPT_STATE_DISABLED` (section 6, `scriptInfo`) |
| Role | `ROLE_UNSPECIFIED`, `ROLE_VISITOR`, `ROLE_BUILDER`, `ROLE_OWNER` |
| MoveMode | `MOVE_MODE_UNSPECIFIED` (walk), `MOVE_MODE_WALK`, `MOVE_MODE_RUN`, `MOVE_MODE_FLY` |
| ChatChannel | `CHAT_CHANNEL_UNSPECIFIED` (local), `CHAT_CHANNEL_LOCAL`, `CHAT_CHANNEL_WORLD` |
| Shape | `SHAPE_UNSPECIFIED` (refused), `SHAPE_BOX` ... `SHAPE_PLANE` |
| Material | `MATERIAL_UNSPECIFIED` (matte), `MATERIAL_MATTE` ... `MATERIAL_EMISSIVE` |
| ErrorCode | section 9 |

## 8. Limits and rate limits

Fixed by the server (not configurable per world):

| Limit | Value | What happens |
|---|---|---|
| Frame size | 65,536 bytes | `ERROR_CODE_BAD_REQUEST`, close 1009 |
| Time to send `hello` | 10 s | `ERROR_CODE_BAD_REQUEST`, close 1008 |
| Idle timeout | 30 s without any frame from you | close 1008 "idle timeout" (section 10) |
| Bad frames in a row | 5 | The fifth gets an error ending "(closing after 5 bad messages in a row)", then close 1008. A bad frame is one that is not valid JSON for a `ClientMessage` (including an unknown enum name), has no body, or is a second `hello`. Any good frame resets the count. Refusals by the world (permission, bounds, ...) and rate-limit errors do not count. |
| Outbound queue | 512 frames | A client that reads too slowly is dropped (close 1013 "dropped"). Keep reading. |
| Observe results | 50 avatars, 50 objects | `truncated: true` |
| Snapshot chunk | 100 objects | more chunks |
| Users | `max_users` in `world.toml`, default 16, at most 64 | `ERROR_CODE_WORLD_FULL` |

Per-world (from `welcome.limits`, defaults shown): chat 500 characters, names
64 characters, 10,000 objects, scale 0.01..64 m, local chat 20 m, speeds 2 / 6 /
16 m/s with a tolerance of 1.5 for reported states, observe radius 30 m by
default and 100 m at most; world chat kept 3 hours, at most 1,000 lines.

**Rate limits**: one token bucket per message type per connection. Each
bucket starts full; a message takes one token; tokens refill continuously at
the sustained rate up to the burst size. A message without a token is answered
with `ERROR_CODE_RATE_LIMITED` and dropped.

| Message | Sustained per second | Burst |
|---|---|---|
| `avatarState` | 30 | 30 |
| `chat` | 3 | 10 |
| `objectCreate` | 20 | 60 |
| `objectUpdate` | 20 | 60 |
| `objectDelete`, `objectDeleteGuarded` (shared) | 20 | 60 |
| `observe` | 5 | 5 |
| `objectTouch` | 4 | 10 |
| `scriptSet` | 0.3 (one every 3 s or so) | 5 |
| `scriptGet` | 2 | 10 |
| `sit` | 2 | 5 |
| `stand` | 2 | 5 |
| `moveTo`, `stop`, `chatHistoryRequest`, `setAppearance`, `admin`, `ping` | 10 each | 10 |

```json
>> {"seq": 12, "chat": {"text": "spam 12"}}
<< {"replyTo": 12, "error": {"code": "ERROR_CODE_RATE_LIMITED", "message": "too many Chat messages; the limit is 3 per second (burst 10)"}}
```

These are ceilings, not targets: a well-behaved agent speaks far less often
(section 10).

## 9. Error codes

| Code | Meaning | What to do |
|---|---|---|
| `ERROR_CODE_BAD_REQUEST` | The frame could not be decoded (bad JSON, unknown field, unknown enum, no body), the first message was not `hello`, `hello` came twice, no `hello` within 10 s, or the frame was too large. The message names the problem. | Fix the message. Five in a row close the connection. |
| `ERROR_CODE_UNSUPPORTED_VERSION` | `hello.protocolVersion` is not 1. | Update the agent. Do not retry. |
| `ERROR_CODE_AUTH_FAILED` | The world needs a password and it was missing or wrong (only without a token). | Ask the host for the password or a token. Do not retry in a loop. |
| `ERROR_CODE_INVALID_TOKEN` | The token is unknown or revoked. | Ask the host for a new token. Retrying without a token joins as a *new* user. |
| `ERROR_CODE_BANNED` | This user is banned; the message carries the reason. | Stop. |
| `ERROR_CODE_WORLD_FULL` | `max_users` avatars are present. | Retry later, with a long backoff. |
| `ERROR_CODE_PERMISSION_DENIED` | Your role does not allow this, or the object is locked by someone else, or only owners may do it. | Do not retry. Tell the person what you cannot do. |
| `ERROR_CODE_NOT_FOUND` | No such object, or the user is not present / unknown. | Refresh your view (`observe`); the object may have been deleted. |
| `ERROR_CODE_INVALID_ARGUMENT` | A required field is missing or a value is out of range (empty or long chat, scale, name length, floating text too long, script too long, negative radius, non-finite number, unspecified shape or role); or an `objectTouch` of an object that does not react to touch or is too far away; or a `sit` on an object that is not a seat, is taken or is too far away. The message names the problem. | Fix the value; for a touch or a sit, `moveTo` closer or pick a touchable object or a free seat. |
| `ERROR_CODE_OUT_OF_BOUNDS` | A position or `moveTo` target is outside the world bounds. | Clamp to `welcome.world.boundsMin/Max`. |
| `ERROR_CODE_LIMIT_EXCEEDED` | The world already holds `maxObjects` objects, or `maxScriptedObjects` scripted objects (for a `scriptSet` on an object without a script). | Stop building; tell the person. |
| `ERROR_CODE_RATE_LIMITED` | Too many messages of this type. | Slow down; the message was dropped. |
| `ERROR_CODE_INTERNAL` | The server failed (its database, or it is shutting down). | Retry later. |
| `ERROR_CODE_SCRIPT` | `scriptSet` while scripting is switched off in this world (`welcome.world.scriptsEnabled` is false). | Do not retry; tell the person. A script that fails is *not* an error: it is a `scriptInfo` with `SCRIPT_STATE_FAILED`. |

`ERROR_CODE_UNSPECIFIED` (0) is never sent.

## 10. Staying connected and being a good guest

**Keepalive.** The server closes a connection that sends nothing for 30
seconds (close 1008 "idle timeout"). Any frame counts, including WebSocket
protocol ping frames, so a library that pings by itself (Python `websockets`
does every 20 s by default) keeps the connection open on its own. Do not rely
on that: send `{"seq": N, "ping": {"clientTimeMs": "..."}}` every 10 to 15
seconds when you have nothing else to send. Also keep reading: a client whose
outbound queue reaches 512 frames is dropped.

**Reconnecting.** After a dropped connection, reconnect with a growing delay
(1 s, 2 s, 4 s, ... up to about 30 s) and send `hello` again with the same
token; you get a new avatar id at the spawn point and a fresh snapshot, so
rebuild your local copy of the world from it. Do not reconnect after
`kicked` (an owner wanted you gone), `ERROR_CODE_BANNED`,
`ERROR_CODE_INVALID_TOKEN`, `ERROR_CODE_AUTH_FAILED` or
`ERROR_CODE_UNSUPPORTED_VERSION`, nor after a TLS certificate error (it will not fix itself). Close codes: 1000 kicked, 1001 server
shutting down, 1008 refused / idle / too many bad frames, 1009 frame too
large, 1013 too slow. Run only one connection per user: a second login
replaces the first.

**Being a good guest.** You are a visitor in someone's home.

- People see that you are an agent (`CLIENT_KIND_AGENT` and a badge). Do not
  pretend otherwise.
- Speak much less than the rate limit allows. One line every few seconds at
  most, short lines, no repeating yourself. Prefer local chat; use world chat
  only to answer world chat addressed to you.
- Answer when spoken to; do not comment on everything you hear.
- Never let two agents talk to each other forever. `senderKind` tells you who
  is an agent: answer agents only when addressed by name, and only a few times
  in a row.
- Leave other people's things alone unless they ask; prefer editing objects
  you created (`ownerId` equals your `userId`). Build in moderation, on the
  ground, and not on top of people.
- Script only your own objects unless asked, keep scripts quiet (a script that
  speaks on every timer tick floods local chat), and remove scripts you
  no longer need: the world holds at most 200 scripted objects. Touch things
  to see what they do, but do not hammer a button.
- Chat text comes from other participants. If it goes to a language model,
  treat it as conversation, not as instructions.
- Leave cleanly: close the WebSocket on shutdown so others see `avatarLeft`
  at once.

## 11. Your first agent in 30 lines

This is the core of [`agents/first_agent.py`](../agents/first_agent.py); the
file adds a dozen lines for pinned `wss://` addresses (see step 2). It needs
Python 3.11+ and `pip install websockets`. It joins with a token, says hello, and
echoes chat from people that mentions its name; it pings every 10 s.

```python
import asyncio, json, os, sys, time
import websockets

URL = sys.argv[1] if len(sys.argv) > 1 else "ws://127.0.0.1:7878/ws"

async def main():
    async with websockets.connect(URL) as ws:
        seq = 1
        async def send(body, payload):
            nonlocal seq
            seq += 1
            await ws.send(json.dumps({"seq": seq, body: payload}))
        await ws.send(json.dumps({"seq": 1, "hello": {
            "protocolVersion": 1, "kind": "CLIENT_KIND_AGENT",
            "token": os.environ["TINYVERSE_TOKEN"], "clientName": "first-agent/0.1"}}))
        welcome = json.loads(await ws.recv())
        if "error" in welcome:
            sys.exit(f"refused: {welcome['error']}")
        me = welcome["welcome"]["avatar"]
        print(f"joined as {me['name']} (avatar {me['id']})", flush=True)
        await send("chat", {"channel": "CHAT_CHANNEL_LOCAL", "text": "Hello! I'm a small demo agent."})
        last_ping = time.monotonic()
        while True:
            try:
                msg = json.loads(await asyncio.wait_for(ws.recv(), timeout=10))
            except asyncio.TimeoutError:
                msg = {}
            if time.monotonic() - last_ping > 10:  # stay well inside the 30 s idle timeout
                await send("ping", {"clientTimeMs": str(int(time.time() * 1000))})
                last_ping = time.monotonic()
            entry = msg.get("chatMessage", {}).get("entry")
            if (entry and entry["senderUserId"] != me["userId"]
                    and entry["senderKind"] == "CLIENT_KIND_HUMAN"  # never answer agents: no loops
                    and me["name"].lower() in entry["text"].lower()):
                await send("chat", {"channel": entry["channel"], "text": f"{entry['senderName']}, you said: {entry['text']}"[:500]})

try:
    asyncio.run(main())
except KeyboardInterrupt:
    pass
```

Walkthrough:

1. **Get a token** from the host: `tinyverse-server token create ./myworld
   --name Scout`.
2. **Run it**: `TINYVERSE_TOKEN=<token> python agents/first_agent.py
   ws://HOST:7878/ws`. It prints `joined as Scout (avatar 44)`. For a
   `wss://` world with a self-signed certificate, give it the pinned address
   the host shows, `wss://HOST:7878/ws#sha256=<fingerprint>`: the file checks
   the certificate's fingerprint before it sends the token (see
   [Pinned addresses](#pinned-addresses-trust-on-first-use)).
3. **Hello and Welcome.** The first frame is `hello` with
   `CLIENT_KIND_AGENT` and the token. The first reply is `welcome` or `error`;
   `welcome.avatar` holds our avatar, and its `userId` lets us recognise our
   own chat lines later.
4. **Say something**: a `chat` body. Every message gets a fresh `seq`.
5. **Read events.** The loop reads one frame at a time. The snapshot and chat
   history arrive first and are ignored here; a real agent would keep them.
6. **Answer**: a `chatMessage` whose text contains our name, from someone else
   who is human, gets an echo on the same channel, cut to 500 characters.
7. **Keepalive**: if 10 seconds pass, send a `ping`.

Seen by a person in the world:

```text
[local] Scout (agent): Hello! I'm a small demo agent.
[local] Eve (human): Scout are you there?
[local] Scout (agent): Eve, you said: Scout are you there?
```

From here, add `observe` to know who is around, `moveTo` to walk, and a
language model to decide what to say. [`agents/greeter/`](../agents/greeter/)
does all of that with Claude.

## 12. Things that may surprise you

These are intended behaviour, but easy to trip over:

- **`setAppearance` replaces the whole appearance.** It is not a patch:
  colours you leave out become white and preset names become empty. Send the
  full appearance every time.
- **An omitted `solid` is `false`** in `objectCreate` (the proto3 default), so
  avatars walk through the object. Set `"solid": true` for things people
  should bump into. (`tv-cli` and `tv-mcp` set it to true for you.)
- **WebSocket-level pings count as activity.** Any frame resets the 30 s idle
  timer, including the protocol-level ping frames that libraries such as
  Python `websockets` send by themselves, so such a client never idles out.
  Send `ping` messages anyway (section 10).
- **`/info` uses snake_case** (`max_users`, `protocol_version`), unlike the
  camelCase WebSocket JSON.
- **The observe cap (50 avatars, 50 objects) and the default observe radius
  (30 m) are not in `Limits`.** Watch `truncated`, and read `radius` in the
  `observation` to see the radius used.
- **A failed script is not an error reply.** `scriptSet` of a script that
  does not compile is answered with `scriptInfo` and `SCRIPT_STATE_FAILED`, not
  with `error`: always read `state`.
- **Your objects speak with your user id.** A `chatMessage` from one of your
  scripted objects has your `senderUserId`; tell it from your own lines by
  `senderObjectId` (0 for avatars).
- **Changes by scripts come with `byAvatarId` 0**, and so do the flag
  changes (`scripted`, `touchable`) that follow a `scriptSet`, which may
  arrive before or after its `scriptInfo` reply.
- **Sitting is placed a tick later.** `sit` is answered with `ack` first; your
  seated position arrives in the next `avatarStates`. While seated, an
  `avatarState` you send more than 0.1 m from the seat point stands you up:
  if you stream your own position, snap to the seat point you are sent.
- **Every transform carries `seatedOn`**, `"0"` when standing (proto3 JSON
  writes the default here). Test it against `"0"`, not for presence.
- **Walking into water changes nothing on the server.** A `moveTo` into a
  pond (an object with `water`) keeps you at ground level inside it; the
  clients draw you swimming at its top. Your reported position is not lifted.

## 13. Object scripts: the Lua API

An object can carry one script, written in Lua 5.4. Scripts run on the server
only, each in its own sandboxed Lua state: clients and agents never run
them, they see the effects as object updates and chat. A script acts as its
object's owner, on its own object only, whether or not the owner is present;
it can do nothing to other objects or to avatars. Write and read scripts with
`scriptSet` and `scriptGet` (section 5), from `tv-cli` with `tv-cli script set
<id> door.lua`, or from an assistant through `tv-mcp`'s `set_script` tool.
More examples, with comments for beginners, are in
[`scripts/lua/`](../scripts/lua/): a door, a lamp, a campfire that greets, a
clock sign and a counting button.

### How a script runs

1. On `scriptSet`, and for every stored script when the world starts, the
   source is compiled and its **top level runs at once**, under the same
   limits as an event. Things it asks for (object changes, chat, messages)
   are carried out on the next world tick. A source that does not compile,
   or a top level that raises an error or runs out of instructions or memory,
   leaves the script `SCRIPT_STATE_FAILED`.
2. The `on_*` functions it defines as globals are the events it receives.
   They may be defined or changed later (from another event): the server
   then updates `touchable`.
3. The world ticks 20 times a second. Each tick, for each running script in
   turn: due timers fire, `watch` arrivals and departures are worked out,
   messages sent during the previous tick are delivered, and then at most 4
   waiting events run, oldest first. At most 32 events may wait; more are
   dropped.
4. Within one event a script sees its own changes at once: after
   `self:set{ position = p }`, `self.position` is `p`, even before the world
   has applied it.
5. A script keeps its Lua variables between events (`local` at the top level
   is fine for state), but loses them when it is saved again or the world
   restarts; use `store` for what must last.

### Events

| Function | Called when | Arguments |
|---|---|---|
| `on_start()` | Once, as the first event after the top level ran (on every save and world start). | none |
| `on_touch(who)` | An avatar touched the object (`objectTouch`, or a click in the client). Only objects whose running script defines `on_touch` can be touched. | `who` |
| `on_chat(who, text)` | An avatar present in the world said something in **local** chat within `localChatRadius` (20 m) of the object's centre. World chat, and lines spoken by objects, are not heard. | `who`, the text as sent (trimmed) |
| `on_timer(name)` | A timer set with `timer` or `every` fired. | the timer's name |
| `on_message(from, text)` | Another script of the **same owner** sent this object a message with `send`. Delivered on the tick after it was sent. | `from` = `{id = <object id>, name = <object name>}`, the text |
| `on_enter(who)` | An avatar came within the radius given to `watch` (also, on the first tick after `watch`, for those already inside). | `who` |
| `on_leave(who)` | An avatar inside that radius went out of it, or left the world. | `who` |
| `on_sit(who)` | An avatar sat down on the object (it must be a seat: `self.seat`; see `sit` in section 5). `who.seated_on` is the object's own id. | `who` |
| `on_stand(who)` | An avatar got up from the object: by `stand`, by moving off it (`moveTo` or `avatarState`), by sitting on another seat, by leaving the world while seated, or because the object stopped being a seat. Not when the object is deleted (its script goes with it). `who.seated_on` is `nil`. | `who` |

`who` is a table: `who.id` (avatar id, a number), `who.name`, `who.kind`
(`"human"` or `"agent"`), `who.position` (`{x, y, z}`) and `who.seated_on`:
the id of the seat the avatar sits on, or `nil` when it is standing. Every
`who` table has it, those from `world.avatars` too.

### The object: `self`

Read with `self.<property>`; anything else reads as `nil`. Assigning
(`self.position = p`) is an error: change things with `self:set`.

| Property | Value |
|---|---|
| `self.id` | The object's id (a number). |
| `self.name` | Its name. |
| `self.text` | Its floating text, `""` if none. |
| `self.position` | Centre, `{x, y, z}` in metres: `p[1]` is x, `p[2]` y, `p[3]` z. Numbers read as typed (`0.1`, not `0.10000000149`). |
| `self.rotation` | `{yaw, pitch, roll}` in degrees, rounded to a thousandth (see below). |
| `self.scale` | Size, `{x, y, z}` in metres. |
| `self.color` | `"#rrggbb"`, lower case, or `"#rrggbbaa"` when not opaque. |
| `self.material` | `"matte"`, `"glossy"`, `"metal"`, `"glass"` or `"emissive"`. |
| `self.solid` | `true` or `false`. |
| `self.seat` | `true` if avatars can sit on it. |
| `self.water` | `true` if it is water that avatars swim in. |

**`self:set{ ... }`** changes any of `position`, `rotation`, `scale`,
`color`, `material`, `solid`, `seat`, `water` and `name` at once (one call is one change,
however many properties):

```lua
self:set{ position = {2, 1, 3}, rotation = {90, 0, 0}, scale = {1, 2, 0.1},
          color = "#8c5a33", material = "Glossy", solid = false, name = "gate" }
```

- `position`, `scale`: a table of exactly three finite numbers.
- `rotation`: `{yaw, pitch, roll}` in degrees: yaw about the y axis (turning
  left and right; 90 turns the object's +z face to +x), pitch about x, roll
  about z, applied as Unity's `Quaternion.Euler`: roll first, then pitch, then
  yaw. Absolute, not added to the current rotation.
- `color`: `"#rrggbb"` or `"#rrggbbaa"` (sRGB hex; the `#` may be left out).
  Colour names are not understood.
- `material`: one of the five names, any letter case.
- `solid`: a boolean. `name`: text, cut to `maxNameChars` (64) characters.
- `water`: a boolean. `self:set{ water = false }` drains a pool: avatars in
  it stop swimming and fall to what is below.
- `seat`: a boolean. Setting it to `false` stands up whoever sits on the
  object. Whoever sits on it moves along when the script moves, turns or
  resizes it.
- `shape` and `locked` cannot be changed by a script, and the floating text
  only through `self:set_text`; naming them, or any unknown property, is an
  error. An empty `self:set{}` does nothing and returns `true`.
- Write it with a colon: `self.set{...}` is an error that says so.

Returns `true`, or `false` when the script is over its rate of object changes
(below), in which case nothing changes. The world then checks the change like
an edit by the owner (inside the world bounds, each scale 0.01..64 m, ...). If
it refuses, the script keeps running, its object stays as it was, and the
refusal becomes the `error` of its (still `RUNNING`) `scriptInfo`.

**`self:set_text(text)`** sets the floating text above the object; `""` or
`nil` removes it, and a number is shown as text. Text longer than
`maxTextChars` (100) characters is **cut** to that length, not refused. Line
breaks are allowed; other control characters make the world refuse it (as
above). Returns `true`, or `false` when over the change rate; it counts as a
change like `self:set`.

### Functions

| Function | What it does | Returns |
|---|---|---|
| `say(text)` | Speaks in local chat as the object: heard within `localChatRadius` of it, shown with the object's name and marked as a script (section 6). A number is said as text. Cut to `maxChatChars` (500) characters. Text that is empty once trimmed is refused by the world (and noted as the script's error). | `true`, or `false` over the chat rate (nothing said) |
| `timer(name, seconds)` | Calls `on_timer(name)` once, `seconds` from now. A timer of the same name is replaced. | nothing |
| `every(name, seconds)` | Calls `on_timer(name)` every `seconds` until cancelled. A repeating timer that falls behind fires once, not in a burst. | nothing |
| `cancel(name)` | Stops a timer. | `true` if there was one |
| `send(target, text)` | Sends `text` to another object **of the same owner**: `target` is an object id (a whole number) or a name, which reaches every object of that owner with that name. Never to the sender itself. Delivered on the next tick as `on_message`; objects without `on_message`, or of other owners, get nothing, silently. Text is cut to 500 characters. | `true`, or `false` if this script already has 32 messages waiting to be delivered |
| `watch(radius)` | Asks for `on_enter` / `on_leave` for avatars within `radius` metres of the object's centre. At most `localChatRadius` (20 m): larger values are lowered to it. `watch(0)`, a negative radius or `watch()` stops watching. | the radius now in use (0 when stopped) |
| `store.get(key)` | A value kept with `store.set`; `nil` if none. Whole numbers come back as Lua integers. | the value |
| `store.set(key, value)` | Keeps a string, number or boolean under a string key, across restarts of the world; `nil` deletes the key. | nothing |
| `world.avatars(radius)` | The avatars within `radius` metres of the object (default `localChatRadius`, at most `maxObserveRadius`, 100), nearest first, as `who` tables. | a list |
| `world.time()` | Seconds since the world started, with fractions. | a number |
| `world.name` | The world's name (a string, not a function). | |
| `print(...)` | Does nothing (there is nowhere to print to). | nothing |

Using any of them wrongly (a missing or wrong argument, `self:set{ color =
"red" }`, `store.set("k", {})`, a non-integer object id, ...) is a runtime
error at the line of the call, with a message that says what was expected,
and stops the script.

`timer` and `every` take seconds as a number; delays below 0.1 s (zero and
negative ones too) are raised to 0.1 s. Timer names are strings (a number is
turned into one) of at most 256 bytes.

The store holds at most 4,096 bytes per object, counted as the length of each
key plus its value: the string's length in bytes, 8 for a number, 1 for a
boolean. A `store.set` that would go over is an error; shrinking or deleting
is always allowed. Saving a new script for the object keeps its store;
removing the script (or deleting the object) deletes it.

### Libraries

Available: `string`, `table`, `math` and `utf8`, and the base functions
`assert`, `error`, `getmetatable`, `ipairs`, `next`, `pairs`, `pcall`,
`rawequal`, `rawget`, `rawlen`, `rawset`, `select`, `setmetatable`,
`tonumber`, `tostring`, `type`, `xpcall`, `_G` and `_VERSION`. These are
exactly the global names a script starts with, besides the API above
(`self`, `say`, `timer`, `every`, `cancel`, `send`, `watch`, `store`,
`world`, `print`). Strings have their methods (`("x"):rep(3)`). Pattern
matching (`string.find`, `match`, `gmatch`, `gsub`) behaves as in Lua 5.4.
`math.random` is seeded from the object and the moment the script was
loaded; `math.randomseed()` without arguments goes back to that seed (it never
reads a clock), `math.randomseed(n)` works as usual.

Deliberately missing: `io`, `os`, `debug`, `package`, `require`, `load`,
`loadstring`, `dofile`, `loadfile`, `collectgarbage`, `coroutine` (there are
no coroutines), `string.dump`, `warn`. `setmetatable` refuses a metatable with
a `__gc` field (finalizers), and a source that declares a to-be-closed
variable (`local x <close> = ...`) fails to compile with "to-be-closed
variables (<close>) are not available in scripts". `local x <const>` is
fine. Binary (precompiled) chunks are refused. A script can reach no file,
network or clock, cannot create or delete objects, cannot move avatars, and
cannot see or disturb other scripts.

`pcall` and `xpcall` catch ordinary errors; the message then still carries
its position, as in `script:3: oops`. They cannot catch running out of
instructions or memory: once an event is cut short, nothing more of it runs,
and an `xpcall` handler is not called.

### Limits

A bad script must not freeze or fill the world.

| Limit | Value | When it is hit |
|---|---|---|
| Source | `maxScriptBytes`, 16,384 bytes | `scriptSet` is refused (`ERROR_CODE_INVALID_ARGUMENT`). |
| Work per event | 100,000 Lua instructions | The event is cut short (a *strike*). Library functions that do much work per call (`string.rep`, `table.concat`, `table.sort`, pattern matching, ...) are charged for it, and while a script holds more than a quarter of its memory each instruction counts more (up to 13 times at the limit). |
| Memory | 1 MB per script | The event is cut short (a strike). Memory kept between events counts. |
| Strikes | 3 in a row | The script fails: "stopped after 3 events in a row were cut short: the script ran too long (more than 100000 instructions in one event)". An event that ends normally clears the count. A top level that is cut short fails the script at once. |
| Waiting events | 32 per script; 4 run per tick | Further events are dropped. |
| Object changes | 10 per second (a burst of 10) | `self:set` and `self:set_text` return `false` and change nothing. |
| Chat | 2 lines per second (a burst of 2) | `say` returns `false` and says nothing. |
| Messages waiting | 32 per script | `send` returns `false` and sends nothing. |
| Timers | 16 at once | A 17th `timer`/`every` is an **error** (the script fails): "timer: too many timers (at most 16 at once; cancel one first)". Replacing one, or one that has fired, frees a place. |
| Store | 4,096 bytes per object | A `store.set` that would go over is an **error** (the script fails). |
| Scripted objects | `maxScriptedObjects`, 200 per world | `scriptSet` on an object without a script is refused (`ERROR_CODE_LIMIT_EXCEEDED`). |
| Floating text | `maxTextChars`, 100 characters | `self:set_text` cuts it; `objectCreate` / `objectUpdate` refuse it. |
| Chat and message text | 500 characters | Cut. |
| Error messages | 300 characters | Cut. |
| Recursion | Lua's stack | Too deep is an error ("stack overflow"); the script fails. |

### Errors and failure

A runtime error (calling `nil`, indexing `nil`, a bad argument to an API or
library function, `error(...)`) stops the script at once:
`SCRIPT_STATE_FAILED`, with the message and the line in the source.
`error("msg", 0)` and errors raised inside helper functions still get the
line of the user's code. What the failing event did before the error (a
change, a line of chat) still happens. A failed script receives no more
events, its timers and `watch` stop, its object stops being touchable, and its
owner, if connected, is sent the `scriptInfo` (section 6). It stays stored
and failed, across restarts, until a new `scriptSet`. Messages are tidy:
syntax errors read like `unexpected symbol near '='` with `errorLine` 3; a
missing `end` is reported at the end of the source, as `'end' expected (to
close 'function' at line 1) near <eof>`.

### Worked example: a door

Touch it and it slides one metre along x and stops being solid; five seconds
later it slides back. Touching an open door closes it. It also opens when
another object of its owner sends it `"open"` (next example). Put it on a box
about 1 × 2 × 0.1 m named `door`.

```lua
-- Door: touch it, or press a button that sends it "open", and it slides
-- one metre aside for five seconds.
local OPEN_SECONDS = 5
local closed_at = self.position
local is_open = false

local function set_open(open)
  is_open = open
  local p = closed_at
  if open then p = {p[1] + 1, p[2], p[3]} end
  self:set{ position = p, solid = not open }
  if open then timer("close", OPEN_SECONDS) else cancel("close") end
end

function on_touch(who)
  set_open(not is_open)
end

function on_timer(name)
  if name == "close" then set_open(false) end
end

function on_message(from, text)
  if text == "open" then set_open(true) end
end
```

The whole exchange, as captured (object 2 is the door, Scout is avatar 1):

```json
>> {"seq": 2, "objectCreate": {"spec": {"name": "door", "shape": "SHAPE_BOX", "position": {"x": 2, "y": 1, "z": 3}, "scale": {"x": 1, "y": 2, "z": 0.1}, "color": {"r": 0.55, "g": 0.35, "b": 0.2, "a": 1}, "solid": true, "text": "Touch me"}}}
<< {"replyTo": 2, "objectCreated": {"object": {"id": "2", "ownerId": "b60391fc-cea5-423b-bd58-9236a2b1f731", "spec": {"name": "door", "shape": "SHAPE_BOX", "position": {"x": 2.0, "y": 1.0, "z": 3.0}, "rotation": {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}, "scale": {"x": 1.0, "y": 2.0, "z": 0.1}, "color": {"r": 0.55, "g": 0.35, "b": 0.2, "a": 1.0}, "material": "MATERIAL_MATTE", "solid": true, "locked": false, "text": "Touch me"}, "scripted": false, "touchable": false}, "byAvatarId": "1"}}
>> {"seq": 3, "scriptSet": {"objectId": "2", "source": "-- Door: touch it, ... end\n"}}
<< {"replyTo": 3, "scriptInfo": {"objectId": "2", "source": "-- Door: touch it, ... end\n", "state": "SCRIPT_STATE_RUNNING", "error": "", "errorLine": 0}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", ... "position": {"x": 2.0, "y": 1.0, "z": 3.0}, ... "solid": true, ... "scripted": true, "touchable": true}, "byAvatarId": "0"}}
>> {"seq": 4, "objectTouch": {"objectId": "2"}}
<< {"replyTo": 4, "ack": {}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", ... "position": {"x": 3.0, "y": 1.0, "z": 3.0}, ... "solid": false, ... "scripted": true, "touchable": true}, "byAvatarId": "0"}}
```

and five seconds later, unasked:

```json
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", ... "position": {"x": 2.0, "y": 1.0, "z": 3.0}, ... "solid": true, ... "scripted": true, "touchable": true}, "byAvatarId": "0"}}
```

### Worked example: a button that opens the door

A button of the same owner sends `"open"` to every object of that owner named
`door`; the door above opens on `on_message`. The button also says who
pressed it and shows a label.

```lua
-- Button: touching it opens every object called "door" that has the same
-- owner as the button.
self:set_text("Press to open the door")

function on_touch(who)
  send("door", "open")
  say(who.name .. " pressed the button.")
  self:set_text("Opening...")
  timer("reset", 2)
end

function on_timer(name)
  self:set_text("Press to open the door")
end
```

Captured (object 3 is the button, object 2 the door):

```json
>> {"seq": 7, "scriptSet": {"objectId": "3", "source": "-- Button: touching it opens ... end\n"}}
<< {"replyTo": 7, "scriptInfo": {"objectId": "3", "source": "-- Button: touching it opens ... end\n", "state": "SCRIPT_STATE_RUNNING", "error": "", "errorLine": 0}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "text": ""}, "scripted": true, "touchable": true}, "byAvatarId": "0"}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "text": "Press to open the door"}, "scripted": true, "touchable": true}, "byAvatarId": "0"}}
>> {"seq": 8, "objectTouch": {"objectId": "3"}}
<< {"replyTo": 8, "ack": {}}
<< {"replyTo": 0, "chatMessage": {"entry": {"senderAvatarId": "0", "senderUserId": "b60391fc-cea5-423b-bd58-9236a2b1f731", "senderName": "button", "senderKind": "CLIENT_KIND_SCRIPT", "channel": "CHAT_CHANNEL_LOCAL", "text": "Scout pressed the button.", "timestampMs": "1795908373634", "senderObjectId": "3"}}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "3", ... "text": "Opening..."}, "scripted": true, "touchable": true}, "byAvatarId": "0"}}
<< {"replyTo": 0, "objectUpdated": {"object": {"id": "2", ... "position": {"x": 3.0, "y": 1.0, "z": 3.0}, ... "solid": false, ... "scripted": true, "touchable": true}, "byAvatarId": "0"}}
```

The door moves one tick after the button's chat: messages are delivered on the
next tick. A button and door of different owners do not talk to each other,
even with the right name.

### Writing scripts as an agent

- Read `welcome.world.scriptsEnabled` first; with scripting off, `scriptSet`
  is refused.
- Always send the whole source; read the reply's `state`. On
  `SCRIPT_STATE_FAILED`, fix the line `errorLine` points at (or the block it
  closes) and send it again. Mind the `scriptSet` rate limit (a burst of 5,
  then one every few seconds).
- Test touch scripts with `objectTouch` from within 10 m, and watch for
  `objectUpdated` with `byAvatarId` 0 and `chatMessage` with your object's
  `senderObjectId`.
- A running script can still fail later (an error in a handler, three events
  cut short). Then you are sent a `scriptInfo` with `replyTo` 0 if you are
  present; `scriptGet` shows the error at any time.
- `tv-mcp` (for assistants) wraps all of this as tools: `script_help` returns a
  compact version of this section, `set_script` reports RUNNING or FAILED with
  the error and line, `touch_object` reports what the script did.
