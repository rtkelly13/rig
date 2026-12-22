# Overnight lane

What the factory does while nobody is watching. It is the same [work machine](machines.md) as the daytime. The
order is which trigger runs first when several are waiting. The machine it runs is `WorkMachine.Step`. The
schedule that picks the order is still [#514](https://github.com/rtkelly13/rig/issues/514).

## Why the order matters

The limit is review, not implementation. Agent-written drafts make the queue longer: on dotnet/runtime, 44% of
the coding agent's closed pull requests were drafts that expired unreviewed. So the night spends itself on work
that shrinks the queue, and writes new code last.

| Order | Trigger | What it may write |
|:------|:--------|:------------------|
| 1 | Shepherd, on a pull request whose checks, threads, conflict or queue flag changed | one `PushPrBranch`, or a question |
| 2 | Ordinary finding runs | findings and questions |
| 3 | An issue labelled `ready-for-agent` | one draft, and only while the caps allow |

A later row starts when the earlier row has nothing queued or has parked on its budget. The monthly improvement
pass is not in this order. It waits behind the shepherd and parks when the owner already has 20 open pull requests.

## Drafts

A task draft and an improvement draft open as drafts. The host then asks Orca to start `RunReview` on a harness
other than the one that produced the diff. That session holds no GitHub credential and returns a packet. The
author, the session that opened the draft, does one of three things. A clean review marks the draft ready. A
code change is one `ProduceChange` and a push onto the same draft, and then the author marks it ready. A
decision leaves the draft in draft and the item Asking. One review. `MarkReady` happens once. Merge, approval
and a public comment stay out.

CodeRabbit skips drafts (`.coderabbit.yaml` sets `drafts: false`). It reviews once the author has marked the
pull request ready. Those comments are the CodeRabbit gate below, and the author actions them.

## Shepherd

A public-zone bot. Being behind the base branch is not a trigger.

Rebasing every open pull request on every merge costs one CI run per pull request per merge, and the next merge
throws most of them away. A pull request needs to be current at the moment it lands. That is the only time the
shepherd rebases it.

### Gates

Nothing sweeps the open pull requests. The host reads the head, the required-check conclusions, the review
threads, and the conflict and auto-merge flags, and names one gate. `Step` does that row and no other.

| Gate | What happens | CI runs |
|:-----|:-------------|:--------|
| `BehindNotHead` | Nothing | 0 |
| `CheckFailed` | `ProduceChange` once for that commit, then `PushPrBranch`. A failure of the fix is Asking | 1 |
| `ConflictNotHead` | The finding records it. Nothing is pushed | 0 |
| `HumanThread`, `ChangesRequested` | Asking. Nothing is pushed and the thread stays open | 0 |
| `CodeRabbit` | One fix, then `ResolveThread` for that thread at the new head. A second failure is Asking | 1 |
| `LandingRebase` | The owner has queued it and it is the head of the line. One rebase, then it waits for checks | 1 |
| The landing head merges | `Triggered` for the new head only, with `LandingRebase` | 1 |
| `Draft` | Nothing. The author marks it ready | 0 |
| `Closed` | Nothing | 0 |

A missing review, and auto-merge being off, wait for a person. The shepherd does not queue the merge.

### Triage

Triage is the fallback after the shepherd has stopped. The host starts it when a conflict was recorded, or when
the one check fix reached Asking. It resolves that conflict, or it makes one attempt at the blocking check.

The host stamps the pull request's author. Triage writes only when that author is the owner or the factory app
`rtkellylabsagent`, and only when the shepherd has already stopped. Any other author is skipped, and the
shepherd's gate stands. One attempt. A failure is Asking. Triage does not mark ready, merge, approve, or
resolve a thread.

The line is one pull request per repository, oldest queued first. Queuing auto-merge is the human event.
GitHub merges once checks pass. A repository that already has a merge queue is left alone, and the shepherd
does not rebase there.

The shepherd never merges, marks ready, approves, resolves a human thread, replies in public, pushes a default
branch, rebases a pull request that is not the landing head, or downgrades a dependency to make a check pass.
`ResolveThread` is the CodeRabbit row only.

Renovate uses `rebaseWhen: conflicted` in the estate's shared preset. On entering Held for a dependency bot's
pull request the shepherd returns `ApplyLabel` to set that bot's stop-updating label. The label stays through
Judged and the fix. On leaving the lease, including when it expires, the shepherd returns `ApplyLabel` to clear it.

### Option: auto-merge classes (not adopted)

Every pull request joins the line only when the owner queues it. If dependency updates outgrow that, some
classes could queue themselves.

- **Classes are rules.** The estate's own actions tracking `main`, third-party action digests past their
  release age, lock-file maintenance, and dev-dependency patches. Never majors, runtime dependencies of a
  published package, release or publish workflows, or the preset and rulesets.
- **Declared and audited.** The shared preset holds the rules. `repo_policies.json` holds each repository's
  allowed classes. The audit fails a repository whose config allows more.
- **Through the line.** An allowed class still costs one rebase, as an owner-queued pull request does.
- **Demoted on revert.** Past the bot's threshold, the class goes back to needing the owner.

Private repositories on the free plan cannot auto-merge, so the option is for public ones only.

## Tasks

A task is a work item whose trigger is `LabelledReady`. It uses the same states. Changing is the producer.
Checking is the frozen commands. Waiting is the draft. There is no second diagram.

The host checks that a person applied `ready-for-agent`. The "Done when" list must include a command a machine
can run, or the item is Asking. The host freezes those commands and a hash of the test files they read.
Checking runs the commands in a sandbox the producer never touched, and fails if a hashed file differs, so the
producer cannot weaken the tests. Two rounds, then Failed. The producer holds no GitHub credential. The host pushes.

An answer to a question on the item appends `Answer` and returns it to Queued, where it takes a lease again
with the answer as input. The lease covers Changing and Checking, so a crash during a check or before the draft
exists expires the item and releases the slot.

The estate-wide cap of two open task drafts is one counter. The reservation is the same conditional update as
the lease. Two repositories cannot both pass a stale read. Over the cap, the item is Parked until a draft
closes. Over 20 open pull requests of the owner's, no task starts. The shepherd still does.

Merging the draft is the owner's. A revert counts against the bot.

### What fits

Work where a check decides "done": an issue with a command that fails today and must pass, a port checked
against the implementation it replaces, a coverage or lint ratchet, a mechanical migration with a
before-and-after check.

Design changes, anything whose "done" is taste, and anything that touches this machine, the contract or the
held-out packets stay with a person.
