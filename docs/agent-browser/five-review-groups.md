# Project review groups

The current target in [`config/chatgpt-projects.json`](../../config/chatgpt-projects.json)
has four active review groups. Resultful is covered by Developer Tooling & Design;
its native Project, instructions, chats, historical memory and paused task record
remain available. [Memory index #375](https://github.com/rtkelly13/rig/issues/375)
records the applied audit.

| Group | Repositories | Review emphasis | Canonical memory |
| --- | --- | --- | --- |
| Data | Parquet.SourceGenerator, Arrow.SourceGenerator, Iceberg.NET, Parquet.TypeProvider, parquet-dotnet | Format correctness, interoperability, generated APIs, resource safety and releases | [#376](https://github.com/rtkelly13/rig/issues/376) |
| Diffra | Diffra | Evidence/baseline protocol, architecture, integration and releases | [#363](https://github.com/rtkelly13/rig/issues/363) |
| Developer Tooling & Design | design-system, mermaid-toolkit, rig, github-agentic-workflow-experimentation, blobflags, rtkelly-labs/.github, Resultful/Resultful, Resultful/FluentAssertions.Resultful | Design/accessibility, tooling/workflows, governance, Resultful APIs/compatibility and packaging | [#379](https://github.com/rtkelly13/rig/issues/379) |
| Personal apps and infrastructure | blog, docs, hearth, obsidian-vault, ynab-budget-companion, ProceduralGeneration3DMazes, MySQLEFConcurrencyBug, AWSBatch-MapReduce | Software/configuration, maintainability, CI, deployment and practical next actions | [#378](https://github.com/rtkelly13/rig/issues/378) |

Unqualified data/design/mermaid repositories are under rtkelly-labs; remaining
personal/tooling names are under rtkelly13. All 22 active owned repositories are
covered exactly once. Archived the-vault-system and work/collaborator repositories
remain excluded. c11n is retained without adding a managed review task.

## Four reviews per five-week cycle

Keep the existing five-week recurrences and remaining DTSTARTs at 02:00
Europe/London. Pausing Resultful leaves its old slot quiet; do not compress or
resynchronise the other schedules.

| First cycle | Review |
| --- | --- |
| 2 November 2026 | Data |
| 9 November 2026 | Diffra |
| 16 November 2026 | Quiet week; Resultful's independent task is paused |
| 23 November 2026 | Developer Tooling & Design, including Resultful |
| 30 November 2026 | Personal apps and infrastructure |

Each active task uses `FREQ=WEEKLY;INTERVAL=5;BYDAY=MO;BYHOUR=2;BYMINUTE=0;BYSECOND=0`
with its own DTSTART. Four sessions occur per five-week cycle, at most one in a
week. Each group runs every five weeks. This uses four of the account's observed
five active task slots and leaves one free. Five-hour and shared weekly model
allowance remain separate; spacing does not reserve usage.

## Resultful within the tooling group

Read retained [Resultful memory #377](https://github.com/rtkelly13/rig/issues/377)
before assessing its two repositories; publish new combined reports only to #379.
Keep #377 open and permanent as historical memory and a forwarding pointer.
Do not create a new task or delete its native Project/history.

Establish a Resultful baseline when unassessed. Thereafter deepen it on material
changes, or at least once every three group occurrences (about fifteen weeks).
Track last assessment and next due review in #379. Focus on result semantics,
public API compatibility, packaging and FluentAssertions integration. Quiet
periods need no repeated full audit; uninspected areas keep their old freshness.

## Applied publication verification

Before consolidation, the tooling task's native Run now worker published a
[partial report](https://github.com/rtkelly13/rig/issues/379#issuecomment-6447519232)
and updated #379's marked description. Independent readback confirmed one marker,
preserved outside text, labels and open state. The temporary request-ID block
was removed afterward. This proves the tested publication path; the report is
not a complete assessment of the expanded group or a guarantee of future delivery.
See the [plan/apply/audit guide](project-review-rotation.md) for reconciliation.
