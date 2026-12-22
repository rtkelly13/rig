# Factory loops and alignment

What starts the [work machine](machines.md), and how a fleet stays pointed the same way. The machine is
`WorkMachine.Step`. `rig factory plan` gathers. `rig factory apply` evaluates one clip of that plan.
The daily job runs both. The other commands named here are still
[#514](https://github.com/rtkelly13/rig/issues/514).

## Triggers

There is one machine. A new kind of work is a new bot, which is a config row and a plug-in, not a new machine.
These are the events that append `Triggered`.

| Trigger | When | The item is |
|:--------|:-----|:------------|
| Schedule or webhook | `rig bots precheck <bot>` says the watermark moved | an ordinary finding run |
| Brief | 08:00 Europe/London | `brief`, which reads surfaced findings and emits at most five. Held ideas stay out |
| Feedback | a person, in `rig web` at `/ops/brief` or in Orca bot chat | a `Verdict` or an `Answer` on an existing item |
| Calibration | nightly, per bot | a packet replay that only records a score |
| Refinement | the stand-down projection is Narrowed, and this week has no refinement yet | a policy pull request, or nothing |
| Task | the owner labels an issue `ready-for-agent` | one draft, or a question |
| Improvement | once a month, after the host resets the month counter | one research packet, one review, and at most one draft that adds no surface |
| Shepherd | a pull request's checks, threads, conflict or auto-merge flag change, or the landing head merges | one fix, one question, or one rebase of the new head |
| Triage | the shepherd has stopped on a conflict or a blocking check, and the owner or the factory app opened the pull request | one resolution, or one check fix |
| Reconcile | every rig pull request, and a daily schedule | `rig bots doctor`. This one does not start a work item |

`brief` is where findings meet. Specialists never read each other.

## Plan and apply

Gathering and applying are separate, so a day can batch the work instead of doing the whole plan.

`rig factory plan` reads `factory-observations.json` beside this machine's `rig.db` and stores the gather in
`factory_plan`. An idea stays an idea. A candidate action is a pull whose watermark moved. An unchanged
watermark is left out. The command does not start work and it does not call GitHub. A missing file stores an
empty plan.

`rig factory apply --clip N` evaluates the first N pending actions. The rest stay for a later batch. An idea
is never applied. The flag `factory-dry-run` defaults on, so apply prints the clip and leaves every row
pending. `rig flags disable factory-dry-run` is what lets that clip call `rig factory run`.

`rig factory daily --clip 1` is the central loop. The `factory-daily` job runs it once a day on the existing
jobs timer. A machine whose role is not factory prints its role and leaves the plan alone.

## How the host runs an item

No bot messages another bot. There is no supervisor and no shared chat.

1. **One stream.** `factory_events` holds `work/<id>`. The finding record and the `bot/<id>`
   stand-down projection are folds of that stream. Either can be rebuilt from it. The first host writes that
   stream in this machine's `rig.db`. `rig factory run` is the daily pull. Webhooks stay off.
2. **Precheck.** Once a day the host reads each open pull request. The watermark is the head, the required-check
   conclusions, the review threads, and the conflict and auto-merge flags. An unchanged watermark exits.
   A moved watermark with no gate is recorded and starts nothing. A named gate starts the item.
3. **Lease and reservation together.** One conditional update grants the lease and takes the cap slot. A
   conflict parks the item. Heartbeats cover Held, Judged, Changing and Checking. A dead worker loses the lease,
   the slot returns, and the next trigger starts a new item.
4. **Blind fan-out.** Collectors see only the target. The barrier closes when all have returned or the timeout
   passes. Nothing is compared before that.
5. **Idempotent effects.** The key is `work/<id>:<sequence>:<index>`. The index distinguishes effects from the
   same event. A retry repeats the index and the host skips it. Draft branches are `bot/<bot>/<slug>`, so a
   retry finds the existing pull request.
6. **Budgets.** Each cap in [machines.md](machines.md#caps-and-leases) is a counter `Step` checks. The host
   copies the subscription window Orca reports for the harness into the daily and per-item counters. Antigravity's
   Gemini allowance is Google AI Ultra 5x: five times AI Pro, refreshing every five hours until a weekly cap.
   Google publishes that multiple, not a token count. A spent
   daily window, draft counter or pull-request counter parks the item until `CapacityFreed`. A spent per-item
   window expires it and releases the slot. A second refinement in a week is Dropped. Two refinements
   with no winner set the bot Quarantined. Parked items resume on the same stream when the counter allows. They
   do not start over.
7. **Liveness.** Each bot declares how often it should run. A missed window appends `RunMissed`, and the brief
   leads with it.

## Keeping the bots aligned

A rule in a prompt is advice. A rule in `Step` or in `doctor` is a fact.

| Drift | Guardrail | Where it runs |
|:------|:----------|:--------------|
| A bot does something no bot should | The effect is not in the closed set | The type system |
| A bot does something its zone forbids | Zone rows, checked in `Step` and again by `doctor` | Every `Step`; CI |
| A bot skips a step or loops | One machine. Discourse at most once. Two verify rounds | Property tests |
| Two bots cover the same ground | Each bot declares a domain and repos. `doctor` fails on a shared domain in one repo | CI |
| A bot's output gets worse | Verdicts and calibration set stand-down flags, which only remove effects | The projection |
| A bot rewrites its own rules | Refinement ends in a pull request. The machine, the contract and the held-out packets are immutable to it | `Step` |
| Bots follow different preferences | Public bots read one reviewed `config/engineering-preferences.md`. Every finding records that commit and the policy commit | Config; the record |
| Behaviour changes between versions | Every event records the policy commit and the model id | The ledger |
| Outside text steers a bot | Untrusted claims can ask or be dropped. They cannot enter Changing. Those collectors have no shell, credentials or network writes | `Step`; `doctor` |
| The queue grows faster than it is read | Drafts and findings expire. Tasks park at the cap. The shepherd runs before any task | `Step`; [overnight.md](overnight.md) |
| A bot repeats a rejected finding | A muted category, and a claim like three rejected ones, is Dropped | Judge |
| A bot states a false fact | No receipt, so the item is Asking | Judge |
| A bot stops and nobody notices | `RunMissed`, first in the brief | Liveness |

`rig bots doctor` answers four questions from data: has every bot run on time, does every bot fit its zone,
does any scope overlap, and is any bot narrowed or quarantined. A bot that fails one is narrowed or reported.

These are rig-side checks. The factory uses Diffra only as typed evidence in Checking.

## Hosts

A host loads bots, folds `work/<id>`, calls `Step` and carries out effects. The machine is the same on every
host. Only the executors change. A harness effect is the host asking Orca to scaffold and start a session.
That covers `RunCollector`, `Classify`, `RequestVotes`, `ProduceChange`, `RunResearch` and `RunReview`.
`RunReview` uses a harness other than the one that produced the diff. The host reads the
subscription window Orca reports and copies it into the counters before `Step`. `VerifyEvidence` is the host
running the frozen commands in a sandbox.

| Host | Fits |
|:-----|:-----|
| `rig bots run <bot>` | Local development and one-off runs |
| A daemon under systemd on the Linux boxes | The always-on fleet and the overnight lane. The first host |
| An ECS Fargate Spot task per item | Bursts across many repos, scaling to zero between them |
| A Cloudflare Durable Object | The lease counter and the ledger at the edge, if `Step` is compiled to WebAssembly |

For the last host, `Step` stays free of reflection, threads and I/O, the same discipline Native AOT already
asks for.
