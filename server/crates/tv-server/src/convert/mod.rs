//! Conversion between protocol messages (`tv_proto::v1`) and world types
//! (`tv_world`).
//!
//! Split by direction: [`inbound`] reads client messages into world commands, [`outbound`]
//! builds server messages from world state and events. Both are re-exported here.

use tv_proto::v1::{self, client_message::Body as C, server_message::Body as S};
use tv_world as w;
use tv_world::{Command, EventKind, WorldConfig, WorldError};

use crate::ratelimit::MessageType;

/// Largest inbound frame accepted, in bytes (SPEC 4.1).
pub const MAX_MESSAGE_BYTES: usize = 64 * 1024;
/// Largest inbound frame that may carry an `AssetPut` (SPEC 21.1): a 512 KiB image, base64 in JSON, and its envelope.
pub const MAX_ASSET_FRAME_BYTES: usize = 2 * 1024 * 1024 + 256 * 1024;
/// How often the world task ticks and sends `AvatarStates`.
pub const TICK_RATE_HZ: u32 = 20;
/// Most objects in one `Snapshot` chunk.
pub const SNAPSHOT_CHUNK: usize = 100;
/// The server's version string, sent in `Welcome` and `/info`.
pub const SERVER_VERSION: &str = env!("CARGO_PKG_VERSION");

/// A refused request: an error code and a message fit to show the sender.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Refusal {
    pub code: v1::ErrorCode,
    pub message: String,
}

impl Refusal {
    pub fn new(code: v1::ErrorCode, message: impl Into<String>) -> Self {
        Refusal { code, message: message.into() }
    }

    pub fn bad_request(message: impl Into<String>) -> Self {
        Refusal::new(v1::ErrorCode::BadRequest, message)
    }

    pub fn invalid(message: impl Into<String>) -> Self {
        Refusal::new(v1::ErrorCode::InvalidArgument, message)
    }

    pub fn internal(message: impl Into<String>) -> Self {
        Refusal::new(v1::ErrorCode::Internal, message)
    }

    fn missing(field: &str) -> Self {
        Refusal::invalid(format!("`{field}` is required"))
    }

    /// The `Error` body that carries this refusal.
    pub fn body(&self) -> S {
        S::Error(v1::Error { code: self.code as i32, message: self.message.clone() })
    }
}

impl std::fmt::Display for Refusal {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{}: {}", self.code.as_str_name(), self.message)
    }
}

/// The protocol code for a world error.
pub fn error_code(error: &WorldError) -> v1::ErrorCode {
    match error {
        WorldError::NotJoined => v1::ErrorCode::BadRequest,
        WorldError::WorldFull => v1::ErrorCode::WorldFull,
        WorldError::PermissionDenied(_) => v1::ErrorCode::PermissionDenied,
        WorldError::NotFound(_) => v1::ErrorCode::NotFound,
        WorldError::InvalidArgument(_) => v1::ErrorCode::InvalidArgument,
        WorldError::OutOfBounds(_) => v1::ErrorCode::OutOfBounds,
        WorldError::LimitExceeded(_) => v1::ErrorCode::LimitExceeded,
        WorldError::ScriptsDisabled => v1::ErrorCode::Script,
    }
}

impl From<&WorldError> for Refusal {
    fn from(error: &WorldError) -> Self {
        Refusal::new(error_code(error), error.to_string())
    }
}

impl From<WorldError> for Refusal {
    fn from(error: WorldError) -> Self {
        Refusal::from(&error)
    }
}

mod inbound;
mod outbound;
#[cfg(test)]
mod tests;

pub use inbound::*;
pub use outbound::*;
