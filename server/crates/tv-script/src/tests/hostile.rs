//! Scripts that try to escape, freeze or fill the world. None may panic the
//! engine, hold up a tick, or take memory beyond its limit.

use super::*;

/// Generous for a debug build; a hang would take far longer.
const QUICK_MS: u64 = 3000;

/// Loads `source` and runs its events for a while; returns the status.
fn survive(source: &str) -> ScriptStatus {
    let mut h = Harness::with_limits(ScriptLimits::default());
    let ana = h.join("Ana", Vec3::ZERO);
    quick(QUICK_MS, || {
        h.load(OBJ, source);
        for _ in 0..4 {
            h.touch(OBJ, ana);
            h.tick();
        }
    });
    h.status()
}

/// Asserts that touching the object ends with the event cut short each
/// time, so that the script fails after its strikes.
fn struck_out(source: &str) {
    let status = survive(source);
    let (message, _) = failure(&status);
    assert!(message.starts_with("stopped after 3 events in a row were cut short"), "{message}");
}

#[test]
fn nothing_outside_the_sandbox_is_reachable() {
    let names = [
        "io",
        "os",
        "debug",
        "package",
        "require",
        "load",
        "loadstring",
        "dofile",
        "loadfile",
        "collectgarbage",
        "coroutine",
        "warn",
        "module",
        "setfenv",
        "getfenv",
        "newproxy",
        "string.dump",
        "utf8.dump",
        "_G.io",
        "_ENV.os",
    ];
    let checks: Vec<String> = names
        .iter()
        .map(|n| {
            let path: Vec<&str> = n.split('.').collect();
            let mut expr = path[0].to_owned();
            for part in &path[1..] {
                expr = format!("({expr} or {{}}).{part}");
            }
            format!("if {expr} ~= nil then say('{n}') end")
        })
        .collect();
    let mut source = checks.join("\n");
    source.push_str("\nif ('').dump ~= nil then say('string metatable dump') end");
    source.push_str("\nsay('done')");
    assert_eq!(say_once(&source), ["done"]);
}

#[test]
fn the_globals_are_exactly_the_documented_ones() {
    let said = say_once(
        r#"
        local names = {}
        for k in pairs(_G) do names[#names + 1] = k end
        table.sort(names)
        say(table.concat(names, " "))
        "#,
    );
    assert_eq!(
        said,
        ["_G _VERSION assert cancel error every getmetatable ipairs math next pairs pcall print \
          rawequal rawget rawlen rawset say select self send setmetatable store string table timer \
          tonumber tostring type utf8 watch world xpcall"]
    );
}

#[test]
fn binary_chunks_are_refused() {
    let mut h = Harness::new();
    let (message, _) = failure(&h.load(OBJ, "\x1bLua\x54\x00garbage"));
    assert!(message.contains("binary"), "{message}");
}

#[test]
fn an_endless_loop_is_cut_short() {
    struck_out("function on_touch() while true do end end");
    struck_out("function on_touch() repeat local x = 1 until false end");
    struck_out("function on_touch() for i = 1, math.huge do end end");
    struck_out("function on_touch() ::top:: goto top end");
}

#[test]
fn pcall_cannot_swallow_the_abort() {
    struck_out("function on_touch() while true do pcall(function() while true do end end) end end");
    struck_out("function on_touch() while true do pcall(error) end end");
    struck_out(
        r#"
        local function spin() while true do end end
        function on_touch()
          for i = 1, 1e9 do
            local ok = pcall(pcall, pcall, spin)
            if not ok then say("caught") end
          end
        end
        "#,
    );
    // Library functions that call back into Lua do not catch it either.
    struck_out(
        "function on_touch() while true do pcall(table.sort, {3, 2, 1}, function() while true do end end) end end",
    );
    struck_out(
        "function on_touch() while true do pcall(string.gsub, 'aaa', 'a', function() while true do end end) end end",
    );
    struck_out(
        "function on_touch() while true do pcall(tostring, setmetatable({}, {__tostring = function() while true do end end})) end end",
    );
}

#[test]
fn to_be_closed_variables_are_refused() {
    // Their `__close` would run while Lua has hooks switched off.
    let status = survive(
        "function on_touch()\n  local guard <close> = setmetatable({}, { __close = function() while true do end end })\n  while true do end\nend",
    );
    let (message, line) = failure(&status);
    assert_eq!(message, "to-be-closed variables (<close>) are not available in scripts");
    assert_eq!(line, Some(2));
}

#[test]
fn message_handlers_do_not_run_after_an_abort() {
    struck_out(
        "function on_touch() while true do xpcall(function() while true do end end, function() while true do end end) end end",
    );
    // Also not inside a callback from a library function, where Lua cannot
    // stop at the next instruction of the script itself.
    struck_out(
        r#"
        local function spin() while true do end end
        function on_touch()
          table.sort({3, 2, 1}, function(a, b)
            while true do xpcall(spin, spin) end
          end)
        end
        "#,
    );
    struck_out(
        "function on_touch() ('abc'):gsub('.', function() while true do xpcall(error, function() while true do end end) end end) end",
    );
}

#[test]
fn error_handlers_that_loop_are_cut_short() {
    struck_out(
        "function on_touch() error(setmetatable({}, {__tostring = function() while true do end end})) end",
    );
}

#[test]
fn library_functions_doing_huge_work_are_charged() {
    struck_out("function on_touch() local s = string.rep('x', 1e9) end");
    struck_out("function on_touch() local s = ('x'):rep(2^40) end");
    struck_out("function on_touch() local s = string.rep('', 1e15) end");
    struck_out("function on_touch() local s = string.rep('', 1e15, '') end");
    struck_out("function on_touch() table.move({}, 1, 1e12, 2) end");
    struck_out(
        "function on_touch() local t = {} for i = 1, 30000 do t[i] = i end while true do table.sort(t) end end",
    );
    struck_out(
        "function on_touch() local t = {} for i = 1, 30000 do t[i] = i end while true do table.insert(t, 1, 0) table.remove(t, 1) end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 300000) while true do local u = s:upper() end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 300000) while true do local u = s:sub(1, -1) end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 300000) while true do local u = s:reverse() end end",
    );
    struck_out(
        "function on_touch() local t = {} for i = 1, 1000 do t[i] = string.rep('a', 200) end while true do local u = table.concat(t) end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 300000) while true do local n = utf8.len(s) end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('1', 300000) while true do local n = tonumber(s) end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 300000) while true do local n = string.format('%s', s) end end",
    );
}

#[test]
fn pathological_patterns_are_cut_short() {
    struck_out(
        "function on_touch() local s = string.rep('a', 5000) string.find(s, '.-.-.-.-.-.-b') end",
    );
    struck_out("function on_touch() local s = string.rep('a', 5000) string.match(s, '(a*)*b') end");
    struck_out("function on_touch() local s = string.rep('a', 5000) s:gsub('.-.-.-.-b', '') end");
    struck_out(
        "function on_touch() local s = string.rep('a', 5000) for x in s:gmatch('.-.-.-.-b') do end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('a', 400000) local p = string.rep('a', 200000) .. 'b' while true do s:find(p, 1, true) end end",
    );
}

#[test]
fn a_memory_bomb_is_stopped_at_the_limit() {
    struck_out("function on_touch() local t = {} while true do t[#t + 1] = {} end end");
    struck_out("function on_touch() local s = 'x' while true do s = s .. s end end");
    struck_out(
        "function on_touch() local t = {} for i = 1, 1e9 do t[i] = string.rep('x', 1000) .. i end end",
    );
    struck_out(
        "function on_touch() local s = string.rep('ab', 200000) s:gsub('.', '%0%0%0%0%0%0%0%0') end",
    );
    struck_out(
        "function on_touch() local t = {} for i = 1, 1e6 do t[i] = i end table.unpack(t) end",
    );
}

#[test]
fn memory_kept_between_events_fails_the_next_ones() {
    struck_out("hoard = {} function on_touch() for i = 1, 1e9 do hoard[#hoard + 1] = {} end end");
}

#[test]
fn deep_recursion_is_stopped() {
    let status =
        survive("local function f(n) return f(n + 1) + 1 end function on_touch() f(1) end");
    assert_eq!(status.state, ScriptState::Failed);
    let status = survive("function on_touch() on_touch() end");
    assert_eq!(status.state, ScriptState::Failed);
    let status = survive(
        "local t = setmetatable({}, {}) getmetatable(t).__index = function(t, k) return t[k] end function on_touch() return t.x end",
    );
    assert_eq!(status.state, ScriptState::Failed);
    let status =
        survive("local function f(s) return (s:gsub('.', f)) end function on_touch() f('abc') end");
    assert_eq!(status.state, ScriptState::Failed);
    let status = survive(
        "local m = {} m.__lt = function(a, b) table.sort({a, b}) return true end function on_touch() table.sort({setmetatable({}, m), setmetatable({}, m)}) end",
    );
    assert_eq!(status.state, ScriptState::Failed);
}

#[test]
fn huge_values_given_to_the_api_are_bounded() {
    let mut h = Harness::new();
    let big = "local big = string.rep('xxxxxxxxxx', 50000)\n";
    h.run(&format!("{big}say(big) self:set{{ name = big }} self:set_text(big) send('door', big)"));
    let actions = h.tick();
    assert_eq!(said(&actions)[0].len(), 500);
    let p = patches(&actions);
    assert_eq!(p[0].name.as_ref().unwrap().len(), 64);
    assert_eq!(p[1].text.as_ref().unwrap().len(), 100);
    let (message, _) = failure(&h.load(OBJ, &format!("{big}store.set(big, 1)")));
    assert!(message.starts_with("store.set: the store is full"), "{message}");
    let (message, _) = failure(&h.load(OBJ, &format!("{big}error(big)")));
    assert!(message.len() <= 300, "{}", message.len());
}

#[test]
fn metatable_tricks_on_the_api_do_not_break_the_engine() {
    let said = say_once(
        r#"
        say(tostring(getmetatable(self)))
        say(tostring(pcall(setmetatable, self, {})))
        rawset(self, "position", "fake")
        say(tostring(self.position))
        setmetatable(world, { __index = function() error("trap") end })
        setmetatable(store, { __newindex = function() error("trap") end })
        say(world.name)
        "#,
    );
    assert_eq!(said, ["false", "false", "fake", "Testland"]);
}

#[test]
fn a_trap_on_the_globals_does_not_reach_the_engine() {
    let mut h = Harness::new();
    let ana = h.join("Ana", Vec3::ZERO);
    h.run(
        r#"
        function on_touch() say("touched") end
        setmetatable(_G, {
          __index = function() while true do end end,
          __newindex = function() while true do end end,
        })
        "#,
    );
    h.touch(OBJ, ana);
    assert_eq!(said(&quick(QUICK_MS, || h.tick())), ["touched"]);
}

#[test]
fn clobbering_globals_hurts_only_the_script() {
    let said = say_once(
        r#"
        local say = say
        string, table, math, error, pcall, setmetatable, tostring, type, next = nil
        _G = nil
        say("still here")
        say = nil
        "#,
    );
    assert_eq!(said, ["still here"]);
}

#[test]
fn clobbering_the_library_tables_hurts_only_the_script() {
    let said = say_once(
        r#"
        string.rep = nil
        string.find = function() return 1 end
        getmetatable("").__index = {}
        local ok = pcall(function() return ("x"):upper() end)
        say(tostring(ok))
        "#,
    );
    assert_eq!(said, ["false"]);
}

#[test]
fn finalizers_are_refused() {
    let status = survive("setmetatable({}, { __gc = function() while true do end end })");
    let (message, line) = failure(&status);
    assert_eq!(
        (message.as_str(), line),
        ("setmetatable: __gc is not available in scripts", Some(1))
    );
    // Adding __gc after the fact does not make an object finalizable in Lua 5.4.
    let status = survive(
        "local mt = {} local t = setmetatable({}, mt) mt.__gc = function() while true do end end t = nil",
    );
    assert_eq!(status.state, ScriptState::Running);
}

#[test]
fn many_iterators_are_counted_in_the_scripts_memory() {
    struck_out(
        "keep = {} function on_touch() for i = 1, 1e9 do keep[i] = ('abc'):gmatch('.') end end",
    );
}

#[test]
fn a_hostile_script_does_not_disturb_its_neighbours() {
    let mut h = Harness::with(
        ScriptLimits::default(),
        vec![(OWNER, spec("bad", Vec3::ZERO)), (OWNER, spec("good", Vec3::ZERO))],
    );
    let ana = h.join("Ana", Vec3::ZERO);
    h.load(1, "function on_touch() while true do end end");
    h.load(2, "x = 0 function on_touch() x = x + 1 say('good ' .. x) end");
    let mut heard = Vec::new();
    quick(QUICK_MS, || {
        for _ in 0..5 {
            h.touch(1, ana);
            h.touch(2, ana);
            heard.extend(said(&h.advance(1000)));
        }
    });
    assert_eq!(heard, ["good 1", "good 2", "good 3", "good 4", "good 5"]);
    assert_eq!(h.engine.status(1).unwrap().state, ScriptState::Failed);
    assert_eq!(h.engine.status(2).unwrap().state, ScriptState::Running);
}

#[test]
fn concatenating_large_strings_is_bounded() {
    // The `..` operator copies its operands in one instruction, which the
    // budget counts as one. The memory limit bounds the strings, so this
    // is slow at worst, not endless.
    let status = survive(
        "function on_touch() local s = string.rep('a', 300000) while true do local t = s .. 'b' end end",
    );
    assert_eq!(status.state, ScriptState::Failed);
}

// Review P1-P4 (December 14, 2026): every native charges for the work it
// does, however the script spells its counts. Each of these ran for seconds
// to minutes before the fix; now the event is cut short at once.

#[test]
fn string_rep_with_a_numeric_string_count_is_charged() {
    struck_out("function on_touch() string.rep('', '3000000000') end");
    struck_out("function on_touch() string.rep('x', '100000000') end");
    struck_out("function on_touch() string.rep('', ' 0x7fffffff ', ',') end");
    struck_out("function on_touch() string.rep('', '1e18') end");
    struck_out("function on_touch() string.rep('', 3e9) end");
}

#[test]
fn numeric_string_arguments_still_work() {
    let status = survive(
        "function on_touch()
           assert(string.rep('ab', '3') == 'ababab')
           assert(string.rep('', '5') == '')
           assert(string.sub('hello', '2', '3') == 'el')
           local t = {1, 2, 3}
           table.move(t, '1', '3', '4')
           assert(#t == 6)
           assert(select('#', table.unpack(t, '1', '3')) == 3)
         end",
    );
    assert_eq!(status.state, ScriptState::Running, "{:?}", status.error);
}

#[test]
fn a_long_pattern_class_is_charged_by_its_length() {
    struck_out(
        "function on_touch()
           local class = '[' .. string.rep('a', 30000) .. ']'
           string.find(string.rep('z', 2000), class)
         end",
    );
    struck_out(
        "function on_touch()
           local class = '[^' .. string.rep('a', 30000) .. ']*q'
           string.match(string.rep('z', 2000), class)
         end",
    );
    struck_out(
        "function on_touch()
           local class = '[' .. string.rep('a', 30000) .. ']'
           string.gsub(string.rep('z', 2000), class, 'y')
         end",
    );
}

#[test]
fn a_long_gsub_replacement_is_charged_for_every_match() {
    struck_out(
        "function on_touch()
           string.gsub(string.rep('a', 2000), '(x*)', string.rep('%1', 20000))
         end",
    );
}

#[test]
fn table_move_with_numeric_string_indices_is_charged() {
    struck_out("function on_touch() table.move({}, '1', '100000000', 2) end");
    struck_out("function on_touch() table.unpack({}, '1', '100000000') end");
}
