# Security review of tv-mcp and the Lua pattern engine

Reviewed on December 14, 2026 at `feec892` (master), as a follow-up to
[REVIEW_INTERNET_2026-12-14.md](REVIEW_INTERNET_2026-12-14.md), which did not
cover these two parts. Threat model: [SPEC_INTERNET.md](SPEC_INTERNET.md). The
reviewer had not written the code. Throwaway tests (not committed) were run in
release mode against the real `tv-script` engine to confirm the script findings.

## Summary

`tv-mcp` is small and has a narrow surface: it runs on the agent's machine, has
no file, URL or command tools, and server data never reaches a file write, a
process or a fetch. Its findings are minor. The Lua pattern engine itself
(`pattern.rs`) is a careful port of `lstrlib.c`; no panic, overflow or
out-of-bounds path was found, and exponential backtracking is charged. The
problems are in how work is **charged**: three ways to make one script event
run for tens of seconds to hours while the budget says it is cheap. Scripts run
on the hub task (`tv-server/src/hub.rs:628`, after each world tick), so such an
event freezes the whole world for every player, and the script stays `Running`
(no strike), so it can repeat each tick.

| id | severity | one line |
|----|----------|----------|
| P1 | high | `string.rep` with a numeric-string count bypasses its charge: `string.rep('', '3000000000')` ran 37 s (confirmed) |
| P2 | high | Long `[...]` classes or patterns cost O(pattern length) per matching step but are charged 1 per step; 100 KB class x 2,000 bytes took 0.9 s, 300 KB x 20,000 bytes over 40 s (confirmed) |
| P3 | medium | `gsub` with a long replacement string of `%1` and many matches: work per match is O(replacement), charged O(1); 17.9 s measured (confirmed) |
| P4 | medium | `table.move` (and the other charged `table.*` functions) with numeric-string indices are charged as if the arguments were absent: 8.9 s for 1e8 (confirmed) |
| P5 | low | `string.rep` cost model and weight: concatenation of ~400 KB strings in a loop is charged 1 per instruction (80 ms per event measured; bounded, noted) |
| P6 | low | tv-mcp: a NaN position from a malicious server panics the `move_to` task (`Duration::from_secs_f32(NaN)`); the call never answers (read, unconfirmed) |
| P7 | low | tv-mcp: no limit below tungstenite's defaults (64 MiB message) on frames from the server; a malicious server can make the agent machine allocate and decode large frames (read) |
| P8 | note | tv-mcp: the token and password go over plain `ws://` to any host with no warning; `--token`/`--password` are visible in `ps` |
| P9 | note | tv-mcp: at `-vv` (trace) the Welcome, which holds the session token, is logged to stderr |

## Scope read

- `server/crates/tv-mcp`: `main.rs`, `lib.rs`, `tls.rs`, `world.rs` (all),
  `rpc.rs` (stdio loop, writer), `args.rs` (argument parsing), `tools.rs`
  (tool list, dispatch), `tools/moving.rs` and `tools/chat.rs` (timeout code),
  `model.rs` (capacities), plus a grep of the whole crate for file, process,
  environment and URL use. `format.rs`, `lua_help.rs` and the other `tools/`
  files were skimmed, not read line by line.
- `server/crates/tv-script/src/pattern.rs` in full, line by line against
  `lstrlib.c` from memory; the callers in `natives.rs` (the `call` wrapper and
  `charge_cost`), `sandbox.rs` (prelude), `shared.rs` (`Budget::charge`),
  `lib.rs` (default limits: 100,000 instructions per event, 1 MiB memory,
  16 KiB source).
- `tv_tls::split_url` (for the URL handling in tv-mcp).

Not reviewed: the rest of `tv-script` (`script.rs`, `convert.rs`), the tool
implementations in `tools/inventory.rs`, `look.rs`, `objects.rs`, `scripts.rs`,
`info.rs`, `seats.rs` beyond grep; `tv-proto` decoding limits; whether the
script role is granted to a default invited user (the findings assume it can
be, per the threat model).

## What tv-mcp is and does

It runs on the **agent's machine**, as a subprocess of the MCP host (stdio
JSON-RPC), and makes one outbound WebSocket (`ws://` or `wss://`) to the world.
It authenticates with a token (`--token`, `--token-file`, or
`TINYVERSE_TOKEN`) or a join password, sent in the `Hello`; the server returns a
session token that is kept in memory and used for reconnects. It exposes 32
tools (look, move, say, create/edit/delete objects, scripts, seats, and so on).
None takes a path, URL or command; the only files it reads are the token file
and the `--ca-file`, both named by the local operator on the command line. It
never writes files. World data (object names, chat, script text, error
messages) is formatted into tool results returned to the model only. That is the
prompt-injection channel, out of scope as such; no server string is used as a
path, command, URL or header.

## Findings

### P1 (high): `string.rep` count as a numeric string is not charged

`natives.rs:~860` (`Cost::Rep` in `charge_cost`) reads the count with
`int_of`, which accepts only Lua integers and floats. A string such as
`'3000000000'` yields `None`, so `n = 0` and the call is charged about 5
instructions. Lua's own `string.rep` then coerces the string and, when the
subject and separator are empty, loops `n` times copying nothing (no memory
growth, so the memory limit never trips). `string.rep('', 3000000000)` as a
number is charged and stopped immediately (1 ms); the string form ran **37 s**
(`rep('', '1000000000')`: 7.4 s) and the script's status stayed `Running`.
Any invited user who may set a script can freeze the world for as long as they
like (`'1e18'` is effectively forever; the hub task cannot be interrupted).
Confirmed by test. Fix: coerce numeric strings in `int_of` (as `lua_tointeger`
does), and cap the count of an empty-string `rep` (or charge `n` whatever the
length).

Fixed December 15, 2026: `int_of` in `natives.rs` now reads counts and indices
as Lua does (integers, floats, numeric strings including hex and exponents;
it takes the `Lua` handle for the coercion), for every charged native, so
`string.rep` with `'3000000000'` is charged `n / 8` whatever the subject
(empty or with a separator). Tests in `tv-script` `tests/hostile.rs`:
`string_rep_with_a_numeric_string_count_is_charged`,
`numeric_string_arguments_still_work`. Before the fix the first took 84 s.

### P2 (high): per-step cost grows with pattern length, the charge does not

`pattern.rs:134-152` (`bracket_class`), `:111-134` (`class_end`) and `:162`
(`single_match`) scan the whole `[...]` class on every call, and `do_match`
calls `class_end` for every pattern item. A step is charged as 1
(`pattern.rs:119`, `step`). The limit on the instruction budget is 100,000
steps, but a script can build a pattern of several hundred KB at run time
(`'[' .. string.rep('a', 300000) .. ']'`; the 16 KiB limit is on source only,
the 1 MiB memory limit allows about 500 KB). Then 100,000 steps cost 100,000 x
500 KB of byte compares, about 25 s or more per event. Measured (release):
`string.find(('z'):rep(2000), '[' .. ('a'):rep(100000) .. ']')` 0.9 s;
the same with 300 KB and a 20,000-byte subject did not finish in 40 s. The
same holds for `gsub`/`gmatch`/`match`. Confirmed by test. Fix: charge each
step by the class length it scans (for example `1 + class_len / 16`), or
reject patterns above a fixed length (a few hundred bytes) or classes above a
fixed size.

Fixed December 15, 2026: `class_end` and `bracket_class` note the pattern bytes
they scan and the next matching step charges them (one step per 16 bytes), so
a long class costs in proportion; classes under 16 bytes cost as before. The
charge is settled in whole at the end of a call (the old code dropped the
part above 256 steps there). No length cap was added. Test:
`a_long_pattern_class_is_charged_by_its_length` (`find`, `match` with `*`,
`gsub`).

### P3 (medium): `gsub` replacement string is rescanned for every match

`pattern.rs:~655-690` (the `Repl::Text` branch) walks the replacement string
byte by byte for each match, calling `one_capture` for each `%n`. The cost per
match is O(replacement length); the charge per match is the matching steps (1
for an empty match). With `s = ('a'):rep(20000)`, pattern `'(x*)'` (empty match
at every byte) and a replacement of `('%1'):rep(100000)`, one event ran
**17.9 s** (control with a one-byte replacement: 8 ms), and the output stays
empty so the `max_bytes` cap does not help. Scaling the subject and the
replacement to fill the memory limit gives minutes. Confirmed by test. Fix:
parse the replacement once before the loop, and charge `text.len() / 8` per
match (or work out the number of `%n` items once).

Fixed December 15, 2026: `gsub` splits the replacement string into items once
per call (`parse_replacement`; a bad `%` is raised at the point it is reached,
as in C) and charges one step per four items per match. Test:
`a_long_gsub_replacement_is_charged_for_every_match`.

### P4 (medium): `table.*` charges ignore numeric-string arguments

`natives.rs:~760` (`int_of`) and the `Cost::Move`, `Insert`, `Remove`, `Unpack`,
`Byte`, `Sub` branches use it, so `table.move({}, '1', '100000000', 2)` is
charged 1 (span of the default 1..0) while Lua coerces the strings and loops
1e8 times: **8.9 s** measured; ints are charged and stopped (1 ms). The same
bypass applies to `table.insert(t, '1', v)` (shifts a long array), `table.remove`
and `string.byte`/`sub`, though those are bounded by the memory limit (an array
of at most ~64K entries), so they are small. `table.move` over absent keys has
no such bound. Same root cause and fix as P1 (coerce numeric strings in
`int_of`).

Fixed December 15, 2026: same root cause as P1, same fix (`int_of`), so
`table.move`, `table.unpack`, `table.insert`, `table.remove`, `table.concat`,
`string.sub` and `string.byte` all charge numeric-string arguments. Test:
`table_move_with_numeric_string_indices_is_charged` (`move` and `unpack`).

### P5 (low): large-string work inside the VM is charged one per instruction

`s .. 'y'` with a 400 KB `s` in a loop copies 400 KB per instruction; the
budget's `weight` makes it about 4x dearer above a quarter of memory
(`shared.rs:232-238`). Measured: 80 ms per event, which is acceptable; noted
because the same shape with a larger memory limit configured would scale.

### P6 (low): tv-mcp `move_to` can panic on a NaN from the server

`tools/moving.rs:~96-121`: the default timeout is
`(travel.max(settle) * 2.0 + 3.0).clamp(5.0, MAX_WAIT_S)`, then
`Duration::from_secs_f32(timeout)`. If the server reports the avatar's own
position (or a limit) as NaN, `clamp` returns NaN and `from_secs_f32` panics.
The call runs in a spawned task, so only that call dies and never answers (the
MCP host will time out); the bridge keeps running. A malicious server could do
this at will but also just not answer. Read only; not run. Fix: use
`if x.is_finite()` before clamping, or `Duration::try_from_secs_f32`.

Fixed December 15, 2026: `default_timeout` in `tools/moving.rs` refuses a
non-finite or negative distance or speed with an error before anything is sent.
The other `from_secs_f32` calls take only agent arguments, which `seconds()`
already bounds to (0, 120]. Tests: `a_nan_or_infinite_distance_is_an_error_not_a_panic`,
`the_default_timeout_is_clamped`.

### P7 (low): no frame size limit below tungstenite's defaults

`world.rs:~355` passes `None` as the WebSocket config, so up to 64 MiB per
message and 16 MiB per frame are accepted and decoded (`from_ws`), and unbounded
objects per snapshot up to `OBJECT_CAPACITY` (20,000) are kept. A hostile world
server can make the agent's machine use a few hundred MB. Local resource use
only. Fix: set `max_message_size` (a few MiB) in the config.

Fixed December 15, 2026: the connection uses a `WebSocketConfig` with a
16 MiB message and frame limit (`MAX_WS_BYTES` in `world.rs`; the real server
accepts 3 MiB inbound). Test: `frames_from_the_server_are_limited_below_the_library_default`.

### P8 (note): token over cleartext and on the command line

`ws://` is accepted for any host (`tv_tls::split_url` only restricts the pin to
`wss://`), so `--url ws://example.org/ws --token ...` sends the token and any
password in the clear without a warning. `--token` and `--password` appear in
the process list; `--token-file` and the environment variables are the quieter
options, and the help text offers them. The token file is not checked for mode.
Fix: print a warning when a token or password is sent over `ws://` to a
non-loopback host.

### P9 (note): trace logging holds the session token

`world.rs:~432` and `:~560` log whole messages with `{msg:?}` at `trace` (`-vv`
or `RUST_LOG`), including the Welcome with its `session_token`. Only at the
most verbose level, to stderr, which the MCP host may keep in a log file. The
`Hello` with the configured token is sent directly and is not logged. Fix:
redact `session_token` in that log line.

## Checked and found sound

- tv-mcp: no file writes, no process spawns, no URL fetches from server data;
  the token and CA file paths come only from the local command line and
  environment; the token is never printed or put in a tool result; the
  `Config` (which holds the token) is not formatted into a log line; stdout
  carries only MCP messages; stdin reading is line based and a bad line is a
  parse error, not a panic; unknown tool arguments are rejected; wait
  durations from the agent are bounded (`seconds`); log and chat buffers are
  capped (300 chat, 200 events, 20,000 objects); reconnect backoff is capped
  at 30 s; session-token and origin retry loops are bounded to one retry each.
- tv-mcp TLS: `wss://` uses rustls with the public roots plus an optional CA
  file, or an exact certificate pin by fragment; a pin on `ws://` is refused;
  redirects are not followed.
- `pattern.rs`: index arithmetic is bounds-safe throughout (every subject and
  pattern read goes through `p()`/`s()` or is guarded; `start_index` handles
  `i64::MIN` through `unsigned_abs`); `%b`, `%f`, `%1` back-references and
  anchors match `lstrlib.c`, including the error cases (malformed `%`, missing
  `]`, bad capture index, `%f` without `[`); recursion depth is limited to 200
  (`MAX_MATCH_DEPTH`) and restored on every normal exit; captures limited to
  32; backtracking (`.-.-.-.-b`, `(a*)*b`, `%b` on 100,000 `(`, `%f`, back
  reference `(a*)%1b`) is charged per step and cut by the budget (measured 4
  to 30 ms for the last three); matching is by bytes, so UTF-8 boundaries
  cannot panic; `gsub` output is capped at the memory limit and checked before
  each append; `plain_find` charges the bytes it compares; `gmatch` state is
  re-validated on each step; errors in a `gsub` callback are passed on without
  being swallowed.
- Other library functions: `string.rep` with a number count is charged before
  the call; `string.format` (tested with `%99.99f` x 20,000: 0.2 s), `pack`,
  `unpack`, `lower`, `upper`, `reverse`, `table.sort` and `concat` are charged by
  argument size or length, and I found no uncharged loop beyond P1 and P4.
