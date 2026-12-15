//! Message encoding and delivery: the per-session outbound queues and the fan-out of world events to them.

use super::*;

/// Encode additive object metadata only for JSON peers that explicitly opted in.
pub(super) fn encode_for(
    msg: &v1::ServerMessage,
    encoding: Encoding,
    object_origin: bool,
) -> Frame {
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
pub(super) struct Encoded {
    msg: v1::ServerMessage,
    binary: Option<Frame>,
    json: Option<Frame>,
    legacy_json: Option<Frame>,
}

impl Encoded {
    pub(super) fn new(reply_to: u32, body: S) -> Self {
        Encoded {
            msg: v1::ServerMessage { reply_to, body: Some(body) },
            binary: None,
            json: None,
            legacy_json: None,
        }
    }

    pub(super) fn frame(&mut self, encoding: Encoding, object_origin: bool) -> Frame {
        let slot = match (encoding, object_origin) {
            (Encoding::Binary, _) => &mut self.binary,
            (Encoding::Json, true) => &mut self.json,
            (Encoding::Json, false) => &mut self.legacy_json,
        };
        slot.get_or_insert_with(|| encode_for(&self.msg, encoding, object_origin)).clone()
    }
}

/// The encoded bytes waiting in one session's outbound queue. The world
/// task adds a frame's size when it queues it; the session gives it back
/// when it takes the frame out to write it.
#[derive(Debug)]
pub struct QueuedBytes {
    queued: std::sync::atomic::AtomicUsize,
    limit: usize,
}

impl QueuedBytes {
    pub fn new(limit: usize) -> QueuedBytes {
        QueuedBytes { queued: std::sync::atomic::AtomicUsize::new(0), limit }
    }

    /// Counts `n` more bytes unless that passes the limit. A message is
    /// always let in if nothing else waits.
    fn try_add(&self, n: usize) -> bool {
        use std::sync::atomic::Ordering::Relaxed;
        let before = self.queued.load(Relaxed);
        if before != 0 && before.saturating_add(n) > self.limit {
            return false;
        }
        self.queued.fetch_add(n, Relaxed);
        true
    }

    /// Counts `n` bytes without a check (the join sequence).
    pub fn add(&self, n: usize) {
        self.queued.fetch_add(n, std::sync::atomic::Ordering::Relaxed);
    }

    /// The session wrote or dropped `n` bytes.
    pub fn release(&self, n: usize) {
        self.queued.fetch_sub(n, std::sync::atomic::Ordering::Relaxed);
    }

    pub fn queued(&self) -> usize {
        self.queued.load(std::sync::atomic::Ordering::Relaxed)
    }
}

/// The encoded size of what an [`Outbound`] carries.
pub fn outbound_bytes(item: &Outbound) -> usize {
    match item {
        Outbound::Frame(f) => f.len(),
        Outbound::Frames(fs) => fs.iter().map(|f| f.len()).sum(),
        Outbound::Close => 0,
    }
}

struct SessionTx {
    tx: mpsc::Sender<Outbound>,
    /// `None`: no byte limit (tests).
    bytes: Option<std::sync::Arc<QueuedBytes>>,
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
        self.insert_with_origin(avatar, tx, None, encoding, false);
    }

    pub fn insert_with_origin(
        &mut self,
        avatar: EntityId,
        tx: mpsc::Sender<Outbound>,
        bytes: Option<std::sync::Arc<QueuedBytes>>,
        encoding: Encoding,
        object_origin: bool,
    ) {
        self.sessions.insert(avatar, SessionTx { tx, bytes, encoding, object_origin });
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
        let size = outbound_bytes(&item);
        if let Some(bytes) = &s.bytes
            && size > 0
            && !bytes.try_add(size)
        {
            tracing::warn!(
                avatar,
                queued = bytes.queued(),
                message = size,
                limit = bytes.limit,
                "outbound queue over its byte limit; dropping the client"
            );
            self.sessions.remove(&avatar);
            return false;
        }
        let counted = s.bytes.clone().filter(|_| size > 0);
        match s.tx.try_send(item) {
            Ok(()) => true,
            Err(error) => {
                if let Some(bytes) = counted {
                    bytes.release(size);
                }
                self.push_failed(avatar, error)
            }
        }
    }

    fn push_failed(
        &mut self,
        avatar: EntityId,
        error: mpsc::error::TrySendError<Outbound>,
    ) -> bool {
        match error {
            mpsc::error::TrySendError::Full(_) => {
                tracing::warn!(avatar, "outbound queue full; dropping the client");
                self.sessions.remove(&avatar);
                false
            }
            mpsc::error::TrySendError::Closed(_) => {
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
