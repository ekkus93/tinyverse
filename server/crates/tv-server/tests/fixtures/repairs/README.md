# Review repair fixtures

Baseline: `4a29347550977ddcd62331d541fa79b6a9f6bf04`, reproduced 2026-12-05.
Toolchain: cargo/rustc 1.99.1, protoc 3.21.12, Unity 6000.6.11f1.
The starting tree had no tracked changes; `.serena/`, `AGENTS.md` and the two
repair planning documents were untracked. Contributor guidance is preserved.

- `triangle.glb` is one valid, unindexed XY triangle, with aligned JSON/BIN chunks.
- `cyclic-node.glb` adds a self-referencing scene node with two identical children.
  The old server accepted it; the old compiled Unity loader exceeded a three-second
  timeout in a disposable Mono process. Never run this against an unbounded loader
  inside the Unity test runner.
- `missing-view.glb` omits the position accessor's buffer view.
- `scenarios.json` records deterministic inputs/expected repaired outcomes for the
  permission cycle, group boundary, asset burst and terrain bounds cases.

The old world API changed creator A to B and enabled all flags after give/place/take
(F1); a failed duplicate increased two objects to three (F2). A 100-request burst
against a fresh loopback world returned 60 assets and 40 rate-limit errors (F4).
That confirms server throttling; permanent client fallback follows from the old
failure path and still needs the real-session regression in R4.2. Lowering the
terrain maximum to 3 m left runtime at 3 m but served bytes at 10 m (F5).

Baseline probes and logs are in ignored `tmp/repairs/`. Permanent tests must assert
repaired outcomes, not preserve the defects. These inputs contain no user-world data.
