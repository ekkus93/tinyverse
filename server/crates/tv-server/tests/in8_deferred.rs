//! The four items the IN8 review left for later (docs/REVIEW_INTERNET_2026-12-14.md): a token reissue ends
//! the sessions that used the old token, and a new name may not be an offline user's. (S8 and S9 are tested
//! next to the code: `tv-script` limits tests, and `hub::tests` for the byte cap of the outbound queue.)

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_server::hub::HubTiming;
use tv_world::{ClientKind, Role, UserId};

const HOUR: i64 = 3_600_000;

fn quick_sync() -> Tuning {
    Tuning {
        hub: HubTiming { user_sync: Duration::from_millis(100), ..HubTiming::default() },
        allow_plain_internet: true,
        ..Tuning::default()
    }
}

fn id_of(world: &TestWorld, name: &str) -> UserId {
    world.store().users().unwrap().into_iter().find(|u| u.name == name).unwrap().id
}

async fn still_connected(s: &mut Session) -> bool {
    s.send(C::Ping(v1::Ping { client_time_ms: 1 })).await;
    matches!(s.next(Duration::from_secs(2)).await, Got::Msg(_))
}

#[tokio::test]
async fn a_token_reissued_from_the_cli_ends_the_sessions_that_used_the_old_one() {
    let world = TestWorld::with(|f| f.internet = true);
    let (id, token) = world.create_token("Tok", ClientKind::Human, Role::Builder);
    let now = tv_server::now_ms();
    let (_, code_) = world.store().create_invite("i", Role::Visitor, now - 10, now + HOUR).unwrap();
    let server = world.start_with(quick_sync()).await;

    let mut by_token = join_with(&server, Encoding::Json, with_token("", &token)).await;
    let mut by_invite = join_with(&server, Encoding::Json, with_token("Inv", &code_)).await;
    let mut by_password = join(&server, "Pwd").await;
    let invited = id_of(&world, "Inv");
    let pwd = id_of(&world, "Pwd");
    assert!(still_connected(&mut by_token).await);

    // What `token reissue` does.
    let new_token = world.store().reissue_token(&id).unwrap().unwrap();
    world.store().reissue_token(&invited).unwrap().unwrap();
    world.store().reissue_token(&pwd).unwrap().unwrap();

    for s in [&mut by_token, &mut by_invite] {
        let seen = s.expect_closed().await;
        let reason = seen.iter().find_map(|m| match &m.body {
            Some(S::Kicked(k)) => Some(k.reason.clone()),
            _ => None,
        });
        assert!(reason.is_some_and(|r| r.contains("replaced")), "{seen:?}");
    }
    // A session that never presented a token is left alone.
    assert!(still_connected(&mut by_password).await);

    // The new token logs in and is not sent away by the same check.
    let mut again = join_with(&server, Encoding::Json, with_token("", &new_token)).await;
    tokio::time::sleep(Duration::from_millis(600)).await;
    assert!(still_connected(&mut again).await);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_new_user_cannot_take_an_offline_users_name_but_a_returning_user_keeps_theirs() {
    let world = TestWorld::new();
    let (away, token) = world.create_token("Away Ana", ClientKind::Human, Role::Builder);
    let now = tv_server::now_ms();
    let (_, code_) = world.store().create_invite("i", Role::Visitor, now - 10, now + HOUR).unwrap();
    let server = world.start().await;
    // Nobody is present: only the store knows the name.

    // By password (none is set here), whatever the case and spacing.
    let e = refused(&server, Encoding::Json, hello("  away ANA ")).await;
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    assert!(e.message.contains("has been in this world"), "{}", e.message);
    // By invite; the refusal spends nothing.
    let e = refused(&server, Encoding::Json, with_token("away ana", &code_)).await;
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    let invited = join_with(&server, Encoding::Json, with_token("Someone Else", &code_)).await;
    invited.client.close().await;

    // The user themselves can come back, by token, with or without their name.
    let back = join_with(&server, Encoding::Json, with_token("", &token)).await;
    assert_eq!(back.welcome.avatar.as_ref().unwrap().name, "Away Ana");
    back.client.close().await;
    let back = join_with(&server, Encoding::Json, with_token("Away Ana", &token)).await;
    assert_eq!(back.user_id(), away.as_str());
    server.shutdown().await.unwrap();
}
