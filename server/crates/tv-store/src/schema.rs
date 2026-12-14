//! The database schema and its migrations.
//!
//! The schema version lives in `PRAGMA user_version`. Version 0 is an empty
//! database; migration `i` (0-based) in [`MIGRATIONS`] takes the database
//! from version `i` to `i + 1`. Migrations are append-only: once released, an
//! entry is never edited, a later version adds a new one.

use rusqlite::{Connection, TransactionBehavior};

use crate::StoreError;

/// Version 1: objects, users and the key/value meta table.
///
/// Every table is `STRICT`, so SQLite itself rejects a value of the wrong
/// type, and every column is `NOT NULL` unless NULL means something (a NaN
/// coordinate, which SQLite would store as NULL, therefore fails the write).
const V1: &str = "
CREATE TABLE meta (
    key   TEXT PRIMARY KEY NOT NULL,
    value INTEGER NOT NULL
) STRICT;

CREATE TABLE objects (
    id       INTEGER PRIMARY KEY NOT NULL CHECK (id > 0),
    owner    TEXT NOT NULL,
    name     TEXT NOT NULL,
    shape    TEXT NOT NULL,
    pos_x    REAL NOT NULL,
    pos_y    REAL NOT NULL,
    pos_z    REAL NOT NULL,
    rot_x    REAL NOT NULL,
    rot_y    REAL NOT NULL,
    rot_z    REAL NOT NULL,
    rot_w    REAL NOT NULL,
    scale_x  REAL NOT NULL,
    scale_y  REAL NOT NULL,
    scale_z  REAL NOT NULL,
    color_r  REAL NOT NULL,
    color_g  REAL NOT NULL,
    color_b  REAL NOT NULL,
    color_a  REAL NOT NULL,
    material TEXT NOT NULL,
    solid    INTEGER NOT NULL CHECK (solid IN (0, 1)),
    locked   INTEGER NOT NULL CHECK (locked IN (0, 1))
) STRICT;

CREATE INDEX objects_by_owner ON objects (owner);

CREATE TABLE users (
    id            TEXT PRIMARY KEY NOT NULL,
    name          TEXT NOT NULL,
    kind          TEXT NOT NULL,
    role          TEXT NOT NULL,
    created_ms    INTEGER NOT NULL,
    last_seen_ms  INTEGER NOT NULL,
    -- NULL: not banned. Otherwise the reason, possibly empty.
    banned        TEXT,
    -- Hex SHA-256 of the login token. NULL once revoked.
    token_sha256  TEXT UNIQUE
) STRICT;
";

/// Version 2: scripts, what they store, and the floating text of objects.
///
/// `scripts` has no foreign key to `objects`: the server writes objects
/// behind, so a script may be saved before its object row exists. A script
/// whose object is missing is simply not loaded; `save_objects` deletes the
/// script of every object it deletes.
///
/// `script_data` does reference `scripts`, so data never outlives its script
/// (the store also deletes it explicitly, so this holds even on a connection
/// without `PRAGMA foreign_keys`). Replacing a script is an upsert, never a
/// delete, so the cascade does not fire then.
///
/// A value is a `kind` plus a `value` of type `ANY`, which a `STRICT` table
/// stores exactly as bound: a boolean as the integer 0 or 1, a number as a
/// real, a text as text. A NaN, which SQLite binds as NULL, is stored as a
/// NULL number and read back as NaN; infinities are ordinary reals.
const V2: &str = "
ALTER TABLE objects ADD COLUMN text TEXT NOT NULL DEFAULT '';

CREATE TABLE scripts (
    object INTEGER PRIMARY KEY NOT NULL CHECK (object > 0),
    source TEXT NOT NULL
) STRICT;

CREATE TABLE script_data (
    object INTEGER NOT NULL REFERENCES scripts (object) ON DELETE CASCADE,
    key    TEXT NOT NULL,
    kind   TEXT NOT NULL,
    value  ANY,
    PRIMARY KEY (object, key),
    CHECK (
        (kind = 'bool' AND typeof(value) = 'integer' AND value IN (0, 1))
        OR (kind = 'number' AND typeof(value) IN ('real', 'null'))
        OR (kind = 'text' AND typeof(value) = 'text')
    )
) STRICT, WITHOUT ROWID;
";

/// Version 3: whether avatars can sit on an object. Who is seated is not
/// stored: nobody is seated when the world starts.
const V3: &str = "
ALTER TABLE objects ADD COLUMN seat INTEGER NOT NULL DEFAULT 0 CHECK (seat IN (0, 1));
";

/// Version 4: whether an object is water (SPEC 18). Avatar appearances,
/// outfit included, are not stored by the server: each client keeps its own.
const V4: &str = "
ALTER TABLE objects ADD COLUMN water INTEGER NOT NULL DEFAULT 0 CHECK (water IN (0, 1));
";

/// Version 5: the linked group of an object (SPEC 19.2); 0 when not linked.
const V5: &str = "
ALTER TABLE objects ADD COLUMN link_group INTEGER NOT NULL DEFAULT 0 CHECK (link_group >= 0);
";

/// Version 6: the inventories (SPEC 19.3).
///
/// `inventory_objects` has the columns of `objects` (so the object codec
/// reads it), with the item's id in `id` and the item's creator in `owner`,
/// plus `seq`, the object's place in the item. `link_group` is always 0 and
/// there is no script. Deleting an item deletes its objects.
const V6: &str = "
CREATE TABLE inventory_items (
    id      INTEGER PRIMARY KEY NOT NULL CHECK (id > 0),
    owner   TEXT NOT NULL,
    creator TEXT NOT NULL,
    name    TEXT NOT NULL
) STRICT;

CREATE INDEX inventory_items_by_owner ON inventory_items (owner);

CREATE TABLE inventory_objects (
    id         INTEGER NOT NULL REFERENCES inventory_items (id) ON DELETE CASCADE,
    seq        INTEGER NOT NULL CHECK (seq >= 0),
    owner      TEXT NOT NULL,
    name       TEXT NOT NULL,
    shape      TEXT NOT NULL,
    pos_x      REAL NOT NULL,
    pos_y      REAL NOT NULL,
    pos_z      REAL NOT NULL,
    rot_x      REAL NOT NULL,
    rot_y      REAL NOT NULL,
    rot_z      REAL NOT NULL,
    rot_w      REAL NOT NULL,
    scale_x    REAL NOT NULL,
    scale_y    REAL NOT NULL,
    scale_z    REAL NOT NULL,
    color_r    REAL NOT NULL,
    color_g    REAL NOT NULL,
    color_b    REAL NOT NULL,
    color_a    REAL NOT NULL,
    material   TEXT NOT NULL,
    solid      INTEGER NOT NULL CHECK (solid IN (0, 1)),
    locked     INTEGER NOT NULL CHECK (locked IN (0, 1)),
    text       TEXT NOT NULL,
    seat       INTEGER NOT NULL CHECK (seat IN (0, 1)),
    water      INTEGER NOT NULL CHECK (water IN (0, 1)),
    link_group INTEGER NOT NULL CHECK (link_group >= 0),
    PRIMARY KEY (id, seq)
) STRICT, WITHOUT ROWID;
";

/// All migrations, oldest first.
/// Version 7: the flags of an item (SPEC 19.4). Existing items allow all three.
const V7: &str = "
ALTER TABLE inventory_items ADD COLUMN copy     INTEGER NOT NULL DEFAULT 1 CHECK (copy IN (0, 1));
ALTER TABLE inventory_items ADD COLUMN transfer INTEGER NOT NULL DEFAULT 1 CHECK (transfer IN (0, 1));
ALTER TABLE inventory_items ADD COLUMN modify   INTEGER NOT NULL DEFAULT 1 CHECK (modify IN (0, 1));
";

/// Version 8: how an item fits its wearer (SPEC 19.5): an offset, a rotation
/// and a scale on the attachment point. Where an item is worn is not stored:
/// nobody wears anything when the world starts.
const V8: &str = "
ALTER TABLE inventory_items ADD COLUMN fit_x       REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_y       REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_z       REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_rot_x   REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_rot_y   REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_rot_z   REAL NOT NULL DEFAULT 0;
ALTER TABLE inventory_items ADD COLUMN fit_rot_w   REAL NOT NULL DEFAULT 1;
ALTER TABLE inventory_items ADD COLUMN fit_scale_x REAL NOT NULL DEFAULT 1;
ALTER TABLE inventory_items ADD COLUMN fit_scale_y REAL NOT NULL DEFAULT 1;
ALTER TABLE inventory_items ADD COLUMN fit_scale_z REAL NOT NULL DEFAULT 1;
";

/// Version 9: whether an item's script runs while it is worn (SPEC 19.6).
/// Existing items run it. The script of an item lives in `scripts` and
/// `script_data` under the item's id, like an object's: objects and items
/// share one id counter, so an id names one or the other.
const V9: &str = "
ALTER TABLE inventory_items ADD COLUMN run_while_worn INTEGER NOT NULL DEFAULT 1
    CHECK (run_while_worn IN (0, 1));
";

/// Version 10: the scripts of an item's members (SPEC 19.6.1). Each scripted
/// member other than the first keeps its script under a key of its own,
/// allocated from the id counter; the first member's script stays under the
/// item's id, as before. `item_script_keys` says which key belongs to which
/// member of which item. Deleting an item deletes its keys.
const V10: &str = "
CREATE TABLE item_script_keys (
    key    INTEGER PRIMARY KEY NOT NULL CHECK (key > 0),
    item   INTEGER NOT NULL REFERENCES inventory_items (id) ON DELETE CASCADE,
    member INTEGER NOT NULL CHECK (member >= 0),
    UNIQUE (item, member)
) STRICT;
";

/// Version 11: images (SPEC 21). An object's texture names an asset in `assets`; the empty name is no texture.
const V11: &str = "
ALTER TABLE objects ADD COLUMN texture TEXT NOT NULL DEFAULT '';
ALTER TABLE inventory_objects ADD COLUMN texture TEXT NOT NULL DEFAULT '';
CREATE TABLE assets (
    name         TEXT PRIMARY KEY NOT NULL,
    owner        TEXT NOT NULL,
    content_type TEXT NOT NULL,
    data         BLOB NOT NULL
) STRICT;
";

/// Version 12: meshes (SPEC 22). An object's mesh names an asset in `assets`; the empty name is the primitive shape.
const V12: &str = "
ALTER TABLE objects ADD COLUMN mesh TEXT NOT NULL DEFAULT '';
ALTER TABLE inventory_objects ADD COLUMN mesh TEXT NOT NULL DEFAULT '';
";

/// Version 13: placed objects retain the inventory creator and permission snapshot.
/// Historical provenance is unavailable; use the stored permission owner without
/// changing locks. Inventory items already carry authoritative creator/flags.
const V13: &str = "
ALTER TABLE objects ADD COLUMN origin_copy INTEGER NOT NULL DEFAULT 1 CHECK (origin_copy IN (0, 1));
ALTER TABLE objects ADD COLUMN origin_transfer INTEGER NOT NULL DEFAULT 1 CHECK (origin_transfer IN (0, 1));
ALTER TABLE objects ADD COLUMN origin_modify INTEGER NOT NULL DEFAULT 1 CHECK (origin_modify IN (0, 1));
ALTER TABLE objects ADD COLUMN origin_creator TEXT
    CHECK (origin_creator IS NOT NULL OR (origin_copy = 1 AND origin_transfer = 1 AND origin_modify = 1));
UPDATE objects SET origin_creator = owner;
";

/// Version 14: when a user was last banned, milliseconds since the Unix epoch;
/// 0 for never. Lifting a ban leaves it, so a server that saw neither the ban
/// nor the unban (the local CLI changes the file while the server runs) can
/// still tell that a ban happened after some earlier moment.
const V14: &str = "
ALTER TABLE users ADD COLUMN last_banned_ms INTEGER NOT NULL DEFAULT 0;
";

/// Version 15: invites (SPEC_INTERNET 3). Only the hex SHA-256 of the code is
/// stored, as for login tokens. An invite is open until it is redeemed or
/// revoked, or `expires_ms` passes; `redeemed_by` is the user it created.
/// Redemption and revocation are exclusive: a row has at most one of them.
const V15: &str = "
CREATE TABLE invites (
    id          INTEGER PRIMARY KEY NOT NULL,
    code_sha256 TEXT NOT NULL UNIQUE,
    note        TEXT NOT NULL,
    role        TEXT NOT NULL CHECK (role IN ('visitor', 'builder')),
    created_ms  INTEGER NOT NULL,
    expires_ms  INTEGER NOT NULL CHECK (expires_ms > created_ms),
    revoked_ms  INTEGER,
    redeemed_ms INTEGER,
    redeemed_by TEXT REFERENCES users (id),
    CHECK (revoked_ms IS NULL OR redeemed_ms IS NULL),
    CHECK ((redeemed_ms IS NULL) = (redeemed_by IS NULL))
) STRICT;
";

pub(crate) const MIGRATIONS: &[&str] =
    &[V1, V2, V3, V4, V5, V6, V7, V8, V9, V10, V11, V12, V13, V14, V15];

/// Brings the schema at `conn` up to the newest of `migrations`.
///
/// An unknown (newer or negative) version is [`StoreError::Corrupt`]. The
/// upgrade runs in one `IMMEDIATE` transaction, so two processes opening an
/// old file at once cannot both migrate it, and a failed migration leaves the
/// file at its old version.
pub(crate) fn migrate(conn: &mut Connection, migrations: &[&str]) -> Result<(), StoreError> {
    let latest = i64::try_from(migrations.len()).expect("migration count fits i64");
    let current = user_version(conn)?;
    check_known(current, latest)?;
    if current == latest {
        return Ok(());
    }

    let tx = conn.transaction_with_behavior(TransactionBehavior::Immediate)?;
    // Another process may have migrated between the read above and the lock.
    let current = user_version(&tx)?;
    check_known(current, latest)?;
    for (index, sql) in migrations.iter().enumerate().skip(current as usize) {
        let target = index as i64 + 1;
        tx.execute_batch(sql)?;
        tx.pragma_update(None, "user_version", target)?;
        tracing::info!(version = target, "migrated world database schema");
    }
    tx.commit()?;
    Ok(())
}

fn user_version(conn: &Connection) -> Result<i64, StoreError> {
    Ok(conn.pragma_query_value(None, "user_version", |row| row.get(0))?)
}

fn check_known(version: i64, latest: i64) -> Result<(), StoreError> {
    if (0..=latest).contains(&version) {
        Ok(())
    } else {
        Err(StoreError::Corrupt(format!(
            "schema version {version} is not one this version knows (newest is {latest})"
        )))
    }
}
