---
name: "Weekly Factory Host Hygiene & Auto-Update"
enabled: true
role: factory
os: [linux]
provider: antigravity
schedule: "0 6 * * 1"
timezone: Europe/London
repo: personal/rig
workspace_mode: existing
missed_run_grace_minutes: 720
reuse_session: false
---
Run weekly user-space maintenance and a read-only OS, security, and sandbox audit on `dev-linux`.

Hard boundaries:
- Never run `sudo`, `su`, `doas`, `pacman -Syu`, or unattended `omarchy update`.
- Never reboot or power off the host. This machine uses LUKS disk encryption, so an unattended reboot stops at the boot passphrase prompt and leaves the host offline.
- Never kill a running desktop Orca window.
- Never edit tracked files, commit, push, or mutate GitHub PRs or issues.

1. Safe user-space auto-updates (no sudo, no reboot)
- Record current versions before updating (`rig runtime status`, `mise ls`, `npm list -g @openartifactsai/cli --depth=0`, `orca status --json`) so the final report shows exact old -> new changes.
- Update the `rig` runtime from `origin/main` in `/home/ryank/Work/personal/.worktrees/rig/factory-daily`:
  `cd /home/ryank/Work/personal/.worktrees/rig/factory-daily && git fetch origin main && git checkout --detach origin/main && rig runtime install --repo /home/ryank/Work/personal/.worktrees/rig/factory-daily && rig jobs install && systemctl --user restart rig-web.service`
- Update `mise`-managed user-space tools (`mise upgrade` covering `beads`, `pi`, `node`, `pnpm`, and other installed tools) and `@openartifactsai/cli` (`npm i -g @openartifactsai/cli@latest`).
- Re-sync agent contexts and tool inventory:
  `rig devenv claude && rig devenv codex && rig devenv opencode && rig devenv agy && rig devenv estate-rules && rig factory tools`
- Reconcile source-controlled Orca automations:
  `rig workspace orca automations --apply`
- Check the latest `stablyai/orca` Linux AppImage release (`gh release view --repo stablyai/orca --json tagName`) against the running Orca version (`orca status --json`). If a newer release exists:
  - Download `orca-linux.AppImage` to `/home/ryank/.local/bin/orca-ide.new` (for example `gh release download <tag> --repo stablyai/orca --pattern 'orca-linux.AppImage' --output /home/ryank/.local/bin/orca-ide.new --clobber`).
  - Verify `/home/ryank/.local/bin/orca-ide.new` is non-empty (`test -s /home/ryank/.local/bin/orca-ide.new`) and run `chmod +x /home/ryank/.local/bin/orca-ide.new`. If download or verification fails, remove `/home/ryank/.local/bin/orca-ide.new` and leave `/home/ryank/.local/bin/orca-ide` untouched.
  - Back up the existing binary when present (`cp -p /home/ryank/.local/bin/orca-ide /home/ryank/.local/bin/orca-ide.bak`).
  - Atomically swap it into place (`mv -f /home/ryank/.local/bin/orca-ide.new /home/ryank/.local/bin/orca-ide`) without killing any running desktop Orca window, so `orca-serve.service --supervise` or the next restart picks it up cleanly.

2. Read-only OS, security, and sandbox audit (never run `sudo` or reboot)
- Run `checkupdates`. Exit code 2 means the system is up to date; exit code 0 lists pending Arch/Omarchy updates; report any other exit code as a failure.
- Highlight pending updates for `linux*` kernels, `glibc`, `openssl`, `systemd`, `tailscale`, or `podman`.
- Compare `uname -r` against installed kernel packages (`pacman -Q | grep -E '^linux(-[a-z0-9]+)? '`) and flag when a reboot is needed to pick up an already installed kernel.
- Whenever OS updates wait, remind the operator that Omarchy updates must run interactively via `omarchy update` (not raw `pacman -Syu`), and never unattended because a kernel reboot stops at the LUKS disk encryption prompt.
- Verify sandbox, factory auth, web service, and systemd user units:
  - `podman info --format '{{.Host.Security.Rootless}}'` (must report `true`)
  - `rig factory doctor`
  - `rig factory token --account rtkelly-labs`
  - `rig factory token --account umbound`
  - `rig tools status web`
  - `systemctl --user is-active rig-jobs.timer rig-web.service orca-serve.service`

3. Weekly host report (4 sections)
Return a concise report with these four sections:
- **Updated automatically.** Old -> new versions for `rig` runtime, `mise` tools, `@openartifactsai/cli`, agent context syncs, and Orca automations reconciled.
- **Orca status.** Running version vs latest `stablyai/orca` release, and whether a newer `orca-linux.AppImage` was staged at `/home/ryank/.local/bin/orca-ide` (with backup status).
- **Pending OS updates and reboot flag.** Pending package count, highlighted core/security packages (`linux*`, `glibc`, `openssl`, `systemd`, `tailscale`, `podman`), running vs installed kernel comparison, and the exact `omarchy update` command when updates wait (noting the LUKS passphrase prompt).
- **Host health.** Pass/fail summary for rootless `podman`, `rig factory doctor`, `rig factory token --account rtkelly-labs`, `rig factory token --account umbound`, `rig tools status web`, and `systemctl --user is-active rig-jobs.timer rig-web.service orca-serve.service`, plus any failing step details.
