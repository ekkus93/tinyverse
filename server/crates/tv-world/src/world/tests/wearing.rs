//! Wearing items on attachment points (SPEC 19.5).

use super::*;
use crate::error::WorldError;
use crate::types::{AttachPoint, InventoryItem};

const POINTS: [AttachPoint; 5] = [
    AttachPoint::Head,
    AttachPoint::LeftHand,
    AttachPoint::RightHand,
    AttachPoint::Back,
    AttachPoint::Chest,
];

/// Puts a new item (taken from an object the actor builds) into the inventory.
fn new_item(w: &mut World, actor: EntityId) -> EntityId {
    let x = create(w, actor, spec_at(Vec3::new(3.0, 0.5, 3.0)));
    let events = w.apply(actor, Command::InventoryTake { object_id: x }, T0).unwrap();
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::InventoryUpdated(item) => Some(item.id),
            _ => None,
        })
        .expect("InventoryUpdated")
}

fn wear(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    point: AttachPoint,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryWear { item_id: item, point }, T0)
}

fn take_off(w: &mut World, actor: EntityId, item: EntityId) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryTakeOff { item_id: item }, T0)
}

fn fit(
    w: &mut World,
    actor: EntityId,
    item: EntityId,
    position: Vec3,
    rotation: Quat,
    scale: Vec3,
) -> Result<Vec<Event>, WorldError> {
    w.apply(actor, Command::InventoryFit { item_id: item, position, rotation, scale }, T0)
}

fn worn_event(events: &[Event]) -> (EntityId, Vec<InventoryItem>, Audience) {
    events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::AvatarWorn { avatar, items } => {
                Some((*avatar, items.clone(), e.audience.clone()))
            }
            _ => None,
        })
        .expect("AvatarWorn")
}

fn worn_ids(w: &World, avatar: EntityId) -> Vec<EntityId> {
    w.avatar(avatar).unwrap().worn.iter().map(|i| i.id).collect()
}

#[test]
fn an_item_is_worn_on_each_point_by_any_role() {
    for role in [Role::Visitor, Role::Builder, Role::Owner] {
        for point in POINTS {
            let mut w = world();
            let maker = join(&mut w, "maker", Role::Builder);
            let id = new_item(&mut w, maker);
            // Hand the item to the wearer, who may be a visitor.
            let actor = join(&mut w, "u", role);
            let item = InventoryItem { owner: "u".into(), ..w.inventory_item(id).unwrap().clone() };
            w.load_inventories(vec![item]);
            let events = wear(&mut w, actor, id, point).unwrap();
            assert!(events.contains(&Event::new(Audience::Only(actor), EventKind::Ack)));
            let item = w.inventory_item(id).unwrap();
            assert_eq!(item.worn_at, Some(point));
            // Identity fit by default.
            assert_eq!(item.fit_position, Vec3::ZERO);
            assert_eq!(item.fit_rotation, Quat::IDENTITY);
            assert_eq!(item.fit_scale, Vec3::ONE);
            assert_eq!(worn_ids(&w, actor), vec![id]);
        }
    }
}

#[test]
fn wearing_is_announced_to_all_and_the_owner_gets_the_item() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let _other = join(&mut w, "o", Role::Visitor);
    let id = new_item(&mut w, b);
    let events = wear(&mut w, b, id, AttachPoint::Head).unwrap();
    let (avatar, items, audience) = worn_event(&events);
    assert_eq!((avatar, audience), (b, Audience::All));
    assert_eq!(items.len(), 1);
    assert_eq!(items[0].id, id);
    assert_eq!(items[0].worn_at, Some(AttachPoint::Head));
    assert_eq!(items[0].objects.len(), 1);
    let updated = events
        .iter()
        .find(|e| matches!(e.kind, EventKind::InventoryUpdated(_)))
        .expect("InventoryUpdated");
    assert_eq!(updated.audience, Audience::Only(b));
    let EventKind::InventoryUpdated(item) = &updated.kind else { unreachable!() };
    assert_eq!(item.worn_at, Some(AttachPoint::Head));

    let events = take_off(&mut w, b, id).unwrap();
    let (avatar, items, audience) = worn_event(&events);
    assert_eq!((avatar, audience), (b, Audience::All));
    assert!(items.is_empty());
    assert!(events.contains(&Event::new(Audience::Only(b), EventKind::Ack)));
    assert_eq!(w.inventory_item(id).unwrap().worn_at, None);
    assert!(w.avatar(b).unwrap().worn.is_empty());
}

#[test]
fn one_item_per_point_and_one_point_per_item() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let first = new_item(&mut w, b);
    let second = new_item(&mut w, b);
    wear(&mut w, b, first, AttachPoint::Head).unwrap();
    assert!(matches!(
        wear(&mut w, b, second, AttachPoint::Head),
        Err(WorldError::InvalidArgument(_))
    ));
    assert!(matches!(
        wear(&mut w, b, first, AttachPoint::Back),
        Err(WorldError::InvalidArgument(_))
    ));
    wear(&mut w, b, second, AttachPoint::Back).unwrap();
    assert_eq!(worn_ids(&w, b), vec![first, second]);
    // Taking one off frees its point.
    take_off(&mut w, b, first).unwrap();
    wear(&mut w, b, first, AttachPoint::Head).unwrap();
}

#[test]
fn at_most_five_items_are_worn() {
    let mut w = world();
    assert_eq!(w.config().limits.max_worn_items, 5);
    let b = join(&mut w, "b", Role::Builder);
    let ids: Vec<_> = (0..6).map(|_| new_item(&mut w, b)).collect();
    for (id, point) in ids.iter().zip(POINTS) {
        wear(&mut w, b, *id, point).unwrap();
    }
    // All five points are in use, so a sixth point does not exist; lower the
    // limit to see the count refuse before the point does.
    let mut w = world_with(|c| c.limits.max_worn_items = 2);
    let b = join(&mut w, "b", Role::Builder);
    let ids: Vec<_> = (0..3).map(|_| new_item(&mut w, b)).collect();
    wear(&mut w, b, ids[0], AttachPoint::Head).unwrap();
    wear(&mut w, b, ids[1], AttachPoint::Back).unwrap();
    assert!(matches!(
        wear(&mut w, b, ids[2], AttachPoint::Chest),
        Err(WorldError::LimitExceeded(_))
    ));
    assert_eq!(worn_ids(&w, b).len(), 2);
}

#[test]
fn only_the_owner_wears_takes_off_and_fits() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let o = join(&mut w, "o", Role::Owner);
    let id = new_item(&mut w, a);
    assert!(matches!(wear(&mut w, o, id, AttachPoint::Head), Err(WorldError::NotFound(_))));
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    assert!(matches!(take_off(&mut w, o, id), Err(WorldError::NotFound(_))));
    assert!(matches!(
        fit(&mut w, o, id, Vec3::ZERO, Quat::IDENTITY, Vec3::ONE),
        Err(WorldError::NotFound(_))
    ));
    // Taking off what is not worn, or fitting it, is NotFound too.
    let loose = new_item(&mut w, a);
    assert!(matches!(take_off(&mut w, a, loose), Err(WorldError::NotFound(_))));
    assert!(matches!(
        fit(&mut w, a, loose, Vec3::ZERO, Quat::IDENTITY, Vec3::ONE),
        Err(WorldError::NotFound(_))
    ));
}

#[test]
fn a_worn_item_cannot_be_given_or_moved_by_place() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    let give = w.apply(a, Command::InventoryGive { item_id: id, avatar_id: b }, T0);
    assert!(matches!(give, Err(WorldError::PermissionDenied(m)) if m.contains("take it off")));

    // A one-of-a-kind item held by a non-creator: place would move it.
    let mut item = w.inventory_item(id).unwrap().clone();
    item.owner = "b".into();
    item.creator = "a".into();
    item.copy = false;
    item.worn_at = None;
    w.load_inventories(vec![item]);
    wear(&mut w, b, id, AttachPoint::Back).unwrap();
    let place = w.apply(b, Command::InventoryPlace { item_id: id, position: Vec3::ZERO }, T0);
    assert!(matches!(place, Err(WorldError::PermissionDenied(m)) if m.contains("take it off")));
    assert!(w.inventory_item(id).is_some());

    // A place that copies stays allowed, and so are rename and fit.
    let mut item = w.inventory_item(id).unwrap().clone();
    item.copy = true;
    w.load_inventories(vec![InventoryItem { worn_at: None, ..item }]);
    wear(&mut w, b, id, AttachPoint::Back).unwrap();
    w.apply(b, Command::InventoryPlace { item_id: id, position: Vec3::ZERO }, T0).unwrap();
    w.apply(b, Command::InventoryRename { item_id: id, name: "cap".into() }, T0).unwrap();
    assert_eq!(w.avatar(b).unwrap().worn[0].name, "cap");
    fit(&mut w, b, id, Vec3::ZERO, Quat::IDENTITY, Vec3::ONE).unwrap();
}

#[test]
fn deleting_a_worn_item_clears_it_and_announces() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::Chest).unwrap();
    let events = w.apply(a, Command::InventoryDelete { item_id: id }, T0).unwrap();
    assert!(events.contains(&Event::new(Audience::Only(a), EventKind::InventoryRemoved { id })));
    let (avatar, items, audience) = worn_event(&events);
    assert_eq!((avatar, audience), (a, Audience::All));
    assert!(items.is_empty());
    assert!(w.avatar(a).unwrap().worn.is_empty());
    assert!(w.inventory_item(id).is_none());
}

#[test]
fn leaving_clears_worn_and_announces_but_keeps_the_item() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let b = join(&mut w, "b", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    let events = w.leave(a, T0);
    let (avatar, items, audience) = worn_event(&events);
    assert_eq!((avatar, audience), (a, Audience::All));
    assert!(items.is_empty());
    assert!(events.iter().any(|e| matches!(e.kind, EventKind::AvatarLeft { id } if id == a)));
    let item = w.inventory_item(id).expect("stays in the inventory");
    assert_eq!(item.worn_at, None);
    // Back after the rejoin window: nothing is worn.
    let late = T0 + super::super::REJOIN_WINDOW_MS;
    let (a2, _) = w.join(request("a", "a", Role::Builder), late).unwrap();
    assert!(w.avatar(a2).unwrap().worn.is_empty());
    assert_eq!(w.inventory_item(id).unwrap().worn_at, None);
    assert!(w.avatar(b).unwrap().worn.is_empty());
}

// --- a quick rejoin wears the same items (a phone's file pick) ---

#[test]
fn a_quick_rejoin_wears_the_same_items_with_their_fits() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    let bag = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    wear(&mut w, a, bag, AttachPoint::Back).unwrap();
    let small = Vec3::splat(0.5);
    let turned = Quat::from_rotation_y(0.5);
    fit(&mut w, a, hat, Vec3::new(0.0, 0.1, 0.0), turned, small).unwrap();
    w.leave(a, T0 + 1_000);
    assert_eq!(w.inventory_item(hat).unwrap().worn_at, None, "off while away");

    let (a2, events) = w.join(request("a", "a", Role::Builder), T0 + 20_000).unwrap();
    assert_eq!(worn_ids(&w, a2), vec![hat, bag]);
    let worn = &w.avatar(a2).unwrap().worn;
    assert_eq!(worn[0].worn_at, Some(AttachPoint::Head));
    assert_eq!(worn[1].worn_at, Some(AttachPoint::Back));
    assert_eq!(worn[0].fit_scale, small, "the fit is kept");
    assert!(approx_quat(worn[0].fit_rotation, turned));
    assert_eq!(w.inventory_item(hat).unwrap().worn_at, Some(AttachPoint::Head));
    // Others see the items in the join itself.
    let joined = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::AvatarJoined(avatar) => Some(avatar.clone()),
            _ => None,
        })
        .expect("AvatarJoined");
    assert_eq!(joined.worn.iter().map(|i| i.id).collect::<Vec<_>>(), vec![hat, bag]);
}

#[test]
fn a_new_sign_in_replacing_the_avatar_keeps_what_it_wears() {
    // A phone back from the file picker before the server saw it go.
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    let a2 = join(&mut w, "a", Role::Builder);
    assert_ne!(a, a2);
    assert_eq!(worn_ids(&w, a2), vec![hat]);
}

#[test]
fn a_seated_leaver_keeps_its_items_though_not_its_place() {
    let mut w = world_with(|c| c.spawn_point = Vec3::ZERO);
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    let chair = ObjectSpec {
        position: Vec3::new(0.0, 0.45, 2.0),
        scale: Vec3::new(0.5, 0.1, 0.5),
        seat: true,
        ..ObjectSpec::default()
    };
    let seat = create(&mut w, a, chair);
    w.apply(a, Command::Sit { id: seat }, T0).unwrap();
    w.leave(a, T0 + 1_000);
    let (a2, _) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert_eq!(worn_ids(&w, a2), vec![hat]);
    assert_eq!(w.avatar(a2).unwrap().transform.seated_on, None);
}

#[test]
fn a_kicked_user_comes_back_wearing_nothing() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let owner = join(&mut w, "owner", Role::Owner);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    let kick = Command::Kick { user_id: "a".into(), reason: String::new() };
    w.apply(owner, kick, T0).unwrap();
    w.leave(a, T0 + 100); // the session closes after the kick
    let (a2, _) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert!(worn_ids(&w, a2).is_empty());
}

#[test]
fn a_ban_while_away_clears_what_the_user_wore_and_keeps_the_fit() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let owner = join(&mut w, "owner", Role::Owner);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    let small = Vec3::new(0.5, 0.5, 0.5);
    fit(&mut w, a, hat, Vec3::new(0.0, 0.1, 0.0), Quat::IDENTITY, small).unwrap();
    w.leave(a, T0 + 1_000);
    let ban = Command::Ban { user_id: "a".into(), reason: String::new() };
    w.apply(owner, ban, T0 + 2_000).unwrap();
    let unban = Command::Unban { user_id: "a".into() };
    w.apply(owner, unban, T0 + 3_000).unwrap();
    let (a2, events) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert!(worn_ids(&w, a2).is_empty());
    assert!(events.iter().all(|e| !matches!(e.kind, EventKind::WornScriptStarted { .. })));
    let item = w.inventory_item(hat).unwrap();
    assert_eq!(item.worn_at, None);
    assert_eq!(item.fit_scale, small, "the fit stays with the item");
}

#[test]
fn an_item_deleted_meanwhile_is_skipped_on_a_quick_return() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    let bag = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    wear(&mut w, a, bag, AttachPoint::Back).unwrap();
    w.leave(a, T0 + 1_000);
    let kept = w.inventory_item(bag).unwrap().clone();
    w.load_inventories(vec![kept]);
    let (a2, _) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert_eq!(worn_ids(&w, a2), vec![bag]);
    assert!(w.inventory_item(hat).is_none());
}

#[test]
fn an_item_given_away_meanwhile_is_not_worn_again() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    let bag = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    wear(&mut w, a, bag, AttachPoint::Back).unwrap();
    w.leave(a, T0 + 1_000);
    let given = InventoryItem { owner: "b".into(), ..w.inventory_item(hat).unwrap().clone() };
    let kept = w.inventory_item(bag).unwrap().clone();
    w.load_inventories(vec![given, kept]);
    let (a2, _) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert_eq!(worn_ids(&w, a2), vec![bag]);
    assert_eq!(w.inventory_item(hat).unwrap().worn_at, None);
}

#[test]
fn another_user_does_not_wear_a_leavers_items() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    w.leave(a, T0 + 1_000);
    let b = join(&mut w, "b", Role::Builder);
    assert!(worn_ids(&w, b).is_empty());
    assert_eq!(w.inventory_item(hat).unwrap().worn_at, None);
}

#[test]
fn a_kick_and_a_ban_clear_worn_too() {
    for ban in [false, true] {
        let mut w = world();
        let a = join(&mut w, "a", Role::Builder);
        let owner = join(&mut w, "owner", Role::Owner);
        let id = new_item(&mut w, a);
        wear(&mut w, a, id, AttachPoint::Back).unwrap();
        let (user_id, reason) = ("a".into(), String::new());
        let command =
            if ban { Command::Ban { user_id, reason } } else { Command::Kick { user_id, reason } };
        let events = w.apply(owner, command, T0).unwrap();
        let (avatar, items, audience) = worn_event(&events);
        assert_eq!((avatar, audience), (a, Audience::All));
        assert!(items.is_empty());
        assert_eq!(w.inventory_item(id).unwrap().worn_at, None);
    }
}

#[test]
fn a_leaver_that_wears_nothing_announces_nothing_extra() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let events = w.leave(a, T0);
    assert!(events.iter().all(|e| !matches!(e.kind, EventKind::AvatarWorn { .. })));
}

#[test]
fn fit_is_kept_with_the_item_and_checked() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    let rotation = Quat::from_rotation_y(0.5);
    let events =
        fit(&mut w, a, id, Vec3::new(0.25, -1.0, 1.0), rotation * 2.0, Vec3::new(0.5, 2.0, 64.0))
            .unwrap();
    let (avatar, items, audience) = worn_event(&events);
    assert_eq!((avatar, audience), (a, Audience::All));
    assert_eq!(items[0].fit_position, Vec3::new(0.25, -1.0, 1.0));
    assert!(items[0].fit_rotation.abs_diff_eq(rotation, 1e-5));
    assert_eq!(items[0].fit_scale, Vec3::new(0.5, 2.0, 64.0));
    assert!(events.iter().any(|e| e.audience == Audience::Only(a)
        && matches!(&e.kind, EventKind::InventoryUpdated(i) if i.fit_scale.y == 2.0)));
    // The fit survives taking off and wearing again.
    take_off(&mut w, a, id).unwrap();
    assert_eq!(w.inventory_item(id).unwrap().fit_position, Vec3::new(0.25, -1.0, 1.0));
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    assert_eq!(w.avatar(a).unwrap().worn[0].fit_scale, Vec3::new(0.5, 2.0, 64.0));
    // An all-zero rotation is none.
    let events =
        fit(&mut w, a, id, Vec3::ZERO, Quat::from_xyzw(0.0, 0.0, 0.0, 0.0), Vec3::ONE).unwrap();
    assert_eq!(worn_event(&events).1[0].fit_rotation, Quat::IDENTITY);
}

#[test]
fn fit_out_of_range_or_not_finite_is_refused_and_changes_nothing() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::Head).unwrap();
    let ok = (Vec3::ZERO, Quat::IDENTITY, Vec3::ONE);
    let bad: Vec<(Vec3, Quat, Vec3)> = vec![
        (Vec3::new(1.01, 0.0, 0.0), ok.1, ok.2),
        (Vec3::new(0.0, -1.5, 0.0), ok.1, ok.2),
        (Vec3::new(0.0, 0.0, f32::NAN), ok.1, ok.2),
        (ok.0, Quat::from_xyzw(f32::NAN, 0.0, 0.0, 1.0), ok.2),
        (ok.0, ok.1, Vec3::new(0.0, 1.0, 1.0)),
        (ok.0, ok.1, Vec3::new(1.0, 64.5, 1.0)),
        (ok.0, ok.1, Vec3::new(1.0, 1.0, f32::INFINITY)),
    ];
    for (position, rotation, scale) in bad {
        let err = fit(&mut w, a, id, position, rotation, scale);
        assert!(matches!(err, Err(WorldError::InvalidArgument(_))), "{position} {scale}");
    }
    let item = w.inventory_item(id).unwrap();
    assert_eq!((item.fit_position, item.fit_scale), (Vec3::ZERO, Vec3::ONE));
}

#[test]
fn a_joining_avatar_is_described_with_its_worn_items() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = new_item(&mut w, a);
    wear(&mut w, a, id, AttachPoint::LeftHand).unwrap();
    // The description others receive of an avatar that is present.
    let described = w.avatar(a).unwrap();
    assert_eq!(described.worn.len(), 1);
    assert_eq!(described.worn[0].worn_at, Some(AttachPoint::LeftHand));
    assert_eq!(described.worn[0].objects.len(), 1);
    // And the one in the observation of a neighbour.
    let b = join(&mut w, "b", Role::Builder);
    let events = w.apply(b, Command::Observe { radius: 100.0 }, T0).unwrap();
    let seen = events
        .iter()
        .find_map(|e| match &e.kind {
            EventKind::Observation(o) => Some(o.avatars[0].item.clone()),
            _ => None,
        })
        .expect("Observation");
    assert_eq!(seen.worn.len(), 1);
}

#[test]
fn loaded_items_are_never_worn() {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let id = new_item(&mut w, a);
    let item =
        InventoryItem { worn_at: Some(AttachPoint::Head), ..w.inventory_item(id).unwrap().clone() };
    w.load_inventories(vec![item]);
    assert_eq!(w.inventory_item(id).unwrap().worn_at, None);
}

/// How the ban reached the world while the user was away.
#[derive(Clone, Copy, Debug)]
enum BanRoute {
    /// An Owner bans and unbans through commands.
    InWorld,
    /// The local CLI banned and unbanned behind the world's back; the server
    /// hands the world the ban time at the next join.
    Outside,
    /// No ban at all (a control).
    None,
}

/// Leaves wearing an adjusted item from a non-spawn place, is banned and
/// unbanned while away as `route` says, and returns at `back`.
fn leave_ban_return(route: BanRoute, back: i64) -> (World, EntityId, EntityId, EntityId) {
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let owner = join(&mut w, "owner", Role::Owner);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    fit(&mut w, a, hat, Vec3::new(0.0, 0.1, 0.0), Quat::IDENTITY, Vec3::new(0.5, 0.5, 0.5))
        .unwrap();
    place(&mut w, a, Vec3::new(7.0, 0.0, -6.0), 135.0);
    w.leave(a, T0 + 1_000);
    match route {
        BanRoute::InWorld => {
            let ban = Command::Ban { user_id: "a".into(), reason: String::new() };
            w.apply(owner, ban, T0 + 2_000).unwrap();
            w.apply(owner, Command::Unban { user_id: "a".into() }, T0 + 3_000).unwrap();
        }
        BanRoute::Outside => w.forget_worn_since(&"a".into(), T0 + 2_000),
        BanRoute::None => {}
    }
    let (a2, _) = w.join(request("a", "a", Role::Builder), back).unwrap();
    (w, a2, hat, owner)
}

#[test]
fn a_ban_while_away_keeps_the_place_and_yaw_but_not_the_worn_items() {
    for route in [BanRoute::InWorld, BanRoute::Outside] {
        let (w, a2, hat, _) = leave_ban_return(route, T0 + 5_000);
        let t = &w.avatar(a2).unwrap().transform;
        assert_eq!((t.position, t.yaw), (Vec3::new(7.0, 0.0, -6.0), 135.0), "{route:?}");
        assert!(worn_ids(&w, a2).is_empty(), "{route:?}");
        let item = w.inventory_item(hat).unwrap();
        assert_eq!(item.worn_at, None, "{route:?}");
        assert_eq!(item.fit_scale, Vec3::new(0.5, 0.5, 0.5), "{route:?}");
    }
}

#[test]
fn an_ordinary_quick_return_restores_place_yaw_and_items_and_expiry_forgets_them() {
    let (w, a2, hat, _) = leave_ban_return(BanRoute::None, T0 + 5_000);
    let t = &w.avatar(a2).unwrap().transform;
    assert_eq!((t.position, t.yaw), (Vec3::new(7.0, 0.0, -6.0), 135.0));
    assert_eq!(worn_ids(&w, a2), vec![hat]);
    let late = T0 + 1_000 + super::super::REJOIN_WINDOW_MS;
    let (w, a2, _, _) = leave_ban_return(BanRoute::None, late);
    assert_ne!(w.avatar(a2).unwrap().transform.position, Vec3::new(7.0, 0.0, -6.0));
    assert!(worn_ids(&w, a2).is_empty());
}

#[test]
fn a_ban_before_the_departure_does_not_clear_what_was_worn() {
    // The user was banned, unbanned, came back, and left wearing something.
    let mut w = world();
    let a = join(&mut w, "a", Role::Builder);
    let hat = new_item(&mut w, a);
    wear(&mut w, a, hat, AttachPoint::Head).unwrap();
    w.leave(a, T0 + 1_000);
    w.forget_worn_since(&"a".into(), T0 + 500);
    let (a2, _) = w.join(request("a", "a", Role::Builder), T0 + 5_000).unwrap();
    assert_eq!(worn_ids(&w, a2), vec![hat]);
}
