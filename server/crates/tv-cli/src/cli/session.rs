//! The commands that talk: `connect`, `say` and `look`.

use std::io::Write;

use tokio::io::AsyncBufReadExt;
use tv_proto::v1::{
    Chat, ChatChannel, ChatHistoryRequest, MoveTo, ObjectCreate, ObjectDelete, ObjectTouch,
    ObjectUpdate, Observe, ScriptGet, ScriptSet, Sit, Stand, Stop, client_message::Body as CBody,
    server_message::Body as SBody,
};

use super::{
    Failure, Global, REPLY_TIMEOUT,
    common::{emit, join},
};
use crate::{
    client::{Client, ClientError},
    format::{Roster, describe, observation_lines},
    repl::{HELP, Line, parse_line},
};

/// Prints the join summary shared by the interactive commands.
fn print_join(client: &Client, out: &mut dyn Write) {
    let w = client.welcome();
    let world = w.world.clone().unwrap_or_default();
    emit(
        out,
        format!(
            "joined '{}' as avatar {} (user {}, role {}); {} other avatars, {} objects, {} chat lines",
            world.name,
            w.avatar_id,
            w.user_id,
            crate::parse::role_name(w.role),
            client.snapshot().avatars.len(),
            client.snapshot().objects.len(),
            client.history().len()
        ),
    );
}

pub(super) async fn connect(
    g: &Global,
    raw: bool,
    stay: bool,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    let stdin = tokio::io::BufReader::new(tokio::io::stdin());
    connect_session(g, raw, stay, stdin, out).await
}

/// `connect` with its command input taken from `input` instead of stdin.
/// The session ends on `/quit`, at the end of input, on Ctrl-C, or (as a
/// failure) when the server closes the connection. With `stay`, the end of
/// input only stops reading commands and the session goes on printing events.
pub async fn connect_session<R>(
    g: &Global,
    raw: bool,
    stay: bool,
    input: R,
    out: &mut dyn Write,
) -> Result<(), Failure>
where
    R: tokio::io::AsyncBufRead + Unpin,
{
    let mut client = join(g).await?;
    let mut roster = Roster::from_client(&client);
    if raw {
        let w = serde_json::to_string(client.welcome()).unwrap_or_default();
        emit(out, format!("{{\"welcome\":{w}}}"));
    } else {
        print_join(&client, out);
        for e in client.history() {
            emit(out, format!("  {}", crate::format::chat_line(e)));
        }
    }

    let mut stdin = Some(input.lines());
    let ctrl_c = tokio::signal::ctrl_c();
    tokio::pin!(ctrl_c);
    let result = loop {
        tokio::select! {
            m = client.recv() => match m {
                Ok(m) => {
                    roster.apply(&m);
                    if raw {
                        emit(out, serde_json::to_string(&m).unwrap_or_default());
                    } else {
                        for line in describe(&m, &roster) {
                            emit(out, line);
                        }
                    }
                    roster.forget_left(&m);
                }
                Err(e) => break Err(Failure::Failed(e.to_string())),
            },
            line = async { stdin.as_mut().expect("guarded").next_line().await }, if stdin.is_some() => {
                match line {
                    Ok(Some(l)) => match parse_line(&l) {
                        Ok(Line::Quit) => break Ok(()),
                        Ok(cmd) => {
                            for line in run_line(&mut client, &roster, cmd)? {
                                emit(out, line);
                            }
                        }
                        Err(e) => emit(out, e),
                    },
                    // stdin closed: leave, as /quit does, unless asked to stay
                    // and keep printing events.
                    _ if stay => stdin = None,
                    _ => break Ok(()),
                }
            }
            _ = &mut ctrl_c => break Ok(()),
        }
    };
    if result.is_ok() {
        client.close().await;
    }
    result
}

/// Carries out one stdin command; returns lines to print locally.
fn run_line(client: &mut Client, roster: &Roster, line: Line) -> Result<Vec<String>, Failure> {
    let body = match line {
        Line::Empty | Line::Quit => return Ok(vec![]),
        Line::Help => return Ok(vec![HELP.to_string()]),
        Line::Who => return Ok(roster.who()),
        Line::WorldChat(text) => CBody::Chat(Chat { channel: ChatChannel::World as i32, text }),
        Line::LocalChat(text) => CBody::Chat(Chat { channel: ChatChannel::Local as i32, text }),
        Line::MoveTo { target, mode } => {
            CBody::MoveTo(MoveTo { target: Some(target), mode: mode as i32 })
        }
        Line::Stop => CBody::Stop(Stop {}),
        Line::Look { radius } => CBody::Observe(Observe { radius }),
        Line::Create(spec) => CBody::ObjectCreate(ObjectCreate { spec: Some(spec) }),
        Line::Move { id, position } => {
            CBody::ObjectUpdate(ObjectUpdate { id, position: Some(position), ..Default::default() })
        }
        Line::Recolor { id, color } => {
            CBody::ObjectUpdate(ObjectUpdate { id, color: Some(color), ..Default::default() })
        }
        Line::Delete { id } => CBody::ObjectDelete(ObjectDelete { id }),
        Line::Text { id, text } => {
            CBody::ObjectUpdate(ObjectUpdate { id, text: Some(text), ..Default::default() })
        }
        Line::Touch { id } => CBody::ObjectTouch(ObjectTouch { member: 0, object_id: id }),
        Line::Sit { id } => CBody::Sit(Sit { object_id: id }),
        Line::Stand => CBody::Stand(Stand {}),
        Line::ScriptGet { id } => CBody::ScriptGet(ScriptGet { object_id: id }),
        Line::ScriptSet { id, path } => match std::fs::read_to_string(&path) {
            Ok(source) if source.is_empty() => {
                return Ok(vec![format!(
                    "{path} is empty; use /script {id} remove to remove a script"
                )]);
            }
            Ok(source) => CBody::ScriptSet(ScriptSet { object_id: id, source }),
            Err(e) => return Ok(vec![format!("cannot read {path}: {e}")]),
        },
        Line::ScriptRemove { id } => {
            CBody::ScriptSet(ScriptSet { object_id: id, source: String::new() })
        }
        Line::History => CBody::ChatHistoryRequest(ChatHistoryRequest { since_ms: 0, limit: 0 }),
    };
    client.send(body)?;
    Ok(vec![])
}

pub(super) async fn say(
    g: &Global,
    text: &str,
    local: bool,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let channel = if local { ChatChannel::Local } else { ChatChannel::World };
    let seq = client.send(CBody::Chat(Chat { channel: channel as i32, text: text.to_string() }))?;
    let me = client.avatar_id();
    let echo = client
        .wait_for(REPLY_TIMEOUT, "the echo of our chat", |m| match &m.body {
            Some(SBody::Error(_)) => m.reply_to == seq,
            Some(SBody::ChatMessage(c)) => {
                m.reply_to == seq
                    || c.entry.as_ref().is_some_and(|e| e.sender_avatar_id == me && e.text == text)
            }
            _ => false,
        })
        .await?;
    let result = match &echo.body {
        Some(SBody::ChatMessage(c)) => {
            emit(out, crate::format::chat_line(&c.entry.clone().unwrap_or_default()));
            Ok(())
        }
        Some(SBody::Error(e)) => Err(Failure::Failed(
            ClientError::Server { code: e.code, message: e.message.clone() }.to_string(),
        )),
        _ => unreachable!("filtered above"),
    };
    client.close().await;
    result
}

pub(super) async fn look(g: &Global, radius: f32, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply = client.request(CBody::Observe(Observe { radius }), REPLY_TIMEOUT).await;
    let result = match reply {
        Ok(m) => match &m.body {
            Some(SBody::Observation(o)) => {
                for l in observation_lines(o) {
                    emit(out, l);
                }
                Ok(())
            }
            other => Err(Failure::Failed(format!(
                "expected Observation, got {}",
                crate::client::body_name(other)
            ))),
        },
        Err(e) => Err(e.into()),
    };
    client.close().await;
    result
}
