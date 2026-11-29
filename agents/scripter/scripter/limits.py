"""The scripter's limits (SPEC 17.2): one request at a time with a short
queue, and a per-user rate limit. The caps on model turns and tokens are in
`brains.py`, the cap on attempts per request in `session.py`."""

from __future__ import annotations

import asyncio
import time
from collections import deque
from dataclasses import dataclass
from typing import Generic, TypeVar

T = TypeVar("T")


class UserRateLimit:
    """At most `max_requests` per user in any `window` seconds (sliding)."""

    def __init__(self, max_requests: int = 3, window: float = 120.0) -> None:
        self.max_requests = max_requests
        self.window = window
        self._log: dict[str, deque[float]] = {}
        self._warned: dict[str, float] = {}

    def allow(self, user_id: str, now: float | None = None) -> tuple[bool, float]:
        """(allowed, seconds until the next request would be allowed). An
        allowed request is counted."""
        now = time.monotonic() if now is None else now
        log = self._log.setdefault(user_id, deque())
        while log and now - log[0] >= self.window:
            log.popleft()
        if len(log) >= self.max_requests:
            return False, self.window - (now - log[0])
        log.append(now)
        return True, 0.0

    def should_warn(self, user_id: str, now: float | None = None) -> bool:
        """Say "slow down" once per window, then stay quiet."""
        now = time.monotonic() if now is None else now
        last = self._warned.get(user_id)
        if last is not None and now - last < self.window:
            return False
        self._warned[user_id] = now
        return True


class Pacer:
    """A copy of one of the server's per-connection token buckets, so we wait
    for a token instead of being refused with ERROR_CODE_RATE_LIMITED. The
    server allows `scriptSet` at 0.3 per second with a burst of 5; with
    `reserve=1` a new attempt leaves one token for restoring the old script."""

    def __init__(self, per_second: float, burst: float) -> None:
        self.per_second = per_second
        self.burst = burst
        self.tokens = burst
        self.last = time.monotonic()

    def _refill(self) -> None:
        now = time.monotonic()
        self.tokens = min(self.burst, self.tokens + (now - self.last) * self.per_second)
        self.last = now

    def wait_time(self, reserve: int = 0) -> float:
        self._refill()
        need = 1.0 + reserve
        return 0.0 if self.tokens >= need else (need - self.tokens) / self.per_second

    async def acquire(self, reserve: int = 0) -> None:
        while (wait := self.wait_time(reserve)) > 0:
            await asyncio.sleep(wait + 0.05)
        self.tokens -= 1.0


def script_pacers() -> dict[str, Pacer]:
    """Pacers for the script messages, below the server's limits (0.3/s burst
    5 for scriptSet, 2/s burst 10 for scriptGet) to leave a margin."""
    return {"scriptSet": Pacer(0.28, 5.0), "scriptGet": Pacer(1.8, 9.0)}


@dataclass
class Full(Exception):
    reason: str  # "busy" (queue full) or "pending" (this user already waits)


class WorkQueue(Generic[T]):
    """Requests wait here for the one worker. At most `capacity` wait, and
    each user has at most one request waiting or in progress."""

    def __init__(self, capacity: int = 3) -> None:
        self.capacity = capacity
        self._items: deque[tuple[str, T]] = deque()
        self._users: set[str] = set()
        self._ready = asyncio.Event()

    def put(self, user_id: str, item: T) -> int:
        """Queues `item`; returns how many are ahead of it (the one in
        progress included). Raises Full."""
        if user_id in self._users:
            raise Full("pending")
        if len(self._items) >= self.capacity:
            raise Full("busy")
        ahead = len(self._items) + (len(self._users) - len(self._items))
        self._items.append((user_id, item))
        self._users.add(user_id)
        self._ready.set()
        return ahead

    async def get(self) -> tuple[str, T]:
        """The next request. The caller calls `done(user_id)` when finished."""
        while not self._items:
            self._ready.clear()
            await self._ready.wait()
        return self._items.popleft()

    def done(self, user_id: str) -> None:
        self._users.discard(user_id)

    def __len__(self) -> int:
        return len(self._items)
