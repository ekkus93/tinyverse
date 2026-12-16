# Security review of the network-facing code (IN8)

Reviewed on December 14, 2026 at `36d7317`, for the threat model of
[SPEC_INTERNET.md](SPEC_INTERNET.md): a Linux host at home forwards one port,
friends join by single-use invite links, and strangers on the internet can
reach the port. Nobody on the review had written the code. Findings are
numbered S1 to S16 and ranked by severity for that model: **medium** means a
stranger or an invited friend can do real harm and a fix is worth making
before real use; **low** is limited by something else (a role, a rate, a
second mistake); **note** has no path from the network or is a hardening
idea.

There is no high finding. The admission path (invites, tokens, internet-mode
refusal of the password, single use under races, lockout order) held up
against reading and tests. The medium findings are about availability and
about what the host can do after a leak, not about a stranger joining.

## Summary

| id | severity | one line |
|----|----------|----------|
| S1 | medium | Failure lockout and per-address caps are keyed by the full IPv6 address; one /64 rotates freely, and 10,000 addresses evict every lockout |
| S2 | medium | Connections before the WebSocket upgrade have no cap and no timeout (3,000 idle ones from one address were all accepted and held) |
| S3 | medium | The 64-connection "pending Hello" cap is global, so a stranger can keep friends from joining |
| S4 | medium | `user ban`, `token revoke` and `user set-role` from the CLI do not touch a connected session (confirmed) |
| S5 | medium | A remote peer is classed local if the host's network hides its address (NAT hairpin, proxy, Docker); then the password, `/info`, and the loopback exemptions apply to a stranger |
| S6 | low | "Internet mode requires TLS" is enforced only in the CLI `run`; `start_with` and `start` serve plain `ws://` in internet mode (confirmed) |
| S7 | low | Pre-auth: a 2.2 MB `Hello` is fully decoded; `client_name` goes unbounded and unescaped into the log (flooding and forged log lines, confirmed) |
| S8 | low | Scripts: no per-tick CPU budget across scripts; 200 scripts can use most of a tick (measured) |
| S9 | low | Outbound queues are bounded by message count, not bytes: `AssetGet` replies of 1 MB each can pin about 512 MB per slow client (read) |
| S10 | low | A user row, and a spent invite, are made before the world's own join checks; a refused join loses the invite |
| S11 | low | Display names are not unique and may hold control characters (impersonating the owner; forged log lines) |
| S12 | low | `world.db` and `world.toml` are created with the umask's mode (0644 here), not 0600 |
| S13 | note | A shared NAT address lets one stranger lock out a friend |
| S14 | note | Uploaded images and meshes are checked by header and structure only; the Unity client decodes them |
| S15 | note | A pinned self-signed certificate never expires or rotates; `invite create` pins `cert.pem` even if `run` serves another |
| S16 | note | `/health` and `/ws` identify the server to a scanner; `/ws` accepts any `Origin` |

## Scope actually read

Rust, all of it read in full unless noted:

- `tv-server`: `lib.rs`, `session.rs`, `guard.rs`, `netclass.rs` (code and
  tables), `auth.rs`, `tls.rs`, `assets.rs`, `glb.rs` (validation code and
  the corpus test), `hub/admin.rs`, `hub/assets.rs`, the join path and the
  fan-out queues in `hub.rs` and `hub/fanout.rs`, `ratelimit.rs`,
  `convert/mod.rs`; `config.rs` (`[security]`, `internet`, `public_address`,
  validation); `cli.rs` (`run`, `init`, `tls`, `token`, `invite`, `user`,
  `password`, file creation). Skimmed: `convert/inbound.rs`, `scripts.rs`
  (server side), `terrain.rs`, `template.rs`, `persist.rs`, `store.rs`.
- `tv-store`: `invites.rs`, token creation, hashing and lookup in `lib.rs`,
  and the SQL built with `format!` (only a fixed column list and fixed
  conditions).
- `tv-script`: `sandbox.rs`, `lib.rs`, the engine tick, the hook and budget
  parts of `shared.rs`, the charge table in `natives.rs`, and the list of
  hostile tests in `src/tests/hostile.rs`. The custom Lua pattern engine
  (`pattern.rs`) was not read line by line; its tests were read by name only.
- `tv-tls`: pin parsing, `split_url`, and both verifiers.
- `tv-world`: the admin, script-permission and name-validation code that the
  network paths reach (`world/admin.rs`, parts of `world/scripting.rs`,
  `world/validate.rs`, `join`).
- Client, only where it handles secrets from links: `Net/WorldAddress.cs`,
  `Bootstrap/JoinCredentials.cs`, the `Connect` method and invite methods of
  `Bootstrap/App.cs`, `Host/InviteCommands.cs`, `Net/TokenStore.cs`; and
  `tv-cli/src/link.rs`.

Experiments (all against `127.0.0.1`, throwaway worlds under `tmp/`, removed
afterwards; nothing was committed): idle and half-open connections to a plain
and a TLS port; 3,000 idle connections from one address; large and forged
`Hello` frames; a ban and a token revoke from the CLI against a connected
token session; a test of `FailureTracker` with IPv6 addresses; a test that
starts the library in internet mode without a certificate; a release-build
timing of 200 busy scripts.

## Findings

### S1 (medium) IPv6: the lockout and the caps can be rotated around

- **Where:** `server/crates/tv-server/src/guard.rs:73-78` (`key`, which maps
  only IPv4-mapped IPv6 to IPv4 and otherwise keeps the whole address),
  `guard.rs:126-170` (`record_failure`, `make_room`), `guard.rs:218-240`
  (`open`, the per-address count).
- **What a stranger can do:** a home or mobile IPv6 customer gets a /64 (2^64
  addresses). Each address has its own failure count, its own 8-connection
  allowance, and its own lockout. Rotating the low 64 bits gives unlimited
  failed logins with no lockout, and unlimited simultaneous connections.
  Separately, the failure table holds 10,000 addresses; when it is full the
  least recently touched entry is dropped, even a live lockout, so 10,000
  one-failure addresses (trivial inside one /64) erase every lockout,
  including one against an IPv4 address.
- **Why it matters here:** in internet mode a remote password is refused, and
  tokens and invites are 256 bits, so there is nothing a stranger can
  usefully guess. The loss is the lockout's other jobs: it is the only
  protection of a world that is **not** in internet mode but still reachable
  (a password world with the port forwarded), where an attacker guesses the
  password without limit and each guess costs the server an Argon2 run
  (about 19 MiB and tens of milliseconds, on the blocking pool); and it makes
  S3 and S7 cheap. Medium for internet-mode worlds; it would be high for a
  password world on the internet.
- **Confirmed:** by reading, and by a throwaway test of `FailureTracker`:
  4,000 failures spread over 1,000 addresses of one /64 locked nothing; a
  genuine lockout of an IPv4 address was gone after 10,000 further
  addresses were seen.
- **Fix:** key IPv6 by its /64 (mask the low 64 bits) in `key()` for both
  tables; on a full table, refuse new entries or evict only unlocked entries
  rather than a live lockout.

Fixed December 14, 2026: failure and connection counts key IPv6 by /64; a live lockout is never evicted and a table full of lockouts fails closed (guard tests `an_ipv6_64_shares_its_lockout_and_its_caps`, `a_flood_of_addresses_does_not_evict_a_live_lockout`, `a_table_full_of_lockouts_refuses_new_addresses`, netclass `address_keys_are_ipv4_or_the_ipv6_64`).

### S2 (medium) Connections before the upgrade are uncapped and never time out

- **Where:** `lib.rs:327-340` (`serve`, `axum::serve` with no timeouts),
  `tls.rs:257-290` (one task per accepted TCP connection, no cap),
  `lib.rs:344-372` (`ws_handler`, where `Guard::open` first counts a
  connection, after the HTTP request has been read and the upgrade begun).
- **What a stranger can do:** open TCP connections and send nothing, or a
  half HTTP request, and hold them. The per-address cap, the pending cap and
  the 10 s `Hello` deadline all start only at the upgrade. The TLS handshake
  has a 10 s timeout, but a connection that finishes it and then sends
  nothing, or an unfinished request header, is never closed. Each costs a
  file descriptor and some memory; when the process reaches its descriptor
  limit (often 1,024 for a service or a desktop session) it stops accepting,
  so `/ws` and `/health` go down for everyone until the stranger lets go.
- **Confirmed:** experiment. Against a plain and a TLS listener, a silent
  connection and a half-sent header were both still open after 45 s. 3,000
  idle connections from one address were all accepted, and `/health` still
  answered (this shell's descriptor limit is high; at 1,024 it would not).
- **Fix:** put a read timeout on the HTTP request (hyper's
  `header_read_timeout` with a timer, or `tokio::time::timeout` around the
  accept path), count connections per address from `accept` rather than from
  the upgrade, and raise or check `RLIMIT_NOFILE` at start.

Fixed December 14, 2026: every connection is counted and given a 10 s total deadline from accept (TLS handshake plus request), plain and TLS, with per-address and global caps (tests/preupgrade.rs: `a_silent_plain_connection_is_closed`, `a_half_sent_plain_request_is_closed`, `silent_and_half_sent_tls_connections_are_closed`, `connections_before_the_upgrade_are_capped_per_address_and_in_total`). The old TLS handshake timeout did not cover the plain listener or anything after the handshake.

### S3 (medium) The pending-`Hello` cap is global

- **Where:** `guard.rs:218-240` (`max_pending`, default 64, counted over all
  addresses and including local peers), `lib.rs:344-360` (answers 503).
- **What a stranger can do:** hold 64 connections that have upgraded but not
  sent `Hello`; each lasts 10 s (`hello_timeout`), and can be repeated. A
  single IPv4 address gets 8 of the 64, so it takes eight addresses; with S1
  one /64 is enough. While it lasts, every new connection, a friend's and the
  host's own, gets 503. Players already in the world are not affected.
- **Confirmed:** by reading (the counts are plain, and tested in
  `tests/limits.rs`); not run at scale.
- **Fix:** also cap pending connections per address (a small number, such as
  4), and fix S1 so an address is a /64; optionally reserve part of the pool
  for local peers.

Fixed December 14, 2026: a pending cap per address/prefix (default 4); the global cap counts remote peers only, local peers have their own pool (guard test `pending_is_capped_per_address_and_local_peers_have_their_own_pool`, limits test `one_address_cannot_fill_the_pending_pool`).

### S4 (medium) CLI ban, revoke and role changes do not reach a connected session

- **Where:** `cli.rs` `Token`/`User` commands write `world.db`; the server
  reads a user's state only at `admit` (`session.rs:347-385`). The help text
  says "applies a change to a user at their next join".
- **What it means:** SPEC_INTERNET section 5 item 7 tells the host to revoke
  the token and ban if a link leaks after use. If the person (or whoever
  holds the token) is connected, they stay connected, keep their role, and
  can keep building, chatting and uploading until they leave; only their next
  join fails. The in-world `Admin` kick and ban (owner client) do work live.
- **Confirmed:** experiment. A token session on a local server was kept open,
  then `user ban` and `token revoke` were run from the CLI; the session then
  sent a chat message and got it echoed back, and the next join with the
  token was refused.
- **Fix:** have `run` watch the store (poll every few seconds, or a small
  control socket) and kick a user who is banned or whose token is gone; at
  least say so in the guide (IN7), and add a `kick` command that works on a
  running server.

Fixed December 14, 2026: the hub checks `world.db` every 2 s (SQLite `data_version`, which only another process's commit changes), kicks banned users and token or invite sessions whose token was revoked, and applies role changes live (`a_user_banned_from_the_cli_is_disconnected_and_cannot_return`, `a_token_revoked_from_the_cli_ends_token_and_invite_sessions_but_not_password_ones`, `a_role_changed_from_the_cli_applies_to_the_connected_session`, `data_version_changes_only_when_another_connection_writes`, `set_user_role_changes_the_present_avatar_and_tells_everyone`).

### S5 (medium) A stranger who looks local gets local privileges

- **Where:** `netclass.rs` (the ranges, correct as specified),
  `session.rs:388-390` (the password is refused for remote peers only),
  `guard.rs` (loopback exempt from lockout; local peers exempt from the
  per-address cap), `lib.rs:375-381` (`/info` for local peers).
- **What a stranger can do:** nothing, as long as the server sees real source
  addresses. But the classification trusts the socket address, and several
  ordinary home setups hide it: a router that source-NATs forwarded traffic
  (some "NAT loopback" or double-NAT configurations), a reverse proxy or
  `ssh -R` or tunnel on the same host (every connection is `127.0.0.1`), or a
  container with a published port (every connection comes from the bridge,
  `172.17.0.1`). In each case an internet stranger is "local": the join
  password is accepted (so a password world is open to a guess; with
  loopback there is no lockout at all), `/info` answers, and the caps do not
  apply. The spec rules proxies out of scope, but nothing detects it.
- **Confirmed:** by reading. Not reproduced, since it depends on the router.
- **Fix:** IN9 already tests "a password from outside is refused"; keep that
  test as a gate. In addition, log the class and address of the first few
  remote-looking joins, and have the guide tell the host to check the log
  line `class=remote` for a join from mobile data. Optionally make internet
  mode refuse the password from loopback unless an explicit setting allows it.

### S6 (low) "Internet mode needs TLS" is enforced in the CLI only

- **Where:** `cli.rs:459-485` (the refusal in `execute_with`); `lib.rs:192-215`
  (`start_with` takes `file.internet || tuning.internet` without looking at
  `tls`), `lib.rs:267` (`internet: file.internet || tuning.internet`).
- **What it means:** every start path today goes through the CLI, so a host
  cannot get this wrong from the command line. Any other caller of
  `start`/`start_with` (a test, a future embedding, the Android server app if
  it ever calls it) gets `ws://` with tokens and invites in clear text.
  Internet mode is "on" in name only.
- **Confirmed:** a throwaway test started `tv_server::start` with
  `Tuning { internet: true, .. }` and no certificate; it returned a handle
  serving `ws://`.
- **Fix:** in `start_with`, return an error when the resulting internet flag
  is set and `tls` is `None`; keep the CLI message as the friendlier first
  check.

Fixed December 14, 2026: `start_with` refuses internet mode without TLS (limits test `start_refuses_internet_mode_without_tls`).

### S7 (low) Pre-auth input is large and is logged raw

- **Where:** `session.rs:120-141` (a pre-auth frame may be up to
  `MAX_ASSET_FRAME_BYTES`, 2.25 MB), `session.rs:261` (`tracing::info!(client =
  %hello.client_name, ...)` on every refusal), `session.rs:566-576` (after
  login the size is also checked after the frame is decoded).
- **What a stranger can do:** before any authentication, send a 2.2 MB
  `Hello`; the server decodes it all, and writes `client_name` (any length,
  any bytes) to the log at info level, once per refused attempt. Five refused
  attempts per IPv4 address per 10 minutes (more with S1) can write many
  megabytes each, which can fill the host's disk if the log is kept. A
  `client_name` containing a newline writes a forged log line: the host
  reads the log to see who joined from the internet, and a forged
  `INFO tv_server: joined user=owner` line is indistinguishable from a real
  one.
- **Confirmed:** experiment. Three refused `Hello`s with client names of 1 KB,
  1 MB and 2.2 MB added 3.2 MB to the log (and answered in 0.4 s); a client
  name `evil\n2026-12-14T00:00:00Z  INFO tv_server: joined user=owner` produced
  a separate forged line.
- **Fix:** before login accept only small frames (a few KB, the 64 KB limit
  at most) and let `AssetPut` through only after `Hello`; truncate and
  escape (`{:?}`, or `chars().take(64)`) any client-supplied string put in
  a log.

Fixed December 14, 2026: the first frame is capped at 16 KiB before decoding, and `client_name`, display names and reasons are logged through `log_text` (quoted, escaped, cut at 64 characters) (`an_oversized_hello_is_refused_before_it_is_decoded`, `a_client_name_with_newlines_is_logged_escaped_and_cut`, `log_text_quotes_escapes_and_cuts`).

### S8 (low) Scripts: no budget across scripts in one tick

- **Where:** `tv-script/src/lib.rs:345-381` (`Engine::tick` runs every
  script's events, up to `events_per_tick` (4) of 100,000 instructions each),
  defaults `max_scripted_objects = 200` and `default_role = builder`.
- **What a builder can do:** write many scripts that each spend nearly their
  whole instruction budget on a timer (`every(0.1, ...)`) or on `on_chat`
  (every chat line reaches every chat script, 3 lines a second per user, up
  to 16 users). The world task runs this synchronously, so a tick that takes
  longer than 50 ms stalls movement and chat for everyone. A script that
  stays under its budget never strikes out. The sandbox itself held (see the
  sound list); this is only about time.
- **Confirmed:** measured. In a release build, 200 scripts on a 0.1 s timer,
  each running about 85,000 Lua instructions, took 21 ms in the worst tick
  (mean 0.6 ms over 40 ticks of 50 ms), roughly 0.1 ms per script event; with
  several users chatting, 200 scripts reach several events per tick each,
  which is over the tick. Debug builds are several times slower.
- **Fix:** a per-tick time or instruction budget for the whole engine (carry
  unfinished events to the next tick), and a note in the guide that the
  default builder role can slow a world.

Fixed December 15, 2026: `Engine::tick` shares one instruction budget between all scripts (`ScriptLimits::instructions_per_tick`, `script_instructions_per_tick` in `world.toml`, default 10,000,000, at least 100,000). Once it is spent no further event starts that tick; the rest wait in their scripts' queues (bounded by `max_queued_events` as before, further events are dropped there) and are served next tick, starting with the first script that was cut off, so low object ids do not always win. An event that has started always finishes, so a tick overshoots by at most one event (`instructions_per_event`). Not done: the note in the guide (`scripts_under_their_own_limits_share_one_budget_per_tick`, `without_a_tight_budget_all_scripts_run_in_one_tick`, `the_script_that_waited_goes_first_next_tick`, `the_script_budget_per_tick_is_configurable_and_bounded`).

### S9 (low) Outbound queues count messages, not bytes

- **Where:** `session.rs:49` (`outbound_queue: 512`), `hub/assets.rs:55-61`
  (`AssetGet` clones the asset into the reply), `ratelimit.rs` (`AssetGet`
  20 per second, burst 60).
- **What an invited friend can do:** upload meshes of 1 MB (a builder may
  hold up to 200 assets), then request them in a loop and stop reading the
  socket. The hub holds each reply until the queue is full at 512 messages,
  about 512 MB for one connection; a few such connections exhaust the host's
  memory. After login, a frame is also decoded before its size is checked
  and a rate-limited message still gets an error reply, so one connection
  can make the server do work at the speed it can send.
- **Confirmed:** by reading only.
- **Fix:** count queued bytes and drop the client past a limit (a few MB);
  serve `AssetGet` from a shared `Arc` without a copy.

Fixed December 15, 2026: each session counts the encoded bytes in its outbound queue (the world task adds, the session subtracts as it writes); a push that would pass `security.max_outbound_bytes` (default 8 MiB, 64 KiB to 1 GiB) drops the client as a full queue does, with a log line. One message larger than the limit is still sent if nothing else waits. Not done: `AssetGet` still copies the asset (`a_session_is_dropped_at_the_byte_limit_before_the_count_limit`, `max_outbound_bytes_is_configurable_and_bounded`).

### S10 (low) The user and the invite are made before the world's own join check

- **Where:** `session.rs:347-440` and `redeem` (`session.rs:459-495`) create
  the user and spend the invite; the hub's `World::join` (`hub.rs:441-460`)
  can still refuse (world full by the hub's count, not the atomic's; an
  appearance with a NaN colour, `validate::appearance`).
- **What it means:** an invited friend whose join fails at that point has
  lost the invite (it is spent, the session token went nowhere) and a user
  row remains; the host must make another. For a password join a user row is
  created each time and the token is discarded, so a local or password
  holder can grow `users` without bound; `max_users` counts avatars present,
  not rows. A stranger cannot do this without a password or an invite.
- **Confirmed:** by reading.
- **Fix:** validate the appearance and capacity in `admit`, or create the
  user and spend the invite only after the hub accepts (or roll back on a
  refused join).

Fixed December 14, 2026: when the world refuses a join after the store made the user, the user is deleted and the invite reopened in one transaction (`Store::discard_new_user`) before the refusal is sent (`a_join_the_world_refuses_keeps_the_invite_open_and_leaves_no_user`, `discarding_a_new_user_reopens_its_invite_but_never_touches_a_seen_user`).

### S11 (low) Names are not unique and are not cleaned

- **Where:** `session.rs:442-456` (`check_new_name`, which trims and counts),
  `tv-world/src/world/validate.rs:59-70`.
- **What an invited friend can do:** choose a display name equal to the
  owner's or another friend's, and chat or build as them; names may contain
  control characters, newlines and ANSI escapes, which reach the log
  (`hub.rs:509`, `name = %avatar.name`) and other clients' screens.
- **Confirmed:** by reading (`display_name` only trims and counts characters);
  the log-line forging through a free-text field is shown for `client_name`
  in S7.
- **Fix:** refuse control characters in names; consider showing the role on
  chat lines, or refusing a name already in use by a present or known user.

Fixed December 14, 2026: names are trimmed and refuse control, format and separator characters and non-space whitespace; a new name equal (case-insensitive) to an owner's, or to a user present now, is refused (`names_with_control_characters_or_an_owners_name_are_refused`, `a_join_the_world_refuses_keeps_the_invite_open_and_leaves_no_user`, `name_char_problem_finds_control_format_and_separator_characters`).

### S12 (low) World files are as readable as the umask allows

- **Where:** `cli.rs:886-936` (`init` writes `world.toml` with `write_new`,
  and SQLite creates `world.db`, with default modes); only `owner.token`
  and `key.pem` use `write_secret_file` (0600).
- **What it means:** on a machine with other local users, or a umask of 002
  (as on this one: the files were 0644 in a 0775 directory) they can read
  `world.toml` (the Argon2 hash of the join password, open to an offline
  guess) and `world.db` (SHA-256 hashes of 256-bit tokens and invites,
  harmless to read, but also every chat line and script). A home server on a
  single-user machine is barely affected.
- **Confirmed:** `ls -l` of a new world.
- **Fix:** create the world directory with mode 0700 and the files 0600.

Fixed December 14, 2026: `world.db` and its side files, `world.toml` and the password-change temp file are created 0600 and the new world directory 0700; existing files are tightened at open with a log line; `cert.pem` stays public (`a_new_world_keeps_its_files_private_and_an_old_one_is_fixed_at_open`, `the_database_and_its_side_files_are_private_and_a_looser_one_is_tightened`, `existing_world_files_are_made_private_and_a_password_change_keeps_them_so`). Also `invite create --role` no longer lists `owner` (`invite_create_does_not_offer_the_owner_role`).

### S13 (note) A shared address shares a lockout

Five failed logins from one address lock out everyone behind it for 15
minutes, including the friend on the same mobile carrier NAT or in the same
house as a stranger's bot, and the host's own friends behind one router.
`guard.rs:126-170`. Accepted by the spec; worth a line in the guide. Valid
token and invite logins are refused while locked (the check comes first).

### S14 (note) Uploads are validated by structure, decoded by the client

`assets.rs` checks a PNG/JPEG only by its header size (not that the data
decodes) and `glb.rs` checks a GLB's structure thoroughly (bounds, depth,
cycles, finite numbers, duplicate keys, with a 60-file hostile corpus), but
the server never decodes pixels. Every client that fetches an asset hands a
builder's bytes to Unity's image and mesh code. This is a client-side
(parser bug) risk from invited builders, not from strangers; nothing to fix
in the server, but visitors correctly cannot upload (`assets.rs:84-86`).

### S15 (note) The certificate pin

`tv-tls` accepts exactly one leaf by SHA-256 and still verifies the
handshake signature, so the pin is as strong as the link's secrecy (the
fingerprint is public, so this is authentication of the server, not of the
friend). The certificate does not expire or rotate; a copy of `key.pem`
(mode 0600) lets someone impersonate the server to every friend until all
links are replaced. `invite create` reads the fingerprint from the world
directory's `cert.pem` (`cli.rs:745`); if `run` is started with
`--tls-cert` from another place the link carries the wrong pin and every
join fails (no security effect, a trap).

### S16 (note) The server is easy to identify

`GET /health` answers `ok` to anyone, and `/ws` answers a non-WebSocket
request with an upgrade error, so a scanner can tell a Tinyverse server
from another. `/ws` does not check `Origin`, so a web page can open a
connection from a visitor's browser to a local server; it still needs a
credential. Neither costs anything real; listed so the host knows.

## Decisions (December 14, 2026)

The host chose to fix S1–S4, S6, S7 and S10–S12 now (each has a "Fixed"
line above; merged to master at `78e1562`, `scripts/check.sh` 1,162 passed,
0 failed). Combining the two fix branches found one more problem, fixed in
`78e1562`: axum's trace log of each connection printed the whole guard,
lockout table included; connection addresses now print only the address.

The rest are accepted, with these reasons:

- **S5** is a property of the host's network, not a code defect. Mitigated
  by a warning in `docs/HOSTING_INTERNET.md` (step 3: forward straight to
  the server, no proxy, tunnel or Docker port) and checked in IN9 (the
  password is refused from outside).
- **S8** and **S9** were left for later at first (both need an invited user,
  not a stranger, and a host can ban that user), then fixed on December 15,
  2026; see their "Fixed" lines.
- **S13–S16** are notes. A shared address sharing a lockout is the price of
  per-address lockout; uploads need a login; the pin is meant to be stable
  (the guide says to keep the certificate); identifying the server tells a
  scanner nothing it can use without an invite.

The two limitations of the fixes were closed on December 15, 2026: `token
reissue` now ends sessions that logged in with the old token (the store gives
each user a `token_id`, a hash of the stored digest, which changes with the
token; the CLI-change sync kicks a token or invite session whose `token_id`
differs from the current one: `a_token_reissued_from_the_cli_ends_the_sessions_that_used_the_old_one`),
and a new name (password join, invite, or a token login that changes it) is
checked against every user in the store, not only owners and present users
(`a_new_user_cannot_take_an_offline_users_name_but_a_returning_user_keeps_theirs`).

## Checked and found sound

- **Invites:** 32 bytes from the OS random source, `tvinv_` plus URL-safe
  base64 (the encoder was checked against RFC vectors); only SHA-256 stored
  (a test confirms the code never reaches the database); lookup by the hash,
  so no timing path on 256-bit values; redeem in one `IMMEDIATE` transaction
  with a guarded `UPDATE` that fails the whole transaction if the invite was
  spent or revoked; expiry and revoke checked inside the transaction; role
  never owner (a store CHECK as well as code); all refusals give one message
  and count as a failed login; the name and capacity checks come before the
  spend.
- **Tokens:** 32 bytes from the OS random source, hex, hashed with SHA-256;
  a revoked token is NULL and matches nothing; the owner token is written
  0600 with `create_new`; no token, invite or password is logged (the `tvinv_`
  code is not in any log line or error text); the Host screen's
  `InviteCreated` omits the link from `ToString`.
- **Admission order:** lockout check before anything secret; version and kind;
  invite; token; then, for no token, internet mode refuses a remote peer
  **before** the password is looked at (so a remote stranger never causes an
  Argon2 run in internet mode); then the password in `spawn_blocking`; the
  user is created only after all checks. A ban is checked at every token
  login. A remote stranger cannot join without a valid token or invite in
  internet mode.
- **Roles and owner actions:** `Admin` kick, ban, unban and set-role check
  `Role::Owner` twice (hub and world); the actor's role comes from the
  store at join, never from the client; an owner cannot kick, ban or demote
  themselves; invite roles cannot be owner; script, object and inventory
  commands check the actor's role and ownership in `tv-world`; asset
  replacement is limited to the uploader or an owner, terrain cannot be
  uploaded or replaced.
- **Frames and decoding:** WebSocket hard limit 3 MB (`max_message_size` and
  `max_frame_size`); 64 KB for everything but `AssetPut` after login; five
  bad frames close the connection; per-type token buckets; a second `Hello`
  refused; `seq` recovery from bad JSON cannot panic; bad input gets a
  message, not a crash. World values reject non-finite numbers (position,
  rotation, scale, colour) and clamp colours; object and display names are
  bounded.
- **TLS:** rustls with `ring`, `with_safe_default_protocol_versions` (TLS 1.2
  and 1.3), no client auth, ALPN `http/1.1`; handshakes run in their own
  tasks with a 10 s timeout so one stalled handshake blocks no one;
  `key.pem` is created 0600 and the certificate 0644; the pin verifier checks
  the SHA-256 of the leaf and the handshake signature, refuses a pin on a
  `ws://` URL and any other fragment; the fingerprint stays out of what is
  sent.
- **Lockout logic:** loopback exempt, no reset on success, expiry tested with
  a test clock, table bounded at 10,000 addresses, IPv4-mapped IPv6 judged as
  IPv4 (apart from S1). `netclass` ranges and their boundaries are
  right, including CGNAT `100.64/10` as remote.
- **Information disclosure:** `/info` is a bare 404 for remote peers (same as
  an unknown path); refusals for an unknown token, a spent or unknown invite
  and a wrong password do not tell which part was wrong beyond what the
  caller already knows; internal errors say only "could not read its user
  database".
- **Uploads:** visitors cannot upload; size limits per kind (512 KB image,
  1 MB mesh), 200 assets, names `[a-z0-9_-]{1,32}`; uploads queue one at a
  time and are committed before the reply; GLB parsing checks every range
  before reading, bounds depth (64) and nodes (4,096), rejects cycles,
  duplicate keys, external URIs, multiple buffers, sparse accessors and
  non-finite vertices, and has no unchecked indexing on the paths read.
- **Lua sandbox:** only the string, table, math and utf8 libraries are loaded
  and the globals are an allow-list (`os`, `io`, `debug`, `load`, `require`,
  `dofile`, `collectgarbage` and `coroutine` are absent; `string.dump` is
  removed; binary chunks are refused); a hook counts instructions and stops
  `pcall`/`xpcall` from swallowing the abort; library calls that do a lot of
  work per instruction (`string.rep`, `table.concat`, `table.sort`, patterns,
  `gsub`) are charged, and patterns run on a custom engine with its own budget;
  a 1 MiB memory limit per state; `__gc` and `<close>` are refused; three
  aborts in a row fail a script; scripts only read the world and return
  actions that go through the same world rules; messages between scripts are
  limited to the same owner; a hostile test suite covers each of these.
- **SQL and memory safety:** every query is parameterised (the two
  `format!`-built queries use constants); no `unsafe` in the crates reviewed;
  `rusqlite` bundled with the store on its own thread.
- **Client link handling:** `WorldAddress` refuses an invite without a
  fingerprint, unknown or repeated fragment keys, bad characters and `@`; the
  invite never enters the canonical URL, the stored address, the recent
  worlds or a log line; a stored token is tried before the invite and a
  refused invite is final; `worlds.json` is written 0600 (empty file created,
  restricted, then filled); `tv-cli`'s `link.rs` strips the invite before the
  URL reaches `tv-tls` and refuses duplicates and unknown keys; the `invite`
  commands run the server binary with an argument list, not a shell.

## Not reviewed

- `tv-script/src/pattern.rs` line by line (the Lua pattern engine) and the
  rest of `natives.rs`; only its charges and the hostile tests' names.
- `tv-mcp`, `tv-world` beyond the paths named, `terrain.rs`, `template.rs`,
  `persist.rs`, `scripts.rs` in depth.
- Dependency versions and advisories (`cargo audit` was not run).
- Behaviour on a real router, with a real IPv6 prefix or at the descriptor
  limit of a service manager (S1, S2 and S5 are as measured on loopback).
- The Unity client's decoding of images and meshes (S14).
