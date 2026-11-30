"""Is a line a request to change something, or just talk (SPEC 17.2a)?

Anyone may talk to the scripter (a greeting, "what can you do?", "how does
this door work?") and gets a short answer; only a request to change something
is refused for a visitor.

This guess is not a security boundary. A line taken for talk is answered
without any tool that can change the world, and a line taken for a change
still goes through the permission check in code; so a wrong guess gives a
less useful answer, never a change nobody was allowed to make.
"""

from __future__ import annotations

import re

CHANGE = "change"
TALK = "talk"

#: Questions about how things work or what the scripter does.
QUESTION_RE = re.compile(
    r"\bhow (?:do|does|did|can|could|would|should|is|are) (?:i|we|you|one|it|this|that|the)\b"
    r"|\bwhat (?:can|could|do|does|did|is|are)\b|\bwho are you\b|\bwhat's\b"
    r"|\bexplain\b|\bdescribe\b|\btell me about\b",
    re.I)
#: Asking for a change: an imperative, "should", "I want ... to".
CHANGE_RE = re.compile(
    r"\b(?:make|turn|set|give|add|change|put|script|program|write|attach|remove|delete|clear|switch|"
    r"replace|fix|reset|install|code|update|edit|rewrite|undo)\b"
    r"|\bshould\b|\bi (?:want|need|would like|'d like)\b|\bcould you\b.*\b(?:it|this|the)\b",
    re.I)
#: "can you make ...": a polite request, not a question about abilities.
POLITE_RE = re.compile(r"\b(?:can|could|would|will) you (?:please )?(?:make|turn|set|give|add|change|put|"
                       r"script|program|write|attach|remove|delete|switch|replace|fix|reset)\b", re.I)
GREETING_RE = re.compile(r"^\W*(?:hi|hello|hey|hiya|howdy|yo|good (?:morning|afternoon|evening)|greetings|"
                         r"thanks|thank you|cheers|bye|goodbye)\b", re.I)


def strip_name(text: str, my_name: str) -> str:
    if not my_name:
        return text
    return re.sub(r"(?<![\w])@?" + re.escape(my_name) + r"(?![\w])[,:!]?", " ", text, flags=re.I).strip()


def classify(text: str, my_name: str = "") -> str:
    """CHANGE or TALK."""
    t = strip_name(text, my_name)
    if POLITE_RE.search(t):
        return CHANGE
    if QUESTION_RE.search(t):
        return TALK
    if CHANGE_RE.search(t):
        return CHANGE
    return TALK


def is_greeting(text: str, my_name: str = "") -> bool:
    return GREETING_RE.search(strip_name(text, my_name)) is not None


def is_object_question(text: str, my_name: str = "") -> bool:
    """"How does this door work?", "what does the lamp do?" """
    return re.search(r"\b(?:how (?:does|do|is)|what (?:does|do|is))\b.*\b(?:work|works|do|does|for|it|this|that)\b",
                     strip_name(text, my_name), re.I) is not None and not re.search(
        r"\bwhat (?:can|could) you\b|\bhow (?:do|can) (?:i|we)\b", text, re.I)
