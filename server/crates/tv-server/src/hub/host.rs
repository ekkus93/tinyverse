//! Requests from the embedding application ([`crate::admin`]), applied to the
//! running world at once.

use super::*;

/// What the host asks of the world task.
#[derive(Debug)]
pub enum HostMsg {
    /// The users present now.
    Online { reply: oneshot::Sender<BTreeSet<UserId>> },
    /// Changes the role of a present user's avatar and announces it
    /// (`AvatarUpdated`). Does nothing for an absent user; the caller
    /// stores the role.
    SetRole { user: UserId, role: Role, reply: oneshot::Sender<()> },
    /// Disconnects a present user with `Kicked`. The answer says whether
    /// the user was present.
    Kick { user: UserId, reason: String, reply: oneshot::Sender<bool> },
}

impl Hub {
    pub(super) fn host_msg(&mut self, msg: HostMsg) {
        let now = now_ms();
        match msg {
            HostMsg::Online { reply } => {
                let present = self.world.avatars().into_iter().map(|a| a.user_id.clone());
                let _ = reply.send(present.collect());
            }
            HostMsg::SetRole { user, role, reply } => {
                tracing::info!(user = %user, ?role, "role changed by the host application");
                let events = self.world.set_user_role(&user, role, now);
                if !events.is_empty() {
                    self.deliver(events, None);
                }
                let _ = reply.send(());
            }
            HostMsg::Kick { user, reason, reply } => {
                let avatar = self.world.avatar_of_user(&user).map(|a| a.id);
                if let Some(avatar) = avatar {
                    tracing::info!(avatar, user = %user, reason = %crate::session::log_text(&reason), "disconnected by the host application");
                    let kicked = Event::new(Audience::Only(avatar), EventKind::Kicked { reason });
                    self.deliver(vec![kicked], None);
                }
                let _ = reply.send(avatar.is_some());
            }
        }
    }
}
