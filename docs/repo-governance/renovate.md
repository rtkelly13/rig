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

Rulesets here require linear history and up-to-date branches. Renovate's default, `rebaseWhen: auto`, sees that
and rebases every Renovate branch that falls behind, so each merge to the default branch starts CI on every open
Renovate pull request. The preset sets `conflicted`: a branch is rebased only when it stops merging cleanly, and it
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

## Onboarding a repo

The Renovate app is installed on every `rtkelly-labs` repo and on the `rtkelly13` account (see
[org-and-apps.md](org-and-apps.md)). On a repo with no config, Renovate opens a "Configure Renovate" pull request
that offers the organisation preset. Merging that, or the file `enforce` writes, is all a repo needs.
