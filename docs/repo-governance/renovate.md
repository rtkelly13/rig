# Renovate

How the estate keeps dependencies current with one Renovate policy, and what `repo-governance` checks.

## One preset, extended everywhere

The policy lives in a shared preset, `renovate-config.json` in
[rtkelly-labs/.github](https://github.com/rtkelly-labs/.github). Every governed repo's `renovate.json` extends
`github>rtkelly-labs/.github:renovate-config` and adds only its own rules, such as rig's Paket lock file
maintenance. A change to dependency policy is then one pull request to the preset, not one per repo, and Renovate
picks it up on each repo's next run.

`config/repo_policies.json` names the preset under `renovate`. `governed` lists the options the preset sets that a
repo may repeat but not change. A repo opts out with `"renovate": {"enabled": false}` in `repo_overrides`; a repo
the Renovate app is disallowed on in `github_apps.renovate` needs no config at all.

## Why `rebaseWhen` is governed

Rulesets here require linear history and up-to-date branches. Renovate's default, `rebaseWhen: auto`, switches to
rebasing every branch that falls behind once it sees a repo requires up-to-date branches. Its docs name branch
protection and do not say whether a ruleset counts, so the preset does not leave it to detection. Rebasing on every
behind branch would start CI on every open Renovate pull request at each merge to the default branch. The preset sets `conflicted`: a branch is rebased only when it stops merging cleanly, and it
is brought up to date once, when it lands. Renovate's own automerge would stall under that setting, which is one
reason Renovate never merges here.

## What the audit reports

`audit` and `status` show one Renovate result per repo; `enforce` acts on it.

| Status | Meaning | `enforce` |
|:-------|:--------|:----------|
| `CONFIGURED` | Extends the preset and keeps the governed options | nothing |
| `MISSING` | No Renovate config | writes a `renovate.json` that only extends the preset |
| `NO_PRESET` | A config that does not extend the preset | reports; add it to `extends` by hand |
| `OVERRIDES` | Sets a governed option to another value | reports; remove the option |
| `UNREADABLE` | JSON5, or not valid JSON | reports; convert to `renovate.json` |
| `CONFLICT` | Renovate beside Dependabot version updates | reports; set `open-pull-requests-limit: 0` |

`enforce` reports `blocked_dependabot` instead of writing a config while Dependabot version updates are on: moving a
repo from Dependabot to Renovate closes one set of pull requests and opens another, so it is one reviewed change
that adds `renovate.json` and sets every Dependabot `open-pull-requests-limit` to 0. Security alerts stay on.

`extends` matches the preset written as `github>` or `local>` (Renovate's onboarding writes `local>` for a repo on
the preset's own account) and with or without a `#tag` pin.

## Rolling it out

The Renovate app is installed on every `rtkelly-labs` repo, but in December 2026 it had never opened a pull
request there, not even in oxbow, which has a config. Check that the organisation is enabled in Mend's developer
portal before relying on it. Once Renovate runs, a repo with old dependencies gets a burst of pull requests and CI
runs. Run `enforce` one repo at a time, not
with `--all`, and let each settle.

Renovate's onboarding offers an organisation preset only from that owner's own `.github` or `renovate-config`
repo, so it suggests this preset for `rtkelly-labs` repos only. Repos on other owners get the file from `enforce`.

Check a repo's Dependency Dashboard issue after its first run: a preset Renovate cannot resolve shows there as a
config error, and Renovate stops for that repo until it is fixed.
