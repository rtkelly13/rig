# Skills Catalog

The repository has one canonical skills engine: `shared_utilities.skills`. The older `devenv`
entrypoints are compatibility adapters and must not implement discovery, parsing, or symlink
installation themselves.

## Catalog policy

`config/upstream-skills.json` controls what is vendored locally. `config/skills-allowlist.json`
controls what is exposed globally to agent CLIs. This separation keeps source packages available
without loading every description into every agent's skill catalog.

The initial allowlist exposes 77 skills. It keeps the core planning, review, testing, browser,
React, .NET, database, observability, Redis, SEO, and deployment workflows while excluding
specialized or broad skills that compete with a retained alternative.

For a targeted pass, temporarily expose hidden skills without editing the permanent allowlist:

```bash
uv run workspace skills sync --only react-best-practices --dry-run
uv run workspace skills sync --only obsidian-markdown --only obsidian-cli
uv run workspace skills sync --all --dry-run
```

`--only` is additive and does not prune the normal catalog. `--all` exposes every discovered
skill and uses normal mirroring; use `--dry-run` first when expanding the catalog. Both options
are reversible overlays recorded in `~/.config/devenv/skill-activations.json`; run
`workspace skills deactivate --all` after the targeted pass to restore the curated catalog.

Equivalent explicit commands are available when the intent should be visible in automation:

```bash
uv run workspace skills activate --only react-best-practices
uv run workspace skills deactivate --only react-best-practices
uv run workspace skills activate --all
uv run workspace skills deactivate --all
```

## Family review

| Family | Retained | Excluded or deferred | Decision |
|---|---|---|---|
| Planning and delivery | `architect`, `writing-plans`, `executing-plans`, `subagent-driven-development`, `verification-before-completion`, `using-git-worktrees`, `finishing-a-development-branch` | — | Complementary lifecycle stages. |
| Review and diagnosis | `code-review`, `blast-radius`, `interrogate`, `systematic-debugging`, `crap-analysis` | `grilling`, `triage`, `retro` | Keep distinct evidence/review modes; defer conversational variants. |
| Design and domain | `codebase-design`, `domain-modeling`, `api-design`, `api-design-principles`, `principle-type-system-discipline`, `principle-boundary-discipline` | — | Different abstraction levels; API skills should be revisited if trigger collisions appear. |
| React and UI | `react-patterns`, `react-doctor`, `improve-react`, `frontend-design`, `ui-ux-pro-max`, `anti-ui-slop`, `web-design-guidelines`, `tailwind-patterns` | `react-best-practices`, `react-component-performance`, `vercel-composition-patterns` | Keep audit, architecture, and visual/UI concerns; defer overlapping performance/composition guides. |
| Observability | `observability-engineer`, `observability-service-reliability`, `observability-sre-triage`, `otel-collector`, `otel-instrumentation`, `otel-semantic-conventions`, `redis-observability`, Elastic query/index/ESQL/health skills | `grafana-dashboards` | Retained skills are either stack-specific or operationally distinct. Grafana is deferred pending use. |
| Databases | `database-performance`, `efcore-patterns`, `postgres`, `postgres-best-practices`, `mysql`, `testcontainers-integration-tests` | — | Keep runtime/database-specific guidance; reassess generic performance after usage data. |
| Redis | `redis-core`, `redis-connections`, `redis-search`, `redis-observability` | — | Distinct data modeling, client, search, and operations concerns. |
| Web and content | `agent-browser`, `defuddle`, `webapp-testing`, `visual-explainer`, `schema-markup`, SEO skills, `technical-writing`, `unslop` | `landing-page-generator` | Keep reusable research/content primitives; defer marketing-specific generation. |
| Deployment and integrations | `vercel-cli-with-tokens`, `vercel-optimize`, `stripe-integration`, `auth-implementation-patterns`, `saas-multi-tenant`, `inngest`, `mcp-builder` | `deploy-to-vercel` | Token-based Vercel management subsumes the generic deployment trigger. |

## Review rules

- Add a skill to the allowlist only when it has a distinct user intent or required domain.
- Prefer one broad skill plus narrow specialists over several broad trigger descriptions.
- Keep excluded packages vendored until a usage review proves they are unnecessary.
- Re-run catalog metrics whenever upstream vendors are updated.
