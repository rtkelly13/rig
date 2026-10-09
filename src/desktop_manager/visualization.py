# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlparse

from desktop_manager.models import (
    WINDOW_MARKER_BLOCKS,
    DesktopPlan,
    DisplayArea,
    LaunchEntry,
    Rect,
    WindowSnapshot,
    WorkspacePlan,
)
from desktop_manager.placement import (
    format_placement,
    normalized_placement_rect,
    placement_rect_for,
)
from desktop_manager.plan import substitute_placeholders


def render_workspace_visualizer(plan: WorkspacePlan, *, width: int = 84) -> str:
    from desktop_manager.win32.geometry import monitor_display_areas

    screens = monitor_display_areas()
    if not screens:
        return "No monitors detected."

    min_left = min(screen.bounds.left for screen in screens)
    min_top = min(screen.bounds.top for screen in screens)
    max_right = max(screen.bounds.right for screen in screens)
    max_bottom = max(screen.bounds.bottom for screen in screens)
    total_width = max(1, max_right - min_left)
    total_height = max(1, max_bottom - min_top)
    scale_x = width / total_width
    height = max(12, round(total_height * scale_x * 0.35))

    lines = ["Monitors"]
    for screen in screens:
        lines.append(
            f"- Screen {screen.screen_number}: left={screen.bounds.left}, top={screen.bounds.top}, "
            f"width={screen.bounds.width}, height={screen.bounds.height}"
        )
    lines.extend(
        [
            "",
            "Monitor Map",
            _render_monitor_map(screens, min_left, min_top, total_width, total_height, width, height),
        ]
    )
    for desktop in plan.desktops:
        lines.append("")
        lines.append(desktop.name)
        lines.extend(_render_desktop_summary(desktop, screens))
        lines.append("")
        lines.append(_render_desktop_map(desktop, screens, min_left, min_top, total_width, total_height, width, height))
    return "\n".join(lines)


def render_planned_workspace_visualizer(plan: WorkspacePlan, *, width: int = 84) -> str:
    from desktop_manager.win32.geometry import monitor_display_areas

    screens = monitor_display_areas()
    if not screens:
        return "No monitors detected."

    min_left = min(screen.bounds.left for screen in screens)
    min_top = min(screen.bounds.top for screen in screens)
    max_right = max(screen.bounds.right for screen in screens)
    max_bottom = max(screen.bounds.bottom for screen in screens)
    total_width = max(1, max_right - min_left)
    total_height = max(1, max_bottom - min_top)
    scale_x = width / total_width
    height = max(12, round(total_height * scale_x * 0.35))

    lines = ["Planned Monitors"]
    for screen in screens:
        lines.append(
            f"- Screen {screen.screen_number}: left={screen.bounds.left}, top={screen.bounds.top}, "
            f"width={screen.bounds.width}, height={screen.bounds.height}"
        )
    lines.extend(
        [
            "",
            "Planned Monitor Map",
            _render_monitor_map(screens, min_left, min_top, total_width, total_height, width, height),
        ]
    )
    for desktop in plan.desktops:
        lines.append("")
        lines.append(f"{desktop.name} (planned)")
        lines.extend(_render_planned_desktop_summary(desktop, screens))
        lines.append("")
        lines.append(
            _render_planned_desktop_map(desktop, screens, min_left, min_top, total_width, total_height, width, height)
        )
    return "\n".join(lines)


def render_workspace_diff(plan: WorkspacePlan, actual_plan: WorkspacePlan) -> str:
    lines = ["Workspace Diff"]
    for index, planned_desktop in enumerate(plan.desktops):
        actual_desktop = (
            actual_plan.desktops[index]
            if index < len(actual_plan.desktops)
            else DesktopPlan(name=f"Desktop {index + 1}")
        )
        lines.append("")
        lines.append(f"{planned_desktop.name}")
        matches = _match_desktop_entries_to_windows(planned_desktop, actual_desktop, plan.substitutions())
        planned_by_screen = _planned_names_by_screen(planned_desktop)
        actual_by_screen = _actual_names_by_screen(actual_desktop)
        all_screens = sorted(set(planned_by_screen) | set(actual_by_screen))
        for screen_number in all_screens:
            lines.append(f"Screen {screen_number}")
            planned_names = planned_by_screen.get(screen_number, [])
            actual_names = actual_by_screen.get(screen_number, [])
            screen_entry_indexes = [
                entry_index
                for entry_index, entry in enumerate(planned_desktop.launch)
                if not entry.disabled and entry.placement is not None and entry.placement.screen == screen_number
            ]
            screen_window_indexes = [
                window_index
                for window_index, window in enumerate(actual_desktop.captured_windows)
                if window.screen_number == screen_number
            ]
            matched = [
                _format_entry_window_match(
                    planned_desktop.launch[entry_index], actual_desktop.captured_windows[window_index]
                )
                for entry_index in screen_entry_indexes
                for window_index in [matches.by_entry.get(entry_index)]
                if window_index is not None
                and actual_desktop.captured_windows[window_index].screen_number == screen_number
            ]
            misplaced = [
                _format_screen_mismatch(
                    planned_desktop.launch[entry_index], actual_desktop.captured_windows[window_index], screen_number
                )
                for entry_index in screen_entry_indexes
                for window_index in [matches.by_entry.get(entry_index)]
                if window_index is not None
                and actual_desktop.captured_windows[window_index].screen_number != screen_number
            ]
            missing = [
                planned_desktop.launch[entry_index].name
                for entry_index in screen_entry_indexes
                if entry_index not in matches.by_entry
            ]
            borrowed: list[str] = []
            for window_index in screen_window_indexes:
                if window_index not in matches.by_window:
                    continue
                matched_entry = planned_desktop.launch[matches.by_window[window_index]]
                if matched_entry.placement is None or matched_entry.placement.screen == screen_number:
                    continue
                borrowed.append(_format_borrowed_window(actual_desktop.captured_windows[window_index], matched_entry))
            extra = [
                _actual_window_label(actual_desktop.captured_windows[window_index])
                for window_index in screen_window_indexes
                if window_index not in matches.by_window
            ]
            lines.append(f"  planned: {', '.join(planned_names) or '-'}")
            lines.append(f"  actual:  {', '.join(actual_names) or '-'}")
            if matched:
                lines.append(f"  matched: {', '.join(matched)}")
            if misplaced:
                lines.append(f"  misplaced: {', '.join(misplaced)}")
            if borrowed:
                lines.append(f"  borrowed: {', '.join(borrowed)}")
            if not missing and not extra and not misplaced and not borrowed:
                lines.append("  status:  ok")
            else:
                if missing:
                    lines.append(f"  missing: {', '.join(missing)}")
                if extra:
                    lines.append(f"  extra:   {', '.join(extra)}")
    return "\n".join(lines)


def truncate_text(value: str, limit: int) -> str:
    if len(value) <= limit:
        return value
    return value[: limit - 3] + "..."


def captured_window_match_score(
    entry: LaunchEntry,
    window: WindowSnapshot,
    substitutions: dict[str, str],
    competing_titles: frozenset[str] = frozenset(),
) -> int:
    score = window_identity_match_score(entry, window.title, window.process_name, substitutions, competing_titles)
    if score <= 0:
        return 0

    if (
        entry.placement is not None
        and window.screen_number is not None
        and entry.placement.screen == window.screen_number
    ):
        score += 80

    if entry.placement is not None and window.inferred_placement is not None:
        if entry.placement.to_dict() == window.inferred_placement.to_dict():
            score += 120
        elif normalized_placement_rect(entry.placement) == normalized_placement_rect(window.inferred_placement):
            score += 80

    return score


def competing_sibling_titles(entries: Sequence[LaunchEntry], current: LaunchEntry) -> frozenset[str]:
    """Casefolded window_titles of sibling entries, excluding the current entry's own title.

    Used to stop a title-less (or differently-titled) entry from claiming a window that
    plainly belongs to a sibling by title -- e.g. a VS Code "Workspace" entry grabbing a
    "prs-to-review.md" window purely on a Code.exe process-name match.

    Only siblings that could actually own the window count. A sibling running a
    different process never can, and treating it as competition disqualifies
    legitimate matches: on the Personal desktop the Warp entry's title
    "shared-utilities" appears in the VS Code window title
    "...design.md - shared-utilities - Visual Studio Code", which made the
    title-less `VS Code (shared-utilities)` entry score 0 against its own window
    and report as missing while sitting on screen 3.
    """
    own_title = (current.window_title or "").strip().casefold()
    own_process = (current.window_process_name or "").strip().casefold()
    result: set[str] = set()
    for other in entries:
        if other is current:
            continue
        other_process = (other.window_process_name or "").strip().casefold()
        # Fall back to treating the sibling as competition when either process is
        # unknown -- the guard should stay conservative when it cannot tell.
        if own_process and other_process and own_process != other_process:
            continue
        title = (other.window_title or "").strip().casefold()
        if title and title != own_title:
            result.add(title)
    return frozenset(result)


def window_identity_match_score(
    entry: LaunchEntry,
    window_title_value: str,
    window_process_name: str | None,
    substitutions: dict[str, str],
    competing_titles: frozenset[str] = frozenset(),
) -> int:
    score = 0
    target_title = (entry.window_title or "").strip().casefold()
    window_title = window_title_value.casefold()

    declared_process = (entry.window_process_name or "").strip().casefold()
    if declared_process and window_process_name and declared_process != window_process_name.casefold():
        # An explicit `window_process_name` is the author asserting which process owns
        # this window, so a mismatch disqualifies outright rather than merely losing
        # points. Title evidence alone used to win: a title substring scores 150 while
        # the process match below is only worth 100, so `Personal Warp`
        # (window_title "shared-utilities", warp.exe) claimed the VS Code window titled
        # "...- shared-utilities - Visual Studio Code" and left the real
        # `VS Code (shared-utilities)` entry to launch a duplicate.
        #
        # Only the *declared* name gates. `expected_process_name` otherwise falls back
        # to the launch path's basename, which is a guess -- a launcher that hands off
        # to a differently-named process would be disqualified wrongly -- so that
        # fallback stays advisory. A window whose own process is unknown also stays
        # eligible; the guard should not punish a window it cannot identify.
        return 0

    if competing_titles and window_title:
        matches_own = bool(target_title) and target_title in window_title
        matches_competing = any(sibling in window_title for sibling in competing_titles)
        if matches_competing and not matches_own:
            return 0

    chrome_hint_score = 0
    if target_title:
        if window_title == target_title:
            score += 200
        elif target_title in window_title:
            score += 150

    if _is_chrome_entry(entry, substitutions):
        chrome_hint_score = _chrome_title_hint_score(entry, window_title, substitutions)
        score += chrome_hint_score

    process_target = expected_process_name(entry, substitutions)
    process_matched = bool(process_target and window_process_name and process_target == window_process_name.casefold())
    if process_matched:
        score += 100

    score += _terminal_command_hint_score(entry, window_title)

    entry_name = entry.name.casefold()
    if (
        entry_name
        and entry_name in window_title
        and not (window_process_name and window_process_name.casefold() == "chrome.exe")
    ):
        score += 25

    if _chrome_entry_requires_title_hint(entry, substitutions) and chrome_hint_score <= 0 and not target_title:
        # The launch URL is the only strong identity signal for a Chrome entry, but
        # titles drift as the window gets used: the Gmail window opened for
        # `Admin Browser` reads "New Tab" once the tab is closed. Returning 0 there
        # reports the window as missing even though it is sitting in its planned
        # slot, and the next restore attempt launches a duplicate. Fall back to a
        # deliberately weak score so placement and screen bonuses decide it; any
        # sibling whose URL hint does match still scores 170+ and outranks this.
        return 1 if process_matched else 0

    return score


def _terminal_command_hint_score(entry: LaunchEntry, window_title: str) -> int:
    if entry.type != "terminal" or not entry.command:
        return 0

    command = entry.command.casefold()
    if "copilot" in command:
        return 180 if "copilot" in window_title else 0
    if "claude" in command:
        if "claude" in window_title:
            return 180
        if window_title.startswith("⠐ "):
            return 160
        return 0
    if "opencode" in command:
        if "opencode" in window_title:
            return 180
        if window_title.startswith("oc |"):
            return 160
    return 0


def expected_process_name(entry: LaunchEntry, substitutions: dict[str, str]) -> str | None:
    if entry.window_process_name:
        return entry.window_process_name.casefold()
    resolved_path = substitute_placeholders(entry.path, substitutions)
    if resolved_path:
        return Path(resolved_path).name.casefold()
    return None


def _is_chrome_entry(entry: LaunchEntry, substitutions: dict[str, str]) -> bool:
    process_name = expected_process_name(entry, substitutions)
    if process_name == "chrome.exe":
        return True
    resolved_path = substitute_placeholders(entry.path, substitutions)
    return bool(resolved_path and resolved_path.casefold().endswith("chrome.exe"))


def _chrome_entry_requires_title_hint(entry: LaunchEntry, substitutions: dict[str, str]) -> bool:
    return bool(_chrome_title_hints(entry, substitutions))


def _chrome_title_hint_score(entry: LaunchEntry, window_title: str, substitutions: dict[str, str]) -> int:
    best_score = 0
    for hint in _chrome_title_hints(entry, substitutions):
        normalized = hint.casefold()
        if not normalized:
            continue
        if window_title == normalized:
            best_score = max(best_score, 220)
        elif normalized in window_title:
            best_score = max(best_score, 170)
    return best_score


def _chrome_title_hints(entry: LaunchEntry, substitutions: dict[str, str]) -> list[str]:
    hints: list[str] = []
    for raw_arg in entry.args:
        resolved_arg = substitute_placeholders(raw_arg, substitutions)
        if not resolved_arg or not resolved_arg.startswith(("http://", "https://")):
            continue
        hints.extend(_chrome_hints_for_url(resolved_arg))
    return list(dict.fromkeys(hints))


def _chrome_hints_for_url(url: str) -> list[str]:
    parsed = urlparse(url)
    host = parsed.netloc.casefold()
    path = parsed.path.casefold()
    if "meet.google.com" in host:
        return ["google meet", "meet"]
    if "calendar.google.com" in host:
        return ["google calendar", "calendar"]
    if "mail.google.com" in host or host == "gmail.com":
        return ["gmail", "mail"]
    if "docs.google.com" in host:
        return ["google docs", "docs"]
    if host:
        labels = [part for part in host.split(".") if part not in {"www", "com"}]
        hints = [" ".join(labels[:2]).strip(), labels[0]] if labels else []
        if path and path != "/":
            hints.append(path.strip("/").split("/")[0])
        return [hint for hint in hints if hint]
    return []


def _planned_names_by_screen(desktop: DesktopPlan) -> dict[int, list[str]]:
    result: dict[int, list[str]] = {}
    for entry in desktop.launch:
        if entry.disabled or entry.placement is None:
            continue
        result.setdefault(entry.placement.screen, []).append(entry.name)
    return result


def _actual_names_by_screen(desktop: DesktopPlan) -> dict[int, list[str]]:
    result: dict[int, list[str]] = {}
    for window in desktop.captured_windows:
        if window.screen_number is None:
            continue
        result.setdefault(window.screen_number, []).append(_actual_window_label(window))
    return result


def _actual_window_label(window: WindowSnapshot) -> str:
    process_label = Path(window.process_name).stem if window.process_name else None
    pid_label = f" pid={window.pid}" if window.pid is not None else ""
    if window.title and process_label:
        return truncate_text(f"{window.title} [{process_label}{pid_label}]", 64)
    if window.title:
        return truncate_text(f"{window.title}{pid_label}", 64)
    if process_label:
        return f"{process_label}{pid_label}"
    return "<unknown window>"


@dataclass(frozen=True, slots=True, order=True)
class _ScoredMatch:
    score: int
    entry_index: int
    window_index: int


@dataclass(frozen=True, slots=True)
class _EntryWindowMatches:
    by_entry: dict[int, int]
    by_window: dict[int, int]


def _match_desktop_entries_to_windows(
    planned_desktop: DesktopPlan,
    actual_desktop: DesktopPlan,
    substitutions: dict[str, str],
) -> _EntryWindowMatches:
    scored_matches: list[_ScoredMatch] = []
    for entry_index, entry in enumerate(planned_desktop.launch):
        if entry.disabled:
            continue
        competing_titles = competing_sibling_titles(planned_desktop.launch, entry)
        for window_index, window in enumerate(actual_desktop.captured_windows):
            score = captured_window_match_score(entry, window, substitutions, competing_titles)
            if score > 0:
                scored_matches.append(_ScoredMatch(score, entry_index, window_index))

    scored_matches.sort(reverse=True)
    matches = _EntryWindowMatches({}, {})
    for scored in scored_matches:
        if scored.entry_index in matches.by_entry or scored.window_index in matches.by_window:
            continue
        matches.by_entry[scored.entry_index] = scored.window_index
        matches.by_window[scored.window_index] = scored.entry_index
    return matches


def entries_matched_on_planned_screen(
    planned_desktop: DesktopPlan,
    actual_desktop: DesktopPlan,
    substitutions: dict[str, str],
) -> set[str]:
    """Names of planned entries already matched to a window on their planned screen.

    This is the structured form of the `status: ok` / `matched:` lines the diff
    renders, so a retry can skip what is already correct instead of relaunching
    every entry on the desktop. Entries whose match sits on the wrong screen are
    excluded -- those are the `misplaced:` cases a retry can still fix.
    """
    matches_by_entry = _match_desktop_entries_to_windows(planned_desktop, actual_desktop, substitutions).by_entry
    satisfied: set[str] = set()
    for entry_index, window_index in matches_by_entry.items():
        entry = planned_desktop.launch[entry_index]
        if entry.placement is None:
            continue
        window = actual_desktop.captured_windows[window_index]
        if window.screen_number == entry.placement.screen:
            satisfied.add(entry.name)
    return satisfied


def _format_entry_window_match(entry: LaunchEntry, window: WindowSnapshot) -> str:
    return f"{entry.name} <- {_actual_window_label(window)}"


def _format_screen_mismatch(entry: LaunchEntry, window: WindowSnapshot, planned_screen: int) -> str:
    actual_screen = window.screen_number if window.screen_number is not None else "?"
    return f"{entry.name} -> {_actual_window_label(window)} on screen {actual_screen} (planned {planned_screen})"


def _format_borrowed_window(window: WindowSnapshot, entry: LaunchEntry) -> str:
    planned_screen = entry.placement.screen if entry.placement is not None else "?"
    return f"{_actual_window_label(window)} -> {entry.name} on screen {planned_screen}"


def _render_planned_desktop_summary(desktop: DesktopPlan, screens: list[DisplayArea]) -> list[str]:
    lines: list[str] = []
    entries_by_screen: dict[int, list[LaunchEntry]] = {screen.screen_number: [] for screen in screens}
    unplaced_entries: list[LaunchEntry] = []
    for entry in desktop.launch:
        if entry.disabled:
            continue
        if entry.placement is None or entry.placement.screen not in entries_by_screen:
            unplaced_entries.append(entry)
            continue
        entries_by_screen[entry.placement.screen].append(entry)

    legend = _planned_desktop_legend(desktop)
    for screen in screens:
        screen_entries = entries_by_screen[screen.screen_number]
        lines.append(f"Screen {screen.screen_number} ({len(screen_entries)} planned)")
        if not screen_entries:
            lines.append("  - empty")
            continue
        for entry in screen_entries:
            lines.append(f"  - {_planned_entry_summary(entry, legend)}")
    if unplaced_entries:
        lines.append(f"Unplaced ({len(unplaced_entries)} planned)")
        for entry in unplaced_entries:
            lines.append(f"  - {_planned_entry_summary(entry, legend)}")
    lines.append("Legend")
    for marker, label in legend.items():
        lines.append(f"  {marker}: {label}")
    return lines


def _render_planned_desktop_map(
    desktop: DesktopPlan,
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    marker_map = _marker_map_for_entries(desktop.launch)
    for entry in desktop.launch:
        if entry.placement is None:
            continue
        rect = placement_rect_for(entry.placement)
        marker = marker_map[id(entry)]
        _fill_rect(canvas, _scale_rect(rect, min_left, min_top, total_width, total_height, width, height), marker)
    return _canvas_to_text(canvas)


def _planned_desktop_legend(desktop: DesktopPlan) -> dict[str, str]:
    legend: dict[str, str] = {}
    marker_map = _marker_map_for_entries(desktop.launch)
    for entry in desktop.launch:
        legend[marker_map[id(entry)]] = entry.name
    return dict(sorted(legend.items()))


def _planned_entry_summary(entry: LaunchEntry, legend: dict[str, str]) -> str:
    marker = _marker_for_entry(entry, legend)
    parts = [marker, truncate_text(entry.name, 42), entry.type]
    if entry.placement is not None:
        parts.append(format_placement(entry.placement))
    summary = _entry_visual_summary(entry)
    if summary:
        parts.append(summary)
    return " | ".join(parts)


def _entry_visual_summary(entry: LaunchEntry) -> str | None:
    if entry.summary:
        return entry.summary
    if entry.type == "terminal":
        command = entry.command or entry.name
        if entry.cwd:
            return f"opens `{command}` in {entry.cwd}"
        return f"opens `{command}`"
    process_name = (entry.window_process_name or "").casefold()
    path = (entry.path or "").casefold()
    if process_name == "chrome.exe" or path.endswith("chrome.exe"):
        profile = _chrome_profile_label(entry.args)
        if profile:
            return f"opens Chrome profile {profile}"
        return "opens Chrome"
    return None


def _chrome_profile_label(args: list[str]) -> str | None:
    for arg in args:
        if arg.startswith("--profile-directory="):
            return arg.split("=", 1)[1]
    return None


def _marker_map_for_entries(entries: list[LaunchEntry]) -> dict[int, str]:
    return {id(entry): _styled_marker(index) for index, entry in enumerate(entries)}


def _marker_for_entry(entry: LaunchEntry, legend: dict[str, str]) -> str:
    for marker, label in legend.items():
        if label == entry.name:
            return marker
    return "?"


def _render_desktop_summary(desktop: DesktopPlan, screens: list[DisplayArea]) -> list[str]:
    lines: list[str] = []
    windows_by_screen: dict[int, list[WindowSnapshot]] = {screen.screen_number: [] for screen in screens}
    unplaced_windows: list[WindowSnapshot] = []
    for window in desktop.captured_windows:
        if window.screen_number is None or window.screen_number not in windows_by_screen:
            unplaced_windows.append(window)
            continue
        windows_by_screen[window.screen_number].append(window)

    legend = _desktop_legend(desktop)
    for screen in screens:
        screen_windows = windows_by_screen[screen.screen_number]
        lines.append(f"Screen {screen.screen_number} ({len(screen_windows)} windows)")
        if not screen_windows:
            lines.append("  - empty")
            continue
        for window in screen_windows:
            summary = _window_summary(window, legend)
            lines.append(f"  - {summary}")
    if unplaced_windows:
        lines.append(f"Unplaced ({len(unplaced_windows)} windows)")
        for window in unplaced_windows:
            lines.append(f"  - {_window_summary(window, legend)}")
    lines.append("Legend")
    for marker, label in legend.items():
        lines.append(f"  {marker}: {label}")
    return lines


def _window_summary(window: WindowSnapshot, legend: dict[str, str]) -> str:
    marker = _marker_for_window(window, legend)
    parts = [marker, truncate_text(window.title, 42)]
    if window.process_name:
        parts.append(Path(window.process_name).stem)
    if window.inferred_placement is not None:
        parts.append(format_placement(window.inferred_placement))
    return " | ".join(parts)


def _desktop_legend(desktop: DesktopPlan) -> dict[str, str]:
    legend: dict[str, str] = {}
    marker_map = _marker_map_for_windows(desktop.captured_windows)
    for window in desktop.captured_windows:
        legend[marker_map[id(window)]] = window.process_name or truncate_text(window.title, 32)
    return dict(sorted(legend.items()))


def _render_monitor_map(
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    return _canvas_to_text(canvas)


def _render_desktop_map(
    desktop: DesktopPlan,
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    marker_map = _marker_map_for_windows(desktop.captured_windows)
    for window in desktop.captured_windows:
        if window.bounds is None:
            continue
        marker = marker_map[id(window)]
        _fill_rect(
            canvas, _scale_rect(window.bounds, min_left, min_top, total_width, total_height, width, height), marker
        )
    return _canvas_to_text(canvas)


def _styled_marker(index: int) -> str:
    return WINDOW_MARKER_BLOCKS[index % len(WINDOW_MARKER_BLOCKS)]


def _marker_map_for_windows(windows: list[WindowSnapshot]) -> dict[int, str]:
    return {id(window): _styled_marker(index) for index, window in enumerate(windows)}


def _marker_for_window(window: WindowSnapshot, legend: dict[str, str]) -> str:
    target = window.process_name or truncate_text(window.title, 32)
    for marker, label in legend.items():
        if label == target:
            return marker
    return "?"


def _blank_canvas(width: int, height: int) -> list[list[str]]:
    return [[" " for _ in range(width)] for _ in range(height)]


def _scale_rect(
    rect: Rect,
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> Rect:
    scaled_left = max(0, round(((rect.left - min_left) / total_width) * (width - 1)))
    scaled_top = max(0, round(((rect.top - min_top) / total_height) * (height - 1)))
    scaled_width = max(2, round((rect.width / total_width) * (width - 1)))
    scaled_height = max(2, round((rect.height / total_height) * (height - 1)))
    return Rect(left=scaled_left, top=scaled_top, width=scaled_width, height=scaled_height)


def _draw_rect(canvas: list[list[str]], rect: Rect, label: str) -> None:
    left = rect.left
    top = rect.top
    width = rect.width
    height = rect.height
    max_y = len(canvas) - 1
    max_x = len(canvas[0]) - 1
    right = min(max_x, left + width - 1)
    bottom = min(max_y, top + height - 1)
    for x in range(left, right + 1):
        canvas[top][x] = "-"
        canvas[bottom][x] = "-"
    for y in range(top, bottom + 1):
        canvas[y][left] = "|"
        canvas[y][right] = "|"
    canvas[top][left] = "+"
    canvas[top][right] = "+"
    canvas[bottom][left] = "+"
    canvas[bottom][right] = "+"
    if top + 1 <= max_y and left + 1 <= max_x:
        for offset, char in enumerate(label[: max(0, right - left - 1)]):
            if left + 1 + offset < right:
                canvas[top + 1][left + 1 + offset] = char


def _fill_rect(canvas: list[list[str]], rect: Rect, marker: str) -> None:
    left = rect.left
    top = rect.top
    width = rect.width
    height = rect.height
    max_y = len(canvas) - 1
    max_x = len(canvas[0]) - 1
    right = min(max_x, left + width - 1)
    bottom = min(max_y, top + height - 1)
    for y in range(max(0, top + 1), max(0, bottom)):
        for x in range(max(0, left + 1), max(0, right)):
            canvas[y][x] = marker


def _canvas_to_text(canvas: list[list[str]]) -> str:
    return "\n".join("".join(row).rstrip() for row in canvas)
