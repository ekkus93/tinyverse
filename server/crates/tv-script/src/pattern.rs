//! Lua's pattern matching (`string.find`, `match`, `gmatch`, `gsub`),
//! ported from Lua 5.4's `lstrlib.c` so that it counts its work against the
//! instruction budget.
//!
//! The C version runs without ever returning to the interpreter, so the
//! instruction hook cannot stop it, and a pattern such as `".-.-.-.-x"` on a
//! long string backtracks for minutes. This port behaves the same but
//! charges one instruction per matching step.

use std::cell::Cell;

use mlua::{Function, Lua, LuaString, MultiValue, Table, Value as LuaValue};

use crate::errors;
use crate::shared::Shared;

const MAX_CAPTURES: usize = 32;
const MAX_MATCH_DEPTH: u32 = 200;
const CAP_UNFINISHED: isize = -1;
const CAP_POSITION: isize = -2;
const SPECIALS: &[u8] = b"^$*+?.([%-";
/// Matching steps between two charges against the budget.
const CHARGE_EVERY: u64 = 256;
/// Pattern bytes scanned per charged step.
const PATTERN_BYTES_PER_STEP: u64 = 16;

pub(crate) enum MatchError {
    /// A mistake in the pattern or the arguments: a Lua error at the
    /// caller's line.
    Pattern(String),
    /// The budget ran out or memory did: passed on as it is.
    Abort(mlua::Error),
}

impl From<mlua::Error> for MatchError {
    fn from(error: mlua::Error) -> Self {
        MatchError::Abort(error)
    }
}

type MResult<T> = Result<T, MatchError>;

fn bad(message: impl Into<String>) -> MatchError {
    MatchError::Pattern(message.into())
}

#[derive(Clone, Copy)]
struct Capture {
    init: usize,
    len: isize,
}

enum Cap {
    Text(usize, usize),
    Position(usize),
}

struct Matcher<'a> {
    src: &'a [u8],
    pat: &'a [u8],
    level: usize,
    capture: [Capture; MAX_CAPTURES],
    depth: u32,
    steps: u64,
    /// Work done by `&self` helpers (scanning a pattern class), folded into
    /// `steps` by the next `step`.
    extra: Cell<u64>,
    lua: &'a Lua,
    shared: &'a Shared,
}

fn class_matches(c: u8, class: u8) -> bool {
    let res = match class.to_ascii_lowercase() {
        b'a' => c.is_ascii_alphabetic(),
        b'c' => c.is_ascii_control(),
        b'd' => c.is_ascii_digit(),
        b'g' => c.is_ascii_graphic(),
        b'l' => c.is_ascii_lowercase(),
        b'p' => c.is_ascii_punctuation(),
        b's' => matches!(c, b' ' | b'\t'..=b'\r'),
        b'u' => c.is_ascii_uppercase(),
        b'w' => c.is_ascii_alphanumeric(),
        b'x' => c.is_ascii_hexdigit(),
        b'z' => c == 0,
        _ => return class == c,
    };
    if class.is_ascii_uppercase() { !res } else { res }
}

impl<'a> Matcher<'a> {
    fn new(lua: &'a Lua, shared: &'a Shared, src: &'a [u8], pat: &'a [u8]) -> Self {
        Matcher {
            src,
            pat,
            level: 0,
            capture: [Capture { init: 0, len: 0 }; MAX_CAPTURES],
            depth: MAX_MATCH_DEPTH,
            steps: 0,
            extra: Cell::new(0),
            lua,
            shared,
        }
    }

    fn reset(&mut self) {
        self.level = 0;
        self.depth = MAX_MATCH_DEPTH;
    }

    /// The pattern byte at `i`, or 0 past its end (as in C).
    fn p(&self, i: usize) -> u8 {
        self.pat.get(i).copied().unwrap_or(0)
    }

    /// The subject byte at `i`, or 0 past its end (as in C).
    fn s(&self, i: usize) -> u8 {
        self.src.get(i).copied().unwrap_or(0)
    }

    fn step(&mut self) -> MResult<()> {
        self.steps += 1 + self.extra.take();
        if self.steps >= CHARGE_EVERY {
            let whole = self.steps - self.steps % CHARGE_EVERY;
            self.steps -= whole;
            self.shared.budget.charge(self.lua, whole)?;
        }
        Ok(())
    }

    /// Charges `n` more steps of work done outside the matching loop.
    fn add_cost(&mut self, n: u64) -> MResult<()> {
        self.steps = self.steps.saturating_add(n);
        self.step()
    }

    /// Notes the pattern bytes a helper scanned: a long `[...]` class costs
    /// its length every time it is looked at, so the charge tracks it.
    fn scanned(&self, bytes: usize) {
        self.extra.set(self.extra.get().saturating_add(bytes as u64 / PATTERN_BYTES_PER_STEP));
    }

    /// Charges the steps not charged yet.
    fn settle(&mut self) -> MResult<()> {
        let rest = self.steps.saturating_add(self.extra.take());
        self.steps = 0;
        self.shared.budget.charge(self.lua, rest.saturating_add(1))?;
        Ok(())
    }

    fn class_end(&self, mut p: usize) -> MResult<usize> {
        let start = p;
        let end = self.pat.len();
        let c = self.p(p);
        p += 1;
        match c {
            b'%' => {
                if p >= end {
                    return Err(bad("malformed pattern (ends with '%')"));
                }
                Ok(p + 1)
            }
            b'[' => {
                if self.p(p) == b'^' {
                    p += 1;
                }
                loop {
                    if p >= end {
                        return Err(bad("malformed pattern (missing ']')"));
                    }
                    let cc = self.p(p);
                    p += 1;
                    if cc == b'%' && p < end {
                        p += 1;
                    }
                    if self.p(p) == b']' {
                        break;
                    }
                }
                self.scanned(p - start);
                Ok(p + 1)
            }
            _ => Ok(p),
        }
    }

    /// `p` points at the `[`, `ec` at the closing `]`.
    fn bracket_class(&self, c: u8, mut p: usize, ec: usize) -> bool {
        let mut sig = true;
        let start = p;
        if self.p(p + 1) == b'^' {
            sig = false;
            p += 1;
        }
        loop {
            p += 1;
            if p >= ec {
                break;
            }
            if self.p(p) == b'%' {
                p += 1;
                if class_matches(c, self.p(p)) {
                    self.scanned(p - start);
                    return sig;
                }
            } else if self.p(p + 1) == b'-' && p + 2 < ec {
                p += 2;
                if self.p(p - 2) <= c && c <= self.p(p) {
                    self.scanned(p - start);
                    return sig;
                }
            } else if self.p(p) == c {
                self.scanned(p - start);
                return sig;
            }
        }
        self.scanned(p - start);
        !sig
    }

    fn single_match(&self, s: usize, p: usize, ep: usize) -> bool {
        if s >= self.src.len() {
            return false;
        }
        let c = self.src[s];
        match self.p(p) {
            b'.' => true,
            b'%' => class_matches(c, self.p(p + 1)),
            b'[' => self.bracket_class(c, p, ep - 1),
            other => other == c,
        }
    }

    fn match_balance(&mut self, s: usize, p: usize) -> MResult<Option<usize>> {
        if p + 1 >= self.pat.len() {
            return Err(bad("malformed pattern (missing arguments to '%b')"));
        }
        if s >= self.src.len() || self.src[s] != self.p(p) {
            return Ok(None);
        }
        let (open, close) = (self.p(p), self.p(p + 1));
        let mut depth = 1;
        let mut s = s + 1;
        while s < self.src.len() {
            self.step()?;
            let c = self.src[s];
            if c == close {
                depth -= 1;
                if depth == 0 {
                    return Ok(Some(s + 1));
                }
            } else if c == open {
                depth += 1;
            }
            s += 1;
        }
        Ok(None)
    }

    fn max_expand(&mut self, s: usize, p: usize, ep: usize) -> MResult<Option<usize>> {
        let mut i = 0;
        while self.single_match(s + i, p, ep) {
            self.step()?;
            i += 1;
        }
        loop {
            if let Some(res) = self.do_match(s + i, ep + 1)? {
                return Ok(Some(res));
            }
            if i == 0 {
                return Ok(None);
            }
            i -= 1;
        }
    }

    fn min_expand(&mut self, mut s: usize, p: usize, ep: usize) -> MResult<Option<usize>> {
        loop {
            if let Some(res) = self.do_match(s, ep + 1)? {
                return Ok(Some(res));
            }
            if self.single_match(s, p, ep) {
                self.step()?;
                s += 1;
            } else {
                return Ok(None);
            }
        }
    }

    fn start_capture(&mut self, s: usize, p: usize, what: isize) -> MResult<Option<usize>> {
        if self.level >= MAX_CAPTURES {
            return Err(bad("too many captures"));
        }
        self.capture[self.level] = Capture { init: s, len: what };
        self.level += 1;
        let res = self.do_match(s, p)?;
        if res.is_none() {
            self.level -= 1;
        }
        Ok(res)
    }

    fn end_capture(&mut self, s: usize, p: usize) -> MResult<Option<usize>> {
        let Some(l) = (0..self.level).rev().find(|&l| self.capture[l].len == CAP_UNFINISHED) else {
            return Err(bad("invalid pattern capture"));
        };
        self.capture[l].len = (s - self.capture[l].init) as isize;
        let res = self.do_match(s, p)?;
        if res.is_none() {
            self.capture[l].len = CAP_UNFINISHED;
        }
        Ok(res)
    }

    fn check_capture(&self, digit: u8) -> MResult<usize> {
        let l = i32::from(digit) - i32::from(b'1');
        if l < 0 || l as usize >= self.level || self.capture[l as usize].len == CAP_UNFINISHED {
            return Err(bad(format!("invalid capture index %{}", l + 1)));
        }
        Ok(l as usize)
    }

    fn match_capture(&mut self, s: usize, digit: u8) -> MResult<Option<usize>> {
        let l = self.check_capture(digit)?;
        let Capture { init, len } = self.capture[l];
        if len < 0 {
            return Ok(None);
        }
        let len = len as usize;
        self.steps += len as u64 / 16;
        if self.src.len() - s >= len && self.src[init..init + len] == self.src[s..s + len] {
            Ok(Some(s + len))
        } else {
            Ok(None)
        }
    }

    fn do_match(&mut self, mut s: usize, mut p: usize) -> MResult<Option<usize>> {
        if self.depth == 0 {
            return Err(bad("pattern too complex"));
        }
        self.depth -= 1;
        self.step()?;
        let end = self.pat.len();
        let result = loop {
            if p == end {
                break Some(s);
            }
            match self.p(p) {
                b'(' => {
                    break if self.p(p + 1) == b')' {
                        self.start_capture(s, p + 2, CAP_POSITION)?
                    } else {
                        self.start_capture(s, p + 1, CAP_UNFINISHED)?
                    };
                }
                b')' => break self.end_capture(s, p + 1)?,
                b'$' if p + 1 == end => {
                    break (s == self.src.len()).then_some(s);
                }
                b'%' if self.p(p + 1) == b'b' => match self.match_balance(s, p + 2)? {
                    Some(next) => {
                        s = next;
                        p += 4;
                    }
                    None => break None,
                },
                b'%' if self.p(p + 1) == b'f' => {
                    p += 2;
                    if self.p(p) != b'[' {
                        return Err(bad("missing '[' after '%f' in pattern"));
                    }
                    let ep = self.class_end(p)?;
                    let previous = if s == 0 { 0 } else { self.s(s - 1) };
                    let current = self.s(s);
                    if !self.bracket_class(previous, p, ep - 1)
                        && self.bracket_class(current, p, ep - 1)
                    {
                        p = ep;
                    } else {
                        break None;
                    }
                }
                b'%' if self.p(p + 1).is_ascii_digit() => {
                    match self.match_capture(s, self.p(p + 1))? {
                        Some(next) => {
                            s = next;
                            p += 2;
                        }
                        None => break None,
                    }
                }
                _ => {
                    let ep = self.class_end(p)?;
                    let suffix = self.p(ep);
                    if !self.single_match(s, p, ep) {
                        if matches!(suffix, b'*' | b'?' | b'-') {
                            p = ep + 1;
                            continue;
                        }
                        break None;
                    }
                    match suffix {
                        b'?' => {
                            if let Some(res) = self.do_match(s + 1, ep + 1)? {
                                break Some(res);
                            }
                            p = ep + 1;
                        }
                        b'+' => break self.max_expand(s + 1, p, ep)?,
                        b'*' => break self.max_expand(s, p, ep)?,
                        b'-' => break self.min_expand(s, p, ep)?,
                        _ => {
                            s += 1;
                            p = ep;
                        }
                    }
                }
            }
        };
        self.depth += 1;
        Ok(result)
    }

    fn one_capture(&self, i: usize, s: usize, e: usize) -> MResult<Cap> {
        if i >= self.level {
            if i != 0 {
                return Err(bad(format!("invalid capture index %{}", i + 1)));
            }
            return Ok(Cap::Text(s, e));
        }
        let Capture { init, len } = self.capture[i];
        match len {
            CAP_UNFINISHED => Err(bad("unfinished capture")),
            CAP_POSITION => Ok(Cap::Position(init + 1)),
            len => Ok(Cap::Text(init, init + len as usize)),
        }
    }

    fn cap_value(&self, cap: Cap) -> MResult<LuaValue> {
        Ok(match cap {
            Cap::Text(a, b) => LuaValue::String(self.lua.create_string(&self.src[a..b])?),
            Cap::Position(at) => LuaValue::Integer(at as i64),
        })
    }

    /// The captures of the last match, or the whole match if it had none
    /// (and `whole` is given).
    fn captures(&self, whole: Option<(usize, usize)>) -> MResult<Vec<LuaValue>> {
        let count = if self.level == 0 && whole.is_some() { 1 } else { self.level };
        let (s, e) = whole.unwrap_or((0, 0));
        (0..count).map(|i| self.cap_value(self.one_capture(i, s, e)?)).collect()
    }
}

/// `posrelatI`: a 1-based start position, clipped.
fn start_index(init: i64, len: usize) -> usize {
    if init > 0 {
        init as usize
    } else if init == 0 || init.unsigned_abs() as usize > len {
        1
    } else {
        len - init.unsigned_abs() as usize + 1
    }
}

/// The arguments the four functions share.
struct Args {
    subject: LuaString,
    pattern: LuaString,
}

fn type_of(args: &MultiValue, i: usize) -> &'static str {
    args.get(i).map(|v| v.type_name()).unwrap_or("no value")
}

fn string_arg(lua: &Lua, args: &MultiValue, i: usize, name: &str) -> MResult<LuaString> {
    let value = args.get(i).cloned().unwrap_or(LuaValue::Nil);
    match value {
        LuaValue::String(s) => Ok(s),
        v @ (LuaValue::Integer(_) | LuaValue::Number(_)) => {
            lua.coerce_string(v)?.ok_or_else(|| bad("string expected"))
        }
        _ => Err(bad(format!(
            "bad argument #{} to '{name}' (string expected, got {})",
            i + 1,
            type_of(args, i)
        ))),
    }
}

/// `luaL_optinteger`: a number (or numeric string) with an integer value.
fn int_arg(lua: &Lua, args: &MultiValue, i: usize, name: &str, default: i64) -> MResult<i64> {
    match args.get(i).cloned().unwrap_or(LuaValue::Nil) {
        LuaValue::Nil => Ok(default),
        LuaValue::Integer(n) => Ok(n),
        value => match lua.coerce_integer(value.clone())? {
            Some(n) => Ok(n),
            // As `interror` in `lauxlib.c`: a number that is not integral
            // (a fraction, out of range, NaN) is told apart from a non-number.
            None if lua.coerce_number(value)?.is_some() => Err(bad(format!(
                "bad argument #{} to '{name}' (number has no integer representation)",
                i + 1
            ))),
            None => Err(bad(format!(
                "bad argument #{} to '{name}' (number expected, got {})",
                i + 1,
                type_of(args, i)
            ))),
        },
    }
}

fn subject_and_pattern(lua: &Lua, args: &MultiValue, name: &str) -> MResult<Args> {
    Ok(Args { subject: string_arg(lua, args, 0, name)?, pattern: string_arg(lua, args, 1, name)? })
}

/// Plain substring search, charging the bytes it compares.
fn plain_find(lua: &Lua, shared: &Shared, hay: &[u8], needle: &[u8]) -> MResult<Option<usize>> {
    if needle.is_empty() {
        return Ok(Some(0));
    }
    if needle.len() > hay.len() {
        return Ok(None);
    }
    let mut work: u64 = 0;
    let first = needle[0];
    for i in 0..=hay.len() - needle.len() {
        work += 1;
        if hay[i] == first {
            work += needle.len() as u64;
            if &hay[i..i + needle.len()] == needle {
                shared.budget.charge(lua, work / 16 + 1)?;
                return Ok(Some(i));
            }
        }
        if work >= 1 << 14 {
            shared.budget.charge(lua, work / 16)?;
            work = 0;
        }
    }
    shared.budget.charge(lua, work / 16 + 1)?;
    Ok(None)
}

/// `string.find` (`find` true) and `string.match`.
pub(crate) fn find(
    lua: &Lua,
    shared: &Shared,
    args: &MultiValue,
    find: bool,
) -> MResult<MultiValue> {
    let name = if find { "find" } else { "match" };
    let Args { subject, pattern } = subject_and_pattern(lua, args, name)?;
    let (src, pat) = (subject.as_bytes(), pattern.as_bytes());
    let init = start_index(int_arg(lua, args, 2, name, 1)?, src.len()) - 1;
    if init > src.len() {
        return Ok(MultiValue::from_vec(vec![LuaValue::Nil]));
    }
    let plain = args.get(3).is_some_and(|v| !matches!(v, LuaValue::Nil | LuaValue::Boolean(false)));
    if find && (plain || !pat.iter().any(|b| SPECIALS.contains(b))) {
        return Ok(MultiValue::from_vec(match plain_find(lua, shared, &src[init..], &pat)? {
            Some(at) => vec![
                LuaValue::Integer((init + at + 1) as i64),
                LuaValue::Integer((init + at + pat.len()) as i64),
            ],
            None => vec![LuaValue::Nil],
        }));
    }
    let (anchor, pat) = match pat.first() {
        Some(b'^') => (true, &pat[1..]),
        _ => (false, &pat[..]),
    };
    let mut m = Matcher::new(lua, shared, &src, pat);
    let mut s1 = init;
    loop {
        m.reset();
        if let Some(end) = m.do_match(s1, 0)? {
            m.settle()?;
            let mut out = Vec::new();
            if find {
                out.push(LuaValue::Integer((s1 + 1) as i64));
                out.push(LuaValue::Integer(end as i64));
                out.extend(m.captures(None)?);
            } else {
                out.extend(m.captures(Some((s1, end)))?);
            }
            return Ok(MultiValue::from_vec(out));
        }
        s1 += 1;
        if s1 > src.len() || anchor {
            break;
        }
    }
    m.settle()?;
    Ok(MultiValue::from_vec(vec![LuaValue::Nil]))
}

/// The start of `string.gmatch`: checks the arguments and returns the
/// subject, the pattern and the 0-based start.
pub(crate) fn gmatch_start(lua: &Lua, args: &MultiValue) -> MResult<MultiValue> {
    let Args { subject, pattern } = subject_and_pattern(lua, args, "gmatch")?;
    let len = subject.as_bytes().len();
    let mut init = start_index(int_arg(lua, args, 2, "gmatch", 1)?, len) - 1;
    if init > len {
        init = len + 1;
    }
    Ok(MultiValue::from_vec(vec![
        LuaValue::String(subject),
        LuaValue::String(pattern),
        LuaValue::Integer(init as i64),
    ]))
}

/// One step of a `string.gmatch` iterator: from 0-based `pos`, with the end
/// of the last match `last` (-1 for none). Returns the new `pos` and `last`
/// and then the captures, or only `pos` and `last` when there is no more.
pub(crate) fn gmatch_step(lua: &Lua, shared: &Shared, args: &MultiValue) -> MResult<MultiValue> {
    let subject = string_arg(lua, args, 0, "gmatch")?;
    let pattern = string_arg(lua, args, 1, "gmatch")?;
    let pos = int_arg(lua, args, 2, "gmatch", 0)?.max(0) as usize;
    let last = int_arg(lua, args, 3, "gmatch", -1)?;
    let (src, pat) = (subject.as_bytes(), pattern.as_bytes());
    let mut m = Matcher::new(lua, shared, &src, &pat);
    let mut s = pos;
    while s <= src.len() {
        m.reset();
        if let Some(e) = m.do_match(s, 0)?
            && e as i64 != last
        {
            m.settle()?;
            let mut out = vec![LuaValue::Integer(e as i64), LuaValue::Integer(e as i64)];
            out.extend(m.captures(Some((s, e)))?);
            return Ok(MultiValue::from_vec(out));
        }
        s += 1;
    }
    m.settle()?;
    Ok(MultiValue::from_vec(vec![LuaValue::Integer(src.len() as i64 + 1), LuaValue::Integer(last)]))
}

enum Repl {
    Text(Vec<u8>),
    Table(Table),
    Function(Function),
}

/// What `string.gsub` gives back: the result, or an error raised by the
/// replacement function, which is passed on unchanged.
pub(crate) enum GsubResult {
    Done(MultiValue),
    Raised(String),
}

/// `string.gsub`. `max_bytes` bounds the result, which is built outside
/// the Lua state's memory.
pub(crate) fn gsub(
    lua: &Lua,
    shared: &Shared,
    args: &MultiValue,
    max_bytes: usize,
) -> MResult<GsubResult> {
    let Args { subject, pattern } = subject_and_pattern(lua, args, "gsub")?;
    let (src, pat) = (subject.as_bytes(), pattern.as_bytes());
    // The count is checked before the replacement's type, as in `str_gsub`.
    let max_n = int_arg(lua, args, 3, "gsub", src.len() as i64 + 1)?;
    let repl = match args.get(2).cloned().unwrap_or(LuaValue::Nil) {
        LuaValue::String(s) => Repl::Text(s.as_bytes().to_vec()),
        v @ (LuaValue::Integer(_) | LuaValue::Number(_)) => {
            Repl::Text(lua.coerce_string(v)?.map(|s| s.as_bytes().to_vec()).unwrap_or_default())
        }
        LuaValue::Table(t) => Repl::Table(t),
        LuaValue::Function(f) => Repl::Function(f),
        _ => {
            return Err(bad(format!(
                "bad argument #3 to 'gsub' (string/function/table expected, got {})",
                type_of(args, 2)
            )));
        }
    };
    // Parsed once; a bad `%` is raised at the first match, as in C.
    let items = match &repl {
        Repl::Text(text) => parse_replacement(text),
        _ => Vec::new(),
    };
    let (anchor, pat) = match pat.first() {
        Some(b'^') => (true, &pat[1..]),
        _ => (false, &pat[..]),
    };
    let mut m = Matcher::new(lua, shared, &src, pat);
    let mut out: Vec<u8> = Vec::new();
    let mut s = 0;
    let mut last: Option<usize> = None;
    let mut n: i64 = 0;
    let mut changed = false;
    let grow = |out: &mut Vec<u8>, bytes: &[u8]| -> MResult<()> {
        if out.len() + bytes.len() > max_bytes {
            return Err(MatchError::Abort(mlua::Error::MemoryError(
                "not enough memory".to_owned(),
            )));
        }
        out.extend_from_slice(bytes);
        Ok(())
    };
    while n < max_n {
        m.reset();
        let matched = m.do_match(s, 0)?;
        match matched {
            Some(e) if Some(e) != last => {
                n += 1;
                let whole = &src[s..e];
                let replacement: Option<Vec<u8>> = match &repl {
                    Repl::Text(text) => {
                        // The work is one item at a time, not the text's bytes.
                        m.add_cost(items.len() as u64 / 4)?;
                        let mut buf = Vec::new();
                        for item in &items {
                            match *item {
                                ReplItem::Invalid => {
                                    return Err(bad("invalid use of '%' in replacement string"));
                                }
                                ReplItem::Literal(a, b) => buf.extend_from_slice(&text[a..b]),
                                ReplItem::Whole => buf.extend_from_slice(whole),
                                ReplItem::Capture(i) => match m.one_capture(i, s, e)? {
                                    Cap::Text(a, b) => buf.extend_from_slice(&src[a..b]),
                                    Cap::Position(at) => {
                                        buf.extend_from_slice(at.to_string().as_bytes())
                                    }
                                },
                            }
                            if buf.len() > max_bytes {
                                return Err(MatchError::Abort(mlua::Error::MemoryError(
                                    "not enough memory".to_owned(),
                                )));
                            }
                        }
                        Some(buf)
                    }
                    Repl::Table(t) => {
                        let key = m.cap_value(m.one_capture(0, s, e)?)?;
                        let value: LuaValue = match t.get(key) {
                            Ok(v) => v,
                            Err(error) => return pass_on(shared, error),
                        };
                        replacement_bytes(lua, value)?
                    }
                    Repl::Function(f) => {
                        let captures = m.captures(Some((s, e)))?;
                        let value: LuaValue = match f.call(MultiValue::from_vec(captures)) {
                            Ok(v) => v,
                            Err(error) => return pass_on(shared, error),
                        };
                        replacement_bytes(lua, value)?
                    }
                };
                match replacement {
                    Some(bytes) => {
                        changed = true;
                        grow(&mut out, &bytes)?;
                    }
                    None => grow(&mut out, whole)?,
                }
                s = e;
                last = Some(e);
            }
            _ if s < src.len() => {
                grow(&mut out, &src[s..s + 1])?;
                s += 1;
            }
            _ => break,
        }
        if anchor {
            break;
        }
    }
    m.steps += out.len() as u64 / 8;
    m.settle()?;
    let result = if changed {
        grow(&mut out, &src[s..])?;
        LuaValue::String(lua.create_string(&out)?)
    } else {
        LuaValue::String(subject.clone())
    };
    Ok(GsubResult::Done(MultiValue::from_vec(vec![result, LuaValue::Integer(n)])))
}

/// One piece of a `gsub` replacement string.
#[derive(Clone, Copy)]
enum ReplItem {
    /// A run of plain text, as a range of the replacement.
    Literal(usize, usize),
    /// `%0`.
    Whole,
    /// `%1`..`%9`, 0-based.
    Capture(usize),
    /// A bad `%`: raised when reached, after the items before it.
    Invalid,
}

/// Splits a replacement string into items, once per `gsub` call.
fn parse_replacement(text: &[u8]) -> Vec<ReplItem> {
    let mut items = Vec::new();
    let mut run = 0;
    let mut i = 0;
    while i < text.len() {
        if text[i] != b'%' {
            i += 1;
            continue;
        }
        if run < i {
            items.push(ReplItem::Literal(run, i));
        }
        let d = text.get(i + 1).copied().unwrap_or(0);
        i += 2;
        match d {
            b'%' => items.push(ReplItem::Literal(i - 1, i)),
            b'0' => items.push(ReplItem::Whole),
            b'1'..=b'9' => items.push(ReplItem::Capture(usize::from(d - b'1'))),
            _ => {
                items.push(ReplItem::Invalid);
                return items;
            }
        }
        run = i;
    }
    if run < text.len() {
        items.push(ReplItem::Literal(run, text.len()));
    }
    items
}

/// An error from Lua code that `gsub` called: aborts pass on as they are,
/// other errors are raised again unchanged at the script's level.
fn pass_on(shared: &Shared, error: mlua::Error) -> MResult<GsubResult> {
    if shared.budget.aborted() || errors::is_memory(&error) {
        return Err(MatchError::Abort(error));
    }
    Ok(GsubResult::Raised(errors::passthrough(&error)))
}

/// `nil` and `false` keep the original text; strings and numbers replace it.
fn replacement_bytes(lua: &Lua, value: LuaValue) -> MResult<Option<Vec<u8>>> {
    match value {
        LuaValue::Nil | LuaValue::Boolean(false) => Ok(None),
        LuaValue::String(s) => Ok(Some(s.as_bytes().to_vec())),
        v @ (LuaValue::Integer(_) | LuaValue::Number(_)) => {
            Ok(Some(lua.coerce_string(v)?.map(|s| s.as_bytes().to_vec()).unwrap_or_default()))
        }
        other => Err(bad(format!("invalid replacement value (a {})", other.type_name()))),
    }
}
