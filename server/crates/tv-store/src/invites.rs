//! Invites (SPEC_INTERNET 3): single-use codes that each create one user.
//!
//! Only the SHA-256 of a code is stored. Redeeming creates the user and
//! spends the invite in one `IMMEDIATE` transaction, and the invite is spent
//! by an `UPDATE` guarded on it still being open, so two redemptions of one
//! code, even from two connections, can never both succeed.

use rand::TryRng;
use rusqlite::{OptionalExtension, TransactionBehavior, params};
use tv_world::{ClientKind, Role, UserId};

use crate::{Store, StoreError, codec, insert_user, token_digest};

/// What an invite code starts with; the server tells an invite from a login
/// token by it.
pub const INVITE_PREFIX: &str = "tvinv_";

/// Bytes of randomness in an invite code.
const INVITE_BYTES: usize = 32;

/// Why an invite operation was refused (or failed). The variants are distinct
/// so the server can log them; the player sees the same message for the
/// refusals of [`Store::redeem_invite`].
#[derive(Debug, thiserror::Error)]
pub enum InviteError {
    #[error(transparent)]
    Store(#[from] StoreError),
    /// Invites are never for the owner role.
    #[error("an invite cannot grant the owner role")]
    OwnerRole,
    /// `expires_ms` is not after `created_ms`.
    #[error("an invite must expire after it is created")]
    BadExpiry,
    /// No such invite code or id.
    #[error("no such invite")]
    NotFound,
    #[error("the invite has expired")]
    Expired,
    #[error("the invite has been revoked")]
    Revoked,
    #[error("the invite has already been redeemed")]
    AlreadyRedeemed,
    /// Only [`Store::revoke_invite`] reports this.
    #[error("the invite has already been revoked")]
    AlreadyRevoked,
}

impl From<rusqlite::Error> for InviteError {
    fn from(error: rusqlite::Error) -> Self {
        InviteError::Store(error.into())
    }
}

/// Where an invite stands.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum InviteState {
    Open,
    Redeemed {
        by: UserId,
        at_ms: i64,
    },
    Revoked {
        at_ms: i64,
    },
    /// Neither redeemed nor revoked, and past its expiry.
    Expired,
}

/// An invite as listed. The code itself is never kept.
#[derive(Clone, Debug, PartialEq)]
pub struct InviteRecord {
    pub id: i64,
    pub note: String,
    pub role: Role,
    pub created_ms: i64,
    pub expires_ms: i64,
    pub state: InviteState,
}

impl Store {
    /// Makes an invite. Returns its id and the code in clear text, which is
    /// never stored and cannot be read again. `role` may not be owner and
    /// `expires_ms` must be after `created_ms`.
    pub fn create_invite(
        &mut self,
        note: &str,
        role: Role,
        created_ms: i64,
        expires_ms: i64,
    ) -> Result<(i64, String), InviteError> {
        if role == Role::Owner {
            return Err(InviteError::OwnerRole);
        }
        if expires_ms <= created_ms {
            return Err(InviteError::BadExpiry);
        }
        let code = new_invite_code();
        self.conn
            .prepare_cached(
                "INSERT INTO invites (code_sha256, note, role, created_ms, expires_ms) \
                 VALUES (?1, ?2, ?3, ?4, ?5)",
            )?
            .execute(params![
                token_digest(&code),
                note,
                codec::role_name(role),
                created_ms,
                expires_ms
            ])?;
        Ok((self.conn.last_insert_rowid(), code))
    }

    /// All invites, oldest first, with their state as of `now_ms`.
    pub fn list_invites(&self, now_ms: i64) -> Result<Vec<InviteRecord>, InviteError> {
        let mut stmt = self.conn.prepare_cached(
            "SELECT id, note, role, created_ms, expires_ms, revoked_ms, redeemed_ms, \
             redeemed_by FROM invites ORDER BY id",
        )?;
        let mut rows = stmt.query([])?;
        let mut invites = Vec::new();
        while let Some(row) = rows.next()? {
            let role_name: String = row.get(2)?;
            let role = codec::parse_role(&role_name).ok_or_else(|| {
                StoreError::Corrupt(format!("invite has unknown role {role_name:?}"))
            })?;
            let expires_ms: i64 = row.get(4)?;
            let revoked_ms: Option<i64> = row.get(5)?;
            let redeemed_ms: Option<i64> = row.get(6)?;
            let redeemed_by: Option<String> = row.get(7)?;
            let state = match (redeemed_ms, redeemed_by, revoked_ms) {
                (Some(at_ms), Some(by), _) => InviteState::Redeemed { by: UserId(by), at_ms },
                (_, _, Some(at_ms)) => InviteState::Revoked { at_ms },
                _ if expires_ms <= now_ms => InviteState::Expired,
                _ => InviteState::Open,
            };
            invites.push(InviteRecord {
                id: row.get(0)?,
                note: row.get(1)?,
                role,
                created_ms: row.get(3)?,
                expires_ms,
                state,
            });
        }
        Ok(invites)
    }

    /// Revokes an invite that has not been redeemed or revoked. An invite
    /// that has expired but was never used may still be revoked.
    pub fn revoke_invite(&mut self, id: i64, now_ms: i64) -> Result<(), InviteError> {
        let tx = self.conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let changed = tx
            .prepare_cached(
                "UPDATE invites SET revoked_ms = ?2 \
                 WHERE id = ?1 AND redeemed_ms IS NULL AND revoked_ms IS NULL",
            )?
            .execute(params![id, now_ms])?;
        if changed == 0 {
            let status: Option<(Option<i64>, Option<i64>)> = tx
                .query_row(
                    "SELECT redeemed_ms, revoked_ms FROM invites WHERE id = ?1",
                    [id],
                    |row| Ok((row.get(0)?, row.get(1)?)),
                )
                .optional()?;
            return Err(match status {
                None => InviteError::NotFound,
                Some((Some(_), _)) => InviteError::AlreadyRedeemed,
                Some((None, _)) => InviteError::AlreadyRevoked,
            });
        }
        tx.commit()?;
        Ok(())
    }

    /// Spends an invite: in one transaction, finds it by `code`, creates the
    /// user with the invite's role (as [`Store::create_user`] does) and marks
    /// the invite redeemed by that user. Returns the user and their login
    /// token in clear text. Any refusal leaves the database unchanged.
    pub fn redeem_invite(
        &mut self,
        code: &str,
        name: &str,
        kind: ClientKind,
        now_ms: i64,
    ) -> Result<(crate::UserRecord, String), InviteError> {
        // IMMEDIATE takes the write lock first, so a second redemption waits
        // here and then sees the invite already spent.
        let tx = self.conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
        #[allow(clippy::type_complexity)]
        let row: Option<(i64, String, i64, Option<i64>, Option<i64>)> = tx
            .query_row(
                "SELECT id, role, expires_ms, revoked_ms, redeemed_ms FROM invites \
                 WHERE code_sha256 = ?1",
                [token_digest(code)],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?, row.get(4)?)),
            )
            .optional()?;
        let Some((id, role_name, expires_ms, revoked_ms, redeemed_ms)) = row else {
            return Err(InviteError::NotFound);
        };
        if redeemed_ms.is_some() {
            return Err(InviteError::AlreadyRedeemed);
        }
        if revoked_ms.is_some() {
            return Err(InviteError::Revoked);
        }
        if expires_ms <= now_ms {
            return Err(InviteError::Expired);
        }
        let role = codec::parse_role(&role_name)
            .filter(|role| *role != Role::Owner)
            .ok_or_else(|| StoreError::Corrupt(format!("invite has bad role {role_name:?}")))?;
        let (user, token) = insert_user(&tx, name, kind, role, now_ms)?;
        let spent = tx
            .prepare_cached(
                "UPDATE invites SET redeemed_ms = ?2, redeemed_by = ?3 \
                 WHERE id = ?1 AND redeemed_ms IS NULL AND revoked_ms IS NULL",
            )?
            .execute(params![id, now_ms, user.id.as_str()])?;
        if spent != 1 {
            // Dropping the transaction rolls the new user back.
            return Err(InviteError::AlreadyRedeemed);
        }
        tx.commit()?;
        Ok((user, token))
    }
}

/// A fresh invite code: [`INVITE_PREFIX`] and 32 random bytes in URL-safe
/// base64 without padding.
fn new_invite_code() -> String {
    let mut bytes = [0u8; INVITE_BYTES];
    // As for login tokens: a guessable code would be worse than stopping.
    rand::rngs::SysRng
        .try_fill_bytes(&mut bytes)
        .expect("the operating system's random number generator failed");
    format!("{INVITE_PREFIX}{}", base64url(&bytes))
}

/// URL-safe base64 (RFC 4648 section 5) without padding.
fn base64url(bytes: &[u8]) -> String {
    const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    let mut out = String::with_capacity(bytes.len().div_ceil(3) * 4);
    for chunk in bytes.chunks(3) {
        let n = chunk.iter().enumerate().fold(0u32, |n, (i, b)| n | u32::from(*b) << (16 - 8 * i));
        let chars = chunk.len() + 1;
        for i in 0..chars {
            out.push(ALPHABET[(n >> (18 - 6 * i) & 63) as usize] as char);
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::base64url;

    #[test]
    fn base64url_matches_rfc_vectors() {
        assert_eq!(base64url(b""), "");
        assert_eq!(base64url(b"f"), "Zg");
        assert_eq!(base64url(b"fo"), "Zm8");
        assert_eq!(base64url(b"foo"), "Zm9v");
        assert_eq!(base64url(b"foob"), "Zm9vYg");
        assert_eq!(base64url(&[0xfb, 0xff, 0xbe]), "-_--");
    }
}
