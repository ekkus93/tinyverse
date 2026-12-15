//! Moderation for the embedding application (the phone app's owner screens).
//!
//! [`HostAdmin`] is the host's side of what a world owner can do in the
//! world and the CLI can do from outside: list users, set a role, kick, ban
//! and unban. Unlike the CLI, which writes `world.db` and waits for the hub's
//! 2 s look at the database, every call is applied to the running world
//! before it returns: the store is written first, then the world task is
//! asked to apply the change, so connected sessions see the same events as
//! after an in-world owner's action (`Kicked`, `AvatarUpdated`).
//!
//! The world's rules are followed, and they have no extra protection for
//! owners: the in-world owner may not ban, kick or demote their own user, but
//! the host has no avatar, so the host may do any of it to anyone. Demoting
//! the last owner leaves the world with no owner to moderate it (the host
//! still can); the application is expected to confirm that with its user.

use tokio::sync::{mpsc, oneshot};
use tv_world::{Role, UserId};

use crate::hub::{HostMsg, ToWorld};
use crate::store::{StoreFailed, StoreHandle};

/// What went wrong with a host-side admin call.
#[derive(Debug, thiserror::Error)]
pub enum AdminError {
    #[error("no user {0} in this world")]
    UnknownUser(UserId),
    #[error("user {0} is not connected")]
    NotConnected(UserId),
    /// Demoting or banning the world's only owner who is not banned would
    /// leave nobody to manage it; make someone else owner first.
    #[error("{0} is this world's only owner; make someone else owner first")]
    LastOwner(UserId),
    #[error("cannot read or write the user database: {0}")]
    Store(String),
    #[error("the server has stopped")]
    Stopped,
}

impl From<StoreFailed> for AdminError {
    fn from(e: StoreFailed) -> Self {
        AdminError::Store(e.to_string())
    }
}

/// A user of the world.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct UserInfo {
    pub id: UserId,
    /// The display name last used.
    pub name: String,
    pub role: Role,
    pub banned: bool,
    /// The reason of the ban, if banned.
    pub ban_reason: Option<String>,
    /// Connected to the world now.
    pub online: bool,
}

/// Whether changing `user` (to a non-owner role, or banned) would leave the
/// world with no owner who is not banned. Read and written in the same store
/// call as the change, so two calls at once cannot both pass.
fn removes_last_owner(s: &tv_store::Store, user: &UserId) -> Result<bool, tv_store::StoreError> {
    let users = s.users()?;
    let active_owner = |u: &tv_store::UserRecord| u.role == Role::Owner && u.banned.is_none();
    let is_active_owner = users.iter().any(|u| &u.id == user && active_owner(u));
    Ok(is_active_owner && users.iter().filter(|u| active_owner(u)).count() == 1)
}

/// The host's moderation calls on a running server; cheap to clone and
/// usable from any thread inside the server's runtime.
#[derive(Clone)]
pub struct HostAdmin {
    hub: mpsc::Sender<ToWorld>,
    store: StoreHandle,
}

const KICK_REASON: &str = "removed by the host";
const BAN_REASON: &str = "banned by the host";

fn reason_or(reason: &str, default: &str) -> String {
    let reason = reason.trim();
    if reason.is_empty() { default.to_owned() } else { reason.to_owned() }
}

impl HostAdmin {
    pub(crate) fn new(hub: mpsc::Sender<ToWorld>, store: StoreHandle) -> Self {
        HostAdmin { hub, store }
    }

    async fn ask<T>(
        &self,
        make: impl FnOnce(oneshot::Sender<T>) -> HostMsg,
    ) -> Result<T, AdminError> {
        let (tx, rx) = oneshot::channel();
        self.hub.send(ToWorld::Host(make(tx))).await.map_err(|_| AdminError::Stopped)?;
        rx.await.map_err(|_| AdminError::Stopped)
    }

    async fn known(&self, user: &UserId) -> Result<(), AdminError> {
        let id = user.clone();
        match self
            .store
            .call(move |s| s.user(&id))
            .await?
            .map_err(|e| AdminError::Store(e.to_string()))?
        {
            Some(_) => Ok(()),
            None => Err(AdminError::UnknownUser(user.clone())),
        }
    }

    /// Every user the world has seen, with whether each is connected now.
    pub async fn users(&self) -> Result<Vec<UserInfo>, AdminError> {
        let records =
            self.store.call(|s| s.users()).await?.map_err(|e| AdminError::Store(e.to_string()))?;
        let online = self.ask(|reply| HostMsg::Online { reply }).await?;
        Ok(records
            .into_iter()
            .map(|u| UserInfo {
                online: online.contains(&u.id),
                banned: u.banned.is_some(),
                ban_reason: u.banned,
                id: u.id,
                name: u.name,
                role: u.role,
            })
            .collect())
    }

    /// Stores a user's role and applies it to their avatar if present, which
    /// announces it to everyone (`AvatarUpdated`). Demoting the only owner who
    /// is not banned is refused with [`AdminError::LastOwner`].
    pub async fn set_role(&self, user: &UserId, role: Role) -> Result<(), AdminError> {
        self.known(user).await?;
        let id = user.clone();
        let changed = self
            .store
            .call(move |s| {
                if role != Role::Owner && removes_last_owner(s, &id)? {
                    return Ok(false);
                }
                s.set_role(&id, role).map(|_| true)
            })
            .await?
            .map_err(|e| AdminError::Store(e.to_string()))?;
        if !changed {
            return Err(AdminError::LastOwner(user.clone()));
        }
        let user = user.clone();
        self.ask(|reply| HostMsg::SetRole { user, role, reply }).await
    }

    /// Disconnects a connected user with `Kicked` (they may rejoin).
    /// [`AdminError::NotConnected`] if they are not there.
    pub async fn kick(&self, user: &UserId, reason: &str) -> Result<(), AdminError> {
        self.known(user).await?;
        let (id, reason) = (user.clone(), reason_or(reason, KICK_REASON));
        if self.ask(|reply| HostMsg::Kick { user: id, reason, reply }).await? {
            Ok(())
        } else {
            Err(AdminError::NotConnected(user.clone()))
        }
    }

    /// Bans a user, connected or not: stored, and a connected user is
    /// disconnected at once with the reason. They cannot rejoin until
    /// [`HostAdmin::unban`]. Banning the only owner who is not banned is
    /// refused with [`AdminError::LastOwner`].
    pub async fn ban(&self, user: &UserId, reason: &str) -> Result<(), AdminError> {
        self.known(user).await?;
        let reason = reason_or(reason, BAN_REASON);
        let (id, stored) = (user.clone(), reason.clone());
        let banned = self
            .store
            .call(move |s| {
                if removes_last_owner(s, &id)? {
                    return Ok(false);
                }
                s.ban(&id, &stored).map(|_| true)
            })
            .await?
            .map_err(|e| AdminError::Store(e.to_string()))?;
        if !banned {
            return Err(AdminError::LastOwner(user.clone()));
        }
        let user = user.clone();
        self.ask(|reply| HostMsg::Kick { user, reason, reply }).await?;
        Ok(())
    }

    /// Lifts a ban. Not being banned is not an error.
    pub async fn unban(&self, user: &UserId) -> Result<(), AdminError> {
        self.known(user).await?;
        let id = user.clone();
        self.store
            .call(move |s| s.unban(&id))
            .await?
            .map_err(|e| AdminError::Store(e.to_string()))?;
        tracing::info!(user = %user, "unbanned by the host application");
        Ok(())
    }
}
