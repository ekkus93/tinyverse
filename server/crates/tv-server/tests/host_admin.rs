//! The embedding application's moderation calls, applied to the running world.

mod common;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::admin::AdminError;
use tv_world::{ClientKind, Role, UserId};

fn kicked_reason(msgs: &[v1::ServerMessage]) -> Option<String> {
    msgs.iter().find_map(|m| match &m.body {
        Some(S::Kicked(k)) => Some(k.reason.clone()),
        _ => None,
    })
}

#[tokio::test]
async fn users_lists_everyone_with_who_is_online() {
    let world = TestWorld::new();
    let (offline, _) = world.create_token("away", ClientKind::Human, Role::Builder);
    let server = world.start().await;
    let admin = server.admin();
    let guest = join(&server, "guest").await;

    let users = admin.users().await.unwrap();
    let find = |name: &str| users.iter().find(|u| u.name == name).unwrap();
    assert_eq!(users.len(), 3, "{users:?}");
    assert!(find("guest").online && find("guest").id.as_str() == guest.user_id());
    assert!(!find("away").online);
    assert_eq!(find("away").id, offline);
    assert_eq!(find("away").role, Role::Builder);
    assert_eq!(find("owner").role, Role::Owner);
    assert!(users.iter().all(|u| !u.banned && u.ban_reason.is_none()));
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn unknown_users_are_errors() {
    let world = TestWorld::new();
    let server = world.start().await;
    let admin = server.admin();
    let nobody = UserId("nobody".into());
    assert!(matches!(
        admin.set_role(&nobody, Role::Visitor).await,
        Err(AdminError::UnknownUser(_))
    ));
    assert!(matches!(admin.kick(&nobody, "").await, Err(AdminError::UnknownUser(_))));
    assert!(matches!(admin.ban(&nobody, "").await, Err(AdminError::UnknownUser(_))));
    assert!(matches!(admin.unban(&nobody).await, Err(AdminError::UnknownUser(_))));
    assert!(world.store().user(&nobody).unwrap().is_none(), "nothing was created");
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn set_role_applies_live_and_is_announced() {
    let world = TestWorld::new();
    let server = world.start().await;
    let admin = server.admin();
    let mut watcher = join(&server, "watcher").await;
    let mut guest = join(&server, "guest").await;
    let user = UserId(guest.user_id().to_owned());

    admin.set_role(&user, Role::Visitor).await.unwrap();
    // Immediately: the CLI's 2 s poll is not involved, so the events come
    // within the test's wait, to the guest and to everyone else.
    for s in [&mut guest, &mut watcher] {
        let msg = s
            .client
            .recv_where("AvatarUpdated", |m| {
                matches!(&m.body, Some(S::AvatarUpdated(u))
                    if u.avatar.as_ref().is_some_and(|a| a.role == v1::Role::Visitor as i32))
            })
            .await;
        assert_eq!(msg.reply_to, 0);
    }
    // The world enforces it now.
    let seq = guest
        .client
        .send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(0.0, 0.0, 0.0)) }))
        .await;
    let (reply_to, e) = guest.client.error().await;
    assert_eq!((reply_to, code(&e)), (seq, ErrorCode::PermissionDenied));
    assert_eq!(world.store().user(&user).unwrap().unwrap().role, Role::Visitor);
    let listed = admin.users().await.unwrap();
    assert_eq!(listed.iter().find(|u| u.id == user).unwrap().role, Role::Visitor);

    // An offline user's role is stored for their next visit.
    let (away, _) = world.create_token("away", ClientKind::Human, Role::Builder);
    admin.set_role(&away, Role::Owner).await.unwrap();
    assert_eq!(world.store().user(&away).unwrap().unwrap().role, Role::Owner);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn kick_disconnects_now_and_the_user_may_return() {
    let world = TestWorld::new();
    let server = world.start().await;
    let admin = server.admin();
    let mut watcher = join(&server, "watcher").await;
    let mut guest = join(&server, "guest").await;
    let token = guest.welcome.session_token.clone();
    let user = UserId(guest.user_id().to_owned());

    admin.kick(&user, "time out").await.unwrap();
    let rest = guest.client.expect_closed().await;
    assert_eq!(kicked_reason(&rest).as_deref(), Some("time out"));
    let msg =
        watcher.client.recv_where("AvatarLeft", |m| matches!(m.body, Some(S::AvatarLeft(_)))).await;
    let Some(S::AvatarLeft(l)) = msg.body else { unreachable!() };
    assert_eq!(l.avatar_id, guest.avatar_id());

    // Known but no longer connected.
    assert!(matches!(admin.kick(&user, "").await, Err(AdminError::NotConnected(_))));
    assert!(world.store().user(&user).unwrap().unwrap().banned.is_none());
    let back = join_with(&server, Encoding::Json, with_token("", &token)).await;
    assert_eq!(back.user_id(), user.as_str());
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn ban_disconnects_and_refuses_the_rejoin_until_unban() {
    let world = TestWorld::new();
    let server = world.start().await;
    let admin = server.admin();
    let mut guest = join(&server, "troll").await;
    let token = guest.welcome.session_token.clone();
    let user = UserId(guest.user_id().to_owned());

    admin.ban(&user, "spam").await.unwrap();
    let rest = guest.client.expect_closed().await;
    assert_eq!(kicked_reason(&rest).as_deref(), Some("spam"));
    let e = refused(&server, Encoding::Json, with_token("", &token)).await;
    assert_eq!(code(&e), ErrorCode::Banned);
    let listed = admin.users().await.unwrap();
    let info = listed.iter().find(|u| u.id == user).unwrap();
    assert!(info.banned && !info.online);
    assert_eq!(info.ban_reason.as_deref(), Some("spam"));

    // Banning someone already banned or offline is fine.
    admin.ban(&user, "").await.unwrap();
    admin.unban(&user).await.unwrap();
    admin.unban(&user).await.unwrap();
    let back = join_with(&server, Encoding::Json, with_token("", &token)).await;
    assert_eq!(back.user_id(), user.as_str());
    assert!(world.store().user(&user).unwrap().unwrap().banned.is_none());
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_only_owner_cannot_be_demoted_or_banned() {
    let world = TestWorld::new();
    let server = world.start().await;
    let mut owner =
        join_with(&server, Encoding::Json, with_token("host", &world.owner_token())).await;
    let user = UserId(owner.user_id().to_owned());
    let admin = server.admin();
    assert!(matches!(admin.set_role(&user, Role::Builder).await, Err(AdminError::LastOwner(_))));
    assert!(matches!(admin.ban(&user, "").await, Err(AdminError::LastOwner(_))));
    let me = admin.users().await.unwrap().into_iter().find(|u| u.id == user).unwrap();
    assert_eq!((me.role, me.banned), (Role::Owner, false), "nothing was changed");
    // Making them owner again, or kicking them, is still fine.
    admin.set_role(&user, Role::Owner).await.unwrap();
    admin.kick(&user, "").await.unwrap();
    owner.client.expect_closed().await;
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn the_host_may_act_on_an_owner_when_another_remains() {
    // The world's rules only stop an owner acting on their own user; the host
    // has no user, so it may demote or ban an owner, as long as one is left.
    let world = TestWorld::new();
    let (second, _) = world.create_token("Second", ClientKind::Human, Role::Owner);
    let server = world.start().await;
    let mut owner =
        join_with(&server, Encoding::Json, with_token("host", &world.owner_token())).await;
    let user = UserId(owner.user_id().to_owned());
    let admin = server.admin();
    admin.ban(&user, "").await.unwrap();
    let rest = owner.client.expect_closed().await;
    assert_eq!(kicked_reason(&rest).as_deref(), Some("banned by the host"));
    // The banned owner no longer counts: the second is now the only one.
    assert!(matches!(admin.set_role(&second, Role::Visitor).await, Err(AdminError::LastOwner(_))));
    admin.unban(&user).await.unwrap();
    admin.set_role(&second, Role::Visitor).await.unwrap();
    server.shutdown().await.unwrap();
}
