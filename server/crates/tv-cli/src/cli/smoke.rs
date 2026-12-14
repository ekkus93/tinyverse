//! `smoke`: the end-to-end check of a running server.

use std::{io::Write, path::PathBuf};

use clap::Args;

use super::{EXIT_CONNECT, EXIT_OK, Failure, Global};

#[derive(Args, Debug, Clone)]
pub struct SmokeArgs {
    /// Token of a world owner, to also check set-role and kick.
    #[arg(long, value_name = "PATH")]
    pub owner_token_file: Option<PathBuf>,
    /// An invite link (`wss://host:port/ws#sha256=<hex>&invite=<code>`) for
    /// the `invite` check, which redeems it, rejoins with the session token
    /// and expects the same invite to be refused. Each link works once, so
    /// make a fresh one per run. Without it, or with an invite in --url, the
    /// check is skipped.
    #[arg(long, value_name = "LINK")]
    pub invite_url: Option<String>,
    /// Skip a check by name; repeatable. Names are listed in the output.
    #[arg(long, value_name = "NAME")]
    pub skip: Vec<String>,
    /// Seconds to wait for each expected message.
    #[arg(long, default_value_t = 5.0)]
    pub timeout: f64,
}

pub(super) async fn smoke(g: &Global, a: &SmokeArgs, out: &mut dyn Write) -> Result<(), Failure> {
    let opts = crate::smoke::SmokeOptions::from_cli(g, a)?;
    let report = crate::smoke::run(opts, out).await;
    match report.exit_code() {
        EXIT_OK => Ok(()),
        EXIT_CONNECT => Err(Failure::Connect("smoke: could not join".into())),
        _ => Err(Failure::Failed(format!("smoke: {} check(s) failed", report.failures()))),
    }
}
