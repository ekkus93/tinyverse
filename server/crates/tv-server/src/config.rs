//! The world directory and its `world.toml`.
//!
//! A world is a directory holding `world.toml` (the static description, read
//! once at start), `world.db` (the store) and, after `init`, `owner.token`.
//! Every key of `world.toml` is optional; a missing key takes the default of
//! [`tv_world::WorldConfig`]. Unknown keys are refused so that a typo does not
//! silently fall back to a default.

use std::path::{Path, PathBuf};

use anyhow::{Context, bail};
use serde::{Deserialize, Serialize};
use tv_world::{Limits, Role, Vec3, WorldConfig};

/// File name of the world description inside a world directory.
pub const WORLD_TOML: &str = "world.toml";
/// File name of the world database inside a world directory.
pub const WORLD_DB: &str = "world.db";
/// File name of the owner's login token written by `init`.
pub const OWNER_TOKEN: &str = "owner.token";
/// Hard cap on `max_users` (SPEC 1).
pub const MAX_USERS_CAP: usize = 64;
/// Longest `ground` preset name.
pub const MAX_PRESET_CHARS: usize = 32;
/// Largest `limits.max_script_bytes`: a `ScriptSet` carrying the source must
/// still fit one message of [`crate::convert::MAX_MESSAGE_BYTES`], even as
/// escaped JSON.
pub const MAX_SCRIPT_BYTES_CAP: usize = crate::convert::MAX_MESSAGE_BYTES / 2;

/// The paths of one world directory.
#[derive(Clone, Debug)]
pub struct WorldDir {
    pub root: PathBuf,
}

impl WorldDir {
    pub fn new(root: impl Into<PathBuf>) -> Self {
        WorldDir { root: root.into() }
    }
    pub fn toml(&self) -> PathBuf {
        self.root.join(WORLD_TOML)
    }
    pub fn db(&self) -> PathBuf {
        self.root.join(WORLD_DB)
    }
    pub fn owner_token(&self) -> PathBuf {
        self.root.join(OWNER_TOKEN)
    }
}

/// A role as written in `world.toml` and on the command line.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize, clap::ValueEnum)]
#[serde(rename_all = "lowercase")]
pub enum RoleName {
    Visitor,
    Builder,
    Owner,
}

impl From<RoleName> for Role {
    fn from(value: RoleName) -> Self {
        match value {
            RoleName::Visitor => Role::Visitor,
            RoleName::Builder => Role::Builder,
            RoleName::Owner => Role::Owner,
        }
    }
}

impl From<Role> for RoleName {
    fn from(value: Role) -> Self {
        match value {
            Role::Visitor => RoleName::Visitor,
            Role::Builder => RoleName::Builder,
            Role::Owner => RoleName::Owner,
        }
    }
}

/// The axis-aligned box everything must stay inside.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Bounds {
    pub min: [f32; 3],
    pub max: [f32; 3],
}

/// Optional overrides for [`tv_world::Limits`]. `max_users` is set at the top
/// level of `world.toml`, not here.
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct LimitOverrides {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_chat_chars: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_name_chars: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_objects: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub local_chat_radius: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub min_scale: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_scale: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub walk_speed: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub run_speed: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub fly_speed: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub speed_tolerance: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub default_observe_radius: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_observe_radius: Option<f32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_observed: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_text_chars: Option<usize>,
    /// Also the script engine's largest source (`ScriptLimits::max_source_bytes`).
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_script_bytes: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_scripted_objects: Option<usize>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub touch_radius: Option<f32>,
}

impl LimitOverrides {
    pub fn is_empty(&self) -> bool {
        *self == LimitOverrides::default()
    }

    fn apply(&self, limits: &mut Limits) {
        fn set<T: Copy>(target: &mut T, value: Option<T>) {
            if let Some(v) = value {
                *target = v;
            }
        }
        set(&mut limits.max_chat_chars, self.max_chat_chars);
        set(&mut limits.max_name_chars, self.max_name_chars);
        set(&mut limits.max_objects, self.max_objects);
        set(&mut limits.local_chat_radius, self.local_chat_radius);
        set(&mut limits.min_scale, self.min_scale);
        set(&mut limits.max_scale, self.max_scale);
        set(&mut limits.walk_speed, self.walk_speed);
        set(&mut limits.run_speed, self.run_speed);
        set(&mut limits.fly_speed, self.fly_speed);
        set(&mut limits.speed_tolerance, self.speed_tolerance);
        set(&mut limits.default_observe_radius, self.default_observe_radius);
        set(&mut limits.max_observe_radius, self.max_observe_radius);
        set(&mut limits.max_observed, self.max_observed);
        set(&mut limits.max_text_chars, self.max_text_chars);
        set(&mut limits.max_script_bytes, self.max_script_bytes);
        set(&mut limits.max_scripted_objects, self.max_scripted_objects);
        set(&mut limits.touch_radius, self.touch_radius);
    }
}

/// The `[security]` table of `world.toml`: limits that protect a server from
/// strangers (SPEC_INTERNET section 4). Every key is optional.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct SecurityConfig {
    /// Failed logins from one address, within `failure_window_secs`, that
    /// lock it out.
    pub max_failures: u32,
    /// The window in which failures are counted, in seconds.
    pub failure_window_secs: u64,
    /// How long a locked-out address is refused, in seconds.
    pub lockout_secs: u64,
    /// Most open connections from one remote address.
    pub max_connections_per_address: usize,
    /// Most connections that have not yet completed `Hello`, all remote
    /// addresses together. Local peers have their own pool of the same size.
    pub max_pending: usize,
    /// Most connections from one remote address (one /64 for IPv6) that
    /// have not yet completed `Hello`.
    pub max_pending_per_address: usize,
    /// How long a new connection may take, from accept, to finish the TLS
    /// handshake and send its HTTP upgrade request, in seconds.
    pub handshake_timeout_secs: u64,
    /// Most connections that have not yet become a WebSocket (TLS handshake
    /// and HTTP request still under way), all remote addresses together.
    /// Local peers have their own pool of the same size.
    pub max_unupgraded: usize,
    /// The same, for one remote address (one /64 for IPv6).
    pub max_unupgraded_per_address: usize,
    /// Most encoded bytes that may wait in one session's outbound queue
    /// (default 8 MiB). A client that falls further behind, however few
    /// messages that is (`AssetGet` replies can be a megabyte each), is
    /// dropped, as when the queue of 512 messages fills. One message larger
    /// than this is still sent if nothing else waits.
    pub max_outbound_bytes: usize,
}

/// Largest `security.max_failures` (each failure in the window is stored).
pub const MAX_FAILURES_CAP: u32 = 100;
/// Longest `security.failure_window_secs` and `security.lockout_secs`: a week.
pub const MAX_SECURITY_SECS: u64 = 7 * 24 * 60 * 60;
/// Largest `security.max_connections_per_address`.
pub const MAX_CONNECTIONS_PER_ADDRESS_CAP: usize = 1_000;
/// Largest `security.max_pending`.
pub const MAX_PENDING_CAP: usize = 10_000;
/// Largest `security.max_pending_per_address`.
pub const MAX_PENDING_PER_ADDRESS_CAP: usize = 1_000;
/// Longest `security.handshake_timeout_secs`.
pub const MAX_HANDSHAKE_TIMEOUT_SECS: u64 = 300;
/// Largest `security.max_unupgraded`.
pub const MAX_UNUPGRADED_CAP: usize = 100_000;
/// Largest `security.max_unupgraded_per_address`.
pub const MAX_UNUPGRADED_PER_ADDRESS_CAP: usize = 10_000;
/// Smallest and largest `security.max_outbound_bytes`.
pub const MIN_OUTBOUND_BYTES: usize = 64 * 1024;
pub const MAX_OUTBOUND_BYTES_CAP: usize = 1 << 30;
/// Default `security.max_outbound_bytes`.
pub const DEFAULT_OUTBOUND_BYTES: usize = 8 * 1024 * 1024;

impl Default for SecurityConfig {
    fn default() -> Self {
        SecurityConfig {
            max_failures: 5,
            failure_window_secs: 10 * 60,
            lockout_secs: 15 * 60,
            max_connections_per_address: 8,
            max_pending: 64,
            max_pending_per_address: 4,
            handshake_timeout_secs: 10,
            max_unupgraded: 256,
            max_unupgraded_per_address: 16,
            max_outbound_bytes: DEFAULT_OUTBOUND_BYTES,
        }
    }
}

impl SecurityConfig {
    fn validate(&self) -> anyhow::Result<()> {
        let check = |key: &str, v: u64, cap: u64| -> anyhow::Result<()> {
            if (1..=cap).contains(&v) {
                Ok(())
            } else {
                bail!("`security.{key}` must be between 1 and {cap}, not {v}")
            }
        };
        check("max_failures", self.max_failures.into(), MAX_FAILURES_CAP.into())?;
        check("failure_window_secs", self.failure_window_secs, MAX_SECURITY_SECS)?;
        check("lockout_secs", self.lockout_secs, MAX_SECURITY_SECS)?;
        check(
            "max_connections_per_address",
            self.max_connections_per_address as u64,
            MAX_CONNECTIONS_PER_ADDRESS_CAP as u64,
        )?;
        check("max_pending", self.max_pending as u64, MAX_PENDING_CAP as u64)?;
        check(
            "max_pending_per_address",
            self.max_pending_per_address as u64,
            MAX_PENDING_PER_ADDRESS_CAP as u64,
        )?;
        check("handshake_timeout_secs", self.handshake_timeout_secs, MAX_HANDSHAKE_TIMEOUT_SECS)?;
        check("max_unupgraded", self.max_unupgraded as u64, MAX_UNUPGRADED_CAP as u64)?;
        check(
            "max_unupgraded_per_address",
            self.max_unupgraded_per_address as u64,
            MAX_UNUPGRADED_PER_ADDRESS_CAP as u64,
        )?;
        if !(MIN_OUTBOUND_BYTES..=MAX_OUTBOUND_BYTES_CAP).contains(&self.max_outbound_bytes) {
            bail!(
                "`security.max_outbound_bytes` must be between {MIN_OUTBOUND_BYTES} and {MAX_OUTBOUND_BYTES_CAP}, not {}",
                self.max_outbound_bytes
            );
        }
        Ok(())
    }
}

/// The contents of `world.toml`.
///
/// Plain values come before the `[bounds]` and `[limits]` tables so that the
/// struct serialises to valid TOML in field order.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct WorldFile {
    pub name: String,
    pub description: String,
    /// Argon2 PHC string of the join password. Absent means no password.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub password_hash: Option<String>,
    /// Role given to users who join for the first time without a token.
    pub default_role: RoleName,
    /// Internet mode (SPEC_INTERNET 2): TLS is required, and remote
    /// addresses may join only by token or invite, never the password.
    /// `run --internet` turns it on for one run.
    #[serde(skip_serializing_if = "is_false")]
    pub internet: bool,
    /// The `host` or `host:port` friends reach this world at; `invite
    /// create` puts it in the link.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub public_address: Option<String>,
    /// Most avatars present at once, 1..=64.
    pub max_users: usize,
    pub spawn_point: [f32; 3],
    /// Side length of the square ground plane in metres.
    pub ground_size: f32,
    /// Ground preset shipped with the client (`grass`, `sand`, `water`,
    /// `paving`); empty is the default grid.
    #[serde(skip_serializing_if = "String::is_empty")]
    pub ground: String,
    /// Name of the terrain asset in `world.db` (SPEC 23); empty is the flat
    /// plane at y = 0. Set by `tinyverse-server terrain`.
    #[serde(skip_serializing_if = "String::is_empty")]
    pub terrain: String,
    pub sky: String,
    /// Hour of the day, 0..24.
    pub time_of_day: f32,
    /// How long world chat is kept in memory; 0 disables history.
    pub chat_retention_minutes: u64,
    /// Most world chat messages kept, whatever their age.
    pub chat_history_max: usize,
    /// Object scripts run (default). `false` stops them all: nothing is
    /// touchable and `ScriptSet` is refused, but stored scripts are kept and
    /// can still be read. `run --no-scripts` does the same for one run.
    #[serde(skip_serializing_if = "is_true")]
    pub scripts: bool,
    /// Scripts of worn items run (default; SPEC 19.6). `false` keeps them
    /// all stopped while worn; object scripts are not affected. Only
    /// matters while `scripts` is on.
    #[serde(skip_serializing_if = "is_true")]
    pub worn_scripts: bool,
    /// Lua instructions all scripts together may run in one 50 ms tick
    /// (default 10,000,000, about a quarter of a tick in a release build;
    /// ordinary scripts use a tiny fraction). Events past it wait for the
    /// next tick, in order. At least 100,000 (one script's per-event limit).
    #[serde(skip_serializing_if = "is_default_script_budget")]
    pub script_instructions_per_tick: u32,
    pub bounds: Bounds,
    #[serde(skip_serializing_if = "LimitOverrides::is_empty")]
    pub limits: LimitOverrides,
    #[serde(skip_serializing_if = "is_default_security")]
    pub security: SecurityConfig,
}

fn is_default_script_budget(value: &u32) -> bool {
    *value == WorldConfig::default().script_instructions_per_tick
}

fn is_default_security(s: &SecurityConfig) -> bool {
    *s == SecurityConfig::default()
}

impl Default for WorldFile {
    fn default() -> Self {
        let config = WorldConfig::default();
        WorldFile {
            name: config.name,
            description: config.description,
            password_hash: None,
            default_role: RoleName::Builder,
            internet: false,
            public_address: None,
            max_users: config.limits.max_users,
            spawn_point: config.spawn_point.to_array(),
            ground_size: config.ground_size,
            ground: config.ground,
            terrain: String::new(),
            sky: config.sky,
            time_of_day: config.time_of_day,
            chat_retention_minutes: 180,
            chat_history_max: config.chat_history_max,
            scripts: config.scripts_enabled,
            worn_scripts: config.worn_scripts,
            script_instructions_per_tick: config.script_instructions_per_tick,
            bounds: Bounds { min: config.bounds_min.to_array(), max: config.bounds_max.to_array() },
            limits: LimitOverrides::default(),
            security: SecurityConfig::default(),
        }
    }
}

const HEADER: &str = "\
# Tinyverse world description. Read once when the server starts.
# Every key is optional; see docs/SPEC.md section 5.1. Unknown keys are an error.
# `scripts = false` switches object scripts off (SPEC 14.6);
# `worn_scripts = false` only those of worn items (SPEC 19.6).
# `script_instructions_per_tick` caps the Lua instructions all scripts run in one
# 50 ms tick (default 10000000; at least 100000); the rest wait for the next tick.
# Optional [limits] keys: max_chat_chars, max_name_chars, max_objects,
# local_chat_radius, min_scale, max_scale, walk_speed, run_speed, fly_speed,
# speed_tolerance, default_observe_radius, max_observe_radius, max_observed,
# max_text_chars, max_script_bytes, max_scripted_objects, touch_radius.
# `internet = true` is internet mode (SPEC_INTERNET 2); `public_address` is the
# host or host:port friends reach the world at, for invite links.
# Optional [security] keys: max_failures, failure_window_secs, lockout_secs,
# max_connections_per_address, max_pending, max_pending_per_address,
# handshake_timeout_secs, max_unupgraded, max_unupgraded_per_address.

";

impl WorldFile {
    /// Parses and validates the text of a `world.toml`.
    pub fn parse(text: &str) -> anyhow::Result<WorldFile> {
        let file: WorldFile = toml::from_str(text).map_err(|e| anyhow::anyhow!("{e}"))?;
        file.validate()?;
        Ok(file)
    }

    /// Reads and validates `world.toml` from a world directory.
    pub fn load(dir: &WorldDir) -> anyhow::Result<WorldFile> {
        let path = dir.toml();
        let text = std::fs::read_to_string(&path).with_context(|| {
            format!("cannot read {} (is this a world directory?)", path.display())
        })?;
        WorldFile::parse(&text).with_context(|| format!("invalid {}", path.display()))
    }

    /// The TOML text of this file, with a short explanatory header.
    pub fn to_toml(&self) -> String {
        let body = toml::to_string(self).expect("world file always serialises");
        format!("{HEADER}{body}")
    }

    /// Checks every value for sense, naming the key that is wrong.
    pub fn validate(&self) -> anyhow::Result<()> {
        if self.name.trim().is_empty() {
            bail!("`name` must not be empty");
        }
        if !(1..=MAX_USERS_CAP).contains(&self.max_users) {
            bail!("`max_users` must be between 1 and {MAX_USERS_CAP}, not {}", self.max_users);
        }
        if let Some(address) = &self.public_address {
            PublicAddress::parse(address)
                .map_err(|e| anyhow::anyhow!("`public_address` {address:?}: {e}"))?;
        }
        if let Some(hash) = &self.password_hash {
            crate::auth::validate_phc(hash)
                .map_err(|e| anyhow::anyhow!("`password_hash` is not an Argon2 PHC string: {e}"))?;
        }
        let finite = |key: &str, v: &[f32]| -> anyhow::Result<()> {
            if v.iter().all(|x| x.is_finite()) {
                Ok(())
            } else {
                bail!("`{key}` must be a finite number")
            }
        };
        finite("bounds.min", &self.bounds.min)?;
        finite("bounds.max", &self.bounds.max)?;
        finite("spawn_point", &self.spawn_point)?;
        finite("ground_size", &[self.ground_size])?;
        finite("time_of_day", &[self.time_of_day])?;
        let (min, max) = (Vec3::from(self.bounds.min), Vec3::from(self.bounds.max));
        if !min.cmplt(max).all() {
            bail!("`bounds.min` must be smaller than `bounds.max` on every axis");
        }
        let spawn = Vec3::from(self.spawn_point);
        if !(spawn.cmpge(min).all() && spawn.cmple(max).all()) {
            bail!("`spawn_point` must lie inside `bounds`");
        }
        if self.ground_size <= 0.0 {
            bail!("`ground_size` must be positive");
        }
        if self.ground.chars().count() > MAX_PRESET_CHARS
            || !self
                .ground
                .chars()
                .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == '-')
        {
            bail!(
                "`ground` must be a preset name of at most {MAX_PRESET_CHARS} lower-case letters, \
                 digits or hyphens"
            );
        }
        if !(0.0..=24.0).contains(&self.time_of_day) {
            bail!("`time_of_day` must be between 0 and 24");
        }
        if self.chat_retention_minutes > 7 * 24 * 60 {
            bail!("`chat_retention_minutes` must be at most one week");
        }
        if self.script_instructions_per_tick < 100_000 {
            bail!("`script_instructions_per_tick` must be at least 100000");
        }
        self.security.validate()?;
        let limits = self.limits().limits;
        for (key, v) in [
            ("limits.local_chat_radius", limits.local_chat_radius),
            ("limits.min_scale", limits.min_scale),
            ("limits.max_scale", limits.max_scale),
            ("limits.walk_speed", limits.walk_speed),
            ("limits.run_speed", limits.run_speed),
            ("limits.fly_speed", limits.fly_speed),
            ("limits.speed_tolerance", limits.speed_tolerance),
            ("limits.default_observe_radius", limits.default_observe_radius),
            ("limits.max_observe_radius", limits.max_observe_radius),
            ("limits.touch_radius", limits.touch_radius),
        ] {
            if !(v.is_finite() && v > 0.0) {
                bail!("`{key}` must be a positive number");
            }
        }
        for (key, v) in [
            ("limits.max_chat_chars", limits.max_chat_chars),
            ("limits.max_name_chars", limits.max_name_chars),
            ("limits.max_observed", limits.max_observed),
            ("limits.max_text_chars", limits.max_text_chars),
            ("limits.max_script_bytes", limits.max_script_bytes),
        ] {
            if v == 0 {
                bail!("`{key}` must be at least 1");
            }
        }
        if limits.max_script_bytes > MAX_SCRIPT_BYTES_CAP {
            bail!("`limits.max_script_bytes` must be at most {MAX_SCRIPT_BYTES_CAP}");
        }
        if limits.min_scale > limits.max_scale {
            bail!("`limits.min_scale` must not exceed `limits.max_scale`");
        }
        if limits.default_observe_radius > limits.max_observe_radius {
            bail!("`limits.default_observe_radius` must not exceed `limits.max_observe_radius`");
        }
        Ok(())
    }

    fn limits(&self) -> WorldConfig {
        let mut config = WorldConfig::default();
        config.limits.max_users = self.max_users;
        self.limits.apply(&mut config.limits);
        config
    }

    /// The world's configuration as `tv-world` wants it.
    pub fn world_config(&self) -> WorldConfig {
        let mut config = self.limits();
        config.name = self.name.clone();
        config.description = self.description.clone();
        config.bounds_min = Vec3::from(self.bounds.min);
        config.bounds_max = Vec3::from(self.bounds.max);
        config.spawn_point = Vec3::from(self.spawn_point);
        config.ground_size = self.ground_size;
        config.ground = self.ground.clone();
        config.sky = self.sky.clone();
        config.time_of_day = self.time_of_day;
        config.chat_retention_ms = (self.chat_retention_minutes as i64) * 60_000;
        config.chat_history_max = self.chat_history_max;
        config.scripts_enabled = self.scripts;
        config.worn_scripts = self.worn_scripts;
        config.script_instructions_per_tick = self.script_instructions_per_tick;
        config
    }
}

fn is_true(value: &bool) -> bool {
    *value
}

fn is_false(value: &bool) -> bool {
    !*value
}

/// A `host` or `host:port` a world can be reached at from outside:
/// `public_address` in `world.toml` and `invite create --address`.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct PublicAddress {
    /// A DNS name or an IP address, without brackets.
    pub host: String,
    pub port: Option<u16>,
}

impl PublicAddress {
    /// Parses `name`, `name:port`, `1.2.3.4[:port]`, `[::1][:port]` or a bare
    /// IPv6 address. No scheme, path, spaces or other punctuation.
    pub fn parse(text: &str) -> Result<PublicAddress, String> {
        const HELP: &str = "write it as host or host:port, such as home.example.org:7878";
        if text.contains("://") {
            return Err(format!("must not have a scheme such as wss://; {HELP}"));
        }
        if text.chars().any(char::is_whitespace) {
            return Err(format!("must not contain spaces; {HELP}"));
        }
        if text.contains(['/', '#', '?', '@']) {
            return Err(format!("must not have a path or other parts; {HELP}"));
        }
        let (host, port) = if let Some(rest) = text.strip_prefix('[') {
            let (host, after) = rest.split_once(']').ok_or(format!("has an unclosed [; {HELP}"))?;
            if host.parse::<std::net::Ipv6Addr>().is_err() {
                return Err(format!("{host:?} in brackets is not an IPv6 address; {HELP}"));
            }
            match after {
                "" => (host, None),
                _ => (host, Some(after.strip_prefix(':').ok_or(HELP)?)),
            }
        } else if text.parse::<std::net::Ipv6Addr>().is_ok() {
            (text, None)
        } else {
            match text.rsplit_once(':') {
                Some((host, port)) => (host, Some(port)),
                None => (text, None),
            }
        };
        let port = port
            .map(|p| match p.parse::<u16>() {
                Ok(n) if n > 0 => Ok(n),
                _ => Err(format!("the port {p:?} must be a number from 1 to 65535")),
            })
            .transpose()?;
        let is_v6 = host.parse::<std::net::Ipv6Addr>().is_ok();
        let name_ok = !host.is_empty()
            && host.len() <= 253
            && host.chars().all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '.');
        if !is_v6 && !name_ok {
            return Err(format!("{host:?} is not a host name or IP address; {HELP}"));
        }
        Ok(PublicAddress { host: host.to_owned(), port })
    }

    /// `host:port` for a URL: IPv6 hosts in brackets, `default_port` when
    /// no port was given.
    pub fn authority(&self, default_port: u16) -> String {
        let port = self.port.unwrap_or(default_port);
        if self.host.contains(':') {
            format!("[{}]:{port}", self.host)
        } else {
            format!("{}:{port}", self.host)
        }
    }
}

/// Rewrites the top-level `password_hash` key of a `world.toml` text,
/// keeping every other line (and comment) as it is. `None` removes it.
pub fn edit_password_hash(text: &str, hash: Option<&str>) -> String {
    edit_top_level_string(text, "password_hash", hash)
}

/// Rewrites the top-level string key `key` of a `world.toml` text, keeping
/// every other line (and comment) as it is. `None` removes it.
pub fn edit_top_level_string(text: &str, key: &str, value: Option<&str>) -> String {
    let mut lines: Vec<String> = text.lines().map(str::to_owned).collect();
    let first_table =
        lines.iter().position(|l| l.trim_start().starts_with('[')).unwrap_or(lines.len());
    let is_key = |l: &str| {
        let t = l.trim_start();
        t.strip_prefix(key).is_some_and(|rest| rest.trim_start().starts_with('='))
    };
    let existing = lines[..first_table].iter().position(|l| is_key(l));
    let new_line = value.map(|v| format!("{key} = {}", toml::Value::String(v.to_owned())));
    match (existing, new_line) {
        (Some(i), Some(line)) => lines[i] = line,
        (Some(i), None) => {
            lines.remove(i);
        }
        (None, Some(line)) => {
            // Top-level keys must come before the first table.
            let mut at = first_table;
            while at > 0 && lines[at - 1].trim().is_empty() {
                at -= 1;
            }
            lines.insert(at, line);
        }
        (None, None) => {}
    }
    let mut out = lines.join("\n");
    out.push('\n');
    out
}

/// Whether `dir` already holds a world (or something `init` must not touch).
pub fn world_exists(dir: &Path) -> bool {
    [WORLD_TOML, WORLD_DB, OWNER_TOKEN].iter().any(|f| dir.join(f).exists())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn internet_and_public_address_parse_and_round_trip() {
        let old = WorldFile::parse("name = \"x\"\n").unwrap();
        assert!(!old.internet && old.public_address.is_none());
        assert!(!old.to_toml().contains("\ninternet ="), "defaults are not written");
        let file =
            WorldFile::parse("internet = true\npublic_address = \"home.example.org:9000\"\n")
                .unwrap();
        assert!(file.internet);
        assert_eq!(file.public_address.as_deref(), Some("home.example.org:9000"));
        assert_eq!(WorldFile::parse(&file.to_toml()).unwrap(), file);
        for bad in [
            "wss://a.org",
            "a.org/ws",
            "a b",
            "",
            "a.org:0",
            "a.org:99999",
            "a.org:x",
            "[::1",
            "a_b.org",
        ] {
            let text = format!("public_address = {:?}\n", bad);
            assert!(WorldFile::parse(&text).is_err(), "{bad:?} should be refused");
        }
    }

    #[test]
    fn public_addresses() {
        let a = |t: &str| PublicAddress::parse(t).unwrap().authority(7878);
        assert_eq!(a("home.example.org"), "home.example.org:7878");
        assert_eq!(a("home.example.org:9"), "home.example.org:9");
        assert_eq!(a("203.0.113.5"), "203.0.113.5:7878");
        assert_eq!(a("[2001:db8::1]:9"), "[2001:db8::1]:9");
        assert_eq!(a("2001:db8::1"), "[2001:db8::1]:7878");
        assert_eq!(a("[2001:db8::1]"), "[2001:db8::1]:7878");
    }

    #[test]
    fn empty_file_gives_defaults() {
        let file = WorldFile::parse("").unwrap();
        assert_eq!(file, WorldFile::default());
        let config = file.world_config();
        let default = WorldConfig::default();
        assert_eq!(config, default);
        assert_eq!(config.chat_retention_ms, 3 * 60 * 60 * 1000);
        assert_eq!(file.default_role, RoleName::Builder);
    }

    #[test]
    fn max_outbound_bytes_is_configurable_and_bounded() {
        assert_eq!(SecurityConfig::default().max_outbound_bytes, 8 * 1024 * 1024);
        let file = WorldFile::parse("[security]\nmax_outbound_bytes = 1000000").unwrap();
        assert_eq!(file.security.max_outbound_bytes, 1_000_000);
        assert!(WorldFile::parse("[security]\nmax_outbound_bytes = 100").is_err());
        assert!(WorldFile::parse("[security]\nmax_outbound_bytes = 2000000000").is_err());
    }

    #[test]
    fn the_script_budget_per_tick_is_configurable_and_bounded() {
        let file = WorldFile::parse("script_instructions_per_tick = 2000000").unwrap();
        assert_eq!(file.world_config().script_instructions_per_tick, 2_000_000);
        assert_eq!(
            crate::scripts::limits_for(&file.world_config()).instructions_per_tick,
            2_000_000
        );
        assert_eq!(WorldFile::parse(&file.to_toml()).unwrap(), file);
        // Not written while it is the default.
        assert!(
            !WorldFile::default()
                .to_toml()
                .lines()
                .any(|l| l.starts_with("script_instructions_per_tick"))
        );
        assert!(WorldFile::parse("script_instructions_per_tick = 10").is_err());
    }

    #[test]
    fn full_file_maps_onto_world_config() {
        let text = r#"
name = "Island"
description = "sand and palms"
default_role = "visitor"
max_users = 8
spawn_point = [1.0, 2.0, 3.0]
ground_size = 100
ground = "sand"
sky = "dusk"
time_of_day = 18.5
chat_retention_minutes = 10
chat_history_max = 50
scripts = false

[bounds]
min = [-50, -5, -50]
max = [50, 100, 50]

[limits]
max_objects = 500
walk_speed = 3.5
max_text_chars = 40
max_script_bytes = 8192
max_scripted_objects = 3
touch_radius = 4.5
"#;
        let file = WorldFile::parse(text).unwrap();
        assert_eq!(file.default_role, RoleName::Visitor);
        let c = file.world_config();
        assert_eq!(c.name, "Island");
        assert_eq!(c.description, "sand and palms");
        assert_eq!(c.spawn_point, Vec3::new(1.0, 2.0, 3.0));
        assert_eq!(c.bounds_min, Vec3::new(-50.0, -5.0, -50.0));
        assert_eq!(c.bounds_max, Vec3::new(50.0, 100.0, 50.0));
        assert_eq!(c.ground_size, 100.0);
        assert_eq!(c.ground, "sand");
        assert_eq!(c.sky, "dusk");
        assert_eq!(c.time_of_day, 18.5);
        assert_eq!(c.chat_retention_ms, 600_000);
        assert_eq!(c.chat_history_max, 50);
        assert_eq!(c.limits.max_users, 8);
        assert_eq!(c.limits.max_objects, 500);
        assert_eq!(c.limits.walk_speed, 3.5);
        assert_eq!(c.limits.run_speed, Limits::default().run_speed);
        assert!(!c.scripts_enabled);
        assert_eq!(c.limits.max_text_chars, 40);
        assert_eq!(c.limits.max_script_bytes, 8192);
        assert_eq!(c.limits.max_scripted_objects, 3);
        assert_eq!(c.limits.touch_radius, 4.5);
        // Scripts are on unless switched off, and `scripts = true` is not written.
        assert!(WorldFile::default().world_config().scripts_enabled);
        assert!(!WorldFile::default().to_toml().lines().any(|l| l.starts_with("scripts")));
        let off = WorldFile { scripts: false, ..WorldFile::default() };
        assert!(off.to_toml().lines().any(|l| l == "scripts = false"));
        assert_eq!(WorldFile::parse(&off.to_toml()).unwrap(), off);
    }

    #[test]
    fn worn_scripts_are_on_unless_switched_off() {
        let c = WorldFile::default().world_config();
        assert!(c.worn_scripts && c.scripts_enabled);
        assert!(!WorldFile::default().to_toml().lines().any(|l| l.starts_with("worn_scripts")));
        let file = WorldFile::parse("worn_scripts = false\n").unwrap();
        let c = file.world_config();
        assert!(!c.worn_scripts);
        assert!(c.scripts_enabled, "object scripts still run");
        assert!(file.to_toml().lines().any(|l| l == "worn_scripts = false"));
        assert_eq!(WorldFile::parse(&file.to_toml()).unwrap(), file);
        let err = format!("{:#}", WorldFile::parse("worn_scripts = 1").unwrap_err());
        assert!(err.contains("worn_scripts"), "{err}");
    }

    #[test]
    fn unknown_keys_are_refused_with_their_name() {
        let err = WorldFile::parse("nmae = \"x\"\n").unwrap_err().to_string();
        assert!(err.contains("nmae"), "{err}");
        let err = WorldFile::parse("[limits]\nmax_users = 3\n").unwrap_err().to_string();
        assert!(err.contains("max_users"), "{err}");
        let err = WorldFile::parse("[bounds]\nmin = [0,0,0]\nmax=[1,1,1]\nmid = 1\n")
            .unwrap_err()
            .to_string();
        assert!(err.contains("mid"), "{err}");
    }

    #[test]
    fn bad_values_are_refused() {
        for (text, needle) in [
            ("max_users = 0", "max_users"),
            ("max_users = 65", "max_users"),
            ("name = \"\"", "name"),
            ("time_of_day = 25", "time_of_day"),
            ("ground = \"Deep Water\"", "ground"),
            ("spawn_point = [0, 0, 500]", "spawn_point"),
            ("[bounds]\nmin = [1,1,1]\nmax = [0,2,2]", "bounds"),
            ("password_hash = \"plain\"", "password_hash"),
            ("default_role = \"admin\"", "default_role"),
            ("[limits]\nmin_scale = 10\nmax_scale = 1", "min_scale"),
            ("[limits]\nwalk_speed = -1", "walk_speed"),
            ("[limits]\ntouch_radius = 0", "touch_radius"),
            ("[limits]\nmax_script_bytes = 0", "max_script_bytes"),
            ("[limits]\nmax_script_bytes = 1000000", "max_script_bytes"),
            ("[limits]\nmax_text_chars = 0", "max_text_chars"),
            ("scripts = \"no\"", "scripts"),
        ] {
            let err = format!("{:#}", WorldFile::parse(text).unwrap_err());
            assert!(err.contains(needle), "{text:?} gave {err}");
        }
    }

    #[test]
    fn security_defaults_and_overrides() {
        let file = WorldFile::parse("name = \"x\"").unwrap();
        assert_eq!(file.security, SecurityConfig::default());
        assert!(!file.to_toml().contains("\n[security]"));
        let file = WorldFile::parse("[security]\nmax_failures = 3\nlockout_secs = 60").unwrap();
        assert_eq!(file.security.max_failures, 3);
        assert_eq!(file.security.lockout_secs, 60);
        assert_eq!(file.security.max_pending, 64);
        assert_eq!(WorldFile::parse(&file.to_toml()).unwrap(), file);
    }

    #[test]
    fn invalid_security_values_are_refused() {
        for (text, needle) in [
            ("[security]\nmax_failures = 0", "security.max_failures"),
            ("[security]\nmax_failures = 101", "security.max_failures"),
            ("[security]\nfailure_window_secs = 0", "security.failure_window_secs"),
            ("[security]\nlockout_secs = 99999999", "security.lockout_secs"),
            ("[security]\nmax_connections_per_address = 0", "max_connections_per_address"),
            ("[security]\nmax_pending = 0", "security.max_pending"),
            ("[security]\nmax_pending = 100000", "security.max_pending"),
            ("[security]\nmax_failure = 3", "max_failure"),
        ] {
            let err = format!("{:#}", WorldFile::parse(text).unwrap_err());
            assert!(err.contains(needle), "{text:?} gave {err}");
        }
    }

    #[test]
    fn written_file_parses_back() {
        let mut file = WorldFile {
            name: "Quote \"me\"".into(),
            description: "line\nbreak".into(),
            ..WorldFile::default()
        };
        file.limits.max_objects = Some(7);
        file.password_hash = Some(crate::auth::hash_password("pw").unwrap());
        let text = file.to_toml();
        assert!(text.starts_with("# Tinyverse"));
        assert_eq!(WorldFile::parse(&text).unwrap(), file);
    }

    #[test]
    fn password_hash_edit_keeps_the_rest() {
        let original = WorldFile::default().to_toml();
        let hash = crate::auth::hash_password("secret").unwrap();
        let with = edit_password_hash(&original, Some(&hash));
        let parsed = WorldFile::parse(&with).unwrap();
        assert_eq!(parsed.password_hash.as_deref(), Some(hash.as_str()));
        assert!(with.starts_with("# Tinyverse"));

        let other = crate::auth::hash_password("other").unwrap();
        let replaced = edit_password_hash(&with, Some(&other));
        assert_eq!(replaced.matches("password_hash").count(), 1);
        assert_eq!(WorldFile::parse(&replaced).unwrap().password_hash, Some(other));

        let cleared = edit_password_hash(&replaced, None);
        assert_eq!(WorldFile::parse(&cleared).unwrap(), WorldFile::default());
        assert!(!cleared.contains("password_hash ="));
    }
}
