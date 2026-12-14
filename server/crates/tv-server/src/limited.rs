//! Limits on connections before the WebSocket upgrade (SPEC_INTERNET
//! section 4).
//!
//! [`Limited`] wraps a listener. Every accepted connection is counted
//! ([`Guard::admit`]) before a byte is read, and wrapped in [`Deadline`]:
//! until the connection is upgraded (or the request is answered some other
//! way and the connection closed) it may live only `handshake_timeout`
//! from accept. When the deadline passes, reads and writes fail and the
//! connection is closed. Put under the TLS listener, the deadline covers the
//! TLS handshake as well as the HTTP request, and the cap covers the
//! handshakes in progress.
//!
//! The upgrade handler calls [`Pre::upgraded`], which lifts the deadline
//! and gives back the pre-upgrade count (the WebSocket is then counted by
//! [`Guard::open`]).

use std::future::Future;
use std::io;
use std::net::SocketAddr;
use std::pin::Pin;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::task::{Context, Poll};

use tokio::io::{AsyncRead, AsyncWrite, ReadBuf};
use tokio::time::{Instant, Sleep};

use crate::guard::{AdmitGuard, Guard};
use crate::netclass::Peer;

/// The state of a connection that may not have been upgraded yet.
pub struct Pre {
    upgraded: AtomicBool,
    count: Mutex<Option<AdmitGuard>>,
}

/// Only whether it was upgraded: the count holds the whole guard.
impl std::fmt::Debug for Pre {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Pre").field("upgraded", &self.upgraded).finish_non_exhaustive()
    }
}

impl Pre {
    /// The connection is a WebSocket now: no deadline, no pre-upgrade count.
    pub fn upgraded(&self) {
        self.upgraded.store(true, Ordering::Release);
        self.count.lock().unwrap_or_else(|e| e.into_inner()).take();
    }
}

/// The address of an accepted connection, and its [`Pre`] state.
#[derive(Clone)]
pub struct LimitedAddr {
    pub addr: SocketAddr,
    /// `None` for the listener's own address.
    pub pre: Option<Arc<Pre>>,
}

/// Only the address: axum logs it for every connection (at trace level), and
/// the [`Pre`] state holds the whole guard, lockout table included.
impl std::fmt::Debug for LimitedAddr {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        self.addr.fmt(f)
    }
}

/// A connection that fails once its deadline has passed, unless it was
/// upgraded by then.
pub struct Deadline<Io> {
    io: Io,
    pre: Arc<Pre>,
    sleep: Pin<Box<Sleep>>,
}

impl<Io> Deadline<Io> {
    fn check(&mut self, cx: &mut Context<'_>) -> io::Result<()> {
        if self.pre.upgraded.load(Ordering::Acquire) {
            return Ok(());
        }
        if self.sleep.as_mut().poll(cx).is_ready() {
            return Err(io::Error::new(
                io::ErrorKind::TimedOut,
                "the connection did not finish its handshake and request in time",
            ));
        }
        Ok(())
    }
}

impl<Io: AsyncRead + Unpin> AsyncRead for Deadline<Io> {
    fn poll_read(
        mut self: Pin<&mut Self>,
        cx: &mut Context<'_>,
        buf: &mut ReadBuf<'_>,
    ) -> Poll<io::Result<()>> {
        if let Err(e) = self.check(cx) {
            return Poll::Ready(Err(e));
        }
        Pin::new(&mut self.io).poll_read(cx, buf)
    }
}

impl<Io: AsyncWrite + Unpin> AsyncWrite for Deadline<Io> {
    fn poll_write(
        mut self: Pin<&mut Self>,
        cx: &mut Context<'_>,
        buf: &[u8],
    ) -> Poll<io::Result<usize>> {
        if let Err(e) = self.check(cx) {
            return Poll::Ready(Err(e));
        }
        Pin::new(&mut self.io).poll_write(cx, buf)
    }

    fn poll_flush(mut self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
        if let Err(e) = self.check(cx) {
            return Poll::Ready(Err(e));
        }
        Pin::new(&mut self.io).poll_flush(cx)
    }

    fn poll_shutdown(mut self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
        Pin::new(&mut self.io).poll_shutdown(cx)
    }

    fn poll_write_vectored(
        mut self: Pin<&mut Self>,
        cx: &mut Context<'_>,
        bufs: &[io::IoSlice<'_>],
    ) -> Poll<io::Result<usize>> {
        if let Err(e) = self.check(cx) {
            return Poll::Ready(Err(e));
        }
        Pin::new(&mut self.io).poll_write_vectored(cx, bufs)
    }

    fn is_write_vectored(&self) -> bool {
        self.io.is_write_vectored()
    }
}

/// How a [`Limited`] listener finds the [`Peer`] of an address.
pub type PeerOf = Arc<dyn Fn(SocketAddr) -> Peer + Send + Sync>;

/// A listener that counts and times every connection it accepts.
pub struct Limited<L> {
    inner: L,
    guard: Arc<Guard>,
    peer_of: PeerOf,
}

impl<L> Limited<L> {
    pub fn new(inner: L, guard: Arc<Guard>, peer_of: PeerOf) -> Self {
        Limited { inner, guard, peer_of }
    }
}

impl<L> axum::serve::Listener for Limited<L>
where
    L: axum::serve::Listener<Addr = SocketAddr>,
{
    type Io = Deadline<L::Io>;
    type Addr = LimitedAddr;

    async fn accept(&mut self) -> (Self::Io, Self::Addr) {
        loop {
            let (io, addr) = self.inner.accept().await;
            let peer = (self.peer_of)(addr);
            match self.guard.admit(&peer) {
                Ok(count) => {
                    let pre = Arc::new(Pre {
                        upgraded: AtomicBool::new(false),
                        count: Mutex::new(Some(count)),
                    });
                    let deadline = Instant::now() + self.guard.handshake_timeout();
                    let io = Deadline {
                        io,
                        pre: pre.clone(),
                        sleep: Box::pin(tokio::time::sleep_until(deadline)),
                    };
                    return (io, LimitedAddr { addr, pre: Some(pre) });
                }
                Err(why) => {
                    tracing::debug!(%addr, ?why, "connection closed before its handshake");
                    drop(io);
                }
            }
        }
    }

    fn local_addr(&self) -> io::Result<Self::Addr> {
        Ok(LimitedAddr { addr: self.inner.local_addr()?, pre: None })
    }
}
