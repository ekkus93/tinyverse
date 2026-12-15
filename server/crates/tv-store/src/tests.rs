use std::path::{Path, PathBuf};
use std::time::Instant;

use tv_world::{Color, Material, ObjectOrigin, ObjectSpec, Quat, Shape, Vec3};

use super::*;

const SHAPES: [Shape; 6] =
    [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Cone, Shape::Wedge, Shape::Plane];
const MATERIALS: [Material; 5] =
    [Material::Matte, Material::Glossy, Material::Metal, Material::Glass, Material::Emissive];

fn temp_db() -> (tempfile::TempDir, PathBuf) {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("world.db");
    (dir, path)
}

fn object(id: EntityId) -> Object {
    Object {
        origin: None,
        id,
        owner: UserId::from("owner-1"),
        scripted: false,
        touchable: false,
        spec: ObjectSpec {
            name: format!("object {id}"),
            position: Vec3::new(id as f32, 0.5, -(id as f32)),
            ..ObjectSpec::default()
        },
    }
}

/// One object per shape/material pair, with awkward values throughout.
fn awkward_objects() -> Vec<Object> {
    let mut objects = Vec::new();
    let mut id = 1;
    for (si, &shape) in SHAPES.iter().enumerate() {
        for (mi, &material) in MATERIALS.iter().enumerate() {
            let k = (si * MATERIALS.len() + mi) as f32;
            objects.push(Object {
                origin: None,
                id,
                owner: UserId::from(format!("user-{}", si % 3).as_str()),
                scripted: false,
                touchable: false,
                spec: ObjectSpec {
                    mesh: String::new(),
                    texture: String::new(),
                    name: match mi {
                        0 => String::new(),
                        1 => "Ünïcødé ⛩ 漢字 🏠".to_owned(),
                        2 => "quote ' \" ; DROP TABLE objects; --".to_owned(),
                        3 => "line\nbreak\ttab\0nul".to_owned(),
                        _ => "x".repeat(64),
                    },
                    shape,
                    position: Vec3::new(-127.999_99 + k, -15.5, 1.0e-7 * k),
                    rotation: Quat::from_euler(glam::EulerRot::YXZ, 0.3 * k, -1.1, 2.7),
                    scale: Vec3::new(0.01, 64.0, 0.123_456_79),
                    color: Color::new(0.0, 1.0, 0.333_333_34, 0.5),
                    material,
                    solid: si % 2 == 0,
                    locked: mi % 2 == 1,
                    text: String::new(),
                    seat: (si + mi) % 3 == 0,
                    water: (si + mi) % 2 == 1,
                    link_group: 0,
                },
            });
            id += 1;
        }
    }
    // Ids need not be dense.
    objects.push(Object { id: 1_000_000, ..object(1_000_000) });
    objects
}

#[test]
fn fresh_database_is_empty() {
    let store = Store::open_in_memory().unwrap();
    let world = store.load_world().unwrap();
    assert!(world.objects.is_empty());
    assert_eq!(world.next_entity_id, 1);
    assert!(store.users().unwrap().is_empty());

    let (_dir, path) = temp_db();
    let store = Store::open(&path).unwrap();
    assert_eq!(
        store.load_world().unwrap(),
        LoadedWorld { objects: vec![], inventories: vec![], next_entity_id: 1 }
    );
}

#[test]
fn objects_round_trip_through_disk() {
    let (_dir, path) = temp_db();
    let objects = awkward_objects();
    {
        let mut store = Store::open(&path).unwrap();
        store.save_objects(&objects, &[], 1_000_001).unwrap();
    }
    let store = Store::open(&path).unwrap();
    let world = store.load_world().unwrap();
    // Exact equality: f32 survives a round trip through SQLite REAL (f64).
    assert_eq!(world.objects, objects);
    assert_eq!(world.next_entity_id, 1_000_001);
}

#[test]
fn objects_are_loaded_in_id_order() {
    let mut store = Store::open_in_memory().unwrap();
    let objects: Vec<_> = [5, 3, 9, 1].into_iter().map(object).collect();
    store.save_objects(&objects, &[], 10).unwrap();
    let ids: Vec<_> = store.load_world().unwrap().objects.iter().map(|o| o.id).collect();
    assert_eq!(ids, [1, 3, 5, 9]);
}

#[test]
fn upsert_replaces_and_delete_removes() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2), object(3)], &[], 4).unwrap();

    let mut changed = object(2);
    changed.owner = UserId::from("someone-else");
    changed.spec = ObjectSpec {
        mesh: String::new(),
        texture: String::new(),
        name: "changed".to_owned(),
        shape: Shape::Cone,
        position: Vec3::new(-1.0, -2.0, -3.0),
        rotation: Quat::from_rotation_z(1.0),
        scale: Vec3::splat(3.0),
        color: Color::new(0.1, 0.2, 0.3, 0.4),
        material: Material::Glass,
        solid: false,
        locked: true,
        text: String::new(),
        seat: true,
        water: true,
        link_group: 0,
    };
    // Unknown ids (including one SQLite cannot even hold) are ignored.
    store.save_objects(&[changed.clone()], &[3, 77, u64::MAX], 4).unwrap();

    let world = store.load_world().unwrap();
    assert_eq!(world.objects, vec![object(1), changed]);
    assert_eq!(world.next_entity_id, 4);
}

#[test]
fn delete_wins_over_upsert_in_one_batch() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[1], 2).unwrap();
    assert!(store.load_world().unwrap().objects.is_empty());
}

#[test]
fn counter_never_decreases() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[], &[], 50).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 50);
    store.save_objects(&[], &[], 10).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 50);
    store.save_objects(&[], &[], 51).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 51);
}

#[test]
fn counter_is_repaired_when_too_low() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(40), object(7)], &[], 3).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 41);
    // Equal to an existing id is too low as well.
    store.save_objects(&[], &[], 40).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 41);
    // A counter of 0 on an empty world still yields 1.
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[], &[], 0).unwrap();
    assert_eq!(store.load_world().unwrap().next_entity_id, 1);
}

#[test]
fn failed_batch_changes_nothing() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    let before = store.load_world().unwrap();

    // Fails at the second upsert: id 0 violates the CHECK constraint.
    let mut edited = object(1);
    edited.spec.name = "edited".to_owned();
    let err = store.save_objects(&[edited.clone(), object(0)], &[2], 100).unwrap_err();
    assert!(matches!(err, StoreError::Sqlite(_)), "{err:?}");
    assert_eq!(store.load_world().unwrap(), before);

    // Fails at a NaN coordinate, which SQLite would store as NULL.
    let mut nan = object(5);
    nan.spec.position.y = f32::NAN;
    store.save_objects(&[edited.clone(), nan], &[2], 100).unwrap_err();
    assert_eq!(store.load_world().unwrap(), before);

    // Fails in the delete phase, after all upserts went through.
    store
        .conn
        .execute_batch(
            "CREATE TEMP TRIGGER refuse_delete BEFORE DELETE ON objects WHEN old.id = 2 \
             BEGIN SELECT RAISE(ABORT, 'refused'); END;",
        )
        .unwrap();
    store.save_objects(&[edited.clone(), object(9)], &[1, 2], 100).unwrap_err();
    assert_eq!(store.load_world().unwrap(), before);

    // The store is still usable afterwards.
    store.conn.execute_batch("DROP TRIGGER refuse_delete").unwrap();
    store.save_objects(&[edited.clone()], &[2], 100).unwrap();
    let after = store.load_world().unwrap();
    assert_eq!(after.objects, vec![edited]);
    assert_eq!(after.next_entity_id, 100);
}

#[test]
fn committed_batches_survive_a_crash() {
    let (_dir, path) = temp_db();
    let mut store = Store::open(&path).unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    let mut moved = object(1);
    moved.spec.position = Vec3::new(9.0, 9.0, 9.0);
    store.save_objects(&[moved.clone(), object(3)], &[2], 4).unwrap();
    // Batch C is built but never handed to save_objects.
    let _never_saved = [object(4), object(5)];
    // No close, no checkpoint, no destructor: the connection is leaked as a
    // killed process would leave it, with the data only in the WAL.
    assert!(path.with_extension("db-wal").exists());
    std::mem::forget(store);

    let store = Store::open(&path).unwrap();
    let world = store.load_world().unwrap();
    assert_eq!(world.objects, vec![moved.clone(), object(3)]);
    assert_eq!(world.next_entity_id, 4);
    drop(store);

    // And after a normal drop, too.
    let store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, vec![moved, object(3)]);
}

#[test]
fn two_handles_on_one_file() {
    let (_dir, path) = temp_db();
    let mut server = Store::open(&path).unwrap();
    let mut cli = Store::open(&path).unwrap();

    server.save_objects(&[object(1)], &[], 2).unwrap();
    let (user, token) = cli.create_user("scout", ClientKind::Agent, Role::Builder, 10).unwrap();

    assert_eq!(cli.load_world().unwrap().objects, vec![object(1)]);
    assert_eq!(server.user_by_token(&token).unwrap(), Some(user.clone()));

    assert!(cli.ban(&user.id, "spam").unwrap());
    assert_eq!(server.user(&user.id).unwrap().unwrap().banned.as_deref(), Some("spam"));
    cli.save_objects(&[object(2)], &[1], 3).unwrap();
    server.save_objects(&[object(3)], &[], 4).unwrap();
    assert_eq!(cli.load_world().unwrap().objects, vec![object(2), object(3)]);
}

#[test]
fn wal_and_pragmas_are_set() {
    let (_dir, path) = temp_db();
    let store = Store::open(&path).unwrap();
    let pragma = |name: &str| -> String {
        store
            .conn
            .pragma_query_value(None, name, |r| {
                r.get::<_, rusqlite::types::Value>(0).map(|v| format!("{v:?}"))
            })
            .unwrap()
    };
    assert!(pragma("journal_mode").contains("wal"));
    assert_eq!(pragma("synchronous"), "Integer(1)"); // NORMAL
    assert_eq!(pragma("foreign_keys"), "Integer(1)");
    assert_eq!(pragma("busy_timeout"), "Integer(5000)");
    assert_eq!(pragma("user_version"), format!("Integer({})", schema::MIGRATIONS.len()));
}

// ---- users ----

#[test]
fn create_user_and_log_in() {
    let mut store = Store::open_in_memory().unwrap();
    let (user, token) = store.create_user("Ada", ClientKind::Human, Role::Builder, 1_000).unwrap();
    assert_eq!(token.len(), 64);
    assert!(token.bytes().all(|b| b.is_ascii_hexdigit()));
    assert!(uuid::Uuid::parse_str(user.id.as_str()).is_ok());
    assert_eq!(
        uuid::Uuid::parse_str(user.id.as_str()).unwrap().get_version(),
        Some(uuid::Version::Random)
    );
    assert_eq!(
        user,
        UserRecord {
            id: user.id.clone(),
            name: "Ada".to_owned(),
            kind: ClientKind::Human,
            role: Role::Builder,
            created_ms: 1_000,
            last_seen_ms: 1_000,
            banned: None,
            last_banned_ms: 0,
            has_token: true,
            token_id: user.token_id.clone(),
        }
    );
    assert!(user.token_id.is_some());
    assert_eq!(store.user_by_token(&token).unwrap(), Some(user.clone()));
    assert_eq!(store.user(&user.id).unwrap(), Some(user.clone()));

    let mut wrong = token.clone();
    wrong.replace_range(0..1, if wrong.starts_with('0') { "1" } else { "0" });
    assert_eq!(store.user_by_token(&wrong).unwrap(), None);
    assert_eq!(store.user_by_token("").unwrap(), None);
    assert_eq!(store.user_by_token(&token.to_uppercase()).unwrap(), None);

    let (other, other_token) =
        store.create_user("Ada", ClientKind::Human, Role::Builder, 1_000).unwrap();
    assert_ne!(other.id, user.id);
    assert_ne!(other_token, token);
}

#[test]
fn clear_text_token_is_never_written() {
    let (dir, path) = temp_db();
    let mut tokens = Vec::new();
    {
        let mut store = Store::open(&path).unwrap();
        let (user, token) = store.create_user("Ada", ClientKind::Human, Role::Owner, 1).unwrap();
        tokens.push(token);
        tokens.push(store.reissue_token(&user.id).unwrap().unwrap());
        let (_, token) = store.create_user("Bot", ClientKind::Agent, Role::Visitor, 2).unwrap();
        tokens.push(token);
        // Check the WAL before the connection checkpoints it away on close.
        assert_no_token_in(dir.path(), &tokens);
    }
    assert_no_token_in(dir.path(), &tokens);
}

fn assert_no_token_in(dir: &Path, tokens: &[String]) {
    let contains =
        |haystack: &[u8], needle: &[u8]| haystack.windows(needle.len()).any(|w| w == needle);
    let files: Vec<Vec<u8>> = std::fs::read_dir(dir)
        .unwrap()
        .map(|entry| std::fs::read(entry.unwrap().path()).unwrap())
        .collect();
    for token in tokens {
        let raw = hex::decode(token).unwrap();
        let upper = token.to_uppercase();
        for needle in [token.as_bytes(), upper.as_bytes(), &raw] {
            assert!(!files.iter().any(|f| contains(f, needle)), "token leaked");
        }
    }
    // Positive control: the search does find what is stored, the digest of
    // the current (last issued) token of the last user.
    let digest = token_digest(tokens.last().unwrap());
    assert!(files.iter().any(|f| contains(f, digest.as_bytes())));
}

#[test]
fn revoke_and_reissue() {
    let mut store = Store::open_in_memory().unwrap();
    let (user, token) = store.create_user("Ada", ClientKind::Human, Role::Builder, 1).unwrap();

    let new_token = store.reissue_token(&user.id).unwrap().unwrap();
    assert_ne!(new_token, token);
    assert_eq!(store.user_by_token(&token).unwrap(), None);
    assert_eq!(store.user_by_token(&new_token).unwrap().unwrap().id, user.id);
    // The token's public name changes with the token and goes with a revoke.
    let reissued = store.user(&user.id).unwrap().unwrap().token_id;
    assert!(reissued.is_some() && reissued != user.token_id);
    assert_eq!(store.user_by_token(&new_token).unwrap().unwrap().token_id, reissued);

    assert!(store.revoke_token(&user.id).unwrap());
    assert!(!store.revoke_token(&user.id).unwrap(), "already revoked");
    assert_eq!(store.user_by_token(&new_token).unwrap(), None);
    let revoked = store.user(&user.id).unwrap().unwrap();
    assert!(!revoked.has_token);
    assert_eq!(revoked.token_id, None);
    assert_eq!(revoked.name, "Ada");

    // Reissuing after a revoke gives the user a working token again.
    let again = store.reissue_token(&user.id).unwrap().unwrap();
    assert!(store.user(&user.id).unwrap().unwrap().has_token);
    assert_eq!(store.user_by_token(&again).unwrap().unwrap().id, user.id);
}

#[test]
fn role_ban_and_touch() {
    let mut store = Store::open_in_memory().unwrap();
    let (user, token) = store.create_user("Ada", ClientKind::Human, Role::Visitor, 1).unwrap();

    assert!(store.set_role(&user.id, Role::Owner).unwrap());
    assert_eq!(store.user(&user.id).unwrap().unwrap().role, Role::Owner);

    assert!(!store.unban(&user.id).unwrap(), "not banned yet");
    assert!(store.ban(&user.id, "griefing the spawn").unwrap());
    let banned = store.user_by_token(&token).unwrap().unwrap();
    assert_eq!(banned.banned.as_deref(), Some("griefing the spawn"));
    assert!(store.ban(&user.id, "").unwrap(), "re-ban replaces the reason");
    assert_eq!(store.user(&user.id).unwrap().unwrap().banned.as_deref(), Some(""));
    assert!(store.unban(&user.id).unwrap());
    assert!(!store.unban(&user.id).unwrap());
    let lifted = store.user(&user.id).unwrap().unwrap();
    assert_eq!(lifted.banned, None);
    assert!(lifted.last_banned_ms > 0, "the time of the ban outlives the unban");

    assert!(store.touch_user(&user.id, None, 50).unwrap());
    let touched = store.user(&user.id).unwrap().unwrap();
    assert_eq!((touched.name.as_str(), touched.last_seen_ms), ("Ada", 50));
    assert_eq!(touched.created_ms, 1);
    assert!(store.touch_user(&user.id, Some("Ada L. ✨"), 60).unwrap());
    let touched = store.user(&user.id).unwrap().unwrap();
    assert_eq!((touched.name.as_str(), touched.last_seen_ms), ("Ada L. ✨", 60));
}

#[test]
fn unknown_users() {
    let mut store = Store::open_in_memory().unwrap();
    store.create_user("Ada", ClientKind::Human, Role::Builder, 1).unwrap();
    let nobody = UserId::from("00000000-0000-4000-8000-000000000000");
    assert_eq!(store.user(&nobody).unwrap(), None);
    assert!(!store.touch_user(&nobody, Some("x"), 5).unwrap());
    assert!(!store.set_role(&nobody, Role::Owner).unwrap());
    assert!(!store.ban(&nobody, "x").unwrap());
    assert!(!store.unban(&nobody).unwrap());
    assert!(!store.revoke_token(&nobody).unwrap());
    assert_eq!(store.reissue_token(&nobody).unwrap(), None);
    assert_eq!(store.users().unwrap().len(), 1);
}

#[test]
fn users_are_listed_oldest_first() {
    let (_dir, path) = temp_db();
    let mut store = Store::open(&path).unwrap();
    let (c, _) = store.create_user("c", ClientKind::Human, Role::Builder, 300).unwrap();
    let (a, _) = store.create_user("a", ClientKind::Agent, Role::Visitor, 100).unwrap();
    // Same timestamp: creation order breaks the tie.
    let (b1, _) = store.create_user("b1", ClientKind::Human, Role::Owner, 200).unwrap();
    let (b2, _) = store.create_user("b2", ClientKind::Human, Role::Owner, 200).unwrap();
    // A later visit does not change the order.
    store.touch_user(&a.id, None, 1_000).unwrap();
    drop(store);

    let store = Store::open(&path).unwrap();
    let names: Vec<_> = store.users().unwrap().into_iter().map(|u| u.name).collect();
    assert_eq!(names, ["a", "b1", "b2", "c"]);
    assert_eq!(store.user(&c.id).unwrap().unwrap().kind, ClientKind::Human);
    assert_eq!(store.user(&a.id).unwrap().unwrap().kind, ClientKind::Agent);
    let _ = (b1, b2);
}

// ---- schema and corruption ----

/// The version 1 schema exactly as released. Never edit: it stands for
/// files written by version 1.
const RELEASED_V1: &str = "
CREATE TABLE meta (key TEXT PRIMARY KEY NOT NULL, value INTEGER NOT NULL) STRICT;
CREATE TABLE objects (
    id INTEGER PRIMARY KEY NOT NULL CHECK (id > 0), owner TEXT NOT NULL,
    name TEXT NOT NULL, shape TEXT NOT NULL,
    pos_x REAL NOT NULL, pos_y REAL NOT NULL, pos_z REAL NOT NULL,
    rot_x REAL NOT NULL, rot_y REAL NOT NULL, rot_z REAL NOT NULL, rot_w REAL NOT NULL,
    scale_x REAL NOT NULL, scale_y REAL NOT NULL, scale_z REAL NOT NULL,
    color_r REAL NOT NULL, color_g REAL NOT NULL, color_b REAL NOT NULL,
    color_a REAL NOT NULL, material TEXT NOT NULL,
    solid INTEGER NOT NULL CHECK (solid IN (0, 1)),
    locked INTEGER NOT NULL CHECK (locked IN (0, 1))
) STRICT;
CREATE INDEX objects_by_owner ON objects (owner);
CREATE TABLE users (
    id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, kind TEXT NOT NULL,
    role TEXT NOT NULL, created_ms INTEGER NOT NULL, last_seen_ms INTEGER NOT NULL,
    banned TEXT, token_sha256 TEXT UNIQUE
) STRICT;
";

fn raw(path: &Path) -> rusqlite::Connection {
    rusqlite::Connection::open(path).unwrap()
}

fn user_version(path: &Path) -> i64 {
    raw(path).pragma_query_value(None, "user_version", |r| r.get(0)).unwrap()
}

#[test]
fn version_0_file_is_upgraded() {
    let (_dir, path) = temp_db();
    // An existing, empty SQLite file at version 0.
    raw(&path).execute_batch("VACUUM").unwrap();
    assert!(path.exists());
    assert_eq!(user_version(&path), 0);

    let mut store = Store::open(&path).unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    drop(store);
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
}

#[test]
fn version_1_file_written_by_hand_opens() {
    let (_dir, path) = temp_db();
    let digest = token_digest("hand-made-token");
    {
        let conn = raw(&path);
        conn.execute_batch(RELEASED_V1).unwrap();
        conn.execute_batch(&format!(
            "INSERT INTO meta VALUES ('next_entity_id', 8);
             INSERT INTO objects VALUES (7, 'u-1', 'hut', 'wedge', 1.5, 0.0, -2.0,
                 0.0, 0.0, 0.0, 1.0, 2.0, 1.0, 3.0, 0.5, 0.25, 0.125, 1.0, 'metal', 1, 0);
             INSERT INTO users VALUES ('u-1', 'Ada', 'agent', 'owner', 5, 6, 'rude', '{digest}');
             PRAGMA user_version = 1;"
        ))
        .unwrap();
    }

    let store = Store::open(&path).unwrap();
    let world = store.load_world().unwrap();
    assert_eq!(world.next_entity_id, 8);
    assert_eq!(
        world.objects,
        vec![Object {
            origin: Some(ObjectOrigin::unrestricted(UserId::from("u-1"))),
            id: 7,
            owner: UserId::from("u-1"),
            scripted: false,
            touchable: false,
            spec: ObjectSpec {
                mesh: String::new(),
                texture: String::new(),
                name: "hut".to_owned(),
                shape: Shape::Wedge,
                position: Vec3::new(1.5, 0.0, -2.0),
                rotation: Quat::IDENTITY,
                scale: Vec3::new(2.0, 1.0, 3.0),
                color: Color::new(0.5, 0.25, 0.125, 1.0),
                material: Material::Metal,
                solid: true,
                locked: false,
                text: String::new(),
                seat: false,
                water: false,
                link_group: 0,
            },
        }]
    );
    assert_eq!(
        store.user_by_token("hand-made-token").unwrap(),
        Some(UserRecord {
            id: UserId::from("u-1"),
            name: "Ada".to_owned(),
            kind: ClientKind::Agent,
            role: Role::Owner,
            created_ms: 5,
            last_seen_ms: 6,
            banned: Some("rude".to_owned()),
            last_banned_ms: 0,
            has_token: true,
            token_id: store.user(&UserId::from("u-1")).unwrap().unwrap().token_id,
        })
    );
}

#[test]
fn migrations_run_in_order_and_only_once() {
    let (_dir, path) = temp_db();
    raw(&path).execute_batch(RELEASED_V1).unwrap();
    raw(&path).pragma_update(None, "user_version", 1).unwrap();
    raw(&path).execute("INSERT INTO meta VALUES ('next_entity_id', 3)", []).unwrap();

    let v2 = "CREATE TABLE notes (text TEXT NOT NULL) STRICT; \
              INSERT INTO notes VALUES ('from v2');";
    let v3 = "INSERT INTO notes SELECT text || ' then v3' FROM notes;";
    let mut conn = raw(&path);
    schema::migrate(&mut conn, &[RELEASED_V1, v2, v3]).unwrap();
    // Running again changes nothing: every migration ran exactly once.
    schema::migrate(&mut conn, &[RELEASED_V1, v2, v3]).unwrap();
    let notes: Vec<String> = conn
        .prepare("SELECT text FROM notes ORDER BY rowid")
        .unwrap()
        .query_map([], |r| r.get(0))
        .unwrap()
        .collect::<Result<_, _>>()
        .unwrap();
    assert_eq!(notes, ["from v2", "from v2 then v3"]);
    drop(conn);
    assert_eq!(user_version(&path), 3);
    // The v1 data is untouched.
    let value: i64 = raw(&path).query_row("SELECT value FROM meta", [], |r| r.get(0)).unwrap();
    assert_eq!(value, 3);
}

#[test]
fn failed_migration_leaves_old_version() {
    let (_dir, path) = temp_db();
    let mut conn = raw(&path);
    let broken = "CREATE TABLE half (x INTEGER); THIS IS NOT SQL;";
    assert!(schema::migrate(&mut conn, &[RELEASED_V1, broken]).is_err());
    assert_eq!(user_version(&path), 0);
    let tables: i64 =
        conn.query_row("SELECT count(*) FROM sqlite_master", [], |r| r.get(0)).unwrap();
    assert_eq!(tables, 0, "the whole upgrade was rolled back");
}

#[test]
fn future_version_is_corrupt() {
    let (_dir, path) = temp_db();
    raw(&path).pragma_update(None, "user_version", schema::MIGRATIONS.len() as i64 + 1).unwrap();
    assert!(matches!(Store::open(&path), Err(StoreError::Corrupt(_))));

    raw(&path).pragma_update(None, "user_version", -1).unwrap();
    assert!(matches!(Store::open(&path), Err(StoreError::Corrupt(_))));
}

#[test]
fn not_a_database_is_corrupt() {
    let (_dir, path) = temp_db();
    std::fs::write(&path, vec![b'x'; 4096]).unwrap();
    match Store::open(&path) {
        Err(StoreError::Corrupt(_)) => {}
        Err(e) => panic!("expected Corrupt, got {e:?}"),
        Ok(_) => panic!("expected Corrupt, got a store"),
    }
}

#[test]
fn undecodable_rows_are_corrupt() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(42)], &[], 43).unwrap();

    store.conn.execute("UPDATE objects SET shape = 'blob' WHERE id = 42", []).unwrap();
    match store.load_world() {
        Err(StoreError::Corrupt(msg)) => {
            assert!(msg.contains("42") && msg.contains("blob"), "{msg}")
        }
        other => panic!("expected Corrupt, got {other:?}"),
    }

    store
        .conn
        .execute("UPDATE objects SET shape = 'box', material = 'Matte' WHERE id = 42", [])
        .unwrap();
    match store.load_world() {
        Err(StoreError::Corrupt(msg)) => assert!(msg.contains("object 42"), "{msg}"),
        other => panic!("expected Corrupt, got {other:?}"),
    }

    store.conn.execute("UPDATE objects SET material = 'matte' WHERE id = 42", []).unwrap();
    store.conn.execute("UPDATE meta SET value = -5", []).unwrap();
    assert!(matches!(store.load_world(), Err(StoreError::Corrupt(_))));

    let (user, _) = store.create_user("Ada", ClientKind::Human, Role::Builder, 1).unwrap();
    store.conn.execute("UPDATE users SET role = 'admin'", []).unwrap();
    match store.user(&user.id) {
        Err(StoreError::Corrupt(msg)) => assert!(msg.contains(user.id.as_str()), "{msg}"),
        other => panic!("expected Corrupt, got {other:?}"),
    }
    assert!(matches!(store.users(), Err(StoreError::Corrupt(_))));
}

#[test]
fn enums_are_stored_as_names() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&awkward_objects(), &[], 1).unwrap();
    store.create_user("a", ClientKind::Agent, Role::Visitor, 1).unwrap();
    let names = |sql: &str| -> Vec<String> {
        store
            .conn
            .prepare(sql)
            .unwrap()
            .query_map([], |r| r.get(0))
            .unwrap()
            .collect::<Result<_, _>>()
            .unwrap()
    };
    assert_eq!(
        names("SELECT DISTINCT shape FROM objects ORDER BY shape"),
        ["box", "cone", "cylinder", "plane", "sphere", "wedge"]
    );
    assert_eq!(
        names("SELECT DISTINCT material FROM objects ORDER BY material"),
        ["emissive", "glass", "glossy", "matte", "metal"]
    );
    assert_eq!(names("SELECT kind || ' ' || role FROM users"), ["agent visitor"]);
}

#[test]
fn ten_thousand_objects_save_and_load_quickly() {
    let (_dir, path) = temp_db();
    let mut store = Store::open(&path).unwrap();
    let objects: Vec<_> = (1..=10_000).map(object).collect();

    let start = Instant::now();
    store.save_objects(&objects, &[], 10_001).unwrap();
    let saved = start.elapsed();
    // Again, now every row is an update.
    let start = Instant::now();
    store.save_objects(&objects, &[], 10_001).unwrap();
    let resaved = start.elapsed();
    let start = Instant::now();
    let world = store.load_world().unwrap();
    let loaded = start.elapsed();

    assert_eq!(world.objects.len(), 10_000);
    assert_eq!(world.objects, objects);
    eprintln!("10,000 objects: insert {saved:?}, update {resaved:?}, load {loaded:?}");
    // Generous bounds: an unoptimised debug build on a slow CI machine.
    for elapsed in [saved, resaved, loaded] {
        assert!(elapsed.as_secs_f64() < 5.0, "{elapsed:?}");
    }
}

// ---- scripts, script data and floating text ----

fn data(pairs: &[(&str, StoredValue)]) -> Vec<(String, StoredValue)> {
    pairs.iter().map(|(k, v)| ((*k).to_owned(), v.clone())).collect()
}

/// Values that are easy to get wrong, sorted by key.
fn awkward_data() -> Vec<(String, StoredValue)> {
    let mut values = vec![
        (String::new(), StoredValue::Text("empty key".to_owned())),
        ("bool false".to_owned(), StoredValue::Bool(false)),
        ("bool true".to_owned(), StoredValue::Bool(true)),
        ("int-like".to_owned(), StoredValue::Number(3.0)),
        ("zero".to_owned(), StoredValue::Number(0.0)),
        ("minus zero".to_owned(), StoredValue::Number(-0.0)),
        ("max".to_owned(), StoredValue::Number(f64::MAX)),
        ("min".to_owned(), StoredValue::Number(f64::MIN)),
        ("tiny".to_owned(), StoredValue::Number(f64::MIN_POSITIVE)),
        ("subnormal".to_owned(), StoredValue::Number(5e-324)),
        ("pi".to_owned(), StoredValue::Number(std::f64::consts::PI)),
        ("big int".to_owned(), StoredValue::Number(9_007_199_254_740_993.0)),
        ("inf".to_owned(), StoredValue::Number(f64::INFINITY)),
        ("-inf".to_owned(), StoredValue::Number(f64::NEG_INFINITY)),
        ("empty text".to_owned(), StoredValue::Text(String::new())),
        ("text 0".to_owned(), StoredValue::Text("0".to_owned())),
        ("text true".to_owned(), StoredValue::Text("true".to_owned())),
        ("unicode".to_owned(), StoredValue::Text("Ünïcødé ⛩ 漢字 🏠 \u{202e}rtl".to_owned())),
        ("nul".to_owned(), StoredValue::Text("a\0b\0".to_owned())),
        ("sql".to_owned(), StoredValue::Text("'); DROP TABLE scripts; --".to_owned())),
        ("long".to_owned(), StoredValue::Text("é".repeat(100_000))),
        ("ключ 🔑".to_owned(), StoredValue::Number(-1.5)),
        ("key\0with nul".to_owned(), StoredValue::Bool(true)),
    ];
    values.sort_by(|a, b| a.0.cmp(&b.0));
    values
}

/// Exact equality, including the sign of zero.
fn assert_same_data(got: &[(String, StoredValue)], want: &[(String, StoredValue)]) {
    assert_eq!(got, want);
    for ((key, a), (_, b)) in got.iter().zip(want) {
        if let (StoredValue::Number(a), StoredValue::Number(b)) = (a, b) {
            assert_eq!(a.to_bits(), b.to_bits(), "{key:?}");
        }
    }
}

fn script(object: EntityId, source: &str, data: Vec<(String, StoredValue)>) -> ScriptRecord {
    ScriptRecord { object, source: source.to_owned(), data }
}

fn count(store: &Store, sql: &str) -> i64 {
    store.conn.query_row(sql, [], |r| r.get(0)).unwrap()
}

#[test]
fn scripts_and_data_round_trip_through_disk() {
    let (_dir, path) = temp_db();
    let source = "-- a door ⛩\nfunction on_touch(who)\n  say('hi\\0' .. who.name)\nend\n\0";
    let long_source = "x = 1\n".repeat(3_000);
    {
        let mut store = Store::open(&path).unwrap();
        store.save_objects(&[object(1), object(2), object(3)], &[], 4).unwrap();
        store.save_script(3, source).unwrap();
        store.save_script(1, &long_source).unwrap();
        store.save_script(2, "").unwrap();
        store.save_script_data(3, &awkward_data()).unwrap();
        store.save_script_data(1, &data(&[("n", StoredValue::Number(1.0))])).unwrap();
    }
    let store = Store::open(&path).unwrap();
    let scripts = store.load_scripts().unwrap();
    assert_eq!(
        scripts,
        vec![
            script(1, &long_source, data(&[("n", StoredValue::Number(1.0))])),
            script(2, "", vec![]),
            script(3, source, awkward_data()),
        ]
    );
    assert_same_data(&scripts[2].data, &awkward_data());
}

#[test]
fn data_is_returned_sorted_by_key() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "s").unwrap();
    let mut shuffled = awkward_data();
    shuffled.reverse();
    shuffled.swap(2, 9);
    store.save_script_data(1, &shuffled).unwrap();
    assert_same_data(&store.load_scripts().unwrap()[0].data, &awkward_data());
}

#[test]
fn nan_is_stored_as_null_and_read_back_as_nan() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "s").unwrap();
    let values = data(&[
        ("a", StoredValue::Number(f64::NAN)),
        ("b", StoredValue::Number(-f64::NAN)),
        ("c", StoredValue::Number(2.0)),
    ]);
    store.save_script_data(1, &values).unwrap();
    assert_eq!(count(&store, "SELECT count(*) FROM script_data WHERE value IS NULL"), 2);
    let loaded = &store.load_scripts().unwrap()[0].data;
    assert_eq!(loaded.len(), 3);
    for (key, value) in &loaded[..2] {
        assert!(matches!(value, StoredValue::Number(n) if n.is_nan()), "{key}: {value:?}");
    }
    assert_eq!(loaded[2], ("c".to_owned(), StoredValue::Number(2.0)));
    // The world still loads.
    assert_eq!(store.load_world().unwrap().objects, vec![object(1)]);
}

#[test]
fn replacing_a_script_keeps_its_data() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "v1").unwrap();
    let values = data(&[("count", StoredValue::Number(7.0)), ("open", StoredValue::Bool(true))]);
    store.save_script_data(1, &values).unwrap();
    store.save_script(1, "v2 does not even compile (").unwrap();
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(1, "v2 does not even compile (", values)]
    );
}

#[test]
fn saving_data_replaces_all_of_it() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    store.save_script(1, "a").unwrap();
    store.save_script(2, "b").unwrap();
    let other = data(&[("other", StoredValue::Text("untouched".to_owned()))]);
    store.save_script_data(2, &other).unwrap();

    let first = data(&[("a", StoredValue::Bool(true)), ("b", StoredValue::Number(1.0))]);
    store.save_script_data(1, &first).unwrap();
    // A key changes type, one disappears, one is new; a repeated key keeps
    // its last value.
    store
        .save_script_data(
            1,
            &data(&[
                ("a", StoredValue::Text("now text".to_owned())),
                ("c", StoredValue::Number(1.0)),
                ("c", StoredValue::Number(2.0)),
            ]),
        )
        .unwrap();
    let scripts = store.load_scripts().unwrap();
    assert_eq!(
        scripts[0].data,
        data(&[("a", StoredValue::Text("now text".to_owned())), ("c", StoredValue::Number(2.0))])
    );
    assert_eq!(scripts[1].data, other);

    store.save_script_data(1, &[]).unwrap();
    let scripts = store.load_scripts().unwrap();
    assert!(scripts[0].data.is_empty());
    assert_eq!(scripts[1].data, other);
}

#[test]
fn failed_data_save_changes_nothing() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "s").unwrap();
    let before = data(&[("keep", StoredValue::Bool(true))]);
    store.save_script_data(1, &before).unwrap();
    store
        .conn
        .execute_batch(
            "CREATE TEMP TRIGGER refuse BEFORE INSERT ON script_data WHEN new.key = 'bad' \
             BEGIN SELECT RAISE(ABORT, 'refused'); END;",
        )
        .unwrap();
    let attempt = data(&[("a", StoredValue::Bool(false)), ("bad", StoredValue::Bool(false))]);
    store.save_script_data(1, &attempt).unwrap_err();
    assert_eq!(store.load_scripts().unwrap()[0].data, before);
}

#[test]
fn data_without_a_script_is_ignored() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    let values = data(&[("x", StoredValue::Bool(true))]);
    store.save_script_data(1, &values).unwrap();
    store.save_script_data(99, &values).unwrap();
    store.save_script_data(u64::MAX, &values).unwrap();
    assert_eq!(count(&store, "SELECT count(*) FROM script_data"), 0);
    // A script saved afterwards starts with nothing.
    store.save_script(1, "s").unwrap();
    assert_eq!(store.load_scripts().unwrap(), vec![script(1, "s", vec![])]);
}

#[test]
fn delete_script_removes_its_data() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    for id in [1, 2] {
        store.save_script(id, "s").unwrap();
        store.save_script_data(id, &data(&[("k", StoredValue::Number(id as f64))])).unwrap();
    }
    assert!(store.delete_script(1).unwrap());
    assert!(!store.delete_script(1).unwrap(), "already gone");
    assert!(!store.delete_script(77).unwrap());
    assert!(!store.delete_script(u64::MAX).unwrap());
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(2, "s", data(&[("k", StoredValue::Number(2.0))]))]
    );
    assert_eq!(count(&store, "SELECT count(*) FROM script_data WHERE object = 1"), 0);
    // A new script on the same object does not bring old data back.
    store.save_script(1, "again").unwrap();
    assert_eq!(store.load_scripts().unwrap()[0], script(1, "again", vec![]));
    // The object itself stays.
    assert_eq!(store.load_world().unwrap().objects.len(), 2);
}

#[test]
fn deleting_an_object_deletes_its_script_and_data() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    for id in [1, 2] {
        store.save_script(id, "s").unwrap();
        store.save_script_data(id, &data(&[("k", StoredValue::Bool(true))])).unwrap();
    }
    store.save_objects(&[], &[1], 3).unwrap();
    assert_eq!(count(&store, "SELECT count(*) FROM scripts WHERE object = 1"), 0);
    assert_eq!(count(&store, "SELECT count(*) FROM script_data WHERE object = 1"), 0);
    assert_eq!(store.load_scripts().unwrap().len(), 1);
    // Even a script whose object row was never written goes with the delete.
    store.save_script(5, "never had a row").unwrap();
    store.save_objects(&[], &[5], 6).unwrap();
    assert_eq!(count(&store, "SELECT count(*) FROM scripts"), 1);
}

#[test]
fn object_deletion_and_script_cleanup_are_one_transaction() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "s").unwrap();
    store.save_script_data(1, &data(&[("k", StoredValue::Bool(true))])).unwrap();
    store
        .conn
        .execute_batch(
            "CREATE TEMP TRIGGER refuse BEFORE DELETE ON scripts \
             BEGIN SELECT RAISE(ABORT, 'refused'); END;",
        )
        .unwrap();
    store.save_objects(&[], &[1], 2).unwrap_err();
    assert_eq!(store.load_world().unwrap().objects, vec![object(1)]);
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(1, "s", data(&[("k", StoredValue::Bool(true))]))]
    );
    // And delete_script, too.
    store.delete_script(1).unwrap_err();
    assert_eq!(store.load_scripts().unwrap()[0].data.len(), 1);
}

#[test]
fn a_transition_stores_removals_items_and_scripts_whole_or_not_at_all() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 5).unwrap();
    store.save_script(1, "old").unwrap();
    store.save_script_data(1, &data(&[("k", StoredValue::Bool(true))])).unwrap();
    let mut moved = item(4, "u", 1);
    moved.script_keys = vec![];
    let scripts = [
        script(4, "old", data(&[("k", StoredValue::Bool(true))])),
        script(5, "second", data(&[("j", StoredValue::Number(2.0))])),
    ];
    // The second script is refused: the object, its script and data stay, and nothing else appears.
    store
        .conn
        .execute_batch(
            "CREATE TEMP TRIGGER refuse BEFORE INSERT ON scripts WHEN NEW.source = 'second' \
             BEGIN SELECT RAISE(ABORT, 'refused'); END;",
        )
        .unwrap();
    store.save_transition(&[], &[1], &[moved.clone()], &[], 6, &scripts).unwrap_err();
    assert_eq!(store.load_world().unwrap().objects, vec![object(1)]);
    assert!(store.load_world().unwrap().inventories.is_empty());
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(1, "old", data(&[("k", StoredValue::Bool(true))]))]
    );
    assert_eq!(store.load_world().unwrap().next_entity_id, 5);
    store.conn.execute_batch("DROP TRIGGER refuse").unwrap();
    store.save_transition(&[], &[1], &[moved], &[], 6, &scripts).unwrap();
    let loaded = store.load_world().unwrap();
    assert!(loaded.objects.is_empty());
    assert_eq!(loaded.inventories.len(), 1);
    assert_eq!(loaded.next_entity_id, 6);
    assert!(store.load_scripts().unwrap().is_empty());
}

#[test]
fn script_saved_before_its_object() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_script(4, "early").unwrap();
    store.save_script_data(4, &data(&[("k", StoredValue::Number(1.0))])).unwrap();
    // Not loaded while the object is missing.
    assert!(store.load_scripts().unwrap().is_empty());
    // The id is never handed out again for another object.
    assert_eq!(store.load_world().unwrap().next_entity_id, 5);
    // Once the object arrives, the script and its data are there.
    store.save_objects(&[object(4)], &[], 5).unwrap();
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(4, "early", data(&[("k", StoredValue::Number(1.0))]))]
    );
}

#[test]
fn scripts_of_missing_objects_are_not_loaded() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(2), object(5)], &[], 6).unwrap();
    for id in [1, 2, 3, 5, 9] {
        store.save_script(id, &format!("script {id}")).unwrap();
        store.save_script_data(id, &data(&[("id", StoredValue::Number(id as f64))])).unwrap();
    }
    let scripts = store.load_scripts().unwrap();
    assert_eq!(
        scripts,
        vec![
            script(2, "script 2", data(&[("id", StoredValue::Number(2.0))])),
            script(5, "script 5", data(&[("id", StoredValue::Number(5.0))])),
        ]
    );
    assert_eq!(store.load_world().unwrap().next_entity_id, 10);
}

#[test]
fn invalid_script_ids_are_refused() {
    let mut store = Store::open_in_memory().unwrap();
    assert!(matches!(store.save_script(0, "s"), Err(StoreError::Sqlite(_))));
    assert!(matches!(store.save_script(u64::MAX, "s"), Err(StoreError::Sqlite(_))));
    assert!(store.load_scripts().unwrap().is_empty());
}

#[test]
fn undecodable_script_rows_are_corrupt() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(42)], &[], 43).unwrap();
    store.save_script(42, "s").unwrap();
    store.save_script_data(42, &data(&[("k", StoredValue::Bool(true))])).unwrap();
    // The CHECK constraint keeps bad rows out; a damaged file may not have it.
    store.conn.execute_batch("PRAGMA ignore_check_constraints = ON").unwrap();
    for bad in [
        "UPDATE script_data SET kind = 'table'",
        "UPDATE script_data SET kind = 'bool', value = 2",
        "UPDATE script_data SET kind = 'number', value = 'seven'",
        "UPDATE script_data SET kind = 'text', value = 5",
        "UPDATE script_data SET kind = 'text', value = CAST(x'ff' AS TEXT)",
    ] {
        store.conn.execute(bad, []).unwrap();
        match store.load_scripts() {
            Err(StoreError::Corrupt(msg)) => {
                assert!(msg.contains("object 42") && msg.contains("\"k\""), "{bad}: {msg}")
            }
            other => panic!("{bad}: expected Corrupt, got {other:?}"),
        }
    }
    store.conn.execute("UPDATE script_data SET kind = 'bool', value = 0", []).unwrap();
    assert_eq!(store.load_scripts().unwrap()[0].data, data(&[("k", StoredValue::Bool(false))]));
}

#[test]
fn check_constraint_rejects_mismatched_values() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "s").unwrap();
    for bad in [
        "INSERT INTO script_data VALUES (1, 'a', 'bool', 2)",
        "INSERT INTO script_data VALUES (1, 'a', 'bool', 1.0)",
        "INSERT INTO script_data VALUES (1, 'a', 'number', 1)",
        "INSERT INTO script_data VALUES (1, 'a', 'text', NULL)",
        "INSERT INTO script_data VALUES (1, 'a', 'blob', x'00')",
        // Data needs a script.
        "INSERT INTO script_data VALUES (2, 'a', 'bool', 1)",
    ] {
        assert!(store.conn.execute(bad, []).is_err(), "{bad}");
    }
}

#[test]
fn floating_text_round_trips() {
    let (_dir, path) = temp_db();
    let texts = [
        String::new(),
        "Score: 12 – Ünïcødé ⛩ 漢字 🏠".to_owned(),
        "line\nbreak\ttab\0nul".to_owned(),
        "\u{202e}reversed \u{200d}\u{fe0f} 👩‍👩‍👧".to_owned(),
        "'; DROP TABLE objects; --".to_owned(),
        "ü".repeat(10_000),
    ];
    let objects: Vec<_> = texts
        .iter()
        .enumerate()
        .map(|(i, text)| {
            let mut o = object(i as EntityId + 1);
            o.spec.text = text.clone();
            o
        })
        .collect();
    {
        let mut store = Store::open(&path).unwrap();
        store.save_objects(&objects, &[], 100).unwrap();
    }
    let mut store = Store::open(&path).unwrap();
    let loaded = store.load_world().unwrap().objects;
    assert_eq!(loaded, objects);
    assert!(loaded.iter().all(|o| !o.scripted && !o.touchable));

    // An update replaces the text, including back to empty.
    let mut changed = objects[1].clone();
    changed.spec.text = String::new();
    store.save_objects(std::slice::from_ref(&changed), &[], 100).unwrap();
    assert_eq!(store.load_world().unwrap().objects[1], changed);
}

#[test]
fn scripted_and_touchable_are_not_stored() {
    let mut store = Store::open_in_memory().unwrap();
    let mut o = object(1);
    o.scripted = true;
    o.touchable = true;
    store.save_objects(&[o], &[], 2).unwrap();
    assert_eq!(store.load_world().unwrap().objects, vec![object(1)]);
}

/// Builds a file at schema version 1 by running only the first migration,
/// fills it with two objects and two users, and returns the first user's
/// login token.
fn version_1_file(path: &Path) -> String {
    let mut conn = raw(path);
    schema::migrate(&mut conn, &schema::MIGRATIONS[..1]).unwrap();
    let digest = token_digest("v1-token");
    conn.execute_batch(&format!(
        "INSERT INTO meta VALUES ('next_entity_id', 12);
         INSERT INTO objects VALUES (3, 'u-1', 'hut ⛩', 'wedge', 1.5, 0.0, -2.0,
             0.0, 0.0, 0.0, 1.0, 2.0, 1.0, 3.0, 0.5, 0.25, 0.125, 1.0, 'metal', 1, 0);
         INSERT INTO objects VALUES (11, 'u-2', '', 'sphere', 0.0, 4.0, 0.0,
             0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.5, 'glass', 0, 1);
         INSERT INTO users VALUES ('u-1', 'Ada', 'human', 'owner', 5, 6, NULL, '{digest}');
         INSERT INTO users VALUES ('u-2', 'Bot', 'agent', 'builder', 7, 8, 'rude', NULL);"
    ))
    .unwrap();
    drop(conn);
    assert_eq!(user_version(path), 1);
    "v1-token".to_owned()
}

#[test]
fn version_1_file_is_migrated_with_its_data() {
    let (_dir, path) = temp_db();
    let token = version_1_file(&path);

    let mut store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let world = store.load_world().unwrap();
    assert_eq!(world.next_entity_id, 12);
    let hut = Object {
        origin: Some(ObjectOrigin::unrestricted(UserId::from("u-1"))),
        id: 3,
        owner: UserId::from("u-1"),
        scripted: false,
        touchable: false,
        spec: ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: "hut ⛩".to_owned(),
            shape: Shape::Wedge,
            position: Vec3::new(1.5, 0.0, -2.0),
            rotation: Quat::IDENTITY,
            scale: Vec3::new(2.0, 1.0, 3.0),
            color: Color::new(0.5, 0.25, 0.125, 1.0),
            material: Material::Metal,
            solid: true,
            locked: false,
            text: String::new(),
            seat: false,
            water: false,
            link_group: 0,
        },
    };
    let ball = Object {
        origin: Some(ObjectOrigin::unrestricted(UserId::from("u-2"))),
        id: 11,
        owner: UserId::from("u-2"),
        scripted: false,
        touchable: false,
        spec: ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: String::new(),
            shape: Shape::Sphere,
            position: Vec3::new(0.0, 4.0, 0.0),
            rotation: Quat::IDENTITY,
            scale: Vec3::ONE,
            color: Color::new(1.0, 1.0, 1.0, 0.5),
            material: Material::Glass,
            solid: false,
            locked: true,
            text: String::new(),
            seat: false,
            water: false,
            link_group: 0,
        },
    };
    assert_eq!(world.objects, vec![hut.clone(), ball.clone()]);
    let users = store.users().unwrap();
    assert_eq!(users.len(), 2);
    assert_eq!(store.user_by_token(&token).unwrap().unwrap().id, UserId::from("u-1"));
    assert_eq!((users[1].name.as_str(), users[1].role), ("Bot", Role::Builder));
    assert_eq!(users[1].banned.as_deref(), Some("rude"));
    assert!(!users[1].has_token);
    assert!(store.load_scripts().unwrap().is_empty());

    // The new columns and tables work on the migrated file.
    let mut signed = hut.clone();
    signed.spec.text = "Welcome 🏠".to_owned();
    signed.spec.seat = true;
    store.save_objects(std::slice::from_ref(&signed), &[], 12).unwrap();
    store.save_script(11, "function on_touch() end").unwrap();
    store.save_script_data(11, &data(&[("n", StoredValue::Number(1.0))])).unwrap();
    drop(store);

    let store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, vec![signed, ball]);
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(11, "function on_touch() end", data(&[("n", StoredValue::Number(1.0))]))]
    );
}

/// The schema and every row of the file, for comparing two states of it.
/// Whether an old dumped row is still in `after`. A `users` row may have
/// gained V14's `last_banned_ms` column, `Integer(0)`, at its end; a `table users`
/// line, its definition.
fn survived(after: &[String], row: &str) -> bool {
    if after.iter().any(|l| l == row) {
        return true;
    }
    if row.starts_with("users: ") {
        return after.iter().any(|l| *l == format!("{row}, Integer(0)"));
    }
    row.starts_with("table users") && after.iter().any(|l| l.starts_with("table users"))
}

fn dump(path: &Path) -> Vec<String> {
    let conn = raw(path);
    let mut out: Vec<String> = conn
        .prepare(
            "SELECT type || ' ' || name || ' ' || coalesce(sql, '') FROM sqlite_master \
             ORDER BY name",
        )
        .unwrap()
        .query_map([], |r| r.get(0))
        .unwrap()
        .collect::<Result<_, _>>()
        .unwrap();
    for table in ["meta", "objects", "users", "scripts", "script_data"] {
        let mut stmt = conn.prepare(&format!("SELECT * FROM {table}")).unwrap();
        let columns = stmt.column_count();
        let rows = stmt
            .query_map([], |r| {
                let values: Vec<String> = (0..columns)
                    .map(|i| format!("{:?}", r.get::<_, rusqlite::types::Value>(i).unwrap()))
                    .collect();
                Ok(format!("{table}: {}", values.join(", ")))
            })
            .unwrap()
            .collect::<Result<Vec<_>, _>>()
            .unwrap();
        out.extend(rows);
    }
    out.push(format!("user_version {}", user_version(path)));
    out
}

#[test]
fn newest_file_opens_unchanged() {
    let (_dir, path) = temp_db();
    {
        let mut store = Store::open(&path).unwrap();
        let mut o = object(1);
        o.spec.text = "sign".to_owned();
        o.spec.seat = true;
        o.spec.water = true;
        store.save_objects(&[o], &[], 2).unwrap();
        store.create_user("Ada", ClientKind::Human, Role::Owner, 1).unwrap();
        store.save_script(1, "s").unwrap();
        store.save_script_data(1, &awkward_data()).unwrap();
    }
    let before = dump(&path);
    assert!(before.contains(&format!("user_version {}", schema::MIGRATIONS.len())));
    for _ in 0..2 {
        let store = Store::open(&path).unwrap();
        store.load_world().unwrap();
        store.load_scripts().unwrap();
        drop(store);
        assert_eq!(dump(&path), before);
    }
}

/// Builds a file at schema version 2 by running only the first two
/// migrations, with a sign that has floating text and a script with data.
fn version_2_file(path: &Path) {
    let mut conn = raw(path);
    schema::migrate(&mut conn, &schema::MIGRATIONS[..2]).unwrap();
    conn.execute_batch(
        "INSERT INTO meta VALUES ('next_entity_id', 6);
         INSERT INTO objects VALUES (5, 'u-1', 'bench', 'box', 1.0, 0.25, 2.0,
             0.0, 0.0, 0.0, 1.0, 2.0, 0.5, 0.5, 0.5, 0.25, 0.125, 1.0, 'matte', 1, 0, 'Rest');
         INSERT INTO scripts VALUES (5, 'function on_touch() end');
         INSERT INTO script_data VALUES (5, 'n', 'number', 2.5);",
    )
    .unwrap();
    drop(conn);
    assert_eq!(user_version(path), 2);
}

#[test]
fn version_2_file_is_migrated_with_its_data() {
    let (_dir, path) = temp_db();
    version_2_file(&path);
    let before = dump(&path);

    let mut store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let bench = Object {
        origin: Some(ObjectOrigin::unrestricted(UserId::from("u-1"))),
        id: 5,
        owner: UserId::from("u-1"),
        scripted: false,
        touchable: false,
        spec: ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: "bench".to_owned(),
            shape: Shape::Box,
            position: Vec3::new(1.0, 0.25, 2.0),
            rotation: Quat::IDENTITY,
            scale: Vec3::new(2.0, 0.5, 0.5),
            color: Color::new(0.5, 0.25, 0.125, 1.0),
            material: Material::Matte,
            solid: true,
            locked: false,
            text: "Rest".to_owned(),
            seat: false,
            water: false,
            link_group: 0,
        },
    };
    let world = store.load_world().unwrap();
    assert_eq!(world.objects, vec![bench.clone()]);
    assert_eq!(world.next_entity_id, 6);
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(5, "function on_touch() end", data(&[("n", StoredValue::Number(2.5))]))]
    );
    // Only the schema changed: every old row is still there, each with new
    // seat and water columns of 0.
    let after = dump(&path);
    let old_rows: Vec<&String> = before
        .iter()
        .filter(|l| {
            !l.starts_with("table objects")
                && !l.starts_with("objects:")
                && !l.starts_with("user_version")
        })
        .collect();
    for row in old_rows {
        assert!(survived(&after, row), "lost {row}");
    }
    assert!(after.iter().any(|l| l.starts_with("objects: Integer(5)") && l.contains("Integer(0)")));

    // The column can be set and survives a reopen; the CHECK holds.
    let mut seat = bench.clone();
    seat.spec.seat = true;
    store.save_objects(std::slice::from_ref(&seat), &[], 6).unwrap();
    drop(store);
    let store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, vec![seat]);
    assert!(store.conn.execute("UPDATE objects SET seat = 2", []).is_err());
}

/// Builds a file at schema version 3 (M6 to M10): a seat and a script.
fn version_3_file(path: &Path) {
    let mut conn = raw(path);
    schema::migrate(&mut conn, &schema::MIGRATIONS[..3]).unwrap();
    conn.execute_batch(
        "INSERT INTO meta VALUES ('next_entity_id', 8);
         INSERT INTO objects VALUES (7, 'u-2', 'pool', 'cylinder', 3.0, 0.4, -2.0,
             0.0, 0.0, 0.0, 1.0, 4.0, 0.8, 4.0, 0.2, 0.4, 0.8, 0.5, 'glass', 0, 0, '', 1);
         INSERT INTO scripts VALUES (7, 'function on_sit() end');",
    )
    .unwrap();
    drop(conn);
    assert_eq!(user_version(path), 3);
}

#[test]
fn version_3_file_is_migrated_with_its_data() {
    let (_dir, path) = temp_db();
    version_3_file(&path);
    let before = dump(&path);

    let mut store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let pool = Object {
        origin: Some(ObjectOrigin::unrestricted(UserId::from("u-2"))),
        id: 7,
        owner: UserId::from("u-2"),
        scripted: false,
        touchable: false,
        spec: ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: "pool".to_owned(),
            shape: Shape::Cylinder,
            position: Vec3::new(3.0, 0.4, -2.0),
            rotation: Quat::IDENTITY,
            scale: Vec3::new(4.0, 0.8, 4.0),
            color: Color::new(0.2, 0.4, 0.8, 0.5),
            material: Material::Glass,
            solid: false,
            locked: false,
            text: String::new(),
            seat: true,
            water: false,
            link_group: 0,
        },
    };
    let world = store.load_world().unwrap();
    assert_eq!(world.objects, vec![pool.clone()]);
    assert_eq!(world.next_entity_id, 8);
    assert_eq!(store.load_scripts().unwrap(), vec![script(7, "function on_sit() end", data(&[]))]);
    let after = dump(&path);
    for row in before.iter().filter(|l| {
        !l.starts_with("table objects")
            && !l.starts_with("objects:")
            && !l.starts_with("user_version")
    }) {
        assert!(survived(&after, row), "lost {row}");
    }

    // The new column can be set and survives a reopen; the CHECK holds.
    let mut water = pool.clone();
    water.spec.water = true;
    store.save_objects(std::slice::from_ref(&water), &[], 8).unwrap();
    drop(store);
    let store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, vec![water]);
    assert!(store.conn.execute("UPDATE objects SET water = 2", []).is_err());
}

#[test]
fn water_round_trips() {
    let mut store = Store::open_in_memory().unwrap();
    let objects: Vec<Object> = (1..=4)
        .map(|id| {
            let mut o = object(id);
            o.spec.water = id % 2 == 1;
            o
        })
        .collect();
    store.save_objects(&objects, &[], 5).unwrap();
    assert_eq!(store.load_world().unwrap().objects, objects);

    let mut changed = objects[0].clone();
    changed.spec.water = false;
    store.save_objects(std::slice::from_ref(&changed), &[], 5).unwrap();
    assert_eq!(store.load_world().unwrap().objects[0], changed);
}

#[test]
fn seats_round_trip() {
    let mut store = Store::open_in_memory().unwrap();
    let objects: Vec<Object> = (1..=4)
        .map(|id| {
            let mut o = object(id);
            o.spec.seat = id % 2 == 0;
            o
        })
        .collect();
    store.save_objects(&objects, &[], 5).unwrap();
    assert_eq!(store.load_world().unwrap().objects, objects);

    // An update clears the flag again.
    let mut changed = objects[1].clone();
    changed.spec.seat = false;
    store.save_objects(std::slice::from_ref(&changed), &[], 5).unwrap();
    assert_eq!(store.load_world().unwrap().objects[1], changed);
}

#[test]
fn two_handles_share_scripts() {
    let (_dir, path) = temp_db();
    let mut server = Store::open(&path).unwrap();
    server.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    server.save_script(1, "door").unwrap();
    server.save_script_data(1, &data(&[("open", StoredValue::Bool(true))])).unwrap();

    // The host CLI opens the same file while the server runs.
    let mut cli = Store::open(&path).unwrap();
    assert_eq!(
        cli.load_scripts().unwrap(),
        vec![script(1, "door", data(&[("open", StoredValue::Bool(true))]))]
    );
    let (user, _) = cli.create_user("scout", ClientKind::Agent, Role::Builder, 10).unwrap();
    cli.save_objects(&[], &[1], 3).unwrap();

    // The server keeps working on the same file and sees the CLI's changes.
    assert_eq!(server.user(&user.id).unwrap().unwrap().name, "scout");
    assert!(server.load_scripts().unwrap().is_empty());
    server.save_script(2, "lamp").unwrap();
    server.save_script_data(2, &data(&[("on", StoredValue::Bool(false))])).unwrap();
    assert!(server.delete_script(2).unwrap());
    server.save_script(2, "lamp v2").unwrap();
    assert_eq!(cli.load_scripts().unwrap(), vec![script(2, "lamp v2", vec![])]);
}

fn item(id: EntityId, owner: &str, objects: usize) -> InventoryItem {
    InventoryItem {
        script_keys: Vec::new(),
        scripted_members: Vec::new(),
        touchable_members: Vec::new(),
        id,
        owner: UserId::from(owner),
        creator: UserId::from("maker"),
        copy: true,
        transfer: true,
        modify: true,
        worn_at: None,
        fit_position: Vec3::ZERO,
        fit_rotation: Quat::IDENTITY,
        fit_scale: Vec3::ONE,
        run_while_worn: true,
        scripted: false,
        touchable: false,
        name: format!("item {id}"),
        objects: (0..objects)
            .map(|i| ObjectSpec {
                name: format!("part {i}"),
                shape: if i % 2 == 0 { Shape::Cone } else { Shape::Cylinder },
                position: Vec3::new(i as f32 - 1.5, 0.25, -0.75),
                rotation: Quat::from_rotation_y(0.5 * i as f32),
                color: Color::new(0.1, 0.2, 0.3, 0.4),
                material: Material::Metal,
                text: "hi\nthere".to_owned(),
                seat: i == 1,
                water: i == 2,
                ..ObjectSpec::default()
            })
            .collect(),
    }
}

#[test]
fn inventories_round_trip_through_disk() {
    let (_dir, path) = temp_db();
    let items = vec![item(5, "alice", 3), item(6, "bob", 1), item(9, "alice", 2)];
    {
        let mut store = Store::open(&path).unwrap();
        store.save_world(&[], &[], &items, &[], 4).unwrap();
    }
    let loaded = Store::open(&path).unwrap().load_world().unwrap();
    assert_eq!(loaded.inventories, items);
    assert_eq!(loaded.next_entity_id, 10, "the counter is above every item id");
}

#[test]
fn inventory_upserts_replace_all_objects_and_deletes_remove_them() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_world(&[], &[], &[item(5, "alice", 3), item(6, "bob", 2)], &[], 7).unwrap();
    // Fewer objects, a new name and owner.
    let mut changed = item(5, "carol", 1);
    changed.name = "renamed".to_owned();
    store.save_world(&[], &[], std::slice::from_ref(&changed), &[6, 99], 7).unwrap();
    assert_eq!(store.load_world().unwrap().inventories, vec![changed]);
    assert_eq!(count(&store, "SELECT count(*) FROM inventory_objects"), 1);
}

#[test]
fn item_flags_and_owner_round_trip_and_update() {
    let (_dir, path) = temp_db();
    let mut a = item(5, "alice", 1);
    a.copy = false;
    a.modify = false;
    let b = item(6, "bob", 1);
    {
        let mut store = Store::open(&path).unwrap();
        store.save_world(&[], &[], &[a.clone(), b.clone()], &[], 7).unwrap();
    }
    let mut store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().inventories, vec![a.clone(), b]);
    // The item moves to another owner and the flags change.
    a.owner = UserId::from("carol");
    a.copy = true;
    a.transfer = false;
    store.save_world(&[], &[], std::slice::from_ref(&a), &[], 7).unwrap();
    let loaded = store.load_world().unwrap().inventories;
    assert_eq!(loaded[0], a);
    assert!(!loaded[0].transfer && !loaded[0].modify);
}

#[test]
fn item_fit_round_trips_and_worn_state_is_not_stored() {
    let (_dir, path) = temp_db();
    let mut a = item(5, "alice", 1);
    a.fit_position = Vec3::new(0.25, -0.5, 1.0);
    a.fit_rotation = Quat::from_rotation_y(0.7);
    a.fit_scale = Vec3::new(0.5, 2.0, 1.5);
    a.worn_at = Some(tv_world::AttachPoint::Head);
    {
        let mut store = Store::open(&path).unwrap();
        store.save_world(&[], &[], std::slice::from_ref(&a), &[], 7).unwrap();
        // The fit is updated in place.
        a.fit_position = Vec3::new(0.0, 0.1, 0.2);
        store.save_world(&[], &[], std::slice::from_ref(&a), &[], 7).unwrap();
    }
    let loaded = Store::open(&path).unwrap().load_world().unwrap().inventories;
    assert_eq!(loaded.len(), 1);
    assert_eq!(loaded[0].worn_at, None);
    assert_eq!(loaded[0], InventoryItem { worn_at: None, ..a });
}

#[test]
fn migration_8_gives_existing_items_an_identity_fit() {
    let (_dir, path) = temp_db();
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..7]).unwrap();
        conn.execute_batch(
            "INSERT INTO inventory_items (id, owner, creator, name) VALUES (5, 'a', 'b', 'old');
             INSERT INTO inventory_objects VALUES (5, 0, 'b', 'o', 'box', 0,0,0, 0,0,0,1, 1,1,1,
                 1,1,1,1, 'matte', 1, 0, '', 0, 0, 0);",
        )
        .unwrap();
    }
    assert_eq!(user_version(&path), 7);
    let loaded = Store::open(&path).unwrap().load_world().unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let it = &loaded.inventories[0];
    assert_eq!(it.fit_position, Vec3::ZERO);
    assert_eq!(it.fit_rotation, Quat::IDENTITY);
    assert_eq!(it.fit_scale, Vec3::ONE);
    assert_eq!(it.worn_at, None);
}

#[test]
fn migration_7_gives_existing_items_all_flags() {
    let (_dir, path) = temp_db();
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..6]).unwrap();
        conn.execute_batch(
            "INSERT INTO inventory_items (id, owner, creator, name) VALUES (5, 'a', 'b', 'old');
             INSERT INTO inventory_objects VALUES (5, 0, 'b', 'o', 'box', 0,0,0, 0,0,0,1, 1,1,1,
                 1,1,1,1, 'matte', 1, 0, '', 0, 0, 0);",
        )
        .unwrap();
    }
    assert_eq!(user_version(&path), 6);
    let loaded = Store::open(&path).unwrap().load_world().unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let it = &loaded.inventories[0];
    assert_eq!(it.name, "old");
    assert!(it.copy && it.transfer && it.modify);
}

#[test]
fn an_item_delete_wins_over_an_upsert_in_one_batch() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_world(&[], &[], &[item(5, "alice", 2)], &[5], 6).unwrap();
    assert!(store.load_world().unwrap().inventories.is_empty());
    assert_eq!(count(&store, "SELECT count(*) FROM inventory_objects"), 0);
}

#[test]
fn objects_and_items_are_saved_in_one_transaction() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1), object(2)], &[], 3).unwrap();
    // A take: the object goes, the item arrives.
    store.save_world(&[], &[1], &[item(3, "alice", 1)], &[], 4).unwrap();
    let loaded = store.load_world().unwrap();
    assert_eq!(loaded.objects, vec![object(2)]);
    assert_eq!(loaded.inventories.len(), 1);
    // A failing batch (item id 0) changes nothing at all.
    store.save_world(&[], &[2], &[item(0, "alice", 1)], &[], 5).unwrap_err();
    assert_eq!(store.load_world().unwrap(), loaded);
}

#[test]
fn a_version_5_file_is_migrated_and_gets_empty_inventories() {
    let (_dir, path) = temp_db();
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..5]).unwrap();
    }
    assert_eq!(user_version(&path), 5);
    let mut store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    assert!(store.load_world().unwrap().inventories.is_empty());
    store.save_world(&[], &[], &[item(1, "a", 2)], &[], 2).unwrap();
    assert_eq!(store.load_world().unwrap().inventories.len(), 1);
}
// ---- scripts of items (SPEC 19.6) ----

#[test]
fn run_while_worn_round_trips_and_script_flags_are_not_stored() {
    let (_dir, path) = temp_db();
    let mut a = item(5, "alice", 1);
    a.run_while_worn = false;
    a.scripted = true;
    a.touchable = true;
    let b = item(6, "bob", 1);
    {
        let mut store = Store::open(&path).unwrap();
        store.save_world(&[], &[], &[a.clone(), b.clone()], &[], 7).unwrap();
    }
    let mut store = Store::open(&path).unwrap();
    let loaded = store.load_world().unwrap().inventories;
    assert_eq!(loaded, vec![InventoryItem { scripted: false, touchable: false, ..a.clone() }, b]);
    a.run_while_worn = true;
    store.save_world(&[], &[], std::slice::from_ref(&a), &[], 7).unwrap();
    assert!(store.load_world().unwrap().inventories[0].run_while_worn);
}

#[test]
fn item_scripts_and_data_round_trip_through_disk() {
    let (_dir, path) = temp_db();
    let source = "function on_wear(who)\n  say('hi ' .. who.name)\nend\n";
    {
        let mut store = Store::open(&path).unwrap();
        store.save_objects(&[object(1)], &[], 7).unwrap();
        store.save_world(&[], &[], &[item(5, "alice", 1), item(6, "bob", 1)], &[], 7).unwrap();
        store.save_script(1, "object").unwrap();
        store.save_script(5, source).unwrap();
        store.save_script_data(5, &awkward_data()).unwrap();
        store.save_script(6, "").unwrap();
    }
    let store = Store::open(&path).unwrap();
    let items = store.load_item_scripts().unwrap();
    assert_eq!(items, vec![script(5, source, awkward_data()), script(6, "", vec![])]);
    assert_same_data(&items[0].data, &awkward_data());
    // Each list holds only its own kind.
    assert_eq!(store.load_scripts().unwrap(), vec![script(1, "object", vec![])]);
}

#[test]
fn an_item_script_saved_before_its_item_is_loaded_once_the_item_is() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_script(5, "s").unwrap();
    store.save_script_data(5, &data(&[("k", StoredValue::Bool(true))])).unwrap();
    assert!(store.load_item_scripts().unwrap().is_empty());
    assert_eq!(store.load_world().unwrap().next_entity_id, 6, "the id is never reused");
    store.save_world(&[], &[], &[item(5, "alice", 1)], &[], 6).unwrap();
    assert_eq!(
        store.load_item_scripts().unwrap(),
        vec![script(5, "s", data(&[("k", StoredValue::Bool(true))]))]
    );
}

#[test]
fn deleting_an_item_deletes_its_script_and_data() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_world(&[], &[], &[item(5, "alice", 1), item(6, "alice", 1)], &[], 7).unwrap();
    store.save_script(5, "a").unwrap();
    store.save_script(6, "b").unwrap();
    store.save_script_data(5, &data(&[("n", StoredValue::Number(2.0))])).unwrap();
    store.save_world(&[], &[], &[], &[5], 7).unwrap();
    assert_eq!(store.load_item_scripts().unwrap(), vec![script(6, "b", vec![])]);
    assert_eq!(count(&store, "SELECT count(*) FROM scripts WHERE object = 5"), 0);
    assert_eq!(count(&store, "SELECT count(*) FROM script_data WHERE object = 5"), 0);
}

#[test]
fn a_moved_script_keeps_its_data_under_the_new_id() {
    // A take: the host saves the object's script and data under the item's
    // id; the flush then deletes the object, and its script with it.
    let mut store = Store::open_in_memory().unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    store.save_script(1, "src").unwrap();
    let kept = data(&[("count", StoredValue::Number(3.0))]);
    store.save_script_data(1, &kept).unwrap();
    store.save_script(2, "src").unwrap();
    store.save_script_data(2, &kept).unwrap();
    store.save_world(&[], &[1], &[item(2, "alice", 1)], &[], 3).unwrap();
    assert!(store.load_scripts().unwrap().is_empty());
    assert_eq!(store.load_item_scripts().unwrap(), vec![script(2, "src", kept)]);
}

#[test]
fn migration_9_lets_existing_items_run_while_worn() {
    let (_dir, path) = temp_db();
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..8]).unwrap();
        conn.execute_batch(
            "INSERT INTO inventory_items (id, owner, creator, name) VALUES (5, 'a', 'b', 'old');
             INSERT INTO inventory_objects VALUES (5, 0, 'b', 'o', 'box', 0,0,0, 0,0,0,1, 1,1,1,
                 1,1,1,1, 'matte', 1, 0, '', 0, 0, 0);",
        )
        .unwrap();
    }
    assert_eq!(user_version(&path), 8);
    let store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    let it = &store.load_world().unwrap().inventories[0];
    assert!(it.run_while_worn && !it.scripted && !it.touchable);
    assert!(store.load_item_scripts().unwrap().is_empty());
}

#[test]
fn placed_origins_round_trip_all_flags_groups_scripts_and_legacy_absence() {
    let (_dir, path) = temp_db();
    let mut objects: Vec<_> = (0..8)
        .map(|flags| {
            let mut o = object(flags + 1);
            o.origin = Some(ObjectOrigin {
                creator: "original maker".into(),
                copy: flags & 1 != 0,
                transfer: flags & 2 != 0,
                modify: flags & 4 != 0,
            });
            o.spec.link_group = 90;
            o.spec.locked = flags & 1 == 0;
            o.spec.texture = "picture.png".into();
            o.spec.mesh = "model.glb".into();
            o
        })
        .collect();
    objects.push(object(10)); // Absence remains a valid legacy representation.
    {
        let mut store = Store::open(&path).unwrap();
        store.save_objects(&objects, &[], 91).unwrap();
        store.save_script(1, "function on_touch() end").unwrap();
        store.save_script_data(1, &data(&[("n", StoredValue::Number(7.0))])).unwrap();
    }
    let mut store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, objects);
    let scripts = store.load_scripts().unwrap();
    assert_eq!(
        scripts,
        vec![script(1, "function on_touch() end", data(&[("n", StoredValue::Number(7.0))]))]
    );
    let before = store.load_world().unwrap();
    // A failed take cannot delete an origin, script or stored value.
    assert!(store.save_world(&[], &[1], &[item(0, "holder", 1)], &[], 92).is_err());
    assert_eq!(store.load_world().unwrap(), before);
    assert_eq!(store.load_scripts().unwrap(), scripts);
    // A failed placement also rolls back its origin and item removal.
    let existing_item = item(92, "holder", 1);
    store.save_world(&[], &[], std::slice::from_ref(&existing_item), &[], 93).unwrap();
    let before = store.load_world().unwrap();
    let mut replacement = objects[0].clone();
    replacement.origin.as_mut().unwrap().copy = true;
    assert!(store.save_world(&[replacement.clone(), object(0)], &[], &[], &[92], 94).is_err());
    assert_eq!(store.load_world().unwrap(), before);
    store.save_objects(std::slice::from_ref(&replacement), &[], 93).unwrap();
    objects[0] = replacement;
    drop(store);
    let store = Store::open(&path).unwrap();
    assert_eq!(store.load_world().unwrap().objects, objects);
    assert_eq!(store.load_scripts().unwrap(), scripts);
}

#[test]
fn migration_13_uses_stored_owners_preserves_locks_inventory_and_scripts() {
    let (_dir, path) = temp_db();
    version_1_file(&path);
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..12]).unwrap();
        conn.execute_batch(
            "UPDATE objects SET link_group = 44;
             INSERT INTO inventory_items (id, owner, creator, name, copy, transfer, modify)
                 VALUES (20, 'u-2', 'different maker', 'old item', 0, 0, 0);
             INSERT INTO inventory_objects VALUES (20, 0, 'different maker', 'o', 'box',
                 0,0,0, 0,0,0,1, 1,1,1, 1,1,1,1, 'matte', 1,0,'',0,0,0,'','');
             INSERT INTO scripts VALUES (3, 'old source');
             INSERT INTO script_data VALUES (3, 'key', 'text', 'old value');",
        )
        .unwrap();
    }
    let before = dump(&path);
    let store = Store::open(&path).unwrap();
    let loaded = store.load_world().unwrap();
    assert_eq!(loaded.objects.len(), 2);
    for o in &loaded.objects {
        assert_eq!(o.origin, Some(ObjectOrigin::unrestricted(o.owner.clone())));
        assert_eq!(o.spec.link_group, 44);
        assert_eq!(o.spec.locked, o.id == 11);
    }
    let i = &loaded.inventories[0];
    assert_eq!(i.creator.as_str(), "different maker");
    assert!(!i.copy && !i.transfer && !i.modify);
    assert_eq!(
        store.load_scripts().unwrap(),
        vec![script(3, "old source", data(&[("key", StoredValue::Text("old value".into()))]))]
    );
    let after = dump(&path);
    for line in before.iter().filter(|l| {
        !l.starts_with("table objects")
            && !l.starts_with("objects:")
            && !l.starts_with("user_version")
    }) {
        assert!(survived(&after, line), "lost {line}");
    }
    drop(store);
    assert_eq!(Store::open(&path).unwrap().load_world().unwrap(), loaded);
}

#[test]
fn failed_origin_migration_restores_schema_version_and_every_row() {
    let (_dir, path) = temp_db();
    version_1_file(&path);
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..12]).unwrap();
        // Force the second ALTER to fail after the first has already run.
        conn.execute_batch("ALTER TABLE objects ADD COLUMN origin_transfer TEXT;").unwrap();
    }
    let before = dump(&path);
    assert!(Store::open(&path).is_err());
    assert_eq!(user_version(&path), 12);
    assert_eq!(dump(&path), before);
}

#[test]
fn origin_boolean_constraints_reject_corrupt_values() {
    let mut store = Store::open_in_memory().unwrap();
    let mut o = object(1);
    o.origin = Some(ObjectOrigin::unrestricted("creator".into()));
    store.save_objects(std::slice::from_ref(&o), &[], 2).unwrap();
    for column in ["origin_copy", "origin_transfer", "origin_modify"] {
        for value in [-1, 2] {
            assert!(
                store.conn.execute(&format!("UPDATE objects SET {column} = ?1"), [value]).is_err()
            );
        }
    }
    assert!(
        store
            .conn
            .execute("UPDATE objects SET origin_creator = NULL, origin_copy = 0", [])
            .is_err()
    );
    assert_eq!(store.load_world().unwrap().objects, vec![o]);
}

#[test]
fn delete_asset_removes_only_that_asset() {
    let mut store = Store::open_in_memory().unwrap();
    store.save_asset("a", "u", "image/png", b"one").unwrap();
    store.save_asset("b", "u", "image/png", b"two").unwrap();
    assert!(store.delete_asset("a").unwrap());
    assert!(!store.delete_asset("a").unwrap());
    let names: Vec<String> = store.load_assets().unwrap().into_iter().map(|a| a.name).collect();
    assert_eq!(names, vec!["b".to_owned()]);
}

/// A store job that panics inside a write transaction (SPEC FOLLOWUP FINDINGS K2): the transaction
/// is dropped during the unwind and rolls back, so nothing of it is stored, the connection is back
/// in autocommit, the write lock is released, and the store keeps working.
#[test]
fn a_panic_inside_a_transaction_rolls_it_back_and_leaves_the_store_usable() {
    let (_dir, path) = temp_db();
    let mut store = Store::open(&path).unwrap();
    store.save_objects(&[object(1)], &[], 2).unwrap();
    let before = store.load_world().unwrap();
    let unwound = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        // The shape of `save_transition`: an immediate transaction, writes, then a panic before
        // the commit.
        let tx = store.conn.transaction_with_behavior(TransactionBehavior::Immediate).unwrap();
        tx.execute("DELETE FROM objects WHERE id = 1", []).unwrap();
        tx.execute(
            "INSERT INTO assets (name, owner, content_type, data) \
             VALUES ('x', 'u', 'image/png', x'00')",
            [],
        )
        .unwrap();
        panic!("injected");
    }));
    assert!(unwound.is_err());
    assert!(store.conn.is_autocommit(), "no transaction is left open");
    assert_eq!(store.load_world().unwrap().objects, before.objects);
    assert!(store.load_assets().unwrap().is_empty());
    // Another connection can take the write lock at once.
    let other = rusqlite::Connection::open(&path).unwrap();
    other.execute_batch("BEGIN IMMEDIATE; COMMIT;").unwrap();
    // The store writes as before, its cached statements included.
    store.save_objects(&[object(2)], &[], 3).unwrap();
    store.save_asset("y", "u", "image/png", b"y").unwrap();
    assert_eq!(store.load_world().unwrap().objects.len(), 2);
    assert_eq!(store.load_assets().unwrap().len(), 1);
}

// ---- invites ----

const DAY_MS: i64 = 86_400_000;

fn invite_store() -> (Store, String, i64) {
    let mut store = Store::open_in_memory().unwrap();
    let (id, code) = store.create_invite("Sam", Role::Builder, 1_000, 1_000 + DAY_MS).unwrap();
    (store, code, id)
}

#[test]
fn migration_15_adds_invites_and_keeps_users() {
    let (_dir, path) = temp_db();
    {
        let mut conn = raw(&path);
        schema::migrate(&mut conn, &schema::MIGRATIONS[..14]).unwrap();
        conn.execute_batch(
            "INSERT INTO users (id, name, kind, role, created_ms, last_seen_ms, banned, \
             token_sha256, last_banned_ms) VALUES ('u1', 'Ada', 'human', 'owner', 5, 6, NULL, 'abc', 0);",
        )
        .unwrap();
    }
    assert_eq!(user_version(&path), 14);
    let mut store = Store::open(&path).unwrap();
    assert_eq!(user_version(&path), schema::MIGRATIONS.len() as i64);
    assert!(schema::MIGRATIONS.len() >= 15);
    let users = store.users().unwrap();
    assert_eq!(users.len(), 1);
    assert_eq!(users[0].name, "Ada");
    assert_eq!(users[0].role, Role::Owner);
    assert!(store.list_invites(0).unwrap().is_empty());
    let (_, code) = store.create_invite("", Role::Visitor, 1, 2).unwrap();
    store.redeem_invite(&code, "Sam", ClientKind::Human, 1).unwrap();
    assert_eq!(store.users().unwrap().len(), 2);
}

#[test]
fn invite_code_has_prefix_and_url_safe_base64() {
    let (_store, code, _) = invite_store();
    let body = code.strip_prefix(INVITE_PREFIX).expect("prefix");
    assert_eq!(INVITE_PREFIX, "tvinv_");
    assert_eq!(body.len(), 43, "32 bytes, unpadded");
    assert!(body.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_'));
    let (mut store, other, _) = invite_store();
    assert_ne!(code, other);
    let (_, again) = store.create_invite("", Role::Visitor, 1, 2).unwrap();
    assert_ne!(other, again);
}

#[test]
fn create_list_and_revoke_invites() {
    let mut store = Store::open_in_memory().unwrap();
    let (a, _) = store.create_invite("Sam", Role::Builder, 100, 200).unwrap();
    let (b, _) = store.create_invite("", Role::Visitor, 110, 1_000).unwrap();
    let (c, _) = store.create_invite("later", Role::Visitor, 120, 1_000).unwrap();
    assert!(a < b && b < c);
    store.revoke_invite(c, 130).unwrap();

    let list = store.list_invites(150).unwrap();
    assert_eq!(list.len(), 3);
    assert_eq!(
        list[0],
        InviteRecord {
            id: a,
            note: "Sam".to_owned(),
            role: Role::Builder,
            created_ms: 100,
            expires_ms: 200,
            state: InviteState::Open,
        }
    );
    assert_eq!(list[1].note, "");
    assert_eq!(list[1].state, InviteState::Open);
    assert_eq!(list[2].state, InviteState::Revoked { at_ms: 130 });
    // Expiry is computed from the clock given.
    let later = store.list_invites(200).unwrap();
    assert_eq!(later[0].state, InviteState::Expired);
    assert_eq!(later[1].state, InviteState::Open);
}

#[test]
fn revoke_reports_each_case_distinctly() {
    let (mut store, code, id) = invite_store();
    assert!(matches!(store.revoke_invite(id + 99, 5), Err(InviteError::NotFound)));
    store.revoke_invite(id, 5).unwrap();
    assert!(matches!(store.revoke_invite(id, 6), Err(InviteError::AlreadyRevoked)));
    // The first revocation time stands.
    assert_eq!(store.list_invites(7).unwrap()[0].state, InviteState::Revoked { at_ms: 5 });
    assert!(matches!(
        store.redeem_invite(&code, "Sam", ClientKind::Human, 10),
        Err(InviteError::Revoked)
    ));

    let (id2, code2) = store.create_invite("", Role::Visitor, 1, 100).unwrap();
    store.redeem_invite(&code2, "Kim", ClientKind::Human, 10).unwrap();
    assert!(matches!(store.revoke_invite(id2, 11), Err(InviteError::AlreadyRedeemed)));
}

#[test]
fn redeeming_makes_a_user_with_the_invites_role_and_a_working_token() {
    for role in [Role::Visitor, Role::Builder] {
        let mut store = Store::open_in_memory().unwrap();
        let (id, code) = store.create_invite("Sam", role, 1_000, 9_000).unwrap();
        let (user, token) = store.redeem_invite(&code, "Sam W", ClientKind::Agent, 2_000).unwrap();
        assert_eq!(user.role, role);
        assert_eq!(user.name, "Sam W");
        assert_eq!(user.kind, ClientKind::Agent);
        assert_eq!(user.created_ms, 2_000);
        assert!(user.has_token && user.banned.is_none());
        assert_eq!(store.user_by_token(&token).unwrap(), Some(user.clone()));
        assert_eq!(store.user(&user.id).unwrap(), Some(user.clone()));
        // The invite's code is not a login token.
        assert_eq!(store.user_by_token(&code).unwrap(), None);
        let list = store.list_invites(2_001).unwrap();
        assert_eq!(list[0].id, id);
        assert_eq!(list[0].state, InviteState::Redeemed { by: user.id, at_ms: 2_000 });
    }
}

#[test]
fn redeem_refusals_are_distinct_and_change_nothing() {
    let mut store = Store::open_in_memory().unwrap();
    let (expired_id, expired) = store.create_invite("e", Role::Visitor, 100, 200).unwrap();
    let (revoked_id, revoked) = store.create_invite("r", Role::Visitor, 100, 10_000).unwrap();
    store.revoke_invite(revoked_id, 150).unwrap();
    let (_, spent) = store.create_invite("s", Role::Visitor, 100, 10_000).unwrap();
    store.redeem_invite(&spent, "First", ClientKind::Human, 160).unwrap();
    let before = store.users().unwrap();

    let go = |store: &mut Store, code: &str, now| {
        store.redeem_invite(code, "Late", ClientKind::Human, now)
    };
    assert!(matches!(go(&mut store, "tvinv_nope", 170), Err(InviteError::NotFound)));
    assert!(matches!(go(&mut store, "", 170), Err(InviteError::NotFound)));
    assert!(matches!(go(&mut store, &expired, 200), Err(InviteError::Expired)));
    assert!(matches!(go(&mut store, &revoked, 170), Err(InviteError::Revoked)));
    assert!(matches!(go(&mut store, &spent, 170), Err(InviteError::AlreadyRedeemed)));
    // Just before the expiry it still works.
    assert_eq!(store.users().unwrap(), before, "no refusal created a user");
    assert_eq!(store.list_invites(170).unwrap()[0].id, expired_id);
    store.redeem_invite(&expired, "Early", ClientKind::Human, 199).unwrap();
}

#[test]
fn an_invite_redeems_only_once() {
    let (mut store, code, _) = invite_store();
    let (first, _) = store.redeem_invite(&code, "One", ClientKind::Human, 2_000).unwrap();
    assert!(matches!(
        store.redeem_invite(&code, "Two", ClientKind::Human, 2_001),
        Err(InviteError::AlreadyRedeemed)
    ));
    let users = store.users().unwrap();
    assert_eq!(users.len(), 1);
    assert_eq!(users[0].id, first.id);
}

#[test]
fn owner_invites_and_bad_expiry_are_refused() {
    let mut store = Store::open_in_memory().unwrap();
    assert!(matches!(store.create_invite("", Role::Owner, 1, 2), Err(InviteError::OwnerRole)));
    assert!(matches!(store.create_invite("", Role::Visitor, 5, 5), Err(InviteError::BadExpiry)));
    assert!(matches!(store.create_invite("", Role::Visitor, 5, 4), Err(InviteError::BadExpiry)));
    assert!(store.list_invites(0).unwrap().is_empty());
    // The table itself also refuses an owner invite.
    let owner = store.conn.execute(
        "INSERT INTO invites (code_sha256, note, role, created_ms, expires_ms) \
         VALUES ('h', '', 'owner', 1, 2)",
        [],
    );
    assert!(owner.is_err());
}

#[test]
fn racing_redemptions_have_exactly_one_winner() {
    use std::sync::{Arc, Barrier};
    let (_dir, path) = temp_db();
    let code = {
        let mut store = Store::open(&path).unwrap();
        store.create_invite("race", Role::Builder, 1, 1_000_000).unwrap().1
    };
    const THREADS: usize = 8;
    let barrier = Arc::new(Barrier::new(THREADS));
    let handles: Vec<_> = (0..THREADS)
        .map(|i| {
            let (path, code, barrier) = (path.clone(), code.clone(), barrier.clone());
            std::thread::spawn(move || {
                let mut store = Store::open(&path).unwrap();
                barrier.wait();
                store.redeem_invite(&code, &format!("racer {i}"), ClientKind::Human, 10)
            })
        })
        .collect();
    let results: Vec<_> = handles.into_iter().map(|h| h.join().unwrap()).collect();
    let winners = results.iter().filter(|r| r.is_ok()).count();
    assert_eq!(winners, 1, "{results:?}");
    for r in results.iter().filter(|r| r.is_err()) {
        assert!(matches!(r, Err(InviteError::AlreadyRedeemed)), "{r:?}");
    }
    let store = Store::open(&path).unwrap();
    let users = store.users().unwrap();
    assert_eq!(users.len(), 1);
    assert_eq!(
        store.list_invites(11).unwrap()[0].state,
        InviteState::Redeemed { by: users[0].id.clone(), at_ms: 10 }
    );
}

#[test]
fn the_plain_invite_code_is_never_written_to_the_database() {
    let (_dir, path) = temp_db();
    let mut store = Store::open(&path).unwrap();
    let (_, code) = store.create_invite("note", Role::Visitor, 1, 1_000).unwrap();
    let (_, spent) = store.create_invite("spent", Role::Visitor, 1, 1_000).unwrap();
    store.redeem_invite(&spent, "Sam", ClientKind::Human, 5).unwrap();
    let body = |c: &str| c[INVITE_PREFIX.len()..].to_owned();
    // Check the main file and the write-ahead log, with the store still open
    // (so the log holds the writes) and again after it is closed.
    let scan = |path: &Path| {
        let mut wal = path.as_os_str().to_owned();
        wal.push("-wal");
        for file in [path.to_owned(), PathBuf::from(wal)] {
            let Ok(bytes) = std::fs::read(&file) else { continue };
            for c in [&code, &spent] {
                for needle in [c.clone(), body(c)] {
                    assert!(
                        !bytes.windows(needle.len()).any(|w| w == needle.as_bytes()),
                        "code found in {file:?}"
                    );
                }
            }
        }
    };
    scan(&path);
    drop(store);
    scan(&path);
    let stored: String = raw(&path)
        .query_row("SELECT code_sha256 FROM invites WHERE id = 1", [], |r| r.get(0))
        .unwrap();
    assert_eq!(stored, token_digest(&code));
}

#[test]
fn data_version_changes_only_when_another_connection_writes() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("world.db");
    let mut mine = Store::open(&path).unwrap();
    let mut cli = Store::open(&path).unwrap();
    let (user, _) = mine.create_user("a", ClientKind::Human, Role::Builder, 1).unwrap();
    let before = mine.data_version().unwrap();
    // Its own writes are not changes "under" it.
    mine.touch_user(&user.id, None, 5).unwrap();
    assert_eq!(mine.data_version().unwrap(), before);
    assert_eq!(mine.data_version().unwrap(), before);
    // What `user ban` does from another process.
    cli.ban(&user.id, "x").unwrap();
    assert_ne!(mine.data_version().unwrap(), before);
    let after = mine.data_version().unwrap();
    assert_eq!(mine.data_version().unwrap(), after);
    assert_eq!(mine.user(&user.id).unwrap().unwrap().banned.as_deref(), Some("x"));
}

#[cfg(unix)]
#[test]
fn the_database_and_its_side_files_are_private_and_a_looser_one_is_tightened() {
    use std::os::unix::fs::PermissionsExt;
    let mode = |p: &std::path::Path| std::fs::metadata(p).unwrap().permissions().mode() & 0o777;
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("world.db");
    let store = Store::open(&path).unwrap();
    assert_eq!(mode(&path), 0o600);
    for suffix in ["-wal", "-shm"] {
        let side = dir.path().join(format!("world.db{suffix}"));
        if side.exists() {
            assert_eq!(mode(&side), 0o600, "{suffix}");
        }
    }
    drop(store);
    std::fs::set_permissions(&path, std::fs::Permissions::from_mode(0o664)).unwrap();
    let _store = Store::open(&path).unwrap();
    assert_eq!(mode(&path), 0o600);
}
