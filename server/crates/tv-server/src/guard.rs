//! Limits that protect a server from strangers (SPEC_INTERNET section 4).
//!
//! * [`FailureTracker`]: failed logins per IP address. `max_failures`
//!   failures within `failure_window` lock the address out for `lockout`.
//!   Loopback is exempt. A successful login does not reset the count: a
//!   stranger who owns one valid account must not be able to wipe their
//!   record by logging in between guesses. Failures simply age out of the
//!   window. The tracker takes the time as an argument, so tests drive it
//!   with a made-up clock.
//! * [`Guard::open`]: at most `max_connections_per_address` open connections
//!   from one remote address, and at most `max_pending` connections that
//!   have not completed `Hello`. The returned [`ConnGuard`] releases both
//!   counters when dropped, whatever way the connection ends.
//!
//! Memory bound: the failure table holds at most [`MAX_TRACKED`] addresses,
//! each with at most `max_failures` timestamps. When it is full, expired
//! entries go first, then the least recently touched one. A flood of
//! distinct addresses can therefore push out an older lockout; that costs
//! the attacker one address per forgotten lockout and keeps memory fixed.
//! The connection table holds one entry per address with an open
//! connection, so it is bounded by the open connections themselves.
//! Addresses are keyed as the IP alone (IPv4-mapped IPv6 as IPv4), never
//! with the port.

use std::collections::{HashMap, VecDeque};
use std::net::IpAddr;
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};

use tv_proto::v1::ErrorCode;

use crate::config::SecurityConfig;
use crate::convert::Refusal;
use crate::netclass::Peer;

/// Most addresses the failure table remembers.
pub const MAX_TRACKED: usize = 10_000;

/// The message of a refusal because of a lockout.
pub const LOCKED_OUT: &str = "too many failed attempts; try again later";

/// What recording a failure did.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Recorded {
    /// Loopback: never counted.
    Exempt,
    /// Counted; the address is not locked out.
    Counted,
    /// This failure locked the address out.
    LockedOut,
    /// The address was already locked out; nothing changed.
    AlreadyLocked,
}

#[derive(Debug)]
struct Entry {
    /// Times of the failures still inside the window (oldest first).
    failures: VecDeque<Instant>,
    locked_until: Option<Instant>,
    touched: Instant,
}

/// Failed logins per address.
#[derive(Debug)]
pub struct FailureTracker {
    max_failures: usize,
    window: Duration,
    lockout: Duration,
    capacity: usize,
    table: HashMap<IpAddr, Entry>,
}

fn key(ip: IpAddr) -> IpAddr {
    match ip {
        IpAddr::V6(v6) => v6.to_ipv4_mapped().map_or(ip, IpAddr::V4),
        v4 => v4,
    }
}

impl FailureTracker {
    pub fn new(max_failures: u32, window: Duration, lockout: Duration) -> Self {
        Self::with_capacity(max_failures, window, lockout, MAX_TRACKED)
    }

    pub fn with_capacity(
        max_failures: u32,
        window: Duration,
        lockout: Duration,
        capacity: usize,
    ) -> Self {
        FailureTracker {
            max_failures: max_failures.max(1) as usize,
            window,
            lockout,
            capacity: capacity.max(1),
            table: HashMap::new(),
        }
    }

    /// Number of addresses remembered.
    pub fn len(&self) -> usize {
        self.table.len()
    }

    pub fn is_empty(&self) -> bool {
        self.table.is_empty()
    }

    /// Is `ip` locked out at `now`? An expired lockout is forgotten.
    pub fn is_locked_out(&mut self, ip: IpAddr, now: Instant) -> bool {
        let ip = key(ip);
        if ip.is_loopback() {
            return false;
        }
        match self.table.get(&ip).and_then(|e| e.locked_until) {
            Some(until) if now < until => true,
            Some(_) => {
                self.table.remove(&ip);
                false
            }
            None => false,
        }
    }

    /// Records one failed login from `ip` at `now`.
    pub fn record_failure(&mut self, ip: IpAddr, now: Instant) -> Recorded {
        let ip = key(ip);
        if ip.is_loopback() {
            return Recorded::Exempt;
        }
        if self.is_locked_out(ip, now) {
            return Recorded::AlreadyLocked;
        }
        if !self.table.contains_key(&ip) && self.table.len() >= self.capacity {
            self.make_room(now);
        }
        let window = self.window;
        let entry = self.table.entry(ip).or_insert_with(|| Entry {
            failures: VecDeque::new(),
            locked_until: None,
            touched: now,
        });
        entry.touched = now;
        while entry.failures.front().is_some_and(|t| now.saturating_duration_since(*t) >= window) {
            entry.failures.pop_front();
        }
        entry.failures.push_back(now);
        if entry.failures.len() >= self.max_failures {
            entry.failures.clear();
            entry.locked_until = Some(now + self.lockout);
            Recorded::LockedOut
        } else {
            Recorded::Counted
        }
    }

    /// Drops expired entries, then the least recently touched one if the
    /// table is still full.
    fn make_room(&mut self, now: Instant) {
        let window = self.window;
        self.table.retain(|_, e| match e.locked_until {
            Some(until) => now < until,
            None => e.failures.back().is_some_and(|t| now.saturating_duration_since(*t) < window),
        });
        if self.table.len() >= self.capacity
            && let Some(oldest) = self.table.iter().min_by_key(|(_, e)| e.touched).map(|(k, _)| *k)
        {
            self.table.remove(&oldest);
        }
    }
}

#[derive(Debug, Default)]
struct Open {
    per_address: HashMap<IpAddr, usize>,
    pending: usize,
}

/// Why a connection was turned away.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TurnedAway {
    /// Too many open connections from this address.
    AddressFull,
    /// Too many connections that have not said `Hello`.
    TooManyPending,
}

/// The limits of one server.
#[derive(Debug)]
pub struct Guard {
    max_connections_per_address: usize,
    max_pending: usize,
    failures: Mutex<FailureTracker>,
    open: Mutex<Open>,
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(|e| e.into_inner())
}

impl Guard {
    pub fn new(cfg: &SecurityConfig) -> Arc<Guard> {
        Arc::new(Guard {
            max_connections_per_address: cfg.max_connections_per_address,
            max_pending: cfg.max_pending,
            failures: Mutex::new(FailureTracker::new(
                cfg.max_failures,
                Duration::from_secs(cfg.failure_window_secs),
                Duration::from_secs(cfg.lockout_secs),
            )),
            open: Mutex::new(Open::default()),
        })
    }

    /// Counts a new connection from `peer`, or says why not. Loopback and
    /// other local peers are exempt from the per-address cap (only remote
    /// addresses are limited) but count as pending.
    pub fn open(self: &Arc<Self>, peer: &Peer) -> Result<ConnGuard, TurnedAway> {
        let ip = key(peer.addr.ip());
        let per_address = peer.class.is_remote();
        let mut open = lock(&self.open);
        if open.pending >= self.max_pending {
            return Err(TurnedAway::TooManyPending);
        }
        if per_address {
            let n = open.per_address.entry(ip).or_insert(0);
            if *n >= self.max_connections_per_address {
                if *n == 0 {
                    open.per_address.remove(&ip);
                }
                return Err(TurnedAway::AddressFull);
            }
            *n += 1;
        }
        open.pending += 1;
        Ok(ConnGuard { guard: self.clone(), ip, per_address, pending: true })
    }

    /// `RATE_LIMITED` if `ip` is locked out. Call before checking anything
    /// secret.
    pub fn check_login_allowed(&self, ip: IpAddr) -> Result<(), Refusal> {
        if lock(&self.failures).is_locked_out(ip, Instant::now()) {
            Err(Refusal::new(ErrorCode::RateLimited, LOCKED_OUT))
        } else {
            Ok(())
        }
    }

    /// Records a failed login (wrong or missing password, unknown token,
    /// bad invite) from `ip`; logs a lockout once, at warn.
    pub fn record_login_failure(&self, ip: IpAddr) {
        let recorded = lock(&self.failures).record_failure(ip, Instant::now());
        if recorded == Recorded::LockedOut {
            tracing::warn!(address = %key(ip), "too many failed logins: address locked out");
        }
    }

    #[cfg(test)]
    fn counts(&self) -> (usize, usize) {
        let open = lock(&self.open);
        (open.pending, open.per_address.values().sum())
    }
}

/// One counted connection. Dropping it releases its counters.
#[derive(Debug)]
pub struct ConnGuard {
    guard: Arc<Guard>,
    ip: IpAddr,
    per_address: bool,
    pending: bool,
}

impl ConnGuard {
    /// The connection has completed `Hello`: it no longer counts as pending.
    pub fn hello_done(&mut self) {
        if std::mem::take(&mut self.pending) {
            lock(&self.guard.open).pending -= 1;
        }
    }
}

impl Drop for ConnGuard {
    fn drop(&mut self) {
        let mut open = lock(&self.guard.open);
        if self.pending {
            open.pending -= 1;
        }
        if self.per_address
            && let Some(n) = open.per_address.get_mut(&self.ip)
        {
            *n -= 1;
            if *n == 0 {
                open.per_address.remove(&self.ip);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const WINDOW: Duration = Duration::from_secs(600);
    const LOCKOUT: Duration = Duration::from_secs(900);

    fn ip(s: &str) -> IpAddr {
        s.parse().unwrap()
    }

    fn tracker() -> FailureTracker {
        FailureTracker::new(5, WINDOW, LOCKOUT)
    }

    fn secs(n: u64) -> Duration {
        Duration::from_secs(n)
    }

    #[test]
    fn counts_within_the_window_and_locks_on_the_limit() {
        let (mut t, t0, a) = (tracker(), Instant::now(), ip("203.0.113.1"));
        for i in 0..4 {
            assert_eq!(t.record_failure(a, t0 + secs(i)), Recorded::Counted);
            assert!(!t.is_locked_out(a, t0 + secs(i)));
        }
        assert_eq!(t.record_failure(a, t0 + secs(4)), Recorded::LockedOut);
        assert!(t.is_locked_out(a, t0 + secs(5)));
        // Another address is not affected.
        assert!(!t.is_locked_out(ip("203.0.113.2"), t0 + secs(5)));
        // Failures while locked do not extend it.
        assert_eq!(t.record_failure(a, t0 + secs(100)), Recorded::AlreadyLocked);
        assert!(!t.is_locked_out(a, t0 + secs(4) + LOCKOUT));
    }

    #[test]
    fn the_window_slides() {
        let (mut t, t0, a) = (tracker(), Instant::now(), ip("203.0.113.1"));
        // Four failures, then a long pause: they have aged out.
        for i in 0..4 {
            t.record_failure(a, t0 + secs(i));
        }
        assert_eq!(t.record_failure(a, t0 + secs(700)), Recorded::Counted);
        // Failures at 700, 701, 702, 703 and 704 are within one window.
        for i in 1..4 {
            assert_eq!(t.record_failure(a, t0 + secs(700 + i)), Recorded::Counted);
        }
        assert_eq!(t.record_failure(a, t0 + secs(704)), Recorded::LockedOut);

        // A failure every 200 s never reaches 5 in 600 s.
        let b = ip("203.0.113.2");
        for i in 0..20 {
            assert_eq!(t.record_failure(b, t0 + secs(200 * i)), Recorded::Counted);
        }
    }

    #[test]
    fn the_lockout_expires_and_the_count_restarts() {
        let (mut t, t0, a) = (tracker(), Instant::now(), ip("203.0.113.1"));
        for _ in 0..5 {
            t.record_failure(a, t0);
        }
        assert!(t.is_locked_out(a, t0 + LOCKOUT - secs(1)));
        assert!(!t.is_locked_out(a, t0 + LOCKOUT));
        assert!(t.is_empty(), "an expired lockout is forgotten");
        // A fresh start: four more failures do not lock.
        for i in 0..4 {
            assert_eq!(t.record_failure(a, t0 + LOCKOUT + secs(i)), Recorded::Counted);
        }
    }

    #[test]
    fn loopback_is_exempt() {
        let (mut t, t0) = (tracker(), Instant::now());
        for a in ["127.0.0.1", "::1", "::ffff:127.0.0.1"] {
            for _ in 0..50 {
                assert_eq!(t.record_failure(ip(a), t0), Recorded::Exempt);
            }
            assert!(!t.is_locked_out(ip(a), t0));
        }
        assert!(t.is_empty());
    }

    #[test]
    fn mapped_ipv6_is_the_same_address_as_ipv4() {
        let (mut t, t0) = (tracker(), Instant::now());
        for _ in 0..4 {
            t.record_failure(ip("203.0.113.1"), t0);
        }
        assert_eq!(t.record_failure(ip("::ffff:203.0.113.1"), t0), Recorded::LockedOut);
        assert!(t.is_locked_out(ip("203.0.113.1"), t0));
    }

    #[test]
    fn the_table_is_bounded() {
        let mut t = FailureTracker::with_capacity(5, WINDOW, LOCKOUT, 10);
        let t0 = Instant::now();
        for i in 0..100u8 {
            t.record_failure(ip(&format!("198.51.100.{i}")), t0 + secs(u64::from(i)));
            assert!(t.len() <= 10);
        }
        assert_eq!(t.len(), 10);
        // The oldest were dropped, the newest are kept.
        assert!(t.table.contains_key(&ip("198.51.100.99")));
        assert!(!t.table.contains_key(&ip("198.51.100.0")));
        // Expired entries go before live ones.
        let later = t0 + secs(100) + WINDOW;
        t.record_failure(ip("192.0.2.1"), later);
        assert_eq!(t.len(), 1);
    }

    fn remote(ip: &str, port: u16) -> Peer {
        Peer::new(std::net::SocketAddr::new(ip.parse().unwrap(), port))
    }

    fn guard(per_address: usize, pending: usize) -> Arc<Guard> {
        Guard::new(&SecurityConfig {
            max_connections_per_address: per_address,
            max_pending: pending,
            ..SecurityConfig::default()
        })
    }

    #[test]
    fn per_address_cap_and_release() {
        let g = guard(2, 100);
        let a = g.open(&remote("203.0.113.1", 1)).unwrap();
        let b = g.open(&remote("203.0.113.1", 2)).unwrap();
        assert_eq!(g.open(&remote("203.0.113.1", 3)).unwrap_err(), TurnedAway::AddressFull);
        // Another address, and a local one, are not limited by it.
        let _c = g.open(&remote("203.0.113.2", 1)).unwrap();
        let _l: Vec<_> = (0..5).map(|p| g.open(&remote("127.0.0.1", p)).unwrap()).collect();
        drop(a);
        let _d = g.open(&remote("203.0.113.1", 4)).unwrap();
        drop(b);
    }

    #[test]
    fn pending_cap_is_released_by_hello_or_drop() {
        let g = guard(100, 2);
        let mut a = g.open(&remote("203.0.113.1", 1)).unwrap();
        let b = g.open(&remote("127.0.0.1", 2)).unwrap();
        assert_eq!(g.open(&remote("203.0.113.9", 3)).unwrap_err(), TurnedAway::TooManyPending);
        a.hello_done();
        a.hello_done(); // idempotent
        let c = g.open(&remote("203.0.113.9", 3)).unwrap();
        drop(b);
        drop(c);
        drop(a);
        assert_eq!(g.counts(), (0, 0));
    }

    #[test]
    fn a_turned_away_connection_leaves_no_count() {
        let g = guard(1, 1);
        let a = g.open(&remote("203.0.113.1", 1)).unwrap();
        assert!(g.open(&remote("203.0.113.1", 2)).is_err());
        assert!(g.open(&remote("203.0.113.5", 2)).is_err());
        drop(a);
        assert_eq!(g.counts(), (0, 0));
    }
}
