"""`desktop-manager chrome-tabs`: read and prune Chrome tabs through UI Automation."""

from __future__ import annotations

import contextvars
import json
import re
import time
from collections.abc import Callable, Generator, Sequence
from contextlib import AbstractContextManager, contextmanager, suppress
from dataclasses import asdict, dataclass, replace
from pathlib import Path
from typing import TYPE_CHECKING, Any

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
from desktop_manager.chrome.saved_groups import ConsolidationPlan, SavedGroup
from desktop_manager.chrome.scheduled import DEFAULT_WAIT_MINUTES
from desktop_manager.chrome.site_rules import identify
from desktop_manager.chrome.tabs import ChromeTab, ChromeWindow, screen_order
from desktop_manager.chrome.traces import KEEP_DAYS, RUN_SPAN, SCOPE, Run
from shared_utilities import tracing
from shared_utilities.github_prs import GhResult, GhRunner, Resolution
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
traces_app = typer.Typer(
    name="traces",
    no_args_is_help=True,
    help="Reports over the organise runs' traces: recent runs, one run's span tree, a summary, and pruning.",
)
chrome_tabs_app.add_typer(traces_app)
console = Console(soft_wrap=True)

_GH_REPO = re.compile(r'repository\(owner: "([^"]+)", name: "([^"]+)"\)')


def _span(name: str, **attrs: Any) -> AbstractContextManager[tracing.Span]:
    return tracing.span(f"chrome_tabs.{name}", scope=SCOPE, **attrs)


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


def _list_windows(uia: ChromeUia, profile: str | None, *, phase: str) -> list[ChromeWindow]:
    """`list_windows` for `profile`, as one span."""
    with _span("read_windows", **{"read.phase": phase}) as span:
        windows = _filter_profile(uia.list_windows(), profile)
        span.set(**{"chrome.windows": len(windows), "chrome.tabs": sum(len(window.tabs) for window in windows)})
        return windows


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

    if not github:
        return Resolution({}, [])
    refs = {item.pr for item in pr_tabs(windows)}
    with _span("resolve_prs", **{"github.prs": len(refs), "github.repos": len({ref.slug for ref in refs})}) as span:
        resolution = resolve(refs, runner=_traced_gh(contextvars.copy_context()))
        span.set(**{"github.chains": len(resolution.chains), "github.failed_repos": sorted(resolution.failed_repos)})
        return resolution


def _traced_gh(context: contextvars.Context) -> GhRunner:
    """`run_gh` with a span per query. `resolve` runs queries on a thread pool, which does not
    inherit the caller's span, so each query runs in a copy of the caller's context."""

    def run(query: str) -> GhResult:
        return context.copy().run(_gh_query, query)

    return run


def _gh_query(query: str) -> GhResult:
    from shared_utilities.github_prs import run_gh

    match = _GH_REPO.search(query)
    attrs = {
        "github.repo": f"{match.group(1)}/{match.group(2)}" if match else "?",
        "github.lookups": query.count("pullRequest(number"),
        "github.open_list": "open: pullRequests" in query,
    }
    with tracing.span("github.graphql", scope=SCOPE, **attrs) as span:
        result = run_gh(query)
        span.set(**{"process.exit_code": result.returncode})
        if result.returncode != 0:
            span.error = result.stderr.strip()[:200] or f"gh exited {result.returncode}"
        return result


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
        help="For scheduled runs: close nothing while a call is live, and hold back every window's active tab "
        "and everything in the foreground window.",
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
    windows = _list_windows(uia, profile, phase="initial")
    if unattended and not dry_run and _skip_if_live(windows):
        return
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
    with _keep_desktop():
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
    with _span("plan_closes") as span:
        plans = _make_close_plans(windows, resolution, github=github, sites=sites, max_memory=max_memory)
        span.set(**{f"close.{_plan_kind(plan)}": len(plan.closes) for plan in plans})
        span.set(**{"close.planned": sum(len(plan.closes) for plan in plans)})
        return plans


def _plan_kind(plan: ClosePlan) -> str:
    return {"PrunePlan": "pr", "DedupePlan": "sites", "MemoryPlan": "memory"}.get(type(plan).__name__, "other")


def _make_close_plans(
    windows: Sequence[ChromeWindow], resolution: Resolution, *, github: bool, sites: bool, max_memory: float | None
) -> list[ClosePlan]:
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
    windows = _list_windows(uia, profile, phase="initial")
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
    windows: Sequence[ChromeWindow], current: int | None, min_size: int, this_desktop: bool, *, phase: str = "plan"
) -> GroupPlan:
    """`plan_groups` over windows in screen order, with site hosts looked up in each profile's history."""
    from desktop_manager.chrome.grouping import key_of, plan_groups
    from desktop_manager.chrome.history import hosts_by_title

    with _span("plan_grouping", **{"group.phase": phase}) as span:
        unkeyed: dict[str, set[str]] = {}
        for window in windows:
            titles = unkeyed.setdefault(window.profile_key, set())
            titles.update(tab.title for tab in window.tabs if key_of(tab.title) is None)
        hosts = {profile: hosts_by_title(profile, titles) for profile, titles in unkeyed.items() if profile}
        plan = plan_groups(
            windows, current_desktop=current, min_size=min_size, all_desktops=not this_desktop, hosts=hosts
        )
        span.set(
            **{
                "group.moves": len(plan.moves),
                "group.new_groups": sum(1 for move in plan.moves if move.new),
                "group.ungroups": len(plan.ungroups),
                "group.already_grouped": plan.already_grouped,
                "group.skipped_windows": len(plan.skipped),
            }
        )
        return plan


def _run_group_plan(
    uia: ChromeUia, plan: GroupPlan, *, interrupted: Callable[[], str | None] | None = None
) -> tuple[int, str | None]:
    """Work through the plan: every ungroup first, then one window at a time (tabs moved,
    why it stopped). Windows on other desktops are brought here for the run.

    `interrupted` is asked before every step; a reason stops the run there."""
    with _span("group", **{"group.moves": len(plan.moves), "group.ungroups": len(plan.ungroups)}) as span:
        with _keep_desktop():
            moved, error = _run_group_steps(uia, plan, interrupted=interrupted)
        span.set(**{"group.moved": moved, **({"group.stopped": error} if error else {})})
        return moved, error


def _run_group_steps(
    uia: ChromeUia, plan: GroupPlan, *, interrupted: Callable[[], str | None] | None
) -> tuple[int, str | None]:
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
def _on_this_desktop(hwnds: set[int]) -> Generator[None]:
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
    attrs = {"window.number": ungroups[0].window_number, "group.ungroups": len(ungroups)}
    with _span("ungroup_window", **attrs) as span:
        error = _ungroup_window_steps(uia, ungroups, interrupted=interrupted)
        if error is not None:
            span.set(**{"group.stopped": error})
        return error


def _ungroup_window_steps(
    uia: ChromeUia, ungroups: Sequence[Ungroup], *, interrupted: Callable[[], str | None] | None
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
    attrs = {"window.number": moves[0].window_number, "window.profile": moves[0].profile, "group.moves": len(moves)}
    with _span("group_window", **attrs) as span:
        done, error = _group_window_steps(uia, moves, interrupted=interrupted)
        span.set(**{"group.moved": done, **({"group.stopped": error} if error else {})})
        return done, error


def _group_window_steps(
    uia: ChromeUia, moves: Sequence[GroupMove], *, interrupted: Callable[[], str | None] | None
) -> tuple[int, str | None]:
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


def render_saved_groups(plan: ConsolidationPlan) -> list[str]:
    """Each profile's saved groups as its bookmarks bar shows them, then what consolidating deletes."""
    lines: list[str] = []
    for profile in dict.fromkeys(group.profile for group in plan.groups):
        groups = [group for group in plan.groups if group.profile == profile]
        lines.append(f"Saved groups [{profile}] ({len(groups)})")
        lines.extend(
            f"  {group.position + 1:>3}  {'open' if group.opened else 'closed':<6}  {group.title}" for group in groups
        )
    if plan.deletes:
        lines.append(f"Delete: closed duplicates ({plan.total})")
        for delete in plan.deletes:
            kept = "the open copy" if delete.open_copies else "the leftmost closed copy"
            lines.append(
                f"  {delete.count} x {delete.title:<24} [{delete.profile}] "
                f"of {delete.open_copies + delete.closed_copies} saved, keeping {kept}"
            )
    lines.extend(
        f"  Report only: {title} [{profile}] is open {count} times (never deleted)"
        for profile, title, count in plan.open_duplicates
    )
    lines.append(f"{plan.total} saved groups to delete, {len(plan.groups)} seen")
    return lines


def _plan_saved_groups(uia: ChromeUia, windows: Sequence[ChromeWindow]) -> tuple[ConsolidationPlan, dict[str, int]]:
    """The consolidation plan over every profile's fullest bookmarks bar, with the window showing it."""
    from desktop_manager.chrome.saved_groups import plan_consolidation, union_of_bars

    bars: dict[str, list[tuple[int, list[SavedGroup]]]] = {}
    for window in windows:
        bars.setdefault(window.profile_key, []).append((window.hwnd, uia.saved_groups(window.hwnd, window.profile_key)))
    fullest = {profile: max(seen, key=lambda each: len(each[1]))[0] for profile, seen in bars.items()}
    groups = [group for seen in bars.values() for group in union_of_bars(bar for _, bar in seen)]
    return plan_consolidation(groups), fullest


def _consolidation_marker() -> Path:
    """Lists the profiles an `organise --consolidate-saved` run left saved groups to look at again in."""
    from desktop_manager.chrome.scheduled import install_root

    return install_root() / "saved-groups.pending"


def _pending_profiles() -> set[str]:
    try:
        text = _consolidation_marker().read_text(encoding="utf-8")
    except FileNotFoundError:
        return set()
    return {line for line in text.splitlines() if line}


def _set_pending_profiles(profiles: set[str]) -> None:
    marker = _consolidation_marker()
    if profiles:
        marker.parent.mkdir(parents=True, exist_ok=True)
        marker.write_text("".join(f"{profile}\n" for profile in sorted(profiles)), encoding="utf-8")
    else:
        marker.unlink(missing_ok=True)


def _consolidate_saved_groups(
    uia: ChromeUia, plan: ConsolidationPlan, fullest: dict[str, int]
) -> tuple[int, str | None]:
    """Delete the plan's closed duplicates one chip at a time (deleted, what failed).

    A title that fails is left for the next run; the other titles still go."""
    with _keep_desktop():
        return _consolidate_saved_group_steps(uia, plan, fullest)


def _consolidate_saved_group_steps(
    uia: ChromeUia, plan: ConsolidationPlan, fullest: dict[str, int]
) -> tuple[int, str | None]:
    deleted = 0
    failed: list[str] = []
    for delete in plan.deletes:
        for _ in range(delete.count):
            result = uia.delete_saved_group(fullest[delete.profile], delete.profile, delete.title)
            if not result.deleted:
                failed.append(f"{delete.title!r} [{delete.profile}]: {result.detail}")
                console.print(f"  [yellow]kept[/yellow] {escape(delete.title)}: {escape(result.detail)}")
                break
            deleted += 1
            held = f": {', '.join(_short(tab, 40) for tab in result.tabs)}" if result.tabs else ""
            console.print(f"  deleted {escape(delete.title)} [dim]({len(result.tabs)} saved tabs{escape(held)})[/dim]")
    return deleted, ("deleting saved groups " + "; ".join(failed)) if failed else None


@chrome_tabs_app.command(name="saved-groups")
@requires(Platform.WINDOWS)
def saved_groups(
    consolidate: bool = typer.Option(
        False, "--consolidate", help="Delete the closed duplicates the plan lists; otherwise only look."
    ),
    profile: str | None = _profile_option(),
) -> None:
    """List Chrome's saved tab groups, and plan (or with --consolidate, make) one per title.

    Chrome saves every group, and a group created with an old group's title saves a new
    copy beside the closed one, so the bookmarks bar fills with closed duplicates. This
    deletes a closed copy only when the same title is open, or another closed copy of
    it stays: never an open group, never the last copy of a title. Deleting a saved
    group forgets the tabs it held; they are printed as each one goes.

    Reads the bookmarks bar, so a profile with the bar hidden shows nothing, and chips
    that only fit in the bar's overflow are not seen until deletes make room.
    Needs no focus and leaves the mouse alone.
    """
    from desktop_manager.chrome.uia import ChromeUia

    started = time.perf_counter()
    uia = ChromeUia()
    plan, fullest = _plan_saved_groups(uia, _filter_profile(uia.list_windows(), profile))
    _print_lines(render_saved_groups(plan))
    if not consolidate or not plan.deletes:
        prefix = "" if consolidate else "Looked only: pass --consolidate to delete. "
        console.print(f"[dim]{prefix}read in {time.perf_counter() - started:.2f}s[/dim]")
        return
    deleted, error = _consolidate_saved_groups(uia, plan, fullest)
    if error is not None:
        console.print(f"[red]Stopped[/red] {escape(error)}. {deleted}/{plan.total} deleted.")
        raise typer.Exit(code=1)
    console.print(f"[green]Deleted {deleted}/{plan.total}[/green] [dim]in {time.perf_counter() - started:.2f}s[/dim]")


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
    consolidate: bool = typer.Option(
        False,
        "--consolidate-saved",
        help="When grouping created a new group, afterwards delete closed duplicate saved groups, "
        "as `saved-groups --consolidate`.",
    ),
    trigger: str = typer.Option("manual", "--trigger", hidden=True, help="What started the run, for its trace."),
) -> None:
    """Prune, then group, one window at a time: the whole tidy in one command.

    Windows go in screen order: the current desktop first, then monitor by monitor,
    top to bottom. Each window has its tabs closed and its active tab put back before
    the next starts. Then grouping (as `group`) runs window by window over what is
    left; it brings each window forward and uses the mouse.

    `--consolidate-saved` then deletes closed duplicate saved groups, but only when
    grouping created a new group: joining an open group never saves a duplicate.
    A consolidation that failed or deleted anything is looked at again next run,
    since a delete can bring chips out of the overflow.

    `--unattended` is what the hourly task runs. It does nothing at all while a call
    is live: a tab recording or sharing the screen, an audible call site, or Chrome
    holding the microphone or camera. Grouping then waits, for up to
    `--wait-minutes`, until the machine has been idle for `--idle-minutes` and is not
    locked or on a call, and stops at the first key press or mouse move. The wait
    backs off between checks, so it costs next to nothing.

    Every step that brings windows forward puts you back on the virtual desktop you
    were on when it started.

    Every run is traced to the `chrome-tabs traces` directory; see `traces runs`.
    """
    from desktop_manager.chrome import traces

    traces.start()
    attrs = {
        "chrome.trigger": trigger,
        "chrome.unattended": unattended,
        "chrome.dry_run": dry_run,
        "chrome.github": github,
        "chrome.sites": sites,
        "chrome.profile": profile or "",
    }
    with tracing.span(RUN_SPAN, scope=SCOPE, **attrs) as run:
        failed = _organise(
            run,
            dry_run=dry_run,
            profile=profile,
            github=github,
            sites=sites,
            min_size=min_size,
            unattended=unattended,
            idle_minutes=idle_minutes,
            wait_minutes=wait_minutes,
            this_desktop=this_desktop,
            consolidate=consolidate,
        )
    if failed:
        raise typer.Exit(code=1)


def _organise(
    run: tracing.Span,
    *,
    dry_run: bool,
    profile: str | None,
    github: bool,
    sites: bool,
    min_size: int,
    unattended: bool,
    idle_minutes: float,
    wait_minutes: float,
    this_desktop: bool,
    consolidate: bool,
) -> bool:
    """`organise`, with its counts and verdicts recorded on the run span: True when the run failed."""
    from desktop_manager.chrome.pr_prune import apply_plans
    from desktop_manager.chrome.uia import ChromeUia
    from desktop_manager.win32 import get_current_desktop_number

    started = time.perf_counter()
    uia = ChromeUia()
    windows = _list_windows(uia, profile, phase="initial")
    if unattended and _skip_if_live(windows, run):
        return False
    plans = _close_plans(windows, _resolve(windows, github), github=github, sites=sites, max_memory=None)
    current = get_current_desktop_number()
    ordered = screen_order(windows, current_desktop=current)
    number = {window.hwnd: n for n, window in enumerate(ordered, start=1)}
    if unattended:
        import win32gui

        from desktop_manager.chrome.pr_prune import hold_unattended

        runnable, held = hold_unattended(plans, foreground_hwnd=win32gui.GetForegroundWindow())
        plans = [runnable]
        run.set(**{"tabs.held": len(held)})
        if held:
            console.print(f"[bold]Held back: active tab or foreground window ({len(held)})[/bold]")
            _print_lines([_plan_line(close.item, "left for an attended run") for close in held])
    run.set(**{"tabs.close_planned": sum(len(plan.closes) for plan in plans)})

    if dry_run:
        closing = {close.item.tab.runtime_id for plan in plans for close in plan.closes}
        console.print("[bold]Then grouping:[/bold]")
        after = _plan_grouping(_without(ordered, closing), current, min_size, this_desktop, phase="dry_run")
        _print_lines(render_group_plan(after))
        console.print(f"[dim]Dry run: nothing changed. planned in {time.perf_counter() - started:.2f}s[/dim]")
        run.set(**{"run.outcome": "dry_run", "group.outcome": "dry_run", "group.planned": len(after.moves)})
        return False

    def report_closes(window: ChromeWindow, closes: list[AppliedClose]) -> None:
        if not closes:
            return
        heading = f"Window {number[window.hwnd]} [{window.profile_name or window.profile_key}]"
        closed = sum(result.closed for result in closes)
        console.print(f"{escape(heading)}: closed {closed}/{len(closes)}")

    with _span("close_tabs") as closing:
        order = [window.hwnd for window in ordered]
        with _keep_desktop():
            applied = apply_plans(plans, windows, uia, order=order, after_window=report_closes)
        failures = _report_failed_closes(applied)
        counts = {"tabs.closed": len(applied) - len(failures), "tabs.close_failed": len(failures)}
        closing.set(**counts)
    run.set(**counts)

    # Grouping reads the windows afresh: closes renumber tabs and can close whole windows.
    def read_windows(phase: str = "wait_check") -> list[ChromeWindow]:
        return screen_order(_list_windows(uia, profile, phase=phase), current_desktop=current)

    regrouped = read_windows("regroup")
    plan = _plan_grouping(regrouped, current, min_size, this_desktop)
    _print_lines(render_group_plan(plan))
    moved, stopped, deferred = 0, None, None
    if plan.moves:
        interrupted = None
        if unattended:
            wait = _await_unattended_grouping(read_windows, idle_minutes, wait_minutes)
            run.set(**wait.attributes())
            deferred = wait.deferred
            if deferred is None:
                # Tabs come and go while the run waits; group what is there now.
                plan = _plan_grouping(read_windows("replan"), current, min_size, this_desktop, phase="replan")
            interrupted = _stop_on_input()
        if deferred is not None:
            console.print(f"[yellow]Grouping deferred[/yellow]: {escape(deferred)}")
        elif plan.moves:
            moved, stopped = _run_group_plan(uia, plan, interrupted=interrupted)
    if stopped is not None:
        console.print(f"[red]Stopped grouping[/red] {escape(stopped)}")
    consolidated = ""
    unsaved = None
    created = moved > 0 and any(move.new for move in plan.moves)
    pending: set[str] = _pending_profiles() if consolidate else set()
    if consolidate:
        reason = "ran" if created else "pending" if pending else "no_new_groups"
        run.set(**{"saved.consolidate": reason})
    if consolidate and (created or pending):
        with _span("consolidate_saved") as consolidating:
            scanned = _list_windows(uia, profile, phase="consolidate")
            # Marked first, so a run that raises part way is looked at again.
            unscanned = pending - {window.profile_key for window in scanned}
            _set_pending_profiles(unscanned | {window.profile_key for window in scanned})
            saved, fullest = _plan_saved_groups(uia, scanned)
            deleted, unsaved = _consolidate_saved_groups(uia, saved, fullest)
            # A profile that deleted or failed anything goes again: a delete can bring chips out of the overflow.
            _set_pending_profiles(unscanned | {delete.profile for delete in saved.deletes})
            counts = {"saved.planned": saved.total, "saved.deleted": deleted}
            consolidating.set(**counts, **({"saved.stopped": unsaved} if unsaved else {}))
        run.set(**counts)
        if unsaved is not None:
            console.print(f"[red]Stopped consolidating[/red] {escape(unsaved)}")
        consolidated = f", deleted {deleted}/{saved.total} saved duplicates"
    console.print(
        f"[green]Closed {len(applied) - len(failures)}/{len(applied)}, grouped {moved}/{len(plan.moves)}"
        f"{consolidated}[/green] [dim]in {time.perf_counter() - started:.2f}s[/dim]"
    )
    failed = bool(failures) or unsaved is not None or (stopped is not None and not unattended)
    run.set(
        **{
            "run.outcome": "failed" if failed else "ok",
            "group.outcome": _group_outcome(plan, deferred=deferred, stopped=stopped),
            "group.planned": len(plan.moves),
            "group.moved": moved,
            **({"group.stopped": stopped} if stopped else {}),
            **({"group.deferred": deferred} if deferred else {}),
        }
    )
    return failed


def _group_outcome(plan: GroupPlan, *, deferred: str | None, stopped: str | None) -> str:
    if deferred is not None:
        return "deferred"
    if not plan.moves:
        return "nothing_to_group"
    return "stopped" if stopped is not None else "grouped"


@dataclass(frozen=True)
class GroupingWait:
    """How the wait for an idle, unlocked machine went."""

    deferred: str | None  # why grouping gave up; None when it may go ahead
    outcome: str  # clear_at_once | clear | gave_up | no_wait
    waited_seconds: float = 0.0
    checks: int = 1
    last_block: str | None = None

    def attributes(self) -> dict[str, Any]:
        return {
            "wait.outcome": self.outcome,
            "wait.seconds": round(self.waited_seconds, 1),
            "wait.checks": self.checks,
            **({"wait.last_block": self.last_block} if self.last_block else {}),
        }


def _await_unattended_grouping(
    read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float, wait_minutes: float
) -> GroupingWait:
    """Wait until an unattended run may take the mouse; `deferred` says why it gave up, if it did.

    One span for the whole wait, with a `check` event for every look."""
    import sys

    from desktop_manager.chrome.presence import wait_until_clear

    attrs = {"wait.budget_s": wait_minutes * 60, "wait.idle_minutes": idle_minutes}
    with _span("wait_for_idle", **attrs) as span:

        def blocked() -> Block | None:
            block = unattended_group_block(read_windows, idle_minutes)
            span.event("check", **_check_attributes(block))
            return block

        first = blocked()
        if first is None:
            result = GroupingWait(None, "clear_at_once")
        elif wait_minutes <= 0:
            result = GroupingWait(first[0], "no_wait", last_block=first[0])
        else:
            console.print(f"Waiting up to {wait_minutes:g} min to group: {escape(first[0])}")
            sys.stdout.flush()
            tracing.flush()  # a long wait follows: put what has finished so far on disk
            outcome = wait_until_clear(blocked, budget_seconds=wait_minutes * 60)
            checks = outcome.checks + 1
            if outcome.ready:
                console.print(f"Clear to group after {outcome.waited_seconds:.0f}s ({outcome.checks} checks)")
                last = outcome.last_block or first[0]
                result = GroupingWait(None, "clear", outcome.waited_seconds, checks, last)
            else:
                reason = f"still not clear after {wait_minutes:g} min ({outcome.checks} checks): {outcome.last_block}"
                result = GroupingWait(reason, "gave_up", outcome.waited_seconds, checks, outcome.last_block)
        span.set(**result.attributes())
        return result


def _check_attributes(block: Block | None) -> dict[str, Any]:
    if block is None:
        return {"blocked": False}
    reason, hint = block
    return {"blocked": True, "reason": reason, **({"hint_s": round(hint, 1)} if hint is not None else {})}


def unattended_group_block(read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float) -> Block | None:
    """Why an unattended run must not take the mouse now, and when it might; None when it may."""
    from desktop_manager.chrome.presence import idle_seconds, session_locked

    if session_locked():
        return "the session is locked", None
    idle, needed = idle_seconds(), idle_minutes * 60
    if idle < needed:
        return f"the machine was used {idle:.0f}s ago (waits for {idle_minutes:g} min idle)", needed - idle
    live = live_call(read_windows())
    if live is not None:
        return live, None
    return None


def live_call(windows: Sequence[ChromeWindow]) -> str | None:
    """Why the user looks to be on a call or sharing their screen; None when they do not.

    A tab recording or sharing, or an audible call site, gives it away; failing that,
    Chrome holding the microphone or camera does (a muted call, a Meet app window)."""
    from desktop_manager.chrome.presence import devices_in_use
    from desktop_manager.chrome.site_rules import is_call
    from desktop_manager.chrome.tabs import LIVE_ALERTS

    for tab in (tab for window in windows for tab in window.tabs):
        alert = next((alert for alert in tab.alerts if alert in LIVE_ALERTS), None)
        if alert is not None:
            return f"a call is live: {alert.lower()} ({_short(tab.title)})"
        if tab.audible and is_call(tab.title):
            return f"a call is live ({_short(tab.title)})"
    with suppress(Exception):
        devices = devices_in_use()
        if devices:
            return f"a call is live: Chrome is using the {' and '.join(devices)}"
    return None


def _skip_if_live(windows: Sequence[ChromeWindow], run: tracing.Span | None = None) -> bool:
    """For unattended runs: True, having said why, when a call is live and the run must leave Chrome alone."""
    live = live_call(windows)
    if live is None:
        return False
    console.print(f"[yellow]Skipped[/yellow]: {escape(live)}; left everything for the next run")
    if run is not None:
        run.set(**{"run.outcome": "skipped_live", "run.skipped": live})
    return True


@contextmanager
def _keep_desktop() -> Generator[None]:
    """Put the user back on the virtual desktop they were on, if the steps inside moved them.

    Bringing a window forward, or sending it back home while it has the focus, can
    take Windows to that window's desktop."""
    from desktop_manager.win32 import get_current_desktop_number, go_to_desktop_number

    start = get_current_desktop_number()
    try:
        yield
    finally:
        with suppress(Exception):
            now = get_current_desktop_number()
            if start is not None and now is not None and now != start:
                with _span("restore_desktop", **{"desktop.from": now, "desktop.to": start}):
                    go_to_desktop_number(start)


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

    from desktop_manager import runtime
    from desktop_manager.chrome import install as installer
    from desktop_manager.chrome.scheduled import LOG_NAME
    from desktop_manager.cli import _current_user_id  # pyright: ignore[reportPrivateUsage]

    if source is None and runtime.running_copy(__file__):
        paths = installer.runtime_paths()
        console.print(f"Following the installed copy: {escape(str(paths.venv))}")
    else:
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
        start = installer.first_run_at(datetime.now().astimezone(), every)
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


def _traces_dir_option() -> Path | None:
    return typer.Option(
        None, "--dir", help="Traces directory. Default: %LOCALAPPDATA%/shared-utilities/chrome-tabs/traces."
    )


def _days_option(default: int) -> int:
    return typer.Option(default, "--days", min=1, help="How many days of trace files to read.")


def _load_runs(directory: Path | None, days: int) -> list[Run]:
    from desktop_manager.chrome import traces

    return traces.runs(traces.load_spans(directory or traces.traces_dir(), days=days))


@traces_app.command(name="runs")
def traces_runs(
    days: int = _days_option(7),
    limit: int = typer.Option(20, "--limit", min=1, help="Only the N most recent runs."),
    as_json: bool = typer.Option(False, "--json", help="Machine-readable output."),
    directory: Path | None = _traces_dir_option(),
) -> None:
    """Recent organise runs, newest first: duration, outcome, tabs closed, grouping, the wait and its last block."""
    from desktop_manager.chrome import traces

    found = _load_runs(directory, days)[-limit:]
    if as_json:
        typer.echo(json.dumps([traces.run_dict(run) for run in reversed(found)], indent=2, ensure_ascii=False))
        return
    if not found:
        console.print(f"[dim]No organise runs in the last {days} days.[/dim]")
        return
    console.print(f"[bold]{escape(traces.RUNS_HEADER)}[/bold]")
    for line in traces.render_runs(found):
        console.print(escape(line))


@traces_app.command(name="show")
def traces_show(
    run_id: str | None = typer.Argument(
        None, help="Run id from `traces runs` (a prefix will do). Default: the latest."
    ),
    days: int = _days_option(30),
    directory: Path | None = _traces_dir_option(),
) -> None:
    """One run's span tree: every phase with its duration, attributes and events."""
    from desktop_manager.chrome import traces

    run = traces.find_run(_load_runs(directory, days), run_id)
    if run is None:
        console.print(f"[red]No organise run[/red] {escape(run_id or '')} in the last {days} days.")
        raise typer.Exit(code=1)
    for line in traces.render_tree(run):
        console.print(escape(line))


@traces_app.command(name="summary")
def traces_summary(
    days: int = _days_option(7),
    as_json: bool = typer.Option(False, "--json", help="Machine-readable output."),
    directory: Path | None = _traces_dir_option(),
) -> None:
    """Organise runs over N days: success rate, how often grouping happened or gave up, waits and blocks."""
    from desktop_manager.chrome import traces

    summary = traces.summarise(_load_runs(directory, days))
    if as_json:
        typer.echo(json.dumps({**asdict(summary), "success_rate": summary.success_rate}, indent=2))
        return
    for line in traces.render_summary(summary, days):
        console.print(escape(line), style=None if line.startswith(" ") else "bold")


@traces_app.command(name="prune")
def traces_prune(
    keep_days: int = typer.Option(KEEP_DAYS, "--keep-days", min=1, help="Keep this many days of trace files."),
    dry_run: bool = typer.Option(False, "--dry-run", help="List the files that would go; delete nothing."),
    directory: Path | None = _traces_dir_option(),
) -> None:
    """Delete trace files older than --keep-days. The first scheduled run of each day does this anyway."""
    from desktop_manager.chrome import traces

    removed = traces.prune(directory or traces.traces_dir(), keep_days=keep_days, dry_run=dry_run)
    for path in removed:
        console.print(f"  {escape(path.name)}")
    verb = "Would delete" if dry_run else "Deleted"
    console.print(f"{verb} {len(removed)} trace files older than {keep_days} days")
