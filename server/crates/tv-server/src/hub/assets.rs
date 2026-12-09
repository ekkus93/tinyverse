//! Image uploads and asset repairs: the one-at-a-time upload queue and the repair of rows a late upload may have changed.

use super::*;

/// Where the repair of one asset name stands.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum AssetRepair {
    /// To be planned once no put of the name is left on the store thread.
    Waiting,
    /// Its write, with this job id, is on the store thread.
    InFlight(u64),
    /// The last write failed; tried again at this time.
    Retry(Instant),
}

/// An `AssetPut` waiting for the store.
pub(super) struct PendingUpload {
    avatar: EntityId,
    seq: u32,
    name: String,
    data: Vec<u8>,
}

/// An upload whose write is on the store thread.
pub(super) struct UploadInFlight {
    /// Tags the store's answer.
    id: u64,
    /// When the hub gives up waiting ([`Hub::upload_timed_out`]).
    pub(super) deadline: Instant,
    avatar: EntityId,
    seq: u32,
    name: String,
    owner: String,
    content_type: &'static str,
    /// Shared with the store job, which drops its copy before answering.
    data: Arc<Vec<u8>>,
}

/// The store's answer to an upload's write.
pub(super) struct StoredUpload {
    id: u64,
    result: Result<(), String>,
}

impl Hub {
    /// An image request (SPEC 21): an `AssetGet` answers with the committed image. An `AssetPut` waits its turn
    /// (uploads are written one at a time, in arrival order); it is checked against the committed assets when its
    /// turn comes, written by the store thread, and answered only once the write has committed
    /// ([`Hub::upload_stored`]). The world keeps running meanwhile.
    pub(super) fn asset(
        &mut self,
        avatar: EntityId,
        seq: u32,
        request: crate::assets::AssetRequest,
    ) {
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
    pub(super) fn upload_stored(&mut self, stored: StoredUpload) {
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
    pub(super) fn upload_timed_out(&mut self) {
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
    pub(super) fn repair_done(&mut self, id: u64, name: String, result: Result<(), String>) {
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
    pub(super) fn next_repair_due(&self) -> Option<Instant> {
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
    pub(super) fn retry_repairs(&mut self, all: bool) {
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
    pub(super) fn unsettled_assets(&self) -> Vec<String> {
        let mut names: BTreeSet<String> = self.asset_repairs.keys().cloned().collect();
        names.extend(self.upload_jobs.keys().cloned());
        names.into_iter().collect()
    }
}
