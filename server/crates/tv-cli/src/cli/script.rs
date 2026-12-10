//! `script`: read, set or remove the Lua script of an object.

use std::{io::Write, path::PathBuf};

use clap::Subcommand;
use tv_proto::v1::{
    ScriptGet, ScriptInfo, ScriptSet, ScriptState, client_message::Body as CBody,
    server_message::Body as SBody,
};

use super::{Failure, Global, REPLY_TIMEOUT, common::join, emit};
use crate::format::{error_context, script_status};

#[derive(Subcommand, Debug, Clone)]
pub enum ScriptCommand {
    /// Print the object's script to stdout, exactly as stored, so that
    /// `script get 7 > door.lua` saves it. Its state (running, failed with
    /// the error and line, none, disabled) goes to stderr.
    Get {
        /// Object id.
        id: u64,
    },
    /// Give the object a script from a file (`-` reads stdin), replacing any
    /// it had, and print what became of it. A script that does not compile is
    /// still stored; then the error and its line are printed and the exit
    /// status is 1. An empty file removes the script.
    Set {
        /// Object id.
        id: u64,
        /// Lua 5.4 source file, or `-` for stdin.
        file: PathBuf,
    },
    /// Remove the object's script (what it stored goes with it).
    Remove {
        /// Object id.
        id: u64,
    },
}

/// The source to save: a file, or stdin for `-`.
fn read_source(path: &std::path::Path) -> Result<String, Failure> {
    let read = if path.as_os_str() == "-" {
        std::io::read_to_string(std::io::stdin())
    } else {
        std::fs::read_to_string(path)
    };
    read.map_err(|e| Failure::Failed(format!("cannot read {}: {e}", path.display())))
}

async fn script_request(g: &Global, body: CBody) -> Result<ScriptInfo, Failure> {
    let mut client = join(g).await?;
    let reply = client.request(body, REPLY_TIMEOUT).await;
    client.close().await;
    match reply?.body {
        Some(SBody::ScriptInfo(info)) => Ok(info),
        other => Err(Failure::Failed(format!(
            "expected ScriptInfo, got {}",
            crate::client::body_name(&other)
        ))),
    }
}

/// `script get`: the source, unchanged, to `out`; the state to `err`.
async fn script_get(
    g: &Global,
    id: u64,
    out: &mut dyn Write,
    err: &mut dyn Write,
) -> Result<(), Failure> {
    let info = script_request(g, CBody::ScriptGet(ScriptGet { object_id: id })).await?;
    let _ = out.write_all(info.source.as_bytes());
    let _ = out.flush();
    emit(err, script_status(&info));
    if let Some(context) = error_context(&info) {
        emit(err, context);
    }
    Ok(())
}

/// `script set` and `script remove` (an empty source): prints the state, and
/// fails when the script was stored but is not running.
async fn script_set(
    g: &Global,
    id: u64,
    source: String,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    let removing = source.is_empty();
    let info = script_request(g, CBody::ScriptSet(ScriptSet { object_id: id, source })).await?;
    match ScriptState::try_from(info.state) {
        Ok(ScriptState::None) if removing => {
            emit(out, format!("removed the script of object {id}"));
            Ok(())
        }
        Ok(ScriptState::Running) => {
            emit(out, script_status(&info));
            Ok(())
        }
        _ => {
            emit(out, script_status(&info));
            if let Some(context) = error_context(&info) {
                emit(out, context);
            }
            Err(Failure::Failed(format!(
                "the script of object {id} was stored but is not running; fix it and set it again"
            )))
        }
    }
}

pub(super) async fn script(
    g: &Global,
    script: &ScriptCommand,
    out: &mut dyn Write,
    err: &mut dyn Write,
) -> Result<(), Failure> {
    match script {
        ScriptCommand::Get { id } => script_get(g, *id, out, err).await,
        ScriptCommand::Set { id, file } => {
            let source = read_source(file)?;
            script_set(g, *id, source, out).await
        }
        ScriptCommand::Remove { id } => script_set(g, *id, String::new(), out).await,
    }
}
