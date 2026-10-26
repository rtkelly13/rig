"""Agent browser profile provisioning step and shell integration."""

from __future__ import annotations

import sys
from pathlib import Path

from rich.console import Console

console = Console()

PROFILES = ["dev", "personal"]


def inject_agent_browser_shell_helpers(dry_run: bool = False) -> None:
    """Inject AGENT_BROWSER_PROFILE env and shortcut aliases into user shell profile."""
    if dry_run:
        return

    home = Path.home()
    if sys.platform == "win32":
        profile_file = home / "Documents" / "WindowsPowerShell" / "Microsoft.PowerShell_profile.ps1"
        snippet = (
            "\n# Agent Browser Helpers\n"
            '$env:AGENT_BROWSER_PROFILE = "dev"\n'
            'Set-Alias agent-browser-dev "agent-browser --profile dev"\n'
            'Set-Alias agent-browser-personal "agent-browser --profile personal"\n'
        )
    else:
        profile_file = home / ".zshrc"
        snippet = (
            "\n# Agent Browser Helpers\n"
            'export AGENT_BROWSER_PROFILE="dev"\n'
            'alias agent-browser-dev="uv run agent-browser --profile dev"\n'
            'alias agent-browser-personal="uv run agent-browser --profile personal"\n'
        )

    if not profile_file.is_file():
        return

    try:
        content = profile_file.read_text(encoding="utf-8")
        if "AGENT_BROWSER_PROFILE" not in content:
            profile_file.write_text(content + snippet, encoding="utf-8")
            console.print(f"[bold green]✓ Injected Agent Browser shell helpers into {profile_file.name}[/bold green]")
    except (OSError, UnicodeError) as e:
        console.print(f"[yellow]Could not update shell profile for agent browser: {e}[/yellow]")


def setup_agent_browser_profiles(dry_run: bool = False) -> None:
    """Provision ~/.agent-browser-profiles directory layout and shell helpers."""
    base_dir = Path.home() / ".agent-browser-profiles"
    if dry_run:
        console.print(f"[dim]Dry run: would ensure {base_dir} profiles exist[/dim]")
        return

    base_dir.mkdir(parents=True, exist_ok=True)
    for p in PROFILES:
        profile_path = base_dir / p
        profile_path.mkdir(parents=True, exist_ok=True)

    console.print(f"[bold green]✓ Agent-browser profiles initialized in {base_dir}[/bold green]")
    inject_agent_browser_shell_helpers(dry_run=dry_run)
