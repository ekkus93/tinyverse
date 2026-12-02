//! Scripting rules: touch, floating text, reading and setting scripts, the
//! script flags, and what a script may do to its own object.

use super::*;
use crate::error::WorldError;
use crate::types::{ChatChannel, ChatEntry, Object, ObjectPatch, Shape};

/// Everything a refused command must leave as it was.
fn state(w: &World) -> (Vec<Object>, EntityId, Vec<ChatEntry>) {
    (w.objects().into_iter().cloned().collect(), w.next_entity_id(), w.chat_history(0, 0, T0))
}

/// Applies a command that must fail, checks that nothing changed and returns
/// the error.
fn refused(w: &mut World, actor: EntityId, command: Command) -> WorldError {
    let before = state(w);
    let err = w.apply(actor, command, T0).unwrap_err();
    assert_eq!(state(w), before, "a refused command changed the world");
    err
}

/// Calls a host entry point that must fail and checks that nothing changed.
fn host_refused(
    w: &mut World,
    call: impl FnOnce(&mut World) -> Result<Vec<Event>, WorldError>,
) -> WorldError {
    let before = state(w);
    let err = call(w).unwrap_err();
    assert_eq!(state(w), before, "a refused host call changed the world");
    err
}

/// An object owned by `actor` that has a running script handling touch.
fn touchable_at(w: &mut World, actor: EntityId, spec: ObjectSpec) -> EntityId {
    let id = create(w, actor, spec);
    w.set_script_flags(id, true, true).unwrap();
    id
}

fn touch(id: EntityId) -> Command {
    Command::ObjectTouch { member: 0, id }
}

fn get(id: EntityId) -> Command {
    Command::ScriptGet { id }
}

fn set(id: EntityId, source: &str) -> Command {
    Command::ScriptSet { id, source: source.to_owned() }
}

fn is_invalid(err: &WorldError) -> bool {
    matches!(err, WorldError::InvalidArgument(_))
}

fn is_denied(err: &WorldError) -> bool {
    matches!(err, WorldError::PermissionDenied(_))
}

fn is_not_found(err: &WorldError) -> bool {
    matches!(err, WorldError::NotFound(_))
}

fn is_limit(err: &WorldError) -> bool {
    matches!(err, WorldError::LimitExceeded(_))
}

fn updated(events: &[Event]) -> &Object {
    assert_eq!(events.len(), 1, "{events:?}");
    assert_eq!(events[0].audience, Audience::All);
    match &events[0].kind {
        EventKind::ObjectUpdated { object, by } => {
            assert_eq!(*by, 0, "a host or script change has by 0");
            object
        }
        other => panic!("expected ObjectUpdated, got {other:?}"),
    }
}

// --- touch ---

#[test]
fn any_role_may_touch_and_the_host_hears_of_it() {
    let mut w = world();
    let builder = join(&mut w, "b", Role::Builder);
    let door = touchable_at(&mut w, builder, spec_at(Vec3::new(3.0, 1.0, 0.0)));
    let visitor = join(&mut w, "v", Role::Visitor);
    let owner = join(&mut w, "o", Role::Owner);
    for actor in [visitor, builder, owner] {
        let events = w.apply(actor, touch(door), T0).unwrap();
        assert_eq!(events.len(), 2);
        assert_eq!(events[0], Event::new(Audience::Only(actor), EventKind::Ack));
        assert_eq!(
            events[1],
            Event::new(
                Audience::Host,
                EventKind::ObjectTouched {
                    object: door,
                    by: Box::new(w.avatar(actor).unwrap().clone())
                }
            )
        );
    }
}

#[test]
fn touch_carries_the_avatar_as_it_is_now() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let lamp = touchable_at(&mut w, b, spec_at(Vec3::new(0.0, 0.0, 5.0)));
    place(&mut w, b, Vec3::new(1.0, 0.0, 2.0), 45.0);
    let events = w.apply(b, touch(lamp), T0).unwrap();
    let EventKind::ObjectTouched { by, .. } = &events[1].kind else {
        panic!("expected ObjectTouched");
    };
    assert_eq!(by.transform.position, Vec3::new(1.0, 0.0, 2.0));
    assert_eq!(by.transform.yaw, 45.0);
}

#[test]
fn touching_a_missing_or_untouchable_object_is_refused() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    assert!(is_not_found(&refused(&mut w, b, touch(999))));

    let plain = create(&mut w, b, ObjectSpec::default());
    assert!(is_invalid(&refused(&mut w, b, touch(plain))));

    // A script that does not handle touch, or has failed.
    w.set_script_flags(plain, true, false).unwrap();
    assert!(is_invalid(&refused(&mut w, b, touch(plain))));
}

#[test]
fn touch_distance_is_measured_to_the_surface_up_to_the_radius() {
    let mut w = world();
    let me = join(&mut w, "me", Role::Visitor);
    let b = join(&mut w, "b", Role::Builder);
    let radius = w.config().limits.touch_radius;

    // A 1 m box: centre to surface is 0.5 m.
    let at_edge = touchable_at(&mut w, b, spec_at(Vec3::new(radius + 0.5, 0.0, 0.0)));
    w.apply(me, touch(at_edge), T0).unwrap();
    let beyond = touchable_at(&mut w, b, spec_at(Vec3::new(0.0, 0.0, radius + 0.52)));
    assert!(is_invalid(&refused(&mut w, me, touch(beyond))));

    // Distance counts in three dimensions.
    let high = touchable_at(&mut w, b, spec_at(Vec3::new(0.0, radius + 1.0, 0.0)));
    assert!(is_invalid(&refused(&mut w, me, touch(high))));

    // A large object is reached from further away: its largest axis counts.
    let wall = touchable_at(
        &mut w,
        b,
        ObjectSpec {
            position: Vec3::new(-(radius + 15.0), 0.0, 0.0),
            scale: Vec3::new(1.0, 30.0, 1.0),
            ..Default::default()
        },
    );
    w.apply(me, touch(wall), T0).unwrap();
    let further = touchable_at(
        &mut w,
        b,
        ObjectSpec {
            position: Vec3::new(-(radius + 15.5), 0.0, 0.0),
            scale: Vec3::new(1.0, 30.0, 1.0),
            ..Default::default()
        },
    );
    assert!(is_invalid(&refused(&mut w, me, touch(further))));

    // Standing inside a large object never gives a negative distance.
    let room =
        touchable_at(&mut w, b, ObjectSpec { scale: Vec3::splat(40.0), ..Default::default() });
    w.apply(me, touch(room), T0).unwrap();
}

#[test]
fn nothing_is_touchable_when_scripting_is_off() {
    let mut w = world_with(|c| c.scripts_enabled = false);
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let events = w.set_script_flags(id, true, true).unwrap();
    let object = updated(&events);
    assert!(object.scripted);
    assert!(!object.touchable);
    assert!(is_invalid(&refused(&mut w, b, touch(id))));
}

#[test]
fn loaded_objects_follow_the_flag_rules() {
    let raw = |id, scripted, touchable| Object {
        scripted,
        touchable,
        ..Object::new(id, "u".into(), ObjectSpec::default())
    };
    let objects = vec![raw(1, true, true), raw(2, false, true), raw(3, true, false)];

    let w = World::new(WorldConfig::default(), objects.clone(), 4);
    let flags = |w: &World, id| {
        let o = w.object(id).unwrap();
        (o.scripted, o.touchable)
    };
    assert_eq!(flags(&w, 1), (true, true));
    assert_eq!(flags(&w, 2), (false, false));
    assert_eq!(flags(&w, 3), (true, false));
    assert_eq!(w.scripted_count(), 2);

    let config = WorldConfig { scripts_enabled: false, ..WorldConfig::default() };
    let w = World::new(config, objects, 4);
    assert_eq!(flags(&w, 1), (true, false));
}

// --- reading and setting scripts ---

/// The permission matrix shared by `ScriptGet` and `ScriptSet`.
fn check_script_permissions(command: fn(EntityId) -> Command) {
    let mut w = world();
    let visitor = join(&mut w, "v", Role::Visitor);
    let builder = join(&mut w, "b", Role::Builder);
    let other = join(&mut w, "x", Role::Builder);
    let owner = join(&mut w, "o", Role::Owner);
    let own = create(&mut w, builder, ObjectSpec::default());
    let unlocked = create(&mut w, other, ObjectSpec::default());
    let locked = create(&mut w, other, ObjectSpec { locked: true, ..Default::default() });
    let own_locked = create(&mut w, builder, ObjectSpec { locked: true, ..Default::default() });

    let cases = [
        (visitor, own, false),
        (visitor, unlocked, false),
        (builder, own, true),
        (builder, own_locked, true),
        (builder, unlocked, true),
        (builder, locked, false),
        (owner, own, true),
        (owner, locked, true),
    ];
    for (actor, id, allowed) in cases {
        if allowed {
            let events = w.apply(actor, command(id), T0).unwrap();
            assert_eq!(events.len(), 1);
            assert_eq!(events[0].audience, Audience::Host, "only the host hears of it");
        } else {
            let err = refused(&mut w, actor, command(id));
            assert!(is_denied(&err), "actor {actor} on {id}: {err:?}");
        }
    }
    // Existence is checked before permission.
    assert!(is_not_found(&refused(&mut w, visitor, command(999))));
}

#[test]
fn script_get_follows_the_edit_rule() {
    check_script_permissions(get);
}

#[test]
fn script_set_follows_the_edit_rule() {
    check_script_permissions(|id| set(id, "function on_touch() end"));
}

#[test]
fn script_get_asks_the_host_even_with_scripting_off() {
    let mut w = world_with(|c| c.scripts_enabled = false);
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let events = w.apply(b, get(id), T0).unwrap();
    assert_eq!(
        events,
        vec![Event::new(Audience::Host, EventKind::ScriptRequested { object: id, by: b })]
    );
}

#[test]
fn script_set_hands_the_source_to_the_host_and_changes_nothing() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let before = state(&w);
    let source = "  -- a lamp\nfunction on_touch(who) end\n";
    let events = w.apply(b, set(id, source), T0).unwrap();
    assert_eq!(
        events,
        vec![Event::new(
            Audience::Host,
            EventKind::ScriptSubmitted { object: id, by: b, source: source.to_owned() }
        )]
    );
    assert_eq!(state(&w), before, "the host reports the outcome with set_script_flags");
}

#[test]
fn script_set_is_refused_with_scripting_off() {
    let mut w = world_with(|c| c.scripts_enabled = false);
    let v = join(&mut w, "v", Role::Visitor);
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    assert_eq!(refused(&mut w, b, set(id, "x = 1")), WorldError::ScriptsDisabled);
    assert_eq!(refused(&mut w, b, set(id, "")), WorldError::ScriptsDisabled);
    // Existence and permission come first.
    assert!(is_not_found(&refused(&mut w, b, set(999, "x = 1"))));
    assert!(is_denied(&refused(&mut w, v, set(id, "x = 1"))));
}

#[test]
fn script_source_size_is_limited_in_bytes() {
    let mut w = world_with(|c| c.limits.max_script_bytes = 10);
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    w.apply(b, set(id, &"x".repeat(10)), T0).unwrap();
    assert!(is_invalid(&refused(&mut w, b, set(id, &"x".repeat(11)))));
    // Five characters of two bytes each fit; six do not.
    w.apply(b, set(id, &"é".repeat(5)), T0).unwrap();
    assert!(is_invalid(&refused(&mut w, b, set(id, &"é".repeat(6)))));
}

#[test]
fn the_scripted_object_limit() {
    let mut w = world_with(|c| c.limits.max_scripted_objects = 2);
    let b = join(&mut w, "b", Role::Builder);
    let first = create(&mut w, b, ObjectSpec::default());
    let second = create(&mut w, b, ObjectSpec::default());
    let third = create(&mut w, b, ObjectSpec::default());

    w.apply(b, set(first, "x = 1"), T0).unwrap();
    w.set_script_flags(first, true, false).unwrap();
    // Below the limit a new script is accepted.
    w.apply(b, set(second, "x = 1"), T0).unwrap();
    w.set_script_flags(second, true, true).unwrap();
    assert_eq!(w.scripted_count(), 2);

    // At the limit: no new scripted object...
    assert!(is_limit(&refused(&mut w, b, set(third, "x = 1"))));
    // ...but replacing an existing script and removing one are fine.
    w.apply(b, set(first, "x = 2"), T0).unwrap();
    w.apply(b, set(second, ""), T0).unwrap();
    w.apply(b, set(third, ""), T0).unwrap();

    // Once the host has removed a script there is room again.
    w.set_script_flags(second, false, false).unwrap();
    assert_eq!(w.scripted_count(), 1);
    w.apply(b, set(third, "x = 1"), T0).unwrap();
}

#[test]
fn the_size_check_comes_before_the_limit_check() {
    let mut w = world_with(|c| {
        c.limits.max_scripted_objects = 0;
        c.limits.max_script_bytes = 4;
    });
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    assert!(is_invalid(&refused(&mut w, b, set(id, "x = 1"))));
    assert!(is_limit(&refused(&mut w, b, set(id, "x=1"))));
}

// --- the script flags ---

#[test]
fn script_flags_are_announced_only_when_they_change() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());

    assert!(w.set_script_flags(id, false, false).unwrap().is_empty());

    let object = updated(&w.set_script_flags(id, true, true).unwrap()).clone();
    assert!(object.scripted && object.touchable);
    assert_eq!(w.object(id), Some(&object));
    assert!(w.set_script_flags(id, true, true).unwrap().is_empty());

    // The script failed.
    let object = updated(&w.set_script_flags(id, true, false).unwrap()).clone();
    assert!(object.scripted && !object.touchable);

    let object = updated(&w.set_script_flags(id, false, false).unwrap()).clone();
    assert!(!object.scripted && !object.touchable);
}

#[test]
fn touchable_requires_scripted() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    // Stored as not touchable, so nothing changed.
    assert!(w.set_script_flags(id, false, true).unwrap().is_empty());
    assert!(!w.object(id).unwrap().touchable);

    w.set_script_flags(id, true, true).unwrap();
    let object = updated(&w.set_script_flags(id, false, true).unwrap()).clone();
    assert!(!object.scripted && !object.touchable);
}

#[test]
fn script_flags_of_a_missing_object() {
    let mut w = world();
    assert!(is_not_found(&host_refused(&mut w, |w| w.set_script_flags(7, true, true))));
}

#[test]
fn created_objects_have_no_script_and_edits_keep_the_flags() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let object = w.object(id).unwrap();
    assert!(!object.scripted && !object.touchable);

    w.set_script_flags(id, true, true).unwrap();
    let patch = ObjectPatch { name: Some("Door".into()), ..Default::default() };
    let events = w.apply(b, Command::ObjectUpdate { id, patch }, T0).unwrap();
    let EventKind::ObjectUpdated { object, by } = &events[0].kind else {
        panic!("expected ObjectUpdated");
    };
    assert_eq!(*by, b);
    assert!(object.scripted && object.touchable);
    assert_eq!(w.object(id), Some(object));
}

// --- what a script does to its own object ---

#[test]
fn script_update_changes_the_object_without_a_permission_check() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec { locked: true, ..Default::default() });
    w.set_script_flags(id, true, true).unwrap();
    // The owner need not be present.
    w.leave(b, T0);
    assert!(w.avatars().is_empty());

    let patch = ObjectPatch {
        position: Some(Vec3::new(1.0, 0.0, 0.0)),
        solid: Some(false),
        text: Some("  Open  ".into()),
        ..Default::default()
    };
    let object = updated(&w.script_update(id, patch).unwrap()).clone();
    assert_eq!(object.spec.position, Vec3::new(1.0, 0.0, 0.0));
    assert!(!object.spec.solid);
    assert_eq!(object.spec.text, "Open");
    assert!(object.spec.locked);
    assert!(object.scripted && object.touchable, "the flags are kept");
    assert_eq!(w.object(id), Some(&object));
}

#[test]
fn script_update_may_not_change_shape_or_lock() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    for patch in [
        ObjectPatch { shape: Some(Shape::Sphere), ..Default::default() },
        ObjectPatch { shape: Some(Shape::Box), ..Default::default() },
        ObjectPatch { locked: Some(true), ..Default::default() },
        ObjectPatch { locked: Some(false), name: Some("x".into()), ..Default::default() },
    ] {
        let err = host_refused(&mut w, |w| w.script_update(id, patch.clone()));
        assert!(is_invalid(&err), "{patch:?} gave {err:?}");
    }
}

#[test]
fn script_update_is_validated_like_object_update() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let limits = w.config().limits.clone();

    assert!(is_not_found(&host_refused(&mut w, |w| w.script_update(999, ObjectPatch::default()))));
    let out = ObjectPatch { position: Some(Vec3::new(0.0, 1000.0, 0.0)), ..Default::default() };
    assert!(matches!(
        host_refused(&mut w, |w| w.script_update(id, out)),
        WorldError::OutOfBounds(_)
    ));
    for patch in [
        ObjectPatch { scale: Some(Vec3::splat(limits.max_scale * 2.0)), ..Default::default() },
        ObjectPatch { name: Some("n".repeat(limits.max_name_chars + 1)), ..Default::default() },
        ObjectPatch { text: Some("t".repeat(limits.max_text_chars + 1)), ..Default::default() },
        ObjectPatch { text: Some("tab\there".into()), ..Default::default() },
        ObjectPatch {
            rotation: Some(Quat::from_xyzw(f32::NAN, 0.0, 0.0, 1.0)),
            ..Default::default()
        },
    ] {
        let err = host_refused(&mut w, |w| w.script_update(id, patch.clone()));
        assert!(is_invalid(&err), "{patch:?} gave {err:?}");
    }
}

// --- an object speaking ---

#[test]
fn script_say_speaks_locally_around_the_object() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let near = join(&mut w, "near", Role::Visitor);
    let far = join(&mut w, "far", Role::Visitor);
    let centre = Vec3::new(50.0, 0.0, 0.0);
    let radius = w.config().limits.local_chat_radius;
    let fire = create(&mut w, b, ObjectSpec { name: "Campfire".into(), ..spec_at(centre) });
    place(&mut w, near, centre + Vec3::new(0.0, 0.0, radius), 0.0);
    place(&mut w, far, centre + Vec3::new(0.0, 0.0, radius + 0.1), 0.0);
    // The owner, at the origin, is out of earshot and then leaves.
    w.leave(b, T0);

    let events = w.script_say(fire, "  Welcome!  ", T0 + 5).unwrap();
    assert_eq!(
        events,
        vec![Event::new(
            Audience::Set(vec![near]),
            EventKind::Chat(ChatEntry {
                sender_avatar: 0,
                sender_user: "b".into(),
                sender_name: "Campfire".into(),
                sender_kind: ClientKind::Script,
                channel: ChatChannel::Local,
                text: "Welcome!".into(),
                timestamp_ms: T0 + 5,
                sender_object: Some(fire),
            })
        )]
    );
    assert!(w.chat_history(0, 0, T0 + 5).is_empty(), "local chat is never retained");
}

#[test]
fn an_unnamed_object_speaks_as_object() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let events = w.script_say(id, "hi", T0).unwrap();
    let EventKind::Chat(entry) = &events[0].kind else { panic!("expected Chat") };
    assert_eq!(entry.sender_name, "Object");
    assert_eq!(events[0].audience, Audience::Set(vec![b]));
}

#[test]
fn script_say_errors() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let max = w.config().limits.max_chat_chars;
    assert!(is_not_found(&host_refused(&mut w, |w| w.script_say(999, "hi", T0))));
    assert!(is_invalid(&host_refused(&mut w, |w| w.script_say(id, "   ", T0))));
    let long = "x".repeat(max + 1);
    assert!(is_invalid(&host_refused(&mut w, |w| w.script_say(id, &long, T0))));
    w.script_say(id, &"x".repeat(max), T0).unwrap();
}

// --- floating text ---

#[test]
fn floating_text_is_validated_on_create() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let max = w.config().limits.max_text_chars;

    let text_spec = |text: &str| ObjectSpec { text: text.to_owned(), ..Default::default() };
    let id = create(&mut w, b, text_spec("  Score: 3 \t"));
    assert_eq!(w.object(id).unwrap().spec.text, "Score: 3");
    // The length is counted in characters.
    let id = create(&mut w, b, text_spec(&"ü".repeat(max)));
    assert_eq!(w.object(id).unwrap().spec.text.chars().count(), max);

    for bad in ["x".repeat(max + 1), "ü".repeat(max + 1), "a\tb".into(), "bell\u{7}".into()] {
        let err = refused(&mut w, b, Command::ObjectCreate(text_spec(&bad)));
        assert!(is_invalid(&err), "{bad:?} gave {err:?}");
    }
}

#[test]
fn floating_text_is_set_kept_and_removed_by_update() {
    let mut w = world();
    let b = join(&mut w, "b", Role::Builder);
    let id = create(&mut w, b, ObjectSpec::default());
    let max = w.config().limits.max_text_chars;
    let update = |w: &mut World, patch| w.apply(b, Command::ObjectUpdate { id, patch }, T0);

    update(&mut w, ObjectPatch { text: Some(" Hello ".into()), ..Default::default() }).unwrap();
    assert_eq!(w.object(id).unwrap().spec.text, "Hello");
    update(&mut w, ObjectPatch { name: Some("Sign".into()), ..Default::default() }).unwrap();
    assert_eq!(w.object(id).unwrap().spec.text, "Hello");

    let too_long = ObjectPatch { text: Some("x".repeat(max + 1)), ..Default::default() };
    let err = refused(&mut w, b, Command::ObjectUpdate { id, patch: too_long });
    assert!(is_invalid(&err));
    let control = ObjectPatch { text: Some("a\rb".into()), ..Default::default() };
    assert!(is_invalid(&refused(&mut w, b, Command::ObjectUpdate { id, patch: control })));

    update(&mut w, ObjectPatch { text: Some(String::new()), ..Default::default() }).unwrap();
    assert_eq!(w.object(id).unwrap().spec.text, "");
}

// --- observation ---

#[test]
fn the_summary_mentions_floating_text_and_touch() {
    let mut w = world();
    let me = join_agent(&mut w, "Scout", Role::Builder);
    let sign = create(
        &mut w,
        me,
        ObjectSpec {
            name: "Sign".into(),
            text: "Score: 3".into(),
            ..spec_at(Vec3::new(0.0, 0.0, 2.0))
        },
    );
    let button = touchable_at(&mut w, me, spec_at(Vec3::new(0.0, 0.0, 4.0)));
    let events = w.apply(me, Command::Observe { radius: 5.0 }, T0).unwrap();
    let EventKind::Observation(o) = &events[0].kind else { panic!("expected Observation") };
    assert_eq!(
        o.summary,
        format!(
            "You are Scout at (0.0, 0.0, 0.0), facing north.\n\
             No one else within 5 m.\n\
             Objects within 5 m: white box \"Sign\" 1x1x1 m, 2.0 m ahead, id {sign}, \
             showing \"Score: 3\"; white box 1x1x1 m, 4.0 m ahead, id {button}, \
             reacts to touch."
        )
    );
}
