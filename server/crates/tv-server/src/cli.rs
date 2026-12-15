//! The `tinyverse-server` command line.

use std::ffi::OsString;
use std::io::{BufRead, IsTerminal, Write};
use std::net::{IpAddr, SocketAddr};
use std::path::{Path, PathBuf};
use std::time::Duration;

use anyhow::{Context, bail};
use clap::{Parser, Subcommand, ValueEnum};
use tv_store::{InviteError, InviteRecord, InviteState, Store, UserRecord};
use tv_world::{ClientKind, UserId};

use crate::config::{
    PublicAddress, RoleName, WorldDir, WorldFile, edit_password_hash, world_exists,
};
use crate::hub::{self, HubTiming};
use crate::template;
use crate::terrain;
use crate::tls::{self, TlsFiles};
use crate::{Tuning, auth, now_ms};

/// The environment variable `init` and `password --set-from-env` read the
/// join password from.
pub const PASSWORD_ENV: &str = "TINYVERSE_PASSWORD";

const RUN_NOTE: &str = "Prints `listening on ws://<addr>/ws` (or `wss://` with TLS) on stdout once \
                        it accepts connections. TLS is used when --tls-cert and --tls-key are \
                        given, or when the world directory holds cert.pem and key.pem (see \
                        `tinyverse-server tls self-signed`, or pass --self-signed); --no-tls \
                        refuses it. With TLS, `tls certificate sha256=<hex>` comes first, and \
                        `join with wss://<address>:<port>/ws#sha256=<hex>` lines follow: \
                        addresses with the certificate pinned, for guests to paste.";

const STORE_NOTE: &str = "These commands edit world.db directly and may be used while the server \
                          runs; a running server notices a ban, a revoked token or a new role within a few \
                          seconds, disconnects the user or updates their role, and applies the \
                          rest (such as a lifted ban) at their next join.";

#[derive(Debug, Parser)]
#[command(name = "tinyverse-server", version, about = "Host a Tinyverse world")]
pub struct Cli {
    /// More log output (-v debug, -vv trace). RUST_LOG overrides this.
    #[arg(short, long, action = clap::ArgAction::Count, global = true)]
    pub verbose: u8,
    #[command(subcommand)]
    pub command: Cmd,
}

#[derive(Debug, Subcommand)]
pub enum Cmd {
    /// Create a new world directory with world.toml, world.db and an owner token.
    Init {
        /// The directory to create. Must not already hold a world.
        dir: PathBuf,
        /// World name (default: the directory name).
        #[arg(long)]
        name: Option<String>,
        #[arg(long)]
        description: Option<String>,
        /// Join password for visitors without a token. Visible to other local
        /// users in the process list; prefer --password-stdin or the
        /// TINYVERSE_PASSWORD environment variable, which is used when neither
        /// flag is given.
        #[arg(long, value_name = "PASSWORD", conflicts_with = "password_stdin")]
        password: Option<String>,
        /// Read the join password from the first line of stdin.
        #[arg(long)]
        password_stdin: bool,
        /// Start from a ready-made place (see `template list`). Its name and
        /// description are used unless --name or --description is given.
        #[arg(long, value_name = "NAME", default_value = template::DEFAULT_TEMPLATE)]
        template: String,
    },
    /// The ready-made places `init --template` can start a world from.
    Template {
        #[command(subcommand)]
        command: TemplateCmd,
    },
    /// Serve a world until SIGINT or SIGTERM, then save it and exit 0 (1 if
    /// the save did not finish in time; the error says what was lost).
    #[command(after_help = RUN_NOTE)]
    Run {
        dir: PathBuf,
        #[arg(long, default_value_t = tv_proto::DEFAULT_PORT)]
        port: u16,
        #[arg(long, default_value = "0.0.0.0")]
        bind: IpAddr,
        /// PEM certificate chain to serve wss:// and HTTPS with (needs --tls-key).
        #[arg(long, value_name = "PEM", requires = "tls_key", conflicts_with = "no_tls")]
        tls_cert: Option<PathBuf>,
        /// PEM private key of --tls-cert.
        #[arg(long, value_name = "PEM", requires = "tls_cert", conflicts_with = "no_tls")]
        tls_key: Option<PathBuf>,
        /// Serve plain ws:// even if the world directory holds cert.pem and key.pem.
        #[arg(long)]
        no_tls: bool,
        /// Serve wss:// with the world directory's cert.pem and key.pem,
        /// creating a self-signed pair first if there is none.
        #[arg(long, conflicts_with_all = ["no_tls", "tls_cert"])]
        self_signed: bool,
        /// Internet mode for this run, as `internet = true` in world.toml
        /// does: needs TLS, and remote addresses join only by token or
        /// invite, never the password.
        #[arg(long)]
        internet: bool,
        /// Run no object scripts this time, as `scripts = false` in
        /// world.toml does: nothing is touchable and ScriptSet is refused.
        /// Stored scripts are kept and can still be read.
        #[arg(long)]
        no_scripts: bool,
        /// How long the save at shutdown goes on retrying writes the
        /// database rejects, and waiting for it, before the server gives up,
        /// logs what was not saved and exits 1.
        #[arg(long, value_name = "SECS", default_value_t = hub::FINAL_SAVE.as_secs_f64(),
              value_parser = parse_secs)]
        final_save_secs: f64,
    },
    /// Manage the world's TLS certificate.
    Tls {
        #[command(subcommand)]
        command: TlsCmd,
    },
    /// Manage login tokens (for agents, or to invite people).
    #[command(after_help = STORE_NOTE)]
    Token {
        #[command(subcommand)]
        command: TokenCmd,
    },
    /// Make, list and revoke invite links: single-use, expiring ways to join.
    #[command(after_help = STORE_NOTE)]
    Invite {
        #[command(subcommand)]
        command: InviteCmd,
    },
    /// Manage users: roles and bans.
    #[command(after_help = STORE_NOTE)]
    User {
        #[command(subcommand)]
        command: UserCmd,
    },
    /// Give the world hills and valleys, or take them away (SPEC 23). Takes
    /// effect when the world next starts; not while it is running.
    Terrain {
        #[command(subcommand)]
        command: TerrainCmd,
    },
    /// Show, set or clear the world's join password. Takes effect at the next start.
    #[command(group = clap::ArgGroup::new("action").multiple(false))]
    Password {
        dir: PathBuf,
        /// Remove the password.
        #[arg(long, group = "action")]
        clear: bool,
        /// Set a new password. Visible to other local users in the process
        /// list; prefer --set-stdin or --set-from-env.
        #[arg(long, value_name = "PASSWORD", group = "action")]
        set: Option<String>,
        /// Set the password to the first line of stdin.
        #[arg(long, group = "action")]
        set_stdin: bool,
        /// Set the password to the value of TINYVERSE_PASSWORD.
        #[arg(long, group = "action")]
        set_from_env: bool,
    },
}

/// The roles an invite can grant: never `owner`.
#[derive(Clone, Copy, Debug, PartialEq, Eq, clap::ValueEnum)]
pub enum InviteRole {
    Visitor,
    Builder,
}

impl From<InviteRole> for RoleName {
    fn from(value: InviteRole) -> Self {
        match value {
            InviteRole::Visitor => RoleName::Visitor,
            InviteRole::Builder => RoleName::Builder,
        }
    }
}

#[derive(Debug, Subcommand)]
pub enum TemplateCmd {
    /// Print each template's name and description.
    List {
        /// Print JSON instead: `{"templates": [{"name", "title", "description",
        /// "objects"}, ...]}`, in display order.
        #[arg(long)]
        json: bool,
    },
}

#[derive(Debug, Subcommand)]
pub enum TerrainCmd {
    /// Make the terrain from a greyscale PNG (8 or 16 bits), seen from above
    /// with +x to the right and +z up the picture: black is the lowest point,
    /// white the highest. It is stretched over the whole ground square.
    Import {
        dir: PathBuf,
        png: PathBuf,
        /// How far white is above black, in metres.
        #[arg(long)]
        height: f32,
        /// The height of black, in metres (below 0 is under the sea of the
        /// `water` ground).
        #[arg(long, default_value_t = 0.0, allow_negative_numbers = true)]
        base: f32,
        /// The terrain asset's name.
        #[arg(long, default_value = terrain::DEFAULT_NAME)]
        name: String,
    },
    /// Make rolling hills from a seed: the same seed gives the same hills.
    Generate {
        dir: PathBuf,
        #[arg(long, default_value_t = 1)]
        seed: u32,
        /// The highest the hills rise, in metres.
        #[arg(long, default_value_t = 8.0)]
        height: f32,
        /// Ground within this many metres of the origin stays flat at y = 0.
        #[arg(long, default_value_t = 20.0)]
        flat: f32,
        /// The terrain asset's name.
        #[arg(long, default_value = terrain::DEFAULT_NAME)]
        name: String,
    },
    /// Go back to the flat ground.
    Clear { dir: PathBuf },
}

#[derive(Debug, Subcommand)]
pub enum TlsCmd {
    /// Write a self-signed cert.pem (public, world-readable) and key.pem
    /// (private, mode 0600) into the world directory; `run` then serves wss://
    /// with them. It is valid for localhost, 127.0.0.1, ::1 and this
    /// machine's current network addresses. Guests trust it by its SHA-256
    /// fingerprint: give them the `wss://…#sha256=<hex>` address `run` prints.
    SelfSigned {
        dir: PathBuf,
        /// A further DNS name or IP address the certificate is valid for.
        /// Repeat for several.
        #[arg(long = "host", value_name = "NAME_OR_IP")]
        hosts: Vec<String>,
        /// Replace an existing cert.pem and key.pem.
        #[arg(long)]
        force: bool,
    },
    /// Print the SHA-256 fingerprint of the world's cert.pem: first as
    /// `tls certificate sha256=<hex>` (the pin guests put after `#` in the
    /// address), then as colon-separated hex.
    Fingerprint {
        dir: PathBuf,
        /// A certificate file other than the world directory's cert.pem.
        #[arg(long, value_name = "PEM")]
        cert: Option<PathBuf>,
    },
}

#[derive(Debug, Subcommand)]
pub enum TokenCmd {
    /// Create a user and print its login token (shown only once).
    Create {
        dir: PathBuf,
        #[arg(long)]
        name: String,
        #[arg(long, value_enum, default_value_t = RoleName::Builder)]
        role: RoleName,
        #[arg(long, value_enum, default_value_t = KindName::Agent)]
        kind: KindName,
    },
    /// List users that have a login token.
    List { dir: PathBuf },
    /// Make a user's token useless. The user and their objects stay.
    Revoke { dir: PathBuf, user_id: String },
}

#[derive(Debug, Subcommand)]
pub enum InviteCmd {
    /// Make an invite and print its link, once. Needs a certificate (`tls
    /// self-signed`) and an address: --address or `public_address` in
    /// world.toml.
    Create {
        dir: PathBuf,
        /// A label for you, such as the friend's name. Not their display name.
        #[arg(long, default_value = "")]
        note: String,
        /// The role the new user gets (default: the world's default_role).
        #[arg(long, value_enum)]
        role: Option<InviteRole>,
        /// How long the invite works: 1h to 30d, written 90m, 12h or 7d.
        #[arg(long, value_name = "DURATION", default_value = "7d")]
        expires: String,
        /// The host or host:port friends reach this world at (default:
        /// `public_address`; the port defaults to 7878).
        #[arg(long, value_name = "HOST[:PORT]")]
        address: Option<String>,
        /// Print `{"id", "link", "expires", "expires_ms"}` as JSON.
        #[arg(long)]
        json: bool,
    },
    /// List invites with their state; never the codes.
    List {
        dir: PathBuf,
        /// Print JSON instead.
        #[arg(long)]
        json: bool,
    },
    /// Revoke an invite that nobody has redeemed yet.
    Revoke { dir: PathBuf, id: String },
}

#[derive(Debug, Subcommand)]
pub enum UserCmd {
    /// List every user of the world.
    List { dir: PathBuf },
    /// Change a user's role.
    SetRole {
        dir: PathBuf,
        user_id: String,
        #[arg(value_enum)]
        role: RoleName,
    },
    /// Refuse a user from now on. Kick them from a running server with Admin.
    Ban {
        dir: PathBuf,
        user_id: String,
        #[arg(long, default_value = "")]
        reason: String,
    },
    /// Allow a banned user again.
    Unban { dir: PathBuf, user_id: String },
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, ValueEnum)]
pub enum KindName {
    Agent,
    Human,
}

impl From<KindName> for ClientKind {
    fn from(value: KindName) -> Self {
        match value {
            KindName::Agent => ClientKind::Agent,
            KindName::Human => ClientKind::Human,
        }
    }
}

/// Sets up logging to stderr: `RUST_LOG` if set, else from `-v`.
pub fn init_logging(verbose: u8) {
    use tracing_subscriber::EnvFilter;
    let default = match verbose {
        0 => "info",
        1 => "debug",
        _ => "trace",
    };
    // Mono's SslStream (the Unity client) sends an IP address as SNI, which
    // rustls ignores with a warning on every connection: not worth a line.
    let default = format!("{default},rustls::msgs::handshake=error");
    let filter = EnvFilter::try_from_default_env().unwrap_or_else(|_| EnvFilter::new(default));
    // A dead stderr (the process that launched us crashed) must never panic:
    // by default tracing-subscriber reports a failed write with `eprintln!`,
    // which panics on a broken pipe, so turn that off and swallow errors.
    let _ = tracing_subscriber::fmt()
        .with_env_filter(filter)
        .with_writer(|| QuietStderr)
        .with_ansi(std::io::stderr().is_terminal())
        .log_internal_errors(false)
        .try_init();
}

/// Standard error that reports every write as done, so a closed pipe is
/// silently ignored instead of failing (and maybe panicking) the caller.
pub struct QuietStderr;

impl Write for QuietStderr {
    fn write(&mut self, buf: &[u8]) -> std::io::Result<usize> {
        let _ = std::io::stderr().write_all(buf);
        Ok(buf.len())
    }
    fn flush(&mut self) -> std::io::Result<()> {
        let _ = std::io::stderr().flush();
        Ok(())
    }
}

/// Where commands read passwords from besides their arguments.
pub struct Inputs<'a> {
    pub stdin: &'a mut dyn BufRead,
    /// The value of `TINYVERSE_PASSWORD`, if set.
    pub env_password: Option<OsString>,
}

/// Where a password comes from.
enum Source {
    Arg(String),
    Stdin,
    Env,
}

/// A number of seconds, from 0 to a day.
fn parse_secs(text: &str) -> Result<f64, String> {
    match text.parse::<f64>() {
        Ok(secs) if (0.0..=86_400.0).contains(&secs) => Ok(secs),
        _ => Err(format!("{text:?} is not a number of seconds from 0 to 86400")),
    }
}

fn read_password(source: Source, inputs: &mut Inputs<'_>) -> anyhow::Result<String> {
    let password = match source {
        Source::Arg(pw) => pw,
        Source::Stdin => read_line(inputs.stdin)?,
        Source::Env => match inputs.env_password.take() {
            None => bail!("{PASSWORD_ENV} is not set"),
            Some(value) => value
                .into_string()
                .map_err(|_| anyhow::anyhow!("{PASSWORD_ENV} is not valid UTF-8"))?,
        },
    };
    if password.is_empty() {
        bail!("the password must not be empty");
    }
    Ok(password)
}

/// One line of input without its line ending.
pub fn read_line(input: &mut dyn BufRead) -> anyhow::Result<String> {
    let mut line = String::new();
    if input.read_line(&mut line).context("cannot read the password from stdin")? == 0 {
        bail!("no password on stdin");
    }
    if line.ends_with('\n') {
        line.pop();
        if line.ends_with('\r') {
            line.pop();
        }
    }
    Ok(line)
}

/// Runs one command with the process's stdin and environment. Normal output
/// goes to `out`.
pub fn execute(cli: Cli, out: &mut dyn Write) -> anyhow::Result<()> {
    let stdin = std::io::stdin();
    let mut lock = stdin.lock();
    let mut inputs = Inputs { stdin: &mut lock, env_password: std::env::var_os(PASSWORD_ENV) };
    execute_with(cli, &mut inputs, out)
}

/// Runs one command, reading passwords from `inputs` only.
pub fn execute_with(cli: Cli, inputs: &mut Inputs<'_>, out: &mut dyn Write) -> anyhow::Result<()> {
    match cli.command {
        Cmd::Init { dir, name, description, password, password_stdin, template } => {
            let source = match (password, password_stdin) {
                (Some(pw), _) => Some(Source::Arg(pw)),
                (None, true) => Some(Source::Stdin),
                (None, false) => inputs.env_password.is_some().then_some(Source::Env),
            };
            let password = source.map(|s| read_password(s, inputs)).transpose()?;
            init(&dir, name, description, password, &template, out)
        }
        Cmd::Template { command: TemplateCmd::List { json } } => list_templates(json, out),
        Cmd::Run {
            dir,
            port,
            bind,
            tls_cert,
            tls_key,
            no_tls,
            self_signed,
            internet,
            no_scripts,
            final_save_secs,
        } => {
            let internet_mode = internet
                || (WorldDir::new(&dir).toml().exists()
                    && WorldFile::load(&WorldDir::new(&dir))?.internet);
            if internet_mode && no_tls {
                bail!("{}", internet_needs_tls(&dir, "--no-tls was given"));
            }
            let tls = match (tls_cert, tls_key) {
                (Some(cert), Some(key)) => Some(TlsFiles { cert, key }),
                _ if no_tls => None,
                _ => match tls_in_dir(&dir)? {
                    None if self_signed => {
                        require_world(&dir)?;
                        let made = tls::write_self_signed(&dir, &[], false)?;
                        tracing::info!(
                            cert = %made.files.cert.display(),
                            names = %made.hosts.join(", "),
                            "created a self-signed certificate"
                        );
                        Some(made.files)
                    }
                    found => found,
                },
            };
            if internet_mode && tls.is_none() {
                bail!("{}", internet_needs_tls(&dir, "the world has no certificate"));
            }
            let hub = HubTiming {
                final_save: Duration::from_secs_f64(final_save_secs),
                ..HubTiming::default()
            };
            let tuning = Tuning { no_scripts, internet, hub, ..Tuning::default() };
            run(&dir, SocketAddr::new(bind, port), tls, tuning, out)
        }
        Cmd::Tls { command: TlsCmd::SelfSigned { dir, hosts, force } } => {
            require_world(&dir)?;
            let made = tls::write_self_signed(&dir, &hosts, force)?;
            writeln!(out, "wrote {} (certificate, public)", made.files.cert.display())?;
            writeln!(out, "wrote {} (private key, mode 0600)", made.files.key.display())?;
            writeln!(out, "valid for: {}", made.hosts.join(", "))?;
            writeln!(out, "{}", tls::certificate_line(&made.pin))?;
            writeln!(out, "SHA-256 fingerprint: {}", made.fingerprint)?;
            writeln!(
                out,
                "`run` now serves wss://. Guests trust this certificate by its fingerprint: give \
                 them the wss://…#{} address that `run` prints.",
                made.pin
            )?;
            if world_is_internet(&dir) {
                writeln!(
                    out,
                    "warning: this world is in internet mode. A new certificate has a new \
                     fingerprint: every invite link already made, and every address friends \
                     remembered, stops working. Make new invites with `tinyverse-server invite \
                     create`."
                )?;
            }
            Ok(())
        }
        Cmd::Tls { command: TlsCmd::Fingerprint { dir, cert } } => {
            let cert = match cert {
                Some(c) => c,
                None => {
                    require_world(&dir)?;
                    let path = TlsFiles::in_dir(&dir).cert;
                    if !path.exists() {
                        bail!(
                            "{} has no certificate; make one with `tinyverse-server tls \
                             self-signed {}`",
                            dir.display(),
                            dir.display()
                        );
                    }
                    path
                }
            };
            let leaf = tls::read_leaf(&cert)?;
            let pin = tls::Pin::of(leaf.as_ref());
            writeln!(out, "{}", tls::certificate_line(&pin))?;
            writeln!(out, "SHA-256 fingerprint: {}", pin.colons())?;
            Ok(())
        }
        Cmd::Token { command } => match command {
            TokenCmd::Create { dir, name, role, kind } => {
                let mut store = open_store(&dir)?;
                let (user, token) = store.create_user(&name, kind.into(), role.into(), now_ms())?;
                writeln!(
                    out,
                    "created {} user {:?} with role {}",
                    kind_str(user.kind),
                    name,
                    role_str(role)
                )?;
                writeln!(out, "user id: {}", user.id)?;
                writeln!(out, "token:   {token}")?;
                writeln!(out, "This token is shown only once. Put it in Hello.token to log in.")?;
                Ok(())
            }
            TokenCmd::List { dir } => {
                let store = open_store(&dir)?;
                let users: Vec<_> = store.users()?.into_iter().filter(|u| u.has_token).collect();
                print_users(&users, out)
            }
            TokenCmd::Revoke { dir, user_id } => {
                let mut store = open_store(&dir)?;
                if !store.revoke_token(&UserId(user_id.clone()))? {
                    bail!("no user {user_id} with a token");
                }
                writeln!(out, "revoked the token of {user_id}")?;
                Ok(())
            }
        },
        Cmd::Invite { command } => invite(command, out),
        Cmd::User { command } => match command {
            UserCmd::List { dir } => print_users(&open_store(&dir)?.users()?, out),
            UserCmd::SetRole { dir, user_id, role } => {
                let mut store = open_store(&dir)?;
                if !store.set_role(&UserId(user_id.clone()), role.into())? {
                    bail!("no user {user_id}");
                }
                writeln!(out, "{user_id} is now {}", role_str(role))?;
                Ok(())
            }
            UserCmd::Ban { dir, user_id, reason } => {
                let mut store = open_store(&dir)?;
                if !store.ban(&UserId(user_id.clone()), &reason)? {
                    bail!("no user {user_id}");
                }
                writeln!(out, "banned {user_id}")?;
                Ok(())
            }
            UserCmd::Unban { dir, user_id } => {
                let mut store = open_store(&dir)?;
                if !store.unban(&UserId(user_id.clone()))? {
                    bail!("no banned user {user_id}");
                }
                writeln!(out, "unbanned {user_id}")?;
                Ok(())
            }
        },
        Cmd::Terrain { command } => {
            let line = match command {
                TerrainCmd::Import { dir, png, height, base, name } => {
                    let size = terrain_target(&dir, &name)?;
                    let bytes = std::fs::read(&png)
                        .with_context(|| format!("cannot read {}", png.display()))?;
                    let made = terrain::from_png(&name, &bytes, size, base, height)
                        .with_context(|| format!("{}", png.display()))?;
                    terrain::install(&dir, made)?
                }
                TerrainCmd::Generate { dir, seed, height, flat, name } => {
                    let size = terrain_target(&dir, &name)?;
                    terrain::install(&dir, terrain::hills(&name, seed, size, height, flat)?)?
                }
                TerrainCmd::Clear { dir } => {
                    require_world(&dir)?;
                    terrain::clear(&dir)?
                }
            };
            writeln!(out, "{line}")?;
            Ok(())
        }
        Cmd::Password { dir, clear, set, set_stdin, set_from_env } => {
            let source = match (set, set_stdin, set_from_env) {
                (Some(pw), _, _) => Some(Source::Arg(pw)),
                (None, true, _) => Some(Source::Stdin),
                (None, false, true) => Some(Source::Env),
                (None, false, false) => None,
            };
            let new = source.map(|s| read_password(s, inputs)).transpose()?;
            password(&dir, clear, new, out)
        }
    }
}

fn internet_needs_tls(dir: &Path, why: &str) -> String {
    format!(
        "internet mode needs TLS, and {why}. Add a certificate with `tinyverse-server tls \
         self-signed {0}` (or pass --self-signed, or --tls-cert and --tls-key), and drop \
         --no-tls",
        dir.display()
    )
}

/// Whether the world in `dir` has `internet = true` (false if it cannot be read).
fn world_is_internet(dir: &Path) -> bool {
    WorldFile::load(&WorldDir::new(dir)).is_ok_and(|f| f.internet)
}

/// Where invite links point when no port is given.
const DEFAULT_PORT: u16 = tv_proto::DEFAULT_PORT;
const MIN_EXPIRES: Duration = Duration::from_secs(3600);
const MAX_EXPIRES: Duration = Duration::from_secs(30 * 86_400);

/// `90m`, `12h` or `7d`, from 1 hour to 30 days.
pub fn parse_expires(text: &str) -> anyhow::Result<Duration> {
    let bad = || {
        anyhow::anyhow!(
            "{text:?} is not a duration; write a number and a unit m, h or d, such as 90m, 12h \
             or 7d, from 1h to 30d"
        )
    };
    let (digits, unit) = text.split_at(text.len().saturating_sub(1));
    let n: u64 = digits.parse().map_err(|_| bad())?;
    let unit = match unit {
        "m" => 60,
        "h" => 3600,
        "d" => 86_400,
        _ => return Err(bad()),
    };
    let secs = n.checked_mul(unit).ok_or_else(bad)?;
    let d = Duration::from_secs(secs);
    if !(MIN_EXPIRES..=MAX_EXPIRES).contains(&d) {
        bail!("an invite must last from 1h to 30d, not {text}");
    }
    Ok(d)
}

/// `2026-12-14T09:30:00Z` for a time in milliseconds since the epoch.
fn iso8601(ms: i64) -> String {
    let secs = ms.div_euclid(1000);
    let (days, rem) = (secs.div_euclid(86_400), secs.rem_euclid(86_400));
    // Howard Hinnant's civil_from_days.
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = yoe + era * 400 + i64::from(month <= 2);
    format!(
        "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}Z",
        rem / 3600,
        rem % 3600 / 60,
        rem % 60
    )
}

/// "in 5m", "in 3h", "in 6d".
fn in_future(then_ms: i64, now_ms: i64) -> String {
    let s = (then_ms - now_ms).max(0) / 1000;
    match s {
        0..60 => format!("in {s}s"),
        60..3600 => format!("in {}m", s / 60),
        3600..86400 => format!("in {}h", s / 3600),
        _ => format!("in {}d", s / 86400),
    }
}

fn invite(command: InviteCmd, out: &mut dyn Write) -> anyhow::Result<()> {
    match command {
        InviteCmd::Create { dir, note, role, expires, address, json } => {
            require_world(&dir)?;
            let file = WorldFile::load(&WorldDir::new(&dir))?;
            let role = role.map_or(file.default_role, RoleName::from);
            if role == RoleName::Owner {
                bail!(
                    "an invite cannot grant the owner role; the world's default role is owner, \
                     so say which with --role visitor or --role builder"
                );
            }
            let expires = parse_expires(&expires)?;
            if note.chars().count() > 100 || note.chars().any(char::is_control) {
                bail!("the note must be at most 100 characters, without control characters");
            }
            let address = match (address, &file.public_address) {
                (Some(a), _) => a,
                (None, Some(a)) => a.clone(),
                (None, None) => bail!(
                    "no address for the link: pass --address <host[:port]>, or set \
                     `public_address = \"host:port\"` in {}",
                    WorldDir::new(&dir).toml().display()
                ),
            };
            let address = PublicAddress::parse(&address)
                .map_err(|e| anyhow::anyhow!("the address {address:?}: {e}"))?;
            let cert = TlsFiles::in_dir(&dir).cert;
            if !cert.exists() {
                bail!(
                    "{} has no certificate, and a link carries the certificate's fingerprint; \
                     make one with `tinyverse-server tls self-signed {}`",
                    dir.display(),
                    dir.display()
                );
            }
            let pin = tls::Pin::of(tls::read_leaf(&cert)?.as_ref());
            let mut store = open_store(&dir)?;
            let now = now_ms();
            let expires_ms = now + expires.as_millis() as i64;
            let (id, code) = store
                .create_invite(&note, role.into(), now, expires_ms)
                .map_err(|e| anyhow::anyhow!("cannot make the invite: {e}"))?;
            let link = format!(
                "wss://{}{}#sha256={}&invite={code}",
                address.authority(DEFAULT_PORT),
                tv_proto::WS_PATH,
                pin.hex()
            );
            if json {
                let value = serde_json::json!({
                    "id": id,
                    "link": link,
                    "expires": iso8601(expires_ms),
                    "expires_ms": expires_ms,
                });
                writeln!(out, "{value}")?;
            } else {
                writeln!(out, "{link}")?;
                writeln!(
                    out,
                    "invite {id} for one {} user, expires {} ({}). This link is shown only once; \
                     send it privately. Revoke it with `tinyverse-server invite revoke {} {id}`.",
                    role_str(role),
                    iso8601(expires_ms),
                    in_future(expires_ms, now),
                    dir.display()
                )?;
            }
            Ok(())
        }
        InviteCmd::List { dir, json } => {
            let store = open_store(&dir)?;
            let now = now_ms();
            let invites = store.list_invites(now).map_err(|e| anyhow::anyhow!("{e}"))?;
            let names: std::collections::HashMap<String, String> =
                store.users()?.into_iter().map(|u| (u.id.0.clone(), u.name)).collect();
            let who = |id: &tv_world::UserId| match names.get(id.as_str()) {
                Some(name) => format!("{name} ({id})"),
                None => id.to_string(),
            };
            if json {
                let list: Vec<serde_json::Value> =
                    invites.iter().map(|i| invite_json(i, &names)).collect();
                writeln!(out, "{}", serde_json::json!({ "invites": list }))?;
                return Ok(());
            }
            if invites.is_empty() {
                writeln!(out, "no invites")?;
                return Ok(());
            }
            writeln!(
                out,
                "{:<4}  {:<20}  {:<7}  {:<9}  {:<9}  state",
                "id", "note", "role", "created", "expires"
            )?;
            for i in &invites {
                let state = match &i.state {
                    InviteState::Open => "open".to_owned(),
                    InviteState::Redeemed { by, .. } => format!("redeemed by {}", who(by)),
                    InviteState::Revoked { .. } => "revoked".to_owned(),
                    InviteState::Expired => "expired".to_owned(),
                };
                let expires = if i.expires_ms > now {
                    in_future(i.expires_ms, now)
                } else {
                    ago(i.expires_ms, now)
                };
                writeln!(
                    out,
                    "{:<4}  {:<20}  {:<7}  {:<9}  {:<9}  {state}",
                    i.id,
                    i.note,
                    role_str(i.role.into()),
                    ago(i.created_ms, now),
                    expires,
                )?;
            }
            Ok(())
        }
        InviteCmd::Revoke { dir, id } => {
            let n: i64 = id.parse().map_err(|_| {
                anyhow::anyhow!("{id:?} is not an invite id; `invite list` shows the ids")
            })?;
            let mut store = open_store(&dir)?;
            match store.revoke_invite(n, now_ms()) {
                Ok(()) => {
                    writeln!(out, "revoked invite {n}")?;
                    Ok(())
                }
                Err(InviteError::NotFound) => {
                    bail!("no invite {n}; `invite list` shows the ids")
                }
                Err(InviteError::AlreadyRedeemed) => bail!(
                    "invite {n} has already been redeemed, so it cannot be revoked; ban the \
                     user it made with `user ban` if you want them out"
                ),
                Err(InviteError::AlreadyRevoked) => bail!("invite {n} is already revoked"),
                Err(e) => bail!("cannot revoke invite {n}: {e}"),
            }
        }
    }
}

fn invite_json(
    i: &InviteRecord,
    names: &std::collections::HashMap<String, String>,
) -> serde_json::Value {
    let (state, by, at) = match &i.state {
        InviteState::Open => ("open", None, None),
        InviteState::Redeemed { by, at_ms } => ("redeemed", Some(by), Some(*at_ms)),
        InviteState::Revoked { at_ms } => ("revoked", None, Some(*at_ms)),
        InviteState::Expired => ("expired", None, None),
    };
    serde_json::json!({
        "id": i.id,
        "note": i.note,
        "role": role_str(i.role.into()),
        "created_ms": i.created_ms,
        "expires_ms": i.expires_ms,
        "state": state,
        "state_at_ms": at,
        "redeemed_by": by.map(|u| serde_json::json!({"id": u.as_str(), "name": names.get(u.as_str())})),
    })
}

fn open_store(dir: &Path) -> anyhow::Result<Store> {
    let dir = WorldDir::new(dir);
    if !dir.toml().exists() || !dir.db().exists() {
        bail!(
            "{} is not a world directory (no world.toml or world.db); create one with `init`",
            dir.root.display()
        );
    }
    Store::open(&dir.db()).with_context(|| format!("cannot open {}", dir.db().display()))
}

/// What `init` does: makes a world directory from a template, with an owner
/// token. Refuses a directory that already holds a world.
pub fn init(
    dir: &Path,
    name: Option<String>,
    description: Option<String>,
    password: Option<String>,
    template_name: &str,
    out: &mut dyn Write,
) -> anyhow::Result<()> {
    if world_exists(dir) {
        bail!("{} already holds a world; refusing to overwrite it", dir.display());
    }
    let template = template::find(template_name)?;
    let mut file = template.world.clone();
    let default_name = (file.name == WorldFile::default().name)
        .then(|| dir.file_name().map(|n| n.to_string_lossy().into_owned()))
        .flatten();
    if let Some(name) = name.or(default_name) {
        file.name = name;
    }
    if let Some(description) = description {
        file.description = description;
    }
    if let Some(password) = &password {
        if password.is_empty() {
            bail!("the password must not be empty");
        }
        file.password_hash = Some(auth::hash_password(password)?);
    }
    file.validate()?;

    create_private_dir(dir)?;
    let paths = WorldDir::new(dir);
    let result = (|| -> anyhow::Result<(UserRecord, String)> {
        let mut store = Store::open(&paths.db())?;
        let (owner, token) =
            store.create_user("owner", ClientKind::Human, tv_world::Role::Owner, now_ms())?;
        if let Some(t) = template.terrain {
            let made =
                terrain::hills(terrain::DEFAULT_NAME, t.seed, file.ground_size, t.height, t.flat)?;
            terrain::save(&mut store, made, &file.world_config())?;
        }
        if !template.objects.is_empty() {
            let (objects, next) = template.seed(&file.world_config(), &owner.id)?;
            store.save_objects(&objects, &[], next)?;
            for (object, source) in template.seed_scripts(&objects) {
                store.save_script(object, source)?;
            }
        }
        auth::write_secret_file(&paths.owner_token(), &format!("{token}\n"))
            .context("cannot write owner.token")?;
        write_new(&paths.toml(), &file.to_toml())?;
        Ok((owner, token))
    })();
    let (owner, _token) = match result {
        Ok(ok) => ok,
        Err(e) => {
            for p in [paths.toml(), paths.db(), paths.owner_token()] {
                let _ = std::fs::remove_file(p);
            }
            return Err(e);
        }
    };

    writeln!(out, "created world {:?} in {}", file.name, dir.display())?;
    if !template.objects.is_empty() {
        let scripted = match template.scripted() {
            0 => String::new(),
            1 => ", one of them scripted".to_owned(),
            n => format!(", {n} of them scripted"),
        };
        writeln!(
            out,
            "  from the {} template: {} objects{scripted}, owned by the owner and locked",
            template.name,
            template.objects.len()
        )?;
    }
    writeln!(
        out,
        "  {}  world description (edit to change bounds, sky, limits)",
        paths.toml().display()
    )?;
    writeln!(out, "  {}  objects and users", paths.db().display())?;
    writeln!(
        out,
        "  {}  login token of the owner (user {}), mode 0600",
        paths.owner_token().display(),
        owner.id
    )?;
    if password.is_some() {
        writeln!(out, "  visitors without a token need the join password")?;
    }
    writeln!(out)?;
    writeln!(out, "run it with:  tinyverse-server run {}", dir.display())?;
    Ok(())
}

fn list_templates(json: bool, out: &mut dyn Write) -> anyhow::Result<()> {
    let all = template::all()?;
    if json {
        let list: Vec<serde_json::Value> = all
            .iter()
            .map(|t| {
                serde_json::json!({
                    "name": t.name,
                    "title": t.title,
                    "description": t.description,
                    "objects": t.objects.len(),
                })
            })
            .collect();
        writeln!(out, "{}", serde_json::json!({ "templates": list }))?;
        return Ok(());
    }
    let width = all.iter().map(|t| t.name.len()).max().unwrap_or(0);
    for t in &all {
        let default = if t.name == template::DEFAULT_TEMPLATE { " (default)" } else { "" };
        writeln!(out, "{:<width$}  {}{default}: {}", t.name, t.title, t.description)?;
    }
    Ok(())
}

/// Creates the world directory (and missing parents) if it is not there; the
/// directory itself gets mode 0700, since it will hold the world's secrets.
fn create_private_dir(dir: &Path) -> anyhow::Result<()> {
    if dir.is_dir() {
        return Ok(());
    }
    let mut builder = std::fs::DirBuilder::new();
    builder.recursive(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::DirBuilderExt;
        builder.mode(0o700);
    }
    builder.create(dir).with_context(|| format!("cannot create {}", dir.display()))
}

/// Makes the files of an existing world that hold secrets or hashes private
/// to their owner (mode 0600), logging each one it changes: `world.toml`
/// (the join password's hash), `owner.token` and `key.pem`. The database and
/// its side files are tightened when the store opens. `cert.pem` is public.
fn tighten_world_files(dir: &Path) {
    let paths = WorldDir::new(dir);
    for file in [paths.toml(), paths.owner_token(), dir.join("key.pem")] {
        tv_store::tighten_private_file(&file);
    }
}

/// Creates `path` (mode 0600) and writes `contents`; fails if it exists.
fn write_new(path: &Path, contents: &str) -> anyhow::Result<()> {
    let mut options = std::fs::OpenOptions::new();
    options.write(true).create_new(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600);
    }
    let mut f = options.open(path).with_context(|| format!("cannot create {}", path.display()))?;
    f.write_all(contents.as_bytes())?;
    Ok(())
}

/// Checks that `dir` holds a world and `name` can name an asset; returns the side of the world's ground square.
fn terrain_target(dir: &Path, name: &str) -> anyhow::Result<f32> {
    require_world(dir)?;
    if !tv_world::asset_name_ok(name) {
        bail!("an asset name is 1 to 32 characters of a-z, 0-9, _ and -");
    }
    Ok(WorldFile::load(&WorldDir::new(dir))?.ground_size)
}

fn require_world(dir: &Path) -> anyhow::Result<()> {
    if !WorldDir::new(dir).toml().exists() {
        bail!("{} is not a world directory; create one with `init`", dir.display());
    }
    Ok(())
}

/// The addresses to give guests for a server bound to `bind` on `port`,
/// with the certificate pinned: every LAN address for a wildcard bind (then
/// 127.0.0.1), else the bind address itself.
pub fn join_urls(bind: SocketAddr, pin: &tls::Pin, lan: &[IpAddr]) -> Vec<String> {
    let url = |ip: IpAddr| {
        let base = format!("wss://{}{}", SocketAddr::new(ip, bind.port()), tv_proto::WS_PATH);
        tv_tls::pinned_url(&base, pin)
    };
    if bind.ip().is_unspecified() {
        let mut urls: Vec<String> = lan
            .iter()
            .filter(|ip| ip.is_ipv4() || bind.ip().is_ipv6())
            .map(|ip| url(*ip))
            .collect();
        urls.push(url(IpAddr::from([127, 0, 0, 1])));
        urls
    } else {
        vec![url(bind.ip())]
    }
}

/// `cert.pem` and `key.pem` of the world directory if both exist; an error
/// if only one does.
fn tls_in_dir(dir: &Path) -> anyhow::Result<Option<TlsFiles>> {
    let files = TlsFiles::in_dir(dir);
    match (files.cert.exists(), files.key.exists()) {
        (true, true) => Ok(Some(files)),
        (false, false) => Ok(None),
        (true, false) => bail!(
            "{} exists but {} does not; add the key, remove the certificate, or pass --no-tls",
            files.cert.display(),
            files.key.display()
        ),
        (false, true) => bail!(
            "{} exists but {} does not; add the certificate, remove the key, or pass --no-tls",
            files.key.display(),
            files.cert.display()
        ),
    }
}

fn run(
    dir: &Path,
    bind: SocketAddr,
    tls: Option<TlsFiles>,
    tuning: Tuning,
    out: &mut dyn Write,
) -> anyhow::Result<()> {
    tighten_world_files(dir);
    let runtime = tokio::runtime::Runtime::new()?;
    runtime.block_on(async {
        let server = crate::start_with(dir, bind, tuning, tls.as_ref()).await?;
        // Before the ready line: whoever reads it may signal at once, and a signal that comes
        // before its handler exists kills the process without saving the world.
        let shutdown = shutdown_signal();
        let mut lines = Vec::new();
        if let (Some(files), Some(fingerprint)) = (&tls, server.tls_fingerprint()) {
            tracing::info!(cert = %files.cert.display(), %fingerprint, "serving TLS");
        }
        let pin = server.tls_pin();
        // Before the ready line, so that whoever waits for it has the pin.
        if let Some(pin) = &pin {
            lines.push(tls::certificate_line(pin));
        }
        lines.push(format!("listening on {}", server.ws_url()));
        if let Some(pin) = &pin {
            let urls = join_urls(server.addr(), pin, &tls::guest_addresses());
            lines.extend(urls.iter().map(|u| format!("join with {u}")));
        }
        // Whoever reads stdout may already be gone; that must not stop the
        // server, which still has to save the world on SIGTERM.
        let printed = lines.iter().try_for_each(|l| writeln!(out, "{l}"));
        if printed.and_then(|()| out.flush()).is_err() {
            tracing::warn!("cannot write to stdout");
        }
        tracing::info!("listening on {}", server.ws_url());
        server.run_until(shutdown).await?;
        tracing::info!("stopped");
        Ok(())
    })
}

/// Installs the SIGINT and SIGTERM handlers now and returns a future that ends when either
/// arrives. The handlers exist from this call, not from the future's first poll.
fn shutdown_signal() -> impl std::future::Future<Output = ()> {
    #[cfg(unix)]
    {
        use tokio::signal::unix::{SignalKind, signal};
        let term = signal(SignalKind::terminate());
        let int = signal(SignalKind::interrupt());
        async move {
            match (term, int) {
                (Ok(mut term), Ok(mut int)) => {
                    tokio::select! {
                        _ = int.recv() => {}
                        _ = term.recv() => {}
                    }
                }
                _ => {
                    let _ = tokio::signal::ctrl_c().await;
                }
            }
            tracing::info!("shutting down");
        }
    }
    #[cfg(not(unix))]
    {
        async move {
            let _ = tokio::signal::ctrl_c().await;
            tracing::info!("shutting down");
        }
    }
}

/// What `password` does: shows, sets or clears the join password in
/// `world.toml`; it applies at the next start.
pub fn password(
    dir: &Path,
    clear: bool,
    set: Option<String>,
    out: &mut dyn Write,
) -> anyhow::Result<()> {
    let paths = WorldDir::new(dir);
    let current = WorldFile::load(&paths)?;
    let hash = match (clear, set) {
        (false, None) => {
            let state = if current.password_hash.is_some() { "has a" } else { "has no" };
            writeln!(out, "the world {state} join password")?;
            return Ok(());
        }
        (true, _) => None,
        (false, Some(pw)) => {
            if pw.is_empty() {
                bail!("the password must not be empty; use --clear to remove it");
            }
            Some(auth::hash_password(&pw)?)
        }
    };
    let text = std::fs::read_to_string(paths.toml())?;
    let edited = edit_password_hash(&text, hash.as_deref());
    WorldFile::parse(&edited).context("internal error: edited world.toml does not parse")?;
    let tmp = paths.root.join(".world.toml.tmp");
    // 0600 like world.toml itself: it holds the password's hash.
    let _ = std::fs::remove_file(&tmp);
    auth::write_secret_file(&tmp, &edited)?;
    std::fs::rename(&tmp, paths.toml())?;
    let what = if hash.is_some() { "set" } else { "cleared" };
    writeln!(out, "join password {what}; restart the server to apply it")?;
    Ok(())
}

fn role_str(role: RoleName) -> &'static str {
    match role {
        RoleName::Visitor => "visitor",
        RoleName::Builder => "builder",
        RoleName::Owner => "owner",
    }
}

fn kind_str(kind: ClientKind) -> &'static str {
    match kind {
        ClientKind::Human => "human",
        ClientKind::Agent => "agent",
        ClientKind::Script => "script",
    }
}

/// "5s ago", "3m ago", "2h ago", "4d ago", or "never".
pub fn ago(then_ms: i64, now_ms: i64) -> String {
    if then_ms <= 0 {
        return "never".into();
    }
    let s = (now_ms - then_ms).max(0) / 1000;
    match s {
        0..60 => format!("{s}s ago"),
        60..3600 => format!("{}m ago", s / 60),
        3600..86400 => format!("{}h ago", s / 3600),
        _ => format!("{}d ago", s / 86400),
    }
}

fn print_users(users: &[UserRecord], out: &mut dyn Write) -> anyhow::Result<()> {
    if users.is_empty() {
        writeln!(out, "no users")?;
        return Ok(());
    }
    let now = now_ms();
    writeln!(
        out,
        "{:<36}  {:<20}  {:<5}  {:<7}  {:<5}  {:<9}  status",
        "id", "name", "kind", "role", "token", "last seen"
    )?;
    for u in users {
        let status = match &u.banned {
            None => "ok".to_owned(),
            Some(r) if r.is_empty() => "banned".to_owned(),
            Some(r) => format!("banned: {r}"),
        };
        writeln!(
            out,
            "{:<36}  {:<20}  {:<5}  {:<7}  {:<5}  {:<9}  {status}",
            u.id.as_str(),
            u.name,
            kind_str(u.kind),
            role_str(u.role.into()),
            if u.has_token { "yes" } else { "no" },
            ago(u.last_seen_ms, now),
        )?;
    }
    Ok(())
}

#[cfg(test)]
mod tests;
