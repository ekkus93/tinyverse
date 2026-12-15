//! Recent log lines for the app's log screen: a ring buffer fed by a
//! `tracing` subscriber that is installed once per process.

use std::collections::VecDeque;
use std::io;
use std::sync::{Mutex, MutexGuard, Once, OnceLock};

use tracing_subscriber::EnvFilter;
use tracing_subscriber::fmt::MakeWriter;

/// Lines kept.
pub const CAPACITY: usize = 1000;
/// A line longer than this is cut (a log line must not eat the memory).
const MAX_LINE: usize = 2000;

/// The last [`CAPACITY`] lines, each with a sequence number starting at 1.
#[derive(Default)]
pub struct Ring {
    lines: VecDeque<(u64, String)>,
    next: u64,
}

impl Ring {
    fn push(&mut self, mut line: String) {
        if line.len() > MAX_LINE {
            let mut cut = MAX_LINE;
            while !line.is_char_boundary(cut) {
                cut -= 1;
            }
            line.truncate(cut);
            line.push('…');
        }
        self.next += 1;
        if self.lines.len() == CAPACITY {
            self.lines.pop_front();
        }
        self.lines.push_back((self.next, line));
    }
}

fn ring() -> MutexGuard<'static, Ring> {
    static RING: OnceLock<Mutex<Ring>> = OnceLock::new();
    RING.get_or_init(|| Mutex::new(Ring { lines: VecDeque::new(), next: 0 }))
        .lock()
        .unwrap_or_else(|e| e.into_inner())
}

/// The lines with a sequence number of `since` or more, and the number to
/// pass next time. Ask with `since = 0` for everything kept; a caller that
/// is behind by more than [`CAPACITY`] lines simply misses the oldest.
pub fn lines_since(since: u64) -> (Vec<(u64, String)>, u64) {
    let ring = ring();
    let lines = ring.lines.iter().filter(|(seq, _)| *seq >= since).cloned().collect();
    (lines, ring.next + 1)
}

/// Collects one event's bytes and makes ring lines of them when dropped.
struct EventWriter(Vec<u8>);

impl io::Write for EventWriter {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        self.0.extend_from_slice(buf);
        Ok(buf.len())
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

impl Drop for EventWriter {
    fn drop(&mut self) {
        let text = String::from_utf8_lossy(&self.0);
        let mut ring = ring();
        for line in text.lines().filter(|l| !l.trim().is_empty()) {
            ring.push(line.to_owned());
        }
    }
}

struct RingWriter;

impl<'a> MakeWriter<'a> for RingWriter {
    type Writer = EventWriter;
    fn make_writer(&'a self) -> EventWriter {
        EventWriter(Vec::new())
    }
}

/// Installs the subscriber, once. `RUST_LOG` is honoured if set; the default
/// is `info`. If the process already has a global subscriber (a test
/// harness), the ring stays empty and nothing else changes.
pub fn install() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        // The Unity client's TLS stack sends an IP address as SNI, which
        // rustls logs on every connection; not worth a line.
        let filter = EnvFilter::try_from_default_env()
            .unwrap_or_else(|_| EnvFilter::new("info,rustls::msgs::handshake=error"));
        let _ = tracing_subscriber::fmt()
            .with_env_filter(filter)
            .with_writer(RingWriter)
            .with_ansi(false)
            .log_internal_errors(false)
            .try_init();
    });
}
