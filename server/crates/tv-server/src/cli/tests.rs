use clap::CommandFactory;

use super::*;

#[test]
fn cli_definition_is_valid() {
    Cli::command().debug_assert();
}

#[test]
fn parses_the_documented_commands() {
    let parse = |args: &[&str]| Cli::try_parse_from(args).map(|c| c.command);
    match parse(&["tinyverse-server", "run", "w"]).unwrap() {
        Cmd::Run { port, bind, no_scripts, .. } => {
            assert_eq!(port, 7878);
            assert_eq!(bind.to_string(), "0.0.0.0");
            assert!(!no_scripts, "scripts run unless switched off");
        }
        other => panic!("{other:?}"),
    }
    assert!(matches!(
        parse(&["tinyverse-server", "run", "w", "--no-scripts", "--port", "9"]),
        Ok(Cmd::Run { no_scripts: true, port: 9, .. })
    ));
    match parse(&["tinyverse-server", "token", "create", "w", "--name", "scout"]).unwrap() {
        Cmd::Token { command: TokenCmd::Create { role, kind, name, .. } } => {
            assert_eq!((role, kind, name.as_str()), (RoleName::Builder, KindName::Agent, "scout"));
        }
        other => panic!("{other:?}"),
    }
    assert!(
        parse(&["tinyverse-server", "token", "create", "w", "--name", "s", "--role", "admin"])
            .is_err()
    );
    assert!(parse(&["tinyverse-server", "password", "w", "--clear", "--set", "x"]).is_err());
    match parse(&["tinyverse-server", "user", "set-role", "w", "u1", "visitor"]).unwrap() {
        Cmd::User { command: UserCmd::SetRole { role, user_id, .. } } => {
            assert_eq!((role, user_id.as_str()), (RoleName::Visitor, "u1"));
        }
        other => panic!("{other:?}"),
    }
    assert!(matches!(
        parse(&["tinyverse-server", "-vv", "user", "ban", "w", "u1", "--reason", "spam"]),
        Ok(Cmd::User { command: UserCmd::Ban { .. } })
    ));
}

#[test]
fn run_help_documents_no_scripts() {
    let mut cmd = Cli::command();
    let run = cmd.find_subcommand_mut("run").unwrap().render_long_help().to_string();
    assert!(run.contains("--no-scripts") && run.contains("scripts = false"), "{run}");
}

#[test]
fn help_says_a_running_server_applies_changes_within_seconds() {
    let mut cmd = Cli::command();
    let user = cmd.find_subcommand_mut("user").unwrap();
    let help = user.render_long_help().to_string();
    assert!(help.contains("within a few seconds"), "{help}");
}

#[test]
fn ago_formats() {
    assert_eq!(ago(0, 1000), "never");
    assert_eq!(ago(1000, 6000), "5s ago");
    assert_eq!(ago(1, 1 + 180_000), "3m ago");
    assert_eq!(ago(1, 1 + 7_200_000), "2h ago");
    assert_eq!(ago(1, 1 + 4 * 86_400_000), "4d ago");
}

#[test]
fn password_command_edits_world_toml() {
    let dir = tempfile::tempdir().unwrap();
    let paths = WorldDir::new(dir.path());
    std::fs::write(paths.toml(), WorldFile::default().to_toml()).unwrap();
    let mut out = Vec::new();
    password(dir.path(), false, None, &mut out).unwrap();
    assert!(String::from_utf8_lossy(&out).contains("has no"));

    password(dir.path(), false, Some("pw".into()), &mut out).unwrap();
    let file = WorldFile::load(&paths).unwrap();
    assert!(auth::verify_password("pw", file.password_hash.as_deref().unwrap()));

    out.clear();
    password(dir.path(), false, None, &mut out).unwrap();
    assert!(String::from_utf8_lossy(&out).contains("has a"));

    password(dir.path(), true, None, &mut out).unwrap();
    assert_eq!(WorldFile::load(&paths).unwrap().password_hash, None);
    assert!(password(dir.path(), false, Some(String::new()), &mut out).is_err());
}

#[test]
fn init_refuses_an_existing_world() {
    let dir = tempfile::tempdir().unwrap();
    std::fs::write(dir.path().join("world.toml"), "").unwrap();
    let err = init(dir.path(), None, None, None, "empty", &mut Vec::new()).unwrap_err();
    assert!(err.to_string().contains("refusing"), "{err}");
    let err = init(dir.path(), None, None, None, "island", &mut Vec::new()).unwrap_err();
    assert!(err.to_string().contains("refusing"), "{err}");
    assert_eq!(std::fs::read_to_string(dir.path().join("world.toml")).unwrap(), "");
}

#[test]
fn init_from_a_template_seeds_locked_objects_owned_by_the_owner() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("my-house");
    let d = dir.to_str().unwrap();
    let printed = exec(&["t", "init", d, "--template", "house"], "", None).unwrap();
    assert!(printed.contains("house template"), "{printed}");
    let file = WorldFile::load(&WorldDir::new(&dir)).unwrap();
    let house = template::find("house").unwrap();
    assert_eq!(file.name, house.world.name);
    assert_eq!(file.spawn_point, house.world.spawn_point);
    let store = open_store(&dir).unwrap();
    let owner = store.users().unwrap().into_iter().find(|u| u.role == tv_world::Role::Owner);
    let owner = owner.unwrap();
    let loaded = store.load_world().unwrap();
    assert_eq!(loaded.objects.len(), house.objects.len());
    assert!(loaded.objects.iter().all(|o| o.owner == owner.id && o.spec.locked));
    assert!(loaded.next_entity_id > loaded.objects.last().unwrap().id);
    let specs: Vec<_> = loaded.objects.iter().map(|o| o.spec.clone()).collect();
    assert_eq!(specs, house.objects);
    // The door is stored with its script.
    assert!(printed.contains("one of them scripted"), "{printed}");
    let scripts = store.load_scripts().unwrap();
    assert_eq!(scripts.len(), 1);
    let door = loaded.objects.iter().find(|o| o.id == scripts[0].object).unwrap();
    assert_eq!(door.spec.name, "front door");
    assert_eq!(scripts[0].source, template::example_script("door").unwrap());
    assert!(scripts[0].data.is_empty());

    // --name and --description win over the template's.
    let named = tmp.path().join("named");
    exec(
        &[
            "t",
            "init",
            named.to_str().unwrap(),
            "--template",
            "island",
            "--name",
            "Mine",
            "--description",
            "ours",
        ],
        "",
        None,
    )
    .unwrap();
    let file = WorldFile::load(&WorldDir::new(&named)).unwrap();
    assert_eq!((file.name.as_str(), file.description.as_str()), ("Mine", "ours"));
    assert_eq!(file.ground, template::find("island").unwrap().world.ground);

    // Refuses to overwrite, and an unknown template creates nothing.
    let err = exec(&["t", "init", d, "--template", "room"], "", None).unwrap_err().to_string();
    assert!(err.contains("refusing"), "{err}");
    assert_eq!(open_store(&dir).unwrap().load_world().unwrap().objects.len(), house.objects.len());
    let none = tmp.path().join("none");
    let err = exec(&["t", "init", none.to_str().unwrap(), "--template", "castle"], "", None)
        .unwrap_err()
        .to_string();
    assert!(err.contains("castle"), "{err}");
    assert!(!none.exists());
}

#[test]
fn init_without_a_template_is_the_empty_world_of_before() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("plain");
    exec(&["t", "init", dir.to_str().unwrap()], "", None).unwrap();
    let text = std::fs::read_to_string(dir.join("world.toml")).unwrap();
    let expected = WorldFile { name: "plain".into(), ..WorldFile::default() };
    assert_eq!(text, expected.to_toml());
    assert!(!text.contains("ground ="), "{text}");
    assert!(open_store(&dir).unwrap().load_world().unwrap().objects.is_empty());
}

#[test]
fn template_list_prints_every_template() {
    let text = exec(&["t", "template", "list"], "", None).unwrap();
    for name in template::names() {
        assert!(text.lines().any(|l| l.starts_with(name)), "{name} missing from\n{text}");
    }
    assert!(text.contains("(default)"), "{text}");
    let json = exec(&["t", "template", "list", "--json"], "", None).unwrap();
    let v: serde_json::Value = serde_json::from_str(&json).unwrap();
    let list = v["templates"].as_array().unwrap();
    let names: Vec<&str> = list.iter().map(|t| t["name"].as_str().unwrap()).collect();
    assert_eq!(names, template::names());
    assert_eq!(list[0]["name"], "empty");
    assert_eq!(list[0]["objects"], 0);
    assert!(list.iter().all(|t| !t["description"].as_str().unwrap().is_empty()));
    assert_eq!(json.lines().count(), 1, "one line of JSON");
}

#[test]
fn store_commands_need_a_world() {
    let dir = tempfile::tempdir().unwrap();
    let err = open_store(dir.path()).err().unwrap();
    assert!(err.to_string().contains("init"), "{err}");
}

fn exec(args: &[&str], stdin: &str, env: Option<&str>) -> anyhow::Result<String> {
    let cli = Cli::try_parse_from(args)?;
    let mut input = stdin.as_bytes();
    let mut inputs = Inputs { stdin: &mut input, env_password: env.map(OsString::from) };
    let mut out = Vec::new();
    execute_with(cli, &mut inputs, &mut out)?;
    Ok(String::from_utf8(out).unwrap())
}

fn hash_of(dir: &Path) -> Option<String> {
    WorldFile::load(&WorldDir::new(dir)).unwrap().password_hash
}

#[test]
fn read_line_strips_one_line_ending() {
    for (input, want) in [("pw\n", "pw"), ("pw\r\n", "pw"), ("pw", "pw"), ("a b \nrest", "a b ")] {
        assert_eq!(read_line(&mut input.as_bytes()).unwrap(), want, "{input:?}");
    }
    assert!(read_line(&mut "".as_bytes()).unwrap_err().to_string().contains("no password"));
    assert_eq!(read_line(&mut "\n".as_bytes()).unwrap(), "");
}

#[test]
fn init_reads_the_password_from_stdin_env_or_flag() {
    let tmp = tempfile::tempdir().unwrap();
    let s = |p: &Path| p.to_str().unwrap().to_owned();

    let a = tmp.path().join("stdin");
    exec(&["t", "init", &s(&a), "--password-stdin"], "from stdin\n", Some("ignored")).unwrap();
    assert!(auth::verify_password("from stdin", &hash_of(&a).unwrap()));

    let b = tmp.path().join("env");
    exec(&["t", "init", &s(&b)], "", Some("from env")).unwrap();
    assert!(auth::verify_password("from env", &hash_of(&b).unwrap()));

    let c = tmp.path().join("flag");
    exec(&["t", "init", &s(&c), "--password", "flag"], "", Some("ignored")).unwrap();
    assert!(auth::verify_password("flag", &hash_of(&c).unwrap()));

    let d = tmp.path().join("none");
    exec(&["t", "init", &s(&d)], "", None).unwrap();
    assert_eq!(hash_of(&d), None);

    // Empty passwords are errors, not "no password", and create nothing.
    for (args, stdin, env) in [
        (vec!["--password-stdin"], "\n", None),
        (vec!["--password-stdin"], "", None),
        (vec![], "", Some("")),
        (vec!["--password", ""], "", None),
    ] {
        let e = tmp.path().join("empty");
        let mut all = vec!["t".to_owned(), "init".to_owned(), s(&e)];
        all.extend(args.iter().map(|a| a.to_string()));
        let all: Vec<&str> = all.iter().map(String::as_str).collect();
        let err = exec(&all, stdin, env).unwrap_err().to_string();
        assert!(err.contains("password"), "{all:?}: {err}");
        assert!(!e.exists(), "{all:?} created the world anyway");
    }
    assert!(exec(&["t", "init", &s(&d), "--password", "x", "--password-stdin"], "", None).is_err());
}

#[test]
fn password_command_reads_stdin_and_env() {
    let dir = tempfile::tempdir().unwrap();
    std::fs::write(WorldDir::new(dir.path()).toml(), WorldFile::default().to_toml()).unwrap();
    let d = dir.path().to_str().unwrap();
    exec(&["t", "password", d, "--set-stdin"], "piped\n", None).unwrap();
    assert!(auth::verify_password("piped", &hash_of(dir.path()).unwrap()));
    exec(&["t", "password", d, "--set-from-env"], "", Some("env pw")).unwrap();
    assert!(auth::verify_password("env pw", &hash_of(dir.path()).unwrap()));

    let before = hash_of(dir.path());
    for (args, stdin, env, needle) in [
        (vec!["--set-stdin"], "\n", None, "empty"),
        (vec!["--set-from-env"], "", Some(""), "empty"),
        (vec!["--set-from-env"], "", None, PASSWORD_ENV),
    ] {
        let mut all = vec!["t", "password", d];
        all.extend(args);
        let err = exec(&all, stdin, env).unwrap_err().to_string();
        assert!(err.contains(needle), "{all:?}: {err}");
    }
    assert_eq!(hash_of(dir.path()), before, "failed attempts change nothing");
    assert!(exec(&["t", "password", d, "--set-stdin", "--clear"], "x\n", None).is_err());
    assert!(exec(&["t", "password", d, "--set-from-env", "--set", "x"], "", None).is_err());
}

#[test]
fn help_warns_about_the_process_list() {
    let mut cmd = Cli::command();
    let init = cmd.find_subcommand_mut("init").unwrap().render_long_help().to_string();
    assert!(init.contains("process list") && init.contains("TINYVERSE_PASSWORD"), "{init}");
    let mut cmd = Cli::command();
    let pw = cmd.find_subcommand_mut("password").unwrap().render_long_help().to_string();
    assert!(pw.contains("process list"), "{pw}");
}

#[test]
fn run_tls_flags() {
    let parse = |args: &[&str]| Cli::try_parse_from(args).map(|c| c.command);
    assert!(parse(&["t", "run", "w", "--tls-cert", "c.pem"]).is_err(), "needs --tls-key");
    assert!(parse(&["t", "run", "w", "--tls-key", "k.pem"]).is_err(), "needs --tls-cert");
    assert!(parse(&["t", "run", "w", "--tls-cert", "c", "--tls-key", "k", "--no-tls"]).is_err());
    assert!(matches!(
        parse(&["t", "run", "w", "--tls-cert", "c", "--tls-key", "k"]),
        Ok(Cmd::Run { tls_cert: Some(_), tls_key: Some(_), no_tls: false, .. })
    ));
    match parse(&["t", "tls", "self-signed", "w", "--host", "a.lan", "--host", "10.0.0.2"]) {
        Ok(Cmd::Tls { command: TlsCmd::SelfSigned { hosts, force: false, .. } }) => {
            assert_eq!(hosts, vec!["a.lan", "10.0.0.2"]);
        }
        other => panic!("{other:?}"),
    }
    assert!(matches!(
        parse(&["t", "run", "w", "--self-signed"]),
        Ok(Cmd::Run { self_signed: true, no_tls: false, .. })
    ));
    assert!(parse(&["t", "run", "w", "--self-signed", "--no-tls"]).is_err());
    assert!(
        parse(&["t", "run", "w", "--self-signed", "--tls-cert", "c", "--tls-key", "k"]).is_err()
    );
    assert!(matches!(
        parse(&["t", "tls", "fingerprint", "w"]),
        Ok(Cmd::Tls { command: TlsCmd::Fingerprint { cert: None, .. } })
    ));
}

#[test]
fn join_urls_pin_every_reachable_address() {
    let pin = tls::Pin::of(b"abc");
    let hex = pin.hex();
    let lan: Vec<IpAddr> = vec!["192.168.1.20".parse().unwrap(), "fd00::5".parse().unwrap()];
    let any: SocketAddr = "0.0.0.0:7878".parse().unwrap();
    assert_eq!(
        join_urls(any, &pin, &lan),
        [
            format!("wss://192.168.1.20:7878/ws#sha256={hex}"),
            format!("wss://127.0.0.1:7878/ws#sha256={hex}"),
        ]
    );
    let any6: SocketAddr = "[::]:9000".parse().unwrap();
    assert_eq!(join_urls(any6, &pin, &lan).len(), 3);
    assert!(join_urls(any6, &pin, &lan)[1].starts_with("wss://[fd00::5]:9000/ws#sha256="));
    let one: SocketAddr = "10.0.0.2:7878".parse().unwrap();
    assert_eq!(join_urls(one, &pin, &lan), [format!("wss://10.0.0.2:7878/ws#sha256={hex}")]);
}

#[test]
fn tls_fingerprint_prints_the_pin_of_the_world_certificate() {
    let dir = tempfile::tempdir().unwrap();
    let d = dir.path().to_str().unwrap();
    let err = exec(&["t", "tls", "fingerprint", d], "", None).unwrap_err().to_string();
    assert!(err.contains("not a world directory"), "{err}");
    exec(&["t", "init", d], "", None).unwrap();
    let err = exec(&["t", "tls", "fingerprint", d], "", None).unwrap_err().to_string();
    assert!(err.contains("tls self-signed"), "{err}");
    let made = exec(&["t", "tls", "self-signed", d], "", None).unwrap();
    let printed = exec(&["t", "tls", "fingerprint", d], "", None).unwrap();
    let first = printed.lines().next().unwrap();
    assert!(first.starts_with("tls certificate sha256="), "{printed}");
    assert_eq!(first.len(), "tls certificate sha256=".len() + 64, "{printed}");
    assert!(made.contains(first), "self-signed prints the same line:\n{made}\n{printed}");
    let setup = tls::load(&TlsFiles::in_dir(dir.path())).unwrap();
    assert_eq!(first, tls::certificate_line(&setup.pin));
    assert!(printed.contains(&format!("SHA-256 fingerprint: {}", setup.fingerprint)));
    let cert = dir.path().join("cert.pem");
    let other = exec(
        &["t", "tls", "fingerprint", "/nonexistent", "--cert", cert.to_str().unwrap()],
        "",
        None,
    )
    .unwrap();
    assert_eq!(other, printed);
}

#[test]
fn tls_files_in_the_world_directory() {
    let dir = tempfile::tempdir().unwrap();
    assert_eq!(tls_in_dir(dir.path()).unwrap(), None);
    std::fs::write(dir.path().join("cert.pem"), "x").unwrap();
    let err = tls_in_dir(dir.path()).unwrap_err().to_string();
    assert!(err.contains("key.pem") && err.contains("--no-tls"), "{err}");
    std::fs::write(dir.path().join("key.pem"), "x").unwrap();
    assert_eq!(tls_in_dir(dir.path()).unwrap(), Some(TlsFiles::in_dir(dir.path())));
    std::fs::remove_file(dir.path().join("cert.pem")).unwrap();
    assert!(tls_in_dir(dir.path()).unwrap_err().to_string().contains("cert.pem"));
}

#[test]
fn quiet_stderr_never_fails() {
    let mut w = QuietStderr;
    assert_eq!(w.write(b"").unwrap(), 0);
    w.flush().unwrap();
}

#[test]
fn invite_create_does_not_offer_the_owner_role() {
    let mut cmd = Cli::command();
    let create = cmd.find_subcommand_mut("invite").unwrap().find_subcommand_mut("create").unwrap();
    let help = create.render_long_help().to_string();
    assert!(help.contains("visitor") && help.contains("builder"), "{help}");
    assert!(!help.contains("owner"), "{help}");
    let refused =
        Cli::try_parse_from(["tinyverse-server", "invite", "create", "w", "--role", "owner"]);
    assert!(refused.is_err());
    // `user set-role` still takes it.
    assert!(
        Cli::try_parse_from(["tinyverse-server", "user", "set-role", "w", "u", "owner"]).is_ok()
    );
}

#[cfg(unix)]
#[test]
fn existing_world_files_are_made_private_and_a_password_change_keeps_them_so() {
    use std::os::unix::fs::PermissionsExt;
    let mode = |p: &std::path::Path| std::fs::metadata(p).unwrap().permissions().mode() & 0o777;
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join("w");
    execute(
        Cli::try_parse_from(["tinyverse-server", "init", dir.to_str().unwrap()]).unwrap(),
        &mut Vec::new(),
    )
    .unwrap();
    assert_eq!(mode(&dir), 0o700);
    let paths = WorldDir::new(&dir);
    std::fs::write(dir.join("key.pem"), "k").unwrap();
    std::fs::write(dir.join("cert.pem"), "c").unwrap();
    for f in [paths.toml(), paths.owner_token(), dir.join("key.pem"), dir.join("cert.pem")] {
        std::fs::set_permissions(&f, std::fs::Permissions::from_mode(0o644)).unwrap();
    }
    tighten_world_files(&dir);
    assert_eq!(mode(&paths.toml()), 0o600);
    assert_eq!(mode(&paths.owner_token()), 0o600);
    assert_eq!(mode(&dir.join("key.pem")), 0o600);
    assert_eq!(mode(&dir.join("cert.pem")), 0o644, "the certificate is public");

    password(&dir, false, Some("secret".into()), &mut Vec::new()).unwrap();
    assert_eq!(mode(&paths.toml()), 0o600);
}
