# pyright: reportMissingImports=false, reportAttributeAccessIssue=false
"""CLI entry point for the desktop-manager workspace tool.

Provides subcommands for workspace restore, validation, status, and startup installation.
"""

from __future__ import annotations

import sys
from pathlib import Path

import typer
from rich.console import Console

app = typer.Typer(name="desktop-manager", no_args_is_help=True, add_completion=False)
workspace_app = typer.Typer(name="workspace", no_args_is_help=True, help="Windows workspace management commands.")
projects_app = typer.Typer(name="projects", no_args_is_help=True, help="Project discovery, linking, and management.")
app.add_typer(workspace_app)
app.add_typer(projects_app)

console = Console()


@app.command(name="help")
def help_cmd() -> None:
    """Show a compact overview of every command, option, and subcommand."""
    import inspect

    from rich.table import Table
    from rich.text import Text

    # --- header ---
    console.print()
    console.print(
        Text("desktop-manager", style="bold cyan"),
        Text(" — shared-utilities virtual monorepo CLI", style="dim"),
    )
    console.print()

    # --- render a command group ---
    def _render_group(group_app: typer.Typer, group_name: str) -> None:
        for cmd_info in group_app.registered_commands:
            callback = cmd_info.callback
            if callback is None:
                continue
            name: str = cmd_info.name or callback.__name__.replace("_", "-")
            doc = (callback.__doc__ or "").strip().split("\n")[0]

            console.print(f"  [green]{group_name} {name}[/green]")
            console.print(f"    {doc}")

            sig = inspect.signature(callback)
            for param in sig.parameters.values():
                if isinstance(param.default, typer.models.OptionInfo):
                    opt_names = param.default.param_decls or (f"--{param.name.replace('_', '-')}",)
                    opt_help = param.default.help or ""
                    flags = ", ".join(opt_names)
                    console.print(f"      [cyan]{flags}[/cyan]  [dim]{opt_help}[/dim]")

            console.print()

    # --- workspace commands ---
    console.rule("[bold]Workspace commands[/bold]", style="dim")
    console.print()
    _render_group(workspace_app, "workspace")

    # --- project commands ---
    console.rule("[bold]Project commands[/bold]", style="dim")
    console.print()
    _render_group(projects_app, "projects")

    # --- linked project repos ---
    from desktop_manager.projects import collect_linked_projects

    projects = collect_linked_projects()
    if projects:
        console.rule("[bold]Linked project repos[/bold]", style="dim")
        console.print()
        tbl = Table(show_header=True, padding=(0, 2, 0, 2), box=None)
        tbl.add_column("Repo", style="bold green", no_wrap=True)
        tbl.add_column("Summary", style="white")
        for proj in projects:
            tbl.add_row(proj.name, proj.summary or "[dim]--[/dim]")
        console.print(tbl)
        console.print()

    # --- usage hint ---
    console.print("[dim]Run[/dim] desktop-manager <group> <command> --help [dim]for full details.[/dim]")
    console.print()


def help_main() -> None:
    """Entry point for `uv run help`."""
    help_cmd()


def _config_option() -> Path:
    """Placeholder — Typer resolves this via the Option default."""
    from desktop_manager.windows_workspace import default_plan_path

    return default_plan_path()


@workspace_app.command()
def restore(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan. Defaults to the platform default.",
    ),
    close: bool = typer.Option(False, "--close", help="Close existing windows before restoring."),
    strict: bool = typer.Option(False, "--strict", help="Fail if the plan does not fully cover targeted screens."),
    relaunch: bool = typer.Option(False, "--relaunch", help="Disable diff-based reuse; relaunch everything."),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without launching anything."),
) -> None:
    """Restore the workspace from a saved plan."""
    from desktop_manager.windows_workspace import (
        create_restore_run_logger,
        load_plan,
        restore_workspace_with_options,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)
    logger = None if dry_run else create_restore_run_logger(config_path)

    if strict:
        from desktop_manager.windows_workspace import validate_plan_structure

        structure_issues = validate_plan_structure(plan, strict=True)
        if structure_issues:
            for issue in structure_issues:
                console.print(f"[red]Structure issue:[/red] {issue}")
            raise typer.Exit(code=1)

    diff_existing = not relaunch
    actions = restore_workspace_with_options(
        plan,
        dry_run=dry_run,
        close_existing=close,
        diff_existing=diff_existing,
        logger=logger,
    )
    for action in actions:
        console.print(action)

    if logger is not None:
        console.print(f"\n[dim]Log:[/dim] {logger.run_log_path}")


@workspace_app.command(name="validate-plan")
def validate_plan_cmd(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    strict: bool = typer.Option(False, "--strict", help="Treat overlapping screen regions as errors."),
) -> None:
    """Validate the workspace plan JSON."""
    from desktop_manager.windows_workspace import (
        load_plan,
        validate_plan,
        validate_plan_structure,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)
    errors = validate_plan(plan)
    structure_issues = validate_plan_structure(plan, strict=strict)

    if errors:
        for error in errors:
            console.print(f"[red]Error:[/red] {error}")
    if structure_issues:
        for issue in structure_issues:
            console.print(f"[yellow]Structure:[/yellow] {issue}")

    if errors or structure_issues:
        raise typer.Exit(code=1)

    console.print("[green]Plan is valid.[/green]")


@workspace_app.command()
def status(
    verbose: bool = typer.Option(False, "--verbose", "-v", help="Show detailed window information."),
) -> None:
    """Show current desktop and window status."""
    if sys.platform != "win32":
        console.print("[red]Status is only available on Windows.[/red]")
        raise typer.Exit(code=1)

    from desktop_manager.windows_workspace import current_desktop_status

    desktop = current_desktop_status()
    console.print(f"Desktop: [bold]{desktop.name}[/bold]")
    if not desktop.captured_windows:
        console.print("  (no visible windows)")
        return
    for window in desktop.captured_windows:
        line = f"  - {window.title}"
        if verbose and window.process_name:
            line += f"  [dim]({window.process_name})[/dim]"
        if verbose and window.exe_path:
            line += f"  [dim]{window.exe_path}[/dim]"
        console.print(line)


@workspace_app.command(name="wire-machine")
def wire_machine(
    workspace: Path = typer.Option(
        ...,
        "--workspace",
        help="Root directory for the primary workspace (resolves {workspace} placeholders).",
    ),
    personal_workspace: Path = typer.Option(
        None,
        "--personal-workspace",
        help="Root directory for the personal workspace (resolves {personal-workspace} placeholders).",
    ),
    config: Path = typer.Option(
        None,
        "--config",
        help="Output path for the saved plan. Defaults to the platform default.",
    ),
) -> None:
    """Generate and save the machine workspace plan from the bespoke template."""
    from desktop_manager.windows_workspace import (
        build_bespoke_machine_plan,
        save_plan,
    )

    config_path = config or _config_option()
    plan = build_bespoke_machine_plan(workspace, personal_workspace=personal_workspace)
    save_plan(plan, config_path)

    console.print(f"[green]Saved workspace plan:[/green] {config_path}")
    console.print(f"[dim]Workspace:[/dim] {workspace}")
    if personal_workspace:
        console.print(f"[dim]Personal workspace:[/dim] {personal_workspace}")


@workspace_app.command(name="install-startup")
def install_startup(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    close: bool = typer.Option(False, "--close", help="Pass --close to the restore command at startup."),
    strict: bool = typer.Option(False, "--strict", help="Pass --strict to the restore command at startup."),
    relaunch: bool = typer.Option(False, "--relaunch", help="Pass --relaunch to the restore command at startup."),
) -> None:
    """Install a Windows Startup folder script that restores the workspace at login."""
    if sys.platform != "win32":
        console.print("[red]Startup installation is only available on Windows.[/red]")
        raise typer.Exit(code=1)

    from desktop_manager.windows_workspace import (
        render_startup_script,
        startup_folder_path,
    )

    config_path = config or _config_option()
    repo_root = Path(__file__).resolve().parents[2]
    script_content = render_startup_script(
        repo_root,
        config_path,
        close_existing=close,
        strict=strict,
        relaunch=relaunch,
    )

    startup_dir = startup_folder_path()
    startup_dir.mkdir(parents=True, exist_ok=True)
    script_path = startup_dir / "Workspace Restore.cmd"
    script_path.write_text(script_content, encoding="utf-8")

    console.print(f"[green]Installed startup script:[/green] {script_path}")
    console.print(f"[dim]Config:[/dim] {config_path}")
    console.print(f"[dim]Repo root:[/dim] {repo_root}")


@workspace_app.command(name="test-item")
def test_item(
    name: str = typer.Option(..., "--name", help="Name of the launch entry to test."),
    desktop: str = typer.Option(..., "--desktop", help="Name of the desktop containing the entry."),
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without launching."),
) -> None:
    """Launch and place a single entry for testing."""
    from desktop_manager.windows_workspace import (
        create_restore_run_logger,
        launch_single_entry,
        load_plan,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)
    logger = None if dry_run else create_restore_run_logger(config_path)
    actions = launch_single_entry(plan, desktop, name, dry_run=dry_run, logger=logger)
    for action in actions:
        console.print(action)


# ---------------------------------------------------------------------------
# Projects commands
# ---------------------------------------------------------------------------


@projects_app.command(name="list")
def projects_list() -> None:
    """List all projects currently linked in the projects/ directory."""
    from rich.table import Table

    from desktop_manager.projects import collect_linked_projects, get_projects_dir

    projects = collect_linked_projects()
    if not projects:
        console.print(f"[dim]No projects linked yet.[/dim]  ({get_projects_dir()})")
        console.print("[dim]Run[/dim] desktop-manager projects discover [dim]to find repos to link.[/dim]")
        return

    tbl = Table(show_header=True, padding=(0, 2, 0, 2), box=None)
    tbl.add_column("Repo", style="bold green", no_wrap=True)
    tbl.add_column("Path", style="dim")
    tbl.add_column("Summary", style="white")
    for proj in projects:
        tbl.add_row(proj.name, str(proj.path), proj.summary or "--")
    console.print(tbl)


@projects_app.command(name="discover")
def projects_discover() -> None:
    """Scan the peer directory for git repos not yet linked."""
    from desktop_manager.projects import discover_unlinked_projects, get_peer_dir

    peer = get_peer_dir()
    console.print(f"[dim]Scanning:[/dim] {peer}")
    console.print()

    unlinked = discover_unlinked_projects()
    if not unlinked:
        console.print("[green]All peer repos are already linked (or none found).[/green]")
        return

    console.print(f"Found [bold]{len(unlinked)}[/bold] unlinked repo(s):\n")
    for proj in unlinked:
        summary_part = f"  [dim]{proj.summary}[/dim]" if proj.summary else ""
        console.print(f"  [yellow]{proj.name}[/yellow]{summary_part}")
        console.print(f"    [dim]{proj.path}[/dim]")

    console.print()
    console.print("[dim]Run[/dim] desktop-manager projects link --name <name> [dim]to link a repo.[/dim]")
    console.print("[dim]Run[/dim] desktop-manager projects link-all [dim]to link everything.[/dim]")


@projects_app.command(name="link")
def projects_link(
    name: str = typer.Option(..., "--name", help="Name of the peer repo directory to link."),
    path: Path | None = typer.Option(
        None,
        "--path",
        help="Explicit path to a git repo. Overrides peer directory lookup.",
    ),
) -> None:
    """Link a single peer repo into the projects/ directory."""
    from desktop_manager.projects import get_peer_dir, link_project

    target = path.resolve() if path is not None else get_peer_dir() / name

    if not target.exists():
        console.print(f"[red]Not found:[/red] {target}")
        raise typer.Exit(code=1)

    try:
        link_path = link_project(target, name=name)
        console.print(f"[green]Linked[/green] {name} -> {target}")
        console.print(f"  [dim]{link_path}[/dim]")
    except (FileExistsError, ValueError) as exc:
        console.print(f"[red]Error:[/red] {exc}")
        raise typer.Exit(code=1) from None


@projects_app.command(name="link-all")
def projects_link_all() -> None:
    """Discover and link all unlinked peer repos at once."""
    from desktop_manager.projects import discover_unlinked_projects, link_project

    unlinked = discover_unlinked_projects()
    if not unlinked:
        console.print("[green]All peer repos are already linked (or none found).[/green]")
        return

    linked_count = 0
    for proj in unlinked:
        try:
            link_project(proj.path, name=proj.name)
            console.print(f"  [green]Linked[/green] {proj.name} -> {proj.path}")
            linked_count += 1
        except (FileExistsError, ValueError) as exc:
            console.print(f"  [red]Skipped[/red] {proj.name}: {exc}")

    console.print(f"\n[bold]{linked_count}[/bold] project(s) linked.")


@projects_app.command(name="clone")
def projects_clone(
    repo: str = typer.Option(..., "--repo", help="Git URL for the repository to clone."),
    name: str | None = typer.Option(None, "--name", help="Directory name to use under the peer repo directory."),
    branch: str | None = typer.Option(None, "--branch", help="Optional branch to clone."),
    no_link: bool = typer.Option(False, "--no-link", help="Clone the repo without linking it into projects/."),
) -> None:
    """Clone a repo into the peer directory and link it into projects/."""
    from subprocess import CalledProcessError

    from desktop_manager.projects import clone_project

    try:
        repo_path, link_path = clone_project(repo, name=name, branch=branch, link=not no_link)
    except (FileExistsError, CalledProcessError) as exc:
        console.print(f"[red]Error:[/red] {exc}")
        raise typer.Exit(code=1) from None

    console.print(f"[green]Cloned[/green] {repo} -> {repo_path}")
    if link_path is not None:
        console.print(f"[green]Linked[/green] {link_path.name}")
        console.print(f"  [dim]{link_path}[/dim]")


@projects_app.command(name="unlink")
def projects_unlink(
    name: str = typer.Option(..., "--name", help="Name of the linked project to remove."),
) -> None:
    """Remove a project symlink from the projects/ directory."""
    from desktop_manager.projects import unlink_project

    try:
        link_path = unlink_project(name)
        console.print(f"[green]Unlinked[/green] {name}")
        console.print(f"  [dim]Removed {link_path}[/dim]")
    except (FileNotFoundError, ValueError) as exc:
        console.print(f"[red]Error:[/red] {exc}")
        raise typer.Exit(code=1) from None


def main() -> None:
    """Entry point for the desktop-manager CLI."""
    app()


if __name__ == "__main__":
    main()
