//! Each API function: what it reads, what it returns, the actions it asks for.

use super::*;
use tv_world::{Color, Material, Quat};

fn rich_object() -> ObjectSpec {
    ObjectSpec {
        name: "lamp".to_owned(),
        position: Vec3::new(1.5, 2.0, -3.25),
        rotation: crate::convert::rotation(90.0, 0.0, 0.0),
        scale: Vec3::new(0.5, 1.0, 2.0),
        color: Color::new(1.0, 0.5019608, 0.0, 1.0),
        material: Material::Glossy,
        solid: false,
        text: "hi".to_owned(),
        ..ObjectSpec::default()
    }
}

#[test]
fn self_reads_the_object() {
    let mut h = Harness::with(chatty(), vec![(OWNER, rich_object())]);
    h.run(
        r#"
        local function v(t) return t[1] .. "," .. t[2] .. "," .. t[3] end
        say(self.id .. " " .. self.name .. " " .. self.text)
        say(v(self.position) .. " " .. v(self.scale) .. " " .. v(self.rotation))
        say(self.color .. " " .. self.material .. " " .. tostring(self.solid))
        say(tostring(self.nothing))
        "#,
    );
    assert_eq!(
        said(&h.tick()),
        ["1 lamp hi", "1.5,2.0,-3.25 0.5,1.0,2.0 90.0,0.0,0.0", "#ff8000 glossy false", "nil"]
    );
}

#[test]
fn self_set_changes_each_property() {
    let mut h = Harness::new();
    h.run(
        r##"
        say(tostring(self:set{
          position = {1, 2, 3}, rotation = {90, 0, 0}, scale = {2, 2, 2},
          color = "#00ff00", material = "Emissive", solid = false, name = "gate",
        }))
        "##,
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["true"]);
    let p = patches(&actions);
    assert_eq!(p.len(), 1);
    let p = &p[0];
    assert_eq!(p.position, Some(Vec3::new(1.0, 2.0, 3.0)));
    assert!(p.rotation.unwrap().dot(Quat::from_rotation_y(90f32.to_radians())).abs() > 0.9999);
    assert_eq!(p.scale, Some(Vec3::splat(2.0)));
    assert_eq!(p.color, Some(Color::new(0.0, 1.0, 0.0, 1.0)));
    assert_eq!(p.material, Some(Material::Emissive));
    assert_eq!(p.solid, Some(false));
    assert_eq!(p.name.as_deref(), Some("gate"));
    assert_eq!((p.shape, p.locked, p.text.clone()), (None, None, None));
    assert!(matches!(actions[0], Action::Update { object: OBJ, .. }));
}

#[test]
fn a_script_sees_its_own_pending_changes() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r##"
        self:set{ position = {4, 0, 0}, color = "#123456" }
        say(self.position[1] .. " " .. self.color)
        function on_touch() say(self.position[1] .. " " .. self.color) end
        "##,
    );
    h.touch(OBJ, ana);
    // The touch runs in the same tick, before the world applied the change.
    assert_eq!(said(&h.tick()), ["4.0 #123456", "4.0 #123456"]);
    // The world did not apply it (here nobody does), so the next tick sees
    // the world again.
    h.touch(OBJ, ana);
    assert_eq!(said(&h.tick()), ["0.0 #ffffff"]);
}

#[test]
fn an_empty_set_does_nothing() {
    let mut h = Harness::new();
    h.run("say(tostring(self:set{}))");
    let actions = h.tick();
    assert_eq!(said(&actions), ["true"]);
    assert!(patches(&actions).is_empty());
}

#[test]
fn set_text_sets_and_clears_the_floating_text() {
    let mut h = Harness::new();
    h.run("self:set_text('Open') self:set_text(42) self:set_text() self:set_text(string.rep('é', 300))");
    let texts: Vec<String> = patches(&h.tick()).into_iter().map(|p| p.text.unwrap()).collect();
    assert_eq!(texts[..3], ["Open", "42", ""]);
    assert_eq!(texts[3], "é".repeat(100), "cut to the world's limit");
    assert_eq!(texts.len(), 4);
}

#[test]
fn say_speaks_as_the_object() {
    let mut h = Harness::new();
    h.run("say('hello') say(7)");
    let actions = h.tick();
    assert_eq!(
        actions,
        [
            Action::Say { object: OBJ, text: "hello".to_owned() },
            Action::Say { object: OBJ, text: "7".to_owned() },
        ]
    );
}

#[test]
fn long_chat_is_cut_to_the_world_limit() {
    let said = say_once("say(string.rep('a', 2000))");
    assert_eq!(said[0].len(), 500);
}

#[test]
fn store_keeps_values_and_reports_them_sorted() {
    let mut h = Harness::new();
    h.run(
        r#"
        store.set("b", "text")
        store.set("a", 3)
        store.set("c", true)
        store.set("d", 2.5)
        store.set("e", 1)
        store.set("e", nil)
        say(type(store.get("a")) .. " " .. math.type(store.get("a")) .. " " .. store.get("a"))
        say(store.get("b") .. tostring(store.get("c")) .. store.get("d") .. tostring(store.get("e")))
        "#,
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["number integer 3", "texttrue2.5nil"]);
    assert_eq!(
        data(&actions).unwrap(),
        [
            ("a".to_owned(), Value::Number(3.0)),
            ("b".to_owned(), Value::Text("text".to_owned())),
            ("c".to_owned(), Value::Bool(true)),
            ("d".to_owned(), Value::Number(2.5)),
        ]
    );
}

#[test]
fn stored_values_are_passed_back_in_at_load() {
    let mut h = Harness::new();
    let data = vec![("count".to_owned(), Value::Number(41.0))];
    h.engine.load(OBJ, "say(store.get('count') + 1)", data, &h.world, h.now);
    let actions = h.tick();
    assert_eq!(said(&actions), ["42"]);
    assert!(super::data(&actions).is_none(), "reading changes nothing");
}

#[test]
fn setting_the_same_value_again_is_not_a_change() {
    let mut h = Harness::new();
    let data = vec![("on".to_owned(), Value::Bool(true))];
    h.engine.load(OBJ, "store.set('on', true)", data, &h.world, h.now);
    assert!(super::data(&h.tick()).is_none());
}

#[test]
fn world_avatars_lists_who_is_near_nearest_first() {
    let mut h = Harness::new();
    let far = h.join("Far", Vec3::new(8.0, 0.0, 0.0));
    let near = h.join("Near", Vec3::new(0.0, 0.0, 2.0));
    h.join("Away", Vec3::new(90.0, 0.0, 0.0));
    h.run(
        r#"
        function on_start()
          local names = {}
          for _, who in ipairs(world.avatars(10)) do names[#names + 1] = who.name .. who.id end
          say(table.concat(names, " "))
          say(#world.avatars(5) .. " " .. #world.avatars() .. " " .. #world.avatars(1000))
        end
        "#,
    );
    assert_eq!(said(&h.tick()), [format!("Near{near} Far{far}"), "1 2 3".to_owned()]);
}

#[test]
fn world_time_counts_seconds_since_the_engine_started() {
    let mut h = Harness::new();
    h.advance(2500);
    h.run("function on_start() say(world.time()) end");
    assert_eq!(said(&h.advance(500)), ["3.0"]);
}

#[test]
fn world_name_is_the_world_name() {
    assert_eq!(say_once("say(world.name)"), ["Testland"]);
}

#[test]
fn math_random_is_seeded_from_the_object_and_the_load_time() {
    let source = "say(math.random(1, 1000000) .. ' ' .. math.random(1, 1000000))";
    let a = say_once(source);
    let b = say_once(source);
    assert_eq!(a, b);
    let c = say_once(
        "math.randomseed() say(math.random(1, 1000000) .. ' ' .. math.random(1, 1000000))",
    );
    assert_eq!(a, c, "randomseed() without arguments does not reach for the clock");
    let d = say_once(
        "math.randomseed(7) say(math.random(1, 1000000) .. ' ' .. math.random(1, 1000000))",
    );
    assert_ne!(a, d);
}

#[test]
fn print_does_nothing() {
    assert_eq!(say_once("print('x', {}, nil) say('after')"), ["after"]);
}

#[test]
fn the_standard_libraries_work() {
    let said = say_once(
        r##"
        local t = {5, 3, 9}
        table.sort(t)
        table.insert(t, 1, 0)
        say(table.concat(t, ","))
        say(string.format("%d-%s-%.1f", 4, "x", 1.25) .. string.upper("ab") .. ("x"):rep(3, "."))
        say(utf8.char(72, 233) .. " " .. utf8.len("hé") .. " " .. math.floor(math.pi * 100))
        say(select("#", table.unpack({1, 2, 3})) .. ("hello"):sub(2, 3) .. ("abc"):byte(2))
        say(tostring(tonumber("12") + 1) .. table.remove(t) .. #table.pack(1, 2))
        "##,
    );
    assert_eq!(said, ["0,3,5,9", "4-x-1.2ABx.x.x", "Hé 2 314", "3el98", "1392"]);
}

#[test]
fn pcall_still_works_for_ordinary_errors() {
    let said = say_once(
        r#"
        local ok, err = pcall(function() error("nope") end)
        say(tostring(ok) .. " " .. err)
        local ok2, err2 = pcall(say, {})
        say(tostring(ok2) .. " " .. err2)
        say(select(2, xpcall(function() error({code = 7}) end, function(e) return e.code end)))
        "#,
    );
    assert_eq!(said[0], "false script:2: nope");
    assert!(said[1].starts_with("false say expects text"), "{}", said[1]);
    assert_eq!(said[2], "7");
}
