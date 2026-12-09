//! Saving: periodic flushes, the final save at shutdown and what a shutdown may lose.

use super::*;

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

/// The object and item ids of each world batch on the store thread, by flush.
pub(super) type Flushing = Arc<Mutex<BTreeMap<u64, (Vec<EntityId>, Vec<EntityId>)>>>;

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

impl Hub {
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
    pub(super) fn flush(&mut self) {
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
    pub(super) async fn final_save(&mut self, deadline: Instant) -> Result<(), Box<ShutdownLoss>> {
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
