# tv-mcp

An [MCP](https://modelcontextprotocol.io) server that lets an MCP-capable
assistant (Claude Code, Claude Desktop, ...) join a Tinyverse world as an agent
avatar. The assistant's host launches `tv-mcp` as a subprocess and talks MCP
over stdin/stdout; `tv-mcp` holds one WebSocket connection to the world and
exposes it as tools: look around, walk, talk, read chat, build, touch things
and write the Lua scripts that make objects react.

The assistant works in turns, so `tv-mcp` keeps a local copy of the world
(people present, objects, your own avatar) and a rolling buffer of the last
300 chat lines and 200 notable events (joins, leaves, objects others created,
changed or deleted) for it to read between tool calls.

## Build

From `server/` (needs `protoc` on the `PATH`, like the rest of the workspace):

```sh
cargo build --release -p tv-mcp
# binary: server/target/release/tv-mcp
```

## Get a token

Agents join with a token the host creates ahead of time:

```sh
tinyverse-server token create <world-dir> --name Scout --role builder
```

It prints the new user's id and a `token:` line; the token is shown only once.
Put it in a file (e.g. `scout.token`) for `--token-file`, or pass it with
`--token` / `TINYVERSE_TOKEN`.

Without a token, `tv-mcp` joins as a new user with `--name` (and `--password`
if the world has one), and reuses the session token the server hands back when
it reconnects during the same run.

## Run

```text
tv-mcp [--url ws://host:7878/ws | wss://host:7878/ws] [--ca-file PEM] [--token TOKEN | --token-file FILE] [--name NAME] [--password PW] [-v]
```

| Flag | Meaning |
|---|---|
| `--url` | WebSocket URL of the world. Default `ws://127.0.0.1:7878/ws`. A `wss://` URL may end in `#sha256=<fingerprint>` to pin the world's certificate (see TLS below). |
| `--token` | Agent token. Also read from `TINYVERSE_TOKEN` when neither flag is given. |
| `--token-file` | File holding the token (whitespace trimmed). An unreadable or empty file is a start-up error. |
| `--name` | Display name. Optional when the token belongs to an existing user. |
| `--password` | The world's join password, if it has one and no token is used. Also `TINYVERSE_PASSWORD`. |
| `--ca-file` | PEM file of certificates to trust for a `wss://` world in addition to the public roots, e.g. the world's self-signed `cert.pem`. Also `TINYVERSE_CA_FILE`. Using it with a `ws://` URL, or a file that is unreadable or holds no certificates, is a start-up error. |
| `-v`, `-vv` | More logging. `RUST_LOG` overrides. |

stdout carries only MCP messages; all logging goes to stderr.

`tv-mcp` connects at start-up. If the world is unreachable or refuses the
login, the MCP server still starts: every tool call returns an error result
that says why, and tries to connect again. After a dropped connection it
reconnects in the background (1 s, 2 s, 4 s ... up to 30 s apart), except
after being kicked, when it waits for the next tool call. It pings the world
every 10 s.

## TLS (`wss://`)

A world serves `wss://` when its directory holds `cert.pem` and `key.pem`.
With a certificate from a public CA, a `wss://` URL is all `tv-mcp` needs.

For a self-signed one (`tinyverse-server run --self-signed`, or `tls
self-signed`), use the pinned address the host gives: `run` prints it as
`join with wss://HOST:7878/ws#sha256=<fingerprint>`, and the desktop client's
Host screen shows it. With a pin, exactly the certificate with that SHA-256 is
accepted, whatever names it holds and whoever signed it; `--ca-file` is then
not used:

```sh
tv-mcp --url 'wss://192.168.1.20:7878/ws#sha256=041f8e50d2f5d096c380cf7a24ad5d45ccdccd600136163cf76519837cba0db7' --token-file scout.token
```

Alternatively give the bridge a copy of the world's `cert.pem` (it never needs
`key.pem`); then the name in the URL must be one the certificate lists:

```sh
tv-mcp --url wss://127.0.0.1:7878/ws --ca-file /path/to/cert.pem --token-file scout.token
```

Without either, a self-signed world is refused, and every tool returns an
error saying the certificate is not trusted, with its fingerprint and the
pinned URL to use once the host confirms that fingerprint
(`tinyverse-server tls fingerprint <world-dir>` prints it). A pin that does not
match is refused naming both fingerprints. A malformed pin, a fragment other
than `#sha256=`, or a pin on a `ws://` URL is a start-up error. A `ws://` URL
for a TLS port, or a `wss://` URL for a plain one, also gives an error naming
the fix. TLS uses rustls with the `ring` provider; reconnects go over TLS too,
with the same pin.

## Add it to an MCP client

### Claude Code

```sh
claude mcp add --transport stdio tinyverse -- \
  /path/to/server/target/release/tv-mcp \
  --url ws://192.168.1.10:7878/ws --token-file /path/to/scout.token --name Scout
```

(`--transport stdio` is the default and may be left out; `-e KEY=value`
before the `--` sets environment variables for the server, e.g.
`-e TINYVERSE_TOKEN=...`.) Add `--scope project` to share it through the
project's `.mcp.json`, or `--scope user` for all your projects. Check it with
`claude mcp get tinyverse`; it should say `✔ Connected`. This was checked with
Claude Code 2.1.332, which speaks the 2026-07-28 revision to `tv-mcp`. The equivalent `.mcp.json` entry:

```json
{
  "mcpServers": {
    "tinyverse": {
      "command": "/path/to/server/target/release/tv-mcp",
      "args": ["--url", "ws://192.168.1.10:7878/ws", "--name", "Scout"],
      "env": { "TINYVERSE_TOKEN": "${TINYVERSE_TOKEN}" }
    }
  }
}
```

### Claude Desktop

Add the server to `claude_desktop_config.json` (Settings → Developer → Edit
Config) and restart the app:

```json
{
  "mcpServers": {
    "tinyverse": {
      "command": "/path/to/server/target/release/tv-mcp",
      "args": [
        "--url", "ws://192.168.1.10:7878/ws",
        "--token-file", "/path/to/scout.token",
        "--name", "Scout"
      ]
    }
  }
}
```

Any other MCP client that launches stdio servers works the same way: run the
binary with the flags above.

## Tools

Coordinates are metres, left-handed and Y up (as in Unity): the ground is at
y = 0, and seen from above +x is to the right of +z. Headings and yaw are
degrees clockwise seen from above, 0 facing +z and 90 facing +x. Object ids
are plain numbers; tools accept them as numbers or strings.

| Tool | Arguments | What it does |
|---|---|---|
| `look` | `radius?` | Asks the server for an `Observation`: its text summary, then nearby avatars and objects, nearest first, with id, position, distance and bearing (0 ahead, positive right). |
| `move_to` | `x`, `z`, `y?`, `mode?` (`walk`/`run`/`fly`), `wait?` (default true), `timeout_s?` | Sends `MoveTo`. The server answers `Ack`; with `wait`, returns when the server's last state puts the avatar at the target, when it stops short, or at the timeout, with the final position. Walking and running ignore `y` and end on the ground (y = 0); from the air the server brings the avatar down on the way. |
| `stop` | — | Sends `Stop`. |
| `say` | `text`, `channel?` (`local`/`world`, default local) | Sends `Chat`. Local chat reaches about 20 m. |
| `recent_chat` | `since_last?` (default true), `limit?` (default 50, max 300), `include_events?` (default true) | Buffered chat and events, oldest first, with UTC times. `since_last` returns only lines not yet returned by this tool or `wait_for_chat`. |
| `wait_for_chat` | `timeout_s?` (default 30, max 120) | Blocks until someone else says something you can hear (returns at once if such lines are unread), then returns the new lines. |
| `who` | — | Everyone present, you first, with name, kind, role, avatar id, position, distance and bearing. |
| `create_object` | `shape`, `position`, `scale?`, `rotation_euler_deg?`, `color?`, `material?`, `name?`, `solid?` (default true), `locked?` (default false), `text?` (floating text, at most 100 characters), `seat?` (default false: avatars can sit on it), `water?` (default false: avatars swim in it and pass into it) | Sends `ObjectCreate` and returns the new object with its id. |
| `edit_object` | `id` and any of the `create_object` fields | Sends `ObjectUpdate` with only the given fields. An empty `name` removes the label, an empty `text` the floating text. |
| `delete_object` | `id` | Sends `ObjectDelete`. |
| `touch_object` | `id` | Sends `ObjectTouch`, then waits up to 1.5 s for the script's effect and reports it: the object's new state and what it said. A refusal (too far, does not react to touch) comes with what to do about it. |
| `sit_on` | `id` | Sends `Sit`, waits for the server to place the avatar on the seat and reports where it sits and what the seat's script said within a moment. Refusals (not a seat, taken, too far) come with what to do. |
| `stand_up` | — | Sends `Stand` and reports where the avatar stands. `move_to` also stands it up. |
| `set_script` | `id`, `source` | Sends `ScriptSet` with the whole Lua source. The result says plainly RUNNING, or FAILED with the error, its line and the text of that line (as a tool error, so the model fixes it). |
| `get_script` | `id` | Sends `ScriptGet`: state (running, failed with error and line, none, disabled) and the source in a fenced block. |
| `remove_script` | `id` | Sends `ScriptSet` with an empty source. |
| `script_help` | — | A compact reference of the Lua API (events, functions, libraries, limits, two examples). Works without a world connection. |
| `list_objects` | `radius?`, `owner?` (`me`/`anyone`), `limit?` (default 50, max 500) | Objects from the local copy, nearest first. |
| `world_info` | — | Name, description, bounds, spawn point, ground, your role and what it allows, server limits. |
| `inventory_list` | — | Your inventory (private, per world): id, name, number of objects, creator, the copy, transfer and modify flags, where an item is worn and its fit, and whether it has a script and runs it while worn. |
| `inventory_take` | `id` | Takes an object and its whole linked group into the inventory as one item. Only the creator (the owner of the object) or a world owner may; visitors cannot; a group with two or more scripted objects is refused. |
| `inventory_place` | `item_id`, `position` | Puts the item into the world at `position` (builder role). Without the copy flag (and not the creator) it leaves the inventory. Placed from an item without the modify flag, the objects are the creator's and locked. |
| `inventory_rename` | `item_id`, `name` | Renames an item of yours. |
| `inventory_delete` | `item_id` | Deletes an item of yours for good; a worn one is taken off first. |
| `inventory_give` | `item_id`, `avatar_id` | Gives the item to an avatar present. Needs the transfer flag unless you created it; with the copy flag you keep the item and they get a copy, without it the item moves. Refused while worn. |
| `inventory_set_flags` | `item_id`, `copy`, `transfer`, `modify` | Sets all three flags of an item. Only its creator may; the flags never bind the creator. |
| `inventory_wear` | `item_id`, `point` (`head`, `left_hand`, `right_hand`, `back`, `chest`) | Wears the item (any role, visitors too). One item per point, at most 5 worn at once. Everyone sees it; nothing stays worn after you leave. |
| `inventory_take_off` | `item_id` | Takes a worn item off; it stays in the inventory. |
| `inventory_fit` | `item_id`, `position`, `rotation`, `scale` | Adjusts a worn item on its point, relative to the point's default place: `position` in metres within -1 to 1 on each axis, `rotation` as Euler degrees, `scale` as a factor per axis. The fit is kept with the item. |
| `inventory_script_get` | `item_id` | The Lua source of the item's script, or that it has none. Needs the modify flag unless you created the item. |
| `inventory_script_set` | `item_id`, `source` | Sets, replaces or (empty `source`) removes the item's script. Same right as above; refused while the item is worn. The source is compiled when the item is worn, so errors show up then. |
| `inventory_run_while_worn_set` | `item_id`, `run_while_worn` | Switches whether the script runs while the item is worn (on by default). The world can switch worn scripts off in `world.toml`. |

Shapes: `box`, `sphere`, `cylinder`, `cone`, `wedge`, `plane`. Materials:
`matte`, `glossy`, `metal`, `glass`, `emissive`. `scale` is metres per axis,
`{x, y, z}` or one number for all three; `position` is the object's centre,
so a 1 m box resting on the ground has y = 0.5.

Colours are `#rgb`, `#rrggbb` or `#rrggbbaa` (sRGB, as in CSS) or a common
name (`red`, `navy`, `skyblue`, ...). The protocol carries the same sRGB
values as 0..1 floats, so `#ff8000` is sent as (1.0, 0.502, 0.0) and shown
back as `#ff8000`.

`rotation_euler_deg` is `{x, y, z}` in degrees, applied as Unity's
`Quaternion.Euler`: z (roll) first, then x (pitch), then y (yaw), about the
world axes, i.e. q = q<sub>y</sub> · q<sub>x</sub> · q<sub>z</sub>.
`{"x": 0, "y": 90, "z": 0}` turns an object clockwise seen from above so its +z
face points to +x. The rotation is absolute.

`look` and `list_objects` show each object's floating text and whether it is
scripted and "reacts to touch". `recent_chat` marks lines spoken by objects
as `door (object 12, script)`, and logs changes made by scripts and the
failure of a script you own (the server pushes it), with the error and line.

Results are short plain text. A server `Error` reply becomes a tool error
(`isError: true`) naming the code, e.g.
`The world refused to delete object 7: ERROR_CODE_PERMISSION_DENIED: object is locked`.
Bad arguments are caught before anything is sent, with a message that says
what to fix.

## MCP protocol

`tv-mcp` implements the stdio transport (newline-delimited JSON-RPC 2.0)
itself. It serves MCP revision **2026-07-28**, in which each request carries
its protocol version and client capabilities in `_meta` and
`server/discover` describes the server. It also answers the `initialize`
handshake of the earlier revisions 2025-11-25, 2025-06-18, 2025-03-26 and
2024-11-05, so older clients work too. Supported methods: `initialize`,
`notifications/initialized`, `ping`, `server/discover`, `tools/list`,
`tools/call` and `notifications/cancelled`. It exits when stdin closes.

## Tests

```sh
cargo test -p tv-mcp
```

The tests run the MCP server in-process over in-memory pipes against a
scripted mock world server (a real WebSocket on a random port), and run the
built binary once to check that nothing but JSON-RPC reaches stdout.
`tests/real_server.rs` also starts the real `tinyverse-server` from the
target directory and runs the tools through the bridge: over `ws://` with a
second participant, and over `wss://` with a self-signed certificate, both
with `--ca-file` and with a pinned URL (including server restarts, a wrong
pin, an untrusted certificate and the other TLS mismatch errors). These
tests are skipped with a message when that binary has not been built
(`cargo build --workspace`).
