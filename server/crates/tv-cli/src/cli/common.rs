//! Shared by the commands: exit codes, the failure type, output and
//! connection setup.

use std::{io::Write, time::Duration};

use tv_proto::{
    Encoding,
    v1::{Appearance, ClientKind, Color, client_message::Body as CBody},
};

use super::{Global, Kind};
use crate::client::{Client, ClientError, ClientOptions};

/// Everything worked.
pub const EXIT_OK: i32 = 0;
/// A check or command failed (including bad usage).
pub const EXIT_FAILED: i32 = 1;
/// Could not connect, or the server refused the `Hello`.
pub const EXIT_CONNECT: i32 = 2;

/// How long one-shot commands wait for a reply.
pub const REPLY_TIMEOUT: Duration = Duration::from_secs(10);

/// Loads `--ca-file`, refusing it for anything but a wss:// URL.
pub fn ca_certs(g: &Global) -> Result<Vec<rustls::pki_types::CertificateDer<'static>>, Failure> {
    let Some(path) = &g.ca_file else { return Ok(Vec::new()) };
    if !g.url.to_ascii_lowercase().starts_with("wss://") {
        return Err(Failure::Failed(format!(
            "--ca-file only applies to wss:// URLs, but --url is {}",
            g.url
        )));
    }
    crate::tls::load_ca_file(path).map_err(Failure::Failed)
}

/// Why a command did not succeed.
#[derive(Debug)]
pub enum Failure {
    /// Could not connect or was refused: exit 2.
    Connect(String),
    /// Anything else: exit 1.
    Failed(String),
}

impl Failure {
    pub fn exit_code(&self) -> i32 {
        match self {
            Failure::Connect(_) => EXIT_CONNECT,
            Failure::Failed(_) => EXIT_FAILED,
        }
    }
}

impl From<ClientError> for Failure {
    fn from(e: ClientError) -> Self {
        Failure::Failed(e.to_string())
    }
}

pub(crate) fn emit(out: &mut dyn Write, line: impl AsRef<str>) {
    let _ = writeln!(out, "{}", line.as_ref());
    let _ = out.flush();
}

fn random_suffix() -> String {
    format!("{:04x}", rand::random::<u16>())
}

/// A random, clearly visible body colour.
pub fn random_appearance() -> Appearance {
    let hue = rand::random::<f32>() * 6.0;
    let x = 1.0 - (hue % 2.0 - 1.0).abs();
    let (r, g, b) = match hue as u32 {
        0 => (1.0, x, 0.0),
        1 => (x, 1.0, 0.0),
        2 => (0.0, 1.0, x),
        3 => (0.0, x, 1.0),
        4 => (x, 0.0, 1.0),
        _ => (1.0, 0.0, x),
    };
    Appearance { body_color: Some(Color { r, g, b, a: 1.0 }), ..Default::default() }
}

/// Reads a token file, trimming whitespace.
pub fn read_token_file(path: &std::path::Path) -> Result<String, Failure> {
    let t = std::fs::read_to_string(path)
        .map_err(|e| Failure::Failed(format!("cannot read token file {}: {e}", path.display())))?;
    let t = t.trim().to_string();
    if t.is_empty() {
        return Err(Failure::Failed(format!("token file {} is empty", path.display())));
    }
    Ok(t)
}

/// Builds connection options from the global flags.
pub fn client_options(g: &Global) -> Result<ClientOptions, Failure> {
    resolve(g).map(|(o, _)| o)
}

/// [`client_options`], and whether the invite in `--url` is what it joins with.
fn resolve(g: &Global) -> Result<(ClientOptions, bool), Failure> {
    let link = crate::link::parse(&g.url).map_err(Failure::Failed)?;
    if g.save_token.is_some() && link.invite.is_none() {
        return Err(Failure::Failed(
            "--save-token needs an invite link (#sha256=…&invite=…) in --url".into(),
        ));
    }
    if g.token.is_some() && g.token_file.is_some() {
        return Err(Failure::Failed("give --token or --token-file, not both".into()));
    }
    let token = match (&g.token, &g.token_file) {
        (Some(t), _) => t.clone(),
        (None, Some(p)) => read_token_file(p)?,
        (None, None) => String::new(),
    };
    // An explicit token wins over the invite in the link.
    let by_invite = token.is_empty() && link.invite.is_some();
    let token = match (&link.invite, token.is_empty()) {
        (Some(invite), true) => invite.clone(),
        _ => token,
    };
    let name = match &g.name {
        Some(n) => n.clone(),
        None if !token.is_empty() && !by_invite => String::new(),
        None => format!("tv-cli-{}", random_suffix()),
    };
    let mut o = ClientOptions::new(&link.url);
    o.name = name;
    o.password = g.password.clone().unwrap_or_default();
    o.token = token;
    o.kind = match g.kind {
        Kind::Human => ClientKind::Human,
        Kind::Agent => ClientKind::Agent,
    };
    o.encoding = if g.json { Encoding::Json } else { Encoding::Binary };
    o.appearance = Some(random_appearance());
    o.ca_certs = ca_certs(g)?;
    Ok((o, by_invite))
}

pub(super) async fn join(g: &Global) -> Result<Client, Failure> {
    let (opts, by_invite) = resolve(g)?;
    let client = Client::connect(opts).await.map_err(|e| Failure::Connect(e.to_string()))?;
    if by_invite {
        let token = &client.welcome().session_token;
        if token.is_empty() {
            return Err(Failure::Connect("the server joined us but sent no session token".into()));
        }
        eprintln!("session token: {token}");
        if let Some(path) = &g.save_token {
            write_secret_file(path, token).map_err(|e| {
                Failure::Failed(format!("cannot save the token to {}: {e}", path.display()))
            })?;
        }
    }
    Ok(client)
}

/// Writes `text` and a newline to `path`, readable by the owner only.
pub fn write_secret_file(path: &std::path::Path, text: &str) -> std::io::Result<()> {
    use std::os::unix::fs::{OpenOptionsExt, PermissionsExt};
    let mut f = std::fs::OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(true)
        .mode(0o600)
        .open(path)?;
    f.set_permissions(std::fs::Permissions::from_mode(0o600))?;
    writeln!(f, "{text}")
}

pub(super) fn secs(d: Option<f64>) -> Result<Option<Duration>, Failure> {
    match d {
        None => Ok(None),
        Some(s) if s.is_finite() && s >= 0.0 => Ok(Some(Duration::from_secs_f64(s))),
        Some(s) => Err(Failure::Failed(format!("bad duration {s}"))),
    }
}

/// One request on its own connection, for the reply.
pub(super) async fn join_request(
    g: &Global,
    body: CBody,
) -> Result<tv_proto::v1::ServerMessage, Failure> {
    let mut client = join(g).await?;
    let reply = client.request(body, REPLY_TIMEOUT).await;
    client.close().await;
    Ok(reply?)
}
