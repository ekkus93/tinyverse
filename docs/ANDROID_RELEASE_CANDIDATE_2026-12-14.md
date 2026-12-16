# Android release candidate, December 14, 2026

The evidence for AF8, AF9 and AF10 in
[TODO_ANDROID_RELEASE_AUDIT_FIXES.md](TODO_ANDROID_RELEASE_AUDIT_FIXES.md)
and [TODO_ANDROID_RELEASE_FIXES.md](TODO_ANDROID_RELEASE_FIXES.md), and for
the AF7 device check. Everything here refers to one candidate.

## The candidate

- Source: master `309f596`. It differs from `8b121fd`, where the automated
  gate ran, only in `docs/TODO_ANDROID_RELEASE_AUDIT_FIXES.md`.
- APK: `dist/tinyverse-0.2.0-arm64.apk`, 58,635,739 bytes, SHA-256
  `a10aa041c6ed1a7d420ae1577c97b6aae91c6fbe34ad7c85e2482b816f51af87`.
- `net.tinyverse.app`, version name 0.2.0, version code 200; min SDK 26,
  target SDK 36; `arm64-v8a`.
- Signer: `apksigner verify -v --print-certs` verified it with APK
  Signature Scheme v2, one signer, `CN=Tinyverse`, RSA 4096, certificate
  SHA-256 `a9f4145ab3de06375cad48f528c05df420f87df47d0313d6de5c67e8e626ff8a`.
  That is the new release key made on December 14, 2026; see
  [the signing guide](ANDROID_RELEASE_SIGNING.md#key-history). It is not
  the key that signed the confirmed 0.2.0 APK.
- Built by the host with `scripts/package-android.sh` (release keystore,
  "signing with the release keystore", 0 errors, 0 warnings). The build
  left the usual edits in `client/Assets/Settings` and
  `client/ProjectSettings/ProjectSettings.asset`, which were checked out.
- Automated gate on `8b121fd` and the Linux package: recorded under AF8 in
  [TODO_ANDROID_RELEASE_AUDIT_FIXES.md](TODO_ANDROID_RELEASE_AUDIT_FIXES.md).

## Setup

- Phone: Galaxy A54, SM-A546E, Android 16 (API 36), build
  `BP4A.251205.006.A546EXXSNFZJ3`, battery saver off, Wi-Fi on, mobile data
  on.
- The 0.2.0 APK under the old key was uninstalled first (an update across
  keys does not install), then the candidate was installed. The installed
  `base.apk` pulled back from the phone has the same SHA-256.
- Server and second client: the Linux package of `8b121fd` (SHA-256
  `31eccc5f…e879`), extracted into a scratch directory.
  - A fresh `town` with a join password, served over `wss://` with a
    self-signed certificate on the LAN at `192.168.50.210:7882`; the phone
    joined with the pinned `wss://…#sha256=d6ab4713…a700` address. A
    second fresh `town` served plain `ws://` on port 7883.
  - The Linux player joined the TLS world as `Linux`, under Xvfb; it was
    driven and screenshotted with `xdotool` and `ffmpeg`.
  - The phone joined as `Phone`, user `978be392-d62d-4319-a751-c9b6f3de9d4b`.
- `adb logcat` ran for the whole session.

## Device checks (AF8)

- **Connect.** A fresh install shows an empty Connect screen and
  "Tinyverse 0.2.0". The pinned `wss://` address with the password joined
  at once: Connected, 13 ms.
- **Mobile SSAO.** Settings › Display has only Graphics quality ("Mobile")
  and Interface size; there is no ambient occlusion setting.
- **Fly layout.** In fly mode Up stays where it was, Down appears below it,
  and both are clear of the view cube.
- **Build Undo.** A box placed on the phone (object 491, `#6ca5d9`). After
  each step the server's colour (read with `tv-cli look`) matched the
  phone:
  - One colour edit `#bdcad6`; Undo `#6ca5d9`; Redo `#bdcad6`.
  - Two colour edits sent back to back without waiting (`#88b1d6`, then
    `#398bd6`): Undo `#88b1d6`, Undo `#bdcad6`, Redo `#88b1d6`, Redo
    `#398bd6`.
- **Touch (AF7).** See AF10: the host's two-finger overlap on the counter
  left its count unchanged, and one deliberate tap advanced it once.
- **Upload reset.** Box 491 selected, files picked in Android's picker:
  - `af8-too-big.png` (787,252 bytes): after the pick the app reconnected
    with the box still selected and the file name beside Choose…. Upload
    showed "The picture is larger than the 512 KiB limit."; the panel
    cleared the chosen file and Upload stayed enabled.
  - Retry with `af8-small.png` (4,191 bytes): the server stored asset
    `af8-small` for the phone's user; the panel said "Uploaded af8-small";
    with `af8-small` typed in Picture the box showed it on the phone and on
    Linux.
- **logcat.** No crash, no ANR and no Unity exception. Errors were only
  startup noise: Unity's lookup of the Play asset-pack class (not used),
  gralloc format probing, and the keyboard's `SpannableStringBuilder`
  zero-length span warnings.

## Reconnect (AF9)

Wi-Fi switched with `cmd wifi set-wifi-enabled`, pause with HOME, resume
with `am start`. With Wi-Fi off the phone falls back to mobile data, so
each attempt runs out its 10 s connect timeout.

- **Run C, automatic fallback.** Wi-Fi off at 04:21:18 ("connection lost,
  reconnecting"); HOME at +150 s; Wi-Fi on at +210 s; resume at +222 s
  (04:25:00.83). On resume the app handled the give-up ("Could not
  reconnect after 8 attempts: Connecting timed out after 10 s",
  04:25:01.25), logged `[App] rejoining wss://192.168.50.210:7882/ws#…` at
  01.56 and was welcomed as avatar 502 at 02.14. The server shows the same
  user `978be392…` joining at 12:25:02.11 UTC. Exactly one rejoin in both
  logs.
- **Run A, window expired, manual join.** Wi-Fi off at 04:25:44; HOME at
  +5 s; resume at +12 s. Give-up at 04:29:05 (+201 s): the Connect screen
  with "Disconnected: Could not reconnect after 8 attempts: Connecting
  timed out after 10 s." Wi-Fi on at +215 s; no automatic rejoin by +240 s.
  A double-tap on The Town in Recent worlds joined at 04:29:56 as the same
  user, avatar 503.
- Wi-Fi was left on, as before the test.

## Scripted touch (AF10)

- Fixture: `touch-test`, object 485, `scripts/lua/counter.lua`, made per
  the [device checklist](ANDROID_CHECKLIST.md) in the fresh TLS `town`
  before the phone joined; starting count "Pressed 0 times".
- The host's first try did not reach it: at its checklist position the
  disc was hidden behind the phone's own avatar, whose collider blocks
  taps. The owner moved it (`tv-cli update 485 --pos=0.3,0.1,-12.3`) into
  open view, still at 0.
- Two-finger overlap by the host on the disc: count unchanged.
- One physical finger tap by the host: "Pressed once"; one chat line
  "touch-test: Phone pressed the button. That makes 1." on the phone and
  on Linux.
- One Linux click: "Pressed 2 times"; one chat line "touch-test: Linux
  pressed the button. That makes 2." on both clients.

## Findings

Found during this walkthrough; none blocks the checks above. Their fixes go to
branch `chat-box-fixes`, which makes a new candidate.

- The collapsed chat box clips long lines: a long object message wraps in a
  narrow column beside its badge and name, and only its last line ("2.")
  shows.
- The chat box's collapse button ("+" / "—") overlaps the first line. The
  host asked for ▲ / ▼ instead.
- Android Back while the chat keyboard is up hides the keyboard and also
  opens the in-world menu.
- Once the host got the soft keyboard with no chat box above it (Unity
  logged "Timeout while waiting for keyboard to become visible"). Not
  reproduced: from the chat button the box sits above the keyboard.
- Not a bug: a file pick that keeps the app away longer than the server's
  idle timeout plus the 30 s return window shows others "Phone left." and
  "Phone joined." (the first pick took 52 s). Quick picks stay silent.
- Not a bug: `tv-cli` as the owner is a human user, so its first visit was
  announced ("owner joined.") and its quick returns were not.

## C1 candidate recheck

The chat-box fixes of C1 made a second candidate. The automated gate on
`b02c8ea` is recorded under C1 in
[TODO_ANDROID_RELEASE_AUDIT_FIXES.md](TODO_ANDROID_RELEASE_AUDIT_FIXES.md).

- Source: master `758386e`, which is the gated `b02c8ea` plus docs only.
- APK: `dist/tinyverse-0.2.0-arm64.apk`, 58,639,171 bytes, SHA-256
  `00f950c63b4968c246ca5999988f47d1c4518d6ed583998551f20aec28ad7f85`;
  `net.tinyverse.app` 0.2.0 (code 200), min SDK 26, `arm64-v8a`.
- Signer: `apksigner` verified it with scheme v2, one signer, `CN=Tinyverse`,
  RSA 4096, certificate SHA-256 `a9f4145a…26ff8a`, the same release key as
  the first candidate. It was installed over that candidate, which kept the
  app's data.
- Setup: a fresh `town` from the extracted Linux package of `b02c8ea`, with
  a join password, `--self-signed`, and the `touch-test` counter (object
  485) at (0.3, 0.1, −12.3). The Linux player of the same package joined as
  `Linux`.
- Network: on December 14 the phone and the PC, both on the same Wi-Fi
  access point, could not reach each other (ARP failed both ways; both
  reached the router), even after the phone's Wi-Fi was turned off and on.
  So the server was bound to 127.0.0.1 with the same certificate, and the
  phone reached it through `adb reverse tcp:7884 tcp:7884` with the pinned
  `wss://127.0.0.1:7884/ws#sha256=26387f10…` address. The app's TLS and
  pinning path is the same; only the route differs.

All on the A54, on December 14, 2026:

| Check | Result |
|---|---|
| Collapsed chat box, long object message | Passed. "touch-test: Linux pressed the button. That makes 1." shows whole, wrapped on two lines under the time, badge and name; the button shows ▲ and no text runs under it. |
| Expanded chat box | Passed. ▼, full log, text clear of the button. |
| Back with the chat keyboard up | Passed. The first Back hid the keyboard and closed the chat input with no menu; a second Back opened the menu. |
| Undo | Passed. Box 498 placed, two quick colour edits; the server read `#398bd6` → `#177ad6`, then Undo, Undo, Redo, Redo gave `#88b1d6`, `#398bd6`, `#88b1d6`, `#177ad6`. |
| Touch (AF10) | Passed. Linux click 0→1; the host's two-finger gesture left the count, and one finger tap made it 2. One chat line per press on both clients. |
| Upload | Passed. `af8-too-big.png` (787,252 bytes) was refused in the app with "The picture is larger than the 512 KiB limit", the panel reset, and the server stored nothing. `af8-small.png` uploaded; `tv-cli asset get` read back 4,191 bytes, the file's size. |
| logcat | Clean: only Unity's usual start-up `AssetPackManager` probe. |

Found during the recheck, outside C1: `tv-cli asset get <name> <file>` takes
the asset name as its display name too (the chat showed "af8-small joined."):
the positional `name` shared its clap id with the global `--name` option,
and `asset put` had the same problem. Fixed on December 14, 2026 (branch
`tvcli-asset-name`): both arguments have their own id, and a test checks that
no subcommand argument shares an id with a global option.
