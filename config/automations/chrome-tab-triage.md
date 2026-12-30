---
name: "Chrome Tab Triage"
enabled: true
role: personal
os: [macos]
provider: antigravity
schedule: "0 9,21 * * *"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
precheck: 'pgrep -xq "Google Chrome"'
precheck_timeout: 15
missed_run_grace_minutes: 180
reuse_session: false
---
Triage open Google Chrome tabs on this machine using rig and LLM judgment to separate active work from finished clutter:

1. Run rig chrome-tabs prune --unattended. If it reports Skipped: because a live call is active, stop immediately and report that the run was skipped.
2. Run rig chrome-tabs list --json and rig chrome-tabs rank --json to read every open tab (titles, URLs, flags, alerts, groups, and keep scores).
3. Contextually stack related open PRs and keep only the lowest open PR tab per stack:
   - Whenever a repository has 2+ open PR tabs, inspect their branches, titles, descriptions, and changed files with gh pr list / gh pr view.
   - Identify PRs that are contextually stackable (same feature/subsystem/bugfix, direct dependency, or overlapping implementation files — ignore unrelated features that only share boilerplate wiring like Program.cs or command-ownership.json).
   - If the upper PR branch already builds cleanly on the lower PR (already branch-chained or clean git ancestry without needing a rebase) and they are not yet in a GitHub stack, link them bottom-to-top with gh stack link <bottom-url> <top-url>.
   - If overlapping PRs both target the default branch (e.g. main) and need a rebase before gh stack link, do NOT rebase or force-push unattended; report the pair and suggested gh stack link command under "Stackable PRs (needs rebase)" in your summary.
   - For any detected stack (native gh stack, branch-chained, or contextually overlapping), close all upper PR tabs in Chrome and keep only the lowest open PR tab (never close pinned/audible tabs; if an upper PR tab is currently selected, select the lowest open PR tab first before closing it).
4. Use your judgment across the remaining tabs to cluster tabs by topic/session and decide what else to close vs keep:
   - Hard keep (never close): pinned tabs, audible tabs, any video/voice call (Meet, Zoom, Teams, Slack huddle, etc.), and the active/selected tab (except upper stack PRs handled in Step 3).
   - Close dead and one-shot tabs: completed OAuth/login/SSO/callback pages, auth code tabs, browser settings, blank new tabs, and broken/network-error/404 tabs.
   - Close finished research and ephemeral clutter: ad-hoc web searches (Google/etc.), parked domain-for-sale pages, Coming Soon placeholders, generic marketing/pricing landing pages, and throwaway lookup tabs from a brainstorm or comparison session once they no longer represent active work.
   - Keep active work and ongoing setup: lowest open PR per stack and standalone open PRs/issues/repos, local dev apps (localhost / 127.0.0.1), Gmail/Calendar/communications, active docs/reference tied to current work, and live admin/account/provisioning consoles (domain registrars, npm/GitHub org settings, cloud consoles, trademark/registry tools).
   - When a tab is ambiguous or borderline, keep it and list it under "Borderline (kept)" in your summary rather than closing it.
5. Close only the tabs you decided to remove via /usr/bin/osascript -l JavaScript (JXA), verifying exact window ID, tab ID, title, and URL before calling target.close() so shifted or navigated tabs are never closed.
6. Run rig chrome-tabs organise --unattended --no-github --no-sites --idle-minutes 1 --wait-minutes 5 to group remaining tabs when idle. Wait for it to finish completely before continuing. If it stops with a macOS Accessibility error, do not retry in a loop; record the exact message and continue.
7. Clean up old Orca tabs for this automation (older than 48 hours): use the resolved Orca CLI (ORCA_CLI_COMMAND or orca) to run automations runs --id 86f3e0ad-e2cc-4885-9611-812070b84e83 --json and terminal list --json. For any completed run older than 48 hours (by createdAt/startedAt) whose terminalSessionId matches a tab in terminal list, or any exited Chrome Tab Triage run tab not belonging to a run from the last 48 hours (never close the current running tab), close it with terminal close --terminal <handle> --tab --json.
8. After organise and Orca tab cleanup finish, run rig chrome-tabs list --json once more and output a concise summary: before/after tab counts, tabs pruned by rig, PR stacks linked or flagged for rebase, tabs you closed with brief reasons, grouping outcome, old Orca run tabs cleaned up, remaining Chrome tabs by category, and any borderline tabs left open for manual review.
