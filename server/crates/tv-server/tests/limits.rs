//! Limits that protect a server from strangers: failed-login lockouts,
//! connection caps and `/info` (SPEC_INTERNET section 4).

mod common;

use std::net::IpAddr;
use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode};
use tv_server::config::SecurityConfig;
use tv_server::{ServerHandle, Tuning};

const STRANGER: &str = "203.0.113.7";

fn as_remote() -> Tuning {
    Tuning { peer_override: Some(STRANGER.parse::<IpAddr>().unwrap()), ..Tuning::default() }
}

fn password_world(security: SecurityConfig) -> TestWorld {
    TestWorld::with(|f| {
        f.password_hash = Some(tv_server::auth::hash_password("right").unwrap());
        f.security = security;
    })
}

fn with_password(name: &str, password: &str) -> v1::Hello {
    v1::Hello { password: password.to_owned(), ..hello(name) }
}

async fn fail_login(server: &ServerHandle, password: &str) -> v1::Error {
    refused(server, Encoding::Json, with_password("guesser", password)).await
}

#[tokio::test]
async fn failed_passwords_lock_the_address_out_and_the_lockout_expires() {
    let security = SecurityConfig { max_failures: 3, lockout_secs: 2, ..Default::default() };
    let world = password_world(security);
    let server = world.start_with(as_remote()).await;

    assert_eq!(code(&fail_login(&server, "wrong").await), ErrorCode::AuthFailed);
    assert_eq!(
        code(&refused(&server, Encoding::Json, hello("nopass")).await),
        ErrorCode::AuthFailed
    );
    assert_eq!(code(&fail_login(&server, "wrong again").await), ErrorCode::AuthFailed);

    // Locked out: even the right password is refused, without being checked.
    let e = fail_login(&server, "right").await;
    assert_eq!(code(&e), ErrorCode::RateLimited);
    assert_eq!(e.message, "too many failed attempts; try again later");
    let e = refused(&server, Encoding::Binary, with_token("t", "not-a-token")).await;
    assert_eq!(code(&e), ErrorCode::RateLimited);

    tokio::time::sleep(Duration::from_millis(2300)).await;
    let _s = join_with(&server, Encoding::Json, with_password("friend", "right")).await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn unknown_tokens_count_as_failures() {
    let security = SecurityConfig { max_failures: 2, lockout_secs: 60, ..Default::default() };
    let world = TestWorld::with(|f| f.security = security);
    let server = world.start_with(as_remote()).await;
    for _ in 0..2 {
        let e = refused(&server, Encoding::Json, with_token("x", "bogus")).await;
        assert_eq!(code(&e), ErrorCode::InvalidToken);
    }
    let e = refused(&server, Encoding::Json, hello("fresh")).await;
    assert_eq!(code(&e), ErrorCode::RateLimited);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn one_address_does_not_lock_out_another() {
    let security = SecurityConfig { max_failures: 2, lockout_secs: 60, ..Default::default() };
    let world = password_world(security);
    let server = world.start_with(as_remote()).await;
    fail_login(&server, "a").await;
    fail_login(&server, "b").await;
    assert_eq!(code(&fail_login(&server, "right").await), ErrorCode::RateLimited);
    server.shutdown().await.unwrap();

    // Same world, a different address.
    let other =
        Tuning { peer_override: Some("198.51.100.4".parse().unwrap()), ..Tuning::default() };
    let server = world.start_with(other).await;
    let _s = join_with(&server, Encoding::Json, with_password("friend", "right")).await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn loopback_is_never_locked_out() {
    let security = SecurityConfig { max_failures: 2, lockout_secs: 60, ..Default::default() };
    let world = password_world(security);
    let server = world.start().await;
    for _ in 0..6 {
        assert_eq!(code(&fail_login(&server, "wrong").await), ErrorCode::AuthFailed);
    }
    let _s = join_with(&server, Encoding::Json, with_password("me", "right")).await;
    server.shutdown().await.unwrap();
}

async fn try_connect(
    server: &ServerHandle,
) -> Result<Client, tokio_tungstenite::tungstenite::Error> {
    Client::connect_url(&server.ws_url(), Encoding::Json, None).await
}

fn status_of(e: &tokio_tungstenite::tungstenite::Error) -> u16 {
    match e {
        tokio_tungstenite::tungstenite::Error::Http(r) => r.status().as_u16(),
        other => panic!("expected an HTTP refusal, got {other:?}"),
    }
}

/// Connections are released when the server notices the close; retry briefly.
async fn connect_soon(server: &ServerHandle) -> Client {
    for _ in 0..50 {
        if let Ok(c) = try_connect(server).await {
            return c;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("still refused");
}

#[tokio::test]
async fn a_remote_address_has_a_connection_cap() {
    let world = TestWorld::with(|f| f.security.max_connections_per_address = 2);
    let server = world.start_with(as_remote()).await;
    let a = try_connect(&server).await.unwrap();
    let b = join_client(try_connect(&server).await.unwrap(), hello("b")).await;
    let e = try_connect(&server).await.err().expect("third connection refused");
    assert_eq!(status_of(&e), 429);
    // Closing one frees its slot (also after a completed Hello).
    drop(a);
    let c = connect_soon(&server).await;
    assert_eq!(status_of(&try_connect(&server).await.err().unwrap()), 429);
    drop(b);
    let _d = connect_soon(&server).await;
    drop(c);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_local_address_is_not_capped_per_address() {
    let world = TestWorld::with(|f| f.security.max_connections_per_address = 2);
    let server = world.start().await;
    let mut held = Vec::new();
    for i in 0..5 {
        held.push(join(&server, &format!("p{i}")).await);
    }
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn connections_that_have_not_said_hello_are_capped() {
    let world = TestWorld::with(|f| f.security.max_pending = 2);
    let server = world.start().await;
    let a = try_connect(&server).await.unwrap();
    let _b = try_connect(&server).await.unwrap();
    let e = try_connect(&server).await.err().expect("third connection refused");
    assert_eq!(status_of(&e), 503);
    // Completing Hello frees a pending slot while the session stays open.
    let _session = join_client(a, hello("a")).await;
    let _c = connect_soon(&server).await;
    assert_eq!(status_of(&try_connect(&server).await.err().unwrap()), 503);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_failed_hello_frees_its_pending_slot() {
    let world = TestWorld::with(|f| f.security.max_pending = 1);
    let server = world.start().await;
    for _ in 0..3 {
        let mut c = connect_soon(&server).await;
        c.send(v1::client_message::Body::Ping(v1::Ping::default())).await;
        c.expect_closed().await;
    }
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn info_is_local_only_and_health_is_for_everyone() {
    let world = TestWorld::new();
    let local = world.start().await;
    assert_eq!(http_get(&local, "/info").await.0, 200);
    assert_eq!(http_get(&local, "/health").await.0, 200);
    local.shutdown().await.unwrap();

    let remote = world.start_with(as_remote()).await;
    assert_eq!(http_get(&remote, "/info").await.0, 404);
    assert_eq!(http_get(&remote, "/health").await.0, 200);
    remote.shutdown().await.unwrap();
}

#[tokio::test]
async fn invalid_security_settings_are_refused_at_start() {
    for (edit, key) in [
        (
            (|f: &mut tv_server::config::WorldFile| f.security.max_failures = 0)
                as fn(&mut tv_server::config::WorldFile),
            "security.max_failures",
        ),
        (|f| f.security.lockout_secs = 0, "security.lockout_secs"),
        (|f| f.security.failure_window_secs = u64::MAX / 2, "security.failure_window_secs"),
        (|f| f.security.max_connections_per_address = 0, "max_connections_per_address"),
        (|f| f.security.max_pending = 0, "security.max_pending"),
        (|f| f.security.max_pending_per_address = 0, "security.max_pending_per_address"),
        (|f| f.security.handshake_timeout_secs = 0, "security.handshake_timeout_secs"),
        (|f| f.security.max_unupgraded = 0, "security.max_unupgraded"),
        (|f| f.security.max_unupgraded_per_address = 0, "security.max_unupgraded_per_address"),
    ] {
        let world = TestWorld::new();
        // `edit` on TestWorld validates when loading, so write the file by hand.
        let mut file = tv_server::config::WorldFile::default();
        edit(&mut file);
        std::fs::write(world.path().join("world.toml"), file.to_toml()).unwrap();
        let err = tv_server::start(world.path(), "127.0.0.1:0".parse().unwrap(), Tuning::default())
            .await
            .err()
            .expect("start must fail");
        let text = format!("{err:#}");
        assert!(text.contains(key), "{key}: {text}");
    }
}

// ---- IN8 fixes (REVIEW_INTERNET_2026-12-14 S1, S2, S3, S6) ----

/// S3: one address cannot fill the pending cap; the cap is per address, and
/// the global one does not count local peers.
#[tokio::test]
async fn one_address_cannot_fill_the_pending_pool() {
    let world = TestWorld::with(|f| {
        f.security.max_pending = 10;
        f.security.max_pending_per_address = 2;
    });
    let server = world.start_with(as_remote()).await;
    let _a = try_connect(&server).await.unwrap();
    let _b = try_connect(&server).await.unwrap();
    let e = try_connect(&server).await.err().expect("third pending refused");
    assert_eq!(status_of(&e), 503);
    server.shutdown().await.unwrap();

    // A local peer is not counted against the remote pool.
    let world = TestWorld::with(|f| {
        f.security.max_pending = 1;
        f.security.max_pending_per_address = 1;
    });
    let server = world.start().await;
    let _a = try_connect(&server).await.unwrap();
    assert_eq!(status_of(&try_connect(&server).await.err().unwrap()), 503);
    server.shutdown().await.unwrap();
}

/// S6: the library refuses internet mode without TLS.
#[tokio::test]
async fn start_refuses_internet_mode_without_tls() {
    let world = TestWorld::with(|f| f.internet = true);
    let bind = "127.0.0.1:0".parse().unwrap();
    let err = tv_server::start(world.path(), bind, Tuning::default()).await.err().unwrap();
    assert!(format!("{err:#}").contains("internet mode needs TLS"), "{err:#}");
    let run_flag = Tuning { internet: true, ..Tuning::default() };
    let world = TestWorld::new();
    let err = tv_server::start(world.path(), bind, run_flag).await.err().unwrap();
    assert!(format!("{err:#}").contains("internet mode needs TLS"), "{err:#}");
    // With a certificate it starts.
    let made = tv_server::tls::write_self_signed(world.path(), &[], false).unwrap();
    let run_flag = Tuning { internet: true, ..Tuning::default() };
    let server = tv_server::start_with(world.path(), bind, run_flag, Some(&made.files)).await;
    server.unwrap().shutdown().await.unwrap();
}
