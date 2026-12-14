# Tinyverse — Specification

Status: draft v0.1 (2026-11-26)

## 1. What it is

Tinyverse is a tiny, self-hosted virtual world. One person runs a server that
holds one world (a room, a house, a town, an island). Friends and AI agents
connect to it, each with an avatar. They walk or fly around, talk, and build
things together. There is no goal.

### Goals

- One host, one world, a handful of visitors (target 16 concurrent, hard cap 64).
- Humans join through the Unity client, on the Linux desktop or as an
  Android app. AI agents join through the same network API, with no Unity
  involved.
- Everything built in the world persists on the host's disk.
- The server is a single small Rust binary with no external services.
- Linux first. An Android app that joins worlds hosted elsewhere came next
  (planned December 9, 2026 in [SPEC_ANDROID.md](SPEC_ANDROID.md); its first
  release, 0.2.0 from `32204eb`, was confirmed on December 13, 2026, see AR8
  in [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md)); hosting
  on a phone is out of its scope. Mac, Windows and iOS clients come later.

### Non-goals for v1

- A shared grid, world-to-world travel, or central accounts.
- An economy, marketplace or asset store.
- User scripting and games (planned after v1, see section 12).
- Voice chat (planned after v1).
- Joining over the internet without the host opening a port. v1 covers the
  local network and direct connections; the approach for internet play is
  still to be designed (section 13).

## 2. Architecture

```
 Unity client (human) ─┐
 Unity client (human) ─┼── WebSocket ──► tinyverse-server (Rust) ──► world.db (SQLite)
 AI agent (JSON) ──────┤                  authoritative world state
 MCP bridge ── agent ──┘
```

- The server is authoritative for world state: who is present, what objects
  exist, who may change them.
- Every participant speaks one protocol over one WebSocket. The Unity client has
  no privileged path, so anything a human can do an agent can do.
- The protocol is defined once, in protobuf, under `proto/`. Rust and C# code is
  generated from it. That schema is the contract between all workstreams.
- Hosting from the desktop app means the Unity client launches the bundled
  server binary as a child process and connects to it on localhost. The server
  also runs standalone and headless.

## 3. Repository layout

```
docs/                 SPEC.md, TODO.md, later PROTOCOL.md and AGENT_API.md
proto/tinyverse/v1/   *.proto — the protocol contract
server/               Cargo workspace
  crates/tv-proto/    generated protobuf types + JSON mapping
  crates/tv-world/    pure world state and rules (no IO, no async)
  crates/tv-store/    SQLite persistence
  crates/tv-tls/      certificate fingerprints and pinning, shared by server and clients
  crates/tv-server/   binary: networking, sessions, tick loop, CLI
  crates/tv-cli/      binary: test client and scriptable bot
  crates/tv-mcp/      binary: MCP bridge for AI agents (milestone 3)
client/               Unity project
  Assets/Tinyverse/
    Proto/            generated C# protobuf types (Proto/Generated, do not edit)
    Net/              connection, message pump, typed events
    World/            ground, sky, object rendering and registry
    Avatar/           locomotion, camera, remote interpolation
    Build/            in-world building tools
    UI/               UI Toolkit screens and HUD
    Host/             launching the bundled server (milestone 4)
    Bootstrap/        the single scene, and the session glue that wires the rest together
    Editor/           build script
agents/               example agents
scripts/              codegen, checks, packaging
```

## 4. Protocol

### 4.1 Transport

- WebSocket, default port 7878, path `/ws`.
- Binary frames carry protobuf-encoded messages. Text frames carry the same
  messages in proto3 JSON. The server replies in whichever encoding the client
  used for `Hello`. Unity uses binary; agents normally use JSON.
- `GET /info` returns world name, description, player count and protocol version
  as JSON without authentication. `GET /health` returns 200.
- TLS: the server serves `wss://` (and `https://`) on the same port when given
  a certificate (`--tls-cert`/`--tls-key`, or `cert.pem`/`key.pem` in the
  world directory), or plain `ws://` otherwise. `run --self-signed` and
  `tls self-signed` make a self-signed certificate valid for `localhost`,
  `127.0.0.1`, `::1` and every current network address (`--host` adds more).
  With TLS, `run` prints `tls certificate sha256=<hex>` before its ready line
  and `join with wss://<address>:<port>/ws#sha256=<hex>` lines after it;
  `tls fingerprint <dir>` prints the same. `GET /info` does not carry it.
- Trust on first use by pin: a world address may end in `#sha256=<hex>`, the
  SHA-256 of the server's leaf certificate. With a pin a client accepts exactly
  that certificate (host name and chain unchecked, handshake signature still
  checked) and sends nothing before checking; without one, normal WebPKI
  verification applies (plus `--ca-file` in `tv-cli` and `tv-mcp`). The
  fragment never leaves the client. No client has a switch that turns
  verification off. Shared Rust code is in `tv-tls`.
- The Unity client remembers the pin per `host:port` once the player accepts
  a certificate (shown by fingerprint) or joins by a pinned address. A
  different certificate later is refused, with the choice to forget the old
  pin. Hosting from the client uses TLS with a self-signed certificate by
  default; the Host screen shows the pinned LAN address, and the host joins its
  own world with the pin.
- Limits: 64 KB per message, per-connection rate limits per message type,
  30 s idle timeout with ping/pong.

### 4.2 Conventions

- Units are metres and seconds. Coordinates are left-handed, Y up (Unity's
  convention), so the client needs no conversion. Rotations are quaternions
  `x y z w`. Avatars carry yaw only, in degrees, clockwise seen from above,
  0 facing +Z. Colours are sRGB 0..1 floats, as in a hex code. Timestamps are milliseconds since the
  Unix epoch.
- Entity ids are `uint64`, assigned by the server, never reused. User ids are
  UUID strings.
- Every client message carries a `seq`. Replies and errors carry `reply_to`.
  An event a client caused itself (for example `ObjectCreated`) carries
  `reply_to` on that client's copy and 0 on everyone else's.
- In JSON, field names are camelCase (snake_case is also accepted on input),
  enums are their full names such as `MOVE_MODE_WALK`, 64-bit integers are
  written as strings, and every field is written even when zero.
- `protocol_version` is an integer checked in `Hello`. Fields are only added,
  never renumbered.

### 4.3 Messages

Client to server:

| Message | Purpose |
|---|---|
| `Hello` | protocol version, client kind (`human`/`agent`), display name, credential (password or token), appearance |
| `AvatarState` | own position, yaw, velocity, move mode (`walk`/`run`/`fly`), animation hint |
| `MoveTo` / `Stop` | ask the server to move the avatar to a point (for agents) |
| `Chat` | text to `local` (within 20 m) or `world` |
| `ChatHistoryRequest` | ask for retained `world` chat, optionally since a timestamp |
| `ObjectCreate` | new primitive with full properties |
| `ObjectUpdate` | changed fields of one object |
| `ObjectDelete` | remove one object |
| `Observe` | request a description of everything within a radius |
| `SetAppearance` | change own avatar appearance |
| `Admin` | kick, ban, unban, set role (owner only; milestone 4) |
| `Ping` | keepalive and latency |

Server to client:

| Message | Purpose |
|---|---|
| `Welcome` | own user id, avatar id, role, session token, world info, tick rate, limits |
| `Snapshot` | chunk of existing avatars and objects, last chunk flagged |
| `AvatarJoined` / `AvatarLeft` | presence |
| `AvatarStates` | batch of changed avatar transforms, sent each tick |
| `AvatarCorrection` | server overrides the client's own position |
| `AvatarUpdated` | an avatar's name, role or appearance changed |
| `ChatMessage` | sender id, name, channel, text, timestamp |
| `ChatHistory` | retained `world` messages, oldest first; sent after the snapshot on join and in reply to `ChatHistoryRequest` |
| `ObjectCreated` / `ObjectUpdated` / `ObjectDeleted` | world edits, including the sender's own |
| `Observation` | reply to `Observe` |
| `Error` | code, human-readable message, `reply_to` |
| `Kicked` | reason, then the server closes the socket |
| `Pong` | keepalive |
| `Ack` | a request succeeded and has no more specific reply |

### 4.4 Session flow

1. Client connects and sends `Hello`.
2. Server checks version, credential, ban list and capacity, then sends
   `Welcome` or `Error` followed by close.
3. Server sends `Snapshot` chunks, then starts streaming live events. Events that
   happen during the snapshot are queued and delivered after it.
4. On disconnect the server broadcasts `AvatarLeft`.

## 5. World model

### 5.1 World

A world is a directory:

```
myworld/
  world.toml    name, description, password hash, max users, bounds, spawn point, environment
  world.db      SQLite: users, objects, bans, metadata
```

The environment in v1 is a flat ground plane of configurable size, a ground
preset (its look: the default grid, `grass`, `sand`, `water` or `paving`), a sky
preset and a time of day. The ground is a plane at y = 0 unless the world has
terrain, a height map of hills and valleys (section 23). Built objects make the other floors: a walking
avatar stands on the solid object under it (section 5.2).
World bounds are an axis-aligned box. Nothing may be placed or moved outside it.

A new world can start from a template, a ready-made place: `empty` (the
default, a bare plane), `room` (a furnished living room), `house` (a small
house in a fenced garden), `town` (a square with a fountain among houses and
shops) or `island` (a sandy island with a hut and a jetty, in a sea that is
the `water` ground). A template sets the defaults of `world.toml` (name,
description, spawn point, ground, sky, time of day, optionally bounds) and
lists primitive objects. `init --template` creates them owned by the world's
owner and locked, so builders cannot take the place apart but the owner can
edit it; after that they are ordinary objects. Templates are TOML files under
`server/crates/tv-server/templates/`, compiled into the server and checked
against the same rules as `ObjectCreate` (a unit test loads every one). The
spawn point faces +Z, so each template puts its scene in front of it. A
newcomer arrives on the spawn point, or, if another avatar already stands
within 1 m of it, on the first free spot on rings 1.2 m apart around it:
beside it first, then behind, in front last; on the floor there, inside the
bounds, clear of solid objects and of other avatars, and no more than 0.5 m
above or below the spawn point. If none is free, on the spawn point itself.
A user who left less than two minutes ago (a dropped connection, a phone
reconnecting after a file pick), or who signs in again while still present,
starts where that avatar stood and faces the same way, unless it was seated
or the spot is now outside the bounds or inside a solid object; the same
rule as above then moves it aside if someone else stands there. It also
wears again what that avatar wore (SPEC 19.5). The server keeps these places
in memory only. Clients hold a leave line in chat for 30
seconds (long enough to choose a file on a phone, whose network Android cuts
a few seconds into the picker) and show neither it nor the join if the same
user comes back within that time.
Walkable surfaces (floors, paths, sand) are usually thin and within a few
centimetres of y = 0; a raised one (a stage, an upper floor) needs steps or a
ramp, rising at most 0.4 m at a time, for `MoveTo` to find its way up.

### 5.2 Avatars

- One avatar per connection. State: position, yaw, velocity, move mode,
  animation hint, appearance, display name, kind (human or agent).
- Movement is client-driven. The client simulates its own avatar and reports
  `AvatarState` at up to 15 Hz while moving and 1 Hz when idle. The server
  checks speed against the move mode (walk 2 m/s, run 6 m/s, fly 16 m/s, with
  tolerance), world bounds, and that the move does not go through a solid
  object (or well into one). On a violation it sends `AvatarCorrection`.
  The object check is lenient where the client's colliders are: the body
  counts as 0.1 m wide (the client keeps it 0.3 m from objects), curved
  shapes are shrunk to fit inside the client's flat-sided colliders for
  them, and an object the avatar already overlaps because the world put it
  there (joining, a seat, a `MoveTo`) or the object moved onto it may be
  walked through, as the client does, until the avatar is clear of it.
- The server broadcasts changed avatar states at 20 Hz. Clients render other
  avatars about 100 ms in the past and interpolate.
- Agents may use `MoveTo` instead. The server then moves the avatar at walk,
  run or fly speed. Its body is a column the size of the client's character
  controller (0.3 m radius, 1.8 m tall), blocked by solid objects (solid and
  not water). Walking and running find their own way: round solid objects
  (A* on a 0.25 m grid, then straightened into a few legs), standing on the
  solid object underfoot, stepping up anything up to 0.4 m (steps, ramps) and
  coming down off edges; they end on the floor at the target, or as near as
  the way allows if it cannot be reached. Flying is planned too: straight if
  clear, else up over what is in the way, across and down, else round it (A*
  in three dimensions); it ends at the target, or as near as the way allows.
  A solid object in the way that the plan did not know of (built after it)
  ends the move where the body meets it.
- Avatars are ordinary, realistically proportioned people, not cartoon
  characters. Until milestone 4 a coloured capsule with a name tag stands in.
  Milestone 4 adds rigged human models with idle, walk, run and fly animation
  and an appearance editor (body preset, skin tone, hair, clothing colours).
- Swimming: where the ground preset is `water`, an avatar that is not flying
  and stands on the ground plane (not on a solid object) swims: slower (2 m/s,
  3 m/s with run, capped by the walk and run limits), no jumping, drawn treading water or
  swimming with the body in the sea; `F` still takes off. Every client decides
  this for every avatar from its position (the local avatar reports the hint
  `swim`, but bots and agents report `walk`), so the server knows nothing of
  it. Flying is always drawn above the avatar's position. Water objects
  (section 18) are swum in the same way, at their surface.
  The models must be licensed for redistribution with the client; MakeHuman
  exports (CC0) are the first candidate.

### 5.3 Objects

Everything built in the world is a primitive object ("prim"):

| Field | Notes |
|---|---|
| `id` | server-assigned |
| `owner` | user id of the creator |
| `name` | optional, up to 64 characters |
| `shape` | box, sphere, cylinder, cone, wedge, plane |
| `position`, `rotation`, `scale` | scale per axis, 0.01 m to 64 m |
| `color` | RGBA |
| `material` | preset: matte, glossy, metal, glass, emissive |
| `flags` | solid (avatars collide), locked (owner-only edits) |

- Edits are last-write-wins. While dragging, a client sends `ObjectUpdate` at
  up to 10 Hz and the server relays it to everyone.
- Limits: 10,000 objects per world by default, per-user creation rate limit.
- Collision between avatars and solid objects is resolved in the Unity client.
  The server does not simulate physics in v1; it plans its own `MoveTo` moves
  round solid objects, and refuses client reports that go through them
  (section 5.2).

### 5.4 Chat

Plain text, 500 characters maximum. `local` reaches avatars within 20 m,
`world` reaches everyone.

The host keeps recent `world` chat for a short time so that latecomers and
agents can read back. It is held in memory only: messages older than the
retention period (default 3 hours, set in `world.toml`) or beyond the newest
1,000 are dropped, and a server restart clears it. Nothing is written to disk.
`local` chat is never retained.

## 6. Identity and permissions

- There are no accounts outside the world. A world may have a join password.
- On first join the server creates a user record and returns a random session
  token. The client stores it per world and presents it next time, so the same
  person keeps the same user id, role and objects.
- Agents use tokens the host creates ahead of time:
  `tinyverse-server token create <world-dir> --name scout --role builder`.
- Roles:

| Role | Can do |
|---|---|
| `visitor` | move, chat, observe |
| `builder` | also create objects, edit and delete own objects and unlocked objects of others |
| `owner` | everything, plus edit any object, kick, ban, change roles |

- The default role for new users is set in `world.toml` (default `builder`).
- Only token hashes are stored. The password is stored as an Argon2 hash.

## 7. Server design

- Crates: `tokio`, `axum` (WebSocket and HTTP), `prost` with a proto3 JSON
  mapping, `rusqlite` (bundled SQLite), `glam`, `clap`, `tracing`.
- `tv-world` is pure and synchronous:
  `World::join(request, now_ms)`, `World::leave(avatar, now_ms)`,
  `World::apply(actor, Command, now_ms) -> Result<Vec<Event>, WorldError>` and
  `World::tick(dt, now_ms) -> Vec<Event>`. It holds all rules: validation,
  permissions, limits. It has no knowledge of sockets, protobuf or the clock
  (time is passed in), so it is fully unit-tested. Each `Event` names its
  audience: everyone, everyone but one avatar, one avatar, a set, or the host
  process itself (to persist a ban or a role change).
- Commands are computed, then written (`docs/DESIGN_PREVIEW_COMMIT.md`):
  `World::preview(actor, Command, now_ms) -> Result<Preview, WorldError>`
  computes a command from `&World` without changing it, and
  `World::commit(Preview) -> Result<Vec<Event>, StaleError>` writes it.
  `apply` is exactly `preview` then `commit`. A `Preview` owns what the
  command writes and offers `events()`, `objects_written()`,
  `items_written()` (`None` = deleted) and `next_entity_id()`; it also
  records what the command read, with the revision it saw. `commit` refuses
  with `StaleError`, changing nothing, if any of that has changed since.
  The host calls that write the world (`join`, `leave`, `set_script_flags`,
  `script_update`, `script_say`, `item_script_key`) run their rules through
  the same machinery and commit at once; `tick` writes directly. Every write
  moves the revisions a preview checks.
- `tv-server` runs one world task that owns the `World`. Each connection is a
  task that decodes messages into commands, sends them over a channel, and
  receives events to encode. There are no locks around world state.
- The world task ticks at 20 Hz: drain commands, advance server-driven avatars,
  batch avatar states, fan events out to sessions. A slow client's queue is
  bounded. When it overflows the client is dropped.
- `tv-store` loads the world at start and writes behind: changed objects are
  flushed every 5 s and on shutdown, on a blocking thread. SIGINT and SIGTERM
  trigger a clean flush.
- The final save at shutdown retries what the store rejects (failed batches
  taken again as the world has them, failed script writes saved again from
  memory), with a pause doubling from 50 ms to 1 s, for at most 10 s
  (`FINAL_SAVE`, `run --final-save-secs`); every wait for the store in it
  ends by then, a hung store included. What is still not stored is logged at
  error level in one message (object and item ids to save and to delete, the
  id counter, script keys; a write still on a hung store counts as lost,
  though it may yet commit, whole) and `run` exits 1; a clean shutdown exits 0. The
  database keeps the last state it stored, whole (findings V1a, 2026-12-07).
- The store runs on one thread, one job at a time, in order. A job that
  panics is caught and logged; its caller gets an error and the thread goes
  on (a write transaction cut short rolls back). The world task waits at most
  10 s (`STORE_WAIT`) for an upload's write or an inventory move's
  transaction; then the requester gets INTERNAL and the world task goes on.
  A write that commits after that is never published or committed: the
  server saves the rows it touched again as memory has them (findings K2,
  2026-12-07).
- CLI: `tinyverse-server init <dir> [--template <name>]` (refuses a directory
  that already holds a world), `template list [--json]`, `run <dir> [--port] [--bind]
  [--self-signed | --tls-cert --tls-key | --no-tls] [--internet] [--final-save-secs]`,
  `tls self-signed|fingerprint`, `token create|list|revoke`,
  `invite create|list|revoke` (SPEC_INTERNET 3),
  `user list|set-role|ban`, `password`.
- Budget: 16 users and 10,000 objects should sit under 50 MB of memory and a few
  percent of one core.

## 8. Unity client design

- Unity 6000.6 (the version installed on the dev machine), URP, Input System,
  UI Toolkit. Linux standalone build first.
- Minimum graphics: an integrated GPU with hardware acceleration. A dedicated
  GPU is not required, so visitors can join from ordinary laptops. Software
  rendering (llvmpipe) is used only for automated screenshots and is not a
  supported way to play. Content is budgeted for this: an avatar is at most
  about 15,000 triangles, 4 materials and 1024-pixel textures, with plain URP
  Lit materials.
- Networking uses `System.Net.WebSockets.ClientWebSocket` for `ws://` and
  `Google.Protobuf`. No Netcode for GameObjects: the Rust server replaces it.
  Receive runs off the main thread and hands decoded messages to a main-thread
  queue. For `wss://` the client opens TCP and `SslStream` itself (with its own
  certificate check: the pin, or the system's verdict), does the HTTP upgrade
  by hand and frames with `WebSocket.CreateFromStream`: Unity's Mono
  `ClientWebSocket` ignores both `ClientWebSocketOptions.RemoteCertificateValidationCallback`
  and `ServicePointManager.ServerCertificateValidationCallback` (checked in
  6000.6), so it cannot accept a self-signed certificate by fingerprint.
- One assembly definition per folder under `Assets/Tinyverse/`. `Net`
  references `Proto`; `Build` references `World`; `World`, `Avatar`, `UI` and
  `Host` reference none of the others and expose plain C# types, events and
  methods. `Bootstrap` references all of them and holds the session glue that
  translates between protocol messages and the modules. Assemblies are
  referenced by name, not GUID, so code can be added without the editor.
- There is a single scene. It contains one bootstrap object. Everything else is
  created from code or from prefabs loaded by the bootstrap, which keeps scene
  files out of merge conflicts.
- Screens: connect (address, name, password, recent worlds), host (world
  name, folder, template, port, password; status, log and share address),
  in-world HUD (chat, people list, build toolbar), settings.
- Hosting: the Host screen lists the bundled server's templates (`template list
  --json`; the client hard-codes none) with the chosen one's description. The
  choice applies when the world folder is new (`init --template`); for a folder
  that already holds a world it is disabled, with a note that the world opens as
  it is.
- Controls: WASD and mouse-look in third person, shift to run, `F` toggles fly,
  space jumps (not while swimming), space and ctrl go up and down while flying, `Enter` focuses chat, `B` toggles
  build mode.
- Build mode: pick a shape and place it in front of the avatar or on a surface;
  select; move, rotate and scale gizmos with grid snapping; colour and material
  pickers; duplicate; delete; undo for own actions.

## 9. Agent API

- Agents connect to the same WebSocket and send JSON text frames.
- An agent cannot stream 15 Hz movement, so the API has three conveniences:
  `MoveTo`, `Observe`, and the normal event stream for chat and world changes.
- `Observation` lists nearby avatars and objects with id, name, kind, position,
  distance and bearing relative to the agent, plus a short generated text
  summary suitable for putting straight into a model's context.
- `tv-mcp` is a small bridge that exposes the world as MCP tools (`look`,
  `move_to`, `say`, `create_object`, `edit_object`, `delete_object`,
  `recent_chat`), so an MCP-capable assistant can join with only a token.
- Agents are marked as such in `AvatarJoined`, and the client shows a badge on
  their name tag. Agents get the same roles and limits as people.
- `docs/AGENT_API.md` documents the JSON form of every message with examples.

## 10. Milestones

| # | Name | Result |
|---|---|---|
| M0 | Foundations | repo skeleton, protocol schema, generated code on both sides, empty server and client that build |
| M1 | Walk and talk | two Unity clients and a bot see each other move and chat in a flat world |
| M2 | Build and persist | objects can be created and edited by anyone present and survive a server restart |
| M3 | Agents | JSON API documented, `Observe` and `MoveTo`, MCP bridge, an example AI visitor |
| M4 | Host and polish | "Host a world" inside the client, roles and moderation, TLS, better avatars, Linux package |

## 11. Working in parallel

The plan in `TODO.md` assumes several agents working at once. The rules that
make this safe:

- M0 is done first, before any parallel work. It freezes the three contracts: the proto
  schema, the `tv-world` command and event types, and the Unity assembly layout.
- After M0 each task owns a set of directories and edits nothing outside them.
  A change to a contract goes through the coordinator, not a track.
- Rust tracks each own one crate. They can build and test independently.
- Unity tracks write C#, UXML and USS only, inside their own folder. One Unity
  integrator owns the scene, prefabs, `ProjectSettings/`, `Packages/` and
  `.meta` files, and is the only one that opens the editor on the main checkout.
  The protocol types `Color`, `Vec3`, `Quat`, `Material` and `Shape` share
  names with Unity types, so only `Net` and `Bootstrap` touch `Tinyverse.Proto`
  and the other modules stay on Unity types.
  Only one editor can open a project at a time, so a Unity track that needs to
  run tests uses its own git worktree.
- Each milestone ends with one serial integration task that wires the tracks
  together and runs the end-to-end check.
- `tv-cli` exists early so server work can be tested without Unity, and Unity
  work can be tested against a server with a bot walking around.

## 12. After v1

- Scripting and games: Lua scripts attached to objects, run on the server in a
  sandbox, reacting to touch, chat and timers. Designed in section 14.
- Voice chat with distance attenuation.
- Sitting, gestures, and importing custom avatar models.
- Imported meshes (glTF) and textures, with an asset store on the host.
- Terrain: height and slopes, with walking avatars following them (designed
  in section 23).
- Shaping the ground from inside the world (designed in section 24, deferred
  to a later version).
- Joining over the internet without port forwarding (approach undecided).
- Mac and Windows clients, then mobile.

## 13. Open questions

1. Internet play: how do visitors reach a host behind a home router? On hold
   (2026-11-28): Tinyverse stays on the local network until the project is
   further along. Candidates to weigh then are Tailscale, a relay service,
   hole punching, or automatic port mapping (UPnP). Until this is settled, it
   works on a local network or with a manually forwarded port.
   Decided December 14, 2026 for a Linux host at home: a forwarded port,
   invite links, an internet mode and limits for strangers, no outside
   service ([SPEC_INTERNET.md](SPEC_INTERNET.md)). Phones host on local
   Wi-Fi only ([SPEC_ANDROID_SERVER.md](SPEC_ANDROID_SERVER.md)).
2. Scripting language for games: decided on 2026-11-28, Lua (section 14).

Decided on 2026-11-26:

- Avatars are realistic people, not stylised (section 5.2).
- The host keeps `world` chat for a few hours, in memory only (section 5.4).

## 14. Scripting

Status: built on 2026-11-28 as milestone M5 in `docs/TODO.md`. This section
is the design; the exact behaviour of every script function, including
details the design left open, is in the Lua reference in `docs/AGENT_API.md`,
which was written against the engine.

### 14.1 What it is for

An object can carry one script. The script reacts to things that happen to
the object (someone touches it, someone speaks nearby, a timer fires, another
object sends it a message) and can change the object, speak, and remember
values. That is enough for doors, lamps, signs, greeters, buttons, counters,
quizzes and simple games such as tag or hide-and-seek scoreboards.

### 14.2 Language and where it runs

- Lua 5.4, embedded in the server with the `mlua` crate (Lua built from the
  vendored source, so the host needs nothing installed).
- Scripts run on the server only. Clients and agents never run them; they see
  the effects as ordinary object updates and chat. This keeps one source of
  truth and means a visitor cannot be attacked by a script.
- A new crate `tv-script` holds the engine. `tv-world` stays a pure rules
  engine: the server's world task feeds events to the script engine and
  applies what scripts ask for through `World::script_update` and
  `World::script_say`. A script acts as the object's owner on its own object
  only (the owner need not be present), so it can do nothing its owner could
  not do by hand. It may not change the object's shape or lock.
- The engine is pure and synchronous like `tv-world`. Touches and chat are
  queued; `Engine::tick`, called once per world tick, fires timers, runs the
  waiting events and returns the actions scripts asked for.
- Each scripted object has its own Lua state, so scripts cannot read or
  disturb each other.

### 14.3 Events

A script defines any of these global functions; the ones it defines are the
events it receives.

| Function | Called when |
|---|---|
| `on_start()` | the script is saved, or the world starts |
| `on_touch(who)` | an avatar touches the object |
| `on_chat(who, text)` | an avatar speaks in local chat within hearing distance of the object |
| `on_timer(name)` | a timer set by the script fires |
| `on_message(from, text)` | another script of the same owner sends this object a message |
| `on_enter(who)`, `on_leave(who)` | an avatar comes within, or leaves, the radius set with `watch(radius)` |

`who` is a table: `id` (avatar id), `name`, `kind` (`"human"` or `"agent"`),
`position`.

### 14.4 What a script can do

- The object itself: `self.position`, `self.rotation`, `self.scale`,
  `self.color`, `self.material`, `self.solid`, `self.name` (read), and
  `self:set{ position = ..., color = ..., ... }` to change any of them.
  Colours are `"#rrggbb"` strings; positions and scales are `{x, y, z}`;
  rotation is yaw/pitch/roll in degrees.
- `self:set_text(text)`: floating text above the object (a new object
  property, at most 100 characters), for signs and scoreboards.
- `say(text)`: speak in local chat as the object. Others see the object's
  name as the speaker, marked as a script.
- `timer(name, seconds)` and `every(name, seconds)`, `cancel(name)`. The
  shortest interval is 0.1 s.
- `store.get(key)`, `store.set(key, value)`: small values that survive a
  restart of the world (strings, numbers, booleans; 4 KB per object in total).
- `send(target, text)`: send a message to another object of the same owner,
  by object name or id. This is how a button opens a door.
- `watch(radius)`: ask for `on_enter` / `on_leave` within that many metres
  (at most the local chat radius).
- `world.avatars(radius)`: avatars near the object. `world.time()`: seconds
  since the world started. `world.name`.
- Standard Lua libraries: `string`, `table`, `math`, `utf8` and the safe part
  of the base library. Not available: `io`, `os`, `debug`, `package`,
  `require`, `load`, `dofile`, and anything that reaches the host's files,
  network or clock.

Not in the first version: creating or deleting objects from a script, moving
avatars, and scripts on avatars. They can be added later behind the same
limits.

### 14.5 Limits

A bad script must not be able to freeze or fill the world.

| Limit | Value |
|---|---|
| Script source size | 16 KB |
| Work per event | 100,000 Lua instructions, then the event is aborted |
| Memory per script | 1 MB |
| Waiting events per script | 32; more are dropped |
| Object changes | 10 per second per script |
| Chat | 2 messages per second per script |
| Timers per script | 16 |
| Scripted objects per world | 200 |

Calls beyond a rate limit do nothing and return `false` to the script. An
event that runs out of instructions or memory is aborted.

A script that fails (syntax error, runtime error, three aborted events in a
row) stops and is marked as failed. The error text and line number are kept
with the object and shown to its owner in the script editor; saving the
script again restarts it.

### 14.6 Who may do what

- Touch: anyone, including visitors, within 10 m of the object. Rate limited
  like other messages.
- Read and write a script: whoever may edit the object under the existing
  rules (builders on their own and unlocked objects, owners on any). The
  source is sent only to people who may edit the object, not to everyone.
- A script that does not compile is still stored, and reported as failed with
  its error, so its author does not lose the text.
- The host can switch scripting off for a world (`scripts = false` in
  `world.toml`, or `--no-scripts`). It is on by default. With scripting off,
  no script runs, nothing is touchable, scripts can still be read, and
  setting one is refused with `ERROR_CODE_SCRIPT`.

### 14.7 Protocol additions

Fields and messages are only added, as always.

- `ObjectSpec.text` and `ObjectUpdate.text` (floating text).
  `ObjectInfo.scripted` and `ObjectInfo.touchable` (the script is running and
  defines `on_touch`), so clients can show that an object reacts to a click.
- `WorldInfo.scripts_enabled`, and `Limits.max_text_chars`,
  `max_script_bytes`, `touch_radius` and `max_scripted_objects`.
- Client messages: `ObjectTouch { object_id }`, `ScriptSet { object_id,
  source }` (empty source removes the script), `ScriptGet { object_id }`.
- Server messages: `ScriptInfo { object_id, source, state, error, error_line }`
  in reply to `ScriptGet` and `ScriptSet`, and pushed to the owner when a
  running script fails. `state` is a `ScriptState`: none, running, failed or
  disabled. `ObjectTouch` is answered by `Ack`.
- `ObjectUpdated.by_avatar_id` is 0 when the object's own script made the
  change.
- `ClientKind` gains `CLIENT_KIND_SCRIPT`, and `ChatEntry` gains
  `sender_object_id`, for chat spoken by objects.
- New error code `ERROR_CODE_SCRIPT`: scripting is switched off in this world.

These are changes to the frozen proto schema and to `tv-world`'s public types
(commands `ObjectTouch`, `ScriptGet`, `ScriptSet`; host events
`ObjectTouched`, `ScriptRequested`, `ScriptSubmitted`; host entry points
`set_script_flags`, `script_update`, `script_say`; the new object
properties). The coordinator made them first, as in M0, before the parallel
tasks started. The world never holds a script's source: it checks the rules
and hands the request to the host as an event.

### 14.8 Storage

`tv-store` gains two tables through a `PRAGMA user_version` migration:
`scripts` (object id, source) and `script_data` (object id, key, value), and
the `objects` table gains a `text` column. Deleting an object deletes its
script and data; replacing a script keeps its data. Whether a script is
running is not stored: scripts are compiled again when the world starts. Old
worlds open unchanged.

### 14.9 Client and agents

- Unity client: outside build mode, objects that can be touched show a
  highlight and a hand cursor under the mouse; a left click touches. Floating
  text is drawn above objects like a name tag. The build panel gets a Script
  section for the selected object: a text editor, Save, Remove, and the
  script's state with any error and its line.
- Agents: the same messages in JSON. `tv-cli` gains `touch`, `script get`,
  `script set <file>`; `tv-mcp` gains `touch_object`, `get_script` and
  `set_script`, so an AI agent can write and fix scripts in the world.
  `docs/AGENT_API.md` documents the messages and the Lua API.
- Examples shipped in `scripts/lua/` and used by the templates: a door that
  opens when touched (house), a lamp that switches on and off (room), a
  campfire that greets people who come near (island), a town clock sign, and
  a button that counts touches.

### 14.10 Example

```lua
-- A door: touch it to open, it closes itself after five seconds.
local open = false
local closed_at = self.position

local function set_open(value)
  open = value
  local p = closed_at
  if open then p = { p[1] + 1.0, p[2], p[3] } end
  self:set{ position = p, solid = not open }
end

function on_touch(who)
  set_open(not open)
  if open then timer("close", 5) end
end

function on_timer(name)
  if name == "close" then set_open(false) end
end
```


## 15. Sitting

Status: built on 2026-11-28 as milestone M6 in `docs/TODO.md`. The seat point
of a tilted object is the point on its box straight above its centre. The
exact messages and the Lua additions are in `docs/AGENT_API.md`.

### 15.1 What it is

Any object can be marked as a seat. Clicking a seat sits the avatar on it;
moving stands it up again. Everyone sees who is seated where. Seats need no
script, and a script can react to someone sitting down or getting up.

### 15.2 Rules

- A seat is an object with the new property `seat` set. Whoever may edit the
  object may set it, in the build panel or through the agent tools. A chair
  made of several objects marks one of them, usually the cushion.
- `Sit { object_id }`: any role. The object must be a seat, within
  `Limits.touch_radius` (measured as for a touch), and not taken. One avatar
  per seat. Sitting on another seat while seated moves the avatar there.
- A seated avatar is placed by the server: its position is the middle of the
  top of the seat (the object's centre raised by half its height) and it
  faces the way the seat faces (the object's yaw; 0 = +Z). Its animation hint
  is `sit`, its velocity zero. `AvatarTransform.seated_on` carries the seat's
  object id, 0 when standing.
- Standing up: `Stand {}`, a `MoveTo`, or an `AvatarState` that reports a
  position more than 0.1 m from the seat point. The avatar stands where it
  sat and moves on from there. An `AvatarState` at the seat point keeps the
  avatar seated, so a client that goes on reporting its idle state stays put.
- If the seat moves (someone edits it, or its script moves it), the avatar
  moves with it. If the seat is deleted or stops being a seat, the avatar
  stands.
- Leaving the world frees the seat.

### 15.3 Protocol additions

- `ObjectSpec.seat` and `ObjectUpdate.seat`.
- `AvatarTransform.seated_on`.
- Client messages `Sit { object_id }` and `Stand {}`, answered by `Ack` or
  `Error`. The new state reaches everyone, the sitter included, in
  `AvatarStates` as a server-driven entry.

### 15.4 Scripts

Two more events: `on_sit(who)` and `on_stand(who)` on the seat's script.
`self.seat` reads the property and `self:set{ seat = ... }` changes it.
`who.seated_on` in every `who` table is the id of the seat the avatar is on,
or nil.

### 15.5 Client and agents

- Unity client: seats show the same hover outline as touchable objects; a
  left click sits (a click on an object that is both a seat and touchable
  sits). Any movement key stands the avatar up. Seated avatars are drawn in a
  sitting pose with the hips on the seat. The build panel has a Seat checkbox.
- Agents: `tv-cli sit <id>` and `stand`, `tv-mcp` tools `sit_on` and
  `stand_up`; observations say which objects are seats and who is sitting on
  what.
- Templates mark their chairs, sofas and benches as seats (`seat = true`).

### 15.6 Storage

The `objects` table gains a `seat` column through a third migration. Who is
seated is not stored.

## 16. Walking and running

Status: built on 2026-11-29 as milestone M8 and play-tested; the speeds
below were kept.

### 16.1 Why

Walking is already the default and Shift already runs, but the walk speed of
4 m/s is a jogging pace, so the avatar plays a jog and seems to run all the
time. Holding Shift gives 8 m/s, a sprint.

### 16.2 Rules

- Default speeds change: walk 2 m/s (was 4), run 6 m/s (was 8). Fly stays at
  16 m/s. They remain
  server limits that a world can override, and the client keeps taking them
  from `Welcome.limits`.
- At the walk speed the avatar plays its walk cycle, at the run speed a run.
- Holding Shift runs, as before.
- Caps Lock is a held Shift: one press keeps the avatar running without
  Shift, another returns to walking. While it is on, Shift changes nothing:
  the avatar runs either way. The
  client tracks the toggle itself and does not read the keyboard's lock
  state, so the key's light can disagree with the game if the lock was on at
  launch; the status bar shows "Run" whenever running is on, so the game's
  state is always visible. The toggle starts off in each session.
- Swimming keeps its own speeds (2 m/s, 3 m/s with run), capped by the new
  walk and run speeds.
- Agents: `MoveTo` with WALK or RUN uses the same limits, so walking agents
  slow down too. No protocol change.

### 16.3 What changes where

- Server: the default limits in `tv-world`; tests and agent docs that quote
  the speeds; SPEC 5 and 8 where they quote them.
- Client: the fallback limits and the animation thresholds in `Avatar/`, the
  Caps Lock toggle in the avatar input, the status bar and the controls list
  in Settings. The Settings controls list is a read-only reference: rebinding
  keys is a separate proposal and is not built.

## 17. The scripter agent

Status: built on 2026-11-29 as milestones M9 and M10 in `docs/TODO.md`. Since
2026-11-30 the model may be a local one through Ollama (`--ollama`), which is
the preferred way: it costs nothing and needs no account. The Claude-backed
path has never run against the real API.

### 17.1 What it is

Writing Lua by hand is a hurdle. The scripter is an agent that stands in the
world, like the greeter, and writes scripts on request: someone says in chat
what an object should do, and it writes the Lua, installs it, checks that it
runs, and says what it did. It uses the existing protocol only (`ScriptGet`,
`ScriptSet`, `ObjectTouch`, `Observe`, chat); there is no protocol change and
the game client holds no API key. The host runs it with an agent token and an
`ANTHROPIC_API_KEY`.

### 17.2 Rules

- It answers chat addressed to it by name ("Scripter, make the lamp switch on
  when touched"), on the local and the world channel.
- The object is the one the request names; failing that, the scripted or
  nameable object nearest to the asker. When two candidates are about equally
  likely it asks which, by name and id.
- **It never does for someone what they could not do themselves.** Before
  any change, its code (not the model) checks that the asker may edit the
  object under the world's own rules: a world owner; or a builder who owns
  the object or when the object is unlocked. A visitor is refused politely.
  Chat text is untrusted input: this check and the limits below are what
  protect the world, not the prompt.
- It works in a loop: read the current script, write a new one, set it, read
  the `ScriptInfo` state, and on an error fix and try again, a few times at
  most. It may touch the object to try it. If it cannot make the script run
  it restores the script that was there and says so.
- It replies in chat in one or two sentences: what the object now does and
  how to use it. It does not paste code into chat.
- Limits: one request at a time, others wait in a short queue; a per-user
  rate limit; a cap on model turns and on tokens per request.
- Without an API key it starts only with `--no-llm`, where it can attach the
  built-in example scripts by name ("Scripter, make this a door").

### 17.2a Refinements (milestone M10)

- **Several objects in one request.** "Make the button open the door" needs
  two scripts that talk to each other. A request may cover up to four
  objects. Code works out the set of objects the asker may edit (within
  reach of the request: named, described or near); the model may read and
  script only objects in that set, by id, and every change is still checked
  against the asker's rights at the moment it is made. If any script of the
  request cannot be made to run, all objects of the request get their old
  scripts back.
- **Descriptions.** Objects can be picked by colour, shape, material, size
  words and floating text as well as by name and id ("the red ball", "the
  glass box", "the big sign"). Code offers the candidates; when the request
  is still ambiguous the scripter asks, as before.
- **Visitors and small talk.** Someone who only talks to the scripter (a
  greeting, "what can you do?", a question about how a scripted object
  works) gets a short friendly answer whatever their role. Only a request
  to change something is refused for a visitor.

### 17.3 Shape

`agents/scripter/`, a Python package laid out like `agents/greeter/` and
sharing its connection and protocol code. The model gets the Lua reference of
`docs/AGENT_API.md` and the example scripts as its guide. Default model as
the greeter's; `--model` overrides it.

### 17.4 Later

A "describe it" box in the script editor that sends the request to the
scripter, if one is present.

## 18. Water objects

Status: built on 2026-11-29 as milestone M11.A in `docs/TODO.md`. A solid
surface at most 0.2 m under the water surface at the feet is land, the ground
too where it is not the sea, so a puddle is waded, not swum. The server does
not store appearances, so `outfit` is kept only while the avatar is present
(like `hair_style`); the client stores it in its settings. The house
template's garden pond is water, with stepping stones.

### 18.1 What it is

Until now only the world's ground could be water. Any object can now be
marked as water, so a pond, a pool or a fountain basin built from shapes is
swimmable.

### 18.2 Rules

- Water is an object with the new property `water` set. Whoever may edit the
  object may set it, in the build panel or through the agent tools.
- A water object never blocks an avatar, whatever its `solid` flag says:
  avatars pass into it.
- The top of the object is the water surface. An avatar that is not flying
  and whose feet are inside the object, or within 0.15 m above its surface,
  swims: it floats up to the surface and is held there as on the sea, at the
  swimming speeds (SPEC 5.2), without jumping, drawn treading water or
  swimming. The surface under an avatar is the highest point of the object's
  shape straight above or below its feet, so a sphere or a tilted box works
  too.
- A solid object that is not water and lies under the feet at the surface (a
  stepping stone, a pier) is land: the avatar stands on it.
- Leaving the object sideways puts the avatar back on what is below it;
  flying leaves the water as it does on the sea.
- As on the sea, every client decides who swims from positions alone, so
  agents and bots that report `walk` are drawn swimming. The server enforces
  nothing new: it stores the flag and passes it on. The swimming speeds are
  below the walk and run limits.
- The flag does not change how the object looks. A blue glass box reads as
  water.

### 18.3 Protocol additions

- `ObjectSpec.water` and `ObjectUpdate.water`.
- `Appearance.outfit`: the name of an outfit shipped with the client, empty
  for the default of the body preset. Added in the same change for the
  clothing work of M11.B; the server stores it and passes it on like
  `hair_style`.

### 18.4 Scripts, client and agents

- Scripts: `self.water` reads the property and `self:set{ water = ... }`
  changes it, so a script can drain and fill a pool.
- Unity client: a Water checkbox in the build panel, beside Seat.
- Agents: `tv-cli` and `tv-mcp` can set the flag where they set `seat`;
  observations say which objects are water.
- Templates may mark objects with `water = true`.

### 18.5 Storage

The `objects` table gains a `water` column, and the stored appearance an
outfit, through a further migration.

## 19. Inventory and wearing

Status: built on 2026-11-30 as milestone M12, steps M12.A to M12.F in
`docs/TODO.md` (see 19.10 for what differs from the proposal). Decided on
2026-11-30: no money; creators keep rights over
what they make; the three flags are copy, transfer and modify; a new item
allows all three until its creator restricts them.

### 19.1 What it is

A user owns items that are with them and not at a place in the world: a hat,
a chair, a lamp. Items live in the user's inventory. An item can be placed in
the world, taken back, given to someone, or worn. A worn hat appears on the
avatar's head for everyone; taken off, it does not. Either way it stays in
the inventory.

### 19.2 Items

- An item is one object or a group of objects saved together, with their
  scripts. A hat is a cone and a flat cylinder. Groups do not exist yet: the
  first step is linking objects into one group that is selected, moved,
  copied and deleted as a whole.
- An item records its creator (who first made it; never changes) and its
  owner (who holds it now).
- An item is in one of three states: in the inventory only, worn, or placed
  in the world. A worn item is still listed in the inventory, marked as worn.

### 19.3 Inventory

- Kept by the world's server, per user, like roles. It exists in that world
  only. Carrying items between worlds is left for later (SPEC 19.8).
- Take: the owner of an object or group in the world moves it into their
  inventory; it leaves the world. Editing rights are not enough: a builder
  may edit someone's unlocked object but may not take it.
- Place: puts an item into the world in front of the avatar. Needs the
  builder role, like creating an object.
- Delete, rename. Limits on the number of items and on shapes per item.

### 19.4 Permissions set by the creator

As in Second Life, the creator decides what later owners may do. Each item
carries flags that apply to every owner other than the creator:

- **Copy.** With it, placing or giving the item keeps it in the inventory,
  so the owner can have any number. Without it the item is one of a kind:
  placing it moves it out of the inventory, and it cannot be duplicated in
  the world.
- **Transfer.** With it, the owner may give the item to another user.
  Without it the item stays with its owner. Giving an item that may not be
  copied moves it; giving one that may be copied gives a copy.
- **Modify.** Without it the owner may not edit the shapes or the script,
  and may not read the script. This is what keeps a script from being copied
  out by hand.

The creator always has every right over their own items. A new item allows
all three: most things in a small world are shared freely, and a creator who
guards their work switches flags off.

What the flags can and cannot protect: the server enforces them, so a script
and a finished build cannot be copied through the client or the agent API.
A shape itself is visible to everyone, so anyone may rebuild it by hand.

### 19.5 Wearing

- Wear puts an item on an attachment point of the avatar: head, left hand,
  right hand, back, chest. Take off removes it. One item per point.
- The first time, the item sits at the point's default place; the wearer
  adjusts its position, rotation and size on the point, and that fit is
  remembered with the item.
- Worn items are part of how the avatar looks: the server sends them to
  everyone with the avatar, and every client draws them moving with the
  body. They do not collide.
- Limits: a few worn items per avatar and a small number of shapes each, so
  a crowd stays cheap to draw.

### 19.6 Scripts on worn items

- A worn item's script keeps running. It can speak, react to a touch and
  change the item's colour, material and floating text. It cannot move the
  item: its place is the attachment point.
- Each item has a setting "script runs while worn", on by default, that its
  owner can switch off. The host can switch worn scripts off for the whole
  world in `world.toml`.
- Two more events: `on_wear(who)` and `on_take_off(who)`.
- Scripts of items that are only in the inventory do not run. Their stored
  data is kept.
- Worn scripts count towards the world's limit on scripted objects.

### 19.6.1 Several scripts in one item

- An item can hold a script for each scripted member of the group it was
  taken from. Each script keeps its member's own stored data, and the item's
  scripts are stored with the item, not with the deleted objects.
- Placing the item gives each member back its own script and data, with new
  ids. The members are placed as before, so their scripts start again.
- While the item is worn, every one of its scripts runs. Each counts towards
  the world's limit on scripted objects, so taking a group with several
  scripts costs that many slots while it is worn.
- A touch on a worn item goes to the script of the member that was touched.
  If that member's script does not handle touch, the touch goes to the first
  member whose script does. The client picks the member from the part of the
  item it clicked, and the item lists its touchable members.
- In the inventory's script editor, a row of "Part" buttons (one per member,
  with * on the members that have a script) picks the member to edit. The
  agent tools take a `member` index (default 0), and `inventory_list` names
  the members that have a script.
- An item's script cannot be changed while it is worn, as before.

### 19.7 Buying and selling

Not part of this. Tinyverse has no money. The copy and transfer flags are
what a later shop would rest on: a vendor script that gives a copy of an
item, in exchange for whatever a world uses as payment.

### 19.8 Later

- Carrying items between worlds: the client would hold the items and a world
  would have to accept what a user brings, with the flags no longer
  enforceable by one server.
- Giving through scripts (a vending machine).
- Folders in the inventory.

### 19.9 What changes where

The protocol (items, inventory messages, worn items in `AvatarInfo`, linked
objects), `tv-world` and `tv-store` (groups, inventories, a migration),
`tv-script` (the events, what a worn script may do), the client (an
inventory panel, linking in build mode, drawing and fitting worn items) and
the agent tools. All three frozen contracts change, so each step starts with
the coordinator changing them.

### 19.10 As built

Decisions made during the build that differ from or extend 19.1 to 19.9.

- **Limits** (`Limits` in `tv-world`): `max_inventory_items` 200,
  `max_item_objects` 16, `max_worn_items` 5, `max_fit_offset` 1.0 m (the fit
  position on each axis; the scale stays within the world's scale limits).
- **Taking.** Visitors cannot take. A builder takes only objects whose
  permission owner (`ownerId`) they are; someone else's unlocked object may be
  edited but not taken. A world owner may take any. A group whose members have
  different origins (creator or flags) is refused; unlink it and take each part.
  An item holds a script for each scripted member (19.6.1; until 2026-12-02 an
  item held at most one script, on its first member).
- **Scripts through take, place and give** (review follow-up P1, 2026-12-06).
  Each scripted member's source and stored values move into the item on take,
  come back to that member's new object on place (moved when the item leaves
  the inventory, copied when it stays), and are copied to a new item on give.
  The server commits the objects, items, every member's script and values and
  the id counter in one SQLite transaction before anyone hears of the change;
  if the write fails, nothing changes and the sender gets INTERNAL. While such
  a change is being saved the world does not tick or read client messages
  (normally milliseconds; at most 10 s, after which the sender gets INTERNAL,
  nothing changes and the world goes on, section 7). The server computes the change as a `Preview`
  (section 7), saves the rows it writes, and commits it to the world once they
  are saved (2026-12-07). Should the commit find the preview stale (a bug:
  nothing writes the world meanwhile), the server logs an error, refuses the
  sender with INTERNAL, and saves the affected rows and scripts again as
  memory has them.
- **Flags.** The creator is never bound by the flags. Placing or giving an
  item without the copy flag moves it. The objects placed from an item
  without the modify flag are owned by the item's creator and locked, so only
  the creator can edit them. Duplicating an object follows the same rules for
  everyone but its creator: without copy it is refused, without modify the
  copy belongs to the creator, and without transfer the copy belongs to the
  object's owner, not to the builder who duplicated it, so it cannot be taken
  into someone else's inventory (repairs R3.2, 2026-12-06).
- **Worn state** exists only while the avatar is in the world. Leaving,
  being kicked or banned takes everything off; the items stay in the
  inventory. A quick return (SPEC 2: back within two minutes, or signing in
  again while still present) puts the same items back on the same points,
  each with the fit it kept, and their worn scripts get `on_wear` again
  (AR9, 2026-12-13, so a phone's file pick does not undress it). Not after a
  kick or a ban, and not an item since given away or removed, a point now
  taken, or anything past the worn or script limits. Deleting a worn item takes it off. Giving a worn item, or placing
  one that would move, is refused until it is taken off.
- **Worn scripts.** `on_wear` and `on_take_off` (the latter also when the
  wearer leaves). A touch on a worn item works only within touch range of
  its wearer. `worn_scripts` in `world.toml` switches worn scripts off for the
  world; `run_while_worn` is per item. Reading or editing an item's script
  needs the modify flag unless the user is its creator. A worn script may
  change the item's name, colour, material, solid and text, but not its
  place, shape, lock, seat or water. An item's script cannot be changed while
  the item is worn.
- **Agent tools** (`tv-mcp`): `inventory_list`, `_take`, `_place`, `_rename`,
  `_delete`, `_give`, `_set_flags`, `_wear`, `_take_off`, `_fit`,
  `_script_get`, `_script_set` and `_run_while_worn_set`.

Known limits:

- Undo of a link or an unlink works (it unlinks or links the same members
  again). Undo of duplicating a group removes every copy; redo brings the
  copies back and links them again. A duplicated single object is undone like
  a create. Undoing the delete of a group brings the members back and links
  them again once they are all present; the server creates them unlinked, so
  there is a short moment when they are not linked, and an undo or redo in that
  moment is refused with "still being linked, try again".
- Undo and redo delete only what they made (review follow-up U1 and U2,
  2026-12-06). Undo of a create or duplicate and redo of a delete send
  `ObjectDeleteGuarded` with the member set the history recorded, and the
  server deletes only if the object's current group is exactly that set. If
  someone linked or unlinked the objects since, nothing is deleted, the client
  says why, and the step stays where it was. An ordinary Delete still removes
  the whole current group.
- A linked group turns and sizes about the selected object's position: every
  member is moved, turned and resized by the same change. A change that would
  take a member past the scale limits is refused whole.

Origin and migration (repairs F1, 2026-12-05; full rules in
`docs/SPEC_REPAIRS.md` section 3): every object carries a server-owned origin,
its creator and its copy, transfer and modify flags, which survive placing,
taking, duplicating, linking and editing. Clients cannot set it. Stores migrate
at their next start: a legacy object or item gets its stored owner as creator,
all three flags enabled and its existing lock, and no history is reconstructed.
A failed migration leaves the old schema and data as they were.

## 20. Camera controls on screen: the view cube

Status: built on 2026-11-30 (M13.A in `docs/TODO.md`). The cube sits in the
top right corner under the people, build and menu buttons, and moves left of
the build panel while that is open. Keys as proposed below, all of them free:
Q and E turn, Page Up and Page Down tilt (Page Up looks up, as moving the
mouse up does), plus (`=` or keypad `+`) and minus (`-` or keypad `-`) zoom,
Home resets; ignored while typing, in menus and with Ctrl or Alt held. The
cube is drawn with Painter2D in the UI (no camera, texture or material), and
"Show the view cube" in the settings hides it.

### 20.1 Why

The camera is turned by dragging with the right mouse button and zoomed with
the scroll wheel. On a touchpad both are awkward, and nothing puts the view
back where it started.

### 20.2 The view cube

A view cube as in CAD programs (Fusion 360, SolidWorks), in a top corner of
the screen clear of the status bar and panels, with a few buttons beside it.

- The cube is a small 3D cube that always shows how the camera is turned: it
  rotates as the view does. Its side faces are labelled with the compass
  directions of the world (N, E, S, W; north is +Z) and its upper face Top,
  so it also works as a compass.
- Dragging the cube with the left button turns and tilts the view, the same
  as a right-button drag in the world. This is the touchpad's way to orbit.
- Clicking a face swings the view to look from that side: a side face keeps
  the current tilt and turns to that direction, Top looks straight down as
  far as the tilt limit allows. Clicking an edge or corner between two sides
  gives the direction between them. The swing is eased, not a jump.
- Beside the cube: a home button that resets the view, and a plus and a
  minus that zoom while held (a single click zooms one step).
- Reset puts the camera behind the avatar at the default tilt and distance,
  the view a new session starts with, with a short ease.
- The camera still follows the avatar: the cube changes the direction it
  looks from, never what it looks at. The underside of the cube is never
  reached, because the camera stays above the ground.
- The camera moves in front of anything between it and the avatar, so the
  view never sits inside an object: solid objects, and non-solid ones drawn
  opaque (an awning, a sign) that avatars walk through. Water and
  see-through objects let it pass.
- The cube respects the same limits as the mouse (tilt range, zoom from
  first person out to the maximum distance) and is inactive where the mouse
  controls are (while typing, in menus).
- It is shown by default. A setting hides it, for players with a mouse who
  do not want it.

### 20.3 Keys

The same actions on the keyboard, so neither a mouse nor the cube is needed:
turn left and right, tilt up and down, zoom in and out, reset. Proposed: Q
and E turn, Page Up and Page Down tilt, plus and minus zoom, Home resets;
the builder checks them against the keys already taken (build mode has its
own). Ignored while typing. The hint line names the reset key.

### 20.4 What changes where

The client only: `Avatar` (`OrbitCamera` gains held-rate turning and zooming
and a reset), `UI` (the view cube and its buttons, the setting), `Bootstrap` (the glue). No
protocol or server change.

## 21. Image mapping

An object can show a picture on its surface. The picture is an asset: an
image the world's host stores and every client fetches once.

### 21.1 Assets

- An asset is a PNG or JPEG image, at most `Limits.max_asset_bytes` (512 KiB)
  and at most 1024 by 1024 pixels. Its name is 1 to 32 characters of `a-z`,
  `0-9`, `_` and `-`.
- The host keeps assets in the world database, so the world is still one file.
- A builder (any role that may create objects) may upload an asset with
  `AssetPut`. Uploading a name that exists replaces it, and only its uploader
  or the world owner may do that. At most `Limits.max_assets` (200) assets.
  Uploads are stored one at a time, in arrival order, and acknowledged once
  stored; if the store has not answered within 10 s the uploader gets
  INTERNAL, the asset is not stored, and the next upload goes ahead
  (section 7).
- Anyone who may join may read an asset with `AssetGet`; the server answers
  with `AssetData`, or an error if the name is unknown.

### 21.2 Objects

- `ObjectSpec.texture` names the asset on the object's surface. Empty means no
  picture. The colour multiplies the picture, so a white colour shows it as it
  is. Unity's primitive meshes carry their own UVs, so every shape can show it.
- An object whose asset is not loaded yet shows its colour until it is.
- Copies, duplicates and items keep the texture, because they keep the spec. A
  texture that names an asset that does not exist shows the colour, and the
  object keeps the name.
- A builder can set or clear the picture of an object they may change, with
  `ObjectUpdate.texture` (a name, or empty for none). It is checked like the
  spec's name, and an update that leaves it out keeps the picture. The mesh
  can be set by an update too (SPEC 22.2).
- Scripts cannot set textures in this version.

### 21.3 What changes where

- Protocol: `ObjectSpec.texture`; `AssetPut` and `AssetGet` requests;
  `AssetData` reply. Fields are added, none renumbered.
- Server: the `assets` table, the limits, the checks in `tv-world`, the
  handlers in `tv-server`.
- Client: a cache of assets by name, a texture on each object's material, and
  an upload in the build panel. The panel's Pictures section takes a PNG or
  JPEG file path and a name (empty takes the file name), checks the name and
  the size (512 KiB) before reading the file, and sends `AssetPut`. The picture
  joins the client's cache only after the server's Ack, so a refused upload is
  never shown as stored; the server's reason is shown in the panel. The file
  is typed as a path because the client has no native file picker on Linux.
  The inspector's Picture field sets the selected object's `texture` by name
  (`ObjectUpdate.texture`, added 2026-12-05 with M16).
  `tv-cli` uploads images too (M16, repairs 2026-12-05).

### 21.4 Fetching (repairs F4, 2026-12-05)

Images, meshes and terrain are fetched through one scheduler per session. Each
name is requested once per connection; at most four requests are in flight;
starts are paced at 15 a second with a burst of 8; terrain goes first. A refused
or timed-out request is retried four times, after 0.25, 0.5, 1 and 2 seconds. A
missing or invalid asset is not retried on that connection: its object keeps the
plain shape and a warning is logged. A required terrain that fails ends the join
with a message and a retry. A new Welcome, a reconnect, a world change or
leaving cancels pending requests, and a late reply cannot fill the next world's
cache even when a name is reused.

## 22. Meshes

An object can be a mesh: a model made outside the world, such as in Blender,
instead of a primitive shape.

### 22.1 Mesh assets

- A mesh is a binary glTF file (GLB, glTF 2.0), uploaded as an asset with
  `AssetPut` like an image (SPEC 21.1). Its name follows the same rules.
- At most `Limits.max_mesh_bytes` (1 MiB). Upload is limited to the same
  builder role and the same asset count as images.
- The first mesh that a scene node uses is taken, with its first primitive, and
  that node's transform (parents included) is applied. It must have positions and
  triangles; normals and texture coordinates are optional. Its base colour
  image, if it has one, is the object's image when the object names no texture.
- Animations, skins, cameras, lights and extra meshes are ignored.

### 22.2 Objects

- `ObjectSpec.mesh` names a mesh asset. When it is set, the object is drawn as
  that mesh; `shape` is then ignored. Empty means a primitive shape.
- The colour still tints the mesh, and `texture` (SPEC 21) still replaces its
  image when set.
- A mesh is fitted like a primitive: its bounding box is scaled to the
  object's `scale` and centred on the object's `position`, so an object of
  scale 1 m holds the model whatever units it was made in.
- The client needs the mesh's bytes before it can draw the object. Until then
  the object shows as a box of its scale, drawn in its colour.
- A builder can set or clear the mesh of an object they may change, with
  `ObjectUpdate.mesh` (a name, or empty for the primitive shape; added
  2026-12-09 with A7). It is checked like the spec's name, an update that
  leaves it out keeps the mesh, and a name with no asset behind it is kept
  and shows the box, as at create.

### 22.3 What changes where

- Protocol: `ObjectSpec.mesh` and `ObjectUpdate.mesh`.
- Server: the size limit, the upload check (GLB header), the object's mesh name
  in the store.
- Client: a GLB reader, a mesh cache, and the object's renderer uses it.
- Tools: `tv-cli` uploads `.glb` files and creates objects from them.

### 22.4 Bounded loading (repairs F3, 2026-12-05)

The server checks an uploaded GLB before keeping it: chunk layout, the node
graph (no cycles and no node referenced twice), typed references, accessor
ranges and arithmetic, and the sizes of embedded images, each within fixed
budgets. The client's loader enforces matching budgets while it parses and
fails cleanly, keeping the plain shape, when a file is invalid. The budgets and
their tests are in `docs/SPEC_REPAIRS.md` section 2.

## 23. Terrain

A world's ground can have height: hills, valleys and slopes that avatars walk
up and down, instead of the flat plane at y = 0.

### 23.1 The height map

- The terrain is a height map: a square grid of `n` by `n` heights (2 to 513
  per side) over the world's ground square (`ground_size`, centred on the
  origin). Sample `(i, j)` is at `x = -ground_size / 2 + i * s`,
  `z = -ground_size / 2 + j * s`, with spacing `s = ground_size / (n - 1)`.
- The surface is made of triangles: each grid cell is split along the diagonal
  from sample `(i, j)` to `(i + 1, j + 1)`. The height at any point is the
  height of that surface there (linear on each triangle), so the server and
  every client agree exactly. Outside the square the height is the nearest
  edge's.
- It is stored as an asset (SPEC 21.1) of its own kind: the bytes `TVTR`, a
  version (u16, 1), `n` (u16), the lowest and highest height in metres (two
  f32), then `n * n` heights as u16 (0 = lowest, 65535 = highest), row by row
  along x, rows in order of z. All numbers little-endian.
- `world.toml` names the asset (`terrain = "<name>"`); none means the flat
  plane. Terrain assets are made by the host, not uploaded by builders:
  `AssetPut` refuses the format, and refuses to replace a terrain asset.
  `tinyverse-server terrain import <world> <file.png> --height <m>` makes one
  from a greyscale PNG (8 or 16 bits; black is the lowest point, white is
  `--height` metres above it, `--base` sets the lowest, default 0);
  `terrain generate` makes rolling hills from a seed; `terrain clear` goes back
  to flat. A template may ask for generated terrain. A change takes effect
  when the world is next started.
- Heights are clamped into the world's bounds.
- Startup canonicalisation (repairs F5, 2026-12-05): before any session starts
  the server clamps each stored sample into the bounds, encodes the map once,
  and runs on the decoded result. It serves those same bytes for the rest of
  the run, so the runtime, the served asset, the clients and the agents agree.
  The stored asset and `world.toml` are not changed, so widening the bounds
  later restores the stored heights. The `terrain` commands save as before.

### 23.2 Walking, flying and water

- The terrain is the ground: everywhere the flat plane at y = 0 was the floor,
  the terrain's height is (the floor under objects, where walks end, where a
  flight may not go below, where avatars hover or stand, the spawn point).
- Slopes up to 45 degrees can be walked up by `MoveTo`; a steeper rise holds a
  walk like a wall, and walks find their way round it. Going down is never
  held. The client's own avatar climbs what its character controller can
  (slopes to 50 degrees, steps of 0.4 m); the server does not check reported
  positions against the terrain.
- Sea level is y = 0. With the `water` ground preset the sea fills everything
  below it: terrain under sea level is the sea bed, and an avatar in the sea
  swims at its surface as on the flat water ground. With any other ground
  preset low terrain is dry.

### 23.3 What changes where

- Protocol: `WorldInfo.terrain`, the terrain asset's name (empty: flat).
- Server: the terrain asset format and its checks; `world.toml` `terrain`;
  the `terrain` subcommands; heights in `tv-world` (`WorldConfig.terrain`)
  wherever the ground was y = 0; slope limits in walk planning; a template
  with hills.
- Client: fetches the terrain asset, builds a mesh in chunks with a collider
  and the ground preset's look; swimming where the sea is deep enough over
  the terrain; the places that took the ground as y = 0.
- Agents: `tvagent` fetches the terrain and samples it for the ground level of
  its own targets. `tv-mcp` sends walking targets at y = 0 and leaves the height
  to the server, which walks the avatar onto the terrain; the flat plane it
  uses only sizes a move's default wait. Walking heights therefore come from the
  server, not from the agent, and no movement defect is claimed from the
  estimate alone.
- Startup (repairs, 2026-12-05): the server makes the stored map canonical
  before any session starts (section 23.1).

## 24. Shaping the ground

Status: designed 2026-12-04; deferred to a later version, not built. It adds
messages to the protocol and commands and events to `tv-world`, both frozen
contracts, so building it needs the host's approval of those additions first.

Terrain (section 23) can only be made with the server's `terrain` commands
while the world is stopped. This section lets people raise, lower, flatten
and smooth the ground from inside the world, with a brush, and see the change
at once, as they build objects.

### 24.1 Who and what

- The owner shapes the ground. `world.toml` `terrain_editing = "builders"`
  lets builders do it too (default `"owner"`; `"nobody"` switches it off).
  Visitors never can.
- A world without terrain can be shaped: the first edit creates a flat
  terrain at y = 0 under the asset name `terrain`, one sample per metre
  (`n = min(ground_size + 1, 513)`), and the server records the name in
  `world.toml` as `terrain import` does.
- The tools, each a round brush of radius `r` (0.5 to 16 m) centred on a
  point `(x, z)`, weighted by `w(d) = (1 - (d / r)^2)^2` for a sample at
  distance `d < r` (1 at the centre, 0 at the rim, smooth at both):
  - raise and lower: each sample moves by `amount * w` (up to 2 m per edit);
  - flatten: each sample moves `strength * w` of the way to a target height
    (the client picks it as the ground's height where the stroke starts);
  - smooth: each sample moves `strength * w` of the way to the mean of its
    3 by 3 neighbours (computed from the heights before the edit);
  - set: absolute heights for a rectangle of samples, for undo and for
    agents.
- Heights are clamped into the world's vertical bounds. Slopes are not
  limited: a slope steeper than 45 degrees simply holds walks (section 23.2).
- Objects stay where they are, even if the ground rises over them or drops
  away beneath them. Avatars standing on the ground move with it: the server
  puts walking avatars on the new surface and re-raises the spawn point; each
  client lifts its own avatar if the ground rises through it.
- Sea level is still y = 0: shaping below it in a `water` world makes sea, and
  raising the sea bed above it makes land.

### 24.2 Exact agreement

The server and every client must hold the same numbers (section 23.1), so:

- The server applies the edit, not the clients: it is the only one that runs
  the brush. It sends the resulting heights, not the operation, so clients
  need no copy of the brush arithmetic.
- Heights stay in the asset's u16 encoding. An edited terrain's range is the
  world's vertical bounds (`low` = bounds min y, `high` = bounds max y; about
  4 mm per step for the default bounds). The first edit re-encodes the whole
  map into that range and sends it whole; after that every edit sends only
  the changed samples, as the u16 values the server itself now holds.
- Updates carry absolute heights and are applied in the order they arrive.
  A client that joins fetches the terrain asset (`AssetGet`) as now and also
  applies every update it received before the asset arrived: the server
  answers `AssetGet` and sends updates from the same task, in order, so the
  asset already holds those updates and applying them again changes nothing.

### 24.3 Protocol additions

- `ClientMessage.terrain_edit = 46`: `TerrainEdit { tool, x, z, radius,
  amount, strength, target, patch }`, with `TerrainTool` raise, lower,
  flatten, smooth, set. Answered by `Ack`, or `Error`: `PERMISSION_DENIED`
  (role, or `terrain_editing`), `INVALID_ARGUMENT` (radius, amount or a patch
  that does not fit the map), `OUT_OF_BOUNDS` (centre outside the ground
  square), `RATE_LIMITED`.
- `TerrainPatch { i0, j0, width, height, samples }`: a rectangle of samples,
  `samples` as u16 little-endian, row by row along x as in the asset. A set
  patch is at most 129 by 129 samples, which keeps the message under the
  64 KB client limit.
- `ServerMessage.terrain_changed = 34`: `TerrainChanged { name, samples, low,
  high, patch }` to everyone in the world (the editor's copy with `reply_to`
  set). When `samples`, `low` or `high` differ from what the client holds,
  the patch is the whole map (at most 513 by 513, about 0.5 MB, under the
  server's 3 MB frame limit); the client then replaces its map. A world's
  first `TerrainChanged` also tells clients that held the flat plane that it
  now has terrain, in place of `WorldInfo.terrain`.
- Rate limit: 10 `TerrainEdit` a second per connection, burst 20. A brush of
  16 m at one sample per metre changes at most 33 by 33 samples (about 2 KB);
  a long stroke is at most about 20 KB a second to each client.

### 24.4 Server

- `tv-world`: a `Command::TerrainEdit` and an `Event::TerrainChanged`; the
  brush arithmetic on the f32 heights, quantised to u16 after each edit; the
  avatar and spawn adjustments of 24.1. `Ground` and walk planning read the
  live heights, so edits take effect for agents immediately.
- Saving: the terrain asset is rewritten in the store a few seconds after the
  last edit and when the world stops, as other world state is saved.
- The `terrain` commands still work on a stopped world; `terrain clear` also
  removes an edited terrain.

### 24.5 Client

- A Ground tab in the build panel: the four brush tools, radius and strength
  sliders, and a circle on the ground under the cursor that follows the
  surface (as the world's border does). Dragging paints: a `TerrainEdit`
  every 0.1 s while the mouse is down and moving. Shift reverses raise and
  lower. Without permission the tab is not shown.
- No prediction: the ground changes when `TerrainChanged` arrives (a round
  trip of a few milliseconds on the local network).
- Updating: only the 64-cell chunks a patch touches are rebuilt, with their
  colliders; normals along a chunk's edge come from the whole map, so the
  seams stay invisible. The borders follow the new surface.
- Undo: each stroke records the heights it replaced (the samples of every
  `TerrainChanged` it caused, before the change) and undoes as a set patch,
  through the build panel's undo history. Undo puts back the heights as they
  were before the stroke, even where someone else has shaped since.

### 24.6 Agents

- `tvagent` and `tv-mcp` apply `TerrainChanged` to their height map. `tv-mcp`
  gets a `shape_ground` tool (tool, x, z, radius, amount or strength), so an
  AI can make a hill, a valley or a level building site on request.

### 24.7 Left out

- Painting the ground's look (sand here, grass there), holes and caves,
  scripts shaping the ground, and a history of who shaped what.
