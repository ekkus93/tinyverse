//! Fixes of the IN8 security review (docs/REVIEW_INTERNET_2026-12-14.md): S4, S7, S10, S11, S12.

mod common;

use std::time::Duration;

use common::*;
use tv_proto::Encoding;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_server::Tuning;
use tv_server::hub::HubTiming;
use tv_world::{ClientKind, Role, UserId};

const HOUR: i64 = 3_600_000;

fn now() -> i64 {
    tv_server::now_ms()
}

/// A server that looks for CLI changes every 100 ms.
fn quick_sync() -> Tuning {
    Tuning {
        hub: HubTiming { user_sync: Duration::from_millis(100), ..HubTiming::default() },
        ..Tuning::default()
    }
}

fn id_of(world: &TestWorld, name: &str) -> UserId {
    world.store().users().unwrap().into_iter().find(|u| u.name == name).unwrap().id
}

async fn kicked_and_closed(s: &mut Session) -> String {
    let seen = s.expect_closed().await;
    seen.iter()
        .find_map(|m| match &m.body {
            Some(S::Kicked(k)) => Some(k.reason.clone()),
            _ => None,
        })
        .unwrap_or_else(|| panic!("no Kicked before the close: {seen:?}"))
}

/// Whether the connection still answers a ping a moment later.
async fn still_connected(s: &mut Session) -> bool {
    s.send(C::Ping(v1::Ping { client_time_ms: 1 })).await;
    matches!(s.next(Duration::from_secs(2)).await, Got::Msg(_))
}

// ---- S4 ----

#[tokio::test]
async fn a_user_banned_from_the_cli_is_disconnected_and_cannot_return() {
    let world = TestWorld::new();
    let (id, token) = world.create_token("Bo", ClientKind::Human, Role::Builder);
    let server = world.start_with(quick_sync()).await;
    let mut bo = join_with(&server, Encoding::Json, with_token("", &token)).await;
    let mut other = join(&server, "Watcher").await;
    // What `user ban` does: a write to world.db from another connection.
    assert!(world.store().ban(&id, "rude").unwrap());
    assert_eq!(kicked_and_closed(&mut bo).await, "rude");
    other
        .recv_where(
            "AvatarLeft",
            |m| matches!(&m.body, Some(S::AvatarLeft(l)) if l.avatar_id == bo.avatar_id()),
        )
        .await;
    let e = refused(&server, Encoding::Json, with_token("", &token)).await;
    assert_eq!(code(&e), ErrorCode::Banned);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_token_revoked_from_the_cli_ends_token_and_invite_sessions_but_not_password_ones() {
    let world = TestWorld::with(|f| f.internet = true);
    let (id, token) = world.create_token("Tok", ClientKind::Human, Role::Builder);
    let (_, code_) =
        world.store().create_invite("i", Role::Visitor, now() - 10, now() + HOUR).unwrap();
    let server = world.start_with(Tuning { allow_plain_internet: true, ..quick_sync() }).await;

    let mut by_token = join_with(&server, Encoding::Json, with_token("", &token)).await;
    let mut by_invite = join_with(&server, Encoding::Json, with_token("Inv", &code_)).await;
    let mut by_password = join(&server, "Pwd").await; // local peer, no password set
    let invited = id_of(&world, "Inv");
    let pwd = id_of(&world, "Pwd");

    world.store().revoke_token(&id).unwrap();
    world.store().revoke_token(&invited).unwrap();
    world.store().revoke_token(&pwd).unwrap();

    let reason = kicked_and_closed(&mut by_token).await;
    assert!(reason.contains("token was revoked"), "{reason}");
    kicked_and_closed(&mut by_invite).await;
    // A session that never presented a token is left alone.
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(still_connected(&mut by_password).await);
    server.shutdown().await.unwrap();
}

#[tokio::test]
async fn a_role_changed_from_the_cli_applies_to_the_connected_session() {
    let world = TestWorld::new();
    let (id, token) = world.create_token("Vi", ClientKind::Human, Role::Visitor);
    let server = world.start_with(quick_sync()).await;
    let mut vi = join_with(&server, Encoding::Json, with_token("", &token)).await;
    let mut other = join_with(&server, Encoding::Json, with_token("", &world.owner_token())).await;
    vi.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(1.0, 0.5, 2.0)) })).await;
    let (_, refusal) = vi.error().await;
    assert_eq!(code(&refusal), ErrorCode::PermissionDenied);

    world.store().set_role(&id, Role::Builder).unwrap();
    let updated = vi
        .recv_where("the role change", |m| {
            matches!(&m.body, Some(S::AvatarUpdated(u)) if u.avatar.as_ref().is_some_and(|a| a.role == v1::Role::Builder as i32))
        })
        .await;
    assert!(updated.reply_to == 0);
    other
        .recv_where("the role change", |m| {
            matches!(&m.body, Some(S::AvatarUpdated(u)) if u.avatar.as_ref().is_some_and(|a| a.role == v1::Role::Builder as i32))
        })
        .await;
    let seq =
        vi.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(1.0, 0.5, 2.0)) })).await;
    let made = vi.recv_where("ObjectCreated", |m| m.reply_to == seq).await;
    assert!(matches!(made.body, Some(S::ObjectCreated(_))), "{made:?}");

    // And back down.
    world.store().set_role(&id, Role::Visitor).unwrap();
    vi.recv_where("the demotion", |m| {
        matches!(&m.body, Some(S::AvatarUpdated(u)) if u.avatar.as_ref().is_some_and(|a| a.role == v1::Role::Visitor as i32))
    })
    .await;
    server.shutdown().await.unwrap();
}

// ---- S7 ----

#[tokio::test]
async fn an_oversized_hello_is_refused_before_it_is_decoded() {
    let world = TestWorld::new();
    let server = world.start().await;
    // A valid Hello that is simply too big: decoding it would have worked.
    let mut big = hello("Big");
    big.client_name = "x".repeat(20 * 1024);
    let mut client = Client::connect(&server, Encoding::Json).await;
    client.send(C::Hello(big)).await;
    let (_, e) = client.error().await;
    assert_eq!(code(&e), ErrorCode::BadRequest);
    assert!(e.message.contains("at most 16384 bytes"), "{}", e.message);
    client.expect_closed().await;

    // Garbage of that size gets the same answer, not a decode error.
    let mut client = Client::connect(&server, Encoding::Json).await;
    client.send_text(&"{".repeat(20 * 1024)).await;
    let (_, e) = client.error().await;
    assert!(e.message.contains("at most 16384 bytes"), "{}", e.message);

    // A normal Hello still works, and later frames may be larger.
    join(&server, "Small").await;
    server.shutdown().await.unwrap();
}

#[test]
fn log_text_quotes_escapes_and_cuts() {
    use tv_server::session::log_text;
    assert_eq!(log_text("plain name"), "\"plain name\"");
    assert_eq!(log_text("a\nb"), "\"a\\u{a}b\"");
    assert_eq!(log_text("a\"b\\c"), "\"a\\\"b\\\\c\"");
    assert_eq!(log_text("\u{1b}[0m"), "\"\\u{1b}[0m\"");
    assert_eq!(log_text("a\u{202e}b"), "\"a\\u{202e}b\"");
    assert_eq!(log_text("Zoë 😀"), "\"Zoë 😀\"");
    let cut = log_text(&"z".repeat(100));
    assert_eq!(cut, format!("\"{}\"...", "z".repeat(64)));
}

// ---- S10 ----

fn user_names(world: &TestWorld) -> Vec<String> {
    world.store().users().unwrap().into_iter().map(|u| u.name).collect()
}

#[tokio::test]
async fn a_join_the_world_refuses_keeps_the_invite_open_and_leaves_no_user() {
    let world = TestWorld::new();
    let (_, code_) =
        world.store().create_invite("i", Role::Visitor, now() - 10, now() + HOUR).unwrap();
    let server = world.start().await;
    let present = join(&server, "Sam").await;
    let before = user_names(&world);

    // Somebody here has the name. (The hub has its own check of present names, for a race; `admit` now
    // checks every name in the store first, so this refusal comes from there.)
    let e = refused(&server, Encoding::Json, with_token("sam", &code_)).await;
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    assert!(e.message.contains("has been in this world"), "{}", e.message);
    assert!(matches!(
        world.store().list_invites(now()).unwrap()[0].state,
        tv_store::InviteState::Open
    ));
    assert_eq!(user_names(&world), before);

    // A password-style join leaves no row either.
    let e = refused(&server, Encoding::Json, hello("SAM")).await;
    assert_eq!(code(&e), ErrorCode::InvalidArgument);
    assert_eq!(user_names(&world), before);

    // The invite still works with a free name.
    let joined = join_with(&server, Encoding::Json, with_token("Free", &code_)).await;
    assert!(!joined.welcome.session_token.is_empty());
    drop(present);
    server.shutdown().await.unwrap();
}

#[test]
fn discarding_a_new_user_reopens_its_invite_but_never_touches_a_seen_user() {
    let world = TestWorld::new();
    let mut store = world.store();
    let (_, code_) = store.create_invite("i", Role::Visitor, 1, now() + HOUR).unwrap();
    let (user, _) = store.redeem_invite(&code_, "Sam", ClientKind::Human, 5).unwrap();
    assert!(store.discard_new_user(&user.id).unwrap());
    assert!(store.user(&user.id).unwrap().is_none());
    assert!(matches!(store.list_invites(10).unwrap()[0].state, tv_store::InviteState::Open));
    // The same code redeems again.
    let (again, _) = store.redeem_invite(&code_, "Sam", ClientKind::Human, 6).unwrap();
    store.touch_user(&again.id, None, 99).unwrap();
    assert!(!store.discard_new_user(&again.id).unwrap());
    assert!(store.user(&again.id).unwrap().is_some());
}

// ---- S11 ----

#[tokio::test]
async fn names_with_control_characters_or_an_owners_name_are_refused() {
    let world = TestWorld::new();
    let (_, token) = world.create_token("Regular", ClientKind::Human, Role::Builder);
    let server = world.start().await;
    for bad in [
        "line\nbreak",
        "tab\there",
        "esc\u{1b}[31m",
        "zero\u{200b}width",
        "flip\u{202e}name",
        "nbsp\u{a0}here",
        "sep\u{2028}arator",
        "bell\u{7}",
    ] {
        let e = refused(&server, Encoding::Json, hello(bad)).await;
        assert_eq!(code(&e), ErrorCode::InvalidArgument, "{bad:?}");
        assert!(e.message.contains("hello.name"), "{}", e.message);
        // A token login that sets a name is checked the same way.
        let e = refused(&server, Encoding::Json, with_token(bad, &token)).await;
        assert_eq!(code(&e), ErrorCode::InvalidArgument, "{bad:?}");
    }
    // The owner's name, in any case and padded, is not for anyone else.
    for owner in ["owner", "OWNER", "  Owner  ", "oWnEr"] {
        let e = refused(&server, Encoding::Json, hello(owner)).await;
        assert_eq!(code(&e), ErrorCode::InvalidArgument, "{owner:?}");
        assert!(e.message.contains("belongs to an owner"), "{}", e.message);
        let e = refused(&server, Encoding::Json, with_token(owner, &token)).await;
        assert_eq!(code(&e), ErrorCode::InvalidArgument, "{owner:?}");
    }
    // The owner may still be called what they are, and ordinary names, even unusual ones, pass.
    let mut o = join_with(&server, Encoding::Json, with_token("owner", &world.owner_token())).await;
    assert_eq!(o.welcome.user_id, id_of(&world, "owner").as_str());
    let _ = &mut o;
    for ok in ["Zoë Ünï", "  padded  ", "日本語", "Sam 😀", "a-b_c.d"] {
        let s = join(&server, ok).await;
        s.client.close().await;
    }
    server.shutdown().await.unwrap();
    assert!(user_names(&world).contains(&"padded".to_owned()));
}

// ---- S12 ----

#[cfg(unix)]
fn mode(path: &std::path::Path) -> u32 {
    use std::os::unix::fs::PermissionsExt;
    std::fs::metadata(path).unwrap().permissions().mode() & 0o777
}

#[cfg(unix)]
#[tokio::test]
async fn a_new_world_keeps_its_files_private_and_an_old_one_is_fixed_at_open() {
    use std::os::unix::fs::PermissionsExt;
    let world = TestWorld::new();
    let dir = world.path().to_owned();
    let paths = tv_server::config::WorldDir::new(&dir);
    // `init` ran under whatever umask the test has; none of it may depend on it.
    assert_eq!(mode(&dir), 0o700);
    for file in [paths.toml(), paths.db(), paths.owner_token()] {
        assert_eq!(mode(&file), 0o600, "{}", file.display());
    }
    let server = world.start().await;
    let _s = join(&server, "Sam").await;
    for suffix in ["-wal", "-shm"] {
        let side = dir.join(format!("world.db{suffix}"));
        if side.exists() {
            assert_eq!(mode(&side), 0o600, "{}", side.display());
        }
    }
    server.shutdown().await.unwrap();

    // A world made by an older version: readable by all.
    std::fs::set_permissions(paths.db(), std::fs::Permissions::from_mode(0o644)).unwrap();
    std::fs::set_permissions(paths.toml(), std::fs::Permissions::from_mode(0o644)).unwrap();
    let server = world.start().await;
    assert_eq!(mode(&paths.db()), 0o600);
    server.shutdown().await.unwrap();
}
