"""Prints the Lua script of one plaque: clicking the plaque reads it into local chat (SPEC 14).

    python3 plaque-script.py <plaques.tsv> <name>
"""
import sys

path, want = sys.argv[1], sys.argv[2]
for line in open(path, encoding="utf-8"):
    line = line.rstrip("\n")
    if not line or line.startswith("#"):
        continue
    name, title, maker, date, place, text, credit = line.split("\t")
    if name != want:
        continue
    heading = f"{title} — {maker}, {date}. {place}."
    for s in (heading, text, credit):
        if "]==]" in s:
            sys.exit(f"plaque {name}: the text holds ]==]")
    print(f"""-- The plaque for {title}: a click reads it into local chat.
local heading = [==[{heading}]==]
local text = [==[{text}]==]
local credit = [==[{credit}]==]

function on_touch(who)
  say(heading)
  say(text)
  timer("credit", 1.2) -- at most two chat lines a second
end

function on_timer(name)
  say(credit)
end""")
    sys.exit(0)
sys.exit(f"no plaque named {want}")
