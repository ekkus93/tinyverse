//! Random sequences keep the lasting properties of preview and commit
//! (DESIGN_PREVIEW_COMMIT 9, Q6). Random worlds run random sequences of every
//! command, ticks and host calls; after every step:
//!
//! - a command's `apply` returns what `preview` then `commit` returns on a
//!   copy, and leaves the same world, revisions and change counts included;
//! - the incremental collision grid equals a full rebuild;
//! - revisions only move forward: no change count goes down, every entry
//!   that changed has a newer revision, and a container whose count did not
//!   move did not change;
//! - a preview made before the step is refused, with the world unchanged, if
//!   the step wrote something it read, and otherwise commits to exactly what
//!   the same command would do now.
//!
//! The fixed tests at the end check outcomes the random runs reach too
//! rarely, with the values the code before preview and commit produced.

use std::collections::BTreeMap;

use super::stale::{Snapshot, snapshot};
use super::*;
use crate::error::WorldError;
use crate::types::{AttachPoint, ChatChannel, Color, ObjectPatch, Shape, UserId};
use crate::world::Presence;
use crate::world::draft::{Draft, Read, StaleError};

/// A few lines of xorshift: deterministic, no dependency.
struct Rng(u64);

impl Rng {
    fn new(seed: u64) -> Self {
        Rng(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15) | 1)
    }

    fn next(&mut self) -> u64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        self.0
    }

    fn below(&mut self, n: u64) -> u64 {
        self.next() % n.max(1)
    }

    fn chance(&mut self, one_in: u64) -> bool {
        self.below(one_in) == 0
    }

    fn flag(&mut self) -> bool {
        self.chance(2)
    }

    /// Uniform in `lo..hi`.
    fn range(&mut self, lo: f32, hi: f32) -> f32 {
        lo + (self.next() >> 40) as f32 / (1u64 << 24) as f32 * (hi - lo)
    }

    fn vec(&mut self, half: f32) -> Vec3 {
        Vec3::new(self.range(-half, half), self.range(0.0, half / 3.0), self.range(-half, half))
    }

    fn pick<T: Clone>(&mut self, items: &[T]) -> Option<T> {
        (!items.is_empty()).then(|| items[self.below(items.len() as u64) as usize].clone())
    }
}

const USERS: [&str; 6] = ["own", "b1", "b2", "vis", "bot", "ghost"];

fn role_of(user: &str) -> Role {
    match user {
        "own" => Role::Owner,
        "vis" => Role::Visitor,
        _ => Role::Builder,
    }
}

fn join_request(user: &str) -> JoinRequest {
    let mut req = request(user, user, role_of(user));
    if user == "bot" {
        req.kind = ClientKind::Agent;
    }
    req
}

fn random_color(rng: &mut Rng) -> Color {
    // Now and then out of range, which is refused.
    let top = if rng.chance(20) { 1.5 } else { 1.0 };
    Color::new(rng.range(0.0, top), rng.range(0.0, 1.0), rng.range(0.0, 1.0), 1.0)
}

fn random_spec(rng: &mut Rng) -> ObjectSpec {
    let shapes = [Shape::Box, Shape::Sphere, Shape::Cylinder, Shape::Plane, Shape::Wedge];
    ObjectSpec {
        name: if rng.chance(3) { String::new() } else { format!("thing{}", rng.below(9)) },
        shape: rng.pick(&shapes).unwrap(),
        position: rng.vec(10.0),
        scale: if rng.chance(25) {
            Vec3::splat(100.0) // too big: refused
        } else {
            Vec3::new(rng.range(0.2, 3.0), rng.range(0.2, 2.0), rng.range(0.2, 3.0))
        },
        rotation: Quat::from_rotation_y(rng.range(0.0, 6.3)),
        color: random_color(rng),
        solid: rng.chance(3),
        seat: rng.chance(3),
        locked: rng.chance(6),
        water: rng.chance(12),
        text: if rng.chance(4) { "hello".to_owned() } else { String::new() },
        link_group: if rng.chance(8) { 99 } else { 0 },
        ..ObjectSpec::default()
    }
}

fn random_patch(rng: &mut Rng) -> ObjectPatch {
    let mut patch = ObjectPatch::default();
    // One to three fields; a seat moves its occupant, an unseat stands it.
    for _ in 0..=rng.below(3) {
        match rng.below(12) {
            0 | 1 => patch.position = Some(rng.vec(10.0)),
            2 => patch.position = Some(Vec3::new(500.0, 0.0, 0.0)), // out of bounds
            3 => patch.rotation = Some(Quat::from_rotation_y(rng.range(0.0, 6.3))),
            4 => patch.scale = Some(Vec3::splat(rng.range(0.2, 3.0))),
            5 => patch.seat = Some(rng.flag()),
            6 => patch.locked = Some(rng.flag()),
            7 => patch.solid = Some(rng.flag()),
            8 => patch.name = Some(if rng.chance(5) { "x".repeat(100) } else { "renamed".into() }),
            9 => patch.color = Some(random_color(rng)),
            10 => patch.shape = Some(Shape::Sphere),
            _ => patch.text = Some(String::new()),
        }
    }
    patch
}

fn object_ids(w: &World) -> Vec<EntityId> {
    w.objects.keys().copied().collect()
}

fn item_ids(w: &World) -> Vec<EntityId> {
    w.inventories.keys().copied().collect()
}

fn avatar_ids(w: &World) -> Vec<EntityId> {
    w.avatars.keys().copied().collect()
}

/// Mostly an id that exists, of any kind; now and then one that does not.
fn any_id(rng: &mut Rng, w: &World) -> EntityId {
    let keys: Vec<EntityId> =
        w.inventories.values().flat_map(|item| item.script_keys.iter().map(|(_, k)| *k)).collect();
    let picked = match rng.below(10) {
        0..=4 => rng.pick(&object_ids(w)),
        5 | 6 => rng.pick(&item_ids(w)),
        7 => rng.pick(&avatar_ids(w)),
        8 => rng.pick(&keys),
        _ => None,
    };
    picked.unwrap_or_else(|| rng.below(w.next_id + 3))
}

fn object_id(rng: &mut Rng, w: &World) -> EntityId {
    if rng.chance(10) { any_id(rng, w) } else { rng.pick(&object_ids(w)).unwrap_or(0) }
}

/// Often a seat someone sits on, if there is one: moving and deleting
/// those is where the rules for sitters apply.
fn seat_or_object(rng: &mut Rng, w: &World) -> EntityId {
    let taken: Vec<EntityId> =
        w.avatars.values().filter_map(|p| p.avatar.transform.seated_on).collect();
    match rng.pick(&taken) {
        Some(seat) if rng.flag() => seat,
        _ => object_id(rng, w),
    }
}

fn item_id(rng: &mut Rng, w: &World) -> EntityId {
    if rng.chance(10) { any_id(rng, w) } else { rng.pick(&item_ids(w)).unwrap_or(0) }
}

fn user(rng: &mut Rng) -> UserId {
    rng.pick(&USERS).unwrap().into()
}

/// Often a user who sits or wears something, if there is one: kicking and
/// banning those is where the avatar stands up and its worn scripts stop.
fn admin_target(rng: &mut Rng, w: &World) -> UserId {
    let busy: Vec<UserId> = w
        .avatars
        .values()
        .filter(|p| p.avatar.transform.seated_on.is_some() || !p.avatar.worn.is_empty())
        .map(|p| p.avatar.user_id.clone())
        .collect();
    match rng.pick(&busy) {
        Some(busy) if rng.flag() => busy,
        _ => user(rng),
    }
}

/// A command of any kind, mostly plausible for the world as it is.
fn random_command(rng: &mut Rng, w: &World, actor: EntityId) -> Command {
    let here = w.avatar(actor).map_or(Vec3::ZERO, |a| a.transform.position);
    let modes = [MoveMode::Walk, MoveMode::Run, MoveMode::Fly];
    let points = [
        AttachPoint::Head,
        AttachPoint::LeftHand,
        AttachPoint::RightHand,
        AttachPoint::Back,
        AttachPoint::Chest,
    ];
    match rng.below(36) {
        0 => {
            // Mostly a short step; sometimes too far, out of the world, where
            // it is (or sits), or towards an object, into or through it.
            let to = match rng.below(10) {
                0 => here + rng.vec(30.0),
                // Read without drawing, so the other choices stay as they were.
                9 if (rng.0 >> 8).is_multiple_of(4) => Vec3::new(f32::NAN, 0.0, 0.0),
                1 => here,
                2 => here + Vec3::new(500.0, 0.0, 0.0),
                3 | 4 => match rng.pick(&object_ids(w)).and_then(|id| w.objects.get(&id)) {
                    Some(o) => {
                        let toward = o.spec.position - here;
                        here + toward.clamp_length_max(rng.range(0.3, 1.5))
                    }
                    None => here,
                },
                _ => here + Vec3::new(rng.range(-0.6, 0.6), 0.0, rng.range(-0.6, 0.6)),
            };
            let mut t = transform(to, rng.pick(&modes).unwrap());
            t.yaw = rng.range(0.0, 360.0);
            Command::AvatarState(t)
        }
        1 => {
            // Anywhere nearby, sometimes out of the world. (Targets inside
            // objects, where a walk finds no way, make the search slow in a
            // debug build: `movement_edge_cases_have_the_expected_outcomes`
            // has that case.)
            let target = match rng.below(12) {
                1 if rng.chance(3) => Vec3::new(500.0, 0.0, 0.0),
                _ => rng.vec(12.0),
            };
            Command::MoveTo { target, mode: rng.pick(&modes).unwrap() }
        }
        2 => Command::Stop,
        3 => Command::Chat {
            channel: if rng.flag() { ChatChannel::Local } else { ChatChannel::World },
            text: match rng.below(8) {
                0 => "   ".to_owned(),
                1 => "y".repeat(600),
                n => format!("message {n}"),
            },
        },
        4 => Command::ChatHistory {
            since_ms: if rng.flag() { 0 } else { T0 + rng.below(60_000) as i64 },
            limit: rng.below(4) as usize,
        },
        5 => Command::ObjectCreate(random_spec(rng)),
        6 => Command::ObjectUpdate { id: seat_or_object(rng, w), patch: random_patch(rng) },
        7 => Command::ObjectDelete { id: seat_or_object(rng, w) },
        8 => {
            let id = seat_or_object(rng, w);
            let mut expected = Draft::new(w).group_of(id);
            match rng.below(5) {
                0 => expected.push(any_id(rng, w)),
                1 => {
                    expected.pop();
                }
                _ => {}
            }
            Command::ObjectDeleteGuarded { id, expected }
        }
        9 => {
            let ids = (0..2 + rng.below(2)).map(|_| object_id(rng, w)).collect();
            Command::ObjectLink { ids }
        }
        10 => Command::ObjectUnlink { id: object_id(rng, w) },
        11 => Command::ObjectDuplicate { id: object_id(rng, w), offset: rng.vec(3.0) },
        12 => Command::InventoryRequest,
        13 => Command::InventoryTake { object_id: object_id(rng, w) },
        14 => Command::InventoryPlace { item_id: item_id(rng, w), position: rng.vec(10.0) },
        15 => Command::InventoryRename {
            item_id: item_id(rng, w),
            name: if rng.chance(5) { String::new() } else { "renamed item".to_owned() },
        },
        16 => Command::InventoryDelete { item_id: item_id(rng, w) },
        17 => Command::InventoryGive {
            item_id: item_id(rng, w),
            avatar_id: rng.pick(&avatar_ids(w)).unwrap_or(0),
        },
        18 => Command::InventorySetFlags {
            item_id: item_id(rng, w),
            copy: rng.flag(),
            transfer: rng.flag(),
            modify: rng.flag(),
        },
        19 | 20 => {
            Command::InventoryWear { item_id: item_id(rng, w), point: rng.pick(&points).unwrap() }
        }
        21 => Command::InventoryTakeOff { item_id: item_id(rng, w) },
        22 => Command::InventoryFit {
            item_id: item_id(rng, w),
            position: Vec3::splat(rng.range(-1.2, 1.2)),
            rotation: Quat::from_rotation_x(rng.range(0.0, 3.0)),
            scale: Vec3::splat(rng.range(0.5, 2.0)),
        },
        23 => Command::InventoryScriptGet { item_id: item_id(rng, w), member: rng.below(3) as u32 },
        24 => Command::InventoryScriptSet {
            item_id: item_id(rng, w),
            member: rng.below(3) as u32,
            source: "on touch".to_owned(),
        },
        25 => Command::InventoryRunWhileWornSet {
            item_id: item_id(rng, w),
            run_while_worn: rng.flag(),
        },
        26 => {
            // Often something someone wears: a member whose script reacts to
            // touch, any member, or one past them.
            let worn: Vec<EntityId> =
                w.inventories.values().filter(|i| i.worn_at.is_some()).map(|i| i.id).collect();
            match rng.pick(&worn) {
                Some(item) if rng.flag() => {
                    let item = &w.inventories[&item];
                    let members = item.objects.len() as u64;
                    let member = match rng.pick(&item.touchable_members) {
                        Some(member) if rng.flag() => member,
                        _ => rng.below(members + 1) as u32,
                    };
                    Command::ObjectTouch { id: item.id, member }
                }
                _ => Command::ObjectTouch { id: any_id(rng, w), member: rng.below(3) as u32 },
            }
        }
        27 | 28 => {
            let seats: Vec<EntityId> =
                w.objects.values().filter(|o| o.spec.seat).map(|o| o.id).collect();
            let id = match rng.pick(&seats) {
                Some(seat) if !rng.chance(3) => seat,
                _ => object_id(rng, w),
            };
            Command::Sit { id }
        }
        29 => Command::Stand,
        30 => Command::ScriptGet { id: object_id(rng, w) },
        31 => Command::ScriptSet {
            id: object_id(rng, w),
            source: if rng.chance(3) { String::new() } else { "script".to_owned() },
        },
        32 => Command::Observe { radius: rng.range(1.0, 40.0) },
        33 => Command::SetAppearance(Appearance {
            body_color: random_color(rng),
            hair_style: "short".to_owned(),
            ..Appearance::default()
        }),
        _ => match rng.below(4) {
            0 => Command::Kick { user_id: admin_target(rng, w), reason: String::new() },
            1 => Command::Ban { user_id: admin_target(rng, w), reason: "go".to_owned() },
            2 => Command::Unban { user_id: user(rng) },
            _ => Command::SetRole {
                user_id: user(rng),
                role: rng.pick(&[Role::Visitor, Role::Builder, Role::Owner]).unwrap(),
            },
        },
    }
}

/// A world with builders, an owner and a visitor, linked groups, seats with
/// someone on one, scripted objects and a worn item with a running script.
fn random_world(rng: &mut Rng) -> World {
    let mut w = world_with(|config| {
        // Small limits now and then, so they are reached.
        if rng.chance(3) {
            config.limits.max_objects = 20;
            config.limits.max_scripted_objects = 5;
            config.limits.max_inventory_items = 4;
        }
        if rng.chance(3) {
            config.chat_history_max = 3;
            config.chat_retention_ms = 5_000;
        }
        if rng.chance(8) {
            config.chat_retention_ms = 0;
        }
        config.worn_scripts = !rng.chance(8);
        // Scripts off now and then. Read without drawing, so that the
        // sequences of the other choices stay as they were.
        config.scripts_enabled = !rng.0.is_multiple_of(10);
    });
    let mut ids = BTreeMap::new();
    for user in USERS.iter().take(5) {
        let id = w.join(join_request(user), T0).expect("join").0;
        place(&mut w, id, Vec3::new(rng.range(-6.0, 6.0), 0.0, rng.range(-6.0, 6.0)), 0.0);
        ids.insert(*user, id);
    }
    let builders = [ids["own"], ids["b1"], ids["b2"], ids["bot"]];
    for _ in 0..12 {
        let by = rng.pick(&builders).unwrap();
        let spec = ObjectSpec { link_group: 0, scale: Vec3::splat(1.0), ..random_spec(rng) };
        let _ = w.apply(by, Command::ObjectCreate(spec), T0);
    }
    let objects = object_ids(&w);
    // Two linked groups, by their owners' world owner.
    for pair in objects.chunks(3).take(2) {
        let _ = w.apply(ids["own"], Command::ObjectLink { ids: pair.to_vec() }, T0);
    }
    // Scripted objects, some reacting to touch.
    for id in objects.iter().step_by(3) {
        let _ = w.set_script_flags(*id, true, rng.flag());
    }
    // A scripted group taken by b1 and worn, its script running.
    let b1 = ids["b1"];
    if let Some(&first) = objects.first() {
        let _ = w.apply(
            ids["own"],
            Command::ObjectUpdate {
                id: first,
                patch: ObjectPatch { locked: Some(false), ..ObjectPatch::default() },
            },
            T0,
        );
        if let Ok(events) = w.apply(ids["own"], Command::InventoryTake { object_id: first }, T0) {
            let item = events.iter().find_map(|e| match &e.kind {
                EventKind::InventoryUpdated(item) => Some(item.id),
                _ => None,
            });
            if let Some(item) = item {
                let _ = w.apply(
                    ids["own"],
                    Command::InventoryGive { item_id: item, avatar_id: b1 },
                    T0,
                );
                let mine: Vec<EntityId> = w.inventory(&"b1".into()).iter().map(|i| i.id).collect();
                for item in mine {
                    let _ = w.apply(
                        b1,
                        Command::InventoryWear { item_id: item, point: AttachPoint::Head },
                        T0,
                    );
                    let _ = w.set_script_flags(item, true, true);
                    // Its second member's script reacts to touch too.
                    if let Some(key) = w.item_script_key(item, 1) {
                        let _ = w.set_script_flags(key, true, true);
                    }
                }
            }
        }
    }
    // And a pair b1 made itself, linked, worn on the chest, both members'
    // scripts running and reacting to touch.
    let at = w.avatar(b1).map_or(Vec3::ZERO, |a| a.transform.position);
    let pair =
        [create(&mut w, b1, spec_at(at + Vec3::Z)), create(&mut w, b1, spec_at(at - Vec3::Z))];
    let _ = w.apply(b1, Command::ObjectLink { ids: pair.to_vec() }, T0);
    if let Ok(events) = w.apply(b1, Command::InventoryTake { object_id: pair[0] }, T0) {
        let item = events.iter().find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        });
        if let Some(item) = item {
            let wear = Command::InventoryWear { item_id: item, point: AttachPoint::Chest };
            let _ = w.apply(b1, wear, T0);
            for member in 0..2 {
                if let Some(key) = w.item_script_key(item, member) {
                    let _ = w.set_script_flags(key, true, true);
                }
            }
        }
    }
    // Someone on a seat.
    let seats: Vec<EntityId> = w.objects.values().filter(|o| o.spec.seat).map(|o| o.id).collect();
    for seat in seats.iter().take(2) {
        for user in ["vis", "b2"] {
            let at = w.objects[seat].spec.position;
            place(&mut w, ids[user], at + Vec3::X, 0.0);
            if w.apply(ids[user], Command::Sit { id: *seat }, T0).is_ok() {
                break;
            }
        }
    }
    let _ =
        w.apply(ids["b2"], Command::Chat { channel: ChatChannel::World, text: "hi".into() }, T0);
    inventory_setup(rng, &mut w, &ids);
    w
}

/// Items for the inventory commands to work on: b1 takes a linked group of
/// three whose members 1 and 2 are scripted (so the item has script keys of
/// its own), forbids copies, and gives it to b2, whose copy is then one of
/// a kind (place and give move it).
fn inventory_setup(rng: &mut Rng, w: &mut World, ids: &BTreeMap<&str, EntityId>) {
    let b1 = ids["b1"];
    // Two such groups: the second stays in the world with the visitor on
    // its seat, for a take that stands a sitter up and allocates script keys.
    let mut group = |w: &mut World| -> Vec<EntityId> {
        let at = Vec3::new(rng.range(-5.0, 5.0), 0.5, rng.range(-5.0, 5.0));
        let members: Vec<EntityId> = (0..3)
            .filter_map(|i| {
                let spec = ObjectSpec { seat: i == 0, ..spec_at(at + Vec3::X * i as f32) };
                let events = w.apply(b1, Command::ObjectCreate(spec), T0).ok()?;
                match &events[0].kind {
                    EventKind::ObjectCreated { object, .. } => Some(object.id),
                    _ => None,
                }
            })
            .collect();
        let _ = w.apply(b1, Command::ObjectLink { ids: members.clone() }, T0);
        for (i, id) in members.iter().enumerate().skip(1) {
            let _ = w.set_script_flags(*id, true, i == 2);
        }
        members
    };
    let members = group(w);
    if let Some(&seat) = group(w).first() {
        let at = w.objects[&seat].spec.position;
        place(w, ids["vis"], at + Vec3::Z, 0.0);
        let _ = w.apply(ids["vis"], Command::Sit { id: seat }, T0);
    }
    let Some(&first) = members.first() else { return };
    let Ok(events) = w.apply(b1, Command::InventoryTake { object_id: first }, T0) else { return };
    let Some(item) = events.iter().find_map(|e| match &e.kind {
        EventKind::InventoryUpdated(item) => Some(item.id),
        _ => None,
    }) else {
        return;
    };
    let flags =
        Command::InventorySetFlags { item_id: item, copy: false, transfer: true, modify: true };
    let _ = w.apply(b1, flags, T0);
    let _ = w.apply(b1, Command::InventoryGive { item_id: item, avatar_id: ids["b2"] }, T0);
}

/// Inventory commands mostly name an item of the actor's, or else they are
/// refused before they do anything interesting. A take often aims at a seat
/// someone sits on, a give now and then at an avatar who is not there.
fn aim_at_own_item(rng: &mut Rng, w: &World, actor: EntityId, command: Command) -> Command {
    let command = match command {
        Command::InventoryTake { .. } if rng.flag() => {
            let taken: Vec<EntityId> =
                w.avatars.values().filter_map(|p| p.avatar.transform.seated_on).collect();
            Command::InventoryTake { object_id: rng.pick(&taken).unwrap_or(0) }
        }
        Command::InventoryGive { item_id, .. } if rng.chance(6) => {
            Command::InventoryGive { item_id, avatar_id: w.next_id + 7 }
        }
        other => other,
    };
    let Some(user) = w.avatar(actor).map(|a| a.user_id.clone()) else { return command };
    let own: Vec<EntityId> = w.inventory(&user).iter().map(|item| item.id).collect();
    let worn: Vec<EntityId> = w
        .inventory(&user)
        .iter()
        .filter(|item| item.worn_at.is_some())
        .map(|item| item.id)
        .collect();
    let Some(mut own) = rng.pick(&own) else { return command };
    if rng.chance(3) {
        return command;
    }
    // What works on worn items mostly names one.
    if matches!(
        command,
        Command::InventoryRunWhileWornSet { .. }
            | Command::InventoryTakeOff { .. }
            | Command::InventoryFit { .. }
    ) && rng.flag()
    {
        own = rng.pick(&worn).unwrap_or(own);
    }
    match command {
        Command::InventoryPlace { position, .. } => {
            Command::InventoryPlace { item_id: own, position }
        }
        Command::InventoryRename { name, .. } => Command::InventoryRename { item_id: own, name },
        Command::InventoryDelete { .. } if rng.flag() => Command::InventoryDelete { item_id: own },
        Command::InventoryGive { avatar_id, .. } => {
            Command::InventoryGive { item_id: own, avatar_id }
        }
        Command::InventorySetFlags { copy, transfer, modify, .. } => {
            Command::InventorySetFlags { item_id: own, copy, transfer, modify }
        }
        Command::InventoryWear { point, .. } => Command::InventoryWear { item_id: own, point },
        Command::InventoryTakeOff { .. } => Command::InventoryTakeOff { item_id: own },
        Command::InventoryFit { position, rotation, scale, .. } => {
            Command::InventoryFit { item_id: own, position, rotation, scale }
        }
        Command::InventoryRunWhileWornSet { run_while_worn, .. } => {
            Command::InventoryRunWhileWornSet { item_id: own, run_while_worn }
        }
        other => other,
    }
}

/// The inventory cases that are easy to miss, as extra coverage keys.
fn inventory_coverage(kind: &str, got: &Result<Vec<Event>, WorldError>, coverage: &mut Coverage) {
    let mut note = |key: &str| *coverage.entry(format!("{kind}: {key}")).or_default() += 1;
    match got {
        Err(WorldError::LimitExceeded(message)) if message.contains("script") => {
            note("refused by the script limit")
        }
        Err(WorldError::LimitExceeded(message)) if message.contains("objects") => {
            note("refused by the object limit")
        }
        Err(WorldError::NotFound(message)) if message.starts_with("avatar") => {
            note("to an absent avatar")
        }
        Err(_) => {}
        Ok(events) => {
            let count = |name: &str| events.iter().filter(|e| name_of(&e.kind) == name).count();
            if count("ObjectDeleted") > 1 && count("AvatarStood") > 0 {
                note("a linked group with a sitter");
            }
            if events.iter().any(|e| {
                matches!(&e.kind, EventKind::InventoryUpdated(item) if !item.script_keys.is_empty())
            }) {
                note("an item with script keys");
            }
            if count("ScriptCopied") > 1 {
                note("several scripts copied");
            }
        }
    }
}

/// The leading name of a `Debug` text: a variant's name.
fn name_of(debug: impl std::fmt::Debug) -> String {
    format!("{debug:?}").chars().take_while(|c| c.is_alphanumeric()).collect()
}

/// What a run exercised: for each command kind, its outcomes ("ok" or the
/// error's name), and the events the commands produced.
type Coverage = BTreeMap<String, usize>;

/// The cases of the linking, chat history and admin commands that the event
/// counts alone do not show, for a command that succeeded with `events`.
fn cases_3a_3e(command: &Command, events: &[Event]) -> Vec<&'static str> {
    let has = |f: fn(&EventKind) -> bool| events.iter().any(|e| f(&e.kind));
    let mut cases = Vec::new();
    match command {
        Command::ObjectLink { .. } => {
            if has(
                |k| matches!(k, EventKind::ObjectUpdated { object, .. } if object.spec.link_group == 0),
            ) {
                cases.push("ObjectLink unlinked a leftover member");
            }
            if has(|k| matches!(k, EventKind::ObjectUpdated { object, .. } if object.scripted)) {
                cases.push("ObjectLink linked a scripted object");
            }
        }
        Command::ObjectUnlink { .. } if events.is_empty() => {
            cases.push("ObjectUnlink of an unlinked object");
        }
        Command::ObjectDuplicate { .. } if events.len() > 1 => {
            cases.push("ObjectDuplicate copied a group");
        }
        Command::ChatHistory { .. }
            if has(|k| matches!(k, EventKind::ChatHistory(entries) if !entries.is_empty())) =>
        {
            cases.push("ChatHistory returned entries");
        }
        Command::Observe { .. } => {
            if has(|k| matches!(k, EventKind::Observation(o) if o.summary.contains("a seat taken")))
            {
                cases.push("Observe saw a taken seat");
            }
        }
        Command::Kick { .. } | Command::Ban { .. } => {
            let stood = has(|k| matches!(k, EventKind::AvatarStood { .. }));
            let stopped = has(|k| matches!(k, EventKind::WornScriptStopped { .. }));
            if !has(|k| matches!(k, EventKind::AvatarLeft { .. })) {
                cases.push("Ban of an absent user");
            }
            if has(|k| matches!(k, EventKind::AvatarWorn { .. })) {
                cases.push("Kick or Ban of a wearer");
            }
            if stopped {
                cases.push("Kick or Ban of a wearer of running scripts");
            }
            if stood {
                cases.push("Kick or Ban of a seated avatar");
            }
            if stood && stopped {
                cases.push("Kick or Ban of a seated wearer of running scripts");
            }
        }
        Command::SetRole { .. } if !has(|k| matches!(k, EventKind::AvatarUpdated(_))) => {
            cases.push("SetRole of an absent user");
        }
        _ => {}
    }
    cases
}

/// The cases of the movement commands (step 3d), from the actor's presence
/// before and after the command.
fn movement_cases(
    command: &Command,
    before: Option<&Presence>,
    after: Option<&Presence>,
    got: &Result<Vec<Event>, WorldError>,
) -> Vec<String> {
    let (Some(before), Some(after), Ok(events)) = (before, after, got) else {
        return Vec::new();
    };
    let stood = events.iter().any(|e| matches!(e.kind, EventKind::AvatarStood { .. }));
    let seated = before.avatar.transform.seated_on.is_some();
    let mut cases = Vec::new();
    match command {
        Command::AvatarState(_) => {
            let correction = events.iter().find_map(|e| match &e.kind {
                EventKind::AvatarCorrection { reason, .. } => Some(reason.clone()),
                _ => None,
            });
            if let Some(reason) = &correction {
                cases.push(format!("AvatarState refused: {reason}"));
            }
            if seated && after.avatar.transform.seated_on.is_some() {
                cases.push("AvatarState kept a seated avatar seated".to_owned());
            }
            if stood {
                cases.push("AvatarState stood a seated avatar up".to_owned());
            }
            if stood && correction.is_some() {
                cases.push("AvatarState stood a seated avatar up and refused".to_owned());
            }
            if before.passable != after.passable {
                cases.push("AvatarState changed what is passable".to_owned());
            }
            if before.move_to.is_some() && correction.is_none() && !seated {
                cases.push("AvatarState ended a MoveTo".to_owned());
            }
        }
        Command::MoveTo { .. } => {
            if stood {
                cases.push("MoveTo stood a seated avatar up".to_owned());
            }
            match after.move_to.as_ref().map(|m| m.legs.len()) {
                Some(0) => cases.push("MoveTo found no way".to_owned()),
                Some(n) if n > 1 => cases.push("MoveTo went round something".to_owned()),
                _ => {}
            }
        }
        Command::Stop if before.move_to.is_some() => {
            cases.push("Stop of a moving avatar".to_owned());
            if ["walk", "run", "fly", "fall"].contains(&before.avatar.transform.animation.as_str())
            {
                cases.push("Stop after ticks of a move".to_owned());
            }
        }
        _ => {}
    }
    cases
}

/// Checks that revisions only moved forward from `before` to `w`: no change
/// count went down, an entry that changed (or appeared, or vanished) has a
/// newer revision and its container a newer count, and an entry that is
/// still there never has an older revision.
fn assert_forward(before: &Snapshot, w: &World, at: &str) {
    let after = snapshot(w);
    fn entries<V: PartialEq>(
        what: &str,
        before: &BTreeMap<EntityId, (V, u64)>,
        after: &BTreeMap<EntityId, (V, u64)>,
        moved: bool,
        at: &str,
    ) {
        let ids: std::collections::BTreeSet<_> = before.keys().chain(after.keys()).collect();
        for id in ids {
            let (old, new) = (before.get(id), after.get(id));
            let (old_rev, new_rev) = (old.map_or(0, |e| e.1), new.map_or(0, |e| e.1));
            if new.is_some() {
                assert!(new_rev >= old_rev, "{at}: {what} {id} went back to revision {new_rev}");
            }
            let changed = match (old, new) {
                (Some(old), Some(new)) => old.0 != new.0,
                (None, None) => false,
                _ => true,
            };
            if changed {
                assert!(moved, "{at}: {what} {id} changed, but not the count");
                if new.is_some() {
                    assert!(new_rev > old_rev, "{at}: {what} {id} changed at the same revision");
                }
            }
        }
    }
    let (b, a) = (before.changes, after.changes);
    assert!(a.0 >= b.0 && a.1 >= b.1 && a.2 >= b.2 && a.3 >= b.3, "{at}: a count went down");
    entries("object", &before.objects, &after.objects, a.0 > b.0, at);
    entries("item", &before.items, &after.items, a.1 > b.1, at);
    entries("avatar", &before.avatars, &after.avatars, a.2 > b.2, at);
    if before.chat != after.chat {
        assert!(a.3 > b.3, "{at}: the chat changed, but not its count");
    }
    assert!(after.next_id >= before.next_id, "{at}: the id counter went down");
}

/// Whether anything at all was written between `before` and `after`.
fn wrote(before: &Snapshot, after: &Snapshot) -> bool {
    before.changes != after.changes || before.next_id != after.next_id
}

/// A preview made before a step, of a random command, to commit after it.
struct Pending {
    actor: EntityId,
    command: Command,
    preview: crate::world::Preview,
}

/// A random command from a random avatar, previewed; `None` if refused. Draws
/// from its own generator so the steps stay as they would be without it.
fn pending(rng: &mut Rng, w: &World, now: i64) -> Option<Pending> {
    let actor = rng.pick(&avatar_ids(w))?;
    let command = random_command(rng, w, actor);
    let command = aim_at_own_item(rng, w, actor, command);
    let preview = w.preview(actor, command.clone(), now).ok()?;
    Some(Pending { actor, command, preview })
}

/// Commits a preview made before the last step: refused with the world
/// unchanged, or else exactly what the same command does now. Notes which.
fn commit_pending(
    w: &World,
    pending: Pending,
    wrote: bool,
    now: i64,
    at: &str,
    coverage: &mut Coverage,
) {
    let Pending { actor, command, preview } = pending;
    let what = format!("{at}: earlier preview of {actor}: {command:?}");
    let reads_objects = preview.reads().iter().any(|r| matches!(r, Read::Objects(_)));
    let mut late = w.clone();
    let before = snapshot(&late);
    match late.commit(preview) {
        Err(StaleError(_)) => {
            assert!(wrote, "{what}: refused, but nothing was written");
            assert_eq!(snapshot(&late), before, "{what}: a refused commit changes nothing");
            *coverage.entry("stale: refused".to_owned()).or_default() += 1;
        }
        Ok(events) => {
            let mut now_world = w.clone();
            let expected = now_world.apply(actor, command, now);
            assert_eq!(Ok(events), expected, "{what}: committed late");
            assert_eq!(snapshot(&late), snapshot(&now_world), "{what}: committed late");
            assert!(late.objects.grid_is_current(), "{what}: grid");
            assert!(late.objects.index_is_current(), "{what}: groups and scripted count");
            if wrote {
                let key = if reads_objects {
                    "stale: committed after a write, having read the objects"
                } else {
                    "stale: committed after a write"
                };
                *coverage.entry(key.to_owned()).or_default() += 1;
            }
        }
    }
}

/// Every avatar's worn list names exactly the items it has on, where it has
/// them. (Not always their latest copies: `item_script_key` adds a key to a
/// worn item without announcing it.)
fn assert_worn_lists(w: &World, at: &str) {
    for presence in w.avatars.values() {
        let user = &presence.avatar.user_id;
        let wearing: Vec<_> = w
            .inventories
            .values()
            .filter(|item| &item.owner == user && item.worn_at.is_some())
            .map(|item| (item.id, item.worn_at))
            .collect();
        let listed: Vec<_> = presence.avatar.worn.iter().map(|i| (i.id, i.worn_at)).collect();
        assert_eq!(listed, wearing, "{at}: worn list of {user:?}");
    }
}

/// Runs `steps` random steps from a random world, checking the properties
/// of the module documentation after each, and adds what it exercised to
/// `coverage`.
fn run(seed: u64, steps: usize, coverage: &mut Coverage) {
    let mut rng = Rng::new(seed);
    let mut w = random_world(&mut rng);
    // The earlier previews come from their own generator.
    let mut side = Rng::new(seed ^ 0x05EE_D0F5_7A1E);
    let mut now = T0;
    for step in 0..steps {
        let at = format!("seed {seed}, step {step}");
        now += rng.below(1500) as i64;
        let before = snapshot(&w);
        // An earlier preview every third step: each costs about as much as
        // two more commands.
        let earlier = if side.chance(3) { pending(&mut side, &w, now) } else { None };
        let what;
        match rng.below(40) {
            0..=2 => {
                let dt = rng.range(0.02, 0.5);
                what = format!("tick {dt}");
                w.tick(dt, now);
            }
            3 => {
                let (id, scripted, touchable) = (any_id(&mut rng, &w), rng.flag(), rng.flag());
                what = format!("set_script_flags({id}, {scripted}, {touchable})");
                let got = w.set_script_flags(id, scripted, touchable);
                *coverage.entry(format!("set_script_flags {}", outcome(&got))).or_default() += 1;
            }
            4 | 5 => {
                let id =
                    if rng.flag() { seat_or_object(&mut rng, &w) } else { any_id(&mut rng, &w) };
                let patch = random_patch(&mut rng);
                what = format!("script_update({id}, {patch:?})");
                let got = w.script_update(id, patch);
                *coverage.entry(format!("script_update {}", outcome(&got))).or_default() += 1;
                if got.iter().flatten().any(|e| matches!(e.kind, EventKind::AvatarStood { .. })) {
                    *coverage.entry("script_update -> AvatarStood".to_owned()).or_default() += 1;
                }
            }
            6 => {
                let id = any_id(&mut rng, &w);
                what = format!("script_say({id})");
                let got = w.script_say(id, "beep", now);
                *coverage.entry(format!("script_say {}", outcome(&got))).or_default() += 1;
            }
            7 => {
                let (item, member) = (item_id(&mut rng, &w), rng.below(3) as u32);
                what = format!("item_script_key({item}, {member})");
                let next = w.next_id;
                let got = w.item_script_key(item, member);
                let key = if w.next_id != next { "allocated" } else { "found or none" };
                *coverage.entry(format!("item_script_key {key}")).or_default() += 1;
                // Asking again finds the same key and allocates nothing.
                let next = w.next_id;
                assert_eq!(w.item_script_key(item, member), got, "{at}: {what} again");
                assert_eq!(w.next_id, next, "{at}: {what} again");
            }
            8 => {
                let name = rng.pick(&USERS).unwrap();
                what = format!("join({name})");
                let got = w.join(join_request(name), now);
                *coverage.entry(format!("join {}", outcome(&got.map(|j| j.1)))).or_default() += 1;
                if let Some(id) = w.avatar_of_user(&name.into()).map(|a| a.id) {
                    let spot = Vec3::new(rng.range(-6.0, 6.0), 0.0, rng.range(-6.0, 6.0));
                    place(&mut w, id, spot, 0.0);
                }
            }
            9 => {
                // Leaving, or being kicked through the draft's `remove_avatar`.
                let id = if rng.chance(5) {
                    any_id(&mut rng, &w)
                } else {
                    rng.pick(&avatar_ids(&w)).unwrap_or(0)
                };
                let kicked = rng.flag().then(|| "out".to_owned());
                what = format!("remove_avatar({id}, {kicked:?})");
                match kicked {
                    None => {
                        w.leave(id, now);
                    }
                    Some(reason) => {
                        let mut d = Draft::new(&w);
                        let events = d.remove_avatar(id, Some(reason));
                        let preview = d.finish(events, now);
                        w.commit(preview).expect("current");
                    }
                }
            }
            10 => {
                // A user's worn list, through the draft's `worn_changed`: it
                // names the same items afterwards (`assert_worn_lists`).
                let user = user(&mut rng);
                what = format!("worn_changed({user})");
                let mut d = Draft::new(&w);
                let event = d.worn_changed(&user);
                let preview = d.finish(event.into_iter().collect(), now);
                w.commit(preview).expect("current");
            }
            _ => {
                let actor = if rng.chance(30) {
                    any_id(&mut rng, &w)
                } else {
                    rng.pick(&avatar_ids(&w)).unwrap_or(0)
                };
                let command = random_command(&mut rng, &w, actor);
                let command = aim_at_own_item(&mut rng, &w, actor, command);
                what = format!("{actor}: {command:?}");
                let kind = name_of(&command);
                let sitters = |w: &World| -> Vec<(EntityId, Vec3)> {
                    w.avatars.values().map(|p| (p.avatar.id, p.avatar.transform.position)).collect()
                };
                let seated_before = sitters(&w);
                let situation = situation_of(&w, actor, &command);
                let mover = w.avatars.get(&actor).cloned();
                // `apply` is `preview` then `commit`: on a copy, the two
                // steps by hand give the same result and the same world.
                let mut copy = w.clone();
                let got = w.apply(actor, command.clone(), now);
                let by_hand = copy
                    .preview(actor, command.clone(), now)
                    .map(|preview| copy.commit(preview).expect("a preview made just now"));
                assert_eq!(got, by_hand, "{at}: {what}: preview then commit");
                assert_eq!(snapshot(&w), snapshot(&copy), "{at}: {what}: preview then commit");
                for key in details(&kind, situation, &got) {
                    *coverage.entry(key).or_default() += 1;
                }
                for case in movement_cases(&command, mover.as_ref(), w.avatars.get(&actor), &got) {
                    *coverage.entry(case.to_owned()).or_default() += 1;
                }
                for case in got.as_ref().map(|e| cases_3a_3e(&command, e)).unwrap_or_default() {
                    *coverage.entry(case.to_owned()).or_default() += 1;
                }
                if got.is_ok()
                    && seated_before.iter().any(|(id, at)| {
                        w.avatars.get(id).is_some_and(|p| {
                            p.avatar.transform.seated_on.is_some()
                                && p.avatar.transform.position != *at
                        })
                    })
                {
                    *coverage.entry(format!("{kind} moved a sitter")).or_default() += 1;
                }
                for event in got.iter().flatten() {
                    *coverage.entry(format!("{kind} -> {}", name_of(&event.kind))).or_default() +=
                        1;
                }
                *coverage.entry(format!("{kind} {}", outcome(&got))).or_default() += 1;
                inventory_coverage(&kind, &got, coverage);
            }
        }
        let at = format!("{at}: {what}");
        assert!(w.objects.grid_is_current(), "{at}: grid");
        assert!(w.objects.index_is_current(), "{at}: groups and scripted count");
        assert_forward(&before, &w, &at);
        assert_worn_lists(&w, &at);
        // The draft's count of scripts is the world's.
        assert_eq!(Draft::new(&w).scripted_count(), w.scripted_count(), "{at}");
        let scanned = w.objects.values().filter(|o| o.scripted).count()
            + w.inventories
                .values()
                .filter(|item| w.worn_script_runs(item.id))
                .map(|item| item.scripted_members.len())
                .sum::<usize>();
        assert_eq!(w.scripted_count(), scanned, "{at}: scripted count by a scan");
        if let Some(earlier) = earlier {
            let wrote = wrote(&before, &snapshot(&w));
            commit_pending(&w, earlier, wrote, now, &at, coverage);
        }
    }
}

/// "ok", or the name of the error.
fn outcome<T>(got: &Result<T, WorldError>) -> String {
    got.as_ref().map_or_else(name_of, |_| "ok".to_owned())
}

#[test]
fn random_sequences_keep_the_properties_of_preview_and_commit() {
    let mut coverage = Coverage::new();
    for seed in 1..=50 {
        run(seed, 500, &mut coverage);
    }
    eprintln!("{coverage:#?}");
    // Every command kind succeeded and was refused, and the commands did
    // what is hard to get right: moved and stood up a seated avatar, deleted
    // a linked group, hit the object limit, retained world chat.
    let count = |key: &str| coverage.get(key).copied().unwrap_or(0);
    for kind in [
        "AvatarState",
        "MoveTo",
        "Stop",
        "Chat",
        "ChatHistory",
        "ObjectCreate",
        "ObjectUpdate",
        "ObjectDelete",
        "ObjectDeleteGuarded",
        "ObjectLink",
        "ObjectUnlink",
        "ObjectDuplicate",
        "InventoryRequest",
        "InventoryTake",
        "InventoryPlace",
        "InventoryRename",
        "InventoryDelete",
        "InventoryGive",
        "InventorySetFlags",
        "InventoryWear",
        "InventoryTakeOff",
        "InventoryFit",
        "InventoryScriptGet",
        "InventoryScriptSet",
        "InventoryRunWhileWornSet",
        "ObjectTouch",
        "Sit",
        "Stand",
        "ScriptGet",
        "ScriptSet",
        "Observe",
        "SetAppearance",
        "Kick",
        "Ban",
        "Unban",
        "SetRole",
    ] {
        assert!(count(&format!("{kind} ok")) > 0, "{kind} never succeeded");
        assert!(count(&format!("{kind} NotJoined")) > 0, "{kind} never refused");
    }
    for key in [
        "ObjectUpdate -> AvatarStood",
        "ObjectUpdate moved a sitter",
        "ObjectDelete -> AvatarStood",
        "ObjectDeleteGuarded -> AvatarStood",
        "ObjectCreate LimitExceeded",
        "ObjectUpdate OutOfBounds",
        "ObjectDeleteGuarded InvalidArgument",
        // Linking, chat history, observe and admin.
        "ObjectLink unlinked a leftover member",
        "ObjectLink PermissionDenied",
        "ObjectUnlink of an unlinked object",
        "ObjectDuplicate copied a group",
        "ObjectDuplicate LimitExceeded",
        "ObjectDuplicate PermissionDenied",
        "ChatHistory returned entries",
        "Observe saw a taken seat",
        "Kick NotFound",
        "Ban of an absent user",
        "Kick or Ban of a seated avatar",
        "SetRole of an absent user",
        "SetRole -> AvatarUpdated",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
    assert!(count("ObjectDelete -> ObjectDeleted") > count("ObjectDelete ok"), "no group deleted");
    // Movement: each refusal of a report, reports of a seated avatar, the
    // passable objects, ways found or not, a stopped move.
    for key in [
        "AvatarState refused: too fast",
        "AvatarState refused: through an object",
        "AvatarState refused: out of bounds",
        "AvatarState kept a seated avatar seated",
        "AvatarState stood a seated avatar up",
        "AvatarState stood a seated avatar up and refused",
        "AvatarState changed what is passable",
        "AvatarState ended a MoveTo",
        "AvatarState InvalidArgument",
        "MoveTo stood a seated avatar up",
        "MoveTo went round something",
        "MoveTo OutOfBounds",
        "Stop of a moving avatar",
        "Stop after ticks of a move",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
    // Scripting, touch and sitting: each situation and refusal.
    let containing = |prefix: &str, text: &str| -> usize {
        coverage
            .iter()
            .filter(|(k, _)| k.starts_with(prefix) && k.contains(text))
            .map(|(_, n)| n)
            .sum()
    };
    for key in [
        "Sit [free seat] ok",
        "Sit [linked seat] ok",
        "Sit [own seat] ok",
        "Sit [seated elsewhere] ok",
        "Sit [taken seat] InvalidArgument",
        "Sit -> AvatarStood",
        "Stand [seated] ok",
        "Stand [not seated] ok",
        "ObjectTouch [worn item] ok",
        "ObjectTouch [worn item member] ok",
        "ObjectTouch [worn item member] InvalidArgument",
        "ObjectTouch [unworn item] NotFound",
        "ScriptSet [new script] ok",
        "ScriptSet [new script] LimitExceeded",
        "ScriptSet ScriptsDisabled",
        "InventoryScriptGet [worn item] ok",
        "InventoryScriptSet [worn item] PermissionDenied",
        "InventoryScriptSet ScriptsDisabled",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
    for (prefix, text) in [
        ("Sit: ", "is taken by"),
        ("Sit: ", "too far away"),
        ("Sit: ", "is not a seat"),
        ("ObjectTouch: ", "argument: item"),
        ("ObjectTouch: ", "argument: object"),
        ("ObjectTouch: ", "too far away"),
        ("InventoryScriptGet: ", "has no member"),
        ("ScriptGet: ", "permission denied"),
    ] {
        assert!(containing(prefix, text) > 0, "never: {prefix}{text}");
    }
    // The inventory: take, place and give with their scripts and limits,
    // and the worn items.
    for key in [
        "InventoryTake: a linked group with a sitter",
        "InventoryTake: an item with script keys",
        "InventoryPlace -> ScriptCopied",
        "InventoryPlace -> InventoryRemoved",
        "InventoryPlace: refused by the object limit",
        "InventoryPlace: refused by the script limit",
        "InventoryGive -> InventoryRemoved",
        "InventoryGive: several scripts copied",
        "InventoryGive: to an absent avatar",
        "InventoryWear -> WornScriptStarted",
        "InventoryWear: refused by the script limit",
        "InventoryTakeOff -> WornScriptStopped",
        "InventoryDelete -> AvatarWorn",
        "InventoryDelete -> WornScriptStopped",
        "InventoryRename -> AvatarWorn",
        "InventorySetFlags -> AvatarWorn",
        "InventoryFit -> AvatarWorn",
        // "InventoryRunWhileWornSet -> WornScriptStarted" is too rare to rely
        // on here: `inventory_edge_cases_have_the_expected_outcomes` has it.
        "InventoryRunWhileWornSet -> WornScriptStopped",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
    // The host calls, through the draft: each succeeded and was refused.
    for key in [
        "set_script_flags ok",
        "set_script_flags NotFound",
        "script_update ok",
        "script_update -> AvatarStood",
        "script_update InvalidArgument",
        "script_update NotFound",
        "script_say ok",
        "script_say NotFound",
        "item_script_key allocated",
        "item_script_key found or none",
        "join ok",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
    // Earlier previews: refused after a write they read, and committed after
    // one they did not read, also when they read some objects but not all.
    for key in [
        "stale: refused",
        "stale: committed after a write",
        "stale: committed after a write, having read the objects",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
}

/// The full run (200 seeds × 500 steps); about 90 s in a debug
/// build: `cargo test -p tv-world -- --ignored equivalence`.
#[test]
#[ignore]
fn random_sequences_keep_the_properties_of_preview_and_commit_long() {
    let mut coverage = Coverage::new();
    for seed in 1..=200 {
        run(seed, 500, &mut coverage);
    }
}

/// Runs `command` through `apply`, and through `preview` then `commit` on a
/// copy, checks the two agree, and returns the result.
fn checked(
    w: &mut World,
    actor: EntityId,
    command: Command,
    now: i64,
) -> Result<Vec<Event>, WorldError> {
    let mut copy = w.clone();
    let got = w.apply(actor, command.clone(), now);
    let by_hand =
        copy.preview(actor, command.clone(), now).map(|p| copy.commit(p).expect("current"));
    assert_eq!(got, by_hand, "{command:?}");
    assert_eq!(snapshot(w), snapshot(&copy), "{command:?}");
    assert!(w.objects.grid_is_current(), "{command:?}");
    assert!(w.objects.index_is_current(), "{command:?}");
    got
}

/// Each event as its audience and kind, as in "Only(1) Ack".
fn kinds(got: &Result<Vec<Event>, WorldError>) -> Vec<String> {
    let events = got.as_ref().expect("succeeded");
    events.iter().map(|e| format!("{:?} {}", e.audience, name_of(&e.kind))).collect()
}

/// Inventory refusals that random sequences reach too rarely to rely on.
/// The events are those the code before preview and commit produced.
#[test]
fn inventory_edge_cases_have_the_expected_outcomes() {
    let mut w = world_with(|config| config.limits.max_scripted_objects = 2);
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let take =
        ["Host ScriptCopied", "All ObjectDeleted", "Only(1) Ack", "Only(1) InventoryUpdated"];
    let item = |w: &mut World| -> EntityId {
        let id = create(w, a, spec_at(Vec3::new(1.0, 0.5, 1.0)));
        w.set_script_flags(id, true, false).unwrap();
        let got = checked(w, a, Command::InventoryTake { object_id: id }, T0);
        assert_eq!(kinds(&got), take);
        item_of_take(&got.unwrap())
    };
    let (hat, cap) = (item(&mut w), item(&mut w));
    // A worn script that is switched off, then on again over the limit.
    let wear = Command::InventoryWear { item_id: hat, point: AttachPoint::Head };
    let started =
        ["Only(1) Ack", "Only(1) InventoryUpdated", "All AvatarWorn", "Host WornScriptStarted"];
    assert_eq!(kinds(&checked(&mut w, a, wear, T0)), started);
    let off = Command::InventoryRunWhileWornSet { item_id: hat, run_while_worn: false };
    assert_eq!(
        kinds(&checked(&mut w, a, off, T0)),
        ["Host WornScriptStopped", "Only(1) Ack", "Only(1) InventoryUpdated", "All AvatarWorn"]
    );
    let mut scripted = Vec::new();
    for _ in 0..2 {
        let id = create(&mut w, a, spec_at(Vec3::new(-1.0, 0.5, 1.0)));
        w.set_script_flags(id, true, false).unwrap();
        scripted.push(id);
    }
    let runs = |n| Err(WorldError::LimitExceeded(format!("the world already runs {n} scripts")));
    let on = Command::InventoryRunWhileWornSet { item_id: hat, run_while_worn: true };
    assert_eq!(checked(&mut w, a, on.clone(), T0), runs(2));
    assert!(!w.inventories[&hat].run_while_worn, "the refusal kept the old value");
    // Wearing a scripted item over the limit.
    let wear = Command::InventoryWear { item_id: cap, point: AttachPoint::Chest };
    assert_eq!(checked(&mut w, a, wear, T0), runs(2));
    assert_eq!(w.inventories[&cap].worn_at, None, "the refusal kept it unworn");
    // Placing a scripted item over the limit.
    let place = Command::InventoryPlace { item_id: cap, position: Vec3::new(3.0, 0.5, 3.0) };
    assert_eq!(
        checked(&mut w, a, place, T0),
        Err(WorldError::LimitExceeded("the world already holds 2 scripted objects".to_owned()))
    );
    // Giving to someone who has left.
    w.leave(b, T0);
    let give = Command::InventoryGive { item_id: cap, avatar_id: b };
    assert_eq!(checked(&mut w, a, give, T0), Err(WorldError::NotFound(format!("avatar {b}"))));
    // Under the limit again, switching the worn script on starts it.
    let delete = checked(&mut w, a, Command::ObjectDelete { id: scripted[0] }, T0);
    assert_eq!(kinds(&delete), ["All ObjectDeleted"]);
    assert_eq!(kinds(&checked(&mut w, a, on, T0)), started);
}

/// The id of the item a take put into the inventory.
fn item_of_take(events: &[Event]) -> EntityId {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        })
        .expect("InventoryUpdated")
}

#[test]
fn the_random_worlds_have_what_the_test_needs() {
    // Over a few seeds: linked groups, seats taken, scripts, worn running scripts.
    let (mut linked, mut seated, mut scripted, mut worn_running) = (0, 0, 0, 0);
    for seed in 1..=20 {
        let w = random_world(&mut Rng::new(seed));
        linked += w.objects.values().filter(|o| o.spec.link_group != 0).count();
        seated += w.avatars.values().filter(|p| p.avatar.transform.seated_on.is_some()).count();
        scripted += w.objects.values().filter(|o| o.scripted).count();
        worn_running += w.inventories.keys().filter(|id| w.worn_script_runs(**id)).count();
        assert!(w.avatars.len() >= 5);
    }
    assert!(
        linked > 20 && seated > 5 && scripted > 20 && worn_running > 3,
        "linked {linked}, seated {seated}, scripted {scripted}, worn running {worn_running}"
    );
}

/// Movement cases the random runs reach rarely or never: a walk boxed in
/// with nowhere to go, a report through a wall, a wall moved onto the avatar
/// (passable, then left behind), and a walk stopped after a few ticks. The
/// outcomes (events, the avatar's place, its move, what it may pass) are
/// those the code before preview and commit produced.
#[test]
fn movement_edge_cases_have_the_expected_outcomes() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let mut walls = Vec::new();
    for (x, z, sx, sz) in [
        (-0.45, 0.0, 0.2, 1.1),
        (0.45, 0.0, 0.2, 1.1),
        (0.0, -0.45, 1.1, 0.2),
        (0.0, 0.45, 1.1, 0.2),
    ] {
        let spec = ObjectSpec {
            position: Vec3::new(x, 1.5, z),
            scale: Vec3::new(sx, 3.0, sz),
            ..ObjectSpec::default()
        };
        walls.push(create(&mut w, b, spec));
    }
    w.tick(0.05, T0);
    let mut cases = Vec::new();
    let mut now = T0;
    // Runs `command`, checks its events, and returns where the avatar is,
    // how many legs its move has (if it moves) and what it may pass.
    let mut step = |w: &mut World, command: Command, now: i64, events: &[&str]| {
        let mover = w.avatars.get(&b).cloned();
        let got = checked(w, b, command.clone(), now);
        assert_eq!(kinds(&got), events, "{command:?}");
        cases.extend(movement_cases(&command, mover.as_ref(), w.avatars.get(&b), &got));
        let after = &w.avatars[&b];
        let legs = after.move_to.as_ref().map(|m| m.legs.len());
        (after.avatar.transform.position, legs, after.passable.clone())
    };
    let report = |x: f32| Command::AvatarState(transform(Vec3::new(x, 0.0, 0.0), MoveMode::Walk));
    let walk = Command::MoveTo { target: Vec3::new(6.0, 0.0, 0.0), mode: MoveMode::Walk };
    let ack = ["Only(1) Ack"];

    // Boxed in: the walk finds no way, and ends at the next tick.
    assert_eq!(step(&mut w, walk.clone(), now, &ack), (Vec3::ZERO, Some(0), vec![]));
    w.tick(0.05, now + 50);
    // Out through the walls in one report: it overlaps all four.
    now += 1_000;
    assert_eq!(step(&mut w, report(1.0), now, &[]), (Vec3::X, None, walls.clone()));
    // A wall moved onto the avatar may be walked out of; once left, no longer.
    let wall = walls[1];
    let moved = Command::ObjectUpdate {
        id: wall,
        patch: ObjectPatch { position: Some(Vec3::new(0.1, 1.5, 0.0)), ..ObjectPatch::default() },
    };
    assert_eq!(step(&mut w, moved, now, &["All ObjectUpdated"]).2, walls);
    now += 1_000;
    let at = Vec3::new(0.3, 0.0, 0.0);
    assert_eq!(step(&mut w, report(0.3), now, &[]), (at, None, vec![]));
    now += 1_000;
    assert_eq!(step(&mut w, report(0.0), now, &["Only(1) AvatarCorrection"]), (at, None, vec![]));
    // Out of the box (its walls gone), a walk that gets going and is stopped.
    for id in &walls {
        step(&mut w, Command::ObjectDelete { id: *id }, now, &["All ObjectDeleted"]);
    }
    assert_eq!(step(&mut w, walk, now, &ack), (at, Some(1), vec![]));
    for k in 1..=3 {
        w.tick(0.1, now + k * 100);
    }
    now += 400;
    let (stopped, legs, _) = step(&mut w, Command::Stop, now, &ack);
    assert!(approx_vec(stopped, Vec3::new(0.9, 0.0, 0.0)) && legs.is_none(), "{stopped}");
    for case in [
        "MoveTo found no way",
        "AvatarState refused: through an object",
        "AvatarState changed what is passable",
        "Stop after ticks of a move",
    ] {
        assert!(cases.iter().any(|c| c == case), "never: {case} in {cases:?}");
    }
}

/// Kicking or banning a seated avatar whose worn item runs a script: it is
/// told, its scripts stop, its items come off and it stands up, with the
/// events the code before preview and commit produced. Too rare for the
/// random runs.
#[test]
fn kick_and_ban_of_a_seated_wearer_stop_its_scripts_and_stand_it_up() {
    let mut w = world();
    let own = join(&mut w, "own", Role::Owner);
    let b1 = join(&mut w, "b1", Role::Builder);
    let x = create(&mut w, b1, spec_at(Vec3::new(2.0, 0.5, 0.0)));
    w.set_script_flags(x, true, true).unwrap();
    let events = w.apply(b1, Command::InventoryTake { object_id: x }, T0).unwrap();
    let item = item_of_take(&events);
    w.apply(b1, Command::InventoryWear { item_id: item, point: AttachPoint::Head }, T0).unwrap();
    w.set_script_flags(item, true, true).unwrap();
    let seat = create(&mut w, own, ObjectSpec { seat: true, ..spec_at(Vec3::new(-2.0, 0.5, 0.0)) });
    place(&mut w, b1, Vec3::new(-1.0, 0.0, 0.0), 0.0);
    w.apply(b1, Command::Sit { id: seat }, T0).unwrap();
    assert!(w.worn_script_runs(item));

    let removed = [
        "Only(2) Kicked",
        "Host WornScriptStopped",
        "All AvatarWorn",
        "AllExcept(2) AvatarLeft",
        "Host AvatarStood",
        "Only(1) Ack",
    ];
    for (command, banned) in [
        (Command::Kick { user_id: "b1".into(), reason: String::new() }, false),
        (Command::Ban { user_id: "b1".into(), reason: "go".to_owned() }, true),
    ] {
        let mut new = w.clone();
        let got = checked(&mut new, own, command.clone(), T0);
        let mut expected: Vec<&str> = removed.to_vec();
        if banned {
            expected.insert(0, "Host UserBanned");
        }
        assert_eq!(kinds(&got), expected, "{command:?}");
        let cases = cases_3a_3e(&command, &got.unwrap());
        assert!(cases.contains(&"Kick or Ban of a seated wearer of running scripts"), "{cases:?}");
        assert!(new.avatar(b1).is_none() && new.inventories[&item].worn_at.is_none());
        assert!(new.occupant(seat).is_none());
    }
}

/// The situation a scripting, touch or sitting command meets, for the
/// coverage: the cases where their rules differ.
fn situation_of(w: &World, actor: EntityId, command: &Command) -> Option<&'static str> {
    let seated_on = w.avatar(actor).and_then(|a| a.transform.seated_on);
    let worn = |item: &EntityId| w.inventories.get(item).is_some_and(|i| i.worn_at.is_some());
    match command {
        Command::Sit { id } => Some(match w.objects.get(id) {
            _ if seated_on == Some(*id) => "own seat",
            _ if w.occupant(*id).is_some() => "taken seat",
            Some(seat) if seat.spec.link_group != 0 => "linked seat",
            _ if seated_on.is_some() => "seated elsewhere",
            _ => "free seat",
        }),
        Command::Stand => Some(if seated_on.is_some() { "seated" } else { "not seated" }),
        Command::ObjectTouch { id, member } if !w.objects.contains_key(id) => {
            match w.inventories.get(id) {
                Some(_) if worn(id) && *member > 0 => Some("worn item member"),
                Some(_) if worn(id) => Some("worn item"),
                Some(_) => Some("unworn item"),
                None => None,
            }
        }
        Command::ObjectTouch { id, .. } => {
            w.objects.get(id).filter(|o| o.spec.link_group != 0).map(|_| "linked object")
        }
        Command::InventoryScriptGet { item_id, .. }
        | Command::InventoryScriptSet { item_id, .. }
            if worn(item_id) =>
        {
            Some("worn item")
        }
        Command::ScriptSet { id, source } => {
            w.objects.get(id).filter(|o| !o.scripted && !source.is_empty()).map(|_| "new script")
        }
        _ => None,
    }
}

/// Coverage keys for a scripting, touch or sitting command: its situation
/// and outcome, and the text of a refusal with the numbers taken out.
fn details(
    kind: &str,
    situation: Option<&str>,
    got: &Result<Vec<Event>, crate::error::WorldError>,
) -> Vec<String> {
    let mine = [
        "ScriptGet",
        "ScriptSet",
        "InventoryScriptGet",
        "InventoryScriptSet",
        "ObjectTouch",
        "Sit",
        "Stand",
    ];
    if !mine.contains(&kind) {
        return Vec::new();
    }
    let outcome = got.as_ref().map_or_else(name_of, |_| "ok".to_owned());
    let mut keys: Vec<String> =
        situation.map(|s| format!("{kind} [{s}] {outcome}")).into_iter().collect();
    if let Err(error) = got {
        let text: String =
            error.to_string().chars().map(|c| if c.is_ascii_digit() { '#' } else { c }).collect();
        keys.push(format!("{kind}: {text}"));
    }
    keys
}
