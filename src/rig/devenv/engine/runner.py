"""Step runner orchestrating interactive and batch execution with Rich output."""

from __future__ import annotations

import logging

from rich.console import Console
from rich.panel import Panel
from rich.prompt import Confirm

from .context import StepContext
from .registry import Step

console = Console()
logger = logging.getLogger(__name__)


def print_step_header(step: Step, total_steps: int) -> None:
    """Render a clean Rich panel header for a step."""
    console.print()
    title = f"Step {step.step_number}/{total_steps}: {step.name}"
    console.print(
        Panel(
            f"[bold white]{step.description}[/bold white]",
            title=f"[bold cyan]{title}[/bold cyan]",
            border_style="cyan",
            expand=False,
        )
    )


def should_execute_step(step: Step, ctx: StepContext) -> bool:
    """Determine whether to run or skip a step based on context and confirmation."""
    if not step.requires_confirm:
        return True

    if ctx.mode == "express":
        return step.default_confirm

    if ctx.mode == "agent":
        return True

    prompt_msg = step.confirm_message or f"Would you like to run {step.name}?"
    return Confirm.ask(f"[bold yellow]{prompt_msg}[/bold yellow]", default=step.default_confirm)


def execute_step(step: Step, ctx: StepContext, total_steps: int) -> bool:
    """Execute a single step, handling confirmation, skip handler, and exceptions."""
    print_step_header(step, total_steps)

    if should_execute_step(step, ctx):
        try:
            step.func(ctx)
            console.print(f"[bold green]✓ Completed: {step.name}[/bold green]")
            return True
        except Exception as e:
            console.print(f"[bold red]✗ Step '{step.name}' failed: {e}[/bold red]")
            # Agent mode has no one to answer a prompt: record the failure and carry on.
            if ctx.mode != "agent" and not Confirm.ask("[yellow]Continue with remaining steps?[/yellow]", default=True):
                raise
            return False
    else:
        if step.skip_handler:
            try:
                step.skip_handler(ctx)
            except Exception as e:
                logger.error("Skip handler for step %r failed", step.name, exc_info=True)
                console.print(f"[bold yellow]Skip handler for '{step.name}' encountered: {e}[/bold yellow]")
        else:
            console.print(f"[dim]Skipped: {step.name}[/dim]")
        return True


def run_steps(ctx: StepContext, steps: list[Step], start_step: int = 1) -> None:
    """Execute a list of steps in order starting from start_step."""
    total = len(steps)
    for s in steps:
        if s.step_number < start_step:
            continue
        execute_step(s, ctx, total)
