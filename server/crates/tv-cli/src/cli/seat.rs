//! `sit` and `stand`.

use std::{io::Write, time::Duration};

use tv_proto::v1::{Sit, Stand, client_message::Body as CBody, server_message::Body as SBody};

use super::{
    Failure, Global, REPLY_TIMEOUT,
    common::{emit, join},
};
use crate::client::Client;

pub(super) async fn sit(
    g: &Global,
    id: u64,
    hold: f64,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    if !(hold.is_finite() && hold >= 0.0) {
        return Err(Failure::Failed("--hold must be a number of seconds, 0 or more".into()));
    }
    let hold = Duration::from_secs_f64(hold);
    let mut client = join(g).await?;
    let result = sit_on(&mut client, id, hold, out).await;
    client.close().await;
    result
}

/// Sits, waits for the server to place the avatar and prints where it is.
async fn sit_on(
    client: &mut Client,
    id: u64,
    hold: Duration,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    let reply = client.request(CBody::Sit(Sit { object_id: id }), REPLY_TIMEOUT).await?;
    if !matches!(reply.body, Some(SBody::Ack(_))) {
        return Err(Failure::Failed(format!(
            "expected Ack, got {}",
            crate::client::body_name(&reply.body)
        )));
    }
    let me = client.avatar_id();
    let placed = client
        .wait_for(REPLY_TIMEOUT, "the seated avatar state", |m| {
            seated_state(m, me).is_some_and(|t| t.seated_on == id)
        })
        .await?;
    let t = seated_state(&placed, me).unwrap_or_default();
    emit(
        out,
        format!(
            "sitting on object {id} at {} facing yaw {:.0}",
            crate::format::vec(&t.position),
            t.yaw
        ),
    );
    if !hold.is_zero() {
        tokio::time::sleep(hold).await;
    }
    Ok(())
}

/// The transform of `avatar` in an `AvatarStates` message, if it holds one.
fn seated_state(
    m: &tv_proto::v1::ServerMessage,
    avatar: u64,
) -> Option<tv_proto::v1::AvatarTransform> {
    match &m.body {
        Some(SBody::AvatarStates(s)) => {
            s.states.iter().find(|e| e.avatar_id == avatar).and_then(|e| e.transform.clone())
        }
        _ => None,
    }
}

pub(super) async fn stand(g: &Global, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply = client.request(CBody::Stand(Stand {}), REPLY_TIMEOUT).await;
    client.close().await;
    match reply?.body {
        Some(SBody::Ack(_)) => {
            emit(out, "standing");
            Ok(())
        }
        other => {
            Err(Failure::Failed(format!("expected Ack, got {}", crate::client::body_name(&other))))
        }
    }
}
