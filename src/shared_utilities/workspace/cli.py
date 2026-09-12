"""CLI interface for managing the personal virtual monorepo estate.

Enforces ADR 0017: Nothing exists in the personal folder without the CLI managing it.
"""

from __future__ import annotations

import json
import pathlib

import typer
from rich.console import Console
from rich.panel import Panel
from rich.table import Table

from shared_utilities.workspace.engine import (
    audit_estate,
    clean_estate_item,
    estate_root_path,
    load_managed_specs,
    sync_estate_code_workspace,
    sync_estate_router,
)

app = typer.Typer(
    name="workspace",
    help="Virtual monorepo estate management for the personal folder.",
    no_args_is_help=True,
    add_completion=False,
)
console = Console()


@app.command(name="audit")
def audit_command(
    root: str | None = typer.Option(None, "--root", "-r", help="Path to personal estate root directory"),
    config: str | None = typer.Option(None, "--config", "-c", help="Path to managed-projects.json registry file"),
    json_output: bool = typer.Option(False, "--json", help="Output audit report as JSON"),
    strict: bool = typer.Option(False, "--strict", help="Fail with non-zero exit code if unmanaged items exist"),
) -> None:
    """Audit the personal folder against registered managed projects."""
    estate_dir = estate_root_path(root)
    cfg_path = pathlib.Path(config).resolve() if config else None
    specs = load_managed_specs(cfg_path) if cfg_path else None
    audit = audit_estate(estate_dir, specs=specs)

    if json_output:
        payload = {
            "estate_root": str(audit.estate_root),
            "is_clean": audit.is_clean,
            "total_items": audit.total_items,
            "managed_repos": [
                {"name": item.name, "path": str(item.path), "remote": item.remote_url} for item in audit.managed_repos
            ],
            "linked_worktrees": [{"name": item.name, "path": str(item.path)} for item in audit.linked_worktrees],
            "unmanaged_items": [
                {"name": item.name, "path": str(item.path), "kind": item.kind.value, "detail": item.detail}
                for item in audit.unmanaged_items
            ],
            "missing_managed_repos": [
                {"name": spec.name, "repo": spec.repo, "description": spec.description}
                for spec in audit.missing_managed_repos
            ],
            "known_system_items": [{"name": item.name, "path": str(item.path)} for item in audit.known_system_items],
        }
        typer.echo(json.dumps(payload, indent=2))
        if strict and not audit.is_clean:
            raise typer.Exit(code=1)
        return

    title = f"Personal Virtual Monorepo Audit: {estate_dir}"
    console.print(Panel.fit(f"[bold cyan]{title}[/bold cyan]", border_style="cyan"))

    # Managed Repos
    console.print(f"\n[bold green]✓ Managed Repositories ({len(audit.managed_repos)})[/bold green]")
    for item in audit.managed_repos:
        remote_str = f" [dim]({item.remote_url})[/dim]" if item.remote_url else ""
        console.print(f"  • [bold]{item.name}[/bold]{remote_str}")

    # Linked Worktrees
    if audit.linked_worktrees:
        console.print(f"\n[bold blue]⌥ Linked Git Worktrees ({len(audit.linked_worktrees)})[/bold blue]")
        for item in audit.linked_worktrees:
            console.print(f"  • [cyan]{item.name}[/cyan] [dim]({item.detail})[/dim]")

    # Known System Files
    if audit.known_system_items:
        console.print(f"\n[bold]⚙ System Orchestration Items ({len(audit.known_system_items)})[/bold]")
        for item in audit.known_system_items:
            console.print(f"  • [dim]{item.name}[/dim]")

    # Missing Managed Repos
    if audit.missing_managed_repos:
        console.print(f"\n[bold red]✗ Missing Declared Clones ({len(audit.missing_managed_repos)})[/bold red]")
        for spec in audit.missing_managed_repos:
            console.print(f"  • [red]{spec.name}[/red]: {spec.repo} [dim]({spec.description})[/dim]")

    # Unmanaged Items
    if audit.unmanaged_items:
        console.print(f"\n[bold yellow]! Unmanaged Items In Estate ({len(audit.unmanaged_items)})[/bold yellow]")
        for item in audit.unmanaged_items:
            kind_style = "red" if item.kind.value == "unmanaged_dir" else "yellow"
            console.print(f"  • [{kind_style}]{item.name}[/{kind_style}] [dim]({item.kind.value}: {item.detail})[/dim]")
        console.print(
            "\n[dim]Run 'workspace clean --dry-run' to inspect or register them in config/managed-projects.json[/dim]"
        )
    else:
        console.print("\n[bold green]SUCCESS: No unmanaged files or directories in estate root.[/bold green]")

    if strict and not audit.is_clean:
        raise typer.Exit(code=1)


@app.command(name="status")
def status_command(
    root: str | None = typer.Option(None, "--root", "-r", help="Path to personal estate root directory"),
    config: str | None = typer.Option(None, "--config", "-c", help="Path to managed-projects.json registry file"),
) -> None:
    """Show an inventory overview of all managed projects in the estate."""
    estate_dir = estate_root_path(root)
    cfg_path = pathlib.Path(config).resolve() if config else None
    specs = load_managed_specs(cfg_path)
    audit = audit_estate(estate_dir, specs=specs)

    table = Table(title=f"Estate Inventory — {estate_dir}", title_style="bold cyan")
    table.add_column("Repository", style="bold green", no_wrap=True)
    table.add_column("Status", no_wrap=True)
    table.add_column("Description")

    present_names = {item.name for item in audit.managed_repos}
    for spec in specs:
        status = "[green]Present[/green]" if spec.name in present_names else "[red]Missing[/red]"
        table.add_row(spec.name, status, spec.description or "[dim]--[/dim]")

    console.print(table)
    console.print(
        f"\n[dim]{len(present_names)}/{len(specs)} managed repos present · "
        f"{len(audit.unmanaged_items)} unmanaged items detected[/dim]\n"
    )


@app.command(name="clean")
def clean_command(
    root: str | None = typer.Option(None, "--root", "-r", help="Path to personal estate root directory"),
    config: str | None = typer.Option(None, "--config", "-c", help="Path to managed-projects.json registry file"),
    dry_run: bool = typer.Option(True, "--dry-run/--apply", help="Preview cleanup actions without deleting"),
    force: bool = typer.Option(False, "--force", help="Allow deletion of unmanaged git repos (only if clean)"),
) -> None:
    """Enforce the invariant: remove unmanaged files and directories from the personal folder."""
    estate_dir = estate_root_path(root)
    cfg_path = pathlib.Path(config).resolve() if config else None
    specs = load_managed_specs(cfg_path) if cfg_path else None
    audit = audit_estate(estate_dir, specs=specs)

    if not audit.unmanaged_items:
        console.print("[bold green]✓ Estate is clean. Nothing to remove.[/bold green]")
        return

    mode = "[bold cyan][DRY-RUN][/bold cyan] " if dry_run else "[bold red][APPLY][/bold red] "
    console.print(f"{mode}Found {len(audit.unmanaged_items)} unmanaged item(s) in {estate_dir}:\n")

    for item in audit.unmanaged_items:
        if item.kind.value == "unmanaged_repo" and not force:
            console.print(f"  [yellow]Skipped repo {item.name} (requires --force to remove git clones)[/yellow]")
            continue

        ok, msg = clean_estate_item(item, dry_run=dry_run)
        if ok:
            console.print(f"  [green]{msg}[/green]")
        else:
            console.print(f"  [red]{msg}[/red]")


@app.command(name="sync")
def sync_command(
    root: str | None = typer.Option(None, "--root", "-r", help="Path to personal estate root directory"),
    config: str | None = typer.Option(None, "--config", "-c", help="Path to managed-projects.json registry file"),
) -> None:
    """Synchronize root AGENTS.md, CLAUDE.md symlink, and personal.code-workspace."""
    estate_dir = estate_root_path(root)
    cfg_path = pathlib.Path(config).resolve() if config else None
    specs = load_managed_specs(cfg_path)

    console.print(f"[bold cyan]Synchronizing estate orchestration in {estate_dir}...[/bold cyan]\n")

    # 1. Sync AGENTS.md and symlink CLAUDE.md
    agents_path, claude_path = sync_estate_router(estate_dir, specs)
    console.print(f"  ✓ Generated [green]{agents_path.name}[/green] ({len(specs)} managed projects mapped)")
    console.print(f"  ✓ Updated symlink [green]{claude_path.name}[/green] -> [dim]{agents_path.name}[/dim]")

    # 2. Sync personal.code-workspace
    code_ws_path = sync_estate_code_workspace(estate_dir, specs)
    console.print(f"  ✓ Synchronized [green]{code_ws_path.name}[/green]")

    console.print("\n[bold green]Estate orchestration successfully synchronized.[/bold green]")


def main() -> None:
    app()


if __name__ == "__main__":
    main()
