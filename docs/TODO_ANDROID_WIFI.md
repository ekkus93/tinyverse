# Android client: Wi-Fi by default — TODO

> Commit ids cited below from December 14–15, 2026 were changed by a history rewrite; [COMMIT_MAP_2026-12-15.md](COMMIT_MAP_2026-12-15.md) gives the new id for each.

Planned on December 14, 2026 at `401683b`. Requirements are in
[SPEC_ANDROID_WIFI.md](SPEC_ANDROID_WIFI.md); section numbers below refer
to it.

## Work order

```
WF0 probe on the phone ──> WF1 the setting and the binding ──> WF2 on the phone
```

- Each Unity task runs in its own worktree. Device steps need the host and
  the A54; ask before using the phone.
- At every merge: `scripts/check.sh`, EditMode and PlayMode, and the
  Android packaging test.

## WF0 — Probe

- [ ] **WF0 Confirm the binding works for the client's sockets**
  - Owns a throwaway branch; nothing is merged.
  - [ ] A debug APK that binds the process to Wi-Fi and joins a world:
    traffic goes over Wi-Fi when that Wi-Fi has no internet and mobile
    data is on (checked with the server's log of the peer address and
    `adb shell dumpsys connectivity`).
  - [ ] Whether `127.0.0.1` still connects while bound.
  - Done when both answers are recorded here; section 3 is adjusted if
    loopback needs the binding cleared.
  - Skipped December 14, 2026, by the host's decision: the test needs a
    Wi-Fi with no internet that both the phone and the PC can join, and
    there is none. The PC's only internet is its Wi-Fi card, so it cannot
    make its own hotspot without going offline, and the home Wi-Fi keeps the
    phone and the PC apart. WF1 is built from Android's documented
    behaviour instead, and clears the binding for a loopback world (section
    3), so the loopback answer no longer matters. The "Wi-Fi with no
    internet" case stays in WF2, waiting for a suitable network.

## WF1 — The setting and the binding

- [ ] **WF1 "Allow mobile data" and Wi-Fi binding** (sections 2–4)
  - Owns `Bootstrap/Plugins/Android/TinyverseNetwork.androidlib/`, its
    glue in `Bootstrap/`, the setting in `UI/` (Settings) and its
    persistence, the connect screen's message, and their tests.
  - [x] The library: find Wi-Fi or Ethernet, bind; clear with the setting
    on; follow network changes; `ACCESS_NETWORK_STATE`.
  - [x] The rule in plain C#, with EditMode tests for the table in
    section 2.
  - [x] Settings: "Allow mobile data", off by default, saved.
  - [x] Connect refused with the message when no allowed network;
    loopback always allowed.
  - [x] Reconnect waits with "Waiting for Wi-Fi…" and never moves to mobile
    data by itself.
  - [x] Linux unchanged (its suites pass).
  - Done when the suites pass and a release APK builds.
  - Done December 14, 2026 on branch `wf1-wifi-binding`. EditMode 1160/1160;
    PlayMode 730 run, 707 passed, 21 skipped, 2 failed
    (`BuildTouchscreenSessionTests.UndoAndRedoButtonsRevertAndRepeatAFingerMove`,
    `GuardedUndoLiveTests.UndoOfACreateIsRefusedWhenTheOwnerLinkedItAndWorksOnceUnlinked`,
    neither touches the network; not compared against a baseline run); the
    new tests all pass. A debug-signed APK builds with `ACCESS_NETWORK_STATE`
    and the library in it: `dist/tinyverse-0.2.0-arm64-debug.apk`, SHA-256
    `cd6095a9cd2be6ce7485cbbfe810a2b054ac765a80814be4c1ed248608e1ab05`. The
    release-signed APK build is left to the host. Not run on a phone: the
    JNI calls from a reconnect thread, and a VPN over Wi-Fi, are WF2's to
    check.
  - Fail safe, the host's decision (December 14, 2026): a binding that
    fails, a library that cannot start, or a failed question to it counts
    as "no Wi-Fi", so a connection is refused rather than sent unbound
    (which could mean mobile data); loopback and "Allow mobile data" still
    connect. Rerun after that change: EditMode 1162/1162; PlayMode 730 run,
    709 passed, 0 failed, 21 skipped (the two undo failures above did not
    recur; master's PlayMode also passed, 703/0/21); debug-signed APK built,
    SHA-256 `5791b0c442f37117d35faab660542852afa0b4bade84787fc34d4f46d4652dd9`.
    The release-signed build, the last part of "done when", is the host's.

## WF2 — On the phone

- [ ] **WF2 Check every case on the A54** (section 6)
  - [x] Wi-Fi: joins a LAN world.
  - [x] Wi-Fi off, mobile data on, setting off: refused with the message.
  - [x] Setting on: joins a world reachable from the internet over mobile
    data (by invite once [TODO_INTERNET.md](TODO_INTERNET.md) IN9 is
    possible; otherwise recorded as waiting).
  - [ ] Wi-Fi with no internet: joins, and the traffic stays on Wi-Fi.
  - [x] Wi-Fi drops in a world: waits, rejoins when it returns.
  - [x] Loopback with Wi-Fi off, once the server app exists
    ([TODO_ANDROID_SERVER.md](TODO_ANDROID_SERVER.md)); otherwise recorded
    as waiting.
  - Done when each case is recorded with the APK's SHA-256.
  - December 15, 2026, A54, debug client APK
    `dist/tinyverse-0.2.0-arm64-debug.apk` (built from master `94fd4ce`,
    SHA-256 `bb285e677bc89c8fbd22ceabd420df0d6e05b0d1b09900e5c26187c5fb509058`):
    - Wi-Fi LAN: joined the PC's world with the password over the home
      Wi-Fi (during IN9, `class=local`), and a plain `ws://` LAN world.
    - Setting off, Wi-Fi off, mobile data on: "You're not on Wi-Fi.
      Connect to Wi-Fi, or turn on Allow mobile data in Settings."
    - Setting on: joined the PC's world from the internet by invite over
      mobile LTE (IN9).
    - Wi-Fi off in a LAN world (setting off): "Waiting for Wi-Fi…" and
      "Connection lost. Reconnecting…", no mobile data used; Wi-Fi back:
      "Reconnected.", the server saw the same user rejoin.
    - Loopback to the phone's server app: stayed connected when Wi-Fi went
      off, and joined afresh with Wi-Fi off and the setting off.
    - Not done: Wi-Fi with no internet needs a second Wi-Fi network (the
      PC's network is not to be changed).
    - Seen: "Open Tinyverse" in the server app brings the client to the
      front; when the client is still in an unreachable world it first
      keeps reconnecting (8 tries) before the address can be pasted.
