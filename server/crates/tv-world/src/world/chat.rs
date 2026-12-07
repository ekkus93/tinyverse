//! Local and world chat, and the in-memory history of world chat.

use std::collections::VecDeque;
use std::ops::Deref;

use glam::Vec3;

use super::World;
use super::draft::Draft;
use super::validate;
use crate::error::WorldError;
use crate::event::{Audience, Event, EventKind};
use crate::types::{ChatChannel, ChatEntry, EntityId};

/// Retained world chat, oldest first. Reads go through `Deref`; the only
/// writes are [`ChatLog::push`] and [`ChatLog::prune`], and each one that
/// changes the log counts, so a preview that read it can tell it changed
/// (DESIGN_PREVIEW_COMMIT 5).
#[derive(Clone, Debug, Default)]
pub(super) struct ChatLog {
    entries: VecDeque<ChatEntry>,
    changes: u64,
}

impl ChatLog {
    /// How many times the log has changed. Only ever compared for equality.
    pub(super) fn changes(&self) -> u64 {
        self.changes
    }

    pub(super) fn push(&mut self, entry: ChatEntry) {
        self.entries.push_back(entry);
        self.changes += 1;
    }

    /// Keeps the entries `keep` accepts, then at most the newest `max`.
    /// Counts as a change only if an entry was dropped.
    pub(super) fn prune(&mut self, keep: impl Fn(&ChatEntry) -> bool, max: usize) {
        let before = self.entries.len();
        self.entries.retain(|entry| keep(entry));
        let excess = self.entries.len().saturating_sub(max);
        self.entries.drain(..excess);
        if self.entries.len() != before {
            self.changes += 1;
        }
    }
}

impl Deref for ChatLog {
    type Target = VecDeque<ChatEntry>;

    fn deref(&self) -> &Self::Target {
        &self.entries
    }
}

impl World {
    pub(super) fn chat(
        &mut self,
        actor: EntityId,
        channel: ChatChannel,
        text: &str,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        let text = validate::chat_text(text, self.config.limits.max_chat_chars)?;

        let speaker = self.actor(actor)?;
        let entry = ChatEntry {
            sender_avatar: speaker.id,
            sender_user: speaker.user_id.clone(),
            sender_name: speaker.name.clone(),
            sender_kind: speaker.kind,
            channel,
            text: text.to_owned(),
            timestamp_ms: now_ms,
            sender_object: None,
        };

        let audience = match channel {
            ChatChannel::Local => self.within_hearing(speaker.transform.position),
            ChatChannel::World => {
                self.retain_chat(entry.clone(), now_ms);
                Audience::All
            }
        };
        Ok(vec![Event::new(audience, EventKind::Chat(entry))])
    }

    /// The avatars within local chat radius of `origin`.
    pub(super) fn within_hearing(&self, origin: Vec3) -> Audience {
        let radius = self.config.limits.local_chat_radius;
        Audience::Set(
            self.avatars
                .values()
                .filter(|p| p.avatar.transform.position.distance(origin) <= radius)
                .map(|p| p.avatar.id)
                .collect(),
        )
    }

    fn retain_chat(&mut self, entry: ChatEntry, now_ms: i64) {
        if self.config.chat_retention_ms <= 0 {
            return;
        }
        self.chat.push(entry);
        self.prune_chat(now_ms);
    }

    /// Drops world chat older than the retention period and beyond the
    /// newest `chat_history_max`.
    pub(super) fn prune_chat(&mut self, now_ms: i64) {
        let retention = self.config.chat_retention_ms;
        if retention <= 0 {
            self.chat.prune(|_| false, 0);
            return;
        }
        let max = self.config.chat_history_max;
        self.chat.prune(|entry| !expired(entry, retention, now_ms), max);
    }

    pub(super) fn retained_chat(&self, since_ms: i64, limit: usize, now_ms: i64) -> Vec<ChatEntry> {
        let retention = self.config.chat_retention_ms;
        if retention <= 0 {
            return Vec::new();
        }
        let matching: Vec<&ChatEntry> = self
            .chat
            .iter()
            .filter(|entry| since_ms == 0 || entry.timestamp_ms > since_ms)
            .filter(|entry| !expired(entry, retention, now_ms))
            .collect();
        let skip = if limit == 0 { 0 } else { matching.len().saturating_sub(limit) };
        matching.into_iter().skip(skip).cloned().collect()
    }
}

/// The same rules in a draft (DESIGN_PREVIEW_COMMIT 4).
impl Draft<'_> {
    pub(super) fn chat(
        &mut self,
        actor: EntityId,
        channel: ChatChannel,
        text: &str,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        let text = validate::chat_text(text, self.config().limits.max_chat_chars)?;

        let speaker = self.actor(actor)?;
        let entry = ChatEntry {
            sender_avatar: speaker.id,
            sender_user: speaker.user_id.clone(),
            sender_name: speaker.name.clone(),
            sender_kind: speaker.kind,
            channel,
            text: text.to_owned(),
            timestamp_ms: now_ms,
            sender_object: None,
        };

        let audience = match channel {
            ChatChannel::Local => self.within_hearing(speaker.transform.position),
            ChatChannel::World => {
                self.retain_chat(entry.clone());
                Audience::All
            }
        };
        Ok(vec![Event::new(audience, EventKind::Chat(entry))])
    }

    pub(super) fn chat_history(
        &self,
        actor: EntityId,
        since_ms: i64,
        limit: usize,
        now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        self.actor(actor)?;
        Ok(vec![Event::new(
            Audience::Only(actor),
            EventKind::ChatHistory(self.retained_chat(since_ms, limit, now_ms)),
        )])
    }

    /// `World::within_hearing` in a draft: a read of all avatars.
    pub(super) fn within_hearing(&self, origin: Vec3) -> Audience {
        let radius = self.config().limits.local_chat_radius;
        Audience::Set(
            self.presences()
                .filter(|p| p.avatar.transform.position.distance(origin) <= radius)
                .map(|p| p.avatar.id)
                .collect(),
        )
    }
}

fn expired(entry: &ChatEntry, retention_ms: i64, now_ms: i64) -> bool {
    now_ms.saturating_sub(entry.timestamp_ms) > retention_ms
}
