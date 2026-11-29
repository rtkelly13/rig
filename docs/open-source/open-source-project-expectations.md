# Open Source Project Expectations

This document is the authoritative **hub specification and operational handbook** for establishing, configuring, governing, and maintaining open-source repositories across the personal (`rtkelly13/*`) and organization (`rtkelly-labs/*`) estates.

It captures the hard-won architectural patterns, failure modes, tooling invariants, and estate-wide automation standards developed across our polyglot codebases (.NET, TypeScript/React, Python).

---

## Table of Contents

1. [Architectural Philosophy](#1-architectural-philosophy)
2. [The 9 Foundational Repository Conventions](#2-the-9-foundational-repository-conventions)
3. [Script Language Policy & Filesystem Governance (`ls-lint`)](#3-script-language-policy--filesystem-governance-ls-lint)
4. [Git Strategy, Branching & Merge Automation](#4-git-strategy-branching--merge-automation)
5. [CI/CD Quality Gates & Pipeline Architecture](#5-cicd-quality-gates--pipeline-architecture)
6. [Automated Code Review & PR Defense](#6-automated-code-review--pr-defense)
7. [Community Health, Contributor Guides & Code of Conduct](#7-community-health-contributor-guides--code-of-conduct)
8. [Structured Issue Forms & Pull Request Templates](#8-structured-issue-forms--pull-request-templates)
9. [Statement of AI Utilisation Across Estate Projects](#9-statement-of-ai-utilisation-across-estate-projects)
10. [Estate-Wide Governance CLI & Alignment Workflows](#10-estate-wide-governance-cli--alignment-workflows)
11. [Repository Bootstrap & Verification Checklist](#11-repository-bootstrap--verification-checklist)

---

## 1. Architectural Philosophy

### Declarative Governance over Manual Memory
Developer discipline decays over time; manual checklists fail under pressure. Every architectural standard in an open-source repository must be:
1. **Machine-checkable** via static linters or CLI assertions.
2. **Hard-gated** in CI via pull request checks or GitHub rulesets.
3. **Centrally tracked** in estate configuration to detect drift across repos.

### The Zero-Noise Invariant
A repository should be strictly self-describing. Root folders must not become dumping grounds for scratch files, ad-hoc one-off scripts, machine-local state, or unindexed assets. If a file exists in the repository, its format, naming convention, and purpose are declared and validated.

### Deterministic Contributor & Agent Environment
AI coding assistants and external human contributors must operate within clear, mechanically bounded perimeters:
- Toolchains and script runtimes are constrained strictly to the repository's native stack.
- Working trees and temporary files are quarantined into gitignored directories.
- Automated code reviews provide immediate, objective feedback before human triage.

---

## 2. The 9 Foundational Repository Conventions

Every repository across the estate adheres strictly to the 9 Core Conventions codified in [`AGENTS.md`](../../AGENTS.md):

| # | Convention | Implementation & Gate | Why It Exists |
| :--- | :--- | :--- | :--- |
| **1** | **Squash Merge Only** | Enforced in GitHub repo settings and branch protection rulesets. | Eliminates messy branch histories, checkpoint commits, and rebase noise; keeps `main` bisectable. |
| **2** | **Delete Branch on Merge** | Enforced in GitHub repo settings (`delete_branch_on_merge: true`). | Keeps the remote repository clean and prevents stale tracking branches from cluttering remotes. |
| **3** | **Linear History** | Enforced in GitHub rulesets (`required_linear_history: true`). | Disallows merge commits; guarantees every commit on `main` represents a single squash or fast-forward. |
| **4** | **Direct Push Protection** | Enforced in GitHub rulesets (`enforcement: active`, direct pushes blocked). | All code enters `main` via PR with passing CI checks. (Force pushes permitted for emergency rollbacks). |
| **5** | **Local Temp & Worktree Containment** | Root `/temp/`, `.temp/`, and `/.worktrees/` strictly in `.gitignore`. | Quarantines scratch files, local SQLite/DuckDB databases, and agent worktrees from polluting git diffs. |
| **6** | **Gitignored Local TODO File** | Root `TODO.md` and `todo.md` strictly declared in `.gitignore`. | Allows human and agent developers to track in-flight tasks locally without accidental check-ins. |
| **7** | **Auto-Merge Enabled** | Enabled in repository settings (`allow_auto_merge: true`). | Allows clean, approved PRs to merge automatically as soon as required status checks pass. |
| **8** | **Pinned Action SHAs** | Enforced in CI via `ls-lint` / CI gate integrity linters. | Eliminates supply-chain tampering and unexpected upstream breaking changes in GitHub Actions. |
| **9** | **Script Language Policy** | Enforced by `.ls-lint.yml` (existence rules and extension allowlists). | Prohibits alien script runtimes (e.g. ad-hoc Python scripts in C# repos, bash/powershell everywhere). |

---

## 3. Script Language Policy & Filesystem Governance (`ls-lint`)

> [!IMPORTANT]
> Comprehensive rule mechanics and multi-case rules are detailed in [**Filesystem & Filename Governance (`ls-lint`)**](../repo-governance/filesystem-and-filename-governance.md).

### The "Alien Scripting" Problem
LLM agents frequently exhibit a strong bias toward generating quick `.py` or shell (`.sh`, `.ps1`) helper scripts to perform file operations, transformations, or data generation. In specialized ecosystems (such as .NET C# or TypeScript/React repos), this creates significant operational hazards:
- Introduces unmanaged runtime dependencies (requiring Python/Node runtimes on build machines that do not have them).
- Shell scripts fail cross-platform (e.g. bash scripts lacking POSIX parity on Windows; PowerShell failing on Linux/macOS runners).
- Fragmentation of domain logic into uncompiled, untyped sidecar files.

### Approved Script Stack by Ecosystem

```mermaid
flowchart TD
    Repo[Repository Ecosystem] --> DotNet[.NET / C# Repos]
    Repo --> Node[TypeScript / Node Repos]
    Repo --> Py[Python Repos]
    
    DotNet --> DotNetScript["C# Standalone (.cs)<br/>~/.dotnet/dotnet run scripts/Tool.cs"]
    Node --> NodeScript["TypeScript / JavaScript (.ts, .mjs)<br/>pnpm tsx scripts/tool.ts"]
    Py --> PyScript["Python (.py) via uv<br/>uv run scripts/tool.py"]

    style DotNetScript fill:#e1f5fe,stroke:#0288d1
    style NodeScript fill:#e8f5e9,stroke:#388e3c
    style PyScript fill:#fff3e0,stroke:#f57c00
```

- **.NET Repositories** (`Parquet.SourceGenerator`, `Iceberg.NET`, `Resultful`):
  - Scripts in `scripts/` MUST be C# files (`.cs`), executed via .NET 10 file-based scripting:
    ```bash
    dotnet run scripts/GenerateReport.cs
    ```
- **Node / TypeScript Repositories** (`design-system`, `mermaid-toolkit`):
  - Scripts MUST be `.ts`, `.js`, or `.mjs`, executed via `pnpm` or `node`.
- **Python Repositories** (`rig`):
  - Scripts MUST be `.py`, executed strictly via `uv run` (direct execution of `python` or `python3` is blocked).
- **Estate-Wide Rule**: Shell scripts (`.sh`, `.bash`, `.zsh`, `.ps1`, `.psm1`) are **strictly prohibited** in all repositories.

### Filesystem Governance via `ls-lint`
Every repository maintains a root `.ls-lint.yml` file asserting:
1. **Directory and file casing**: Enforces idiomatic naming (`kebab-case` for web, `PascalCase` for .NET source, `snake_case` for Python).
2. **Extension allowlists**: Restricts file extensions within specific directories (e.g. only `.cs` in `scripts/`).
3. **Explicit existence bans**: Declares `exists: 0` for banned extensions:
   ```yaml
   .dir:
     .sh: exists:0
     .ps1: exists:0
     .py: exists:0 # In non-Python repos
   ```

### Staged Rollout Pattern (`with: warn: true`)
When introducing filesystem or script constraints to legacy or active codebases:
1. **Stage 1 (Soft Rollout)**: Deploy `.ls-lint.yml` and the GitHub Action with `with: warn: true`. Violations are logged to CI logs with exit code 0 without failing builds.
2. **Stage 2 (Remediation)**: Port legacy scripts (e.g. converting bash setup scripts to C# or TypeScript).
3. **Stage 3 (Hard Gate)**: Remove `warn: true`, making CI fail on any unapproved file or extension.

---

## 4. Git Strategy, Branching & Merge Automation

> [!NOTE]
> Detailed stacking, worktrees, and conflict resolution patterns are in [**Git Strategy Guide**](../git/README.md).

### Linear History & Squash-and-Merge
- All PRs are merged via **Squash and Merge**.
- Commit titles follow Conventional Commits (`feat:`, `fix:`, `docs:`, `chore:`).
- The squash commit body captures the PR title and description, leaving a bisectable, clean record on `main`.

### GitHub Merge Queues vs Standard Auto-Merge

During our estate rollout across repositories like `Iceberg.NET`, we uncovered a critical operational difference between standard PR merges and GitHub Merge Queues:

```mermaid
sequenceDiagram
    autonumber
    actor Dev as Developer / Agent
    participant CLI as GitHub CLI (gh)
    participant GH as GitHub API
    participant MQ as Merge Queue
    participant CI as CI Runner (merge_group)

    alt Standard PR Auto-Merge
        Dev->>CLI: gh pr merge --auto --squash --delete-branch
        CLI->>GH: Enable auto-merge on PR
        GH-->>Dev: PR merges when CI passes; branch deleted
    else GitHub Merge Queue Enabled (e.g. Iceberg.NET)
        Dev->>CLI: gh pr merge --auto --squash --delete-branch
        CLI-->>Dev: ERROR: Cannot use -d or --delete-branch when merge queue enabled
        Dev->>CLI: gh pr merge --auto --squash (omit --delete-branch)
        CLI->>GH: Queue PR
        GH->>MQ: Enqueue PR
        MQ->>CI: Trigger workflow on 'merge_group'
        CI-->>MQ: Check passed ('ci' green)
        MQ->>GH: Squash and merge PR commit; delete branch automatically
    end
```

#### Key Invariants for Merge Queues
1. **Omit `--delete-branch` in CLI calls**:
   When a repository has a Merge Queue enabled, executing `gh pr merge <number> --auto --squash --delete-branch` will fail with:
   ```text
   Cannot use -d or --delete-branch when merge queue enabled
   ```
   The queue controller assumes ownership of the branch lifecycle; branch deletion must be configured in repository settings, not requested in the merge command.
2. **Workflow Trigger Parity (`merge_group`)**:
   Workflows enforcing required status checks MUST include `on: merge_group`:
   ```yaml
   on:
     push:
       branches: [main]
     pull_request:
       branches: [main]
     merge_group:
   ```
   If `merge_group` is missing, checks will not trigger on the temporary merge commit generated by the queue, causing the PR to hang indefinitely in the queue.

### Branch Protection Rulesets & GitHub Parameter Defaults
GitHub rulesets do not merge partial configurations; undeclared parameters are reset to GitHub defaults on update.
- Every parameter accepted by the GitHub Ruleset API must be declared explicitly in automation payloads (see [`docs/repo-governance.md`](../repo-governance/README.md)).
- Specifically, `require_extra_approval_for_unattributed_changes` must be set to `false` when automated agents or co-authored commits are active; otherwise, PRs become unmergeable deadlocks.

---

## 5. CI/CD Quality Gates & Pipeline Architecture

### The Single Required Check Gate Pattern (`ci` / `build`)

Branch protection should never bind directly to individual leaf jobs (e.g. `test-linux`, `test-windows`, `lint`, `typecheck`). When leaf jobs change or matrix configurations expand, branch protection requirements drift, causing unmergeable PRs.

```mermaid
flowchart TD
    subgraph Parallel CI Jobs
        L[lint]
        T[test]
        V[visual / typecheck]
    end

    subgraph Gatekeeper
        CI[Aggregate Job: 'ci' / 'build']
    end

    subgraph GitHub Ruleset
        Gate{Required Check: 'ci'}
    end

    L --> CI
    T --> CI
    V --> CI
    CI -->|Reports Status| Gate
```

#### Canonical Aggregate Job Implementation

Every other job is listed in the aggregate's `needs:`, and the aggregate runs with `if: always()` so a failed or skipped dependency fails it rather than skipping it. rig's own [`ci` job](../../.github/workflows/ci.yml) is a working example.

### Action SHA Pinning & Validation
- **Supply Chain Security**: All third-party GitHub Actions must be pinned to 40-character commit SHAs, never mutable tags (e.g. `@v2`, `@v4`).
- **Inline Documentation**: Every pinned SHA must include a trailing version comment:
  ```yaml
  uses: actions/checkout@11bd71901bbe5b1630ceea73d27597364c9af683 # v4.2.2
  uses: ls-lint/action@a87c5eb4fb26d7af1bd0adba203dd1e76f7e94eb # v2.3.2
  ```
- **Validation Requirement**: Never use synthetic or unverified SHAs. A non-existent commit SHA causes GitHub Actions runner initialization to fail immediately before any steps run:
  ```text
  Unable to resolve action ... unable to find version
  ```
- **Automated Gate Integrity**: Gate integrity tests (e.g. `CiGateIntegrityTests.cs` in `Parquet.SourceGenerator` or `check-governance.mjs` in `design-system`) fail CI if any action uses an unpinned tag or lacks a version comment.
- **Tooling**: `pinact` for the first pin, Dependabot's `github-actions` ecosystem to keep pins current, and `zizmor --offline` in CI to refuse an unpinned ref. See [repo-governance/action-pinning.md](../repo-governance/action-pinning.md).

### Runner Ceilings (`timeout-minutes`)
To protect against deadlocks, hanging child processes, or unclosed browser sessions from consuming organization runner minutes:
- Every job must specify a strict `timeout-minutes` ceiling (default: 10–15 minutes).

### Multitarget Concurrency Isolation
In multitargeted codebases (e.g. .NET running target frameworks `net8.0` and `net9.0` simultaneously):
- Parallel test jobs must not race on shared or generated filesystem artifacts (e.g. API docs export or schema generation).
- **Rule**: Build and export shared artifacts in a dedicated setup step before initiating parallel matrix test executions.

---

## 6. Automated Code Review & PR Defense

> [!NOTE]
> Review app capabilities, permission scoping, and comparative matrices are documented in [**Open Source Code Review Tooling Adoption**](code-review-tooling-adoption.md).

Every PR across the estate passes through a progressive, automated review pipeline:

```mermaid
flowchart LR
    PR[Pull Request Opened] --> L0[L0: Static Linters<br/>Ruff, ls-lint, basedpyright]
    L0 --> L1[L1: Security & Supply Chain<br/>Socket Security, CodeQL]
    L1 --> L2[L2: AI Automated Review<br/>CodeRabbit OSS]
    L2 --> L3[L3: Human Maintainer Review<br/>Final Sign-off]
```

### Review Stack Overview
1. **L0: Static Linters & Typecheckers**: Fast in-runner gates (`ruff`, `basedpyright`, `ls-lint`, `ty`, `dotnet format`).
2. **L1: Supply Chain & SAST**:
   - **Socket Security**: Real-time dependency threat detection, typosquatting alerts, and license checks.
   - **GitHub CodeQL / Semgrep**: Static application security testing (SAST).
3. **L2: Automated AI Review (CodeRabbit)**:
   - High-level architecture and logic review.
   - Enforces repository-specific rules declared in `.coderabbit.yaml`.
   - **Automated Thread Resolution**:
     When CodeRabbit creates review threads, branches with required review gates cannot merge until threads are resolved. Maintainer automation can resolve threads programmatically using GitHub's GraphQL API:
     ```graphql
     mutation {
       resolveReviewThread(input: {threadId: "PRRT_kwDOM..."}) {
         thread {
           isResolved
         }
       }
     }
     ```

---

## 7. Community Health, Contributor Guides & Code of Conduct

Contributor guides, the code of conduct, security disclosure, licensing headers and label parity: [Community Health, Contributor Guides & Code of Conduct](community-health.md).

## 8. Structured Issue Forms & Pull Request Templates

Why issue forms replace Markdown templates, the canonical form suite and the pull request template: [Structured Issue Forms & Pull Request Templates](issue-forms-and-pr-templates.md).

## 9. Statement of AI Utilisation Across Estate Projects

The estate's statement on AI use: human accountability, permitted and prohibited use, and the quality gates: [Statement of AI Utilisation Across Estate Projects](ai-utilisation.md).

---

## 10. Estate-Wide Governance CLI & Alignment Workflows

All governance rules are declared centrally in [`config/repo_policies.json`](../../config/repo_policies.json) and enforced via the `repo-governance` CLI in `rig`.

```bash
# Check estate health and convention alignment
rig repo-governance status

# Check specific repository alignment
rig repo-governance status /path/to/repo

# Automatically align repository (syncs templates, .ls-lint.yml, .gitignore, workflows, AI_POLICY)
rig repo-governance align /path/to/repo --apply

# Verify check names across all estate repos
rig repo-governance check-names --all --strict

# Review open issues and pull requests across all repos
rig repo-governance issue-triage --all
rig repo-governance pr-triage --all
```

---

## 11. Repository Bootstrap & Verification Checklist

The checklist a new or enrolled public repository is verified against: [Repository Bootstrap & Verification Checklist](bootstrap-checklist.md).

---

## Related Documentation

- [**Filesystem & Filename Governance (`ls-lint`)**](../repo-governance/filesystem-and-filename-governance.md) — Directory casing rules, script containment, and exception allowlists.
- [**Open Source Governance & Triage Architecture**](open-source-governance.md) — Estate-wide issue forms, label synchronization, and triage automation.
- [**Repo Governance & Invariant Enforcement**](../repo-governance/README.md) — Check name drift guards, ruleset API parameter defaults, and hygiene audits.
- [**Code Review Tooling Adoption**](code-review-tooling-adoption.md) — In-depth evaluation of CodeRabbit, Socket, CodeQL, and Codecov.
- [**Git Strategy Guide**](../git/README.md) — Branching patterns, git worktrees, stacking, and merge mechanics.
- [**Agent Directive & Workspace Rules (`AGENTS.md`)**](../../AGENTS.md) — Authoritative workspace rules and execution constraints.
