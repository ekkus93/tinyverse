"""Visitors for the gallery: AI agents that walk set routes past the works, stop to look, and now and then
say something in local chat. For demos and screenshots.

    python3 tools/gallery/visitors.py [--url ws://127.0.0.1:7901/ws] [--minutes 5]

Each visitor is a `tv-cli connect` session fed /goto and /local lines. A MoveTo walks in a straight line and
stops at the first solid object in its way, so the routes keep to the open floor: the aisles along the walls (x = +-8,
z = 8 to 9.5), the cross aisle in front of the Pietà (z = -2.5) and the front aisle (z = -7). Press Ctrl-C
to send them all home.
"""
import argparse
import math
import os
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
TV = os.environ.get("TV", os.path.join(HERE, "..", "..", "server", "target", "debug", "tv-cli"))
SPAWN = (0.0, 0.0)  # where a joining avatar appears: the world's spawn point
WALK = 2.0  # m/s, the world's default walk speed

# A route: a way in from the spawn point, then a loop. A step is (x, z) to walk through, or
# (x, z, seconds, line) to stop there for a while, with a line to say on arrival or None. Each leg was checked
# against the solid objects (plinths, sculptures, the Pietà, its plaque and bench, the plaques), as MoveTo's
# sweep sees them, so a straight walk does not end early. Moving a sculpture or plaque needs the legs near it
# checked again.
VISITORS = {
    "Ada": (
        [(-2.5, -2.5), (-2.5, -7.5), (-7.0, -8.5)],
        [
            (-9.4, -8.0, 6, "Van Gogh painted this from memory, in the asylum."),
            (-9.4, 0.0, 5, None),
            (-9.4, 8.0, 5, "All those dots... you have to step back to see it."),
            (-7.0, 9.4, 6, None),
            (-8.0, 6.0),
            (-8.0, -6.0),
        ],
    ),
    "Ben": (
        [(0.0, -2.5), (3.0, -2.5), (3.0, -7.5), (7.0, -8.5)],
        [
            (9.4, -8.0, 6, None),
            (9.4, 0.0, 6, "The gold is real gold leaf."),
            (9.4, 8.0, 5, None),
            (7.0, 9.4, 5, "So this is the painting that named Impressionism."),
            (8.0, 6.0),
            (8.0, -6.0),
        ],
    ),
    "Chloe": (
        [(-2.5, -2.5), (-2.5, -7.0)],
        [
            (-5.0, -7.0, 6, "Look how relaxed she sits."),
            (-2.5, -7.0),
            (-2.5, -2.5),
            (-0.8, -2.4, 6, None),
            (-2.5, -2.5),
            (-2.5, -7.0),
            (5.0, -7.0, 5, "A baboon for the god of writing!"),
            (2.5, -7.0),
        ],
    ),
    "Dev": (
        [(0.0, -2.5), (2.8, -2.5), (2.8, -7.0), (2.8, 3.0)],
        [
            (5.0, 3.0, 6, None),
            (-5.0, 3.0, 6, "Three thousand years old, this bronze."),
            (-3.0, 3.0),
            (-2.5, 7.0),
            (0.0, 9.4, 5, None),
            (2.8, 7.0),
            (2.8, 3.0),
        ],
    ),
}


def visit(name, url, until, delay, stop):
    proc = subprocess.Popen(
        [TV, "--url", url, "--name", name, "connect"],
        stdin=subprocess.PIPE,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        text=True,
    )

    def send(line):
        try:
            proc.stdin.write(line + "\n")
            proc.stdin.flush()
        except (BrokenPipeError, OSError):
            stop.set()

    def wait(seconds):
        return stop.wait(seconds)

    way_in, loop = VISITORS[name]
    wait(1.5 + delay)  # joined, and staggered so the visitors set off at different times
    pos = SPAWN
    steps = list(way_in)
    i = 0
    while not stop.is_set() and time.time() < until:
        if not steps:
            steps = list(loop)
        step = steps.pop(0)
        x, z = step[0], step[1]
        send(f"/goto {x} 0 {z}")
        if wait(math.dist(pos, (x, z)) / WALK + 0.4):
            break
        pos = (x, z)
        if len(step) == 4:
            _, _, seconds, line = step
            if line and i % 2 == 0:  # say each line on every other lap, so the chat is not too busy
                send(f"/local {line}")
            if wait(seconds):
                break
        if not steps:
            i += 1
    send("/quit")
    try:
        proc.wait(timeout=5)
    except subprocess.TimeoutExpired:
        proc.kill()


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--url", default="ws://127.0.0.1:7901/ws")
    ap.add_argument("--minutes", type=float, default=5.0)
    args = ap.parse_args()
    until = time.time() + args.minutes * 60
    stop = threading.Event()
    threads = [
        threading.Thread(target=visit, args=(name, args.url, until, n * 2.5, stop), daemon=True)
        for n, name in enumerate(VISITORS)
    ]
    for t in threads:
        t.start()
    print(f"{len(threads)} visitors in the gallery for {args.minutes:g} minutes", file=sys.stderr)
    try:
        for t in threads:
            t.join()
    except KeyboardInterrupt:
        stop.set()
        for t in threads:
            t.join()


if __name__ == "__main__":
    main()
