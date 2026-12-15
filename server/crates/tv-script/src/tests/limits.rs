//! Each limit of `ScriptLimits`, taken from the limits and not hard-coded:
//! most tests here use values other than the defaults.

use super::*;

fn limits(f: impl FnOnce(&mut ScriptLimits)) -> ScriptLimits {
    let mut limits = ScriptLimits::default();
    f(&mut limits);
    limits
}

#[test]
fn a_source_over_the_size_limit_fails_to_load() {
    let mut h = Harness::with_limits(limits(|l| l.max_source_bytes = 100));
    let ok = format!("-- {}\n", "x".repeat(90));
    assert_eq!(h.load(OBJ, &ok).state, ScriptState::Running);
    let long = format!("-- {}\n", "x".repeat(100));
    let (message, line) = failure(&h.load(OBJ, &long));
    assert_eq!(message, "the script is too long: 104 bytes, at most 100");
    assert_eq!(line, None);
}

#[test]
fn an_event_over_the_instruction_budget_is_aborted_and_counts_a_strike() {
    let mut h = Harness::with_limits(limits(|l| l.instructions_per_event = 5_000));
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r#"
        function on_touch(who)
          say("start")
          local n = 0
          for i = 1, 1e6 do n = n + i end
          say("never")
        end
        function on_chat() say("chat") end
        "#,
    );
    h.touch(OBJ, ana);
    let actions = h.tick();
    assert_eq!(said(&actions), ["start"]);
    assert_eq!(h.status().state, ScriptState::Running, "one strike is not out");
    // A smaller job fits the same budget.
    h.speak(ana, "hi");
    assert_eq!(said(&h.tick()), ["chat"]);
}

#[test]
fn strikes_in_a_row_fail_the_script() {
    let mut h = Harness::with_limits(limits(|l| {
        l.instructions_per_event = 2_000;
        l.strikes = 2;
    }));
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() while true do end end");
    h.touch(OBJ, ana);
    h.tick();
    assert_eq!(h.status().state, ScriptState::Running);
    h.touch(OBJ, ana);
    let actions = h.tick();
    let (message, line) = failure(&h.status());
    assert_eq!(
        message,
        "stopped after 2 events in a row were cut short: \
         the script ran too long (more than 2000 instructions in one event)"
    );
    assert_eq!(line, Some(1));
    assert_eq!(statuses(&actions).len(), 1);
}

#[test]
fn a_clean_event_resets_the_strikes() {
    let mut h = Harness::with_limits(limits(|l| {
        l.instructions_per_event = 2_000;
        l.strikes = 2;
    }));
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() while true do end end function on_chat() end");
    for _ in 0..5 {
        h.touch(OBJ, ana);
        h.tick();
        h.speak(ana, "fine");
        h.tick();
    }
    assert_eq!(h.status().state, ScriptState::Running);
}

#[test]
fn the_top_level_runs_under_the_budget_too() {
    let mut h = Harness::with_limits(limits(|l| l.instructions_per_event = 1_000));
    let (message, line) = failure(&h.load(OBJ, "local x = 0\nwhile true do x = x + 1 end"));
    assert!(message.contains("ran too long"), "{message}");
    assert_eq!(line, Some(2));
}

#[test]
fn instructions_count_more_while_a_script_holds_a_lot_of_memory() {
    // About 60,000 instructions: well within the budget of 100,000...
    let work = "for i = 1, 15000 do local x = i * 2 end";
    let mut h = Harness::with_limits(ScriptLimits::default());
    assert_eq!(h.load(OBJ, work).state, ScriptState::Running);
    // ...but not while holding most of the 1 MB the script may use, when
    // single instructions can be costly (`big .. "x"` copies it all).
    let heavy = format!(
        "big = string.rep('abcdefgh', 60000)
{work}"
    );
    let (message, _) = failure(&h.load(OBJ, &heavy));
    assert!(message.contains("ran too long"), "{message}");
}

#[test]
fn running_out_of_memory_aborts_the_event() {
    let mut h = Harness::with_limits(limits(|l| {
        l.memory_bytes = 256 * 1024;
        l.strikes = 2;
    }));
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r#"
        function on_touch()
          local t = {}
          for i = 1, 1e7 do t[i] = {i} end
        end
        "#,
    );
    h.touch(OBJ, ana);
    h.tick();
    assert_eq!(h.status().state, ScriptState::Running);
    h.touch(OBJ, ana);
    h.tick();
    let (message, _) = failure(&h.status());
    assert!(message.contains("ran out of memory (at most 262144 bytes)"), "{message}");
}

#[test]
fn waiting_events_beyond_the_queue_limit_are_dropped() {
    let mut h = Harness::with(
        limits(|l| {
            l.max_queued_events = 5;
            l.events_per_tick = 100;
            l.chats_per_second = 1000;
        }),
        vec![(OWNER, spec("door", Vec3::ZERO))],
    );
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("local n = 0 function on_touch() n = n + 1 say(n) end");
    for _ in 0..20 {
        h.touch(OBJ, ana);
    }
    assert_eq!(h.queued(OBJ), 5);
    assert_eq!(said(&h.tick()), ["1", "2", "3", "4", "5"]);
}

#[test]
fn a_tick_runs_at_most_events_per_tick_of_one_script() {
    let mut h = Harness::with(
        limits(|l| {
            l.events_per_tick = 3;
            l.chats_per_second = 1000;
        }),
        vec![(OWNER, spec("door", Vec3::ZERO))],
    );
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() say('t') end");
    for _ in 0..7 {
        h.touch(OBJ, ana);
    }
    assert_eq!(said(&h.tick()).len(), 3);
    assert_eq!(said(&h.tick()).len(), 3);
    assert_eq!(said(&h.tick()).len(), 1);
}

#[test]
fn changes_beyond_the_rate_do_nothing_and_return_false() {
    let mut h = Harness::with_limits(limits(|l| l.changes_per_second = 4));
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r#"
        function on_touch()
          local results = {}
          for i = 1, 6 do results[i] = tostring(self:set{ position = {i, 0, 0} }) end
          results[7] = tostring(self:set_text("x"))
          say(table.concat(results, " "))
        end
        "#,
    );
    h.touch(OBJ, ana);
    let actions = h.tick();
    assert_eq!(said(&actions), ["true true true true false false false"]);
    assert_eq!(patches(&actions).len(), 4);
    // Half a second later two more are allowed: the rate refills.
    h.touch(OBJ, ana);
    let actions = h.advance(500);
    assert_eq!(said(&actions), ["true true false false false false false"]);
}

#[test]
fn chat_beyond_the_rate_does_nothing_and_returns_false() {
    let mut h = Harness::with_limits(limits(|l| l.chats_per_second = 3));
    h.run(
        r#"
        local results = {}
        for i = 1, 5 do results[i] = tostring(say("line " .. i)) end
        store.set("results", table.concat(results, " "))
        "#,
    );
    let actions = h.tick();
    assert_eq!(said(&actions), ["line 1", "line 2", "line 3"]);
    let data = data(&actions).unwrap();
    assert_eq!(data[0].1, Value::Text("true true true false false".to_owned()));
}

#[test]
fn a_script_may_not_have_more_than_max_timers() {
    let mut h = Harness::with_limits(limits(|l| l.max_timers = 3));
    h.run("timer('a', 1) timer('b', 1) every('c', 1) timer('a', 2)");
    let (message, line) =
        failure(&h.load(OBJ, "timer('a', 1) timer('b', 1)\ntimer('c', 1)\ntimer('d', 1)"));
    assert_eq!(message, "timer: too many timers (at most 3 at once; cancel one first)");
    assert_eq!(line, Some(3));
}

#[test]
fn a_fired_timer_frees_its_place() {
    let mut h = Harness::with_limits(limits(|l| l.max_timers = 1));
    h.run("timer('a', 0.1) function on_timer() timer('b', 0.1) end");
    h.run_for(1000);
    assert_eq!(h.status().state, ScriptState::Running);
}

#[test]
fn timers_are_raised_to_the_minimum_interval() {
    let mut h = Harness::with_limits(limits(|l| l.min_timer_seconds = 1.0));
    h.run("timer('t', 0.2) function on_timer() say('now') end");
    assert!(said(&h.advance(900)).is_empty());
    assert_eq!(said(&h.advance(100)), ["now"]);
}

#[test]
fn the_store_is_limited_to_max_stored_bytes() {
    let mut h = Harness::with_limits(limits(|l| l.max_stored_bytes = 20));
    // "k" (1) + 8 for a number + "flag" (4) + 1 for a boolean + "ab" (2) + "cd" (2) = 18.
    h.run("store.set('k', 1) store.set('flag', true) store.set('ab', 'cd') store.set('ab', 'c')");
    let actions = h.tick();
    assert_eq!(data(&actions).unwrap().len(), 3);
    let source = "store.set('k', 1)\nstore.set('flag', true)\nstore.set('abc', 'defg')\n";
    let (message, line) = failure(&h.load(OBJ, source));
    assert_eq!(message, "store.set: the store is full (21 bytes would be kept, at most 20)");
    assert_eq!(line, Some(3));
    // Shrinking or deleting is always allowed, even when over the limit.
    let data = vec![("big".to_owned(), Value::Text("x".repeat(100)))];
    let status =
        h.engine.load(OBJ, "store.set('big', 'y') store.set('big', nil)", data, &h.world, h.now);
    assert_eq!(status.state, ScriptState::Running);
}

#[test]
fn messages_beyond_the_queue_limit_are_not_sent() {
    let mut h = Harness::with_limits(limits(|l| l.max_queued_events = 3));
    h.run(
        r#"
        local r = {}
        for i = 1, 5 do r[i] = tostring(send("other", "x")) end
        store.set("r", table.concat(r, " "))
        "#,
    );
    let data = data(&h.tick()).unwrap();
    assert_eq!(data[0].1, Value::Text("true true true false false".to_owned()));
}

#[test]
fn a_script_whose_object_is_missing_fails() {
    let mut h = Harness::new();
    let (message, _) = failure(&h.load(77, "say('x')"));
    assert_eq!(message, "object 77 does not exist");
}

#[test]
fn a_script_whose_object_is_deleted_is_removed_at_the_next_tick() {
    let mut h = Harness::new();
    let owner = h.join(OWNER, Vec3::ZERO);
    h.run("every('t', 0.1) function on_timer() say('x') end");
    // The owner deletes the object; nobody tells the engine.
    h.world.apply(owner, Command::ObjectDelete { id: OBJ }, h.now).expect("delete");
    assert!(h.tick().is_empty());
    assert!(h.engine.status(OBJ).is_none());
    assert!(h.engine.scripted().is_empty());
}

#[test]
fn remove_drops_a_script() {
    let mut h = Harness::new();
    h.run("every('t', 1) function on_timer() say('x') end");
    assert!(h.engine.remove(OBJ));
    assert!(!h.engine.remove(OBJ));
    assert!(h.engine.status(OBJ).is_none());
    assert!(h.run_for(2000).is_empty());
}

#[test]
fn loading_again_replaces_the_script_and_drops_its_timers_and_events() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("every('t', 0.1) function on_timer() say('old') end function on_touch() say('old touch') end");
    h.touch(OBJ, ana);
    h.run("function on_timer() say('new') end");
    assert!(said(&h.run_for(1000)).is_empty());
}

#[test]
fn refused_requests_are_kept_as_the_error_of_a_running_script() {
    let mut h = Harness::new();
    h.run("self:set{ position = {9999, 0, 0} }");
    h.tick();
    h.engine.refused(OBJ, "out of bounds");
    let status = h.status();
    assert_eq!(status.state, ScriptState::Running);
    assert_eq!(status.error.unwrap().message, "out of bounds");
    h.engine.refused(4242, "nobody");
}

#[test]
fn the_engine_reports_its_limits() {
    let custom = limits(|l| l.strikes = 9);
    let engine = Engine::new(custom.clone(), T0);
    assert_eq!(engine.limits(), &custom);
}

#[test]
fn the_engine_can_move_between_threads() {
    fn send<T: Send>(_: &T) {}
    let engine = Engine::new(ScriptLimits::default(), T0);
    send(&engine);
}

/// Ten scripts, each far under its own limit, answering one chat line.
fn busy_chorus(l: ScriptLimits) -> (Harness, EntityId) {
    let objects = (1..=10).map(|i| (OWNER, spec(&format!("o{i}"), Vec3::ZERO))).collect();
    let mut h = Harness::with(l, objects);
    for object in 1..=10 {
        let status = h.load(
            object,
            "function on_chat() local n = 0 for i = 1, 3000 do n = n + i end say(self.name) end",
        );
        assert_eq!(status.state, ScriptState::Running, "{status:?}");
    }
    let ana = h.join("Ana", Vec3::ZERO);
    h.speak(ana, "hello");
    (h, ana)
}

#[test]
fn scripts_under_their_own_limits_share_one_budget_per_tick() {
    // Each event costs a few thousand instructions; the budget fits a few.
    let (mut h, _) = busy_chorus(limits(|l| l.instructions_per_tick = 30_000));
    let mut ticks = Vec::new();
    for _ in 0..10 {
        ticks.push(said(&h.tick()));
    }
    assert!(!ticks[0].is_empty() && ticks[0].len() < 10, "tick 1 ran {ticks:?}");
    assert!(ticks.iter().all(|t| t.len() <= 6), "a tick overran its budget: {ticks:?}");
    // Nothing is lost, and the order is the scripts' order.
    let all: Vec<String> = ticks.concat();
    let expected: Vec<String> = (1..=10).map(|i| format!("o{i}")).collect();
    assert_eq!(all, expected);
    for object in 1..=10 {
        assert_eq!(h.queued(object), 0);
    }
}

#[test]
fn without_a_tight_budget_all_scripts_run_in_one_tick() {
    let (mut h, _) = busy_chorus(ScriptLimits::default());
    assert_eq!(said(&h.tick()).len(), 10);
}

#[test]
fn the_script_that_waited_goes_first_next_tick() {
    let (mut h, ana) = busy_chorus(limits(|l| l.instructions_per_tick = 30_000));
    let first = said(&h.tick());
    // Everyone speaks again; the scripts that were cut off go before the others.
    h.speak(ana, "again");
    let second = said(&h.tick());
    let waited = format!("o{}", first.len() + 1);
    assert_eq!(second.first(), Some(&waited), "first {first:?}, second {second:?}");
}
