# Repo Governance

> [!TIP]
> For the estate-wide hub specification covering foundational repository conventions, script containment, and merge queue invariants, see [**Open Source Project Expectations**](./open-source-project-expectations.md).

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

## Policy lives in config, not in Python

`config/repo_policies.json` is the source of truth for what governance
expects. It has two layers:

- `defaults` — applies to every repo.
- `profiles.<name>` — may override any `defaults` key, and lists the repos it
  covers.

Overrides **replace** rather than merge. A profile that declares
`gitignore_entries` supplies the whole list. Deep merge reads as convenient
until you need to *remove* an inherited entry and find you cannot.

A repo in no profile still gets `defaults`, so governance applies to a new repo
before anyone remembers to register it.

Read it through `policy_config.load_policy_config()`; never re-parse the file.

### `gitignore_entries`

```json
{
  "name": "temp",
  "comment": "Temporary files, databases, scratch files, and worktrees",
  "write": ["/temp/", "temp/"],
  "satisfied_by": ["/temp", "temp/"]
}
```

`write` is appended when the entry is missing; `satisfied_by` is what counts as
already present. They differ because one intent has several spellings — `/temp`
and `temp/` both ignore the scratch directory, and appending a second spelling
to a file that already has one is churn, not enforcement. Only missing entries
are appended, so `enforce` is idempotent.

## Which repos governance touches

`defaults.repo_selection` decides whether a repo is in scope at all during an
`--all` sweep:

| Key | Default | Effect |
| --- | --- | --- |
| `manage_forks` | `false` | Forks are skipped. |
| `require_push_access` | `true` | Repos you cannot push to are skipped. |

**A repo named in any profile's `repos` list is always managed**, whatever
those say. Listing a repo is a deliberate act; second-guessing it would make
the config a suggestion.

This exists because a clone of someone else's repo is indistinguishable from
your own on disk. A clone of `tailwind-nextjs-starter-blog` (now in
`~/code/external/reference/`) has `timlrx/...` as its origin, and before this
filter a cleanup dry run happily proposed deleting 30+ branches on that third
party's repository.

An explicit single path is **not** filtered — naming a repo on the command line
is itself explicit. Mutating commands carry their own guards regardless.

## Branch cleanup

```bash
repo-governance prune-branches                  # dry run, current repo
repo-governance prune-branches --all            # dry run, every managed repo
repo-governance prune-branches --apply          # actually delete
```

`delete_branch_on_merge` only covers branches merged while it is switched on.
Branches merged before that, merged outside a PR, or left behind while the
setting was off accumulate as dead refs it will never clear.

**Merged-ness comes from GitHub, not git.** Under a squash-merge policy a
branch's commits never become ancestors of `main`, so `git branch --merged`
reports nothing — on a repo with 36 merged PRs it found zero. The PR that
merged a branch is the only reliable record that it landed.

Each branch gets one verdict:

| Verdict | Meaning | Deleted? |
| --- | --- | --- |
| `merged` | A PR with this head ref was merged | Yes, with `--apply` |
| `open-pr` | A PR with this head ref is still open | Never |
| `no-pr` | No PR ever referenced it | **Never** — reported only |
| `protected` | Named in `protected`, or under a `protect_prefixes` prefix | Never |

`no-pr` is where genuinely unmerged work lives, so it is surfaced for review
and never deleted. A branch with both a merged and an open PR has been reused;
the open PR wins.

`protect_prefixes` defaults to `dependabot/` and `renovate/` — bots create and
retire their own branches, and deleting them just fights the bot.

Two checkouts of one remote (a `-golden` copy, a `-rewrite` clone) produce
identical plans, so the sweep dedupes by `owner/name` and reports the skip.

## Vercel deployments must be gated at creation, not at the build step

**A Vercel project linked to a repo must not *create* a deployment for a push
that can never serve anything — feature branches and PRs. The only acceptable
gates are a `git.deploymentEnabled` allowlist with a `'**: false'` fallback in
the repo's own `vercel.json`, or deployment creation turned off in project
settings. An `ignoreCommand` is not a gate.**

Vercel's Hobby plan allows 100 deployments *created* per day, account-wide,
and the count is spent at creation. A deployment that the Ignored Build Step
cancels one second later has already burned the budget it took to create it.
Skipping is cheaper than building, but it is not free, and nothing in the
dashboard says otherwise — the deployment list just fills up with "Canceled"
rows that all look like working correctly.

### What went wrong

2026-09-08 through 09-11. The design-system session merged about thirty
pull requests with the ordinary traffic of a PR repo — several pushes per
branch, a re-baselining bot push per visual change. Each push to each PR
branch created one deployment per linked project (there are two), and each
was dutifully canceled by `ignoreCommand`: **83 of the 100 day's budget, 79
of them canceled in under two seconds**, and 65 of `design-system-storybook`'s
own creations in three days came from branches that were never going to serve
anything.

The account hit the limit and Vercel's check began failing pushes with
`upgradeToPro=build-rate-limit`. Underneath that, the storybook project had a
second, quieter failure: *Auto-expose system environment variables* was off,
so the `ignoreCommand` ran with `$VERCEL_GIT_COMMIT_REF` unset, compared `""`
against `"main"`, and skipped **every branch including main** — zero Ready
production deployments since September 10, while the site served 136 stories
against 170 built. It read exactly like quota starvation. It was not.

Three traps, all learned the hard way:

- **`ignoreCommand` runs after creation.** The correct knob is
  `git.deploymentEnabled`, which refuses to create the deployment at all —
  no budget spent, no `Vercel – …` check appearing on PRs.
- **A project setting can make your gating command blind.** Git metadata is
  an opt-in per project; with it off, an otherwise-correct `ignoreCommand`
  skips everything, and the failure is indistinguishable from a quota
  problem from the outside.
- **The flags this audit reads are not the only ones that can lie.** The blog
  project reports no `createDeployments` flag at all — a legacy
  absent-means-default state that reads like "gated" — and still created a
  dozen off-allowlist deployments in the window. That is why `vercel-gating`
  does not stop at configuration: the empirical rules count what was actually
  *created* off the allowed refs, and what actually reached `Ready`, whatever
  the config claims.

### The rules

`uv run repo-governance vercel-gating --all`

| Rule | Severity | Catches |
| --- | --- | --- |
| `creation-gate` | error | Project creates deployments for every branch push and the repo declares no deny-all `git.deploymentEnabled` map. |
| `allowlist-has-no-deny-all` | warn | A `deploymentEnabled` map with no `'**': false`, so unlisted branches still create by default. |
| `budget-leak` | error | Deployments were *observed* being created off the allowed refs in the window, whatever the flags say. |
| `production-stale` | warn | The latest Ready production deployment does not match `origin/main` — the general form of design-system's `check:deployed`. |

The account facts — team id and the lookback window — live in
`defaults.vercel` in `config/repo_policies.json`. The token is the Vercel
CLI's own — an expired OAuth token is refreshed by running `vercel whoami`
once and re-reading the CLI's file, never by touching the grant itself —
and `VERCEL_TOKEN` overrides both. No second secret to go stale.

Note on patterns: Vercel matches branch names with minimatch, so `*` does not
cross a slash — a deny-all written `'*': false` would wave `feat/portal`
straight through. `'**: false'` is the fallback; `slot/*` deliberately allows
numbered preview slots. Unlisted branches default to *creating*, per Vercel's
own docs, so an allowlist without the deny-all is decoration.

## Common .gitignore Governance

Estate convention rules 5 and 6 require root `/temp/` and local `TODO.md` to be gitignored across all repos.
However, differences in authoring conventions and case sensitivity between operating systems lead to silent leaks:
- On Linux and case-sensitive filesystems, `TODO.md` in `.gitignore` does **not** ignore `todo.md`.
- Glob patterns like `*.todo.md` do not match `todo.md` or `TODO.md`.
- Unignored local task files or scratch worktrees can easily be committed by mistake.

### The rule

Every managed repository in the estate must ignore:
1. `temp/` (along with synonyms `/temp/`, `.temp/`) for scratch worktrees and databases.
2. Both `TODO.md` and `todo.md` for local task tracking.

### Tooling

```bash
# Audit all repos in the virtual monorepo estate
uv run workspace gitignore audit
uv run workspace gitignore audit --strict

# Synchronize missing patterns across all repos (or a specific repo)
uv run workspace gitignore sync --dry-run
uv run workspace gitignore sync
uv run workspace gitignore sync --repo Parquet.TypeProvider

# Full estate orchestration sync automatically aligns gitignores
uv run workspace sync

# Direct repo-governance command
uv run repo-governance gitignore [path] [--all] [--apply] [--dry-run]

# Local repo hygiene check (flags any unignored TODO.md / todo.md files)
uv run estate doctor
```

## GitHub Organization Governance (`rtkelly-labs`)

For free software and open source organizations like **`rtkelly-labs`**, `repo-governance` provides first-class organization-level targeting and discovery via the `--org` (`-o`) flag:

```bash
# Health & Convention audits for an organization
uv run repo-governance status --org rtkelly-labs
uv run repo-governance audit --org rtkelly-labs
uv run repo-governance enforce --org rtkelly-labs [--dry-run]

# Synchronize labels and templates across org repos (both local and remote)
uv run repo-governance sync-labels --org rtkelly-labs --apply
uv run repo-governance sync-templates --org rtkelly-labs --apply
uv run repo-governance license --org rtkelly-labs --audit

# Cross-repo triage for the entire organization
uv run repo-governance issue-triage --org rtkelly-labs
uv run repo-governance pr-triage --org rtkelly-labs
```

### Dynamic Org Discovery
When `--org <org_name>` is used:
1. **Remote discovery**: For network/remote-driven tools (`issue-triage`, `pr-triage`, `sync-labels`, `environments`), `discover_org_repos` queries GitHub via `gh repo list <org>` to discover all active repositories in the organization dynamically.
2. **Local estate filtering**: For local disk operations (`status`, `audit`, `enforce`, `license`, `gitignore`), `resolve_target_directories` filters the local virtual monorepo to repositories whose remote or declared `expected_owner` matches the target organization.
3. **Configurable attributes**: Profile policies in `config/repo_policies.json` supply the organization's canonical `copyright_holder`, `contact_email`, and open-source policies (`license`, `community_templates`, `security_policy`), avoiding hardcoded personal defaults.

## GitHub Apps Governance (Connectors & Review Bots)

Automated PR reviews and developer tools (such as **ChatGPT Plus / OpenAI Codex** via `chatgpt-codex-connector`, or **CodeRabbit** via `coderabbitai`) integrate through GitHub Apps.

### Organization Boundary Invariant

When moving repositories from a personal account (`rtkelly13`) into an organization (`rtkelly-labs`):
- GitHub security boundaries **prevent third-party GitHub Apps from automatically transferring permissions across organizations**.
- Third-party apps cannot be installed programmatically without interactive human approval via GitHub's OAuth / App Installation flow.
- However, once an app is installed on an organization or personal account, repository scoping (`selected` repositories) **can and should be audited and enforced programmatically via GitHub API**.

### Policy Specification

GitHub Apps are declared in `config/repo_policies.json` under `"github_apps"`:

```json
"github_apps": {
  "chatgpt-codex-connector": {
    "name": "ChatGPT (OpenAI Codex Connector)",
    "install_url": "https://github.com/apps/chatgpt-codex-connector/installations/new",
    "accounts": {
      "rtkelly13": { "required": false, "all_repos": true, "disallow_repos": ["obsidian-vault"] },
      "rtkelly-labs": { "required": true, "all_repos": true, "disallow_repos": [".github"] }
    }
  },
  "coderabbitai": {
    "name": "CodeRabbit",
    "install_url": "https://github.com/apps/coderabbitai/installations/new",
    "config_template": ".coderabbit.yaml",
    "accounts": {
      "rtkelly-labs": { "required": true, "all_repos": true, "disallow_repos": [".github"] },
      "rtkelly13": { "required": false, "all_repos": true, "disallow_repos": ["obsidian-vault"] }
    }
  }
}
```

`all_repos` expands to the policy-registered repositories plus those GitHub lists for the account; `disallow_repos` is then subtracted. Personal accounts are read through `user/installations`; a failed GitHub lookup fails the command rather than reporting "not installed".

### Tooling & CLI

```bash
# Audit GitHub Apps installation & repository connections
uv run repo-governance apps --org rtkelly-labs --audit
uv run repo-governance apps --org rtkelly13 --audit

# Connect missing repositories to installed apps
uv run repo-governance apps --org rtkelly-labs --enforce

# Deploy canonical in-repo review configs (.coderabbit.yaml, codecov.yml)
uv run repo-governance apps --org rtkelly-labs --enforce --review-tools
```

If an app is missing from an account, `repo-governance apps` emits the exact installation URL for human authorization. If an app is installed but missing target repositories, `--enforce` calls `PUT /user/installations/{id}/repositories/{repo_id}` to scope them in.

For the full architectural analysis, candidate comparison matrix, and four-phase adoption path, see:
👉 [**Open Source Code Review Tooling: Analysis, Selection Matrix & Adoption Path**](./code-review-tooling-adoption.md)

## Filesystem, Filename & Script Language Governance (`ls-lint`)

Estate convention rule 9 establishes a strict script language policy: automation scripts in `scripts/` must use the repository's approved language stack (e.g., C# `.cs` for .NET, TypeScript/JavaScript for Node, Python `.py` for Python), while alien scripting runtimes and legacy shell scripts (`.sh`, `.ps1`) are strictly barred.

This policy is governed centrally through `repo_policies.json` and enforced via `.ls-lint.yml`:
- `repo_policies.json` maps `language_presets` to `script_extensions` and `banned_script_extensions`.
- `repo_hygiene.py` dynamically renders scoped `.ls-lint.yml` rules with closed allowlists (`.*: exists:0`).
- Local hygiene (`pnpm dlx @ls-lint/ls-lint`) and CI workflows (`ls-lint/action`) gate any PR introducing alien scripts.

For the comprehensive guide covering the full spectrum of filesystem linting capabilities (anti-root-pollution, ADR naming, test suite structures, brand asset isolation, and directory casing), see:
👉 [**Filesystem, Filename & Script Language Governance (`ls-lint`)**](./filesystem-and-filename-governance.md)



