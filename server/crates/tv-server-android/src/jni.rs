//! The JNI layer for the Java class `net.tinyverse.server.NativeServer`.
//!
//! Every method is static. Strings go in and out as Java strings, structured
//! results are JSON strings, and an error is a thrown
//! `java.lang.IllegalStateException` with the message (the method then returns
//! null, 0 or nothing). A panic is caught and thrown the same way: nothing
//! unwinds across the FFI boundary.
//!
//! The Java side:
//!
//! ```java
//! package net.tinyverse.server;
//! public final class NativeServer {
//!     static { System.loadLibrary("tv_server_android"); }
//!     public static native void init(String worldsDir);
//!     public static native String templates();             // JSON [{name,title,description}]
//!     public static native String createWorld(String name, String template, String passwordOrNull); // JSON WorldInfo
//!     public static native void deleteWorld(String name);
//!     public static native String listWorlds();            // JSON [{name,dir,template,has_password}]
//!     public static native void setPassword(String world, String passwordOrNull);
//!     public static native void start(String world, int port);
//!     public static native void stop();
//!     public static native void setListeners(String addressesJson); // JSON ["192.168.1.5", ...]
//!     public static native String status();                // JSON Status
//!     public static native String users();                 // JSON [{id,name,role,banned,ban_reason,online}]
//!     public static native void setRole(String user, String role);
//!     public static native void kick(String user);
//!     public static native void ban(String user, String reason);
//!     public static native void unban(String user);
//!     public static native String logLines(long since);    // JSON {lines:[{seq,line}], next}
//! }
//! ```

use std::net::IpAddr;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::Path;
use std::sync::OnceLock;

use jni::JNIEnv;
use jni::objects::{JClass, JString};
use jni::sys::{jint, jlong, jstring};
use serde::Serialize;

use crate::host::Host;

fn host() -> &'static Host {
    static HOST: OnceLock<Host> = OnceLock::new();
    HOST.get_or_init(Host::new)
}

/// Runs `f`; on an error or a panic throws it as an `IllegalStateException`
/// and returns `fallback`.
fn guard<T>(env: &mut JNIEnv, fallback: T, f: impl FnOnce(&mut JNIEnv) -> Result<T, String>) -> T {
    let result = catch_unwind(AssertUnwindSafe(|| f(env)));
    let message = match result {
        Ok(Ok(value)) => return value,
        Ok(Err(message)) => message,
        Err(panic) => {
            let what = panic
                .downcast_ref::<&str>()
                .map(|s| (*s).to_owned())
                .or_else(|| panic.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "unknown".to_owned());
            format!("internal error in the server library: {what}")
        }
    };
    // If an exception is already pending this fails, which is fine: the
    // pending one is thrown.
    let _ = env.throw_new("java/lang/IllegalStateException", message);
    fallback
}

fn string(env: &mut JNIEnv, s: &JString) -> Result<String, String> {
    if s.as_raw().is_null() {
        return Err("a required string argument is null".to_owned());
    }
    env.get_string(s).map(String::from).map_err(|e| e.to_string())
}

fn opt_string(env: &mut JNIEnv, s: &JString) -> Result<Option<String>, String> {
    if s.as_raw().is_null() { Ok(None) } else { string(env, s).map(Some) }
}

fn json(env: &mut JNIEnv, value: &impl Serialize) -> Result<jstring, String> {
    let text = serde_json::to_string(value).map_err(|e| e.to_string())?;
    env.new_string(text).map(JString::into_raw).map_err(|e| e.to_string())
}

fn null() -> jstring {
    std::ptr::null_mut()
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_init(
    mut env: JNIEnv,
    _class: JClass,
    worlds_dir: JString,
) {
    guard(&mut env, (), |env| {
        let dir = string(env, &worlds_dir)?;
        host().init(Path::new(&dir)).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_templates(
    mut env: JNIEnv,
    _class: JClass,
) -> jstring {
    guard(&mut env, null(), |env| {
        let list = host().templates().map_err(|e| e.to_string())?;
        json(env, &list)
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_createWorld(
    mut env: JNIEnv,
    _class: JClass,
    name: JString,
    template: JString,
    password: JString,
) -> jstring {
    guard(&mut env, null(), |env| {
        let (name, template) = (string(env, &name)?, string(env, &template)?);
        let password = opt_string(env, &password)?;
        let world = host()
            .create_world(&name, &template, password.as_deref())
            .map_err(|e| e.to_string())?;
        json(env, &world)
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_deleteWorld(
    mut env: JNIEnv,
    _class: JClass,
    name: JString,
) {
    guard(&mut env, (), |env| {
        let name = string(env, &name)?;
        host().delete_world(&name).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_listWorlds(
    mut env: JNIEnv,
    _class: JClass,
) -> jstring {
    guard(&mut env, null(), |env| {
        let list = host().list_worlds().map_err(|e| e.to_string())?;
        json(env, &list)
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_setPassword(
    mut env: JNIEnv,
    _class: JClass,
    world: JString,
    password: JString,
) {
    guard(&mut env, (), |env| {
        let world = string(env, &world)?;
        let password = opt_string(env, &password)?;
        host().set_password(&world, password.as_deref()).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_start(
    mut env: JNIEnv,
    _class: JClass,
    world: JString,
    port: jint,
) {
    guard(&mut env, (), |env| {
        let world = string(env, &world)?;
        let port = u16::try_from(port).map_err(|_| format!("{port} is not a port"))?;
        host().start(&world, port).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_stop(
    mut env: JNIEnv,
    _class: JClass,
) {
    guard(&mut env, (), |_| host().stop().map_err(|e| e.to_string()))
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_setListeners(
    mut env: JNIEnv,
    _class: JClass,
    addresses_json: JString,
) {
    guard(&mut env, (), |env| {
        let text = string(env, &addresses_json)?;
        let strings: Vec<String> = serde_json::from_str(&text)
            .map_err(|e| format!("the addresses must be a JSON array of strings: {e}"))?;
        let addresses = strings
            .iter()
            .map(|s| s.parse::<IpAddr>().map_err(|_| format!("{s:?} is not an IP address")))
            .collect::<Result<Vec<_>, _>>()?;
        host().set_listeners(&addresses).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_status(
    mut env: JNIEnv,
    _class: JClass,
) -> jstring {
    guard(&mut env, null(), |env| json(env, &host().status()))
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_users(
    mut env: JNIEnv,
    _class: JClass,
) -> jstring {
    guard(&mut env, null(), |env| {
        let users = host().users().map_err(|e| e.to_string())?;
        json(env, &users)
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_setRole(
    mut env: JNIEnv,
    _class: JClass,
    user: JString,
    role: JString,
) {
    guard(&mut env, (), |env| {
        let (user, role) = (string(env, &user)?, string(env, &role)?);
        host().set_role(&user, &role).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_kick(
    mut env: JNIEnv,
    _class: JClass,
    user: JString,
) {
    guard(&mut env, (), |env| {
        let user = string(env, &user)?;
        host().kick(&user).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_ban(
    mut env: JNIEnv,
    _class: JClass,
    user: JString,
    reason: JString,
) {
    guard(&mut env, (), |env| {
        let user = string(env, &user)?;
        let reason = opt_string(env, &reason)?.unwrap_or_default();
        host().ban(&user, &reason).map_err(|e| e.to_string())
    })
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_unban(
    mut env: JNIEnv,
    _class: JClass,
    user: JString,
) {
    guard(&mut env, (), |env| {
        let user = string(env, &user)?;
        host().unban(&user).map_err(|e| e.to_string())
    })
}

#[derive(Serialize)]
struct LogLine {
    seq: u64,
    line: String,
}

#[derive(Serialize)]
struct LogLines {
    lines: Vec<LogLine>,
    next: u64,
}

#[unsafe(no_mangle)]
pub extern "system" fn Java_net_tinyverse_server_NativeServer_logLines(
    mut env: JNIEnv,
    _class: JClass,
    since: jlong,
) -> jstring {
    guard(&mut env, null(), |env| {
        let (lines, next) = host().log_lines(u64::try_from(since).unwrap_or(0));
        let lines = lines.into_iter().map(|(seq, line)| LogLine { seq, line }).collect();
        json(env, &LogLines { lines, next })
    })
}
