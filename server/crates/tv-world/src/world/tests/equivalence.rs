//! Preview and commit change nothing about what the world does
//! (DESIGN_PREVIEW_COMMIT 9): random sequences of every command, ticks and
//! host calls run on two copies of a world, one through the old code
//! (`legacy_apply`) and one through `apply`, and after every step the results
//! and the whole state must be equal.
//!
//! Some draft helpers (`remove_avatar`, `clear_worn`, `worn_changed`,
//! `scripted_count`) are also compared on their own, as extra kinds of step,
//! so the cases the random commands rarely reach still run through both.

use std::collections::BTreeMap;

use super::*;
use crate::error::WorldError;
use crate::types::{AttachPoint, ChatChannel, Color, ObjectPatch, Shape, UserId};
use crate::world::Presence;
use crate::world::draft::Draft;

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
            // debug build: `movement_edge_cases_do_what_the_old_code_did`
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
            let mut expected = w.group_of(id);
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

/// Everything two worlds hold, except the numeric values of the change
/// counters and revisions: only whether each avatar has seen the objects'
/// current change count is compared (DESIGN_PREVIEW_COMMIT 5).
fn assert_same(legacy: &World, new: &World, at: &str) {
    assert_eq!(*legacy.objects, *new.objects, "{at}: objects");
    assert_eq!(*legacy.inventories, *new.inventories, "{at}: items");
    let presences = |w: &World| -> Vec<(Presence, bool)> {
        w.avatars
            .values()
            .map(|p| {
                let seen = p.seen_changes == w.objects.changes();
                (Presence { seen_changes: 0, ..p.clone() }, seen)
            })
            .collect()
    };
    assert_eq!(presences(legacy), presences(new), "{at}: avatars");
    assert_eq!(legacy.next_id, new.next_id, "{at}: id counter");
    assert_eq!(*legacy.chat, *new.chat, "{at}: chat");
    assert!(new.objects.grid_is_current(), "{at}: grid");
    assert!(legacy.objects.grid_is_current(), "{at}: legacy grid");
}

/// The leading name of a `Debug` text: a variant's name.
fn name_of(debug: impl std::fmt::Debug) -> String {
    format!("{debug:?}").chars().take_while(|c| c.is_alphanumeric()).collect()
}

/// What a run exercised: for each command kind, its outcomes ("ok" or the
/// error's name), and the events the ported commands produced.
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

/// Runs `steps` random steps from a random world on two copies, comparing
/// after each, and adds what it exercised to `coverage`.
fn run(seed: u64, steps: usize, coverage: &mut Coverage) {
    let mut rng = Rng::new(seed);
    let base = random_world(&mut rng);
    let (mut legacy, mut new) = (base.clone(), base);
    let mut now = T0;
    for step in 0..steps {
        let at = format!("seed {seed}, step {step}");
        now += rng.below(1500) as i64;
        let changes = (legacy.objects.changes(), new.objects.changes());
        let what;
        match rng.below(40) {
            0..=2 => {
                let dt = rng.range(0.02, 0.5);
                what = format!("tick {dt}");
                assert_eq!(legacy.tick(dt, now), new.tick(dt, now), "{at}: {what}");
            }
            3 => {
                let (id, scripted, touchable) = (any_id(&mut rng, &new), rng.flag(), rng.flag());
                what = format!("set_script_flags({id}, {scripted}, {touchable})");
                assert_eq!(
                    legacy.set_script_flags(id, scripted, touchable),
                    new.set_script_flags(id, scripted, touchable),
                    "{at}: {what}"
                );
            }
            4 | 5 => {
                let id = if rng.flag() {
                    seat_or_object(&mut rng, &new)
                } else {
                    any_id(&mut rng, &new)
                };
                let patch = random_patch(&mut rng);
                what = format!("script_update({id}, {patch:?})");
                let expected = legacy.script_update(id, patch.clone());
                // An object's own script, through the draft's `apply_patch`.
                let got = if new.objects.contains_key(&id)
                    && patch.shape.is_none()
                    && patch.locked.is_none()
                {
                    let mut d = Draft::new(&new);
                    match d.apply_patch(id, patch, 0) {
                        Ok(events) => {
                            let preview = d.finish(events, now);
                            Ok(new.commit(preview).expect("current"))
                        }
                        Err(e) => Err(e),
                    }
                } else {
                    new.script_update(id, patch)
                };
                assert_eq!(expected, got, "{at}: {what}");
            }
            6 => {
                let id = any_id(&mut rng, &new);
                what = format!("script_say({id})");
                assert_eq!(
                    legacy.script_say(id, "beep", now),
                    new.script_say(id, "beep", now),
                    "{at}: {what}"
                );
            }
            7 => {
                let (item, member) = (item_id(&mut rng, &new), rng.below(3) as u32);
                what = format!("item_script_key({item}, {member})");
                assert_eq!(
                    legacy.item_script_key(item, member),
                    new.item_script_key(item, member),
                    "{at}: {what}"
                );
            }
            8 => {
                let name = rng.pick(&USERS).unwrap();
                what = format!("join({name})");
                assert_eq!(
                    legacy.join(join_request(name), now),
                    new.join(join_request(name), now),
                    "{at}: {what}"
                );
                if let Some(id) = new.avatar_of_user(&name.into()).map(|a| a.id) {
                    let spot = Vec3::new(rng.range(-6.0, 6.0), 0.0, rng.range(-6.0, 6.0));
                    place(&mut legacy, id, spot, 0.0);
                    place(&mut new, id, spot, 0.0);
                }
            }
            9 => {
                // Leaving or being kicked, through the draft's `remove_avatar`.
                let id = if rng.chance(5) {
                    any_id(&mut rng, &new)
                } else {
                    rng.pick(&avatar_ids(&new)).unwrap_or(0)
                };
                let kicked = rng.flag().then(|| "out".to_owned());
                what = format!("remove_avatar({id}, {kicked:?})");
                let expected = legacy.remove_avatar(id, kicked.clone());
                let mut d = Draft::new(&new);
                let events = d.remove_avatar(id, kicked);
                let preview = d.finish(events, now);
                assert_eq!(expected, new.commit(preview).expect("current"), "{at}: {what}");
            }
            10 => {
                // A user's worn list, through the draft's `worn_changed`.
                let user = user(&mut rng);
                what = format!("worn_changed({user})");
                let expected = legacy.worn_changed(&user);
                let mut d = Draft::new(&new);
                let event = d.worn_changed(&user);
                let preview = d.finish(event.clone().into_iter().collect(), now);
                new.commit(preview).expect("current");
                assert_eq!(expected, event, "{at}: {what}");
            }
            _ => {
                let actor = if rng.chance(30) {
                    any_id(&mut rng, &new)
                } else {
                    rng.pick(&avatar_ids(&new)).unwrap_or(0)
                };
                let command = random_command(&mut rng, &new, actor);
                let command = aim_at_own_item(&mut rng, &new, actor, command);
                what = format!("{actor}: {command:?}");
                let kind = name_of(&command);
                if super::super::ported(&command) {
                    // A preview's events are what `apply` returns.
                    let previewed = new
                        .preview(actor, command.clone(), now)
                        .map(|preview| preview.events().to_vec());
                    let sitters = |w: &World| -> Vec<(EntityId, Vec3)> {
                        w.avatars
                            .values()
                            .map(|p| (p.avatar.id, p.avatar.transform.position))
                            .collect()
                    };
                    let before = sitters(&new);
                    let situation = situation_of(&new, actor, &command);
                    let mover = new.avatars.get(&actor).cloned();
                    let got = new.apply(actor, command.clone(), now);
                    for key in details(&kind, situation, &got) {
                        *coverage.entry(key).or_default() += 1;
                    }
                    for case in
                        movement_cases(&command, mover.as_ref(), new.avatars.get(&actor), &got)
                    {
                        *coverage.entry(case.to_owned()).or_default() += 1;
                    }
                    assert_eq!(previewed, got, "{at}: {what}: preview");
                    for case in got.as_ref().map(|e| cases_3a_3e(&command, e)).unwrap_or_default() {
                        *coverage.entry(case.to_owned()).or_default() += 1;
                    }
                    if got.is_ok()
                        && before.iter().any(|(id, at)| {
                            new.avatars.get(id).is_some_and(|p| {
                                p.avatar.transform.seated_on.is_some()
                                    && p.avatar.transform.position != *at
                            })
                        })
                    {
                        *coverage.entry(format!("{kind} moved a sitter")).or_default() += 1;
                    }
                    assert_eq!(legacy.legacy_apply(actor, command, now), got, "{at}: {what}");
                    for event in got.iter().flatten() {
                        *coverage
                            .entry(format!("{kind} -> {}", name_of(&event.kind)))
                            .or_default() += 1;
                    }
                    let outcome = got.as_ref().map_or_else(name_of, |_| "ok".to_owned());
                    *coverage.entry(format!("{kind} {outcome}")).or_default() += 1;
                    inventory_coverage(&kind, &got, coverage);
                } else {
                    let got = new.apply(actor, command.clone(), now);
                    assert_eq!(legacy.legacy_apply(actor, command, now), got, "{at}: {what}");
                    let outcome = got.as_ref().map_or_else(name_of, |_| "ok".to_owned());
                    *coverage.entry(format!("{kind} {outcome}")).or_default() += 1;
                }
            }
        }
        // Whether the objects changed at all (what `seen_changes` notices).
        assert_eq!(
            legacy.objects.changes() != changes.0,
            new.objects.changes() != changes.1,
            "{at}: {what}: objects changed or not"
        );
        // The draft's count of scripts is the world's.
        assert_eq!(Draft::new(&new).scripted_count(), new.scripted_count(), "{at}");
        assert_same(&legacy, &new, &format!("{at}: {what}"));
    }
}

#[test]
fn preview_and_commit_do_what_the_old_code_did() {
    let mut coverage = Coverage::new();
    for seed in 1..=50 {
        run(seed, 500, &mut coverage);
    }
    eprintln!("{coverage:#?}");
    // Every command kind succeeded and was refused, and the ported ones did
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
        // Linking, chat history, observe and admin (L1a step 3a, 3e).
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
    // Movement (step 3d): each refusal of a report, reports of a seated
    // avatar, the passable objects, ways found or not, a stopped move.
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
    // Scripting, touch and sitting (step 3c): each situation and refusal.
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
    // The inventory (L1a step 3b): take, place and give with their scripts
    // and limits, and the worn items.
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
        // on here: `inventory_edge_cases_do_what_the_old_code_did` has it.
        "InventoryRunWhileWornSet -> WornScriptStopped",
    ] {
        assert!(count(key) > 0, "never: {key}");
    }
}

/// Runs `command` on two copies of `w`, one through the old code and one
/// through `apply`, and checks they agree; keeps the new copy.
fn both(w: &mut World, actor: EntityId, command: Command) -> Result<Vec<Event>, WorldError> {
    let mut legacy = w.clone();
    let expected = legacy.legacy_apply(actor, command.clone(), T0);
    let got = w.apply(actor, command, T0);
    assert_eq!(expected, got);
    assert_same(&legacy, w, "inventory case");
    got
}

/// Inventory refusals that random sequences reach too rarely to rely on.
#[test]
fn inventory_edge_cases_do_what_the_old_code_did() {
    let mut w = world_with(|config| config.limits.max_scripted_objects = 2);
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let item = |w: &mut World| -> EntityId {
        let id = create(w, a, spec_at(Vec3::new(1.0, 0.5, 1.0)));
        w.set_script_flags(id, true, false).unwrap();
        item_of_take(&both(w, a, Command::InventoryTake { object_id: id }).unwrap())
    };
    let (hat, cap) = (item(&mut w), item(&mut w));
    // A worn script that is switched off, then on again over the limit.
    both(&mut w, a, Command::InventoryWear { item_id: hat, point: AttachPoint::Head }).unwrap();
    let off = Command::InventoryRunWhileWornSet { item_id: hat, run_while_worn: false };
    both(&mut w, a, off).unwrap();
    let mut scripted = Vec::new();
    for _ in 0..2 {
        let id = create(&mut w, a, spec_at(Vec3::new(-1.0, 0.5, 1.0)));
        w.set_script_flags(id, true, false).unwrap();
        scripted.push(id);
    }
    let on = Command::InventoryRunWhileWornSet { item_id: hat, run_while_worn: true };
    assert!(matches!(both(&mut w, a, on.clone()), Err(WorldError::LimitExceeded(_))));
    assert!(!w.inventories[&hat].run_while_worn, "the refusal kept the old value");
    // Wearing a scripted item over the limit.
    let wear = Command::InventoryWear { item_id: cap, point: AttachPoint::Chest };
    assert!(matches!(both(&mut w, a, wear), Err(WorldError::LimitExceeded(_))));
    assert_eq!(w.inventories[&cap].worn_at, None, "the refusal kept it unworn");
    // Placing a scripted item over the limit.
    let place = Command::InventoryPlace { item_id: cap, position: Vec3::new(3.0, 0.5, 3.0) };
    assert!(matches!(both(&mut w, a, place), Err(WorldError::LimitExceeded(_))));
    // Giving to someone who has left.
    w.leave(b, T0);
    let give = Command::InventoryGive { item_id: cap, avatar_id: b };
    assert!(matches!(both(&mut w, a, give), Err(WorldError::NotFound(_))));
    // Under the limit again, switching the worn script on starts it.
    both(&mut w, a, Command::ObjectDelete { id: scripted[0] }).unwrap();
    let events = both(&mut w, a, on).unwrap();
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::WornScriptStarted { .. })));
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

/// The full run of the design note (200 seeds × 500 steps); about 25 s
/// in a debug build: `cargo test -p tv-world -- --ignored equivalence`.
#[test]
#[ignore]
fn preview_and_commit_do_what_the_old_code_did_long() {
    let mut coverage = Coverage::new();
    for seed in 1..=200 {
        run(seed, 500, &mut coverage);
    }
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
/// (passable, then left behind), and a walk stopped after a few ticks. Each
/// command runs through the old code and through the draft; the movement
/// cases it met are collected and checked.
#[test]
fn movement_edge_cases_do_what_the_old_code_did() {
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
    let mut step = |w: &mut World, command: Command, now: i64| {
        let mover = w.avatars.get(&b).cloned();
        let mut legacy = w.clone();
        let expected = legacy.legacy_apply(b, command.clone(), now);
        let got = w.apply(b, command.clone(), now);
        assert_eq!(expected, got, "{command:?}");
        assert_same(&legacy, w, &format!("{command:?}"));
        cases.extend(movement_cases(&command, mover.as_ref(), w.avatars.get(&b), &got));
    };
    let report = |x: f32| Command::AvatarState(transform(Vec3::new(x, 0.0, 0.0), MoveMode::Walk));

    // Boxed in: the walk finds no way, and ends at the next tick.
    step(&mut w, Command::MoveTo { target: Vec3::new(6.0, 0.0, 0.0), mode: MoveMode::Walk }, now);
    w.tick(0.05, now + 50);
    // Through the wall in one report.
    now += 1_000;
    step(&mut w, report(1.0), now);
    // A wall moved onto the avatar may be walked out of; once left, no longer.
    let wall = walls[1];
    step(
        &mut w,
        Command::ObjectUpdate {
            id: wall,
            patch: ObjectPatch {
                position: Some(Vec3::new(0.1, 1.5, 0.0)),
                ..ObjectPatch::default()
            },
        },
        now,
    );
    now += 1_000;
    step(&mut w, report(0.3), now);
    now += 1_000;
    step(&mut w, report(0.0), now);
    // Out of the box (its walls gone), a walk that gets going and is stopped.
    for id in &walls {
        step(&mut w, Command::ObjectDelete { id: *id }, now);
    }
    step(&mut w, Command::MoveTo { target: Vec3::new(6.0, 0.0, 0.0), mode: MoveMode::Walk }, now);
    for k in 1..=3 {
        w.tick(0.1, now + k * 100);
    }
    now += 400;
    step(&mut w, Command::Stop, now);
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
/// told, its scripts stop, its items come off and it stands up, the same
/// through the old code and through the draft. Too rare for the random runs.
#[test]
fn kick_and_ban_of_a_seated_wearer_do_what_the_old_code_did() {
    let mut w = world();
    let own = join(&mut w, "own", Role::Owner);
    let b1 = join(&mut w, "b1", Role::Builder);
    let x = create(&mut w, b1, spec_at(Vec3::new(2.0, 0.5, 0.0)));
    w.set_script_flags(x, true, true).unwrap();
    let events = w.apply(b1, Command::InventoryTake { object_id: x }, T0).unwrap();
    let item = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        })
        .expect("taken");
    w.apply(b1, Command::InventoryWear { item_id: item, point: AttachPoint::Head }, T0).unwrap();
    w.set_script_flags(item, true, true).unwrap();
    let seat = create(&mut w, own, ObjectSpec { seat: true, ..spec_at(Vec3::new(-2.0, 0.5, 0.0)) });
    place(&mut w, b1, Vec3::new(-1.0, 0.0, 0.0), 0.0);
    w.apply(b1, Command::Sit { id: seat }, T0).unwrap();
    assert!(w.worn_script_runs(item));

    for command in [
        Command::Kick { user_id: "b1".into(), reason: String::new() },
        Command::Ban { user_id: "b1".into(), reason: "go".to_owned() },
    ] {
        let (mut legacy, mut new) = (w.clone(), w.clone());
        let expected = legacy.legacy_apply(own, command.clone(), T0);
        let got = new.apply(own, command.clone(), T0);
        assert_eq!(expected, got, "{command:?}");
        let cases = cases_3a_3e(&command, &got.unwrap());
        assert!(cases.contains(&"Kick or Ban of a seated wearer of running scripts"), "{cases:?}");
        assert_same(&legacy, &new, &format!("{command:?}"));
        assert!(new.avatar(b1).is_none() && new.inventories[&item].worn_at.is_none());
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
