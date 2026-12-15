//! The world task: the single owner of the [`World`].
//!
//! Sessions send it [`ToWorld`] messages over one channel. It applies them,
//! ticks the world at 20 Hz and fans the resulting events out to every
//! session's bounded outbound queue as ready-to-send frames. There is no lock
//! around world state (SPEC 7). A session whose queue is full is dropped
//! rather than slowing the world down.
//!
//! Object scripts ([`Scripts`]) run on this task too: after each world tick
//! (and after its avatar states have gone out) the engine ticks and what the
//! scripts asked for is applied as world changes. Host events (touches,
//! sitting down and standing up, script requests and submissions) are
//! handled as soon as the command that caused them, before the next command.

use std::collections::{BTreeMap, BTreeSet, HashMap, VecDeque};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use tokio::sync::{mpsc, oneshot, watch};
use tokio::time::{Instant, MissedTickBehavior};
use tv_proto::v1::{self, server_message::Body as S};
use tv_proto::{Encoding, Frame};
use tv_world::{
    Audience, Command, EntityId, Event, EventKind, JoinRequest, Preview, Role, UserId, World,
    WorldError,
};

use crate::convert::{self, Refusal};
use crate::now_ms;
use crate::persist::{Dirty, SaveBatch};
use crate::scripts::Scripts;
use crate::store::StoreHandle;

mod admin;
mod assets;
mod fanout;
mod host;
pub use host::HostMsg;
mod persist;
mod transitions;
mod user_sync;

pub use fanout::{Delivery, Fanout, QueuedBytes};
pub use persist::{FINAL_SAVE, REPAIR_RETRY, STORE_WAIT, ShutdownLoss};
pub use transitions::SLOW_TRANSITION;

use admin::{CheckedAdmin, stored_target};
use assets::{AssetRepair, PendingUpload, StoredUpload, UploadInFlight};
use fanout::encode_for;
use persist::Flushing;
use transitions::{PendingTransition, StaleRepair};
use user_sync::{SessionMeta, UserSyncState};

/// What the world task puts into a session's outbound queue.
#[derive(Debug)]
pub enum Outbound {
    Frame(Frame),
    /// Several frames that must arrive together and in order (the join
    /// sequence), taking only one slot of the bounded queue.
    Frames(Vec<Frame>),
    /// Send nothing more and close the socket.
    Close,
}

/// A message from a session to the world task.
#[derive(Debug)]
pub enum ToWorld {
    Join(Box<JoinMsg>),
    Command {
        avatar: EntityId,
        seq: u32,
        command: Command,
    },
    /// An image request (SPEC 21), answered by the hub itself.
    Asset {
        avatar: EntityId,
        seq: u32,
        request: crate::assets::AssetRequest,
    },
    Leave {
        avatar: EntityId,
    },
    /// A request from the embedding application ([`crate::admin`]).
    Host(host::HostMsg),
}

/// A request to put an authenticated user into the world.
#[derive(Debug)]
pub struct JoinMsg {
    pub request: JoinRequest,
    /// Goes into `Welcome.session_token` (empty for token logins).
    pub session_token: String,
    /// When the user was last banned (ms since the epoch), 0 for never.
    pub last_banned_ms: i64,
    pub encoding: Encoding,
    pub object_origin: bool,
    pub hello_seq: u32,
    /// Where the connection comes from; only logged.
    pub peer: crate::netclass::Peer,
    pub outbound: mpsc::Sender<Outbound>,
    /// The encoded bytes waiting in `outbound`, which the session releases
    /// as it writes them.
    pub queued_bytes: Arc<fanout::QueuedBytes>,
    pub reply: oneshot::Sender<Result<Joined, Refusal>>,
    /// The user presented a token or an invite (not a password): revoking
    /// the token from the CLI ends this session.
    pub by_token: bool,
    /// Names the token that login used, to notice when it is replaced.
    pub token_id: Option<String>,
    /// The display name is new (a new user, or a token login that sets
    /// one): refused if another present user already has it.
    pub name_is_new: bool,
}

/// A successful join.
#[derive(Clone, Debug)]
pub struct Joined {
    pub avatar: EntityId,
    pub user_id: UserId,
    pub role: Role,
}

/// Timing knobs of the world task.
#[derive(Clone, Debug)]
pub struct HubTiming {
    pub tick: Duration,
    pub flush: Duration,
    /// The watchdog on store waits: [`STORE_WAIT`] by default. Tests shorten it.
    pub store_wait: Duration,
    /// The bound on the final save: [`FINAL_SAVE`] by default.
    pub final_save: Duration,
    /// The pause before a failed asset repair is tried again:
    /// [`REPAIR_RETRY`] by default. Tests shorten it.
    pub repair_retry: Duration,
    /// How often the hub looks for bans, revoked tokens and role changes
    /// the CLI made: every 2 s by default. Tests shorten it.
    pub user_sync: Duration,
}

impl Default for HubTiming {
    fn default() -> Self {
        HubTiming {
            tick: Duration::from_secs(1) / convert::TICK_RATE_HZ,
            flush: Duration::from_secs(5),
            store_wait: STORE_WAIT,
            final_save: FINAL_SAVE,
            repair_retry: REPAIR_RETRY,
            user_sync: Duration::from_secs(2),
        }
    }
}

/// The world task's state.
pub struct Hub {
    world: World,
    /// The world's object scripts; they run on this task, after the world's
    /// own tick.
    scripts: Scripts,
    /// The world's images (SPEC 21), in memory; the store keeps them too.
    assets: crate::assets::Assets,
    fanout: Fanout,
    dirty: Dirty,
    store: StoreHandle,
    users: Arc<AtomicUsize>,
    failed_tx: mpsc::UnboundedSender<SaveBatch>,
    failed_rx: mpsc::UnboundedReceiver<SaveBatch>,
    checked_tx: mpsc::UnboundedSender<CheckedAdmin>,
    checked_rx: mpsc::UnboundedReceiver<CheckedAdmin>,
    /// Uploads waiting for their turn: one is written at a time, in arrival order.
    uploads: VecDeque<PendingUpload>,
    /// The upload whose write is on the store thread, if any.
    upload: Option<UploadInFlight>,
    stored_tx: mpsc::UnboundedSender<StoredUpload>,
    stored_rx: mpsc::UnboundedReceiver<StoredUpload>,
    /// Uploads the hub gave up on ([`Hub::upload_timed_out`]) whose answer
    /// has not come yet, by job id: the asset's name.
    late_uploads: HashMap<u64, String>,
    /// How many upload writes of each name are on the store thread (in
    /// flight or given up on), so a repair is queued only behind all of them.
    upload_jobs: HashMap<String, usize>,
    /// Names whose stored row may differ from the cache (a late upload
    /// committed): each stays here until the store confirms a write of what
    /// the cache holds now ([`Hub::repair_done`]).
    asset_repairs: BTreeMap<String, AssetRepair>,
    /// The store's answers to asset repairs: job id, name, result.
    repair_tx: mpsc::UnboundedSender<(u64, String, Result<(), String>)>,
    repair_rx: mpsc::UnboundedReceiver<(u64, String, Result<(), String>)>,
    /// The pause before a failed repair is tried again.
    repair_retry: Duration,
    /// An inventory move of scripted things that waits for its transaction
    /// (see [`Hub::transition`]). While it does, nothing writes the world: it
    /// neither ticks nor takes commands, and admin results and upload replies
    /// wait in their channels.
    transition: Option<PendingTransition>,
    /// The store's answers to transitions, tagged with their job id.
    transition_tx: mpsc::UnboundedSender<(u64, Result<(), String>)>,
    transition_rx: mpsc::UnboundedReceiver<(u64, Result<(), String>)>,
    /// Transitions the hub gave up on ([`Hub::transition_timed_out`]) whose
    /// answer has not come yet, by job id: what to repair should the store
    /// have committed them after all.
    late_transitions: HashMap<u64, StaleRepair>,
    /// Repairs of late commits that came in while another transition was
    /// pending; they run once it is resolved, so they save what memory holds
    /// after it.
    deferred_repairs: Vec<StaleRepair>,
    /// The watchdog on store waits ([`HubTiming::store_wait`]).
    store_wait: Duration,
    /// The id of the last upload or transition job.
    last_job: u64,
    /// The ids of the world batches on the store thread, by flush: what a
    /// hung store has not confirmed at shutdown.
    flushing: Flushing,
    last_flush: u64,
    /// A periodic save came due while a transition was pending and was left
    /// for [`Hub::transition_resolved`] (see [`Hub::flush`]).
    flush_deferred: bool,
    /// Bans, revoked tokens and role changes made by the CLI.
    user_sync: UserSyncState,
}

/// Waits until `deadline`, or forever without one.
async fn sleep_until(deadline: Option<Instant>) {
    match deadline {
        Some(deadline) => tokio::time::sleep_until(deadline).await,
        None => std::future::pending().await,
    }
}

/// A store job's answer as text: its own error and a panic alike.
fn flatten<E: std::fmt::Display>(
    result: Result<Result<(), E>, crate::store::StoreFailed>,
) -> Result<(), String> {
    match result {
        Ok(Ok(())) => Ok(()),
        Ok(Err(e)) => Err(e.to_string()),
        Err(e) => Err(e.to_string()),
    }
}

/// Logs how long a scripted inventory move stopped the world: `pause` from
/// the start of [`Hub::transition`] (the preview included) to the store's
/// answer, and `preview`, the part spent computing the preview. The fields
/// `pause_ms` and `preview_ms` are fractional milliseconds. Above
/// [`SLOW_TRANSITION`] the line is a warning.
fn log_transition(pause: Duration, preview: Duration, avatar: EntityId, stored: bool) {
    let pause_ms = pause.as_secs_f64() * 1000.0;
    let preview_ms = preview.as_secs_f64() * 1000.0;
    if pause > SLOW_TRANSITION {
        tracing::warn!(
            pause_ms,
            preview_ms,
            avatar,
            stored,
            "slow inventory move: the world paused while it was stored"
        );
    } else {
        tracing::info!(pause_ms, preview_ms, avatar, stored, "inventory move stored");
    }
}

impl Hub {
    /// `saved_next_id` is the id counter the store already holds. `scripts`
    /// already holds the stored scripts (see [`Scripts::load_stored`]).
    pub fn new(
        world: World,
        scripts: Scripts,
        assets: crate::assets::Assets,
        saved_next_id: EntityId,
        store: StoreHandle,
        users: Arc<AtomicUsize>,
    ) -> Self {
        let (failed_tx, failed_rx) = mpsc::unbounded_channel();
        let (checked_tx, checked_rx) = mpsc::unbounded_channel();
        let (stored_tx, stored_rx) = mpsc::unbounded_channel();
        let (transition_tx, transition_rx) = mpsc::unbounded_channel();
        let (repair_tx, repair_rx) = mpsc::unbounded_channel();
        Hub {
            world,
            scripts,
            assets,
            fanout: Fanout::default(),
            dirty: Dirty::new(saved_next_id),
            store,
            users,
            failed_tx,
            failed_rx,
            checked_tx,
            checked_rx,
            uploads: VecDeque::new(),
            upload: None,
            stored_tx,
            stored_rx,
            late_uploads: HashMap::new(),
            upload_jobs: HashMap::new(),
            asset_repairs: BTreeMap::new(),
            repair_tx,
            repair_rx,
            repair_retry: REPAIR_RETRY,
            transition: None,
            transition_tx,
            transition_rx,
            late_transitions: HashMap::new(),
            deferred_repairs: Vec::new(),
            store_wait: STORE_WAIT,
            last_job: 0,
            flushing: Default::default(),
            last_flush: 0,
            flush_deferred: false,
            user_sync: UserSyncState::new(),
        }
    }

    /// Runs until `shutdown` turns true (or its sender is dropped), then
    /// closes every session and writes the last changes to disk, retrying
    /// for at most [`HubTiming::final_save`]. Says what it could not store.
    pub async fn run(
        mut self,
        mut rx: mpsc::Receiver<ToWorld>,
        mut shutdown: watch::Receiver<bool>,
        timing: HubTiming,
    ) -> Result<(), Box<ShutdownLoss>> {
        let mut tick = tokio::time::interval(timing.tick);
        tick.set_missed_tick_behavior(MissedTickBehavior::Delay);
        let mut flush = tokio::time::interval_at(Instant::now() + timing.flush, timing.flush);
        flush.set_missed_tick_behavior(MissedTickBehavior::Delay);
        let mut user_sync =
            tokio::time::interval_at(Instant::now() + timing.user_sync, timing.user_sync);
        user_sync.set_missed_tick_behavior(MissedTickBehavior::Delay);
        let mut last_tick = Instant::now();
        self.store_wait = timing.store_wait;
        self.repair_retry = timing.repair_retry;
        loop {
            if *shutdown.borrow() {
                break;
            }
            let transition_deadline = self.transition.as_ref().map(|t| t.deadline);
            let upload_deadline = self.upload.as_ref().map(|u| u.deadline);
            let repair_due = self.next_repair_due();
            tokio::select! {
                biased;
                changed = shutdown.changed() => {
                    if changed.is_err() {
                        break;
                    }
                }
                _ = tick.tick(), if self.transition.is_none() => {
                    let now = Instant::now();
                    let dt = now.duration_since(last_tick).as_secs_f32();
                    last_tick = now;
                    let now = now_ms();
                    let events = self.world.tick(dt, now);
                    // Avatar states go out first; script work comes after.
                    self.deliver(events, None);
                    self.run_scripts(now);
                }
                _ = flush.tick() => self.flush(),
                _ = user_sync.tick() => self.request_user_sync(),
                // Writes the world (kicks, roles), so it waits for a transition.
                Some(sync) = self.user_sync.rx.recv(), if self.transition.is_none() => {
                    self.users_synced(sync)
                }
                Some(batch) = self.failed_rx.recv() => self.dirty.restore(&batch, 0),
                // These two write the world (an admin command; the leave of a
                // session an upload reply finds gone), so they wait in their
                // channels, in arrival order, while a transition is pending:
                // its preview would be stale, and the stored move refused.
                Some(checked) = self.checked_rx.recv(), if self.transition.is_none() => {
                    self.checked_admin(checked)
                }
                Some(stored) = self.stored_rx.recv(), if self.transition.is_none() => {
                    self.upload_stored(stored)
                }
                Some((id, result)) = self.transition_rx.recv() => {
                    self.transition_stored(id, result)
                }
                // Asset repairs write no world state, so they never wait.
                Some((id, name, result)) = self.repair_rx.recv() => {
                    self.repair_done(id, name, result)
                }
                () = sleep_until(repair_due) => self.retry_repairs(false),
                // The watchdogs, after the answers they wait for. The
                // upload's refusal may drop its session, which writes the
                // world, so it waits out a pending transition like the
                // upload replies do.
                () = sleep_until(transition_deadline) => self.transition_timed_out(),
                () = sleep_until(upload_deadline), if self.transition.is_none() => {
                    self.upload_timed_out()
                }
                msg = rx.recv(), if self.transition.is_none() => match msg {
                    Some(msg) => self.handle(msg),
                    None => break,
                },
            }
        }
        self.fanout.close_all();
        self.users.store(0, Ordering::Relaxed);
        self.uploads.clear();
        // A pending transition's rows are queued on the store: take its
        // outcome into the world first, or the last flush would bring the
        // source back. The watchdog bounds this wait too.
        while let Some(deadline) = self.transition.as_ref().map(|t| t.deadline) {
            tokio::select! {
                Some((id, result)) = self.transition_rx.recv() => {
                    self.transition_stored(id, result)
                }
                () = tokio::time::sleep_until(deadline) => self.transition_timed_out(),
            }
        }
        let saved = self.final_save(Instant::now() + timing.final_save).await;
        match &saved {
            Ok(()) => tracing::info!("world saved"),
            Err(loss) => tracing::error!("{loss}"),
        }
        saved
    }

    /// At shutdown: handles the answers in the channels, so a late commit of
    /// a transition or an upload the hub gave up on is repaired on disk
    /// before the server stops. Says whether there were any.
    fn settle_late(&mut self) -> bool {
        let mut any = false;
        while let Ok((id, result)) = self.transition_rx.try_recv() {
            self.transition_stored(id, result);
            any = true;
        }
        while let Ok(stored) = self.stored_rx.try_recv() {
            self.upload_stored(stored);
            any = true;
        }
        while let Ok((id, name, result)) = self.repair_rx.try_recv() {
            self.repair_done(id, name, result);
            any = true;
        }
        any
    }

    fn handle(&mut self, msg: ToWorld) {
        match msg {
            ToWorld::Join(join) => self.join(*join),
            ToWorld::Command { avatar, seq, command } => {
                if !self.fanout.contains(avatar) {
                    return; // dropped or kicked meanwhile
                }
                if stored_target(&command).is_some() {
                    self.check_admin(avatar, seq, command);
                } else {
                    self.apply(avatar, seq, command);
                }
            }
            ToWorld::Asset { avatar, seq, request } => self.asset(avatar, seq, request),
            ToWorld::Leave { avatar } => self.drop_avatar(avatar),
            ToWorld::Host(msg) => self.host_msg(msg),
        }
    }

    fn apply(&mut self, avatar: EntityId, seq: u32, command: Command) {
        if self.moves_scripts(&command) {
            self.transition(avatar, seq, command);
            return;
        }
        match self.world.apply(avatar, command, now_ms()) {
            Ok(events) => self.deliver(events, Some((avatar, seq))),
            Err(error) => self.refuse(avatar, seq, Refusal::from(&error)),
        }
    }

    fn refuse(&mut self, avatar: EntityId, seq: u32, refusal: Refusal) {
        if let Some(dropped) = self.fanout.send(avatar, seq, refusal.body()) {
            self.drop_avatar(dropped);
        }
    }

    fn join(&mut self, join: JoinMsg) {
        let JoinMsg {
            request,
            session_token,
            last_banned_ms,
            encoding,
            object_origin,
            hello_seq,
            peer,
            outbound,
            queued_bytes,
            reply,
            by_token,
            token_id,
            name_is_new,
        } = join;
        let now = now_ms();
        // A ban the CLI wrote while the user was away (and perhaps lifted
        // again) did not pass through the world.
        self.world.forget_worn_since(&request.user_id, last_banned_ms);
        // A new name must not be one somebody here already goes by.
        if name_is_new {
            let wanted = request.name.trim().to_lowercase();
            let taken =
                self.world.avatars().into_iter().any(|a| {
                    a.user_id != request.user_id && a.name.trim().to_lowercase() == wanted
                });
            if taken {
                let refusal = Refusal::invalid(format!(
                    "the name {:?} is already used by someone in this world; choose another",
                    request.name.trim()
                ));
                let _ = reply.send(Err(refusal));
                return;
            }
        }
        let (id, events) = match self.world.join(request, now) {
            Ok(joined) => joined,
            Err(error) => {
                let _ = reply.send(Err(Refusal::from(&error)));
                return;
            }
        };
        let Some(avatar) = self.world.avatar(id).cloned() else {
            tracing::error!(id, "world did not keep the avatar it just created");
            let _ = reply.send(Err(Refusal::internal("join failed")));
            let events = self.world.leave(id, now);
            self.deliver(events, None);
            return;
        };

        // Welcome, the snapshot and the chat history go into the queue as
        // one item before anything else can, so no event is lost or sent
        // ahead of them.
        let config = self.world.config();
        let encode = |reply_to: u32, body: S| {
            encode_for(&v1::ServerMessage { reply_to, body: Some(body) }, encoding, object_origin)
        };
        let mut frames = vec![encode(
            hello_seq,
            S::Welcome(convert::welcome(config, &avatar, session_token, now)),
        )];
        let others: Vec<_> = self
            .world
            .avatars()
            .into_iter()
            .filter(|a| a.id != id)
            .map(convert::avatar_to)
            .collect();
        let objects: Vec<_> = self.world.objects().into_iter().map(convert::object_to).collect();
        for chunk in convert::snapshot_chunks(others, objects) {
            frames.push(encode(0, S::Snapshot(chunk)));
        }
        let history = self.world.chat_history(0, 0, now);
        frames.push(encode(
            0,
            S::ChatHistory(v1::ChatHistory {
                entries: history.iter().map(convert::chat_entry_to).collect(),
            }),
        ));

        let joined = Joined { avatar: id, user_id: avatar.user_id.clone(), role: avatar.role };
        let join_bytes: usize = frames.iter().map(Frame::len).sum();
        queued_bytes.add(join_bytes);
        let queued = outbound.try_send(Outbound::Frames(frames)).is_ok();
        if queued && reply.send(Ok(joined)).is_ok() {
            self.fanout.insert_with_origin(
                id,
                outbound,
                Some(queued_bytes),
                encoding,
                object_origin,
            );
            self.user_sync.joins += 1;
            let seq = self.user_sync.joins;
            self.user_sync.sessions.insert(id, SessionMeta { seq, by_token, token_id });
            tracing::info!(
                avatar = id,
                user = %avatar.user_id,
                name = %crate::session::log_text(&avatar.name),
                peer = %peer.addr,
                class = %peer.class,
                "joined"
            );
            self.deliver(events, None);
        } else {
            // The session went away while we were joining it.
            self.deliver(events, None);
            let events = self.world.leave(id, now);
            self.deliver(events, None);
        }
    }

    fn drop_avatar(&mut self, avatar: EntityId) {
        self.fanout.remove(avatar);
        let events = self.world.leave(avatar, now_ms());
        if !events.is_empty() {
            tracing::info!(avatar, "left");
        }
        self.deliver(events, None);
    }

    /// Delivers events, then everything they lead to: host events are
    /// handled at once (a script submission is compiled and its flags set
    /// before this returns), and sessions dropped on the way leave the world.
    fn deliver(&mut self, events: Vec<Event>, cause: Option<(EntityId, u32)>) {
        let now = now_ms();
        let mut queue = VecDeque::from([(events, cause)]);
        while let Some((events, cause)) = queue.pop_front() {
            self.dirty.note_all(&events);
            let mut scripted = Vec::new();
            let mut failed = Vec::new();
            for event in &events {
                let outcome = self.scripts.observe(event, &mut self.world, &self.store, now);
                scripted.extend(outcome.events);
                failed.extend(outcome.failed);
            }
            let delivery = self.fanout.deliver(&events, cause, now);
            self.tell_failed(failed, &mut scripted);
            if !scripted.is_empty() {
                queue.push_back((scripted, None));
            }
            for kind in delivery.host {
                let mut follow = Vec::new();
                self.host_event(kind, cause, now, &mut follow);
                if !follow.is_empty() {
                    queue.push_back((follow, None));
                }
            }
            for id in delivery.dropped {
                queue.push_back((self.world.leave(id, now), None));
            }
        }
        self.users.store(self.fanout.len(), Ordering::Relaxed);
    }

    /// Sends one message outside the world's events; a session dropped on
    /// the way leaves the world with the `follow` events.
    fn send_direct(&mut self, avatar: EntityId, reply_to: u32, body: S, follow: &mut Vec<Event>) {
        if let Some(dropped) = self.fanout.send(avatar, reply_to, body) {
            follow.extend(self.world.leave(dropped, now_ms()));
        }
    }

    /// One engine tick, its actions carried out and their events delivered.
    fn run_scripts(&mut self, now: i64) {
        if !self.scripts.enabled() || self.scripts.is_empty() {
            return;
        }
        let outcome = self.scripts.tick(&mut self.world, &self.store, now);
        let mut events = outcome.events;
        self.tell_failed(outcome.failed, &mut events);
        if !events.is_empty() {
            self.deliver(events, None);
        }
    }

    /// Pushes the `ScriptInfo` of each failed script to the owner of its
    /// object or item, if present.
    fn tell_failed(&mut self, failed: Vec<(EntityId, v1::ScriptInfo)>, follow: &mut Vec<Event>) {
        for (id, info) in failed {
            let owner = match self.world.object(id) {
                Some(object) => Some(object.owner.clone()),
                None => self.world.inventory_item(id).map(|item| item.owner.clone()),
            };
            let avatar = owner.and_then(|u| self.world.avatar_of_user(&u).map(|a| a.id));
            if let Some(avatar) = avatar {
                self.send_direct(avatar, 0, S::ScriptInfo(info), follow);
            }
        }
    }

    /// The `reply_to` for `avatar` of a host event caused by `cause`.
    fn reply_to(avatar: EntityId, cause: Option<(EntityId, u32)>) -> u32 {
        match cause {
            Some((actor, seq)) if actor == avatar => seq,
            _ => 0,
        }
    }

    fn host_event(
        &mut self,
        kind: EventKind,
        cause: Option<(EntityId, u32)>,
        now: i64,
        follow: &mut Vec<Event>,
    ) {
        match kind {
            EventKind::ObjectTouched { object, by } => self.scripts.touched(object, &by),
            EventKind::AvatarSat { seat, by } => self.scripts.sat(seat, &by),
            EventKind::AvatarStood { seat, by } => self.scripts.stood(seat, &by),
            EventKind::ScriptRequested { object, by } => {
                let info = self.scripts.info(object);
                self.send_direct(by, Self::reply_to(by, cause), S::ScriptInfo(info), follow);
            }
            EventKind::ScriptSubmitted { object, by, source } => {
                let reply_to = Self::reply_to(by, cause);
                match self.scripts.submit(object, source, &mut self.world, &self.store, now) {
                    Ok((info, events)) => {
                        tracing::info!(object, by, state = info.state, "script saved");
                        self.send_direct(by, reply_to, S::ScriptInfo(info), follow);
                        follow.extend(events);
                    }
                    Err(error) => {
                        self.send_direct(by, reply_to, Refusal::from(&error).body(), follow)
                    }
                }
            }
            EventKind::ItemScriptRequested { item, member, by } => {
                let source = self.scripts.item_source(&mut self.world, item, member);
                let body =
                    S::InventoryScript(v1::InventoryScript { member, item_id: item, source });
                self.send_direct(by, Self::reply_to(by, cause), body, follow);
            }
            EventKind::ItemScriptSubmitted { item, member, by, source } => {
                let reply_to = Self::reply_to(by, cause);
                match self.scripts.submit_item(item, member, source, &mut self.world, &self.store) {
                    Ok((reply, events)) => {
                        tracing::info!(item, by, "item script saved");
                        self.send_direct(by, reply_to, S::InventoryScript(reply), follow);
                        follow.extend(events);
                    }
                    Err(error) => {
                        self.send_direct(by, reply_to, Refusal::from(&error).body(), follow)
                    }
                }
            }
            // Handled in order with the other events by `Scripts::observe`.
            EventKind::ScriptCopied { .. }
            | EventKind::WornScriptStarted { .. }
            | EventKind::WornScriptStopped { .. } => {}
            EventKind::UserBanned { user_id, reason } => {
                self.store.submit(move |s| match s.ban(&user_id, &reason) {
                    Ok(true) => tracing::info!(user = %user_id, reason = %crate::session::log_text(&reason), "banned"),
                    Ok(false) => tracing::warn!(user = %user_id, "ban for an unknown user"),
                    Err(e) => tracing::error!(user = %user_id, "cannot store ban: {e}"),
                })
            }
            EventKind::UserUnbanned { user_id } => {
                self.store.submit(move |s| match s.unban(&user_id) {
                    Ok(true) => tracing::info!(user = %user_id, "unbanned"),
                    Ok(false) => tracing::warn!(user = %user_id, "unban: unknown or not banned"),
                    Err(e) => tracing::error!(user = %user_id, "cannot store unban: {e}"),
                })
            }
            EventKind::UserRoleChanged { user_id, role } => {
                self.store.submit(move |s| match s.set_role(&user_id, role) {
                    Ok(true) => tracing::info!(user = %user_id, ?role, "role changed"),
                    Ok(false) => tracing::warn!(user = %user_id, "role change for an unknown user"),
                    Err(e) => tracing::error!(user = %user_id, "cannot store role: {e}"),
                })
            }
            other => tracing::warn!(?other, "unexpected host event"),
        }
    }
}

#[cfg(test)]
mod tests {
    use tv_world::{AvatarStateUpdate, AvatarTransform, Object, ObjectSpec};

    use super::fanout::Encoded;
    use super::*;

    fn session(
        f: &mut Fanout,
        id: EntityId,
        enc: Encoding,
        cap: usize,
    ) -> mpsc::Receiver<Outbound> {
        let (tx, rx) = mpsc::channel(cap);
        f.insert(id, tx, enc);
        rx
    }

    fn drain(rx: &mut mpsc::Receiver<Outbound>) -> Vec<Result<v1::ServerMessage, &'static str>> {
        let mut out = Vec::new();
        while let Ok(item) = rx.try_recv() {
            match item {
                Outbound::Frame(f) => out.push(Ok(tv_proto::decode(&f).unwrap())),
                Outbound::Frames(fs) => {
                    out.extend(fs.iter().map(|f| Ok(tv_proto::decode(f).unwrap())))
                }
                Outbound::Close => out.push(Err("close")),
            }
        }
        out
    }

    fn object(id: EntityId) -> Object {
        Object::new(id, UserId("u".into()), ObjectSpec::default())
    }

    #[test]
    fn reply_to_only_on_the_actors_copy() {
        let mut f = Fanout::default();
        let mut a_rx = session(&mut f, 1, Encoding::Json, 8);
        let mut b_rx = session(&mut f, 2, Encoding::Binary, 8);
        let events = vec![
            Event::new(Audience::All, EventKind::ObjectCreated { object: object(9), by: 1 }),
            Event::new(Audience::Only(1), EventKind::Ack),
        ];
        let d = f.deliver(&events, Some((1, 42)), 0);
        assert_eq!(d, Delivery::default());
        let a = drain(&mut a_rx);
        let b = drain(&mut b_rx);
        assert_eq!(a.len(), 2);
        assert_eq!(a[0].as_ref().unwrap().reply_to, 42);
        assert!(matches!(a[0].as_ref().unwrap().body, Some(S::ObjectCreated(_))));
        assert_eq!(a[1].as_ref().unwrap().reply_to, 42);
        assert!(matches!(a[1].as_ref().unwrap().body, Some(S::Ack(_))));
        assert_eq!(b.len(), 1);
        assert_eq!(b[0].as_ref().unwrap().reply_to, 0);

        // Without a cause nobody gets a reply_to.
        f.deliver(&events, None, 0);
        let reply_tos: Vec<u32> = drain(&mut a_rx)
            .into_iter()
            .chain(drain(&mut b_rx))
            .map(|m| m.unwrap().reply_to)
            .collect();
        assert_eq!(reply_tos, vec![0, 0, 0]);
    }

    /// A client that never reads, asked for large assets, is dropped at the
    /// byte limit, long before the 512-message count limit.
    #[test]
    fn a_session_is_dropped_at_the_byte_limit_before_the_count_limit() {
        use super::fanout::QueuedBytes;
        let mut f = Fanout::default();
        let (tx, rx) = mpsc::channel(512);
        let bytes = Arc::new(QueuedBytes::new(1_000_000));
        f.insert_with_origin(1, tx, Some(bytes.clone()), Encoding::Binary, false);
        let asset = || S::AssetData(v1::AssetData { name: "mesh".into(), data: vec![7; 300_000] });
        let mut sent = 0;
        let dropped = loop {
            if let Some(avatar) = f.send(1, sent, asset()) {
                break avatar;
            }
            sent += 1;
            assert!(sent < 512, "the count limit was reached first");
        };
        assert_eq!(dropped, 1);
        assert_eq!(sent, 3, "three 300 kB replies fit in 1 MB, the fourth does not");
        assert!(!f.contains(1), "the session is unregistered");
        assert_eq!(rx.len(), 3);
        // The session gives bytes back as it writes: after draining, a reader
        // that keeps up is never dropped.
        let (tx, mut rx) = mpsc::channel(512);
        let bytes = Arc::new(QueuedBytes::new(1_000_000));
        f.insert_with_origin(2, tx, Some(bytes.clone()), Encoding::Binary, false);
        for i in 0..20 {
            assert_eq!(f.send(2, i, asset()), None);
            let Ok(Outbound::Frame(frame)) = rx.try_recv() else { panic!("no frame") };
            bytes.release(frame.len());
        }
        assert_eq!(bytes.queued(), 0);
        // One message over the limit still goes through when nothing waits.
        let big = S::AssetData(v1::AssetData { name: "big".into(), data: vec![1; 2_000_000] });
        assert_eq!(f.send(2, 99, big), None);
    }

    #[test]
    fn audiences() {
        let mut f = Fanout::default();
        let mut rx: Vec<_> = (1..=3).map(|id| session(&mut f, id, Encoding::Json, 8)).collect();
        let left = |id| EventKind::AvatarLeft { id };
        let events = vec![
            Event::new(Audience::AllExcept(2), left(10)),
            Event::new(Audience::Set(vec![2, 3, 99]), left(11)),
            Event::new(Audience::Only(3), left(12)),
            Event::new(Audience::Host, EventKind::UserUnbanned { user_id: UserId("u".into()) }),
        ];
        let d = f.deliver(&events, None, 0);
        assert_eq!(d.host, vec![EventKind::UserUnbanned { user_id: UserId("u".into()) }]);
        let got: Vec<Vec<u64>> = rx
            .iter_mut()
            .map(|r| {
                drain(r)
                    .into_iter()
                    .map(|m| match m.unwrap().body {
                        Some(S::AvatarLeft(l)) => l.avatar_id,
                        other => panic!("{other:?}"),
                    })
                    .collect()
            })
            .collect();
        assert_eq!(got, vec![vec![10], vec![11], vec![10, 11, 12]]);
    }

    #[test]
    fn avatar_states_leave_out_own_entry() {
        let mut f = Fanout::default();
        let mut a = session(&mut f, 1, Encoding::Json, 8);
        let mut b = session(&mut f, 2, Encoding::Binary, 8);
        let mut c = session(&mut f, 3, Encoding::Json, 8);
        let t = AvatarTransform::default();
        let events = vec![Event::new(
            Audience::All,
            EventKind::AvatarStates(vec![
                AvatarStateUpdate { id: 1, transform: t.clone(), server_driven: false },
                AvatarStateUpdate { id: 2, transform: t.clone(), server_driven: true },
            ]),
        )];
        f.deliver(&events, None, 5);
        let ids = |r: &mut mpsc::Receiver<Outbound>| -> Vec<Vec<u64>> {
            drain(r)
                .into_iter()
                .map(|m| match m.unwrap().body {
                    Some(S::AvatarStates(s)) => s.states.iter().map(|e| e.avatar_id).collect(),
                    other => panic!("{other:?}"),
                })
                .collect()
        };
        assert_eq!(ids(&mut a), vec![vec![2]]);
        assert_eq!(ids(&mut b), vec![vec![1, 2]]);
        assert_eq!(ids(&mut c), vec![vec![1, 2]]);

        // A batch holding only the recipient's own entry is not sent to it.
        let events = vec![Event::new(
            Audience::All,
            EventKind::AvatarStates(vec![AvatarStateUpdate {
                id: 1,
                transform: t,
                server_driven: false,
            }]),
        )];
        f.deliver(&events, None, 5);
        assert!(ids(&mut a).is_empty());
        assert_eq!(ids(&mut b), vec![vec![1]]);
    }

    #[test]
    fn kicked_is_followed_by_close() {
        let mut f = Fanout::default();
        let mut a = session(&mut f, 1, Encoding::Json, 8);
        let mut b = session(&mut f, 2, Encoding::Json, 8);
        let events = vec![
            Event::new(Audience::Only(1), EventKind::Kicked { reason: "bye".into() }),
            Event::new(Audience::AllExcept(1), EventKind::AvatarLeft { id: 1 }),
            Event::new(Audience::Only(2), EventKind::Ack),
        ];
        let d = f.deliver(&events, Some((2, 7)), 0);
        assert!(d.dropped.is_empty());
        let a = drain(&mut a);
        assert_eq!(a.len(), 2);
        match &a[0].as_ref().unwrap().body {
            Some(S::Kicked(k)) => assert_eq!(k.reason, "bye"),
            other => panic!("{other:?}"),
        }
        assert_eq!(a[0].as_ref().unwrap().reply_to, 0);
        assert_eq!(a[1], Err("close"));
        assert!(!f.contains(1));
        let b = drain(&mut b);
        assert_eq!(b.len(), 2);
        assert_eq!(b[1].as_ref().unwrap().reply_to, 7);
    }

    #[test]
    fn full_queue_drops_the_session() {
        let mut f = Fanout::default();
        let mut slow = session(&mut f, 1, Encoding::Json, 1);
        let mut fast = session(&mut f, 2, Encoding::Json, 16);
        let ev = vec![Event::new(Audience::All, EventKind::AvatarLeft { id: 9 })];
        assert!(f.deliver(&ev, None, 0).dropped.is_empty());
        let d = f.deliver(&ev, None, 0);
        assert_eq!(d.dropped, vec![1]);
        assert!(!f.contains(1));
        assert_eq!(f.len(), 1);
        assert_eq!(drain(&mut slow).len(), 1);
        assert_eq!(drain(&mut fast).len(), 2);
        // Further events skip the dropped session.
        assert!(f.deliver(&ev, None, 0).dropped.is_empty());
    }

    #[test]
    fn closed_queue_drops_the_session() {
        let mut f = Fanout::default();
        drop(session(&mut f, 1, Encoding::Json, 4));
        assert_eq!(f.send(1, 3, S::Ack(v1::Ack {})), Some(1));
        assert!(f.is_empty());
        assert_eq!(f.send(1, 3, S::Ack(v1::Ack {})), None);
    }

    #[test]
    fn encodings_follow_the_session() {
        let mut f = Fanout::default();
        let mut a = session(&mut f, 1, Encoding::Json, 4);
        let mut b = session(&mut f, 2, Encoding::Binary, 4);
        f.deliver(&[Event::new(Audience::All, EventKind::Ack)], None, 0);
        assert!(matches!(a.try_recv().unwrap(), Outbound::Frame(Frame::Text(_))));
        assert!(matches!(b.try_recv().unwrap(), Outbound::Frame(Frame::Binary(_))));
    }
    #[test]
    fn legacy_json_omits_origin_in_every_object_message_and_cache_variant() {
        let object = convert::object_to(&object(5));
        assert!(object.origin.is_some());
        let bodies = vec![
            S::Snapshot(v1::Snapshot { objects: vec![object.clone()], ..Default::default() }),
            S::ObjectCreated(v1::ObjectCreated { object: Some(object.clone()), by_avatar_id: 1 }),
            S::ObjectUpdated(v1::ObjectUpdated { object: Some(object.clone()), by_avatar_id: 1 }),
            S::Observation(v1::Observation {
                objects: vec![v1::observation::SeenObject {
                    object: Some(object),
                    ..Default::default()
                }],
                ..Default::default()
            }),
        ];
        for body in bodies {
            let mut encoded = Encoded::new(7, body);
            let Frame::Text(modern) = encoded.frame(Encoding::Json, true) else { panic!() };
            let Frame::Text(legacy) = encoded.frame(Encoding::Json, false) else { panic!() };
            assert!(modern.contains("\"origin\":"));
            assert!(!legacy.contains("\"origin\":"));
            assert_eq!(encoded.frame(Encoding::Json, true), Frame::Text(modern));
            assert_eq!(encoded.frame(Encoding::Json, false), Frame::Text(legacy));
        }
    }

    /// Every server message that carries `ObjectInfo` (directly or in a nested message) must be in
    /// the legacy-JSON stripping list of `encode_for`. Reads the schema, so a new message with an
    /// `ObjectInfo` field fails here until `encode_for` and this list are both updated.
    #[test]
    fn every_server_message_carrying_object_info_is_in_the_stripping_list() {
        const STRIPPED: [&str; 4] = ["Snapshot", "ObjectCreated", "ObjectUpdated", "Observation"];
        let proto = include_str!("../../../../proto/tinyverse/v1/server.proto");
        // Every block (message, oneof, enum) is pushed when it opens and popped when it closes;
        // a block that opens and closes on one line (`message Ack {}`) is neither. Only message
        // blocks carry a name. A field is credited to the outermost message around it.
        let mut stack: Vec<String> = Vec::new();
        let mut found = std::collections::BTreeSet::new();
        for line in proto.lines().map(str::trim) {
            if line.starts_with("//") {
                continue;
            }
            let name = line.strip_prefix("message ").and_then(|rest| {
                rest.split(|c: char| c.is_whitespace() || c == '{').next().map(str::to_owned)
            });
            let carries = line
                .split(|c: char| !c.is_alphanumeric() && c != '_')
                .any(|word| word == "ObjectInfo");
            if carries && let Some(top) = stack.first().cloned().or_else(|| name.clone()) {
                found.insert(top);
            }
            if line.ends_with('{') {
                stack.push(name.unwrap_or_default());
            } else if line.starts_with('}') {
                stack.pop();
            }
        }
        let expected: std::collections::BTreeSet<String> =
            STRIPPED.iter().map(|s| (*s).to_owned()).collect();
        assert_eq!(found, expected, "a server message carries ObjectInfo: update encode_for");
    }
}

#[cfg(test)]
mod stale_tests;

#[cfg(test)]
mod store_wait_tests;

#[cfg(test)]
mod save_order_tests;
