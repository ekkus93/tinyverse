# Commit ids changed on December 15, 2026

On December 15, 2026 the 41 commits after `cb24561` were rewritten to take
two pieces of personal information out of `docs/TODO_INTERNET.md` and
`docs/TODO_ANDROID_WIFI.md` (a phone's carrier address and a home Wi-Fi
network's name). Nothing else changed: every commit keeps its message,
author, date and files, but has a new id. The docs written before the
rewrite cite the old ids (for example "built from `185dcf7`"); this table
gives the new id for each.

| Old id | New id | Commit |
|---|---|---|
| `3429e05` | `378f396` | Android Wi-Fi: WF0 skipped (no Wi-Fi without internet to test on); loopback worlds clear t |
| `56583f8` | `33bbf34` | Android: Wi-Fi by default, with an Allow mobile data setting (WF1) |
| `8de6b3b` | `bd073a2` | WF1: fail safe - a failed Wi-Fi binding or library refuses the connection instead of letti |
| `2dd7be5` | `cfedd49` | WF1: record the fail-safe rerun; the release build is still the host's |
| `4b4c58b` | `2399430` | Merge wf1-wifi-binding: Wi-Fi by default, Allow mobile data, fail safe (WF1) |
| `58322b9` | `de7828a` | AS0 done: the server builds for Android unchanged and runs on the A54 |
| `9260ad5` | `025e05a` | tv-server: several listeners, local-only option, host-side admin calls (AS1) |
| `0342827` | `75a6d61` | AS1: the host-side admin refuses to demote or ban the world's last owner |
| `e7a69f0` | `dd48f7e` | Merge as1-listeners: several listeners, local-only option, host-side admin with a last-own |
| `c4cefec` | `1e90462` | AS2: tv-server-android, a plain Rust host API and a JNI layer for the Android server app |
| `563e70a` | `f29a42d` | Merge as2-android-lib: the native library for the phone server app (AS2) |
| `b866547` | `2c3d4c1` | AS3: minimal Tinyverse Server app, foreground service and packaging script |
| `e2bea6f` | `9966f4d` | Merge as3-server-app: the minimal Tinyverse Server app and its packaging script (AS3, phon |
| `6d1d6ad` | `91fa9b4` | AS5: Tinyverse Server screens (worlds, world, people, password, log, settings), zip export |
| `7c22946` | `f2c6f92` | Merge as5-server-screens: worlds, people, password, log, settings, export and import (AS5, |
| `08903d6` | `98f4e2c` | README: invite links, Wi-Fi only with Allow mobile data, and the coming server app |
| `4568277` | `4c45875` | Android server AS4: network rule (Wi-Fi, hotspot, never mobile data), following changes |
| `cb5c3e2` | `6b92133` | Merge as4-server-networks: Wi-Fi and hotspot listeners, never mobile data (AS4, phone chec |
| `9ec87a2` | `427f777` | Dependencies: serde_json 1.0.157 for RUSTSEC-2026-0649/0650/0659, and replace yanked serde |
| `763221e` | `ad01a54` | Merge deps-audit: serde_json security update, yanked crates replaced |
| `60683cb` | `baab4ef` | IN8 deferred: script tick budget, outbound byte cap, reissue ends old-token sessions, name |
| `94fd4ce` | `2ca8f2a` | Merge in8-deferred: script budget per tick, outbound byte cap, reissue ends old sessions,  |
| `37a3730` | `ee08fc1` | IN7: the guide's screenshots are taken during IN9 |
| `ddabe4c` | `0783977` | Fix review P1-P4, P6, P7: charge numeric-string counts, pattern class length and gsub repl |
| `185dcf7` | `46faf5a` | Merge review-p-fixes: script charges for numeric strings, long patterns and replacements;  |
| `93b8125` | `a6267ba` | IN9 done from outside on mobile data; the guide's Host screen screenshots (IN7) |
| `b195999` | `1aa63a1` | Host screen: three-way stop-hosting question, disabled toggle tick, log keeps following |
| `744e04f` | `51b297e` | Tests: answer the three-way stop-hosting question, use distinct user names |
| `3ce5c69` | `1dba09d` | Merge host-screen-fixes: three-way stop-hosting question, disabled toggle tick, log keeps  |
| `56e0348` | `94e3d16` | Phone checks: WF2 cases, AS3 done, AS4 and AS6 partly, on the A54 |
| `55276cc` | `642693a` | IN9 notes: the disabled-toggle tick is still missing on screen |
| `8372192` | `72c759c` | UI: draw our own checkmark image on checked toggles, so a disabled toggle shows its tick |
| `0c53b41` | `12a7464` | Merge toggle-tick: our own tick image, so disabled checked toggles show their tick |
| `9f98d31` | `39ba6c1` | Server app: readable template picker, dark status bar icons on the light theme |
| `147997b` | `8fba2d2` | Merge server-app-ui: readable template picker, dark status bar icons in the server app |
| `1898a39` | `f6bc10a` | AS3: the server app's picker and status bar fixes checked on the A54 |
| `f007c56` | `62ee4d4` | AS4 done: the A54's hotspot is swlan0; AS6 hotspot checks without a second device |
| `79c4fb6` | `b2d4ebe` | Server app: dark theme by default with a Light theme switch; hotspot interfaces labelled H |
| `2d084ca` | `ff09441` | Merge server-app-dark: the server app is dark by default with a Light theme switch; hotspo |
| `d66c2c8` | `810069d` | AS6: thirty minutes with three players and scripts, and ten minutes screen off, unplugged  |
| `71e492f` | `0bfc132` | Docs: drop the phone's carrier address and the home Wi-Fi name |
