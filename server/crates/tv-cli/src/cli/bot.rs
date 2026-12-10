//! `bot`: the scripted bots.

use std::io::Write;

use clap::{Subcommand, ValueEnum};
use tv_proto::v1::MoveMode;

use super::{
    Failure, Global,
    common::{join, secs},
};
use crate::bots;

#[derive(ValueEnum, Clone, Copy, Debug, PartialEq, Eq)]
pub enum Speed {
    Walk,
    Run,
    Fly,
}

impl From<Speed> for MoveMode {
    fn from(s: Speed) -> Self {
        match s {
            Speed::Walk => MoveMode::Walk,
            Speed::Run => MoveMode::Run,
            Speed::Fly => MoveMode::Fly,
        }
    }
}

#[derive(Subcommand, Debug, Clone)]
pub enum BotCommand {
    /// Stream AvatarState at 10 Hz around a circle centred on the spawn point.
    Circle {
        /// Circle radius in metres.
        #[arg(long, default_value_t = 5.0)]
        radius: f32,
        #[arg(long, value_enum, default_value_t = Speed::Walk)]
        speed: Speed,
        /// Stop after this many seconds (default: run until Ctrl-C).
        #[arg(long, value_name = "SECONDS")]
        duration: Option<f64>,
    },
    /// Walk to random points within 20 m of spawn, pausing and chatting.
    Wander {
        #[arg(long, value_name = "SECONDS")]
        duration: Option<f64>,
        /// Use server-side MoveTo instead of streaming AvatarState.
        #[arg(long)]
        moveto: bool,
    },
}

pub(super) async fn bot(g: &Global, bot: &BotCommand, out: &mut dyn Write) -> Result<(), Failure> {
    match bot {
        BotCommand::Circle { radius, speed, duration } => {
            if !(radius.is_finite() && *radius >= 0.5) {
                return Err(Failure::Failed("--radius must be at least 0.5".into()));
            }
            let client = join(g).await?;
            bots::circle(client, *radius, (*speed).into(), secs(*duration)?, out).await
        }
        BotCommand::Wander { duration, moveto } => {
            let client = join(g).await?;
            bots::wander(client, secs(*duration)?, *moveto, out).await
        }
    }
}
