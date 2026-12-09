//! Owner-only admin commands that need the store to say whether the target user exists.

use super::*;

/// An owner's `Ban`, `Unban` or `SetRole` after the store said whether the
/// target user exists.
pub(super) struct CheckedAdmin {
    avatar: EntityId,
    seq: u32,
    command: Command,
    /// `Ok(true)` if the user exists; `Err` if the store could not tell.
    exists: Result<bool, String>,
}

/// The target of an admin command that must name a known user.
pub(super) fn stored_target(command: &Command) -> Option<&UserId> {
    match command {
        Command::Ban { user_id, .. }
        | Command::Unban { user_id }
        | Command::SetRole { user_id, .. } => Some(user_id),
        _ => None,
    }
}

impl Hub {
    /// `Ban`, `Unban` and `SetRole` may name users who are not present, so
    /// the world cannot tell a typo from an absent user. Check the actor's
    /// role here first, then ask the store (off the world task) whether the
    /// user exists, and only then apply the command.
    pub(super) fn check_admin(&mut self, avatar: EntityId, seq: u32, command: Command) {
        let is_owner = self.world.avatar(avatar).is_some_and(|a| a.role == Role::Owner);
        if !is_owner {
            let refusal = Refusal::from(WorldError::PermissionDenied(
                "only world owners may do this".to_owned(),
            ));
            self.refuse(avatar, seq, refusal);
            return;
        }
        let user = stored_target(&command).expect("checked by the caller").clone();
        let checked = self.checked_tx.clone();
        self.store.submit(move |s| {
            let exists = s.user(&user).map(|u| u.is_some()).map_err(|e| e.to_string());
            let _ = checked.send(CheckedAdmin { avatar, seq, command, exists });
        });
    }

    pub(super) fn checked_admin(&mut self, checked: CheckedAdmin) {
        let CheckedAdmin { avatar, seq, command, exists } = checked;
        if !self.fanout.contains(avatar) {
            return;
        }
        match exists {
            Ok(true) => self.apply(avatar, seq, command),
            Ok(false) => {
                let user = stored_target(&command).expect("an admin command");
                let refusal =
                    Refusal::from(WorldError::NotFound(format!("no user {user} in this world")));
                self.refuse(avatar, seq, refusal);
            }
            Err(e) => {
                tracing::error!("cannot look up a user: {e}");
                self.refuse(avatar, seq, Refusal::internal("cannot read the user database"));
            }
        }
    }
}
