//! The Tinyverse wire protocol.
//!
//! The schema lives in `proto/tinyverse/v1/` at the repository root and is the
//! single source of truth. This crate holds the Rust types generated from it
//! ([`v1`]), their proto3 JSON mapping, and helpers to turn messages into
//! WebSocket frames and back.
//!
//! One message travels per WebSocket frame. A **binary** frame holds the
//! protobuf encoding; a **text** frame holds the same message as proto3 JSON.
//! Unity clients use binary, agents normally use JSON.
//!
//! ```
//! use tv_proto::{decode, encode, v1, Encoding, Frame};
//!
//! let msg = v1::ClientMessage {
//!     seq: 1,
//!     body: Some(v1::client_message::Body::Ping(v1::Ping { client_time_ms: 42 })),
//! };
//! let frame = encode(&msg, Encoding::Json);
//! assert!(matches!(frame, Frame::Text(_)));
//! assert_eq!(decode::<v1::ClientMessage>(&frame).unwrap(), msg);
//! ```

use prost::Message;
use serde::{Serialize, de::DeserializeOwned};

/// Generated types for package `tinyverse.v1`.
#[allow(clippy::all, missing_docs)]
pub mod v1 {
    include!(concat!(env!("OUT_DIR"), "/tinyverse.v1.rs"));
    include!(concat!(env!("OUT_DIR"), "/tinyverse.v1.serde.rs"));
}

/// The protocol version this crate implements, sent in `Hello` and `Welcome`.
pub const PROTOCOL_VERSION: u32 = 1;

/// The TCP port a server listens on unless told otherwise.
pub const DEFAULT_PORT: u16 = 7878;

/// The HTTP path of the WebSocket endpoint.
pub const WS_PATH: &str = "/ws";

/// How a message is written into a WebSocket frame.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Encoding {
    /// Protobuf in a binary frame.
    Binary,
    /// proto3 JSON in a text frame.
    Json,
}

/// The payload of one WebSocket data frame.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Frame {
    /// A binary frame holding a protobuf-encoded message.
    Binary(Vec<u8>),
    /// A text frame holding a proto3 JSON message.
    Text(String),
}

impl Frame {
    /// The encoding this frame uses.
    pub fn encoding(&self) -> Encoding {
        match self {
            Frame::Binary(_) => Encoding::Binary,
            Frame::Text(_) => Encoding::Json,
        }
    }

    /// The size of the payload in bytes.
    pub fn len(&self) -> usize {
        match self {
            Frame::Binary(bytes) => bytes.len(),
            Frame::Text(text) => text.len(),
        }
    }

    /// Whether the payload is empty.
    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }
}

/// A frame that could not be turned into a message.
#[derive(Debug, thiserror::Error)]
pub enum DecodeError {
    /// The binary frame is not a valid protobuf encoding of the message.
    #[error("invalid protobuf: {0}")]
    Binary(#[from] prost::DecodeError),
    /// The text frame is not valid proto3 JSON for the message. The inner
    /// error names the offending field and position, so it is fit to show to
    /// whoever wrote the JSON.
    #[error("invalid JSON: {0}")]
    Json(#[from] serde_json::Error),
}

/// Writes a message into a frame using the given encoding.
pub fn encode<M>(message: &M, encoding: Encoding) -> Frame
where
    M: Message + Serialize,
{
    match encoding {
        Encoding::Binary => Frame::Binary(message.encode_to_vec()),
        Encoding::Json => Frame::Text(
            serde_json::to_string(message).expect("protocol messages always serialise to JSON"),
        ),
    }
}

/// Reads a message from a frame. The encoding is taken from the frame type.
pub fn decode<M>(frame: &Frame) -> Result<M, DecodeError>
where
    M: Message + Default + DeserializeOwned,
{
    match frame {
        Frame::Binary(bytes) => Ok(M::decode(bytes.as_slice())?),
        Frame::Text(text) => Ok(serde_json::from_str(text)?),
    }
}

#[cfg(test)]
mod tests;
