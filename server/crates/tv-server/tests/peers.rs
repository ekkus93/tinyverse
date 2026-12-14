//! Every session knows where it comes from, over plain HTTP and TLS.

mod common;

use std::net::IpAddr;
use std::sync::{Arc, Mutex};

use common::*;
use tv_proto::Encoding;
use tv_server::netclass::{NetClass, Peer};
use tv_server::tls::write_self_signed;
use tv_server::{PeerLog, Tuning};

fn log() -> PeerLog {
    Arc::new(Mutex::new(Vec::new()))
}

fn seen(log: &PeerLog) -> Vec<Peer> {
    log.lock().unwrap().clone()
}

async fn plain(world: &TestWorld, over: Option<&str>) -> (tv_server::ServerHandle, PeerLog) {
    let peers = log();
    let tuning = Tuning {
        peer_override: over.map(|s| s.parse::<IpAddr>().unwrap()),
        peer_log: Some(peers.clone()),
        ..Tuning::default()
    };
    (world.start_with(tuning).await, peers)
}

async fn tls(world: &TestWorld, over: Option<&str>) -> (tv_server::ServerHandle, PeerLog, Client) {
    let made = write_self_signed(world.path(), &[], false).unwrap();
    let peers = log();
    let tuning = Tuning {
        peer_override: over.map(|s| s.parse::<IpAddr>().unwrap()),
        peer_log: Some(peers.clone()),
        ..Tuning::default()
    };
    let server = tv_server::start_with(
        world.path(),
        "127.0.0.1:0".parse().unwrap(),
        tuning,
        Some(&made.files),
    )
    .await
    .unwrap();
    let client =
        Client::connect_url(&server.ws_url(), Encoding::Json, Some(trusting(&made.files.cert)))
            .await
            .unwrap();
    (server, peers, client)
}

#[tokio::test]
async fn plain_loopback_peer_is_local() {
    let world = TestWorld::new();
    let (server, peers) = plain(&world, None).await;
    let client = Client::connect(&server, Encoding::Json).await;
    let _s = join_client(client, hello("a")).await;
    let seen = seen(&peers);
    assert_eq!(seen.len(), 1);
    assert_eq!(seen[0].addr.ip(), "127.0.0.1".parse::<IpAddr>().unwrap());
    assert_ne!(seen[0].addr.port(), 0);
    assert_eq!(seen[0].class, NetClass::Local);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn plain_override_makes_a_remote_peer() {
    let world = TestWorld::new();
    let (server, peers) = plain(&world, Some("203.0.113.9")).await;
    let client = Client::connect(&server, Encoding::Binary).await;
    let _s = join_client(client, hello("a")).await;
    let seen = seen(&peers);
    assert_eq!(seen.len(), 1);
    assert_eq!(seen[0].addr.ip(), "203.0.113.9".parse::<IpAddr>().unwrap());
    assert_eq!(seen[0].class, NetClass::Remote);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn tls_loopback_peer_is_local() {
    let world = TestWorld::new();
    let (server, peers, client) = tls(&world, None).await;
    let _s = join_client(client, hello("a")).await;
    let seen = seen(&peers);
    assert_eq!(seen.len(), 1);
    assert_eq!(seen[0].addr.ip(), "127.0.0.1".parse::<IpAddr>().unwrap());
    assert_eq!(seen[0].class, NetClass::Local);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn tls_override_makes_a_remote_peer() {
    let world = TestWorld::new();
    let (server, peers, client) = tls(&world, Some("::ffff:8.8.8.8")).await;
    let _s = join_client(client, hello("a")).await;
    let seen = seen(&peers);
    assert_eq!(seen.len(), 1);
    assert_eq!(seen[0].class, NetClass::Remote);
    server.shutdown().await.unwrap();
}
