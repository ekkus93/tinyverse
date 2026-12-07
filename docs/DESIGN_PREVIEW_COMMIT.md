# Design: preview and commit in `tv-world` (L1a)

Status: **approved by the user on 2026-12-07**, with the answers in section 12.
Q3's fix lands first, as its own change (task L1b).
Task: L1a in `docs/TODO_FOLLOWUP_FINDINGS.md` (K3 in `docs/SPEC_FOLLOWUP_FINDINGS.md` 5.1).
Approved direction: option (a) of L1, with two requirements from the user:
`World::apply` itself becomes preview then commit for every command (one
path), and `commit` refuses a preview whose reads have changed (stale check).

## 1. The problem

A scripted take, place or give (SPEC 19.10, P1) must reach SQLite before
anyone hears of it. Until step 5, `Hub::transition` cloned the whole `World`,
applied the command to the clone, sent the changed rows to the store thread,
and swapped the clone in when the store committed. The world neither ticks nor
reads client messages meanwhile.

L1 measured this in a 10,000-object world with 513 × 513 terrain (release,
three runs): the pause is about 4 ms (p95 about 5 ms, max under 9 ms), and the
clone is about 85 % of it (mean 3.4 ms, max 7.5 ms). Everything else (apply,
SQLite transaction, hand-back) is about 0.6 ms. The clone grows with the world;
the change it carries is a handful of objects and items.

While reading the hub for this note I found that the pause is **not complete**,
which matters for the stale check (section 7):

- `Hub::run` keeps receiving `checked_rx` during a transition. A `Ban`,
  `Unban` or `SetRole` whose user lookup returns then is applied to the live
  world (a ban kicks; a role change edits the avatar).
- `upload_stored` keeps running too. If its reply finds a session's queue
  full or closed, `drop_avatar` calls `World::leave` on the live world.

Both changes are lost when the clone is swapped in: a kicked or departed
avatar comes back in the world (but not in the fan-out), and a role change is
undone in memory (the store keeps it). Rare, but real, and fixed by this design.

## 2. The idea in one paragraph

A command is computed against `&World` into a `Preview`: the objects, items,
avatars and id counter it writes, the events it produces, and what it read
(with the revision it saw). `commit(&mut World, Preview)` checks the reads
are unchanged and writes the changes. `apply` is exactly `preview` then
`commit`, so every command and every existing test runs through the same
code. The hub keeps the `Preview` (a few objects) instead of a world copy.

## 3. Public API: what changes in the frozen contract

Additions only. `Command`, `Event`, `EventKind`, `WorldError`, the signatures
of `World::apply` and `World::tick`, and every existing accessor stay as they
are; no caller outside `tv-world` has to change. SPEC section 7 gains the new
items.

```rust
// tv-world, re-exported from lib.rs

/// What one command would change, computed from `&World` without changing it.
/// Owns its data: it does not borrow the world.
pub struct Preview { /* private */ }

impl Preview {
    /// The events `commit` will return, in order (identical to what
    /// `apply` returns).
    pub fn events(&self) -> &[Event];
    /// Objects the command writes: `Some` = new state (created or changed),
    /// `None` = deleted. Ascending id order.
    pub fn objects_written(&self) -> impl Iterator<Item = (EntityId, Option<&Object>)> + '_;
    /// Inventory items, likewise.
    pub fn items_written(&self) -> impl Iterator<Item = (EntityId, Option<&InventoryItem>)> + '_;
    /// The id counter after the commit (unchanged if the command allocates none).
    pub fn next_entity_id(&self) -> EntityId;
}

/// `commit` refused: something the preview read has changed since.
#[derive(Clone, Debug, PartialEq, thiserror::Error)]
#[error("the world changed since the preview: {0}")]
pub struct StaleError(pub String);   // names the first stale read, for the log

impl World {
    /// Computes `command` from `actor` without changing the world.
    /// Errors exactly as `apply`.
    pub fn preview(&self, actor: EntityId, command: Command, now_ms: i64)
        -> Result<Preview, WorldError>;

    /// Writes a preview if nothing it read has changed; returns its events.
    /// On `StaleError` the world is unchanged and the preview is dropped.
    pub fn commit(&mut self, preview: Preview) -> Result<Vec<Event>, StaleError>;

    /// Unchanged signature and behaviour. Now:
    pub fn apply(&mut self, actor: EntityId, command: Command, now_ms: i64)
        -> Result<Vec<Event>, WorldError> {
        let preview = self.preview(actor, command, now_ms)?;
        Ok(self.commit(preview).expect("a preview made just now is current"))
    }
}
```

Notes:

- `preview` takes the `Command` **by value**, like `apply`. `Chat`,
  `ScriptSet` and `InventoryScriptSet` move their text into events; by
  reference they would be cloned on every call. The hub does not need the
  command afterwards. (The task text suggested `&Command`; open question Q1.)
- `StaleError` is a separate type, not a new `WorldError` variant, so the
  server's exhaustive `Refusal` mapping is untouched and `apply` cannot return it.
- **Events are equal to today's.** They are built by the same rules from the
  same state; the equivalence test (section 9) proves it for every command.
- **`tick` is not affected** in signature or behaviour. It is not a command
  and keeps writing avatars directly (through the containers below, so it
  bumps their revisions and a preview that read a moved avatar goes stale).
- `World` keeps `Clone` (tests use it); its doc no longer suggests trying a
  command on a copy.
- Host methods that write the world (`set_script_flags`, `script_update`,
  `script_say`, `item_script_key`, `join`, `leave`) keep their signatures.
  Inside, those that share command code (`script_update` uses `apply_patch`
  and `seat_changed`) run through the same draft-and-commit machinery so
  there is one copy of each rule (Q5).

## 4. Inside: a draft over `&World`

A preview is built by a private `Draft<'w>`: a copy-on-write overlay over
`&'w World`.

```rust
struct Draft<'w> {
    world: &'w World,                                  // private: rules read through the draft
    objects: BTreeMap<EntityId, Option<Object>>,       // written; None = deleted
    items: BTreeMap<EntityId, Option<InventoryItem>>,
    avatars: BTreeMap<EntityId, Option<Presence>>,     // whole presence (allowance, seat, …)
    next_id: EntityId,                                 // starts at world.next_id
    chat: Vec<ChatEntry>,                              // world chat to retain
    reads: Vec<Read>,
    events: Vec<Event>,
}
```

- **Reads** go through the draft: `object(id)`, `item(id)`, `presence(id)`
  look in the overlay first, then the world, and record the read. Scans
  (`objects()`, `items()`, `avatars()`) merge the overlay into the world's
  iteration (skip deleted, substitute written, add created) and record a
  whole-collection read.
- **Writes** are `object_mut(id)` (copies into the overlay on first use),
  `insert_object`, `remove_object`, and the same for items and presences.
  A command that reads its own write (wearing then counting scripts, removing
  a seat then standing its occupant up) sees it, as today.
- **Ids**: `alloc_id()` hands out `draft.next_id` and records a read of the
  counter. A refused command drops the draft, so it allocates nothing.
- `finish()` turns the draft into an owned `Preview` (overlay, reads
  sorted and deduplicated, events, base and new `next_id`, `now_ms` for chat
  pruning).

The command code keeps its shape: `self.objects.get_mut(&id)` becomes
`d.object_mut(id)`, and so on. This is what makes the port mechanical and
reviewable, and it removes today's write-then-revert spots (`inventory_wear`,
`item_run_while_worn`), because a refusal simply drops the draft.

## 5. Revisions and the read set

Nothing tracks per-object versions today. `ObjectMap` has one counter,
`changes`, bumped on every `insert`, `remove` and `get_mut`; the collision grid
and each avatar's `seen_changes` use it to notice "the objects changed".

Proposal, inside `tv-world`:

- Each of the three containers counts its writes: `ObjectMap` (exists), a new
  `ItemMap` for inventories and a new `AvatarMap` for presences, both shaped
  like `ObjectMap` (reads through `Deref`, writes only through methods).
- Each also keeps the **revision of every entry**: the container's counter
  value at the entry's last write (`revs: BTreeMap<EntityId, u64>`).
- A read is one of:

| `Read` | Recorded when | Stale if |
|--------|---------------|----------|
| `Object(id, rev)` / `Item(id, rev)` / `Avatar(id, rev)` | one entry is looked up (rev 0 = absent) | the entry's revision differs, or it appeared or vanished |
| `Objects(changes)` / `Items(changes)` / `Avatars(changes)` | a scan or count (group members, limits, `scripted_count`, `occupant`, `avatar_of_user`, local-chat hearers) | the container changed at all |
| `NextId(n)` | the draft allocated an id | `world.next_id != n` |
| `Chat(changes)` | the retained world chat is read (`ChatHistory`) | an entry was added or dropped (added 2026-12-07; retained chat is a `ChatLog` that counts its changes) |

Because revisions live in the containers, **every** write path bumps them:
commits, `tick`, `join`, `leave`, the host methods, start-up loading. Nothing
can change a read entity without the check noticing.

Whole-collection reads are deliberately coarse: a take scans for its group
and checks the object limit, so any object change makes it stale. Under
today's global pause that costs nothing. A future narrower pause would need
finer keys (per link group, per owner's item count, per seat); that belongs
to its own design (Q2).

**Cost.** One `u64` per object, item and avatar plus a map entry (about
0.3 MB for 10,000 objects); one map update per write; a few `Vec` pushes per
command for the reads. Commit's check is one map lookup per entity read.

**The `changes` counter keeps its meaning.** Commit performs one container
write per entity the draft wrote; a command that today calls `get_mut`
without changing anything still writes through `object_mut`, so "changed or
not" stays the same for the grid and for `seen_changes`. Only the numeric
value of `changes` differs, and only equality is ever compared.

## 6. The collision grid

Today the grid is rebuilt lazily, from scratch, the next time an avatar
report, a `MoveTo` or a tick needs it after any object change. That needs
`&mut World`, which a preview does not have.

Proposal: `ObjectMap` owns the grid and **updates it incrementally on each
write** (remove the old object's cells, add the new one's). The grid is then
always current, `Grid::refresh` and its call sites go, and `AvatarState` and
`MoveTo` previews read it through `&World`. Those two commands write no
objects, so the base grid is the right one for them; a debug assertion checks
that a draft with object writes never asks for the grid.

The preview itself holds nothing about the grid; its effect happens in
commit, as the object writes land. A test compares the incremental grid with
a full rebuild after random sequences (section 9). Bonus: a builder's burst of
creates no longer triggers a full 10,000-object rebuild on the next report.

## 7. Commands: compute, then write

Every command becomes "rules over a `Draft`" (compute) plus the generic
`commit` (write). Commit is the same for all commands:

1. Check every read; on the first mismatch return `StaleError`, change nothing.
2. Write objects (insert or remove via `ObjectMap`, which bumps revisions and
   updates the grid), items, presences (whole replacement or removal), the id
   counter, retained chat (append, then prune with the preview's `now_ms`).
3. Return the events.

What each command touches:

| Command | Reads | Writes | Ids |
|---------|-------|--------|-----|
| `ChatHistory`, `Observe`, `InventoryRequest`, `ScriptGet`, `InventoryScriptGet`, `Unban` | actor, scans | nothing (events only) | – |
| `Chat` | actor; avatars (local hearers) | world chat entry | – |
| `AvatarState` | actor, objects + grid | actor's presence (transform, allowance, passable, seat) | – |
| `MoveTo`, `Stop` | actor, objects + grid | actor's presence | – |
| `SetAppearance` | actor | actor's presence | – |
| `Kick`, `Ban` | actor, avatars, target's items | target removed; target's worn items; seat occupant | – |
| `SetRole` | actor, avatars | target's presence | – |
| `ObjectCreate` | actor, object count | one object | 1 |
| `ObjectUpdate` | actor, object, avatars (occupant) | object; occupant's presence | – |
| `ObjectDelete(Guarded)` | actor, group scan, avatars | group removed; occupants stand | – |
| `ObjectLink` / `ObjectUnlink` | actor, members, group scan | members' `link_group`; a lone leftover | link: 1 |
| `ObjectDuplicate` | actor, group scan, count | new objects | 1 per copy (+1 group) |
| `InventoryTake` | actor, group scan, items, limits | group removed, item created, occupants stand | item + script keys |
| `InventoryPlace` | actor, item, counts, `scripted_count` | objects created; item removed if it moves | objects (+group) |
| `InventoryGive` | actor, item, recipient, items | item's owner (move) or a new item (copy) | copy + script keys |
| `InventoryRename`, `SetFlags`, `Fit`, `RunWhileWornSet` | actor, item (items if worn) | item; wearer's presence `worn` | – |
| `InventoryWear`, `TakeOff`, `InventoryDelete` | actor, items, `scripted_count` | item; actor's presence `worn` | – |
| `ObjectTouch`, `Sit`, `Stand` | actor, object/item, avatars | sit/stand: actor's presence | – |
| `ScriptSet`, `InventoryScriptSet` | actor, object/item, `scripted_count` | nothing (host event) | – |

The hard ones:

- **Linked groups and whole-group deletes.** `group_of` scans all objects
  (an `Objects` read). Each removed member runs `seat_changed`, which must see
  the removal: the overlay gives that. Link allocates the group id and unlinks
  a leftover single member, all in the draft.
- **Collision grid.** Section 6.
- **Worn items.** `worn_changed` rebuilds `avatar.worn` from a scan of items,
  after the item write, through the overlay. `inventory_wear` and
  `item_run_while_worn` count scripts after the write and, today, revert it on
  refusal; with a draft they just return the error.
- **Sitting.** `seat_changed` and `unseat` write *other* avatars' presences
  (an occupant follows a moved seat, or stands). Those are presence writes in
  the draft like any other.
- **Kick and ban** remove an avatar (presence `None`), clear its worn items
  and free its seat, in that order, as `remove_avatar` does today.
- **Ids allocated during preview** live in the draft's counter; the
  `ScriptCopied` events already carry them. `NextId` in the read set makes two
  previews that both allocate conflict, so no id is ever handed out twice.

## 8. Hub, store and scripts

### Hub (`tv-server/src/hub.rs`)

`PendingTransition` holds `preview: Preview` instead of `world: World`.

```
transition:  preview = world.preview(avatar, command, now)      // refuse on error
             batch   = SaveBatch::from_preview(&preview)          // no lookups
             scripts = self.scripts.copy_records(preview.events())
             store thread: save_transition(batch…, scripts)
transition_stored(Ok):  events = world.commit(preview)            // instead of the swap
                        set_copies_committed(true); deliver(events); …(false)
transition_stored(Err): drop the preview; refuse; nothing changed (as today)
```

- **Close the gaps of section 1:** while a transition is pending, queue
  `checked_admin` results and the `leave` of sessions dropped by an upload
  reply, and run them after `transition_stored`. Then nothing writes the
  world during a transition and a stale commit is unreachable (Q3).
- **Stale commit anyway** (a bug): the store has already committed the rows,
  so memory and disk disagree. The hub logs an error naming the stale read,
  refuses the sender with INTERNAL, and repairs the disk from memory: it marks
  the preview's object and item ids dirty, re-saves (from `Scripts`' memory)
  the scripts of the `from` keys and deletes those of the `to` keys of its
  `ScriptCopied` events, and flushes at once (Q4).
- `log_transition` reports `preview_ms` instead of `clone_ms`.
- Normal commands are unchanged: `self.world.apply(...)`.

### Store (`tv-store`)

`save_transition` keeps its signature and its single `IMMEDIATE` transaction:
object upserts, object deletes (with their script rows and values), item
upserts and deletes, the id counter, then the copied scripts and values.
What changes is the source of the rows: `SaveBatch::from_preview` (in
`persist.rs`) takes them straight from `objects_written`, `items_written`
and `next_entity_id`, instead of noting ids from the events and looking them
up in the cloned world. The rows are the same, or a superset: an entry the
command wrote without announcing it is saved too, which is harmless.
No change to `tv-store` is expected.

### Scripts (`tv-server/src/scripts.rs`)

No change in logic. The engine holds no copy of the world: it is handed
`&mut World` on each call. After commit the live world is the committed world,
exactly what the swap gave it before, and `deliver` runs the events through
`Scripts::observe` as today (`ScriptCopied` loads each member's script under
its new key and sets its flags; `ObjectDeleted` and `InventoryRemoved` forget
the old ones; `copies_committed` stops a second store write).
`copy_records` reads `preview.events()` instead of the trial's events.

A tv-world stale check cannot see script sources and stored values, which
live in the hub. Under the global pause no script runs, so they cannot
change. A future narrower pause would have to check them itself.

## 9. Testing

- **Equivalence, during the migration.** The current `apply` is kept,
  unchanged, as a private `legacy_apply`. A test with a seeded generator (a
  few lines of xorshift, no new dependency) builds worlds with builders,
  owners and visitors, linked groups, seats, scripted objects and worn,
  scripted items, then runs random sequences of all command kinds, with ticks
  and host calls (`set_script_flags`, `script_update`) mixed in, on two
  clones: one through `legacy_apply`, one through the new `apply`. After each
  step it compares the result (events, or the error), all objects, items,
  avatars (presences included), the id counter, retained chat, and the
  incremental grid against a full rebuild. For example 200 seeds × 500 steps.
- **Existing tests.** Most of tv-world's 284 tests call `apply`, so
  they run the preview path; the server's `transitions.rs` (all-or-nothing
  with SQLite faults) and `transition_pause.rs` must pass unchanged except the
  log field name.
- **Stale check.** For each kind of read: preview, change the world another
  way (another command on the same object or group, a tick that moves the
  actor, the recipient leaving, an id allocated by another create, an item
  edited, `set_script_flags`), then `commit` → `StaleError` and the world is
  unchanged. Unrelated changes (another object, when only entity reads were
  recorded) commit fine. `apply` never sees a stale preview.
- **Hub.** A ban and an upload-reply drop that arrive during a pending
  transition are held and applied after it; neither is lost. An injected
  stale commit takes the repair path and the database matches memory after.
- **Measurement.** Re-run L1's
  `cargo test --release -p tv-server --test transition_pause -- --ignored --nocapture`
  and record pause and `preview_ms` under L1a. Expectation: preview well
  under 0.1 ms, pause about 0.6 ms. tv-world's `perf.rs` guards the cost the
  draft adds to every `apply`.

## 10. Migration plan

Each step leaves `scripts/check.sh` green.

| Step | What | Owns | Parallel? |
|------|------|------|-----------|
| 1 | Containers: `ItemMap`, `AvatarMap`, per-entry revisions; incremental grid inside `ObjectMap`; `get_mut` replaced by write methods. No behaviour change. Grid-vs-rebuild test. | `tv-world` | – |
| 2 | `Draft`, `Read`, `Preview`, `commit`, `StaleError` (crate-private). Current code kept as `legacy_apply`. Shared helpers ported to the draft (`group_of`, `scripted_count`, `worn_changed`, `clear_worn`, `unseat`, `seat_changed`, `remove_avatar`, `apply_patch`, …). `apply` sends ported commands through preview + commit, the rest to legacy. Equivalence test and stale tests in place. | `tv-world` | – |
| 3a–3e | Port the commands, one family per step: objects and linking (`objects.rs`); inventory (`inventory.rs`); scripting, touch, sitting (`scripting.rs`, `sitting.rs`); movement (`movement.rs`); chat, admin, observe. Each adds its commands to the generator. | its own files; one line each in `world.rs` | **yes**, after 2 |
| 4 | All ported: `apply` is preview + commit only; legacy code deleted; host methods run through the draft; `preview`, `commit`, `Preview`, `StaleError` made public; SPEC 7 and 19.10 updated. | `tv-world`, `docs/SPEC.md` | – |
| 5 | Hub: keep a `Preview`; `SaveBatch::from_preview`; hold admin results and leaves during a transition; stale repair; log field. | `hub.rs`, `persist.rs`, their tests | can be written beside 3, merged after 4; **not at the same time as L2** (same file) |
| 6 | Re-run the measurement and record it. | `docs/TODO_FOLLOWUP_FINDINGS.md` | – |

## 11. Risks

- **Drift while porting** 36 commands: the equivalence test is the guard; it
  must cover every command kind and the host calls before step 4 deletes the
  legacy code.
- **Merged scans in the overlay** (deleted, written, created entries) are the
  subtlest new code; they get their own unit tests besides the equivalence test.
- **Incremental grid** must equal a rebuild; tested, and a debug-build check
  after each commit is cheap to add.
- **Per-command overhead:** every `AvatarState` (the most frequent command)
  now copies one presence and records a few reads. Small, but measured with
  `perf.rs` before and after.
- **Coarse reads** make previews conflict more than strictly needed. Harmless
  under the global pause; a narrower pause would need finer keys.
- **Script state** is outside the check (section 8).

## 12. Decisions (approved 2026-12-07)

- **Q1.** `preview` takes the `Command` by value, as `apply` does.
- **Q2.** Whole-collection reads for now (any object change makes a pending
  take stale). Finer keys belong to a future narrower-pause design.
- **Q3.** The hub holds `Ban`/`Unban`/`SetRole` results and the leaves of
  sessions dropped by an upload reply while a transition is pending, and runs
  them after `transition_stored`. This fixes a lost update in today's code, so
  it lands first, on its own (task L1b), before step 1.
- **Q4.** A stale commit after the store succeeded repairs the database from
  memory and refuses the sender with INTERNAL, so the server keeps running.
  In debug builds and tests it also panics (`debug_assert!`), so a real bug
  cannot hide behind the repair.
- **Q5.** Host methods that write the world go through the draft; `tick`
  keeps writing directly.
- **Q6.** After step 4 the legacy comparison goes, but the seeded
  random-sequence test stays, checking lasting properties after every step:
  `apply`'s result equals `preview` then `commit`, the incremental grid equals
  a full rebuild, revisions only move forward, and a preview made stale by
  any other write is refused with the world unchanged. No golden trace files.

## 13. Alternatives considered

- **(b) Cheap clone.** Keep objects and items behind `Arc`s or in a
  persistent map so `World::clone` copies pointers. No contract change and
  every clone gets cheaper, but the hub still swaps a whole world, so the lost
  updates of section 1 remain, and there is no stale check. Rejected by the
  user's decision for (a).
- **Commit first, store after, undo on failure.** The world would not pause
  at all, but a failed write needs an inverse change that could itself
  conflict, and the events would already be out. Too much for a 4 ms pause.
- **Keep the clone.** 3–4 ms in a full world is acceptable for the frame
  budget today; this design is about doing the narrow thing K3 asks for and
  making a narrower pause possible later.
