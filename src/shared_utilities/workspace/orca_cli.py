"""`workspace orca`: check the Orca install against `config/orca.json`."""

from __future__ import annotations

import json
import pathlib
from dataclasses import dataclass

import typer
from rich.markup import escape
from rich.table import Table

from shared_utilities.devenv.ui import make_console, table_box
from shared_utilities.typed_json import decode_json
from shared_utilities.workspace.engine import config_file_path, estate_root_path
from shared_utilities.workspace.orca import CONFIG_RELATIVE_PATH, diagnose, load_policy, take_snapshot
from shared_utilities.workspace.packages import Status

orca_cli = typer.Typer(
    name="orca",
    help="Check the Orca install (agent flags, workspace folder, repos) against config/orca.json.",
    no_args_is_help=True,
    add_completion=False,
)
console = make_console()

_STYLE = {
    Status.OK: "green",
    Status.WARN: "yellow",
    Status.FAIL: "bold red",
    Status.MANUAL: "cyan",
    Status.SKIP: "dim",
}


@dataclass(slots=True, frozen=True)
class _Project:
    name: str
    enabled: bool = True


@dataclass(slots=True, frozen=True)
class _ManagedProjects:
    projects: tuple[_Project, ...] = ()


def _managed_project_names(registry: pathlib.Path) -> tuple[str, ...]:
    managed = decode_json(_ManagedProjects, registry.read_text(encoding="utf-8"))
    return tuple(project.name for project in managed.projects if project.enabled)


@orca_cli.command(name="doctor")
def doctor_command(
    config: str | None = typer.Option(None, "--config", "-c", help="Path to orca.json"),
    estate_root: str | None = typer.Option(None, "--root", help="Estate root holding the managed projects"),
    json_output: bool = typer.Option(False, "--json", help="Output findings as JSON"),
) -> None:
    """Compare Orca's saved settings and live repos with config/orca.json. Read-only; exits 1 on any failure."""
    policy_path = pathlib.Path(config).resolve() if config else config_file_path().parent.parent / CONFIG_RELATIVE_PATH
    findings = diagnose(
        load_policy(policy_path),
        take_snapshot(),
        estate_root=estate_root_path(estate_root),
        managed_projects=_managed_project_names(config_file_path()),
    )

    if json_output:
        payload = [
            {"subject": f.subject, "check": f.check, "status": f.status.value, "detail": f.detail, "fix": f.fix}
            for f in findings
        ]
        typer.echo(json.dumps(payload, indent=2))
    else:
        table = Table(title=f"Orca vs {policy_path.name}", expand=True, box=table_box())
        table.add_column("Subject", style="bold", no_wrap=True)
        table.add_column("Check", no_wrap=True)
        table.add_column("Status", no_wrap=True)
        table.add_column("Detail")
        last = ""
        for f in findings:
            name = f.subject if f.subject != last else ""
            last = f.subject
            detail = escape(f.detail) + (f"\n[dim]fix: {escape(f.fix)}[/dim]" if f.fix else "")
            style = _STYLE[f.status]
            table.add_row(name, f.check, f"[{style}]{f.status.value}[/{style}]", detail)
        console.print(table)

    if any(f.status is Status.FAIL for f in findings):
        raise typer.Exit(code=1)
