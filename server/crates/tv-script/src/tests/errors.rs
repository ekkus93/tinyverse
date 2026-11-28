//! Errors as the author sees them: a plain message and the line in their
//! source, counted from 1.

use super::*;

fn fails_at_load(source: &str) -> (String, Option<u32>) {
    let mut h = Harness::new();
    failure(&h.load(OBJ, source))
}

/// Loads `source`, touches the object and returns how the script failed.
fn fails_on_touch(source: &str) -> (String, Option<u32>, Vec<Action>) {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(source);
    h.touch(OBJ, ana);
    let actions = h.tick();
    let (message, line) = failure(&h.status());
    assert_clean(&message);
    (message, line, actions)
}

fn assert_clean(message: &str) {
    for noise in ["script:", "engine", "stack traceback", "mlua", "src/", "[C]", ".rs:"] {
        assert!(!message.contains(noise), "{noise:?} in {message:?}");
    }
}

#[test]
fn a_syntax_error_names_its_line() {
    let (message, line) = fails_at_load("local a = 1\n\nlocal b = = 2\n");
    assert_eq!(line, Some(3));
    assert_eq!(message, "unexpected symbol near '='");
}

#[test]
fn an_unfinished_function_is_reported() {
    let (message, line) = fails_at_load("function on_touch()\n  say('x')\n");
    assert!(message.contains("'end' expected"), "{message}");
    assert_eq!(line, Some(3));
}

#[test]
fn a_runtime_error_fails_the_script_at_once_with_its_line() {
    let (message, line, actions) =
        fails_on_touch("function on_touch(who)\n  local t = nil\n  return t.x\nend\n");
    assert_eq!(line, Some(3));
    assert_eq!(message, "attempt to index a nil value (local 't')");
    let changed = statuses(&actions);
    assert_eq!(changed.len(), 1);
    assert_eq!(changed[0].state, ScriptState::Failed);
    assert_eq!(changed[0].handlers, crate::Handlers::default());
    assert_eq!(changed[0].error.as_ref().unwrap().line, Some(3));
}

#[test]
fn an_error_in_a_helper_points_at_the_helper() {
    let (message, line, _) = fails_on_touch(
        "local function helper()\n  error('broken helper')\nend\nfunction on_touch()\n  helper()\nend\n",
    );
    assert_eq!((message.as_str(), line), ("broken helper", Some(2)));
}

#[test]
fn error_without_a_position_still_finds_the_line() {
    let (message, line, _) =
        fails_on_touch("function on_touch()\n\n  error('no position', 0)\nend");
    assert_eq!((message.as_str(), line), ("no position", Some(3)));
}

#[test]
fn errors_with_odd_values_are_described() {
    let (message, _, _) = fails_on_touch("function on_touch() error({}) end");
    assert!(message.starts_with("table: "), "{message}");
    let (message, _, _) = fails_on_touch("function on_touch() error() end");
    assert_eq!(message, "nil");
    let (message, _, _) = fails_on_touch(
        "function on_touch() error(setmetatable({}, {__tostring = function() return 'custom' end})) end",
    );
    assert_eq!(message, "custom");
}

#[test]
fn misusing_the_api_is_an_error_at_the_callers_line() {
    let cases = [
        ("say({})", "say expects text, got table"),
        ("self:set(5)", "self:set expects a table of properties"),
        ("self:set{ position = {1, 2} }", "position must be {x, y, z}"),
        ("self:set{ position = {1, 2, 0/0} }", "position must be {x, y, z}"),
        ("self:set{ scale = 'big' }", "scale must be {x, y, z}"),
        ("self:set{ rotation = {1, 2, 'x'} }", "rotation must be {yaw, pitch, roll}"),
        ("self:set{ color = 'red' }", "color must be a colour like"),
        ("self:set{ material = 'wood' }", "material must be one of matte, glossy"),
        ("self:set{ solid = 1 }", "solid must be true or false"),
        ("self:set{ name = {} }", "name must be text"),
        ("self:set{ shape = 'sphere' }", "cannot change the object's shape"),
        ("self:set{ locked = true }", "cannot lock or unlock"),
        ("self:set{ text = 'x' }", "use self:set_text(text)"),
        ("self:set{ colour = '#ffffff' }", "unknown property 'colour'"),
        ("self:set{ [1] = 2 }", "property names must be words"),
        ("self.set{ solid = true }", "write self:set{ ... }, with a colon"),
        ("self.set_text('x')", "write self:set_text(text), with a colon"),
        ("self:set_text({})", "self:set_text expects text"),
        ("self.position = {1, 2, 3}", "self.position cannot be assigned"),
        ("timer('t')", "timer expects a name and a number of seconds"),
        ("timer({}, 1)", "timer expects a name"),
        ("every('t', 0/0)", "every expects a name and a number of seconds"),
        ("timer(string.rep('n', 300), 1)", "the timer's name is too long"),
        ("cancel()", "cancel expects the name of a timer"),
        ("send({}, 'x')", "send expects an object's id or name"),
        ("send('door')", "send expects an object's id or name"),
        ("send(1.5, 'x')", "send expects an object's id or name"),
        ("watch('far')", "watch expects a radius"),
        ("store.get(1)", "store.get expects a key"),
        ("store.set('k', {})", "store.set can keep text, numbers and true/false"),
        ("store.set('k', print)", "store.set can keep text, numbers and true/false"),
        ("world.avatars('x')", "world.avatars expects a radius"),
        ("string.rep()", "bad argument #1 to 'string.rep'"),
        ("string.find('x')", "bad argument #2 to 'find'"),
        ("('x'):match('(')", "unfinished capture"),
        ("table.concat({{}})", "invalid value (table) at index 1 in table for 'concat'"),
        ("math.floor('x')", "bad argument #1 to 'floor'"),
        ("setmetatable({}, {__gc = print})", "__gc is not available"),
    ];
    for (code, expected) in cases {
        let source = format!("function on_touch()\n  local x = 1\n  {code}\nend\n");
        let (message, line, _) = fails_on_touch(&source);
        assert!(message.contains(expected), "{code}: {message:?} lacks {expected:?}");
        assert_eq!(line, Some(3), "{code}: {message}");
    }
}

#[test]
fn a_failed_script_keeps_its_error_and_receives_nothing() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run("function on_touch() say('touched') error('boom') end");
    h.touch(OBJ, ana);
    let actions = h.tick();
    assert_eq!(said(&actions), ["touched"], "what it did before the error stands");
    h.touch(OBJ, ana);
    assert!(h.tick().is_empty());
    let (message, _) = failure(&h.status());
    assert_eq!(message, "boom");
    assert_eq!(h.engine.scripted(), [OBJ], "a failed script is still there");
}

#[test]
fn saving_again_restarts_a_failed_script() {
    let mut h = Harness::new();
    h.load(OBJ, "error('first')");
    assert_eq!(h.status().state, ScriptState::Failed);
    h.run("say('second')");
    assert_eq!(said(&h.tick()), ["second"]);
}

#[test]
fn a_failure_at_the_top_level_is_kept_as_a_failed_script() {
    let (message, line) = fails_at_load("local x = 1\nx()\n");
    assert_eq!(line, Some(2));
    assert!(message.contains("attempt to call a number value"), "{message}");
}
