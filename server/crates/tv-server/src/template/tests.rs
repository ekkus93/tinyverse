use super::*;

#[test]
fn every_built_in_template_loads_and_validates() {
    let all = all().unwrap();
    assert_eq!(all.len(), BUILT_IN.len());
    for t in &all {
        assert!(!t.description.is_empty(), "{} has no description", t.name);
        let config = t.world.world_config();
        assert!(
            t.objects.len() * 10 <= config.limits.max_objects,
            "{} has {} objects; keep templates well under the limit of {}",
            t.name,
            t.objects.len(),
            config.limits.max_objects
        );
        let (objects, next) = t.seed(&config, &UserId::from("owner")).unwrap();
        assert_eq!(objects.len(), t.objects.len());
        assert!(objects.iter().all(|o| o.owner.as_str() == "owner"));
        assert!(objects.iter().all(|o| o.spec.locked), "{}: template objects are locked", t.name);
        assert!(next > objects.iter().map(|o| o.id).max().unwrap_or(0));
        for o in &objects {
            assert!(!o.spec.name.is_empty(), "{}: every object has a name", t.name);
        }
    }
}

#[test]
fn empty_is_the_default_and_changes_nothing() {
    assert_eq!(DEFAULT_TEMPLATE, "empty");
    let t = find("empty").unwrap();
    assert!(t.objects.is_empty());
    assert_eq!(t.world, WorldFile::default());
}

#[test]
fn places_have_things_in_them() {
    for name in ["room", "house", "town", "island"] {
        let t = find(name).unwrap();
        assert!(t.objects.len() >= 20, "{name}: only {} objects", t.objects.len());
        // The spawn point is on the ground and not inside a solid object.
        let spawn = Vec3::from(t.world.spawn_point);
        assert!(spawn.y.abs() < 0.05, "{name}: spawn at height {}", spawn.y);
        for o in t.objects.iter().filter(|o| o.solid) {
            let local = o.rotation.inverse() * (spawn + Vec3::Y * 0.9 - o.position);
            let half = o.scale * 0.5 + Vec3::splat(0.3);
            assert!(
                !(local.abs().cmplt(half).all()),
                "{name}: the spawn point is inside {:?}",
                o.name
            );
        }
    }
}

/// The scripted objects of a template: name and script.
fn scripted(t: &Template) -> Vec<(&str, &str)> {
    t.objects
        .iter()
        .zip(&t.scripts)
        .filter_map(|(o, s)| Some((o.name.as_str(), s.as_deref()?)))
        .collect()
}

#[test]
fn the_places_have_their_scripted_objects() {
    assert_eq!(scripted(&find("empty").unwrap()), []);
    assert_eq!(scripted(&find("house").unwrap()), [("front door", "door")]);
    assert_eq!(scripted(&find("room").unwrap()), [("bulb", "lamp")]);
    assert_eq!(scripted(&find("island").unwrap()), [("campfire", "campfire")]);
    assert_eq!(scripted(&find("town").unwrap()), [("clock sign", "clock")]);
    let party = find("teaparty").unwrap();
    assert_eq!(party.scripted(), 37);
    assert_eq!(scripted(&party).iter().filter(|(_, s)| *s == "teaparty/teacup").count(), 16);
    for (name, _) in EXAMPLE_SCRIPTS {
        assert!(example_script(name).unwrap().starts_with("-- "), "{name}");
    }
    assert_eq!(example_script("castle"), None);
}

#[test]
fn every_template_script_starts_on_its_object() {
    for t in all().unwrap() {
        let config = t.world.world_config();
        let owner = UserId::from("owner");
        let (objects, next) = t.seed(&config, &owner).unwrap();
        let world = World::new(config.clone(), objects.clone(), next);
        let mut engine = tv_script::Engine::new(crate::scripts::limits_for(&config), 1_000_000);
        let seeded = t.seed_scripts(&objects);
        assert_eq!(seeded.len(), t.scripted(), "{}", t.name);
        for (id, source) in seeded {
            let status = engine.load(id, source, Vec::new(), &world, 1_000_000);
            assert_eq!(status.state, tv_script::ScriptState::Running, "{}: {status:?}", t.name);
            for step in 1..=40 {
                let actions = engine.tick(&world, 1_000_000 + step * 50);
                for action in actions {
                    if let tv_script::Action::Update { object, patch } = action {
                        // Everything the script does at start is allowed.
                        let mut scratch = World::new(config.clone(), objects.clone(), next);
                        scratch.script_update(object, patch).unwrap();
                    }
                }
            }
            assert_eq!(engine.status(id).unwrap().state, tv_script::ScriptState::Running);
        }
    }
}

/// The world-space box around an object, rotation included.
fn bounds(o: &ObjectSpec) -> (Vec3, Vec3) {
    let m = glam::Mat3::from_quat(o.rotation);
    let half = o.scale * 0.5;
    let extent =
        Vec3::new(m.row(0).abs().dot(half), m.row(1).abs().dot(half), m.row(2).abs().dot(half));
    (o.position - extent, o.position + extent)
}

fn overlap(a: (Vec3, Vec3), b: (Vec3, Vec3)) -> bool {
    a.0.cmplt(b.1).all() && b.0.cmplt(a.1).all()
}

#[test]
fn the_house_door_covers_the_doorway_and_slides_clear_of_the_walls() {
    let t = find("house").unwrap();
    let door = t.objects.iter().find(|o| o.name == "front door").unwrap();
    // The door script slides it by SLIDE = {1, 0, 0}.
    assert!(example_script("door").unwrap().contains("local SLIDE = {1, 0, 0}"));
    let closed = bounds(door);
    let open = (closed.0 + Vec3::X, closed.1 + Vec3::X);
    // Closed, it covers the doorway between the wall pieces at x = ±0.6.
    assert!(closed.0.x <= -0.6 && closed.1.x >= 0.6, "{closed:?}");
    for other in t.objects.iter().filter(|o| o.name != "front door") {
        let b = bounds(other);
        if other.solid {
            assert!(!overlap(closed, b), "closed door overlaps {:?}", other.name);
            assert!(!overlap(open, b), "open door overlaps {:?}", other.name);
        }
    }
    // Open, it leaves most of a metre of the doorway free.
    assert!(open.0.x >= 0.3, "{open:?}");
}

/// Is `p` inside the box of `o`, rotation included?
fn inside(o: &ObjectSpec, p: Vec3) -> bool {
    let local = o.rotation.inverse() * (p - o.position);
    local.abs().cmplt(o.scale * 0.5).all()
}

/// The way an avatar faces, as a horizontal unit vector.
fn facing(yaw: f32) -> Vec3 {
    let r = yaw.to_radians();
    Vec3::new(r.sin(), 0.0, r.cos())
}

/// Sits an avatar on every seat of `t` and returns the seats with where
/// the avatar ended up: object, position and yaw.
fn sit_everywhere(t: &Template) -> Vec<(ObjectSpec, Vec3, f32)> {
    let config = t.world.world_config();
    let owner = UserId::from("owner");
    let (objects, next) = t.seed(&config, &owner).unwrap();
    let mut world = World::new(config, objects.clone(), next);
    let request = JoinRequest {
        user_id: "sitter".into(),
        name: "sitter".into(),
        kind: ClientKind::Human,
        role: Role::Visitor,
        appearance: Appearance::default(),
    };
    let (me, _) = world.join(request, 0).unwrap();
    let mut out = Vec::new();
    for o in objects.iter().filter(|o| o.spec.seat) {
        // Fly to just above the seat, then sit.
        let target = o.spec.position + Vec3::Y * 1.5;
        world.apply(me, Command::MoveTo { target, mode: tv_world::MoveMode::Fly }, 0).unwrap();
        world.tick(10_000.0, 0);
        world
            .apply(me, Command::Sit { id: o.id }, 0)
            .unwrap_or_else(|e| panic!("{}: cannot sit on {:?}: {e}", t.name, o.spec.name));
        let a = world.avatar(me).unwrap().transform.clone();
        assert_eq!(a.seated_on, Some(o.id));
        out.push((o.spec.clone(), a.position, a.yaw));
        world.apply(me, Command::Stand, 0).unwrap();
    }
    out
}

#[test]
fn every_seat_can_be_sat_on() {
    for t in all().unwrap() {
        let config = t.world.world_config();
        let seats = sit_everywhere(&t);
        if t.name != "empty" {
            assert!(!seats.is_empty(), "{} has no seats", t.name);
        }
        for (seat, point, yaw) in &seats {
            let name = format!("{}: {:?}", t.name, seat.name);
            // Above the ground, inside the world, on top of the seat.
            assert!(point.y > 0.15, "{name}: seat point at height {}", point.y);
            assert!(
                point.cmpge(config.bounds_min).all() && point.cmple(config.bounds_max).all(),
                "{name}: seat point {point} outside the world"
            );
            assert!(!inside(seat, *point + Vec3::Y * 0.01), "{name}: seat point inside it");
            assert!(inside(seat, *point - Vec3::Y * 0.01), "{name}: seat point above it");
            // Nothing solid where the sitter's body goes.
            for rise in [0.05, 0.4, 0.8] {
                let body = *point + Vec3::Y * rise;
                for other in t.objects.iter().filter(|o| o.solid && *o != seat) {
                    assert!(
                        !inside(other, body),
                        "{name}: {:?} is in the way {rise} m above the seat",
                        other.name
                    );
                }
            }
            // A seat with a back faces away from it.
            let back = t
                .objects
                .iter()
                .filter(|o| o.name.to_lowercase().contains("back") && o.position.y > point.y)
                .map(|o| (o, Vec3::new(o.position.x - point.x, 0.0, o.position.z - point.z)))
                .filter(|(_, d)| d.length() < 0.6)
                .min_by(|a, b| a.1.length().total_cmp(&b.1.length()));
            if let Some((back, towards)) = back {
                assert!(
                    facing(*yaw).dot(towards.normalize()) < -0.9,
                    "{name} faces yaw {yaw}, not away from its back {:?}",
                    back.name
                );
            }
        }
    }
}

#[test]
fn the_tea_party_seats_face_the_table() {
    let t = find("teaparty").unwrap();
    let table = t.objects.iter().find(|o| o.name == "Table top").unwrap();
    let (lo, hi) = bounds(table);
    let seats = sit_everywhere(&t);
    assert!(seats.len() >= 9, "{} seats", seats.len());
    for (seat, point, yaw) in seats {
        // Towards the nearest point of the table: z = 1 from either long
        // side, the middle from the ends.
        let nearest = Vec3::new(point.x.clamp(lo.x, hi.x), point.y, point.z.clamp(lo.z, hi.z));
        let towards = (nearest - point).normalize();
        assert!(
            facing(yaw).dot(towards) > 0.95,
            "{:?} at {point} faces yaw {yaw}, not the table",
            seat.name
        );
    }
}

#[test]
fn the_places_mark_their_seats() {
    let count = |name: &str| find(name).unwrap().objects.iter().filter(|o| o.seat).count();
    assert_eq!(count("empty"), 0);
    // Two sofa cushions, four dining and two terrace chairs.
    assert_eq!(count("room"), 8);
    // The sofa, two kitchen chairs and the garden bench.
    assert_eq!(count("house"), 4);
    assert_eq!(count("town"), 5);
    // Two logs by the fire, the deck chair and the boat's seat.
    assert_eq!(count("island"), 4);
    // Every free place at the table, Alice's armchair included; the
    // Hatter, the March Hare and the Dormouse keep theirs.
    let party = find("teaparty").unwrap();
    let seats: Vec<&str> =
        party.objects.iter().filter(|o| o.seat).map(|o| o.name.as_str()).collect();
    assert_eq!(seats.len(), 9, "{seats:?}");
    assert!(seats.contains(&"Alice's armchair"));
    assert!(
        !seats.iter().any(|s| s.contains("Hatter") || s.contains("Hare") || s.contains("Dormouse"))
    );
}

#[test]
fn template_objects_may_carry_text_and_a_script() {
    let t = one_object(
        "name = \"sign\"\nshape = \"box\"\nposition = [0, 1, 0]\ntext = \"Hello\"\n\
         script = \"counter\"\nrepeat = 2\nstep = [2, 0, 0]",
    )
    .unwrap();
    assert_eq!(t.objects.len(), 2);
    assert!(t.objects.iter().all(|o| o.text == "Hello"));
    assert_eq!(t.scripts, [Some("counter".to_owned()), Some("counter".to_owned())]);
    let (objects, _) = t.seed(&t.world.world_config(), &UserId::from("o")).unwrap();
    let ids: Vec<EntityId> = t.seed_scripts(&objects).into_iter().map(|(id, _)| id).collect();
    assert_eq!(ids, objects.iter().map(|o| o.id).collect::<Vec<_>>());

    let err = format!(
        "{:#}",
        one_object("name = \"x\"\nshape = \"box\"\nposition = [0, 0, 0]\nscript = \"robot\"")
            .unwrap_err()
    );
    assert!(err.contains("robot") && err.contains("door"), "{err}");
    let long = format!("shape = \"box\"\nposition = [0, 0, 0]\ntext = \"{}\"", "x".repeat(101));
    assert!(format!("{:#}", one_object(&long).unwrap_err()).contains("text"));
}

#[test]
fn unknown_template_names_the_choices() {
    let err = find("castle").unwrap_err().to_string();
    assert!(err.contains("castle") && err.contains("island"), "{err}");
}

fn one_object(object: &str) -> anyhow::Result<Template> {
    parse("t", &format!("title = \"T\"\ndescription = \"d\"\n[[object]]\n{object}\n"))
}

#[test]
fn object_keys_are_parsed() {
    let t = one_object(
        "name = \"post\"\nshape = \"cylinder\"\nat = [[0, 0.5, 0], [4, 0.5, 0]]\n\
         repeat = 3\nstep = [0, 0, 2]\nrotation = [0, 90, 0]\nscale = [0.1, 1, 0.1]\n\
         color = \"#ff800080\"\nmaterial = \"glass\"\nsolid = false\nseat = true\nwater = true",
    )
    .unwrap();
    assert_eq!(t.objects.len(), 6);
    let o = &t.objects[2];
    assert_eq!(o.position, Vec3::new(0.0, 0.5, 4.0));
    assert_eq!(t.objects[3].position, Vec3::new(4.0, 0.5, 0.0));
    assert_eq!(o.shape, Shape::Cylinder);
    assert_eq!(o.material, Material::Glass);
    assert!(!o.solid && o.locked && o.seat && o.water);
    let plain = one_object("shape = \"box\"\nposition = [0, 1, 0]").unwrap();
    assert!(!plain.objects[0].seat, "not a seat unless it says so");
    assert!(!plain.objects[0].water, "not water unless it says so");
    assert!((o.color.r - 1.0).abs() < 1e-6 && (o.color.a - 128.0 / 255.0).abs() < 1e-6);
    // 90 degrees about y turns +z into +x.
    assert!((o.rotation * Vec3::Z - Vec3::X).length() < 1e-5);
}

#[test]
fn euler_order_matches_unity() {
    // Unity applies z, then x, then y: Euler(90, 90, 0) maps +y to +x...
    let t =
        one_object("name = \"w\"\nshape = \"box\"\nposition = [0, 1, 0]\nrotation = [90, 90, 0]")
            .unwrap();
    let q = t.objects[0].rotation;
    assert!((q * Vec3::Y - Vec3::X).length() < 1e-5, "{:?}", q * Vec3::Y);
    // ...and +z to -y.
    assert!((q * Vec3::Z - Vec3::NEG_Y).length() < 1e-5, "{:?}", q * Vec3::Z);
}

#[test]
fn bad_templates_are_refused_with_a_reason() {
    for (object, needle) in [
        ("shape = \"torus\"\nposition = [0, 0, 0]", "torus"),
        ("shape = \"box\"", "position"),
        ("shape = \"box\"\nposition = [0, 0, 0]\nat = [[1, 1, 1]]", "either"),
        ("shape = \"box\"\nposition = [0, 0, 0]\nscale = [100, 1, 1]", "scale"),
        ("shape = \"box\"\nposition = [0, 0, 500]", "outside"),
        ("shape = \"box\"\nposition = [0, 0, 0]\ncolor = \"red\"", "colour"),
        ("shape = \"box\"\nposition = [0, 0, 0]\nmaterial = \"wood\"", "wood"),
        ("shape = \"box\"\nposition = [0, 0, 0]\nrepeat = 0", "repeat"),
        ("shape = \"box\"\nposition = [0, 0, 0]\nrepeat = 5000", "1000"),
        ("shape = \"box\"\nposition = [0, 0, 0]\ncolour = \"#fff\"", "colour"),
    ] {
        let err = format!("{:#}", one_object(object).unwrap_err());
        assert!(err.contains(needle), "{object:?} gave {err}");
    }
    let long = format!("name = \"{}\"\nshape = \"box\"\nposition = [0, 0, 0]", "x".repeat(65));
    assert!(format!("{:#}", one_object(&long).unwrap_err()).contains("64"));
    let err = parse("t", "title = \"T\"\ndescription = \"\"\n[world]\nspawn_point = [0, 0, 999]\n")
        .unwrap_err();
    assert!(format!("{err:#}").contains("spawn_point"), "{err:#}");
    assert!(parse("t", "title = \"\"\ndescription = \"d\"\n").is_err());
}
