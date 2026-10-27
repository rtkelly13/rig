# Five scheduled review groups

The target in [`config/chatgpt-projects.json`](../../config/chatgpt-projects.json)
splits Personal's tooling scope into a fifth group using the existing Design
System project identity. Preserve its chats and visible name, and keep c11n.
The [memory index #375](https://github.com/rtkelly13/rig/issues/375) records the
latest provider audit; the configuration itself is desired state.

| Group | Repositories | Review emphasis |
| --- | --- | --- |
| Data formats and generators | Parquet.SourceGenerator, Arrow.SourceGenerator, Iceberg.NET, Parquet.TypeProvider, parquet-dotnet | Format correctness, interoperability, generated APIs, hostile input/resource safety and releases |
| Diffra | Diffra | Evidence/baseline protocol, architecture, stacked integration and release readiness |
| Resultful | Resultful/Resultful, Resultful/FluentAssertions.Resultful | Result semantics, public API, testing integration, compatibility and packaging |
| Developer tooling and design | design-system, mermaid-toolkit, rig, github-agentic-workflow-experimentation, blobflags, rtkelly-labs/.github | Design/accessibility, tooling reliability, workflows, governance and developer experience |
| Personal apps and infrastructure | blog, docs, hearth, obsidian-vault, ynab-budget-companion, ProceduralGeneration3DMazes, MySQLEFConcurrencyBug, AWSBatch-MapReduce | Software/configuration health, maintainability, CI, deployment and practical next actions |

Unqualified data/design/mermaid repositories are under rtkelly-labs; the remaining
personal/tooling names are under rtkelly13. These groups cover 22 active owned
repositories once each. Archived the-vault-system stays excluded. Work and
collaborator repositories outside these owners remain out of scope.

Each group gets its own native project context, tailored copy, fixed permanent
rig memory issue and scheduled task. Descriptions hold active memory; dated
comments preserve complete reports. Reuse the current Data, Diffra, Resultful
and Personal identities and split their existing copy without losing history.
The fifth uses Design System's identity with a tailored tooling/design task;
c11n is preserved as an existing context and does not add a sixth active task.

## Slow, evenly spaced cadence

Use a five-week rotation: one group runs each Monday at 02:00 Europe/London,
with each individual task recurring every five weeks. Stagger the five DTSTARTs
by one week. First cycle:

| Date | Group |
| --- | --- |
| 2 November 2026 | Data |
| 9 November 2026 | Diffra |
| 16 November 2026 | Resultful |
| 23 November 2026 | Developer tooling and design |
| 30 November 2026 | Personal apps and infrastructure |

Each task uses `FREQ=WEEKLY;INTERVAL=5;BYDAY=MO;BYHOUR=2;BYMINUTE=0;BYSECOND=0`
with its own original DTSTART. This gives five active schedules, one review run
per week, no more than one on any date, and seven days between starts. The next
Data run would be 7 December, followed by the next group each week. This is an
interval rotation, not a fifth-Monday-of-the-month rule that skips some months.

The account's native scheduler reported a five-active-task cap during setup.
Five groups use all those slots. The five-hour and shared weekly usage limits
are separate: overnight timing creates spacing but does not guarantee allowance.
Do not activate the fifth task before checking the live active count and updating
the Personal task's scope to prevent duplicate coverage.

Review changes first, then investigate the highest-value changed, unverified or
overdue area deeply. Record unknowns and deferred work; do not repeat an unchanged
audit merely to fill the schedule. Personal reviews cover software/configuration,
not unrelated personal records or financial transactions.

## Memory issues and completion criteria

All five groups have open permanent trackers: [Data #376](https://github.com/rtkelly13/rig/issues/376),
[Diffra #363](https://github.com/rtkelly13/rig/issues/363),
[Resultful #377](https://github.com/rtkelly13/rig/issues/377),
[Developer Tooling & Design #379](https://github.com/rtkelly13/rig/issues/379), and
[Personal #378](https://github.com/rtkelly13/rig/issues/378).
Retained repository trackers link to their canonical group and do not imply
additional active schedules. [Index #375](https://github.com/rtkelly13/rig/issues/375)
records the applied/proposed boundary.

Completion requires applying the five-group scope and cadence to the target file,
native Project instructions and saved task prompts; reading back all five task
identities, recurrences, timezones and project membership; confirming legacy
tasks stay paused and no repository appears in two active scopes; and verifying
an unattended run publishes a report comment and updates its marked description
without losing human notes or previous complete-report pointers. Record the run
and resulting issue links. A successful one-off comment alone does not establish
that full publication path. The workflow PR must also pass CI and land through
the repository's normal PR process.

## Applied audit — 2026-10-27

All five recurring tasks are enabled, the three legacy tasks remain paused,
and the exact five-week recurrences/start dates/timezone were read back through
native Automations tools. A fresh Scheduled UI showed all five active. All five
Project contexts match their rendered repository scopes; c11n is unchanged.
The fifth retains the existing Design System identity and its review chat.

The scheduled worker's native Run now verification published a
[partial report](https://github.com/rtkelly13/rig/issues/379#issuecomment-6447519232)
and updated #379's managed description. Independent GitHub readback confirmed
both writes, one report marker, preserved outside text, labels and open state.
This proves that publication path for the tested worker; full group assessments
and future calendar delivery remain work for the scheduled rotations.
