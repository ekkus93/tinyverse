//! Each event: when it is queued, what the handler receives, and order.

use super::*;
use crate::Handlers;

#[test]
fn the_top_level_runs_at_load_and_on_start_on_the_first_tick() {
    let mut h = Harness::new();
    let status = h.run(
        r#"
        say("top")
        function on_start() say("start") end
        "#,
    );
    assert!(status.handlers.start);
    assert_eq!(said(&h.tick()), ["top", "start"]);
    assert!(said(&h.tick()).is_empty(), "on_start runs once");
}

#[test]
fn handlers_are_the_functions_the_script_defines() {
    let mut h = Harness::new();
    let status = h.run("function on_touch() end function on_leave() end on_chat = 5");
    assert_eq!(status.handlers, Handlers { touch: true, leave: true, ..Handlers::default() });
}

#[test]
fn on_touch_receives_who() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::new(1.0, 0.0, 2.0));
    h.run(
        r#"
        function on_touch(who)
          say(who.id .. " " .. who.name .. " " .. who.kind .. " "
              .. who.position[1] .. "," .. who.position[2] .. "," .. who.position[3])
        end
        "#,
    );
    h.touch(OBJ, ana);
    assert_eq!(said(&h.tick()), [format!("{ana} Ana human 1.0,0.0,2.0")]);
}

#[test]
fn agents_are_agents() {
    let mut h = Harness::new();
    let bot = h.join_kind("Bot", Vec3::ZERO, ClientKind::Agent);
    h.run("function on_touch(who) say(who.kind) end");
    h.touch(OBJ, bot);
    assert_eq!(said(&h.tick()), ["agent"]);
}

#[test]
fn touch_is_ignored_without_on_touch() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_chat() end");
    h.touch(OBJ, ana);
    assert_eq!(h.queued(OBJ), 0);
    // And for an object without a script, nothing happens at all.
    h.touch(99, ana);
}

#[test]
fn on_chat_hears_local_chat_within_the_radius() {
    let mut h = Harness::new();
    let near = h.join("Near", Vec3::new(5.0, 0.0, 0.0));
    let far = h.join("Far", Vec3::new(50.0, 0.0, 0.0));
    h.run("function on_chat(who, text) say(who.name .. ': ' .. text) end");
    h.speak(near, "hello");
    h.speak(far, "anyone?");
    assert_eq!(said(&h.tick()), ["Near: hello"]);
}

#[test]
fn world_chat_and_object_chat_are_not_heard() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_chat(who, text) say(text) end");
    let mut entry = tv_world::ChatEntry {
        sender_avatar: ana,
        sender_user: "Ana".into(),
        sender_name: "Ana".to_owned(),
        sender_kind: ClientKind::Human,
        channel: tv_world::ChatChannel::World,
        text: "world".to_owned(),
        timestamp_ms: h.now,
        sender_object: None,
    };
    h.engine.heard(&entry, &h.world);
    entry.channel = tv_world::ChatChannel::Local;
    entry.sender_object = Some(OBJ);
    entry.sender_avatar = 0;
    h.engine.heard(&entry, &h.world);
    // A speaker who is not in the world is not heard either.
    entry.sender_object = None;
    entry.sender_avatar = 4242;
    h.engine.heard(&entry, &h.world);
    assert!(said(&h.tick()).is_empty());
}

#[test]
fn a_timer_fires_once_after_its_delay() {
    let mut h = Harness::new();
    h.run(r#"timer("ring", 1) function on_timer(name) say(name) end"#);
    assert!(said(&h.advance(900)).is_empty());
    assert_eq!(said(&h.advance(100)), ["ring"]);
    assert!(said(&h.run_for(3000)).is_empty());
}

#[test]
fn setting_a_timer_again_replaces_it() {
    let mut h = Harness::new();
    h.run(r#"timer("t", 1) timer("t", 2) function on_timer(name) say(name) end"#);
    assert!(said(&h.advance(1500)).is_empty());
    assert_eq!(said(&h.advance(500)), ["t"]);
}

#[test]
fn every_repeats_and_cancel_stops_it() {
    let mut h = Harness::new();
    h.run(
        r#"
        local n = 0
        every("tick", 0.5)
        function on_timer(name)
          n = n + 1
          say(name .. n)
          if n == 3 then say(tostring(cancel("tick"))) say(tostring(cancel("tick"))) end
        end
        "#,
    );
    let all = said(&h.run_for(3000));
    assert_eq!(all, ["tick1", "tick2", "tick3", "true", "false"]);
}

#[test]
fn timers_shorter_than_the_minimum_are_raised_to_it() {
    let mut h = Harness::new();
    h.run(
        r#"
        local n = 0
        every("fast", 0)
        function on_timer() n = n + 1 if n % 10 == 0 then say(n) end end
        "#,
    );
    // Ten per second at the default 0.1 s, however short the request.
    assert_eq!(said(&h.run_for(1000)), ["10"]);
    assert_eq!(said(&h.run_for(1000)), ["20"]);
    assert_eq!(h.engine.scripts[&OBJ].timers(), 1);
}

#[test]
fn a_stalled_repeating_timer_does_not_fire_in_a_burst() {
    let mut h = Harness::new();
    h.run(r#"every("t", 1) function on_timer() say("x") end"#);
    assert_eq!(said(&h.advance(10_000)).len(), 1);
    assert_eq!(said(&h.advance(1000)).len(), 1);
}

#[test]
fn messages_reach_objects_of_the_same_owner_by_name_or_id_on_the_next_tick() {
    let mut h = Harness::with(
        chatty(),
        vec![
            (OWNER, spec("button", Vec3::ZERO)),
            (OWNER, spec("door", Vec3::X)),
            (OWNER, spec("door", Vec3::Z)),
            ("someone else", spec("door", Vec3::Y)),
        ],
    );
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() say(tostring(send('door', 'open'))) send(3, 'just you') end");
    let listener =
        "function on_message(from, text) say(from.id .. ' ' .. from.name .. ' ' .. text) end";
    for object in 2..=4 {
        h.load(object, listener);
    }
    h.touch(OBJ, ana);
    let first = h.tick();
    assert_eq!(said(&first), ["true"], "nothing is delivered in the same tick");
    let second = h.tick();
    let heard: Vec<(EntityId, String)> = second
        .iter()
        .filter_map(|a| match a {
            Action::Say { object, text } => Some((*object, text.clone())),
            _ => None,
        })
        .collect();
    assert_eq!(
        heard,
        [
            (2, "1 button open".to_owned()),
            (3, "1 button open".to_owned()),
            (3, "1 button just you".to_owned()),
        ]
    );
}

#[test]
fn a_script_does_not_message_itself() {
    let mut h = Harness::new();
    h.run("send('door', 'hi') send(1, 'hi') function on_message() say('got it') end");
    h.tick();
    assert!(said(&h.run_for(500)).is_empty());
}

#[test]
fn watch_reports_avatars_coming_and_going() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::new(20.0, 0.0, 0.0));
    h.run(
        r#"
        say(tostring(watch(3)))
        function on_enter(who) say("hello " .. who.name) end
        function on_leave(who) say("bye " .. who.name) end
        "#,
    );
    assert_eq!(said(&h.tick()), ["3.0"]);
    h.place(ana, Vec3::new(2.0, 0.0, 0.0));
    assert_eq!(said(&h.tick()), ["hello Ana"]);
    assert!(said(&h.tick()).is_empty(), "staying inside is not news");
    h.place(ana, Vec3::new(4.0, 0.0, 0.0));
    assert_eq!(said(&h.tick()), ["bye Ana"]);
    h.place(ana, Vec3::new(1.0, 0.0, 0.0));
    assert_eq!(said(&h.tick()), ["hello Ana"]);
    h.world.leave(ana, h.now);
    assert_eq!(said(&h.tick()), ["bye Ana"]);
}

#[test]
fn watch_is_capped_at_the_chat_radius_and_zero_stops_it() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::new(30.0, 0.0, 0.0));
    h.run(
        r#"
        say(tostring(watch(1000)))
        function on_enter(who) say("in") watch(0) end
        function on_leave(who) say("out") end
        "#,
    );
    assert_eq!(said(&h.tick()), ["20.0"]);
    h.place(ana, Vec3::new(19.0, 0.0, 0.0));
    assert_eq!(said(&h.tick()), ["in"]);
    h.place(ana, Vec3::new(30.0, 0.0, 0.0));
    assert!(said(&h.tick()).is_empty(), "not watching any more");
}

#[test]
fn a_handler_defined_later_changes_the_status() {
    let mut h = Harness::new();
    let status = h.run("function on_start() function on_touch() end end");
    assert!(!status.handlers.touch);
    let actions = h.tick();
    let changed = statuses(&actions);
    assert_eq!(changed.len(), 1);
    assert!(changed[0].handlers.touch);
    assert_eq!(changed[0].state, ScriptState::Running);
    assert!(h.status().handlers.touch);
}

#[test]
fn events_run_in_the_order_they_came() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r#"
        function on_touch(who) say("touch") end
        function on_chat(who, text) say(text) end
        "#,
    );
    h.touch(OBJ, ana);
    h.speak(ana, "one");
    h.touch(OBJ, ana);
    let mut all = said(&h.tick());
    all.extend(said(&h.advance(1000)));
    assert_eq!(all, ["touch", "one", "touch"]);
}

#[test]
fn scripts_run_in_object_order() {
    let mut h = Harness::with(
        chatty(),
        vec![(OWNER, spec("a", Vec3::ZERO)), (OWNER, spec("b", Vec3::ZERO))],
    );
    h.load(2, "say('two')");
    h.load(1, "say('one')");
    assert_eq!(said(&h.tick()), ["one", "two"]);
    assert_eq!(h.engine.scripted(), [1, 2]);
}
