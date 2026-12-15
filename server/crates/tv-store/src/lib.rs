//! Tinyverse persistence: one SQLite file (`world.db`) per world.
//!
//! The store keeps what must survive a restart: the objects built in the
//! world, the id counter, the users (role, login token hash, ban), and the
//! scripts of objects with the values they stored. Chat is deliberately
//! never stored, nor whether a script is running (scripts are compiled again
//! when the world starts), so a loaded object is never `scripted` or
//! `touchable`.
//!
//! The store is synchronous. The server calls it from a blocking thread and
//! decides when to flush; every method here is one atomic transaction, so a
//! crash between two calls loses at most the changes not yet handed over.
//!
//! The public API of this crate is a frozen contract with `tv-server`.

mod codec;
mod invites;
mod private_files;
mod schema;
#[cfg(test)]
mod tests;

use std::path::Path;
use std::time::Duration;

use rand::TryRng;
use rusqlite::{OptionalExtension, TransactionBehavior, params};
use sha2::{Digest, Sha256};
use tv_world::{ClientKind, EntityId, InventoryItem, Object, Quat, Role, UserId, Vec3};

use crate::codec::{OBJECT_COLUMNS, ORIGIN_COLUMNS, USER_COLUMNS};
pub use crate::invites::{INVITE_PREFIX, InviteError, InviteRecord, InviteState};
pub use crate::private_files::tighten as tighten_private_file;

/// A failure of the store.
#[derive(Debug, thiserror::Error)]
pub enum StoreError {
    #[error("database error: {0}")]
    Sqlite(#[from] rusqlite::Error),
    /// The file is not a world database this version can read: an unknown
    /// schema version, or a row that does not decode.
    #[error("unreadable world database: {0}")]
    Corrupt(String),
}

/// What [`Store::load_world`] returns: everything needed for `World::new`.
#[derive(Clone, Debug, PartialEq)]
pub struct LoadedWorld {
    /// All objects, in ascending id order.
    pub objects: Vec<Object>,
    /// All inventory items of all users, in ascending id order.
    pub inventories: Vec<InventoryItem>,
    /// The first id the world may hand out; 1 for a fresh database.
    pub next_entity_id: EntityId,
}

/// A user known to this world.
#[derive(Clone, Debug, PartialEq)]
pub struct UserRecord {
    pub id: UserId,
    /// The display name last used.
    pub name: String,
    pub kind: ClientKind,
    pub role: Role,
    pub created_ms: i64,
    pub last_seen_ms: i64,
    /// `Some(reason)` if the user is banned.
    pub banned: Option<String>,
    /// When the user was last banned (ms since the Unix epoch), 0 if never.
    /// Kept after an unban.
    pub last_banned_ms: i64,
    /// False once the user's token has been revoked.
    pub has_token: bool,
    /// Names the current token without being able to log in with it (a
    /// hash of the stored digest); `None` once revoked. It changes when the
    /// token is replaced, so a session can tell whether it logged in with
    /// the token that is valid now.
    pub token_id: Option<String>,
}

/// A value a script keeps across restarts.
#[derive(Clone, Debug, PartialEq)]
pub enum StoredValue {
    Bool(bool),
    Number(f64),
    Text(String),
}

/// The script of one object, as stored.
#[derive(Clone, Debug, PartialEq)]
pub struct ScriptRecord {
    pub object: EntityId,
    /// The Lua source exactly as it was saved, whether or not it compiles.
    pub source: String,
    /// What the script stored, sorted by key.
    pub data: Vec<(String, StoredValue)>,
}

/// An open world database.
pub struct Store {
    conn: rusqlite::Connection,
}

/// How long a statement waits for another connection (the host CLI while the
/// server runs, or the other way round) to release its lock.
const BUSY_TIMEOUT: Duration = Duration::from_secs(5);

/// Room for every statement this crate prepares, so none is ever evicted.
const STATEMENT_CACHE_CAPACITY: usize = 48;

/// Key of the id counter in the `meta` table.
const META_NEXT_ENTITY_ID: &str = "next_entity_id";

/// Bytes of randomness in a login token.
const TOKEN_BYTES: usize = 32;

const UPSERT_OBJECT: &str = "INSERT INTO objects (id, owner, name, shape, \
     pos_x, pos_y, pos_z, rot_x, rot_y, rot_z, rot_w, scale_x, scale_y, scale_z, \
     color_r, color_g, color_b, color_a, material, solid, locked, text, seat, water, \
     link_group, texture, mesh, origin_creator, origin_copy, origin_transfer, origin_modify) \
     VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, \
     ?17, ?18, ?19, ?20, ?21, ?22, ?23, ?24, ?25, ?26, ?27, ?28, ?29, ?30, ?31) \
     ON CONFLICT (id) DO UPDATE SET owner = excluded.owner, name = excluded.name, \
     shape = excluded.shape, pos_x = excluded.pos_x, pos_y = excluded.pos_y, \
     pos_z = excluded.pos_z, rot_x = excluded.rot_x, rot_y = excluded.rot_y, \
     rot_z = excluded.rot_z, rot_w = excluded.rot_w, scale_x = excluded.scale_x, \
     scale_y = excluded.scale_y, scale_z = excluded.scale_z, color_r = excluded.color_r, \
     color_g = excluded.color_g, color_b = excluded.color_b, color_a = excluded.color_a, \
     material = excluded.material, solid = excluded.solid, locked = excluded.locked, \
     text = excluded.text, seat = excluded.seat, water = excluded.water, \
     link_group = excluded.link_group, texture = excluded.texture, mesh = excluded.mesh, \
     origin_creator = excluded.origin_creator, origin_copy = excluded.origin_copy, \
     origin_transfer = excluded.origin_transfer, origin_modify = excluded.origin_modify";

const INSERT_INVENTORY_OBJECT: &str = "INSERT INTO inventory_objects (id, seq, owner, name, \
     shape, pos_x, pos_y, pos_z, rot_x, rot_y, rot_z, rot_w, scale_x, scale_y, scale_z, \
     color_r, color_g, color_b, color_a, material, solid, locked, text, seat, water, \
     link_group, texture, mesh) \
     VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, \
     ?19, ?20, ?21, ?22, ?23, ?24, ?25, ?26, ?27, ?28)";

/// Replaces the source of a script but never the row, so its data stays.
const UPSERT_SCRIPT: &str = "INSERT INTO scripts (object, source) VALUES (?1, ?2) \
     ON CONFLICT (object) DO UPDATE SET source = excluded.source";

const DELETE_SCRIPT: &str = "DELETE FROM scripts WHERE object = ?1";

const DELETE_SCRIPT_DATA: &str = "DELETE FROM script_data WHERE object = ?1";

/// A repeated key in one batch: the last value wins.
const UPSERT_SCRIPT_DATA: &str = "INSERT INTO script_data (object, key, kind, value) \
     VALUES (?1, ?2, ?3, ?4) \
     ON CONFLICT (object, key) DO UPDATE SET kind = excluded.kind, value = excluded.value";

impl Store {
    /// Opens the database at `path`, creating it and bringing its schema up
    /// to date if needed.
    ///
    /// The database and its `-wal` and `-shm` files hold chat, scripts and
    /// token hashes, so they are private to the owner (mode 0600): a new
    /// database is created that way (SQLite gives the side files the mode of
    /// the main file), and a looser existing one is tightened, with a log line.
    pub fn open(path: &Path) -> Result<Store, StoreError> {
        // A failure here shows up as SQLite's own error just below.
        let _ = private_files::create_private(path);
        let conn = rusqlite::Connection::open(path)?;
        let store = Store::init(conn, true).map_err(not_a_database)?;
        private_files::tighten_db_files(path);
        Ok(store)
    }

    /// SQLite's `data_version` of this connection: it changes whenever
    /// another connection (the CLI, in another process) commits a change to
    /// the database, and never because of this connection's own writes. A
    /// cheap way to ask "did anyone else write?".
    pub fn data_version(&self) -> Result<i64, StoreError> {
        Ok(self.conn.pragma_query_value(None, "data_version", |row| row.get(0))?)
    }

    /// Undoes [`Store::create_user`] or [`Store::redeem_invite`] for a user
    /// whose join was then refused: deletes the user and, if the user came
    /// from an invite, makes the invite open again, in one transaction. Does
    /// nothing (returns false) for a user who has been seen since creation
    /// (`last_seen_ms` differs from `created_ms`), so a real user is never
    /// deleted by mistake.
    pub fn discard_new_user(&mut self, id: &UserId) -> Result<bool, StoreError> {
        let tx = self.conn.transaction_with_behavior(rusqlite::TransactionBehavior::Immediate)?;
        tx.execute(
            "UPDATE invites SET redeemed_ms = NULL, redeemed_by = NULL WHERE redeemed_by = ?1 \
             AND EXISTS (SELECT 1 FROM users WHERE id = ?1 AND last_seen_ms = created_ms)",
            [id.as_str()],
        )?;
        let deleted = tx.execute(
            "DELETE FROM users WHERE id = ?1 AND last_seen_ms = created_ms",
            [id.as_str()],
        )?;
        tx.commit()?;
        Ok(deleted > 0)
    }

    /// Opens a private in-memory database, for tests.
    pub fn open_in_memory() -> Result<Store, StoreError> {
        Store::init(rusqlite::Connection::open_in_memory()?, false)
    }

    /// Reads all objects and the id counter.
    pub fn load_world(&self) -> Result<LoadedWorld, StoreError> {
        // One read transaction, so objects and counter come from one snapshot.
        let tx = self.conn.unchecked_transaction()?;
        let objects = {
            let mut stmt = tx.prepare_cached(&format!(
                "SELECT {OBJECT_COLUMNS}, {ORIGIN_COLUMNS} FROM objects ORDER BY id"
            ))?;
            let mut rows = stmt.query([])?;
            let mut objects = Vec::new();
            while let Some(row) = rows.next()? {
                objects.push(codec::placed_object_from_row(row)?);
            }
            objects
        };
        let inventories = Self::read_inventories(&tx)?;
        let stored: Option<i64> = tx
            .prepare_cached("SELECT value FROM meta WHERE key = ?1")?
            .query_row([META_NEXT_ENTITY_ID], |row| row.get(0))
            .optional()?;
        // A script may be stored for an object whose row never was (a crash
        // between the two flushes). Its id must not be handed out again, or
        // a new object would inherit the stray script.
        let max_script: Option<i64> = tx
            .prepare_cached("SELECT max(object) FROM scripts")?
            .query_row([], |row| row.get(0))?;
        tx.finish()?;

        let stored = match stored {
            Some(v) => u64::try_from(v)
                .map_err(|_| StoreError::Corrupt(format!("next_entity_id is negative: {v}")))?,
            None => 1,
        };
        // Objects are in ascending order, so the last one has the largest id.
        let past_objects = objects.last().map_or(1, |o| o.id.saturating_add(1));
        let past_scripts =
            max_script.and_then(codec::positive_id).map_or(1, |id| id.saturating_add(1));
        let past_items = inventories.last().map_or(1, |i| i.id.saturating_add(1));
        Ok(LoadedWorld {
            objects,
            inventories,
            next_entity_id: stored.max(past_objects).max(past_scripts).max(past_items).max(1),
        })
    }

    /// Writes a batch of object changes in one transaction: inserts or
    /// replaces `upserts`, removes `deletes` (unknown ids are ignored), and
    /// records `next_entity_id`. Either all of it is stored or none.
    pub fn save_objects(
        &mut self,
        upserts: &[Object],
        deletes: &[EntityId],
        next_entity_id: EntityId,
    ) -> Result<(), StoreError> {
        self.save_world(upserts, deletes, &[], &[], next_entity_id)
    }

    /// Like [`Store::save_objects`], and also inserts or replaces the
    /// inventory items `item_upserts` (each with all of its objects) and
    /// removes `item_deletes` (unknown ids are ignored), all in the same
    /// transaction, so taking an object into an inventory is stored whole or
    /// not at all. An id in both item lists ends up absent.
    pub fn save_world(
        &mut self,
        upserts: &[Object],
        deletes: &[EntityId],
        item_upserts: &[InventoryItem],
        item_deletes: &[EntityId],
        next_entity_id: EntityId,
    ) -> Result<(), StoreError> {
        self.save_transition(upserts, deletes, item_upserts, item_deletes, next_entity_id, &[])
    }

    /// Like [`Store::save_world`], and also stores `scripts` (each with its
    /// data, replacing what the key had) in the same transaction, after the
    /// deletions: an inventory move that copies scripts to new objects or
    /// items, and removes the source, is stored whole or not at all. A
    /// deleted object or item takes its own script along, so a script in
    /// `scripts` must belong to something that is not deleted by it.
    pub fn save_transition(
        &mut self,
        upserts: &[Object],
        deletes: &[EntityId],
        item_upserts: &[InventoryItem],
        item_deletes: &[EntityId],
        next_entity_id: EntityId,
        scripts: &[ScriptRecord],
    ) -> Result<(), StoreError> {
        let next = to_i64(next_entity_id)?;
        let tx = self.conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
        {
            let mut upsert = tx.prepare_cached(UPSERT_OBJECT)?;
            for object in upserts {
                let s = &object.spec;
                upsert.execute(params![
                    to_i64(object.id)?,
                    object.owner.as_str(),
                    s.name,
                    codec::shape_name(s.shape),
                    s.position.x,
                    s.position.y,
                    s.position.z,
                    s.rotation.x,
                    s.rotation.y,
                    s.rotation.z,
                    s.rotation.w,
                    s.scale.x,
                    s.scale.y,
                    s.scale.z,
                    s.color.r,
                    s.color.g,
                    s.color.b,
                    s.color.a,
                    codec::material_name(s.material),
                    s.solid,
                    s.locked,
                    s.text,
                    s.seat,
                    s.water,
                    to_i64(s.link_group)?,
                    s.texture.as_str(),
                    s.mesh.as_str(),
                    object.origin.as_ref().map(|o| o.creator.as_str()),
                    object.origin.as_ref().is_none_or(|o| o.copy),
                    object.origin.as_ref().is_none_or(|o| o.transfer),
                    object.origin.as_ref().is_none_or(|o| o.modify),
                ])?;
            }
            // Deletes run after upserts, so an id in both lists ends up absent.
            // A deleted object takes its script and the script's data along.
            let mut delete = tx.prepare_cached("DELETE FROM objects WHERE id = ?1")?;
            let mut delete_data = tx.prepare_cached(DELETE_SCRIPT_DATA)?;
            let mut delete_script = tx.prepare_cached(DELETE_SCRIPT)?;
            for &id in deletes {
                // An id beyond i64 cannot have been stored: it is unknown.
                if let Ok(id) = i64::try_from(id) {
                    delete.execute([id])?;
                    delete_data.execute([id])?;
                    delete_script.execute([id])?;
                }
            }
            Self::write_inventories(&tx, item_upserts, item_deletes)?;
            let mut put_script = tx.prepare_cached(UPSERT_SCRIPT)?;
            let mut clear_data = tx.prepare_cached(DELETE_SCRIPT_DATA)?;
            let mut put_data = tx.prepare_cached(UPSERT_SCRIPT_DATA)?;
            for script in scripts {
                let id = to_i64(script.object)?;
                put_script.execute(params![id, script.source])?;
                clear_data.execute([id])?;
                for (key, value) in &script.data {
                    put_data.execute(params![
                        id,
                        key,
                        codec::value_kind(value),
                        codec::value_sql(value)
                    ])?;
                }
            }
            // The counter never goes backwards.
            tx.prepare_cached(
                "INSERT INTO meta (key, value) VALUES (?1, ?2) \
                 ON CONFLICT (key) DO UPDATE SET value = max(value, excluded.value)",
            )?
            .execute(params![META_NEXT_ENTITY_ID, next])?;
        }
        tx.commit()?;
        Ok(())
    }

    /// Creates a user with a fresh random id and login token, and returns the
    /// record together with the token in clear text. Only a hash of the token
    /// is stored, so this is the only time it can be read.
    pub fn create_user(
        &mut self,
        name: &str,
        kind: ClientKind,
        role: Role,
        now_ms: i64,
    ) -> Result<(UserRecord, String), StoreError> {
        insert_user(&self.conn, name, kind, role, now_ms)
    }

    /// The user this login token belongs to, if any. A revoked token matches
    /// nobody. Banned users are still returned; the caller checks `banned`.
    pub fn user_by_token(&self, token: &str) -> Result<Option<UserRecord>, StoreError> {
        self.query_user("token_sha256 = ?1", &token_digest(token))
    }

    /// The user with this id, if known.
    pub fn user(&self, id: &UserId) -> Result<Option<UserRecord>, StoreError> {
        self.query_user("id = ?1", id.as_str())
    }

    /// All users, oldest first.
    pub fn users(&self) -> Result<Vec<UserRecord>, StoreError> {
        let mut stmt = self.conn.prepare_cached(&format!(
            "SELECT {USER_COLUMNS} FROM users ORDER BY created_ms, rowid"
        ))?;
        let mut rows = stmt.query([])?;
        let mut users = Vec::new();
        while let Some(row) = rows.next()? {
            users.push(codec::user_from_row(row)?);
        }
        Ok(users)
    }

    /// Records a visit: updates `last_seen_ms` and, if `name` is given, the
    /// display name. Returns false if the user is unknown.
    pub fn touch_user(
        &mut self,
        id: &UserId,
        name: Option<&str>,
        now_ms: i64,
    ) -> Result<bool, StoreError> {
        self.update_user(
            "UPDATE users SET last_seen_ms = ?2, name = coalesce(?3, name) WHERE id = ?1",
            params![id.as_str(), now_ms, name],
        )
    }

    /// Changes a user's role. Returns false if the user is unknown.
    pub fn set_role(&mut self, id: &UserId, role: Role) -> Result<bool, StoreError> {
        self.update_user(
            "UPDATE users SET role = ?2 WHERE id = ?1",
            params![id.as_str(), codec::role_name(role)],
        )
    }

    /// Bans a user. Returns false if the user is unknown.
    pub fn ban(&mut self, id: &UserId, reason: &str) -> Result<bool, StoreError> {
        let now_ms = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_millis() as i64)
            .unwrap_or(0);
        self.update_user(
            "UPDATE users SET banned = ?2, last_banned_ms = ?3 WHERE id = ?1",
            params![id.as_str(), reason, now_ms],
        )
    }

    /// Lifts a ban. Returns false if the user is unknown or was not banned.
    pub fn unban(&mut self, id: &UserId) -> Result<bool, StoreError> {
        self.update_user(
            "UPDATE users SET banned = NULL WHERE id = ?1 AND banned IS NOT NULL",
            params![id.as_str()],
        )
    }

    /// Makes the user's login token useless. The user record and their
    /// objects stay. Returns false if the user is unknown or had no token.
    pub fn revoke_token(&mut self, id: &UserId) -> Result<bool, StoreError> {
        self.update_user(
            "UPDATE users SET token_sha256 = NULL WHERE id = ?1 AND token_sha256 IS NOT NULL",
            params![id.as_str()],
        )
    }

    /// Replaces the user's login token with a fresh one and returns it in
    /// clear text. Returns `None` if the user is unknown.
    pub fn reissue_token(&mut self, id: &UserId) -> Result<Option<String>, StoreError> {
        let token = new_token();
        let changed = self.update_user(
            "UPDATE users SET token_sha256 = ?2 WHERE id = ?1",
            params![id.as_str(), token_digest(&token)],
        )?;
        Ok(changed.then_some(token))
    }
}

/// Inventories.
impl Store {
    /// Reads all items with their objects, in ascending item id order.
    fn read_inventories(tx: &rusqlite::Transaction<'_>) -> Result<Vec<InventoryItem>, StoreError> {
        let mut items: Vec<InventoryItem> = Vec::new();
        {
            let mut stmt = tx.prepare_cached(
                "SELECT id, owner, creator, name, copy, transfer, modify, fit_x, fit_y, fit_z, \
                 fit_rot_x, fit_rot_y, fit_rot_z, fit_rot_w, fit_scale_x, fit_scale_y, \
                 fit_scale_z, run_while_worn \
                 FROM inventory_items ORDER BY id",
            )?;
            let mut rows = stmt.query([])?;
            while let Some(row) = rows.next()? {
                let raw: i64 = row.get(0)?;
                let corrupt =
                    |e: rusqlite::Error| StoreError::Corrupt(format!("inventory item {raw}: {e}"));
                let id = codec::positive_id(raw).ok_or_else(|| {
                    StoreError::Corrupt(format!("inventory item {raw}: id is not positive"))
                })?;
                items.push(InventoryItem {
                    script_keys: Vec::new(),
                    scripted_members: Vec::new(),
                    touchable_members: Vec::new(),
                    id,
                    owner: row.get::<_, String>(1).map_err(corrupt)?.into(),
                    creator: row.get::<_, String>(2).map_err(corrupt)?.into(),
                    name: row.get(3).map_err(corrupt)?,
                    objects: Vec::new(),
                    copy: row.get(4).map_err(corrupt)?,
                    transfer: row.get(5).map_err(corrupt)?,
                    modify: row.get(6).map_err(corrupt)?,
                    worn_at: None,
                    fit_position: Vec3::new(
                        row.get(7).map_err(corrupt)?,
                        row.get(8).map_err(corrupt)?,
                        row.get(9).map_err(corrupt)?,
                    ),
                    fit_rotation: Quat::from_xyzw(
                        row.get(10).map_err(corrupt)?,
                        row.get(11).map_err(corrupt)?,
                        row.get(12).map_err(corrupt)?,
                        row.get(13).map_err(corrupt)?,
                    ),
                    fit_scale: Vec3::new(
                        row.get(14).map_err(corrupt)?,
                        row.get(15).map_err(corrupt)?,
                        row.get(16).map_err(corrupt)?,
                    ),
                    run_while_worn: row.get(17).map_err(corrupt)?,
                    // Set by the host from the stored scripts.
                    scripted: false,
                    touchable: false,
                });
            }
        }
        // The keys of the members' scripts (SPEC 19.6.1), per item.
        let mut keys: std::collections::HashMap<EntityId, Vec<(u32, EntityId)>> =
            std::collections::HashMap::new();
        {
            let mut stmt = tx.prepare_cached(
                "SELECT item, member, key FROM item_script_keys ORDER BY item, member",
            )?;
            let mut rows = stmt.query([])?;
            while let Some(row) = rows.next()? {
                let corrupt =
                    |e: rusqlite::Error| StoreError::Corrupt(format!("item script key: {e}"));
                let item: i64 = row.get(0).map_err(corrupt)?;
                let member: i64 = row.get(1).map_err(corrupt)?;
                let key: i64 = row.get(2).map_err(corrupt)?;
                let (Some(item), Some(key), Ok(member)) =
                    (codec::positive_id(item), codec::positive_id(key), u32::try_from(member))
                else {
                    return Err(StoreError::Corrupt(format!(
                        "item script key of item {item}: not a valid id or member"
                    )));
                };
                keys.entry(item).or_default().push((member, key));
            }
        }
        for item in &mut items {
            if let Some(list) = keys.remove(&item.id) {
                item.script_keys = list;
            }
        }
        let mut stmt = tx.prepare_cached(&format!(
            "SELECT {OBJECT_COLUMNS} FROM inventory_objects ORDER BY id, seq"
        ))?;
        let mut rows = stmt.query([])?;
        let mut at = 0;
        while let Some(row) = rows.next()? {
            let object = codec::object_from_row(row)?;
            while at < items.len() && items[at].id < object.id {
                at += 1;
            }
            match items.get_mut(at) {
                Some(item) if item.id == object.id => item.objects.push(object.spec),
                _ => {
                    return Err(StoreError::Corrupt(format!(
                        "inventory object of item {} has no item",
                        object.id
                    )));
                }
            }
        }
        Ok(items)
    }

    fn write_inventories(
        tx: &rusqlite::Transaction<'_>,
        upserts: &[InventoryItem],
        deletes: &[EntityId],
    ) -> Result<(), StoreError> {
        let mut upsert = tx.prepare_cached(
            "INSERT INTO inventory_items (id, owner, creator, name, copy, transfer, modify, \
             fit_x, fit_y, fit_z, fit_rot_x, fit_rot_y, fit_rot_z, fit_rot_w, \
             fit_scale_x, fit_scale_y, fit_scale_z, run_while_worn) \
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, \
             ?18) \
             ON CONFLICT (id) DO UPDATE SET owner = excluded.owner, \
             creator = excluded.creator, name = excluded.name, copy = excluded.copy, \
             transfer = excluded.transfer, modify = excluded.modify, \
             fit_x = excluded.fit_x, fit_y = excluded.fit_y, fit_z = excluded.fit_z, \
             fit_rot_x = excluded.fit_rot_x, fit_rot_y = excluded.fit_rot_y, \
             fit_rot_z = excluded.fit_rot_z, fit_rot_w = excluded.fit_rot_w, \
             fit_scale_x = excluded.fit_scale_x, fit_scale_y = excluded.fit_scale_y, \
             fit_scale_z = excluded.fit_scale_z, run_while_worn = excluded.run_while_worn",
        )?;
        let mut clear = tx.prepare_cached("DELETE FROM inventory_objects WHERE id = ?1")?;
        let mut clear_keys = tx.prepare_cached("DELETE FROM item_script_keys WHERE item = ?1")?;
        let mut insert_key = tx.prepare_cached(
            "INSERT INTO item_script_keys (key, item, member) VALUES (?1, ?2, ?3)",
        )?;
        let mut insert = tx.prepare_cached(INSERT_INVENTORY_OBJECT)?;
        for item in upserts {
            let id = to_i64(item.id)?;
            upsert.execute(params![
                id,
                item.owner.as_str(),
                item.creator.as_str(),
                item.name,
                item.copy,
                item.transfer,
                item.modify,
                item.fit_position.x,
                item.fit_position.y,
                item.fit_position.z,
                item.fit_rotation.x,
                item.fit_rotation.y,
                item.fit_rotation.z,
                item.fit_rotation.w,
                item.fit_scale.x,
                item.fit_scale.y,
                item.fit_scale.z,
                item.run_while_worn
            ])?;
            clear.execute([id])?;
            clear_keys.execute([id])?;
            for &(member, key) in &item.script_keys {
                insert_key.execute(params![to_i64(key)?, id, i64::from(member)])?;
            }
            for (seq, s) in item.objects.iter().enumerate() {
                insert.execute(params![
                    id,
                    seq as i64,
                    item.creator.as_str(),
                    s.name,
                    codec::shape_name(s.shape),
                    s.position.x,
                    s.position.y,
                    s.position.z,
                    s.rotation.x,
                    s.rotation.y,
                    s.rotation.z,
                    s.rotation.w,
                    s.scale.x,
                    s.scale.y,
                    s.scale.z,
                    s.color.r,
                    s.color.g,
                    s.color.b,
                    s.color.a,
                    codec::material_name(s.material),
                    s.solid,
                    s.locked,
                    s.text,
                    s.seat,
                    s.water,
                    0_i64,
                    s.texture.as_str(),
                    s.mesh.as_str(),
                ])?;
            }
        }
        // Deletes run after upserts. The cascade removes the objects, and the
        // explicit delete keeps that true on a connection without foreign keys.
        // A deleted item takes its script and the script's data along.
        let mut delete = tx.prepare_cached("DELETE FROM inventory_items WHERE id = ?1")?;
        let mut delete_data = tx.prepare_cached(DELETE_SCRIPT_DATA)?;
        let mut delete_script = tx.prepare_cached(DELETE_SCRIPT)?;
        let mut delete_key_data = tx.prepare_cached(
            "DELETE FROM script_data WHERE object IN \
             (SELECT key FROM item_script_keys WHERE item = ?1)",
        )?;
        let mut delete_key_script = tx.prepare_cached(
            "DELETE FROM scripts WHERE object IN (SELECT key FROM item_script_keys WHERE item = ?1)",
        )?;
        for &id in deletes {
            if let Ok(id) = i64::try_from(id) {
                clear.execute([id])?;
                delete_key_data.execute([id])?;
                delete_key_script.execute([id])?;
                clear_keys.execute([id])?;
                delete.execute([id])?;
                delete_data.execute([id])?;
                delete_script.execute([id])?;
            }
        }
        Ok(())
    }
}

/// Scripts and what they store.
///
/// Objects and inventory items share one id counter, so the `scripts` and
/// `script_data` tables hold the scripts of both, keyed by the object's or
/// the item's id (SPEC 19.6). Deleting an object or an item with
/// [`Store::save_world`] also deletes its script and the script's data.
///
/// Values round-trip exactly, with one exception: a NaN number is stored as
/// NULL and comes back as [`f64::NAN`] (sign and payload are not kept).
/// Infinities and negative zero round-trip as they are. Keys are sorted by
/// their UTF-8 bytes, which is the order of Rust's `String`.
impl Store {
    /// Reads every script of an object with its data, in ascending object
    /// order. A script whose object no longer exists is not returned (nor
    /// are the scripts of inventory items).
    pub fn load_scripts(&self) -> Result<Vec<ScriptRecord>, StoreError> {
        self.load_scripts_of("objects")
    }

    /// Reads every script of an inventory item with its data, in ascending
    /// item order; `ScriptRecord::object` is the item's id. A script whose
    /// item no longer exists is not returned.
    pub fn load_item_scripts(&self) -> Result<Vec<ScriptRecord>, StoreError> {
        // An item's first member keeps its script under the item's id; the
        // others under their keys (SPEC 19.6.1).
        self.load_scripts_of(
            "(SELECT id FROM inventory_items UNION SELECT key AS id FROM item_script_keys)",
        )
    }

    /// The scripts whose id is in `table` (`objects` or `inventory_items`).
    fn load_scripts_of(&self, table: &str) -> Result<Vec<ScriptRecord>, StoreError> {
        // One read transaction, so scripts and data come from one snapshot.
        let tx = self.conn.unchecked_transaction()?;
        let mut scripts = Vec::new();
        {
            let mut stmt = tx.prepare_cached(&format!(
                "SELECT s.object, s.source FROM scripts s \
                 JOIN {table} o ON o.id = s.object ORDER BY s.object"
            ))?;
            let mut rows = stmt.query([])?;
            while let Some(row) = rows.next()? {
                let raw_id: i64 = row.get(0).map_err(|e| {
                    StoreError::Corrupt(format!("script with unreadable object id: {e}"))
                })?;
                let object = codec::positive_id(raw_id).ok_or_else(|| {
                    StoreError::Corrupt(format!("script of object {raw_id}: id is not positive"))
                })?;
                let source: String = row
                    .get(1)
                    .map_err(|e| StoreError::Corrupt(format!("script of object {raw_id}: {e}")))?;
                scripts.push(ScriptRecord { object, source, data: Vec::new() });
            }
        }
        {
            let mut stmt = tx.prepare_cached(&format!(
                "SELECT {} FROM script_data d JOIN scripts s ON s.object = d.object \
                 JOIN {table} o ON o.id = d.object ORDER BY d.object, d.key",
                codec::SCRIPT_DATA_COLUMNS
            ))?;
            let mut rows = stmt.query([])?;
            // Both lists are in ascending object order: walk them together.
            let mut next = scripts.iter_mut().peekable();
            while let Some(row) = rows.next()? {
                let (object, key, value) = codec::script_data_from_row(row)?;
                while next.peek().is_some_and(|s| s.object < object) {
                    next.next();
                }
                match next.peek_mut() {
                    Some(script) if script.object == object => script.data.push((key, value)),
                    // The join makes this impossible, short of a broken file.
                    _ => {
                        return Err(StoreError::Corrupt(format!(
                            "script data of object {object} out of order"
                        )));
                    }
                }
            }
        }
        tx.finish()?;
        Ok(scripts)
    }

    /// Stores `source` as the script of `object`, replacing any script it
    /// had. The data of an earlier script is kept. The object need not have
    /// been saved yet: the server writes objects behind, so a script may
    /// reach the store before its object does.
    pub fn save_script(&mut self, object: EntityId, source: &str) -> Result<(), StoreError> {
        let id = to_i64(object)?;
        // A single statement is its own transaction.
        self.conn.prepare_cached(UPSERT_SCRIPT)?.execute(params![id, source])?;
        Ok(())
    }

    /// Removes the script of `object` and its data. True if there was one.
    pub fn delete_script(&mut self, object: EntityId) -> Result<bool, StoreError> {
        // An id beyond i64 cannot have been stored.
        let Ok(id) = i64::try_from(object) else { return Ok(false) };
        let tx = self.conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let deleted = {
            tx.prepare_cached(DELETE_SCRIPT_DATA)?.execute([id])?;
            tx.prepare_cached(DELETE_SCRIPT)?.execute([id])? > 0
        };
        tx.commit()?;
        Ok(deleted)
    }

    /// Replaces everything the script of `object` has stored with `data`, in
    /// one transaction. Does nothing if the object has no script.
    ///
    /// If a key appears more than once in `data`, its last value is stored.
    pub fn save_script_data(
        &mut self,
        object: EntityId,
        data: &[(String, StoredValue)],
    ) -> Result<(), StoreError> {
        let Ok(id) = i64::try_from(object) else { return Ok(()) };
        let tx = self.conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
        {
            let has_script = tx
                .prepare_cached("SELECT 1 FROM scripts WHERE object = ?1")?
                .query_row([id], |_| Ok(()))
                .optional()?
                .is_some();
            if !has_script {
                return Ok(());
            }
            tx.prepare_cached(DELETE_SCRIPT_DATA)?.execute([id])?;
            let mut insert = tx.prepare_cached(UPSERT_SCRIPT_DATA)?;
            for (key, value) in data {
                insert.execute(params![
                    id,
                    key,
                    codec::value_kind(value),
                    codec::value_sql(value)
                ])?;
            }
        }
        tx.commit()?;
        Ok(())
    }
}

impl Store {
    /// Configures a fresh connection and migrates its schema.
    fn init(mut conn: rusqlite::Connection, on_disk: bool) -> Result<Store, StoreError> {
        // The busy timeout comes first: switching to WAL needs a lock too.
        conn.busy_timeout(BUSY_TIMEOUT)?;
        conn.set_prepared_statement_cache_capacity(STATEMENT_CACHE_CAPACITY);
        if on_disk {
            let mode: String =
                conn.pragma_update_and_check(None, "journal_mode", "WAL", |row| row.get(0))?;
            if !mode.eq_ignore_ascii_case("wal") {
                tracing::warn!(mode, "world database is not in WAL mode");
            }
        }
        conn.pragma_update(None, "synchronous", "NORMAL")?;
        conn.pragma_update(None, "foreign_keys", true)?;
        schema::migrate(&mut conn, schema::MIGRATIONS)?;
        Ok(Store { conn })
    }

    /// Runs a `SELECT` of one user by the given condition on `?1`.
    fn query_user(&self, condition: &str, value: &str) -> Result<Option<UserRecord>, StoreError> {
        let mut stmt = self
            .conn
            .prepare_cached(&format!("SELECT {USER_COLUMNS} FROM users WHERE {condition}"))?;
        let mut rows = stmt.query([value])?;
        match rows.next()? {
            Some(row) => Ok(Some(codec::user_from_row(row)?)),
            None => Ok(None),
        }
    }

    /// Runs an `UPDATE` of one user; true if a row changed.
    fn update_user(&self, sql: &str, params: &[&dyn rusqlite::ToSql]) -> Result<bool, StoreError> {
        Ok(self.conn.prepare_cached(sql)?.execute(params)? > 0)
    }
}

/// Reports a file that is not SQLite at all as [`StoreError::Corrupt`].
fn not_a_database(error: StoreError) -> StoreError {
    match error {
        StoreError::Sqlite(rusqlite::Error::SqliteFailure(e, _))
            if e.code == rusqlite::ErrorCode::NotADatabase =>
        {
            StoreError::Corrupt("not a SQLite database".to_owned())
        }
        other => other,
    }
}

/// SQLite integers are signed; ids and the counter never reach 2^63.
fn to_i64(value: u64) -> Result<i64, StoreError> {
    i64::try_from(value)
        .map_err(|e| StoreError::Sqlite(rusqlite::Error::ToSqlConversionFailure(Box::new(e))))
}

/// Inserts a user with a fresh id and login token on `conn`; the one code path
/// of [`Store::create_user`] and of redeeming an invite, which calls it inside
/// its transaction.
fn insert_user(
    conn: &rusqlite::Connection,
    name: &str,
    kind: ClientKind,
    role: Role,
    now_ms: i64,
) -> Result<(UserRecord, String), StoreError> {
    let id = UserId(uuid::Uuid::new_v4().to_string());
    let token = new_token();
    conn.prepare_cached(
        "INSERT INTO users (id, name, kind, role, created_ms, last_seen_ms, \
         banned, token_sha256) VALUES (?1, ?2, ?3, ?4, ?5, ?5, NULL, ?6)",
    )?
    .execute(params![
        id.as_str(),
        name,
        codec::kind_name(kind),
        codec::role_name(role),
        now_ms,
        token_digest(&token),
    ])?;
    let record = UserRecord {
        id,
        name: name.to_owned(),
        kind,
        role,
        created_ms: now_ms,
        last_seen_ms: now_ms,
        banned: None,
        last_banned_ms: 0,
        has_token: true,
        token_id: Some(token_id(&token_digest(&token))),
    };
    Ok((record, token))
}

/// A fresh login token: 32 bytes from the OS RNG, hex-encoded.
fn new_token() -> String {
    let mut bytes = [0u8; TOKEN_BYTES];
    // The OS RNG does not fail on any supported platform; if it ever does,
    // handing out a guessable token would be worse than stopping.
    rand::rngs::SysRng
        .try_fill_bytes(&mut bytes)
        .expect("the operating system's random number generator failed");
    hex::encode(bytes)
}

/// The public name of a stored token digest: see [`UserRecord::token_id`].
pub(crate) fn token_id(digest: &str) -> String {
    hex::encode(&Sha256::digest(format!("tinyverse token id:{digest}").as_bytes())[..8])
}

/// What is stored for a token: its SHA-256 digest, hex-encoded. Tokens carry
/// 256 bits of entropy, so a plain hash suffices and no KDF is needed.
fn token_digest(token: &str) -> String {
    hex::encode(Sha256::digest(token.as_bytes()))
}

/// Images (SPEC 21): the assets a world keeps.
impl Store {
    /// Every asset with its owner, content type and bytes, in name order.
    pub fn load_assets(&self) -> Result<Vec<StoredAsset>, StoreError> {
        let mut stmt = self
            .conn
            .prepare_cached("SELECT name, owner, content_type, data FROM assets ORDER BY name")?;
        let rows = stmt.query_map([], |row| {
            Ok(StoredAsset {
                name: row.get(0)?,
                owner: row.get(1)?,
                content_type: row.get(2)?,
                data: row.get(3)?,
            })
        })?;
        rows.collect::<Result<Vec<_>, _>>().map_err(StoreError::from)
    }

    /// Stores an asset under `name`, replacing one of that name (the owner is set by the caller).
    pub fn save_asset(
        &mut self,
        name: &str,
        owner: &str,
        content_type: &str,
        data: &[u8],
    ) -> Result<(), StoreError> {
        self.conn
            .prepare_cached(
                "INSERT INTO assets (name, owner, content_type, data) VALUES (?1, ?2, ?3, ?4) \
                 ON CONFLICT (name) DO UPDATE SET owner = excluded.owner, \
                 content_type = excluded.content_type, data = excluded.data",
            )?
            .execute(params![name, owner, content_type, data])?;
        Ok(())
    }

    /// Removes the asset `name`; `false` if there was none. Used to put back
    /// what the server holds when an upload it gave up on was stored after
    /// all (SPEC FOLLOWUP FINDINGS K2).
    pub fn delete_asset(&mut self, name: &str) -> Result<bool, StoreError> {
        let n = self.conn.prepare_cached("DELETE FROM assets WHERE name = ?1")?.execute([name])?;
        Ok(n > 0)
    }
}

/// An asset as stored (SPEC 21.1).
#[derive(Clone, Debug, PartialEq)]
pub struct StoredAsset {
    pub name: String,
    pub owner: String,
    pub content_type: String,
    pub data: Vec<u8>,
}
