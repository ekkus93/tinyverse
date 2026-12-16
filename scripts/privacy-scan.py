#!/usr/bin/env python3
"""Fail if a tracked file, or a commit message not yet pushed, holds personal details.

The repository is public. Test notes, tests and screenshots have leaked the
developer's own network and device details before, so this checks for the
kinds of string that give them away:

- a public IPv4 address that is not a documentation address and not one of the
  test addresses listed in scripts/privacy-allow.txt;
- a MAC address, or an interface name built from one (enx..., wlx...);
- a path in someone's home directory (/home/<name>/), other than the
  placeholder names tests use;
- any line of a private word list kept outside the repository, by default
  ~/.config/tinyverse/private-words.txt (or $TINYVERSE_PRIVATE_WORDS): the
  machine names, network names and address prefixes that must never appear.
  Keeping that list outside is what keeps the words themselves out of the repo.

Screenshots cannot be checked; pixelate addresses, paths and names in them.
"""

import ipaddress
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
IPV4 = re.compile(r"(?<![\w.])(\d{1,3}(?:\.\d{1,3}){3})(?![\w.]*\d)")
MAC = re.compile(r"(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}(?![0-9A-Fa-f:])")
MAC_IFACE = re.compile(r"\b(?:enx|wlx)([0-9a-f]{12})\b")
HOME = re.compile(r"/home/([A-Za-z_][\w.-]*)/")
# Placeholders that tests and docs use on purpose.
HOME_ALLOWED = {"user", "ada", "a"}
MAC_IFACE_ALLOWED = {"0200000000aa"}
DOC_NETS = [ipaddress.ip_network(n) for n in ("192.0.2.0/24", "198.51.100.0/24", "203.0.113.0/24")]


def load_lines(path):
    try:
        with open(path, encoding="utf-8") as f:
            return [l.strip() for l in f if l.strip() and not l.lstrip().startswith("#")]
    except FileNotFoundError:
        return None


def checker(allowed_ips, words):
    lowered = [w.lower() for w in words]

    def check(text):
        found = []
        for m in IPV4.finditer(text):
            try:
                ip = ipaddress.IPv4Address(m.group(1))
            except ValueError:
                continue
            if ip.is_global and not any(ip in n for n in DOC_NETS) and str(ip) not in allowed_ips:
                found.append(f"public address {ip}")
        for m in MAC.finditer(text):
            found.append(f"MAC address {m.group(0)}")
        for m in MAC_IFACE.finditer(text):
            if m.group(1) not in MAC_IFACE_ALLOWED:
                found.append(f"interface named after a MAC address {m.group(0)}")
        for m in HOME.finditer(text):
            if m.group(1) not in HOME_ALLOWED:
                found.append(f"home directory path {m.group(0)}")
        low = text.lower()
        for w, lw in zip(words, lowered):
            if lw in low:
                found.append(f"private word {w!r}")
        return found

    return check


def main():
    allowed_ips = set(load_lines(os.path.join(ROOT, "scripts", "privacy-allow.txt")) or [])
    words_path = os.environ.get("TINYVERSE_PRIVATE_WORDS") or os.path.expanduser(
        "~/.config/tinyverse/private-words.txt"
    )
    words = load_lines(words_path)
    if words is None:
        print(f"note: no private word list at {words_path}; checking patterns only")
        words = []
    check = checker(allowed_ips, words)
    problems = []

    files = subprocess.run(
        ["git", "-C", ROOT, "ls-files", "-z"], check=True, capture_output=True
    ).stdout.split(b"\0")
    for name in filter(None, files):
        path = os.path.join(ROOT, name.decode())
        try:
            data = open(path, "rb").read()
        except (FileNotFoundError, IsADirectoryError):
            continue
        if b"\0" in data[:8192]:
            continue  # binary
        for n, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            for what in check(line):
                problems.append(f"{name.decode()}:{n}: {what}")

    # Commit messages that are not on the upstream branch yet.
    upstream = subprocess.run(
        ["git", "-C", ROOT, "rev-parse", "--verify", "-q", "@{upstream}"], capture_output=True
    )
    if upstream.returncode == 0:
        log = subprocess.run(
            ["git", "-C", ROOT, "log", "--format=%h %B%x00", "@{upstream}..HEAD"],
            check=True, capture_output=True, text=True,
        ).stdout
        for entry in filter(str.strip, log.split("\0")):
            commit = entry.strip().split(" ", 1)[0]
            for what in check(entry):
                problems.append(f"commit message {commit}: {what}")

    if problems:
        print("personal details found (the repository is public):", file=sys.stderr)
        for p in problems:
            print("  " + p, file=sys.stderr)
        print("Replace them with placeholders; add genuine test addresses to scripts/privacy-allow.txt.",
              file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
