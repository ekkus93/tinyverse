# Android client: Wi-Fi by default — TODO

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
  - [ ] The library: find Wi-Fi or Ethernet, bind; clear with the setting
    on; follow network changes; `ACCESS_NETWORK_STATE`.
  - [ ] The rule in plain C#, with EditMode tests for the table in
    section 2.
  - [ ] Settings: "Allow mobile data", off by default, saved.
  - [ ] Connect refused with the message when no allowed network;
    loopback always allowed.
  - [ ] Reconnect waits with "Waiting for Wi-Fi…" and never moves to mobile
    data by itself.
  - [ ] Linux unchanged (its suites pass).
  - Done when the suites pass and a release APK builds.

## WF2 — On the phone

- [ ] **WF2 Check every case on the A54** (section 6)
  - [ ] Wi-Fi: joins a LAN world.
  - [ ] Wi-Fi off, mobile data on, setting off: refused with the message.
  - [ ] Setting on: joins a world reachable from the internet over mobile
    data (by invite once [TODO_INTERNET.md](TODO_INTERNET.md) IN9 is
    possible; otherwise recorded as waiting).
  - [ ] Wi-Fi with no internet: joins, and the traffic stays on Wi-Fi.
  - [ ] Wi-Fi drops in a world: waits, rejoins when it returns.
  - [ ] Loopback with Wi-Fi off, once the server app exists
    ([TODO_ANDROID_SERVER.md](TODO_ANDROID_SERVER.md)); otherwise recorded
    as waiting.
  - Done when each case is recorded with the APK's SHA-256.
