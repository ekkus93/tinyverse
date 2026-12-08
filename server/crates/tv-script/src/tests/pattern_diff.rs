//! Differential test of the pattern port (`pattern.rs`) against stock Lua.
//!
//! Generated calls of `string.find`, `match`, `gmatch` and `gsub` (classes,
//! sets, anchors, captures, position captures, `%b`, `%f`, back-references,
//! string, table and function replacements, start positions, the plain flag,
//! gsub's count, invalid patterns, arguments of the wrong type or without an
//! integer value, and the `s:find(p)` form) run in a plain `mlua::Lua` with the
//! stock `string` library, outside any sandbox, and in a script, where the
//! port does the matching. Each call must give the same values, with the
//! same types, or an error of the same kind. The seed is fixed, so the run
//! is the same every time.

use super::*;

/// Calls per batch: one `eval` in the script and one chunk in plain Lua.
const BATCH: usize = 400;
/// Batches of generated calls.
const BATCHES: usize = 30;
const SEED: u64 = 0x5EED_1A7E_2026_0004;

/// Runs a list of calls and returns one line per call. Each case is
/// `{op, subject, pattern, a, b}`; replacements are picked by index from
/// fixed tables and functions so both states see the same ones.
const DRIVER: &str = r#"
local cases = ...
local byte, char, concat = string.byte, string.char, table.concat
-- Printable ASCII as it is, other bytes as \ddd, without string patterns.
local function esc(s)
  local t = {byte(s, 1, -1)}
  for i, b in ipairs(t) do
    t[i] = (b >= 32 and b < 127 and b ~= 92) and char(b) or ("\\" .. b)
  end
  return concat(t)
end
local function err(e)
  local msg = tostring(e):gsub("^[^:]*:%d+: ", "")
  return "error: " .. esc(msg)
end
local function vals(...)
  local t = table.pack(...)
  local parts = {}
  for i = 1, t.n do
    local v = t[i]
    parts[i] = type(v) .. " " .. (type(v) == "string" and esc(v) or tostring(v))
  end
  return table.concat(parts, ", ")
end
local function ser(ok, ...)
  if not ok then return err((...)) end
  return vals(...)
end
local tables = {
  {},
  {a = "A", b = 2, ab = "AB", [" "] = "_", ["1"] = "one", [1] = "pos1", [2] = 2.5},
  {a = false, b = "B", c = {}},
  setmetatable({}, {__index = function(_, k) return "<" .. tostring(k) .. ">" end}),
}
local functions = {
  function(...) return table.concat({...}, "|") end,
  function() return nil end,
  function() return false end,
  function(a, b) return b end,
  function(a) return #tostring(a) end,
  function(a) return a == "a" and 1.5 or nil end,
  function() return {} end,
  function(a) if a == "b" then error("boom " .. a) end return "f" end,
}
local pack, unpack = table.pack, table.unpack
-- Each library call is an ordinary call (not a tail call, not through
-- pcall), so Lua names the function in its argument errors as a script's
-- call would; `c.method` uses the `s:find(...)` form.
local out = {}
for i, c in ipairs(cases) do
  local op, s, p, a, b, m = c[1], c[2], c[3], c[4], c[5], c.method
  if op == "find" then
    out[i] = ser(pcall(function()
      local r
      if m then r = pack(s:find(p, a, b)) else r = pack(string.find(s, p, a, b)) end
      return unpack(r, 1, r.n)
    end))
  elseif op == "match" then
    out[i] = ser(pcall(function()
      local r
      if m then r = pack(s:match(p, a)) else r = pack(string.match(s, p, a)) end
      return unpack(r, 1, r.n)
    end))
  elseif op == "gmatch" then
    out[i] = ser(pcall(function()
      local got, n = {}, 0
      local it
      if m then it = s:gmatch(p, a) else it = string.gmatch(s, p, a) end
      while true do
        local t = table.pack(it())
        if t[1] == nil then break end
        n = n + 1
        got[n] = vals(table.unpack(t, 1, t.n))
        if n > 100 then got[n + 1] = "..."; break end
      end
      return table.concat(got, "; ")
    end))
  else
    local repl = a
    if c.kind == "table" then repl = tables[a]
    elseif c.kind == "function" then repl = functions[a] end
    out[i] = ser(pcall(function()
      local r
      if m then r = pack(s:gsub(p, repl, b)) else r = pack(string.gsub(s, p, repl, b)) end
      return unpack(r, 1, r.n)
    end))
  end
end
return table.concat(out, "\n")
"#;

/// SplitMix64: small, deterministic, no dependency.
struct Rng(u64);

impl Rng {
    fn next(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }

    fn below(&mut self, n: usize) -> usize {
        (self.next() % n as u64) as usize
    }

    fn chance(&mut self, percent: usize) -> bool {
        self.below(100) < percent
    }

    fn pick<'a, T: ?Sized>(&mut self, items: &[&'a T]) -> &'a T {
        items[self.below(items.len())]
    }

    fn range(&mut self, lo: i64, hi: i64) -> i64 {
        lo + self.below((hi - lo + 1) as usize) as i64
    }
}

/// The bytes subjects are made of: they meet the classes, sets, `%b` and
/// `%f` the patterns use.
const SUBJECT_BYTES: &[u8] = b"aaabbc  AB1209_.,-()[]%xyz\t\n\r\x0b\x0c\x7f\0\xe9\xff";

fn subject(rng: &mut Rng) -> Vec<u8> {
    let len = if rng.chance(5) { rng.below(60) } else { rng.below(14) };
    (0..len).map(|_| SUBJECT_BYTES[rng.below(SUBJECT_BYTES.len())]).collect()
}

/// One single-character class: a literal, `.`, `%x` or a set.
fn single(rng: &mut Rng) -> String {
    match rng.below(10) {
        0..=2 => rng.pick(&["a", "b", "c", " ", "1", "x", "A", "_"]).to_owned(),
        3 => ".".to_owned(),
        4 | 5 => {
            let class = rng.pick(&["a", "c", "d", "g", "l", "p", "s", "u", "w", "x", "z"]);
            let class = if rng.chance(30) { class.to_uppercase() } else { class.to_owned() };
            format!("%{class}")
        }
        6 => rng.pick(&["%.", "%%", "%(", "%)", "%[", "%]", "%-", "%^", "%$", "%\0"]).to_owned(),
        _ => set(rng),
    }
}

fn set(rng: &mut Rng) -> String {
    let mut s = String::from("[");
    if rng.chance(30) {
        s.push('^');
    }
    if rng.chance(10) {
        s.push(']');
    }
    for _ in 0..1 + rng.below(3) {
        s.push_str(rng.pick(&[
            "a", "b", "a-c", "0-9", "%a", "%d", "%s", "%W", "%]", "%-", "-", "(", ".", "%%", "A-Z",
            "z-a", "_", "^",
        ]));
    }
    s.push(']');
    s
}

/// One pattern item.
fn item(rng: &mut Rng, open: &mut usize, closed: &mut usize) -> String {
    match rng.below(20) {
        0..=8 => {
            let mut s = single(rng);
            if rng.chance(45) {
                s.push_str(rng.pick(&["*", "+", "-", "?"]));
            }
            s
        }
        9 | 10 => {
            *open += 1;
            "(".to_owned()
        }
        11 if *open > 0 => {
            *open -= 1;
            *closed += 1;
            ")".to_owned()
        }
        12 => "()".to_owned(),
        13 => rng.pick(&["%b()", "%bab", "%b[]", "%baa"]).to_owned(),
        14 => format!("%f{}", set(rng)),
        15 => {
            // A back-reference, usually to a capture that exists.
            let n =
                if rng.chance(80) && *closed > 0 { 1 + rng.below(*closed) } else { rng.below(4) };
            format!("%{n}")
        }
        16 if rng.chance(30) => rng
            .pick(&["%", "[a", "[^", "[%", "(", ")", "%f", "%fa", "%b", "%bx", "%9", "%0", "[]"])
            .to_owned(),
        _ => rng.pick(&["a", "b", ".", "%s", "%w"]).to_owned(),
    }
}

fn pattern(rng: &mut Rng) -> Vec<u8> {
    let mut p = String::new();
    if rng.chance(20) {
        p.push('^');
    }
    let (mut open, mut closed) = (0, 0);
    for _ in 0..rng.below(7) {
        p.push_str(&item(rng, &mut open, &mut closed));
    }
    // Usually close what was opened; sometimes leave it unfinished.
    if rng.chance(85) {
        for _ in 0..open {
            p.push(')');
        }
    }
    if rng.chance(15) {
        p.push('$');
    }
    p.into_bytes()
}

/// A long pattern of one repeated item and a run of `a`s, for the limits on
/// nesting (200 calls deep) and on captures (32).
fn deep(rng: &mut Rng) -> (Vec<u8>, Vec<u8>) {
    let item = rng.pick(&["a?", "%a?", "a-", "a*", "(a)", "()", "(a?)"]);
    // Near the limits, so that one off is seen.
    let k = if item.contains('(') { 28 + rng.below(8) } else { 192 + rng.below(16) };
    let n = if rng.chance(50) { rng.below(k + 10) } else { k - 4 + rng.below(8) };
    let subject = b"a".repeat(n);
    (subject, item.repeat(k).into_bytes())
}

/// A gsub replacement string: text, `%0`–`%9`, `%%` and invalid escapes.
fn replacement(rng: &mut Rng) -> Vec<u8> {
    let mut r = String::new();
    for _ in 0..rng.below(4) {
        r.push_str(rng.pick(&["x", "-", "%0", "%1", "%2", "%3", "%%", "<", ">", "%9"]));
    }
    if rng.chance(5) {
        r.push_str(rng.pick(&["%", "%a", "%z"]));
    }
    r.into_bytes()
}

/// A Lua string literal of `bytes`, every byte escaped.
fn lua_string(bytes: &[u8]) -> String {
    let mut s = String::from("\"");
    for b in bytes {
        s.push_str(&format!("\\{b}"));
    }
    s.push('"');
    s
}

/// An argument of an unusual type or value, in Lua source.
fn odd(rng: &mut Rng) -> String {
    rng.pick(&[
        "2.0",
        "2.5",
        "-1.0",
        "\"3\"",
        "\" 0x2 \"",
        "\"x\"",
        "true",
        "{}",
        "math.huge",
        "-math.huge",
        "math.maxinteger",
        "math.mininteger",
        "0/0",
        "1e300",
    ])
    .to_owned()
}

/// A start position (or a count): usually none or small, now and then odd.
fn maybe_init(rng: &mut Rng) -> String {
    match rng.below(100) {
        0..=59 => "nil".to_owned(),
        60..=94 => rng.range(-16, 16).to_string(),
        _ => odd(rng),
    }
}

/// A subject or pattern given as a number, or as something else.
fn not_a_string(rng: &mut Rng) -> String {
    rng.pick(&["12.5", "42", "-7", "1e100", "2^53", "1", "true", "nil", "{}"]).to_owned()
}

/// One generated call, as a Lua table constructor for the driver.
fn case(rng: &mut Rng) -> String {
    let string_subject = !rng.chance(2);
    let call = call(rng, string_subject);
    if string_subject && rng.chance(20) {
        // The method form, `s:find(p)`.
        format!("{}, method = true}}", call.strip_suffix('}').expect("a table"))
    } else {
        call
    }
}

fn call(rng: &mut Rng, string_subject: bool) -> String {
    let (s, p) = if rng.chance(1) { deep(rng) } else { (subject(rng), pattern(rng)) };
    let s = if string_subject { lua_string(&s) } else { not_a_string(rng) };
    let p = if rng.chance(2) { not_a_string(rng) } else { lua_string(&p) };
    match rng.below(10) {
        0..=2 => {
            let init = maybe_init(rng);
            let plain = rng.pick(&["nil", "nil", "nil", "true", "false", "1"]);
            format!("{{\"find\", {s}, {p}, {init}, {plain}}}")
        }
        3 | 4 => format!("{{\"match\", {s}, {p}, {}}}", maybe_init(rng)),
        5 | 6 => format!("{{\"gmatch\", {s}, {p}, {}}}", maybe_init(rng)),
        _ => {
            let n = match rng.below(100) {
                0..=69 => "nil".to_owned(),
                70..=95 => rng.range(-1, 3).to_string(),
                _ => odd(rng),
            };
            match rng.below(4) {
                0 | 1 => {
                    let r = if rng.chance(3) {
                        not_a_string(rng)
                    } else {
                        lua_string(&replacement(rng))
                    };
                    format!("{{\"gsub\", {s}, {p}, {r}, {n}, kind = \"string\"}}")
                }
                2 => {
                    let t = 1 + rng.below(4);
                    format!("{{\"gsub\", {s}, {p}, {t}, {n}, kind = \"table\"}}")
                }
                _ => {
                    let f = 1 + rng.below(8);
                    format!("{{\"gsub\", {s}, {p}, {f}, {n}, kind = \"function\"}}")
                }
            }
        }
    }
}

/// Runs `cases` (Lua table constructors) in plain Lua and in a script.
/// Returns stock Lua's lines and the mismatches, each with its case.
fn differences(reference: &mlua::Lua, h: &Harness, cases: &[String]) -> (Vec<String>, Vec<String>) {
    let code = format!("return (function(...) {DRIVER} end)({{{}}})", cases.join(",\n"));
    let want: String = reference.load(&code).set_name("=ref").eval().unwrap();
    let have = h.engine.scripts[&OBJ].eval(&code).unwrap();
    let (want, have): (Vec<&str>, Vec<&str>) = (want.lines().collect(), have.lines().collect());
    assert_eq!(want.len(), cases.len(), "stock Lua's line count");
    assert_eq!(have.len(), cases.len(), "the port's line count");
    let mut out = Vec::new();
    for (i, (w, g)) in want.iter().zip(&have).enumerate() {
        // Error messages are compared whole: the port copies Lua's wording,
        // so a different message is a different kind of error.
        if w != g {
            out.push(format!("{}\n  lua:  {w}\n  port: {g}", cases[i]));
        }
    }
    (want.into_iter().map(str::to_owned).collect(), out)
}

/// The error kinds the generator must reach, by part of the message.
const ERROR_KINDS: &[&str] = &[
    "malformed pattern (ends with '%')",
    "malformed pattern (missing ']')",
    "malformed pattern (missing arguments to '%b')",
    "missing '[' after '%f' in pattern",
    "invalid capture index",
    "invalid pattern capture",
    "unfinished capture",
    "too many captures",
    "pattern too complex",
    "invalid use of '%' in replacement string",
    "invalid replacement value (a table)",
    "boom",
    "(string expected, got",
    "(number expected, got",
    "(number has no integer representation)",
    "(string/function/table expected, got",
];

/// A harness whose script has room to run a whole batch in one event.
fn roomy() -> Harness {
    let limits = ScriptLimits {
        instructions_per_event: u32::MAX,
        memory_bytes: 64 * 1024 * 1024,
        ..chatty()
    };
    let mut h = Harness::with_limits(limits);
    h.run("");
    h
}

#[test]
fn generated_patterns_match_stock_lua() {
    let reference = mlua::Lua::new();
    let h = roomy();
    let mut rng = Rng(SEED);
    let mut mismatches = Vec::new();
    let mut lines = Vec::new();
    for _ in 0..BATCHES {
        let cases: Vec<String> = (0..BATCH).map(|_| case(&mut rng)).collect();
        let (want, differ) = differences(&reference, &h, &cases);
        lines.extend(want);
        mismatches.extend(differ);
    }
    assert!(
        mismatches.is_empty(),
        "{} of {} calls differ:\n{}",
        mismatches.len(),
        lines.len(),
        mismatches.iter().take(40).cloned().collect::<Vec<_>>().join("\n")
    );

    // The generator reaches every error kind, and most calls succeed.
    let errors: Vec<&str> = lines.iter().filter_map(|l| l.strip_prefix("error: ")).collect();
    for kind in ERROR_KINDS {
        assert!(errors.iter().any(|e| e.contains(kind)), "no call raised {kind:?}");
    }
    let found = lines.iter().filter(|l| !l.starts_with("error") && *l != "nil").count();
    eprintln!("{} calls: {} errors, {found} with results", lines.len(), errors.len());
    assert!(errors.len() * 4 < lines.len(), "{} errors in {}", errors.len(), lines.len());
    assert!(found * 2 > lines.len(), "{found} results in {}", lines.len());
}

/// Calls the generator found to differ, kept after the fix.
const REGRESSIONS: &[(&str, &[&str])] = &[
    // A start position or count that is a number without an integer value
    // (a float with a fraction, out of range, NaN, or such a numeric
    // string) is "number has no integer representation" in Lua; the port
    // said "number expected, got number".
    (
        "a_float_position_has_no_integer_representation",
        &[
            r#"{"find", "abc", "b", 2.5}"#,
            r#"{"find", "abc", "b", "2.5"}"#,
            r#"{"find", "abc", "b", 1e300, true}"#,
            r#"{"match", "abc", "b", 0/0}"#,
            r#"{"match", "abc", "b", -math.huge}"#,
            r#"{"gmatch", "abc", "b", 1.5}"#,
            r#"{"gsub", "abc", "b", "x", math.huge, kind = "string"}"#,
            r#"{"gsub", "abc", "b", "x", 0.5, kind = "string"}"#,
            r#"{"find", "abc", "b", 2.5, method = true}"#,
            // Integral floats and numeric strings are still accepted, and
            // other types are still "number expected".
            r#"{"find", "abc", "b", 2.0}"#,
            r#"{"find", "abc", "b", " 0x2 "}"#,
            r#"{"gsub", "abc", "%w", "x", 2.0, kind = "string"}"#,
            r#"{"match", "abc", "b", "x"}"#,
            r#"{"match", "abc", "b", {}}"#,
        ],
    ),
    // `gsub` checks its count (#4) before the type of its replacement (#3),
    // as `str_gsub` does; the port checked the replacement first.
    (
        "gsub_checks_its_count_before_its_replacement",
        &[
            r#"{"gsub", "abc", "b", true, {}, kind = "string"}"#,
            r#"{"gsub", "abc", "b", nil, "x", kind = "string"}"#,
            r#"{"gsub", "abc", "b", true, 2.5, kind = "string"}"#,
            r#"{"gsub", "abc", "b", true, 1, kind = "string"}"#,
            r#"{"gsub", "abc", "b", nil, nil, kind = "string"}"#,
            r#"{"gsub", "abc", "b", true, math.huge, kind = "string", method = true}"#,
        ],
    ),
    // In the method form, `s:find({})`, Lua does not count the string in an
    // argument's number, and a bad string is "calling 'find' on bad self";
    // the port, called through the sandbox's wrapper, counted it.
    (
        "a_method_call_does_not_count_its_string",
        &[
            r#"{"find", "abc", {}, method = true}"#,
            r#"{"find", "abc", "b", {}, method = true}"#,
            r#"{"find", "abc", "b", 1, {}, method = true}"#,
            r#"{"match", "abc", nil, method = true}"#,
            r#"{"match", "abc", "b", "x", method = true}"#,
            r#"{"gmatch", "abc", true, method = true}"#,
            r#"{"gmatch", "abc", "b", {}, method = true}"#,
            r#"{"gsub", "abc", {}, "x", kind = "string", method = true}"#,
            r#"{"gsub", "abc", "b", true, kind = "string", method = true}"#,
            r#"{"gsub", "abc", "b", "x", {}, kind = "string", method = true}"#,
            // The same calls in the plain form keep their numbers.
            r#"{"find", "abc", {}}"#,
            r#"{"gsub", "abc", "b", "x", {}, kind = "string"}"#,
        ],
    ),
];

#[test]
fn regressions_match_stock_lua() {
    let reference = mlua::Lua::new();
    let h = roomy();
    for (name, cases) in REGRESSIONS {
        let cases: Vec<String> = cases.iter().map(|c| (*c).to_owned()).collect();
        let (_, differ) = differences(&reference, &h, &cases);
        assert!(differ.is_empty(), "{name}:\n{}", differ.join("\n"));
    }
}

/// A bad self in the method form, which the generated calls (always on a
/// string) cannot reach: Lua says "calling 'find' on bad self".
#[test]
fn a_method_call_on_a_bad_self_matches_stock_lua() {
    let reference = mlua::Lua::new();
    let h = roomy();
    for op in ["find", "match", "gmatch", "gsub"] {
        let code = format!(
            "local t = {{{op} = string.{op}}} \
             local ok, e = pcall(function() local r = t:{op}('x', 'y') return r end) \
             return tostring(e)"
        );
        let want: String = reference.load(&code).set_name("=ref").eval().unwrap();
        let have = h.engine.scripts[&OBJ].eval(&code).unwrap();
        // The position prefix names each chunk differently; the rest must match.
        let tail =
            |s: &str| s.split_once(": ").map(|(_, t)| t.to_owned()).unwrap_or_else(|| s.to_owned());
        assert_eq!(tail(&have), tail(&want), "{op}");
        assert!(want.contains("on bad self"), "{op}: {want}");
    }
}
