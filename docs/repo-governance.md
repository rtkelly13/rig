# Repo Governance

`repo-governance` (`src/shared_utilities/repo_governance/`) audits and enforces conventions across
the personal repositories. This document holds the long-form reasoning behind the parts that have
already gone wrong once; the code carries short pointers back here.

## Required check names

A required status check is a contract between a repository's workflow files and its branch-protection
ruleset, and the two halves live in different places. The name is a job's `name:` in a workflow
(falling back to its job id); the requirement is a string in `REPO_REQUIRED_CHECKS_MAP`. Nothing in
GitHub connects them.

A required check that no job reports does not degrade gracefully. The ruleset applies with
`enforcement: active`, so every pull request in that repo blocks forever on *"N of N required status
checks are expected"* — naming nothing, with no indication of which check it is waiting for.

### The rule

**Check names are lowercase `snake_case`, at most two words, and preferably a word from
`PREFERRED_CHECK_NAMES`** in `check_names.py`.

The reason is that a descriptive name cannot also be a stable contract. A name that lists what a job
does has to change when the job changes — and the string is what branch protection matches on, so
changing it breaks the gate.

Add to the lexicon rather than inventing a synonym. `tests`, `unit-tests` and `Run Tests` all mean
`test`, and three spellings of one idea is how the map stops being checkable.

### What went wrong

`design-system` required `Build, Typecheck, Storybook & Visual Regression`. Splitting its single CI
job into three parallel jobs plus an aggregate added "Unit Tests" to the middle of the aggregate's
name, so the check became `Build, Typecheck, Unit Tests, Storybook & Visual Regression`. The map
went on requiring the old spelling, and every PR failed `verify-pr-checks` on a missing check while
all seven of its checks were green. The job even carried a comment saying not to rename it; the
comment did not survive contact, because the name doubled as a job description.

It now reports one aggregate job named `ci`, which names nothing and so has nothing to go stale.
The three jobs beneath it report as `lint`, `test` and `visual` and can be renamed freely.

Writing the guard immediately surfaced two more repos in the same state, both invisible because they
matched no key at all and silently inherited the fallback names:

| Repo | Map required | Workflows declare |
| --- | --- | --- |
| `Resultful/Resultful` | *fallback* — `Lint & Typecheck`, `Tests & Coverage` | `build` |
| `rtkelly13/Parquet.TypeProvider` | *fallback* — `Lint & Typecheck`, `Tests & Coverage` | `build`, `pr-title` |

`Resultful` was keyed under `Resultfinder/Resultful`, an owner that does not exist. Both were one
`enforce --all` from being permanently unmergeable.

### Using it

```bash
uv run repo-governance check-names ../design-system  # one repo
uv run repo-governance check-names --all             # every personal repo
uv run repo-governance check-names --strict          # fail on badly-shaped names too
uv run repo-governance check-names --lexicon         # the preferred names and what each is for
```

Two findings, deliberately different severities:

- **Drift** — a required check no `pull_request` job declares — always fails, and `enforce` refuses
  to write a ruleset containing one.
- **Shape** — a name that breaks the lexicon — warns, and fails only under `--strict`, because most
  of these repos predate the rule and a badly-shaped name works right up until someone edits it.

Renaming a job that is *already* a required check means updating the map and re-running `enforce` in
the same change, or the repo blocks until the two agree.

## Ruleset payloads must declare every parameter

**GitHub fills in its own default for any rule parameter the payload omits.** An undeclared
parameter is therefore not "left alone" — it is silently reset on every `enforce`. So
`build_ruleset_payload` states every parameter each rule accepts, even where the intended value
matches the current GitHub default.

### What went wrong

The `pull_request` rule accepts six parameters and the payload declared five. The missing one was
`require_extra_approval_for_unattributed_changes`, and it blocked `design-system#69` outright.

`Co-Authored-By` names an address that is not a GitHub account, so an agent-authored commit reads as
having an unattributed co-author, and that parameter demands an extra approving review. The
combination is what makes it fatal rather than inconvenient:

- `required_approving_review_count: 0` — so there is no reviewer in the loop to supply one
- the author cannot self-approve their own PR
- `bypass_actors: []` and `current_user_can_bypass: "never"` — so `--admin` has nothing to bypass with

The PR was unmergeable by anyone, with every check green, and nothing anywhere naming the cause.
`gh pr merge` reported only *"the base branch policy prohibits the merge."*

It is declared `False`: these repos gate on checks rather than review headcount, and co-author
attribution is not the control doing the work. Declaring it is the point either way — flipping it in
the GitHub UI alone would last exactly until the next `enforce --all` overwrote it, which is the same
failure mode as a check name that drifts.

`test_no_pull_request_parameter_is_left_to_a_github_default` guards the general case, so the next
parameter GitHub adds has to be stated rather than inherited.

### Known drift

The live `design-system` ruleset is missing `required_linear_history` and `required_status_checks`,
both of which `build_ruleset_payload` includes. So the live ruleset and the tool already disagree —
the first `enforce` run against that repo will add both, which is why the required check name has to
be correct *before* that happens.
