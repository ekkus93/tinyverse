# Hosting on the internet from home — TODO

> Commit ids cited below from December 14–15, 2026 were changed by a history rewrite; [COMMIT_MAP_2026-12-15.md](COMMIT_MAP_2026-12-15.md) gives the new id for each.

Planned on December 14, 2026 at `401683b`. Requirements are in
[SPEC_INTERNET.md](SPEC_INTERNET.md); section numbers below refer to it.

## Work order

```
IN1 peer addresses ──> IN2 limits ───────────────────────────┐
IN3 invites in the store ──> IN4 invites and internet mode ──┼──> IN8 review ──> IN9 by hand
                             IN4 ──> IN5 tv-cli, IN6 client ─┘
IN7 the guide (any time)
```

- IN1 and IN3 can start in parallel; IN4 needs both.
- IN5 and IN6 start after IN4 is merged.
- IN8 needs IN2, IN4, IN5 and IN6 merged. IN9 needs IN8's findings dealt
  with, the host's router, and a device outside the home network (a phone
  on mobile data needs [TODO_ANDROID_WIFI.md](TODO_ANDROID_WIFI.md)'s
  setting, or a laptop elsewhere).
- At every merge: `scripts/check.sh`; for IN6 also EditMode and PlayMode.

## IN1 — Peer addresses

- [x] **IN1 Know where each connection comes from** (section 2)
  - Owns `tv-server/src/lib.rs` (listeners), `tv-server/src/tls.rs`,
    `tv-server/src/session.rs` (the session's peer field), a new
    `tv-server/src/netclass.rs`, and their tests.
  - [x] Both listeners (plain and TLS) pass the peer's socket address to
    the session.
  - [x] `netclass`: local or remote by the ranges in section 2, with
    IPv4-mapped IPv6 judged as IPv4; table tests.
  - [x] A test-only override makes a loopback test connection count as a
    given remote address.
  - Done when every session knows its peer and class, tested both ways.
  - Done December 14, 2026: both listeners pass the peer through axum
    connect info (`ConnAddr`) to `session::run`, which builds a
    `netclass::Peer` (address and class); `admit` takes `&Peer`. The join
    log line now carries `peer` and `class`. `Tuning::peer_override` makes
    a connection count as a given IP, and `Tuning::peer_log` records the
    peers seen (both test-only, not reachable from the CLI or `world.toml`).
    Tests: `netclass::tests` (2, every range boundary, mapped IPv6) and
    `tests/peers.rs` (4: plain and TLS, local and overridden-remote).
    `cargo test -p tv-server`: 144 unit and all integration suites pass;
    clippy clean. `hub.rs` got a three-line edit (a `peer` field on
    `JoinMsg`, logged on join).

## IN2 — Limits for strangers

- [x] **IN2 Failed logins, connection caps, `/info`** (section 4)
  - Owns `tv-server/src/config.rs` (`[security]`), a new
    `tv-server/src/guard.rs`, the admission and accept paths it hooks into,
    and their tests.
  - [x] Failed logins per address: 5 in 10 minutes locks the address out
    for 15 minutes with `RATE_LIMITED`, checked before any password;
    loopback exempt; lockouts logged at warn.
  - [x] At most 8 open connections per remote address and 64 before
    `Hello`; over either, the connection is closed at once.
  - [x] `/info` answers remote addresses with 404; `/health` unchanged.
  - [x] The numbers come from `[security]` in `world.toml`, with these
    defaults; invalid values are refused at start.
  - Done when each limit has a test, including the lockout's expiry with
    a test clock.
  - Done December 14, 2026: `guard.rs` holds `FailureTracker` (per-IP
    timestamps, time passed in as `Instant`, table capped at 10,000
    addresses, expired then least-recently-touched dropped; loopback
    exempt; no reset on success) and `Guard`/`ConnGuard` (RAII caps).
    `session::admit` checks the lockout first, then records
    `AUTH_FAILED`/`INVALID_TOKEN` refusals. Caps are enforced in
    `ws_handler` before the upgrade (429 per address, 503 pending);
    `/info` is 404 for remote peers. `[security]` in `config.rs`.
    Tests: 8 tracker/guard unit tests, 2 config tests, and 10 in
    `tests/limits.rs`. `scripts/check.sh`: 1108 passed, 0 failed, 4 ignored.

## IN3 — Invites in the store

- [x] **IN3 The `invites` table** (section 3)
  - Owns `tv-store` (schema, upgrade, invite functions) and its tests.
  - [x] A schema version adding `invites`: code hash, note, role,
    created, expires, revoked, redeemed (time and user).
  - [x] Create, list, revoke; redeem in one transaction that creates the
    user and spends the invite, refusing expired, revoked, spent and
    unknown codes.
  - [x] Tests: upgrade from the current version; each refusal; two
    redemptions of one code, one wins.
  - Done when the store tests pass and an old world upgrades cleanly.
  - December 14, 2026: schema version 15 (`invites`, STRICT, CHECKs: role
    not owner, expires after created, not both revoked and redeemed).
    `Store::create_invite`, `list_invites`, `revoke_invite`,
    `redeem_invite`, `INVITE_PREFIX`, `InviteError`, `InviteRecord`,
    `InviteState` in `tv-store/src/invites.rs`; `create_user` and redeem
    share `insert_user`. `cargo test -p tv-store`: 83 passed, including 9
    new invite tests (`migration_15_adds_invites_and_keeps_users`,
    `invite_code_has_prefix_and_url_safe_base64`,
    `create_list_and_revoke_invites`, `revoke_reports_each_case_distinctly`,
    `redeeming_makes_a_user_with_the_invites_role_and_a_working_token`,
    `redeem_refusals_are_distinct_and_change_nothing`,
    `an_invite_redeems_only_once`, `owner_invites_and_bad_expiry_are_refused`,
    `racing_redemptions_have_exactly_one_winner` (8 threads, 8 connections),
    `the_plain_invite_code_is_never_written_to_the_database`) and
    `invites::tests::base64url_matches_rfc_vectors`.

## IN4 — Invites and internet mode in the server

- [x] **IN4 Redeeming, `invite` commands, internet mode** (sections 2, 3)
  - Owns `tv-server/src/session.rs` (`admit`), `tv-server/src/cli.rs` and
    `cli/` (`invite`, `run --internet`), `tv-server/src/config.rs`
    (`internet`, `public_address`), and their tests.
  - [x] `admit`: a `tvinv_` token redeems an invite after the name and
    capacity checks; the new user's session token goes in `Welcome`; a bad
    invite is `INVALID_TOKEN` and counts as a failed login.
  - [x] `invite create|list|revoke`, working while the world runs; the
    link format of section 3; refusal without an address.
  - [x] Internet mode: refuses to start without TLS; refuses the password
    from a remote address with the message in section 2; local unchanged.
  - [x] `tls self-signed` warns when the world is in internet mode.
  - Done when an end-to-end test redeems an invite as a "remote" client,
    rejoins with the session token, and is refused a second redemption.
  - Done December 14, 2026: `session::admit_checked` sends a `tvinv_`
    token to `redeem` (name and capacity checks, then
    `Store::redeem_invite`; every refusal but a store error is
    `INVALID_TOKEN`, logged with the variant and peer, so the wrapper
    counts it as a failed login). In internet mode a remote peer without
    a token is refused with `AUTH_FAILED` before the password is looked
    at. `config.rs`: `internet`, `public_address` (`PublicAddress`).
    `Tuning::internet` carries `run --internet`; `run` refuses without
    TLS. `invite create|list|revoke` and the `tls self-signed` warning
    are in `cli.rs`. Tests: `tests/invites.rs` (9), 5 in `tests/cli.rs`
    (`invite_create_prints_a_link_with_the_fingerprint`,
    `invite_create_refusals`, `invite_list_and_revoke`,
    `invite_create_works_while_the_server_runs_and_the_server_accepts_it`,
    `run_internet_needs_tls_and_the_world_file_can_ask_for_it`,
    `tls_self_signed_warns_in_internet_mode`), 2 in `config.rs`.
    `scripts/check.sh`: 1125 passed, 0 failed, 4 ignored.

## IN5 — tv-cli and the smoke test

- [x] **IN5 `tv-cli` joins by invite link**
  - Owns `tv-cli` (address parsing, the smoke checks) and its tests.
  - [x] `--url` accepts `#sha256=…&invite=…`; the invite goes in
    `Hello.token` when no `--token` is given, and the new session token is
    printed for reuse.
    - Done December 14, 2026: the fragment is parsed in tv-cli
      (`src/link.rs`, 7 unit tests), which strips `invite` and hands the
      plain `#sha256=` URL to `tv-tls` unchanged (tv-tls and tv-mcp are
      untouched). The token wins over the invite. The new token is printed
      as `session token: <token>` on stderr; `--save-token <path>` writes it
      mode 0600. Test `joining_by_an_invite_link_prints_a_session_token_that_rejoins`
      (real server, real binary).
  - [x] A smoke check `invite` that redeems a link made by the test's
    host and is refused a second time.
    - Done December 14, 2026: `tv-cli smoke --invite-url <link>` (or an
      invite in `--url`); skipped without one. Test
      `smoke_invite_check_redeems_a_link_and_refuses_it_a_second_time`.
  - Done when the smoke test passes with the new check.
    - Done December 14, 2026: `cargo test -p tv-cli`: 44 unit tests (7 new), then 12, 28, 12
      and 9 in the integration files (real_server has 2 new); all pass, clippy clean.
      `scripts/check.sh` left to the lead; it does not run `tv-cli smoke`,
      so it is unchanged.

## IN6 — The client

- [x] **IN6 Invite links and the Host screen** (section 3)
  - Owns `Net/WorldAddress.cs` and its tests, the token use in
    `Bootstrap/App.cs`, the Host screen in `Host/` and its glue in
    `Bootstrap/HostingController.cs`.
  - [x] The parser accepts `&invite=` after the fingerprint and refuses an
    invite without one.
  - [x] The invite is sent only when there is no stored token for the
    world; Recent worlds and the remembered address never contain it.
  - [x] Host screen, for a running world in internet mode: public address,
    "Invite someone" (note, role; the link with Copy), the invite list
    with Revoke; through the packaged `tinyverse-server invite` commands.
  - Done when EditMode and PlayMode pass with tests for each point, and
    the Linux player joins a test world by invite link.
  - Done December 14, 2026: `WorldAddress.TryNormalize(input, out url,
    out invite, out error)` parses `#sha256=<hex>&invite=<code>` in either
    order, refuses an invite without the fingerprint, unknown or repeated
    keys and malformed codes; the canonical URL never holds the invite.
    `Bootstrap/JoinCredentials.Plan` decides the token order (explicit
    owner token only; else stored token, then the invite, else plain join;
    a refused invite is final). `App.Connect` uses it, keeps the invite out
    of `lastAddress`, the rejoin address and the address box; `ErrorText`
    words the spent-invite and internet-only refusals. Host screen: option
    "Let invited friends join from the internet" (off and explained
    without TLS; `run --internet`), then public address (remembered in
    settings), "Invite someone" (note, role), link with Copy and the
    hint, invite list with Revoke and Refresh, run by
    `Host/InviteCommands` through the same `ChildProcess` code as the
    templates. Tests: EditMode `WorldAddressInviteTests`,
    `InviteGlueTests`, `InviteCommandsTests`; PlayMode `InviteTests`
    (join by link and second join by stored token, spent invite on a
    fresh profile, stale token falls back to the invite, Host screen
    makes/lists/revokes, no panel without the option) and
    `HostInviteTests` (UI). EditMode 1123 passed, 0 failed; PlayMode 724 total: 702
    passed, 21 skipped, 1 unrelated flaky failure
    (`WornTouchSessionTests...ColliderWhenItStopsBeingTouchable`, passed in
    the previous run). The join is by the Unity client in PlayMode against
    the real server, not a packaged player.

## IN7 — The guide

- [ ] **IN7 `docs/HOSTING_INTERNET.md`** (section 5)
  - Owns that file and a pointer from `README.md`.
  - [ ] The seven steps of section 5, including carrier-grade NAT, with
    commands and screenshots of the Host screen once IN6 exists.
  - Done when the host has read it and IN9 followed it.
  - Written December 14, 2026: `docs/HOSTING_INTERNET.md` covers the seven
    steps (shared and double-NAT addresses, a reserved local address,
    forwarding, dynamic DNS, internet mode from the Host screen and from
    `world.toml`/`run --internet`, invites from both, testing from outside)
    and what to do when a link leaks. README points to it. Not ticked: no
    screenshots yet, and the host has not read it or followed it in IN9.
  - Screenshots, decided December 15, 2026: taken during IN9 from the real
    Host screen (internet mode ticked, "Invite someone", the invite list),
    captured from the PC with the invite code blurred, rather than by a
    demo mode in the player. Added December 15, 2026:
    `docs/images/host-internet-setup.png` and `docs/images/host-invite.png`
    (public address and link pixelated), plus how to get back to the Host
    screen from inside the world and the phone's **Allow mobile data**.
    Still not ticked until the host has read it.

## IN8 — Security review

- [x] **IN8 Review the network-facing code** (section 6)
  - Reads everything; owns only the findings file it writes.
  - [x] Review admission, invites, tokens, the limits, uploads, the Lua
    sandbox and admin commands.
  - [x] Each finding fixed (in its own task) or accepted with a reason.
  - Done when no finding is left open.
  - Done December 14, 2026: `docs/REVIEW_INTERNET_2026-12-14.md`, by a
    reviewer that had not written the code, found no high-severity issue
    and 16 findings. S1–S4, S6, S7 and S10–S12 fixed (merged at `615ba9e`,
    `scripts/check.sh` 1,162 passed, 0 failed); S5 mitigated in the guide
    and checked in IN9; S8, S9 and the notes S13–S16 accepted with reasons
    in the review's "Decisions" section. Not reviewed: `tv-mcp`, a
    line-by-line read of the Lua pattern matcher, `cargo audit`.

## IN9 — By hand, from outside

- [x] **IN9 A friend joins from the internet**
  - [x] The host's router forwards the port; `public_address` set (a
    dynamic DNS name if the host has one).
  - [x] From outside the home network: an invite link joins; the same link
    a second time is refused; the password is refused; a wrong password
    six times locks the address out.
  - [x] A player inside the home network joins with the password as
    before.
  - Done when the results are recorded here with dates and devices.
  - Done December 15, 2026, with the Linux package from `185dcf7`
    (`dist/tinyverse-linux-x86_64.tar.gz`, SHA-256 `4c92902f…a9fba7`) as
    the host and a Galaxy A54 (debug APK from master, 0.2.0) as the
    friend. All through the clients' own screens.
    - **Host:** Linux PC on the home Wi-Fi (`192.168.50.210`), public IPv4
      not shared (no CGNAT). Port TCP 7878 forwarded for the test through
      the router's UPnP (`upnpc`, a 4-hour lease, removed afterwards); no
      DNS name, so the public address was the IP. World started from the
      **Host a world** screen with **Encrypt connections** and **Let
      invited friends join from the internet** ticked and a join password;
      the server ran with `--self-signed --internet`. The public address
      was typed into **Invite friends from the internet** and **Invite
      someone** made a visitor invite.
    - **Outside:** the A54 with Wi-Fi off on mobile LTE (peer
      the carrier's public address), the app's **Allow mobile data** on.
      1. The invite link joined: "Connected, 59 ms"; log `new user by
         invite … role=Visitor` and `joined … class=remote`; the Host
         screen's list showed "used by a54guest".
      2. With the app's data cleared (so no stored login), the same link
         was refused: "This invite has been used or has expired."
      3. The plain address with the right password was refused: "This
         world lets people in from the internet only by invite."
         (`AUTH_FAILED`).
      4. Wrong passwords: the next three got the same invite-only refusal;
         the fifth failure overall (the used invite and the refused password
         count too; `max_failures` defaults to 5) locked the address (log
         `locked out address=<the phone's address>`), and the sixth try and every
         later one got "Slow down a
         little: too many requests. (too many failed attempts; try again
         later)" (`RATE_LIMITED`). None of the refused tries created a
         user.
    - **Inside:** the A54 back on the home Wi-Fi (`192.168.50.100`) joined
      the LAN address with the password: "Connected, 30 ms"; `user list`
      shows it as a new builder.
    - **Found on the way** (small, client Host screen, not fixed yet):
      - "Stop hosting too?" offers **Cancel** and **Stop hosting**;
        **Cancel** actually leaves the world with the server running. It
        should say so (e.g. "Keep running").
      - While the world runs, the disabled **Encrypt connections** and
        **Let invited friends…** checkboxes show no tick even when on.
      - The **Server log** box stopped adding lines after about 15 minutes
        (last line 11:53:48; a join at 11:55 never appeared) though the
        server kept working.
      - Fixed December 15, 2026 (branch `host-screen-fixes`): the question now
        offers Stay / Keep running / Stop hosting (`ConfirmDialogTests`,
        `HostScreenFixTests.StopHostingQuestion_EscapeAndCloseStayInTheWorld`);
        disabled toggles keep their value and a filled, dimmed tick
        (`DisabledToggles_KeepTheirValueAndShowTheTick`; the value was never
        reset, the cause is a style guess, see the commit); the log view no
        longer stops following after a burst of lines
        (`Log_FollowsTheNewestLineAfterABurst`, `Log_KeepsReceivingLinesPastItsCapacity`,
        `Output_KeepsFlowingToTheEventsAfterTheRingFills`).
      - Checked by eye December 15, 2026 in the package from `3ce5c69`: the
        three-way question works; the disabled boxes are now filled blue but
        the tick itself is still not drawn.
      - Fixed December 15, 2026 (branch `toggle-tick`): not relying on the
        built-in theme's tick image any more. `Theme.uss` sets
        `background-image: resource("Tinyverse/UI/Icons/check")` (our own white
        checkmark PNG in the UI module's `Resources`, so it ships) with a
        white tint on `.unity-toggle__input:checked .unity-toggle__checkmark`,
        enabled and disabled alike; unchecked draws none. The touch layout
        only resizes the box, so it needs nothing. Test:
        `DisabledToggles_KeepTheirValueAndShowTheTick` asserts the resolved
        image is our texture for disabled-checked and enabled-checked, and
        none when unchecked. Not yet checked by eye in a built player.
