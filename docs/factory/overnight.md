# Overnight lane

What the factory does while nobody is watching, in a fixed order, and the Task machine for the one kind of
implementation work it takes on. The other machines are in [machines.md](machines.md). This is the proposed design;
nothing here is built yet.

## Why the order matters

An owner with a long review queue is limited by review, not by implementation. Agent output makes that worse: on
dotnet/runtime, 44% of the coding agent's closed pull requests were drafts that expired unreviewed, and teams that
adopt coding agents report longer time to approval. So the overnight lane spends its time on work that shrinks the
queue first, and on new code last.

| Order | Work | Machine | Writes |
|:------|:-----|:--------|:-------|
| 1 | **Shepherd**: keep the owner's open pull requests landable | Run | `PushPrBranch`, questions |
| 2 | **Findings**: the fleet's ordinary runs, scheduled for quiet hours | Run | findings, questions |
| 3 | **Tasks**: implement an issue whose "done" a check can decide | Task | one draft pull request |

Each step runs only when the step before it has nothing left to do or has hit its budget.

## Shepherd

A public-zone bot on the Run machine. Its target is one open pull request that is behind its base branch or has
failing checks: one of the owner's, or a dependency bot's (Renovate, Dependabot).

- **What it may do.** Rebase the head branch onto its base, or push a fix for a failing check, with
  `PushPrBranch`. Gating requires the repository's own checks to pass locally after the change. While it holds the
  lease it sets the dependency bot's stop-updating label, so two bots do not rebase the same branch.
- **What it never does.** Merge, mark ready, approve, resolve review threads, reply in public, push to a default
  branch, or downgrade a dependency to make a check pass.
- **Review threads and judgement calls become questions.** "The reviewer asked for X; I can do A or B" goes into
  the brief as an `ask`, and the answer comes back to the shepherd's next run.
- **Budget.** At most two fix attempts per pull request per night. A pull request it cannot make green becomes a
  question, not a third attempt.

## Task

Implementation work lasts hours and can stop to ask a question, so it does not fit a Run. It is a separate machine
with tight limits.

<!-- generated:task-machine -->
```mermaid
stateDiagram-v2
    [*] --> Ready : labelled ready-for-agent
    Ready --> Rejected : no machine-checkable done-when
    Ready --> Waiting : over a cap
    Waiting --> Ready : capacity freed
    Ready --> Claimed : LeaseGranted
    Claimed --> Implementing : TaskStarted
    Implementing --> Verifying : implementer finished
    Implementing --> Blocked : implementer asks
    Blocked --> Ready : Answer
    Blocked --> Expired : no answer in time
    Verifying --> Implementing : checks failed, attempt left
    Verifying --> DraftPr : checks passed
    Verifying --> Failed : attempts used up
    Implementing --> Expired : LeaseExpired or budget spent
    DraftPr --> AwaitingHuman : PR opened
    AwaitingHuman --> [*]
    Rejected --> [*]
    Failed --> [*]
    Expired --> [*]
```
<!-- /generated:task-machine -->

- **Ready** starts from a GitHub issue that the owner labels `ready-for-agent`. The host checks that the owner
  applied the label, so the event has a human actor. The issue's "Done when" checklist is the spec, and at least
  one item must be a command a machine can run. Without one the task is rejected with a question.
- **The checks are frozen when the label is applied.** The host records the checklist's commands and a hash of
  them. Verifying runs those commands in a fresh sandbox the implementer never touched, so an implementer that
  weakens the repository's tests cannot make its own work pass.
- **Implementing** runs the implementer plug-in through `RunTask`, in a worktree with no push credentials and its
  own turn and token budget. The host pushes; the implementer never holds a GitHub token.
- **Blocked** releases the lease and raises a question. The answer sends the task back to Ready, where it is
  claimed again with the answer as input.
- **Verifying** allows two rounds: one fix after a failed check. Then the task fails and reports why.
- **AwaitingHuman** is the end for the bot. Merging is the owner's; a revert of the result counts against the bot
  (`RevertAttributed` in [machines.md](machines.md)).

### Caps

| Cap | Default | Why |
|:----|:--------|:----|
| Open task draft pull requests, estate-wide | 2 | Drafts are only useful if someone reviews them |
| Owner's open pull requests before any task starts | 20 | Over this, the shepherd's work comes first |
| Turns and tokens per task | set per bot | A spiral costs real money; one reported task ran 1,500 turns |
| Verify rounds | 2 | Agents that loop on CI rarely converge |

Caps are defaults in the bot's config row. Over a cap, a ready task waits; it is never dropped.

### What may be asked for, and when

| Task state | Effects the state allows |
|:-----------|:-------------------------|
| Ready | `ReadWatermark`, `AcquireLease`, `EmitFinding` (the rejection question) |
| Claimed, Implementing | `RunTask`, `RenewLease` |
| Blocked | `EmitFinding` (the question), `ReleaseLease` |
| Verifying | `VerifyEvidence`, `RenewLease` |
| DraftPr | `OpenDraftPr`, `ReleaseLease` |
| AwaitingHuman, Rejected, Failed, Expired, Waiting | none |

These are further cut by the bot's config and its Policy state, as for a Run.

### Properties

1. A task reaches DraftPr only after Verifying passed the commands recorded when the label was applied.
2. Verifying is entered at most twice per claim.
3. No task starts while the open-draft or open-pull-request cap is reached.
4. Only a human-labelled issue becomes Ready.
5. No state but DraftPr asks for `OpenDraftPr`, and no state asks for `PushPrBranch`.

## What fits as a task

Work where a check, not a person, decides "done":

- an issue with acceptance tests or a command that fails today and must pass;
- a port verified against the implementation it replaces;
- a coverage or lint ratchet: the floor rises and the build must stay green;
- mechanical migrations with a before-and-after check.

Design changes, anything whose "done" is a matter of taste, and anything touching the factory's own machines,
contract or held-out packets stay with a person.
