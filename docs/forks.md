# Managed Forks

A managed fork is a repo that tracks an upstream we do not own, carries our changes on top, and may
publish them under its own name. No repo is one today. Lake.Parquet was, until its upstream
(`aloneguid/parquet-dotnet`) was deleted. It now stands alone, in the `rtkelly_labs_derived` profile,
which keeps upstream's licence and credit untouched but has no upstream to track.

## Who owns what

A fork's stack, meaning upstream's history untouched plus a linear stack of recorded changes, is run by a
stack tool such as **[Oxbow](https://github.com/rtkelly-labs/oxbow)**. The tool rebaselines the stack onto
newer upstreams, keeps the change records, stages a candidate for CI and promotes it once CI passes.

Rig governs only the repository around the fork: who owns it, which policy files it carries, its
settings and its ruleset. It has no sync, record or stack commands. Those belong to the stack tool, and
checking them twice would let the two disagree.

## Configuration

Forks are skipped by governance unless a profile names them (`repo_selection.manage_forks`, see
[repo-governance/policy-config.md](repo-governance/policy-config.md)). Each fork's upstream is a
`repo_overrides` entry:

```json
"example-fork": {
  "fork": {
    "upstream": "upstream-owner/example",
    "upstream_branch": "master"
  }
}
```

The fork's own branch is `main`, the default `expected_base_branch`; `upstream_branch` names upstream's,
which keeps upstream's name. The key is the repo's name on GitHub, from origin's URL.

## The rules rig enforces

| Rule | Why |
|---|---|
| **The ruleset protects the fork's own default branch** (`refs/heads/main`), with deletion protection, linear history and the fork's required checks. | The published branch is upstream plus the stack, never a merge, so linear history holds as everywhere else. |
| **It allows non-fast-forward pushes and requires no pull request there.** | The stack tool rebuilds that branch on every rebaseline and pushes it only after the required check passed on the candidate. Those two rules would block exactly that push. |
| **Policies only add files.** A fork profile has no `license`, `pinned_action_shas` or `community_templates`. | Each of those rewrites a file upstream owns, which would conflict on every rebaseline. Our own workflows are pinned by hand instead. |
| **The fork has its own CI workflow and aggregate check.** | Upstream's workflow is upstream's to change, and may skip docs-only PRs, which would leave a records-only change with no required check to report. |
| **Governance describes origin, never the `upstream` remote.** | `gh repo view` with no argument prefers a remote named `upstream`, so in a fork clone it reports the upstream project. Rig passes origin's URL explicitly. |

The README's credit to upstream, an unchanged upstream `LICENSE` and a record for every change are
the fork's own rules, which its stack tool checks.
