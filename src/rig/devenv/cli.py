"""Typer CLI entrypoint for development environment management."""

from __future__ import annotations

import typer
from rich.console import Console
from rich.table import Table

from .doctor.core import run_doctor
from .engine.context import StepContext, get_current_platform
from .engine.registry import registry
from .engine.runner import run_steps
from .steps import ai_tools, fonts, git, github_cli, runtimes, terminal, tools
from .steps.ai_tools.claude_code import setup_claude_code
from .steps.ai_tools.skills import (
    discover_skills,
    get_global_agent_skill_dirs,
    get_registered_plugins,
    install_skills_globally,
    register_plugin_source,
    sync_all_plugins,
    unregister_plugin_source,
)
from .tool_manager import ToolManager

app = typer.Typer(
    name="devenv",
    help="Unified development environment manager (tools, runtimes, fonts, git, AI coding agents, custom skills).",
    no_args_is_help=True,
)
skills_app = typer.Typer(
    name="skills",
    help="Plugin-based skill manager: discover, vendor, and globally install AI agent skills across tools.",
    no_args_is_help=True,
)
vendor_app = typer.Typer(
    name="vendor",
    help="Manage skill plugins and upstream vendored sources (Git repositories and local skill packages).",
    no_args_is_help=True,
)
skills_app.add_typer(vendor_app, name="vendor")
app.add_typer(skills_app, name="skills")
console = Console()


@app.command("setup")
def setup_cmd(
    mode: str = typer.Option("full", "--mode", "-m", help="Setup mode: full, express, agent"),
    step: int = typer.Option(1, "--step", "-s", help="Start from step N"),
    dry_run: bool = typer.Option(False, "--dry-run", help="Report planned changes without modifying system"),
    interactive: bool = typer.Option(False, "--interactive", help="Prompt for interactive tool installs (Windows)"),
) -> None:
    """Run the development environment onboarding wizard."""
    platform = get_current_platform()
    ctx = StepContext(
        platform=platform,
        mode=mode,
        dry_run=dry_run,
        use_silent_mode=not interactive,
    )

    steps = registry.get_steps_for_platform(platform)
    console.print(f"[bold cyan]Starting Development Environment Setup ({platform.value} - {mode} mode)[/bold cyan]")

    try:
        run_steps(ctx, steps, start_step=step)
        console.print("\n[bold green]✓ Setup sequence complete![/bold green]")
    except KeyboardInterrupt:
        console.print("\n[yellow]Setup interrupted by user.[/yellow]")
        raise typer.Exit(code=130) from None


@app.command("update")
def update_cmd() -> None:
    """Sync all vendored skill plugins and update installed development tools."""
    console.print("[bold cyan]Updating Development Environment...[/bold cyan]\n")

    # 1. Sync all skill plugins
    console.print("[cyan]1. Syncing vendored skill plugins...[/cyan]")
    sync_all_plugins()
    install_skills_globally()

    # 2. Update system tools
    console.print("\n[cyan]2. Checking and updating system tools...[/cyan]")
    platform = get_current_platform()
    tm = ToolManager(platform)
    tm.update_all_tools()

    console.print("\n[bold green]✓ Environment update complete![/bold green]")


@app.command("doctor")
def doctor_cmd(
    check: bool = typer.Option(False, "--check", "-c", help="Run full code quality gates and test suite"),
    full: bool = typer.Option(False, "--full", "-f", help="Run quality gates across the entire repository"),
) -> None:
    """Validate environment health across tools, runtimes, git, fonts, and AI assistants."""
    rc = run_doctor()
    if check:
        from .doctor.core import run_quality_checks

        check_rc = run_quality_checks(full=full)
        if check_rc != 0:
            raise typer.Exit(code=check_rc)
    raise typer.Exit(code=rc)


@app.command("check")
def check_cmd(
    full: bool = typer.Option(False, "--full", "-f", help="Run quality gates across the entire repository"),
) -> None:
    """Run verification suite: ruff linter/formatter, pyright typecheck, and pytest suite."""
    from .doctor.core import run_quality_checks

    rc = run_quality_checks(full=full)
    raise typer.Exit(code=rc)


@app.command("tools")
def tools_cmd(
    update: bool = typer.Option(
        False,
        "--update",
        "-u",
        help="Also upgrade every package the platform package manager owns (brew upgrade / winget upgrade --all)",
    ),
) -> None:
    """Inspect and manage development tools."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full")
    tools.run_tools_setup(ctx)
    if update and not ToolManager(platform).update_all_tools():
        console.print("[bold red]Package upgrade did not run: no package manager found, or it failed.[/bold red]")
        raise typer.Exit(code=1)


@app.command("runtimes")
def runtimes_cmd() -> None:
    """Configure Python (uv) and Node.js (fnm) runtime environments."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full")
    runtimes.run_runtimes_setup(ctx)


@app.command("fonts")
def fonts_cmd() -> None:
    """Install or check developer Nerd Fonts."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full")
    fonts.run_fonts_setup(ctx)


@app.command("terminal")
def terminal_cmd(
    dry_run: bool = typer.Option(False, "--dry-run", help="Report planned changes without modifying system"),
) -> None:
    """Configure terminal environment and emulator settings."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full", dry_run=dry_run)
    terminal.run_terminal_setup(ctx)


@app.command("git")
def git_cmd() -> None:
    """Configure Git identity and SSH keys."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full")
    git.run_git_setup(ctx)


@app.command("gh")
def gh_cmd(
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would be written without writing it"),
) -> None:
    """Install the personal gh scope overlay that the workspace devenv enforces."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full", dry_run=dry_run)
    github_cli.run_github_cli_setup(ctx)


@app.command("claude")
def claude_cmd(
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would change without writing it"),
) -> None:
    """Merge the Claude Code settings baseline and install the session-ledger SessionEnd hook."""
    setup_claude_code(dry_run=dry_run)


@app.command("ai")
def ai_cmd() -> None:
    """Configure AI coding assistants (AGY, Claude Code baseline, OpenCode, browser profiles, skills)."""
    platform = get_current_platform()
    ctx = StepContext(platform=platform, mode="full")
    ai_tools.run_ai_tools_setup(ctx)


@app.command("models")
def models_cmd(
    agent: str | None = typer.Option(
        None,
        "--agent",
        "-a",
        help="Filter by agent CLI: codex, opencode, antigravity (agy), or claude-code (claude).",
    ),
    provider: str | None = typer.Option(
        None,
        "--provider",
        "-p",
        help="Filter by upstream model provider: openai, anthropic, google, deepseek, github-copilot, etc.",
    ),
    as_json: bool = typer.Option(
        False,
        "--json",
        help="Output models list as formatted JSON.",
    ),
) -> None:
    """Enumerate AI models supported across coding assistants in rig."""
    from rig.models.cli import list_models_cmd

    list_models_cmd(agent=agent, provider=provider, as_json=as_json)


@skills_app.command("list")
def skills_list_cmd() -> None:
    """List discovered skills across all enabled plugins."""
    skills = discover_skills()
    target_dirs = get_global_agent_skill_dirs()

    table = Table(title=f"Discovered AI Skills ({len(skills)})", show_header=True)
    table.add_column("Skill Name", style="cyan")
    table.add_column("Plugin Source", style="magenta")
    table.add_column("Description", style="white")

    for s in skills:
        table.add_row(s.name, s.plugin_name, s.description)

    console.print(table)
    console.print()
    console.print(f"[bold cyan]Configured Global Deployment Targets ({len(target_dirs)}):[/bold cyan]")
    for name, path in target_dirs.items():
        console.print(f"  • [green]{name}:[/green] {path}")


@skills_app.command("install")
def skills_install_cmd(
    dry_run: bool = typer.Option(False, "--dry-run", help="Report links that would be created without modifying files"),
) -> None:
    """Install/symlink all discovered skills globally across all AI coding agents."""
    install_skills_globally(dry_run=dry_run)


@skills_app.command("sync")
def skills_sync_cmd() -> None:
    """Sync/update all registered skill plugins into the local vendor store."""
    results = sync_all_plugins()
    failed = [name for name, ok in results.items() if not ok]
    if failed:
        console.print(f"[yellow]Some plugins failed to sync: {', '.join(failed)}[/yellow]")
        raise typer.Exit(code=1)


@vendor_app.command("list")
def vendor_list_cmd() -> None:
    """List all configured skill plugin sources."""
    plugins = get_registered_plugins()
    table = Table(title="Registered Skill Plugins / Vendors", show_header=True)
    table.add_column("Plugin Name", style="cyan")
    table.add_column("Location / Repository", style="white")
    table.add_column("Enabled", justify="center")

    for p in plugins:
        st = "[green]✓ Yes[/green]" if p.enabled else "[dim]No[/dim]"
        table.add_row(p.name, p.location, st)

    console.print(table)


@vendor_app.command("add")
def vendor_add_cmd(
    name: str = typer.Argument(..., help="Identifier for the skill plugin"),
    location: str = typer.Argument(..., help="Git URL or local directory path"),
) -> None:
    """Register a new skill plugin source."""
    register_plugin_source(name, location)


@vendor_app.command("remove")
def vendor_remove_cmd(
    name: str = typer.Argument(..., help="Identifier of the skill plugin to remove"),
) -> None:
    """Remove a skill plugin source."""
    ok = unregister_plugin_source(name)
    if not ok:
        raise typer.Exit(code=1)


@vendor_app.command("sync")
def vendor_sync_cmd() -> None:
    """Vendor / sync all registered skill plugins."""
    skills_sync_cmd()


def main() -> None:
    app()


if __name__ == "__main__":
    main()
