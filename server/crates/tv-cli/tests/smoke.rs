//! `tv-cli smoke` against the in-test fake world.

mod common;

use std::time::Duration;

use common::fake_world::{self, OWNER_TOKEN, Quirks};
use tv_cli::{
    cli::{EXIT_CONNECT, EXIT_FAILED, EXIT_OK},
    smoke::{self, CHECKS, Outcome, SmokeOptions},
};

fn options(url: &str) -> SmokeOptions {
    let mut o = SmokeOptions::new(url);
    o.timeout = Duration::from_secs(3);
    o.quiet = Duration::from_millis(300);
    o
}

async fn run(o: SmokeOptions) -> (smoke::SmokeReport, String) {
    let mut out = Vec::new();
    let report = smoke::run(o, &mut out).await;
    (report, String::from_utf8(out).unwrap())
}

#[tokio::test]
async fn smoke_passes_against_a_well_behaved_world() {
    let url = fake_world::start(Quirks::default()).await;
    let mut o = options(&url);
    o.owner_token = Some(OWNER_TOKEN.into());
    let (report, out) = run(o).await;
    for name in CHECKS.iter().filter(|n| **n != "invite") {
        assert!(report.passed(name), "{name} did not pass:\n{out}");
    }
    assert!(out.contains("SKIP  invite         no --invite-url"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK, "{out}");
    assert!(out.contains("PASS  observe"), "{out}");
    assert!(out.contains("23 passed, 0 failed, 1 skipped"), "{out}");
    assert!(out.contains("PASS  sit"), "{out}");
    assert!(out.contains("PASS  touch"), "{out}");
}

#[tokio::test]
async fn scripting_checks_are_skipped_with_a_note_when_scripting_is_off() {
    let url = fake_world::start(Quirks { scripts_off: true, ..Default::default() }).await;
    let (report, out) = run(options(&url)).await;
    for name in ["script-set", "touch", "script-get", "script-error", "script-remove"] {
        let Some(Outcome::Skip(why)) = report.outcome(name) else {
            panic!("{name} should be skipped:\n{out}")
        };
        assert!(why.contains("scripting is switched off"), "{name}: {why}");
    }
    assert!(out.contains("refused with SCRIPT as it should be"), "{out}");
    assert!(report.passed("ping") && report.passed("leave"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK, "{out}");
}

#[tokio::test]
async fn smoke_fails_when_a_touch_has_no_effect_and_still_cleans_up() {
    let url = fake_world::start(Quirks { dead_scripts: true, ..Default::default() }).await;
    let (report, out) = run(options(&url)).await;
    let Some(Outcome::Fail(why)) = report.outcome("touch") else {
        panic!("touch should fail:\n{out}")
    };
    assert!(why.contains("touched by smoke-b-"), "{why}");
    // The later checks still run on the same object.
    assert!(report.passed("script-get") && report.passed("script-remove"), "{out}");
    assert_eq!(report.exit_code(), EXIT_FAILED);
}

#[tokio::test]
async fn smoke_fails_when_a_seat_never_seats_and_still_deletes_it() {
    let url = fake_world::start(Quirks { lazy_seats: true, ..Default::default() }).await;
    let (report, out) = run(options(&url)).await;
    let Some(Outcome::Fail(why)) = report.outcome("sit") else { panic!("sit should fail:\n{out}") };
    assert!(why.contains("B seated on object"), "{why}");
    assert!(report.passed("ping") && report.passed("leave"), "{out}");
    assert_eq!(report.exit_code(), EXIT_FAILED);
    let (code, look) = common::run_cli(&["--url", &url, "look"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(!look.contains("smoke-seat-"), "left behind:\n{look}");
}

#[tokio::test]
async fn the_scripting_object_is_deleted_when_the_checks_are_cut_short() {
    let url = fake_world::start(Quirks::default()).await;
    let mut o = options(&url);
    o.skip = vec!["script-remove".into()];
    let (report, out) = run(o).await;
    assert!(report.passed("script-error"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK, "{out}");
    let (code, look) = common::run_cli(&["--url", &url, "look"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(!look.contains("smoke-script-"), "left behind:\n{look}");
}

#[tokio::test]
async fn skipped_checks_and_missing_owner_token_are_skips() {
    let url = fake_world::start(Quirks::default()).await;
    let mut o = options(&url);
    o.skip = vec!["moveto".into(), "object-create".into()];
    let (report, out) = run(o).await;
    assert!(matches!(report.outcome("moveto"), Some(Outcome::Skip(_))), "{out}");
    assert!(matches!(report.outcome("admin"), Some(Outcome::Skip(_))), "{out}");
    // Depends on object-create.
    assert!(matches!(report.outcome("object-update"), Some(Outcome::Skip(_))), "{out}");
    // chat-local moves C itself when moveto was skipped.
    assert!(report.passed("chat-local"), "{out}");
    assert!(report.passed("observe"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK, "{out}");
}

#[tokio::test]
async fn smoke_fails_when_own_states_leak() {
    let url = fake_world::start(Quirks { leak_own_states: true, ..Default::default() }).await;
    let (report, out) = run(options(&url)).await;
    let Some(Outcome::Fail(why)) = report.outcome("avatar-state") else {
        panic!("avatar-state should fail:\n{out}")
    };
    assert!(why.contains("A's own avatar appeared"), "{why}");
    assert!(out.contains("FAIL  avatar-state"), "{out}");
    assert_eq!(report.exit_code(), EXIT_FAILED);
}

#[tokio::test]
async fn smoke_fails_when_reply_to_is_on_every_copy() {
    let url = fake_world::start(Quirks { reply_to_everyone: true, ..Default::default() }).await;
    let (report, out) = run(options(&url)).await;
    for name in ["chat-world", "object-create"] {
        let Some(Outcome::Fail(why)) = report.outcome(name) else {
            panic!("{name} should fail:\n{out}")
        };
        assert!(why.contains("reply_to"), "{name}: {why}");
    }
    assert_eq!(report.exit_code(), EXIT_FAILED);
}

#[tokio::test]
async fn smoke_cannot_join_exits_2() {
    let url = common::dead_url().await;
    let (report, out) = run(options(&url)).await;
    assert!(!report.joined);
    assert!(out.contains("FAIL  join"), "{out}");
    assert_eq!(report.exit_code(), EXIT_CONNECT);
}
