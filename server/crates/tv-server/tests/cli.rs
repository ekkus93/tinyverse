//! The `tinyverse-server` binary: init, token, user, password and run.

mod common;

use std::io::{BufRead, BufReader};
use std::path::Path;
use std::process::{Command, Output, Stdio};
use std::time::{Duration, Instant};

use tv_server::config::{WorldDir, WorldFile};
use tv_store::Store;
use tv_world::{ClientKind, Role, UserId};

const BIN: &str = env!("CARGO_BIN_EXE_tinyverse-server");

fn command() -> Command {
    let mut cmd = Command::new(BIN);
    cmd.env_remove("RUST_LOG").env_remove("TINYVERSE_PASSWORD");
    cmd
}

fn run(args: &[&str]) -> Output {
    command().args(args).output().unwrap()
}

/// Runs with `input` on stdin and extra environment.
fn run_with(args: &[&str], input: &str, env: &[(&str, &str)]) -> Output {
    use std::io::Write;
    let mut child = command()
        .args(args)
        .envs(env.iter().copied())
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    child.stdin.take().unwrap().write_all(input.as_bytes()).unwrap();
    child.wait_with_output().unwrap()
}

/// Starts `run` and returns the child, the URL from its `listening on`
/// line, and its stdout (still open).
fn spawn_run(
    dir: &Path,
    extra: &[&str],
) -> (std::process::Child, String, BufReader<std::process::ChildStdout>) {
    let (child, url, stdout, _) = spawn_run_with_lines(dir, extra);
    (child, url, stdout)
}

/// Like [`spawn_run`], also returning the stdout lines before `listening on`.
// The child is returned for the caller to stop and wait for.
#[allow(clippy::zombie_processes)]
fn spawn_run_with_lines(
    dir: &Path,
    extra: &[&str],
) -> (std::process::Child, String, BufReader<std::process::ChildStdout>, Vec<String>) {
    let mut child = command()
        .args(["run", s(dir), "--port", "0", "--bind", "127.0.0.1"])
        .args(extra)
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .unwrap();
    let mut stdout = BufReader::new(child.stdout.take().unwrap());
    let mut before = Vec::new();
    loop {
        let mut line = String::new();
        if stdout.read_line(&mut line).unwrap_or(0) == 0 {
            let _ = child.kill();
            let _ = child.wait();
            panic!("no `listening on` line: {before:?}");
        }
        if let Some(url) = line.trim().strip_prefix("listening on ") {
            return (child, url.to_owned(), stdout, before);
        }
        before.push(line.trim().to_owned());
    }
}

fn sigterm_and_wait(child: &mut std::process::Child) -> std::process::ExitStatus {
    let status = Command::new("kill").args(["-TERM", &child.id().to_string()]).status().unwrap();
    assert!(status.success());
    let deadline = Instant::now() + Duration::from_secs(10);
    loop {
        if let Some(status) = child.try_wait().unwrap() {
            return status;
        }
        assert!(Instant::now() < deadline, "server did not stop after SIGTERM");
        std::thread::sleep(Duration::from_millis(20));
    }
}

fn ok(args: &[&str]) -> String {
    let out = run(args);
    assert!(
        out.status.success(),
        "{args:?} failed: {}\n{}",
        String::from_utf8_lossy(&out.stdout),
        String::from_utf8_lossy(&out.stderr)
    );
    String::from_utf8(out.stdout).unwrap()
}

fn fails(args: &[&str]) -> String {
    let out = run(args);
    assert!(!out.status.success(), "{args:?} should fail");
    String::from_utf8(out.stderr).unwrap()
}

fn s(p: &Path) -> &str {
    p.to_str().unwrap()
}

fn store(dir: &Path) -> Store {
    Store::open(&WorldDir::new(dir).db()).unwrap()
}

#[test]
fn init_creates_a_world_and_refuses_to_overwrite_it() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("home");
    let out = ok(&["init", s(&dir), "--name", "Home", "--description", "my place"]);
    assert!(out.contains("tinyverse-server run"), "{out}");

    let paths = WorldDir::new(&dir);
    let file = WorldFile::load(&paths).unwrap();
    assert_eq!(file.name, "Home");
    assert_eq!(file.description, "my place");
    assert_eq!(file.password_hash, None);
    assert!(paths.db().exists());

    let token = std::fs::read_to_string(paths.owner_token()).unwrap();
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let mode = std::fs::metadata(paths.owner_token()).unwrap().permissions().mode();
        assert_eq!(mode & 0o777, 0o600);
    }
    let owner = store(&dir).user_by_token(token.trim()).unwrap().expect("owner token works");
    assert_eq!(owner.role, Role::Owner);
    assert_eq!(store(&dir).users().unwrap().len(), 1);

    let err = fails(&["init", s(&dir)]);
    assert!(err.contains("refusing"), "{err}");
    assert_eq!(std::fs::read_to_string(paths.owner_token()).unwrap(), token);
}

#[test]
fn init_with_password() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("locked");
    ok(&["init", s(&dir), "--password", "sesame"]);
    let file = WorldFile::load(&WorldDir::new(&dir)).unwrap();
    assert_eq!(file.name, "locked", "name defaults to the directory name");
    assert!(tv_server::auth::verify_password("sesame", file.password_hash.as_deref().unwrap()));
}

#[test]
fn tokens() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);

    let out = ok(&["token", "create", s(&dir), "--name", "scout"]);
    let token = out
        .lines()
        .find_map(|l| l.strip_prefix("token:"))
        .expect("prints the token")
        .trim()
        .to_owned();
    let user = store(&dir).user_by_token(&token).unwrap().unwrap();
    assert_eq!(
        (user.name.as_str(), user.kind, user.role),
        ("scout", ClientKind::Agent, Role::Builder)
    );

    let out = ok(&[
        "token",
        "create",
        s(&dir),
        "--name",
        "friend",
        "--role",
        "visitor",
        "--kind",
        "human",
    ]);
    let token2 = out.lines().find_map(|l| l.strip_prefix("token:")).unwrap().trim().to_owned();
    let friend = store(&dir).user_by_token(&token2).unwrap().unwrap();
    assert_eq!((friend.kind, friend.role), (ClientKind::Human, Role::Visitor));

    let list = ok(&["token", "list", s(&dir)]);
    assert!(list.contains("scout") && list.contains("friend") && list.contains(user.id.as_str()));

    ok(&["token", "revoke", s(&dir), user.id.as_str()]);
    assert!(store(&dir).user_by_token(&token).unwrap().is_none());
    let list = ok(&["token", "list", s(&dir)]);
    assert!(!list.contains("scout"), "{list}");
    let err = fails(&["token", "revoke", s(&dir), user.id.as_str()]);
    assert!(err.contains(user.id.as_str()), "{err}");

    assert!(
        fails(&["token", "create", s(&dir), "--name", "x", "--role", "admin"]).contains("admin")
    );
}

#[test]
fn users() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let (user, _) = store(&dir).create_user("guest", ClientKind::Human, Role::Builder, 1).unwrap();
    let id = user.id.as_str();

    let list = ok(&["user", "list", s(&dir)]);
    assert!(list.contains("guest") && list.contains("owner") && list.contains(id), "{list}");

    ok(&["user", "set-role", s(&dir), id, "visitor"]);
    assert_eq!(store(&dir).user(&UserId(id.into())).unwrap().unwrap().role, Role::Visitor);

    ok(&["user", "ban", s(&dir), id, "--reason", "spam"]);
    assert_eq!(
        store(&dir).user(&UserId(id.into())).unwrap().unwrap().banned.as_deref(),
        Some("spam")
    );
    assert!(ok(&["user", "list", s(&dir)]).contains("banned: spam"));

    ok(&["user", "unban", s(&dir), id]);
    assert_eq!(store(&dir).user(&UserId(id.into())).unwrap().unwrap().banned, None);
    fails(&["user", "unban", s(&dir), id]);
    fails(&["user", "set-role", s(&dir), "no-such-user", "owner"]);

    let help = ok(&["user", "--help"]);
    assert!(help.contains("within a few seconds"), "{help}");
}

#[test]
fn password() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    assert!(ok(&["password", s(&dir)]).contains("has no"));
    ok(&["password", s(&dir), "--set", "pw"]);
    let file = WorldFile::load(&WorldDir::new(&dir)).unwrap();
    assert!(tv_server::auth::verify_password("pw", file.password_hash.as_deref().unwrap()));
    ok(&["password", s(&dir), "--clear"]);
    assert_eq!(WorldFile::load(&WorldDir::new(&dir)).unwrap().password_hash, None);
}

#[test]
fn commands_on_a_missing_world_fail_clearly() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("nothing");
    assert!(fails(&["user", "list", s(&dir)]).contains("init"));
    assert!(fails(&["run", s(&dir), "--port", "0"]).contains("world.toml"));
}

#[test]
fn bad_world_toml_is_reported() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let path = WorldDir::new(&dir).toml();
    let mut text = std::fs::read_to_string(&path).unwrap();
    text.insert_str(0, "colour = \"red\"\n");
    std::fs::write(&path, text).unwrap();
    let err = fails(&["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"]);
    assert!(err.contains("colour"), "{err}");
}

#[test]
fn run_serves_until_sigterm() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let mut child = Command::new(BIN)
        .args(["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"])
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .unwrap();
    let mut line = String::new();
    BufReader::new(child.stdout.take().unwrap()).read_line(&mut line).unwrap();
    let url = line.trim().strip_prefix("listening on ").unwrap_or_else(|| panic!("{line:?}"));
    assert!(url.starts_with("ws://127.0.0.1:") && url.ends_with("/ws"), "{url}");
    let addr = url.trim_start_matches("ws://").trim_end_matches("/ws").to_owned();

    // It answers /health.
    {
        use std::io::{Read, Write};
        let mut stream = std::net::TcpStream::connect(&addr).unwrap();
        write!(stream, "GET /health HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n").unwrap();
        let mut response = String::new();
        stream.read_to_string(&mut response).unwrap();
        assert!(response.starts_with("HTTP/1.1 200"), "{response}");
        assert!(response.ends_with("ok"), "{response}");
    }

    let status = Command::new("kill").args(["-TERM", &child.id().to_string()]).status().unwrap();
    assert!(status.success());
    let deadline = Instant::now() + Duration::from_secs(10);
    let status = loop {
        if let Some(status) = child.try_wait().unwrap() {
            break status;
        }
        assert!(Instant::now() < deadline, "server did not stop after SIGTERM");
        std::thread::sleep(Duration::from_millis(50));
    };
    assert!(status.success(), "exit status {status:?}");
}
fn verify(dir: &Path, password: &str) -> bool {
    let file = WorldFile::load(&WorldDir::new(dir)).unwrap();
    tv_server::auth::verify_password(password, file.password_hash.as_deref().unwrap())
}

#[test]
fn passwords_from_stdin_and_the_environment() {
    let tmp = tempfile::tempdir().unwrap();

    let a = tmp.path().join("stdin");
    let out = run_with(&["init", s(&a), "--password-stdin"], "piped secret\n", &[]);
    assert!(out.status.success(), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(verify(&a, "piped secret"));

    let b = tmp.path().join("env");
    let out = run_with(&["init", s(&b)], "", &[("TINYVERSE_PASSWORD", "env secret")]);
    assert!(out.status.success(), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(verify(&b, "env secret"));

    // Empty is an error, and nothing is created.
    let c = tmp.path().join("empty");
    let out = run_with(&["init", s(&c), "--password-stdin"], "\n", &[]);
    assert!(!out.status.success());
    assert!(String::from_utf8_lossy(&out.stderr).contains("empty"));
    let out = run_with(&["init", s(&c)], "", &[("TINYVERSE_PASSWORD", "")]);
    assert!(!out.status.success());
    assert!(!c.exists());

    let out = run_with(&["password", s(&a), "--set-stdin"], "new one\r\n", &[]);
    assert!(out.status.success(), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(verify(&a, "new one"));
    let out =
        run_with(&["password", s(&a), "--set-from-env"], "", &[("TINYVERSE_PASSWORD", "from env")]);
    assert!(out.status.success(), "{}", String::from_utf8_lossy(&out.stderr));
    assert!(verify(&a, "from env"));
    let out = run_with(&["password", s(&a), "--set-from-env"], "", &[]);
    assert!(!out.status.success());
    assert!(String::from_utf8_lossy(&out.stderr).contains("TINYVERSE_PASSWORD"));
    assert!(verify(&a, "from env"), "a failed attempt changes nothing");

    let help = ok(&["init", "--help"]);
    assert!(help.contains("process list") && help.contains("--password-stdin"), "{help}");
    let help = ok(&["password", "--help"]);
    assert!(help.contains("process list") && help.contains("--set-from-env"), "{help}");
}

/// The process that launched the server dies: the read ends of its stdout
/// and stderr go away while it keeps running, then it gets SIGTERM. It must
/// still save the world and exit 0.
#[tokio::test]
async fn survives_dead_stdout_and_stderr() {
    use common::{Client, box_at, hello, join_client};
    use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};

    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let mut child = command()
        .args(["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"])
        // Debug logging, so plenty is written after the pipes are gone.
        .env("RUST_LOG", "debug")
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    let mut stdout = BufReader::new(child.stdout.take().unwrap());
    let mut line = String::new();
    stdout.read_line(&mut line).unwrap();
    let url = line.trim().strip_prefix("listening on ").unwrap().to_owned();
    // Close both read ends.
    drop(stdout);
    drop(child.stderr.take());

    let client = Client::connect_url(&url, tv_proto::Encoding::Json, None).await.unwrap();
    let mut session = join_client(client, hello("survivor")).await;
    let seq =
        session.send(C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(1.0, 0.5, 1.0)) })).await;
    let msg = session
        .recv_where("ObjectCreated", |m| {
            m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_)))
        })
        .await;
    let Some(S::ObjectCreated(created)) = msg.body else { unreachable!() };
    let id = created.object.unwrap().id;
    session.client.close().await;

    let status = tokio::task::spawn_blocking(move || sigterm_and_wait(&mut child)).await.unwrap();
    assert!(status.success(), "exit status {status:?}");
    let loaded = store(&dir).load_world().unwrap();
    assert_eq!(loaded.objects.iter().map(|o| o.id).collect::<Vec<_>>(), vec![id]);
}

#[test]
fn run_self_signed_creates_a_certificate_and_prints_its_pin() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let (mut child, url, mut stdout, before) = spawn_run_with_lines(&dir, &["--self-signed"]);
    assert!(url.starts_with("wss://127.0.0.1:"), "{url}");
    assert!(dir.join("cert.pem").exists() && dir.join("key.pem").exists());
    let fingerprint = ok(&["tls", "fingerprint", s(&dir)]);
    let line = fingerprint.lines().next().unwrap().to_owned();
    assert_eq!(before, std::slice::from_ref(&line), "the certificate line comes first");
    let hex = line.strip_prefix("tls certificate sha256=").unwrap();
    assert_eq!(hex.len(), 64);
    let mut join = String::new();
    stdout.read_line(&mut join).unwrap();
    assert_eq!(join.trim(), format!("join with {url}#sha256={hex}"));
    let status = sigterm_and_wait(&mut child);
    assert!(status.success(), "exit status {status:?}");

    // The next start keeps the certificate, with or without the flag.
    for extra in [&["--self-signed"][..], &[]] {
        let (mut child, _, _, before) = spawn_run_with_lines(&dir, extra);
        assert_eq!(before, std::slice::from_ref(&line));
        let status = sigterm_and_wait(&mut child);
        assert!(status.success(), "exit status {status:?}");
    }
    // No world, no certificate.
    let err = fails(&["run", s(&tmp.path().join("nope")), "--self-signed", "--port", "0"]);
    assert!(err.contains("init"), "{err}");
    assert!(!tmp.path().join("nope").exists());
}

#[tokio::test]
async fn run_no_scripts_switches_scripts_off_for_one_run() {
    use common::{Client, hello, join_client};

    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("house");
    let out = ok(&["init", s(&dir), "--template", "house"]);
    assert!(out.contains("one of them scripted"), "{out}");
    let help = ok(&["run", "--help"]);
    assert!(help.contains("--no-scripts") && help.contains("scripts = false"), "{help}");

    for (flags, enabled) in [(&["--no-scripts"][..], false), (&[][..], true)] {
        let (mut child, url, _stdout) = spawn_run(&dir, flags);
        let client = Client::connect_url(&url, tv_proto::Encoding::Json, None).await.unwrap();
        let session =
            join_client(client, hello(if enabled { "guest on" } else { "guest off" })).await;
        assert_eq!(session.welcome.world.as_ref().unwrap().scripts_enabled, enabled, "{flags:?}");
        let door = session
            .snapshot_objects()
            .into_iter()
            .find(|o| o.spec.as_ref().unwrap().name == "front door")
            .unwrap();
        assert!(door.scripted, "{flags:?}: the script is kept");
        assert_eq!(door.touchable, enabled, "{flags:?}");
        session.client.close().await;
        let status =
            tokio::task::spawn_blocking(move || sigterm_and_wait(&mut child)).await.unwrap();
        assert!(status.success());
    }
}

#[tokio::test]
async fn run_serves_tls_from_the_world_directory() {
    use common::{Client, hello, join_client, trusting};

    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    assert!(fails(&["tls", "self-signed", s(&tmp.path().join("nope"))]).contains("init"));

    let out = ok(&["tls", "self-signed", s(&dir), "--host", "localhost", "--host", "127.0.0.1"]);
    let printed = out
        .lines()
        .find_map(|l| l.strip_prefix("SHA-256 fingerprint: "))
        .unwrap_or_else(|| panic!("{out}"))
        .to_owned();
    let cert = dir.join("cert.pem");
    let key = dir.join("key.pem");
    {
        use rustls::pki_types::CertificateDer;
        use rustls::pki_types::pem::PemObject;
        let der = CertificateDer::from_pem_file(&cert).unwrap();
        assert_eq!(printed, tv_server::tls::fingerprint(der.as_ref()));
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let mode = std::fs::metadata(&key).unwrap().permissions().mode();
        assert_eq!(mode & 0o777, 0o600);
        // The certificate is public: readable by others, and said so.
        let mode = std::fs::metadata(&cert).unwrap().permissions().mode();
        assert_eq!(mode & 0o044, 0o044, "cert.pem mode {mode:o}");
    }
    assert!(out.contains("cert.pem (certificate, public)"), "{out}");
    assert!(out.contains("key.pem (private key, mode 0600)"), "{out}");
    let help = ok(&["tls", "self-signed", "--help"]);
    assert!(help.contains("world-readable") && help.contains("mode 0600"), "{help}");
    assert!(fails(&["tls", "self-signed", s(&dir)]).contains("--force"));

    // cert.pem and key.pem are picked up without flags.
    let (mut child, url, _stdout) = spawn_run(&dir, &[]);
    assert!(url.starts_with("wss://127.0.0.1:") && url.ends_with("/ws"), "{url}");
    let client =
        Client::connect_url(&url, tv_proto::Encoding::Json, Some(trusting(&cert))).await.unwrap();
    let session = join_client(client, hello("secure")).await;
    session.client.close().await;
    let status = tokio::task::spawn_blocking(move || sigterm_and_wait(&mut child)).await.unwrap();
    assert!(status.success());

    // --no-tls refuses them.
    let (mut child, url, _stdout) = spawn_run(&dir, &["--no-tls"]);
    assert!(url.starts_with("ws://"), "{url}");
    let status = sigterm_and_wait(&mut child);
    assert!(status.success(), "exit status {status:?}");

    // Explicit flags point anywhere.
    let elsewhere = tmp.path().join("certs");
    std::fs::create_dir(&elsewhere).unwrap();
    std::fs::rename(&cert, elsewhere.join("c.pem")).unwrap();
    std::fs::rename(&key, elsewhere.join("k.pem")).unwrap();
    let (c, k) = (elsewhere.join("c.pem"), elsewhere.join("k.pem"));
    let (mut child, url, _stdout) = spawn_run(&dir, &["--tls-cert", s(&c), "--tls-key", s(&k)]);
    assert!(url.starts_with("wss://"), "{url}");
    let status = sigterm_and_wait(&mut child);
    assert!(status.success(), "exit status {status:?}");

    // Half a pair in the world directory is a clear error.
    std::fs::copy(&c, &cert).unwrap();
    let err = fails(&["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"]);
    assert!(err.contains("key.pem") && err.contains("--no-tls"), "{err}");
    // A mismatched explicit pair too.
    let other = tmp.path().join("other");
    ok(&["init", s(&other)]);
    ok(&["tls", "self-signed", s(&other)]);
    let other_key = other.join("key.pem");
    let err =
        fails(&["run", s(&dir), "--port", "0", "--tls-cert", s(&c), "--tls-key", s(&other_key)]);
    assert!(err.contains("do not form a usable pair"), "{err}");
}

/// The save at shutdown is bounded by `--final-save-secs` (V1a). A clean
/// shutdown exits 0. With the database rejecting the new object's row until
/// the end, the process gives up after the bound, says on stderr what was
/// lost (the object's id) and exits 1.
#[tokio::test]
async fn run_exits_non_zero_when_the_final_save_fails() {
    use common::{Client, box_at, hello, join_client};
    use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};

    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let help = ok(&["run", "--help"]);
    assert!(help.contains("--final-save-secs"), "{help}");

    for fault in [false, true] {
        if fault {
            let db = rusqlite::Connection::open(WorldDir::new(&dir).db()).unwrap();
            db.execute_batch(
                "CREATE TRIGGER fault BEFORE INSERT ON objects \
                 BEGIN SELECT RAISE(ABORT, 'injected'); END;",
            )
            .unwrap();
        }
        let mut child = command()
            .args(["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"])
            .args(["--final-save-secs", "1"])
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .unwrap();
        let mut stdout = BufReader::new(child.stdout.take().unwrap());
        // Read stderr as it comes, so the pipe never fills.
        let stderr = child.stderr.take().unwrap();
        let errors = std::thread::spawn(move || std::io::read_to_string(stderr).unwrap());
        let mut line = String::new();
        stdout.read_line(&mut line).unwrap();
        let url = line.trim().strip_prefix("listening on ").unwrap().to_owned();

        let client = Client::connect_url(&url, tv_proto::Encoding::Json, None).await.unwrap();
        let mut session =
            join_client(client, hello(if fault { "maker fault" } else { "maker" })).await;
        let create = C::ObjectCreate(v1::ObjectCreate { spec: Some(box_at(1.0, 0.5, 1.0)) });
        let seq = session.send(create).await;
        let msg = session
            .recv_where("ObjectCreated", |m| {
                m.reply_to == seq && matches!(m.body, Some(S::ObjectCreated(_)))
            })
            .await;
        let Some(S::ObjectCreated(created)) = msg.body else { unreachable!() };
        let id = created.object.unwrap().id;
        session.client.close().await;

        let started = Instant::now();
        let status =
            tokio::task::spawn_blocking(move || sigterm_and_wait(&mut child)).await.unwrap();
        let took = started.elapsed();
        let errors = errors.join().unwrap();
        let stored = store(&dir).load_world().unwrap().objects.iter().any(|o| o.id == id);
        if fault {
            assert_eq!(status.code(), Some(1), "exit status {status:?}; stderr: {errors}");
            assert!(took < Duration::from_secs(4), "shutdown took {took:?}");
            let lost = format!("these changes are lost: objects to save [{id}]");
            assert!(errors.contains(&lost), "{errors}");
            assert!(!stored);
        } else {
            assert!(status.success(), "exit status {status:?}; stderr: {errors}");
            assert!(stored);
        }
    }
}

fn world_with_cert(tmp: &Path) -> std::path::PathBuf {
    let dir = tmp.join("w");
    ok(&["init", s(&dir)]);
    ok(&["tls", "self-signed", s(&dir)]);
    dir
}

fn fingerprint_hex(dir: &Path) -> String {
    let out = ok(&["tls", "fingerprint", s(dir)]);
    out.lines().next().unwrap().strip_prefix("tls certificate sha256=").unwrap().to_owned()
}

/// The link on the first line of `invite create`'s output.
fn link_of(out: &str) -> String {
    out.lines().next().unwrap().to_owned()
}

#[test]
fn invite_create_prints_a_link_with_the_fingerprint() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = world_with_cert(tmp.path());
    let hex = fingerprint_hex(&dir);
    let prefix = format!("#sha256={hex}&invite=tvinv_");

    let link = link_of(&ok(&["invite", "create", s(&dir), "--address", "home.example.org"]));
    assert!(link.starts_with("wss://home.example.org:7878/ws"), "{link}");
    assert!(link["wss://home.example.org:7878/ws".len()..].starts_with(&prefix), "{link}");
    let link = link_of(&ok(&["invite", "create", s(&dir), "--address", "home.example.org:9"]));
    assert!(link.starts_with("wss://home.example.org:9/ws#sha256="), "{link}");
    let link = link_of(&ok(&["invite", "create", s(&dir), "--address", "[2001:db8::1]:9"]));
    assert!(link.starts_with("wss://[2001:db8::1]:9/ws#"), "{link}");
    let link = link_of(&ok(&["invite", "create", s(&dir), "--address", "2001:db8::1"]));
    assert!(link.starts_with("wss://[2001:db8::1]:7878/ws#"), "{link}");

    // public_address is the fallback; --address wins.
    let paths = WorldDir::new(&dir);
    let mut file = WorldFile::load(&paths).unwrap();
    file.public_address = Some("friends.example.net:8000".into());
    std::fs::write(paths.toml(), file.to_toml()).unwrap();
    let link = link_of(&ok(&["invite", "create", s(&dir), "--note", "Sam"]));
    assert!(link.starts_with("wss://friends.example.net:8000/ws#sha256="), "{link}");
    let link = link_of(&ok(&["invite", "create", s(&dir), "--address", "other.org"]));
    assert!(link.starts_with("wss://other.org:7878/ws#"), "{link}");

    // JSON.
    let out = ok(&["invite", "create", s(&dir), "--json", "--role", "visitor", "--expires", "90m"]);
    let v: serde_json::Value = serde_json::from_str(&out).unwrap();
    assert!(v["link"].as_str().unwrap().starts_with("wss://friends.example.net:8000/ws#"));
    assert!(v["id"].is_i64());
    assert!(v["expires"].as_str().unwrap().ends_with('Z'));
    let invites = store(&dir).list_invites(tv_server::now_ms()).unwrap();
    let last = invites.last().unwrap();
    assert_eq!(last.role, Role::Visitor);
    let span = last.expires_ms - last.created_ms;
    assert_eq!(span, 90 * 60_000);
    assert_eq!(v["expires_ms"].as_i64().unwrap(), last.expires_ms);
    // The default is 7 days and the world's default role.
    assert_eq!(invites[0].expires_ms - invites[0].created_ms, 7 * 86_400_000);
    assert_eq!(invites[0].role, Role::Builder);
    assert_eq!(invites[1].note, "");
    assert_eq!(invites[4].note, "Sam");
}

#[test]
fn invite_create_refusals() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    // No certificate.
    let err = fails(&["invite", "create", s(&dir), "--address", "a.org"]);
    assert!(err.contains("tls self-signed"), "{err}");
    ok(&["tls", "self-signed", s(&dir)]);
    // No address.
    let err = fails(&["invite", "create", s(&dir)]);
    assert!(err.contains("--address") && err.contains("public_address"), "{err}");
    // Bad address.
    let err = fails(&["invite", "create", s(&dir), "--address", "wss://a.org"]);
    assert!(err.contains("scheme"), "{err}");
    // Bad durations.
    for bad in ["59m", "31d", "721h", "7", "d", "7w", "1.5h", ""] {
        let err = fails(&["invite", "create", s(&dir), "--address", "a.org", "--expires", bad]);
        assert!(err.contains("1h") && err.contains("30d"), "{bad}: {err}");
    }
    for good in ["1h", "60m", "30d", "720h"] {
        ok(&["invite", "create", s(&dir), "--address", "a.org", "--expires", good]);
    }
    // The owner role is never allowed.
    let err = fails(&["invite", "create", s(&dir), "--address", "a.org", "--role", "owner"]);
    assert!(err.contains("owner"), "{err}");
    let paths = WorldDir::new(&dir);
    let mut file = WorldFile::load(&paths).unwrap();
    file.default_role = tv_server::config::RoleName::Owner;
    std::fs::write(paths.toml(), file.to_toml()).unwrap();
    let err = fails(&["invite", "create", s(&dir), "--address", "a.org"]);
    assert!(err.contains("--role"), "{err}");
    ok(&["invite", "create", s(&dir), "--address", "a.org", "--role", "builder"]);
    // No world.
    let err = fails(&["invite", "create", s(&tmp.path().join("nope")), "--address", "a.org"]);
    assert!(err.contains("init"), "{err}");
}

#[test]
fn invite_list_and_revoke() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = world_with_cert(tmp.path());
    assert!(ok(&["invite", "list", s(&dir)]).contains("no invites"));
    let mut codes = Vec::new();
    for note in ["open one", "to redeem", "to revoke", "to expire"] {
        let out = ok(&["invite", "create", s(&dir), "--address", "a.org", "--note", note]);
        codes.push(link_of(&out).split("invite=").nth(1).unwrap().to_owned());
    }
    let mut st = store(&dir);
    let now = tv_server::now_ms();
    let (user, _) = st.redeem_invite(&codes[1], "Sam", ClientKind::Human, now).unwrap();
    drop(st);
    // Make the fourth one already expired.
    let (_, _expired) =
        store(&dir).create_invite("old", Role::Visitor, now - 7_200_000, now - 3_600_000).unwrap();

    assert!(fails(&["invite", "revoke", s(&dir), "99"]).contains("no invite 99"));
    assert!(fails(&["invite", "revoke", s(&dir), "x"]).contains("not an invite id"));
    assert!(ok(&["invite", "revoke", s(&dir), "3"]).contains("revoked invite 3"));
    assert!(fails(&["invite", "revoke", s(&dir), "3"]).contains("already revoked"));
    assert!(fails(&["invite", "revoke", s(&dir), "2"]).contains("already been redeemed"));

    let list = ok(&["invite", "list", s(&dir)]);
    for code in &codes {
        assert!(!list.contains(code), "codes are never listed");
    }
    assert!(!list.contains("tvinv_"));
    let line =
        |note: &str| list.lines().find(|l| l.contains(note)).unwrap_or_else(|| panic!("{list}"));
    assert!(line("open one").trim_end().ends_with("open"), "{list}");
    assert!(line("to redeem").contains(&format!("redeemed by Sam ({})", user.id)), "{list}");
    assert!(line("to revoke").trim_end().ends_with("revoked"), "{list}");
    assert!(line("old").trim_end().ends_with("expired"), "{list}");
    assert!(line("open one").contains("builder"), "{list}");

    let json: serde_json::Value =
        serde_json::from_str(&ok(&["invite", "list", s(&dir), "--json"])).unwrap();
    let states: Vec<_> = json["invites"]
        .as_array()
        .unwrap()
        .iter()
        .map(|i| i["state"].as_str().unwrap().to_owned())
        .collect();
    assert_eq!(states, ["open", "redeemed", "revoked", "open", "expired"]);
    assert_eq!(json["invites"][1]["redeemed_by"]["name"], "Sam");
    assert!(!json.to_string().contains("tvinv_"));
}

#[tokio::test]
async fn invite_create_works_while_the_server_runs_and_the_server_accepts_it() {
    use common::{Client, hello, join_client, trusting};

    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let (mut child, url, _stdout) = spawn_run(&dir, &["--self-signed"]);
    let port = url.rsplit_once(':').unwrap().1.split('/').next().unwrap().to_owned();
    let out = ok(&["invite", "create", s(&dir), "--address", &format!("127.0.0.1:{port}")]);
    let link = link_of(&out);
    let code = link.split("invite=").nth(1).unwrap().to_owned();
    assert!(
        link.starts_with(&format!("wss://127.0.0.1:{port}/ws#sha256={}", fingerprint_hex(&dir)))
    );

    let cert = dir.join("cert.pem");
    let client =
        Client::connect_url(&url, tv_proto::Encoding::Json, Some(trusting(&cert))).await.unwrap();
    let h = tv_proto::v1::Hello { token: code.clone(), ..hello("Sam") };
    let session = join_client(client, h).await;
    assert!(!session.welcome.session_token.is_empty());
    session.client.close().await;
    // It shows as redeemed, still while the server runs.
    assert!(ok(&["invite", "list", s(&dir)]).contains("redeemed by Sam"));
    let status = tokio::task::spawn_blocking(move || sigterm_and_wait(&mut child)).await.unwrap();
    assert!(status.success());
}

#[test]
fn run_internet_needs_tls_and_the_world_file_can_ask_for_it() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let args = |extra: &'static [&'static str]| {
        let mut v = vec!["run", s(&dir), "--port", "0", "--bind", "127.0.0.1"];
        v.extend_from_slice(extra);
        v
    };
    let err = fails(&args(&["--internet", "--no-tls"]));
    assert!(err.contains("internet mode needs TLS") && err.contains("--no-tls"), "{err}");
    assert!(!dir.join("cert.pem").exists());
    let err = fails(&args(&["--internet"]));
    assert!(err.contains("tls self-signed") && err.contains("--self-signed"), "{err}");
    // internet = true in world.toml has the same effect.
    let paths = WorldDir::new(&dir);
    let mut file = WorldFile::load(&paths).unwrap();
    file.internet = true;
    std::fs::write(paths.toml(), file.to_toml()).unwrap();
    let err = fails(&args(&[]));
    assert!(err.contains("internet mode needs TLS"), "{err}");
    let err = fails(&args(&["--no-tls"]));
    assert!(err.contains("internet mode needs TLS"), "{err}");
    // With a certificate it starts.
    let (mut child, url, _) = spawn_run(&dir, &["--self-signed"]);
    assert!(url.starts_with("wss://"), "{url}");
    assert!(sigterm_and_wait(&mut child).success());
    let (mut child, url, _) = spawn_run(&dir, &["--internet"]);
    assert!(url.starts_with("wss://"), "{url}");
    assert!(sigterm_and_wait(&mut child).success());
}

#[test]
fn tls_self_signed_warns_in_internet_mode() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    ok(&["init", s(&dir)]);
    let out = ok(&["tls", "self-signed", s(&dir)]);
    assert!(!out.contains("warning"), "{out}");
    let paths = WorldDir::new(&dir);
    let mut file = WorldFile::load(&paths).unwrap();
    file.internet = true;
    std::fs::write(paths.toml(), file.to_toml()).unwrap();
    let out = ok(&["tls", "self-signed", s(&dir), "--force"]);
    assert!(
        out.contains("warning") && out.contains("invite link") && out.contains("fingerprint"),
        "{out}"
    );
}
