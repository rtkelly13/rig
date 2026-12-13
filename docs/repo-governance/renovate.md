# Renovate

How the estate introduces Renovate one repo at a time, keeps every repo on one shared policy, and what
`repo-governance` checks.

## Each repo is enabled on its own

Renovate reaches a repo only when that repo's entry in `config/managed-projects.json` says so:

```json
{ "name": "oxbow", "repo": "git@github.com:rtkelly-labs/oxbow.git", "renovate": true }
```

The flag is the gate. `enforce` writes a Renovate config only in an enabled repo, `audit` checks the config only
there, and a Renovate config in a repo that is not enabled is reported as `NOT_ENABLED`, so the registry always says
where Renovate runs. Introducing Renovate to a repo is one reviewed change to that entry, followed by `enforce` on
that repo.

## One preset, extended everywhere

The policy lives in a shared preset, `renovate-config.json` in
[rtkelly-labs/.github](https://github.com/rtkelly-labs/.github). Every enabled repo's `renovate.json` extends
`github>rtkelly-labs/.github:renovate-config` and adds only its own rules, such as rig's Paket lock file
maintenance. A change to dependency policy is then one pull request to the preset, not one per repo.

`config/repo_policies.json` names the preset under `renovate`, and `governed` lists the options the preset sets
that a repo may repeat but not change. A profile or repo override can name a different preset; a `renovate` block
without one is an error.

## Why `rebaseWhen` is governed

Rulesets here require linear history and up-to-date branches. Renovate's default, `rebaseWhen: auto`, switches to
rebasing every branch that falls behind once it sees a repo requires up-to-date branches. Its docs name branch
protection and do not say whether a ruleset counts, so the preset does not leave it to detection. Rebasing every
behind branch would start CI on every open Renovate pull request at each merge to the default branch. The preset
sets `conflicted`: a branch is rebased only when it stops merging cleanly, and it is brought up to date once, when
it lands. Renovate's own automerge would stall under that setting, which is one reason Renovate never merges here.

## What the audit reports

`audit` and `status` show one Renovate result per repo; `enforce` acts on it.

| Status | Meaning | `enforce` |
|:-------|:--------|:----------|
| `OFF` | Not enabled, and no Renovate config | nothing |
| `NOT_ENABLED` | A Renovate config in a repo that is not enabled | reports; enable the repo or delete the config |
| `MISCONFIGURED` | Enabled, but the Renovate app is disallowed on it or no policy names a preset | reports |
| `MISSING` | Enabled, with no config | writes a `renovate.json` that only extends the preset |
| `NO_PRESET` | A config that does not extend the preset | reports; add it to `extends` |
| `OVERRIDES` | Sets a governed option to another value | reports; remove the option |
| `UNREADABLE` | JSON5, or not valid JSON | reports; convert to `renovate.json` |
| `CONFLICT` | Renovate beside Dependabot version updates | reports; set `open-pull-requests-limit: 0` |
| `CONFIGURED` | Extends the preset and keeps the governed options | nothing |

`enforce` reports `blocked_dependabot` instead of writing a config while Dependabot version updates are on: moving a
repo from Dependabot to Renovate closes one set of pull requests and opens another, so it is one reviewed change
that adds `renovate.json` and sets every Dependabot `open-pull-requests-limit` to 0. Security alerts stay on.

`extends` matches the preset written as `github>` or `local>` (Renovate's onboarding writes `local>` for a repo on
the preset's own account) and with or without a `#tag` pin.

## Rolling it out

The Renovate app is installed on every `rtkelly-labs` repo and runs wherever a repo has a config. A repo whose
updates wait on a schedule or on dashboard approval shows them in its Dependency Dashboard issue, not as open pull
requests, so an empty pull request list does not mean Renovate is idle. A newly enabled repo with old dependencies
gets a burst of pull requests and CI runs, which is why each repo is enabled on its own: enable one, let it settle,
then the next.

Lake.NET's config is `.github/renovate.json5`, which the audit reports as `UNREADABLE` until it is converted to JSON
and extends the preset.

Check a repo's Dependency Dashboard issue after its first run: a preset Renovate cannot resolve shows there as a
config error, and Renovate stops for that repo until it is fixed.
