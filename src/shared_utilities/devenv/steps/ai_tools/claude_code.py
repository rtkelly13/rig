"""Claude Code settings baseline configuration (union/never-clobber)."""

from __future__ import annotations

import copy
import json
from dataclasses import dataclass
from pathlib import Path

from rich.console import Console

from shared_utilities.typed_json import try_decode

console = Console()

BASELINE_PERMISSIONS_ALLOW: list[str] = [
    "Bash(git:*)",
    "Bash(ls:*)",
    "Bash(mkdir:*)",
    "Bash(mv:*)",
    "Bash(cp:*)",
    "Bash(touch:*)",
    "Bash(chmod:*)",
    "Bash(head:*)",
    "Bash(tail:*)",
    "Bash(find:*)",
    "Bash(grep:*)",
    "Bash(rg:*)",
    "Bash(echo:*)",
    "Bash(sed:*)",
    "Bash(cat:*)",
    "Bash(source:*)",
    "Bash(uv:*)",
    "Bash(python:*)",
    "Bash(python3:*)",
    "Bash(npm:*)",
    "Bash(npx:*)",
    "Bash(pnpm:*)",
    "Bash(node:*)",
    "Bash(gh:*)",
    "Bash(curl:*)",
    "Bash(make:*)",
    "Bash(lsof:*)",
    "Bash(pkill:*)",
]

BASELINE_PREFERENCES: dict[str, object] = {
    "model": "opus[1m]",
    "effortLevel": "medium",
    "autoCompactEnabled": True,
    "autoCompactWindow": 200000,
    "skipWorkflowUsageWarning": True,
}

BASELINE_PERMISSION_PREFERENCES: dict[str, object] = {
    "defaultMode": "acceptEdits",
}

# MCP servers that need no credentials and no per-machine paths. Servers requiring
# an API key or a vault path are registered per-machine via `claude mcp add`, not
# baselined here — a baseline is only for what is safe on every machine.
BASELINE_MCP_SERVERS: dict[str, object] = {
    "chrome-devtools": {
        "command": "npx",
        "args": ["-y", "chrome-devtools-mcp@latest"],
    },
}


def get_claude_settings_path() -> Path:
    """Return ~/.claude/settings.json path."""
    return Path.home() / ".claude" / "settings.json"


def load_settings(path: Path) -> dict[str, object]:
    """Load settings from JSON file or return empty dict."""
    if not path.is_file():
        return {}
    try:
        with path.open(encoding="utf-8") as f:
            data: object = json.load(f)
            return try_decode(dict[str, object], data) or {}
    except (OSError, ValueError):
        return {}


@dataclass(slots=True, frozen=True)
class SettingsMerge:
    """Settings with the baseline merged in, and a line per addition."""

    settings: dict[str, object]
    changes: list[str]


def merge_claude_settings(existing: dict[str, object]) -> SettingsMerge:
    """Union-merge baseline into existing settings without clobbering."""
    changes: list[str] = []
    merged = copy.deepcopy(existing)

    # permissions.allow
    raw_perms = merged.get("permissions")
    permissions = try_decode(dict[str, object], raw_perms) or {}
    merged["permissions"] = permissions

    raw_allow = permissions.get("allow")
    allow = [str(x) for x in try_decode(list[object], raw_allow) or []]
    permissions["allow"] = allow

    existing_allow: set[str] = set(allow)
    for entry in BASELINE_PERMISSIONS_ALLOW:
        if entry not in existing_allow:
            allow.append(entry)
            existing_allow.add(entry)
            changes.append(f"+ permissions.allow: {entry}")

    for key, val in BASELINE_PERMISSION_PREFERENCES.items():
        if key not in permissions:
            permissions[key] = val
            changes.append(f"+ permissions.{key}: {val!r}")

    for key, val in BASELINE_PREFERENCES.items():
        if key not in merged:
            merged[key] = val
            changes.append(f"+ {key}: {val!r}")

    # mcpServers — union by server name. An existing server is never modified, even
    # if its definition differs from the baseline: ADR 0015 exists because clobbering
    # a hand-configured server destroys credentials that cannot be regenerated here.
    raw_servers = merged.get("mcpServers")
    servers = try_decode(dict[str, object], raw_servers) or {}
    if BASELINE_MCP_SERVERS or servers:
        merged["mcpServers"] = servers
    for name, config in BASELINE_MCP_SERVERS.items():
        if name not in servers:
            servers[name] = copy.deepcopy(config)
            changes.append(f"+ mcpServers.{name}")

    return SettingsMerge(merged, changes)


def save_claude_settings(path: Path, data: dict[str, object]) -> bool:
    """Save merged settings to disk."""
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
            f.write("\n")
        return True
    except Exception as e:
        console.print(f"[red]Failed to write Claude settings: {e}[/red]")
        return False


def setup_claude_code(dry_run: bool = False) -> None:
    """Execute Claude Code settings baseline merge."""
    path = get_claude_settings_path()
    existing = load_settings(path)
    merge = merge_claude_settings(existing)
    changes = merge.changes

    if not changes:
        console.print(f"[green]✓ Claude Code settings up to date:[/green] {path}")
        return

    console.print(f"[cyan]Applying {len(changes)} baseline updates to {path}:[/cyan]")
    for change in changes:
        console.print(f"  [dim green]{change}[/dim green]")

    if dry_run:
        console.print("[dim]Dry run: no changes written.[/dim]")
        return

    if save_claude_settings(path, merge.settings):
        console.print(f"[bold green]✓ Successfully updated Claude Code settings at {path}[/bold green]")
