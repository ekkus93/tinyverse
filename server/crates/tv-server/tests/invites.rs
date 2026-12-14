//! Joining by invite, and internet mode (SPEC_INTERNET sections 2 and 3).

mod common;

use std::net::IpAddr;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::ErrorCode;
use tv_server::config::SecurityConfig;
use tv_server::{ServerHandle, Tuning};
use tv_world::Role;

const STRANGER: &str = "203.0.113.7";
const HOUR: i64 = 3_600_000;

fn as_remote() -> Tuning {
    // These tests are about who may join, not the transport: plain internet
    // mode is refused by `start_with` unless a test allows it.
    Tuning {
        peer_override: Some(STRANGER.parse::<IpAddr>().unwrap()),
        allow_plain_internet: true,
        ..Tuning::default()
    }
}

fn now() -> i64 {
    tv_server::now_ms()
}

fn invite(world: &TestWorld, role: Role, expires_in: i64) -> (i64, String) {
    world.store().create_invite("friend", role, now() - 10, now() + expires_in).unwrap()
}

fn with_password(name: &str, password: &str) -> tv_proto::v1::Hello {
    tv_proto::v1::Hello { password: password.to_owned(), ..hello(name) }
}

fn password_world(internet: bool) -> TestWorld {
    TestWorld::with(|f| {
        f.password_hash = Some(tv_server::auth::hash_password("right").unwrap());
        f.internet = internet;
    })
}

#[tokio::test]
async fn a_remote_peer_redeems_an_invite_rejoins_with_the_token_and_cannot_redeem_twice() {
    let world = TestWorld::with(|f| f.internet = true);
    let (id, code) = invite(&world, Role::Visitor, HOUR);
    let server = world.start_with(as_remote()).await;

    let first = join_with(&server, Encoding::Json, with_token("Sam", &code)).await;
    assert_eq!(first.welcome.role, v1_role(Role::Visitor));
    let token = first.welcome.session_token.clone();
    assert!(!token.is_empty() && !token.starts_with("tvinv_"));
    let user = first.user_id().to_owned();
    first.client.close().await;

    let again = join_with(&server, Encoding::Binary, with_token("", &token)).await;
    assert_eq!(again.user_id(), user);
    again.client.close().await;

    let e = refused(&server, Encoding::Json, with_token("Other", &code)).await;
    assert_eq!(code_of(&e), ErrorCode::InvalidToken);
    assert!(e.message.contains("used or has expired"), "{}", e.message);
    server.shutdown().await.unwrap();

    let listed = world.store().list_invites(now()).unwrap();
    assert_eq!(listed[0].id, id);
    assert!(
        matches!(&listed[0].state, tv_store::InviteState::Redeemed { by, .. } if by.as_str() == user)
    );
}

fn code_of(e: &tv_proto::v1::Error) -> ErrorCode {
    code(e)
}

fn v1_role(role: Role) -> i32 {
    match role {
        Role::Visitor => tv_proto::v1::Role::Visitor as i32,
        Role::Builder => tv_proto::v1::Role::Builder as i32,
        Role::Owner => tv_proto::v1::Role::Owner as i32,
    }
}

#[tokio::test]
async fn an_invite_gives_its_role_and_needs_no_world_password() {
    let world = password_world(false);
    let (_, code) = invite(&world, Role::Builder, HOUR);
    let server = world.start().await;
    let s = join_with(&server, Encoding::Json, with_token("Pat", &code)).await;
    assert_eq!(s.welcome.role, v1_role(Role::Builder));
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn expired_revoked_and_unknown_invites_are_refused_alike() {
    let world = TestWorld::new();
    let (_, expired) =
        world.store().create_invite("e", Role::Visitor, now() - 2 * HOUR, now() - HOUR).unwrap();
    let (revoked_id, revoked) = invite(&world, Role::Visitor, HOUR);
    world.store().revoke_invite(revoked_id, now()).unwrap();
    let server = world.start_with(as_remote()).await;
    for code in [expired.as_str(), revoked.as_str(), "tvinv_nonsense"] {
        let e = refused(&server, Encoding::Json, with_token("Sam", code)).await;
        assert_eq!(code_of(&e), ErrorCode::InvalidToken, "{code}");
        assert_eq!(
            e.message,
            "this invite has been used or has expired; ask the host for a new one"
        );
    }
    server.shutdown().await.unwrap();
    assert!(world.store().users().unwrap().iter().all(|u| u.name == "owner"));
}

#[tokio::test]
async fn a_refused_join_does_not_spend_the_invite() {
    let world = TestWorld::with(|f| f.max_users = 1);
    let (_, code) = invite(&world, Role::Visitor, HOUR);
    let server = world.start().await;

    // A bad name.
    let e = refused(&server, Encoding::Json, with_token("", &code)).await;
    assert_eq!(code_of(&e), ErrorCode::InvalidArgument);
    let e = refused(&server, Encoding::Json, with_token(&"x".repeat(500), &code)).await;
    assert_eq!(code_of(&e), ErrorCode::InvalidArgument);

    // A full world.
    let owner = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    let e = refused(&server, Encoding::Json, with_token("Sam", &code)).await;
    assert_eq!(code_of(&e), ErrorCode::WorldFull);
    owner.client.close().await;
    // Wait until the owner's slot is free.
    let mut joined = None;
    for _ in 0..50 {
        match try_join(&server, with_token("Sam", &code)).await {
            Some(s) => {
                joined = Some(s);
                break;
            }
            None => tokio::time::sleep(std::time::Duration::from_millis(100)).await,
        }
    }
    assert!(joined.is_some(), "the invite is still good once there is room");
    server.shutdown().await.unwrap();
}

async fn try_join(server: &ServerHandle, hello: tv_proto::v1::Hello) -> Option<Session> {
    let mut client = Client::connect(server, Encoding::Json).await;
    client.send(tv_proto::v1::client_message::Body::Hello(hello)).await;
    loop {
        let msg = client.recv().await;
        match msg.body {
            Some(tv_proto::v1::server_message::Body::Welcome(w)) => {
                return Some(Session {
                    client,
                    welcome: w,
                    snapshot: Vec::new(),
                    history: Vec::new(),
                });
            }
            Some(tv_proto::v1::server_message::Body::Error(_)) => return None,
            _ => {}
        }
    }
}

#[tokio::test]
async fn internet_mode_refuses_the_password_from_remote_peers_only() {
    for password in [true, false] {
        let world =
            if password { password_world(true) } else { TestWorld::with(|f| f.internet = true) };
        let (_, token) = world.create_token("regular", tv_world::ClientKind::Human, Role::Builder);
        let (_, code) = invite(&world, Role::Visitor, HOUR);

        let remote = world.start_with(as_remote()).await;
        let hello = if password { with_password("Sam", "right") } else { hello("Sam") };
        let e = refused(&remote, Encoding::Json, hello).await;
        assert_eq!(code_of(&e), ErrorCode::AuthFailed);
        assert_eq!(
            e.message,
            "this world lets people in from the internet only by invite; ask the host for an \
             invite link"
        );
        // A token and an invite still work from outside.
        join_with(&remote, Encoding::Json, with_token("", &token)).await;
        join_with(&remote, Encoding::Json, with_token("Lee", &code)).await;
        remote.shutdown().await.unwrap();

        // From a local address nothing changes.
        let local =
            world.start_with(Tuning { allow_plain_internet: true, ..Tuning::default() }).await;
        let hello = if password { with_password("Kim", "right") } else { hello_named("Kim") };
        join_with(&local, Encoding::Json, hello).await;
        local.shutdown().await.unwrap();
    }
}

fn hello_named(name: &str) -> tv_proto::v1::Hello {
    hello(name)
}

#[tokio::test]
async fn run_internet_turns_the_mode_on_for_one_run() {
    let world = TestWorld::new();
    let tuning = Tuning { internet: true, ..as_remote() };
    let server = world.start_with(tuning).await;
    let e = refused(&server, Encoding::Json, hello("Sam")).await;
    assert_eq!(code_of(&e), ErrorCode::AuthFailed);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_world_without_internet_mode_lets_remote_peers_use_the_password() {
    let world = password_world(false);
    let server = world.start_with(as_remote()).await;
    join_with(&server, Encoding::Json, with_password("Sam", "right")).await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn bad_invites_count_toward_the_lockout() {
    let security = SecurityConfig { max_failures: 2, lockout_secs: 60, ..Default::default() };
    let world = TestWorld::with(|f| f.security = security);
    let (_, code) = invite(&world, Role::Visitor, HOUR);
    let server = world.start_with(as_remote()).await;
    for _ in 0..2 {
        let e = refused(&server, Encoding::Json, with_token("Sam", "tvinv_wrong")).await;
        assert_eq!(code_of(&e), ErrorCode::InvalidToken);
    }
    // Locked out: even the good invite is refused, and not spent.
    let e = refused(&server, Encoding::Json, with_token("Sam", &code)).await;
    assert_eq!(code_of(&e), ErrorCode::RateLimited);
    server.shutdown().await.unwrap();
    assert!(matches!(
        world.store().list_invites(now()).unwrap()[0].state,
        tv_store::InviteState::Open
    ));
}

#[tokio::test]
async fn two_clients_redeeming_one_invite_at_once_one_wins() {
    let world = TestWorld::new();
    let (_, code) = invite(&world, Role::Visitor, HOUR);
    let server = world.start().await;
    let (a, b) = tokio::join!(
        try_join(&server, with_token("A", &code)),
        try_join(&server, with_token("B", &code)),
    );
    assert_eq!(a.is_some() as u8 + b.is_some() as u8, 1);
    server.shutdown().await.unwrap();
}
