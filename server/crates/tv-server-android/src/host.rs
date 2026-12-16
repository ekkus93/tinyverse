//! The plain Rust API: worlds in a directory, one of them running.

use std::collections::BTreeMap;
use std::net::{IpAddr, Ipv4Addr, SocketAddr};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard};

use serde::Serialize;
use tokio::runtime::Runtime;
use tv_server::admin::{AdminError, HostAdmin};
use tv_server::config::{WorldDir, WorldFile, world_exists};
use tv_server::listeners::ListenerInfo;
use tv_server::tls::{self, TlsFiles};
use tv_server::{ServerHandle, Tuning, cli, template};
use tv_world::{Role, UserId};

use crate::logs;

/// Written into a world's directory by [`Host::create_world`], so the list of
/// worlds can show the template. Linux ignores it.
const TEMPLATE_FILE: &str = "template.txt";
const MAX_NAME_CHARS: usize = 64;

/// What can go wrong; the messages are meant to be shown to a person.
#[derive(Debug, thiserror::Error)]
pub enum Error {
    #[error("the server library has not been initialised (call init first)")]
    NotInitialised,
    #[error("{0:?} is not a usable world name: {1}")]
    BadName(String, &'static str),
    #[error("there is already a world called {0:?}")]
    WorldExists(String),
    #[error("there is no world called {0:?}")]
    NoSuchWorld(String),
    #[error("{0}")]
    BadTemplate(String),
    #[error("the world {0:?} is running; stop it first")]
    WorldRunning(String),
    #[error("the world {0:?} is already running; stop it first")]
    AlreadyRunning(String),
    #[error("no world is running")]
    NotRunning,
    #[error("refusing the address {addr}: {why}")]
    BadAddress { addr: IpAddr, why: &'static str },
    #[error("{0:?} is not a role; use visitor, builder or owner")]
    BadRole(String),
    #[error("{0}")]
    Admin(#[from] AdminError),
    #[error("{0}")]
    Failed(String),
}

impl Error {
    fn failed(e: anyhow::Error) -> Error {
        Error::Failed(format!("{e:#}"))
    }
}

pub type Result<T> = std::result::Result<T, Error>;

/// A world on disk.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct WorldInfo {
    /// The name the world was created with; also its directory's name.
    pub name: String,
    pub dir: PathBuf,
    /// The template it was made from, when this library made it.
    pub template: Option<String>,
    pub has_password: bool,
}

/// One address to give to other people.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct ShareAddress {
    /// `loopback` (this phone's own client, plain) or `network` (TLS, pinned).
    pub kind: &'static str,
    /// `ws://127.0.0.1:<port>/ws`, or `wss://<addr>:<port>/ws#sha256=<hex>`.
    pub url: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct Status {
    pub running: bool,
    pub world: Option<String>,
    pub port: Option<u16>,
    pub users_online: usize,
    /// The certificate's SHA-256 fingerprint, `AB:CD:...`.
    pub fingerprint: Option<String>,
    /// The same as the hex string used in `#sha256=` addresses.
    pub sha256: Option<String>,
    pub addresses: Vec<ShareAddress>,
}

/// A user of the running world.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct UserView {
    pub id: String,
    pub name: String,
    pub role: &'static str,
    pub banned: bool,
    pub ban_reason: Option<String>,
    pub online: bool,
}

/// A built-in template.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct TemplateInfo {
    pub name: String,
    pub title: String,
    pub description: String,
}

struct Running {
    world: String,
    handle: ServerHandle,
    /// The TLS listeners, by address.
    network: BTreeMap<Ipv4Addr, ListenerInfo>,
}

#[derive(Default)]
struct Inner {
    worlds_dir: Option<PathBuf>,
    running: Option<Running>,
}

/// The host: worlds in one directory, at most one running. Every method is
/// blocking and may be called from any thread.
pub struct Host {
    rt: Runtime,
    inner: Mutex<Inner>,
}

fn role_name(role: Role) -> &'static str {
    match role {
        Role::Visitor => "visitor",
        Role::Builder => "builder",
        Role::Owner => "owner",
    }
}

fn parse_role(text: &str) -> Result<Role> {
    match text.trim().to_ascii_lowercase().as_str() {
        "visitor" => Ok(Role::Visitor),
        "builder" => Ok(Role::Builder),
        "owner" => Ok(Role::Owner),
        _ => Err(Error::BadRole(text.to_owned())),
    }
}

/// A world's name is its directory's name, so it must be one plain path
/// component.
fn check_name(name: &str) -> Result<()> {
    let bad = |why| Err(Error::BadName(name.to_owned(), why));
    if name.trim().is_empty() {
        return bad("it is empty");
    }
    if name != name.trim() {
        return bad("it starts or ends with a space");
    }
    if name.chars().count() > MAX_NAME_CHARS {
        return bad("it is too long");
    }
    if name.starts_with('.') {
        return bad("it starts with a dot");
    }
    if name.chars().any(|c| {
        c.is_control() || matches!(c, '/' | '\\' | ':' | '*' | '?' | '"' | '<' | '>' | '|')
    }) {
        return bad("it has a character that file names cannot hold");
    }
    Ok(())
}

/// The addresses [`Host::set_listeners`] serves: private IPv4, and the shared
/// range 100.64/10, which some Wi-Fi networks hand out. Which interface an
/// address belongs to (never mobile data) is the app's check.
fn check_address(ip: IpAddr, allow_loopback: bool) -> Result<Ipv4Addr> {
    let bad = |why| Err(Error::BadAddress { addr: ip, why });
    match ip {
        IpAddr::V6(_) => bad("IPv6 is never served"),
        IpAddr::V4(v4) if v4.is_unspecified() => bad("all addresses are never served"),
        IpAddr::V4(v4) if v4.is_private() || is_shared(v4) => Ok(v4),
        IpAddr::V4(v4) if allow_loopback && v4.is_loopback() => Ok(v4),
        IpAddr::V4(_) => bad("not a private address (10/8, 172.16/12, 192.168/16, 100.64/10)"),
    }
}

fn is_shared(ip: Ipv4Addr) -> bool {
    let [a, b, ..] = ip.octets();
    a == 100 && (64..128).contains(&b)
}

impl Default for Host {
    fn default() -> Self {
        Host::new()
    }
}

impl Host {
    /// A host with its own runtime and the log ring installed.
    pub fn new() -> Host {
        logs::install();
        let rt = tokio::runtime::Builder::new_multi_thread()
            .worker_threads(2)
            .thread_name("tv-server")
            .enable_all()
            .build()
            .expect("cannot start the Tokio runtime");
        Host { rt, inner: Mutex::new(Inner::default()) }
    }

    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn worlds_dir(inner: &Inner) -> Result<&Path> {
        inner.worlds_dir.as_deref().ok_or(Error::NotInitialised)
    }

    fn world_path(inner: &Inner, name: &str) -> Result<PathBuf> {
        check_name(name)?;
        Ok(Self::worlds_dir(inner)?.join(name))
    }

    /// Sets the directory the worlds live in (made if missing).
    pub fn init(&self, worlds_dir: &Path) -> Result<()> {
        std::fs::create_dir_all(worlds_dir)
            .map_err(|e| Error::Failed(format!("cannot create {}: {e}", worlds_dir.display())))?;
        self.lock().worlds_dir = Some(worlds_dir.to_owned());
        tracing::info!(dir = %worlds_dir.display(), "worlds directory set");
        Ok(())
    }

    /// The built-in templates.
    pub fn templates(&self) -> Result<Vec<TemplateInfo>> {
        Ok(template::all()
            .map_err(Error::failed)?
            .into_iter()
            .map(|t| TemplateInfo { name: t.name, title: t.title, description: t.description })
            .collect())
    }

    /// Makes a world from a template: `world.toml`, `world.db`, `owner.token`
    /// and a self-signed `cert.pem`/`key.pem`, as on Linux. The password, if
    /// given, must not be empty.
    pub fn create_world(
        &self,
        name: &str,
        template_name: &str,
        password: Option<&str>,
    ) -> Result<WorldInfo> {
        let inner = self.lock();
        let dir = Self::world_path(&inner, name)?;
        if dir.exists() {
            return Err(Error::WorldExists(name.to_owned()));
        }
        template::find(template_name).map_err(|e| Error::BadTemplate(format!("{e:#}")))?;
        let made = (|| -> anyhow::Result<()> {
            cli::init(
                &dir,
                Some(name.to_owned()),
                None,
                password.map(str::to_owned),
                template_name,
                &mut std::io::sink(),
            )?;
            tls::write_self_signed(&dir, &[], false)?;
            std::fs::write(dir.join(TEMPLATE_FILE), format!("{template_name}\n"))?;
            Ok(())
        })();
        if let Err(e) = made {
            let _ = std::fs::remove_dir_all(&dir);
            return Err(Error::failed(e));
        }
        tracing::info!(world = name, template = template_name, "world created");
        Ok(read_world(name, &dir).expect("a world just made reads back"))
    }

    /// Removes a world's directory. Not the running world.
    pub fn delete_world(&self, name: &str) -> Result<()> {
        let inner = self.lock();
        let dir = Self::world_path(&inner, name)?;
        if inner.running.as_ref().is_some_and(|r| r.world == name) {
            return Err(Error::WorldRunning(name.to_owned()));
        }
        if !world_exists(&dir) {
            return Err(Error::NoSuchWorld(name.to_owned()));
        }
        std::fs::remove_dir_all(&dir)
            .map_err(|e| Error::Failed(format!("cannot delete {}: {e}", dir.display())))?;
        tracing::info!(world = name, "world deleted");
        Ok(())
    }

    /// The worlds in the directory, by name.
    pub fn list_worlds(&self) -> Result<Vec<WorldInfo>> {
        let inner = self.lock();
        let root = Self::worlds_dir(&inner)?;
        let entries = std::fs::read_dir(root)
            .map_err(|e| Error::Failed(format!("cannot read {}: {e}", root.display())))?;
        let mut worlds: Vec<WorldInfo> = entries
            .filter_map(|e| e.ok())
            .filter(|e| e.path().join(tv_server::config::WORLD_TOML).exists())
            .filter_map(|e| read_world(&e.file_name().to_string_lossy(), &e.path()))
            .collect();
        worlds.sort_by(|a, b| a.name.cmp(&b.name));
        Ok(worlds)
    }

    /// Sets or, with `None`, clears the join password. It applies at the next
    /// start, as on Linux. An empty password is refused.
    pub fn set_password(&self, name: &str, password: Option<&str>) -> Result<()> {
        let inner = self.lock();
        let dir = Self::world_path(&inner, name)?;
        if !world_exists(&dir) {
            return Err(Error::NoSuchWorld(name.to_owned()));
        }
        cli::password(&dir, password.is_none(), password.map(str::to_owned), &mut std::io::sink())
            .map_err(Error::failed)?;
        tracing::info!(world = name, set = password.is_some(), "join password changed");
        Ok(())
    }

    /// Starts a world: loopback `127.0.0.1:<port>` without TLS, in local-only
    /// mode. Port 0 picks a free port (see [`Host::status`]). A world without
    /// a certificate (one moved from Linux) gets a self-signed one.
    pub fn start(&self, name: &str, port: u16) -> Result<()> {
        let mut inner = self.lock();
        if let Some(r) = &inner.running {
            return Err(Error::AlreadyRunning(r.world.clone()));
        }
        let dir = Self::world_path(&inner, name)?;
        if !world_exists(&dir) {
            return Err(Error::NoSuchWorld(name.to_owned()));
        }
        let files = TlsFiles::in_dir(&dir);
        if !files.cert.exists() || !files.key.exists() {
            tls::write_self_signed(&dir, &[], true).map_err(Error::failed)?;
        }
        let tuning = Tuning { local_only: true, plain_first_listener: true, ..Tuning::default() };
        let bind = SocketAddr::new(Ipv4Addr::LOCALHOST.into(), port);
        let handle = self
            .rt
            .block_on(tv_server::start_with(&dir, bind, tuning, Some(&files)))
            .map_err(Error::failed)?;
        tracing::info!(world = name, addr = %handle.addr(), "world started");
        inner.running = Some(Running { world: name.to_owned(), handle, network: BTreeMap::new() });
        Ok(())
    }

    /// Saves the world and stops it, as SIGINT does on Linux. The host is
    /// stopped even when the save is reported as failed.
    pub fn stop(&self) -> Result<()> {
        let mut inner = self.lock();
        let running = inner.running.take().ok_or(Error::NotRunning)?;
        tracing::info!(world = %running.world, "stopping");
        self.rt.block_on(running.handle.shutdown()).map_err(Error::failed)
    }

    /// Makes the network listeners match `addresses`: each is served with TLS
    /// on the running port, and listeners for addresses no longer given are
    /// removed. Loopback stays as it is. Only private IPv4 addresses are
    /// accepted; if any address is refused nothing changes. If a socket
    /// cannot be bound, the listeners added so far are removed again.
    pub fn set_listeners(&self, addresses: &[IpAddr]) -> Result<()> {
        self.set_listeners_inner(addresses, false)
    }

    fn set_listeners_inner(&self, addresses: &[IpAddr], allow_loopback: bool) -> Result<()> {
        let mut want = Vec::new();
        for ip in addresses {
            let v4 = check_address(*ip, allow_loopback)?;
            if !want.contains(&v4) {
                want.push(v4);
            }
        }
        let mut inner = self.lock();
        let running = inner.running.as_mut().ok_or(Error::NotRunning)?;
        let port = running.handle.addr().port();
        let have: Vec<Ipv4Addr> = running.network.keys().copied().collect();
        self.rt.block_on(async {
            let mut added = Vec::new();
            for ip in want.iter().filter(|ip| !have.contains(ip)) {
                match running.handle.add_listener(SocketAddr::new((*ip).into(), port), true).await {
                    Ok(info) => added.push((*ip, info)),
                    Err(e) => {
                        for (_, info) in added {
                            let _ = running.handle.remove_listener(info.id).await;
                        }
                        return Err(Error::failed(e));
                    }
                }
            }
            for (ip, info) in added {
                running.network.insert(ip, info);
            }
            for ip in have.iter().filter(|ip| !want.contains(ip)) {
                if let Some(info) = running.network.remove(ip) {
                    running.handle.remove_listener(info.id).await.map_err(Error::failed)?;
                }
            }
            Ok(())
        })
    }

    /// What is running now, and the addresses to share.
    pub fn status(&self) -> Status {
        let (admin, mut status) = {
            let inner = self.lock();
            let Some(r) = &inner.running else {
                return Status {
                    running: false,
                    world: None,
                    port: None,
                    users_online: 0,
                    fingerprint: None,
                    sha256: None,
                    addresses: Vec::new(),
                };
            };
            let pin = r.handle.tls_pin();
            let mut addresses = Vec::new();
            for l in r.handle.listeners() {
                if l.tls {
                    let pin = pin.map(|p| format!("#{p}")).unwrap_or_default();
                    addresses.push(ShareAddress {
                        kind: "network",
                        url: format!("{}{pin}", l.ws_url()),
                    });
                } else {
                    addresses.push(ShareAddress { kind: "loopback", url: l.ws_url() });
                }
            }
            // Loopback first, then the network addresses in address order.
            addresses.sort_by(|a, b| {
                (a.kind != "loopback", &a.url).cmp(&(b.kind != "loopback", &b.url))
            });
            (
                r.handle.admin(),
                Status {
                    running: true,
                    world: Some(r.world.clone()),
                    port: Some(r.handle.addr().port()),
                    users_online: 0,
                    fingerprint: r.handle.tls_fingerprint().map(str::to_owned),
                    sha256: pin.map(|p| p.hex()),
                    addresses,
                },
            )
        };
        if let Ok(users) = self.rt.block_on(admin.users()) {
            status.users_online = users.iter().filter(|u| u.online).count();
        }
        status
    }

    fn admin(&self) -> Result<HostAdmin> {
        self.lock().running.as_ref().map(|r| r.handle.admin()).ok_or(Error::NotRunning)
    }

    /// Every user the world has seen.
    pub fn users(&self) -> Result<Vec<UserView>> {
        let admin = self.admin()?;
        let mut users: Vec<UserView> = self
            .rt
            .block_on(admin.users())?
            .into_iter()
            .map(|u| UserView {
                id: u.id.0,
                name: u.name,
                role: role_name(u.role),
                banned: u.banned,
                ban_reason: u.ban_reason,
                online: u.online,
            })
            .collect();
        users.sort_by(|a, b| (!a.online, &a.name, &a.id).cmp(&(!b.online, &b.name, &b.id)));
        Ok(users)
    }

    /// Changes a user's role; refused for the world's last owner
    /// ([`AdminError::LastOwner`]).
    pub fn set_role(&self, user: &str, role: &str) -> Result<()> {
        let (admin, role) = (self.admin()?, parse_role(role)?);
        Ok(self.rt.block_on(admin.set_role(&UserId(user.to_owned()), role))?)
    }

    /// Disconnects a connected user; they may rejoin.
    pub fn kick(&self, user: &str) -> Result<()> {
        let admin = self.admin()?;
        Ok(self.rt.block_on(admin.kick(&UserId(user.to_owned()), ""))?)
    }

    /// Bans a user (an empty reason gets a default); refused for the world's
    /// last owner.
    pub fn ban(&self, user: &str, reason: &str) -> Result<()> {
        let admin = self.admin()?;
        Ok(self.rt.block_on(admin.ban(&UserId(user.to_owned()), reason))?)
    }

    pub fn unban(&self, user: &str) -> Result<()> {
        let admin = self.admin()?;
        Ok(self.rt.block_on(admin.unban(&UserId(user.to_owned())))?)
    }

    /// Recent log lines with a sequence number of `since` or more, and the
    /// number to ask for next. See [`logs::lines_since`].
    pub fn log_lines(&self, since: u64) -> (Vec<(u64, String)>, u64) {
        logs::lines_since(since)
    }
}

impl Drop for Host {
    fn drop(&mut self) {
        let _ = self.stop();
    }
}

fn read_world(name: &str, dir: &Path) -> Option<WorldInfo> {
    let file = match WorldFile::load(&WorldDir::new(dir)) {
        Ok(file) => file,
        Err(e) => {
            tracing::warn!(world = name, "cannot read world.toml: {e:#}");
            return None;
        }
    };
    let template = std::fs::read_to_string(dir.join(TEMPLATE_FILE))
        .ok()
        .map(|t| t.trim().to_owned())
        .filter(|t| !t.is_empty());
    Some(WorldInfo {
        name: name.to_owned(),
        dir: dir.to_owned(),
        template,
        has_password: file.password_hash.is_some(),
    })
}

#[cfg(test)]
mod tests;
