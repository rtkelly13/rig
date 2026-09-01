"""OpenCode default user config setup."""

from __future__ import annotations

import json
from copy import deepcopy
from pathlib import Path
from typing import Any, cast

from rich.console import Console

console = Console()

OPENCODE_DEFAULT_CONFIG: dict[str, Any] = {
    "$schema": "https://opencode.ai/config.json",
    "agent": {
        "explore": {"model": "github-copilot/gemini-3-flash-preview"},
        "general": {"model": "github-copilot/claude-sonnet-4.6"},
    },
}


def get_opencode_config_path() -> Path:
    """Return OpenCode user configuration path."""
    return Path.home() / ".config" / "opencode" / "config.json"


def merge_dicts_non_destructive(target: dict[str, Any], defaults: dict[str, Any]) -> None:
    """Recursively merge defaults without overwriting existing user keys."""
    for key, val in defaults.items():
        if key not in target:
            target[key] = deepcopy(val)
        elif isinstance(target[key], dict) and isinstance(val, dict):
            child_target = cast(dict[str, Any], target[key])
            child_defaults = cast(dict[str, Any], val)
            merge_dicts_non_destructive(child_target, child_defaults)


def setup_opencode(dry_run: bool = False) -> None:
    """Set up OpenCode user configuration."""
    path = get_opencode_config_path()
    existing: dict[str, Any] = {}
    if path.is_file():
        try:
            with path.open(encoding="utf-8") as f:
                data: object = json.load(f)
                if isinstance(data, dict):
                    existing = cast(dict[str, Any], data)
        except Exception:
            existing = {}

    merged = deepcopy(existing)
    merge_dicts_non_destructive(merged, OPENCODE_DEFAULT_CONFIG)

    if merged == existing:
        console.print(f"[green]✓ OpenCode config already configured:[/green] {path}")
        return

    if dry_run:
        console.print(f"[dim]Dry run: would merge defaults into {path}[/dim]")
        return

    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("w", encoding="utf-8") as f:
            json.dump(merged, f, indent=2)
            f.write("\n")
        console.print(f"[bold green]✓ Configured OpenCode default settings at {path}[/bold green]")
    except Exception as e:
        console.print(f"[yellow]! Failed to write OpenCode config: {e}[/yellow]")
