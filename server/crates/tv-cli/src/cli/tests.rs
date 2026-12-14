//! Argument-parsing tests.

use super::*;
use tv_proto::v1::Vec3;

fn parse(args: &[&str]) -> Cli {
    Cli::try_parse_from(std::iter::once("tv-cli").chain(args.iter().copied())).unwrap()
}

#[test]
fn global_flags_anywhere() {
    let cli = parse(&["say", "hi", "there", "--local", "--json", "--url", "ws://x:1/ws"]);
    assert!(cli.global.json);
    assert_eq!(cli.global.url, "ws://x:1/ws");
    let Command::Say { text, local } = cli.command else { panic!() };
    assert_eq!(text, ["hi", "there"]);
    assert!(local);
}

#[test]
fn create_flags_with_negative_vectors() {
    let cli = parse(&[
        "create",
        "--shape",
        "cone",
        "--pos",
        "-1,0.5,-2",
        "--scale",
        "2",
        "--rot",
        "0,90,0",
        "--color",
        "#ff0000",
        "--material",
        "metal",
        "--object-name",
        "c",
        "--solid",
        "false",
        "--locked",
        "true",
    ]);
    let Command::Create(a) = cli.command else { panic!() };
    let s = create_spec(&a);
    assert_eq!(s.shape, tv_proto::v1::Shape::Cone as i32);
    assert_eq!(s.position, Some(Vec3 { x: -1.0, y: 0.5, z: -2.0 }));
    assert_eq!(s.scale, Some(Vec3 { x: 2.0, y: 2.0, z: 2.0 }));
    assert!((s.rotation.unwrap().y - std::f32::consts::FRAC_1_SQRT_2).abs() < 1e-4);
    assert_eq!(s.material, tv_proto::v1::Material::Metal as i32);
    assert_eq!(s.name, "c");
    assert!(!s.solid);
    assert!(s.locked);
}

#[test]
fn update_sets_only_given_fields() {
    let cli = parse(&["update", "7", "--color", "#00ff00", "--solid", "false"]);
    let Command::Update(a) = cli.command else { panic!() };
    let u = update_message(&a);
    assert_eq!(u.id, 7);
    assert_eq!(u.solid, Some(false));
    assert!(u.color.is_some());
    assert_eq!((u.name, u.shape, u.position, u.locked), (None, None, None, None));
}

#[test]
fn floating_text_and_script_commands() {
    let Command::Create(a) = parse(&["create", "--pos", "0,1,0", "--text", "Open me"]).command
    else {
        panic!()
    };
    assert_eq!(create_spec(&a).text, "Open me");
    let Command::Update(a) = parse(&["update", "3", "--text", ""]).command else { panic!() };
    assert_eq!(update_message(&a).text.as_deref(), Some(""));
    let Command::Update(a) = parse(&["update", "3", "--solid", "true"]).command else { panic!() };
    assert_eq!(update_message(&a).text, None);
    let Command::Touch { id: 9 } = parse(&["touch", "9"]).command else { panic!() };
    let Command::Sit { id: 9, hold } = parse(&["sit", "9"]).command else { panic!() };
    assert_eq!(hold, 0.0);
    let Command::Sit { id: 4, hold } = parse(&["sit", "4", "--hold", "2.5"]).command else {
        panic!()
    };
    assert_eq!(hold, 2.5);
    let Command::Stand = parse(&["stand"]).command else { panic!() };
    let Command::Script { script: ScriptCommand::Set { id: 9, file } } =
        parse(&["script", "set", "9", "-"]).command
    else {
        panic!()
    };
    assert_eq!(file, PathBuf::from("-"));
    let Command::Script { script: ScriptCommand::Get { id: 9 } } =
        parse(&["script", "get", "9"]).command
    else {
        panic!()
    };
    let Command::Script { script: ScriptCommand::Remove { id: 9 } } =
        parse(&["script", "remove", "9"]).command
    else {
        panic!()
    };
}

#[test]
fn seats() {
    let Command::Create(a) = parse(&["create", "--pos", "0,0.4,0", "--seat"]).command else {
        panic!()
    };
    assert!(create_spec(&a).seat);
    let Command::Create(a) = parse(&["create", "--seat", "false", "--pos", "0,0,0"]).command else {
        panic!()
    };
    assert!(!create_spec(&a).seat);
    let Command::Create(a) = parse(&["create", "--pos", "0,0,0"]).command else { panic!() };
    assert!(!create_spec(&a).seat, "not a seat by default");
    let Command::Update(a) = parse(&["update", "3", "--seat"]).command else { panic!() };
    assert_eq!(update_message(&a).seat, Some(true));
    let Command::Update(a) = parse(&["update", "3", "--seat", "false"]).command else { panic!() };
    assert_eq!(update_message(&a).seat, Some(false));
    let Command::Update(a) = parse(&["update", "3", "--text", "x"]).command else { panic!() };
    assert_eq!(update_message(&a).seat, None);
}

#[test]
fn water() {
    let Command::Create(a) = parse(&["create", "--pos", "0,0.4,0", "--water"]).command else {
        panic!()
    };
    assert!(create_spec(&a).water);
    let Command::Create(a) = parse(&["create", "--pos", "0,0,0"]).command else { panic!() };
    assert!(!create_spec(&a).water, "not water by default");
    let Command::Update(a) = parse(&["update", "3", "--water", "false"]).command else { panic!() };
    assert_eq!(update_message(&a).water, Some(false));
    let Command::Update(a) = parse(&["update", "3", "--water"]).command else { panic!() };
    assert_eq!(update_message(&a).water, Some(true));
    let Command::Update(a) = parse(&["update", "3", "--seat"]).command else { panic!() };
    assert_eq!(update_message(&a).water, None);
}

#[test]
fn bad_values_are_usage_errors() {
    for args in [
        &["create"][..],
        &["create", "--pos", "1,2"],
        &["create", "--pos", "0,0,0", "--shape", "cube"],
        &["update", "x"],
        &["bot", "circle", "--speed", "warp"],
        &["--kind", "robot", "connect"],
        &["touch"],
        &["touch", "x"],
        &["sit"],
        &["sit", "x"],
        &["stand", "3"],
        &["create", "--pos", "0,0,0", "--seat", "maybe"],
        &["create", "--pos", "0,0,0", "--water", "wet"],
        &["script", "set", "4"],
        &["script", "get"],
        &["script", "frob", "4"],
    ] {
        let r = Cli::try_parse_from(std::iter::once("tv-cli").chain(args.iter().copied()));
        assert!(r.is_err(), "{args:?} parsed");
    }
}

#[test]
fn asset_names_do_not_become_the_display_name() {
    let cli = parse(&["asset", "get", "af8-small", "out.png"]);
    assert_eq!(cli.global.name, None);
    let Command::Asset { asset: AssetCommand::Get { name, file } } = cli.command else { panic!() };
    assert_eq!(name, "af8-small");
    assert_eq!(file, std::path::PathBuf::from("out.png"));

    let cli = parse(&["--name", "Bob", "asset", "put", "sign", "a.png"]);
    assert_eq!(cli.global.name.as_deref(), Some("Bob"));
    let Command::Asset { asset: AssetCommand::Put { name, .. } } = cli.command else { panic!() };
    assert_eq!(name, "sign");
}

/// A subcommand argument whose id equals a global option's shares its value
/// with it: `asset get <name>` once set the display name.
#[test]
fn no_subcommand_argument_shares_an_id_with_a_global_option() {
    use clap::CommandFactory;
    let root = Cli::command();
    let globals: Vec<String> = root
        .get_arguments()
        .filter(|a| a.is_global_set())
        .map(|a| a.get_id().to_string())
        .collect();
    assert!(globals.contains(&"name".to_string()));
    fn walk(cmd: &clap::Command, path: &str, globals: &[String], clashes: &mut Vec<String>) {
        for sub in cmd.get_subcommands() {
            let p = format!("{path} {}", sub.get_name());
            for a in sub.get_arguments() {
                if globals.iter().any(|g| g == a.get_id().as_str()) {
                    clashes.push(format!("{p}: {}", a.get_id()));
                }
            }
            walk(sub, &p, globals, clashes);
        }
    }
    let mut clashes = Vec::new();
    walk(&root, "tv-cli", &globals, &mut clashes);
    assert!(clashes.is_empty(), "arguments sharing a global id: {clashes:?}");
}
