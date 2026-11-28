//! Checks on a script's source that the compiler does not make.
//!
//! Scripts may not declare to-be-closed variables (`local x <close> = v`).
//! When the instruction budget runs out, the error is raised from inside
//! the instruction hook, and mlua's error path there closes the pending
//! to-be-closed variables of the running function while Lua still has hooks
//! switched off: a `__close` method that loops would then never be stopped.

/// The line of the first `<close>` attribute in `source`, outside strings
/// and comments, if there is one.
pub(crate) fn close_attribute(source: &str) -> Option<u32> {
    let bytes = source.as_bytes();
    let mut lexer = Lexer { bytes, at: 0, line: 1 };
    while lexer.at < bytes.len() {
        let c = bytes[lexer.at];
        match c {
            b'\n' => {
                lexer.line += 1;
                lexer.at += 1;
            }
            b'-' if lexer.peek(1) == Some(b'-') => {
                lexer.at += 2;
                lexer.comment();
            }
            b'"' | b'\'' => lexer.quoted(c),
            b'[' if lexer.long_bracket_level().is_some() => lexer.long_bracket(),
            b'<' => {
                let line = lexer.line;
                lexer.at += 1;
                let save = (lexer.at, lexer.line);
                lexer.blank();
                if lexer.word() == Some("close") {
                    lexer.blank();
                    if lexer.peek(0) == Some(b'>') {
                        return Some(line);
                    }
                }
                (lexer.at, lexer.line) = save;
            }
            _ => lexer.at += 1,
        }
    }
    None
}

struct Lexer<'a> {
    bytes: &'a [u8],
    at: usize,
    line: u32,
}

impl Lexer<'_> {
    fn peek(&self, ahead: usize) -> Option<u8> {
        self.bytes.get(self.at + ahead).copied()
    }

    /// Skips white space and comments.
    fn blank(&mut self) {
        loop {
            match self.peek(0) {
                Some(b'\n') => {
                    self.line += 1;
                    self.at += 1;
                }
                Some(b' ' | b'\t' | b'\r' | 0x0b | 0x0c) => self.at += 1,
                Some(b'-') if self.peek(1) == Some(b'-') => {
                    self.at += 2;
                    self.comment();
                }
                _ => return,
            }
        }
    }

    /// An identifier, if one starts here.
    fn word(&mut self) -> Option<&str> {
        let start = self.at;
        while self.peek(0).is_some_and(|c| c.is_ascii_alphanumeric() || c == b'_') {
            self.at += 1;
        }
        std::str::from_utf8(&self.bytes[start..self.at]).ok().filter(|w| !w.is_empty())
    }

    /// After `--`: a long comment or the rest of the line.
    fn comment(&mut self) {
        if self.peek(0) == Some(b'[') && self.long_bracket_level().is_some() {
            self.long_bracket();
            return;
        }
        while let Some(c) = self.peek(0) {
            if c == b'\n' {
                return;
            }
            self.at += 1;
        }
    }

    /// At `[`: the level of a long bracket (`[[` is 0, `[==[` is 2).
    fn long_bracket_level(&self) -> Option<usize> {
        let mut level = 0;
        while self.peek(1 + level) == Some(b'=') {
            level += 1;
        }
        (self.peek(1 + level) == Some(b'[')).then_some(level)
    }

    /// Skips a long string or comment starting at its `[`.
    fn long_bracket(&mut self) {
        let Some(level) = self.long_bracket_level() else { return };
        self.at += level + 2;
        while let Some(c) = self.peek(0) {
            if c == b'\n' {
                self.line += 1;
            } else if c == b']' {
                let mut equals = 0;
                while self.peek(1 + equals) == Some(b'=') {
                    equals += 1;
                }
                if equals == level && self.peek(1 + equals) == Some(b']') {
                    self.at += level + 2;
                    return;
                }
            }
            self.at += 1;
        }
    }

    /// Skips a quoted string.
    fn quoted(&mut self, quote: u8) {
        self.at += 1;
        while let Some(c) = self.peek(0) {
            self.at += 1;
            match c {
                b'\\' => {
                    if self.peek(0) == Some(b'\n') {
                        self.line += 1;
                    }
                    self.at += 1;
                }
                b'\n' => {
                    self.line += 1;
                    return;
                }
                c if c == quote => return,
                _ => {}
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::close_attribute;

    #[test]
    fn finds_close_attributes() {
        assert_eq!(close_attribute("local x <close> = y"), Some(1));
        assert_eq!(close_attribute("\n\nlocal x < close\n> = y"), Some(3));
        assert_eq!(close_attribute("local x <--[[c]] close --x\n > = y"), Some(1));
    }

    #[test]
    fn ignores_strings_comments_and_const() {
        assert_eq!(close_attribute("local x <const> = 1"), None);
        assert_eq!(close_attribute("say('<close>') say(\"<close>\")"), None);
        assert_eq!(close_attribute("-- <close>\n--[==[ <close> ]==] x = [[<close>]]"), None);
        assert_eq!(close_attribute("x = 'it\\'s <close>'"), None);
        assert_eq!(close_attribute("if a < b then end"), None);
    }
}
