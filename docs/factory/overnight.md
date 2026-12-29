# Overnight lane

What the factory does while nobody is watching. It is the same [work machine](machines.md) as the daytime. The
order is which trigger runs first when several are waiting. Nothing here is built yet.

## Why the order matters

The limit is review, not implementation. Agent-written drafts make the queue longer: on dotnet/runtime, 44% of
the coding agent's closed pull requests were drafts that expired unreviewed. So the night spends itself on work
that shrinks the queue, and writes new code last.

| Order | Trigger | What it may write |
|:------|:--------|:------------------|
| 1 | Shepherd, on a pull request whose checks, threads, conflict or queue flag changed | one `PushPrBranch` (plus `ResolveThread` for fixed allowlisted bot threads), or a question |
| 2 | Ordinary finding runs | findings and questions |
| 3 | An issue labelled `ready-for-agent` | one draft, and only while the caps allow |

A later row starts when the earlier row has nothing queued or has parked on its budget.

## Shepherd

A public-zone bot. Being behind the base branch is not a trigger.

Rebasing every open pull request on every merge costs one CI run per pull request per merge, and the next merge
throws most of them away. A pull request needs to be current at the moment it lands. That is the only time the
shepherd rebases it.

### Triggers

Nothing sweeps the open pull requests. The watermark is the head, the required-check conclusions, the review
threads, and the conflict and auto-merge flags.

| Trigger | What happens | CI runs |
|:--------|:-------------|:--------|
| The pull request falls behind, and it is not the landing head | Nothing | 0 |
| A required check fails on the current head | `ProduceChange` once for that commit, then `PushPrBranch`. A failure of the fix is Asking | 1 |
| The pull request conflicts with its base | The finding records it. Nothing is pushed | 0 |
| A new review thread from an allowlisted reviewer bot (e.g. CodeRabbit, Codex) on a non-fork PR | `ProduceChange` once for that commit, `PushPrBranch`, then `ResolveThread` citing the fix SHA. Disputed or design comments go to Asking | 1 |
| A human or non-allowlisted review thread (or any fork PR thread) | Asking: the reviewer asked for X, and the choices are A or B | 0 |
| The owner queues it, and it is the head of the line | One rebase, conflicts included, then it waits for checks | 1 |
| The landing head merges | `Triggered` for the new head only. That item rebases and waits for its checks | 1 |

The line is one pull request per repository, oldest queued first. Queuing auto-merge is the human event.
GitHub merges once checks pass. A repository that already has a merge queue is left alone, and the shepherd
does not rebase there.

The shepherd never merges, marks ready, approves, resolves a human or non-allowlisted thread, posts general
public replies, pushes a default branch, rebases a pull request that is not the landing head, or downgrades a
dependency to make a check pass.

Renovate uses `rebaseWhen: conflicted` in the estate's shared preset. On entering Held for a dependency bot's
pull request the shepherd returns `ApplyLabel` to set that bot's stop-updating label. On leaving Held, Changing
or Checking, including when the lease expires, it returns `ApplyLabel` to clear the label.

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
producer cannot weaken the tests. Two rounds, then Failed. The producer holds no GitHub token. The host pushes.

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
