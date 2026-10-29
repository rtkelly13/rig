# Rulesets

[← Repo governance](README.md)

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

### A ruleset that exists is not a ruleset that matches

Until #343, `align_github_ruleset` returned `already_active` as soon as a ruleset with the right name
was active, so its `PUT` path was unreachable: a repo got the payload once, on creation, and never
again. Every later change to `build_ruleset_payload` or `REPO_REQUIRED_CHECKS_MAP` stopped at the
repos that already had a ruleset, while `enforce` reported them aligned.

`design-system` ran like that for months: no `required_status_checks` (not even `ci`), no
`required_linear_history`, and `require_extra_approval_for_unattributed_changes: true` (the rule above).
It cost two things. A component that failed accessibility on `main` merged green, and the release train
held production for nine days. And the owner's own PRs could not be merged without bypassing the rule.

`ruleset_drift()` now decodes both the declared payload and the live ruleset through one typed shape and
compares them rule by rule, ignoring parameters GitHub returns but the payload never sets
(`allowed_merge_methods`, `integration_id`). `enforce --dry-run` prints the difference:

```text
Ruleset drift on rtkelly-labs/design-system (dry run — would update):
   - missing rule required_linear_history
   - missing rule required_status_checks
```

When a repo's rules change, run `enforce --dry-run` before `enforce`. Any repo whose ruleset drifted gets
corrected on its next run, and the first sight of that should be a list, not a surprise.

To apply only the ruleset, without the rest of `enforce` (repo settings, branch protection, local files):

```bash
uv run python -c "from rig.repo_governance.github_rulesets import align_github_ruleset as a; \
print(a('<owner/repo>', dry_run=True))"   # then again without dry_run
```
