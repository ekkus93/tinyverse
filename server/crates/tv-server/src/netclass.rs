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
use std::net::{IpAddr, Ipv4Addr, SocketAddr};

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
