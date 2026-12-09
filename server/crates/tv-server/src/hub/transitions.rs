//! Scripted inventory transitions (takes, places and gives that move scripts) and the repairs of transitions the hub gave up on.

use super::*;

/// A take, place or give that moves scripts, previewed against the world and
/// waiting for the store to commit its rows. The preview is committed to the
/// live world only after the store's commit; a failure just drops it.
pub(super) struct PendingTransition {
    /// Tags the store's answer.
    id: u64,
    /// When the hub gives up waiting ([`Hub::transition_timed_out`]).
    pub(super) deadline: Instant,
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
pub(super) struct StaleRepair {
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

impl Hub {
    /// Whether `command` is a take, place or give of something with a script.
    pub(super) fn moves_scripts(&self, command: &Command) -> bool {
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
    pub(super) fn transition(&mut self, avatar: EntityId, seq: u32, command: Command) {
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
    pub(super) fn transition_stored(&mut self, id: u64, result: Result<(), String>) {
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
    pub(super) fn transition_timed_out(&mut self) {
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
}
