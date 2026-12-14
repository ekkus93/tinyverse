//! Limits that protect a server from strangers (SPEC_INTERNET section 4).
//!
//! * [`FailureTracker`]: failed logins per IP address. `max_failures`
//!   failures within `failure_window` lock the address out for `lockout`.
//!   Loopback is exempt. A successful login does not reset the count: a
//!   stranger who owns one valid account must not be able to wipe their
//!   record by logging in between guesses. Failures simply age out of the
//!   window. The tracker takes the time as an argument, so tests drive it
//!   with a made-up clock.
//! * [`Guard::admit`]: a connection that has been accepted but has not yet
//!   become a WebSocket (TLS handshake and HTTP request under way): at most
//!   `max_unupgraded_per_address` per remote address and `max_unupgraded`
//!   for all remote addresses; local peers have a pool of their own.
//! * [`Guard::open`]: at most `max_connections_per_address` open connections
//!   from one remote address, and connections that have not completed
//!   `Hello`: at most `max_pending_per_address` per remote address and
//!   `max_pending` for all remote addresses (local peers have a pool of
//!   their own, so strangers cannot crowd out the host). The returned
//!   [`ConnGuard`] releases the counters when dropped, whatever way the
//!   connection ends.
//!
//! Memory bound: the failure table holds at most [`MAX_TRACKED`] addresses,
//! each with at most `max_failures` timestamps. When it is full, expired
//! entries go first, then entries with failures but no lockout (least
//! recently touched first). An active lockout is never evicted: if the table
//! is full of them, an address that is not in it is refused (fail closed)
//! until one expires. The connection tables hold one entry per address with
//! an open connection, so they are bounded by the open connections
//! themselves. Addresses are keyed by [`address_key`]: the IP alone (never
//! the port), IPv4-mapped IPv6 as IPv4, other IPv6 by its /64 prefix.

use std::collections::{HashMap, VecDeque};
use std::net::IpAddr;
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};

use tv_proto::v1::ErrorCode;

use crate::config::SecurityConfig;
use crate::convert::Refusal;
use crate::netclass::{Peer, address_key};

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
    address_key(ip)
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
        match self.table.get(&ip) {
            Some(e) => match e.locked_until {
                Some(until) if now < until => true,
                Some(_) => {
                    self.table.remove(&ip);
                    false
                }
                None => false,
            },
            // Full of live lockouts: nothing may be evicted for a new
            // address, so its logins are refused (fail closed).
            None => self.table.len() >= self.capacity && self.all_locked(now),
        }
    }

    fn all_locked(&self, now: Instant) -> bool {
        self.table.values().all(|e| e.locked_until.is_some_and(|until| now < until))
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
            if self.table.len() >= self.capacity {
                return Recorded::AlreadyLocked;
            }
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

    /// Drops expired entries, then, if the table is still full, the least
    /// recently touched entry that has no active lockout. If every entry is
    /// an active lockout nothing is dropped.
    fn make_room(&mut self, now: Instant) {
        let window = self.window;
        self.table.retain(|_, e| match e.locked_until {
            Some(until) => now < until,
            None => e.failures.back().is_some_and(|t| now.saturating_duration_since(*t) < window),
        });
        if self.table.len() >= self.capacity
            && let Some(oldest) = self
                .table
                .iter()
                .filter(|(_, e)| e.locked_until.is_none())
                .min_by_key(|(_, e)| e.touched)
                .map(|(k, _)| *k)
        {
            self.table.remove(&oldest);
        }
    }
}

/// Counts of connections, in total and per address.
#[derive(Debug, Default)]
struct Pool {
    total: usize,
    per_address: HashMap<IpAddr, usize>,
}

impl Pool {
    fn full(&self, total_cap: usize, per_address_cap: Option<(IpAddr, usize)>) -> bool {
        self.total >= total_cap
            || per_address_cap
                .is_some_and(|(ip, cap)| self.per_address.get(&ip).copied().unwrap_or(0) >= cap)
    }

    fn add(&mut self, ip: Option<IpAddr>) {
        self.total += 1;
        if let Some(ip) = ip {
            *self.per_address.entry(ip).or_insert(0) += 1;
        }
    }

    fn remove(&mut self, ip: Option<IpAddr>) {
        self.total -= 1;
        if let Some(ip) = ip
            && let Some(n) = self.per_address.get_mut(&ip)
        {
            *n -= 1;
            if *n == 0 {
                self.per_address.remove(&ip);
            }
        }
    }
}

#[derive(Debug, Default)]
struct Open {
    /// Open connections of remote addresses.
    open: Pool,
    /// Connections of remote peers / of local peers that have not said
    /// `Hello`.
    pending_remote: Pool,
    pending_local: Pool,
    /// Connections that have not yet become a WebSocket.
    unupgraded_remote: Pool,
    unupgraded_local: Pool,
}

/// Why a connection was turned away.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TurnedAway {
    /// Too many open connections from this address.
    AddressFull,
    /// Too many connections that have not said `Hello`.
    TooManyPending,
    /// Too many connections that have not finished the upgrade.
    TooManyUnupgraded,
}

/// The limits of one server.
#[derive(Debug)]
pub struct Guard {
    max_connections_per_address: usize,
    max_pending: usize,
    max_pending_per_address: usize,
    max_unupgraded: usize,
    max_unupgraded_per_address: usize,
    handshake_timeout: Duration,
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
            max_pending_per_address: cfg.max_pending_per_address,
            max_unupgraded: cfg.max_unupgraded,
            max_unupgraded_per_address: cfg.max_unupgraded_per_address,
            handshake_timeout: Duration::from_secs(cfg.handshake_timeout_secs),
            failures: Mutex::new(FailureTracker::new(
                cfg.max_failures,
                Duration::from_secs(cfg.failure_window_secs),
                Duration::from_secs(cfg.lockout_secs),
            )),
            open: Mutex::new(Open::default()),
        })
    }

    /// How long a new connection may take to finish the TLS handshake and
    /// send its HTTP request.
    pub fn handshake_timeout(&self) -> Duration {
        self.handshake_timeout
    }

    /// Counts a connection that has just been accepted, before any bytes
    /// are read. Loopback and other local peers are exempt from the
    /// per-address cap and draw on their own pool.
    pub fn admit(self: &Arc<Self>, peer: &Peer) -> Result<AdmitGuard, TurnedAway> {
        let remote = peer.class.is_remote();
        let ip = remote.then(|| key(peer.addr.ip()));
        let mut open = lock(&self.open);
        let pool = if remote { &mut open.unupgraded_remote } else { &mut open.unupgraded_local };
        if pool.full(self.max_unupgraded, ip.map(|ip| (ip, self.max_unupgraded_per_address))) {
            return Err(TurnedAway::TooManyUnupgraded);
        }
        pool.add(ip);
        Ok(AdmitGuard { guard: self.clone(), ip, remote })
    }

    /// Counts a new WebSocket from `peer`, or says why not. Loopback and
    /// other local peers are exempt from the per-address caps (only remote
    /// addresses are limited) but count as pending, in a pool of their own.
    pub fn open(self: &Arc<Self>, peer: &Peer) -> Result<ConnGuard, TurnedAway> {
        let remote = peer.class.is_remote();
        let ip = remote.then(|| key(peer.addr.ip()));
        let mut open = lock(&self.open);
        if let Some(ip) = ip
            && open.open.full(usize::MAX, Some((ip, self.max_connections_per_address)))
        {
            return Err(TurnedAway::AddressFull);
        }
        let pending = if remote { &open.pending_remote } else { &open.pending_local };
        if pending.full(self.max_pending, ip.map(|ip| (ip, self.max_pending_per_address))) {
            return Err(TurnedAway::TooManyPending);
        }
        if remote {
            open.pending_remote.add(ip);
        } else {
            open.pending_local.add(None);
        }
        if ip.is_some() {
            open.open.add(ip);
        }
        Ok(ConnGuard { guard: self.clone(), ip, remote, pending: true })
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
        (open.pending_remote.total + open.pending_local.total, open.open.per_address.values().sum())
    }
}

/// One connection counted from accept until its upgrade (or its end).
#[derive(Debug)]
pub struct AdmitGuard {
    guard: Arc<Guard>,
    ip: Option<IpAddr>,
    remote: bool,
}

impl Drop for AdmitGuard {
    fn drop(&mut self) {
        let mut open = lock(&self.guard.open);
        let pool =
            if self.remote { &mut open.unupgraded_remote } else { &mut open.unupgraded_local };
        pool.remove(self.ip);
    }
}

/// One counted connection. Dropping it releases its counters.
#[derive(Debug)]
pub struct ConnGuard {
    guard: Arc<Guard>,
    ip: Option<IpAddr>,
    remote: bool,
    pending: bool,
}

impl ConnGuard {
    /// The connection has completed `Hello`: it no longer counts as pending.
    pub fn hello_done(&mut self) {
        if std::mem::take(&mut self.pending) {
            self.release_pending(&mut lock(&self.guard.open));
        }
    }

    fn release_pending(&self, open: &mut Open) {
        let pool = if self.remote { &mut open.pending_remote } else { &mut open.pending_local };
        pool.remove(self.ip);
    }
}

impl Drop for ConnGuard {
    fn drop(&mut self) {
        let mut open = lock(&self.guard.open);
        if self.pending {
            self.release_pending(&mut open);
        }
        if self.ip.is_some() {
            open.open.remove(self.ip);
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
        let b = g.open(&remote("203.0.113.2", 2)).unwrap();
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

    #[test]
    fn an_ipv6_64_shares_its_lockout_and_its_caps() {
        let (mut t, t0) = (tracker(), Instant::now());
        // Five failures from five addresses of one /64 lock the whole /64.
        for i in 0..5u16 {
            t.record_failure(ip(&format!("2001:db8:1:2:{i}::1")), t0);
        }
        assert!(t.is_locked_out(ip("2001:db8:1:2:ffff:eeee:dddd:cccc"), t0));
        assert!(!t.is_locked_out(ip("2001:db8:1:3::1"), t0));

        let g = guard(2, 100);
        let _a = g.open(&remote("2001:db8:1:2::1", 1)).unwrap();
        let _b = g.open(&remote("2001:db8:1:2:5::2", 2)).unwrap();
        assert_eq!(g.open(&remote("2001:db8:1:2:9::3", 3)).unwrap_err(), TurnedAway::AddressFull);
        let _c = g.open(&remote("2001:db8:1:3::1", 4)).unwrap();
    }

    #[test]
    fn a_flood_of_addresses_does_not_evict_a_live_lockout() {
        let mut t = FailureTracker::with_capacity(5, WINDOW, LOCKOUT, 10);
        let t0 = Instant::now();
        let victim = ip("203.0.113.1");
        for _ in 0..5 {
            t.record_failure(victim, t0);
        }
        for i in 0..200u8 {
            t.record_failure(ip(&format!("198.51.100.{i}")), t0 + secs(1 + u64::from(i)));
            assert!(t.len() <= 10);
            assert!(t.is_locked_out(victim, t0 + secs(2 + u64::from(i))), "evicted at {i}");
        }
    }

    #[test]
    fn a_table_full_of_lockouts_refuses_new_addresses() {
        let mut t = FailureTracker::with_capacity(1, WINDOW, LOCKOUT, 3);
        let t0 = Instant::now();
        for i in 0..3 {
            assert_eq!(t.record_failure(ip(&format!("198.51.100.{i}")), t0), Recorded::LockedOut);
        }
        let new = ip("198.51.100.99");
        assert!(t.is_locked_out(new, t0), "fail closed");
        assert_eq!(t.record_failure(new, t0), Recorded::AlreadyLocked);
        assert_eq!(t.len(), 3);
        // Loopback is still exempt, and a lockout that expires makes room.
        assert!(!t.is_locked_out(ip("127.0.0.1"), t0));
        let later = t0 + LOCKOUT;
        assert!(!t.is_locked_out(new, later));
        assert_eq!(t.record_failure(new, later), Recorded::LockedOut);
    }

    #[test]
    fn pending_is_capped_per_address_and_local_peers_have_their_own_pool() {
        let g = Guard::new(&SecurityConfig {
            max_pending: 3,
            max_pending_per_address: 2,
            ..SecurityConfig::default()
        });
        let _a = g.open(&remote("203.0.113.1", 1)).unwrap();
        let _b = g.open(&remote("203.0.113.1", 2)).unwrap();
        assert_eq!(g.open(&remote("203.0.113.1", 3)).unwrap_err(), TurnedAway::TooManyPending);
        // Another address can still join.
        let _c = g.open(&remote("203.0.113.2", 4)).unwrap();
        // The remote pool (3) is now full; a local peer is not affected.
        assert_eq!(g.open(&remote("203.0.113.3", 5)).unwrap_err(), TurnedAway::TooManyPending);
        let _l = g.open(&remote("127.0.0.1", 6)).unwrap();
        let _l2 = g.open(&remote("192.168.1.5", 7)).unwrap();
    }

    #[test]
    fn unupgraded_connections_are_capped_per_address_and_in_total() {
        let g = Guard::new(&SecurityConfig {
            max_unupgraded: 3,
            max_unupgraded_per_address: 2,
            ..SecurityConfig::default()
        });
        let a = g.admit(&remote("203.0.113.1", 1)).unwrap();
        let _b = g.admit(&remote("203.0.113.1", 2)).unwrap();
        assert_eq!(g.admit(&remote("203.0.113.1", 3)).unwrap_err(), TurnedAway::TooManyUnupgraded);
        let _c = g.admit(&remote("203.0.113.2", 4)).unwrap();
        assert!(g.admit(&remote("203.0.113.3", 5)).is_err());
        let _l = g.admit(&remote("127.0.0.1", 6)).unwrap();
        drop(a);
        let _d = g.admit(&remote("203.0.113.3", 5)).unwrap();
    }
}
