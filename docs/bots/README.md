# Bots — Declarative OSS & Vault Bot Fleet

**ADRs:** [ADR 0029 — Remote server mode & read-only replica](../adr/0029-remote-server-mode-and-readonly-replica.md) · [ADR 0030 — Isolated OSS and vault bot fleet](../adr/0030-isolated-oss-and-vault-bot-fleet.md)  
**Shared contract:** [contract.md](contract.md)

This directory specifies the eight-bot fleet that `rig` manages over Orca to gather high-signal details, diagnostics, and reproducible experiments across `rtkelly-labs` and `Resultful`, stage external research into `obsidian-vault`, and deliver one small, priority-ranked daily escalation list. Bots do not try to do everything autonomously: they default to details and experiments, and only open **evidence-gated draft PRs** (never merged) when a fix or improvement has clear, reproducible proof.

---

## 1. Topology & Three-Tier Data Boundary

```mermaid
flowchart LR
    subgraph Remote["100.66.13.122 (rig server mode · always-on)"]
        subgraph ZoneA["Trust Zone A: Public-Safe Specialists (No Vault Access)"]
            T["triage"]
            S["sentinel"]
            P["perf"]
            Q["testcraft"]
            D["dx-release"]
            A["architect"]
        end

        LEDGER[("rig-shared.db (findings, briefs, triage)")]
        VAULT[("obsidian-vault via open-knowledge")]

        subgraph ZoneB["Trust Zone B: Private Professional (Zero Public Writes)"]
            SC["scout"]
            BR["brief"]
        end

        T --> LEDGER
        S --> LEDGER
        P --> LEDGER
        Q --> LEDGER
        D --> LEDGER
        A --> LEDGER

        SC --> VAULT
        SC --> LEDGER
        LEDGER --> BR
        VAULT --> BR
        BR --> LEDGER
    end

    subgraph Mac["MacBook Air (Personal Tier + rig client mode)"]
        HEARTH[("hearth primary DB")]
        REPLICA[("Read-Only Offline Replica")]
        GDRIVE[("Personal Google Drive Backups")]
        UI["Orca Bot Chat + rig web /ops/brief"]

        LEDGER -->|"ETag gzip snapshot pull"| REPLICA
        REPLICA -->|"Daily verified copy"| GDRIVE
        BR -->|"Daily Top-5 Ping"| UI
    end
```

### Data Tiers

| Tier | Contents | Where It Lives | Hard Rule |
| :--- | :--- | :--- | :--- |
| **1. Personal** | `hearth` DB, Personal Google Drive | **MacBook Air only** | Never synced to `100.66.13.122`; unreachable by any bot |
| **2. Private Professional** | `obsidian-vault` (engineering preferences, research, notes) | `100.66.13.122` (Zone B via `open-knowledge`) + Mac | **Never leaked** to public repos, issues, or PRs; invisible to Zone A |
| **3. Public OSS / Dev Tooling** | `rig-shared.db`, `rtkelly-labs` (12 repos), `Resultful` (2 repos), Zone A bots | `100.66.13.122` (primary) + Mac (client + read-only offline replica) | Zone A bots read only repo state, `rig` policies, and human-reviewed `config/engineering-preferences.md` |

---

## 2. The Eight-Bot Roster

All eight bots run on `100.66.13.122` so scheduled work runs reliably regardless of whether the MacBook Air is awake. Every specialist evaluates in complete isolation (`--fresh-session`, zero cross-bot reading or messaging).

### Trust Zone A — Public-Safe OSS Specialists

Scope defaults to all active `rtkelly-labs` and `Resultful` repositories in [`config/managed-projects.json`](../../config/managed-projects.json).

| Bot | Isolated Concern | Cadence | Precheck Gate (`rig bots precheck`) | Default Output & Evidence-Gated Draft PRs | Draft PR Cap |
| :--- | :--- | :--- | :--- | :--- | :---: |
| **`triage`** | Daily PR & issue triage + obvious fixes | Daily `06:00` | New/updated PR, issue, CI failure, or unresolved review thread since last watermark | Details, priority labels (`P0`–`P3`), repro notes; **draft PR** (`bot/triage/*`) only when an obvious failure has a verified, passing local fix | `2` / repo |
| **`sentinel`** | Security, supply chain, workflow pinning & licenses | Daily `06:15` (alerts) + Weekly Mon `03:00` (deep) | New CVE/CodeQL/Socket/Dependabot alert, dependency/workflow diff, or weekly due | Security findings, minimal repros & impact details; **draft PR** (`bot/sentinel/*`) only for proven, narrow fixes (e.g. verified 40-char Action SHA pin, targeted CVE bump, or clear bounds check with failing test) | `1` / repo |
| **`perf`** | Allocations, hot paths, incremental generators & bundle size | Weekly Tue `03:00` (or hot-path commit) | Source diff in hot-path modules (`Lake.*`, `*.SourceGenerator`, `Resultful`, `design-system`, `mermaid-toolkit`) or weekly due | Benchmark/profile measurements & isolated perf experiments; **draft PR** (`bot/perf/*`) only with measured before/after benchmark proof and passing tests | `1` / repo |
| **`testcraft`** | Concise, high-signal testing ([test-quality.md](../test-quality.md) & `Diffra.Guardrails`) | Weekly Wed `03:00` (repo rotation) | Test-suite diff or repo rotation due | Test-quality audit & mutation/runtime experiments; **draft PR** (`bot/testcraft/*`) scoped to one module when before/after runtime and fault-detection evidence is proven | `1` / repo |
| **`dx-release`** | Public API SemVer, docs, `repo-governance`, packaging & estate DAG lag | Weekly Thu `03:00` (or pre-release) | Public API diff, unreleased commits on `main`, `repo-governance` drift, or downstream package lag | SemVer/API diff details, release readiness & DAG lag report; **draft PR** (`bot/dx-release/*`) for mechanical doc/metadata/governance drift with clean checks | `1` / repo |
| **`architect`** | Future change paths with authoritative online guidance | Weekly Fri `03:00` (domain rotation) | Qualified architectural/dependency shift, new upstream spec/runtime release, or rotation due | Option matrices ("do nothing / incremental / redesign" with official citations) & small isolated spike experiments (referencing [project-reviews](../project-reviews/README.md) memory issues); advisory only — no repo PRs | `0` |

### Trust Zone B — Private Professional & Daily Briefing

| Bot | Isolated Concern | Cadence | Precheck Gate | Write Envelope |
| :--- | :--- | :--- | :--- | :--- |
| **`scout`** | Hacker News & curated release/spec feeds → vault staging | Daily `07:00` | Deterministic feed fetch returns >= 1 unseen candidate after URL/title deduplication | Writes **only** to `obsidian-vault` staging folder via `open-knowledge` (`rig vault`-lint-clean) + emits `BotFinding` picks; **zero GitHub writes** |
| **`brief`** | Vault-aligned prioritization, deduplication & Daily Top-5 escalation | Daily `08:00` | Unreported findings in `rig-shared.db` or active `P0`/`P1` items | Reads all findings from `rig-shared.db` + preferences from `obsidian-vault`; writes `daily_briefs` + posts capped **Top-5** to **Orca Bot Chat** (mirrored in `rig web` `/ops/brief`); optional draft PR in private `rtkelly13/rig` for sanitized `config/engineering-preferences.md`. **Zero public GitHub writes** |

---

## 3. Declarative Configuration (`config/bots.json`)

Following [target-architecture.md](../target-architecture.md), policy and topology live as validated data in `config/bots.json` — never hard-coded in C# feature code.

```json
{
  "schema_version": 1,
  "default_environment": "100.66.13.122",
  "timezone": "Europe/London",
  "contract_path": "docs/bots/contract.md",
  "public_preferences_path": "config/engineering-preferences.md",
  "daily_brief": {
    "max_items": 5,
    "max_scout_items": 2,
    "delivery": ["orca-bot-chat", "rig-web"]
  },
  "bots": [
    {
      "id": "triage",
      "trust_zone": "public-sdlc",
      "environment": "100.66.13.122",
      "policy_path": "docs/bots/triage.md",
      "agent": "claude",
      "orgs": ["rtkelly-labs", "Resultful"],
      "fresh_session": true,
      "allowed_mcp": ["rig-ops"],
      "forbidden_mcp": ["open-knowledge"],
      "write_envelope": {
        "github_draft_pr": true,
        "branch_prefix": "bot/triage/",
        "max_open_draft_prs_per_repo": 2,
        "allow_merge": false
      },
      "automations": [
        {
          "name": "Daily OSS Triage",
          "trigger": "daily",
          "time": "06:00",
          "precheck": "rig bots precheck triage"
        }
      ]
    }
  ]
}
```

---

## 4. `rig bots` CLI & `rig web` Surface

Consistent with [target-architecture.md](../target-architecture.md) (`desired → observed → plan → apply`):

| Command / Route | Role | Notes |
| :--- | :--- | :--- |
| `rig bots eval --suite <dir> --policy <file> --runner <cmd> [--json]` | **Implemented.** Evaluate a policy file against frozen `dev/*.json` and `held-out/*.json` packets | Exit `0` when all hard gates pass, `1` on hard-gate failure, `2` on invalid input |
| `rig bots refine --bot <id> --suite <dir> --policy <file> --ledger <ndjson> --runner <cmd> --proposer <cmd> [--apply] [--json]` | **Implemented.** Bounded autonomous refinement loop (`Measure → Propose (dev only) → Constitution Guard → Dev Fast-Fail → Held-Out Gate → Judge → Ledger`) | Dry-run by default; `--apply` records ledger entries and writes soft-policy winners while routing structural winners to evidence-gated Draft PRs |
| `rig bots ledger --ledger <ndjson> [--bot <id>] [--json]` | **Implemented.** Inspect recorded hypotheses and outcomes from the append-only NDJSON ledger | Prevents retrying previously rejected hypotheses |
| `rig bots doctor --manifest <path> [--json]` | **Implemented.** Validate `config/factory-modules.json` trust zones, isolation rules, and anti-sycophancy caps | Exits `1` on any trust-zone violation (e.g. Zone A with `open-knowledge` or private mounts; Zone B with public GitHub writes; `max_discourse_rounds > 1`) |
| `rig bots review --manifest <path> --repo <slug> --ref <ref> [--diff <file>] [--json]` | **Implemented.** Run 4-stage silent-collector quorum review via `ISoftwareFactory` | Blind collectors → `IDecisionClassifier` (`Jev`/`Kev`) correlation & binary gates → weighted quorum → max 1-round anonymized `SPLIT` dissent |
| `rig bots sync [--dry-run \| --apply]` | Planned (Phase 2). Plan and idempotently apply platform schedules & triggers via module adapters | Reconciles `systemd --user` timers or optional Orca automations |
| `rig bots precheck <bot>` | Planned (Wave 1). Deterministic zero-LLM readiness gate for Orca's `--precheck` | Exit `0` to run, exit `1` to skip (`skipped_precheck`) when nothing qualifies |
| `rig bots brief [--db <path>] [--replica <path>] [--max 5] [--json]` | **Implemented.** Render the capped Daily Top-N escalation list + Tricorder `<10%` collector health | Supports both live DB and `--replica` read-only offline mode; preserves P0 overflow |
| `rig bots feedback --cluster <id> --verdict accept\|reject\|snooze [--note <text>] [--db <path>] [--json]` | **Implemented.** Record Tricorder Accept/Reject/Snooze verdict for a surfaced cluster | Feeds per-collector false-positive rates back into `brief` and `rig bots refine` |
| `rig tools db pull --remote <url> [--replica <path>] [--backup-dir <dir>] [--json]` | **Implemented.** Pull an `ETag`-gated gzipped snapshot from `GET /api/db/snapshot` | Verifies `PRAGMA integrity_check`, atomically swaps local read-only replica, and optionally writes pruned copies into Personal Google Drive |
| `rig web` `/api/ops/brief` & `/api/ops/brief/feedback` | **Implemented.** HTTP endpoints backing `/ops/brief` | Returns Daily Top-N + Tricorder collector health and records Accept/Reject/Snooze verdicts |

---

## 5. Phased Implementation Plan

1. **Wave 1 — Storage Split, Replica & Core Loop:**
   - Split `rig-shared.db` from machine-local `rig.db` + add `GET /api/db/snapshot`, `rig tools db pull`, offline read-only replica fallback, and Mac → Personal Google Drive backup job ([ADR 0029](../adr/0029-remote-server-mode-and-readonly-replica.md)).
   - Add `bot_findings` and `daily_briefs` migrations in `rig-shared.db`, `IOrcaBotsPort` + `FakeOrcaBots`, `config/bots.json`, `rig bots doctor|sync|precheck|findings|brief`, and `/ops/brief` in `rig web`.
   - Enable Wave 1 bots: **`triage`**, **`sentinel`**, **`scout`**, **`brief`**.
2. **Wave 2 — Engineering Craft & Release Health:**
   - Write per-bot policies (`docs/bots/testcraft.md`, `docs/bots/perf.md`, `docs/bots/dx-release.md`) and enable **`testcraft`**, **`perf`**, **`dx-release`**.
3. **Wave 3 — Strategic Roadmap & Review Consolidation:**
   - Write `docs/bots/architect.md`, enable **`architect`**, and decide whether it feeds or supersedes the weekly ChatGPT Work schedules in [docs/project-reviews/](../project-reviews/README.md).
