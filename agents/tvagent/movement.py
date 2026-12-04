"""Walking with MoveTo: when the server has brought our avatar to a target."""

from __future__ import annotations

import asyncio

from .world import WorldState, horizontal_distance


#: How fast a walking or running MoveTo brings the avatar down to (or up
#: to) the ground, in metres per second.
GROUND_SETTLE_SPEED = 10.0


def has_arrived(position: tuple[float, float, float], target: tuple[float, float, float],
                tolerance: float = 0.05, velocity: tuple[float, float, float] | None = None) -> bool:
    """True once the avatar is at the target horizontally and has settled. A
    walking MoveTo can reach the horizontal target while still coming down
    from the air ("fall"), so the horizontal check alone is not enough. It
    ends on whatever floor is there (the ground, or the top of something
    built), so with `velocity` the walk has arrived when the avatar is at rest
    above the target; without it, when it is also at the target's height."""
    if horizontal_distance(position, target) > tolerance:
        return False
    if velocity is not None:
        return sum(v * v for v in velocity) < 0.05 * 0.05
    return abs(position[1] - target[1]) <= tolerance


#: A walk finds its own way round obstacles, so it may be this much longer
#: than the straight line.
DETOUR = 1.5


def arrival_timeout(position: tuple[float, float, float], target: tuple[float, float, float],
                    speed: float, slack: float = 3.0) -> float:
    """Seconds to wait for a walk or run: the slower of the horizontal travel
    (allowing for a detour) and the vertical settling, plus some slack."""
    return max(horizontal_distance(position, target) * DETOUR / speed,
               abs(position[1] - target[1]) / GROUND_SETTLE_SPEED) + slack


#: The server's default speeds, used only if `welcome.limits` lacks them.
DEFAULT_WALK_SPEED = 2.0
DEFAULT_RUN_SPEED = 6.0


def walk_or_run_speed(limits: dict, run: bool = False) -> float:
    """The world's walking or running speed in m/s, from `welcome.limits`."""
    key, default = ("runSpeed", DEFAULT_RUN_SPEED) if run else ("walkSpeed", DEFAULT_WALK_SPEED)
    return float(limits.get(key, default) or default)


async def wait_for_arrival(state: WorldState, target: tuple[float, float, float],
                           run: bool = False, tolerance: float = 0.05) -> bool:
    """Waits until our avatar stands at `target` (x and z; it ends on the
    floor there). The server sends our own position in AvatarStates while it
    moves us; on arrival the last entry has the target's x and z, the floor's
    height, zero velocity and animation "idle"."""
    if state.me is None:
        return False
    speed = walk_or_run_speed(state.limits, run)
    loop = asyncio.get_running_loop()
    deadline = loop.time() + arrival_timeout(state.me.position, target, speed)
    while loop.time() < deadline:
        me = state.me
        if me is not None and has_arrived(me.position, target, tolerance, me.velocity):
            return True
        await asyncio.sleep(0.1)
    return False
