# Hosting a world on the internet from home

This guide is for a host who runs Tinyverse on a Linux computer at home and
wants friends elsewhere to join. Friends join by **invite link**: each link
works once, for one person, and expires. Players on your own network keep
joining as before. The design is in [SPEC_INTERNET.md](SPEC_INTERNET.md).

What you need:

- The Linux package (or the server built from source) on a computer that
  stays on while people play.
- Access to your home router's settings.
- A way to send each friend a link privately (a message, an email).

## 1. Check that your connection can be reached

Some internet providers share one public address among many customers
("carrier-grade NAT"). Then nothing you set on your router lets a friend in.

1. In your router's status page, find its **internet (WAN) address**.
2. Compare it with the address a "what is my IP" website shows from your
   computer.

If they are the same, go on. Otherwise:

- The router's address starts with `100.64` to `100.127`: your provider
  shares the address. Ask them for a public IPv4 address (sometimes called
  a static or dedicated IP); Tinyverse cannot work around this.
- It starts with `10.`, `172.16`–`172.31` or `192.168.`: there is a second
  router in front of yours, usually the provider's modem. Forward the port
  on that one too (to your router), or set the modem to "bridge mode".

## 2. Give the host computer a fixed local address

In the router, find its DHCP settings and **reserve** an address for the
host computer (often called "DHCP reservation" or "static lease"), for
example `192.168.1.20`. Otherwise the router may give the computer a
different address later and the forwarding in step 3 stops working.

## 3. Forward the port

In the router, add a **port forwarding** rule:

| Setting | Value |
|---|---|
| Protocol | TCP |
| External port | 7878 (or another you choose) |
| Internal address | the host computer's reserved address, e.g. `192.168.1.20` |
| Internal port | the port the world runs on, 7878 by default |

Forward only this one port. Do not turn on "DMZ" for the host computer.

Forward straight to the server, with nothing in between. The server tells
friends at home from strangers by their address, so a reverse proxy, an
`ssh` tunnel, a tunnelling service or a Docker published port on the host
makes every stranger look like they are at home, and they could then use
the world's password. Step 7's third check catches this.

If the computer runs a firewall (for example `ufw`), allow the port there
too: `sudo ufw allow 7878/tcp`.

## 4. A name that follows your address

Most home connections change their public address from time to time. A
link made with a raw address breaks when it changes. A free **dynamic DNS**
service gives you a name, such as `myworld.duckdns.org`, that follows your
address. Many routers can keep it up to date themselves (look for "DDNS");
otherwise the service offers a small program for that.

Tinyverse does not update the name; the router or the service does.

Without a name, use your public address, and make new invites when it
changes.

## 5. Turn on internet mode

Internet mode needs an encrypted connection (TLS). From outside your
network it lets people in only with an invite link or a login they already
have, never with the world's password.

**From the client:** on the **Host a world** screen, keep **Encrypt
connections** ticked, tick **Let invited friends join from the internet**,
and start the world. While it runs, the screen shows **Invite friends from
the internet**: enter your public name or address under **Public address
(host or host:port)**.

![The Host a world screen with Encrypt connections and Let invited friends join from the internet ticked](images/host-internet-setup.png)

While the world runs you are in it. To get back to this screen, open the
menu, choose **Leave world**, and answer **Cancel** to "Stop hosting too?"
(the world keeps running), then **Host a world**.

**From the command line:**

```
tinyverse-server tls self-signed <world-folder>   # once, if the world has no certificate
tinyverse-server run <world-folder> --self-signed --internet
```

Or put these in the world's `world.toml` so every start uses them:

```toml
internet = true
public_address = "myworld.duckdns.org:7878"
```

`run` refuses to start in internet mode without a certificate, and says
how to add one.

**Keep the certificate.** Each link carries the certificate's fingerprint
(`#sha256=…`). Making a new certificate (`tls self-signed` again, or
deleting `cert.pem`) changes it, and every link and every friend's
remembered address stops working.

## 6. Invite a friend

**From the client:** press **Invite someone**, optionally type who it is
for and choose **Visitor** or **Builder**, then **Copy** the link. The list
below shows each invite and whether it was used; **Revoke** cancels one
that has not been used.

![An invite just made: the link with Copy, and the invite list below it](images/host-invite.png)

**From the command line** (works while the world is running):

```
tinyverse-server invite create <world-folder> --note Sam
tinyverse-server invite create <world-folder> --note Ana --role builder --expires 2d
tinyverse-server invite list <world-folder>
tinyverse-server invite revoke <world-folder> <id>
```

`invite create` prints the link once, like:

```
wss://myworld.duckdns.org:7878/ws#sha256=041f8e50…0db7&invite=tvinv_…
```

Invites expire after 7 days unless you choose another time (1 hour to 30
days). The role is the world's default unless you choose; an invite never
makes someone an owner.

Send the link privately. Your friend pastes it into the **Address** field
of the Tinyverse client and connects. The first join turns the invite into
their own login, which their client remembers; after that they rejoin from
**Recent worlds** without the link.

## 7. Test from outside

Test from a device that is **not** on your home network, for example a
laptop at a friend's place, or a phone on mobile data. (A phone on your
own Wi-Fi is inside your network and proves nothing.) The Tinyverse
phone app uses Wi-Fi only until you turn on **Settings → Allow mobile
data**.

1. Make an invite and join with it from outside. It should work.
2. Join again with the same link from another fresh client. It should be
   refused: "This invite has been used or has expired."
3. Try the world's password from outside, without a link. It should be
   refused: "This world lets people in from the internet only by invite."

If nothing connects at all, check in order: step 1 (shared address), the
forwarding rule and the reserved address, the computer's firewall, and that
the world is running.

## If something goes wrong

- **A link leaked before it was used:** revoke it (`invite revoke`, or
  **Revoke** on the Host screen).
- **A link was used by the wrong person:** that person now has a login.
  Ban them (as owner, in the people list), or on the command line revoke
  their token (`tinyverse-server token list` and `token revoke`) and ban
  them (`tinyverse-server user ban`).
- **Someone keeps guessing:** an address that fails to log in 5 times in
  10 minutes is locked out for 15 minutes; the server log shows a warning
  for each lockout. The limits can be changed under `[security]` in
  `world.toml`.
- **You want to stop internet play:** stop the world, remove the
  forwarding rule, and start it without internet mode.
