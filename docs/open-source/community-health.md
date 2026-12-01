# Community Health, Contributor Guides & Code of Conduct

Part of the [open source project expectations](open-source-project-expectations.md).

> [!NOTE]
> Operational triage workflows, label sync, and template generators are covered in [**Open Source Governance & Triage Architecture**](open-source-governance.md).

Open-source projects must provide clear, welcoming, and rigorous guidance for contributors while protecting community well-being and project integrity.

## Comprehensive Contributor Guides (`CONTRIBUTING.md`)
Every managed repository includes a canonical `CONTRIBUTING.md` defining:
1. **Toolchain Purity & Setup**: Native installation commands (`uv sync` for Python, `pnpm install` for Node, `dotnet restore` for .NET) without requiring foreign runtimes.
2. **Branch Naming Conventions**: Standard branch prefixes:
   - `feat/<feature-name>` — New features or functional additions.
   - `fix/<bug-description>` — Bug fixes and regression repairs.
   - `docs/<doc-update>` — Documentation and specifications.
   - `chore/<maintenance-task>` — Tooling, dependencies, and hygiene.
3. **Linear Rebase Requirement**: Contributors must rebase their branches on `origin/main` before requesting review (`git fetch origin && git rebase origin/main`). Merge commits are rejected.
4. **Local Verification Standard**: Exact commands to run lint, formatting, type checking, and test suites locally before pushing.

## Contributor Covenant Code of Conduct (`CODE_OF_CONDUCT.md`)
All estate projects adopt the **Contributor Covenant v2.1**:
- **Pledge**: Creating an inclusive, accessible, and harassment-free community for everyone regardless of background, identity, or experience level.
- **Standards of Behavior**: Fostering empathy, constructive feedback, graceful apologies, and respect for differing viewpoints.
- **Enforcement & Reporting**: Clear reporting instructions directed to maintainer email (`ryan@ryankelly.dev`). All reports are reviewed confidentially, and community leaders have the responsibility to edit, reject, or remove contributions not aligned with the Code of Conduct.

## Coordinated Security Disclosure (`SECURITY.md`)
- Public issue trackers must **never** be used for suspected security vulnerabilities or zero-day exploits.
- Security disclosures must be submitted via **GitHub Private Vulnerability Reporting** or directly via email.
- The maintainer commits to acknowledging vulnerability reports within 48 hours and issuing timely fixes.

## Canonical Licensing & SPDX Headers
- Every repository root includes a standard OSI-approved `LICENSE` (MIT default, or Apache-2.0 / BSD-3 where indicated).
- Copyright notices specify `Ryan Kelly` (or authorized organization) with active year ranges.
- Source files carry standard SPDX headers in their file headers:
  ```csharp
  // SPDX-License-Identifier: MIT
  // Copyright (c) 2026 Ryan Kelly
  ```

## Label Taxonomy Parity
Standardized across all estate repositories via `repo-governance sync-labels`:
- **Type**: `type: bug`, `type: feature`, `type: performance`, `type: docs`, `type: maintenance`
- **Status**: `status: needs-repro`, `status: blocked`, `status: in-progress`
- **Community**: `good first issue`, `help wanted`
- **Impact**: `breaking-change`
