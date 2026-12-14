//! `smoke` and the TLS failure cases against the real `tinyverse-server`
//! binary, if it has been built into the same cargo target directory
//! (`cargo build -p tv-server`). The server is not a Cargo dependency of this
//! crate, so the tests skip with a message when the binary is missing.

mod common;

use std::{
    io::{BufRead, BufReader},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    sync::mpsc,
    time::{Duration, Instant},
};

use tv_cli::{
    Client, ClientError, ClientOptions,
    cli::{EXIT_CONNECT, EXIT_FAILED, EXIT_OK},
    smoke::{self, CHECKS, Outcome, SmokeOptions},
    tls::load_ca_file,
};

/// `target/<profile>/tinyverse-server`, next to `target/<profile>/deps/<this test>`.
fn server_binary() -> Option<PathBuf> {
    let exe = std::env::current_exe().ok()?;
    let profile_dir = exe.parent()?.parent()?;
    let bin = profile_dir.join(format!("tinyverse-server{}", std::env::consts::EXE_SUFFIX));
    if bin.is_file() {
        Some(bin)
    } else {
        eprintln!(
            "SKIPPED: tinyverse-server is not built in {}; run `cargo build -p tv-server` \
             first to check tv-cli against the real server",
            profile_dir.display()
        );
        None
    }
}

/// A fresh, exclusively created scratch directory (`mkdir` fails rather than
/// reusing an existing one), removed when dropped.
fn fixture_dir() -> tempfile::TempDir {
    tempfile::Builder::new().prefix("tv-cli-real-").tempdir().expect("create the fixture dir")
}

/// A running server on a fresh world. Dropping it stops the server with
/// SIGTERM (then SIGKILL as a fallback) and removes the world, even when the
/// test panics.
struct Server {
    child: Child,
    /// Declared after `child` and dropped after `Drop::drop` has stopped the
    /// server, so the directory outlives the process that uses it.
    dir: tempfile::TempDir,
    world: PathBuf,
    url: String,
}

impl Server {
    /// Initialises a world in a temp directory (with a self-signed
    /// certificate when `tls`) and runs it on a free local port.
    fn start(bin: &Path, tls: bool) -> Server {
        Server::start_with(bin, tls, &[])
    }

    /// [`Server::start`] with extra arguments for `run`.
    fn start_with(bin: &Path, tls: bool, run_args: &[&str]) -> Server {
        let dir = fixture_dir();
        let world = dir.path().join("world");
        let ok = |args: &[&std::ffi::OsStr]| {
            let out = Command::new(bin).args(args).output().unwrap();
            assert!(out.status.success(), "{args:?}: {}", String::from_utf8_lossy(&out.stderr));
        };
        ok(&["init".as_ref(), world.as_os_str()]);
        if tls {
            ok(&["tls".as_ref(), "self-signed".as_ref(), world.as_os_str()]);
        }
        let child = Command::new(bin)
            .arg("run")
            .arg(&world)
            .args(["--bind", "127.0.0.1", "--port", "0"])
            .args(run_args)
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .unwrap();
        // From here a panic drops `server`, which stops the child and then
        // removes the directory.
        let mut server = Server { child, dir, world, url: String::new() };
        // stdout announces `listening on ws[s]://...`; keep draining it after
        // that so the server never writes into a closed pipe.
        let stdout = server.child.stdout.take().unwrap();
        let (tx, rx) = mpsc::channel();
        std::thread::spawn(move || {
            for line in BufReader::new(stdout).lines().map_while(Result::ok) {
                if let Some(url) = line.strip_prefix("listening on ") {
                    let _ = tx.send(url.to_string());
                }
            }
        });
        server.url = rx
            .recv_timeout(Duration::from_secs(20))
            .expect("the server did not report its address");
        let scheme = if tls { "wss://" } else { "ws://" };
        assert!(server.url.starts_with(scheme), "{tls} world listens on {}", server.url);
        server
    }

    fn cert(&self) -> PathBuf {
        self.world.join("cert.pem")
    }

    /// The certificate's pin, from `tinyverse-server tls fingerprint`.
    fn pin(&self, bin: &Path) -> String {
        let out = Command::new(bin).args(["tls", "fingerprint"]).arg(&self.world).output().unwrap();
        let out = String::from_utf8(out.stdout).unwrap();
        let hex = out.lines().find_map(|l| l.strip_prefix("tls certificate sha256="));
        hex.unwrap_or_else(|| panic!("no pin in {out:?}")).to_owned()
    }

    /// A fresh invite link from `tinyverse-server invite create`, as a
    /// guest would be sent it.
    fn invite_link(&self, bin: &Path) -> String {
        let out = Command::new(bin)
            .args(["invite", "create"])
            .arg(&self.world)
            .args(["--address", self.addr(), "--role", "visitor", "--json"])
            .output()
            .unwrap();
        assert!(out.status.success(), "{}", String::from_utf8_lossy(&out.stderr));
        let json: serde_json::Value = serde_json::from_slice(&out.stdout).unwrap();
        json["link"].as_str().unwrap().to_owned()
    }

    fn owner_token(&self) -> String {
        std::fs::read_to_string(self.world.join("owner.token")).unwrap().trim().into()
    }

    /// host:port of the server.
    fn addr(&self) -> &str {
        let rest = self.url.split_once("://").unwrap().1;
        rest.split('/').next().unwrap()
    }
}

impl Drop for Server {
    fn drop(&mut self) {
        let pid = self.child.id().to_string();
        let _ = Command::new("kill").args(["-TERM", &pid]).status();
        let deadline = Instant::now() + Duration::from_secs(10);
        loop {
            match self.child.try_wait() {
                Ok(Some(_)) => break,
                Ok(None) if Instant::now() < deadline => {
                    std::thread::sleep(Duration::from_millis(50))
                }
                _ => {
                    let _ = self.child.kill();
                    let _ = self.child.wait();
                    break;
                }
            }
        }
        // `self.dir` (a TempDir) removes the directory after this returns.
    }
}

async fn smoke_all_pass(server: &Server, ca: Option<&Path>) {
    let mut opts = SmokeOptions::new(&server.url);
    opts.owner_token = Some(server.owner_token());
    if let Some(ca) = ca {
        opts.ca_certs = load_ca_file(ca).unwrap();
    }
    let mut out = Vec::new();
    let report = smoke::run(opts, &mut out).await;
    let out = String::from_utf8(out).unwrap();
    println!("{out}");
    for name in CHECKS.iter().filter(|n| **n != "invite") {
        assert!(report.passed(name), "{name} did not pass against {}:\n{out}", server.url);
    }
    assert_eq!(report.exit_code(), EXIT_OK);
}

/// The reason a library connection fails, for checking the message.
async fn connect_error(url: &str, ca: Option<&Path>) -> String {
    let mut o = ClientOptions::new(url);
    o.name = "tls-probe".into();
    if let Some(ca) = ca {
        o.ca_certs = load_ca_file(ca).unwrap();
    }
    match Client::connect(o).await {
        Ok(_) => panic!("{url} should not have connected"),
        Err(e @ ClientError::Connect { .. }) => e.to_string(),
        Err(e) => panic!("{url}: expected a connect error, got {e:?}"),
    }
}

#[tokio::test]
async fn smoke_passes_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, false);
    smoke_all_pass(&server, None).await;
}

#[tokio::test]
async fn smoke_skips_the_scripting_checks_when_scripting_is_off() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start_with(&bin, false, &["--no-scripts"]);
    let mut opts = SmokeOptions::new(&server.url);
    opts.owner_token = Some(server.owner_token());
    let mut out = Vec::new();
    let report = smoke::run(opts, &mut out).await;
    let out = String::from_utf8(out).unwrap();
    println!("{out}");
    for name in CHECKS {
        if *name == "invite" {
            assert!(matches!(report.outcome(name), Some(Outcome::Skip(_))), "{out}");
        } else if name.starts_with("script-") || *name == "touch" {
            let Some(Outcome::Skip(why)) = report.outcome(name) else {
                panic!("{name} should be skipped:\n{out}")
            };
            assert!(why.contains("scripting is switched off"), "{name}: {why}");
        } else {
            assert!(report.passed(name), "{name} did not pass:\n{out}");
        }
    }
    // ScriptSet was tried once and refused as it should be.
    assert!(out.contains("refused with SCRIPT as it should be"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK);
    // The object made for the refused ScriptSet was cleaned up.
    let (code, look) = common::run_cli(&["--url", &server.url, "look", "--radius", "100"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(!look.contains("smoke-script-"), "{look}");
}

#[tokio::test]
async fn the_script_commands_work_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, false);
    let url = server.url.as_str();
    let dir = server.dir.path().to_path_buf();
    let token = dir.join("owner.token");
    std::fs::write(&token, server.owner_token()).unwrap();
    let tok = token.to_str().unwrap();
    let base = ["--url", url, "--token-file", tok];
    let cli = |args: &[&str]| {
        let argv: Vec<String> = base.iter().chain(args).map(|s| s.to_string()).collect();
        async move {
            let argv: Vec<&str> = argv.iter().map(String::as_str).collect();
            common::run_cli_err(&argv).await
        }
    };

    let (code, out, _) =
        cli(&["create", "--pos", "1,0.5,1", "--object-name", "bell", "--text", "Ring me"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(out.contains("\"bell\"") && out.contains("text \"Ring me\""), "{out}");
    let id: String = out.split_whitespace().nth(1).unwrap().to_string();

    let good = dir.join("bell.lua");
    std::fs::write(&good, "function on_touch(who)\n  self:set_text('rung by ' .. who.name)\nend\n")
        .unwrap();
    let (code, out, _) = cli(&["script", "set", &id, good.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert_eq!(out.trim(), format!("script of object {id}: running"));

    let (code, out, _) = cli(&["touch", &id]).await;
    assert_eq!(code, EXIT_OK);
    assert_eq!(out.trim(), format!("touched object {id}"));

    let (code, out, err) = cli(&["script", "get", &id]).await;
    assert_eq!(code, EXIT_OK);
    assert_eq!(out, std::fs::read_to_string(&good).unwrap(), "the source exactly");
    assert!(err.contains("running"), "{err}");

    let bad = dir.join("bad.lua");
    std::fs::write(&bad, "function on_touch(who)\n  if then\nend\n").unwrap();
    let (code, out, _) = cli(&["script", "set", &id, bad.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_FAILED, "{out}");
    assert!(out.contains("failed at line 2: unexpected symbol near 'then'"), "{out}");
    assert!(out.contains("  2 |   if then"), "{out}");
    let (code, _, _) = cli(&["touch", &id]).await;
    assert_eq!(code, EXIT_FAILED, "a failed script does not react to touch");

    let (code, out, _) = cli(&["script", "remove", &id]).await;
    assert_eq!(code, EXIT_OK);
    assert_eq!(out.trim(), format!("removed the script of object {id}"));
    let (code, out, err) = cli(&["script", "get", &id]).await;
    assert_eq!((code, out.as_str()), (EXIT_OK, ""));
    assert!(err.contains("none"), "{err}");
    let (code, out, _) = cli(&["look", "--radius", "50"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(out.contains("text \"rung by") && !out.contains("scripted"), "{out}");
    assert_eq!(cli(&["delete", &id]).await.0, EXIT_OK);
    assert_eq!(cli(&["script", "get", &id]).await.0, EXIT_FAILED, "no such object");
}

#[tokio::test]
async fn the_asset_commands_work_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, false);
    let url = server.url.as_str();
    let dir = server.dir.path().to_path_buf();
    let token = dir.join("owner.token");
    std::fs::write(&token, server.owner_token()).unwrap();
    let tok = token.to_str().unwrap();
    let base = ["--url", url, "--token-file", tok];
    let cli = |args: &[&str]| {
        let argv: Vec<String> = base.iter().chain(args).map(|s| s.to_string()).collect();
        async move {
            let argv: Vec<&str> = argv.iter().map(String::as_str).collect();
            common::run_cli_err(&argv).await
        }
    };

    // A PNG header of 4 by 2 pixels and a few more bytes: the server reads only the header.
    let mut png = b"\x89PNG\r\n\x1a\n".to_vec();
    png.extend_from_slice(&13u32.to_be_bytes());
    png.extend_from_slice(b"IHDR");
    png.extend_from_slice(&4u32.to_be_bytes());
    png.extend_from_slice(&2u32.to_be_bytes());
    png.extend_from_slice(&[8, 6, 0, 0, 0, 1, 2, 3, 4]);
    let src = dir.join("tile.png");
    std::fs::write(&src, &png).unwrap();

    let (code, out, _) = cli(&["asset", "put", "tile", src.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert_eq!(out.trim(), format!("stored the asset tile ({} bytes)", png.len()));

    let back = dir.join("back.png");
    let (code, out, _) = cli(&["asset", "get", "tile", back.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert_eq!(
        out.trim(),
        format!("wrote the asset tile ({} bytes) to {}", png.len(), back.display())
    );
    assert_eq!(std::fs::read(&back).unwrap(), png, "the same bytes come back");

    let missing = dir.join("missing.png");
    let (code, out, err) = cli(&["asset", "get", "nothing", missing.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_FAILED, "{out}{err}");
    assert!(!missing.exists(), "nothing is written for an unknown asset");

    let (code, out, err) =
        cli(&["asset", "put", "tile2", dir.join("absent.png").to_str().unwrap()]).await;
    assert_eq!(code, EXIT_FAILED, "{out}{err}");
    assert!(format!("{out}{err}").contains("cannot read"), "{out}{err}");

    let junk = dir.join("junk.png");
    std::fs::write(&junk, b"not an image").unwrap();
    let (code, out, err) = cli(&["asset", "put", "junk", junk.to_str().unwrap()]).await;
    assert_eq!(code, EXIT_FAILED, "{out}{err}");
}

#[tokio::test]
async fn the_sit_commands_work_against_the_real_server() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, false);
    let url = server.url.as_str();
    let cli = |args: &[&str]| {
        let argv: Vec<String> = ["--url", url].iter().chain(args).map(|s| s.to_string()).collect();
        async move {
            let argv: Vec<&str> = argv.iter().map(String::as_str).collect();
            common::run_cli_err(&argv).await
        }
    };
    let (code, out, _) = cli(&[
        "create",
        "--pos",
        "1,0.45,2",
        "--scale",
        "0.5,0.1,0.5",
        "--rot",
        "0,180,0",
        "--object-name",
        "chair",
        "--seat",
    ])
    .await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert!(out.contains(" seat owner"), "{out}");
    let id: String = out.split_whitespace().nth(1).unwrap().to_string();

    // One sits and stays a while; meanwhile the others see it and cannot sit.
    let sitting = cli(&["--name", "sitter", "sit", &id, "--hold", "3"]);
    let looking = async {
        tokio::time::sleep(Duration::from_millis(1500)).await;
        let look = cli(&["look", "--radius", "20"]).await;
        let taken = cli(&["sit", &id]).await;
        (look, taken)
    };
    let ((code, out, err), ((look_code, look, _), (taken_code, _, taken_err))) =
        tokio::join!(sitting, looking);
    assert_eq!(code, EXIT_OK, "{err}");
    assert_eq!(out.trim(), format!("sitting on object {id} at (1.00, 0.50, 2.00) facing yaw 180"));
    assert_eq!(look_code, EXIT_OK);
    assert!(look.contains(&format!("id {id}, a seat taken by sitter")), "{look}");
    assert!(look.contains(&format!("sitting on object {id}")), "{look}");
    assert_eq!(taken_code, EXIT_FAILED);
    assert!(taken_err.contains("taken by sitter"), "{taken_err}");

    // Leaving freed it.
    let (code, out, _) = cli(&["sit", &id]).await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert_eq!(cli(&["stand"]).await.1.trim(), "standing");
    let (code, out, _) = cli(&["update", &id, "--seat", "false"]).await;
    assert_eq!(code, EXIT_OK);
    assert!(!out.contains(" seat "), "{out}");
    let (code, _, err) = cli(&["sit", &id]).await;
    assert_eq!(code, EXIT_FAILED);
    assert!(err.contains("not a seat"), "{err}");
}

#[tokio::test]
async fn smoke_passes_over_wss_with_a_ca_file() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, true);
    smoke_all_pass(&server, Some(&server.cert())).await;

    // The CLI too, in both encodings.
    let cert = server.cert();
    for json in [false, true] {
        let mut args = vec!["--url", &server.url, "--ca-file", cert.to_str().unwrap()];
        if json {
            args.push("--json");
        }
        args.extend(["say", "hello over tls"]);
        let (code, out) = common::run_cli(&args).await;
        assert_eq!(code, EXIT_OK, "{args:?}");
        assert!(out.contains("hello over tls"), "{out}");
    }
}

#[tokio::test]
async fn a_pinned_url_joins_a_self_signed_world_without_a_ca_file() {
    let Some(bin) = server_binary() else { return };
    let tls = Server::start(&bin, true);
    let other = Server::start(&bin, true);
    let pinned = format!("{}#sha256={}", tls.url, tls.pin(&bin));

    // The whole smoke run, pinned and nothing else.
    let mut opts = SmokeOptions::new(&pinned);
    opts.owner_token = Some(tls.owner_token());
    let mut out = Vec::new();
    let report = smoke::run(opts, &mut out).await;
    assert_eq!(report.exit_code(), EXIT_OK, "{}", String::from_utf8_lossy(&out));

    // The real binary, with a CA file that would not vouch for the server:
    // the pin decides.
    let other_cert = other.cert();
    let out = Command::new(env!("CARGO_BIN_EXE_tv-cli"))
        .args(["--url", &pinned, "--ca-file", other_cert.to_str().unwrap(), "say", "pinned hi"])
        .output()
        .unwrap();
    assert_eq!(out.status.code(), Some(EXIT_OK), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(String::from_utf8_lossy(&out.stdout).contains("pinned hi"));

    // Another world's pin: refused with exit 2, naming both fingerprints.
    let wrong = format!("{}#sha256={}", tls.url, other.pin(&bin));
    let why = connect_error(&wrong, None).await;
    assert!(why.contains("does not match the pin"), "{why}");
    assert!(why.contains(&tls.pin(&bin)) && why.contains(&other.pin(&bin)), "{why}");
    let out = Command::new(env!("CARGO_BIN_EXE_tv-cli"))
        .args(["--url", &wrong, "say", "x"])
        .output()
        .unwrap();
    assert_eq!(out.status.code(), Some(EXIT_CONNECT));
    assert!(String::from_utf8_lossy(&out.stderr).contains("does not match the pin"));

    // Malformed pins and pins on ws:// are refused before connecting.
    for (url, want) in [
        (format!("{}#sha256=12", tls.url), "64 hex digits"),
        (format!("ws://{}/ws#sha256={}", tls.addr(), tls.pin(&bin)), "only applies to wss://"),
        (format!("{}#other", tls.url), "#sha256="),
    ] {
        let why = connect_error(&url, None).await;
        assert!(why.contains(want), "{url}: {why}");
    }
}

#[tokio::test]
async fn tls_mismatches_fail_readably_with_exit_2() {
    let Some(bin) = server_binary() else { return };
    let tls = Server::start(&bin, true);
    let plain = Server::start(&bin, false);

    // Self-signed server, no --ca-file: refused, naming the fingerprint and
    // the pinned URL to use once the host confirms it.
    let why = connect_error(&tls.url, None).await;
    assert!(why.contains("not trusted") && why.contains("--ca-file"), "{why}");
    assert!(why.contains(&format!("{}#sha256={}", tls.url, tls.pin(&bin))), "{why}");
    assert_eq!(common::run_cli(&["--url", &tls.url, "say", "x"]).await.0, EXIT_CONNECT);

    // ws:// to the TLS port.
    let url = format!("ws://{}/ws", tls.addr());
    let why = connect_error(&url, None).await;
    assert!(why.contains("use wss://"), "{why}");
    assert_eq!(common::run_cli(&["--url", &url, "say", "x"]).await.0, EXIT_CONNECT);

    // wss:// to the plain port, with and without a CA file.
    let url = format!("wss://{}/ws", plain.addr());
    for ca in [None, Some(tls.cert())] {
        let why = connect_error(&url, ca.as_deref()).await;
        assert!(why.contains("TLS handshake failed") && why.contains("try ws://"), "{why}");
    }
    assert_eq!(common::run_cli(&["--url", &url, "say", "x"]).await.0, EXIT_CONNECT);

    // A CA file that did not sign the server's certificate.
    let other = Server::start(&bin, true);
    let why = connect_error(&tls.url, Some(&other.cert())).await;
    assert!(why.contains("signed neither by a certificate in --ca-file"), "{why}");
}

/// Distinct names under simultaneous setup, and removal on drop.
#[test]
fn fixture_dirs_are_distinct_under_parallel_setup_and_removed_on_drop() {
    const THREADS: usize = 16;
    let barrier = std::sync::Arc::new(std::sync::Barrier::new(THREADS));
    let handles: Vec<_> = (0..THREADS)
        .map(|_| {
            let barrier = barrier.clone();
            std::thread::spawn(move || {
                barrier.wait();
                (0..50).map(|_| fixture_dir()).collect::<Vec<_>>()
            })
        })
        .collect();
    let dirs: Vec<_> = handles.into_iter().flat_map(|h| h.join().unwrap()).collect();
    let paths: Vec<PathBuf> = dirs.iter().map(|d| d.path().to_path_buf()).collect();
    let unique: std::collections::HashSet<_> = paths.iter().collect();
    assert_eq!(unique.len(), THREADS * 50, "fixture directories collided");
    assert!(paths.iter().all(|p| p.is_dir()));
    drop(dirs);
    assert!(paths.iter().all(|p| !p.exists()), "directories survived their owners");
}

/// The same with real servers: each keeps its own world, and the directory
/// goes only after the server has exited.
#[test]
fn simultaneous_servers_use_distinct_worlds_and_clean_up() {
    let Some(bin) = server_binary() else { return };
    let barrier = std::sync::Arc::new(std::sync::Barrier::new(4));
    let handles: Vec<_> = (0..4)
        .map(|_| {
            let (bin, barrier) = (bin.clone(), barrier.clone());
            std::thread::spawn(move || {
                barrier.wait();
                let server = Server::start(&bin, false);
                assert!(server.world.join("owner.token").is_file());
                let dir = server.dir.path().to_path_buf();
                drop(server);
                assert!(!dir.exists(), "{} survived its server", dir.display());
                dir
            })
        })
        .collect();
    let results: Vec<_> = handles.into_iter().map(|h| h.join().unwrap()).collect();
    let dirs: std::collections::HashSet<_> = results.iter().collect();
    assert_eq!(dirs.len(), 4);
}

#[tokio::test]
async fn smoke_invite_check_redeems_a_link_and_refuses_it_a_second_time() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, true);
    let link = server.invite_link(&bin);
    assert!(link.contains("#sha256=") && link.contains("&invite=tvinv_"), "{link}");

    // The whole run through the library, the host's owner token included.
    let mut opts = SmokeOptions::new(format!("{}#sha256={}", server.url, server.pin(&bin)));
    opts.owner_token = Some(server.owner_token());
    opts.invite_link = Some(tv_cli::link::parse(&link).unwrap());
    let mut out = Vec::new();
    let report = smoke::run(opts, &mut out).await;
    let out = String::from_utf8(out).unwrap();
    println!("{out}");
    for name in CHECKS {
        assert!(report.passed(name), "{name} did not pass:\n{out}");
    }
    assert!(out.contains("INVALID_TOKEN"), "{out}");
    assert_eq!(report.exit_code(), EXIT_OK);

    // The same link is spent now: the check fails on the first step.
    let mut opts = SmokeOptions::new(&server.url);
    opts.ca_certs = load_ca_file(&server.cert()).unwrap();
    opts.invite_link = Some(tv_cli::link::parse(&link).unwrap());
    let mut out = Vec::new();
    let report = smoke::run(opts, &mut out).await;
    let out = String::from_utf8(out).unwrap();
    assert!(
        matches!(report.outcome("invite"), Some(Outcome::Fail(m)) if m.contains("redeeming")),
        "{out}"
    );

    // Through the command line: --invite-url, only the invite check.
    let fresh = server.invite_link(&bin);
    let skips: Vec<&str> =
        CHECKS.iter().copied().filter(|n| !["join", "invite"].contains(n)).collect();
    let cert = server.cert();
    let mut args = vec![
        "--url",
        &server.url,
        "--ca-file",
        cert.to_str().unwrap(),
        "smoke",
        "--invite-url",
        &fresh,
    ];
    for s in &skips {
        args.extend(["--skip", s]);
    }
    let (code, out) = common::run_cli(&args).await;
    assert_eq!(code, EXIT_OK, "{out}");
    assert!(out.contains("PASS  invite"), "{out}");
}

#[tokio::test]
async fn joining_by_an_invite_link_prints_a_session_token_that_rejoins() {
    let Some(bin) = server_binary() else { return };
    let server = Server::start(&bin, true);
    let link = server.invite_link(&bin);
    let dir = fixture_dir();
    let saved = dir.path().join("session.token");
    let tv =
        |args: &[&str]| Command::new(env!("CARGO_BIN_EXE_tv-cli")).args(args).output().unwrap();

    // The link alone is enough: no --ca-file, the pin decides.
    let out = tv(&[
        "--url",
        &link,
        "--name",
        "Guest",
        "--save-token",
        saved.to_str().unwrap(),
        "say",
        "hi by invite",
    ]);
    let (stdout, stderr) =
        (String::from_utf8_lossy(&out.stdout), String::from_utf8_lossy(&out.stderr));
    assert_eq!(out.status.code(), Some(EXIT_OK), "{stderr}");
    assert!(stdout.contains("hi by invite"), "{stdout}");
    let token =
        stderr.lines().find_map(|l| l.strip_prefix("session token: ")).expect(&stderr).to_owned();
    assert!(!token.is_empty() && !token.starts_with("tvinv_"), "{token}");
    assert_eq!(std::fs::read_to_string(&saved).unwrap().trim(), token);
    {
        use std::os::unix::fs::PermissionsExt;
        assert_eq!(std::fs::metadata(&saved).unwrap().permissions().mode() & 0o777, 0o600);
    }

    // The printed token rejoins as the same user, and prints nothing new.
    let pinned = link.split('&').next().unwrap();
    let out = tv(&["--url", pinned, "--token", &token, "look"]);
    assert_eq!(out.status.code(), Some(EXIT_OK), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(!String::from_utf8_lossy(&out.stderr).contains("session token"));
    let out = tv(&["--url", pinned, "--token-file", saved.to_str().unwrap(), "say", "back again"]);
    assert_eq!(out.status.code(), Some(EXIT_OK), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(
        String::from_utf8_lossy(&out.stdout).contains("Guest"),
        "{}",
        String::from_utf8_lossy(&out.stdout)
    );

    // The invite is spent: refused with exit 2 and the server's words.
    let out = tv(&["--url", &link, "say", "again"]);
    assert_eq!(out.status.code(), Some(EXIT_CONNECT));
    let stderr = String::from_utf8_lossy(&out.stderr);
    assert!(stderr.contains("INVALID_TOKEN") && stderr.contains("used or has expired"), "{stderr}");

    // A token given too wins over the invite: a fresh invite stays unspent.
    let fresh = server.invite_link(&bin);
    let out = tv(&["--url", &fresh, "--token", &token, "look"]);
    assert_eq!(out.status.code(), Some(EXIT_OK), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(!String::from_utf8_lossy(&out.stderr).contains("session token"));
    let out = tv(&["--url", &fresh, "look"]);
    assert_eq!(out.status.code(), Some(EXIT_OK), "{}", String::from_utf8_lossy(&out.stderr));

    // Refused before connecting.
    let no_pin = fresh.split_once('&').unwrap().1;
    let out = tv(&["--url", &format!("{}#{no_pin}", server.url), "look"]);
    assert!(String::from_utf8_lossy(&out.stderr).contains("must include the #sha256= fingerprint"));
    assert_eq!(out.status.code(), Some(EXIT_FAILED));
    let out = tv(&["--url", &format!("{link}&x=1"), "look"]);
    assert_eq!(out.status.code(), Some(EXIT_FAILED));
    let out = tv(&[
        "--url",
        &server.url,
        "--ca-file",
        server.cert().to_str().unwrap(),
        "--save-token",
        saved.to_str().unwrap(),
        "look",
    ]);
    assert_eq!(out.status.code(), Some(EXIT_FAILED));
}
