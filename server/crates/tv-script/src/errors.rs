//! Turning Lua and mlua errors into messages fit to show a script's author:
//! no chunk names, no stack traces, no Rust paths, and the line in their
//! source.

use crate::ScriptError;
use crate::shared::CHUNK;

/// Longest error message kept, in characters. A script can raise any string
/// as an error; it is kept with the object and sent to clients.
const MAX_MESSAGE_CHARS: usize = 300;

/// What went wrong in a run.
pub(crate) enum Failure {
    /// The run used up its instruction budget.
    TooLong,
    /// The Lua state hit its memory limit.
    OutOfMemory,
    /// A Lua error: the script fails.
    Error(ScriptError),
}

/// `"script:12: boom"` → `("boom", Some(12))`.
fn split_position(message: &str) -> (String, Option<u32>) {
    let message = message.trim();
    if let Some(rest) = message.strip_prefix(CHUNK).and_then(|r| r.strip_prefix(':'))
        && let Some((digits, text)) = rest.split_once(':')
        && let Ok(line) = digits.parse::<u32>()
    {
        return (text.trim().to_owned(), Some(line));
    }
    (message.to_owned(), None)
}

/// The first line of the user's source named in a traceback.
fn traceback_line(traceback: &str) -> Option<u32> {
    let prefix = format!("{CHUNK}:");
    traceback.lines().find_map(|line| {
        let rest = line.trim().strip_prefix(prefix.as_str())?;
        rest.split(':').next()?.parse().ok()
    })
}

/// Cuts a Lua message at its stack traceback.
fn strip_traceback(message: &str) -> (&str, Option<&str>) {
    match message.find("\nstack traceback:") {
        Some(at) => (&message[..at], Some(&message[at..])),
        None => (message, None),
    }
}

pub(crate) fn tidy(message: &str, line: Option<u32>) -> ScriptError {
    let mut message = crate::convert::truncate(message.trim(), MAX_MESSAGE_CHARS);
    if message.is_empty() {
        message = "error".to_owned();
    }
    ScriptError { message, line }
}

/// A message and line from a Lua error string, as `pop_error` gives it.
pub(crate) fn from_lua_message(raw: &str) -> ScriptError {
    let (head, traceback) = strip_traceback(raw);
    let (message, line) = split_position(head);
    let line = line.or_else(|| traceback.and_then(traceback_line));
    tidy(&message, line)
}

/// Whether the error is, or was caused by, running out of memory.
pub(crate) fn is_memory(error: &mlua::Error) -> bool {
    match error {
        mlua::Error::MemoryError(_) => true,
        mlua::Error::CallbackError { cause, .. } => is_memory(cause),
        mlua::Error::WithContext { cause, .. } => is_memory(cause),
        _ => false,
    }
}

/// The message of an error as a Lua string error would carry it, for
/// passing an error on through a Rust function that called back into Lua.
pub(crate) fn passthrough(error: &mlua::Error) -> String {
    match error {
        mlua::Error::RuntimeError(message) => strip_traceback(message).0.to_owned(),
        mlua::Error::CallbackError { cause, .. } => passthrough(cause),
        mlua::Error::WithContext { cause, .. } => passthrough(cause),
        other => describe(other),
    }
}

/// A plain description of an error that did not come from Lua code.
fn describe(error: &mlua::Error) -> String {
    match error {
        mlua::Error::RuntimeError(message) => message.clone(),
        mlua::Error::MemoryError(_) => "not enough memory".to_owned(),
        mlua::Error::SyntaxError { message, .. } => message.clone(),
        mlua::Error::CallbackError { cause, .. } => describe(cause),
        mlua::Error::WithContext { cause, .. } => describe(cause),
        // mlua's own errors (stack, conversions) would only come from a bug
        // in the engine; say so without exposing its internals.
        _ => "internal error in the script engine".to_owned(),
    }
}

/// Classifies the error that ended a run.
pub(crate) fn classify(error: &mlua::Error, aborted: bool) -> Failure {
    if aborted {
        return Failure::TooLong;
    }
    if is_memory(error) {
        return Failure::OutOfMemory;
    }
    Failure::Error(script_error(error))
}

/// The error as the author should see it.
pub(crate) fn script_error(error: &mlua::Error) -> ScriptError {
    match error {
        mlua::Error::SyntaxError { message, .. } => from_lua_message(message),
        mlua::Error::RuntimeError(message) => from_lua_message(message),
        mlua::Error::CallbackError { traceback, cause } => {
            let mut inner = script_error(cause);
            if inner.line.is_none() {
                inner.line = traceback_line(traceback);
            }
            inner
        }
        mlua::Error::WithContext { cause, .. } => script_error(cause),
        other => tidy(&describe(other), None),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn position_and_traceback_are_removed() {
        let e = from_lua_message(
            "script:3: attempt to call a nil value (global 'x')\nstack traceback:\n\t[C]: in ?",
        );
        assert_eq!(e.message, "attempt to call a nil value (global 'x')");
        assert_eq!(e.line, Some(3));
    }

    #[test]
    fn the_line_can_come_from_the_traceback() {
        let e = from_lua_message(
            "boom\nstack traceback:\n\t[C]: in function 'error'\n\tscript:7: in function 'on_touch'",
        );
        assert_eq!(e.message, "boom");
        assert_eq!(e.line, Some(7));
    }

    #[test]
    fn long_messages_are_cut() {
        let e = from_lua_message(&"x".repeat(10_000));
        assert_eq!(e.message.chars().count(), MAX_MESSAGE_CHARS);
    }
}
