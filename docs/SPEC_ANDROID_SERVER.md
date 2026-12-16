# Tinyverse server for Android — Spec

Planned on December 14, 2026 at `feec892`. The task list is
[TODO_ANDROID_SERVER.md](TODO_ANDROID_SERVER.md). It lifts the "Hosting on
the phone" exclusion in [SPEC_ANDROID.md](SPEC_ANDROID.md) section 1, as a
separate app.

## 1. Goal and scope

A separate Android app hosts a Tinyverse world on a phone, for players on
the same Wi-Fi, on the phone's own hotspot, and for the Tinyverse client on
the same phone.

Decided by the host on December 14, 2026:

- A **separate app** from the client. Either can run alone, or both at
  once:

| Setup | What runs on the phone | Who joins |
|---|---|---|
| Server only | the server app | other phones, the Linux player, agents, on the same Wi-Fi or hotspot |
| Client only | the client app (today) | it joins worlds hosted elsewhere |
| Both | both apps | the phone's client over `127.0.0.1`, others as above |

- **Local networks only:** Wi-Fi, and the phone's own hotspot. Never mobile
  data, never the internet.
- The phone's **hotspot counts as local Wi-Fi.**

The server never depends on the client: it runs in its own foreground
service, and the client app opening, closing or crashing does not touch it.

Out of scope:

- The internet, invites for strangers, and internet mode
  ([SPEC_INTERNET.md](SPEC_INTERNET.md)); a phone world cannot turn it on.
- iOS; tablets get the phone layout.
- Play Store publishing: a signed APK installed by hand, like the client.
- Handing the owner token to the client automatically (section 7).

## 2. Platform

- A **native Kotlin app**, no Unity. Application id
  `net.tinyverse.server`, name "Tinyverse Server".
- Minimum API 26 and the newest target API, as the client; `arm64-v8a`
  only.
- Signed with the **same release key** as the client
  ([ANDROID_RELEASE_SIGNING.md](ANDROID_RELEASE_SIGNING.md)), so the two
  apps can later trust each other through a signature permission.
- The Rust server runs **in the app's process** as a native library,
  `libtinyverse_server.so`, through JNI. It is not started as a separate
  executable: Android 10 and later do not let an app run programs from its
  data directory.

## 3. The native library

- A new crate, `server/crates/tv-server-android` (`cdylib`), depends on
  `tv-server` and the `jni` crate. It owns one Tokio runtime and offers:
  - `init(worldsDir)`, `createWorld(name, template, password)`,
    `deleteWorld`, `listWorlds`;
  - `start(world, port)` and `stop()`, which saves the world as SIGINT
    does on Linux;
  - `setListeners(addresses)`: the addresses to listen on (section 4);
  - `status()`: running or not, users online, the certificate fingerprint;
  - `users()`, `setRole(user, role)`, `kick`, `ban`, `unban`;
  - `logLines(since)`: recent log lines for the app's log screen.
- **A `tv-server` change, not a contract:** today `start_with` listens on
  one address. The server gains a way to listen on several, and to add
  and remove them while the world runs, all feeding the same world. The
  owner's admin actions the app needs are already in the world's rules;
  the library reaches them through a host-side entry point in `tv-server`,
  as the CLI's user commands reach the store.
- Templates and their scripts are compiled into the library, as they are
  into the Linux binary.
- Built with `cargo-ndk` for `aarch64-linux-android`; `rusqlite` (bundled
  SQLite), `mlua` (vendored Lua) and `rustls` with `ring` are chosen to
  cross-compile. Task AS0 proves it on the phone before any app exists.

## 4. Networks

The rule: **listen only on `127.0.0.1` and on private IPv4 addresses of
Wi-Fi and hotspot interfaces. Never on a mobile-data interface, never on
"all addresses", never on IPv6.**

Why so strict: the A54 has a public IPv6 address on mobile data
(`rmnet1`, seen December 14, 2026). A server listening on all addresses
could be reachable from the internet through it. Some carriers also hand
out private-looking IPv4 addresses (`10.x`) on mobile data, so "private
address" alone is not enough; the interface must not be mobile data.

- **Wi-Fi:** from `ConnectivityManager`, the network with Wi-Fi transport
  and its interface and IPv4 address. On Wi-Fi only, an address in the shared range
  `100.64.0.0/10` counts as private: some Wi-Fi networks hand it out. A
  listener on such an address also serves clients from that range; no
  other listener does.
- **Hotspot:** when the phone's hotspot is on, its interface (often
  `swlan0` or `ap0`) has a private IPv4 address. The app finds it by
  listing interfaces (`java.net.NetworkInterface`), keeping those that are
  up, have a private IPv4 address, and are not the interface of any
  mobile-data network `ConnectivityManager` reports. The hotspot-state
  broadcast tells it when to look again. The interface name and address
  range on the A54 are recorded by task AS3.
- **Loopback:** `127.0.0.1` always, for the phone's own client.
- **Following changes:** a network callback and the hotspot broadcast
  recompute the set; the library adds and removes listeners to match. The
  world keeps running; players on a network that went away drop and rejoin
  when it returns. With no Wi-Fi and no hotspot, the world serves loopback
  only and the app says "Waiting for Wi-Fi or hotspot".
- **Defence in depth:** even so, the server refuses any connection whose
  peer address is not local
  ([SPEC_INTERNET.md](SPEC_INTERNET.md) section 2). A phone world is never
  in internet mode.
- **TLS:** the Wi-Fi and hotspot listeners serve `wss://` with the world's
  self-signed certificate, pinned by fingerprint, as a Linux host does.
  The loopback listener serves plain `ws://127.0.0.1:<port>/ws`: the
  traffic never leaves the phone, and the address is easy to type. Each
  listener chooses TLS or not on its own.
- A **Wi-Fi lock** keeps Wi-Fi awake while the world runs.

## 5. Staying alive

- The world runs in a **foreground service** of type `specialUse` (Android
  14 and later require a type), with an ongoing notification: "The Town is
  running · 3 people · Stop". Stop saves and ends the service.
- A partial wake lock while running, so the server keeps ticking with the
  screen off (setup "server only").
- Permissions: `INTERNET`, `ACCESS_NETWORK_STATE`, `ACCESS_WIFI_STATE`,
  `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_SPECIAL_USE`, `WAKE_LOCK`,
  `POST_NOTIFICATIONS` (asked on Android 13 and later, needed for the
  notification).
- **Battery optimisation:** Samsung stops background work aggressively.
  The first time a world starts, the app explains and offers to open the
  system setting to exempt it (Samsung: "Never sleeping apps").
- **If Android ends the process anyway:** the world loses at most what was
  not yet written (the store writes every 5 s). The service does not
  restart itself; the app shows "The world stopped unexpectedly" with the
  time, and Start.

## 6. Storage

- Worlds live in the app's private storage, one directory each, the same
  layout as on Linux (`world.toml`, `world.db`, `cert.pem`, `key.pem`,
  `owner.token`).
- **Export:** a world as a `.zip` to a place the person picks (Android's
  file picker), taken after a save. **Import:** a `.zip` from the picker
  becomes a new world. A Linux world can be moved to the phone and back.

## 7. Screens

- **Worlds:** the list; New (name, template, optional password); Import;
  per world, Export and Delete (with confirmation).
- **World:** Start/Stop; state and people online; the addresses to share:
  - for this phone's Tinyverse app: `ws://127.0.0.1:7878/ws`, with Copy
    and "Open Tinyverse" (starts the client; the address is on the
    clipboard to paste);
  - for others: the Wi-Fi and hotspot `wss://…#sha256=…` addresses, each
    with Copy and a QR code.
- **People:** users of the world with role, online or not; set role, kick,
  ban, unban. To become owner from the phone's own client: join once, then
  make that user owner here.
- **Password:** set or clear the join password (applies at the next
  start, as on Linux).
- **Log:** recent lines, for troubleshooting.
- **Settings:** port (default 7878).

Later, not now: the client offering "Join as owner" by receiving the owner
token from the server app over a signature-protected channel.

## 8. Repository and build

- `android-server/`: the Gradle project (Kotlin app). Owned by this work
  alone; the Unity project is untouched.
- `server/crates/tv-server-android/`: the JNI crate, in the Cargo
  workspace. It is not built by `check.sh` for Android, but its non-JNI
  logic is tested on Linux there.
- `scripts/package-android-server.sh`: builds the library with `cargo-ndk`,
  then the APK with Gradle, signs it with the release keystore from the
  same environment variables as the client, and writes
  `dist/tinyverse-server-<version>-arm64.apk`.
- **Toolchain:** the Android SDK, NDK and OpenJDK that come with the Unity
  install are reused. New downloads, each asked of the host first: the
  Rust target `aarch64-linux-android` (rustup), `cargo-ndk`, and the Gradle
  wrapper with its Kotlin and AndroidX dependencies.

## 9. Contracts

- **Proto:** no change. The phone's client and every other client speak
  the same protocol to it.
- **`tv-world`:** no change.
- **Unity assemblies:** no change. Setups "server only" and "both" work
  with the client as it is; the client's Wi-Fi rule
  ([SPEC_ANDROID_WIFI.md](SPEC_ANDROID_WIFI.md)) always allows loopback.
- `tv-server` gains several listeners and the host-side admin entry point
  (section 3). Neither is a frozen contract.

## 10. Testing and acceptance

- Rust, on Linux in `check.sh`: several listeners and adding and removing
  them while running; the non-local refusal; the JNI crate's logic behind
  a plain Rust API.
- Kotlin unit tests (JVM): choosing listener addresses from interface
  lists (Wi-Fi, hotspot, `rmnet*` with `10.x` and public IPv6, loopback).
- On the A54:
  - Server only: a Linux player and the client on another phone join over
    Wi-Fi; the screen turns off for 10 minutes and the world keeps
    running.
  - Both: the phone's client joins `ws://127.0.0.1:7878/ws`, with Wi-Fi on
    and with Wi-Fi off; it becomes owner through People.
  - Hotspot: another device joins through the phone's hotspot, with the
    phone's mobile data on and with it off.
  - Mobile data never: with Wi-Fi off and mobile data on, nothing listens
    on any mobile-data address (checked with `adb shell ss -ltn`), and a
    connection to the phone's mobile-data IPv6 address fails.
  - Network changes: Wi-Fi off and on, and the hotspot on and off, while
    people are in the world.
  - Export a world, import it on Linux, and back.
  - Thirty minutes with three players and scripted objects: battery and
    temperature recorded, no stop by Android.

## 11. Open questions

1. **Restart after Android ends it.** Proposed: no automatic restart; the
   app says it stopped. An automatic restart could surprise people with a
   world running unseen.
2. **Port.** 7878 like Linux, changeable in Settings.
