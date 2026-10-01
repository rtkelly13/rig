"""`desktop-manager claude-sessions`: find dead Claude Code sessions and resume them in the running terminal."""

from __future__ import annotations

import json
import re
from datetime import UTC, datetime, timedelta

import typer
from rich.console import Console
from rich.markup import escape
from rich.table import Table

from desktop_manager.claude_sessions.discovery import (
    Discovery,
    SessionRecord,
    discover,
    process_is_alive,
)
from desktop_manager.claude_sessions.plan import assign_slots, is_idle_shell_title
from shared_utilities.platforms import Platform, requires

claude_sessions_app = typer.Typer(
    name="claude-sessions",
    no_args_is_help=True,
    help=(
        "Find Claude Code sessions that died and resume them: in your open Windows Terminal via UI Automation"
        " on Windows, or as printed commands to paste elsewhere."
    ),
)
console = Console(soft_wrap=True)

_DURATION = re.compile(r"^(\d+(?:\.\d+)?)([mhd])$")


def parse_since(value: str) -> timedelta:
    """'90m', '12h', '2d' -> timedelta."""
    match = _DURATION.match(value.strip().lower())
    if match is None:
        raise typer.BadParameter("use a number and a unit, e.g. 90m, 12h, 2d")
    amount, unit = float(match.group(1)), match.group(2)
    return {"m": timedelta(minutes=amount), "h": timedelta(hours=amount), "d": timedelta(days=amount)}[unit]


def _since_option() -> str:
    return typer.Option("24h", "--since", help="Only sessions whose transcript changed within this window.")


def _crashed_only_option() -> bool:
    return typer.Option(
        False, "--crashed-only", help="Skip sessions that exited cleanly (closed tab, /exit). Crashes only."
    )


def _discover(since: str, crashed_only: bool) -> Discovery:
    return discover(
        since=datetime.now(UTC) - parse_since(since), is_alive=process_is_alive, include_exited=not crashed_only
    )


def _when(record: SessionRecord) -> str:
    return record.last_activity.astimezone().strftime("%a %H:%M") if record.last_activity else "?"


_TURN_LABELS = {
    "mid-tool": "[red]mid-task[/red]",
    "unanswered": "[red]no reply[/red]",
    "answered": "waiting on you",
}


def _moved(record: SessionRecord) -> bool:
    return record.last_cwd is not None and record.last_cwd != record.start_cwd


def _session_table(records: list[SessionRecord]) -> Table:
    table = Table(show_lines=False)
    for column in ("id", "last active", "ended", "stopped", "prompts", "MB", "started in", "last in", "title"):
        table.add_column(column, overflow="fold")
    for record in records:
        table.add_row(
            record.session_id[:8],
            _when(record),
            "[red]crashed[/red]" if record.exit_kind == "crashed" else "exited",
            _TURN_LABELS[record.turn_state],
            str(record.prompt_count),
            f"{record.size_bytes / 1_048_576:.1f}",
            escape(record.start_cwd or "?"),
            escape(record.last_cwd or "?") if _moved(record) else "[dim]same[/dim]",
            escape(record.label),
        )
    return table


def _session_facts(record: SessionRecord, *, reply_chars: int) -> dict[str, object]:
    """Everything the recover skill judges a session on, in one record."""
    from desktop_manager.claude_sessions.folders import folder_facts

    reply = record.last_reply or ""
    return {
        "session_id": record.session_id,
        "title": record.label,
        "last_activity": record.last_activity.isoformat() if record.last_activity else None,
        "ended": record.exit_kind,
        "turn_state": record.turn_state,
        "prompts": record.prompt_count,
        "size_bytes": record.size_bytes,
        "start_dir": record.start_cwd,
        "last_dir": folder_facts(record.last_cwd).as_dict() if record.last_cwd else None,
        "moved": _moved(record),
        "last_prompt": record.last_prompt,
        "last_reply_tail": reply[-reply_chars:],
        "last_reply_truncated": len(reply) > reply_chars,
    }


def _reply_chars_option() -> int:
    return typer.Option(1500, "--reply-chars", min=100, help="Characters kept from the end of the last reply.")


@claude_sessions_app.command(name="list")
def list_cmd(
    since: str = _since_option(),
    crashed_only: bool = _crashed_only_option(),
    as_json: bool = typer.Option(False, "--json", help="Full facts per session, for the recover skill to triage."),
    reply_chars: int = _reply_chars_option(),
) -> None:
    """List recent sessions that are not running, newest first. Read-only.

    `--json` is the triage input: how each session ended and stopped, the directory it
    started in (where it resumes), the directory it was last working in with its repo,
    worktree and branch, and its last prompt and the end of its last reply.
    """
    found = _discover(since, crashed_only)
    if as_json:
        payload = {
            "candidates": [_session_facts(r, reply_chars=reply_chars) for r in found.candidates],
            "running": sorted(found.live),
            "skipped": [{"session_id": r.session_id, "title": r.label, "reason": why} for r, why in found.skipped],
        }
        typer.echo(json.dumps(payload, indent=2))
        return
    console.print(f"[dim]{len(found.live)} session(s) running now; never offered for resume.[/dim]")
    if not found.candidates:
        console.print("No resumable sessions in that window.")
        return
    console.print(_session_table(found.candidates))


@claude_sessions_app.command(name="show")
def show_cmd(
    session_ids: list[str] = typer.Argument(..., help="Session ids or unique prefixes, from `list`."),  # noqa: B008
    since: str = _since_option(),
    reply_chars: int = _reply_chars_option(),
) -> None:
    """Print sessions' triage facts for a human: how each stopped, where, and its last exchange. Read-only."""
    for record in _resolve(session_ids, _discover(since, crashed_only=False)):
        facts = _session_facts(record, reply_chars=reply_chars)
        console.rule(f"{record.session_id[:8]}  {escape(record.label)}", style="dim")
        console.print(f"stopped: {_TURN_LABELS[record.turn_state]}  last active {_when(record)}")
        console.print(f"started in: {escape(record.start_cwd or '?')}")
        if _moved(record):
            console.print(f"last in:    {escape(json.dumps(facts['last_dir']))}")
        console.print(f"[bold]last prompt:[/bold] {escape((record.last_prompt or '-')[:500])}")
        console.print("[bold]last reply:[/bold]")
        console.print(escape(("..." if facts["last_reply_truncated"] else "") + (str(facts["last_reply_tail"]) or "-")))


def _window_placement(hwnd: int) -> dict[str, object]:
    """Virtual desktop and screen slot for a window; a field is None when it can't be read."""
    desktop: int | None = None
    slot: str | None = None
    try:
        from pyvda import (  # pyright: ignore[reportMissingTypeStubs,reportMissingImports]
            AppView,  # pyright: ignore[reportUnknownVariableType]
        )

        desktop = int(AppView(hwnd).desktop.number)  # pyright: ignore[reportUnknownMemberType,reportUnknownArgumentType]
    except Exception:  # noqa: BLE001 - facts only; a window mid-move has no desktop yet
        desktop = None
    try:
        from desktop_manager.placement import format_placement, infer_placement_for_window

        placement = infer_placement_for_window(hwnd)
        slot = format_placement(placement) if placement else None
    except Exception:  # noqa: BLE001 - facts only
        slot = None
    return {"desktop": desktop, "placement": slot}


def _desktops() -> list[dict[str, object]]:
    try:
        from pyvda import (  # pyright: ignore[reportMissingTypeStubs,reportMissingImports]
            VirtualDesktop,  # pyright: ignore[reportUnknownVariableType]
            get_virtual_desktops,  # pyright: ignore[reportUnknownVariableType]
        )

        current = VirtualDesktop.current().number  # pyright: ignore[reportUnknownMemberType,reportUnknownVariableType]
        return [
            {"number": d.number, "name": d.name, "current": d.number == current}  # pyright: ignore[reportUnknownMemberType]
            for d in get_virtual_desktops()  # pyright: ignore[reportUnknownVariableType]
        ]
    except Exception:  # noqa: BLE001 - facts only
        return []


@claude_sessions_app.command(name="terminals")
@requires(Platform.WINDOWS)
def terminals_cmd(
    as_json: bool = typer.Option(False, "--json", help="Desktops, windows, screen slots and tabs, for the skill."),
) -> None:
    """Show open Windows Terminal windows: virtual desktop, screen slot and tabs (idle shells marked). Read-only."""
    from desktop_manager.claude_sessions.wt_uia import WindowsTerminalUia

    windows = WindowsTerminalUia().list_windows()
    desktops = _desktops()
    facts = [
        {
            "hwnd": window.hwnd,
            **_window_placement(window.hwnd),
            "tabs": [
                {"index": t.index, "title": t.title, "idle": is_idle_shell_title(t.title), "selected": t.selected}
                for t in window.tabs
            ],
        }
        for window in windows
    ]
    if as_json:
        typer.echo(json.dumps({"desktops": desktops, "windows": facts}, indent=2))
        return
    names = {d["number"]: d["name"] for d in desktops}
    if not windows:
        console.print("No Windows Terminal windows open.")
    for window, fact in zip(windows, facts, strict=True):
        where = f"desktop {fact['desktop']} ({names.get(fact['desktop'], '?')}), {fact['placement'] or 'unplaced'}"
        console.print(f"[bold]window {window.hwnd}[/bold]  {escape(where)}")
        for tab in window.tabs:
            marker = "[green]idle[/green]" if is_idle_shell_title(tab.title) else "busy"
            selected = " *" if tab.selected else ""
            console.print(f"  {tab.index:>2} {marker:<20} {escape(tab.title)}{selected}")


@claude_sessions_app.command(name="place")
@requires(Platform.WINDOWS)
def place_cmd(
    hwnd: int = typer.Argument(..., help="Window handle, from `terminals`."),
    screen: int = typer.Option(..., "--screen", min=1, help="Monitor number, as in the workspace plan."),
    mode: str = typer.Option("halves", "--mode", help="Layout mode, as in the workspace plan (full, halves, ...)."),
    slot: int = typer.Option(1, "--slot", min=1, help="Slot within the layout."),
    orientation: str = typer.Option("vertical", "--orientation", help="For halves: vertical or horizontal."),
) -> None:
    """Move a terminal window into a workspace-plan slot, in the bundles' screen/layout vocabulary."""
    from desktop_manager.placement import (
        format_placement,
        infer_placement_for_window,
        placement_rect_for,
        placement_spec,
    )
    from desktop_manager.win32 import adjust_rect_for_window_frame, move_window

    spec = placement_spec(screen, mode, slot, orientation=orientation if mode == "halves" else None)
    move_window(hwnd, adjust_rect_for_window_frame(hwnd, placement_rect_for(spec)))
    placed = infer_placement_for_window(hwnd)
    console.print(f"window {hwnd}: {format_placement(placed) if placed else 'moved (slot not recognised)'}")


def _resolve(ids: list[str], found: Discovery) -> list[SessionRecord]:
    chosen: list[SessionRecord] = []
    for wanted in ids:
        if any(live_id.startswith(wanted) for live_id in found.live):
            raise typer.BadParameter(f"{wanted} is running now; resuming it would put two writers on one transcript")
        matches = [r for r in found.candidates if r.session_id.startswith(wanted)]
        if len(matches) != 1:
            skipped = [f"{r.session_id[:8]} ({why})" for r, why in found.skipped if r.session_id.startswith(wanted)]
            hint = f" Skipped: {', '.join(skipped)}." if skipped else " Widen --since?"
            raise typer.BadParameter(f"{wanted} matches {len(matches)} resumable sessions.{hint}")
        chosen.append(matches[0])
    return chosen


@claude_sessions_app.command(name="recover")
def recover_cmd(
    session_ids: list[str] = typer.Argument(None, help="Session ids or unique prefixes, from `list`."),  # noqa: B008
    all_sessions: bool = typer.Option(False, "--all", help="Resume every session `list` would show."),
    since: str = _since_option(),
    crashed_only: bool = _crashed_only_option(),
    window: int | None = typer.Option(None, "--window", help="Only use this terminal window (hwnd from `terminals`)."),
    reuse_idle: bool = typer.Option(True, "--reuse-idle/--no-reuse-idle", help="Type into idle shell tabs first."),
    max_tabs: int = typer.Option(8, "--max-tabs", min=1, help="Open a new window once a window has this many tabs."),
    stagger: float = typer.Option(5.0, "--stagger", min=0, help="Seconds between launches; spreads the memory spike."),
    verify_timeout: float = typer.Option(60.0, "--verify-timeout", help="Seconds to wait for each session to run."),
    claude_arg: list[str] = typer.Option(  # noqa: B008
        [], "--claude-arg", help="Extra argument for `claude --resume`, repeatable (e.g. --claude-arg=--model=opus)."
    ),
    dry_run: bool = typer.Option(False, "--dry-run", help="Show the tab plan; type nothing."),
    print_only: bool = typer.Option(
        False, "--print", help="Print each session's resume command instead of typing it. The default off Windows."
    ),
) -> None:
    """Resume sessions inside the open Windows Terminal: idle tabs first, then new default-profile tabs.

    Drives the real terminal (UI Automation + keystrokes), so it briefly takes focus for
    each tab and hands it back at the end. Each session is verified as running before
    the next starts. Off Windows, or with `--print`, it drives nothing and prints a
    `cd <start dir> && claude --resume <id>` line per session to paste instead.
    """
    from desktop_manager.claude_sessions.backends import ResumeOptions, select_backend

    found = _discover(since, crashed_only)
    if all_sessions == bool(session_ids):
        raise typer.BadParameter("name session ids or pass --all (not both)")
    chosen = found.candidates if all_sessions else _resolve(session_ids, found)
    if not chosen:
        console.print("Nothing to resume.")
        return

    backend = select_backend(print_only=print_only)
    slots = assign_slots(
        chosen, backend.list_windows(), reuse_idle=reuse_idle, max_tabs_per_window=max_tabs, only_window=window
    )
    options = ResumeOptions(
        claude_args=claude_arg, stagger_seconds=stagger, verify_timeout=verify_timeout, max_tabs_per_window=max_tabs
    )
    if not backend.drives_terminal:
        backend.resume(slots, options=options, on_event=lambda _: None)
        return
    for slot in slots:
        label = escape(slot.session.label[:50])
        console.print(f"  {slot.session.session_id[:8]}  {label:<50}  -> {escape(slot.describe)}")
    if dry_run:
        console.print("[dim]dry run: nothing typed[/dim]")
        return

    outcomes = backend.resume(
        slots, options=options, on_event=lambda message: console.print(f"[dim]{escape(message)}[/dim]")
    )
    succeeded = sum(outcome.ok for outcome in outcomes)
    not_attempted = len(slots) - len(outcomes)
    suffix = f", {not_attempted} not attempted" if not_attempted else ""
    console.print(f"[bold]{succeeded}/{len(slots)} running[/bold]{suffix}")
    for outcome in outcomes:
        if not outcome.ok:
            console.print(f"  [red]{outcome.slot.session.session_id[:8]}[/red] {escape(outcome.detail)}")
    if succeeded != len(slots):
        raise typer.Exit(1)
