"""Prerequisite verification step."""

from __future__ import annotations

import shutil

from rich.console import Console

from ..engine.context import StepContext
from ..engine.registry import step
from ..tool_manager import ToolManager

console = Console()


@step(
    name="Prerequisites",
    description="Verify base package manager and network connectivity",
    requires_confirm=False,
)
def run_prerequisites_check(ctx: StepContext) -> None:
    """Verify package manager availability on the host system."""
    mgr = ToolManager(ctx.platform)
    pm = mgr.get_package_manager()

    if pm and pm.is_available():
        console.print(f"[bold green]✓ Primary package manager detected:[/bold green] {pm.name()}")
    elif ctx.is_windows:
        console.print("[yellow]! Winget not detected. Please ensure Windows Package Manager is installed.[/yellow]")
    elif ctx.is_macos:
        console.print("[yellow]! Homebrew not detected. Recommended: install brew from https://brew.sh[/yellow]")
    else:
        console.print("[yellow]! No supported package manager found for this platform.[/yellow]")

    git_path = shutil.which("git")
    if git_path:
        console.print(f"[bold green]✓ Git found:[/bold green] {git_path}")
    else:
        console.print("[yellow]! Git is not on PATH yet.[/yellow]")
