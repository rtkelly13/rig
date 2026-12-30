# Orca Automations (`config/automations/`)

Source-controlled definitions for scheduled [Orca](https://github.com/stablyai/orca) automations across estate machines. Each `.md` file in this directory (except `README.md`) declares one automation using YAML frontmatter for metadata and the Markdown body for its prompt.

## Frontmatter schema

| Field | Required | Type / Values | Default | Notes |
|---|---|---|---|---|
| `name` | Yes | string | — | Unique across files; reconciliation key matched against Orca's `automation.name`. |
| `enabled` | No | bool | `true` | Maps to `--enabled` / `--disabled`. |
| `role` | Yes | `personal` \| `factory` \| `any` | — | Filtered against this machine's role (`rig factory role`). |
| `os` | No | list or string of `macos`, `linux`, `windows` | any OS | Omit or leave empty to target every OS. |
| `provider` | Yes | string | — | Orca agent provider id (e.g. `antigravity`, `claude`, `codex`). |
| `schedule` | Yes | string | — | 5-field cron expression or RRULE matching Orca's `rrule` field. |
| `timezone` | No | string | `Europe/London` | IANA timezone passed to `--timezone`. |
| `repo` | Yes | relative path | — | Relative path under this machine's code root (e.g. `personal/rig`), resolved against `CodeRoot` (`~/code` on macOS, `/home/ryank/Work` on Linux). Path traversal (`..`) and rooted paths are rejected. |
| `workspace_mode` | Yes | `existing` \| `new-per-run` | — | `existing` passes `--workspace path:<resolved>`; `new-per-run` passes `--repo path:<resolved>`. |
| `setup` | No | `skip` \| `run` \| `inherit` | — | Only valid with `workspace_mode: new-per-run`; rejected when paired with `existing`. |
| `precheck` | No | string | none | Shell command Orca runs before launching the automation. |
| `precheck_timeout` | No | positive int (seconds) | — | Only valid when `precheck` is set. |
| `missed_run_grace_minutes` | No | positive int (minutes) | — | Passed to `--missed-run-grace-minutes`. |
| `reuse_session` | No | bool | `false` | Maps to `--reuse-session` / `--fresh-session`. |

The Markdown body after the closing `---` is trimmed and used verbatim as the automation prompt.

## CLI usage

```bash
# Dry-run against the local Orca instance
rig workspace orca automations

# Apply missing automations and drifted fields
rig workspace orca automations --apply

# Filter to one automation or emit JSON
rig workspace orca automations --name "Chrome Tab Triage" --json

# Dry-run a paired remote Orca host (e.g. dev-linux from macOS)
rig workspace orca automations --environment 100.66.13.122 --role factory --os linux --root /home/ryank/Work/personal
```

`rig workspace orca sync` also reconciles this directory automatically when `config/automations/` exists beside `config/orca.json` and `--repo` is not set. Live Orca automations not declared for the current machine are reported as `manual` (`unmanaged`) and are never deleted automatically.
