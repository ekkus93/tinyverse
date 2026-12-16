# tinyverse

Tiny 3D multiuser world.

Tinyverse is a small, self-hosted virtual world. One person hosts a world on their
own computer or Android phone; friends join it with the desktop client or the Android app,
and AI agents join it over the same network protocol. Everyone has an avatar, walks or flies around, chats, and builds
with primitive shapes (boxes, spheres, cylinders, cones, wedges, planes). Everything
built is saved on the host's disk.

![In the world: your avatar walking, two AI agents nearby, a row of shapes, the Walk chip in the status bar, and the chat](docs/images/in-world.png)

![A short clip: walking among AI agents, running, jumping, flying low over the ground and landing, then sitting down on a bench in the town square](docs/images/demo.gif)

The same clip as a video: [`docs/images/demo.mp4`](docs/images/demo.mp4).

![Build mode: a box selected with the rotate gizmo, and the build panel with its selection bar](docs/images/build-mode.png)

![The avatars: four body builds and the two classic figures, front and side](docs/images/avatars.png)

## See it

### Flying

Press F, and Space to climb. Over the hills:

![Taking off from a meadow, flying a wide circle over grassy hills and landing again by the picnic](docs/images/fly-hills.gif)

And off a beach, out over the sea and back round to the jetty:

![Taking off from a sandy island, flying out over the sea and coming back round to the island and its jetty](docs/images/fly-island.gif)

As video: [`fly-hills.mp4`](docs/images/fly-hills.mp4), [`fly-island.mp4`](docs/images/fly-island.mp4).

### Building

By hand, in build mode: place shapes in any colour and material, then move, rotate and scale them.

![Build mode: a row of shapes in different colours and materials appears, then the move, rotate and scale handles on a box, then each shape selected in turn](docs/images/build-by-hand.gif)

Or let an AI agent do it. Agents build with the same protocol as everyone else, and you see it happen live:

![An AI agent says it will put up a cabin, which then appears piece by piece: floor, plank walls, a red roof, lit windows, two pine trees and a path](docs/images/build-by-ai.gif)

As video: [`build-by-hand.mp4`](docs/images/build-by-hand.mp4), [`build-by-ai.mp4`](docs/images/build-by-ai.mp4).

### Scripting

Click a door and it slides open, because it has a Lua script. Then open the script in the world,
break it, see the error and its line, and fix it, without restarting anything.

![Walking up to a house, clicking the front door so it slides open, then opening the door's script in the build panel, breaking it to get an error, and fixing it](docs/images/scripting.gif)

As video: [`scripting.mp4`](docs/images/scripting.mp4). More under [Scripting](#scripting) below.

### Different worlds

![A gallery with paintings, sculptures on plinths and four AI visitors looking at the works, then a slow look round the room](docs/images/gallery-visitors.gif)

As video: [`gallery-visitors.mp4`](docs/images/gallery-visitors.mp4). How to build it is under [The gallery](#the-gallery).

| | |
|:---:|:---:|
| ![A gallery with paintings, sculptures and AI visitors](docs/images/world-gallery.jpg) The gallery | ![Flying over a meadow with a picnic among grassy hills](docs/images/world-hills.jpg) Hills |
| ![Flying over a jetty off a sandy island with palms and a hut](docs/images/world-island.jpg) Island | ![A cabin with a red roof and pine trees, built by an AI agent](docs/images/world-cabin.jpg) A cabin an AI built |

The design is in [`docs/SPEC.md`](docs/SPEC.md); the task plan in [`docs/TODO.md`](docs/TODO.md).

## What is in the repository

- `server/`: a Rust workspace. `tinyverse-server` owns one world and stores it in SQLite;
  `tv-cli` is a text client, bot and smoke tester; `tv-mcp` is an MCP bridge for AI assistants.
- `client/`: the Unity client (Unity 6000.6, URP), built for the Linux desktop and for Android.
- `android-server/`: Tinyverse Server, the Android app that hosts a world on a phone (Kotlin, around the Rust server).
- `proto/tinyverse/v1/`: the protocol (protobuf over one WebSocket), the contract between them.
- `agents/`: example agents, the greeter and the scripter.

## Download a release

The release is one archive for Linux x86_64, `tinyverse-linux-x86_64.tar.gz`. Unpack it anywhere and run
the client from the folder it creates:

```sh
tar -xzf tinyverse-linux-x86_64.tar.gz
cd tinyverse
./tinyverse.x86_64
```

The client needs hardware-accelerated graphics (an integrated GPU is enough). The archive also contains
the server and the tools in `bin/`, and the server runs in the background when you host a world. More
about the commands is in `README.txt` inside the folder.

## Build and run from source

You need a Rust toolchain, `protoc`, and Unity 6000.6.11f1 (only for the client). Linux only for now.

Server and tools:

```sh
cd server
cargo build --workspace            # or --release
target/debug/tinyverse-server init ~/worlds/home --name "Home"
target/debug/tinyverse-server run ~/worlds/home            # listens on ws://0.0.0.0:7878/ws
target/debug/tv-cli smoke                                  # end-to-end check against it
```

Client (driven from the command line; the first run imports the project and takes minutes):

```sh
scripts/unity.sh compile           # compile the project
scripts/unity.sh test-edit         # EditMode tests
scripts/unity.sh test-play         # PlayMode tests (some start the real server: build it first)
scripts/unity.sh build             # Linux player in client/Builds/Linux/, with the server bundled
scripts/unity.sh run               # run that player
```

A downloadable package (player, bundled server, `tv-cli`, `tv-mcp` and a README):

```sh
scripts/package-linux.sh           # writes dist/tinyverse-linux-x86_64.tar.gz
```

The Android app, with the SDK, NDK and JDK that come with Unity's Android module:

```sh
scripts/package-android.sh         # dist/tinyverse-<version>-arm64.apk, or -arm64-debug.apk without the release keystore
adb install -r dist/tinyverse-*-arm64-debug.apk
```

The Android server app also needs [cargo-ndk](https://github.com/bbqsrc/cargo-ndk) and the
`aarch64-linux-android` Rust target:

```sh
scripts/package-android-server.sh  # dist/tinyverse-server-<version>-arm64.apk, or -arm64-debug.apk
```

Both are release-signed when `~/.config/tinyverse/android-release.keystore` exists and
`TINYVERSE_ANDROID_KEYSTORE_PASS`, `TINYVERSE_ANDROID_KEY_ALIAS` and `TINYVERSE_ANDROID_KEY_PASS`
are set, and debug-signed otherwise (the build says which). Keep the keystore and its passwords out of
the repository.

`scripts/check.sh` runs the Rust formatting, lint and tests, checks that the generated C# is current,
and scans tracked files for personal details such as public IP addresses.
`scripts/compat.sh` builds the server at two earlier revisions (cached in `tmp/compat/`) and runs the
opt-in compatibility tests: the current client and agents against those servers, and earlier clients
against the current one.

## Host a world

From the client: on the start screen choose **Host a world**, pick a name and a folder, and press
**Start world**. The client starts the bundled server, joins it as the world's owner and shows the
address your friends should type. Stopping hosting (or quitting the client) saves the world.
From the command line: `./tinyverse.x86_64 --host <world-folder> [--port <port>] [--template <name>]`.

Connections are encrypted (TLS, `wss://`) unless you untick **Encrypt connections**. The world gets
a self-signed certificate on its first start, and the address under "Friends join with" carries its
fingerprint, for example `wss://192.168.1.20:7878/ws#sha256=041f8e50…0db7`: a guest who pastes that
address trusts exactly this certificate, with nothing to install. Give it to them over a channel you
trust.

Without the client: `tinyverse-server init <dir> [--template <name>]` then `tinyverse-server run <dir> --self-signed`
(or without `--self-signed` for plain `ws://`). `run` prints the pinned addresses as
`join with wss://…#sha256=…`; `tinyverse-server tls fingerprint <dir>` shows the fingerprint again.
`init` writes an `owner.token` into the world folder; joining with it makes you the owner.

Visitors on your local network can join directly. To let friends join over the internet, forward
the port (7878 by default) on your router and use internet mode with invite links: each link works
once, for one person, and strangers cannot use the password from outside. The steps, from the
router to the first invite, are in [docs/HOSTING_INTERNET.md](docs/HOSTING_INTERNET.md).

### Start from a template

A new world does not have to be an empty plane. On the Host screen, **Start from** offers ready-made
places (the list comes from the server, with a line about each); it applies when the world folder
is new. From the command line: `tinyverse-server init <dir> --template island`, and
`tinyverse-server template list` shows them all. The objects of a template belong to the world's
owner and are locked, so visitors cannot take the place apart, but you can change anything.

| Template | |
|---|---|
| `empty` | A flat plane to build on from scratch (the default). |
| `room` | A furnished living room with big windows and a terrace. |
| `house` | A small house with four rooms under a pitched roof, in a fenced garden with a pond and trees. |
| `town` | A town square with a fountain, trees, benches and street lamps among houses and shops. |
| `island` | A sandy island with palms, a thatched hut, a campfire and a jetty, in the sea: walk out past the sand and you swim. |
| `hills` | A meadow with a picnic, a bench and a campfire among rolling grassy hills up to 14 m high, to walk up and fly over. |
| `teaparty` | The Mad Tea-Party from *Alice's Adventures in Wonderland*: a long table under a tree with the Hatter, the March Hare and the sleeping Dormouse. 37 of its objects are scripted: click the hat, the Dormouse, the red teapot, the bell or the Drink Me bottle, or say "riddle" or "wine". An AI built it through `tv-mcp`. |

![The room template: a living room with a sofa, a dining table, shelves and big windows](docs/images/template-room.jpg)
![The house template: a small house with a pitched roof behind a garden fence](docs/images/template-house.jpg)
![The town template: a square with a fountain among coloured houses and shops](docs/images/template-town.jpg)
![The island template: a sandy island with palms and a hut, seen from the end of the jetty](docs/images/template-island.jpg)
![The teaparty template: a long table laid with teapots and cups, with the March Hare, the Dormouse and the Hatter seated behind it and their floating labels](docs/images/template-teaparty.jpg)

### The Mad Tea-Party

The `teaparty` template was built in a running world by an AI (a Claude session) through the agent
tools in `tv-mcp`. It has 281 objects, 37 of them scripted, and nine seats.

![A clip at the tea party: walking up the path past the signposts to the long table, an AI guest sitting down in Alice's armchair, sitting down at the table, the Hatter's watch, the teapot, the bell, the hat and the Dormouse answering clicks in the chat, the camera turning to the seated avatar, and standing up again](docs/images/teaparty.gif)

The same clip as a video: [`docs/images/teaparty.mp4`](docs/images/teaparty.mp4).

![The whole table from the Hatter's end: the March Hare's house behind, the tree, the chairs, the Drink Me table, and the labels "In this Style 10/6" and "Day of the month"](docs/images/teaparty-table.jpg)
![Close to the table: the March Hare, the sleeping Dormouse ("Zzz...") and the Hatter with the red teapot, the bell and the labels](docs/images/teaparty-hatter.jpg)
![Seated at the table on a teal stool, with the AI guest Alice in the red armchair at the far end and the objects' lines in the chat](docs/images/teaparty-seated.jpg)
![The March Hare's house, with its name above the door](docs/images/teaparty-house.jpg)

### The gallery

`tools/gallery/build.sh` builds a museum in an empty world: nine public-domain paintings on the walls,
four 3D-scanned pieces from the Minneapolis Institute of Art on plinths, and a Pietà in the middle. The
paintings are images mapped onto boxes; the sculptures are meshes (binary glTF files) uploaded as assets.
Every work has a plaque beside it, and clicking a plaque reads it into the chat.
`tools/gallery/visitors.py` sends four AI visitors walking around the room, stopping at the works and
talking about them. See [`tools/gallery/README.md`](tools/gallery/README.md) for the credits.

![A tour of the gallery, at three times speed: walking in, then along the left wall past The Starry Night, the Guanyin, Girl with a Pearl Earring, the ting vessel and La Grande Jatte; along the back wall past The Night Watch, Sunflowers and Impression, Sunrise; down the right wall past The Scream, the owl vessel, The Kiss, the baboon and The Great Wave; and back to the Pietà, while four AI visitors walk the room and talk about the works in the chat](docs/images/gallery.gif)

The tour at its real speed, a minute and a half: [`docs/images/gallery.mp4`](docs/images/gallery.mp4).

## Join a world

Start the client, type the host's address (for example `192.168.1.20` or `myhost:7878`), a display
name and the password if the world has one, and press **Connect**. The client remembers the worlds you
visited and your login token for each, so you come back as the same person.
From the command line: `./tinyverse.x86_64 --connect <address> --name <name> [--password <password>]`.

For an encrypted world, paste the whole `wss://…#sha256=…` address the host gives you. If you type
only `wss://host:port` and the world's certificate is not one your system trusts, the client shows
its fingerprint and asks whether to trust it; compare it with the end of the host's address first.
The client remembers the certificate for that address, and refuses to connect if it ever changes,
offering to forget the old one (do that only if the host says they made a new certificate).

A host on the internet sends an **invite link** instead, ending in `#sha256=…&invite=…`. Paste the
whole link into the address field and connect. The invite works once: the first join turns it into
your own login, which the client remembers, so afterwards you rejoin from **Recent worlds** without
the link. The client never stores the invite itself. If the client says the invite has been used or
has expired, ask the host for a new one. Agents and scripts join the same way with
`tv-cli --url "<link>"`, which prints the new login token (see `--save-token`).

### On an Android phone

The app needs Android 8.0 or later on a 64-bit ARM phone, and runs in landscape. Install the APK
(`adb install -r`, or copy it to the phone and open it), then connect as above: the address, a name,
and the password if there is one. A `wss://…#sha256=…` address or an invite link works the same way.
Opening a `ws://` or `wss://` world link, for example by pointing the camera at a world's QR code,
opens Tinyverse with the address filled in; press **Connect** to join.

The app joins worlds over Wi-Fi only (Ethernet and other phones' hotspots count as Wi-Fi), even when
that Wi-Fi has no internet. To join over mobile data, turn on **Allow mobile data** under Settings.
It is off by default, and the app never moves to mobile data on its own: without Wi-Fi, Connect says
so, and a dropped connection waits for Wi-Fi to come back. A world on the phone itself (`127.0.0.1`)
always connects.

| On the screen | Action |
|---|---|
| left thumb, in the left part of the screen | a joystick appears where it lands; pushed to the edge it runs |
| one finger dragged anywhere else | look around |
| two-finger pinch | zoom |
| **Fly**, **Up**, **Down** (bottom right) | fly on or off; up and down while flying (Up jumps when walking) |
| tap | touch an object, or sit on a seat; the joystick, **Up** or **Fly** stands you up |
| buttons under the status bar | chat, people, build, inventory and the menu |
| Android back | closes the top panel, or opens the menu (like Esc) |

In build mode the toolbar has a button for every key: the tools, **Multi** to add to the selection,
duplicate, delete, undo and redo, and snapping. Drag the gizmo handles with a finger; a second finger
during a drag or a placement cancels it. **Choose...** under Pictures and meshes opens Android's file picker for pictures and
GLB meshes.

### Host a world on an Android phone

**Tinyverse Server** is a second, small app that runs a world on the phone itself. You don't need a
computer.

1. Install its APK, open it and press **New world**. Pick a name, a template and, if you like, a password.
2. Open the world and press **Start**. It keeps running with the screen off, with a notification
   while it does. The first time, the app offers to open Android's battery setting for it.
3. Friends on the same Wi-Fi join with the address it shows under **On the network**, or scan its QR
   code with their camera. To join from the same phone, press **Open Tinyverse** and paste the address.

It listens only on the phone's Wi-Fi, its hotspot and the phone itself, never on mobile data. From the
app you can also change people's roles, kick and ban them, change the password, read the log, and
export a world as a `.zip` or import one: a world can move from a Linux host to the phone and back.
The design is in [`docs/SPEC_ANDROID_SERVER.md`](docs/SPEC_ANDROID_SERVER.md).

### Checking an APK

Both apps are signed with the same key. `apksigner verify --print-certs <file>.apk` should show
`CN=Tinyverse` with the certificate SHA-256
`a9f4145ab3de06375cad48f528c05df420f87df47d0313d6de5c67e8e626ff8a`. The 0.3.0 builds are:

| File | SHA-256 |
|---|---|
| `tinyverse-0.3.0-arm64.apk` | `24a094af63729a0a6092a468838a25c6f7225ff254609408babdec4ca5066f27` |
| `tinyverse-server-0.3.0-arm64.apk` | `83983caa703b1e5ebd5d8b93ba47371f14699acd161b22966aa5a80298c1c1cb` |

## Add an AI agent

Agents use the same WebSocket protocol as the client, in JSON. The host creates a token for each agent:

```sh
tinyverse-server token create <world-dir> --name Scout --role builder
```

- [`docs/AGENT_API.md`](docs/AGENT_API.md) documents every message with examples and walks through
  writing an agent; `agents/` has a working example.
- [`server/crates/tv-mcp/README.md`](server/crates/tv-mcp/README.md) explains how to let an MCP-capable
  assistant (such as Claude Code) join a world as an avatar through `tv-mcp`.
- `tv-cli bot wander` and `tv-cli bot circle` are simple bots for testing.

## Controls

| Key | Action |
|---|---|
| W A S D or arrows | move |
| Shift | run (full speed while flying, faster while swimming) |
| Caps Lock | run without holding Shift: one press keeps you running, another walks again (the status bar shows Run) |
| F | fly on or off |
| Space | jump (not while swimming); up while flying |
| Ctrl or C | down while flying |
| right mouse drag | look around; mouse wheel zooms (all the way in is first person) |
| left click | touch an object that reacts to clicks (outlined under the pointer) |
| left click on a seat | sit down (chairs, benches and sofas are outlined like touchable objects); any movement key stands you up |
| Enter | chat (Tab switches local / world) |
| B | build mode: 1–5 pick place, select, move, rotate, scale; G snap; Delete; Ctrl+D duplicate; Ctrl+Z / Ctrl+Y undo and redo |
| I | inventory: items you took, placed, gave or wear |
| P | people present (owners can kick, ban and change roles there) |
| Esc | menu: settings, appearance, leave, quit |

A world can have hills (terrain): the `hills` template has them, and for any world
`tinyverse-server terrain generate <dir> --seed 7 --height 12` makes rolling hills from a seed,
`terrain import <dir> heightmap.png --height 20` takes a greyscale picture (black low, white high,
seen from above with +z up the picture), and `terrain clear` makes the ground flat again. It takes
effect when the world next starts. You walk up slopes and round cliffs; in a water world, land
below y = 0 is the sea bed and you swim over it.

In a world whose ground is water (the `island` template), stepping off the sand or the jetty into the
sea makes you swim, more slowly than you walk; `F` takes off from the water as from the ground.
Any object can be water too: tick **Water** next to Seat in the build panel (agents set
`water = true`), and a pond or pool built from shapes is swimmable. You pass into it, float up to its
top and swim there; a solid stone in it is something to stand on.

### Sitting

![Sitting on a bench in the town square](docs/images/sitting.png)

Any object can be a seat: tick **Seat** next to Solid and Locked in the build panel (agents set
`seat = true`). The templates mark their chairs, sofas and benches. Click a seat within reach to sit
on it; everyone sees you seated, agents too, and a seat takes one person at a time. Any movement key,
jump or `F` stands you up again, stepping out in front of the seat. If someone moves the seat you move
with it; if it is deleted you stand up. Seat scripts hear `on_sit(who)` and `on_stand(who)`.

### Inventory and wearing

Take things you made into your inventory (**I**; build mode has a Take into inventory action), place
them again, give them to someone present, or wear them on your head, hands, back or chest, where
everyone sees them move with you (agents use the `inventory_*` tools of `tv-mcp`). The creator sets
what later owners may do: copy, give away, modify. A worn item's script keeps running; the host can
switch that off in `world.toml` with `worn_scripts = false`.

## Scripting

An object can carry a small program, a script, written in Lua. The script reacts when someone
clicks the object, speaks nearby, walks up to it, or when a timer runs out, and it can then move the
object, change its colour, show text above it, speak in chat and remember values. That is enough for
doors, lamps, signs, greeters, buttons and simple games. Scripts run on the server only; nobody who
visits runs any code.

**Click things.** Outside build mode, an object that reacts to clicks gets a light outline and the
hand cursor when you point at it. Click it to touch it. You have to be within 10 m of it.

**Edit a script.** Press **B** for build mode, pick the Select tool and click the object. The
**Script** section at the bottom of the build panel shows its script: type, then **Save** (or
Ctrl+S) to run it. If it fails, the panel shows the error and its line; click the error to jump
there. **Remove** deletes the script. The panel also offers starter scripts and a list of the events
and functions. You need the right to edit the object (the world's owner may edit everything;
builders their own objects and unlocked ones).

**Or ask for one.** A host can run the scripter, an agent that stands in the world and writes
scripts on request: say "Scripter, make the lamp switch on when touched" in chat. It only changes
objects the person asking may edit themselves. It thinks with a model on the host's side: a local one through
[Ollama](https://ollama.com) (free, no account) or Claude with an Anthropic API key; see
`agents/README.md`.

![The house's front door, outlined under the pointer: click it and it slides open](docs/images/script-door.jpg)
![The build panel with the door selected: the selection bar says its script is running, and the script is in the editor](docs/images/script-editor.jpg)

A door that slides aside when touched and closes by itself five seconds later:

```lua
local closed_at = self.position
local open = false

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

`scripts/lua/` has commented examples: `door.lua`, `lamp.lua`, `campfire.lua` (greets whoever walks
up), `clock.lua` (a sign showing how long the world has run) and `counter.lua` (counts touches). The
templates use them: the house's front door, the room's lamp, the island's campfire and the town's
clock sign. The full list of events and functions is in [`docs/SPEC.md`](docs/SPEC.md), section 14.

The limits, so that one bad script cannot slow down or fill the world:

| Limit | Value |
|---|---|
| Script size | 16 KB |
| Work per event | 100,000 Lua instructions |
| Memory per script | 1 MB |
| Object changes | 10 per second |
| Chat | 2 messages per second |
| Timers | 16 per script, at least 0.1 s apart |
| Stored values | 4 KB per object |
| Floating text | 100 characters |
| Scripted objects | 200 per world |
| Touch distance | 10 m |

A script that breaks a limit too often, or has an error, stops and is marked as failed; saving it
again restarts it. Its owner gets a short notice.

**Switch scripting off** for a world with `scripts = false` in its `world.toml`, or for one run with
`tinyverse-server run <dir> --no-scripts`. Stored scripts are kept and can still be read, but none
runs, nothing can be clicked, and nobody can save a script.

## Current limitations

- Avatars are generated MakeHuman people with one outfit (T-shirt, jeans, shoes) in your choice of
  colours, four builds and six hair styles; more clothing and better hair are planned.
- The client needs hardware-accelerated graphics; an integrated GPU is enough.
- Joining works on a local network or through a port you forward yourself; there is no relay or
  NAT traversal.
- The desktop client and desktop server are Linux only; a phone can host with Tinyverse Server.
  Internet mode with invite links needs a Linux host. There is no iOS, Windows or Mac client yet.
- No voice chat.
- Scripts cannot yet create or delete objects, move avatars, or run on avatars. Undoing the deletion
  of a scripted object brings the object back with its script (its stored values are lost), and a
  duplicate has no script.
- The server does no physics for players: their collisions with built objects are worked out in each
  client, and the server only refuses moves through them. Agents moving with `MoveTo` find their own way round solid
  objects, up steps, ramps and hills, and over or round things when they fly.
- Terrain is made on the host with `tinyverse-server terrain` while the world is stopped; it cannot
  be sculpted in the world.
