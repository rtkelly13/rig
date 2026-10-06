"""`desktop-manager chrome-tabs`: read and prune Chrome tabs through UI Automation."""

from __future__ import annotations

import json
import time
from collections.abc import Callable, Iterator, Sequence
from contextlib import contextmanager, suppress
from dataclasses import asdict, replace
from pathlib import Path
from typing import TYPE_CHECKING

import typer
from rich.console import Console
from rich.markup import escape

from desktop_manager.chrome.dedupe import DedupePlan, SiteReportKind
from desktop_manager.chrome.grouping import GroupMove, GroupPlan, Ungroup
from desktop_manager.chrome.pr_prune import (
    AppliedClose,
    CloseKind,
    ClosePlan,
    PlacedTab,
    PrunePlan,
    ReportKind,
    pr_ref_from_title,
)
from desktop_manager.chrome.presence import Block
from desktop_manager.chrome.rank import MemoryPlan, RankedTab, format_size
from desktop_manager.chrome.scheduled import DEFAULT_WAIT_MINUTES
from desktop_manager.chrome.site_rules import identify
from desktop_manager.chrome.tabs import ChromeTab, ChromeWindow, screen_order
from shared_utilities.github_prs import Resolution
from shared_utilities.platforms import Platform, requires

if TYPE_CHECKING:
    from desktop_manager.chrome.uia import ChromeUia

chrome_tabs_app = typer.Typer(
    name="chrome-tabs",
    no_args_is_help=True,
    help="Chrome tabs via UI Automation: list them, prune GitHub PR tabs and duplicate pages, group by repo, "
    "or organise (both, window by window). "
    "No extension needed.",
)
console = Console(soft_wrap=True)


def _this_desktop_option() -> bool:
    return typer.Option(
        False, "--this-desktop", help="Group only windows on the current desktop; never bring others over."
    )


_CLOSE_HEADINGS: dict[CloseKind, str] = {
    "merged": "Close: merged",
    "closed": "Close: closed without merging",
    "duplicate": "Close: duplicate PR tabs",
    "stack": "Close: superseded by a lower stack member",
    "queue": "Close: queued behind a lower queue member",
}
_REPORT_HEADINGS: dict[ReportKind, str] = {
    "unknown": "Report only: unknown state (never closed)",
    "protected": "Report only: pinned or audible (never closed)",
}
_SITE_REPORT_HEADINGS: dict[SiteReportKind, str] = {
    "variant": "Report only: title variant of a kept tab (never closed)",
    "report_only": "Report only: same title, rule too weak to close on",
    "protected": "Report only: pinned or audible duplicate (never closed)",
}


def _profile_option() -> str | None:
    return typer.Option(None, "--profile", help="Only this profile: directory ('Profile 4') or display name.")


def _filter_profile(windows: list[ChromeWindow], profile: str | None) -> list[ChromeWindow]:
    if profile is None:
        return windows
    wanted = profile.casefold()
    return [
        window
        for window in windows
        if wanted in {(window.profile_dir or "").casefold(), (window.profile_name or "").casefold()}
    ]


def _flags(tab: ChromeTab) -> str:
    return "".join(
        flag if on else "."
        for flag, on in (("S", tab.selected), ("P", tab.pinned), ("L", tab.loaded), ("A", tab.audible))
    )


def _window_heading(number: int, window: ChromeWindow) -> str:
    where = f"desktop {window.desktop_number}" if window.desktop_number is not None else "desktop ?"
    state = ", minimised" if window.minimized else ""
    profile = window.profile_name or window.profile_key
    return f"Window {number} [{escape(profile)} / {escape(window.profile_key)}] {where}{state}: {len(window.tabs)} tabs"


@chrome_tabs_app.command(name="list")
@requires(Platform.WINDOWS)
def list_tabs(
    profile: str | None = _profile_option(),
    prs_only: bool = typer.Option(False, "--prs-only", help="Only tabs showing a GitHub pull request."),
    as_json: bool = typer.Option(False, "--json", help="Machine-readable output."),
) -> None:
    """List every Chrome window's tabs on every desktop (flags: Selected Pinned Loaded Audible)."""
    from desktop_manager.chrome.uia import ChromeUia

    started = time.perf_counter()
    windows = _filter_profile(ChromeUia().list_windows(), profile)
    elapsed = time.perf_counter() - started

    if as_json:
        payload = [
            {**asdict(window), "tabs": [asdict(tab) for tab in window.tabs if not prs_only or _is_pr(tab)]}
            for window in windows
        ]
        typer.echo(json.dumps(payload, indent=2, ensure_ascii=False))
        return

    for number, window in enumerate(windows, start=1):
        console.print(f"[bold]{_window_heading(number, window)}[/bold]")
        for tab in window.tabs:
            pr = pr_ref_from_title(tab.title)
            if prs_only and pr is None:
                continue
            identity = None if pr else identify(tab.title)
            key = f"[cyan]{pr}[/cyan] " if pr else f"[dim]{escape(identity.key)}[/dim] " if identity else ""
            console.print(f"  {tab.index + 1:>3} {_flags(tab)} {_memory(tab):>7} {key}{escape(tab.title)}")
    total = sum(len(window.tabs) for window in windows)
    memory = sum(tab.memory_mb or 0.0 for window in windows for tab in window.tabs)
    console.print(
        f"[dim]{len(windows)} windows, {total} tabs, {format_size(memory)} reported by tabs, "
        f"enumerated in {elapsed:.2f}s[/dim]"
    )


def _memory(tab: ChromeTab) -> str:
    return format_size(tab.memory_mb) if tab.memory_mb is not None else "-"


def _is_pr(tab: ChromeTab) -> bool:
    return pr_ref_from_title(tab.title) is not None


def render_plan(plan: PrunePlan) -> list[str]:
    """The plan as plain lines, grouped by reason. Pure, so the grouping is testable."""
    lines: list[str] = []
    for kind, heading in _CLOSE_HEADINGS.items():
        closes = [close for close in plan.closes if close.kind == kind]
        if closes:
            lines.append(f"{heading} ({len(closes)})")
            lines.extend(_plan_line(close.item, close.reason) for close in closes)
    for kind, heading in _REPORT_HEADINGS.items():
        reports = [report for report in plan.reports if report.kind == kind]
        if reports:
            lines.append(f"{heading} ({len(reports)})")
            lines.extend(_plan_line(report.item, report.detail) for report in reports)
    lines.append(
        f"{len(plan.closes)} to close, {len(plan.kept)} PR tabs kept, "
        f"{len(plan.reports)} reported, {len(plan.prs)} PRs seen"
    )
    return lines


def render_site_plan(plan: DedupePlan) -> list[str]:
    """The site-dedupe plan as plain lines, closes then reports."""
    lines: list[str] = []
    if plan.closes:
        lines.append(f"Close: duplicate pages ({len(plan.closes)})")
        lines.extend(_plan_line(close.item, close.reason) for close in plan.closes)
    for kind, heading in _SITE_REPORT_HEADINGS.items():
        reports = [report for report in plan.reports if report.kind == kind]
        if reports:
            lines.append(f"{heading} ({len(reports)})")
            lines.extend(_plan_line(report.item, report.detail) for report in reports)
    lines.append(f"{len(plan.closes)} to close, {len(plan.kept)} duplicated pages kept, {len(plan.reports)} reported")
    return lines


def _plan_line(item: PlacedTab, why: str) -> str:
    where = f"{item.profile}, window {item.window_number}, tab {item.tab.index + 1}"
    return f"  {item.label}  [{where}]  {why}  | {_short(item.tab.title)}"


def _short(title: str, width: int = 70) -> str:
    return title if len(title) <= width else title[: width - 1] + "…"


def _print_lines(lines: Sequence[str]) -> None:
    for line in lines:
        console.print(escape(line), style=None if line.startswith(" ") else "bold")


def _github_option() -> bool:
    return typer.Option(
        True,
        "--github/--no-github",
        help="Query GitHub for PR state, chains, size, review and checks. --no-github skips the PR rules and "
        "every GitHub call; GitHub pages are still de-duplicated by title.",
    )


def _resolve(windows: Sequence[ChromeWindow], github: bool) -> Resolution:
    from desktop_manager.chrome.pr_prune import pr_tabs
    from shared_utilities.github_prs import resolve

    return resolve({item.pr for item in pr_tabs(windows)}) if github else Resolution({}, [])


def render_memory_plan(plan: MemoryPlan) -> list[str]:
    """The memory-budget plan as plain lines."""
    lines: list[str] = []
    if plan.closes:
        lines.append(f"Close: over the {format_size(plan.limit_mb)} memory budget ({len(plan.closes)})")
        lines.extend(_plan_line(close.item, close.reason) for close in plan.closes)
    verdict = (
        "still over budget: every remaining tab is protected or held for review"
        if plan.over_budget
        else "within budget"
    )
    lines.append(
        f"Memory: {format_size(plan.before_mb)} -> {format_size(plan.after_mb)} "
        f"of {format_size(plan.limit_mb)}, {verdict}"
    )
    return lines


def render_rank(ranked: Sequence[RankedTab]) -> list[str]:
    """One line per tab, keep-worthiest first: rank, score or protection, memory, key, title, reasons."""
    lines: list[str] = []
    for position, item in enumerate(ranked, start=1):
        standing = "keep" if item.protected else f"{item.score:+d}"
        memory = format_size(item.memory_mb) if item.tab.memory_mb is not None else "-"
        why = "; ".join((*item.reasons, *item.flags)) or "no signals"
        where = f"{item.profile} w{item.window_number} t{item.tab.index + 1}"
        lines.append(f"  {position:>3} {standing:>4} {memory:>8}  {_short(item.label, 48):<48}  [{where}]  {why}")
    return lines


@chrome_tabs_app.command(name="rank")
@requires(Platform.WINDOWS)
def rank(
    profile: str | None = _profile_option(),
    github: bool = _github_option(),
    limit: int | None = typer.Option(None, "--limit", min=1, help="Only the N lowest-ranked tabs (the first to go)."),
    as_json: bool = typer.Option(False, "--json", help="Machine-readable output."),
) -> None:
    """Rank every tab by keep priority, with the reasons: protected first, the first to close last."""
    from desktop_manager.chrome.rank import rank_tabs
    from desktop_manager.chrome.uia import ChromeUia

    windows = _filter_profile(ChromeUia().list_windows(), profile)
    ranked = rank_tabs(windows, _resolve(windows, github))
    shown = ranked[-limit:] if limit else ranked
    if as_json:
        payload = [
            {
                "label": item.label,
                "title": item.tab.title,
                "profile": item.profile,
                "window": item.window_number,
                "tab": item.tab.index + 1,
                "protected": item.protected,
                "score": item.score,
                "memory_mb": item.tab.memory_mb,
                "reasons": list(item.reasons),
                "flags": list(item.flags),
                "details": asdict(item.details) if item.details else None,
            }
            for item in shown
        ]
        typer.echo(json.dumps(payload, indent=2, ensure_ascii=False))
        return
    console.print("[bold]  #  score   memory  page[/bold]")
    _print_lines(render_rank(shown))
    protected = sum(1 for item in ranked if item.protected)
    memory = sum(item.memory_mb for item in ranked)
    console.print(f"[dim]{len(ranked)} tabs, {protected} protected, {format_size(memory)} reported by tabs[/dim]")


@chrome_tabs_app.command(name="prune")
@requires(Platform.WINDOWS)
def prune(
    dry_run: bool = typer.Option(False, "--dry-run", help="Print the plan grouped by reason; close nothing."),
    profile: str | None = _profile_option(),
    github: bool = _github_option(),
    sites: bool = typer.Option(
        True, "--sites/--no-sites", help="Close duplicate non-PR pages by per-site title rules."
    ),
    max_memory: float | None = typer.Option(
        None,
        "--max-memory",
        min=0.1,
        help="GB budget for the memory Chrome reports per tab. After the other rules, close the lowest-ranked "
        "tabs (biggest first) until the rest fit. Calls, audible, pinned and active tabs are never closed.",
    ),
    unattended: bool = typer.Option(
        False,
        "--unattended",
        help="For scheduled runs: hold back every window's active tab and everything in the foreground window.",
    ),
) -> None:
    """Close merged, duplicate and superseded GitHub PR tabs, and duplicate pages, per profile across windows.

    Tabs close one window at a time in screen order, and each window's active tab
    is put back before the next window starts."""
    from desktop_manager.chrome.pr_prune import apply_plans
    from desktop_manager.chrome.uia import ChromeUia
    from desktop_manager.win32 import get_current_desktop_number

    total_started = time.perf_counter()
    uia = ChromeUia()
    windows = _filter_profile(uia.list_windows(), profile)
    enumerated = time.perf_counter()

    resolution = _resolve(windows, github)
    resolved = time.perf_counter()

    plans = _close_plans(windows, resolution, github=github, sites=sites, max_memory=max_memory)
    planned = time.perf_counter()
    repos = len({ref.slug for ref in resolution.states})
    timings = (
        f"enumerate {enumerated - total_started:.2f}s, resolve {resolved - enumerated:.2f}s "
        f"({repos} repos), plan {planned - resolved:.3f}s"
    )

    if unattended:
        import win32gui

        from desktop_manager.chrome.pr_prune import hold_unattended

        runnable, held = hold_unattended(plans, foreground_hwnd=win32gui.GetForegroundWindow())
        plans = [runnable]
        if held:
            console.print(f"[bold]Held back: active tab or foreground window ({len(held)})[/bold]")
            _print_lines([_plan_line(close.item, "left for an attended run") for close in held])

    if dry_run or not any(plan.closes for plan in plans):
        prefix = "Dry run: nothing closed. " if dry_run else ""
        console.print(f"[dim]{prefix}{timings}, total {planned - total_started:.2f}s[/dim]")
        return

    order = [window.hwnd for window in screen_order(windows, current_desktop=get_current_desktop_number())]
    applied = apply_plans(plans, windows, uia, order=order)
    failures = _report_failed_closes(applied)
    closed = len(applied) - len(failures)
    per_close = sum(result.seconds for result in applied) / len(applied)
    console.print(
        f"[green]Closed {closed}/{len(applied)}[/green] [dim]{timings}, "
        f"{per_close:.2f}s per close, total {time.perf_counter() - total_started:.2f}s[/dim]"
    )
    if failures:
        raise typer.Exit(code=1)


def _close_plans(
    windows: Sequence[ChromeWindow], resolution: Resolution, *, github: bool, sites: bool, max_memory: float | None
) -> list[ClosePlan]:
    """Every close plan `prune` runs, each printed as it is made."""
    from desktop_manager.chrome.dedupe import plan_dedupe
    from desktop_manager.chrome.pr_prune import plan_prune
    from desktop_manager.chrome.rank import plan_memory, rank_tabs

    plans: list[ClosePlan] = []
    reported: list[PrunePlan | DedupePlan] = []
    if github:
        pr_plan = plan_prune(windows, resolution)
        plans.append(pr_plan)
        reported.append(pr_plan)
        for slug, error in sorted(resolution.failed_repos.items()):
            console.print(f"[yellow]{escape(slug)}: open PRs unreadable, chain rules skipped: {escape(error)}[/yellow]")
        _print_lines(render_plan(pr_plan))
    if sites:
        site_plan = plan_dedupe(windows)
        plans.append(site_plan)
        reported.append(site_plan)
        _print_lines(render_site_plan(site_plan))
    if max_memory is not None:
        closing = {close.item.tab.runtime_id for plan in plans for close in plan.closes}
        held = {report.item.tab.runtime_id for plan in reported for report in plan.reports}
        memory_plan = plan_memory(rank_tabs(windows, resolution), max_memory * 1024, already_closing=closing, held=held)
        plans.append(memory_plan)
        _print_lines(render_memory_plan(memory_plan))
    return plans


def _report_failed_closes(applied: Sequence[AppliedClose]) -> list[AppliedClose]:
    failures = [result for result in applied if not result.closed]
    for result in failures:
        console.print(f"[red]Not closed[/red] {escape(result.planned.item.label)}: {escape(result.detail)}")
    return failures


def render_group_plan(plan: GroupPlan) -> list[str]:
    """The grouping plan as plain lines, one block per window in the order they run."""
    lines: list[str] = []
    if plan.ungroups:
        lines.append(f"Ungroup first ({len(plan.ungroups)})")
        for ungroup in plan.ungroups:
            lines.append(
                f"  {'ungroup':<9} {ungroup.group.title:<24} {len(ungroup.tabs)} tabs in window {ungroup.window_number}"
            )
    for number in plan.window_numbers():
        moves = [move for move in plan.moves if move.window_number == number]
        lines.append(f"Window {number} [{moves[0].profile}] ({len(moves)})")
        for move in moves:
            lines.append(f"  {_verb(move):<9} {move.title:<24} tab {move.tab.index + 1:>3}  | {_short(move.tab.title)}")
    lines.extend(f"  Skipped window {skip.window_number} [{skip.profile}]: {skip.reason}" for skip in plan.skipped)
    lines.extend(f"  Left {block.title} [{block.profile}]: {block.reason}" for block in plan.blocked)
    groups = sum(1 for move in plan.moves if move.new)
    crossing = sum(1 for move in plan.moves if move.crosses)
    lines.append(
        f"{len(plan.moves)} tabs to move ({crossing} across windows), {groups} new groups, "
        f"{len(plan.ungroups)} duplicates merged, {plan.already_grouped} already grouped, "
        f"{plan.elsewhere} left in other groups"
    )
    return lines


def _verb(move: GroupMove) -> str:
    if move.new:
        return f"new in w{move.home_number}" if move.crosses else "new group"
    return f"to w{move.home_number}" if move.crosses else "join"


@chrome_tabs_app.command(name="group")
@requires(Platform.WINDOWS)
def group(
    dry_run: bool = typer.Option(False, "--dry-run", help="Print the plan; move nothing."),
    profile: str | None = _profile_option(),
    min_size: int = typer.Option(
        2, "--min-size", min=1, help="Fewest tabs of one repo or site that start a new group."
    ),
    this_desktop: bool = _this_desktop_option(),
) -> None:
    """Gather GitHub tabs into one group per repo, all in the window holding the most
    GitHub tabs, and Google, Asana, YouTrack and Claude tabs into one group per site.

    Chrome only groups through the tab's right-click menu, so this brings each
    window forward in turn and uses the mouse for a moment per tab: leave the
    mouse and keyboard alone until it finishes. A window on another desktop is
    brought onto this one while it is worked on, then sent back. Call tabs never move.
    """
    from desktop_manager.chrome.uia import ChromeUia
    from desktop_manager.win32 import get_current_desktop_number

    started = time.perf_counter()
    uia = ChromeUia()
    windows = _filter_profile(uia.list_windows(), profile)
    current = get_current_desktop_number()
    plan = _plan_grouping(screen_order(windows, current_desktop=current), current, min_size, this_desktop)
    _print_lines(render_group_plan(plan))
    if dry_run or not plan.moves:
        prefix = "Dry run: nothing moved. " if dry_run else ""
        console.print(f"[dim]{prefix}planned in {time.perf_counter() - started:.2f}s[/dim]")
        return

    moved, error = _run_group_plan(uia, plan)
    if error is not None:
        console.print(f"[red]Stopped[/red] {escape(error)}. {moved}/{len(plan.moves)} moved.")
        raise typer.Exit(code=1)
    console.print(f"[green]Moved {moved}/{len(plan.moves)}[/green] [dim]in {time.perf_counter() - started:.2f}s[/dim]")


def _plan_grouping(
    windows: Sequence[ChromeWindow], current: int | None, min_size: int, this_desktop: bool
) -> GroupPlan:
    """`plan_groups` over windows in screen order, with site hosts looked up in each profile's history."""
    from desktop_manager.chrome.grouping import key_of, plan_groups
    from desktop_manager.chrome.history import hosts_by_title

    unkeyed: dict[str, set[str]] = {}
    for window in windows:
        titles = unkeyed.setdefault(window.profile_key, set())
        titles.update(tab.title for tab in window.tabs if key_of(tab.title) is None)
    hosts = {profile: hosts_by_title(profile, titles) for profile, titles in unkeyed.items() if profile}
    return plan_groups(windows, current_desktop=current, min_size=min_size, all_desktops=not this_desktop, hosts=hosts)


def _run_group_plan(
    uia: ChromeUia, plan: GroupPlan, *, interrupted: Callable[[], str | None] | None = None
) -> tuple[int, str | None]:
    """Work through the plan: every ungroup first, then one window at a time (tabs moved,
    why it stopped). Windows on other desktops are brought here for the run.

    `interrupted` is asked before every step; a reason stops the run there."""
    windows = {ungroup.tabs[0].window_hwnd for ungroup in plan.ungroups}
    windows |= {move.tab.window_hwnd for move in plan.moves} | {move.home_hwnd for move in plan.moves}
    with _on_this_desktop(windows):
        for number in plan.ungroup_window_numbers():
            ungroups = [ungroup for ungroup in plan.ungroups if ungroup.window_number == number]
            error = _ungroup_window(uia, ungroups, interrupted=interrupted)
            if error is not None:
                return 0, error
        moved = 0
        for number in plan.window_numbers():
            moves = [move for move in plan.moves if move.window_number == number]
            done, error = _group_window(uia, moves, interrupted=interrupted)
            moved += done
            if error is not None:
                return moved, error
    return moved, None


def _desktop_note(hwnd: int) -> str:
    from desktop_manager.chrome.presence import session_locked
    from desktop_manager.win32 import get_current_desktop_number, get_window_desktop_number

    with suppress(Exception):
        if session_locked():
            return " (the session is locked)"
    with suppress(Exception):
        home, current = get_window_desktop_number(hwnd), get_current_desktop_number()
        if home is not None and home != current:
            return f" (it is on desktop {home}, this is desktop {current})"
    return ""


@contextmanager
def _on_this_desktop(hwnds: set[int]) -> Iterator[None]:
    """Bring windows on other virtual desktops onto the current one, and send them back after.

    Clicking into a window on another desktop would switch desktops; moving the
    window here does not."""
    import win32gui

    from desktop_manager.win32 import (
        get_current_desktop_number,
        get_window_desktop_number,
        move_window_to_desktop_number,
    )

    current = get_current_desktop_number()
    brought: list[tuple[int, int]] = []
    try:
        if current is not None:
            for hwnd in sorted(hwnds):
                home = get_window_desktop_number(hwnd)
                if home is not None and home != current:
                    with suppress(Exception):
                        move_window_to_desktop_number(hwnd, current)
                        brought.append((hwnd, home))
            # The move is asynchronous; a window still on its way refuses the foreground.
            deadline = time.perf_counter() + 2.0
            while brought and time.perf_counter() < deadline:
                if all(get_window_desktop_number(hwnd) == current for hwnd, _ in brought):
                    break
                time.sleep(0.05)
        yield
    finally:
        for hwnd, home in brought:
            if win32gui.IsWindow(hwnd):
                with suppress(Exception):
                    move_window_to_desktop_number(hwnd, home)


def _ungroup_window(
    uia: ChromeUia, ungroups: Sequence[Ungroup], *, interrupted: Callable[[], str | None] | None = None
) -> str | None:
    first = ungroups[0]
    if interrupted is not None and (reason := interrupted()) is not None:
        return reason
    with uia.foreground(first.tabs[0].window_hwnd) as arrived:
        if not arrived:
            return f"window {first.window_number} would not come to the front{_desktop_note(first.tabs[0].window_hwnd)}"
        for ungroup in ungroups:
            if interrupted is not None and (reason := interrupted()) is not None:
                return reason
            result = uia.ungroup(ungroup.tabs[0], title=ungroup.group.title)
            if not result.grouped:
                return f"ungrouping duplicate {ungroup.group.title} in window {ungroup.window_number}: {result.detail}"
    return None


def _group_window(
    uia: ChromeUia, moves: Sequence[GroupMove], *, interrupted: Callable[[], str | None] | None = None
) -> tuple[int, str | None]:
    """Carry out one window's moves with the window in front: (tabs moved, why it stopped).

    Stops at the first surprise, because the mouse is then no longer doing what the
    plan assumed."""
    first = moves[0]
    if interrupted is not None and (reason := interrupted()) is not None:
        return 0, reason
    with uia.foreground(first.tab.window_hwnd) as arrived:
        if not arrived:
            return 0, f"window {first.window_number} would not come to the front{_desktop_note(first.tab.window_hwnd)}"
        for done, move in enumerate(moves):
            if interrupted is not None and (reason := interrupted()) is not None:
                return done, reason
            where = f"at {move.title} tab {move.tab.index + 1} in window {move.window_number}"
            tab = move.tab
            if move.new and move.crosses:
                carried, tab = uia.move_to_window(move.tab, move.home_hwnd)
                if tab is None:
                    return done, f"{where}, moving it to window {move.home_number}: {carried.detail}"
            result = uia.group_tab(tab, title=move.title, new=move.new, home_hwnd=move.home_hwnd)
            if not result.grouped:
                return done, f"{where}: {result.detail}"
    return len(moves), None


@chrome_tabs_app.command(name="organise")
@requires(Platform.WINDOWS)
def organise(
    dry_run: bool = typer.Option(False, "--dry-run", help="Print both plans; change nothing."),
    profile: str | None = _profile_option(),
    github: bool = _github_option(),
    sites: bool = typer.Option(
        True, "--sites/--no-sites", help="Close duplicate non-PR pages by per-site title rules."
    ),
    min_size: int = typer.Option(
        2, "--min-size", min=1, help="Fewest tabs of one repo or site that start a new group."
    ),
    unattended: bool = typer.Option(
        False,
        "--unattended",
        help="For the schedule: prune as `prune --unattended`, and group only while nobody is using the machine.",
    ),
    idle_minutes: float = typer.Option(
        1,
        "--idle-minutes",
        min=0,
        help="With --unattended: minutes without input before grouping may start. Keep it under the "
        "machine's auto-lock: a locked session cannot be grouped.",
    ),
    wait_minutes: float = typer.Option(
        DEFAULT_WAIT_MINUTES,
        "--wait-minutes",
        min=0,
        help="With --unattended: how long to keep waiting for the machine to go idle before leaving "
        "grouping to the next run. 0 gives up at once.",
    ),
    this_desktop: bool = _this_desktop_option(),
) -> None:
    """Prune, then group, one window at a time: the whole tidy in one command.

    Windows go in screen order: the current desktop first, then monitor by monitor,
    top to bottom. Each window has its tabs closed and its active tab put back before
    the next starts. Then grouping (as `group`) runs window by window over what is
    left; it brings each window forward and uses the mouse.

    `--unattended` is what the hourly task runs. Grouping then waits, for up to
    `--wait-minutes`, until the machine has been idle for `--idle-minutes` and is not
    locked, never starts during a live (audible) call, and stops at the first key
    press or mouse move. The wait backs off between checks, so it costs next to nothing.
    """
    from desktop_manager.chrome.pr_prune import apply_plans
    from desktop_manager.chrome.uia import ChromeUia
    from desktop_manager.win32 import get_current_desktop_number

    started = time.perf_counter()
    uia = ChromeUia()
    windows = _filter_profile(uia.list_windows(), profile)
    plans = _close_plans(windows, _resolve(windows, github), github=github, sites=sites, max_memory=None)
    current = get_current_desktop_number()
    ordered = screen_order(windows, current_desktop=current)
    number = {window.hwnd: n for n, window in enumerate(ordered, start=1)}
    if unattended:
        import win32gui

        from desktop_manager.chrome.pr_prune import hold_unattended

        runnable, held = hold_unattended(plans, foreground_hwnd=win32gui.GetForegroundWindow())
        plans = [runnable]
        if held:
            console.print(f"[bold]Held back: active tab or foreground window ({len(held)})[/bold]")
            _print_lines([_plan_line(close.item, "left for an attended run") for close in held])

    if dry_run:
        closing = {close.item.tab.runtime_id for plan in plans for close in plan.closes}
        console.print("[bold]Then grouping:[/bold]")
        after = _plan_grouping(_without(ordered, closing), current, min_size, this_desktop)
        _print_lines(render_group_plan(after))
        console.print(f"[dim]Dry run: nothing changed. planned in {time.perf_counter() - started:.2f}s[/dim]")
        return

    def report_closes(window: ChromeWindow, closes: list[AppliedClose]) -> None:
        if not closes:
            return
        heading = f"Window {number[window.hwnd]} [{window.profile_name or window.profile_key}]"
        closed = sum(result.closed for result in closes)
        console.print(f"{escape(heading)}: closed {closed}/{len(closes)}")

    applied = apply_plans(plans, windows, uia, order=[window.hwnd for window in ordered], after_window=report_closes)
    failures = _report_failed_closes(applied)

    # Grouping reads the windows afresh: closes renumber tabs and can close whole windows.
    def read_windows() -> list[ChromeWindow]:
        return screen_order(_filter_profile(uia.list_windows(), profile), current_desktop=current)

    regrouped = read_windows()
    plan = _plan_grouping(regrouped, current, min_size, this_desktop)
    _print_lines(render_group_plan(plan))
    moved, stopped, deferred = 0, None, None
    if plan.moves:
        interrupted = None
        if unattended:
            deferred = _await_unattended_grouping(read_windows, idle_minutes, wait_minutes)
            if deferred is None:
                # Tabs come and go while the run waits; group what is there now.
                plan = _plan_grouping(read_windows(), current, min_size, this_desktop)
            interrupted = _stop_on_input()
        if deferred is not None:
            console.print(f"[yellow]Grouping deferred[/yellow]: {escape(deferred)}")
        elif plan.moves:
            moved, stopped = _run_group_plan(uia, plan, interrupted=interrupted)
    if stopped is not None:
        console.print(f"[red]Stopped grouping[/red] {escape(stopped)}")
    console.print(
        f"[green]Closed {len(applied) - len(failures)}/{len(applied)}, grouped {moved}/{len(plan.moves)}[/green] "
        f"[dim]in {time.perf_counter() - started:.2f}s[/dim]"
    )
    if failures or (stopped is not None and not unattended):
        raise typer.Exit(code=1)


def _await_unattended_grouping(
    read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float, wait_minutes: float
) -> str | None:
    """Wait until an unattended run may take the mouse: None when it may, else why it gave up."""
    import sys

    from desktop_manager.chrome.presence import wait_until_clear

    def blocked() -> Block | None:
        return unattended_group_block(read_windows, idle_minutes)

    first = blocked()
    if first is None:
        return None
    if wait_minutes <= 0:
        return first[0]
    console.print(f"Waiting up to {wait_minutes:g} min to group: {escape(first[0])}")
    sys.stdout.flush()
    outcome = wait_until_clear(blocked, budget_seconds=wait_minutes * 60)
    if outcome.ready:
        console.print(f"Clear to group after {outcome.waited_seconds:.0f}s ({outcome.checks} checks)")
        return None
    return f"still not clear after {wait_minutes:g} min ({outcome.checks} checks): {outcome.last_block}"


def unattended_group_block(read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float) -> Block | None:
    """Why an unattended run must not take the mouse now, and when it might; None when it may."""
    from desktop_manager.chrome.presence import idle_seconds, session_locked
    from desktop_manager.chrome.site_rules import is_call

    if session_locked():
        return "the session is locked", None
    idle, needed = idle_seconds(), idle_minutes * 60
    if idle < needed:
        return f"the machine was used {idle:.0f}s ago (waits for {idle_minutes:g} min idle)", needed - idle
    live = [tab for window in read_windows() for tab in window.tabs if tab.audible and is_call(tab.title)]
    if live:
        return f"a call is live ({_short(live[0].title)})", None
    return None


def _stop_on_input() -> Callable[[], str | None]:
    """An `interrupted` hook that stops grouping once anyone touches the keyboard or mouse."""
    from desktop_manager.chrome.presence import InputWatch

    watch = InputWatch()

    def interrupted() -> str | None:
        if watch.user_moved():
            return "keyboard or mouse input; left the rest for the next run"
        watch.mark()
        return None

    return interrupted


def _without(windows: Sequence[ChromeWindow], closing: set[tuple[int, ...]]) -> list[ChromeWindow]:
    """The windows as they will be once `closing` has closed, tabs renumbered."""
    return [
        replace(
            window,
            tabs=tuple(
                replace(tab, index=index)
                for index, tab in enumerate(tab for tab in window.tabs if tab.runtime_id not in closing)
            ),
        )
        for window in windows
    ]


@chrome_tabs_app.command(name="install")
@requires(Platform.WINDOWS)
def install(
    every: int = typer.Option(60, "--every", min=5, help="Minutes between scheduled `organise --unattended` runs."),
    source: Path | None = typer.Option(
        None, "--source", help="shared-utilities checkout to install from. Default: the one running this command."
    ),
    schedule: bool = typer.Option(True, "--schedule/--no-schedule", help="Register the scheduled organise task."),
) -> None:
    """Install a `chrome-tabs` command on PATH and an hourly unattended organise, from a snapshot of a checkout."""
    from datetime import datetime

    from desktop_manager.chrome import install as installer
    from desktop_manager.chrome.scheduled import LOG_NAME
    from desktop_manager.cli import _current_user_id  # pyright: ignore[reportPrivateUsage]

    checkout = source or installer.find_checkout(Path(__file__).resolve().parent)
    if checkout is None:
        console.print("[red]Not running from a checkout[/red]: pass --source <shared-utilities checkout>.")
        raise typer.Exit(code=2)
    paths = installer.default_paths()
    console.print(f"Snapshot of {escape(str(checkout))} -> {escape(str(paths.venv))}")
    installer.build_environment(checkout, paths)
    installer.write_shim(paths)
    console.print(f"Command: {escape(str(paths.shim))}")
    if schedule:
        start = installer.first_run_at(datetime.now(), every)
        xml = installer.render_task_xml(paths.pythonw, user_id=_current_user_id(), every_minutes=every, start=start)
        installer.register_task(xml, paths)
        console.print(
            f"Scheduled task '{installer.TASK_NAME}': every {every} min from {start:%H:%M}, "
            f"log {escape(str(paths.root / LOG_NAME))}"
        )


@chrome_tabs_app.command(name="uninstall")
@requires(Platform.WINDOWS)
def uninstall() -> None:
    """Remove the scheduled organise task, the `chrome-tabs` command and its snapshot environment."""
    import shutil

    from desktop_manager.chrome import install as installer

    paths = installer.default_paths()
    removed_task = installer.unregister_task()
    paths.shim.unlink(missing_ok=True)
    shutil.rmtree(paths.venv, ignore_errors=True)
    console.print(
        f"Removed {'task, ' if removed_task else ''}command and environment; kept logs in {escape(str(paths.root))}"
    )
