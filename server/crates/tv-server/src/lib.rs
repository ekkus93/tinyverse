//! The Tinyverse host server.
//!
//! [`start`] opens a world directory and serves it: `GET /ws` (the protocol),
//! `GET /info` and `GET /health`, over plain HTTP or, with [`start_with`] and
//! a certificate, over TLS (`wss://` and HTTPS on the same port; see
//! [`tls`]). One task ([`hub`]) owns the world; one task
//! per connection ([`session`]) speaks the protocol; the store runs on its
//! own thread ([`store`]). The binary `tinyverse-server` wraps this in a CLI
//! ([`cli`]).
//!
//! Tests start a server in-process on port 0:
//!
//! ```no_run
//! # async fn demo(dir: &std::path::Path) -> anyhow::Result<()> {
//! let server = tv_server::start(dir, "127.0.0.1:0".parse()?, Default::default()).await?;
//! println!("{}", server.ws_url());
//! server.shutdown().await?;
//! # Ok(()) }
//! ```

pub mod admin;
pub mod assets;
pub mod auth;
pub mod cli;
pub mod config;
pub mod convert;
mod glb;
pub mod guard;
pub mod hub;
pub mod limited;
pub mod listeners;
pub mod netclass;
pub mod persist;
pub mod ratelimit;
pub mod scripts;
pub mod session;
pub mod store;
pub mod template;
pub mod terrain;
pub mod tls;

use std::net::SocketAddr;
use std::path::Path;
use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};

use anyhow::{Context, bail};
use axum::Router;
use axum::extract::connect_info::Connected;
use axum::extract::{ConnectInfo, State, WebSocketUpgrade};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use axum::serve::IncomingStream;
use serde::Serialize;
use tokio::sync::{mpsc, watch};
use tokio::task::JoinHandle;

use crate::config::{WorldDir, WorldFile};
use crate::hub::{Hub, HubTiming};
use crate::scripts::Scripts;
use crate::session::{SessionCtx, SessionTiming};
use crate::store::StoreHandle;

/// Milliseconds since the Unix epoch.
pub fn now_ms() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

/// Frames larger than this are cut off by the WebSocket layer itself; frames
/// between [`convert::MAX_MESSAGE_BYTES`] and this get a proper `Error`.
const WS_HARD_LIMIT: usize = 3 * 1024 * 1024;

/// Capacity of the channel from sessions to the world task.
const HUB_QUEUE: usize = 4096;

/// Timing and capacity knobs; the defaults are the protocol's. Tests shorten
/// them.
#[derive(Clone, Debug, Default)]
pub struct Tuning {
    pub session: SessionTiming,
    pub hub: HubTiming,
    /// Switch object scripts off for this run whatever `world.toml` says
    /// (`run --no-scripts`). Stored scripts are kept.
    pub no_scripts: bool,
    /// Internet mode for this run whatever `world.toml` says
    /// (`run --internet`).
    pub internet: bool,
    /// For tests only: allow internet mode without TLS, which `start_with`
    /// otherwise refuses. Like `peer_override` it is a field of `Tuning`,
    /// not of `world.toml` or the CLI, so a host cannot turn it on.
    pub allow_plain_internet: bool,
    /// Serve only peers [`netclass`] calls local (loopback, private and
    /// link-local ranges): any other peer's socket is closed at accept,
    /// before any TLS or HTTP work (a listener bound in `100.64.0.0/10` also
    /// serves peers from that range). For an embedding app that must never be
    /// reachable from the internet (the phone). Cannot be combined with
    /// internet mode: [`start_with`] fails.
    pub local_only: bool,
    /// Make the first listener plain (`ws://`) even though a certificate was
    /// given, so later [`ServerHandle::add_listener`] calls can still serve
    /// TLS with it. For an embedding app that keeps loopback plain and
    /// serves its network addresses over TLS.
    pub plain_first_listener: bool,
    /// For tests only: every connection counts as coming from this address
    /// (keeping its real port) instead of its own, so a loopback test
    /// connection can act as a remote peer. It is a field of `Tuning`, not
    /// of `world.toml` or the CLI, so it cannot be turned on by a host.
    pub peer_override: Option<std::net::IpAddr>,
    /// For tests only: every connection's [`netclass::Peer`] (after the
    /// override) is appended here when the WebSocket is accepted.
    pub peer_log: Option<PeerLog>,
}

/// A shared list of the peers a server has seen; see [`Tuning::peer_log`].
pub type PeerLog = Arc<std::sync::Mutex<Vec<netclass::Peer>>>;

/// A running server.
pub struct ServerHandle {
    addr: SocketAddr,
    /// Fingerprint (`AB:CD:…`) and pin of the certificate, with TLS.
    tls: Option<(String, tls::Pin)>,
    /// Whether the first listener (the one `addr` names) serves TLS.
    first_tls: bool,
    shutdown: watch::Sender<bool>,
    task: JoinHandle<anyhow::Result<()>>,
    listeners: Arc<listeners::Listeners>,
    admin: admin::HostAdmin,
}

impl ServerHandle {
    /// Starts listening on one more address while the world runs, with TLS
    /// (the world's certificate; an error if it has none) or without. Port 0
    /// picks a free port; the bound address is in the result. The listener
    /// feeds the same world and shares every limit with the others.
    pub async fn add_listener(
        &self,
        addr: SocketAddr,
        tls: bool,
    ) -> anyhow::Result<listeners::ListenerInfo> {
        self.listeners.add(addr, tls).await
    }

    /// Stops accepting on a listener and closes its socket before it returns.
    /// Sessions that came in through it stay connected (see [`listeners`]).
    /// Works for the first listener too. An error for an unknown or already
    /// removed id.
    pub async fn remove_listener(&self, id: listeners::ListenerId) -> anyhow::Result<()> {
        self.listeners.remove(id).await
    }

    /// The listeners now active, the first one included.
    pub fn listeners(&self) -> Vec<listeners::ListenerInfo> {
        self.listeners.list()
    }

    /// How many connections [`Tuning::local_only`] has closed so far.
    pub fn refused_connections(&self) -> u64 {
        self.listeners.refused()
    }

    /// Moderation calls for the embedding application.
    pub fn admin(&self) -> admin::HostAdmin {
        self.admin.clone()
    }

    /// The address the first listener is bound to.
    pub fn addr(&self) -> SocketAddr {
        self.addr
    }

    /// `ws://<addr>/ws`, or `wss://<addr>/ws` with TLS.
    pub fn ws_url(&self) -> String {
        let scheme = if self.first_tls { "wss" } else { "ws" };
        format!("{scheme}://{}{}", self.addr, tv_proto::WS_PATH)
    }

    /// `http://<addr>`, or `https://<addr>` with TLS.
    pub fn http_url(&self) -> String {
        let scheme = if self.first_tls { "https" } else { "http" };
        format!("{scheme}://{}", self.addr)
    }

    /// The SHA-256 fingerprint of the certificate, if serving TLS.
    pub fn tls_fingerprint(&self) -> Option<&str> {
        self.tls.as_ref().map(|(f, _)| f.as_str())
    }

    /// The certificate's pin (`sha256=<hex>`), if serving TLS.
    pub fn tls_pin(&self) -> Option<tls::Pin> {
        self.tls.as_ref().map(|(_, p)| *p)
    }

    /// Stops accepting connections, closes every session, writes the world
    /// to disk and waits for all of it. If the world could not be saved
    /// within [`hub::HubTiming::final_save`], the error is a
    /// [`hub::ShutdownLoss`] saying what was lost.
    pub async fn shutdown(self) -> anyhow::Result<()> {
        let _ = self.shutdown.send(true);
        self.task.await.context("server task panicked")?
    }

    /// Serves until `signal` completes (or the server fails), then shuts
    /// down cleanly.
    pub async fn run_until(mut self, signal: impl Future<Output = ()>) -> anyhow::Result<()> {
        tokio::select! {
            () = signal => self.shutdown().await,
            result = &mut self.task => result.context("server task panicked")?,
        }
    }
}

struct App {
    info: InfoStatic,
    users: Arc<AtomicUsize>,
    session: Arc<SessionCtx>,
}

struct InfoStatic {
    name: String,
    description: String,
    max_users: usize,
    password_required: bool,
}

/// The body of `GET /info`.
#[derive(Clone, Debug, Serialize, serde::Deserialize, PartialEq)]
pub struct Info {
    pub name: String,
    pub description: String,
    pub users: usize,
    pub max_users: usize,
    pub protocol_version: u32,
    pub server_version: String,
    pub password_required: bool,
}

/// Opens the world in `dir` and starts serving it on `bind` over plain
/// HTTP (port 0 picks a free port; see [`ServerHandle::addr`]).
pub async fn start(dir: &Path, bind: SocketAddr, tuning: Tuning) -> anyhow::Result<ServerHandle> {
    start_with(dir, bind, tuning, None).await
}

/// Like [`start`], serving TLS with the given certificate and key when
/// `tls` is set. A missing, unreadable or mismatched pair is an error before
/// anything else is opened.
pub async fn start_with(
    dir: &Path,
    bind: SocketAddr,
    tuning: Tuning,
    tls: Option<&tls::TlsFiles>,
) -> anyhow::Result<ServerHandle> {
    let tls = tls.map(tls::load).transpose()?;
    let dir = WorldDir::new(dir);
    let file = WorldFile::load(&dir)?;
    if tuning.local_only && (file.internet || tuning.internet) {
        bail!(
            "local-only cannot be combined with internet mode: one refuses every remote peer,              the other serves them"
        );
    }
    if (file.internet || tuning.internet) && tls.is_none() && !tuning.allow_plain_internet {
        bail!(
            "internet mode needs TLS: tokens and invites would cross the network in clear \
             text. Start with a certificate (`tinyverse-server tls self-signed`, or cert.pem \
             and key.pem in the world directory), or turn internet mode off"
        );
    }
    let mut config = file.world_config();
    if tuning.no_scripts {
        config.scripts_enabled = false;
    }

    let db = dir.db();
    let store = tokio::task::spawn_blocking(move || tv_store::Store::open(&db))
        .await?
        .with_context(|| format!("cannot open {}", dir.db().display()))?;
    let (store, _store_thread) = StoreHandle::spawn(store);
    let loaded = store.call(|s| s.load_world()).await?.context("cannot load the world")?;
    tracing::info!(
        objects = loaded.objects.len(),
        next_entity_id = loaded.next_entity_id,
        "world loaded"
    );
    let saved_next_id = loaded.next_entity_id;

    // The assets come before the world: its terrain is one (SPEC 23).
    let stored_assets = store.call(|s| s.load_assets()).await?.context("cannot load the assets")?;
    let mut assets = assets::Assets::new(stored_assets);
    tracing::info!(assets = assets.len(), "assets loaded");
    terrain::load(&file, &mut assets, &mut config)?;
    if let Some(t) = &config.terrain {
        let (low, high) = t.range();
        tracing::info!(name = %t.asset, samples = t.samples(), low, high, "terrain loaded");
    }

    let mut world = tv_world::World::new(config.clone(), loaded.objects, loaded.next_entity_id);
    world.load_inventories(loaded.inventories);

    // Scripts start before anyone can join, so the first snapshot already
    // shows which objects react to a touch.
    let stored_scripts =
        store.call(|s| s.load_scripts()).await?.context("cannot load the scripts")?;
    let mut scripts = Scripts::new(&config, now_ms());
    let count = stored_scripts.len();
    let failed = scripts.load_stored(stored_scripts, &mut world, now_ms());
    let item_scripts =
        store.call(|s| s.load_item_scripts()).await?.context("cannot load the item scripts")?;
    let items = scripts.load_items(item_scripts, &mut world);
    tracing::info!(
        scripts = count,
        failed,
        items,
        enabled = config.scripts_enabled,
        worn = config.worn_scripts,
        "scripts loaded"
    );

    let (shutdown_tx, shutdown_rx) = watch::channel(false);
    let (hub_tx, hub_rx) = mpsc::channel(HUB_QUEUE);
    let users = Arc::new(AtomicUsize::new(0));
    let admin_hub = hub_tx.clone();
    let store_for_admin = store.clone();
    let hub = Hub::new(world, scripts, assets, saved_next_id, store.clone(), users.clone());
    let hub_task = tokio::spawn(hub.run(hub_rx, shutdown_rx.clone(), tuning.hub.clone()));

    let guard = guard::Guard::new(&file.security);
    let session = Arc::new(SessionCtx {
        hub: hub_tx,
        store,
        password_hash: file.password_hash.clone(),
        default_role: file.default_role.into(),
        internet: file.internet || tuning.internet,
        max_users: config.limits.max_users,
        max_name_chars: config.limits.max_name_chars,
        users: users.clone(),
        timing: SessionTiming {
            outbound_queue_bytes: tuning
                .session
                .outbound_queue_bytes
                .or(Some(file.security.max_outbound_bytes)),
            ..tuning.session.clone()
        },
        shutdown: shutdown_rx.clone(),
        peer_override: tuning.peer_override,
        peer_log: tuning.peer_log.clone(),
        guard: guard.clone(),
    });
    let app = Arc::new(App {
        info: InfoStatic {
            name: config.name.clone(),
            description: config.description.clone(),
            max_users: config.limits.max_users,
            password_required: file.password_hash.is_some(),
        },
        users,
        session: session.clone(),
    });
    let router = Router::new()
        .route(tv_proto::WS_PATH, get(ws_handler))
        .route("/info", get(info_handler))
        .route("/health", get(|| async { "ok" }))
        .with_state(app);

    let peer_ctx = session;
    let fingerprint = tls.as_ref().map(|t| (t.fingerprint.clone(), t.pin));
    let listeners = Arc::new(listeners::Listeners::new(
        router,
        guard,
        Arc::new(move |addr| peer_ctx.peer_of(addr)),
        tls.as_ref().map(|t| t.config.clone()),
        tuning.local_only,
        shutdown_rx.clone(),
    ));
    let first = match listeners.add(bind, tls.is_some() && !tuning.plain_first_listener).await {
        Ok(first) => first,
        Err(e) => {
            let _ = shutdown_tx.send(true);
            let _ = hub_task.await;
            return Err(e);
        }
    };
    let admin = admin::HostAdmin::new(admin_hub, store_for_admin);
    let task = {
        let (listeners, mut stop) = (listeners.clone(), shutdown_rx);
        tokio::spawn(async move {
            let _ = stop.wait_for(|stop| *stop).await;
            let served = listeners.close_all().await;
            // The hub stops on the same signal and saves the world. What it
            // could not save is this task's error (a `hub::ShutdownLoss`), so
            // `run` exits non-zero.
            let saved = hub_task.await.context("world task panicked")?;
            saved.map_err(|loss| *loss)?;
            served.context("HTTP server failed")
        })
    };

    Ok(ServerHandle {
        addr: first.addr,
        tls: fingerprint,
        first_tls: first.tls,
        shutdown: shutdown_tx,
        task,
        listeners,
        admin,
    })
}

/// The socket address of a connection's peer, as axum's connect info, and
/// its pre-upgrade state.
#[derive(Clone, Debug)]
struct ConnAddr(SocketAddr, Option<Arc<limited::Pre>>);

type PlainListener = limited::Limited<listeners::Bound>;
type SecureListener = tls::TlsListener<PlainListener>;

impl Connected<IncomingStream<'_, PlainListener>> for ConnAddr {
    fn connect_info(stream: IncomingStream<'_, PlainListener>) -> Self {
        let a = stream.remote_addr();
        ConnAddr(a.addr, a.pre.clone())
    }
}

impl Connected<IncomingStream<'_, SecureListener>> for ConnAddr {
    fn connect_info(stream: IncomingStream<'_, SecureListener>) -> Self {
        let a = stream.remote_addr();
        ConnAddr(a.addr, a.pre.clone())
    }
}

async fn serve<L>(
    listener: L,
    router: Router,
    stop: impl Future<Output = ()> + Send + 'static,
) -> std::io::Result<()>
where
    L: axum::serve::Listener,
    L::Addr: std::fmt::Debug,
    ConnAddr: for<'a> Connected<IncomingStream<'a, L>>,
{
    axum::serve(listener, router.into_make_service_with_connect_info::<ConnAddr>())
        .with_graceful_shutdown(stop)
        .await
}

async fn ws_handler(
    State(app): State<Arc<App>>,
    ConnectInfo(ConnAddr(addr, pre)): ConnectInfo<ConnAddr>,
    upgrade: WebSocketUpgrade,
) -> Response {
    let ctx = app.session.clone();
    let peer = ctx.peer(addr);
    // Over a cap, the connection is refused before the upgrade.
    let counted = match ctx.guard.open(&peer) {
        Ok(counted) => counted,
        Err(why) => {
            tracing::debug!(peer = %peer.addr, ?why, "connection turned away");
            return match why {
                guard::TurnedAway::AddressFull => {
                    (StatusCode::TOO_MANY_REQUESTS, "too many connections from this address")
                }
                guard::TurnedAway::TooManyPending | guard::TurnedAway::TooManyUnupgraded => {
                    (StatusCode::SERVICE_UNAVAILABLE, "too many connections waiting to log in")
                }
            }
            .into_response();
        }
    };
    if let Some(pre) = pre {
        pre.upgraded();
    }
    upgrade
        .max_message_size(WS_HARD_LIMIT)
        .max_frame_size(WS_HARD_LIMIT)
        .on_upgrade(move |socket| session::run(socket, ctx, peer, counted))
}

/// `/info` is for local peers; a remote address gets 404, as if there were
/// nothing there.
async fn info_handler(
    State(app): State<Arc<App>>,
    ConnectInfo(ConnAddr(addr, _)): ConnectInfo<ConnAddr>,
) -> Response {
    if app.session.peer_of(addr).class.is_remote() {
        return StatusCode::NOT_FOUND.into_response();
    }
    axum::Json(Info {
        name: app.info.name.clone(),
        description: app.info.description.clone(),
        users: app.users.load(Ordering::Relaxed),
        max_users: app.info.max_users,
        protocol_version: tv_proto::PROTOCOL_VERSION,
        server_version: convert::SERVER_VERSION.to_owned(),
        password_required: app.info.password_required,
    })
    .into_response()
}
