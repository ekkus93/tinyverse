# Hosting on the internet from home — Spec

Planned on December 14, 2026 at `401683b`. The task list is
[TODO_INTERNET.md](TODO_INTERNET.md). This answers open question 1 in
[SPEC.md](SPEC.md) section 13 for one case: a Linux host at home, reached
through a forwarded port by friends the host invites.

## 1. Goal and scope

A host runs the Linux server at home, forwards one port on the router, and
sends each friend an invite link. A friend anywhere on the internet pastes
the link into the client and joins. Players on the host's own network join
as they do today.

Decided by the host on December 14, 2026:

- Linux host at home first. The Android server app
  ([SPEC_ANDROID_SERVER.md](SPEC_ANDROID_SERVER.md)) never goes on the
  internet.
- Friends join by **invite link**, not by a shared password.
- No Tailscale, relay, or other outside service.

In scope:

- Invite links: single use, expiring, one per person (section 3).
- An internet mode for a world: TLS required; from outside the local
  network only invites and tokens are accepted, never the password
  (section 2).
- Protection against strangers who find the port: limits on failed logins
  and on connections per address, less information for them (section 4).
- How to forward the port and keep a stable address (section 5).
- A security review of the network-facing code before the first real use
  (section 6).

Out of scope:

- Hosting from a phone over the internet, and a relay to make it possible.
- Worlds open to anyone who finds the address.
- Hole punching and automatic port mapping (UPnP or NAT-PMP); see section 9.
- Certificates from a public authority (Let's Encrypt). The pinned
  self-signed certificate already gives a secure link; see section 2.
- Reverse proxies in front of the server. The server must see each
  connection's real address.

## 2. Local and remote connections

The server sorts every connection by the address it comes from:

- **Local:** loopback (`127.0.0.0/8`, `::1`), private IPv4 (`10.0.0.0/8`,
  `172.16.0.0/12`, `192.168.0.0/16`), link-local (`169.254.0.0/16`,
  `fe80::/10`) and IPv6 unique-local (`fc00::/7`).
- **Remote:** everything else.

An IPv4 address carried in IPv6 (`::ffff:a.b.c.d`) is judged by its IPv4
address. Today only the TLS listener sees the peer's address; both
listeners pass it to the session.

### Internet mode

A world turns it on in `world.toml` (`internet = true`) or with
`run --internet`. In internet mode:

- **TLS is required.** `run` refuses to start without a certificate
  (`--self-signed`, `cert.pem`/`key.pem` in the world directory, or
  `--tls-cert`/`--tls-key`). The self-signed certificate is pinned by its
  fingerprint in the link (`#sha256=…`), so a friend's client accepts
  exactly that certificate. That is as strong as a certificate from an
  authority, and needs no domain name.
- **Remote connections:** the join password is refused with `AUTH_FAILED`
  ("this world lets people in from the internet only by invite; ask the
  host for an invite link"). A token or an invite is accepted.
- **Local connections:** unchanged. Password, token or invite.
- `GET /info` answers remote addresses with 404; `GET /health` still
  answers (section 4).

Without internet mode nothing changes, except the limits in section 4,
which apply always.

## 3. Invites

### What an invite is

- A random code of 32 bytes, written as `tvinv_` plus URL-safe base64 with
  no padding. The prefix tells the server it is an invite, not a token.
- **Single use.** Redeeming it creates a user; after that it is spent.
- **Expires** 7 days after it is made by default; `--expires` sets 1 hour
  to 30 days.
- **Role:** the world's `default_role`, or `--role visitor|builder`. Never
  `owner`.
- **Note:** an optional label for the host, such as "Sam", shown in
  `invite list`. It is not the display name; the friend chooses that.
- The store keeps only the code's SHA-256, as it does for tokens, in a new
  table `invites` (hash, note, role, created, expires, redeemed, the user it
  made). This is a `tv-store` schema version, not a contract change.

### Redeeming

The client sends the invite code in `Hello.token`, with a display name in
`Hello.name`. **No protocol change:** `Hello.token` and
`Welcome.session_token` exist, and `Welcome` already returns a session
token to a new user.

The server, in `admit`:

1. Sees the `tvinv_` prefix.
2. Checks the display name and capacity, as for any new user, so a
   refused join does not spend the invite.
3. In one store transaction, checks that the invite exists, has not
   expired, has not been revoked and has not been redeemed; creates the
   user with the invite's role; and marks the invite redeemed by that user.
   Two clients redeeming the same code at once: one wins, the other is
   refused.
4. Returns the new user's session token in `Welcome`, as for a newcomer by
   password.

A spent, expired, revoked or unknown invite is refused with `INVALID_TOKEN`
("this invite has been used or has expired; ask the host for a new one").
It counts as a failed login (section 4). Invites are accepted from local
and remote addresses alike, with or without internet mode.

### Making and managing invites

- `tinyverse-server invite create <dir> [--note <text>] [--role
  visitor|builder] [--expires <duration>] [--address <host[:port]>]` prints
  the link, once.
- `invite list <dir>` shows notes, roles, expiry and state (open,
  redeemed by whom, expired, revoked), never codes.
- `invite revoke <dir> <id>` revokes an open invite.
- These work while the world is running, as `token create` does: the
  server reads invites from the store when one is redeemed.
- The address in the link comes from `--address`, else
  `public_address` in `world.toml`; with neither, `invite create` refuses
  and says how to set it.
- The Linux client's Host screen gains, for a running world in internet
  mode, a public-address field, "Invite someone" (note, role; shows the
  link with a Copy button), and the invite list with Revoke. It runs the
  packaged `tinyverse-server invite` commands, as it runs the server.

### The link

```
wss://<public address>:<port>/ws#sha256=<certificate hex>&invite=<code>
```

- The fragment (after `#`) is never sent over the network as part of the
  address; only the client reads it.
- The client's address parser (`Net/WorldAddress.cs`) accepts
  `&invite=<code>` after the fingerprint. An invite without a fingerprint
  is refused ("an invite link must include the #sha256= fingerprint").
- The client uses the invite only when it has no stored token for that
  world. On `Welcome` it stores the session token as it does now. The
  address it remembers and shows in Recent worlds has the invite removed.
- Sharing the link: copy and paste, by any private channel. Chat apps do
  not make `wss://` links tappable, so the friend pastes it into the
  Address field.

## 4. Limits for strangers

These apply in every mode; remote addresses get the stricter numbers.

- **Failed logins per address:** a wrong password, unknown token, or bad
  invite counts as one failure. After 5 failures from one address in 10
  minutes, that address is refused for 15 minutes with `RATE_LIMITED`
  ("too many failed attempts; try again later"), before any password is
  checked. Loopback is exempt. Each lockout is logged at warn with the
  address. An IPv6 address counts as its /64 prefix (a customer owns the
  whole /64), an IPv4-mapped one as its IPv4 address; this holds for every
  per-address limit below. The failure table is bounded (10,000 addresses):
  when full it forgets addresses with failures but no lockout first, never a
  live lockout; if it is full of lockouts, logins from further new
  addresses are refused until one expires.
- **Connections per address:** at most 8 open connections from one remote
  address; at most 4 per address, and 64 for all remote addresses
  together, that have not finished `Hello` (local peers have their own pool
  of 64 and no per-address limit). Over any of these, new connections are
  refused at once.
- **Before the upgrade:** a connection has 10 s from accept to finish the
  TLS handshake and send its HTTP request; after that it is closed. At most
  16 per remote address and 256 for all remote addresses (local peers have
  their own pool of 256) may be in that state; over either, the connection
  is closed at once.
- **Login deadline:** unchanged at 10 s to send `Hello`.
- **Message size:** unchanged (`WS_HARD_LIMIT`); uploads keep their
  limits.
- **`/info`:** remote addresses get 404. It names the world and counts
  users, which strangers do not need.
- **Logs:** every remote join, refusal, invite redemption and lockout is
  logged with the address and, for a join, the user.

The numbers are settings with these defaults, under `[security]` in
`world.toml`: `max_failures`, `failure_window_secs`, `lockout_secs`,
`max_connections_per_address`, `max_pending`, `max_pending_per_address`,
`handshake_timeout_secs`, `max_unupgraded`, `max_unupgraded_per_address`.
Internet mode without TLS is refused at start, by the library as well as the
command line.

## 5. Router, address and certificate

A guide, `docs/HOSTING_INTERNET.md`, walks a host through:

1. Checking that forwarding can work at all: if the router's own internet
   address differs from the address the outside world sees (often
   `100.64.x.x`, carrier-grade NAT), the provider shares one address among
   customers and no forwarding reaches the host. The guide says so plainly;
   the fix is with the provider (a public or IPv6 address), not Tinyverse.
2. A fixed address for the host on the home network (a DHCP reservation in
   the router).
3. Forwarding one TCP port (default 7878) to it.
4. A stable public name with a free dynamic DNS service, because most home
   connections change their public IP from time to time. A link made with
   a raw IP breaks when it changes; a link with the name does not. The
   router or the service's own client keeps the name up to date; Tinyverse
   does not.
5. `public_address` in `world.toml`, then `invite create`.
6. Testing from outside: a phone on mobile data (with "Allow mobile data"
   on; [SPEC_ANDROID_WIFI.md](SPEC_ANDROID_WIFI.md)) joins with an invite.
7. What to do if a link leaks before it is used: `invite revoke`. After it
   is used, it is worthless; revoke the user's token instead
   (`token revoke`) and ban if needed.

**The certificate:** the world keeps one self-signed certificate. A new one
changes the fingerprint, so every link and every friend's remembered
address would need replacing; `tls self-signed` warns about that when the
world is in internet mode.

## 6. Security review

Before the first real use from the internet, the network-facing code is
reviewed: session admission, invites, tokens, the limits above, uploads,
the Lua sandbox, and the owner's admin commands. Each finding is fixed or
written down as accepted, with a reason, before internet mode is used for
real.

## 7. Contracts

- **Proto:** no change. Invites travel in `Hello.token`; existing error
  codes cover every refusal.
- **`tv-world`:** no change. Admission, invites and limits live in
  `tv-server` and `tv-store`.
- **Unity assemblies:** no change. The parser change is in `Net`; the Host
  screen's invite controls are in `Host` and its glue in `Bootstrap`.

## 8. Testing

- `tv-store`: the invites table and its schema upgrade; redeem once, twice,
  expired, revoked; two redemptions racing.
- `tv-server`: address classification (tables of local and remote
  addresses, mapped IPv6); internet mode refusing the password from a
  remote address and accepting it locally; invites end to end; failure
  lockout and its expiry; connection caps; `/info` from remote; `run
  --internet` without TLS refused. Remote addresses are simulated in tests
  by an override, since tests connect over loopback.
- `tv-cli`: joins with an invite link, so the smoke test can cover
  invites.
- Client: the parser accepts and strips `&invite=`; an invite is sent only
  without a stored token; Recent worlds never shows it.
- By hand: the host's router forwarded, a phone on mobile data and a
  laptop on another network join by invite; a used link is refused; a
  password from outside is refused.

## 9. Open questions

1. **Automatic port mapping (UPnP/NAT-PMP).** Convenient, but it lets any
   program on the network open router ports, and many routers ship it
   off. Proposed: leave it out; the guide covers forwarding by hand.
2. **IPv6.** If the home connection has IPv6, the host's address may be
   reachable without forwarding, through a firewall rule instead. The
   guide covers IPv4 forwarding; IPv6 works if the router allows it, and is
   not tested by default.
