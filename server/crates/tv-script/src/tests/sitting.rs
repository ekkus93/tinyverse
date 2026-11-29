//! Sitting: `on_sit` and `on_stand`, `self.seat`, and `who.seated_on`.

use super::*;
use crate::Handlers;

/// A harness whose object `OBJ` is a seat (a chair whose top is at y = 0.5).
fn with_seat() -> Harness {
    let chair = ObjectSpec {
        position: Vec3::new(0.0, 0.45, 0.0),
        scale: Vec3::new(0.5, 0.1, 0.5),
        seat: true,
        ..spec("chair", Vec3::ZERO)
    };
    Harness::with(chatty(), vec![(OWNER, chair)])
}

impl Harness {
    /// The avatar sits on `seat` in the world, and the engine hears of it.
    fn sit(&mut self, avatar: EntityId, seat: EntityId) {
        self.world.apply(avatar, Command::Sit { id: seat }, self.now).expect("sit");
        let who = self.world.avatar(avatar).expect("present").clone();
        self.engine.sat(seat, &who);
    }

    /// The avatar stands up in the world, and the engine hears of it.
    fn stand(&mut self, avatar: EntityId, seat: EntityId) {
        self.world.apply(avatar, Command::Stand, self.now).expect("stand");
        let who = self.world.avatar(avatar).expect("present").clone();
        self.engine.stood(seat, &who);
    }
}

#[test]
fn on_sit_and_on_stand_are_handlers() {
    let mut h = Harness::new();
    let status = h.run("function on_sit() end function on_stand() end");
    assert_eq!(status.handlers, Handlers { sit: true, stand: true, ..Handlers::default() });
}

#[test]
fn on_sit_and_on_stand_receive_who_with_the_seat() {
    let mut h = with_seat();
    let ana = h.join("Ana", Vec3::new(1.0, 0.0, 1.0));
    h.run(
        r#"
        function on_sit(who)
          say("sit " .. who.name .. " " .. who.id .. " " .. tostring(who.seated_on)
              .. " " .. who.position[2])
        end
        function on_stand(who)
          say("stand " .. who.name .. " " .. tostring(who.seated_on))
        end
        "#,
    );
    h.sit(ana, OBJ);
    assert_eq!(said(&h.tick()), [format!("sit Ana {ana} {OBJ} 0.5")]);
    h.stand(ana, OBJ);
    assert_eq!(said(&h.tick()), ["stand Ana nil"]);
}

#[test]
fn sitting_is_ignored_without_the_handlers() {
    let mut h = with_seat();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() end");
    h.sit(ana, OBJ);
    h.stand(ana, OBJ);
    assert_eq!(h.queued(OBJ), 0);
    // An object without a script: nothing happens.
    let who = h.world.avatar(ana).unwrap().clone();
    h.engine.sat(99, &who);
    h.engine.stood(99, &who);
}

#[test]
fn sitting_events_wait_in_the_queue_like_others() {
    let mut h = Harness::with(
        ScriptLimits { max_queued_events: 3, events_per_tick: 2, ..chatty() },
        vec![(OWNER, ObjectSpec { seat: true, ..spec("bench", Vec3::ZERO) })],
    );
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("local n = 0 function on_sit() n = n + 1 say('sit ' .. n) end function on_stand() say('stand') end");
    let who = h.world.avatar(ana).unwrap().clone();
    for _ in 0..5 {
        h.engine.sat(OBJ, &who);
    }
    h.engine.stood(OBJ, &who);
    assert_eq!(h.queued(OBJ), 3, "further events are dropped");
    assert_eq!(said(&h.tick()), ["sit 1", "sit 2"]);
    assert_eq!(said(&h.tick()), ["sit 3"]);
}

#[test]
fn self_seat_reads_and_sets_the_property() {
    let mut h = with_seat();
    h.run(
        r#"
        function on_start()
          say(tostring(self.seat))
          self:set{ seat = false }
          say(tostring(self.seat))
        end
        "#,
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["true", "false"]);
    assert_eq!(patches(&actions), [ObjectPatch { seat: Some(false), ..ObjectPatch::default() }]);

    let mut h = Harness::new();
    h.run(
        "function on_start() say(tostring(self.seat)) self:set{ seat = true, solid = false } end",
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["false"]);
    assert_eq!(
        patches(&actions),
        [ObjectPatch { seat: Some(true), solid: Some(false), ..ObjectPatch::default() }]
    );
}

#[test]
fn self_set_seat_must_be_a_boolean() {
    let mut h = Harness::new();
    h.run("function on_touch() self:set{ seat = 'yes' } end");
    let ana = h.join("Ana", Vec3::ZERO);
    h.touch(OBJ, ana);
    h.tick();
    let (message, _) = failure(&h.status());
    assert!(message.contains("seat must be true or false"), "{message}");
}

#[test]
fn who_seated_on_is_in_every_who_table() {
    let mut h = with_seat();
    let ana = h.join("Ana", Vec3::new(1.0, 0.0, 0.0));
    let bo = h.join("Bo", Vec3::new(2.0, 0.0, 0.0));
    h.sit(ana, OBJ);
    h.run(
        r#"
        function on_touch(who)
          local parts = { "touch " .. who.name .. " " .. tostring(who.seated_on) }
          for _, w in ipairs(world.avatars(10)) do
            parts[#parts + 1] = w.name .. "=" .. tostring(w.seated_on)
          end
          say(table.concat(parts, " "))
        end
        function on_chat(who, text) say(who.name .. " " .. tostring(who.seated_on)) end
        "#,
    );
    h.tick();
    h.touch(OBJ, ana);
    h.touch(OBJ, bo);
    h.speak(ana, "hi");
    assert_eq!(
        said(&h.tick()),
        [
            format!("touch Ana {OBJ} Ana={OBJ} Bo=nil"),
            format!("touch Bo nil Ana={OBJ} Bo=nil"),
            format!("Ana {OBJ}"),
        ]
    );
}
