//! Water objects: `self.water` and `self:set{ water = ... }` (SPEC 18.4).

use super::*;

#[test]
fn self_water_reads_and_sets_the_property() {
    let pool = ObjectSpec {
        position: Vec3::new(0.0, 0.4, 0.0),
        scale: Vec3::new(4.0, 0.8, 4.0),
        water: true,
        ..spec("pool", Vec3::ZERO)
    };
    let mut h = Harness::with(chatty(), vec![(OWNER, pool)]);
    h.run(
        r#"
        function on_start()
          say(tostring(self.water))
          self:set{ water = false }
          say(tostring(self.water))
        end
        "#,
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["true", "false"]);
    assert_eq!(patches(&actions), [ObjectPatch { water: Some(false), ..ObjectPatch::default() }]);

    let mut h = Harness::new();
    h.run(
        "function on_start() say(tostring(self.water)) self:set{ water = true, seat = false } end",
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["false"]);
    assert_eq!(
        patches(&actions),
        [ObjectPatch { water: Some(true), seat: Some(false), ..ObjectPatch::default() }]
    );
}

#[test]
fn self_set_water_must_be_a_boolean() {
    let mut h = Harness::new();
    h.run("function on_touch() self:set{ water = 1 } end");
    let ana = h.join("Ana", Vec3::ZERO);
    h.touch(OBJ, ana);
    h.tick();
    let (message, _) = failure(&h.status());
    assert!(message.contains("water must be true or false"), "{message}");
}
