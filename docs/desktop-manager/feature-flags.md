# Feature flags

A feature flag groups launch entries, so a whole layout variant can be paused
without deleting its configuration. Declare the flags at the plan root (the
bundle root for a [bundled plan](plan-files.md#bundled-plans)) and tag entries
with a `feature` name:

```json
{
  "features": {
    "wt-terminals": true,
    "warp-terminals": false
  }
}
```

```json
{
  "name": "Warp Workspace 1",
  "type": "app",
  "path": "{warp-path}",
  "feature": "warp-terminals"
}
```

- When a feature is off, its entries are disabled exactly as `disabled: true` would
  disable them. Restore, placement, validation and the workspace diff all skip them.
- An entry with `disabled: true` stays disabled even when its feature is on. The
  per-entry switch wins.
- Entries with no `feature` are unaffected.
- An entry that names an undeclared feature is treated as off. `workspace features`
  exits non-zero and lists these entries, so a typo cannot quietly drop a window.

## Overriding for one run

```bash
# What is on, what is paused, and which entries belong to each
uv run desktop-manager workspace features

# Swap the active terminal variant for one restore
uv run desktop-manager workspace restore --enable warp-terminals --disable wt-terminals

# Both flags are repeatable and also work on audit and validate-plan
uv run desktop-manager workspace audit --enable warp-terminals
```

The command fails, rather than restoring the wrong layout, when you name an
undeclared feature or put the same feature in both `--enable` and `--disable`.

## Desktop features

A desktop ref in the bundle can carry a `feature` too. For example,
`personal-desktop` gates the Personal desktop.

- A desktop behind a feature that is off is dropped from the plan, not left empty.
- Restore **retires** it. Any virtual desktop with a switched-off desktop's name is
  removed, wherever it sits, before the desktop count is topped up. So switching off
  a desktop in the middle, such as Personal ahead of Lab, doesn't leave its old
  desktop to be renamed after the next one. Windows moves the removed desktop's
  windows onto the last planned desktop, so nothing is closed.
- Extra desktops with other names are left alone.
- `--enable personal-desktop` creates and names it again.

## Flags in the machine plan

- The Work desktop keeps two terminal layouts side by side. `wt-terminals` (on)
  opens four Windows Terminal sessions, two on each of screens 1 and 3, each
  running `claude`. `warp-terminals` (off) holds the previous three Warp sessions.
- Screen 2 works the same way. `work-chrome` (on) opens a believe-profile Chrome
  window. `work-fork` (off) holds the Fork window it replaced, because Fork now
  lives on the Review desktop.
