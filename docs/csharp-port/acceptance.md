# C# port: acceptance ledger

Tracking: [#85](https://github.com/rtkelly13/rig/issues/85), ADR 0022, and [ownership.md](ownership.md). This ledger is
the per-capability record the issue asks for: one row per independently verifiable capability or platform, with the
owner, the PR that landed it, what was validated, and which native procedure is still outstanding.

It records evidence; it does not create any. A cell with no recorded source says **not recorded** rather than filling
the gap from memory. Merged source and green hosted CI are not native acceptance.

The ownership guide remains authoritative for registration and dispatch rules and the duplicate baseline;
[acceptance-procedures.md](acceptance-procedures.md) holds the named native procedures. The ledger points at those
procedures instead of restating them.

**Source port: complete (#285).** Every row is `switched`, `legacy deleted` or retired: the Python runtime, its tests
and tooling are deleted, and `tools/image-drift` is the one intentional Python project (ADR 0022). Native acceptance is
the open part: no row records a native run, so every native cell is `pending` with its procedure, or `not applicable`
with its reason. #222 and #248 are internal work inside already switched surfaces, so they update a row rather than add
one.

## State vocabulary

One implementation state per row, describing the source tree at the recorded PR:

| State | Meaning |
| --- | --- |
| **not ported** | The implementation is still Python (or another runtime) and no C# owner exists. The remaining caller and removal condition stay visible in `ownership.md` |
| **implemented** | C# code exists but does not own a switched surface yet, or is internal plumbing behind a surface another row owns |
| **switched** | The named surface dispatches to C#. Named Python consumers may legitimately remain; they are listed in the callers or differences cell |
| **legacy deleted** | The switch also deleted the legacy implementation and tombstoned its registrations. The retired surface cannot come back without failing the ownership gate |

`switched` and `legacy deleted` are source facts. Neither implies native acceptance or rollout.

## Validation states

Native acceptance has one state per row, and only a recorded run can change it:

| State | Meaning |
| --- | --- |
| **pending** | No accepted native run is recorded. Name the procedure that would produce one |
| **passed** | A run under the named procedure is recorded with machine, artifact SHA, date, command and result |
| **failed** | A recorded run failed, or was invalidated by a later source change. The failure stays visible until re-run |
| **not applicable** | The capability has no native surface to accept (for example a retired command, or a report tool whose published-artifact smoke run is the whole check). Say why |

A hosted-runner pass, a skipped platform test or a successful compile is not `passed`.

## The ledger

The ledger is one table per area, one row per capability/platform:

- [Estate, web and jobs](acceptance-estate-web-jobs.md): the ownership gate, triage, jobs, estate worktrees and
  reconciliation, the web MCP server and routes, root tools and the Python jobs registry.
- [Desktop, Chrome and runtime](acceptance-desktop-chrome.md): Chrome traces, tab actions and organise, the runtime,
  C4, the desktop workspace manager, `claude-sessions`, `work list` and the `desktop-manager` front door.

## How to record a row

1. **One row per capability/platform**, not per PR. A slice that ports several platforms may add several rows; a slice
   that only hardens an existing owner (like #222 or #248) updates that row's validation cell instead of adding a row.
1. **Owner** names the canonical type or module, not a file path that will move. Point at a directory only when the type
   is incidental.
1. **PR** is the merged PR, or `—` for a row that is not ported. An open PR is never recorded in this column.
   The implementation PR may still update the row's other cells before merge, as the update
   protocol below says; only this column waits for the merge.
1. **Reference SHA / fixture** is the squash merge commit and the oracle that makes the claim checkable — a recorded
   graph, a task-XML oracle, a golden bundle. `—` only when the validation itself is the whole record.
1. **Validation** copies the command class, result and skips from the PR body or the ownership guide's evidence section.
   If a count is not recorded, say "exact counts not recorded"; do not estimate, and do not substitute a later run's
   totals for the slice's own.
1. **Native acceptance** needs a procedure name, the machine, the artifact SHA, the date, the exact command and the
   observed result. Without all of that it stays `pending`.
1. **Deployed artifact** is what the slice changed on a real machine, or "not changed by the slice". Installing,
   removing or repointing a runtime, task, LaunchAgent or service needs its own `ROLLOUT` record.
1. Delete a row only when the capability is retired, and say so in the retirement PR. Retired rows leave a tombstone in
   `config/command-ownership.json`; history keeps the ledger row.

## Update protocol

- The slice's own PR updates its row and any row whose callers, differences or validation it changes. A row that cannot
  cite merged evidence waits for the merge.
- A PR that renames, adds or removes a named procedure in [acceptance-procedures.md](acceptance-procedures.md) updates every cell that refers to it in the
  same PR. Procedure names are stable identifiers, not prose.
- `state` changes only in the PR that switches or deletes the implementation. Docs-only PRs may correct a wrong
  citation, but never advance a state.
- Before #85 closes, every native cell is `passed` or `not applicable`. Every row is already `switched` or
  `legacy deleted`, or retired with a stated reason. `ROLLOUT` stays open until the estate inventory for that capability
  is recorded.
- When this ledger and `ownership.md` disagree, `ownership.md`'s gate output wins and the ledger is corrected in the
  next PR.

