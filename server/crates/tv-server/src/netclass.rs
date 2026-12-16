//! Local or remote: which kind of network a connection comes from
//! (SPEC_INTERNET section 2).
//!
//! Local is loopback (`127.0.0.0/8`, `::1`), private IPv4 (`10.0.0.0/8`,
//! `172.16.0.0/12`, `192.168.0.0/16`), link-local (`169.254.0.0/16`,
//! `fe80::/10`) and IPv6 unique-local (`fc00::/7`). Everything else is
//! remote, including carrier-grade NAT (`100.64.0.0/10`), unspecified,
//! multicast and documentation ranges. An IPv4 address carried in IPv6
//! (`::ffff:a.b.c.d`) is judged by its IPv4 address.

use std::fmt;
use std::net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr};

/// Where a connection comes from.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NetClass {
    Local,
    Remote,
}

impl NetClass {
    pub fn is_remote(self) -> bool {
        self == NetClass::Remote
    }
}

impl fmt::Display for NetClass {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            NetClass::Local => "local",
            NetClass::Remote => "remote",
        })
    }
}

/// Classifies an address.
pub fn classify(ip: IpAddr) -> NetClass {
    let local = match ip {
        IpAddr::V4(v4) => local_v4(v4),
        IpAddr::V6(v6) => match v6.to_ipv4_mapped() {
            Some(v4) => local_v4(v4),
            None => {
                let first = v6.segments()[0];
                v6.is_loopback()
                    // fe80::/10
                    || (first & 0xffc0) == 0xfe80
                    // fc00::/7
                    || (first & 0xfe00) == 0xfc00
            }
        },
    };
    if local { NetClass::Local } else { NetClass::Remote }
}

/// The address a limit is counted against: an IPv4 address as it is, an
/// IPv4-mapped IPv6 address as its IPv4 address, any other IPv6 address as
/// its /64 prefix (one home or mobile customer owns a whole /64, so the low
/// 64 bits are free to rotate). The IPv6 loopback address keeps its own
/// key so it stays recognisable as loopback.
pub fn address_key(ip: IpAddr) -> IpAddr {
    match ip {
        IpAddr::V6(v6) => match v6.to_ipv4_mapped() {
            Some(v4) => IpAddr::V4(v4),
            None if v6.is_loopback() => ip,
            None => {
                let mut s = v6.segments();
                s[4..].fill(0);
                IpAddr::V6(Ipv6Addr::from(s))
            }
        },
        v4 => v4,
    }
}

/// Whether a `local_only` listener bound to `listener` serves `peer`: a local
/// peer always, and a peer in the shared range `100.64.0.0/10` only on a
/// listener that is itself bound in that range (a Wi-Fi network that hands
/// out such addresses). The peer's class does not change.
pub fn local_only_admits(listener: IpAddr, peer: IpAddr) -> bool {
    let shared = |ip: IpAddr| match ip.to_canonical() {
        IpAddr::V4(v4) => v4.octets()[0] == 100 && (64..128).contains(&v4.octets()[1]),
        IpAddr::V6(_) => false,
    };
    !classify(peer).is_remote() || (shared(listener) && shared(peer))
}

fn local_v4(ip: Ipv4Addr) -> bool {
    ip.is_loopback() || ip.is_private() || ip.is_link_local()
}

/// The peer of a connection: its socket address and class.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Peer {
    pub addr: SocketAddr,
    pub class: NetClass,
}

impl Peer {
    pub fn new(addr: SocketAddr) -> Self {
        Peer { addr, class: classify(addr.ip()) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn local_only_admits_shared_peers_only_on_a_shared_listener() {
        let ok = |l: &str, p: &str| local_only_admits(l.parse().unwrap(), p.parse().unwrap());
        assert!(ok("100.64.0.1", "100.127.255.254"));
        assert!(ok("100.64.0.1", "::ffff:100.64.0.2"));
        assert!(ok("192.168.1.5", "192.168.1.9"));
        assert!(!ok("192.168.1.5", "100.64.0.2"));
        assert!(!ok("127.0.0.1", "100.64.0.2"));
        assert!(!ok("100.64.0.1", "100.63.255.255"));
        assert!(!ok("100.64.0.1", "100.128.0.0"));
        assert!(!ok("100.64.0.1", "203.0.113.7"));
    }

    #[test]
    fn address_keys_are_ipv4_or_the_ipv6_64() {
        let key = |s: &str| address_key(s.parse().unwrap()).to_string();
        assert_eq!(key("203.0.113.7"), "203.0.113.7");
        assert_eq!(key("::ffff:203.0.113.7"), "203.0.113.7");
        assert_eq!(key("2001:db8:1:2:aaaa:bbbb:cccc:dddd"), "2001:db8:1:2::");
        assert_eq!(key("2001:db8:1:2:1::1"), key("2001:db8:1:2:ffff::"));
        assert_ne!(key("2001:db8:1:2::1"), key("2001:db8:1:3::1"));
        assert_eq!(key("::1"), "::1");
    }

    #[test]
    fn ranges_and_their_boundaries() {
        use NetClass::{Local, Remote};
        let table = [
            // loopback
            ("126.255.255.255", Remote),
            ("127.0.0.0", Local),
            ("127.0.0.1", Local),
            ("127.255.255.255", Local),
            ("128.0.0.0", Remote),
            ("::1", Local),
            ("::", Remote),
            ("::2", Remote),
            // 10/8
            ("9.255.255.255", Remote),
            ("10.0.0.0", Local),
            ("10.255.255.255", Local),
            ("11.0.0.0", Remote),
            // 172.16/12
            ("172.15.255.255", Remote),
            ("172.16.0.0", Local),
            ("172.31.255.255", Local),
            ("172.32.0.0", Remote),
            // 192.168/16
            ("192.167.255.255", Remote),
            ("192.168.0.0", Local),
            ("192.168.255.255", Local),
            ("192.169.0.0", Remote),
            // link-local v4
            ("169.253.255.255", Remote),
            ("169.254.0.0", Local),
            ("169.254.255.255", Local),
            ("169.255.0.0", Remote),
            // link-local v6 fe80::/10
            ("fe7f:ffff::1", Remote),
            ("fe80::", Local),
            ("fe80::1", Local),
            ("febf:ffff:ffff:ffff:ffff:ffff:ffff:ffff", Local),
            ("fec0::1", Remote),
            // unique-local fc00::/7
            ("fbff:ffff::1", Remote),
            ("fc00::", Local),
            ("fd12:3456::1", Local),
            ("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", Local),
            ("fe00::", Remote),
            // carrier-grade NAT is not local
            ("100.63.255.255", Remote),
            ("100.64.0.0", Remote),
            ("100.127.255.255", Remote),
            ("100.128.0.0", Remote),
            // unspecified, broadcast, multicast, documentation, benchmarking
            ("0.0.0.0", Remote),
            ("255.255.255.255", Remote),
            ("224.0.0.1", Remote),
            ("ff02::1", Remote),
            ("192.0.2.1", Remote),
            ("198.51.100.7", Remote),
            ("203.0.113.9", Remote),
            ("198.18.0.1", Remote),
            ("2001:db8::1", Remote),
            // public
            ("8.8.8.8", Remote),
            ("1.1.1.1", Remote),
            ("93.184.216.34", Remote),
            ("2606:4700:4700::1111", Remote),
            ("2a00:1450:4001::1", Remote),
            // IPv4-mapped IPv6 is judged by its IPv4 address
            ("::ffff:127.0.0.1", Local),
            ("::ffff:10.1.2.3", Local),
            ("::ffff:172.16.0.1", Local),
            ("::ffff:172.32.0.1", Remote),
            ("::ffff:192.168.1.1", Local),
            ("::ffff:169.254.1.1", Local),
            ("::ffff:8.8.8.8", Remote),
            ("::ffff:100.64.0.1", Remote),
            ("::ffff:0.0.0.0", Remote),
        ];
        for (text, want) in table {
            let ip: IpAddr = text.parse().unwrap();
            assert_eq!(classify(ip), want, "{text}");
        }
    }

    #[test]
    fn peer_carries_its_class() {
        let local = Peer::new("192.168.1.5:4000".parse().unwrap());
        assert_eq!(local.class, NetClass::Local);
        assert!(!local.class.is_remote());
        let remote = Peer::new("[2001:4860::1]:443".parse().unwrap());
        assert_eq!(remote.class, NetClass::Remote);
        assert_eq!(remote.class.to_string(), "remote");
    }
}
