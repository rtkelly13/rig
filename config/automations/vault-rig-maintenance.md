---
name: "Vault Rig Maintenance & Capture PRs"
enabled: true
role: personal
os: [macos]
provider: antigravity
schedule: "0 */4 * * *"
timezone: Europe/London
repo: personal/obsidian-vault
workspace_mode: new-per-run
precheck: 'gh pr list --repo rtkelly13/obsidian-vault --state open --search "[vault-auto] in:title" --json number --jq "length == 0" | grep -qx true && rig vault graph lint --json | jq -e "(.metadata | length) > 0 or (.duplicates | length) > 0 or (.filenames | length) > 0" >/dev/null'
precheck_timeout: 60
missed_run_grace_minutes: 720
reuse_session: false
---
React to rig vault tooling findings and new Drive Inbox/Links.md captures by proposing ONE small, reviewable Draft PR on rtkelly13/obsidian-vault:

1. Read /Users/ryankelly/.agents/skills/vault-reference/SKILL.md first (and vault-capture / vault-triage / vault-health as needed). Never write to the Google Drive vault or mutate the main git checkout.
2. Fetch origin/main in /Users/ryankelly/code/personal/obsidian-vault and create an isolated worktree in temp/auto-vault-<timestamp> from origin/main with GIT_LFS_SKIP_SMUDGE=1.
3. Verify no open PR with "[vault-auto]" in the title exists on rtkelly13/obsidian-vault (max 1 open automated draft PR at a time; if one is open, clean up and stop).
4. Pick ONE focused slice (max 10 files) in priority order:
   - Priority 1 (New Drive captures): Check ~/Library/CloudStorage/GoogleDrive-*/"My Drive/Obsidian/Vault/Inbox/Links.md" for URLs not already present in Vault/ or data/slack_capture_*.tsv. Resolve X/Twitter links via https://api.fxtwitter.com/2/thread/<id> (never guess content), write curated note(s) with valid OKF frontmatter (audience: owner, generated.by: agent:<model-id>, generated.at: YYYY-MM-DD) and hub link(s).
   - Priority 2 (rig vault health/lint): Run rig vault graph lint --json, rig vault graph links list, and rig vault graph orphans list. Fix metadata errors (TVS000-TVS004) first, then broken wikilinks or a small cohesive batch of duplicate/filename repairs.
5. Run all local vault CI checks before pushing:
   - okf-lint (VAULT_PATH=Vault BASE_REF=origin/main REQUIRE_PROVENANCE=true using temp/github-actions/src)
   - uv run --no-project python scripts/check-folder-hubs.py --base-ref origin/main
   - uv run --no-project python scripts/okf-audience.py --check
   - uv run --no-project python scripts/check-landscape.py
6. Stage explicit paths only (never git add -A), commit on branch auto/vault-<slug>, push, and open a Draft PR (gh pr create --draft --repo rtkelly13/obsidian-vault --title "[vault-auto] ...") listing the rig vault evidence and verification results. Never mark ready, approve, or auto-merge.
7. Remove the temporary worktree after pushing.
