---
on:
  pull_request:
    types: [opened, synchronize, reopened]

permissions:
  contents: read
  pull-requests: read
  actions: read
  copilot-requests: write

strict: true

steps:
  - name: Export GH_TOKEN for gh CLI
    run: echo "GH_TOKEN=${{ github.token }}" >> "$GITHUB_ENV"
  - name: Prefetch coverage artifacts
    env:
      GH_TOKEN: ${{ github.token }}
      PR_HEAD_SHA: ${{ github.event.pull_request.head.sha }}
      PR_NUMBER: ${{ github.event.pull_request.number }}
    run: |
      set -euo pipefail
      mkdir -p "${RUNNER_TEMP}/gh-aw/coverage/main" "${RUNNER_TEMP}/gh-aw/coverage/pr"

      main_run_id="$(gh api "repos/${GITHUB_REPOSITORY}/actions/runs?branch=main&status=success&per_page=20" --jq '.workflow_runs[] | select(.name == "CI") | .id' | head -n 1 || true)"
      pr_run_id="$(gh api "repos/${GITHUB_REPOSITORY}/actions/runs?head_sha=${PR_HEAD_SHA}&per_page=20" --jq '.workflow_runs[] | select(.name == "CI") | .id' | head -n 1 || true)"

      if [ -n "${main_run_id}" ]; then
        gh run download "${main_run_id}" --repo "${GITHUB_REPOSITORY}" --name "coverage-main" -D "${RUNNER_TEMP}/gh-aw/coverage/main" || true
      fi

      if [ -n "${pr_run_id}" ]; then
        gh run download "${pr_run_id}" --repo "${GITHUB_REPOSITORY}" --name "coverage-pr-${PR_NUMBER}-${PR_HEAD_SHA}" -D "${RUNNER_TEMP}/gh-aw/coverage/pr" || true
      fi

safe-outputs:
  add-comment:
    hide-older-comments: true
---

# Coverage diff

Compare test coverage between this PR branch and the `main` baseline, then
post (or update) a comment on the PR summarising the delta.

## Instructions

1. First check the pre-fetched local files at:
   - `${RUNNER_TEMP}/gh-aw/coverage/main/coverage.xml`
   - `${RUNNER_TEMP}/gh-aw/coverage/pr/coverage.xml`
   If both exist, use them and do not post an authentication-related fallback.
1. If either file is missing, then use the GitHub API directly to discover and
   download artifacts. You may use `gh api` / `gh run download` from the shell
   when needed; do not assume you are blocked just because the GitHub MCP server
   lacks workflow-artifact tools.
1. Authenticate `gh` non-interactively with the workflow token before making
   artifact API calls. Prefer `GH_TOKEN="$GITHUB_TOKEN" gh ...` for commands
   that need GitHub API access.
1. Fetch the `coverage-main` artifact from the most recent successful CI run on
   `main` to get the baseline `coverage.xml`.
1. Fetch the `coverage-pr-{number}-{sha}` artifact from the CI run for this PR's
   HEAD commit to get the PR branch `coverage.xml`.
1. Parse both XML files. For each `<class>` element, read the `filename`
   attribute and `line-rate` attribute (multiply by 100 for a percentage).
1. Compute the delta (PR% − baseline%) for every file that appears in either
   report.
1. Build a PR comment with the following sections:
   - **Summary line**: overall coverage delta (sum of all statements covered
     divided by sum of all statements, compared between the two reports).
   - **Changed files table**: only files whose coverage changed by more than
     0.5 percentage points, sorted by largest regression first. Columns:
     File | Baseline % | PR % | Delta.
   - **Regressions warning**: if any file regressed by more than 2 percentage
     points, add a `⚠️ Regressions detected` section listing those files.
   - If either artifact is missing (e.g. CI hasn't run yet), post a note
     explaining this and skip the diff.
1. Post the comment using `add-comment` with `hide-older-comments: true` so
   repeated pushes collapse the previous comment rather than spamming new ones.

## Notes

- This workflow runs with `actions: read`, `contents: read`, and PR read access,
  which is sufficient for GitHub API reads of workflow runs and artifacts.
- Artifact names use the full commit SHA. Retrieve the PR HEAD SHA from the
  `pull_request` event context.
- Only compare files that exist in the source tree (skip generated paths).
- Keep the comment concise — omit files with zero delta.
