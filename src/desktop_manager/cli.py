# pyright: reportMissingImports=false, reportAttributeAccessIssue=false
"""CLI entry point for the desktop-manager workspace tool.

Provides subcommands for workspace restore, validation, status, and startup installation.
"""

from __future__ import annotations

import contextlib
import getpass
import io
import os
import subprocess
import sys
import time
from collections.abc import Callable, Generator
from dataclasses import dataclass
from pathlib import Path

import typer
from rich.console import Console

from desktop_manager.chrome.cli import chrome_tabs_app
from desktop_manager.chrome.traces_cli import traces_app
from desktop_manager.claude_sessions.cli import claude_sessions_app
from desktop_manager.models import DesktopPlan, RestoreRunLogger, WorkspacePlan
from desktop_manager.runtime_cli import runtime_app
from shared_utilities import tracing
from shared_utilities.platforms import Platform, requires

app = typer.Typer(name="desktop-manager", no_args_is_help=True, add_completion=False)
workspace_app = typer.Typer(name="workspace", no_args_is_help=True, help="Windows workspace management commands.")
projects_app = typer.Typer(name="projects", no_args_is_help=True, help="Project discovery, linking, and management.")
app.add_typer(workspace_app)
app.add_typer(projects_app)
app.add_typer(claude_sessions_app)
app.add_typer(chrome_tabs_app)
app.add_typer(runtime_app)


def _make_output_encoding_safe() -> None:
    """Stop unencodable window titles from crashing redirected output.

    When stdout is piped to a file (e.g. the startup restore log), Python uses
    the locale encoding (cp1252 on Windows) with strict error handling, so a
    window title containing a character like "✳" raises UnicodeEncodeError
    mid-render and aborts the run. Degrade such characters instead.
    """
    for stream in (sys.stdout, sys.stderr):
        if isinstance(stream, io.TextIOWrapper):
            with contextlib.suppress(ValueError):
                stream.reconfigure(errors="replace")


_make_output_encoding_safe()
console = Console()


def _console_safe_text(value: str) -> str:
    return value.encode("cp1252", errors="replace").decode("cp1252")


def _virtual_desktop_event_callback(logger: RestoreRunLogger | None) -> Callable[[str], None]:
    def _callback(message: str) -> None:
        safe_message = _console_safe_text(message)
        console.print(f"[dim]{safe_message}[/dim]")
        if logger is not None:
            logger.log(safe_message)

    return _callback


@dataclass(frozen=True, slots=True)
class _DiffSection:
    desktop: str
    screen: str
    lines: tuple[str, ...]


def _wait_diff_sections(diff: str) -> list[_DiffSection]:
    sections: list[_DiffSection] = []
    current_desktop: str | None = None
    current_screen: str | None = None
    current_lines: list[str] = []

    def flush() -> None:
        nonlocal current_screen, current_lines
        if current_desktop is None or current_screen is None:
            current_lines = []
            return
        sections.append(_DiffSection(current_desktop, current_screen, tuple(current_lines)))
        current_lines = []

    for raw_line in diff.splitlines():
        line = raw_line.rstrip()
        if not line or line == "Workspace Diff":
            continue
        if line.startswith("Screen "):
            flush()
            current_screen = line
            continue
        if not line.startswith(" "):
            flush()
            current_desktop = line
            current_screen = None
            continue
        if current_screen is not None:
            current_lines.append(line)

    flush()
    return sections


@dataclass(frozen=True, slots=True)
class _PlannedProcess:
    desktop_name: str
    entry_name: str
    process_name: str | None


@dataclass(frozen=True, slots=True)
class _DiffSectionKey:
    desktop: str
    screen: str


def _wait_diff_for_console(diff: str, previous_diff: str | None) -> str:
    if previous_diff is None:
        return diff

    previous_sections = {
        _DiffSectionKey(section.desktop, section.screen): section.lines
        for section in _wait_diff_sections(previous_diff)
    }
    changed_sections = [
        section
        for section in _wait_diff_sections(diff)
        if previous_sections.get(_DiffSectionKey(section.desktop, section.screen)) != section.lines
    ]
    if not changed_sections:
        return diff

    lines = ["Workspace Diff"]
    last_desktop: str | None = None
    for section in changed_sections:
        desktop, screen, section_lines = section.desktop, section.screen, section.lines
        if desktop != last_desktop:
            lines.append("")
            lines.append(desktop)
            last_desktop = desktop
        lines.append(screen)
        lines.extend(section_lines)
    return "\n".join(lines)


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

    # --- claude session commands ---
    console.rule("[bold]Claude session commands[/bold]", style="dim")
    console.print()
    _render_group(claude_sessions_app, "claude-sessions")

    # --- chrome tab commands ---
    console.rule("[bold]Chrome tab commands[/bold]", style="dim")
    console.print()
    _render_group(chrome_tabs_app, "chrome-tabs")
    _render_group(traces_app, "chrome-tabs traces")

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


def _workspace_diff_is_clean(diff: str) -> bool:
    return all(token not in diff for token in ("missing:", "extra:", "misplaced:", "borrowed:"))


def _filter_plan_to_desktop(plan: WorkspacePlan, *, desktop: str) -> WorkspacePlan:
    filtered_desktops = [item for item in plan.desktops if item.name == desktop]
    return WorkspacePlan(
        version=plan.version,
        workspace=plan.workspace,
        personal_workspace=plan.personal_workspace,
        switch_delay_ms=plan.switch_delay_ms,
        desktops=filtered_desktops,
        notes=plan.notes,
        aliases=plan.aliases,
        features=plan.features,
    )


def _load_plan_with_features(
    config_path: Path,
    *,
    enable: list[str],
    disable: list[str],
    require_existing_paths: bool = False,
) -> WorkspacePlan:
    """Load a plan with feature toggles applied, reporting bad flag names cleanly."""
    from desktop_manager.windows_workspace import UnknownFeatureError, load_plan

    try:
        return load_plan(
            config_path,
            require_existing_paths=require_existing_paths,
            enable_features=enable,
            disable_features=disable,
        )
    except UnknownFeatureError as error:
        console.print(f"[red]Feature error:[/red] {error}")
        raise typer.Exit(code=1) from error


def _print_active_features(plan: WorkspacePlan) -> None:
    """Show resolved feature state so a paused variant is never a silent surprise."""
    if not plan.features:
        return
    rendered = "  ".join(
        f"[green]{name}=on[/green]" if enabled else f"[dim]{name}=off[/dim]"
        for name, enabled in sorted(plan.features.items())
    )
    console.print(f"[bold]Features:[/bold] {rendered}")


def _plan_for_scope(
    plan: WorkspacePlan,
    *,
    desktop: str | None,
    screen: int | None,
) -> WorkspacePlan:
    scoped_plan = _filter_plan_to_desktop(plan, desktop=desktop) if desktop is not None else plan
    if screen is not None:
        scoped_plan = _filter_plan_to_screen(scoped_plan, desktop=None, screen=screen)
    return scoped_plan


@workspace_app.command()
@requires(Platform.WINDOWS)
def restore(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan. Defaults to the platform default.",
    ),
    desktop: str | None = typer.Option(
        None,
        "--desktop",
        help="Only restore a single desktop by name (e.g. Personal, Work, Admin).",
    ),
    screen: int | None = typer.Option(
        None,
        "--screen",
        min=1,
        help="Only restore entries placed on the specified screen within the targeted desktop(s).",
    ),
    enable_feature: list[str] = typer.Option(
        [],
        "--enable",
        metavar="FEATURE",
        help="Turn a plan feature on for this run, overriding its default. Repeatable.",
    ),
    disable_feature: list[str] = typer.Option(
        [],
        "--disable",
        metavar="FEATURE",
        help="Turn a plan feature off for this run, overriding its default. Repeatable.",
    ),
    close: bool = typer.Option(False, "--close", help="Close existing windows before restoring."),
    strict: bool = typer.Option(False, "--strict", help="Fail if the plan does not fully cover targeted screens."),
    relaunch: bool = typer.Option(False, "--relaunch", help="Disable diff-based reuse; relaunch everything."),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without launching anything."),
    wait_for_success: bool = typer.Option(
        False,
        "--wait-for-success",
        help="After restore, check every 10 seconds whether the UI state still matches the plan.",
    ),
    wait_poll_seconds: float = typer.Option(
        10.0,
        "--wait-poll-seconds",
        min=0.0,
        help="Seconds between wait-for-success checks.",
    ),
    wait_max_checks: int = typer.Option(
        18,
        "--wait-max-checks",
        min=1,
        help="Maximum wait-for-success checks before giving up if success is never reached.",
    ),
    wait_checks_after_success: int = typer.Option(
        3,
        "--wait-checks-after-success",
        min=1,
        help="Additional checks to run after the first successful state before continuing.",
    ),
) -> None:
    """Restore the workspace from a saved plan."""
    from desktop_manager.windows_workspace import (
        clear_virtual_desktop_event_callback,
        create_restore_run_logger,
        render_workspace_diff,
        restore_workspace_with_options,
        set_virtual_desktop_event_callback,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    if not dry_run and desktop is None and screen is None:
        from desktop_manager.placement import monitor_shortfall
        from desktop_manager.plan import load_plan_context
        from desktop_manager.restore import open_monitor_shortfall_note

        shortfall = monitor_shortfall(
            load_plan_context(config_path, enable_features=enable_feature, disable_features=disable_feature)
        )
        if shortfall is not None:
            note_path = open_monitor_shortfall_note(shortfall.required, shortfall.live)
            console.print(
                f"[yellow]Workspace restore skipped:[/yellow] plan needs {shortfall.required} screens, "
                f"only {shortfall.live} detected. Opened note {note_path}."
            )
            raise typer.Exit(code=0)

    plan = _load_plan_with_features(config_path, enable=enable_feature, disable=disable_feature)
    _print_active_features(plan)
    # The restore handler resolves `--desktop` to an absolute virtual-desktop index
    # itself, so it must see every desktop. Dropping the others here renumbered the
    # target to 1 and restored onto the wrong desktop -- and, because the reuse pass
    # only considers windows already on the targeted index, it relaunched everything
    # instead of adopting the windows sitting on the real one.
    restore_plan = _plan_for_scope(plan, desktop=None, screen=screen)
    scoped_plan = _plan_for_scope(plan, desktop=desktop, screen=screen)
    logger = None if dry_run else create_restore_run_logger(config_path)

    if strict:
        from desktop_manager.windows_workspace import validate_plan_structure

        expected_screen_count = 0 if screen is not None else None
        structure_issues = validate_plan_structure(
            scoped_plan, expected_screen_count=expected_screen_count, strict=True
        )
        if structure_issues:
            for issue in structure_issues:
                console.print(f"[red]Structure issue:[/red] {issue}")
            raise typer.Exit(code=1)

    # The display guard pauses while this lock is held, so it neither snapshots a
    # half-restored layout nor drags windows back while the restore moves them.
    restore_lock = contextlib.ExitStack()
    if not dry_run:
        restore_lock.enter_context(_hold_restore_lock())
    set_virtual_desktop_event_callback(_virtual_desktop_event_callback(logger))
    try:
        diff_existing = not relaunch
        actions = restore_workspace_with_options(
            restore_plan,
            dry_run=dry_run,
            close_existing=close,
            diff_existing=diff_existing,
            logger=logger,
            target_desktop=desktop,
        )
        for action in actions:
            console.print(action)

        if not dry_run:
            time.sleep(3.0)
            actual_plan = _current_workspace_status_for_scope(plan, desktop=desktop, screen=screen)
            console.print("\n[bold]Final Status[/bold]")
            console.print(_console_safe_text(render_workspace_diff(scoped_plan, actual_plan)))

        if not dry_run and wait_for_success:
            is_stable = _wait_for_restore_success(
                plan,
                desktop=desktop,
                screen=screen,
                logger=logger,
                poll_seconds=wait_poll_seconds,
                max_checks=wait_max_checks,
                checks_after_success=wait_checks_after_success,
            )
            if not is_stable:
                raise typer.Exit(code=1)

        if logger is not None:
            console.print(f"\n[dim]Log:[/dim] {logger.run_log_path}")
    finally:
        clear_virtual_desktop_event_callback()
        restore_lock.close()


@contextlib.contextmanager
def _hold_restore_lock() -> Generator[None]:
    from desktop_manager.display_guard import RESTORE_LOCK_FILE_NAME, hold_lock, lock_dir

    lock_path = lock_dir() / RESTORE_LOCK_FILE_NAME
    with hold_lock(lock_path, timeout_seconds=2.0, sleep=time.sleep) as acquired:
        # Two restores fighting over the same windows leave neither layout, and the
        # guard would resume and snapshot mid-restore once the first one finished.
        if not acquired:
            console.print(f"[red]Another workspace restore is already running ({lock_path}).[/red]")
            raise typer.Exit(code=1)
        yield


def _wait_for_restore_success(
    plan: WorkspacePlan,
    *,
    desktop: str | None,
    screen: int | None,
    logger: RestoreRunLogger | None,
    poll_seconds: float = 10.0,
    max_checks: int = 18,
    checks_after_success: int = 3,
) -> bool:
    from desktop_manager.windows_workspace import render_workspace_diff

    target_plan = _plan_for_scope(plan, desktop=desktop, screen=screen)

    console.print("\n[bold]Wait For Success[/bold]")
    saw_success = False
    success_checks_remaining: int | None = None
    previous_diff: str | None = None
    for check_index in range(1, max_checks + 1):
        actual_plan = _current_workspace_status_for_scope(plan, desktop=desktop, screen=screen)
        diff = render_workspace_diff(target_plan, actual_plan)
        is_success = _workspace_diff_is_clean(diff)
        status_label = "success" if is_success else "not yet stable"
        diff_changed = diff != previous_diff
        console.print(f"Check {check_index}: {status_label}")
        if diff_changed:
            console_diff = _wait_diff_for_console(diff, previous_diff)
            console.print(_console_safe_text(console_diff))
        else:
            console.print("No Change")
        if logger is not None:
            logger.log(
                f"Wait-for-success check {check_index}: {status_label} changed={'yes' if diff_changed else 'no'}"
            )
            if diff_changed:
                for line in diff.splitlines():
                    logger.log(f"WAIT {line}")
        if is_success:
            saw_success = True
            if success_checks_remaining is None:
                success_checks_remaining = checks_after_success
            else:
                success_checks_remaining -= 1
            if success_checks_remaining <= 0:
                return True
        elif saw_success:
            console.print(f"[red]Regression detected after initial success on check {check_index}.[/red]")
            if logger is not None:
                logger.log(f"Wait-for-success regression detected on check {check_index}")
            return False
        previous_diff = diff
        if check_index < max_checks:
            time.sleep(poll_seconds)
    return saw_success


def _current_workspace_status_for_scope(
    plan: WorkspacePlan,
    *,
    desktop: str | None,
    screen: int | None,
) -> WorkspacePlan:
    from desktop_manager.windows_workspace import current_workspace_status, current_workspace_status_for_desktop_indexes

    if desktop is not None:
        target_indexes = [index for index, item in enumerate(plan.desktops) if item.name == desktop]
        actual_plan = current_workspace_status_for_desktop_indexes([index + 1 for index in target_indexes])
    else:
        actual_plan = current_workspace_status(desktop_count=len(plan.desktops))
    if screen is not None:
        actual_plan = _filter_plan_to_screen(actual_plan, desktop=None, screen=screen)
    return actual_plan


@workspace_app.command()
@requires(Platform.WINDOWS)
def audit(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan. Defaults to the platform default.",
    ),
    desktop: str | None = typer.Option(
        None,
        "--desktop",
        help="Only audit a single desktop by name (e.g. Personal, Work, Admin).",
    ),
    screen: int | None = typer.Option(
        None,
        "--screen",
        min=1,
        help="Only audit entries placed on the specified screen within the targeted desktop(s).",
    ),
    enable_feature: list[str] = typer.Option(
        [],
        "--enable",
        metavar="FEATURE",
        help="Audit against the plan with this feature on, overriding its default. Repeatable.",
    ),
    disable_feature: list[str] = typer.Option(
        [],
        "--disable",
        metavar="FEATURE",
        help="Audit against the plan with this feature off, overriding its default. Repeatable.",
    ),
) -> None:
    """Compare the saved workspace plan to the live desktop state without changing anything."""
    from desktop_manager.windows_workspace import render_workspace_diff

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = _load_plan_with_features(config_path, enable=enable_feature, disable=disable_feature)
    scoped_plan = _plan_for_scope(plan, desktop=desktop, screen=screen)
    actual_plan = _current_workspace_status_for_scope(plan, desktop=desktop, screen=screen)
    diff = render_workspace_diff(scoped_plan, actual_plan)

    console.print("[bold]Workspace Audit[/bold]")
    console.print(_console_safe_text(diff))
    if _workspace_diff_is_clean(diff):
        console.print("[green]Audit passed.[/green]")
        return
    console.print("[yellow]Audit found drift.[/yellow]")
    raise typer.Exit(code=1)


def _filter_plan_to_screen(plan: WorkspacePlan, *, desktop: str | None, screen: int) -> WorkspacePlan:
    filtered_desktops: list[DesktopPlan] = []
    for item in plan.desktops:
        if desktop is not None and item.name != desktop:
            continue
        filtered_entries = [
            entry for entry in item.launch if entry.placement is not None and entry.placement.screen == screen
        ]
        filtered_windows = [window for window in item.captured_windows if window.screen_number == screen]
        filtered_desktops.append(
            DesktopPlan(name=item.name, launch=filtered_entries, captured_windows=filtered_windows)
        )
    return WorkspacePlan(
        version=plan.version,
        workspace=plan.workspace,
        personal_workspace=plan.personal_workspace,
        switch_delay_ms=plan.switch_delay_ms,
        desktops=filtered_desktops,
        notes=plan.notes,
        aliases=plan.aliases,
        features=plan.features,
    )


@workspace_app.command(name="validate-plan")
def validate_plan_cmd(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    strict: bool = typer.Option(False, "--strict", help="Treat overlapping screen regions as errors."),
    enable_feature: list[str] = typer.Option(
        [],
        "--enable",
        metavar="FEATURE",
        help="Validate the plan with this feature on, overriding its default. Repeatable.",
    ),
    disable_feature: list[str] = typer.Option(
        [],
        "--disable",
        metavar="FEATURE",
        help="Validate the plan with this feature off, overriding its default. Repeatable.",
    ),
) -> None:
    """Validate the workspace plan JSON."""
    from desktop_manager.windows_workspace import (
        validate_plan,
        validate_plan_structure,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = _load_plan_with_features(config_path, enable=enable_feature, disable=disable_feature)
    errors = validate_plan(plan, require_existing_paths=True)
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


@workspace_app.command(name="features")
def features_cmd(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan. Defaults to the platform default.",
    ),
) -> None:
    """List the plan's feature toggles, their default state, and what sits behind each."""
    from desktop_manager.windows_workspace import UnknownFeatureError, parse_plan_json

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    try:
        # Read the plan without applying the flags: this command exists to show what a
        # feature owns, and a switched-off desktop is absent from the applied plan.
        plan = parse_plan_json(
            config_path.read_text(encoding="utf-8"),
            source=str(config_path),
            base_dir=config_path.parent,
        )
    except UnknownFeatureError as error:
        console.print(f"[red]Feature error:[/red] {error}")
        raise typer.Exit(code=1) from error

    if not plan.features:
        console.print("[yellow]This plan declares no features.[/yellow]")
        return

    console.print("[bold]Workspace Features[/bold]")
    for name, enabled in sorted(plan.features.items()):
        state = "[green]on[/green]" if enabled else "[dim]off (paused)[/dim]"
        console.print(f"\n  {name}: {state}")
        for desktop in plan.desktops:
            if desktop.feature == name:
                console.print(_console_safe_text(f"    - {desktop.name}: whole desktop"))
            for entry in desktop.launch:
                if entry.feature == name:
                    console.print(_console_safe_text(f"    - {desktop.name}: {entry.name}"))

    unowned = [
        f"{desktop.name}/{entry.name}"
        for desktop in plan.desktops
        for entry in desktop.launch
        if entry.feature is not None and entry.feature not in plan.features
    ]
    unowned.extend(
        f"{desktop.name} (whole desktop)"
        for desktop in plan.desktops
        if desktop.feature is not None and desktop.feature not in plan.features
    )
    if unowned:
        # A reference to an undeclared feature resolves to off, so surface it
        # rather than letting a typo quietly delete a window from every restore.
        console.print("\n[red]Referencing undeclared features (treated as off):[/red]")
        for item in unowned:
            console.print(_console_safe_text(f"  - {item}"))
        raise typer.Exit(code=1)


@workspace_app.command()
@requires(Platform.WINDOWS)
def status(
    verbose: bool = typer.Option(False, "--verbose", "-v", help="Show detailed window information."),
) -> None:
    """Show current desktop and window status."""
    from desktop_manager.windows_workspace import current_workspace_status, get_virtual_desktop_count

    status_plan = current_workspace_status(desktop_count=get_virtual_desktop_count())
    for index, desktop in enumerate(status_plan.desktops):
        if index > 0:
            console.print()
        console.print(f"Desktop: [bold]{desktop.name}[/bold]")
        if not desktop.captured_windows:
            console.print("  (no visible windows)")
            continue
        for window in desktop.captured_windows:
            line = f"  - {window.title}"
            if window.screen_number is not None:
                line += f"  [dim]screen {window.screen_number}[/dim]"
            if verbose and window.process_name:
                line += f"  [dim]({window.process_name})[/dim]"
            if verbose and window.exe_path:
                line += f"  [dim]{window.exe_path}[/dim]"
            console.print(_console_safe_text(line))


@workspace_app.command(name="wire-machine")
@requires(Platform.WINDOWS)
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


@workspace_app.command(name="export-plan")
@requires(Platform.WINDOWS)
def export_plan(
    workspace: Path = typer.Option(
        None,
        "--workspace",
        help="Workspace root used to convert desktop 1 terminals into launch commands.",
    ),
    desktop_count: int | None = typer.Option(
        None,
        "--desktop-count",
        help="Override the detected virtual desktop count when exporting.",
    ),
    config: Path = typer.Option(
        None,
        "--config",
        help="Output path for the saved plan. Defaults to the platform default.",
    ),
    bundle: bool = typer.Option(
        False,
        "--bundle",
        help="Export a bundle root plus one file per desktop instead of a single JSON file.",
    ),
    desktop_dir: str = typer.Option(
        "desktops",
        "--desktop-dir",
        help="Relative directory used for per-desktop files when --bundle is enabled.",
    ),
) -> None:
    """Capture the current desktop layout and export a draft restore plan."""
    from desktop_manager.windows_workspace import (
        capture_workspace_plan,
        clear_virtual_desktop_event_callback,
        save_plan,
        save_plan_bundle,
        set_virtual_desktop_event_callback,
    )

    config_path = config or _config_option()
    set_virtual_desktop_event_callback(_virtual_desktop_event_callback(None))
    try:
        plan = capture_workspace_plan(desktop_count=desktop_count, workspace=workspace)
        if bundle:
            save_plan_bundle(plan, config_path, desktop_dir_name=desktop_dir)
        else:
            save_plan(plan, config_path)
    finally:
        clear_virtual_desktop_event_callback()

    console.print(f"[green]Exported workspace plan:[/green] {config_path}")
    console.print(f"[dim]Mode:[/dim] {'bundle' if bundle else 'single file'}")
    if workspace:
        console.print(f"[dim]Workspace:[/dim] {workspace}")
    if desktop_count is not None:
        console.print(f"[dim]Desktop count:[/dim] {desktop_count}")


@workspace_app.command(name="install-startup")
@requires(Platform.WINDOWS)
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
    """Register a logon-triggered scheduled task that restores the workspace at login.

    A scheduled task is used instead of a Startup-folder script because Windows
    silently skips Startup-folder items on fast-startup boots, lock/unlock, and
    RDP reconnects.
    """
    from desktop_manager import runtime
    from desktop_manager.windows_workspace import (
        STARTUP_TASK_NAME,
        legacy_startup_script_paths,
        render_startup_runner_script,
        render_startup_task_xml,
        startup_folder_path,
    )

    log_dir: Path | None = None
    if runtime.running_copy(__file__):
        # Run from an installed copy, the task follows `current` rather than this
        # copy, so a later `runtime install` or `rollback` moves it without re-registering.
        repo_root = runtime.current_link()
        config_path = config or repo_root / runtime.PLAN_RELATIVE
        task_dir = runtime.runtime_root()
        log_dir = runtime.workspace_logs_dir()
    else:
        config_path = config or _config_option()
        repo_root = Path(__file__).resolve().parents[2]
        task_dir = repo_root / "desktop-manager"

        # The task is machine-global, so whichever checkout installs it owns every
        # future logon. On 2026-09-25 an install from a linked worktree repointed it
        # at that worktree's stale runner and the next restore failed silently.
        main_checkout = _main_checkout_root(repo_root)
        if main_checkout is not None and not _same_path(main_checkout, repo_root):
            console.print("[red]install-startup must run from the main checkout, not a linked worktree.[/red]")
            console.print(f"[dim]This checkout:[/dim] {repo_root}")
            console.print(f"[dim]Main checkout:[/dim] {main_checkout}")
            raise typer.Exit(code=1)

    runner_script_content = render_startup_runner_script(
        repo_root,
        config_path,
        close_existing=close,
        strict=strict,
        relaunch=relaunch,
        log_dir=log_dir,
    )
    runner_script_path = task_dir / "workspace-startup-runner.cmd"
    runner_script_path.write_text(runner_script_content, encoding="utf-8")

    user_id = current_user_id()
    task_xml = render_startup_task_xml(repo_root, runner_script_path, user_id=user_id)
    task_xml_path = task_dir / "workspace-restore-task.xml"
    task_xml_path.write_text(task_xml, encoding="utf-16")

    result = tracing.run(
        ["schtasks", "/Create", "/TN", STARTUP_TASK_NAME, "/XML", str(task_xml_path), "/F"],
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        console.print(f"[red]Failed to register scheduled task '{STARTUP_TASK_NAME}'.[/red]")
        console.print(_console_safe_text((result.stderr or result.stdout).strip()))
        raise typer.Exit(code=1)

    # Migrate away from the old Startup-folder launcher so it can't double-run.
    removed: list[Path] = []
    for legacy in legacy_startup_script_paths(startup_folder_path()):
        if legacy.exists():
            legacy.unlink()
            removed.append(legacy)

    console.print(f"[green]Registered scheduled task:[/green] {STARTUP_TASK_NAME} (at logon, {user_id})")
    console.print(f"[green]Installed startup runner:[/green] {runner_script_path}")
    console.print(f"[dim]Task definition:[/dim] {task_xml_path}")
    for path in removed:
        console.print(f"[dim]Removed legacy launcher:[/dim] {path}")
    console.print(f"[dim]Config:[/dim] {config_path}")
    console.print(f"[dim]Repo root:[/dim] {repo_root}")


@workspace_app.command(name="guard")
@requires(Platform.WINDOWS)
def guard(
    config: Path = typer.Option(
        None,
        "--config",
        help="Workspace plan path. Only used to find the logs directory shared with restore.",
    ),
    poll_seconds: float = typer.Option(1.0, "--poll-seconds", min=0.1, help="Seconds between topology checks."),
    settle_seconds: float = typer.Option(
        6.0, "--settle-seconds", min=0.0, help="How long a topology must hold before windows are put back."
    ),
    snapshot_seconds: float = typer.Option(
        5.0, "--snapshot-seconds", min=1.0, help="Seconds between placement snapshots while displays are stable."
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Log what would be moved without moving anything."),
) -> None:
    """Watch for monitors dropping out or the machine waking, and put windows back.

    Runs until stopped. It logs to display-guard.log in the workspace logs directory,
    because the scheduled task runs it under pythonw.exe with no console. Install it
    with ``workspace install-guard``.
    """
    import logging
    from logging.handlers import RotatingFileHandler

    from desktop_manager import runtime
    from desktop_manager.display_guard import (
        GUARD_LOCK_FILE_NAME,
        GUARD_LOG_FILE_NAME,
        RESTORE_LOCK_FILE_NAME,
        DisplayGuard,
        DisplayGuardSettings,
        lock_dir,
        run_guard,
        try_hold_lock,
    )
    from desktop_manager.display_guard_windows import (
        DisplayEventListener,
        Win32DisplayGuardPorts,
        make_process_per_monitor_dpi_aware,
    )
    from desktop_manager.plan import workspace_logs_dir

    config_path = config or _config_option()
    # From a runtime copy, log beside Workspace Restore's logs, which outlive the copy.
    log_dir = runtime.workspace_logs_dir() if runtime.running_copy(__file__) else workspace_logs_dir(config_path)
    log_dir.mkdir(parents=True, exist_ok=True)
    locks = lock_dir()
    locks.mkdir(parents=True, exist_ok=True)
    guard_logger = logging.getLogger("desktop_manager.display_guard")
    guard_logger.setLevel(logging.INFO)
    guard_logger.propagate = False
    handler = RotatingFileHandler(log_dir / GUARD_LOG_FILE_NAME, maxBytes=1_000_000, backupCount=3, encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s %(message)s"))
    guard_logger.addHandler(handler)

    def log(message: str) -> None:
        guard_logger.info(message)
        console.print(_console_safe_text(message))

    with try_hold_lock(locks / GUARD_LOCK_FILE_NAME) as acquired:
        if not acquired:
            log("Another display guard is already running; exiting.")
            return
        make_process_per_monitor_dpi_aware()
        events = DisplayEventListener(log)
        events.start()
        ports = Win32DisplayGuardPorts(
            restore_lock_path=locks / RESTORE_LOCK_FILE_NAME, log=log, clock=time.time, events=events
        )
        settings = DisplayGuardSettings(
            settle_seconds=settle_seconds,
            snapshot_interval_seconds=snapshot_seconds,
            dry_run=dry_run,
        )
        log(f"Display guard started (pid {os.getpid()}{', dry run' if dry_run else ''}).")
        try:
            run_guard(DisplayGuard(ports=ports, settings=settings), poll_seconds=poll_seconds, sleep=time.sleep)
        except KeyboardInterrupt:
            log("Display guard stopped.")
        except Exception:
            guard_logger.exception("Display guard crashed")
            raise


@workspace_app.command(name="install-guard")
@requires(Platform.WINDOWS)
def install_guard(
    config: Path = typer.Option(
        None,
        "--config",
        help="Workspace plan path, used to find the logs directory when run from a checkout.",
    ),
    start: bool = typer.Option(True, "--start/--no-start", help="Start the guard now as well as at each logon."),
) -> None:
    """Register a logon task that keeps ``workspace guard`` running for the session.

    Run from an installed runtime copy, the task follows ``current``, like
    ``install-startup``, so a later ``runtime install`` or ``rollback`` moves it.
    """
    from desktop_manager import runtime
    from desktop_manager.display_guard import GUARD_TASK_NAME, render_guard_task_xml

    if runtime.running_copy(__file__):
        repo_root = runtime.current_link()
        config_path = config or repo_root / runtime.PLAN_RELATIVE
        task_dir = runtime.runtime_root()
    else:
        config_path = config or _config_option()
        repo_root = Path(__file__).resolve().parents[2]
        task_dir = repo_root / "desktop-manager"
        main_checkout = _main_checkout_root(repo_root)
        if main_checkout is not None and not _same_path(main_checkout, repo_root):
            console.print("[red]install-guard must run from the main checkout, not a linked worktree.[/red]")
            console.print(f"[dim]Main checkout:[/dim] {main_checkout}")
            raise typer.Exit(code=1)

    user_id = current_user_id()
    task_xml_path = task_dir / "workspace-display-guard-task.xml"
    task_xml_path.write_text(render_guard_task_xml(repo_root, config_path, user_id=user_id), encoding="utf-16")

    commands = [["schtasks", "/Create", "/TN", GUARD_TASK_NAME, "/XML", str(task_xml_path), "/F"]]
    if start:
        commands.append(["schtasks", "/Run", "/TN", GUARD_TASK_NAME])
    for command in commands:
        result = tracing.run(command, capture_output=True, text=True)
        if result.returncode != 0:
            console.print(f"[red]{' '.join(command[:2])} failed for '{GUARD_TASK_NAME}'.[/red]")
            console.print(_console_safe_text((result.stderr or result.stdout).strip()))
            raise typer.Exit(code=1)

    console.print(f"[green]Registered scheduled task:[/green] {GUARD_TASK_NAME} (at logon, {user_id})")
    if start:
        console.print("[green]Started the guard.[/green]")
    console.print(f"[dim]Task definition:[/dim] {task_xml_path}")


@workspace_app.command(name="name-desktops")
@requires(Platform.WINDOWS)
def name_desktops(
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show the names that would be applied without setting them."),
) -> None:
    """Apply each plan desktop's name to the matching Windows virtual desktop.

    Windows periodically drops user-assigned desktop names; restore re-applies
    them on every run, but this reapplies them on demand without a full restore.
    """
    from desktop_manager.windows_workspace import load_plan

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)
    from desktop_manager.win32.desktops import rename_desktop, retire_surplus_desktops

    if plan.retired_desktop_names:
        if dry_run:
            names = ", ".join(plan.retired_desktop_names)
            console.print(f"  Remove leftover switched-off desktop(s) past {len(plan.desktops)}: {names}")
        else:
            for name in retire_surplus_desktops(len(plan.desktops), plan.retired_desktop_names):
                console.print(f"  [yellow]Removed[/yellow] switched-off desktop {name}")

    failures = 0
    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if dry_run:
            console.print(f"  Desktop {desktop_index} -> [bold]{desktop.name}[/bold]")
            continue
        if rename_desktop(desktop_index, desktop.name):
            console.print(f"  [green]Desktop {desktop_index}[/green] -> {desktop.name}")
        else:
            failures += 1
            console.print(f"  [red]Desktop {desktop_index}[/red] -> {desktop.name} (failed)")
    if failures:
        raise typer.Exit(code=1)


def _main_checkout_root(repo_root: Path) -> Path | None:
    """Return the primary worktree of the repo containing ``repo_root``, or None outside git.

    Every worktree shares one common git dir, and that dir lives inside the
    primary worktree, so its parent is the main checkout wherever this runs from.
    """
    result = subprocess.run(
        ["git", "-C", str(repo_root), "rev-parse", "--path-format=absolute", "--git-common-dir"],
        capture_output=True,
        text=True,
    )
    if result.returncode != 0 or not result.stdout.strip():
        return None
    return Path(result.stdout.strip()).parent


def _same_path(left: Path, right: Path) -> bool:
    return os.path.normcase(os.path.realpath(left)) == os.path.normcase(os.path.realpath(right))


def current_user_id() -> str:
    """Return ``DOMAIN\\user`` (or bare username) for the current interactive user."""
    username = os.environ.get("USERNAME") or getpass.getuser()
    domain = os.environ.get("USERDOMAIN")
    return f"{domain}\\{username}" if domain else username


@workspace_app.command(name="test-item")
@requires(Platform.WINDOWS)
def test_item(
    name: str = typer.Option(..., "--name", help="Name of the launch entry to test."),
    desktop: str | None = typer.Option(None, "--desktop", help="Name of the desktop containing the entry."),
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without launching."),
) -> None:
    """Launch and place a single entry for testing."""
    from desktop_manager.windows_workspace import (
        clear_virtual_desktop_event_callback,
        create_restore_run_logger,
        launch_single_entry,
        load_plan,
        set_virtual_desktop_event_callback,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)

    resolved_desktop = desktop
    if resolved_desktop is None:
        from desktop_manager.win32.desktops import get_current_desktop_number

        current = get_current_desktop_number()
        if current is None or current < 1 or current > len(plan.desktops):
            console.print("[red]Could not determine the current desktop.[/red]")
            raise typer.Exit(code=1)
        resolved_desktop = plan.desktops[current - 1].name
        console.print(f"Using current desktop: [bold]{resolved_desktop}[/bold]")

    logger = None if dry_run else create_restore_run_logger(config_path)
    set_virtual_desktop_event_callback(_virtual_desktop_event_callback(logger))
    try:
        actions = launch_single_entry(plan, resolved_desktop, name, dry_run=dry_run, logger=logger)
        for action in actions:
            console.print(action)
    finally:
        clear_virtual_desktop_event_callback()


@workspace_app.command(name="restart-app")
@requires(Platform.WINDOWS)
def restart_app(
    name: str = typer.Option(..., "--name", help="Name of the launch entry/app to restart (e.g. Fork)."),
    desktop: str | None = typer.Option(
        None,
        "--desktop",
        help="Only restart matching entries on this desktop. Defaults to every desktop.",
    ),
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
    graceful: bool = typer.Option(
        False,
        "--graceful",
        help="Request a polite close first, then force-kill any survivors (default: force-kill immediately).",
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without closing or launching."),
) -> None:
    """Force-close every window of an app type and re-open it in its planned placement."""
    from desktop_manager.windows_workspace import (
        clear_virtual_desktop_event_callback,
        create_restore_run_logger,
        load_plan,
        restart_app_entries,
        set_virtual_desktop_event_callback,
    )

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)
    logger = None if dry_run else create_restore_run_logger(config_path)
    set_virtual_desktop_event_callback(_virtual_desktop_event_callback(logger))
    try:
        actions = restart_app_entries(
            plan,
            name,
            target_desktop=desktop,
            graceful=graceful,
            dry_run=dry_run,
            logger=logger,
        )
    except ValueError as exc:
        console.print(f"[red]Error:[/red] {exc}")
        raise typer.Exit(code=1) from None
    finally:
        clear_virtual_desktop_event_callback()

    for action in actions:
        console.print(_console_safe_text(action))
    if logger is not None:
        console.print(f"\n[dim]Log:[/dim] {logger.run_log_path}")


@workspace_app.command(name="launch-file")
@requires(Platform.WINDOWS)
def launch_file(
    entry_file: Path = typer.Option(..., "--entry-file", help="Path to a JSON file containing one launch entry."),
    config: Path | None = typer.Option(
        None, "--config", help="Optional workspace plan used to provide aliases and substitutions."
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show what would happen without launching."),
) -> None:
    """Launch one entry from a standalone JSON file using the normal launch path."""
    import json

    from desktop_manager.windows_workspace import (
        LaunchEntry,
        WorkspacePlan,
        describe_launch,
        launch_entry,
        load_plan_context,
    )

    raw = json.loads(entry_file.read_text(encoding="utf-8"))
    entry = LaunchEntry.from_dict(raw)
    plan = load_plan_context(config) if config is not None else WorkspacePlan()
    entry.placement = None

    console.print(f"  - {describe_launch(entry, plan.substitutions())}")
    if dry_run:
        return
    launch_entry(entry, plan.substitutions())
    console.print(f"[green]Launched:[/green] {entry.name}")


@workspace_app.command(name="detect-app")
@requires(Platform.WINDOWS)
def detect_app(
    name: str | None = typer.Option(None, "--name", help="Name of the launch entry to check."),
    desktop: str | None = typer.Option(None, "--desktop", help="Only check entries on this desktop."),
    config: Path = typer.Option(
        None,
        "--config",
        help="Path to the workspace JSON plan.",
    ),
) -> None:
    """Detect whether applications from the workspace plan are currently running."""
    from desktop_manager.win32.inventory import collect_windows_matching_process
    from desktop_manager.windows_workspace import load_plan

    config_path = config or _config_option()
    if not config_path.exists():
        console.print(f"[red]Config not found:[/red] {config_path}")
        raise typer.Exit(code=1)

    plan = load_plan(config_path)

    entries: list[_PlannedProcess] = []
    for dp in plan.desktops:
        if desktop is not None and dp.name != desktop:
            continue
        for entry in dp.launch:
            if name is not None and entry.name != name:
                continue
            entries.append(_PlannedProcess(dp.name, entry.name, entry.window_process_name))

    if not entries:
        console.print("[yellow]No matching entries found in the plan.[/yellow]")
        raise typer.Exit(code=1)

    found_any = False
    for planned in entries:
        desktop_name, entry_name, process_name = planned.desktop_name, planned.entry_name, planned.process_name
        if not process_name:
            console.print(f"  [dim]{desktop_name}[/dim] / {entry_name}  [dim]— no process name configured[/dim]")
            continue
        handles = collect_windows_matching_process(process_name.casefold(), current_desktop_only=False)
        if handles:
            found_any = True
            console.print(
                f"  [green]*[/green] [dim]{desktop_name}[/dim] / {entry_name}"
                f"  [green]running[/green] ({len(handles)} window{'s' if len(handles) != 1 else ''})"
            )
        else:
            console.print(f"  [red]-[/red] [dim]{desktop_name}[/dim] / {entry_name}  [red]not running[/red]")

    if not found_any:
        raise typer.Exit(code=1)


@workspace_app.command(name="projects")
def workspace_projects() -> None:
    """Show configured virtual-monorepo projects and their local status."""
    from rich.table import Table

    from desktop_manager.projects import managed_project_statuses, managed_projects_config_path

    statuses = managed_project_statuses()
    console.print(f"[dim]Config:[/dim] {managed_projects_config_path()}")
    console.print()

    tbl = Table(show_header=True, padding=(0, 2, 0, 2), box=None)
    tbl.add_column("Project", style="bold green", no_wrap=True)
    tbl.add_column("Cloned", no_wrap=True)
    tbl.add_column("Linked", no_wrap=True)
    tbl.add_column("Repo", style="dim")
    for status in statuses:
        tbl.add_row(
            status.project.name,
            "yes" if status.is_cloned else "no",
            "yes" if status.is_linked else "no",
            status.project.repo,
        )
    console.print(tbl)


@workspace_app.command(name="sync-projects")
def workspace_sync_projects(
    name: list[str] | None = typer.Option(None, "--name", help="Only sync the named managed project(s)."),
    no_clone: bool = typer.Option(False, "--no-clone", help="Do not clone missing local repos."),
    no_link: bool = typer.Option(False, "--no-link", help="Do not create missing projects/ links."),
) -> None:
    """Sync configured virtual-monorepo projects from the committed registry."""
    from desktop_manager.projects import managed_projects_config_path, sync_managed_projects

    console.print(f"[dim]Config:[/dim] {managed_projects_config_path()}")
    actions = sync_managed_projects(names=name, clone_missing=not no_clone, link_missing=not no_link)
    if not actions:
        console.print("[green]Managed projects already match the config.[/green]")
        return
    for action in actions:
        console.print(action)


@workspace_app.command(name="clone-project")
def workspace_clone_project(
    name: str = typer.Option(..., "--name", help="Name of the managed project to clone from config."),
    no_link: bool = typer.Option(False, "--no-link", help="Clone without creating the projects/ link."),
) -> None:
    """Clone one configured managed project from the virtual-monorepo registry."""
    from desktop_manager.projects import sync_managed_projects

    actions = sync_managed_projects(names=[name], clone_missing=True, link_missing=not no_link)
    for action in actions:
        console.print(action)


@workspace_app.command(name="vscode")
def workspace_vscode() -> None:
    """Regenerate the multi-root VS Code workspace from the linked projects."""
    from desktop_manager.projects import collect_linked_projects, generate_vscode_workspace

    target = generate_vscode_workspace()
    projects = collect_linked_projects()
    console.print(f"[green]Wrote[/green] {target}")
    console.print(f"[dim]Folders:[/dim] root + {len(projects)} linked project(s)")
    for proj in projects:
        console.print(f"  [green]+[/green] {proj.name}")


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
        cloned = clone_project(repo, name=name, branch=branch, link=not no_link)
    except (FileExistsError, CalledProcessError, ValueError) as exc:
        console.print(f"[red]Error:[/red] {exc}")
        raise typer.Exit(code=1) from None

    console.print(f"[green]Cloned[/green] {repo} -> {cloned.path}")
    if cloned.link_path is not None:
        console.print(f"[green]Linked[/green] {cloned.link_path.name}")
        console.print(f"  [dim]{cloned.link_path}[/dim]")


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
    """Entry point for the desktop-manager CLI.

    Each run is one trace: a root span named after the subcommand, with the restore
    phases, per-desktop and per-entry work, virtual-desktop calls, and every helper
    subprocess as children. Spans land in ``temp/traces/sdk/desktop-manager/``.
    """
    tracing.init_tracing("desktop-manager")
    command = " ".join(arg for arg in sys.argv[1:3] if not arg.startswith("-"))
    with tracing.span(f"desktop-manager {command}".rstrip(), scope="desktop_manager.cli", **{"cli.argv": sys.argv[1:]}):
        app()


if __name__ == "__main__":
    main()
