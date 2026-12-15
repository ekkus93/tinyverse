//! One task per WebSocket connection.
//!
//! A session reads the `Hello`, authenticates it against the store, asks the
//! world task to join, and then shuttles frames: inbound frames are decoded,
//! rate limited, converted to world commands and sent to the world task;
//! frames the world task queued for this session are written to the socket.
//! `Ping` is answered here without touching the world.

use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::Duration;

use axum::extract::ws::{CloseFrame, Message, WebSocket, close_code};
use tokio::sync::{mpsc, oneshot, watch};
use tokio::time::Instant;
use tv_proto::v1::{self, ErrorCode, client_message::Body as C, server_message::Body as S};
use tv_proto::{Encoding, Frame};
use tv_world::{ClientKind, EntityId, JoinRequest, Role, UserId};

use crate::convert::{self, MAX_ASSET_FRAME_BYTES, MAX_MESSAGE_BYTES, Refusal};
use crate::guard::{ConnGuard, Guard};
use crate::hub::{JoinMsg, Joined, Outbound, QueuedBytes, ToWorld};
use crate::netclass::Peer;
use crate::now_ms;
use crate::ratelimit::{RateLimiter, RateLimits};
use crate::store::StoreHandle;

/// The largest first frame (`Hello`) a connection may send. A real `Hello`
/// is a few hundred bytes; before anyone is authenticated nothing larger is
/// read, let alone decoded.
pub const MAX_HELLO_BYTES: usize = 16 * 1024;

/// How much of a text the client chose is written to the log.
const LOG_TEXT_CHARS: usize = 64;

/// `text` as it may appear in a log line: at most 64 characters, in quotes,
/// with every control and format character (newlines, escapes, direction
/// marks) written as an escape, so a client cannot forge a log line.
pub fn log_text(text: &str) -> String {
    let mut shown: String = text.chars().take(LOG_TEXT_CHARS).collect();
    let cut = text.chars().nth(LOG_TEXT_CHARS).is_some();
    let mut out = String::with_capacity(shown.len() + 4);
    out.push('"');
    for c in shown.drain(..) {
        if c == '"' || c == '\\' {
            out.extend(c.escape_default());
        } else if c.is_control()
            || tv_world::name_char_problem(c.encode_utf8(&mut [0; 4])).is_some() && c != ' '
        {
            out.extend(c.escape_unicode());
        } else {
            out.push(c);
        }
    }
    out.push('"');
    if cut {
        out.push_str("...");
    }
    out
}

/// After this many consecutive undecodable frames the connection is closed.
pub const MAX_BAD_FRAMES: u32 = 5;

/// Timing and capacity knobs of a session.
#[derive(Clone, Debug)]
pub struct SessionTiming {
    /// How long a new connection may take to send `Hello`.
    pub hello_timeout: Duration,
    /// A connection that sends nothing for this long is closed.
    pub idle_timeout: Duration,
    /// Capacity of the outbound queue. A client that falls this far behind
    /// is dropped.
    pub outbound_queue: usize,
    /// Most encoded bytes in the outbound queue. `None` takes
    /// `security.max_outbound_bytes` of `world.toml`.
    pub outbound_queue_bytes: Option<usize>,
    pub rate_limits: RateLimits,
}

impl Default for SessionTiming {
    fn default() -> Self {
        SessionTiming {
            hello_timeout: Duration::from_secs(10),
            idle_timeout: Duration::from_secs(30),
            outbound_queue: 512,
            outbound_queue_bytes: None,
            rate_limits: RateLimits::default(),
        }
    }
}

/// What every session needs; shared by all of them.
pub struct SessionCtx {
    pub hub: mpsc::Sender<ToWorld>,
    pub store: StoreHandle,
    pub password_hash: Option<String>,
    pub default_role: Role,
    /// Internet mode: a remote peer may join only by token or invite.
    pub internet: bool,
    pub max_users: usize,
    pub max_name_chars: usize,
    pub users: Arc<AtomicUsize>,
    pub timing: SessionTiming,
    pub shutdown: watch::Receiver<bool>,
    /// Test-only: see [`crate::Tuning::peer_override`].
    pub peer_override: Option<std::net::IpAddr>,
    /// Test-only: see [`crate::Tuning::peer_log`].
    pub peer_log: Option<crate::PeerLog>,
    /// Failed-login lockouts and connection caps.
    pub guard: Arc<Guard>,
}

impl SessionCtx {
    /// The peer for a connection from `addr`, with the test override applied.
    pub fn peer(&self, addr: std::net::SocketAddr) -> Peer {
        let peer = self.peer_of(addr);
        if let Some(log) = &self.peer_log {
            log.lock().unwrap_or_else(|e| e.into_inner()).push(peer);
        }
        peer
    }

    /// Like [`SessionCtx::peer`] without recording it in the test log.
    pub fn peer_of(&self, addr: std::net::SocketAddr) -> Peer {
        match self.peer_override {
            Some(ip) => Peer::new(std::net::SocketAddr::new(ip, addr.port())),
            None => Peer::new(addr),
        }
    }
}

/// Who a `Hello` turned out to be.
#[derive(Clone, Debug, PartialEq)]
pub struct Admitted {
    pub user_id: UserId,
    pub name: String,
    pub kind: ClientKind,
    pub role: Role,
    /// The fresh token of a new user; empty for token logins.
    pub session_token: String,
    /// The user presented a token or an invite, not a password.
    pub by_token: bool,
    /// [`tv_store::UserRecord::token_id`] of the token this login used (by token or invite).
    pub token_id: Option<String>,
    /// The display name is new: a new user's, or one a token login sets.
    pub name_is_new: bool,
    /// When the user was last banned, ms since the epoch; 0 for never. A ban
    /// the CLI made and lifted while the user was away shows only here.
    pub last_banned_ms: i64,
}

/// What the read side of the socket produced.
enum Incoming {
    Data(Frame),
    TooLarge(usize),
    Control,
    Closed,
}

/// The socket plus the encoding chosen by the client's `Hello`.
struct Conn {
    socket: WebSocket,
    encoding: Encoding,
}

impl Conn {
    /// The next frame; one longer than `limit` bytes is reported, not returned.
    async fn recv(&mut self, limit: usize) -> Incoming {
        match self.socket.recv().await {
            None | Some(Err(_)) | Some(Ok(Message::Close(_))) => Incoming::Closed,
            Some(Ok(Message::Ping(_) | Message::Pong(_))) => Incoming::Control,
            Some(Ok(Message::Text(text))) => {
                if text.len() > limit {
                    Incoming::TooLarge(text.len())
                } else {
                    Incoming::Data(Frame::Text(text.as_str().to_owned()))
                }
            }
            Some(Ok(Message::Binary(bytes))) => {
                if bytes.len() > limit {
                    Incoming::TooLarge(bytes.len())
                } else {
                    Incoming::Data(Frame::Binary(bytes.to_vec()))
                }
            }
        }
    }

    async fn send_frame(&mut self, frame: Frame) -> bool {
        let msg = match frame {
            Frame::Binary(bytes) => Message::Binary(bytes.into()),
            Frame::Text(text) => Message::Text(text.into()),
        };
        self.socket.send(msg).await.is_ok()
    }

    async fn send(&mut self, reply_to: u32, body: S) -> bool {
        let frame =
            tv_proto::encode(&v1::ServerMessage { reply_to, body: Some(body) }, self.encoding);
        self.send_frame(frame).await
    }

    async fn refuse(&mut self, reply_to: u32, refusal: &Refusal) -> bool {
        self.send(reply_to, refusal.body()).await
    }

    async fn close(&mut self, code: u16, reason: &str) {
        let frame = CloseFrame { code, reason: reason.into() };
        let _ = self.socket.send(Message::Close(Some(frame))).await;
    }
}

/// Best effort at finding the `seq` of a JSON frame that failed to decode,
/// so the error can still be correlated.
fn json_seq(frame: &Frame) -> u32 {
    let Frame::Text(text) = frame else { return 0 };
    let Ok(value) = serde_json::from_str::<serde_json::Value>(text) else { return 0 };
    match value.get("seq") {
        Some(serde_json::Value::Number(n)) => n.as_u64().and_then(|n| u32::try_from(n).ok()),
        Some(serde_json::Value::String(s)) => s.parse().ok(),
        _ => None,
    }
    .unwrap_or(0)
}

/// The error text for a frame that is not a valid `ClientMessage`.
pub fn decode_error_message(error: &tv_proto::DecodeError) -> String {
    format!(
        "could not decode the message ({error}). Send one ClientMessage per frame, e.g. \
         {{\"seq\":1,\"ping\":{{\"clientTimeMs\":0}}}}"
    )
}

const NO_BODY: &str = "the message has no body; set exactly one of hello, avatarState, moveTo, \
                       stop, chat, chatHistoryRequest, objectCreate, objectUpdate, objectDelete, \
                       observe, setAppearance, admin or ping";

/// Serves one connection until it closes.
///
/// `counted` holds the connection's slots under the connection caps until
/// the session ends (the pending slot is given back after `Hello`).
pub async fn run(socket: WebSocket, ctx: Arc<SessionCtx>, peer: Peer, mut counted: ConnGuard) {
    let mut conn = Conn { socket, encoding: Encoding::Json };
    let Some((joined, outbound, queued)) = handshake(&mut conn, &ctx, peer, &mut counted).await
    else {
        return;
    };
    let avatar = joined.avatar;
    serve(&mut conn, &ctx, avatar, outbound, queued).await;
    let _ = ctx.hub.send(ToWorld::Leave { avatar }).await;
    tracing::debug!(avatar, "session ended");
}

/// Reads `Hello`, admits the user and joins the world. On failure the client
/// has been told why and the socket is closed.
async fn handshake(
    conn: &mut Conn,
    ctx: &SessionCtx,
    peer: Peer,
    counted: &mut ConnGuard,
) -> Option<(Joined, mpsc::Receiver<Outbound>, Arc<QueuedBytes>)> {
    let deadline = Instant::now() + ctx.timing.hello_timeout;
    let frame = loop {
        match tokio::time::timeout_at(deadline, conn.recv(MAX_HELLO_BYTES)).await {
            Err(_) => {
                let refusal = Refusal::bad_request("no Hello within the time limit");
                conn.refuse(0, &refusal).await;
                conn.close(close_code::POLICY, "no hello").await;
                return None;
            }
            Ok(Incoming::Closed) => return None,
            Ok(Incoming::Control) => continue,
            Ok(Incoming::TooLarge(len)) => {
                let refusal = Refusal::bad_request(format!(
                    "the first message is {len} bytes; Hello may be at most {MAX_HELLO_BYTES} \
                     bytes"
                ));
                conn.refuse(0, &refusal).await;
                conn.close(close_code::SIZE, "message too large").await;
                return None;
            }
            Ok(Incoming::Data(frame)) => break frame,
        }
    };
    conn.encoding = frame.encoding();

    let msg: v1::ClientMessage = match tv_proto::decode(&frame) {
        Ok(msg) => msg,
        Err(e) => {
            conn.refuse(json_seq(&frame), &Refusal::bad_request(decode_error_message(&e))).await;
            conn.close(close_code::POLICY, "bad hello").await;
            return None;
        }
    };
    let seq = msg.seq;
    let Some(C::Hello(hello)) = msg.body else {
        let refusal = Refusal::bad_request("the first message must be Hello");
        conn.refuse(seq, &refusal).await;
        conn.close(close_code::POLICY, "bad hello").await;
        return None;
    };

    let admitted = match admit(ctx, &hello, &peer).await {
        Ok(a) => {
            counted.hello_done();
            a
        }
        Err(refusal) => {
            tracing::info!(client = %log_text(&hello.client_name), peer = %peer.addr, "refused: {refusal}");
            conn.refuse(seq, &refusal).await;
            conn.close(close_code::POLICY, refusal.code.as_str_name()).await;
            return None;
        }
    };

    let (tx, rx) = mpsc::channel(ctx.timing.outbound_queue.max(1));
    let queued_bytes = Arc::new(QueuedBytes::new(
        ctx.timing.outbound_queue_bytes.unwrap_or(crate::config::DEFAULT_OUTBOUND_BYTES),
    ));
    let (reply_tx, reply_rx) = oneshot::channel();
    let new_name = (!hello.name.is_empty()).then(|| admitted.name.clone());
    // A user created by this very login (it holds the fresh token).
    let created = (!admitted.session_token.is_empty()).then(|| admitted.user_id.clone());
    let join = JoinMsg {
        request: JoinRequest {
            user_id: admitted.user_id.clone(),
            name: admitted.name,
            kind: admitted.kind,
            role: admitted.role,
            appearance: convert::appearance_from(hello.appearance.as_ref()),
        },
        session_token: admitted.session_token.clone(),
        by_token: admitted.by_token,
        token_id: admitted.token_id,
        name_is_new: admitted.name_is_new,
        last_banned_ms: admitted.last_banned_ms,
        encoding: conn.encoding,
        object_origin: hello.object_origin.unwrap_or(false),
        hello_seq: seq,
        peer,
        outbound: tx,
        queued_bytes: queued_bytes.clone(),
        reply: reply_tx,
    };
    let gone = || Refusal::internal("the world is shutting down");
    let outcome = if ctx.hub.send(ToWorld::Join(Box::new(join))).await.is_err() {
        Err(gone())
    } else {
        reply_rx.await.unwrap_or_else(|_| Err(gone()))
    };
    match outcome {
        Ok(joined) => {
            let id = joined.user_id.clone();
            ctx.store.submit(move |s| {
                if let Err(e) = s.touch_user(&id, new_name.as_deref(), now_ms()) {
                    tracing::warn!(user = %id, "cannot record visit: {e}");
                }
            });
            Some((joined, rx, queued_bytes))
        }
        Err(refusal) => {
            if let Some(user) = created {
                undo_new_user(ctx, user).await;
            }
            conn.refuse(seq, &refusal).await;
            conn.close(close_code::POLICY, refusal.code.as_str_name()).await;
            None
        }
    }
}

/// The world refused a join after the store made the user (and spent the
/// invite): delete the user and reopen the invite, in one transaction, so a
/// refused join costs nothing and the friend can try again.
async fn undo_new_user(ctx: &SessionCtx, user: UserId) {
    let id = user.clone();
    match ctx.store.call(move |s| s.discard_new_user(&id)).await {
        Ok(Ok(_)) => tracing::info!(%user, "join refused by the world; new user and invite undone"),
        Ok(Err(e)) => tracing::error!(%user, "cannot undo a refused join: {e}"),
        Err(e) => tracing::error!(%user, "cannot undo a refused join: {e}"),
    }
}

fn too_large(len: usize) -> Refusal {
    Refusal::bad_request(format!(
        "the message is {len} bytes; the limit is {MAX_MESSAGE_BYTES} bytes per message"
    ))
}

fn internal(e: impl std::fmt::Display) -> Refusal {
    tracing::error!("store error during login: {e}");
    Refusal::internal("the server could not read its user database")
}

/// Decides who a `Hello` is. Checks, in order: protocol version and kind,
/// then by credential: a `tvinv_` token is an invite (name, capacity, then
/// one transaction creating the user and spending the invite); any other
/// token is a login (unknown, ban); no token is a new user by password
/// (internet mode refuses a remote peer here, then the password, name,
/// capacity). A new user is created
/// in the store only after all checks pass.
///
/// Before any of that, an address locked out for failed logins is refused
/// with `RATE_LIMITED` (no password is checked). A refusal that is a failed
/// login (`AUTH_FAILED`, `INVALID_TOKEN`) is recorded against the peer's
/// address; code that adds another kind of failed login (a bad invite)
/// calls [`Guard::record_login_failure`] the same way.
pub async fn admit(ctx: &SessionCtx, hello: &v1::Hello, peer: &Peer) -> Result<Admitted, Refusal> {
    ctx.guard.check_login_allowed(peer.addr.ip())?;
    let result = admit_checked(ctx, hello, peer).await;
    if let Err(refusal) = &result
        && matches!(refusal.code, ErrorCode::AuthFailed | ErrorCode::InvalidToken)
    {
        ctx.guard.record_login_failure(peer.addr.ip());
    }
    result
}

async fn admit_checked(
    ctx: &SessionCtx,
    hello: &v1::Hello,
    peer: &Peer,
) -> Result<Admitted, Refusal> {
    check_version(hello.protocol_version)?;
    let hello_kind = convert::client_kind_from(hello.kind, "hello.kind")?;

    if hello.token.starts_with(tv_store::INVITE_PREFIX) {
        return redeem(ctx, hello, hello_kind, peer).await;
    }

    if !hello.token.is_empty() {
        let token = hello.token.clone();
        let record = ctx
            .store
            .call(move |s| s.user_by_token(&token))
            .await
            .map_err(internal)?
            .map_err(internal)?;
        let Some(record) = record else {
            return Err(Refusal::new(
                ErrorCode::InvalidToken,
                "the token is unknown or has been revoked; leave `token` empty to join as a new \
                 user",
            ));
        };
        if let Some(reason) = &record.banned {
            return Err(banned(reason));
        }
        let (name, name_is_new) = if hello.name.is_empty() {
            (record.name.clone(), false)
        } else {
            let name = clean_name(ctx, hello)?;
            let is_new = name != record.name;
            if is_new {
                name_not_taken(ctx, name, Some(&record.id)).await?;
            }
            (name.to_owned(), is_new)
        };
        return Ok(Admitted {
            user_id: record.id,
            name,
            kind: record.kind,
            role: record.role,
            session_token: String::new(),
            by_token: true,
            token_id: record.token_id,
            name_is_new,
            last_banned_ms: record.last_banned_ms,
        });
    }

    if ctx.internet && peer.class.is_remote() {
        return Err(Refusal::new(ErrorCode::AuthFailed, INTERNET_BY_INVITE));
    }

    if let Some(hash) = ctx.password_hash.clone() {
        if hello.password.is_empty() {
            return Err(Refusal::new(
                ErrorCode::AuthFailed,
                "this world needs a password; set `password` in Hello",
            ));
        }
        let password = hello.password.clone();
        let ok =
            tokio::task::spawn_blocking(move || crate::auth::verify_password(&password, &hash))
                .await
                .unwrap_or(false);
        if !ok {
            return Err(Refusal::new(ErrorCode::AuthFailed, "wrong password"));
        }
    }

    let name = check_new_name(ctx, hello).await?;
    let (name, kind, role) = (name, hello_kind, ctx.default_role);
    let created = {
        let name = name.clone();
        ctx.store
            .call(move |s| s.create_user(&name, kind, role, now_ms()))
            .await
            .map_err(internal)?
            .map_err(internal)?
    };
    let (record, token) = created;
    tracing::info!(user = %record.id, name = %log_text(&name), ?kind, ?role, "new user");
    Ok(Admitted {
        user_id: record.id,
        name,
        kind,
        role: record.role,
        session_token: token,
        by_token: false,
        token_id: None,
        name_is_new: true,
        last_banned_ms: 0,
    })
}

/// What a remote stranger is told in internet mode when they try the password.
pub const INTERNET_BY_INVITE: &str = "this world lets people in from the internet only by \
     invite; ask the host for an invite link";

/// What anyone is told about an invite that cannot be redeemed.
pub const INVITE_REFUSED: &str =
    "this invite has been used or has expired; ask the host for a new one";

/// The display name of a user joining for the first time (by password or
/// invite): everything that must pass before a user is created, so a refused
/// join spends nothing. See [`clean_name`]; the name must also differ from
/// every existing user's, and there must be room in the world.
async fn check_new_name(ctx: &SessionCtx, hello: &v1::Hello) -> Result<String, Refusal> {
    let name = clean_name(ctx, hello)?;
    name_not_taken(ctx, name, None).await?;
    check_capacity(ctx.users.load(Ordering::Relaxed), ctx.max_users)?;
    Ok(name.to_owned())
}

/// `hello.name` trimmed: 1 to `max_name_chars` characters, none of them a
/// control, format or separator character (those forge log lines and chat,
/// or make two names look alike).
fn clean_name<'a>(ctx: &SessionCtx, hello: &'a v1::Hello) -> Result<&'a str, Refusal> {
    let name = hello.name.trim();
    if name.is_empty() {
        return Err(Refusal::invalid("`hello.name` is required when joining without a token"));
    }
    if name.chars().count() > ctx.max_name_chars {
        return Err(Refusal::invalid(format!(
            "`hello.name` is longer than {} characters",
            ctx.max_name_chars
        )));
    }
    if let Some(problem) = tv_world::name_char_problem(name) {
        return Err(Refusal::invalid(format!("`hello.name` {problem}")));
    }
    Ok(name)
}

/// Refuses a name equal, ignoring case, to the name of any user of this
/// world other than `own`, present or not: nobody may take an offline
/// friend's name, or pass as the owner. (Users keep the names they have; a
/// returning user who sends no name, or their own, is not checked.)
async fn name_not_taken(ctx: &SessionCtx, name: &str, own: Option<&UserId>) -> Result<(), Refusal> {
    let wanted = name.trim().to_lowercase();
    let users = ctx.store.call(|s| s.users()).await.map_err(internal)?.map_err(internal)?;
    let same =
        |u: &&tv_store::UserRecord| Some(&u.id) != own && u.name.trim().to_lowercase() == wanted;
    if users.iter().filter(same).any(|u| u.role == Role::Owner) {
        return Err(Refusal::invalid(format!(
            "the name {name:?} belongs to an owner of this world; choose another"
        )));
    }
    if users.iter().any(|u| same(&u)) {
        return Err(Refusal::invalid(format!(
            "the name {name:?} belongs to someone who has been in this world; choose another"
        )));
    }
    Ok(())
}

/// Joins with an invite in `Hello.token`: the name and capacity checks come
/// first, then one store transaction creates the user and spends the invite.
async fn redeem(
    ctx: &SessionCtx,
    hello: &v1::Hello,
    kind: ClientKind,
    peer: &Peer,
) -> Result<Admitted, Refusal> {
    let name = check_new_name(ctx, hello).await?;
    let code = hello.token.clone();
    let redeemed = {
        let name = name.clone();
        ctx.store
            .call(move |s| s.redeem_invite(&code, &name, kind, now_ms()))
            .await
            .map_err(internal)?
    };
    let (record, token) = match redeemed {
        Ok(ok) => ok,
        Err(tv_store::InviteError::Store(e)) => return Err(internal(e)),
        Err(e) => {
            tracing::info!(peer = %peer.addr, "invite refused: {e}");
            return Err(Refusal::new(ErrorCode::InvalidToken, INVITE_REFUSED));
        }
    };
    tracing::info!(user = %record.id, name = %log_text(&name), ?kind, role = ?record.role, peer = %peer.addr, "new user by invite");
    Ok(Admitted {
        user_id: record.id,
        name,
        kind,
        role: record.role,
        session_token: token,
        by_token: true,
        token_id: record.token_id.clone(),
        name_is_new: true,
        last_banned_ms: 0,
    })
}

/// `UNSUPPORTED_VERSION` unless the client speaks our protocol version.
pub fn check_version(version: u32) -> Result<(), Refusal> {
    if version == tv_proto::PROTOCOL_VERSION {
        Ok(())
    } else {
        Err(Refusal::new(
            ErrorCode::UnsupportedVersion,
            format!(
                "this server speaks protocol version {}, the client sent {version}",
                tv_proto::PROTOCOL_VERSION
            ),
        ))
    }
}

/// `WORLD_FULL` if `present` avatars already fill the world.
pub fn check_capacity(present: usize, max_users: usize) -> Result<(), Refusal> {
    if present >= max_users {
        Err(Refusal::new(ErrorCode::WorldFull, format!("the world is full ({max_users} users)")))
    } else {
        Ok(())
    }
}

fn banned(reason: &str) -> Refusal {
    let message = if reason.is_empty() {
        "you are banned from this world".to_owned()
    } else {
        format!("you are banned from this world: {reason}")
    };
    Refusal::new(ErrorCode::Banned, message)
}

/// What to do after handling one inbound frame.
#[derive(Debug, PartialEq)]
pub enum Step {
    /// Nothing more to do.
    Done,
    /// Reply directly with this message (`reply_to`, body).
    Reply(u32, S),
    /// Forward this command to the world.
    Forward(u32, tv_world::Command),
    /// Forward an asset request to the hub, which keeps the images (SPEC 21).
    Asset(u32, crate::assets::AssetRequest),
    /// Reply, then close the connection.
    ReplyAndClose(u32, S),
}

/// The per-connection state that decides what to do with each frame.
pub struct FrameHandler {
    limiter: RateLimiter,
    bad_frames: u32,
}

impl FrameHandler {
    pub fn new(limits: &RateLimits) -> Self {
        FrameHandler { limiter: RateLimiter::new(limits, std::time::Instant::now()), bad_frames: 0 }
    }

    fn bad(&mut self, reply_to: u32, refusal: Refusal) -> Step {
        self.bad_frames += 1;
        if self.bad_frames >= MAX_BAD_FRAMES {
            let refusal = Refusal::bad_request(format!(
                "{} (closing after {MAX_BAD_FRAMES} bad messages in a row)",
                refusal.message
            ));
            Step::ReplyAndClose(reply_to, refusal.body())
        } else {
            Step::Reply(reply_to, refusal.body())
        }
    }

    /// Handles one inbound data frame of a joined session.
    pub fn handle(&mut self, frame: &Frame, now: std::time::Instant) -> Step {
        let msg: v1::ClientMessage = match tv_proto::decode(frame) {
            Ok(msg) => msg,
            Err(e) => {
                return self.bad(json_seq(frame), Refusal::bad_request(decode_error_message(&e)));
            }
        };
        let seq = msg.seq;
        // Only an upload may be larger than an ordinary message (SPEC 21.1).
        if frame.len() > MAX_MESSAGE_BYTES && !matches!(msg.body, Some(C::AssetPut(_))) {
            return Step::ReplyAndClose(seq, too_large(frame.len()).body());
        }
        let body = match msg.body {
            None => return self.bad(seq, Refusal::bad_request(NO_BODY)),
            Some(C::Hello(_)) => {
                return self
                    .bad(seq, Refusal::bad_request("already joined; Hello may only be sent once"));
            }
            Some(body) => body,
        };
        self.bad_frames = 0;
        let kind = convert::message_type(&body).expect("Hello was handled above");
        if !self.limiter.allow(kind, now) {
            let rate = self.limiter.rate(kind);
            let refusal = Refusal::new(
                ErrorCode::RateLimited,
                format!(
                    "too many {} messages; the limit is {} per second (burst {})",
                    kind.name(),
                    rate.per_second,
                    rate.burst
                ),
            );
            return Step::Reply(seq, refusal.body());
        }
        if let C::Ping(ping) = &body {
            return Step::Reply(
                seq,
                S::Pong(v1::Pong { client_time_ms: ping.client_time_ms, server_time_ms: now_ms() }),
            );
        }
        match &body {
            C::AssetPut(put) => {
                let request = crate::assets::AssetRequest::Put {
                    name: put.name.clone(),
                    data: put.data.clone(),
                };
                return Step::Asset(seq, request);
            }
            C::AssetGet(get) => {
                return Step::Asset(
                    seq,
                    crate::assets::AssetRequest::Get { name: get.name.clone() },
                );
            }
            _ => {}
        }
        match convert::command_from(&body) {
            Ok(command) => Step::Forward(seq, command),
            Err(refusal) => Step::Reply(seq, refusal.body()),
        }
    }
}

async fn serve(
    conn: &mut Conn,
    ctx: &SessionCtx,
    avatar: EntityId,
    mut outbound: mpsc::Receiver<Outbound>,
    queued: Arc<QueuedBytes>,
) {
    let mut handler = FrameHandler::new(&ctx.timing.rate_limits);
    let mut shutdown = ctx.shutdown.clone();
    let mut last_seen = Instant::now();
    loop {
        let idle = tokio::time::sleep_until(last_seen + ctx.timing.idle_timeout);
        tokio::select! {
            changed = shutdown.changed() => {
                if changed.is_err() || *shutdown.borrow() {
                    conn.close(close_code::AWAY, "server shutting down").await;
                    return;
                }
            }
            out = outbound.recv() => match out {
                Some(Outbound::Frame(frame)) => {
                    queued.release(frame.len());
                    if !conn.send_frame(frame).await {
                        return;
                    }
                }
                Some(Outbound::Frames(frames)) => {
                    queued.release(frames.iter().map(Frame::len).sum());
                    for frame in frames {
                        if !conn.send_frame(frame).await {
                            return;
                        }
                    }
                }
                Some(Outbound::Close) => {
                    conn.close(close_code::NORMAL, "kicked").await;
                    return;
                }
                None => {
                    // The world task dropped us (queue overflow or shutdown).
                    conn.close(close_code::AGAIN, "dropped").await;
                    return;
                }
            },
            incoming = conn.recv(MAX_ASSET_FRAME_BYTES) => {
                last_seen = Instant::now();
                match incoming {
                    Incoming::Closed => return,
                    Incoming::Control => {}
                    Incoming::TooLarge(len) => {
                        conn.refuse(0, &too_large(len)).await;
                        conn.close(close_code::SIZE, "message too large").await;
                        return;
                    }
                    Incoming::Data(frame) => {
                        match handler.handle(&frame, std::time::Instant::now()) {
                            Step::Done => {}
                            Step::Reply(reply_to, body) => {
                                if !conn.send(reply_to, body).await {
                                    return;
                                }
                            }
                            Step::ReplyAndClose(reply_to, body) => {
                                conn.send(reply_to, body).await;
                                conn.close(close_code::POLICY, "too many bad messages").await;
                                return;
                            }
                            Step::Forward(seq, command) => {
                                let msg = ToWorld::Command { avatar, seq, command };
                                if ctx.hub.send(msg).await.is_err() {
                                    conn.close(close_code::AWAY, "server shutting down").await;
                                    return;
                                }
                            }
                            Step::Asset(seq, request) => {
                                let msg = ToWorld::Asset { avatar, seq, request };
                                if ctx.hub.send(msg).await.is_err() {
                                    conn.close(close_code::AWAY, "server shutting down").await;
                                    return;
                                }
                            }
                        }
                    }
                }
            }
            _ = idle => {
                tracing::info!(avatar, "idle timeout");
                conn.close(close_code::POLICY, "idle timeout").await;
                return;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use std::time::Instant;

    use tv_proto::encode;

    use super::*;

    fn json(text: &str) -> Frame {
        Frame::Text(text.to_owned())
    }

    fn error_of(step: &Step) -> (u32, ErrorCode, String) {
        match step {
            Step::Reply(r, S::Error(e)) | Step::ReplyAndClose(r, S::Error(e)) => {
                (*r, ErrorCode::try_from(e.code).unwrap(), e.message.clone())
            }
            other => panic!("expected an error, got {other:?}"),
        }
    }

    #[test]
    fn ping_is_answered_directly() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let step = h.handle(&json(r#"{"seq":3,"ping":{"clientTimeMs":"77"}}"#), Instant::now());
        match step {
            Step::Reply(3, S::Pong(p)) => {
                assert_eq!(p.client_time_ms, 77);
                assert!(p.server_time_ms > 0);
            }
            other => panic!("{other:?}"),
        }
        let bin = encode(
            &v1::ClientMessage { seq: 4, body: Some(C::Ping(v1::Ping { client_time_ms: 1 })) },
            Encoding::Binary,
        );
        assert!(matches!(h.handle(&bin, Instant::now()), Step::Reply(4, S::Pong(_))));
    }

    #[test]
    fn commands_are_forwarded() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let step = h.handle(
            &json(r#"{"seq":9,"chat":{"channel":"CHAT_CHANNEL_WORLD","text":"hi"}}"#),
            Instant::now(),
        );
        assert_eq!(
            step,
            Step::Forward(
                9,
                tv_world::Command::Chat {
                    channel: tv_world::ChatChannel::World,
                    text: "hi".into()
                }
            )
        );
    }

    #[test]
    fn conversion_errors_keep_the_seq() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let (r, code, msg) = error_of(&h.handle(&json(r#"{"seq":5,"moveTo":{}}"#), Instant::now()));
        assert_eq!((r, code), (5, ErrorCode::InvalidArgument));
        assert!(msg.contains("move_to.target"));
    }

    #[test]
    fn malformed_json_gets_a_helpful_error() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let (r, code, msg) =
            error_of(&h.handle(&json(r#"{"seq":6,"chat":{"channel":"LOUD"}}"#), Instant::now()));
        assert_eq!((r, code), (6, ErrorCode::BadRequest));
        assert!(msg.contains("LOUD") || msg.contains("channel"), "{msg}");
        assert!(msg.contains("invalid JSON"), "{msg}");

        let (r, _, msg) = error_of(&h.handle(&json("{not json"), Instant::now()));
        assert_eq!(r, 0);
        assert!(msg.contains("line 1"), "{msg}");

        let (_, _, msg) = error_of(&h.handle(&json(r#"{"seq":1,"chatt":{}}"#), Instant::now()));
        assert!(msg.contains("chatt"), "{msg}");
    }

    #[test]
    fn no_body_and_second_hello_are_bad_requests() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let (r, code, msg) = error_of(&h.handle(&json(r#"{"seq":2}"#), Instant::now()));
        assert_eq!((r, code), (2, ErrorCode::BadRequest));
        assert!(msg.contains("no body"));
        let (_, code, _) = error_of(&h.handle(&Frame::Binary(vec![]), Instant::now()));
        assert_eq!(code, ErrorCode::BadRequest);
        let (r, code, msg) = error_of(
            &h.handle(&json(r#"{"seq":3,"hello":{"protocolVersion":1}}"#), Instant::now()),
        );
        assert_eq!((r, code), (3, ErrorCode::BadRequest));
        assert!(msg.contains("Hello"));
    }

    #[test]
    fn five_bad_frames_in_a_row_close() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let now = Instant::now();
        for _ in 0..4 {
            assert!(matches!(h.handle(&json("nope"), now), Step::Reply(..)));
        }
        // A good frame resets the count.
        assert!(matches!(h.handle(&json(r#"{"ping":{}}"#), now), Step::Reply(0, S::Pong(_))));
        for _ in 0..4 {
            assert!(matches!(h.handle(&json("nope"), now), Step::Reply(..)));
        }
        assert!(matches!(h.handle(&json("nope"), now), Step::ReplyAndClose(..)));
    }

    #[test]
    fn rate_limited() {
        let mut h = FrameHandler::new(&RateLimits::default());
        let now = Instant::now();
        let frame = json(r#"{"seq":1,"chat":{"text":"x"}}"#);
        for _ in 0..10 {
            assert!(matches!(h.handle(&frame, now), Step::Forward(..)));
        }
        let (r, code, msg) = error_of(&h.handle(&frame, now));
        assert_eq!((r, code), (1, ErrorCode::RateLimited));
        assert!(msg.contains("Chat"), "{msg}");
        // Rate-limited frames are not "bad" frames.
        for _ in 0..10 {
            assert!(!matches!(h.handle(&frame, now), Step::ReplyAndClose(..)));
        }
    }

    #[test]
    fn json_seq_is_recovered_when_possible() {
        assert_eq!(json_seq(&json(r#"{"seq":12,"bogus":1}"#)), 12);
        assert_eq!(json_seq(&json(r#"{"seq":"13","bogus":1}"#)), 13);
        assert_eq!(json_seq(&json("{")), 0);
        assert_eq!(json_seq(&Frame::Binary(vec![1, 2])), 0);
    }

    #[test]
    fn version_and_capacity_checks() {
        assert!(check_version(tv_proto::PROTOCOL_VERSION).is_ok());
        let err = check_version(99).unwrap_err();
        assert_eq!(err.code, ErrorCode::UnsupportedVersion);
        assert!(err.message.contains("99"));
        assert!(check_capacity(1, 2).is_ok());
        assert_eq!(check_capacity(2, 2).unwrap_err().code, ErrorCode::WorldFull);
    }

    #[test]
    fn banned_messages() {
        assert_eq!(banned("").message, "you are banned from this world");
        assert!(banned("spam").message.ends_with("spam"));
        assert_eq!(banned("x").code, ErrorCode::Banned);
    }
}
