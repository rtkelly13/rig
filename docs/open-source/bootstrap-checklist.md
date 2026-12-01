# Repository Bootstrap & Verification Checklist

Part of the [open source project expectations](open-source-project-expectations.md).

When establishing a new open-source repository or auditing an existing project, verify against this checklist:

## 1. Repository Settings & Branch Protection
- [ ] Primary branch is `main`
- [ ] Squash merge only enabled (`allow_squash_merge: true`, rebase/merge commits disabled)
- [ ] Auto-merge enabled (`allow_auto_merge: true`)
- [ ] Automatically delete head branches enabled (`delete_branch_on_merge: true`)
- [ ] Ruleset active on `main`:
  - [ ] Linear history required
  - [ ] Direct push blocked
  - [ ] Single required check required (`ci` or `build`)
  - [ ] Unattributed changes approval set to `false`

## 2. Filesystem & Script Hygiene
- [ ] Root `.gitignore` contains `temp/`, `.temp/`, `/.worktrees/`, `TODO.md`, `todo.md`
- [ ] `.ls-lint.yml` present and configured for ecosystem-native script paths, run by a required `pull_request` check
- [ ] Shell scripts (`.sh`, `.ps1`) strictly banned (`exists: 0`)
- [ ] Non-native script runtimes banned (e.g. `.py: exists: 0` in C# or Node repos)
- [ ] Local `pnpm lint:fs` (ls-lint pinned as a devDependency) passes cleanly

## 3. CI/CD Workflows
- [ ] GitHub Actions workflow under `.github/workflows/` (e.g. `ci.yml`)
- [ ] Workflow triggers on `push: [main]`, `pull_request: [main]`, and `merge_group` (if queue used)
- [ ] Single aggregate check job reporting stable name (`ci` or `build`)
- [ ] All action steps use 40-character commit SHAs with inline version comments
- [ ] Every job specifies `timeout-minutes` (e.g. 10 or 15)

## 4. Code Quality & Security Review
- [ ] Fast local linters / typecheckers configured (`ruff`, `basedpyright`, `pnpm check`, `dotnet format`)
- [ ] `.coderabbit.yaml` configured with repository tone and rules
- [ ] Socket Security app installed and active on repository
- [ ] Codecov or test coverage gate active (if applicable)

## 5. Community, Licensing & AI Governance
- [ ] Standard `LICENSE` file present at root (MIT default)
- [ ] Source files contain standard SPDX headers
- [ ] `CONTRIBUTING.md` present with toolchain, rebase, and test guidelines
- [ ] `CODE_OF_CONDUCT.md` present (Contributor Covenant v2.1 with reporting email)
- [ ] `SECURITY.md` present with private reporting instructions
- [ ] `AI_POLICY.md` present with transparency and human accountability statement
- [ ] `.github/ISSUE_TEMPLATE/` contains `bug_report.yml`, `feature_request.yml`, `config.yml`
- [ ] `.github/PULL_REQUEST_TEMPLATE.md` present
- [ ] Labels aligned with standard estate taxonomy via `repo-governance sync-labels`
