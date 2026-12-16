//! The Tinyverse server as a library for the Android server app.
//!
//! [`host::Host`] is a plain Rust API with no JNI types: one object that owns
//! a Tokio runtime and runs one world at a time. [`jni`] is a thin layer over
//! it for the Java class `net.tinyverse.server.NativeServer`. The plain API is
//! what the tests (on Linux) exercise.
//!
//! The network rule (SPEC_ANDROID_SERVER section 4) is kept here as defence in
//! depth: the server always runs with `Tuning::local_only`, the first
//! listener is `127.0.0.1` without TLS, and [`host::Host::set_listeners`]
//! accepts nothing but private and shared (100.64/10) IPv4 addresses.

#![deny(unsafe_code)]

pub mod host;
#[allow(unsafe_code)]
mod jni;
pub mod logs;

pub use host::{Error, Host};
