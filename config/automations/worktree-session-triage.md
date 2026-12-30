---
name: "Worktree & Session Triage"
enabled: false
role: personal
os: [macos]
provider: antigravity
schedule: "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;BYHOUR=9;BYMINUTE=0"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
precheck: '/Applications/Orca.app/Contents/Resources/bin/orca worktree ps --limit 500 --json | jq -e "[.result.worktrees[] | select(.isMainWorktree == false)] | length > 0" >/dev/null'
precheck_timeout: 15
missed_run_grace_minutes: 720
reuse_session: false
---
Triage Orca worktrees, idle agent sessions, and disk leftovers on this machine using rig deterministic checks plus read-only session judgment:

1. Run deterministic cleardown first:
   - Run rig estate orca-worktrees --all --apply --json to remove only provably finished Orca worktrees (merged, landed, missing, leftover). If it exits 2 complaining about truncated worktree.ps, stop and report that rig runtime install is needed after PR 541 lands.
   - Run rig estate trim --root /Users/ryankelly/code --apply to delete idle build output (node_modules, .venv, bin/obj) in worktrees idle 7+ days without removing any worktree.
2. Gather remaining worktree, session, and disk state (read-only, never wake or message other agents):
   - Use the resolved Orca CLI (ORCA_CLI_COMMAND or /Applications/Orca.app/Contents/Resources/bin/orca) to run worktree ps --limit 1000 --json so you see every workspace, linked PR, unread flag, and agent session (agentType, state, lastAssistantMessage across Claude, Antigravity, Codex, OpenCode, and Grok).
   - Run rig estate decisions --root /Users/ryankelly/code --json to capture disk sizes and non-Orca leftovers (.claude/worktrees, repo temp folders, locked-path entries).
   - Only call orca agent read <orca_session_id:...> when an unread or ambiguous session has a truncated lastAssistantMessage. Never type into another agent pane or send wrapup prompts.
3. Preview shelving for the ambiguous middle (NEVER run shelve --apply or worktree rm --force):
   - For remaining Orca worktrees classified as dirty, unmerged, or after-merge that have been idle 7+ days, run rig estate shelve "<path>" --json (preview only) to separate clean shelve candidates (empty decision_needed) from worktrees blocked on a human decision (ignored files, .env, files over 50 MB, nested repos).
4. Clean up old Orca run tabs for this automation (older than 48 hours):
   - Look up this automation id via automations list --json (matching name "Worktree & Session Triage"), then inspect automations runs --id <id> --json and terminal list --json. Close completed run tabs older than 48 hours with terminal close --terminal <handle> --tab --json (never close the current running tab).
5. Output a concise five-section triage digest:
   - Cleared automatically: worktrees removed by orca-worktrees --apply and space freed by trim --apply.
   - Waiting on you / ready to land: unread sessions and open PRs whose agent finished with green checks or ended on a question.
   - Ready to shelve: idle worktrees whose shelve preview had zero decision_needed entries, with copy-paste rig estate shelve "<path>" --apply commands.
   - Needs human decision: after-merge worktrees with local commits, closed-pr worktrees, shelve refusals with their exact reason, and the largest non-Orca decision items (.claude/worktrees, temp/*, locked-path).
   - Active / kept: single-line summary count of active agents, open PRs, and recent clean worktrees left untouched.
