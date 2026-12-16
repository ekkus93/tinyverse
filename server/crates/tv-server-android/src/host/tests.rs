//! The plain API against real servers on loopback. The network addresses of
//! a phone cannot be had here, so the TLS listeners use `127.0.0.2`, which
//! only the test-only `set_listeners_inner(.., true)` accepts.

use std::net::{IpAddr, Ipv4Addr};
use std::sync::Arc;
use std::time::Duration;

use futures_util::{SinkExt, StreamExt};
use tokio::net::TcpStream;
use tokio_tungstenite::tungstenite::Message;
use tokio_tungstenite::{Connector, MaybeTlsStream, WebSocketStream};
use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};
use tv_proto::{Encoding, Frame};
use tv_server::admin::AdminError;

use super::*;

const WAIT: Duration = Duration::from_secs(10);

fn host() -> (Host, tempfile::TempDir) {
    let tmp = tempfile::tempdir().unwrap();
    let host = Host::new();
    host.init(&tmp.path().join("worlds")).unwrap();
    (host, tmp)
}

fn ip(text: &str) -> IpAddr {
    text.parse().unwrap()
}

/// A joined client: the socket, who it is and what the snapshot held.
struct Joined {
    ws: WebSocketStream<MaybeTlsStream<TcpStream>>,
    welcome: v1::Welcome,
    objects: Vec<v1::ObjectInfo>,
}

fn client_rt() -> tokio::runtime::Runtime {
    tokio::runtime::Builder::new_current_thread().enable_all().build().unwrap()
}

async fn recv(ws: &mut WebSocketStream<MaybeTlsStream<TcpStream>>) -> v1::ServerMessage {
    loop {
        match tokio::time::timeout(WAIT, ws.next()).await {
            Ok(Some(Ok(Message::Text(t)))) => {
                return tv_proto::decode(&Frame::Text(t.as_str().to_owned())).unwrap();
            }
            Ok(Some(Ok(Message::Ping(_) | Message::Pong(_)))) => {}
            other => panic!("expected a message, got {other:?}"),
        }
    }
}

async fn send(ws: &mut WebSocketStream<MaybeTlsStream<TcpStream>>, seq: u32, body: C) {
    let msg = v1::ClientMessage { seq, body: Some(body) };
    let Frame::Text(text) = tv_proto::encode(&msg, Encoding::Json) else { unreachable!() };
    ws.send(Message::Text(text.into())).await.unwrap();
}

async fn join_over(
    mut ws: WebSocketStream<MaybeTlsStream<TcpStream>>,
    name: &str,
    token: &str,
) -> Joined {
    let hello = v1::Hello {
        protocol_version: tv_proto::PROTOCOL_VERSION,
        kind: v1::ClientKind::Human as i32,
        name: name.to_owned(),
        client_name: "tv-server-android tests".into(),
        token: token.to_owned(),
        ..Default::default()
    };
    send(&mut ws, 1, C::Hello(hello)).await;
    let Some(S::Welcome(welcome)) = recv(&mut ws).await.body else { panic!("no Welcome") };
    let mut objects = Vec::new();
    loop {
        let Some(S::Snapshot(chunk)) = recv(&mut ws).await.body else { panic!("no Snapshot") };
        objects.extend(chunk.objects);
        if chunk.last {
            break;
        }
    }
    Joined { ws, welcome, objects }
}

async fn join_plain(port: u16, name: &str, token: &str) -> Joined {
    let (ws, _) =
        tokio_tungstenite::connect_async(format!("ws://127.0.0.1:{port}/ws")).await.unwrap();
    join_over(ws, name, token).await
}

fn trusting(cert_pem: &std::path::Path) -> Arc<rustls::ClientConfig> {
    use rustls::pki_types::CertificateDer;
    use rustls::pki_types::pem::PemObject;
    let mut roots = rustls::RootCertStore::empty();
    for cert in CertificateDer::pem_file_iter(cert_pem).unwrap() {
        roots.add(cert.unwrap()).unwrap();
    }
    Arc::new(
        rustls::ClientConfig::builder_with_provider(tv_server::tls::provider())
            .with_safe_default_protocol_versions()
            .unwrap()
            .with_root_certificates(roots)
            .with_no_client_auth(),
    )
}

/// Joins over TLS to `addr:port`; the certificate is checked for `localhost`,
/// which it names, because 127.0.0.2 is not one of its names.
async fn join_tls(addr: &str, port: u16, cert: &std::path::Path, name: &str) -> Joined {
    let tcp = TcpStream::connect((addr, port)).await.unwrap();
    let connector = Connector::Rustls(trusting(cert));
    let (ws, _) = tokio_tungstenite::client_async_tls_with_config(
        format!("wss://localhost:{port}/ws"),
        tcp,
        None,
        Some(connector),
    )
    .await
    .unwrap();
    join_over(ws, name, "").await
}

fn owner_token(host: &Host, world: &str) -> String {
    let dir = host.list_worlds().unwrap().into_iter().find(|w| w.name == world).unwrap().dir;
    std::fs::read_to_string(dir.join("owner.token")).unwrap().trim().to_owned()
}

#[test]
fn worlds_are_created_listed_given_passwords_and_deleted() {
    let (host, _tmp) = host();
    assert!(host.list_worlds().unwrap().is_empty());
    let town = host.create_world("Town", "empty", None).unwrap();
    let island = host.create_world("Island", "island", Some("secret")).unwrap();
    assert!(!town.has_password && island.has_password);
    assert_eq!(island.template.as_deref(), Some("island"));

    // The same layout as on Linux, and a certificate for wss.
    for file in ["world.toml", "world.db", "owner.token", "cert.pem", "key.pem"] {
        assert!(town.dir.join(file).exists(), "{file}");
    }
    let listed = host.list_worlds().unwrap();
    assert_eq!(listed.iter().map(|w| w.name.as_str()).collect::<Vec<_>>(), ["Island", "Town"]);
    assert_eq!(listed[0], island);

    host.set_password("Town", Some("hunter2")).unwrap();
    assert!(host.list_worlds().unwrap()[1].has_password);
    host.set_password("Island", None).unwrap();
    assert!(!host.list_worlds().unwrap()[0].has_password);

    host.delete_world("Town").unwrap();
    assert_eq!(host.list_worlds().unwrap().len(), 1);
    assert!(!town.dir.exists());

    let msg = |r: super::Result<()>| r.unwrap_err().to_string();
    assert!(msg(host.delete_world("Town")).contains("no world called"));
    assert!(
        host.create_world("Island", "empty", None).unwrap_err().to_string().contains("already")
    );
    assert!(host.create_world("x", "nope", None).unwrap_err().to_string().contains("template"));
    assert!(!host.list_worlds().unwrap().iter().any(|w| w.name == "x"));
    for bad in ["", "../escape", "a/b", ".hidden", " pad", "co:lon"] {
        let err = host.create_world(bad, "empty", None).unwrap_err();
        assert!(matches!(err, Error::BadName(..)), "{bad:?}: {err}");
    }
    assert!(host.create_world("empty-pw", "empty", Some("")).is_err());
    assert!(!host.list_worlds().unwrap().iter().any(|w| w.name == "empty-pw"), "no half world");
    assert!(host.set_password("Island", Some("")).is_err());
    assert!(!host.templates().unwrap().is_empty());
}

#[test]
fn nothing_works_before_init() {
    let host = Host::new();
    assert!(matches!(host.list_worlds(), Err(Error::NotInitialised)));
    assert!(matches!(host.create_world("a", "empty", None), Err(Error::NotInitialised)));
    assert!(!host.status().running);
    assert!(matches!(host.stop(), Err(Error::NotRunning)));
    assert!(matches!(host.users(), Err(Error::NotRunning)));
    assert!(matches!(host.set_listeners(&[]), Err(Error::NotRunning)));
}

#[test]
fn a_world_starts_serves_a_client_and_keeps_its_data_across_stop() {
    let (host, _tmp) = host();
    host.create_world("Town", "empty", None).unwrap();
    assert!(!host.status().running);
    host.start("Town", 0).unwrap();

    let status = host.status();
    assert!(status.running);
    assert_eq!(status.world.as_deref(), Some("Town"));
    let port = status.port.unwrap();
    assert_ne!(port, 0);
    assert_eq!(status.users_online, 0);
    // The certificate is there for the network listeners; only loopback is up.
    let fingerprint = status.fingerprint.clone().unwrap();
    assert_eq!(fingerprint.split(':').count(), 32);
    assert_eq!(status.sha256.as_deref().unwrap().len(), 64);
    assert_eq!(
        status.addresses,
        [ShareAddress { kind: "loopback", url: format!("ws://127.0.0.1:{port}/ws") }]
    );

    let token = owner_token(&host, "Town");
    let rt = client_rt();
    let mut owner = rt.block_on(join_plain(port, "owner", &token));
    assert_eq!(owner.welcome.role, v1::Role::Owner as i32);
    rt.block_on(async {
        let object = v1::ObjectCreate {
            spec: Some(v1::ObjectSpec {
                name: "persistent box".into(),
                shape: v1::Shape::Box as i32,
                position: Some(v1::Vec3 { x: 0.0, y: 1.0, z: 0.0 }),
                rotation: Some(v1::Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 }),
                scale: Some(v1::Vec3 { x: 1.0, y: 1.0, z: 1.0 }),
                color: Some(v1::Color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 }),
                material: v1::Material::Matte as i32,
                solid: true,
                ..Default::default()
            }),
        };
        send(&mut owner.ws, 2, C::ObjectCreate(object)).await;
        loop {
            if let Some(S::ObjectCreated(_)) = recv(&mut owner.ws).await.body {
                break;
            }
        }
    });
    assert_eq!(host.status().users_online, 1);
    let owner_id = owner.welcome.user_id.clone();
    drop(owner);

    host.stop().unwrap();
    assert!(!host.status().running);
    host.start("Town", 0).unwrap();
    let port = host.status().port.unwrap();
    let again = rt.block_on(join_plain(port, "owner", &token));
    assert!(
        again.objects.iter().any(|o| o.spec.as_ref().is_some_and(|s| s.name == "persistent box")),
        "{:?}",
        again.objects
    );
    assert_eq!(again.welcome.user_id, owner_id, "the same user after a restart");
    host.stop().unwrap();
}

#[test]
fn starting_twice_and_other_misuse_are_errors() {
    let (host, _tmp) = host();
    host.create_world("A", "empty", None).unwrap();
    host.create_world("B", "empty", None).unwrap();
    assert!(matches!(host.start("Nope", 0), Err(Error::NoSuchWorld(_))));
    assert!(matches!(host.stop(), Err(Error::NotRunning)));
    host.start("A", 0).unwrap();
    assert!(matches!(host.start("A", 0), Err(Error::AlreadyRunning(_))));
    assert!(matches!(host.start("B", 0), Err(Error::AlreadyRunning(_))));
    assert!(matches!(host.delete_world("A"), Err(Error::WorldRunning(_))));
    host.delete_world("B").unwrap();
    assert!(host.status().running, "the failed calls changed nothing");
    host.stop().unwrap();
    host.delete_world("A").unwrap();
}

#[test]
fn a_world_without_a_certificate_gets_one_at_start() {
    let (host, _tmp) = host();
    let world = host.create_world("Moved", "empty", None).unwrap();
    std::fs::remove_file(world.dir.join("cert.pem")).unwrap();
    std::fs::remove_file(world.dir.join("key.pem")).unwrap();
    host.start("Moved", 0).unwrap();
    assert!(host.status().fingerprint.is_some());
    host.stop().unwrap();
}

#[test]
fn network_listeners_come_and_go_and_serve_tls() {
    let (host, tmp) = host();
    host.create_world("Town", "empty", None).unwrap();
    host.start("Town", 0).unwrap();
    let port = host.status().port.unwrap();
    let cert = tmp.path().join("worlds/Town/cert.pem");
    let rt = client_rt();

    host.set_listeners_inner(&[ip("127.0.0.2")], true).unwrap();
    let status = host.status();
    let sha = status.sha256.clone().unwrap();
    assert_eq!(
        status.addresses,
        [
            ShareAddress { kind: "loopback", url: format!("ws://127.0.0.1:{port}/ws") },
            ShareAddress {
                kind: "network",
                url: format!("wss://127.0.0.2:{port}/ws#sha256={sha}")
            },
        ]
    );
    // A client over TLS and one over loopback share the world.
    let tls_client = rt.block_on(join_tls("127.0.0.2", port, &cert, "tls"));
    let plain_client = rt.block_on(join_plain(port, "plain", ""));
    assert_eq!(host.status().users_online, 2);

    // The same set again changes nothing; a new one adds. Both are served.
    host.set_listeners_inner(&[ip("127.0.0.2"), ip("127.0.0.3")], true).unwrap();
    assert_eq!(host.status().addresses.len(), 3);
    rt.block_on(join_tls("127.0.0.3", port, &cert, "tls3"));

    // Removing closes the socket; sessions that came in stay.
    host.set_listeners_inner(&[], true).unwrap();
    assert_eq!(host.status().addresses.len(), 1);
    for gone in ["127.0.0.2", "127.0.0.3"] {
        assert!(rt.block_on(TcpStream::connect((gone, port))).is_err(), "{gone} still listens");
    }
    assert!(host.status().users_online >= 2);
    drop((tls_client, plain_client));

    // A socket that cannot be bound is an error and leaves the set as it was.
    let _taken = std::net::TcpListener::bind(("127.0.0.3", port)).unwrap();
    let err = host.set_listeners_inner(&[ip("127.0.0.2"), ip("127.0.0.3")], true).unwrap_err();
    assert!(err.to_string().contains("127.0.0.3"), "{err}");
    assert_eq!(host.status().addresses.len(), 1, "the 127.0.0.2 listener was rolled back");
    host.stop().unwrap();
}

#[test]
fn only_private_ipv4_addresses_are_served() {
    let (host, _tmp) = host();
    host.create_world("Town", "empty", None).unwrap();
    host.start("Town", 0).unwrap();
    let before = host.status();

    for bad in [
        "8.8.8.8",
        "100.63.255.255",
        "100.128.0.0",
        "172.32.0.1",
        "169.254.1.1",
        "0.0.0.0",
        "127.0.0.2",
        "::",
        "::1",
        "2001:db8::1",
        "fe80::1",
        "::ffff:192.168.1.5",
    ] {
        let err = host.set_listeners(&[ip(bad)]).unwrap_err();
        assert!(matches!(err, Error::BadAddress { .. }), "{bad}: {err}");
    }
    // One bad address among good ones: nothing is changed.
    let err = host.set_listeners(&[ip("192.168.1.5"), ip("2001:db8::1")]).unwrap_err();
    assert!(err.to_string().contains("IPv6"), "{err}");
    assert_eq!(host.status(), before);
    host.stop().unwrap();
}

#[test]
fn private_ranges_are_accepted_by_the_check() {
    for good in [
        "10.0.0.1",
        "10.255.255.254",
        "172.16.0.1",
        "172.31.255.1",
        "192.168.0.1",
        "100.64.0.1",
        "100.127.255.254",
    ] {
        assert!(check_address(ip(good), false).is_ok(), "{good}");
    }
    for bad in
        ["172.15.0.1", "172.32.0.1", "192.169.0.1", "11.0.0.1", "127.0.0.1", "255.255.255.255"]
    {
        assert!(check_address(ip(bad), false).is_err(), "{bad}");
    }
    assert!(check_address(IpAddr::V4(Ipv4Addr::LOCALHOST), true).is_ok());
}

#[test]
fn the_admin_calls_work_and_the_last_owner_is_kept() {
    let (host, _tmp) = host();
    host.create_world("Town", "empty", None).unwrap();
    host.start("Town", 0).unwrap();
    let port = host.status().port.unwrap();
    let token = owner_token(&host, "Town");
    let rt = client_rt();
    let owner = rt.block_on(join_plain(port, "boss", &token));
    let mut guest = rt.block_on(join_plain(port, "guest", ""));
    let (owner_id, guest_id) = (owner.welcome.user_id.clone(), guest.welcome.user_id.clone());

    let users = host.users().unwrap();
    let find = |id: &str| users.iter().find(|u| u.id == id).unwrap().clone();
    assert!(find(&owner_id).online && find(&guest_id).online);
    assert_eq!(find(&owner_id).role, "owner");
    assert_eq!(find(&guest_id).role, "builder", "the template's default role");
    assert_eq!(host.status().users_online, 2);

    host.set_role(&guest_id, "visitor").unwrap();
    assert_eq!(host.users().unwrap().iter().find(|u| u.id == guest_id).unwrap().role, "visitor");
    assert!(matches!(host.set_role(&guest_id, "king"), Err(Error::BadRole(_))));
    assert!(matches!(
        host.set_role("nobody", "owner"),
        Err(Error::Admin(AdminError::UnknownUser(_)))
    ));

    // The only owner stays.
    assert!(matches!(
        host.set_role(&owner_id, "builder"),
        Err(Error::Admin(AdminError::LastOwner(_)))
    ));
    assert!(matches!(host.ban(&owner_id, "oops"), Err(Error::Admin(AdminError::LastOwner(_)))));

    // Kick: the guest is told and may come back.
    host.kick(&guest_id).unwrap();
    rt.block_on(async {
        loop {
            if let Some(S::Kicked(_)) = recv(&mut guest.ws).await.body {
                break;
            }
        }
    });
    assert!(matches!(host.kick(&guest_id), Err(Error::Admin(AdminError::NotConnected(_)))));

    // Ban and unban.
    host.ban(&guest_id, "rude").unwrap();
    let banned = host.users().unwrap().into_iter().find(|u| u.id == guest_id).unwrap();
    assert!(banned.banned && banned.ban_reason.as_deref() == Some("rude") && !banned.online);
    host.unban(&guest_id).unwrap();
    assert!(!host.users().unwrap().iter().find(|u| u.id == guest_id).unwrap().banned);

    // With a second owner the first may be demoted.
    host.set_role(&guest_id, "owner").unwrap();
    host.set_role(&owner_id, "builder").unwrap();
    drop(owner);
    host.stop().unwrap();
    assert!(matches!(host.users(), Err(Error::NotRunning)));
}

#[test]
fn log_lines_come_with_sequence_numbers_and_respect_since() {
    let (host, _tmp) = host();
    host.create_world("LogTown", "empty", None).unwrap();
    host.start("LogTown", 0).unwrap();
    host.stop().unwrap();

    let (all, next) = host.log_lines(0);
    assert!(!all.is_empty());
    assert!(all.len() <= logs::CAPACITY);
    assert!(all.windows(2).all(|w| w[0].0 < w[1].0), "sequence numbers rise");
    assert!(
        all.iter().any(|(_, l)| l.contains("world created") && l.contains("LogTown")),
        "{all:?}"
    );
    assert!(all.iter().any(|(_, l)| l.contains("world started")));
    assert!(all.iter().all(|(_, l)| !l.contains('\n') && !l.contains("\u{1b}")));
    assert!(next > all.last().unwrap().0);

    // Nothing new yet from `next`, then only what comes after it.
    let (none, same) = host.log_lines(next);
    assert!(none.iter().all(|(s, _)| *s >= next));
    tracing::info!("a marker line for the test");
    let (fresh, after) = host.log_lines(same);
    assert!(fresh.iter().any(|(_, l)| l.contains("a marker line for the test")), "{fresh:?}");
    assert!(fresh.iter().all(|(s, _)| *s >= same));
    assert!(after > same);
    // A bigger `since` than exists is simply empty.
    assert!(host.log_lines(after + 1000).0.is_empty());
}

#[test]
fn the_ring_keeps_only_the_last_lines() {
    for i in 0..(logs::CAPACITY + 50) {
        tracing::info!("flood {i}");
    }
    let (lines, _) = logs::lines_since(0);
    assert!(lines.len() <= logs::CAPACITY);
}
