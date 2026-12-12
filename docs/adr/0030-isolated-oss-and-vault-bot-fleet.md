# ADR 0030: Isolated OSS and Vault Bot Fleet Managed Declaratively in `rig`

- **Status:** Proposed
- **Applies to:** `config/bots.json`, `docs/bots/`, `Rig.Core.Bots`, `Rig.Cli.Bots`, `Rig.Web` (`/ops/brief`)
- **Related:** [ADR 0029](0029-remote-server-mode-and-readonly-replica.md), [target-architecture.md](../target-architecture.md), [ai-utilisation.md](../open-source/ai-utilisation.md), [test-quality.md](../test-quality.md), [project-reviews/README.md](../project-reviews/README.md)

## Context

The personal open-source estate spans `rtkelly-labs` (12 repositories across .NET data libraries, Roslyn source generators, quality/diff tooling, and TypeScript/React packages) and `Resultful` (2 functional .NET repositories), all declared in [`config/managed-projects.json`](../../config/managed-projects.json). Maintaining them at high craft involves distinct, ongoing SDLC concerns:

- **Primary goal: details and reproducible experiments, not autonomous maintenance:** The fleet exists to surface crisp diagnostics, measurements, and reproducible experiments so a human maintainer makes fast, high-leverage decisions — not to autonomously rewrite repositories. Draft PRs are an **evidence-gated escalation**, never the default output.
- Daily PR and issue triage, plus diagnostics and obvious mechanical fixes when backed by clear proof.
- Security, supply-chain, workflow-pinning, and license/SPDX auditing.
- Performance, allocation, incremental-generator cacheability, and bundle-size review.
- Test conciseness and fault-detection quality (per [test-quality.md](../test-quality.md) and `Diffra.Guardrails`).
- Public API SemVer compatibility, documentation parity, repo governance, and NuGet/npm release readiness.
- Evaluating future architectural paths using authoritative online guidance.
- Scanning external sources (Hacker News, spec/release feeds) to stage curated professional notes into `obsidian-vault`.
- Surfacing a small, priority-ranked daily escalation list informed by engineering preferences recorded in `obsidian-vault`.

Three constraints shape the architecture:

1. **Evaluation independence:** Running all OSS concerns inside one generalist bot causes context anchoring, diluted rubrics, and broad write permissions. Each concern should be evaluated independently and in isolation.
2. **Non-leakage of `obsidian-vault`:** `obsidian-vault` holds private professional knowledge (engineering preferences, research, notes — distinct from personal data in `hearth` and Google Drive, which stay Mac-only). It must never leak into public `rtkelly-labs` or `Resultful` repositories, issues, or pull requests, including via prompt injection from untrusted GitHub content.
3. **Human accountability:** [ai-utilisation.md](../open-source/ai-utilisation.md) strictly prohibits autonomous bot PRs merged without human review; a human maintainer remains 100% accountable for every merged change.

## Decision

1. **Run eight independent Orca bots across two enforced Trust Zones on the always-on remote dev host (`100.66.13.122`).**

   - **Trust Zone A — Public-Safe OSS Specialists** *(zero `obsidian-vault` or `open-knowledge` access; read only repo code, GitHub state, `rig` policies, and an optional human-reviewed `config/engineering-preferences.md`)*:
     1. **`triage`** — Daily PR/issue triage (`rig triage refresh`, labels, review threads, stale checks) and draft PRs for obvious mechanical fixes (formatting, lint, trivial CI breaks).
     2. **`sentinel`** — Security, supply-chain, CodeQL/Socket/Qodana/Dependabot/zizmor alerts, 40-char Action SHA pinning, untrusted-input parsing bounds, and license/SPDX compliance.
     3. **`perf`** — .NET allocations/`Span<T>`/AOT readiness, `IIncrementalGenerator` cacheability, hot-path regressions, and frontend bundle footprint.
     4. **`testcraft`** — Test conciseness and quality audits grounded in [test-quality.md](../test-quality.md) and `Diffra.Guardrails` (redundant/slow/flaky suites, pseudo-tested functions, property/contract replacements).
     5. **`dx-release`** — Public API SemVer risk, README/`rtkelly-labs/docs` drift, `rig repo-governance status`, NuGet/npm OIDC release readiness, and cross-repo estate DAG lag.
     6. **`architect`** — Future change paths and option matrices grounded in authoritative online specifications and existing [project-reviews](../project-reviews/README.md) canonical memory issues.

   - **Trust Zone B — Private Professional / Vault** *(attached to `open-knowledge` on `obsidian-vault`; zero public GitHub write access and zero arbitrary outbound write tools)*:
     7. **`scout`** — Daily scan of Hacker News and curated release/spec feeds; deduplicates against `obsidian-vault` and stages `rig vault`-lint-clean Markdown notes in the vault's staging folder.
     8. **`brief`** — Daily private synthesizer (`08:00` Europe/London). Reads the independent findings ledger produced by Zone A + `scout`, ranks and deduplicates against private preferences in `obsidian-vault`, produces **one capped Daily Top-5 escalation list** delivered to **Orca Bot Chat + `rig web` (`/ops/brief`)**, and periodically proposes PRs to refresh the sanitized `config/engineering-preferences.md` in private `rig`.

2. **Enforce strict evaluation isolation through a typed Findings Ledger.**
   - Every Zone A specialist runs with `--fresh-session` in its own Orca bot identity and **cannot read other specialists' findings or message sibling bots** during evaluation.
   - All bots emit validated `BotFinding` JSON records (stable `finding_id`, domain, repo, subject, `P0`–`P3` severity, confidence, verifiable evidence, proposed action, optional draft PR/branch ref, revisit trigger) into `rig-shared.db` ([ADR 0029](0029-remote-server-mode-and-readonly-replica.md)).
   - Only `brief` reads across all bots' findings to deduplicate, re-rank by vault preferences, and enforce the daily escalation cap.

3. **Default to details and experiments; gate Draft PRs on sufficient evidence (`AI_POLICY.md`).**
   - **Default output is details + experiments:** Every Zone A specialist primarily produces verified diagnostics, measurements, or reproducible experiments (repros, benchmarks, test-quality probes, option matrices) rather than attempting to "do everything" autonomously.
   - **Evidence-gated Draft PRs:** A Zone A bot may open a **draft pull request** on a `bot/<bot>/<slug>` branch **only when it meets the evidence bar** in [contract.md](../bots/contract.md#4-evidence-gated-draft-prs--human-accountability):
     1. Primary reproducible evidence (failing check/repro, measured before/after benchmark or test-quality gain, deterministic CVE/SHA/lint/governance finding).
     2. High confidence and narrow, self-contained scope (no speculative architecture rewrites).
     3. Local repository quality gates pass cleanly (tests, formatting, type checks, `ls-lint`).
     4. Within the per-repo open draft PR cap (max 1–2 open draft PRs per bot per repo).
   - **Never merge or approve:** No bot may mark a PR ready for review, submit an approving review, or merge.
   - `scout` writes only to the `obsidian-vault` staging folder via `open-knowledge`.
   - `brief` writes only to `daily_briefs` in `rig-shared.db`, its Orca Bot Chat delivery, and optional draft PRs to private `rtkelly13/rig` for `config/engineering-preferences.md`.

4. **Manage the entire fleet declaratively in `rig` (`desired → observed → plan → apply`).**
   - Desired state lives in `config/bots.json` plus versioned policy files in [`docs/bots/`](../bots/README.md) (`contract.md` and one `<bot>.md` per bot). Policies change only through reviewed `rig` PRs; bots never edit their own policy.
   - A new `rig bots` CLI area (`Rig.Core.Bots`, `Rig.Cli.Bots`) implements:
     - `rig bots doctor [--json]` — compares desired config/policies against live Orca bots and automations through a narrow `IOrcaBotsPort` (tested with `FakeOrcaBots`), and **hard-fails** on trust-zone violations (any Zone A bot with `open-knowledge` or vault path access; any Zone B bot with public GitHub write access; missing `--fresh-session`).
     - `rig bots sync [--dry-run | --apply]` — idempotently reconciles Orca automations, schedules, `--precheck` commands, tools, and prompts.
     - `rig bots precheck <bot>` — deterministic, zero-LLM gate wired into Orca's `--precheck` hook so unchanged repos skip (`skipped_precheck`) at zero token cost.
     - `rig bots findings` / `rig bots brief` — inspects the findings ledger and latest Top-5 escalation list; `rig web` renders the same view at `/ops/brief` (including read-only offline replica fallback on Mac per [ADR 0029](0029-remote-server-mode-and-readonly-replica.md)).

5. **Roll out in three waves.**
   - **Wave 1 (Foundation + Core Loop):** `rig-shared.db` findings/brief tables, `rig bots doctor/sync/precheck`, `/ops/brief`, and bots `triage`, `sentinel`, `scout`, `brief`.
   - **Wave 2 (Craft & Velocity):** `testcraft`, `perf`, `dx-release`.
   - **Wave 3 (Strategy):** `architect`, integrated with or succeeding the weekly ChatGPT Work schedules in [docs/project-reviews/](../project-reviews/README.md).

## Consequences

- Every OSS discipline gets a focused, unbiased evaluation without cross-bot anchoring or prompt bloat.
- The vault non-leakage boundary is mechanically checked by `rig bots doctor` in CI and before every sync, not left to prompt reminders alone.
- Human attention is bounded to a single capped daily Top-5 list in Orca Bot Chat and `rig web` (`/ops/brief`), while all raw specialist findings remain inspectable on demand.
- Deterministic `--precheck` gating prevents daily token burn across quiet repositories.
- `rig` gains one new feature area (`Rig.Core.Bots` / `Rig.Cli.Bots`) and one new port (`IOrcaBotsPort`) consistent with [target-architecture.md](../target-architecture.md), keeping `Rig.Architecture.Tests` acyclic and command ownership tracked in `config/command-ownership.json`.
