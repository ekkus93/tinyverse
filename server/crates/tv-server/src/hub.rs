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
}

/// A request to put an authenticated user into the world.
#[derive(Debug)]
pub struct JoinMsg {
    pub request: JoinRequest,
    /// Goes into `Welcome.session_token` (empty for token logins).
    pub session_token: String,
    pub encoding: Encoding,
    pub object_origin: bool,
    pub hello_seq: u32,
    pub outbound: mpsc::Sender<Outbound>,
    pub reply: oneshot::Sender<Result<Joined, Refusal>>,
}

/// A successful join.
#[derive(Clone, Debug)]
pub struct Joined {
    pub avatar: EntityId,
    pub user_id: UserId,
    pub role: Role,
}

/// Encode additive object metadata only for JSON peers that explicitly opted in.
fn encode_for(msg: &v1::ServerMessage, encoding: Encoding, object_origin: bool) -> Frame {
    if encoding != Encoding::Json || object_origin {
        return tv_proto::encode(msg, encoding);
    }
    let mut legacy = msg.clone();
    let strip = |object: &mut v1::ObjectInfo| object.origin = None;
    match legacy.body.as_mut() {
        Some(S::Snapshot(s)) => s.objects.iter_mut().for_each(strip),
        Some(S::ObjectCreated(c)) => {
            if let Some(o) = &mut c.object {
                strip(o);
            }
        }
        Some(S::ObjectUpdated(c)) => {
            if let Some(o) = &mut c.object {
                strip(o);
            }
        }
        Some(S::Observation(o)) => {
            for seen in &mut o.objects {
                if let Some(object) = &mut seen.object {
                    strip(object);
                }
            }
        }
        _ => {}
    }
    tv_proto::encode(&legacy, encoding)
}

/// A server message encoded at most once per encoding/capability variant.
struct Encoded {
    msg: v1::ServerMessage,
    binary: Option<Frame>,
    json: Option<Frame>,
    legacy_json: Option<Frame>,
}

impl Encoded {
    fn new(reply_to: u32, body: S) -> Self {
        Encoded {
            msg: v1::ServerMessage { reply_to, body: Some(body) },
            binary: None,
            json: None,
            legacy_json: None,
        }
    }

    fn frame(&mut self, encoding: Encoding, object_origin: bool) -> Frame {
        let slot = match (encoding, object_origin) {
            (Encoding::Binary, _) => &mut self.binary,
            (Encoding::Json, true) => &mut self.json,
            (Encoding::Json, false) => &mut self.legacy_json,
        };
        slot.get_or_insert_with(|| encode_for(&self.msg, encoding, object_origin)).clone()
    }
}

struct SessionTx {
    tx: mpsc::Sender<Outbound>,
    encoding: Encoding,
    object_origin: bool,
}

/// What [`Fanout::deliver`] could not handle itself.
#[derive(Debug, Default, PartialEq)]
pub struct Delivery {
    /// Events addressed to the host process.
    pub host: Vec<EventKind>,
    /// Avatars whose session was dropped because its queue was full or
    /// closed. They are no longer registered; the caller removes them from
    /// the world.
    pub dropped: Vec<EntityId>,
}

/// The outbound queues of all joined sessions, by avatar id.
#[derive(Default)]
pub struct Fanout {
    sessions: HashMap<EntityId, SessionTx>,
}

impl Fanout {
    pub fn insert(&mut self, avatar: EntityId, tx: mpsc::Sender<Outbound>, encoding: Encoding) {
        self.insert_with_origin(avatar, tx, encoding, false);
    }

    pub fn insert_with_origin(
        &mut self,
        avatar: EntityId,
        tx: mpsc::Sender<Outbound>,
        encoding: Encoding,
        object_origin: bool,
    ) {
        self.sessions.insert(avatar, SessionTx { tx, encoding, object_origin });
    }

    pub fn remove(&mut self, avatar: EntityId) -> bool {
        self.sessions.remove(&avatar).is_some()
    }

    pub fn contains(&self, avatar: EntityId) -> bool {
        self.sessions.contains_key(&avatar)
    }

    pub fn len(&self) -> usize {
        self.sessions.len()
    }

    pub fn is_empty(&self) -> bool {
        self.sessions.is_empty()
    }

    /// Closes every session.
    pub fn close_all(&mut self) {
        for (_, s) in self.sessions.drain() {
            let _ = s.tx.try_send(Outbound::Close);
        }
    }

    fn recipients(&self, audience: &Audience) -> Vec<EntityId> {
        let mut ids: Vec<EntityId> = match audience {
            Audience::All => self.sessions.keys().copied().collect(),
            Audience::AllExcept(x) => self.sessions.keys().copied().filter(|id| id != x).collect(),
            Audience::Only(x) => vec![*x],
            Audience::Set(xs) => xs.clone(),
            Audience::Host => Vec::new(),
        };
        ids.sort_unstable();
        ids.dedup();
        ids
    }

    /// Queues `item` for `avatar`. On a full or closed queue the session is
    /// unregistered and `false` returned.
    fn push(&mut self, avatar: EntityId, item: Outbound) -> bool {
        let Some(s) = self.sessions.get(&avatar) else { return true };
        match s.tx.try_send(item) {
            Ok(()) => true,
            Err(mpsc::error::TrySendError::Full(_)) => {
                tracing::warn!(avatar, "outbound queue full; dropping the client");
                self.sessions.remove(&avatar);
                false
            }
            Err(mpsc::error::TrySendError::Closed(_)) => {
                self.sessions.remove(&avatar);
                false
            }
        }
    }

    /// Sends one message to one avatar. Returns the avatar if it was dropped.
    pub fn send(&mut self, avatar: EntityId, reply_to: u32, body: S) -> Option<EntityId> {
        let session = self.sessions.get(&avatar)?;
        let frame = encode_for(
            &v1::ServerMessage { reply_to, body: Some(body) },
            session.encoding,
            session.object_origin,
        );
        (!self.push(avatar, Outbound::Frame(frame))).then_some(avatar)
    }

    /// Delivers events to their audiences. `cause` is the actor and `seq` of
    /// the command that produced them: the actor's copy of each event carries
    /// that `seq` as `reply_to`, everyone else's carries 0.
    pub fn deliver(
        &mut self,
        events: &[Event],
        cause: Option<(EntityId, u32)>,
        now_ms: i64,
    ) -> Delivery {
        let mut out = Delivery::default();
        for event in events {
            if event.audience == Audience::Host {
                out.host.push(event.kind.clone());
                continue;
            }
            let recipients = self.recipients(&event.audience);
            let reply_to_for = |id: EntityId| match cause {
                Some((actor, seq)) if actor == id => seq,
                _ => 0,
            };
            match &event.kind {
                EventKind::AvatarStates(updates) => {
                    let mut shared: HashMap<u32, Option<Encoded>> = HashMap::new();
                    for id in recipients {
                        let Some((encoding, origin)) =
                            self.sessions.get(&id).map(|s| (s.encoding, s.object_origin))
                        else {
                            continue;
                        };
                        let reply_to = reply_to_for(id);
                        let own = updates.iter().any(|u| u.id == id && !u.server_driven);
                        let frame = if own {
                            convert::avatar_states_to(updates, Some(id), now_ms)
                                .map(|b| Encoded::new(reply_to, b).frame(encoding, origin))
                        } else {
                            shared
                                .entry(reply_to)
                                .or_insert_with(|| {
                                    convert::avatar_states_to(updates, None, now_ms)
                                        .map(|b| Encoded::new(reply_to, b))
                                })
                                .as_mut()
                                .map(|e| e.frame(encoding, origin))
                        };
                        if let Some(frame) = frame
                            && !self.push(id, Outbound::Frame(frame))
                        {
                            out.dropped.push(id);
                        }
                    }
                }
                kind => {
                    let Some(body) = convert::event_body(kind, now_ms) else { continue };
                    let kicked = matches!(kind, EventKind::Kicked { .. });
                    let mut others = Encoded::new(0, body.clone());
                    let mut actor = cause.map(|(_, seq)| Encoded::new(seq, body));
                    for id in recipients {
                        let Some((encoding, origin)) =
                            self.sessions.get(&id).map(|s| (s.encoding, s.object_origin))
                        else {
                            continue;
                        };
                        let frame = match (&mut actor, cause) {
                            (Some(a), Some((actor_id, _))) if actor_id == id => {
                                a.frame(encoding, origin)
                            }
                            _ => others.frame(encoding, origin),
                        };
                        if !self.push(id, Outbound::Frame(frame)) {
                            out.dropped.push(id);
                        } else if kicked {
                            // The world has already removed the avatar.
                            let _ = self.push(id, Outbound::Close);
                            self.sessions.remove(&id);
                        }
                    }
                }
            }
        }
        out
    }
}

/// How long the hub waits for the store to answer an upload's write or an
/// inventory move's transaction before it gives up on it (SPEC FOLLOWUP
/// FINDINGS K2). The requester then gets INTERNAL and the hub goes on; a
/// result that comes later is never published or committed.
pub const STORE_WAIT: Duration = Duration::from_secs(10);

/// How long the final save at shutdown goes on retrying writes the store
/// rejects (V1a). Twice the store's 5 s busy timeout, so a write that waits
/// out a lock held elsewhere and fails still gets a second full attempt; well
/// inside systemd's 90 s stop timeout. Every wait for the store in the final
/// save ends by then, a hung store included; whatever is not stored by then
/// is logged and the server exits non-zero ([`ShutdownLoss`]).
pub const FINAL_SAVE: Duration = Duration::from_secs(10);

/// How long the hub waits before it tries a failed asset repair again (R3).
pub const REPAIR_RETRY: Duration = Duration::from_secs(1);

/// The first pause between two attempts of the final save; it doubles up to
/// [`LAST_RETRY`].
const FIRST_RETRY: Duration = Duration::from_millis(50);
const LAST_RETRY: Duration = Duration::from_secs(1);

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
}

impl Default for HubTiming {
    fn default() -> Self {
        HubTiming {
            tick: Duration::from_secs(1) / convert::TICK_RATE_HZ,
            flush: Duration::from_secs(5),
            store_wait: STORE_WAIT,
            final_save: FINAL_SAVE,
            repair_retry: REPAIR_RETRY,
        }
    }
}

/// The final save at shutdown did not store everything within
/// [`HubTiming::final_save`]: what memory holds and the store does not (or
/// has not confirmed). Clients were told these changes happened. The
/// store's own writes are transactions, so the database holds the last state
/// it stored, whole.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ShutdownLoss {
    /// Why the save stopped.
    pub cause: String,
    /// Objects to save (created or changed) and to delete.
    pub objects: Vec<EntityId>,
    pub deleted_objects: Vec<EntityId>,
    /// Inventory items to save and to delete.
    pub items: Vec<EntityId>,
    pub deleted_items: Vec<EntityId>,
    /// The id counter to save, if it is among the lost writes.
    pub next_entity_id: Option<EntityId>,
    /// The keys whose script rows (source and stored values) are not stored.
    pub scripts: Vec<EntityId>,
    /// The assets whose stored row is not confirmed to match what the
    /// server holds: a late upload write not answered, or a repair queued,
    /// failed or hung (R3).
    pub assets: Vec<String>,
}

impl std::fmt::Display for ShutdownLoss {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let counter = match self.next_entity_id {
            Some(next) => next.to_string(),
            None => "stored".to_owned(),
        };
        write!(
            f,
            "the world was not saved at shutdown ({}); these changes are lost: objects to save \
             {:?}, objects to delete {:?}, items to save {:?}, items to delete {:?}, id counter \
             {counter}, scripts {:?}, assets {:?}",
            self.cause,
            self.objects,
            self.deleted_objects,
            self.items,
            self.deleted_items,
            self.scripts,
            self.assets
        )
    }
}

impl std::error::Error for ShutdownLoss {}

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
}

/// A take, place or give that moves scripts, previewed against the world and
/// waiting for the store to commit its rows. The preview is committed to the
/// live world only after the store's commit; a failure just drops it.
struct PendingTransition {
    /// Tags the store's answer.
    id: u64,
    /// When the hub gives up waiting ([`Hub::transition_timed_out`]).
    deadline: Instant,
    /// What the command writes and the events it produces.
    preview: Preview,
    avatar: EntityId,
    seq: u32,
    /// When the hub stopped for it: the start of [`Hub::transition`], before
    /// the preview was computed.
    started: std::time::Instant,
    /// How long computing the preview took.
    preview_time: Duration,
}

/// What [`Hub::repair`] needs of a preview that could not be committed after
/// the store took its rows: a stale one, or one the hub gave up waiting for.
struct StaleRepair {
    /// The objects and items the preview wrote.
    objects: Vec<EntityId>,
    items: Vec<EntityId>,
    /// The id counter the store now holds.
    next_entity_id: EntityId,
    /// The `from` and `to` keys of its `ScriptCopied` events.
    script_keys: Vec<EntityId>,
}

impl StaleRepair {
    /// Ids only: this is taken for every transition, before the commit
    /// consumes the preview.
    fn of(preview: &Preview) -> Self {
        let mut script_keys: Vec<EntityId> = preview
            .events()
            .iter()
            .filter_map(|event| match &event.kind {
                EventKind::ScriptCopied { from, to, .. } => Some([*from, *to]),
                _ => None,
            })
            .flatten()
            .collect();
        script_keys.sort_unstable();
        script_keys.dedup();
        StaleRepair {
            objects: preview.objects_written().map(|(id, _)| id).collect(),
            items: preview.items_written().map(|(id, _)| id).collect(),
            next_entity_id: preview.next_entity_id(),
            script_keys,
        }
    }
}

/// A transition pause above this is logged as a warning (SPEC FOLLOWUP
/// FINDINGS K1).
pub const SLOW_TRANSITION: Duration = Duration::from_millis(100);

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

/// Where the repair of one asset name stands.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum AssetRepair {
    /// To be planned once no put of the name is left on the store thread.
    Waiting,
    /// Its write, with this job id, is on the store thread.
    InFlight(u64),
    /// The last write failed; tried again at this time.
    Retry(Instant),
}

/// An `AssetPut` waiting for the store.
struct PendingUpload {
    avatar: EntityId,
    seq: u32,
    name: String,
    data: Vec<u8>,
}

/// An upload whose write is on the store thread.
struct UploadInFlight {
    /// Tags the store's answer.
    id: u64,
    /// When the hub gives up waiting ([`Hub::upload_timed_out`]).
    deadline: Instant,
    avatar: EntityId,
    seq: u32,
    name: String,
    owner: String,
    content_type: &'static str,
    /// Shared with the store job, which drops its copy before answering.
    data: Arc<Vec<u8>>,
}

/// The store's answer to an upload's write.
struct StoredUpload {
    id: u64,
    result: Result<(), String>,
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

/// An owner's `Ban`, `Unban` or `SetRole` after the store said whether the
/// target user exists.
struct CheckedAdmin {
    avatar: EntityId,
    seq: u32,
    command: Command,
    /// `Ok(true)` if the user exists; `Err` if the store could not tell.
    exists: Result<bool, String>,
}

/// The target of an admin command that must name a known user.
fn stored_target(command: &Command) -> Option<&UserId> {
    match command {
        Command::Ban { user_id, .. }
        | Command::Unban { user_id }
        | Command::SetRole { user_id, .. } => Some(user_id),
        _ => None,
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

    /// Whether `command` is a take, place or give of something with a script.
    fn moves_scripts(&self, command: &Command) -> bool {
        match command {
            Command::InventoryTake { object_id } => {
                let Some(object) = self.world.object(*object_id) else { return false };
                let group = object.spec.link_group;
                object.scripted
                    || (group != 0
                        && self
                            .world
                            .objects()
                            .iter()
                            .any(|o| o.spec.link_group == group && o.scripted))
            }
            Command::InventoryPlace { item_id, .. } | Command::InventoryGive { item_id, .. } => {
                self.world.inventory_item(*item_id).is_some_and(|item| item.scripted)
            }
            _ => false,
        }
    }

    /// A take, place or give that moves scripts (SPEC REVIEW FOLLOWUP 3).
    /// The command is previewed against the world ([`World::preview`]),
    /// which changes nothing. If it succeeds, the rows the preview writes
    /// (objects, items, id counter) and every script and its stored values
    /// that it creates, together with the removal of what it takes away, are
    /// committed in one SQLite transaction on the store thread; the hub task
    /// goes on meanwhile but takes no commands and runs no tick, so nothing
    /// changes what the preview read. Only when the store reports the commit
    /// is the preview committed to the world ([`World::commit`]), the events
    /// go out and the scripts change ([`Hub::transition_stored`]). On an
    /// error the preview is dropped: the world, its scripts and the saved
    /// state stay as they were, and the sender gets an error. The transaction
    /// queues behind the flushes and script writes submitted before it, and
    /// the world is flushed from its live state afterwards, so no older write
    /// can undo it. A store that does not answer within
    /// [`HubTiming::store_wait`] is given up on like an error
    /// ([`Hub::transition_timed_out`]); a commit it reports later is undone
    /// on disk ([`Hub::late_transition`]).
    fn transition(&mut self, avatar: EntityId, seq: u32, command: Command) {
        let started = std::time::Instant::now();
        let preview = match self.world.preview(avatar, command, now_ms()) {
            Ok(preview) => preview,
            Err(error) => return self.refuse(avatar, seq, Refusal::from(&error)),
        };
        let preview_time = started.elapsed();
        let batch = SaveBatch::from_preview(&preview);
        let scripts = self.scripts.copy_records(preview.events());
        let done = self.transition_tx.clone();
        self.last_job += 1;
        let id = self.last_job;
        // The answer goes from the store thread straight into the channel,
        // so it is there before any later job runs (see `settle_late`). A
        // panic in the job is an error like any other.
        self.store.submit_with(
            move |s| {
                s.save_transition(
                    &batch.upserts,
                    &batch.deletes,
                    &batch.item_upserts,
                    &batch.item_deletes,
                    batch.next_entity_id,
                    &scripts,
                )
            },
            move |result| {
                let _ = done.send((id, flatten(result)));
            },
        );
        let deadline = Instant::now() + self.store_wait;
        self.transition =
            Some(PendingTransition { id, deadline, preview, avatar, seq, started, preview_time });
    }

    /// The store's answer to [`Hub::transition`], or a late one to a
    /// transition the hub gave up on ([`Hub::late_transition`]).
    fn transition_stored(&mut self, id: u64, result: Result<(), String>) {
        if self.transition.as_ref().is_none_or(|t| t.id != id) {
            return self.late_transition(id, result);
        }
        let Some(PendingTransition { preview, avatar, seq, started, preview_time, .. }) =
            self.transition.take()
        else {
            return;
        };
        log_transition(started.elapsed(), preview_time, avatar, result.is_ok());
        self.resolve(preview, avatar, seq, result);
        self.transition_resolved();
    }

    /// The pending transition is settled (stored, refused or given up on):
    /// the repairs of late commits run, then the periodic save that came due
    /// meanwhile is taken from the live world as it is now.
    fn transition_resolved(&mut self) {
        self.run_deferred_repairs();
        if std::mem::take(&mut self.flush_deferred) {
            self.flush();
        }
    }

    /// Commits the pending transition's preview after the store committed
    /// its rows, or drops it after an error.
    fn resolve(
        &mut self,
        preview: Preview,
        avatar: EntityId,
        seq: u32,
        result: Result<(), String>,
    ) {
        if let Err(e) = result {
            tracing::error!("cannot store an inventory move, nothing was changed: {e}");
            self.refuse(
                avatar,
                seq,
                Refusal::internal(
                    "the server could not store the change; nothing was changed, try again",
                ),
            );
            return;
        }
        let repair = StaleRepair::of(&preview);
        match self.world.commit(preview) {
            Ok(events) => {
                self.scripts.set_copies_committed(true);
                self.deliver(events, Some((avatar, seq)));
                self.scripts.set_copies_committed(false);
            }
            Err(stale) => {
                // A bug: nothing writes the world while a transition is
                // pending (see `Hub::run`). The store has the move and memory
                // does not; memory wins.
                tracing::error!(
                    avatar,
                    "an inventory move was stored but is stale, repairing the database from \
                     memory: {stale}"
                );
                self.refuse(
                    avatar,
                    seq,
                    Refusal::internal("the server could not apply the change; nothing was changed"),
                );
                self.repair(repair);
                // After the repair, so it is done even where this panics
                // (debug builds and tests): a bug must not hide behind it.
                debug_assert!(false, "stale commit of a stored inventory move: {stale}");
            }
        }
    }

    /// The watchdog: the store has not answered the pending transition
    /// within [`HubTiming::store_wait`]. Memory stays as it is: the sender
    /// is refused, the preview dropped and the world goes on. What a late
    /// commit would need repaired is kept under the job's id.
    fn transition_timed_out(&mut self) {
        let Some(PendingTransition { id, preview, avatar, seq, started, preview_time, .. }) =
            self.transition.take()
        else {
            return;
        };
        log_transition(started.elapsed(), preview_time, avatar, false);
        tracing::error!(
            avatar,
            wait_ms = self.store_wait.as_millis() as u64,
            "the store did not answer an inventory move in time; it is refused and the world \
             goes on"
        );
        self.late_transitions.insert(id, StaleRepair::of(&preview));
        drop(preview);
        self.refuse(
            avatar,
            seq,
            Refusal::internal(
                "the server took too long to store the change; nothing was changed, try again",
            ),
        );
        self.transition_resolved();
    }

    /// A late answer to a transition the hub gave up on. A failure changed
    /// nothing. A commit put on disk a move memory never made; this is not a
    /// bug in the sense of Q4 (the watchdog let go of the move), so it is
    /// logged and the disk repaired from memory like a stale commit, after
    /// the transition pending now, if any, is resolved.
    fn late_transition(&mut self, id: u64, result: Result<(), String>) {
        let Some(repair) = self.late_transitions.remove(&id) else {
            tracing::warn!(id, "an answer to an unknown inventory move");
            return;
        };
        match result {
            Err(e) => tracing::warn!(
                "an inventory move given up on was not stored after all, nothing to repair: {e}"
            ),
            Ok(()) => {
                tracing::error!(
                    "an inventory move given up on was stored after all; repairing the database \
                     from memory"
                );
                if self.transition.is_some() {
                    self.deferred_repairs.push(repair);
                } else {
                    self.repair(repair);
                }
            }
        }
    }

    fn run_deferred_repairs(&mut self) {
        for repair in std::mem::take(&mut self.deferred_repairs) {
            self.repair(repair);
        }
    }

    /// Makes the disk match memory after a stale commit (Q4 of
    /// `docs/DESIGN_PREVIEW_COMMIT.md`): the objects and items the preview
    /// wrote are saved as the world has them, or deleted where it has none,
    /// and flushed at once; then the scripts of the `from` and `to` keys of
    /// its `ScriptCopied` events are saved from `Scripts`' memory, or deleted
    /// where it has none. The store keeps the higher id counter, which is
    /// harmless: ids are never reused.
    fn repair(&mut self, repair: StaleRepair) {
        self.dirty.mark(repair.objects, repair.items, repair.next_entity_id);
        self.flush();
        self.scripts.resave(repair.script_keys, &self.store);
    }

    fn refuse(&mut self, avatar: EntityId, seq: u32, refusal: Refusal) {
        if let Some(dropped) = self.fanout.send(avatar, seq, refusal.body()) {
            self.drop_avatar(dropped);
        }
    }

    /// `Ban`, `Unban` and `SetRole` may name users who are not present, so
    /// the world cannot tell a typo from an absent user. Check the actor's
    /// role here first, then ask the store (off the world task) whether the
    /// user exists, and only then apply the command.
    fn check_admin(&mut self, avatar: EntityId, seq: u32, command: Command) {
        let is_owner = self.world.avatar(avatar).is_some_and(|a| a.role == Role::Owner);
        if !is_owner {
            let refusal = Refusal::from(WorldError::PermissionDenied(
                "only world owners may do this".to_owned(),
            ));
            self.refuse(avatar, seq, refusal);
            return;
        }
        let user = stored_target(&command).expect("checked by the caller").clone();
        let checked = self.checked_tx.clone();
        self.store.submit(move |s| {
            let exists = s.user(&user).map(|u| u.is_some()).map_err(|e| e.to_string());
            let _ = checked.send(CheckedAdmin { avatar, seq, command, exists });
        });
    }

    fn checked_admin(&mut self, checked: CheckedAdmin) {
        let CheckedAdmin { avatar, seq, command, exists } = checked;
        if !self.fanout.contains(avatar) {
            return;
        }
        match exists {
            Ok(true) => self.apply(avatar, seq, command),
            Ok(false) => {
                let user = stored_target(&command).expect("an admin command");
                let refusal =
                    Refusal::from(WorldError::NotFound(format!("no user {user} in this world")));
                self.refuse(avatar, seq, refusal);
            }
            Err(e) => {
                tracing::error!("cannot look up a user: {e}");
                self.refuse(avatar, seq, Refusal::internal("cannot read the user database"));
            }
        }
    }

    fn join(&mut self, join: JoinMsg) {
        let JoinMsg { request, session_token, encoding, object_origin, hello_seq, outbound, reply } =
            join;
        let now = now_ms();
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
        let queued = outbound.try_send(Outbound::Frames(frames)).is_ok();
        if queued && reply.send(Ok(joined)).is_ok() {
            self.fanout.insert_with_origin(id, outbound, encoding, object_origin);
            tracing::info!(avatar = id, user = %avatar.user_id, name = %avatar.name, "joined");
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

    /// An image request (SPEC 21): an `AssetGet` answers with the committed image. An `AssetPut` waits its turn
    /// (uploads are written one at a time, in arrival order); it is checked against the committed assets when its
    /// turn comes, written by the store thread, and answered only once the write has committed
    /// ([`Hub::upload_stored`]). The world keeps running meanwhile.
    fn asset(&mut self, avatar: EntityId, seq: u32, request: crate::assets::AssetRequest) {
        use crate::assets::AssetRequest;
        let body = match request {
            AssetRequest::Get { name } => match self.assets.get(&name) {
                Some(asset) => {
                    S::AssetData(v1::AssetData { name, data: asset.data.as_ref().clone() })
                }
                None => {
                    Refusal::new(v1::ErrorCode::NotFound, format!("no asset named {name}")).body()
                }
            },
            AssetRequest::Put { name, data } => {
                self.uploads.push_back(PendingUpload { avatar, seq, name, data });
                self.next_upload();
                return;
            }
        };
        self.reply_asset(avatar, seq, body);
    }

    fn reply_asset(&mut self, avatar: EntityId, seq: u32, body: S) {
        if let Some(dropped) = self.fanout.send(avatar, seq, body) {
            self.drop_avatar(dropped);
        }
    }

    /// Starts the write of the next waiting upload that passes its check. The check runs now, against the assets
    /// committed so far, so a replacement, ownership and capacity are judged in the order the writes happen.
    fn next_upload(&mut self) {
        while self.upload.is_none() {
            let Some(PendingUpload { avatar, seq, name, data }) = self.uploads.pop_front() else {
                return;
            };
            let Some(actor) = self.world.avatar(avatar) else { continue }; // left meanwhile
            let (user, role) = (actor.user_id.0.clone(), actor.role);
            let config = self.world.config().clone();
            match self.assets.check_put(&config, role, &user, &name, &data) {
                Ok(content_type) => {
                    self.last_job += 1;
                    let id = self.last_job;
                    let data = Arc::new(data);
                    let tx = self.stored_tx.clone();
                    let job = (name.clone(), user.clone(), data.clone());
                    // The answer goes from the store thread straight into the channel; a panic in the write
                    // is an error like any other.
                    self.store.submit_with(
                        move |s| {
                            let (name, user, data) = job;
                            s.save_asset(&name, &user, content_type, &data)
                        },
                        move |result| {
                            let _ = tx.send(StoredUpload { id, result: flatten(result) });
                        },
                    );
                    *self.upload_jobs.entry(name.clone()).or_default() += 1;
                    self.upload = Some(UploadInFlight {
                        id,
                        deadline: Instant::now() + self.store_wait,
                        avatar,
                        seq,
                        name,
                        owner: user,
                        content_type,
                        data,
                    });
                }
                Err(refusal) => self.reply_asset(avatar, seq, refusal.body()),
            }
        }
    }

    /// The store's answer to an upload: on a commit the cache takes the committed value and the uploader gets
    /// `Ack`; on an error nothing changes and the uploader gets an error. Then the next upload starts. A late
    /// answer to an upload the hub gave up on is never published ([`Hub::late_upload`]).
    fn upload_stored(&mut self, stored: StoredUpload) {
        let StoredUpload { id, result } = stored;
        if self.upload.as_ref().is_none_or(|u| u.id != id) {
            return self.late_upload(id, result);
        }
        let Some(UploadInFlight { avatar, seq, name, owner, content_type, data, .. }) =
            self.upload.take()
        else {
            return;
        };
        let body = match result {
            Ok(()) => {
                // The job dropped its copy before it answered.
                let data = Arc::try_unwrap(data).unwrap_or_else(|shared| (*shared).clone());
                self.assets.insert(&name, &owner, content_type, data);
                tracing::info!(asset = %name, user = %owner, "asset stored");
                S::Ack(v1::Ack {})
            }
            Err(e) => {
                tracing::error!(asset = %name, "cannot store an asset: {e}");
                Refusal::internal(format!(
                    "the server could not store the asset {name}; nothing was changed, try again"
                ))
                .body()
            }
        };
        // After the cache took the new value, so a repair waiting for this name saves it.
        self.upload_job_done(&name);
        self.reply_asset(avatar, seq, body);
        self.next_upload();
    }

    /// The watchdog: the store has not answered the upload in flight within [`HubTiming::store_wait`]. The
    /// uploader gets INTERNAL, the cache stays as it is, and the next upload starts (its write queues behind
    /// this one on the store thread, with a watchdog of its own).
    fn upload_timed_out(&mut self) {
        let Some(UploadInFlight { id, avatar, seq, name, .. }) = self.upload.take() else { return };
        tracing::error!(
            asset = %name,
            wait_ms = self.store_wait.as_millis() as u64,
            "the store did not answer an upload in time; it is refused"
        );
        let body = Refusal::internal(format!(
            "the server took too long to store the asset {name}; it was not stored, try again"
        ))
        .body();
        self.late_uploads.insert(id, name);
        self.reply_asset(avatar, seq, body);
        self.next_upload();
    }

    /// A late answer to an upload the hub gave up on. A failure changed nothing. A commit put on disk an asset
    /// the uploader was told is not stored, and which would come back at the next start (assets are loaded by
    /// name, and the terrain is one): its row is put back as memory has it, the old asset or none, once no other
    /// write of that name is left on the store thread.
    fn late_upload(&mut self, id: u64, result: Result<(), String>) {
        let Some(name) = self.late_uploads.remove(&id) else {
            tracing::warn!(id, "an answer to an unknown upload");
            return;
        };
        match result {
            Err(e) => {
                tracing::warn!(asset = %name, "an upload given up on was not stored after all: {e}")
            }
            Ok(()) => {
                tracing::error!(
                    asset = %name,
                    "an upload given up on was stored after all; putting back what the server holds"
                );
                self.need_repair(&name);
            }
        }
        self.upload_job_done(&name);
    }

    /// One write of `name` has answered. If it was the last of that name on the store thread and a late commit
    /// changed the name's row, the row is saved again from memory, or deleted if memory has none. Queued after
    /// every earlier write, so nothing older overwrites it.
    fn upload_job_done(&mut self, name: &str) {
        let left = match self.upload_jobs.get_mut(name) {
            Some(count) => {
                *count -= 1;
                *count
            }
            None => 0,
        };
        if left > 0 {
            return;
        }
        self.upload_jobs.remove(name);
        self.plan_repair(name);
    }

    /// A late commit changed the stored row of `name`: it stays in
    /// `asset_repairs` until a write of the cache's state is confirmed. A
    /// repair already on the store thread was queued before this commit, so
    /// it does not cover it: the name is planned again.
    fn need_repair(&mut self, name: &str) {
        self.asset_repairs.insert(name.to_owned(), AssetRepair::Waiting);
    }

    /// Queues the write that makes the stored row of `name` what the cache
    /// holds now, if the name is waiting for one and no put of it is left on
    /// the store thread (the write is then behind every older one, so nothing
    /// older overwrites it, and a put that starts after it queues behind it).
    /// The cache is read here, at planning, so a retry never writes a state a
    /// newer put has replaced.
    fn plan_repair(&mut self, name: &str) {
        if self.asset_repairs.get(name) != Some(&AssetRepair::Waiting)
            || self.upload_jobs.contains_key(name)
        {
            return;
        }
        self.last_job += 1;
        let id = self.last_job;
        self.asset_repairs.insert(name.to_owned(), AssetRepair::InFlight(id));
        let tx = self.repair_tx.clone();
        let owned = name.to_owned();
        let done = move |result: Result<Result<(), String>, crate::store::StoreFailed>| {
            let _ = tx.send((id, owned, flatten(result)));
        };
        let name = name.to_owned();
        match self.assets.get(&name).cloned() {
            Some(asset) => {
                tracing::info!(asset = %name, "saving an asset again as the server holds it");
                self.store.submit_with(
                    move |s| {
                        s.save_asset(&name, &asset.owner, asset.content_type, &asset.data)
                            .map_err(|e| e.to_string())
                    },
                    done,
                )
            }
            None => {
                tracing::info!(asset = %name, "removing an asset: the server holds none");
                self.store.submit_with(
                    move |s| s.delete_asset(&name).map(|_| ()).map_err(|e| e.to_string()),
                    done,
                )
            }
        }
    }

    /// The store's answer to a repair write. A success settles the name; a
    /// failure keeps it pending, to be tried again after
    /// [`HubTiming::repair_retry`] from the cache as it is then. An answer to
    /// a write the name has since been planned again after is ignored.
    fn repair_done(&mut self, id: u64, name: String, result: Result<(), String>) {
        if self.asset_repairs.get(&name) != Some(&AssetRepair::InFlight(id)) {
            return;
        }
        match result {
            Ok(()) => {
                self.asset_repairs.remove(&name);
                tracing::info!(asset = %name, "the stored asset matches the server again");
            }
            Err(e) => {
                tracing::error!(
                    asset = %name,
                    retry_ms = self.repair_retry.as_millis() as u64,
                    "cannot put an asset's stored row right, will retry: {e}"
                );
                let at = Instant::now() + self.repair_retry;
                self.asset_repairs.insert(name, AssetRepair::Retry(at));
            }
        }
    }

    /// When the earliest failed repair is tried again.
    fn next_repair_due(&self) -> Option<Instant> {
        self.asset_repairs
            .values()
            .filter_map(|r| match r {
                AssetRepair::Retry(at) => Some(*at),
                _ => None,
            })
            .min()
    }

    /// Plans again the failed repairs that are due, or all of them if
    /// `all` (the final save).
    fn retry_repairs(&mut self, all: bool) {
        let now = Instant::now();
        let due: Vec<String> = self
            .asset_repairs
            .iter()
            .filter(|(_, r)| matches!(r, AssetRepair::Retry(at) if all || *at <= now))
            .map(|(name, _)| name.clone())
            .collect();
        for name in due {
            self.asset_repairs.insert(name.clone(), AssetRepair::Waiting);
            self.plan_repair(&name);
        }
    }

    /// The assets whose stored row the server cannot confirm: repairs
    /// pending, and uploads whose write has not answered.
    fn unsettled_assets(&self) -> Vec<String> {
        let mut names: BTreeSet<String> = self.asset_repairs.keys().cloned().collect();
        names.extend(self.upload_jobs.keys().cloned());
        names.into_iter().collect()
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
                    Ok(true) => tracing::info!(user = %user_id, %reason, "banned"),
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

    fn take_batch(&mut self) -> Option<SaveBatch> {
        let world = &self.world;
        self.dirty.take(
            world.next_entity_id(),
            |id| world.object(id).cloned(),
            |id| world.inventory_item(id).cloned(),
        )
    }

    /// Hands the changes to the store thread without waiting for the disk,
    /// with the scripts whose last write failed. While a transition is
    /// pending nothing is taken: a batch captured from the world before the
    /// move would queue behind the move's transaction and write the old rows
    /// over it. The dirty ids (and any failed batch put back into them) wait
    /// for [`Hub::transition_resolved`].
    fn flush(&mut self) {
        if self.transition.is_some() {
            self.flush_deferred = true;
            return;
        }
        self.scripts.resave_unsaved(&self.store);
        self.flush_world();
    }

    /// Hands the world's changes to the store thread; a batch that fails (or
    /// panics, or never runs) comes back through `failed_rx`. Says whether
    /// there was one.
    fn flush_world(&mut self) -> bool {
        let Some(batch) = self.take_batch() else { return false };
        self.last_flush += 1;
        let objects = batch.upserts.iter().map(|o| o.id).chain(batch.deletes.iter().copied());
        let items =
            batch.item_upserts.iter().map(|i| i.id).chain(batch.item_deletes.iter().copied());
        let (objects, items) = (objects.collect(), items.collect());
        lock(&self.flushing).insert(self.last_flush, (objects, items));
        let mut job = FlushJob {
            id: self.last_flush,
            batch: Some(batch),
            failed: self.failed_tx.clone(),
            flushing: Arc::clone(&self.flushing),
        };
        self.store.submit(move |s| {
            let batch = job.batch.as_ref().expect("taken only here or on drop");
            match s.save_world(
                &batch.upserts,
                &batch.deletes,
                &batch.item_upserts,
                &batch.item_deletes,
                batch.next_entity_id,
            ) {
                Ok(()) => {
                    tracing::debug!(
                        upserts = batch.upserts.len(),
                        deletes = batch.deletes.len(),
                        "saved"
                    );
                    job.batch.take();
                }
                Err(e) => tracing::error!("cannot save the world, will retry: {e}"),
            }
        });
        true
    }

    /// The final save at shutdown (V1a). Queues what memory holds and the
    /// store does not (the world's changes, failed batches put back, script
    /// writes that failed, repairs of late commits), waits until the store
    /// has run every job queued so far, and repeats with a growing pause
    /// while any write failed. Every wait ends at `deadline`; a hung store
    /// cannot hold the shutdown. Each failed batch is put back and taken
    /// again, as the world now has it, so nothing is dropped between
    /// attempts.
    async fn final_save(&mut self, deadline: Instant) -> Result<(), Box<ShutdownLoss>> {
        let mut pause = FIRST_RETRY;
        let mut refused = false;
        let cause = loop {
            let late = self.settle_late();
            self.retry_repairs(true);
            while let Ok(batch) = self.failed_rx.try_recv() {
                self.dirty.restore(&batch, 0);
            }
            self.scripts.resave_unsaved(&self.store);
            let queued = self.flush_world() || late;
            // The store runs jobs in order: when it answers this one, every
            // write queued before it has finished, and the failed ones are
            // back in `failed_rx` and `Scripts`.
            match tokio::time::timeout_at(deadline, self.store.call(|_| ())).await {
                Ok(Ok(())) => {}
                Ok(Err(e)) => break e.to_string(),
                Err(_) if refused => {
                    break "the store refused the writes, then did not answer in time".to_owned();
                }
                Err(_) => break "the store did not answer in time".to_owned(),
            }
            let failed = !self.failed_rx.is_empty() || self.scripts.has_failed_writes();
            let late = !self.transition_rx.is_empty()
                || !self.stored_rx.is_empty()
                || !self.repair_rx.is_empty();
            // Every job queued before the barrier has answered, so what is
            // still unsettled here is a failed repair (answers not yet
            // handled are `late`).
            let unsettled = !self.unsettled_assets().is_empty();
            if !failed && (late || !unsettled) {
                if !queued && !late {
                    return Ok(());
                }
                continue;
            }
            refused = true;
            if Instant::now() + pause >= deadline {
                break "the store still refused the writes when time ran out".to_owned();
            }
            tracing::warn!(
                retry_ms = pause.as_millis() as u64,
                "the final save failed in part; trying again"
            );
            tokio::time::sleep(pause).await;
            pause = (pause * 2).min(LAST_RETRY);
        };
        Err(Box::new(self.loss(cause)))
    }

    /// What memory holds and the store has not confirmed, after the final
    /// save gave up: the failed batches, those still on the store thread, the
    /// changes not handed over yet, and the script keys.
    fn loss(&mut self, cause: String) -> ShutdownLoss {
        // `flushing` before the channel: a job gone from it has put its
        // batch back already (see `FlushJob`).
        let flushing: Vec<_> = lock(&self.flushing).values().cloned().collect();
        for (objects, items) in flushing {
            self.dirty.mark(objects, items, 0);
        }
        while let Ok(batch) = self.failed_rx.try_recv() {
            self.dirty.restore(&batch, 0);
        }
        let batch = self.take_batch();
        let ids = |v: &[tv_world::Object]| v.iter().map(|o| o.id).collect();
        ShutdownLoss {
            cause,
            objects: batch.as_ref().map(|b| ids(&b.upserts)).unwrap_or_default(),
            deleted_objects: batch.as_ref().map(|b| b.deletes.clone()).unwrap_or_default(),
            items: batch
                .as_ref()
                .map(|b| b.item_upserts.iter().map(|i| i.id).collect())
                .unwrap_or_default(),
            deleted_items: batch.as_ref().map(|b| b.item_deletes.clone()).unwrap_or_default(),
            next_entity_id: batch.as_ref().map(|b| b.next_entity_id),
            scripts: self.scripts.unconfirmed_keys().into_iter().collect(),
            assets: self.unsettled_assets(),
        }
    }
}

/// The object and item ids of each world batch on the store thread, by flush.
type Flushing = Arc<Mutex<BTreeMap<u64, (Vec<EntityId>, Vec<EntityId>)>>>;

fn lock<T>(mutex: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(|e| e.into_inner())
}

/// A world batch on the store thread. Once it is dropped (run, panicked or
/// never run) it is no longer in `Hub::flushing`, and unless it was stored
/// the batch goes back to the hub to be retried.
struct FlushJob {
    id: u64,
    batch: Option<SaveBatch>,
    failed: mpsc::UnboundedSender<SaveBatch>,
    flushing: Flushing,
}

impl Drop for FlushJob {
    fn drop(&mut self) {
        // Put back first: whoever finds the job gone from `flushing` finds
        // its batch in the channel.
        if let Some(batch) = self.batch.take() {
            let _ = self.failed.send(batch);
        }
        lock(&self.flushing).remove(&self.id);
    }
}

#[cfg(test)]
mod tests {
    use tv_world::{AvatarStateUpdate, AvatarTransform, Object, ObjectSpec};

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
