//! Several listeners for one world.
//!
//! A server starts with one listener ([`crate::start_with`]) and a host that
//! follows its networks (the phone app) adds and removes more while the world
//! runs: [`ServerHandle::add_listener`], [`ServerHandle::remove_listener`].
//! Every listener has its own accept loop and feeds the same world, hub,
//! guard and limits, so the connection caps count a peer once however many
//! addresses the server listens on.
//!
//! Each accepted socket passes, in this order: the `local_only` check
//! ([`Tuning::local_only`](crate::Tuning::local_only); a remote peer is closed
//! before any TLS or HTTP work), the guard's caps and the pre-upgrade
//! deadline ([`limited`]), the TLS handshake if the listener has one, and the
//! HTTP request.
//!
//! Removing a listener closes its socket and stops accepting on it. Sessions
//! that came in through it are kept: a WebSocket is independent of the
//! listener once upgraded, and when a network really goes away its sockets
//! die on their own and the player rejoins. Only a connection still waiting
//! for its upgrade is cut off with the listener.

use std::collections::BTreeMap;
use std::io;
use std::net::SocketAddr;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use anyhow::{Context, anyhow, bail};
use axum::Router;
use tokio::net::TcpListener;
use tokio::sync::{oneshot, watch};
use tokio::task::JoinHandle;

use crate::guard::Guard;
use crate::limited::{self, PeerOf};
use crate::tls;

/// Names a listener of a running server; see [`ServerHandle::add_listener`].
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub struct ListenerId(u64);

impl std::fmt::Display for ListenerId {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "listener {}", self.0)
    }
}

/// A listener of a running server.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ListenerInfo {
    pub id: ListenerId,
    /// The bound address (the real port when 0 was asked for).
    pub addr: SocketAddr,
    pub tls: bool,
}

impl ListenerInfo {
    /// `ws://<addr>/ws`, or `wss://` with TLS.
    pub fn ws_url(&self) -> String {
        format!("{}://{}{}", if self.tls { "wss" } else { "ws" }, self.addr, tv_proto::WS_PATH)
    }

    /// `http://<addr>`, or `https://` with TLS.
    pub fn http_url(&self) -> String {
        format!("{}://{}", if self.tls { "https" } else { "http" }, self.addr)
    }
}

/// How long [`ServerHandle::remove_listener`] waits for the socket to close.
const CLOSE_WAIT: Duration = Duration::from_secs(5);

/// Refusals are logged at most this often.
const REFUSAL_LOG_EVERY: Duration = Duration::from_secs(10);

/// Tells whoever waits that the socket is closed, when it is dropped.
struct ClosedGuard(Option<oneshot::Sender<()>>);

impl Drop for ClosedGuard {
    fn drop(&mut self) {
        if let Some(tx) = self.0.take() {
            let _ = tx.send(());
        }
    }
}

/// The socket of one listener: refuses non-local peers when asked, and tells
/// when it is closed.
pub struct Bound {
    inner: TcpListener,
    local_only: bool,
    peer_of: PeerOf,
    refused: Arc<AtomicU64>,
    last_logged: Option<Instant>,
    unlogged: u64,
    _closed: ClosedGuard,
}

impl axum::serve::Listener for Bound {
    type Io = tokio::net::TcpStream;
    type Addr = SocketAddr;

    async fn accept(&mut self) -> (Self::Io, Self::Addr) {
        loop {
            let (io, addr) = axum::serve::Listener::accept(&mut self.inner).await;
            let admitted = !self.local_only
                || self.inner.local_addr().is_ok_and(|bound| {
                    crate::netclass::local_only_admits(bound.ip(), (self.peer_of)(addr).addr.ip())
                });
            if !admitted {
                self.refused.fetch_add(1, Ordering::Relaxed);
                self.unlogged += 1;
                if self.last_logged.is_none_or(|t| t.elapsed() >= REFUSAL_LOG_EVERY) {
                    tracing::debug!(
                        peer = %addr.ip(),
                        refused = self.unlogged,
                        "non-local connection closed (local only)"
                    );
                    self.last_logged = Some(Instant::now());
                    self.unlogged = 0;
                }
                drop(io);
                continue;
            }
            return (io, addr);
        }
    }

    fn local_addr(&self) -> io::Result<Self::Addr> {
        self.inner.local_addr()
    }
}

struct Active {
    info: ListenerInfo,
    stop: watch::Sender<bool>,
    closed: oneshot::Receiver<()>,
    task: JoinHandle<io::Result<()>>,
}

#[derive(Default)]
struct State {
    next: u64,
    active: BTreeMap<ListenerId, Active>,
    /// Removed listeners whose accept loop may still be winding down.
    retired: Vec<JoinHandle<io::Result<()>>>,
    /// The server is shutting down: no more listeners.
    closing: bool,
}

/// What every listener of a server shares.
pub(crate) struct Listeners {
    router: Router,
    guard: Arc<Guard>,
    peer_of: PeerOf,
    tls: Option<Arc<rustls::ServerConfig>>,
    local_only: bool,
    /// The server's shutdown.
    stop: watch::Receiver<bool>,
    refused: Arc<AtomicU64>,
    state: Mutex<State>,
}

impl Listeners {
    pub(crate) fn new(
        router: Router,
        guard: Arc<Guard>,
        peer_of: PeerOf,
        tls: Option<Arc<rustls::ServerConfig>>,
        local_only: bool,
        stop: watch::Receiver<bool>,
    ) -> Self {
        Listeners {
            router,
            guard,
            peer_of,
            tls,
            local_only,
            stop,
            refused: Arc::new(AtomicU64::new(0)),
            state: Mutex::new(State::default()),
        }
    }

    fn state(&self) -> std::sync::MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Connections `local_only` has refused so far.
    pub(crate) fn refused(&self) -> u64 {
        self.refused.load(Ordering::Relaxed)
    }

    pub(crate) fn list(&self) -> Vec<ListenerInfo> {
        self.state().active.values().map(|a| a.info).collect()
    }

    /// Binds `addr` and starts accepting on it.
    pub(crate) async fn add(&self, addr: SocketAddr, tls: bool) -> anyhow::Result<ListenerInfo> {
        if tls && self.tls.is_none() {
            bail!("cannot listen with TLS on {addr}: this world has no certificate");
        }
        if self.state().closing || *self.stop.borrow() {
            bail!("the server is shutting down");
        }
        let socket =
            TcpListener::bind(addr).await.with_context(|| format!("cannot listen on {addr}"))?;
        let bound = socket.local_addr()?;
        let (closed_tx, closed) = oneshot::channel();
        let listener = Bound {
            inner: socket,
            local_only: self.local_only,
            peer_of: self.peer_of.clone(),
            refused: self.refused.clone(),
            last_logged: None,
            unlogged: 0,
            _closed: ClosedGuard(Some(closed_tx)),
        };
        let (stop_tx, mut own_stop) = watch::channel(false);
        let mut server_stop = self.stop.clone();
        let signal = async move {
            tokio::select! {
                _ = own_stop.wait_for(|s| *s) => {}
                _ = server_stop.wait_for(|s| *s) => {}
            }
        };
        // Counted and timed from accept, under TLS too, so the handshake and
        // the HTTP request are covered (SPEC_INTERNET 4).
        let limited = limited::Limited::new(listener, self.guard.clone(), self.peer_of.clone());
        let router = self.router.clone();
        let task = match (tls, &self.tls) {
            (true, Some(config)) => {
                let listener = tls::TlsListener::new(limited, config.clone())?;
                tokio::spawn(crate::serve(listener, router, signal))
            }
            _ => tokio::spawn(crate::serve(limited, router, signal)),
        };
        let mut state = self.state();
        if state.closing {
            // Shutdown began while binding.
            drop(state);
            task.abort();
            bail!("the server is shutting down");
        }
        state.next += 1;
        let id = ListenerId(state.next);
        let info = ListenerInfo { id, addr: bound, tls };
        state.active.insert(id, Active { info, stop: stop_tx, closed, task });
        tracing::info!(%id, addr = %bound, tls, local_only = self.local_only, "listening");
        Ok(info)
    }

    /// Stops accepting on a listener and waits until its socket is closed.
    pub(crate) async fn remove(&self, id: ListenerId) -> anyhow::Result<()> {
        let active = {
            let mut state = self.state();
            state.retired.retain(|t| !t.is_finished());
            state.active.remove(&id)
        };
        let Some(Active { info, stop, closed, task }) = active else {
            return Err(anyhow!("no {id} (already removed?)"));
        };
        let _ = stop.send(true);
        self.state().retired.push(task);
        if tokio::time::timeout(CLOSE_WAIT, closed).await.is_err() {
            tracing::warn!(%id, addr = %info.addr, "listener socket still open after removal");
        }
        tracing::info!(%id, addr = %info.addr, "listener removed");
        Ok(())
    }

    /// At shutdown: no more listeners; waits for every accept loop to end.
    /// The first error of one is the result.
    pub(crate) async fn close_all(&self) -> io::Result<()> {
        let tasks: Vec<_> = {
            let mut state = self.state();
            state.closing = true;
            let active = std::mem::take(&mut state.active);
            let retired = std::mem::take(&mut state.retired);
            active.into_values().map(|a| a.task).chain(retired).collect()
        };
        let mut result = Ok(());
        for task in tasks {
            match task.await {
                Ok(Ok(())) => {}
                Ok(Err(e)) => result = result.and(Err(e)),
                Err(e) => result = result.and(Err(io::Error::other(e.to_string()))),
            }
        }
        result
    }
}
