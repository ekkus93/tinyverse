//! The ported pattern functions against Lua's own: the same calls in a
//! plain Lua state and in a script must give the same results and errors.

use super::*;

/// Runs each call and returns one line per call: the results with their
/// types, or the error without its position.
const DRIVER: &str = r#"
local cases = ...
local out = {}
local function ser(ok, ...)
  if not ok then
    local msg = tostring((...)):gsub("^[^:]*:%d+: ", "")
    return "error: " .. msg
  end
  local t = table.pack(...)
  local parts = {}
  for i = 1, t.n do parts[i] = type(t[i]) .. " " .. tostring(t[i]) end
  return table.concat(parts, ", ")
end
for i, case in ipairs(cases) do
  out[i] = ser(pcall(case))
end
return table.concat(out, "\n")
"#;

const CASES: &str = r#"
local r = {}
local function add(f) r[#r + 1] = f end
local finds = {
  {"hello world", "o"}, {"hello world", "(o)(r)"}, {"hello", "l+"}, {"hello", "l-"},
  {"hello", "l*"}, {"hello", "x?h"}, {"hello", "^h"}, {"hello", "^e"}, {"hello", "o$"},
  {"hello", "^(h)(.-)$"}, {"  trim  ", "^%s*(.-)%s*$"}, {"key = value", "(%w+)%s*=%s*(%w+)"},
  {"THE (quick) fox", "%((%a+)%)"}, {"f(a(b)c)d", "%b()"}, {"f(a(b", "%b()"},
  {"THE (quick) fox", "%f[%a]%a+"}, {"hello", "()ll()"}, {"abcabc", "(abc)%1"},
  {"a.b", "%."}, {"[x]", "[%[%]]+"}, {"abc", "[a-b]+"}, {"abc", "[^a]+"}, {"a-b", "[a%-]+"},
  {"x]", "[]]"}, {"x", "%"}, {"x", "[a"}, {"x", "(()"}, {"x", "%1"}, {"x", "%f"},
  {"x", "%bx"}, {"", ""}, {"abc", ""}, {"abc", ".-"}, {"caf\195\169", "[\128-\255]+"},
  {"a\0b", "%z"}, {"a\0b", "\0"}, {"AbC1_ !", "%u%l%u%d"}, {"tab\there", "%c"},
  {"x1y22z333", "%d+"}, {"0x1F", "%x+$"}, {"a,b;c", "%p"}, {"word", "%W"},
  {"aaa", "a-$"}, {"aaab", "a-b"}, {"one two", "(%a+) (%a+)"}, {"x", ")"},
  {"x", "(x"}, {"abc", "((a)(b))"}, {"abc", "a(.)c"}, {"hello", "[%a"},
  {"hello", "l", 4}, {"hello", "l", -2}, {"hello", "l", 0}, {"hello", "l", 100},
  {"hello", "l", -100}, {"he.lo", ".", 1, true}, {"a+b", "+", 1, true}, {"hello", "", 6},
  {"hello", "", 7}, {12345, 3}, {"a", {}}, {nil, "a"},
}
for _, c in ipairs(finds) do
  add(function() return string.find(c[1], c[2], c[3], c[4]) end)
  add(function() return string.match(c[1], c[2], c[3]) end)
end
local subs = {
  {"hello world", "o", "0"}, {"hello world", "(o)", "[%1]"}, {"hello", "", "-"},
  {"abc", "%w", "%0%0"}, {"abc", "%w", "%2"}, {"abc", "b", "%"}, {"abc", "b", "%x"},
  {"hello world", "%w+", {hello = "HI"}}, {"hello world", "%w+", function(w) return #w end},
  {"hello world", "%w+", function(w) if w == "world" then return false end return "X" end},
  {"hello world", "o", "0", 1}, {"abc", "^a", "x"}, {"abc", "x*", "-"}, {"abc", "()", "%1"},
  {"abc", ".", {a = 1, b = true}}, {"abc", ".", 7}, {"abc", "b", "%%"}, {"a b c", "%s", ""},
  {"abc", "(b)", function(b) return {} end}, {"hello", "l", "L", 0}, {"hello", "l", "L", -1},
  {"abc", "(a)(b)(c)", "%3%2%1"}, {"x", "x", nil},
}
for _, c in ipairs(subs) do
  add(function() return string.gsub(c[1], c[2], c[3], c[4]) end)
end
local gm = {
  {"one two  three", "%a+"}, {"k=v, a=b", "(%w+)=(%w+)"}, {"abc", ""}, {"abc", "^a"},
  {"aaa", "a*"}, {"hello world", "%a+", 3}, {"hello", "()l"}, {"abc", "x"},
}
for _, c in ipairs(gm) do
  add(function()
    local got = {}
    for a, b in string.gmatch(c[1], c[2], c[3]) do got[#got + 1] = tostring(a) .. "/" .. tostring(b) end
    return table.concat(got, " ")
  end)
end
add(function() return ("x"):gmatch("[") () end)
return r
"#;

#[test]
fn the_pattern_functions_match_lua() {
    let reference = mlua::Lua::new();
    let cases: mlua::Table = reference.load(CASES).set_name("=ref").eval().unwrap();
    let expected: String = reference.load(DRIVER).set_name("=ref").call(cases).unwrap();

    let mut h = Harness::new();
    h.run("");
    let script = &h.engine.scripts[&OBJ];
    let code = format!("return (function(...) {DRIVER} end)((function() {CASES} end)())");
    let got = script.eval(&code).unwrap();
    let pairs: Vec<(&str, &str)> = expected.lines().zip(got.lines()).collect();
    for (i, (want, have)) in pairs.iter().enumerate() {
        assert_eq!(have, want, "case {}", i + 1);
    }
    assert_eq!(expected.lines().count(), got.lines().count());
    assert!(pairs.len() > 150, "{}", pairs.len());
}

#[test]
fn patterns_on_long_texts_stay_within_the_budget_when_they_should() {
    // Ordinary use on long text costs little.
    let mut h = Harness::new();
    h.run(
        r#"
        local text = string.rep("the quick brown fox ", 500)
        local words = 0
        for _ in text:gmatch("%a+") do words = words + 1 end
        local replaced = text:gsub("quick", "slow")
        say(words .. " " .. #replaced .. " " .. tostring(text:find("fox", 9000, true)))
        "#,
    );
    assert_eq!(said(&h.tick()), ["2000 9500 9017"]);
}
