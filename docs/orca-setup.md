# Orca setup

Part of the [Orca guide](orca.md): repo icons, per-repo setup and archive scripts, and updates.

## Repo icons

Orca draws only the lucide icons its picker offers, matched by exact name: `Folder`, `Code2`,
`SquareTerminal`, `Bot`, `Package`, `Database`, `Globe`, `Server`, `Cpu`, `Layers`, `Braces`,
`Rocket`, `Wrench`, `Briefcase`, `Building2`, `Palette`, `Gauge`, `Sparkles`, `Shapes`, `Box`.
Any other name shows as a folder, and `repo.update` ignores names that are not alphanumeric (such
as `git-compare`) but still reports success. For anything else, use `emoji:` (up to 16 characters)
or an image URL. The doctor fails an icon outside that set, and a test holds `config/orca.json`
to it. `OrcaRepoIcon.Lucide` in `src/Rig.Core/Orca/OrcaState.cs` mirrors the list; update it when Orca's
picker changes.

## Setup and archive scripts belong in `orca.yaml`

Orca reads `orca.yaml` from the root of each new worktree:

```yaml
scripts:
  setup: |
    set -e
    mkdir -p temp
    [ -e TODO.md ] || printf '# TODO: %s\n\n- [ ] Local tasks and notes (gitignored)\n' "$(git branch --show-current)" > TODO.md
    pnpm install
```

Each managed repo's setup starts with `set -e`, so the first failure fails the setup,
then the same two lines: they create the gitignored `temp/`
scratch folder and a gitignored `TODO.md` naming the branch, then install dependencies.

Orca also keeps its own local script per repo, in its per-repo settings.
`commandSourcePolicy` chooses between them, and when it is unset **any local script wins and
`orca.yaml` is ignored**. So the doctor reports a script as:

| Status | Meaning |
|---|---|
| OK | `orca.yaml` declares it and Orca uses it |
| WARN | it runs, but only from Orca's local settings, or a local copy overrides `orca.yaml` |
| FAIL | a new worktree would run something else, or nothing |

Because `orca.yaml` is read from the worktree, it takes effect once it is committed on the
base branch. The doctor reads `orca.yaml` from the repo's checkout at its registered path, so a
file there that is not yet committed reads OK while new worktrees will not get it. `sync` never writes repo files and never copies scripts from
`config/orca.json` into Orca; add `orca.yaml` to a repo through a PR.

## Updates

The Work desktop runs one Orca, `Work Orca`, on the default profile. Orca's in-app "restart to
update" runs the NSIS installer, which closes *every* `Orca.exe` but relaunches only the profile
that asked, so with more than one profile running it drops the others. rig applies updates
instead, so dismiss Orca's update prompts.

- electron-updater stages each download in `%LOCALAPPDATA%\orca-updater\pending\`
  (`update-info.json` and `orca-windows-setup.exe`) and never clears it after installing. An update
  is pending only when the installer's file version is newer than the installed build (the
  per-user Uninstall entry's `DisplayVersion`).
- **At restore**, before any window is inventoried, a pending update is installed silently
  (`--updated /S`, after checking the recorded SHA-512) when no Orca is running. The restore then
  launches Orca as usual. With Orca already running the update stays staged and the run
  log points at the command below.
- **On demand**:

  ```bash
  rig desktop workspace update-orca --config <plan> [--dry-run] [--close-timeout 60]
  ```

  It asks every Orca window to close and waits (Orca saves sessions as it quits) before
  force-killing survivors, waits out any installer Orca started itself on quit, installs if still
  behind, then relaunches every enabled Orca entry in its planned placement.
  It exits 0 with nothing to do when Orca is current, and 1 when the installer failed (Orca is
  still relaunched on the old build).
- If an update was applied from inside Orca anyway, `restart-app --name "Work Orca"` or the
  next restore brings it back.
