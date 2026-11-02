"""`estate orca`: Orca's sidebar against the layout managed-projects.json declares.

Kept apart from `cli.py`, which registers it, so neither module grows past the
size ratchet. The comparison is in `orca.py` and the Orca client in
`orca_runtime.py`.
"""

from __future__ import annotations

import pathlib

import typer
from pydantic import TypeAdapter
from rich.console import Console
from rich.table import Table

from rig import roots
from rig.estate import orca
from rig.estate.github_archived import archived_slugs
from rig.estate.orca_runtime import OrcaRuntime, OrcaUnavailableError

console = Console()
err = Console(stderr=True)

_FINDINGS: TypeAdapter[list[orca.Finding]] = TypeAdapter(list[orca.Finding])


def _print(findings: list[orca.Finding]) -> None:
    if not findings:
        console.print("[green]Orca matches managed-projects.json[/green]")
        return
    table = Table(title=f"{len(findings)} difference(s) from the declared Orca layout", title_style="bold")
    table.add_column("kind")
    table.add_column("repo")
    table.add_column("path", style="dim")
    table.add_column("reason")
    table.add_column("action")
    table.add_column("command", style="cyan")
    for item in findings:
        table.add_row(item.kind, item.repo, item.path, item.reason, item.suggested_action, item.command)
    console.print(table)


def _archived(declared: list[orca.Declared], state: orca.Snapshot) -> frozenset[str]:
    """Which declared or registered estate repos GitHub reports archived; warns when it cannot be asked."""
    registered = [r.slug for r in state.registrations if r.slug and r.slug.split("/")[0] in orca.ESTATE_OWNERS]
    found = archived_slugs([p.slug for p in declared] + registered)
    if found is None:
        err.print('[yellow]GitHub could not be asked which repos are archived; only "archived": true counts[/yellow]')
        return frozenset()
    return found


def orca_layout(
    config: str | None = typer.Option(None, "--config", "-c", help="Path to managed-projects.json"),
    code_root: str | None = typer.Option(None, "--code-root", help="Folder holding the group folders (default ~/code)"),
    user_data: str | None = typer.Option(
        None, "--orca-data", help="Orca's user-data folder (default: this platform's)"
    ),
    apply: bool = typer.Option(False, "--apply", help="Register, create groups and move projects to match."),
    as_json: bool = typer.Option(False, "--json", help="Write the findings as JSON to stdout"),
) -> None:
    """Orca's projects and groups against the `orca.group` each managed project declares.

    Reports unregistered clones, projects in the wrong group, missing groups,
    stale registrations, and estate repos in Orca that managed-projects.json
    does not place. Read-only unless --apply, which registers clones, creates
    groups and moves projects through the running Orca app; what is left
    afterwards needs a config change or a clone.
    """
    root = pathlib.Path(code_root).expanduser() if code_root else roots.code_root()
    try:
        declared = orca.load_declared(pathlib.Path(config).resolve() if config else roots.managed_projects_config())
        runtime = OrcaRuntime.connect(pathlib.Path(user_data).expanduser() if user_data else None)
        archived = _archived(declared, orca.snapshot(runtime))
        carried: list[orca.Finding] = []
        if apply:
            carried = orca.apply(
                runtime,
                declared,
                code_root=root,
                log=lambda line: err.print(f"[green]{line}[/green]"),
                archived=archived,
            )
        findings = orca.audit(declared, orca.snapshot(runtime), code_root=root, archived=archived)
        findings += [c for c in carried if c not in findings]
    except (OSError, ValueError, OrcaUnavailableError) as e:
        err.print(f"[red]{e}[/red]")
        raise typer.Exit(2) from e

    if as_json:
        typer.echo(_FINDINGS.dump_json(findings, indent=2).decode())
    else:
        _print(findings)
