//! Access to the synchronous [`tv_store::Store`] from async code.
//!
//! The store lives on its own OS thread and runs jobs one at a time, in the
//! order they were submitted. Async code never blocks on SQLite: it either
//! awaits a reply ([`StoreHandle::call`]), has the reply handed on from the
//! store thread ([`StoreHandle::submit_with`]), or fires and forgets
//! ([`StoreHandle::submit`]). Because jobs are ordered, a ban submitted by the
//! world task is visible to every login check submitted after it.
//!
//! A job that panics is caught on the store thread (SPEC FOLLOWUP FINDINGS
//! K2): the panic is logged at error level, the job's caller gets
//! [`StoreFailed::Panicked`], and the thread goes on with the next job. The
//! `Store` stays usable: every multi-statement write in `tv-store` runs in a
//! `rusqlite` transaction, which rolls back when it is dropped during the
//! unwind, so a panicking job leaves no partial write and no open
//! transaction behind.

use std::any::Any;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::mpsc;
use std::thread;

use tokio::sync::oneshot;
use tv_store::Store;

type Job = Box<dyn FnOnce(&mut Store) + Send>;

/// A store job gave no result.
#[derive(Debug, thiserror::Error)]
pub enum StoreFailed {
    /// The store thread has stopped (the server is shutting down).
    #[error("the store is not available")]
    Gone,
    /// The job panicked; the store thread goes on.
    #[error("the store job failed: {0}")]
    Panicked(String),
}

/// A cheap, cloneable handle to the store thread.
#[derive(Clone)]
pub struct StoreHandle {
    jobs: mpsc::Sender<Job>,
    #[cfg(test)]
    fault: std::sync::Arc<std::sync::Mutex<bool>>,
}

/// The text of a panic's payload.
fn panic_message(payload: &(dyn Any + Send)) -> String {
    if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_owned()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "a panic without a message".to_owned()
    }
}

/// Runs `f`, turning a panic into an error (logged here).
fn run_caught<R>(store: &mut Store, f: impl FnOnce(&mut Store) -> R) -> Result<R, StoreFailed> {
    catch_unwind(AssertUnwindSafe(|| f(store))).map_err(|payload| {
        let message = panic_message(payload.as_ref());
        tracing::error!("a store job panicked: {message}");
        StoreFailed::Panicked(message)
    })
}

impl StoreHandle {
    /// Moves `store` onto a new thread. The thread ends when every handle
    /// has been dropped and the queued jobs are done.
    pub fn spawn(store: Store) -> (StoreHandle, thread::JoinHandle<()>) {
        let (jobs, rx) = mpsc::channel::<Job>();
        let thread = thread::Builder::new()
            .name("tv-store".into())
            .spawn(move || {
                let mut store = store;
                while let Ok(job) = rx.recv() {
                    // A fire-and-forget job has nobody to tell; `call` and
                    // `submit_with` catch their own panics.
                    let _ = run_caught(&mut store, job);
                }
            })
            .expect("can spawn the store thread");
        let handle = StoreHandle {
            jobs,
            #[cfg(test)]
            fault: Default::default(),
        };
        (handle, thread)
    }

    /// Runs `f` on the store thread and waits for its result. A panic in
    /// `f` is [`StoreFailed::Panicked`].
    pub async fn call<R, F>(&self, f: F) -> Result<R, StoreFailed>
    where
        R: Send + 'static,
        F: FnOnce(&mut Store) -> R + Send + 'static,
    {
        let (tx, rx) = oneshot::channel();
        let f = self.armed(f);
        self.jobs
            .send(Box::new(move |store| {
                let _ = tx.send(run_caught(store, f));
            }))
            .map_err(|_| StoreFailed::Gone)?;
        rx.await.map_err(|_| StoreFailed::Gone)?
    }

    /// Runs `f` on the store thread and hands its result, or the panic it
    /// ended with, to `done`, on the store thread, before the next job
    /// starts. Nothing is called if the store thread is gone (it is logged).
    pub fn submit_with<R, F, D>(&self, f: F, done: D)
    where
        F: FnOnce(&mut Store) -> R + Send + 'static,
        D: FnOnce(Result<R, StoreFailed>) + Send + 'static,
    {
        let f = self.armed(f);
        self.submit(move |store| done(run_caught(store, f)));
    }

    /// Queues `f` on the store thread without waiting.
    pub fn submit<F>(&self, f: F)
    where
        F: FnOnce(&mut Store) + Send + 'static,
    {
        if self.jobs.send(Box::new(f)).is_err() {
            tracing::error!("store thread is gone; a write was lost");
        }
    }

    /// Makes the next job given to [`StoreHandle::call`] or
    /// [`StoreHandle::submit_with`] panic on the store thread instead of
    /// running.
    #[cfg(test)]
    pub(crate) fn panic_next(&self) {
        *self.fault.lock().unwrap() = true;
    }

    #[cfg(test)]
    fn armed<R, F>(&self, f: F) -> impl FnOnce(&mut Store) -> R + Send + 'static
    where
        F: FnOnce(&mut Store) -> R + Send + 'static,
    {
        let panic = std::mem::take(&mut *self.fault.lock().unwrap());
        move |store: &mut Store| {
            if panic {
                panic!("injected store fault");
            }
            f(store)
        }
    }

    #[cfg(not(test))]
    fn armed<R, F>(&self, f: F) -> F
    where
        F: FnOnce(&mut Store) -> R + Send + 'static,
    {
        f
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn a_panicking_job_is_reported_and_the_thread_goes_on() {
        let (store, _thread) = StoreHandle::spawn(Store::open_in_memory().unwrap());
        // A fire-and-forget job that panics does not stop the thread.
        store.submit(|_| panic!("boom"));
        // A call that panics reports it.
        let failed = store.call(|_| -> u32 { panic!("bang") }).await;
        assert!(matches!(&failed, Err(StoreFailed::Panicked(m)) if m == "bang"), "{failed:?}");
        // So does a submitted job with a reply.
        let (tx, rx) = oneshot::channel();
        store.panic_next();
        store.submit_with(|_| 1, move |r| tx.send(r.map_err(|e| e.to_string())).unwrap());
        assert_eq!(rx.await.unwrap(), Err("the store job failed: injected store fault".into()));
        // The fault fires once; later jobs run.
        assert_eq!(
            store.call(|s| s.load_world().map(|w| w.next_entity_id)).await.unwrap().unwrap(),
            1
        );
        let (tx, rx) = oneshot::channel();
        store.submit_with(|_| 2, move |r| tx.send(r.unwrap()).unwrap());
        assert_eq!(rx.await.unwrap(), 2);
    }
}
