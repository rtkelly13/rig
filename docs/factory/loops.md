# Factory loops and alignment

What drives the [factory machines](machines.md), the few mechanisms that coordinate them, and how a fleet of bots is
kept pulling in the same direction. This is the proposed design: the commands, tables and checks named here are not
built yet, and [#514](https://github.com/rtkelly13/rig/issues/514) tracks them.

## The loops

Seven loops, each driven by one thing. A new kind of work is a new bot on an existing loop, not a new loop.

| Loop | Driven by | Machine | What it produces |
|:-----|:----------|:--------|:-----------------|
| **Run** | An Orca automation's schedule or a webhook, gated by `rig bots precheck <bot>` | Run | Findings, draft pull requests, labels |
| **Brief** | A daily schedule (08:00 Europe/London) running the `brief` bot | Run, then Finding | One brief of at most five items; `FindingSurfaced` events |
| **Feedback** | A person, in `rig web` at `/ops/brief` or in Orca bot chat | Finding, then Policy | Verdicts; per-bot precision |
| **Calibration** | A nightly schedule per bot, replaying its frozen packet suite | Policy | A score against the bot's baseline |
| **Refinement** | The Policy machine entering `Noisy` | Policy | A policy pull request in rig, or nothing |
| **Task** | An issue the owner labels `ready-for-agent`, started overnight only while the caps allow ([overnight.md](overnight.md)) | Task | At most one draft pull request, or a question |
| **Reconcile** | Every rig pull request (CI) and a daily schedule | none: desired → observed → plan → apply | `rig bots doctor` drift report; `rig bots sync --apply` |

The Brief loop is the only place one bot's findings meet another's. Specialists never read each other's work, so
each one's judgement is independent, and agreement across bots means something when `brief` sees it.

Feedback and Calibration are the two signals that a bot is getting worse. Feedback is slow and needs people.
Calibration is fast and automatic, and it notices a model upgrade that nobody announced. Both feed the Policy
machine, and neither can change a policy: they can only narrow the bot and start a Refinement, whose output is a pull
request.

## Orchestration mechanisms

The loops share seven mechanisms. There is no message passing between bots, no supervisor agent and no shared chat.

1. **The event ledger.** `factory_events` in `rig-shared.db`: stream, sequence, kind, actor, payload, idempotency
   key, time. Streams are `run/<id>`, `finding/<finding_id>` and `policy/<bot>`. It is the only channel between
   machines, a blackboard rather than a mailbox, and every state can be rebuilt from it.
2. **Precheck.** A deterministic command Orca runs before starting a bot. It compares the bot's watermark (last commit,
   alert or ledger sequence seen) with now and exits without spending anything when nothing changed.
3. **Leases.** A claim on a target in the claim store, with a time-to-live and heartbeats (`RenewLease` in every
   working state). A worker that dies, or a Fargate Spot task that is stopped, loses its lease, and the next trigger
   starts a clean run. The store must make the claim atomic: Dolt, DynamoDB conditional writes and a Durable Object
   all can.
4. **Blind fan-out with a barrier.** Collectors start together on the same target and see only the target. The
   barrier closes when all have returned or the timeout passes, and it records the ones that did not return. No claim
   is compared before the barrier closes.
5. **Idempotent effects.** Every effect carries `<stream>:<sequence>` as its key. The host records keys it has carried
   out, so delivering an effect twice is harmless. Draft pull request branches are named from the finding
   (`bot/<bot>/<slug>`), so a retry finds the existing one.
6. **Budgets as guards.** Tokens per run and per day, open draft pull requests per bot per repo, brief items per day,
   and refinements per bot per week are counters in machine state, checked by `Step`. When a budget is exhausted,
7. **Liveness.** Each bot declares how often it should run. A watcher appends `RunMissed` when a window passes
   without a `Triggered`, and the brief leads with it, so a bot that dies silently is noticed the next morning.

## Keeping the bots aligned

More bots means more ways for them to drift: in what they may do, in what they look at, in how good their output is,
and in whose preferences they follow. Guardrails help with each, as long as they are mechanical. A rule in a prompt
is advice; a rule in `Step` or in `doctor` is a fact.

| Drift | Guardrail | Where it runs |
|:------|:----------|:--------------|
| A bot does something no bot should | The closed effect set: the action does not exist | The type system |
| A bot does something its zone forbids | Zone effect sets, checked in `Step` and again by `doctor` over each bot's config, plug-in mounts and MCP servers | Every `Step`; CI |
| A bot skips a step or loops | One Run machine for every bot. Discoursing at most once | Property tests |
| Two bots cover the same ground | Each bot declares its scope (domain and repos). `doctor` fails on two bots claiming the same domain for the same repo. `brief` reports how often findings from two bots merge | CI; daily brief |
| A bot's output gets worse | Precision from verdicts; calibration against frozen packets; the Policy machine narrows it automatically | Feedback and Calibration loops |
| A bot rewrites its own rules | Refinement ends in a pull request. The contract, the machine definitions and held-out packets are immutable to it | Policy machine; `RefinementPolicy.ImmutablePaths` |
| Bots follow different preferences | Public bots read one human-reviewed `config/engineering-preferences.md`. Every finding records the `policy_commit` and preferences commit it was produced under | Config; ledger |
| Behaviour changes silently between versions | Every event records the bot's policy commit and model id, so a change in output can be traced to a change in input | Ledger |
| Someone outside steers a bot through text it reads | Claims from untrusted input are marked as such; they can raise findings and questions, never writes. Collectors that read it have no shell, credentials or network writes | `Step`; `doctor` over plug-in specs |
| The review queue grows faster than it is read | Drafts and findings expire unread; tasks start only under the open pull request cap; the shepherd shrinks the queue before anything adds to it | `Step`; [overnight.md](overnight.md) |
| A bot keeps raising what was already rejected | Per-category muting, and suppression of claims like three rejected ones | Classifying; Policy machine |
| A bot states something false as fact | A fact-stating notification needs a receipt (a commit, a reproduction, an issue), or it becomes a question | Gating |
| A bot stops running and nobody notices | `RunMissed`, first in the brief | Liveness watcher |

Alignment then reduces to four questions `rig bots doctor` can answer from data: has every bot run on time, does every bot fit its zone, does
any scope overlap, and is every bot's Policy state healthy. A bot that fails one is narrowed or reported, never
trusted on its word.

These are rig-side checks. Diffra.Guardrails is a different thing: rules that steer the shape of tests. The factory
uses Diffra only as typed evidence at the Gating step.

## Hosts

A host loads bots, folds streams, calls `Step` and carries out effects. The machines are the same on every host;
only the executors change.

| Host | Fits |
|:-----|:-----|
| `rig bots run <bot>` | Local development and one-off runs |
| A daemon under systemd on the Linux boxes | The always-on fleet and the overnight lane; the first host |
| An ECS Fargate Spot task per run | Bursts across many repos, scaling to zero between them |
| A Cloudflare Durable Object | The lease store and the ledger at the edge, if `Step` is compiled to WebAssembly |

For the last host, the machines must stay free of reflection, threads and I/O, the same discipline Native AOT
already asks for.
