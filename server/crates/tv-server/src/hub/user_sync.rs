//! Moderation made outside the world reaches the people connected now.
//!
//! The CLI (`user ban`, `token revoke`, `user set-role`) writes `world.db`
//! from another process while the server runs. Every [`HubTiming::user_sync`]
//! (2 s) the hub asks the store thread whether the database changed under it:
//! SQLite's `data_version` differs from the last look only when another
//! connection committed, so an idle world costs one tiny query per tick and
//! a quiet database costs nothing more. When it did change, the store thread
//! reads all users and the hub compares them with who is connected: a
//! banned user, or one who joined by token (or invite) whose token was
//! revoked or replaced (`token reissue`: the session's token is no longer
//! the user's current one), is kicked as an in-world ban would kick them; a changed role
//! is applied to the avatar and announced as `AvatarUpdated`.
//!
//! A user who joined after the read was queued is left alone (the read may
//! predate their login check), and the next tick reads again.

use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};

use tv_store::UserRecord;

use super::*;

/// What a connected session needs to be re-checked against the store.
#[derive(Clone, Debug)]
pub(super) struct SessionMeta {
    /// Count of joins when this session joined.
    pub seq: u64,
    /// Joined with a token or an invite: revoking the token ends the session.
    pub by_token: bool,
    /// The token it used, to notice a reissue.
    pub token_id: Option<String>,
}

/// Hub state for the periodic check.
pub(super) struct UserSyncState {
    /// Joins so far.
    pub joins: u64,
    pub sessions: HashMap<EntityId, SessionMeta>,
    tx: mpsc::UnboundedSender<UserSync>,
    pub rx: mpsc::UnboundedReceiver<UserSync>,
    /// A read is queued or running.
    pending: Arc<AtomicBool>,
    /// `data_version` at the last read; `i64::MIN` forces a read.
    version: Arc<AtomicI64>,
}

impl UserSyncState {
    pub fn new() -> Self {
        let (tx, rx) = mpsc::unbounded_channel();
        UserSyncState {
            joins: 0,
            sessions: HashMap::new(),
            tx,
            rx,
            pending: Arc::new(AtomicBool::new(false)),
            version: Arc::new(AtomicI64::new(i64::MIN)),
        }
    }
}

/// All users as the store holds them, read after `joins` joins.
pub(super) struct UserSync {
    joins: u64,
    users: Vec<UserRecord>,
}

impl Hub {
    /// Queues a read of the users if someone is connected, none is running
    /// and the database changed since the last one.
    pub(super) fn request_user_sync(&mut self) {
        let sync = &self.user_sync;
        if self.fanout.is_empty() || sync.pending.swap(true, Ordering::AcqRel) {
            return;
        }
        let (tx, pending, version, joins) =
            (sync.tx.clone(), sync.pending.clone(), sync.version.clone(), sync.joins);
        self.store.submit(move |s| {
            let read = (|| {
                let now = s.data_version()?;
                if now == version.load(Ordering::Acquire) {
                    return Ok(None);
                }
                let users = s.users()?;
                version.store(now, Ordering::Release);
                Ok::<_, tv_store::StoreError>(Some(users))
            })();
            pending.store(false, Ordering::Release);
            match read {
                Ok(Some(users)) => {
                    let _ = tx.send(UserSync { joins, users });
                }
                Ok(None) => {}
                Err(e) => tracing::warn!("cannot check users for changes: {e}"),
            }
        });
    }

    /// Compares the connected sessions with the users the store holds.
    pub(super) fn users_synced(&mut self, sync: UserSync) {
        let now = now_ms();
        self.user_sync.sessions.retain(|id, _| self.fanout.contains(*id));
        let present: Vec<_> =
            self.world.avatars().into_iter().map(|a| (a.id, a.user_id.clone(), a.role)).collect();
        let mut events = Vec::new();
        let mut too_new = false;
        for (avatar, user, role) in present {
            let Some(meta) = self.user_sync.sessions.get(&avatar).cloned() else { continue };
            if meta.seq > sync.joins {
                too_new = true;
                continue;
            }
            let Some(record) = sync.users.iter().find(|u| u.id == user) else { continue };
            let reason = if let Some(reason) = &record.banned {
                Some(if reason.is_empty() {
                    "you are banned from this world".to_owned()
                } else {
                    reason.clone()
                })
            } else if meta.by_token && !record.has_token {
                Some("your login token was revoked".to_owned())
            } else if meta.by_token && record.token_id != meta.token_id {
                Some("your login token was replaced".to_owned())
            } else {
                None
            };
            if let Some(reason) = reason {
                tracing::info!(avatar, user = %user, reason = %crate::session::log_text(&reason), "disconnected by the host");
                events.push(Event::new(Audience::Only(avatar), EventKind::Kicked { reason }));
            } else if record.role != role {
                tracing::info!(avatar, user = %user, role = ?record.role, "role changed by the host");
                events.extend(self.world.set_user_role(&user, record.role, now));
            }
        }
        if too_new {
            // Read again next time: what the store held may predate their login.
            self.user_sync.version.store(i64::MIN, Ordering::Release);
        }
        if !events.is_empty() {
            self.deliver(events, None);
        }
    }
}
