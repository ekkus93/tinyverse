//! Runs the bridge against the real `tinyverse-server` binary, over `ws://`
//! with a second participant present and over `wss://` with a self-signed
//! certificate, so the protocol and TLS assumptions stay verified.
//!
//! The server binary is looked up next to `tv-mcp` in the cargo target
//! directory. It is built by `cargo build --workspace` (or `cargo test
//! --workspace`); when it is missing the tests are skipped with a message.

mod common;

use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::Duration;

use common::{Client, WAIT};
use futures_util::{SinkExt, StreamExt};
use serde_json::json;
use tokio_tungstenite::tungstenite::Message;
use tv_proto::v1::{
    Chat, ChatChannel, ClientKind, ClientMessage, Hello, ServerMessage, client_message::Body as C,
    server_message::Body as S,
};
use tv_proto::{Encoding, Frame};

fn server_binary() -> Option<PathBuf> {
    let dir = Path::new(env!("CARGO_BIN_EXE_tv-mcp")).parent()?;
    let bin = dir.join("tinyverse-server");
    if bin.is_file() {
        Some(bin)
    } else {
        eprintln!(
            "SKIPPED: tinyverse-server not found next to tv-mcp in the target directory; \
             run `cargo build --workspace` first"
        );
        None
    }
}

/// Stops the server with SIGTERM when dropped, killing it if it lingers.
struct ServerProcess(Child);

impl ServerProcess {
    fn stop(&mut self) {
        let _ = Command::new("kill").args(["-TERM", &self.0.id().to_string()]).status();
        for _ in 0..100 {
            if let Ok(Some(_)) = self.0.try_wait() {
                return;
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

impl Drop for ServerProcess {
    fn drop(&mut self) {
        self.stop();
    }
}

/// A world directory with an agent token, served by the real server.
struct World {
    bin: PathBuf,
    _dir: tempfile::TempDir,
    world: PathBuf,
    port: u16,
    token: String,
    tls: bool,
    server: Option<ServerProcess>,
}

impl World {
    async fn start(bin: &Path, tls: bool) -> World {
        let dir = tempfile::tempdir().unwrap();
        let world = dir.path().join("world");
        let mut w = World {
            bin: bin.to_path_buf(),
            world,
            _dir: dir,
            port: 0,
            token: String::new(),
            tls,
            server: None,
        };
        w.cli(&["init", w.path()]);
        if tls {
            w.cli(&["tls", "self-signed", w.path()]);
        }
        let out = w.cli(&["token", "create", w.path(), "--name", "Scout", "--role", "builder"]);
        w.token = out
            .lines()
            .find_map(|l| l.strip_prefix("token:"))
            .map(|t| t.trim().to_string())
            .unwrap_or_else(|| panic!("no token in {out:?}"));
        w.port = std::net::TcpListener::bind("127.0.0.1:0").unwrap().local_addr().unwrap().port();
        w.run().await;
        w
    }

    fn path(&self) -> &str {
        self.world.to_str().unwrap()
    }

    fn cli(&self, args: &[&str]) -> String {
        let out = Command::new(&self.bin).args(args).output().unwrap();
        assert!(out.status.success(), "{args:?}: {}", String::from_utf8_lossy(&out.stderr));
        String::from_utf8(out.stdout).unwrap()
    }

    /// (Re)starts the server on the world's port and waits until it listens.
    async fn run(&mut self) {
        let child = Command::new(&self.bin)
            .args(["run", self.path(), "--port", &self.port.to_string(), "--bind", "127.0.0.1"])
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .unwrap();
        self.server = Some(ServerProcess(child));
        for _ in 0..100 {
            if tokio::net::TcpStream::connect(("127.0.0.1", self.port)).await.is_ok() {
                return;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
        panic!("server did not start listening");
    }

    fn stop(&mut self) {
        if let Some(mut s) = self.server.take() {
            s.stop();
        }
    }

    fn url(&self, scheme: &str) -> String {
        format!("{scheme}://127.0.0.1:{}/ws", self.port)
    }

    fn cert(&self) -> PathBuf {
        self.world.join("cert.pem")
    }

    /// The certificate's pin, from `tinyverse-server tls fingerprint`.
    fn pin(&self) -> String {
        let out = self.cli(&["tls", "fingerprint", self.path()]);
        let hex = out.lines().find_map(|l| l.strip_prefix("tls certificate sha256="));
        hex.unwrap_or_else(|| panic!("no pin in {out:?}")).to_owned()
    }

    /// Bridge settings for this world, using the scheme it serves.
    fn config(&self) -> tv_mcp::Config {
        let mut cfg = tv_mcp::Config::new(self.url(if self.tls { "wss" } else { "ws" }));
        cfg.token = Some(self.token.clone());
        cfg.reconnect_delay = Duration::from_millis(200);
        if self.tls {
            cfg.ca_certs = tv_mcp::tls::load_ca_file(&self.cert()).unwrap();
        }
        cfg
    }
}

fn to_ws(msg: &ClientMessage) -> Message {
    match tv_proto::encode(msg, Encoding::Json) {
        Frame::Text(t) => Message::text(t),
        Frame::Binary(b) => Message::binary(b),
    }
}

#[tokio::test]
async fn bridge_works_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let world = World::start(&bin, false).await;
    let url = world.url("ws");

    // A second participant, a human named Ada, standing at spawn.
    let (ws, _) = tokio_tungstenite::connect_async(url.as_str()).await.unwrap();
    let (mut ada_tx, mut ada_rx) = ws.split();
    let hello = ClientMessage {
        seq: 1,
        body: Some(C::Hello(Hello {
            protocol_version: tv_proto::PROTOCOL_VERSION,
            kind: ClientKind::Human as i32,
            name: "Ada".into(),
            ..Default::default()
        })),
    };
    ada_tx.send(to_ws(&hello)).await.unwrap();
    let welcome = tokio::time::timeout(WAIT, ada_rx.next()).await.unwrap().unwrap().unwrap();
    let Message::Text(t) = welcome else { panic!("expected a JSON frame") };
    let msg: ServerMessage = tv_proto::decode(&Frame::Text(t.as_str().into())).unwrap();
    assert!(matches!(msg.body, Some(S::Welcome(_))), "{msg:?}");
    // Keep reading so the server never sees Ada as a slow client.
    tokio::spawn(async move { while let Some(Ok(_)) = ada_rx.next().await {} });

    let mut c = Client::start(world.config());
    let init = c.initialize().await;
    assert_eq!(init["result"]["protocolVersion"], "2025-11-25");

    let text = c.ok("world_info", json!({})).await;
    assert!(text.contains("Your role: builder"), "{text}");
    let text = c.ok("who", json!({})).await;
    assert!(text.contains("you: Scout (agent, builder)") && text.contains("Ada (human"), "{text}");
    let text = c.ok("look", json!({"radius": 20})).await;
    assert!(text.contains("Avatars within 20 m (1)") && text.contains("Ada"), "{text}");

    // Our own line comes back from the server as confirmation.
    let text = c.ok("say", json!({"text": "Hello Ada"})).await;
    assert!(text.contains("Hello Ada"), "{text}");
    let call = c.start_call("wait_for_chat", json!({"timeout_s": 10})).await;
    tokio::time::sleep(Duration::from_millis(200)).await;
    let chat = ClientMessage {
        seq: 2,
        body: Some(C::Chat(Chat { channel: ChatChannel::Local as i32, text: "hi Scout".into() })),
    };
    ada_tx.send(to_ws(&chat)).await.unwrap();
    let (text, err) = c.finish_call(call).await;
    assert!(!err && text.contains("[local] Ada: hi Scout"), "{text}");
    assert!(text.contains("Scout (you): Hello Ada"), "{text}");
    let text = c.ok("recent_chat", json!({})).await;
    assert_eq!(text, "No new chat since you last checked.");

    // The server finishes a MoveTo by snapping to the target.
    let text = c.ok("move_to", json!({"x": 3, "z": 4})).await;
    assert_eq!(text, "Arrived at (3, 0, 4) (walk).");
    let text = c.ok("move_to", json!({"x": 3, "y": 2, "z": 4, "mode": "fly"})).await;
    assert_eq!(text, "Arrived at (3, 2, 4) (fly).");
    let text = c.ok("move_to", json!({"x": 3, "y": 0, "z": 4, "mode": "fly"})).await;
    assert_eq!(text, "Arrived at (3, 0, 4) (fly).");
    // Walking from the air comes down to the ground on the way.
    let text = c.ok("move_to", json!({"x": 3, "y": 5, "z": 4, "mode": "fly"})).await;
    assert_eq!(text, "Arrived at (3, 5, 4) (fly).");
    let text = c.ok("move_to", json!({"x": 9, "z": 4})).await;
    assert_eq!(text, "Arrived at (9, 0, 4) (walk).");
    let text = c.ok("move_to", json!({"x": 9, "y": 5, "z": 4, "mode": "fly"})).await;
    assert_eq!(text, "Arrived at (9, 5, 4) (fly).");
    // Straight down: no horizontal travel at all.
    let text = c.ok("move_to", json!({"x": 9, "z": 4, "mode": "run"})).await;
    assert_eq!(text, "Arrived at (9, 0, 4) (run).");
    let text = c.ok("move_to", json!({"x": 60, "z": 4, "wait": false})).await;
    assert!(text.contains("Not waiting"), "{text}");
    tokio::time::sleep(Duration::from_millis(300)).await;
    let text = c.ok("stop", json!({})).await;
    assert!(text.starts_with("Stopped at ("), "{text}");

    let text = c
        .ok(
            "create_object",
            json!({"shape": "box", "position": [1, 0.5, 1], "color": "#ff8000", "name": "crate"}),
        )
        .await;
    assert!(text.starts_with("Created object ") && text.contains("colour #ff8000"), "{text}");
    let id: u64 = text["Created object ".len()..].split(' ').next().unwrap().parse().unwrap();
    let text = c.ok("list_objects", json!({"owner": "me"})).await;
    assert!(text.contains(&format!("object {id} \"crate\"")), "{text}");
    let text = c.ok("edit_object", json!({"id": id.to_string(), "scale": 2, "locked": true})).await;
    assert!(text.contains("size (2, 2, 2)") && text.contains("locked"), "{text}");
    let text = c.ok("delete_object", json!({"id": id})).await;
    assert_eq!(text, format!("Deleted object {id}."));
    let text = c.fails("delete_object", json!({"id": id})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");

    c.shutdown().await;
}

#[tokio::test]
async fn a_model_can_build_a_chair_sit_on_it_and_get_up_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let world = World::start(&bin, false).await;
    let mut c = Client::start(world.config());
    c.initialize().await;

    let text = c
        .ok(
            "create_object",
            json!({"shape": "box", "position": [1, 0.45, 2], "scale": [0.5, 0.1, 0.5],
                   "rotation_euler_deg": [0, 90, 0], "name": "stool", "seat": true}),
        )
        .await;
    assert!(text.contains("a free seat (sit_on)"), "{text}");
    let id: u64 = text["Created object ".len()..].split(' ').next().unwrap().parse().unwrap();
    let greeting = "function on_sit(who) say('Sit down, ' .. who.name) end\n\
                    function on_stand(who) say('Goodbye') end\n";
    let text = c.ok("set_script", json!({"id": id, "source": greeting})).await;
    assert!(text.contains("RUNNING"), "{text}");

    let text = c.ok("sit_on", json!({"id": id})).await;
    assert!(
        text.starts_with(&format!(
            "You are sitting on object {id} \"stool\" at (1, 0.5, 2), facing 90°."
        )),
        "{text}"
    );
    assert!(text.contains("It said: Sit down, Scout"), "{text}");
    let text = c.ok("look", json!({"radius": 10})).await;
    assert!(text.contains(&format!("sitting on object {id} \"stool\"")), "{text}");
    assert!(text.contains("a seat taken by you"), "{text}");

    let text = c.ok("stand_up", json!({})).await;
    assert_eq!(text, format!("You stood up from object {id} \"stool\" and stand at (1, 0.5, 2)."));
    // Sitting again and walking off stands up too.
    c.ok("sit_on", json!({"id": id})).await;
    let text = c.ok("move_to", json!({"x": 4, "z": 2})).await;
    assert_eq!(text, "Arrived at (4, 0, 2) (walk).");
    let text = c.ok("who", json!({})).await;
    assert!(!text.contains("sitting"), "{text}");
    let text = c.fails("sit_on", json!({"id": 999_999})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");
    c.ok("delete_object", json!({"id": id})).await;
    c.shutdown().await;
}

#[tokio::test]
async fn a_model_can_write_touch_and_fix_a_script_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let world = World::start(&bin, false).await;
    let mut c = Client::start(world.config());
    c.initialize().await;

    let info = c.ok("world_info", json!({})).await;
    assert!(info.contains("Scripting: on"), "{info}");
    let help = c.ok("script_help", json!({})).await;
    assert!(help.contains("on_touch(who)"), "{help}");

    let text = c
        .ok(
            "create_object",
            json!({"shape": "box", "position": [1, 0.5, 1], "name": "bell", "text": "Ring me"}),
        )
        .await;
    assert!(text.contains("floating text \"Ring me\""), "{text}");
    let id: u64 = text["Created object ".len()..].split(' ').next().unwrap().parse().unwrap();

    let source = "local rings = store.get('rings') or 0\n\
                  function on_touch(who)\n  \
                  rings = rings + 1\n  \
                  store.set('rings', rings)\n  \
                  self:set_text('Rung ' .. rings .. ' times')\n  \
                  say('Ding! Thank you, ' .. who.name)\n\
                  end\n";
    let text = c.ok("set_script", json!({"id": id, "source": source})).await;
    assert!(text.starts_with(&format!("The script of object {id} \"bell\" is RUNNING.")), "{text}");
    // The flags arrive as an update of their own.
    let mut listed = String::new();
    for _ in 0..50 {
        listed = c.ok("list_objects", json!({"owner": "me"})).await;
        if listed.contains("reacts to touch") {
            break;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    assert!(listed.contains("scripted, reacts to touch (touch_object)"), "{listed}");

    let text = c.ok("touch_object", json!({"id": id})).await;
    assert!(text.starts_with(&format!("You touched object {id} \"bell\".")), "{text}");
    assert!(text.contains("floating text \"Rung 1 times\""), "{text}");
    assert!(text.contains("It said: Ding! Thank you, Scout"), "{text}");
    let log = c.ok("recent_chat", json!({"include_events": false})).await;
    assert!(log.contains("bell (object"), "{log}");

    let text = c.ok("get_script", json!({"id": id})).await;
    assert!(text.contains("is RUNNING") && text.contains(source), "{text}");

    let broken = "function on_touch(who)\n  self:set_text('oops'\nend\n";
    let text = c.fails("set_script", json!({"id": id, "source": broken})).await;
    assert!(text.contains("FAILED and is not running. Error at line 3:"), "{text}");
    assert!(text.contains("Line 3 reads: end"), "{text}");
    let text = c.fails("touch_object", json!({"id": id})).await;
    assert!(text.contains("does not react to touch"), "{text}");

    // Fixed: the stored count carries over to the new script.
    let text = c.ok("set_script", json!({"id": id, "source": source})).await;
    assert!(text.contains("RUNNING"), "{text}");
    let mut touched = String::new();
    for _ in 0..50 {
        let (t, err) = c.call("touch_object", json!({"id": id})).await;
        if !err {
            touched = t;
            break;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    assert!(touched.contains("Rung 2 times"), "{touched}");

    let text = c.ok("remove_script", json!({"id": id})).await;
    assert!(text.starts_with(&format!("Removed the script of object {id}")), "{text}");
    let text = c.ok("get_script", json!({"id": id})).await;
    assert_eq!(text, format!("object {id} \"bell\" has no script."));
    c.ok("delete_object", json!({"id": id})).await;
    c.shutdown().await;
}

#[tokio::test]
async fn bridge_works_over_wss_with_a_ca_file_and_reconnects() {
    let Some(bin) = server_binary() else { return };
    let mut world = World::start(&bin, true).await;
    let mut c = Client::start(world.config());
    c.initialize().await;

    let text = c.ok("who", json!({})).await;
    assert!(text.contains("you: Scout (agent, builder)"), "{text}");
    let text = c.ok("say", json!({"text": "hello over TLS", "channel": "world"})).await;
    assert!(text.contains("whole world"), "{text}");
    let text = c.ok("move_to", json!({"x": 2, "z": 1})).await;
    assert_eq!(text, "Arrived at (2, 0, 1) (walk).");
    let text = c.ok("create_object", json!({"shape": "sphere", "position": [0, 1, 3]})).await;
    assert!(text.starts_with("Created object "), "{text}");
    let text = c.ok("recent_chat", json!({"include_events": false})).await;
    assert!(text.contains("Scout (you): hello over TLS"), "{text}");

    // Restart the server: the bridge reconnects over TLS by itself.
    world.stop();
    tokio::time::sleep(Duration::from_millis(300)).await;
    world.run().await;
    let mut text = String::new();
    for _ in 0..50 {
        let (t, err) = c.call("who", json!({})).await;
        if !err {
            text = t;
            break;
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    assert!(text.contains("you: Scout"), "never reconnected over TLS: {text}");
    let log = c.ok("recent_chat", json!({})).await;
    assert!(log.contains("lost the connection") && log.contains("connected to world"), "{log}");
    let text = c.ok("list_objects", json!({})).await;
    assert!(text.contains("sphere"), "objects persist across the restart: {text}");
    c.shutdown().await;
}

#[tokio::test]
async fn tls_mismatches_give_readable_errors() {
    let Some(bin) = server_binary() else { return };
    let tls = World::start(&bin, true).await;
    let plain = World::start(&bin, false).await;

    // A self-signed server without --ca-file is refused, and says what to do.
    let mut cfg = tls.config();
    cfg.ca_certs.clear();
    let mut c = Client::start(cfg);
    let pinned = format!("{}#sha256={}", tls.url("wss"), tls.pin());
    for tool in ["who", "look"] {
        let text = c.fails(tool, json!({})).await;
        assert!(text.contains("not trusted") && text.contains("--ca-file"), "{text}");
        // It names the fingerprint and the pinned URL to use once confirmed.
        assert!(text.contains(&pinned), "{text}");
    }
    c.shutdown().await;

    // The wrong CA: not trusted either.
    let other = World::start(&bin, true).await;
    let mut cfg = tls.config();
    cfg.ca_certs = tv_mcp::tls::load_ca_file(&other.cert()).unwrap();
    let mut c = Client::start(cfg);
    let text = c.fails("who", json!({})).await;
    assert!(text.contains("signed neither by a certificate in --ca-file"), "{text}");
    c.shutdown().await;

    // ws:// to the TLS port.
    let mut cfg = tls.config();
    cfg.url = tls.url("ws");
    cfg.ca_certs.clear();
    let mut c = Client::start(cfg);
    let text = c.fails("who", json!({})).await;
    assert!(text.contains("use a wss:// URL"), "{text}");
    c.shutdown().await;

    // wss:// to a plain port.
    let mut cfg = plain.config();
    cfg.url = plain.url("wss");
    let mut c = Client::start(cfg);
    let text = c.fails("who", json!({})).await;
    assert!(text.contains("try a ws:// URL"), "{text}");
    c.shutdown().await;
}

#[tokio::test]
async fn a_pinned_url_joins_a_self_signed_world_without_a_ca_file() {
    let Some(bin) = server_binary() else { return };
    let mut world = World::start(&bin, true).await;
    let other = World::start(&bin, true).await;
    let pin = world.pin();

    // The right pin: in, and back in after a restart. A CA file that would
    // not vouch for the server does not matter then.
    let mut cfg = world.config();
    cfg.url = format!("{}#sha256={pin}", world.url("wss"));
    cfg.ca_certs = tv_mcp::tls::load_ca_file(&other.cert()).unwrap();
    let mut c = Client::start(cfg);
    let text = c.ok("who", json!({})).await;
    assert!(text.contains("you: Scout (agent, builder)"), "{text}");
    world.stop();
    tokio::time::sleep(Duration::from_millis(300)).await;
    world.run().await;
    let mut text = String::new();
    for _ in 0..50 {
        let (t, err) = c.call("who", json!({})).await;
        if !err {
            text = t;
            break;
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    assert!(text.contains("you: Scout"), "never reconnected with the pin: {text}");
    c.shutdown().await;

    // Another world's pin: refused, naming both fingerprints.
    let mut cfg = world.config();
    cfg.ca_certs.clear();
    cfg.url = format!("{}#sha256={}", world.url("wss"), other.pin());
    let mut c = Client::start(cfg);
    let text = c.fails("who", json!({})).await;
    assert!(text.contains("does not match the pin"), "{text}");
    assert!(text.contains(&pin) && text.contains(&other.pin()), "{text}");
    c.shutdown().await;

    // Upper case and colons are read too.
    let colons =
        pin.as_bytes().chunks(2).map(|c| std::str::from_utf8(c).unwrap()).collect::<Vec<_>>();
    let mut cfg = world.config();
    cfg.ca_certs.clear();
    cfg.url = format!("{}#SHA256={}", world.url("wss"), colons.join(":").to_uppercase());
    let mut c = Client::start(cfg);
    let text = c.ok("who", json!({})).await;
    assert!(text.contains("you: Scout"), "{text}");
    c.shutdown().await;
}

#[test]
fn bad_pins_are_start_up_errors() {
    let plain_with_pin = format!("ws://127.0.0.1:1/ws#sha256={}", "ab".repeat(32));
    for (url, want) in [
        ("wss://127.0.0.1:1/ws#sha256=1234", "64 hex digits"),
        (plain_with_pin.as_str(), "only applies to wss://"),
        ("wss://127.0.0.1:1/ws#top", "#sha256="),
    ] {
        let out = Command::new(env!("CARGO_BIN_EXE_tv-mcp"))
            .args(["--url", url])
            .stdin(Stdio::null())
            .output()
            .unwrap();
        assert_eq!(out.status.code(), Some(2), "{url}");
        let err = String::from_utf8_lossy(&out.stderr);
        assert!(err.contains(want), "{url}: wanted {want:?} in {err}");
    }
}

#[test]
fn ca_file_start_up_errors() {
    let dir = tempfile::tempdir().unwrap();
    let not_pem = dir.path().join("not.pem");
    std::fs::write(&not_pem, "hello").unwrap();
    let missing = dir.path().join("missing.pem");
    let cases: [(&[&str], &str); 3] = [
        (
            &["--url", "ws://127.0.0.1:1/ws", "--ca-file", not_pem.to_str().unwrap()],
            "only applies to a wss:// URL",
        ),
        (
            &["--url", "wss://127.0.0.1:1/ws", "--ca-file", missing.to_str().unwrap()],
            "cannot read CA file",
        ),
        (
            &["--url", "wss://127.0.0.1:1/ws", "--ca-file", not_pem.to_str().unwrap()],
            "holds no PEM certificates",
        ),
    ];
    for (args, want) in cases {
        let out = Command::new(env!("CARGO_BIN_EXE_tv-mcp"))
            .args(args)
            .stdin(Stdio::null())
            .output()
            .unwrap();
        assert_eq!(out.status.code(), Some(2), "{args:?}");
        assert!(out.stdout.is_empty(), "{args:?}: nothing on stdout");
        let err = String::from_utf8_lossy(&out.stderr);
        assert!(err.contains(want), "{args:?}: wanted {want:?} in {err}");
    }
    // The environment variable is checked the same way.
    let out = Command::new(env!("CARGO_BIN_EXE_tv-mcp"))
        .args(["--url", "ws://127.0.0.1:1/ws"])
        .env("TINYVERSE_CA_FILE", &not_pem)
        .stdin(Stdio::null())
        .output()
        .unwrap();
    assert_eq!(out.status.code(), Some(2));
    assert!(String::from_utf8_lossy(&out.stderr).contains("TINYVERSE_CA_FILE"));
}

#[tokio::test]
async fn a_model_can_take_place_rename_and_delete_inventory_items_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let world = World::start(&bin, false).await;
    let mut c = Client::start(world.config());
    c.initialize().await;

    let text = c
        .ok("create_object", json!({"shape": "box", "position": [1, 0.5, 2], "name": "crate"}))
        .await;
    let id: u64 = text["Created object ".len()..].split(' ').next().unwrap().parse().unwrap();
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("empty"), "{text}");

    let text = c.ok("inventory_take", json!({"id": id})).await;
    assert!(text.starts_with(&format!("Took object {id} into your inventory as item ")), "{text}");
    let tail = text.split("as item ").nth(1).unwrap();
    let item: u64 = tail.split(' ').next().unwrap().parse().unwrap();
    let look = c.ok("list_objects", json!({"owner": "me"})).await;
    assert!(!look.contains(&format!("object {id} ")), "{look}");
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains(&format!("item {item} \"crate\": 1 object, made by you")), "{text}");

    let text = c.ok("inventory_rename", json!({"item_id": item, "name": "old crate"})).await;
    assert_eq!(text, format!("Renamed item {item} to \"old crate\"."));
    let text = c.ok("inventory_place", json!({"item_id": item, "position": [4, 0.5, 4]})).await;
    assert!(text.contains(&format!("Placed item {item} \"old crate\" at (4, 0.5, 4)")), "{text}");
    assert!(text.contains("created object "), "{text}");
    // Placing twice works: the item stays.
    c.ok("inventory_place", json!({"item_id": item, "position": [6, 0.5, 4]})).await;

    // Flags: the creator sets them and is not bound by them; giving to oneself is refused.
    let text = c.ok("inventory_list", json!({})).await;
    assert!(
        text.contains("you are the creator") && text.contains("copy yes, transfer yes"),
        "{text}"
    );
    let text = c
        .ok(
            "inventory_set_flags",
            json!({"item_id": item, "copy": false, "transfer": false, "modify": false}),
        )
        .await;
    assert_eq!(text, format!("Set the flags of item {item}: copy no, transfer no, modify no."));
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("copy no, transfer no, modify no"), "{text}");
    let who = c.ok("who", json!({})).await;
    let me: u64 = who
        .split("avatar ")
        .nth(1)
        .unwrap()
        .split(|ch: char| !ch.is_ascii_digit())
        .next()
        .unwrap()
        .parse()
        .unwrap();
    let text = c.fails("inventory_give", json!({"item_id": item, "avatar_id": me})).await;
    assert!(text.contains("ERROR_CODE_INVALID_ARGUMENT"), "{text}");
    let text = c.fails("inventory_give", json!({"item_id": item, "avatar_id": 999_999})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");
    c.ok(
        "inventory_set_flags",
        json!({"item_id": item, "copy": true, "transfer": true, "modify": true}),
    )
    .await;

    // Wearing: wear, list, fit, a worn item cannot be placed, take off.
    let text = c.ok("inventory_wear", json!({"item_id": item, "point": "head"})).await;
    assert!(text.starts_with(&format!("Now wearing item {item} at head.")), "{text}");
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("worn at head, fit: position (0, 0, 0)"), "{text}");
    let text = c.fails("inventory_wear", json!({"item_id": item, "point": "back"})).await;
    assert!(text.contains("ERROR_CODE_INVALID_ARGUMENT"), "{text}");
    let fit = json!({
        "item_id": item,
        "position": [0, 0.25, 0],
        "rotation": {"x": 0, "y": 90, "z": 0},
        "scale": [2, 2, 2]
    });
    let text = c.ok("inventory_fit", fit).await;
    assert_eq!(text, format!("Fitted item {item}. The fit is kept with the item."));
    let text = c.ok("inventory_list", json!({})).await;
    assert!(
        text.contains(
            "worn at head, fit: position (0, 0.25, 0), rotation (0, 90, 0)°, scale (2, 2, 2)"
        ),
        "{text}"
    );
    let text = c
        .fails(
            "inventory_fit",
            json!({"item_id": item, "position": [5, 0, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1]}),
        )
        .await;
    assert!(text.contains("ERROR_CODE_INVALID_ARGUMENT"), "{text}");
    let text = c.fails("inventory_give", json!({"item_id": item, "avatar_id": 999_999})).await;
    assert!(text.contains("take it off first"), "{text}");
    let text = c.ok("inventory_take_off", json!({"item_id": item})).await;
    assert_eq!(text, format!("Took off item {item}. It stays in your inventory."));
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("; not worn"), "{text}");
    let text = c.fails("inventory_take_off", json!({"item_id": item})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");

    // Scripts on items: set, read, switch, refused while worn, remove.
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.ends_with("; no script"), "{text}");
    let src = "function on_wear() end";
    c.ok("inventory_script_set", json!({"item_id": item, "source": src})).await;
    let text = c.ok("inventory_script_get", json!({"item_id": item})).await;
    assert!(text.contains(src), "{text}");
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("; has script, runs while worn"), "{text}");
    c.ok("inventory_run_while_worn_set", json!({"item_id": item, "run_while_worn": false})).await;
    let text = c.ok("inventory_list", json!({})).await;
    assert!(text.contains("; has script, does not run while worn"), "{text}");
    c.ok("inventory_wear", json!({"item_id": item, "point": "head"})).await;
    let text = c.fails("inventory_script_set", json!({"item_id": item, "source": ""})).await;
    assert!(text.contains("take it off first"), "{text}");
    c.ok("inventory_take_off", json!({"item_id": item})).await;
    let text = c.ok("inventory_script_set", json!({"item_id": item, "source": ""})).await;
    assert!(text.starts_with("Removed the script"), "{text}");
    let text = c.ok("inventory_script_get", json!({"item_id": item})).await;
    assert_eq!(text, format!("Item {item} has no script."));

    let text = c.fails("inventory_take", json!({"id": 999_999})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");
    let text = c.ok("inventory_delete", json!({"item_id": item})).await;
    assert!(text.starts_with(&format!("Deleted item {item}")), "{text}");
    let text = c.fails("inventory_place", json!({"item_id": item, "position": [0, 0, 0]})).await;
    assert!(text.contains("ERROR_CODE_NOT_FOUND"), "{text}");
    c.shutdown().await;
}
