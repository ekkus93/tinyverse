# Android client: Wi-Fi by default — Spec

Planned on December 14, 2026 at `feec892`. The task list is
[TODO_ANDROID_WIFI.md](TODO_ANDROID_WIFI.md). It adds to
[SPEC_ANDROID.md](SPEC_ANDROID.md) section 7 (connecting).

## 1. Goal

Decided by the host on December 14, 2026: the Android client uses local
networks by default. It joins worlds over Wi-Fi (or wired Ethernet), and
over mobile data only when the person turns that on.

Why: a world is usually on the local network, and a phone may otherwise
send game traffic over mobile data without anyone noticing. The one reason
to allow mobile data is joining a home host from outside
([SPEC_INTERNET.md](SPEC_INTERNET.md)).

## 2. Which networks

| Network | Allowed by default | With "Allow mobile data" |
|---|---|---|
| Wi-Fi, including a Wi-Fi with no internet and another phone's hotspot | yes | yes |
| Ethernet (USB adapter) | yes | yes |
| `127.0.0.1` / `localhost` (a server on the same phone) | always | always |
| Mobile data | no | yes |
| A VPN | only if it runs over Wi-Fi or Ethernet | yes |

A **Wi-Fi with no internet** matters: a router that is offline, or a
phone's hotspot with its data off, is still a perfectly good local network
for Tinyverse. Android treats such a Wi-Fi as second best and may send new
connections over mobile data instead. So the client cannot simply check
"is Wi-Fi on?"; it must send its traffic over Wi-Fi explicitly.

## 3. How

- A small Android library, `TinyverseNetwork.androidlib`, in
  `Bootstrap/Plugins/Android/` beside the file picker's, using
  `ConnectivityManager`:
  - It finds a network with Wi-Fi or Ethernet transport, without requiring
    the internet capability, and binds the app's process to it
    (`bindProcessToNetwork`). Every socket the app opens after that, the
    .NET `ClientWebSocket` included, goes over that network, DNS too.
  - With "Allow mobile data" on, it clears the binding and Android picks
    the network as usual.
  - A network callback follows changes: when Wi-Fi comes back it binds to
    the new network; when the bound network is lost it clears the binding
    and reports "no allowed network".
  - Permission: `ACCESS_NETWORK_STATE` (granted at install, no prompt).
- Loopback: a connection to `127.0.0.1` or `localhost` is allowed whatever
  the networks, and the client clears the binding for a loopback world
  (it needs no network, and this works whether or not a bound process can
  reach loopback; WF0, which would have checked that, was skipped).
- `Bootstrap` glue asks the library before each connect and each
  reconnect, and the C# rule (which networks are allowed for which
  address) is plain code with EditMode tests.
- Linux is unchanged.

## 4. What the person sees

- **Settings:** "Allow mobile data", off by default, with the line "Join
  worlds over mobile data when there is no Wi-Fi. Uses your data plan."
  Stored with the other settings.
- **Connect with no allowed network:** the Connect button shows the
  refusal instead of trying: "You're not on Wi-Fi. Connect to Wi-Fi, or
  turn on Allow mobile data in Settings." A loopback address still
  connects.
- **Wi-Fi lost in a world:** the connection drops as any lost connection
  does. The reconnect waits for an allowed network and says "Waiting for
  Wi-Fi…"; it never moves to mobile data by itself. When Wi-Fi returns, it
  reconnects with the same token, as now.
- **Invite links** ([SPEC_INTERNET.md](SPEC_INTERNET.md) section 3) paste
  into the Address field as on Linux; the parser is shared.

## 5. Contracts

No proto, `tv-world` or server change. The library and its glue are in
`Bootstrap`, like the file picker; no assembly reference changes.

## 6. Testing

- EditMode: the rule table in section 2 (network kind × setting × address).
- PlayMode (Linux): the connect screen's refusal message and the waiting
  state, with the network check faked.
- On the A54:
  - Wi-Fi on: joins a world on the LAN.
  - Wi-Fi off, mobile data on, setting off: refused with the message.
  - Setting on: joins the home host over mobile data (by invite, once
    [SPEC_INTERNET.md](SPEC_INTERNET.md) is built; before that, any world
    reachable from the internet, or the test is recorded as waiting).
  - A Wi-Fi with no internet (another phone's hotspot with its data off):
    joins a world on it, and traffic does not go over mobile data.
  - Wi-Fi drops in a world: waits, then rejoins when Wi-Fi returns.
  - Loopback: joins the phone's own server
    ([SPEC_ANDROID_SERVER.md](SPEC_ANDROID_SERVER.md)), with Wi-Fi off.
