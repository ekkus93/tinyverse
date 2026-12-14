//! Command-line definition and the one-shot and interactive commands.

use std::{io::Write, path::PathBuf};

use clap::{Args, Parser, Subcommand, ValueEnum};

mod asset;
mod bot;
mod common;
mod objects;
mod script;
mod seat;
mod session;
mod smoke;
#[cfg(test)]
mod tests;

pub use asset::AssetCommand;
pub use bot::{BotCommand, Speed};
pub(crate) use common::emit;
pub use common::{
    EXIT_CONNECT, EXIT_FAILED, EXIT_OK, Failure, REPLY_TIMEOUT, ca_certs, client_options,
    random_appearance, read_token_file,
};
pub use objects::{CreateArgs, UpdateArgs, create_spec, update_message};
use objects::{create, delete, touch, update};
pub use script::ScriptCommand;
use seat::{sit, stand};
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
    /// An invite link adds `&invite=<code>` after the pin
    /// (`wss://host:7878/ws#sha256=<hex>&invite=<code>`, made by
    /// `tinyverse-server invite create`): with no --token or --token-file
    /// the invite is redeemed to join, once, and the new session token is
    /// printed to stderr as `session token: <token>` (see --save-token); use
    /// it with --token afterwards. With a token the invite is ignored.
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
    /// After joining by an invite link, write the new session token to this
    /// file (readable by you only).
    #[arg(long, global = true, value_name = "PATH")]
    pub save_token: Option<PathBuf>,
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
        /// Stay in the world when stdin ends, printing events until Ctrl-C or
        /// the server closes (a watcher fed `< /dev/null`). Without it, the
        /// end of stdin leaves, as `/quit` does.
        #[arg(long)]
        stay: bool,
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
        Command::Connect { raw, stay } => connect(g, *raw, *stay, out).await,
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
