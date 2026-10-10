"""Matching live windows to plan entries, moving them into place, and confirming they landed."""

from __future__ import annotations

import time
from dataclasses import dataclass

from desktop_manager.models import (
    LaunchEntry,
    LiveWindow,
    PlacementSpec,
    RestoreRunLogger,
    WorkspacePlan,
)
from desktop_manager.placement import (
    normalized_placement_rect,
    placement_rect_for,
    rect_similarity,
)
from desktop_manager.plan import (
    substitute_placeholders,
)


@dataclass(frozen=True, slots=True)
class ReuseClaim:
    """The live window claimed for an entry (if any) and the windows still unclaimed."""

    window: LiveWindow | None
    remaining: list[LiveWindow]


@dataclass(frozen=True, slots=True)
class WindowMove:
    moved_to_desktop: bool
    moved_to_placement: bool


def match_reusable_window(
    entry: LaunchEntry,
    windows: list[LiveWindow],
    substitutions: dict[str, str],
    *,
    target_desktop_number: int | None = None,
    competing_titles: frozenset[str] = frozenset(),
) -> LiveWindow | None:
    filtered_windows = windows
    if target_desktop_number is not None:
        filtered_windows = [
            window
            for window in windows
            if window.desktop_number is None or window.desktop_number == target_desktop_number
        ]

    best_window: LiveWindow | None = None
    best_score = 0
    for window in filtered_windows:
        score = reusable_window_match_score(
            entry,
            window,
            substitutions,
            target_desktop_number=target_desktop_number,
            competing_titles=competing_titles,
        )
        if score > best_score:
            best_score = score
            best_window = window
    return best_window


def claim_reusable_window(
    entry: LaunchEntry,
    windows: list[LiveWindow],
    substitutions: dict[str, str],
    *,
    target_desktop_number: int | None = None,
    competing_titles: frozenset[str] = frozenset(),
) -> ReuseClaim:
    matched_window = match_reusable_window(
        entry,
        windows,
        substitutions,
        target_desktop_number=target_desktop_number,
        competing_titles=competing_titles,
    )
    if matched_window is None:
        return ReuseClaim(None, list(windows))
    remaining_windows = [window for window in windows if window.hwnd != matched_window.hwnd]
    return ReuseClaim(matched_window, remaining_windows)


def reusable_window_match_score(
    entry: LaunchEntry,
    window: LiveWindow,
    substitutions: dict[str, str],
    *,
    target_desktop_number: int | None = None,
    competing_titles: frozenset[str] = frozenset(),
) -> int:
    from desktop_manager.visualization import window_identity_match_score

    score = window_identity_match_score(entry, window.title, window.process_name, substitutions, competing_titles)
    if score <= 0:
        return 0

    if (
        target_desktop_number is not None
        and window.desktop_number is not None
        and window.desktop_number != target_desktop_number
    ):
        return 0

    on_target_desktop = target_desktop_number is not None and window.desktop_number == target_desktop_number

    # Terminal entries with a configured window_title are uniquely identified by
    # that title.  When the running process changes the title (e.g. OpenCode
    # replaces "Personal Terminal 1" with its own banner), the identity score
    # drops to a process-name-only match (100).  That weak signal is not enough
    # to distinguish one WindowsTerminal.exe from another, so we use location
    # as a tiebreaker.  When the window is confirmed on a *different* desktop
    # we heavily penalise the score so that same-desktop and unknown-desktop
    # candidates are preferred, but the match is still kept as a last resort
    # so the restore can reposition an existing session rather than launching a
    # duplicate.
    has_title_match = _identity_score_includes_title(entry, window.title)
    if entry.type == "terminal" and entry.window_title and not has_title_match and window.desktop_number is not None:
        score = max(score, 1)

    if on_target_desktop:
        score += 120

    if (
        entry.placement is not None
        and window.screen_number is not None
        and entry.placement.screen == window.screen_number
    ):
        score += 80

    if entry.placement is not None and window.inferred_placement is not None:
        if entry.placement.to_dict() == window.inferred_placement.to_dict():
            score += 140
        elif normalized_placement_rect(entry.placement) == normalized_placement_rect(window.inferred_placement):
            score += 90
    elif entry.placement is not None and window.bounds is not None:
        target_bounds = placement_rect_for(entry.placement)
        score += int(rect_similarity(window.bounds, target_bounds) * 60)

    if entry.type == "terminal" and entry.placement is not None:
        if window.screen_number == entry.placement.screen:
            score += 80
        if window.inferred_placement is not None and window.inferred_placement.to_dict() == entry.placement.to_dict():
            score += 180
        elif window.bounds is not None:
            target_bounds = placement_rect_for(entry.placement)
            score += int(rect_similarity(window.bounds, target_bounds) * 140)

    return score


def _identity_score_includes_title(entry: LaunchEntry, window_title: str) -> bool:
    """Check whether the entry's configured title matches the window title.

    Returns ``True`` when an exact or partial title match exists — i.e. the
    identity score includes a title component, not just a process-name match.
    """
    target_title = (entry.window_title or "").strip().casefold()
    if not target_title:
        return False
    normalized_window_title = window_title.casefold()
    return normalized_window_title == target_title or target_title in normalized_window_title


def move_existing_window_to_entry(window: LiveWindow, desktop_index: int, entry: LaunchEntry) -> WindowMove:
    from desktop_manager.win32.desktops import (
        get_window_desktop_number,
        move_window_to_desktop_number,
    )
    from desktop_manager.win32.geometry import move_window

    current_desktop = get_window_desktop_number(window.hwnd)
    moved_to_desktop = False
    if current_desktop != desktop_index:
        move_window_to_desktop_number(window.hwnd, desktop_index)
        moved_to_desktop = True
    moved_to_placement = False
    if entry.placement:
        already_matches = False
        if window.inferred_placement is not None:
            already_matches = window.inferred_placement.to_dict() == entry.placement.to_dict()
        elif window.bounds is not None:
            target_bounds = placement_rect_for(entry.placement)
            already_matches = rect_similarity(window.bounds, target_bounds) >= 0.92

        if not already_matches and not window_matches_placement(window.hwnd, entry.placement):
            move_window(window.hwnd, placement_rect_for(entry.placement))
            moved_to_placement = True
    return WindowMove(moved_to_desktop, moved_to_placement)


def window_matches_placement(hwnd: int, placement: PlacementSpec, *, minimum_similarity: float = 0.92) -> bool:
    from desktop_manager.win32.geometry import window_bounds

    current_bounds = window_bounds(hwnd)
    if current_bounds is None:
        return False
    target_bounds = placement_rect_for(placement)
    return rect_similarity(current_bounds, target_bounds) >= minimum_similarity


def apply_second_pass_placements(
    plan: WorkspacePlan,
    logger: RestoreRunLogger | None = None,
    *,
    entries_by_desktop: dict[int, list[LaunchEntry]] | None = None,
) -> list[str]:
    from desktop_manager.win32 import ensure_windows
    from desktop_manager.win32.desktops import (
        ensure_current_desktop_number,
        move_right,
        switch_leftmost,
    )
    from desktop_manager.win32.entry_windows import (
        apply_window_placement,
        wait_for_window_by_process,
        wait_for_window_by_title,
    )

    actions: list[str] = []
    ensure_windows()
    switch_leftmost(len(plan.desktops) + 2)
    time.sleep(plan.switch_delay_ms / 1000)
    ensure_current_desktop_number(1, settle_seconds=plan.switch_delay_ms / 1000)

    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop_index > 1:
            move_right(1)
            time.sleep(plan.switch_delay_ms / 1000)
        confirmed = ensure_current_desktop_number(desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
        if logger is not None:
            logger.log(
                f"Desktop {desktop_index} second-pass activation {'confirmed' if confirmed else 'best-effort only'}"
            )
        desktop_entries = (
            entries_by_desktop.get(desktop_index, []) if entries_by_desktop is not None else desktop.launch
        )
        if not desktop_entries:
            continue
        actions.append(f"Desktop {desktop_index}: second-pass placement")
        for entry in desktop_entries:
            if entry.disabled:
                continue
            if entry.placement is None:
                continue
            if entry.type == "terminal":
                if logger is not None:
                    logger.log(f"Skipped second-pass placement for terminal {entry.name}")
                continue
            try:
                existing_hwnd = None
                if entry.window_title:
                    existing_hwnd = wait_for_window_by_title(
                        entry.window_title,
                        timeout_seconds=0.2,
                        current_desktop_only=False,
                    )
                if existing_hwnd is None and entry.window_process_name:
                    existing_hwnd = wait_for_window_by_process(
                        entry.window_process_name,
                        timeout_seconds=0.2,
                        current_desktop_only=False,
                        target_desktop_number=desktop_index,
                    )
                if existing_hwnd is not None and window_matches_placement(existing_hwnd, entry.placement):
                    continue
                outcome = apply_window_placement(
                    entry,
                    timeout_seconds=1.0,
                    target_desktop_number=desktop_index,
                )
                if logger is not None and outcome.moved_to_target_desktop:
                    logger.log(
                        f"Moved launched window for {entry.name} onto desktop {desktop_index} during second pass"
                    )
            except Exception as err:
                if logger is not None:
                    logger.exception(f"FAILED second-pass placement {entry.name}: {err}")
                continue
            if outcome.placed:
                actions.append(f"  - reposition `{entry.name}`")
                if logger is not None:
                    logger.log(f"Second-pass placement applied to {entry.name}")

    switch_leftmost(len(plan.desktops) + 2)
    time.sleep(plan.switch_delay_ms / 1000)
    ensure_current_desktop_number(1, settle_seconds=plan.switch_delay_ms / 1000)
    return actions


def is_entry_target_confirmed(entry: LaunchEntry, desktop_index: int, *, timeout_seconds: float = 0.35) -> bool:
    from desktop_manager.win32.entry_windows import wait_for_window_for_entry

    hwnd = wait_for_window_for_entry(
        entry,
        timeout_seconds=timeout_seconds,
        current_desktop_only=False,
        target_desktop_number=desktop_index,
    ).hwnd
    if hwnd is None:
        return False
    return is_window_target_confirmed(hwnd, desktop_index, entry)


def is_window_target_confirmed(hwnd: int, desktop_index: int, entry: LaunchEntry) -> bool:
    from desktop_manager.win32.desktops import get_window_desktop_number

    current_desktop = get_window_desktop_number(hwnd)
    if current_desktop is not None and current_desktop != desktop_index:
        return False
    if entry.placement is None:
        return True
    return window_matches_placement(hwnd, entry.placement)


def describe_launch(entry: LaunchEntry, substitutions: dict[str, str]) -> str:
    if entry.type == "terminal":
        cwd = substitute_placeholders(entry.cwd, substitutions)
        command = substitute_placeholders(entry.command, substitutions) or ""
        return f"terminal `{entry.name}` -> {command} (cwd: {cwd})"
    if entry.type == "app":
        path = substitute_placeholders(entry.path, substitutions) or "<missing path>"
        args = " ".join(filter(None, (substitute_placeholders(arg, substitutions) for arg in entry.args)))
        return f"app `{entry.name}` -> {path}{(' ' + args) if args else ''}"
    command = substitute_placeholders(entry.command, substitutions) or "<missing command>"
    cwd = substitute_placeholders(entry.cwd, substitutions)
    if cwd:
        return f"command `{entry.name}` -> {command} (cwd: {cwd})"
    return f"command `{entry.name}` -> {command}"
