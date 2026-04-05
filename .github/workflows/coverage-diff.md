---
on:
  pull_request:
    types: [opened, synchronize, reopened]

permissions:
  contents: read
  pull-requests: read
  actions: read

strict: true

safe-outputs:
  add-comment:
    hide-older-comments: true
---

# Coverage diff

Compare test coverage between this PR branch and the `main` baseline, then
post (or update) a comment on the PR summarising the delta.

## Instructions

1. Fetch the `coverage-main` artifact from the most recent successful CI run
   on `main` to get the baseline `coverage.xml`.
1. Fetch the `coverage-pr-{number}-{sha}` artifact from the CI run for this PR's
   HEAD commit to get the PR branch `coverage.xml`. The artifact name follows
   the pattern `coverage-pr-{pr_number}-{sha}` where `{pr_number}` is the pull
   request number and `{sha}` is the full HEAD commit SHA from the pull request
   event.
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

- Artifact names use the full commit SHA. Retrieve the PR HEAD SHA from the
  `pull_request` event context.
- Only compare files that exist in the source tree (skip generated paths).
- Keep the comment concise — omit files with zero delta.
