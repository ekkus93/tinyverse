# Tinyverse server for Android — TODO

Planned on December 14, 2026 at `feec892`. Requirements are in
[SPEC_ANDROID_SERVER.md](SPEC_ANDROID_SERVER.md); section numbers below
refer to it.

## Work order

```
AS0 spike ──> AS1 listeners and admin ──> AS2 JNI crate ──> AS3 minimal app ──┬──> AS4 networks ───┬──> AS6 on the phone
                                                                             └──> AS5 screens ────┘
```

- AS0 comes first: it shows whether the server cross-compiles and runs on
  the phone before any app work.
- The toolchain downloads in section 8 are asked of the host before AS0.
- AS1 is Linux-only Rust work and is tested in `check.sh`. It needs
  [TODO_INTERNET.md](TODO_INTERNET.md) IN1 merged (peer addresses and
  their classification).
- Device steps need the host and the A54; ask before using the phone.
- The Unity project is not touched by any of these tasks.

## AS0 — Spike

- [x] **AS0 Run the server on the phone from `adb shell`** (section 3)
  - Owns a throwaway branch; nothing is merged but the record here.
  - [x] With the host's approval, install the Rust target
    `aarch64-linux-android` and `cargo-ndk`; use the NDK from the Unity
    install.
  - [x] Build `tinyverse-server` for the phone; push it to
    `/data/local/tmp/` and run `init` and `run --bind 127.0.0.1` there.
  - [x] Through `adb forward`, the Linux player and `tv-cli smoke` join it;
    a script runs; a restart keeps the world.
  - Done when the result, the binary's size and any build problem are
    recorded here.
  - Done December 14, 2026 on the A54 (SM-A546E, Android 16), master
    `17479b1`. Installed with the host's approval: Rust target
    `aarch64-linux-android`, `cargo-ndk` 4.1.2; NDK r27c from Unity
    6000.6.11f1 (Gradle was already installed and not needed).
    `cargo ndk -t arm64-v8a -P 26 build --release -p tv-server` built in
    2 min 15 s with no source change and no warning (rusqlite's bundled
    SQLite and every other dependency compiled as is). Binary: 14,293,672
    bytes; 10,028,264 stripped; 4,504,676 gzipped. On the phone, `init`
    made the world with mode 0600 files; `run --bind 127.0.0.1` served it.
    Through `adb forward tcp:17878 tcp:7878`: `tv-cli smoke` 23 passed, 0
    failed, 1 skipped (invite, no link), including a script reacting to a
    touch; an object created, the server stopped with SIGTERM (saved) and
    started again, and the object was still there; the Linux player
    (package of December 14) joined as a builder and left cleanly. The
    phone's `/data/local/tmp/tinyverse` and the forward were removed
    afterwards.

## AS1 — Several listeners and a host-side admin entry point

- [x] **AS1 `tv-server` serves on several addresses** (sections 3, 4)
  - Owns `tv-server/src/lib.rs` (listeners), a host-side admin module, and
    their tests.
  - [x] Listen on several addresses, each with or without TLS, and add or
    remove them while the world runs.
  - [x] An option that refuses every non-local peer (using
    [TODO_INTERNET.md](TODO_INTERNET.md) IN1's classification).
  - [x] Host-side calls for users, set role, kick, ban and unban while
    the world runs.
  - Done when tests cover adding and removing listeners with clients
    connected, the refusal, and each admin call.
  - Done December 14, 2026 on branch `as1-listeners`. `ServerHandle::add_listener`
    / `remove_listener` / `listeners()` (`tv_server::listeners`), `Tuning::local_only`
    (refused at accept, before TLS/HTTP; errors with internet mode), and
    `ServerHandle::admin()` -> `tv_server::admin::HostAdmin` (users, set_role,
    kick, ban, unban, applied live through the hub). Tests: `tests/listeners.rs`
    (7) and `tests/host_admin.rs` (6); `cargo test -p tv-server` and clippy
    pass; `cargo ndk -t arm64-v8a -P 26 build --release -p tv-server` builds.
  - The host's decision (December 14, 2026): the host-side admin may act on
    any user, owners included, but refuses to demote or ban the world's
    only owner who is not banned (`AdminError::LastOwner`), checked in the
    same store call as the change. Tests
    `the_only_owner_cannot_be_demoted_or_banned` and
    `the_host_may_act_on_an_owner_when_another_remains`.

## AS2 — The JNI crate

- [x] **AS2 `tv-server-android`** (section 3)
  - Owns `server/crates/tv-server-android/` and its tests.
  - [x] The calls of section 3 behind a plain Rust API, tested on Linux;
    a thin JNI layer over it.
  - [x] Log lines kept in a ring buffer for `logLines`.
  - Done when the Rust tests pass in `check.sh` and the library builds for
    `aarch64-linux-android`.
  - Done December 14, 2026 on branch `as2-android-lib`. Plain API
    `tv_server_android::Host` (`src/host.rs`), JNI layer `src/jni.rs`
    (class `net.tinyverse.server.NativeServer`, signatures in its module
    doc), log ring `src/logs.rs`. `tv-server` gained `Tuning::plain_first_listener`
    and `pub` `cli::init` / `cli::password`. Tests: 11 in
    `tv-server-android` (run by the workspace), `cargo test -p tv-server`
    unchanged; clippy passes; `cargo ndk -t arm64-v8a -P 26 build --release
    -p tv-server-android` builds `libtv_server_android.so` with the
    `Java_net_tinyverse_server_NativeServer_*` symbols exported (15.1 MB raw,
    10.4 MB stripped). No JNI
    test (no JVM here).

## AS3 — The minimal app

- [x] **AS3 Start one world in a foreground service** (sections 2, 5, 8)
  - Owns `android-server/` and `scripts/package-android-server.sh`.
  - [x] Gradle project, Kotlin, `net.tinyverse.server`, the library
    packaged in `jniLibs`.
  - [x] A `specialUse` foreground service with the notification and Stop;
    wake lock and Wi-Fi lock; the permissions of section 5.
  - [x] One world from a template, Start/Stop, the loopback and Wi-Fi
    addresses shown.
  - [x] The packaging script, signed with the release keystore from the
    environment, as the client's.
  - Done when the APK installs on the A54 and the phone's client joins
    `ws://127.0.0.1:7878/ws`.
  - Built December 14, 2026 on branch `as3-server-app`, not yet on a phone
    (the top box stays open). `android-server/` (AGP 9.5.3 with built-in
    Kotlin, Gradle 9.6.0 wrapper, JDK 17 from Unity, no AndroidX, plain
    views); `scripts/package-android-server.sh` produced the debug-signed
    `dist/tinyverse-server-0.1.0-arm64-debug.apk` (11.0 MB, holds
    `lib/arm64-v8a/libtv_server_android.so`, FGS type `specialUse`, the seven
    permissions of section 5). JVM unit tests pass (status JSON, Wi-Fi
    address choice). AS3's Wi-Fi rule is simple: the first private IPv4 of a
    Wi-Fi, non-cellular network at start; AS4 does hotspot and changes. The
    first world is "My world" from the `town` template.
  - Done December 15, 2026 on the A54 with the debug APK
    `dist/tinyverse-server-0.1.0-arm64-debug.apk` (built from master
    `a64c4ae`, SHA-256
    `87cea347a76fc783b25e1191a96e044a9747c038abc71088e60984a4c03d427c`):
    new world "phoneworld" (empty), Start (the one-time battery
    explanation, then Start anyway), a `specialUse` foreground service
    with its notification; the phone's client joined
    `ws://127.0.0.1:7878/ws` (2 ms).
  - Seen: in **New world** the template picker shows no name for the
    chosen template (only its description below), and the status bar
    icons are white on the app's white background.
    Fixed December 15, 2026: the picker uses its own adapter
    (`TemplateAdapter`) with explicit dark text and a white popup, and
    the app theme (`AppTheme`) sets `windowLightStatusBar` (and
    `windowLightNavigationBar` from API 27) with white bar colours.
    Checked on the A54 the same day (APK from `877fae9`, SHA-256
    `fa41e3d8e7cdfc9cc1b035f0972030b5f6c3339c7a7a80f83413b891ac2b4553`):
    the closed picker reads "Empty", the dropdown lists all seven
    templates legibly, and the status bar clock and icons are dark.

## AS4 — Networks

- [x] **AS4 Wi-Fi, hotspot, loopback, never mobile data** (section 4)
  - Owns the network code in `android-server/` and its tests.
  - [x] Choosing addresses: Wi-Fi and hotspot private IPv4, loopback;
    never a mobile-data interface; never IPv6; Kotlin unit tests with
    interface lists including `rmnet*` with `10.x` and public IPv6.
  - [x] Following Wi-Fi and hotspot changes while the world runs.
  - [x] `wss://` with the pin on Wi-Fi and hotspot, `ws://` on loopback.
  - [x] The A54's hotspot interface name and address range recorded here.
    A54 (Android 16, One UI), December 15, 2026: the hotspot is `swlan0`,
    `10.120.0.123/24` (the same address after the hotspot was turned
    off and on again), plus a public carrier IPv6 (`<carrier prefix>/64`,
    which changes with mobile data). Turning the hotspot on also turned
    the phone's Wi-Fi off.
    (December 15, 2026: the shell may not start the hotspot — `cmd wifi
    start-softap` is refused for uid 2000 — so it needs the owner to turn
    it on. The interface list shows `swlan0`, down while the hotspot is
    off.)
  - On the A54, December 15, 2026 (APK as in AS3): with Wi-Fi on the
    server listens on `192.168.50.100:7878` and `127.0.0.1:7878` only; a
    PC joined `wss://192.168.50.100:7878/ws#sha256=…` with the pin.
    Wi-Fi off: only `127.0.0.1:7878`, the app shows "Waiting for Wi-Fi or
    hotspot"; Wi-Fi on again: the Wi-Fi listener returns within seconds.
  - Done when the unit tests pass and the A54 serves on its hotspot.
  - Built December 14, 2026 on branch `as4-server-networks`; the top box
    and the A54 sub-box need the phone. `NetworkChoice` (plain Kotlin, 16
    JVM tests) picks Wi-Fi interfaces' private IPv4 plus hotspot candidates
    (up, private IPv4, not `lo`, not a cellular or VPN interface from
    ConnectivityManager, not named `rmnet*`, `ccmni*`, `pdp*`, `wwan*`,
    `v4-rmnet*`, `tun*`, `ppp*`, `wg*`, `ipsec*`, `tap*`); never IPv6,
    link-local or CGNAT. `ServerService` re-scans on a network callback, the
    `WIFI_AP_STATE_CHANGED` and tether broadcasts (plus a re-scan 5 s later)
    and every 30 s, debounced 1 s, and calls `setListeners` only when the set
    changed. `wss://` with the pin on network listeners and plain `ws://` on
    loopback were read in `host.rs` (`add_listener(.., true)`; status marks
    TLS listeners `network`). On the phone read off: `adb logcat -s
    TinyverseNet` shows each change as "listeners: <ip> on <iface> (Hotspot)"
    plus every up interface with its addresses; record the hotspot interface
    name and range here.

## AS5 — Screens

- [x] **AS5 Worlds, people, password, log, settings** (sections 6, 7)
  - Owns the UI in `android-server/`.
  - [x] Worlds: new from a template, import and export as `.zip`, delete.
  - [x] World: addresses with Copy and QR codes; "Open Tinyverse".
  - [x] People: set role, kick, ban, unban.
  - [x] Password, log, port.
  - [x] Battery-optimisation explanation and shortcut to the setting.
  - Done when each screen works on the A54 and a world moves Linux →
    phone → Linux by export and import.
  - Dark by default from December 15, 2026 (branch `server-app-dark`):
    `AppTheme` is dark in the client's palette (`Theme.uss`: ink
    background, blue accent) with light status and navigation bar icons,
    dark dialogs and a theme-coloured template picker; Settings has a
    "Light theme" switch (off by default, stored in the app's preferences,
    applied at once by recreating the activity) that gives today's look.
    QR codes stay black on white with a 4-module quiet zone. Needs a look
    on the phone.
  - Built December 14, 2026 on branch `as5-server-screens`; the sub-boxes
    are ticked for code and JVM tests, the top box needs the phone. One
    activity (`MainActivity`) with a stack of screens (Worlds, World, People,
    Password, Log, Settings) and its own Back; the service starts the world
    named in the Intent, on the port from Settings (default 7878, 1024 to
    65535). QR codes: ZXing `core` 3.5.3 rendered to a Bitmap. "Open
    Tinyverse" copies the address and launches `net.tinyverse.app`
    (`<queries>` entry; a dialog if it is not installed).
  - **Zip format** (`WorldZip.kt`): one folder named after the world holding
    the world directory's files, exactly what `cd worlds && zip -r town.zip
    town` makes on Linux: `town/world.toml`, `town/world.db`, `cert.pem`,
    `key.pem`, `owner.token`, `template.txt` and any other file. `-wal` and
    `-shm` are left out when empty or absent, included otherwise. Export
    only while that world is stopped ("Stop the world to export it").
    Import accepts that layout or the same files at the top level (name from
    the zip's file name), needs `world.toml` and `world.db`, names the world
    after the folder, made unique ("town 2"). Safeguards: extracted into a
    staging directory first and moved into `worlds/` only when valid; absolute
    paths, `..`, backslashes and colons refused; the canonical path of every
    file checked to lie inside the staging directory; entries are always
    written as plain files, so a symlink entry cannot become a link; the
    real unpacked bytes are capped at 1 GiB and entries at 1000; the staging
    directory is removed on any failure.
  - **Internet mode on import:** a world whose `world.toml` has `internet =
    true` would refuse to start on the phone. Import offers "Turn it off"
    (rewrites that one line to `false` in the phone's copy; "Leave it" keeps
    it, and Start then shows the library's message). Chosen over only
    showing the message because it avoids a dead end with no way to edit the
    file on the phone.
  - **Battery:** the first Start shows an explanation with "Open the
    setting" (`ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS`, needs no
    permission; tap Start again afterwards) or "Start anyway"; either
    way it is remembered and not shown again.
  - **Checked on Linux:** a world made by `tinyverse-server init`, zipped with
    `zip -r`, imported by `WorldZip`, exported again, unzipped and served by
    `tinyverse-server run --bind 127.0.0.1` (it listened; only warnings that
    unzip dropped the 0600 modes). Kotlin tests: 25 (zip validation, export
    list, round trip, name rules, JSON of worlds/templates/users/log, log
    cap, port rule, plus AS3's).
  - December 15, 2026, Galaxy A54 (SM-A546E, Android 16), debug server APK
    SHA-256 `f43f3e8a648dcf1d38d3fe781a0ceaeb94626e000bed89d0625cc4d235ee88a2`.
    The Light theme switch changed the background and kept its new value
    through activity recreation. The original theme was restored. The
    template picker listed Empty, Room, House, Town, Island and Hills.
    Created a disposable Empty world, opened its People, Password and Log
    screens, started it, checked the loopback and network sections, then
    stopped and deleted it. Existing worlds were left alone.
  - Linux → A54 → Linux ZIP round trip passed on the same APK. Created a
    Room world on Linux, used the Android file picker to import it, then
    exported the stopped world through the save picker. The returned
    `world.toml`, `world.db` and `owner.token` matched byte for byte. Linux
    hosted and shut down the returned world cleanly. The original and
    returned Room worlds both hit the default 50-object `Observe` limit in
    `tv-cli smoke`. A scratch copy of the returned world with a 256-object
    limit passed all 23 applicable checks, with the invite check skipped.
    Removed the test world and ZIPs from the phone afterwards.
  - People and Password passed on the same A54 APK, using disposable worlds
    and PC clients over USB forwarding. People changed a connected user
    from Builder to Visitor and back, and Kick disconnected it. Ban
    disconnected another connected user and marked it banned. Unban
    cleared the ban in People. Setting the join password left the running
    world open. After restart the server refused a passwordless join and
    accepted the new password. Clearing the password also applied at the
    next start, after which passwordless join succeeded again.
  - First-start battery-settings shortcut passed on December 16, 2026, on a
    fresh install of the release server APK (below): the prompt appeared
    at the first Start, "Open the setting" opened the app's battery page,
    and Back returned to the app with no exemption granted. WF2 records
    that "Open Tinyverse" brought the client to the foreground.
  - QR test preparation on the same APK in an Android 36 emulator: the
    running server displayed a QR code. ZXing decoded the captured code
    and matched it against the URL shown on the World screen. The Unity
    client on the physical A54 also joined the emulator's world using
    its Connect screen and a forwarded USB address. The emulator observed
    the phone's test player.
  - QR camera scan passed on December 16, 2026, on the A54 with the debug
    client that opens world links (APK SHA-256 `2aa2b53c…`): the Camera app
    read a QR code of a LAN world's `ws://` address, the link opened
    Tinyverse with the address filled in, and Connect joined the world
    (confirmed by the owner and the server's log).

## AS6 — On the phone

- [ ] **AS6 The acceptance checks of section 10 on the A54**
  - [x] Server only, with the screen off for 10 minutes.
  - [x] Both apps: loopback with Wi-Fi on and off; becoming owner.
  - [ ] Hotspot, with mobile data on and off.
  - [x] Never on mobile data (`ss -ltn`, a connection to the mobile IPv6
    address fails).
  - [ ] Network changes with people in the world.
  - Skipped December 17, 2026, by the host's decision: the two hotspot
    boxes need a second device joining through the phone's hotspot
    (none available, and the PC's network is not to be changed for
    this). The Wi-Fi half of "network changes" passed on December 15
    (below), and the hotspot behaviour itself was recorded on December
    15 apart from a second device; what stays unconfirmed is the
    hotspot label fix ("To confirm on the phone" above) and the
    second-device joins.
  - December 15, 2026, A54, server APK `87cea347…` and client APK
    `bb285e67…` (both debug; full hashes in AS3 and
    [TODO_ANDROID_WIFI.md](TODO_ANDROID_WIFI.md) WF2):
    - Screen off 10 minutes, server only (client closed, no battery
      exemption): the phone was dozing throughout; every minute the PC
      found port 7878 open on Wi-Fi, a PC player stayed in the world and
      the foreground service stayed up. Battery 71 → 73 %, 33.6 → 32.3 °C.
      Not ticked: the phone was on USB power the whole time, and Android
      does not deep-doze while charging; repeat unplugged.
    - Loopback: joined with Wi-Fi on and with Wi-Fi off (client setting
      off); People → the user → Make owner; the client then showed the
      owner badge.
    - Mobile data: with Wi-Fi off, `ss -ltn` lists only
      `127.0.0.1:7878` (and a system `*:6100`); from the phone, port 7878
      on both `rmnet` IPv6 addresses and `192.0.0.4` refuses, loopback
      accepts.
    - Network changes: a PC player on Wi-Fi and the phone's player on
      loopback; Wi-Fi off dropped the PC player (the phone's player stayed
      and its list showed it gone); Wi-Fi on brought the listener back and
      a PC player rejoined. The hotspot half waits for the hotspot.
    - Hotspot (server APK `fa41e3d8…`, from `877fae9`), turned on and off
      by the owner: the server listens on `10.120.0.123:7878` and
      `127.0.0.1:7878` only; from the phone, port 7878 on the hotspot
      address and loopback accepts, and on the hotspot's IPv6, every
      `rmnet` IPv6 and `192.0.0.4`/`192.0.0.5` refuses. Mobile data off
      (`svc data disable`): the hotspot listener stays and accepts; data
      on again: unchanged, still no IPv6 listener. Hotspot off: the
      listener goes, the app shows "Waiting for Wi-Fi or hotspot", the
      world keeps running on loopback; hotspot on: the listener is back
      within seconds. Not done: a second device joining through the
      hotspot (none available; the PC's network is not to be changed).
    - Seen: the app labels the hotspot address "Wi-Fi".
    - Fixed December 15, 2026 (branch `server-app-dark`): the label came
      only from ConnectivityManager's transport, so an interface it
      reports with Wi-Fi transport (the A54's hotspot `swlan0`) was
      labelled "Wi-Fi". `NetworkChoice` now also classifies by name
      (`swlan*`, `ap*`, `softap*`, `wlan1`+, p2p, USB, Bluetooth) as a
      hotspot, and the service redraws labels when a kind changes. JVM
      test for `swlan0`, `ap0`, `wlan1`. To confirm on the phone.
    - Unplugged, December 15, 2026 (server APK `f43f3e8a…` from
      `e5c19f5`, dark theme; client debug APK `bb285e67…`), driven over
      ADB on Wi-Fi (`adb tcpip`, switched back to USB afterwards):
      - Thirty minutes, three players, scripts: the world "phoneworld"
        with three signs running `scripts/lua/clock.lua` (every second);
        the phone's own client on loopback in front, plus two PC bots on
        Wi-Fi (`tv-cli bot circle`, 10 Hz, and `bot wander`). 06:51–07:22:
        battery 100 → 92 % (about 16 % an hour, screen on and the client
        rendering), temperature 35.0 → 38.6 °C rising slowly, server CPU
        3.6–5.6 % of a core, client about 100 %. Port open, both bots in,
        the client in front at every 3-minute sample.
      - Then server only with the screen off for 10 minutes (client
        closed, the circling bot still in, no battery exemption):
        dozing throughout, the port open, the bot in and the foreground
        service up at every minute; battery 92 → 90 %, 38.6 → 36.4 °C,
        server CPU 1.6–2 %.
    - Still waiting for a second device through the hotspot — skipped by
      the host's decision on December 17, 2026 (note above). AS5 records
      the completed picker and Linux → phone → Linux checks.
    - December 16, 2026, debug server APK `a3c53c2a…`, on a Wi-Fi that hands
      out `100.64.0.0/10` addresses: the server listened on the Wi-Fi
      address and `127.0.0.1` only, showed the `wss://` address with its QR
      code, and a PC joined the world over Wi-Fi with the pin.
    - Release builds, December 16, 2026, fresh installs on the A54: server
      APK `6005c1ba…` and client APK `7bb210a0…`. A new world started, a PC
      joined it over Wi-Fi with the pin, and a `ws://` link opened the
      client, which joined the world on loopback.
    - Release rebuild, December 16, 2026, of the 0.3.0 builds after the
      Material 3 screens (`65df474`) landed and the packaging script's
      native-library check was fixed (`b2c1237`): server APK `1bf4eaf7…`
      and client APK `276e4da8…`, release-signed with the release key.
      Both were installed on the A54 (replacing the 04:38 installs, whose
      hashes were `83983caa…` and `24a094af…`), and the server was checked
      on it the same day. A new world "phonecheck" was made from the Empty
      template; it started with the `specialUse` foreground service and its
      ongoing notification, was stopped (the service gone) and started again
      with object 9 "persist-box" (at 2,1,2) surviving the restart. The
      server listened on `100.64.65.39:7878` (Wi-Fi, a 100.64.0.0/10 network
      the PC also joins) and `127.0.0.1:7878` only, serving TLS; `tv-cli`
      from the PC joined over Wi-Fi with the certificate fingerprint
      `8bc443…1083` pinned, and `tv-cli smoke` passed 22, 0 failed, 2 skipped
      (admin and invite: no owner token or invite link). The Worlds screen,
      the New world dialog and the World screen rendered as Material 3.
    - December 17, 2026, the remaining checks on the same release APKs
      (server `1bf4eaf7…`, client `276e4da8…`), on a home Wi-Fi the phone
      and the PC share (same /24; addresses left out per the privacy
      scan). The People,
      Password and Log screens of "phonecheck" opened and rendered, and
      Export opened the system save dialog. Phone → Linux: the stopped
      world exported as a six-file zip (`world.toml`, `world.db`,
      `owner.token`, `cert.pem`, `key.pem`, `template.txt`; no
      `-wal`/`-shm`), and Linux hosted the returned world with the
      phone's certificate, `tv-cli smoke` passing 23, 0 failed, 1 skipped
      (invite needs a fresh link; admin passed with the owner token).
      Linux → phone: a room world with marker object 192
      "roundtrip-marker" at (3,1,4), zipped with `zip -r`, pushed to
      Download and imported through the file picker — the picker's search
      misses a freshly pushed file, so it was found by scrolling the
      list. The imported world started on the phone with a freshly
      generated certificate (`d6ebb5cc…1d17`); the PC joined over Wi-Fi
      with that pin, and object 192 was there at its position with its
      original owner. A deep-linked `wss://…#sha256=…` VIEW intent opened
      the client's Connect screen with the address filled in; Connect
      logged "welcomed to 'roundtrip' as avatar 200 (Builder)". The
      roundtrip world was stopped and deleted again and the zips removed
      from Download; "phonecheck" remains, stopped, as before.
  - [x] Thirty minutes, three players, scripts: battery and temperature.
  - Done when each check is recorded with the APK's SHA-256.
