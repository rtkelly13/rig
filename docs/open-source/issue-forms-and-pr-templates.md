# Structured Issue Forms & Pull Request Templates

Part of the [open source project expectations](open-source-project-expectations.md).

Issue intake and pull request reviews represent the primary operational boundary between repository maintainers, external contributors, and automated tooling. Unstructured markdown templates fail at scale: contributors delete headers, omit system architectures, skip reproduction steps, or open empty issues.

To ensure consistent data capture and zero-friction triage, all public estate repositories implement schema-validated **GitHub Issue Forms** (`.github/ISSUE_TEMPLATE/*.yml`) and a unified **Pull Request Template** (`.github/PULL_REQUEST_TEMPLATE.md`).

> [!TIP]
> Ongoing estate-wide expansion, dynamic parameter rendering, and template enhancements are tracked in issue [#367](https://github.com/rtkelly13/rig-archive/issues/367).

The other side of intake is filing well on projects we depend on: see
[Minimal Reproductions for Upstream Issues](minimal-reproductions.md) for building the smallest
failing program and preparing reports for projects that refuse AI-written ones.

## Architecture of Intake: Why Issue Forms Over Markdown
1. **Field-Level Validation**: Mandatory fields (such as reproduction steps and operating system) enforce completeness before an issue can be submitted (`validations: required: true`), preventing weeks of triage ping-pong.
2. **Deterministic Label Routing**: Forms automatically assign category labels (`labels: ["type: bug"]`, `labels: ["type: feature"]`) upon submission, enabling immediate routing in `repo-governance issue-triage`.
3. **Structured Form Controls**: Dropdowns (for supported operating systems and runtimes) eliminate ambiguous user entries, while rendered code blocks (`render: shell`, `render: json`) preserve formatting and stack traces.
4. **Blank Issue Elimination (`config.yml`)**: Blank issues are hard-disabled (`blank_issues_enabled: false`). General Q&A is routed to GitHub Discussions, while vulnerability reports are routed to GitHub Private Security Advisories.

## The Canonical Issue Form Suite

```mermaid
flowchart TD
    User([Contributor opens issue]) --> Choice{Select Template}
    Choice -->|Defect / Bug| Bug["bug_report.yml<br/>(repro steps, env dropdown, minimal sample)"]
    Choice -->|Feature Idea| Feat["feature_request.yml<br/>(problem statement, API design, alternatives)"]
    Choice -->|Doc Inaccuracy| Doc["documentation.yml<br/>(page URL, doc gap, suggested edit)"]
    Choice -->|Question / Support| Disc["config.yml -> Discussions<br/>(Blank issues disabled)"]
    Choice -->|Security Exploit| Sec["config.yml -> Advisory<br/>(Private disclosure)"]

    style Bug fill:#ffebee,stroke:#c62828
    style Feat fill:#e1f5fe,stroke:#0288d1
    style Doc fill:#f3e5f5,stroke:#7b1fa2
    style Disc fill:#e8f5e9,stroke:#388e3c
    style Sec fill:#fff3e0,stroke:#f57c00
```

1. **`bug_report.yml` (Defect Reporting)**:
   - **Bug Description**: Concise statement of expected vs. actual behavior.
   - **Steps To Reproduce**: Required sequential list of reproduction steps.
   - **Minimal Reproducible Sample**: Rendered code/config fence providing a self-contained reproduction.
   - **Operating System Dropdown**: Closed selection (`macOS`, `Linux (Ubuntu / Debian)`, `Windows 11 / 10`, `Other`).
   - **Runtime & Toolchain Versions**: Capture of exact runtime versions (`Python 3.13`, `.NET 10`, `Node 22`).
   - **Relevant Log Output**: Formatted console output or stack traces.
2. **`feature_request.yml` (Enhancement Requests)**:
   - **Problem Statement**: Clear definition of the limitation or user friction ("Is your feature related to a problem?").
   - **Proposed Solution / API**: Proposed CLI syntax, C# interface, TypeScript types, or behavior.
   - **Alternatives Considered**: Exploration of alternative designs or workarounds.
   - **Contribution Willingness**: Opt-in checkbox indicating if the requester is willing to submit a PR.
3. **`documentation.yml` (Documentation Gaps & Fixes)**:
   - **Affected Documentation**: URL or relative file path to the affected guide.
   - **Description of Gap**: Inaccuracies, missing code samples, or stale version numbers.
   - **Suggested Correction**: Concrete markdown replacement.
4. **`config.yml` (Intake Guardrails)**:
   - Enforces `blank_issues_enabled: false`.
   - Contact links redirecting support requests to GitHub Discussions and vulnerabilities to Private Security Advisories.

---

## The Pull Request Template Architecture (`PULL_REQUEST_TEMPLATE.md`)

The pull request template serves as an objective contract and verification checklist between the author, the maintainer, and automated review bots (e.g. CodeRabbit).

Every pull request across the estate must satisfy this structured schema:

The template is [`Templates/oss/PULL_REQUEST_TEMPLATE.md.jinja`](../../src/Rig.Core/Governance/Templates/oss/PULL_REQUEST_TEMPLATE.md.jinja), synced into each repo by `repo-governance sync-templates`. Its sections: summary, linked issues, type of change, breaking-change migration, AI disclosure, and a verification checklist (rebased, tests, checks green, docs updated).

#### Key Review Invariants
- **Automated Issue Auto-Close**: Every PR addressing an open issue must include `Resolves: #<id>` or `Fixes: #<id>`. GitHub automatically closes the issue upon squash-merge into `main`.
- **Breaking Change Gate**: If `breaking-change` is checked, the author must explicitly provide backwards-compatibility analysis and migration instructions. Unexplained breaking changes are rejected.
- **AI Transparency Check**: Authors disclosing AI assistance confirm compliance with comprehension, license purity, and testing invariants.
- **Pre-Merge Rebase**: Enforces that the branch is rebased onto latest `main` prior to final merge, ensuring a linear history and avoiding merge queue conflicts.
