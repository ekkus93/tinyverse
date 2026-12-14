//! Connections before the WebSocket upgrade (REVIEW_INTERNET_2026-12-14 S2):
//! a silent or half-sent connection is closed within the timeout, plain and
//! TLS, and the number of such connections is capped.

mod common;

use std::net::IpAddr;
use std::time::{Duration, Instant};

use common::*;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpStream;
use tv_server::{ServerHandle, Tuning};

fn as_remote() -> Tuning {
    Tuning { peer_override: Some("203.0.113.7".parse::<IpAddr>().unwrap()), ..Tuning::default() }
}

fn world(edit: impl FnOnce(&mut tv_server::config::SecurityConfig)) -> TestWorld {
    TestWorld::with(|f| {
        f.security.handshake_timeout_secs = 1;
        edit(&mut f.security);
    })
}

async fn tls_server(world: &TestWorld, tuning: Tuning) -> (ServerHandle, std::path::PathBuf) {
    let made = tv_server::tls::write_self_signed(world.path(), &[], false).unwrap();
    let server = tv_server::start_with(
        world.path(),
        "127.0.0.1:0".parse().unwrap(),
        tuning,
        Some(&made.files),
    )
    .await
    .unwrap();
    (server, made.files.cert)
}

/// Waits for the server to close `stream` and returns how long it took.
/// Fails if it is still open after `limit`.
async fn closed_within<S: tokio::io::AsyncRead + Unpin>(
    stream: &mut S,
    limit: Duration,
) -> Duration {
    let start = Instant::now();
    let mut buf = [0u8; 256];
    loop {
        match tokio::time::timeout(limit, stream.read(&mut buf)).await {
            Err(_) => panic!("still open after {limit:?}"),
            Ok(Ok(0) | Err(_)) => return start.elapsed(),
            // A response (e.g. a 408) before the close is fine.
            Ok(Ok(_)) => {}
        }
    }
}

const HALF_HEADER: &[u8] = b"GET /ws HTTP/1.1\r\nHost: x\r\nUpgrade: websocket\r\n";

#[tokio::test]
async fn a_silent_plain_connection_is_closed() {
    let world = world(|_| {});
    let server = world.start_with(as_remote()).await;
    let mut s = TcpStream::connect(server.addr()).await.unwrap();
    let took = closed_within(&mut s, Duration::from_secs(5)).await;
    assert!(took >= Duration::from_millis(500), "closed too early: {took:?}");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_half_sent_plain_request_is_closed() {
    let world = world(|_| {});
    let server = world.start_with(as_remote()).await;
    let mut s = TcpStream::connect(server.addr()).await.unwrap();
    s.write_all(HALF_HEADER).await.unwrap();
    closed_within(&mut s, Duration::from_secs(5)).await;
    // Dribbling bytes does not keep it alive: the limit is total, not per read.
    let mut s = TcpStream::connect(server.addr()).await.unwrap();
    let start = Instant::now();
    while start.elapsed() < Duration::from_secs(5) {
        if s.write_all(b"X-A: b\r\n").await.is_err() {
            break;
        }
        tokio::time::sleep(Duration::from_millis(200)).await;
    }
    assert!(start.elapsed() < Duration::from_secs(4), "dribbling kept the connection open");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn silent_and_half_sent_tls_connections_are_closed() {
    let world = world(|_| {});
    let (server, cert) = tls_server(&world, as_remote()).await;

    // TCP connected, no TLS bytes.
    let mut s = TcpStream::connect(server.addr()).await.unwrap();
    closed_within(&mut s, Duration::from_secs(5)).await;

    // Handshake done, then nothing, and then half a request.
    for send in [false, true] {
        let tcp = TcpStream::connect(server.addr()).await.unwrap();
        let name = rustls::pki_types::ServerName::try_from("localhost").unwrap();
        let mut tls =
            tokio_rustls::TlsConnector::from(trusting(&cert)).connect(name, tcp).await.unwrap();
        if send {
            tls.write_all(HALF_HEADER).await.unwrap();
        }
        closed_within(&mut tls, Duration::from_secs(5)).await;
    }
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn connections_before_the_upgrade_are_capped_per_address_and_in_total() {
    let world = world(|s| {
        s.max_unupgraded_per_address = 2;
        s.max_unupgraded = 100;
        s.handshake_timeout_secs = 2;
    });
    let server = world.start_with(as_remote()).await;
    let mut held = Vec::new();
    for _ in 0..2 {
        held.push(TcpStream::connect(server.addr()).await.unwrap());
    }
    // The third is closed at once, not after the timeout.
    let mut third = TcpStream::connect(server.addr()).await.unwrap();
    let took = closed_within(&mut third, Duration::from_millis(1500)).await;
    assert!(took < Duration::from_millis(1500));
    // Upgraded connections are no longer counted here: once the held ones
    // time out, a WebSocket from the same address works.
    for s in &mut held {
        closed_within(s, Duration::from_secs(5)).await;
    }
    let _s = join(&server, "after").await;
    server.shutdown().await.unwrap();

    // The total cap, with a different address count.
    let world = world_total();
    let server = world.start_with(as_remote()).await;
    let _a = TcpStream::connect(server.addr()).await.unwrap();
    let mut b = TcpStream::connect(server.addr()).await.unwrap();
    closed_within(&mut b, Duration::from_millis(1500)).await;
    server.shutdown().await.unwrap();
}

fn world_total() -> TestWorld {
    world(|s| {
        s.max_unupgraded = 1;
        s.handshake_timeout_secs = 3;
    })
}
