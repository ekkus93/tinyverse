"""The example scripts and the Lua reference, read from the repository at
start-up.

The scripter is an example that runs from a checkout, like the greeter, so it
reads the same files the server and the docs use instead of keeping copies:

* the example scripts: `scripts/lua/*.lua` (the server compiles the same files
  into its `EXAMPLE_SCRIPTS`; the file name without `.lua` is the name);
* the Lua reference: section 13 of `docs/AGENT_API.md`.

Scripts that work in pairs (a button that opens a door, for `--no-llm`) are
the scripter's own and live next to this file, in `lua/`.

Both are found relative to this file (`agents/scripter/scripter/` is three
levels below the repository root), or where `--scripts-dir` / `--reference`
or `SCRIPTER_SCRIPTS_DIR` / `SCRIPTER_REFERENCE` say.
"""

from __future__ import annotations

import os
import re
from dataclasses import dataclass, field
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
DEFAULT_SCRIPTS_DIR = REPO / "scripts" / "lua"
DEFAULT_REFERENCE = REPO / "docs" / "AGENT_API.md"
#: The scripter's own scripts: a door that opens on a message, and the button
#: that sends it (with {{DOOR_ID}} to fill in).
PAIR_DIR = Path(__file__).resolve().parent / "lua"

#: Words that pick an example in --no-llm mode, and how to use the result.
EXAMPLES: dict[str, tuple[tuple[str, ...], str]] = {
    "door": (("door", "gate"), "touch it and it slides open, then closes by itself after five seconds"),
    "lamp": (("lamp", "light"), "touch it to switch it on and off"),
    "campfire": (("campfire", "fire", "bonfire"), "it greets people by name when they come near"),
    "clock": (("clock",), "it shows how long the world has been running, above itself"),
    "counter": (("counter", "button", "count"), "touch it and it counts the presses and shows the count"),
}


class LibraryError(Exception):
    """The example scripts or the reference cannot be found."""


@dataclass
class Library:
    examples: dict[str, str]
    reference: str
    #: "door_on_message", "button_opens"
    pairs: dict[str, str] = field(default_factory=dict)

    def button_for(self, door_id: str) -> str:
        """The button script, sending "open" to the object with `door_id`."""
        if not door_id.isdigit():
            raise ValueError("an object id is a whole number")
        return self.pairs["button_opens"].replace("{{DOOR_ID}}", door_id)

    def example_for(self, text: str) -> str | None:
        """The example a request asks for ("make this a door" -> "door"), or
        None. A word after "a"/"an"/"into" wins over others, so "make the lamp
        a door" means the door script."""
        lowered = text.lower()
        found: list[tuple[bool, int, str]] = []
        for name, (words, _) in EXAMPLES.items():
            if name not in self.examples:
                continue
            for w in words:
                for m in re.finditer(r"(?<![\w])" + re.escape(w) + r"s?(?![\w])", lowered):
                    after_article = re.search(r"\b(?:a|an|into|like)\s+$", lowered[:m.start()]) is not None
                    found.append((after_article, m.start(), name))
        if not found:
            return None
        # Prefer "a door"; among equals, the last mentioned.
        return max(found)[2]

    @staticmethod
    def usage(name: str) -> str:
        return EXAMPLES.get(name, ((), "it runs"))[1]


def load_examples(directory: Path) -> dict[str, str]:
    if not directory.is_dir():
        raise LibraryError(f"no example scripts at {directory} (use --scripts-dir or SCRIPTER_SCRIPTS_DIR)")
    out = {p.stem: p.read_text(encoding="utf-8") for p in sorted(directory.glob("*.lua"))}
    if not out:
        raise LibraryError(f"no .lua files in {directory}")
    return out


def extract_lua_reference(markdown: str) -> str:
    """Section 13 ("Object scripts: the Lua API") of AGENT_API.md, up to the
    next top-level section."""
    m = re.search(r"^## 13\. .*?$", markdown, re.M)
    if m is None:
        m = re.search(r"^## .*Lua API.*$", markdown, re.M)
    if m is None:
        raise LibraryError("the Lua reference section was not found in the API document")
    rest = markdown[m.start():]
    end = re.search(r"^## (?!13\.)", rest[3:], re.M)
    return (rest[: end.start() + 3] if end else rest).strip()


def load(scripts_dir: str | None = None, reference: str | None = None) -> Library:
    sdir = Path(scripts_dir or os.environ.get("SCRIPTER_SCRIPTS_DIR") or DEFAULT_SCRIPTS_DIR)
    ref = Path(reference or os.environ.get("SCRIPTER_REFERENCE") or DEFAULT_REFERENCE)
    examples = load_examples(sdir)
    if not ref.is_file():
        raise LibraryError(f"no Lua reference at {ref} (use --reference or SCRIPTER_REFERENCE)")
    pairs = {p.stem: p.read_text(encoding="utf-8") for p in sorted(PAIR_DIR.glob("*.lua"))}
    return Library(examples=examples, reference=extract_lua_reference(ref.read_text(encoding="utf-8")), pairs=pairs)
