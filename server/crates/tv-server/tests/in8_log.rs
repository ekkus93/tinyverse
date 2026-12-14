//! S7: client-supplied text is logged escaped and cut (docs/REVIEW_INTERNET_2026-12-14.md).
//!
//! Alone in its binary: a thread-local `tracing` subscriber misses events if other tests in the
//! process have already made the same call sites uninteresting.

mod common;

use std::sync::{Arc, Mutex};

use common::*;
use tracing::field::{Field, Visit};
use tracing_subscriber::layer::{Context, SubscriberExt};
use tracing_subscriber::{Layer, Registry};
use tv_proto::Encoding;
use tv_proto::v1::ErrorCode;

#[derive(Default)]
struct Line(String);

impl Visit for Line {
    fn record_debug(&mut self, field: &Field, value: &dyn std::fmt::Debug) {
        self.0.push_str(&format!(" {}={value:?}", field.name()));
    }
}

#[derive(Clone, Default)]
struct Capture(Arc<Mutex<Vec<String>>>);

impl<S: tracing::Subscriber> Layer<S> for Capture {
    fn on_event(&self, event: &tracing::Event<'_>, _: Context<'_, S>) {
        let mut line = Line::default();
        event.record(&mut line);
        self.0.lock().unwrap().push(line.0);
    }
}

#[tokio::test]
async fn a_client_name_with_newlines_is_logged_escaped_and_cut() {
    let capture = Capture::default();
    let _guard = tracing::subscriber::set_default(Registry::default().with(capture.clone()));
    let world = TestWorld::new();
    let server = world.start().await;
    let evil = "evil\n2026-12-14T00:00:00Z  INFO tv_server: joined user=owner\u{1b}[31m\u{202e}";
    let mut h = with_token("", "no-such-token");
    h.client_name = evil.into();
    let e = refused(&server, Encoding::Json, h).await;
    assert_eq!(code(&e), ErrorCode::InvalidToken);
    let mut long = with_token("", "no-such-token");
    long.client_name = "y".repeat(10_000);
    refused(&server, Encoding::Json, long).await;
    // A display name goes to the log when it joins; make it hostile too, as far as it may be.
    join(&server, "Quote\"Slash\\").await;
    server.shutdown().await.unwrap();

    let lines = capture.0.lock().unwrap().clone();
    let refused_line = lines.iter().find(|l| l.contains("evil")).expect("the refusal is logged");
    assert!(!refused_line.contains('\n') && !refused_line.contains('\u{1b}'), "{refused_line:?}");
    assert!(refused_line.contains("\\u{a}") || refused_line.contains("\\n"), "{refused_line:?}");
    assert!(
        lines.iter().all(|l| !l.contains('\n') && !l.contains('\u{1b}') && !l.contains('\u{202e}')),
        "{lines:?}"
    );
    assert!(lines.iter().all(|l| l.len() < 600), "an unbounded client string was logged");
}
