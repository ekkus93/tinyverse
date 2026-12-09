use super::*;
use tv_world::{Audience, AvatarStateUpdate, Event};

fn avatar(id: u64) -> w::Avatar {
    w::Avatar {
        id,
        user_id: w::UserId(format!("user-{id}")),
        name: format!("A{id}"),
        kind: w::ClientKind::Agent,
        role: w::Role::Builder,
        appearance: w::Appearance {
            body_color: w::Color::new(0.1, 0.2, 0.3, 1.0),
            body_preset: "p".into(),
            ..Default::default()
        },
        transform: w::AvatarTransform {
            position: w::Vec3::new(1.0, 2.0, 3.0),
            yaw: 45.0,
            velocity: w::Vec3::new(0.5, 0.0, 0.0),
            move_mode: w::MoveMode::Run,
            animation: "run".into(),
            seated_on: None,
        },
        worn: Vec::new(),
    }
}

fn object(id: u64) -> w::Object {
    w::Object {
        origin: None,
        id,
        owner: w::UserId("owner".into()),
        scripted: false,
        touchable: false,
        spec: w::ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: "door".into(),
            shape: w::Shape::Wedge,
            position: w::Vec3::new(1.0, 2.0, 3.0),
            rotation: w::Quat::from_xyzw(0.0, 0.6, 0.0, 0.8),
            scale: w::Vec3::new(2.0, 1.0, 0.5),
            color: w::Color::new(1.0, 0.0, 0.0, 0.5),
            material: w::Material::Glass,
            solid: false,
            locked: true,
            text: String::new(),
            seat: true,
            water: true,
            link_group: 0,
        },
    }
}

fn v(x: f32, y: f32, z: f32) -> v1::Vec3 {
    v1::Vec3 { x, y, z }
}

#[test]
fn script_info_states() {
    use tv_script::{Handlers, ScriptError, ScriptState, ScriptStatus};
    let none = script_info(4, None, None);
    assert_eq!(none.object_id, 4);
    assert_eq!(none.state, v1::ScriptState::None as i32);
    assert!(none.source.is_empty() && none.error.is_empty() && none.error_line == 0);

    let running = ScriptStatus {
        state: ScriptState::Running,
        error: None,
        handlers: Handlers { touch: true, ..Default::default() },
    };
    let info = script_info(4, Some("x = 1"), Some(&running));
    assert_eq!(info.state, v1::ScriptState::Running as i32);
    assert_eq!(info.source, "x = 1");
    assert!(info.error.is_empty());

    let refused = ScriptStatus {
        error: Some(ScriptError { message: "too far".into(), line: None }),
        ..running.clone()
    };
    let info = script_info(4, Some("x = 1"), Some(&refused));
    assert_eq!(info.state, v1::ScriptState::Running as i32);
    assert_eq!((info.error.as_str(), info.error_line), ("too far", 0));

    let failed = ScriptStatus {
        state: ScriptState::Failed,
        error: Some(ScriptError { message: "boom".into(), line: Some(3) }),
        handlers: Handlers::default(),
    };
    let info = script_info(4, Some("bad"), Some(&failed));
    assert_eq!(info.state, v1::ScriptState::Failed as i32);
    assert_eq!((info.error.as_str(), info.error_line), ("boom", 3));

    let off = script_info(4, Some("x = 1"), None);
    assert_eq!(off.state, v1::ScriptState::Disabled as i32);
    assert_eq!(off.source, "x = 1");
}

#[test]
fn every_world_error_has_a_code() {
    let cases = [
        (WorldError::NotJoined, v1::ErrorCode::BadRequest),
        (WorldError::WorldFull, v1::ErrorCode::WorldFull),
        (WorldError::PermissionDenied("x".into()), v1::ErrorCode::PermissionDenied),
        (WorldError::NotFound("x".into()), v1::ErrorCode::NotFound),
        (WorldError::InvalidArgument("x".into()), v1::ErrorCode::InvalidArgument),
        (WorldError::OutOfBounds("x".into()), v1::ErrorCode::OutOfBounds),
        (WorldError::LimitExceeded("x".into()), v1::ErrorCode::LimitExceeded),
        (WorldError::ScriptsDisabled, v1::ErrorCode::Script),
    ];
    for (err, code) in cases {
        let refusal = Refusal::from(&err);
        assert_eq!(refusal.code, code);
        assert_eq!(refusal.message, err.to_string());
        assert_eq!(
            refusal.body(),
            S::Error(v1::Error { code: code as i32, message: err.to_string() })
        );
    }
}

#[test]
fn message_types() {
    assert_eq!(message_type(&C::Hello(Default::default())), None);
    assert_eq!(message_type(&C::Chat(Default::default())), Some(MessageType::Chat));
    assert_eq!(message_type(&C::Ping(Default::default())), Some(MessageType::Ping));
    assert_eq!(message_type(&C::ObjectUpdate(Default::default())), Some(MessageType::ObjectUpdate));
    assert_eq!(message_type(&C::ObjectTouch(Default::default())), Some(MessageType::ObjectTouch));
    assert_eq!(message_type(&C::ScriptSet(Default::default())), Some(MessageType::ScriptSet));
    assert_eq!(message_type(&C::ScriptGet(Default::default())), Some(MessageType::ScriptGet));
    assert_eq!(message_type(&C::Sit(Default::default())), Some(MessageType::Sit));
    assert_eq!(message_type(&C::Stand(Default::default())), Some(MessageType::Stand));
}

#[test]
fn sit_stand_and_seats() {
    assert_eq!(command_from(&C::Sit(v1::Sit { object_id: 7 })).unwrap(), Command::Sit { id: 7 });
    assert_eq!(command_from(&C::Stand(v1::Stand {})).unwrap(), Command::Stand);

    // The server says who is seated; a client cannot.
    let mut seated = avatar(1).transform;
    seated.seated_on = Some(9);
    assert_eq!(transform_to(&seated).seated_on, 9);
    assert_eq!(transform_to(&avatar(1).transform).seated_on, 0);
    let mut claimed = transform_to(&seated);
    claimed.seated_on = 9;
    assert_eq!(transform_from(Some(&claimed), "t").unwrap().seated_on, None);

    let o = object(3);
    assert!(spec_to(&o.spec).seat);
    assert!(spec_from(Some(&spec_to(&o.spec)), "s").unwrap().seat);
    assert!(spec_to(&o.spec).water);
    assert!(spec_from(Some(&spec_to(&o.spec)), "s").unwrap().water);
    let dry = w::ObjectSpec { water: false, ..o.spec.clone() };
    assert!(!spec_from(Some(&spec_to(&dry)), "s").unwrap().water);
}

#[test]
fn avatar_state_defaults_and_required_fields() {
    let body = C::AvatarState(v1::AvatarState {
        transform: Some(v1::AvatarTransform {
            position: Some(v(1.0, 0.0, 2.0)),
            yaw: 90.0,
            velocity: None,
            move_mode: 0,
            animation: "idle".into(),
            seated_on: 0,
        }),
    });
    let Command::AvatarState(t) = command_from(&body).unwrap() else { panic!() };
    assert_eq!(t.position, w::Vec3::new(1.0, 0.0, 2.0));
    assert_eq!(t.velocity, w::Vec3::ZERO);
    assert_eq!(t.move_mode, w::MoveMode::Walk);
    assert_eq!(t.yaw, 90.0);
    assert_eq!(t.animation, "idle");

    let err = command_from(&C::AvatarState(v1::AvatarState { transform: None })).unwrap_err();
    assert_eq!(err.code, v1::ErrorCode::InvalidArgument);
    assert!(err.message.contains("avatar_state.transform"), "{}", err.message);

    let err = command_from(&C::AvatarState(v1::AvatarState {
        transform: Some(v1::AvatarTransform::default()),
    }))
    .unwrap_err();
    assert!(err.message.contains("avatar_state.transform.position"), "{}", err.message);

    let err = command_from(&C::AvatarState(v1::AvatarState {
        transform: Some(v1::AvatarTransform {
            position: Some(v(0.0, 0.0, 0.0)),
            move_mode: 9,
            ..Default::default()
        }),
    }))
    .unwrap_err();
    assert_eq!(err.code, v1::ErrorCode::InvalidArgument);
    assert!(err.message.contains("move_mode") && err.message.contains('9'));
}

#[test]
fn move_to_stop_chat_history_observe() {
    let c =
        command_from(&C::MoveTo(v1::MoveTo { target: Some(v(1.0, 2.0, 3.0)), mode: 3 })).unwrap();
    assert_eq!(c, Command::MoveTo { target: w::Vec3::new(1.0, 2.0, 3.0), mode: w::MoveMode::Fly });
    let c =
        command_from(&C::MoveTo(v1::MoveTo { target: Some(v(1.0, 2.0, 3.0)), mode: 0 })).unwrap();
    assert!(matches!(c, Command::MoveTo { mode: w::MoveMode::Walk, .. }));
    let err = command_from(&C::MoveTo(v1::MoveTo { target: None, mode: 1 })).unwrap_err();
    assert!(err.message.contains("move_to.target"));

    assert_eq!(command_from(&C::Stop(v1::Stop {})).unwrap(), Command::Stop);

    let c = command_from(&C::Chat(v1::Chat { channel: 0, text: "hi".into() })).unwrap();
    assert_eq!(c, Command::Chat { channel: w::ChatChannel::Local, text: "hi".into() });
    let c = command_from(&C::Chat(v1::Chat { channel: 2, text: "yo".into() })).unwrap();
    assert_eq!(c, Command::Chat { channel: w::ChatChannel::World, text: "yo".into() });
    assert!(command_from(&C::Chat(v1::Chat { channel: 7, text: "x".into() })).is_err());

    let c = command_from(&C::ChatHistoryRequest(v1::ChatHistoryRequest { since_ms: 5, limit: 3 }))
        .unwrap();
    assert_eq!(c, Command::ChatHistory { since_ms: 5, limit: 3 });

    let c = command_from(&C::Observe(v1::Observe { radius: 12.5 })).unwrap();
    assert_eq!(c, Command::Observe { radius: 12.5 });
}

#[test]
fn object_create_defaults() {
    let spec = v1::ObjectSpec {
        name: "n".into(),
        shape: v1::Shape::Sphere as i32,
        position: Some(v(1.0, 2.0, 3.0)),
        ..Default::default()
    };
    let c = command_from(&C::ObjectCreate(v1::ObjectCreate { spec: Some(spec.clone()) })).unwrap();
    let Command::ObjectCreate(s) = c else { panic!() };
    assert_eq!(s.shape, w::Shape::Sphere);
    assert_eq!(s.rotation, w::Quat::IDENTITY);
    assert_eq!(s.scale, w::Vec3::ONE);
    assert_eq!(s.color, w::Color::WHITE);
    assert_eq!(s.material, w::Material::Matte);
    assert!(!s.solid && !s.locked);

    // All-zero quaternion is identity; a real one is kept.
    let with_rot = v1::ObjectSpec {
        rotation: Some(v1::Quat { x: 0.0, y: 0.0, z: 0.0, w: 0.0 }),
        ..spec.clone()
    };
    let Command::ObjectCreate(s) =
        command_from(&C::ObjectCreate(v1::ObjectCreate { spec: Some(with_rot) })).unwrap()
    else {
        panic!()
    };
    assert_eq!(s.rotation, w::Quat::IDENTITY);

    for (bad, needle) in [
        (v1::ObjectSpec { shape: 0, ..spec.clone() }, "object_create.spec.shape"),
        (v1::ObjectSpec { shape: 42, ..spec.clone() }, "object_create.spec.shape"),
        (v1::ObjectSpec { position: None, ..spec.clone() }, "object_create.spec.position"),
        (v1::ObjectSpec { material: 99, ..spec.clone() }, "object_create.spec.material"),
    ] {
        let err = command_from(&C::ObjectCreate(v1::ObjectCreate { spec: Some(bad) })).unwrap_err();
        assert_eq!(err.code, v1::ErrorCode::InvalidArgument);
        assert!(err.message.contains(needle), "{}", err.message);
    }
    let err = command_from(&C::ObjectCreate(v1::ObjectCreate { spec: None })).unwrap_err();
    assert!(err.message.contains("object_create.spec"));
}

#[test]
fn object_update_patch() {
    let u = v1::ObjectUpdate {
        id: 7,
        name: Some("x".into()),
        shape: None,
        position: Some(v(1.0, 1.0, 1.0)),
        rotation: Some(v1::Quat::default()),
        scale: None,
        color: Some(v1::Color { r: 0.0, g: 1.0, b: 0.0, a: 1.0 }),
        material: Some(v1::Material::Metal as i32),
        solid: Some(true),
        locked: None,
        text: None,
        seat: Some(true),
        water: Some(false),
        texture: None,
        mesh: None,
    };
    let Command::ObjectUpdate { id, patch } = command_from(&C::ObjectUpdate(u.clone())).unwrap()
    else {
        panic!()
    };
    assert_eq!(id, 7);
    assert_eq!(
        patch,
        w::ObjectPatch {
            name: Some("x".into()),
            shape: None,
            position: Some(w::Vec3::ONE),
            rotation: Some(w::Quat::IDENTITY),
            scale: None,
            color: Some(w::Color::new(0.0, 1.0, 0.0, 1.0)),
            material: Some(w::Material::Metal),
            solid: Some(true),
            locked: None,
            text: None,
            seat: Some(true),
            water: Some(false),
            texture: None,
            mesh: None,
        }
    );
    let err = command_from(&C::ObjectUpdate(v1::ObjectUpdate { shape: Some(0), ..u })).unwrap_err();
    assert!(err.message.contains("object_update.shape"));
    let Command::ObjectUpdate { patch, .. } =
        command_from(&C::ObjectUpdate(v1::ObjectUpdate { id: 1, ..Default::default() })).unwrap()
    else {
        panic!()
    };
    assert_eq!(patch, w::ObjectPatch::default());
    // The picture is set by name, or cleared with an empty name (SPEC 21.2).
    let Command::ObjectUpdate { patch, .. } = command_from(&C::ObjectUpdate(v1::ObjectUpdate {
        id: 1,
        texture: Some("frame-art".into()),
        ..Default::default()
    }))
    .unwrap() else {
        panic!()
    };
    assert_eq!(patch.texture.as_deref(), Some("frame-art"));
    // The mesh is set by name, or cleared with an empty name (SPEC 22.2).
    let Command::ObjectUpdate { patch, .. } = command_from(&C::ObjectUpdate(v1::ObjectUpdate {
        id: 1,
        mesh: Some("pieta".into()),
        ..Default::default()
    }))
    .unwrap() else {
        panic!()
    };
    assert_eq!(patch.mesh.as_deref(), Some("pieta"));
    assert_eq!(
        command_from(&C::ObjectDelete(v1::ObjectDelete { id: 9 })).unwrap(),
        Command::ObjectDelete { id: 9 }
    );
}

#[test]
fn inventory_messages_convert_both_ways() {
    assert_eq!(
        command_from(&C::InventoryRequest(Default::default())).unwrap(),
        Command::InventoryRequest
    );
    assert_eq!(
        command_from(&C::InventoryTake(v1::InventoryTake { object_id: 4 })).unwrap(),
        Command::InventoryTake { object_id: 4 }
    );
    let place =
        v1::InventoryPlace { item_id: 8, position: Some(v1::Vec3 { x: 1.0, y: 2.0, z: 3.0 }) };
    assert_eq!(
        command_from(&C::InventoryPlace(place)).unwrap(),
        Command::InventoryPlace { item_id: 8, position: w::Vec3::new(1.0, 2.0, 3.0) }
    );
    let missing = v1::InventoryPlace { item_id: 8, position: None };
    let err = command_from(&C::InventoryPlace(missing)).unwrap_err();
    assert!(err.message.contains("inventory_place.position"));
    assert_eq!(
        command_from(&C::InventoryRename(v1::InventoryRename { item_id: 8, name: "x".into() }))
            .unwrap(),
        Command::InventoryRename { item_id: 8, name: "x".into() }
    );
    assert_eq!(
        command_from(&C::InventoryDelete(v1::InventoryDelete { item_id: 8 })).unwrap(),
        Command::InventoryDelete { item_id: 8 }
    );
    assert_eq!(
        command_from(&C::InventoryGive(v1::InventoryGive { item_id: 8, avatar_id: 3 })).unwrap(),
        Command::InventoryGive { item_id: 8, avatar_id: 3 }
    );
    let flags = v1::InventorySetFlags { item_id: 8, copy: true, transfer: false, modify: true };
    assert_eq!(
        command_from(&C::InventorySetFlags(flags)).unwrap(),
        Command::InventorySetFlags { item_id: 8, copy: true, transfer: false, modify: true }
    );
    for (body, want) in [
        (C::InventoryGive(Default::default()), MessageType::InventoryGive),
        (C::InventoryWear(Default::default()), MessageType::InventoryWear),
        (C::InventoryTakeOff(Default::default()), MessageType::InventoryTakeOff),
        (C::InventoryFit(Default::default()), MessageType::InventoryFit),
        (C::InventorySetFlags(Default::default()), MessageType::InventorySetFlags),
        (C::InventoryRequest(Default::default()), MessageType::InventoryRequest),
        (C::InventoryTake(Default::default()), MessageType::InventoryTake),
        (C::InventoryPlace(Default::default()), MessageType::InventoryPlace),
        (C::InventoryRename(Default::default()), MessageType::InventoryRename),
        (C::InventoryDelete(Default::default()), MessageType::InventoryDelete),
        (C::InventoryScriptGet(Default::default()), MessageType::ScriptGet),
        (C::InventoryScriptSet(Default::default()), MessageType::ScriptSet),
        (C::InventoryRunWhileWornSet(Default::default()), MessageType::InventorySetFlags),
    ] {
        assert_eq!(message_type(&body), Some(want));
    }
    assert_eq!(
        command_from(&C::InventoryScriptGet(v1::InventoryScriptGet { member: 0, item_id: 8 }))
            .unwrap(),
        Command::InventoryScriptGet { item_id: 8, member: 0 }
    );
    let set = v1::InventoryScriptSet { member: 0, item_id: 8, source: "x = 1".into() };
    assert_eq!(
        command_from(&C::InventoryScriptSet(set)).unwrap(),
        Command::InventoryScriptSet { item_id: 8, member: 0, source: "x = 1".into() }
    );
    let run = v1::InventoryRunWhileWornSet { item_id: 8, run_while_worn: false };
    assert_eq!(
        command_from(&C::InventoryRunWhileWornSet(run)).unwrap(),
        Command::InventoryRunWhileWornSet { item_id: 8, run_while_worn: false }
    );

    let item = w::InventoryItem {
        script_keys: Vec::new(),
        scripted_members: Vec::new(),
        touchable_members: Vec::new(),
        id: 8,
        owner: "o".into(),
        creator: "c".into(),
        name: "hat".into(),
        objects: vec![w::ObjectSpec::default()],
        copy: true,
        transfer: false,
        modify: true,
        worn_at: Some(w::AttachPoint::Back),
        fit_position: w::Vec3::new(0.5, -0.25, 0.0),
        fit_rotation: w::Quat::from_rotation_y(0.5),
        fit_scale: w::Vec3::new(2.0, 2.0, 2.0),
        run_while_worn: false,
        scripted: true,
        touchable: true,
    };
    let S::InventoryUpdated(u) = event_body(&EventKind::InventoryUpdated(item.clone()), 0).unwrap()
    else {
        panic!()
    };
    let got = u.item.unwrap();
    assert_eq!((got.id, got.owner_id.as_str(), got.creator_id.as_str()), (8, "o", "c"));
    assert_eq!(got.objects.len(), 1);
    assert_eq!((got.copy, got.transfer, got.modify), (true, false, true));
    assert_eq!(got.worn_at, v1::AttachPoint::Back as i32);
    assert_eq!(got.fit_position, Some(v1::Vec3 { x: 0.5, y: -0.25, z: 0.0 }));
    assert_eq!(got.fit_scale, Some(v1::Vec3 { x: 2.0, y: 2.0, z: 2.0 }));
    assert!(got.fit_rotation.is_some());
    assert_eq!((got.run_while_worn, got.has_script, got.touchable), (false, true, true));
    assert!(matches!(
        event_body(&EventKind::InventoryRemoved { id: 8 }, 0),
        Some(S::InventoryRemoved(v1::InventoryRemoved { item_id: 8 }))
    ));
    assert!(matches!(
        event_body(&EventKind::InventoryList(vec![item.clone()]), 0),
        Some(S::InventoryList(l)) if l.items.len() == 1
    ));
    let worn = EventKind::AvatarWorn { avatar: 3, items: vec![item.clone()] };
    let Some(S::AvatarWorn(m)) = event_body(&worn, 0) else { panic!() };
    assert_eq!((m.avatar_id, m.items.len()), (3, 1));
    let mut wearer = avatar(3);
    wearer.worn = vec![item.clone()];
    assert_eq!(avatar_to(&wearer).worn.len(), 1);
    assert_eq!(limits_to(&WorldConfig::default()).max_worn_items, 5);
    let limits = limits_to(&WorldConfig::default());
    assert_eq!((limits.max_inventory_items, limits.max_item_objects), (200, 16));
}

#[test]
fn link_messages_become_link_commands() {
    assert_eq!(
        command_from(&C::ObjectLink(v1::ObjectLink { object_ids: vec![3, 4] })).unwrap(),
        Command::ObjectLink { ids: vec![3, 4] }
    );
    assert_eq!(
        command_from(&C::ObjectUnlink(v1::ObjectUnlink { object_id: 3 })).unwrap(),
        Command::ObjectUnlink { id: 3 }
    );
    let offset = v1::Vec3 { x: 0.0, y: 0.0, z: 2.0 };
    let duplicate = v1::ObjectDuplicate { object_id: 5, offset: Some(offset) };
    assert_eq!(
        command_from(&C::ObjectDuplicate(duplicate)).unwrap(),
        Command::ObjectDuplicate { id: 5, offset: w::Vec3::new(0.0, 0.0, 2.0) }
    );
    let missing = v1::ObjectDuplicate { object_id: 5, offset: None };
    let err = command_from(&C::ObjectDuplicate(missing)).unwrap_err();
    assert!(err.message.contains("object_duplicate.offset"));
}

#[test]
fn unset_appearance_colours_are_all_zero() {
    let grey = v1::Color { r: 0.5, g: 0.5, b: 0.5, a: 1.0 };
    let a = appearance_from(Some(&v1::Appearance {
        body_color: Some(grey),
        hair_style: "bob".into(),
        outfit: "sailor".into(),
        ..Default::default()
    }));
    assert_eq!(a.outfit, "sailor");
    assert_eq!(appearance_to(&a).outfit, "sailor");
    assert_eq!(a.body_color, w::Color::new(0.5, 0.5, 0.5, 1.0));
    for c in [a.skin_color, a.hair_color, a.top_color, a.bottom_color] {
        assert_eq!(c, UNSET_COLOR);
    }
    assert_eq!(a.hair_style, "bob");

    // No appearance at all: every colour unset.
    let none = appearance_from(None);
    for c in [none.body_color, none.skin_color, none.hair_color, none.top_color, none.bottom_color]
    {
        assert_eq!(c, UNSET_COLOR);
    }

    // All-zero goes out as all-zero, present on the wire.
    let out = appearance_to(&a);
    let zero = v1::Color { r: 0.0, g: 0.0, b: 0.0, a: 0.0 };
    assert_eq!(out.body_color, Some(grey));
    assert_eq!(out.skin_color, Some(zero));
    assert_eq!(out.bottom_color, Some(zero));
    let msg = v1::ServerMessage {
        reply_to: 0,
        body: Some(S::AvatarUpdated(v1::AvatarUpdated {
            avatar: Some(v1::AvatarInfo { appearance: Some(out), ..Default::default() }),
        })),
    };
    let tv_proto::Frame::Text(json) = tv_proto::encode(&msg, tv_proto::Encoding::Json) else {
        unreachable!()
    };
    let value: serde_json::Value = serde_json::from_str(&json).unwrap();
    let skin = &value["avatarUpdated"]["avatar"]["appearance"]["skinColor"];
    assert_eq!(*skin, serde_json::json!({"r": 0.0, "g": 0.0, "b": 0.0, "a": 0.0}));

    let err = command_from(&C::SetAppearance(v1::SetAppearance { appearance: None })).unwrap_err();
    assert!(err.message.contains("set_appearance.appearance"));
    let Ok(Command::SetAppearance(set)) =
        command_from(&C::SetAppearance(v1::SetAppearance { appearance: Some(Default::default()) }))
    else {
        panic!()
    };
    assert_eq!(set.top_color, UNSET_COLOR);
}

#[test]
fn object_colour_still_defaults_to_white() {
    let spec = v1::ObjectSpec {
        shape: v1::Shape::Box as i32,
        position: Some(v(0.0, 0.0, 0.0)),
        color: None,
        ..Default::default()
    };
    assert_eq!(spec_from(Some(&spec), "spec").unwrap().color, w::Color::WHITE);
    let patch = patch_from(&v1::ObjectUpdate { id: 1, ..Default::default() }).unwrap();
    assert_eq!(patch.color, None, "a missing colour in an update leaves it unchanged");
}

#[test]
fn the_world_keeps_unset_colours() {
    let mut world = w::World::new(WorldConfig::default(), Vec::new(), 1);
    let partial = appearance_from(Some(&v1::Appearance {
        body_color: Some(v1::Color { r: 0.2, g: 0.4, b: 0.6, a: 1.0 }),
        ..Default::default()
    }));
    let (id, _) = world
        .join(
            w::JoinRequest {
                user_id: w::UserId("u".into()),
                name: "Ada".into(),
                kind: w::ClientKind::Human,
                role: w::Role::Builder,
                appearance: partial.clone(),
            },
            1,
        )
        .unwrap();
    let stored = &world.avatar(id).unwrap().appearance;
    assert_eq!(stored, &partial);
    assert_eq!(stored.skin_color, UNSET_COLOR);

    let events = world
        .apply(id, Command::SetAppearance(appearance_from(Some(&Default::default()))), 2)
        .unwrap();
    let Some(EventKind::AvatarUpdated(a)) = events.first().map(|e| &e.kind) else {
        panic!("{events:?}")
    };
    assert_eq!(a.appearance.body_color, UNSET_COLOR);
    let sent = avatar_to(a).appearance.unwrap();
    assert_eq!(sent.body_color, Some(v1::Color { r: 0.0, g: 0.0, b: 0.0, a: 0.0 }));
}

#[test]
fn admin_commands() {
    use v1::admin::{Action, Ban, Kick, SetRole, Unban};
    let admin = |a| C::Admin(v1::Admin { action: Some(a) });
    assert_eq!(
        command_from(&admin(Action::Kick(Kick { user_id: "u".into(), reason: "r".into() })))
            .unwrap(),
        Command::Kick { user_id: "u".into(), reason: "r".into() }
    );
    assert_eq!(
        command_from(&admin(Action::Ban(Ban { user_id: "u".into(), reason: "r".into() }))).unwrap(),
        Command::Ban { user_id: "u".into(), reason: "r".into() }
    );
    assert_eq!(
        command_from(&admin(Action::Unban(Unban { user_id: "u".into() }))).unwrap(),
        Command::Unban { user_id: "u".into() }
    );
    assert_eq!(
        command_from(&admin(Action::SetRole(SetRole { user_id: "u".into(), role: 1 }))).unwrap(),
        Command::SetRole { user_id: "u".into(), role: w::Role::Visitor }
    );
    for bad in [
        admin(Action::SetRole(SetRole { user_id: "u".into(), role: 0 })),
        admin(Action::SetRole(SetRole { user_id: "u".into(), role: 8 })),
        admin(Action::Kick(Kick { user_id: "".into(), reason: "".into() })),
        C::Admin(v1::Admin { action: None }),
    ] {
        let err = command_from(&bad).unwrap_err();
        assert_eq!(err.code, v1::ErrorCode::InvalidArgument, "{bad:?}");
    }
}

#[test]
fn hello_and_ping_are_not_commands() {
    assert_eq!(
        command_from(&C::Hello(Default::default())).unwrap_err().code,
        v1::ErrorCode::BadRequest
    );
    assert!(command_from(&C::Ping(Default::default())).is_err());
}

#[test]
fn client_kind() {
    assert_eq!(client_kind_from(0, "k").unwrap(), w::ClientKind::Human);
    assert_eq!(client_kind_from(1, "k").unwrap(), w::ClientKind::Human);
    assert_eq!(client_kind_from(2, "k").unwrap(), w::ClientKind::Agent);
    assert!(client_kind_from(3, "k").is_err());
}

#[test]
fn outbound_round_trips_inbound() {
    let o = object(5);
    let proto = object_to(&o);
    assert_eq!(proto.id, 5);
    assert_eq!(proto.owner_id, "owner");
    let back = spec_from(proto.spec.as_ref(), "spec").unwrap();
    assert_eq!(back, o.spec);

    let a = avatar(3);
    let info = avatar_to(&a);
    assert_eq!(info.id, 3);
    assert_eq!(info.kind, v1::ClientKind::Agent as i32);
    assert_eq!(info.role, v1::Role::Builder as i32);
    assert_eq!(appearance_from(info.appearance.as_ref()), a.appearance);
    assert_eq!(transform_from(info.transform.as_ref(), "t").unwrap(), a.transform);
}

#[test]
fn welcome_from_config() {
    let config = WorldConfig::default();
    let w = welcome(&config, &avatar(4), "tok".into(), 1234);
    assert_eq!(w.protocol_version, tv_proto::PROTOCOL_VERSION);
    assert_eq!(w.avatar_id, 4);
    assert_eq!(w.user_id, "user-4");
    assert_eq!(w.session_token, "tok");
    assert_eq!(w.tick_rate_hz, 20);
    assert_eq!(w.server_time_ms, 1234);
    assert_eq!(w.server_version, SERVER_VERSION);
    let info = w.world.unwrap();
    assert_eq!(info.name, config.name);
    assert_eq!(info.bounds_max, Some(vec3_to(config.bounds_max)));
    assert_eq!(info.sky, config.sky);
    let limits = w.limits.unwrap();
    assert_eq!(limits.max_message_bytes, 65536);
    assert_eq!(limits.max_chat_chars, 500);
    assert_eq!(limits.max_objects, 10_000);
    assert_eq!(limits.local_chat_radius, 20.0);
    assert_eq!(limits.fly_speed, 16.0);
    assert_eq!(limits.max_observe_radius, 100.0);
}

#[test]
fn snapshot_chunking() {
    let avatars: Vec<_> = (1..=3).map(|i| avatar_to(&avatar(i))).collect();
    let objects: Vec<_> = (10..260).map(|i| object_to(&object(i))).collect();

    let chunks = snapshot_chunks(avatars.clone(), objects.clone());
    assert_eq!(chunks.len(), 3);
    assert_eq!(chunks[0].avatars.len(), 3);
    assert!(chunks[1].avatars.is_empty() && chunks[2].avatars.is_empty());
    assert_eq!(chunks.iter().map(|c| c.objects.len()).collect::<Vec<_>>(), vec![100, 100, 50]);
    assert_eq!(chunks.iter().map(|c| c.last).collect::<Vec<_>>(), vec![false, false, true]);
    let all: Vec<_> = chunks.iter().flat_map(|c| c.objects.clone()).collect();
    assert_eq!(all, objects);

    let empty = snapshot_chunks(Vec::new(), Vec::new());
    assert_eq!(empty, vec![v1::Snapshot { avatars: vec![], objects: vec![], last: true }]);

    let exact = snapshot_chunks(avatars, objects[..100].to_vec());
    assert_eq!(exact.len(), 1);
    assert!(exact[0].last);
}

#[test]
fn avatar_states_filtering() {
    let t = w::AvatarTransform::default();
    let updates = vec![
        AvatarStateUpdate { id: 1, transform: t.clone(), server_driven: false },
        AvatarStateUpdate { id: 2, transform: t.clone(), server_driven: true },
    ];
    let ids = |b: Option<S>| match b {
        Some(S::AvatarStates(s)) => {
            assert_eq!(s.server_time_ms, 99);
            s.states.iter().map(|e| e.avatar_id).collect::<Vec<_>>()
        }
        None => vec![],
        other => panic!("{other:?}"),
    };
    assert_eq!(ids(avatar_states_to(&updates, None, 99)), vec![1, 2]);
    assert_eq!(ids(avatar_states_to(&updates, Some(1), 99)), vec![2]);
    assert_eq!(ids(avatar_states_to(&updates, Some(2), 99)), vec![1, 2]);
    assert_eq!(ids(avatar_states_to(&updates, Some(3), 99)), vec![1, 2]);
    assert!(avatar_states_to(&updates[..1], Some(1), 99).is_none());
}

#[test]
fn every_event_kind_converts() {
    let a = avatar(1);
    let o = object(2);
    let entry = w::ChatEntry {
        sender_avatar: 1,
        sender_user: "u".into(),
        sender_name: "A".into(),
        sender_kind: w::ClientKind::Human,
        channel: w::ChatChannel::World,
        text: "hi".into(),
        timestamp_ms: 5,
        sender_object: None,
    };
    let observation = w::Observation {
        observer: a.clone(),
        avatars: vec![w::Seen { item: a.clone(), distance: 1.0, bearing: -10.0 }],
        objects: vec![w::Seen { item: o.clone(), distance: 2.0, bearing: 20.0 }],
        summary: "s".into(),
        truncated: true,
        radius: 30.0,
    };
    let kinds = vec![
        EventKind::AvatarJoined(a.clone()),
        EventKind::AvatarLeft { id: 1 },
        EventKind::AvatarStates(vec![AvatarStateUpdate {
            id: 1,
            transform: a.transform.clone(),
            server_driven: false,
        }]),
        EventKind::AvatarCorrection { transform: a.transform.clone(), reason: "fast".into() },
        EventKind::AvatarUpdated(a.clone()),
        EventKind::Chat(entry.clone()),
        EventKind::ChatHistory(vec![entry.clone()]),
        EventKind::ObjectCreated { object: o.clone(), by: 1 },
        EventKind::ObjectUpdated { object: o.clone(), by: 1 },
        EventKind::ObjectDeleted { id: 2, by: 1 },
        EventKind::Observation(Box::new(observation)),
        EventKind::Kicked { reason: "bye".into() },
        EventKind::Ack,
    ];
    for kind in &kinds {
        let body = event_body(kind, 0).unwrap_or_else(|| panic!("{kind:?}"));
        // Every body encodes in both encodings.
        let msg = v1::ServerMessage { reply_to: 0, body: Some(body) };
        for enc in [tv_proto::Encoding::Binary, tv_proto::Encoding::Json] {
            let frame = tv_proto::encode(&msg, enc);
            let back: v1::ServerMessage = tv_proto::decode(&frame).unwrap();
            assert_eq!(back, msg);
        }
    }
    match event_body(&kinds[6], 0) {
        Some(S::ChatHistory(h)) => {
            assert_eq!(h.entries[0].channel, v1::ChatChannel::World as i32)
        }
        other => panic!("{other:?}"),
    }
    match event_body(&kinds[10], 0) {
        Some(S::Observation(o)) => {
            assert_eq!(o.self_.unwrap().id, 1);
            assert_eq!(o.avatars[0].bearing, -10.0);
            assert_eq!(o.objects[0].object.as_ref().unwrap().id, 2);
            assert!(o.truncated);
        }
        other => panic!("{other:?}"),
    }
    for host in [
        EventKind::UserBanned { user_id: "u".into(), reason: "r".into() },
        EventKind::UserUnbanned { user_id: "u".into() },
        EventKind::UserRoleChanged { user_id: "u".into(), role: w::Role::Owner },
        EventKind::AvatarSat { seat: 2, by: Box::new(a.clone()) },
        EventKind::AvatarStood { seat: 2, by: Box::new(a.clone()) },
        EventKind::ScriptCopied { from: 2, to: 3, moved: true },
        EventKind::ItemScriptRequested { item: 2, member: 0, by: 1 },
        EventKind::ItemScriptSubmitted { item: 2, member: 0, by: 1, source: String::new() },
        EventKind::WornScriptStarted { item: 2, wearer: Box::new(a.clone()) },
        EventKind::WornScriptStopped { item: 2, wearer: Box::new(a.clone()) },
    ] {
        assert!(event_body(&host, 0).is_none());
        let _ = Event::new(Audience::Host, host);
    }
}

#[test]
fn object_origin_uses_legacy_owner_and_preserves_explicit_false_flags() {
    let mut legacy = object(7);
    assert_eq!(
        object_to(&legacy).origin,
        Some(v1::ObjectOrigin {
            creator_id: "owner".into(),
            copy: true,
            transfer: true,
            modify: true,
        })
    );
    legacy.origin = Some(w::ObjectOrigin {
        creator: w::UserId("maker".into()),
        copy: false,
        transfer: false,
        modify: false,
    });
    assert_eq!(
        object_to(&legacy).origin,
        Some(v1::ObjectOrigin {
            creator_id: "maker".into(),
            copy: false,
            transfer: false,
            modify: false,
        })
    );
}
