//! Command-line definition and the one-shot and interactive commands.

use std::{io::Write, path::PathBuf, time::Duration};

use clap::{Args, Parser, Subcommand, ValueEnum};
use tv_proto::v1::{
    Color, ObjectCreate, ObjectDelete, ObjectSpec, ObjectTouch, ObjectUpdate, Quat, Sit, Stand,
    Vec3, client_message::Body as CBody, server_message::Body as SBody,
};

use crate::{
    client::Client,
    format::object_line,
    parse::{parse_color, parse_material, parse_rotation, parse_scale, parse_shape, parse_vec3},
    repl::default_spec,
};

mod asset;
mod bot;
mod common;
mod script;
mod session;
mod smoke;

pub use asset::AssetCommand;
pub use bot::{BotCommand, Speed};
pub(crate) use common::emit;
use common::join;
pub use common::{
    EXIT_CONNECT, EXIT_FAILED, EXIT_OK, Failure, REPLY_TIMEOUT, ca_certs, client_options,
    random_appearance, read_token_file,
};
pub use script::ScriptCommand;
pub use session::connect_session;
use session::{connect, look, say};
pub use smoke::SmokeArgs;

#[derive(Parser, Debug)]
#[command(
    name = "tv-cli",
    version,
    about = "Tinyverse command-line test client, bot and smoke tester",
    after_help = "Exit status: 0 success, 1 a check or command failed, 2 could not connect or was refused."
)]
pub struct Cli {
    #[command(flatten)]
    pub global: Global,
    #[command(subcommand)]
    pub command: Command,
}

#[derive(Args, Debug, Clone)]
pub struct Global {
    /// WebSocket URL of the server. A wss:// URL may end in
    /// #sha256=<hex>, the SHA-256 of the server's certificate: then exactly
    /// that certificate is accepted, whoever signed it and whatever names it
    /// holds (`tinyverse-server tls fingerprint <world-dir>` prints it).
    #[arg(long, global = true, default_value = "ws://127.0.0.1:7878/ws")]
    pub url: String,
    /// Display name. Defaults to tv-cli-XXXX, or to the stored name when a token is given.
    #[arg(long, global = true)]
    pub name: Option<String>,
    /// The world's join password.
    #[arg(long, global = true)]
    pub password: Option<String>,
    /// Session or agent token.
    #[arg(long, global = true)]
    pub token: Option<String>,
    /// Read the token from a file (surrounding whitespace is ignored).
    #[arg(long, global = true, value_name = "PATH")]
    pub token_file: Option<PathBuf>,
    /// What to announce ourselves as.
    #[arg(long, global = true, value_enum, default_value_t = Kind::Agent)]
    pub kind: Kind,
    /// Use proto3 JSON text frames instead of binary protobuf.
    #[arg(long, global = true)]
    pub json: bool,
    /// More logging; repeat for even more.
    #[arg(short, long, global = true, action = clap::ArgAction::Count)]
    pub verbose: u8,
    /// PEM file of certificates to trust for wss:// in addition to the
    /// public roots, e.g. a self-signed server's cert.pem.
    #[arg(long, global = true, value_name = "PEM")]
    pub ca_file: Option<PathBuf>,
}

#[derive(ValueEnum, Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Human,
    Agent,
}

#[derive(Subcommand, Debug)]
pub enum Command {
    /// Join and print every event; stdin lines are chat or /commands (/help).
    Connect {
        /// Print each message as JSON instead of a readable line.
        #[arg(long)]
        raw: bool,
    },
    /// Join, say something, wait for the echo and leave.
    Say {
        /// The text; several words are joined with spaces.
        #[arg(required = true, num_args = 1..)]
        text: Vec<String>,
        /// Say it in local chat instead of world chat.
        #[arg(long)]
        local: bool,
    },
    /// Join, Observe, print what is nearby and leave.
    Look {
        /// Radius in metres; 0 means the server default.
        #[arg(long, default_value_t = 0.0)]
        radius: f32,
    },
    /// Create an object and print it.
    Create(CreateArgs),
    /// Upload or read an image (an asset, SPEC 21).
    Asset {
        #[command(subcommand)]
        asset: AssetCommand,
    },
    /// Change properties of an object and print the result.
    Update(UpdateArgs),
    /// Delete an object.
    Delete {
        /// Object id.
        id: u64,
    },
    /// Touch an object, as a click in the desktop client does. Only objects
    /// whose script reacts to touch can be touched, from within the world's
    /// touch radius (10 m by default).
    Touch {
        /// Object id.
        id: u64,
    },
    /// Sit on a seat (an object made with --seat true), from within the
    /// world's touch radius (10 m by default); the server places the avatar
    /// on it. Each tv-cli command is a connection of its own, so the avatar
    /// stands up again when the command ends: --hold keeps it seated for a
    /// while first. In `connect`, use /sit and /stand instead.
    Sit {
        /// Object id of the seat.
        id: u64,
        /// Seconds to stay seated before leaving.
        #[arg(long, default_value_t = 0.0, allow_hyphen_values = true)]
        hold: f64,
    },
    /// Stand up from a seat. A fresh connection is never seated, so this
    /// only answers "standing"; it is here for symmetry with /stand.
    Stand,
    /// Read, set or remove the Lua script of an object.
    Script {
        #[command(subcommand)]
        script: ScriptCommand,
    },
    /// Run a bot.
    Bot {
        #[command(subcommand)]
        bot: BotCommand,
    },
    /// End-to-end check of a running server.
    Smoke(SmokeArgs),
}

#[derive(Args, Debug, Clone)]
pub struct CreateArgs {
    /// box, sphere, cylinder, cone, wedge or plane.
    #[arg(long, default_value = "box", value_parser = parse_shape_arg)]
    pub shape: i32,
    /// Centre, x,y,z.
    #[arg(long = "pos", value_parser = parse_vec3, allow_hyphen_values = true)]
    pub position: Vec3,
    /// Quaternion x,y,z,w or Euler degrees x,y,z.
    #[arg(long = "rot", value_parser = parse_rotation, allow_hyphen_values = true)]
    pub rotation: Option<Quat>,
    /// Size in metres: one number or x,y,z. Default 1.
    #[arg(long, value_parser = parse_scale, allow_hyphen_values = true)]
    pub scale: Option<Vec3>,
    /// #rrggbb[aa] or r,g,b[,a] in 0..1 (both sRGB). Default light grey.
    #[arg(long, value_parser = parse_color)]
    pub color: Option<Color>,
    /// matte, glossy, metal, glass or emissive.
    #[arg(long, default_value = "matte", value_parser = parse_material_arg)]
    pub material: i32,
    /// Optional label.
    #[arg(long = "object-name", value_name = "NAME", default_value = "")]
    pub object_name: String,
    /// An asset (an uploaded image) on the object's surface, tinted by the colour (SPEC 21).
    #[arg(long, value_name = "ASSET", default_value = "")]
    pub texture: String,
    /// A mesh asset (an uploaded GLB file) drawn instead of the shape (SPEC 22).
    #[arg(long, value_name = "ASSET", default_value = "")]
    pub mesh: String,
    /// Whether avatars collide with it.
    #[arg(long, default_value_t = true, action = clap::ArgAction::Set)]
    pub solid: bool,
    /// Whether only its owner (and world owners) may edit it.
    #[arg(long, default_value_t = false, action = clap::ArgAction::Set)]
    pub locked: bool,
    /// Floating text shown above the object (at most 100 characters by default).
    #[arg(long, value_name = "TEXT", default_value = "")]
    pub text: String,
    /// Avatars can sit on it (`--seat` alone means true). The avatar sits on
    /// the middle of its top, facing the way the object faces (its yaw).
    #[arg(long, default_value_t = false, num_args = 0..=1, default_missing_value = "true",
          action = clap::ArgAction::Set)]
    pub seat: bool,
    /// Make it water (`--water` alone means true): avatars pass into it and
    /// swim at its top, whatever `--solid` says.
    #[arg(long, default_value_t = false, num_args = 0..=1, default_missing_value = "true",
          action = clap::ArgAction::Set)]
    pub water: bool,
}

#[derive(Args, Debug, Clone)]
pub struct UpdateArgs {
    /// Object id.
    pub id: u64,
    #[arg(long, value_parser = parse_shape_arg)]
    pub shape: Option<i32>,
    #[arg(long = "pos", value_parser = parse_vec3, allow_hyphen_values = true)]
    pub position: Option<Vec3>,
    #[arg(long = "rot", value_parser = parse_rotation, allow_hyphen_values = true)]
    pub rotation: Option<Quat>,
    #[arg(long, value_parser = parse_scale, allow_hyphen_values = true)]
    pub scale: Option<Vec3>,
    #[arg(long, value_parser = parse_color)]
    pub color: Option<Color>,
    #[arg(long, value_parser = parse_material_arg)]
    pub material: Option<i32>,
    /// New label; an empty string clears it.
    #[arg(long = "object-name", value_name = "NAME")]
    pub object_name: Option<String>,
    #[arg(long, action = clap::ArgAction::Set)]
    pub solid: Option<bool>,
    #[arg(long, action = clap::ArgAction::Set)]
    pub locked: Option<bool>,
    /// New floating text; an empty string removes it.
    #[arg(long, value_name = "TEXT")]
    pub text: Option<String>,
    /// Make it a seat or not (`--seat` alone means true). Clearing it stands
    /// up whoever sits on it.
    #[arg(long, num_args = 0..=1, default_missing_value = "true", action = clap::ArgAction::Set)]
    pub seat: Option<bool>,
    /// Make it water or not (`--water` alone means true).
    #[arg(long, num_args = 0..=1, default_missing_value = "true", action = clap::ArgAction::Set)]
    pub water: Option<bool>,
}

fn parse_shape_arg(s: &str) -> Result<i32, String> {
    parse_shape(s).map(|v| v as i32)
}

fn parse_material_arg(s: &str) -> Result<i32, String> {
    parse_material(s).map(|v| v as i32)
}

/// Parses arguments and runs; returns the process exit code.
pub async fn run_args<I, T>(args: I, out: &mut dyn Write) -> i32
where
    I: IntoIterator<Item = T>,
    T: Into<std::ffi::OsString> + Clone,
{
    run_args_with(args, out, &mut std::io::stderr()).await
}

/// [`run_args`] with the diagnostics (stderr) written to `err`.
pub async fn run_args_with<I, T>(args: I, out: &mut dyn Write, err: &mut dyn Write) -> i32
where
    I: IntoIterator<Item = T>,
    T: Into<std::ffi::OsString> + Clone,
{
    match Cli::try_parse_from(args) {
        Ok(cli) => run_with(cli, out, err).await,
        Err(e) => {
            let code = if e.use_stderr() { EXIT_FAILED } else { EXIT_OK };
            let _ = e.print();
            code
        }
    }
}

/// Runs a parsed command line; returns the process exit code. Errors are
/// printed to stderr, results to `out`.
pub async fn run(cli: Cli, out: &mut dyn Write) -> i32 {
    run_with(cli, out, &mut std::io::stderr()).await
}

/// [`run`] with the diagnostics (stderr) written to `err`.
pub async fn run_with(cli: Cli, out: &mut dyn Write, err: &mut dyn Write) -> i32 {
    match execute(cli, out, err).await {
        Ok(()) => EXIT_OK,
        Err(f) => {
            let (Failure::Connect(m) | Failure::Failed(m)) = &f;
            emit(err, format!("tv-cli: {m}"));
            f.exit_code()
        }
    }
}

async fn execute(cli: Cli, out: &mut dyn Write, err: &mut dyn Write) -> Result<(), Failure> {
    let g = &cli.global;
    match &cli.command {
        Command::Connect { raw } => connect(g, *raw, out).await,
        Command::Say { text, local } => say(g, &text.join(" "), *local, out).await,
        Command::Look { radius } => look(g, *radius, out).await,
        Command::Create(a) => create(g, a, out).await,
        Command::Update(a) => update(g, a, out).await,
        Command::Delete { id } => delete(g, *id, out).await,
        Command::Touch { id } => touch(g, *id, out).await,
        Command::Sit { id, hold } => sit(g, *id, *hold, out).await,
        Command::Stand => stand(g, out).await,
        Command::Asset { asset } => asset::asset(g, asset, out).await,
        Command::Script { script } => script::script(g, script, out, err).await,
        Command::Bot { bot } => bot::bot(g, bot, out).await,
        Command::Smoke(a) => smoke::smoke(g, a, out).await,
    }
}

/// The spec `create` sends for its flags.
pub fn create_spec(a: &CreateArgs) -> ObjectSpec {
    let mut spec = default_spec(tv_proto::v1::Shape::Box, a.position);
    spec.shape = a.shape;
    spec.name = a.object_name.clone();
    spec.texture = a.texture.clone();
    spec.mesh = a.mesh.clone();
    if let Some(r) = a.rotation {
        spec.rotation = Some(r);
    }
    if let Some(s) = a.scale {
        spec.scale = Some(s);
    }
    if let Some(c) = a.color {
        spec.color = Some(c);
    }
    spec.material = a.material;
    spec.solid = a.solid;
    spec.locked = a.locked;
    spec.text = a.text.clone();
    spec.seat = a.seat;
    spec.water = a.water;
    spec
}

/// The update `update` sends for its flags: only the given fields are set.
pub fn update_message(a: &UpdateArgs) -> ObjectUpdate {
    ObjectUpdate {
        id: a.id,
        name: a.object_name.clone(),
        shape: a.shape,
        position: a.position,
        rotation: a.rotation,
        scale: a.scale,
        color: a.color,
        material: a.material,
        solid: a.solid,
        locked: a.locked,
        text: a.text.clone(),
        seat: a.seat,
        water: a.water,
        texture: None,
        mesh: None,
    }
}

async fn object_request(g: &Global, body: CBody, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply = client.request(body, REPLY_TIMEOUT).await;
    let result = match reply {
        Ok(m) => match &m.body {
            Some(SBody::ObjectCreated(c)) => {
                emit(out, object_line(&c.object.clone().unwrap_or_default()));
                Ok(())
            }
            Some(SBody::ObjectUpdated(u)) => {
                emit(out, object_line(&u.object.clone().unwrap_or_default()));
                Ok(())
            }
            Some(SBody::ObjectDeleted(d)) => {
                emit(out, format!("deleted object {}", d.id));
                Ok(())
            }
            Some(SBody::Ack(_)) => {
                emit(out, "ok");
                Ok(())
            }
            other => Err(Failure::Failed(format!(
                "unexpected reply {}",
                crate::client::body_name(other)
            ))),
        },
        Err(e) => Err(e.into()),
    };
    client.close().await;
    result
}

async fn create(g: &Global, a: &CreateArgs, out: &mut dyn Write) -> Result<(), Failure> {
    let body = CBody::ObjectCreate(ObjectCreate { spec: Some(create_spec(a)) });
    object_request(g, body, out).await
}

async fn update(g: &Global, a: &UpdateArgs, out: &mut dyn Write) -> Result<(), Failure> {
    object_request(g, CBody::ObjectUpdate(update_message(a)), out).await
}

async fn delete(g: &Global, id: u64, out: &mut dyn Write) -> Result<(), Failure> {
    object_request(g, CBody::ObjectDelete(ObjectDelete { id }), out).await
}

async fn touch(g: &Global, id: u64, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply =
        client.request(CBody::ObjectTouch(ObjectTouch { member: 0, object_id: id }), REPLY_TIMEOUT);
    let result = match reply.await {
        Ok(m) => match &m.body {
            Some(SBody::Ack(_)) => {
                emit(out, format!("touched object {id}"));
                Ok(())
            }
            other => Err(Failure::Failed(format!(
                "expected Ack, got {}",
                crate::client::body_name(other)
            ))),
        },
        Err(e) => Err(e.into()),
    };
    client.close().await;
    result
}

async fn sit(g: &Global, id: u64, hold: f64, out: &mut dyn Write) -> Result<(), Failure> {
    if !(hold.is_finite() && hold >= 0.0) {
        return Err(Failure::Failed("--hold must be a number of seconds, 0 or more".into()));
    }
    let hold = Duration::from_secs_f64(hold);
    let mut client = join(g).await?;
    let result = sit_on(&mut client, id, hold, out).await;
    client.close().await;
    result
}

/// Sits, waits for the server to place the avatar and prints where it is.
async fn sit_on(
    client: &mut Client,
    id: u64,
    hold: Duration,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    let reply = client.request(CBody::Sit(Sit { object_id: id }), REPLY_TIMEOUT).await?;
    if !matches!(reply.body, Some(SBody::Ack(_))) {
        return Err(Failure::Failed(format!(
            "expected Ack, got {}",
            crate::client::body_name(&reply.body)
        )));
    }
    let me = client.avatar_id();
    let placed = client
        .wait_for(REPLY_TIMEOUT, "the seated avatar state", |m| {
            seated_state(m, me).is_some_and(|t| t.seated_on == id)
        })
        .await?;
    let t = seated_state(&placed, me).unwrap_or_default();
    emit(
        out,
        format!(
            "sitting on object {id} at {} facing yaw {:.0}",
            crate::format::vec(&t.position),
            t.yaw
        ),
    );
    if !hold.is_zero() {
        tokio::time::sleep(hold).await;
    }
    Ok(())
}

/// The transform of `avatar` in an `AvatarStates` message, if it holds one.
fn seated_state(
    m: &tv_proto::v1::ServerMessage,
    avatar: u64,
) -> Option<tv_proto::v1::AvatarTransform> {
    match &m.body {
        Some(SBody::AvatarStates(s)) => {
            s.states.iter().find(|e| e.avatar_id == avatar).and_then(|e| e.transform.clone())
        }
        _ => None,
    }
}

async fn stand(g: &Global, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply = client.request(CBody::Stand(Stand {}), REPLY_TIMEOUT).await;
    client.close().await;
    match reply?.body {
        Some(SBody::Ack(_)) => {
            emit(out, "standing");
            Ok(())
        }
        other => {
            Err(Failure::Failed(format!("expected Ack, got {}", crate::client::body_name(&other))))
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
        let Command::Update(a) = parse(&["update", "3", "--solid", "true"]).command else {
            panic!()
        };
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
        let Command::Create(a) = parse(&["create", "--seat", "false", "--pos", "0,0,0"]).command
        else {
            panic!()
        };
        assert!(!create_spec(&a).seat);
        let Command::Create(a) = parse(&["create", "--pos", "0,0,0"]).command else { panic!() };
        assert!(!create_spec(&a).seat, "not a seat by default");
        let Command::Update(a) = parse(&["update", "3", "--seat"]).command else { panic!() };
        assert_eq!(update_message(&a).seat, Some(true));
        let Command::Update(a) = parse(&["update", "3", "--seat", "false"]).command else {
            panic!()
        };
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
        let Command::Update(a) = parse(&["update", "3", "--water", "false"]).command else {
            panic!()
        };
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
}
