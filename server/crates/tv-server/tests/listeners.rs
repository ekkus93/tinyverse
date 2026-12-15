//! Several listeners for one world, added and removed while it runs, and
//! the option that refuses every non-local peer.

mod common;

use std::net::IpAddr;
use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};
use tv_server::listeners::ListenerInfo;
use tv_server::tls::write_self_signed;
use tv_server::{ServerHandle, Tuning};

const ANY: &str = "127.0.0.1:0";

async fn connect(info: &ListenerInfo, trust: Option<&std::path::Path>) -> Client {
    Client::connect_url(&info.ws_url(), Encoding::Json, trust.map(trusting))
        .await
        .expect("connects")
}

fn first(server: &ServerHandle) -> ListenerInfo {
    let all = server.listeners();
    assert_eq!(all.len(), 1);
    all[0]
}

async fn joined_avatar(s: &mut Session, id: u64) {
    s.client
        .recv_where("AvatarJoined", |m| {
            matches!(&m.body, Some(S::AvatarJoined(j)) if j.avatar.as_ref().is_some_and(|a| a.id == id))
        })
        .await;
}

#[tokio::test]
async fn listeners_come_and_go_while_clients_are_connected() {
    let world = TestWorld::new();
    let server = world.start().await;
    let a = first(&server);
    assert_eq!(a.addr, server.addr());
    let mut one = join_client(connect(&a, None).await, hello("one")).await;

    let b = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
    assert_ne!(b.addr.port(), 0);
    assert_ne!(b.addr, a.addr);
    assert_eq!(server.listeners().len(), 2);
    let mut two = join_client(connect(&b, None).await, hello("two")).await;

    // Both see each other, whichever listener they came through.
    joined_avatar(&mut one, two.avatar_id()).await;
    assert!(two.snapshot_avatars().iter().any(|x| x.id == one.avatar_id()));
    one.client
        .send(C::Chat(v1::Chat { channel: v1::ChatChannel::World as i32, text: "hi".into() }))
        .await;
    two.client.recv_where("chat", |m| matches!(m.body, Some(S::ChatMessage(_)))).await;

    // Both count against the same /info.
    let body = http_get(&b, "/info").await;
    assert!(body.contains("\"users\":2"), "{body}");

    // B goes away: nothing accepts on it any more, A is unaffected.
    server.remove_listener(b.id).await.unwrap();
    assert_eq!(server.listeners(), vec![a]);
    let refused = tokio::net::TcpStream::connect(b.addr).await;
    assert!(refused.is_err(), "B must not accept after removal");
    assert!(server.remove_listener(b.id).await.is_err(), "removing twice is an error");
    let three = join_client(connect(&a, None).await, hello("three")).await;
    joined_avatar(&mut one, three.avatar_id()).await;

    // The session that came through B is kept.
    one.client
        .send(C::Chat(v1::Chat { channel: v1::ChatChannel::World as i32, text: "still".into() }))
        .await;
    let msg = two
        .client
        .recv_where("chat after removal", |m| {
            matches!(&m.body, Some(S::ChatMessage(c)) if c.entry.as_ref().is_some_and(|e| e.text == "still"))
        })
        .await;
    assert!(matches!(msg.body, Some(S::ChatMessage(_))));
    three.client.close().await;

    // The listener can be added again, and removing the first one works too.
    let c = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
    server.remove_listener(a.id).await.unwrap();
    assert!(tokio::net::TcpStream::connect(a.addr).await.is_err());
    let _four = join_client(connect(&c, None).await, hello("four")).await;
    server.shutdown().await.unwrap();
}

async fn http_get(info: &ListenerInfo, path: &str) -> String {
    use tokio::io::{AsyncReadExt, AsyncWriteExt};
    let mut s = tokio::net::TcpStream::connect(info.addr).await.unwrap();
    s.write_all(format!("GET {path} HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n").as_bytes())
        .await
        .unwrap();
    let mut out = String::new();
    s.read_to_string(&mut out).await.unwrap();
    out
}

#[tokio::test]
async fn shutdown_closes_every_listener() {
    let world = TestWorld::new();
    let server = world.start().await;
    let b = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
    let a = first_of(&server, b);
    server.shutdown().await.unwrap();
    for addr in [a.addr, b.addr] {
        assert!(tokio::net::TcpStream::connect(addr).await.is_err(), "{addr} still open");
    }
}

fn first_of(server: &ServerHandle, other: ListenerInfo) -> ListenerInfo {
    server.listeners().into_iter().find(|l| l.id != other.id).unwrap()
}

#[tokio::test]
async fn tls_and_plain_listeners_at_once() {
    let world = TestWorld::new();
    let made = write_self_signed(world.path(), &[], false).unwrap();
    let server = tv_server::start_with(
        world.path(),
        ANY.parse().unwrap(),
        Tuning::default(),
        Some(&made.files),
    )
    .await
    .unwrap();
    let secure = first(&server);
    assert!(secure.tls && secure.ws_url().starts_with("wss://"));
    let plain = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
    assert!(!plain.tls && plain.ws_url().starts_with("ws://"));
    let secure2 = server.add_listener(ANY.parse().unwrap(), true).await.unwrap();
    assert!(secure2.tls);

    let mut s1 = join_client(connect(&secure, Some(&made.files.cert)).await, hello("tls")).await;
    let s2 = join_client(connect(&plain, None).await, hello("plain")).await;
    let s3 = join_client(connect(&secure2, Some(&made.files.cert)).await, hello("tls2")).await;
    joined_avatar(&mut s1, s2.avatar_id()).await;
    joined_avatar(&mut s1, s3.avatar_id()).await;

    // Plain ws:// on a TLS listener still fails cleanly.
    let url = format!("ws://{}/ws", secure2.addr);
    let attempt = Client::connect_url(&url, Encoding::Json, None);
    assert!(matches!(tokio::time::timeout(Duration::from_secs(5), attempt).await, Ok(Err(_))));
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_tls_listener_needs_a_certificate() {
    let world = TestWorld::new();
    let server = world.start().await;
    let err = server.add_listener(ANY.parse().unwrap(), true).await.unwrap_err();
    assert!(err.to_string().contains("no certificate"), "{err}");
    assert_eq!(server.listeners().len(), 1);
    // A taken port is an error too, and changes nothing.
    assert!(server.add_listener(server.addr(), false).await.is_err());
    assert_eq!(server.listeners().len(), 1);
    server.shutdown().await.unwrap();
}

fn local_only(over: Option<&str>) -> Tuning {
    Tuning {
        local_only: true,
        peer_override: over.map(|s| s.parse::<IpAddr>().unwrap()),
        ..Tuning::default()
    }
}

#[tokio::test]
async fn local_only_refuses_a_remote_peer_and_accepts_local_ones() {
    let world = TestWorld::new();

    // A remote peer (the test pretends loopback is a public address) never
    // gets as far as an upgrade, on the first listener or an added one.
    let server = world.start_with(local_only(Some("198.51.100.4"))).await;
    let initial = first(&server);
    let added = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
    for info in [initial, added] {
        let url = info.ws_url();
        let attempt = Client::connect_url(&url, Encoding::Json, None);
        let result = tokio::time::timeout(Duration::from_secs(5), attempt).await.unwrap();
        assert!(result.is_err(), "a remote peer must be closed at accept");
    }
    assert!(server.refused_connections() >= 2);
    server.shutdown().await.unwrap();

    // Private ranges and loopback pass.
    for over in [None, Some("192.168.1.20"), Some("10.1.2.3"), Some("172.16.5.5")] {
        let server = world.start_with(local_only(over)).await;
        let added = server.add_listener(ANY.parse().unwrap(), false).await.unwrap();
        let _s = join_client(connect(&added, None).await, hello(&format!("lan {over:?}"))).await;
        assert_eq!(server.refused_connections(), 0, "{over:?}");
        server.shutdown().await.unwrap();
    }
}

#[tokio::test]
async fn local_only_refuses_before_tls() {
    let world = TestWorld::new();
    let made = write_self_signed(world.path(), &[], false).unwrap();
    let tuning = local_only(Some("203.0.113.9"));
    let server =
        tv_server::start_with(world.path(), ANY.parse().unwrap(), tuning, Some(&made.files))
            .await
            .unwrap();
    let url = server.ws_url();
    let attempt = Client::connect_url(&url, Encoding::Json, Some(trusting(&made.files.cert)));
    assert!(tokio::time::timeout(Duration::from_secs(5), attempt).await.unwrap().is_err());
    assert_eq!(server.refused_connections(), 1);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn local_only_cannot_be_combined_with_internet_mode() {
    let world = TestWorld::new();
    let by_tuning = Tuning { internet: true, allow_plain_internet: true, ..local_only(None) };
    let err = tv_server::start(world.path(), ANY.parse().unwrap(), by_tuning).await.err().unwrap();
    assert!(err.to_string().contains("local-only"), "{err}");

    world.edit(|f| f.internet = true);
    let err =
        tv_server::start(world.path(), ANY.parse().unwrap(), local_only(None)).await.err().unwrap();
    assert!(err.to_string().contains("local-only"), "{err}");
}
