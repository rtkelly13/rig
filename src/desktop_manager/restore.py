# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import base64
import os
import subprocess
import time
from collections.abc import Callable
from pathlib import Path

from desktop_manager.models import (
    DesktopPlan,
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
    build_launch_entries_for_desktop,
    substitute_placeholders,
    workspace_logs_dir,
)


def capture_workspace_plan(desktop_count: int | None = None, workspace: Path | None = None) -> WorkspacePlan:
    from desktop_manager.win32 import (
        ensure_windows,
        get_virtual_desktop_count,
    )

    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = collect_desktop_plans(
        resolved_count,
        lambda desktop_number: capture_current_desktop_plan(
            desktop_number,
            workspace,
            desktop_name=f"Desktop {desktop_number}",
        ),
    )
    notes = [
        (
            "Captured launch commands are a draft. Review browser paths, URLs, and profile-specific "
            "arguments before using restore."
        ),
        "Desktop 1 terminal windows are converted into workspace terminal launchers when a workspace is supplied.",
    ]
    return WorkspacePlan(
        workspace=str(workspace) if workspace is not None else None,
        desktops=desktops,
        notes=notes,
    )


def current_workspace_status(desktop_count: int | None = None) -> WorkspacePlan:
    from desktop_manager.win32 import (
        ensure_windows,
        get_virtual_desktop_count,
    )

    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = collect_desktop_plans(
        resolved_count,
        lambda desktop_number: current_desktop_status(desktop_name=f"Desktop {desktop_number}"),
    )
    return WorkspacePlan(desktops=desktops)


def collect_desktop_plans(
    desktop_count: int,
    build_desktop: Callable[[int], DesktopPlan],
    *,
    settle_seconds: float = 0.35,
) -> list[DesktopPlan]:
    from desktop_manager.win32 import (
        ensure_current_desktop_number,
        ensure_windows,
        move_right,
        switch_leftmost,
    )

    ensure_windows()
    if desktop_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    switch_leftmost(desktop_count + 2)
    time.sleep(0.25)

    desktops: list[DesktopPlan] = []
    for index in range(desktop_count):
        desktop_number = index + 1
        ensure_current_desktop_number(desktop_number, settle_seconds=min(settle_seconds, 0.2))
        desktops.append(build_desktop(desktop_number))
        if index < desktop_count - 1:
            move_right(1)
            time.sleep(settle_seconds)

    switch_leftmost(desktop_count + 2)
    return desktops


def capture_current_desktop_plan(
    desktop_number: int,
    workspace: Path | None,
    *,
    desktop_name: str | None = None,
) -> DesktopPlan:
    from desktop_manager.win32 import list_current_desktop_windows

    windows = list_current_desktop_windows()
    return DesktopPlan(
        name=desktop_name or f"Desktop {desktop_number}",
        launch=build_launch_entries_for_desktop(windows, desktop_number, workspace),
        captured_windows=windows,
    )


def current_desktop_status(*, desktop_name: str | None = None) -> DesktopPlan:
    from desktop_manager.win32 import list_current_desktop_windows

    return DesktopPlan(name=desktop_name or "Current Desktop", captured_windows=list_current_desktop_windows())


def restore_workspace(plan: WorkspacePlan, dry_run: bool = False, logger: RestoreRunLogger | None = None) -> list[str]:
    return restore_workspace_with_options(
        plan, dry_run=dry_run, close_existing=False, diff_existing=True, logger=logger
    )


def restore_workspace_with_options(
    plan: WorkspacePlan,
    *,
    dry_run: bool = False,
    close_existing: bool = False,
    diff_existing: bool = False,
    logger: RestoreRunLogger | None = None,
    target_desktop: str | None = None,
) -> list[str]:
    from desktop_manager.win32 import (
        current_window_handles_to_preserve,
        ensure_current_desktop_number,
        ensure_desktop_count,
        ensure_windows,
        get_current_desktop_number,
        inventory_reusable_windows,
        move_right,
        switch_leftmost,
    )

    actions: list[str] = []
    pending_second_pass_entries: dict[int, list[LaunchEntry]] = {}
    if not plan.desktops:
        return ["No desktops configured."]

    # Resolve the target desktop filter to an index (1-based).
    target_desktop_index: int | None = None
    if target_desktop is not None:
        for idx, desktop in enumerate(plan.desktops, start=1):
            if desktop.name.casefold() == target_desktop.casefold():
                target_desktop_index = idx
                break
        if target_desktop_index is None:
            available = ", ".join(d.name for d in plan.desktops)
            return [f"Desktop '{target_desktop}' not found in plan. Available: {available}"]

    if logger is not None:
        desktop_label = target_desktop or "all"
        logger.log(
            f"Starting restore dry_run={dry_run} close_existing={close_existing} diff_existing={diff_existing} "
            f"desktops={desktop_label} workspace={plan.workspace}"
        )

    preserved_hwnds: set[int] = set()
    reusable_windows: list[LiveWindow] = []
    starting_desktop_index: int | None = None
    if not dry_run:
        ensure_windows()
        if logger is not None:
            logger.log("Ensured Windows environment is available")
        starting_desktop_index = get_current_desktop_number()
        if logger is not None:
            logger.log(f"Captured starting desktop: {starting_desktop_index or '?'}")
        ensure_desktop_count(len(plan.desktops), plan.switch_delay_ms / 1000)
        if logger is not None:
            logger.log(f"Ensured desktop count is at least {len(plan.desktops)}")
        preserved_hwnds = current_window_handles_to_preserve()
        if logger is not None and preserved_hwnds:
            logger.log(f"Preserving {len(preserved_hwnds)} invoking window(s) from reuse/close handling")
        if close_existing:
            pass
        if diff_existing:
            reusable_windows = inventory_reusable_windows(excluded_hwnds=preserved_hwnds)
            if logger is not None:
                logger.log(f"Inventory collected {len(reusable_windows)} reusable window(s)")
        if target_desktop_index is not None:
            ensure_current_desktop_number(target_desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
            if logger is not None:
                logger.log(f"Navigated directly to desktop {target_desktop_index}")
        else:
            switch_leftmost(len(plan.desktops) + 2)
            if logger is not None:
                logger.log("Switched to the leftmost desktop")
            time.sleep(plan.switch_delay_ms / 1000)
            ensure_current_desktop_number(1, settle_seconds=plan.switch_delay_ms / 1000)
            if logger is not None:
                logger.log("Confirmed desktop 1 is active before restore")

    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if target_desktop_index is not None and desktop_index != target_desktop_index:
            continue
        if target_desktop_index is None and desktop_index > 1 and not dry_run:
            move_right(1)
            if logger is not None:
                logger.log(f"Moved to desktop {desktop_index}")
            time.sleep(plan.switch_delay_ms / 1000)
        if not dry_run:
            confirmed = ensure_current_desktop_number(desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
            if logger is not None:
                activation_status = "confirmed" if confirmed else "best-effort only"
                logger.log(f"Desktop {desktop_index} activation {activation_status} before restore")

        current_desktop = None
        if not dry_run:
            current_desktop = current_desktop_status(desktop_name=desktop.name)
            if logger is not None:
                logger.log(
                    f"Captured desktop {desktop_index} status before restore: "
                    f"{len(current_desktop.captured_windows)} visible window(s)"
                )

        desktop_actions, reusable_windows, desktop_pending_second_pass_entries = restore_desktop_with_options(
            desktop,
            desktop_index,
            substitutions=plan.substitutions(),
            dry_run=dry_run,
            close_existing=close_existing,
            diff_existing=diff_existing,
            logger=logger,
            preserved_hwnds=preserved_hwnds,
            reusable_windows=reusable_windows,
            current_desktop=current_desktop,
        )
        actions.extend(desktop_actions)
        if desktop_pending_second_pass_entries:
            pending_second_pass_entries[desktop_index] = desktop_pending_second_pass_entries

    if not dry_run:
        if pending_second_pass_entries:
            if target_desktop_index is not None:
                ensure_current_desktop_number(target_desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
                if logger is not None:
                    logger.log(f"Navigated to desktop {target_desktop_index} for second-pass placement")
            else:
                switch_leftmost(len(plan.desktops) + 2)
                if logger is not None:
                    logger.log("Returned to the leftmost desktop")
            if logger is not None:
                logger.log(
                    "Second pass needed for "
                    f"{sum(len(entries) for entries in pending_second_pass_entries.values())} entry(s)"
                )
            time.sleep(plan.switch_delay_ms / 1000)
            second_pass_actions = apply_second_pass_placements(
                plan,
                logger=logger,
                entries_by_desktop=pending_second_pass_entries,
            )
            actions.extend(second_pass_actions)
        elif logger is not None:
            logger.log("First pass fully successful; skipped second-pass placement")

        if starting_desktop_index is not None:
            returned = ensure_current_desktop_number(starting_desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
            actions.append(f"Return to starting desktop {starting_desktop_index}")
            if logger is not None:
                logger.log(
                    f"Returned to starting desktop {starting_desktop_index} "
                    f"({'confirmed' if returned else 'best-effort only'})"
                )

    if logger is not None:
        logger.log("Restore finished successfully")

    return actions


def restore_desktop_with_options(
    desktop: DesktopPlan,
    desktop_index: int,
    *,
    substitutions: dict[str, str],
    dry_run: bool,
    close_existing: bool,
    diff_existing: bool,
    logger: RestoreRunLogger | None,
    preserved_hwnds: set[int],
    reusable_windows: list[LiveWindow],
    current_desktop: DesktopPlan | None = None,
) -> tuple[list[str], list[LiveWindow], list[LaunchEntry]]:
    from desktop_manager.win32 import (
        apply_window_placement,
        close_current_desktop_windows,
        ensure_current_desktop_number,
    )

    del current_desktop
    actions = [f"Desktop {desktop_index}: {desktop.name}"]
    pending_second_pass_entries: list[LaunchEntry] = []
    if logger is not None:
        logger.log(f"Processing desktop {desktop_index}: {desktop.name}")

    if close_existing:
        if dry_run:
            actions.append("  - close existing windows on this desktop")
        else:
            closed_count = close_current_desktop_windows(preserved_hwnds=preserved_hwnds)
            actions.append(f"  - close existing windows on this desktop ({closed_count} requested)")
            if logger is not None:
                logger.log(f"Requested close for {closed_count} existing window(s) on {desktop.name}")
            time.sleep(0.5)

    for entry in desktop.launch:
        if logger is not None and not dry_run:
            confirmed = ensure_current_desktop_number(desktop_index, settle_seconds=0.1)
            entry_status = "confirmed" if confirmed else "best-effort only"
            logger.log(f"Desktop {desktop_index} pre-entry check for {entry.name}: {entry_status}")
        action = describe_launch(entry, substitutions)
        reusable_window = None
        if diff_existing and not close_existing:
            reusable_window = match_reusable_window(
                entry,
                reusable_windows,
                substitutions,
                target_desktop_number=desktop_index,
            )

        if reusable_window is not None:
            reuse_note = f"reuse window `{entry.name}`"
            if reusable_window.desktop_number is not None:
                reuse_note += f" from desktop {reusable_window.desktop_number}"
            actions.append(f"  - {reuse_note}")
            if logger is not None:
                logger.log(f"Reusing window {reusable_window.hwnd} for {entry.name}")
            if not dry_run:
                try:
                    moved_to_desktop, moved_to_placement = move_existing_window_to_entry(
                        reusable_window, desktop_index, entry
                    )
                    if logger is not None and moved_to_desktop:
                        logger.log(
                            f"Moved reused window {reusable_window.hwnd} for {entry.name} "
                            f"from desktop {reusable_window.desktop_number or '?'} to {desktop_index}"
                        )
                    if logger is not None and moved_to_placement and entry.placement is not None:
                        logger.log(
                            f"Repositioned reused window {reusable_window.hwnd} for {entry.name} "
                            f"to {entry.placement.to_dict()}"
                        )
                    reusable_windows = [window for window in reusable_windows if window.hwnd != reusable_window.hwnd]
                    if entry.placement is not None and entry.type != "terminal":
                        if is_window_target_confirmed(reusable_window.hwnd, desktop_index, entry):
                            if logger is not None:
                                logger.log(f"First-pass placement verified for {entry.name}")
                        else:
                            pending_second_pass_entries.append(entry)
                            if logger is not None:
                                logger.log(f"Deferred second-pass placement for {entry.name}")
                    continue
                except Exception as err:
                    if logger is not None:
                        logger.log(f"FAILED reuse {entry.name}: {err}; falling back to relaunch")
            else:
                continue

        actions.append(f"  - {action}")
        if logger is not None:
            logger.log(action)
        if not dry_run:
            try:
                launch_entry(entry, substitutions)
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED {entry.name}: {err}")
                actions.append(f"  - FAILED {entry.name}: {err}")
                continue
            time.sleep(max(entry.delay_ms, 0) / 1000)
            if entry.placement:
                try:
                    _applied, moved_to_desktop = apply_window_placement(entry, target_desktop_number=desktop_index)
                    if logger is not None and moved_to_desktop:
                        logger.log(
                            f"Moved launched window for {entry.name} onto desktop {desktop_index} before placement"
                        )
                    if logger is not None:
                        logger.log(f"Applied placement {entry.placement.to_dict()} to {entry.name}")
                    if entry.type != "terminal":
                        if is_entry_target_confirmed(entry, desktop_index, timeout_seconds=0.35):
                            if logger is not None:
                                logger.log(f"First-pass placement verified for {entry.name}")
                        else:
                            pending_second_pass_entries.append(entry)
                            if logger is not None:
                                logger.log(f"Deferred second-pass placement for {entry.name}")
                except Exception as err:
                    if logger is not None:
                        logger.log(f"FAILED placement {entry.name}: {err}")

    if logger is not None:
        if pending_second_pass_entries:
            logger.log(
                f"Desktop {desktop_index} first pass incomplete; "
                f"{len(pending_second_pass_entries)} entry(s) queued for second pass"
            )
        else:
            logger.log(f"Desktop {desktop_index} first pass fully successful")

    return actions, reusable_windows, pending_second_pass_entries


def find_launch_entry(plan: WorkspacePlan, desktop_name: str, entry_name: str) -> tuple[int, DesktopPlan, LaunchEntry]:
    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop.name != desktop_name:
            continue
        for entry in desktop.launch:
            if entry.name == entry_name:
                return desktop_index, desktop, entry
        raise ValueError(f"Entry not found on desktop `{desktop_name}`: {entry_name}")
    raise ValueError(f"Desktop not found: {desktop_name}")


def launch_single_entry(
    plan: WorkspacePlan,
    desktop_name: str,
    entry_name: str,
    *,
    dry_run: bool = False,
    logger: RestoreRunLogger | None = None,
) -> list[str]:
    from desktop_manager.win32 import apply_window_placement, ensure_current_desktop_number

    desktop_index, desktop, entry = find_launch_entry(plan, desktop_name, entry_name)
    actions = [f"Desktop {desktop_index}: {desktop.name}", f"  - {describe_launch(entry, plan.substitutions())}"]

    if logger is not None:
        logger.log(f"Single-entry launch dry_run={dry_run} desktop={desktop.name} entry={entry.name}")

    if dry_run:
        return actions

    ensure_current_desktop_number(desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
    launch_entry(entry, plan.substitutions())
    if logger is not None:
        logger.log(f"Launched single entry: {entry.name}")
    time.sleep(max(entry.delay_ms, 0) / 1000)
    if entry.placement:
        _applied, moved_to_desktop = apply_window_placement(entry, target_desktop_number=desktop_index)
        if logger is not None and moved_to_desktop:
            logger.log(f"Moved launched window for {entry.name} onto desktop {desktop_index} before placement")
        if logger is not None:
            logger.log(f"Applied placement {entry.placement.to_dict()} to {entry.name}")
    return actions


def match_reusable_window(
    entry: LaunchEntry,
    windows: list[LiveWindow],
    substitutions: dict[str, str],
    *,
    target_desktop_number: int | None = None,
) -> LiveWindow | None:
    best_window: LiveWindow | None = None
    best_score = 0
    for window in windows:
        score = reusable_window_match_score(entry, window, substitutions, target_desktop_number=target_desktop_number)
        if score > best_score:
            best_score = score
            best_window = window
    return best_window


def reusable_window_match_score(
    entry: LaunchEntry,
    window: LiveWindow,
    substitutions: dict[str, str],
    *,
    target_desktop_number: int | None = None,
) -> int:
    from desktop_manager.visualization import window_identity_match_score

    score = window_identity_match_score(entry, window.title, window.process_name, substitutions)
    if score <= 0:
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
    on_wrong_desktop = (
        target_desktop_number is not None
        and window.desktop_number is not None
        and window.desktop_number != target_desktop_number
    )
    if entry.type == "terminal" and entry.window_title and not has_title_match and on_wrong_desktop:
        score = 1  # last-resort: keep alive but score below any location match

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


def move_existing_window_to_entry(window: LiveWindow, desktop_index: int, entry: LaunchEntry) -> tuple[bool, bool]:
    from desktop_manager.win32 import (
        get_window_desktop_number,
        move_window,
        move_window_to_desktop_number,
    )

    current_desktop = get_window_desktop_number(window.hwnd)
    moved_to_desktop = False
    if current_desktop != desktop_index:
        move_window_to_desktop_number(window.hwnd, desktop_index)
        moved_to_desktop = True
    moved_to_placement = False
    if entry.placement and not window_matches_placement(window.hwnd, entry.placement):
        move_window(window.hwnd, placement_rect_for(entry.placement))
        moved_to_placement = True
    return moved_to_desktop, moved_to_placement


def window_matches_placement(hwnd: int, placement: PlacementSpec, *, minimum_similarity: float = 0.92) -> bool:
    from desktop_manager.win32 import window_bounds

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
    from desktop_manager.win32 import (
        apply_window_placement,
        ensure_current_desktop_number,
        ensure_windows,
        move_right,
        switch_leftmost,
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
                applied, moved_to_desktop = apply_window_placement(
                    entry,
                    timeout_seconds=1.0,
                    target_desktop_number=desktop_index,
                )
                if logger is not None and moved_to_desktop:
                    logger.log(
                        f"Moved launched window for {entry.name} onto desktop {desktop_index} during second pass"
                    )
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED second-pass placement {entry.name}: {err}")
                continue
            if applied:
                actions.append(f"  - reposition `{entry.name}`")
                if logger is not None:
                    logger.log(f"Second-pass placement applied to {entry.name}")

    switch_leftmost(len(plan.desktops) + 2)
    time.sleep(plan.switch_delay_ms / 1000)
    ensure_current_desktop_number(1, settle_seconds=plan.switch_delay_ms / 1000)
    return actions


def is_entry_target_confirmed(entry: LaunchEntry, desktop_index: int, *, timeout_seconds: float = 0.35) -> bool:
    from desktop_manager.win32 import wait_for_window_for_entry

    hwnd, _moved_to_desktop = wait_for_window_for_entry(
        entry,
        timeout_seconds=timeout_seconds,
        current_desktop_only=False,
        target_desktop_number=desktop_index,
    )
    if hwnd is None:
        return False
    return is_window_target_confirmed(hwnd, desktop_index, entry)


def is_window_target_confirmed(hwnd: int, desktop_index: int, entry: LaunchEntry) -> bool:
    from desktop_manager.win32 import get_window_desktop_number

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


def render_startup_script(
    repo_root: Path,
    config_path: Path,
    *,
    close_existing: bool = False,
    strict: bool = False,
    relaunch: bool = False,
) -> str:
    log_dir = workspace_logs_dir(config_path)
    bootstrap_log = log_dir / "startup-bootstrap.log"
    close_arg = " --close" if close_existing else ""
    strict_arg = " --strict" if strict else ""
    relaunch_arg = " --relaunch" if relaunch else ""
    restore_command = (
        f'uv run --no-sync desktop-manager workspace restore --config "{config_path}"'
        f"{close_arg}{strict_arg}{relaunch_arg}"
    )
    return (
        f'@echo off\nsetlocal\nset "LOG_DIR={log_dir}"\n'
        'if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"\n'
        f'echo [%date% %time%] Startup restore begin >> "{bootstrap_log}"\n'
        f'cd /d "{repo_root}"\n'
        f'echo [%date% %time%] Startup restore invoking: {restore_command} >> "{bootstrap_log}"\n'
        f'{restore_command} >> "{bootstrap_log}" 2>&1\n'
        f'echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "{bootstrap_log}"\n'
        "endlocal\n"
    )


def launch_entry(entry: LaunchEntry, substitutions: dict[str, str]) -> None:
    if entry.type == "terminal":
        command = build_terminal_command(entry, substitutions)
        subprocess.Popen(command, creationflags=_console_creation_flags())
        return

    if entry.type == "app":
        path = substitute_placeholders(entry.path, substitutions)
        if not path:
            raise ValueError(f"Launch entry `{entry.name}` is missing a path.")
        expanded_path = resolve_versioned_path(path)
        _validate_launch_path_exists(expanded_path, entry_name=entry.name, field_name="path")
        resolved_args = [arg for arg in (substitute_placeholders(item, substitutions) for item in entry.args) if arg]
        for arg in resolved_args:
            local_path_arg = _extract_local_path_arg(arg)
            if local_path_arg is not None:
                _validate_launch_path_exists(local_path_arg, entry_name=entry.name, field_name="arg")
        subprocess.Popen(
            [expanded_path, *resolved_args],
            creationflags=_detached_creation_flags(),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        return

    command = substitute_placeholders(entry.command, substitutions)
    if not command:
        raise ValueError(f"Launch entry `{entry.name}` is missing a command.")
    cwd = substitute_placeholders(entry.cwd, substitutions)
    if cwd:
        _validate_launch_path_exists(cwd, entry_name=entry.name, field_name="cwd")
    subprocess.Popen(
        ["cmd.exe", "/c", command],
        cwd=cwd,
        creationflags=_detached_creation_flags(),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )


def build_terminal_command(entry: LaunchEntry, substitutions: dict[str, str]) -> list[str]:
    cwd = substitute_placeholders(entry.cwd, substitutions)
    command = substitute_placeholders(entry.command, substitutions)
    if not cwd or not command:
        raise ValueError(f"Terminal entry `{entry.name}` must define both cwd and command.")
    _validate_launch_path_exists(cwd, entry_name=entry.name, field_name="cwd")

    if entry.shell == "wt-pwsh":
        wt_executable = find_windows_terminal_executable()
        title_arg = ["--title", entry.window_title] if entry.window_title else []
        return [
            wt_executable,
            "-w",
            "new",
            "new-tab",
            *title_arg,
            "--startingDirectory",
            cwd,
            "pwsh.exe",
            "-NoLogo",
            "-NoExit",
            "-EncodedCommand",
            _powershell_encoded_command(command),
        ]

    if entry.shell in {"powershell", "pwsh"}:
        shell_executable = "pwsh.exe" if entry.shell == "pwsh" else "powershell.exe"
        title_prefix = f'$Host.UI.RawUI.WindowTitle = "{entry.window_title}"; ' if entry.window_title else ""
        return [
            shell_executable,
            "-NoExit",
            "-Command",
            f'{title_prefix}Set-Location -LiteralPath "{cwd}"; {command}',
        ]

    title_prefix = f"title {entry.window_title} && " if entry.window_title else ""
    return ["cmd.exe", "/k", f'{title_prefix}cd /d "{cwd}" && {command}']


def find_windows_terminal_executable() -> str:
    candidate_paths = [
        Path.home() / "AppData" / "Local" / "Microsoft" / "WindowsApps" / "wt.exe",
        Path(r"C:\Users\ryan.kelly\AppData\Local\Microsoft\WindowsApps\wt.exe"),
    ]
    for candidate in candidate_paths:
        if candidate.exists():
            return str(candidate)
    return "wt.exe"


def resolve_versioned_path(path: str) -> str:
    """Resolve an executable path that may contain a version-stamped directory.

    Also supports bare executable names like ``claude.exe`` by querying
    ``where.exe`` on Windows so plan entries can rely on PATH/App Execution
    Aliases instead of a constantly changing install directory.

    Detects patterns like ``WindowsApps/MSTeams_<version>_x64__<hash>/ms-teams.exe``
    or ``slack/app-<version>/slack.exe`` where the version segment changes on updates.
    When the exact path does not exist, these strategies are tried:

    1. For bare executable names, query ``where.exe``.
    2. For paths under ``C:\\Program Files\\WindowsApps`` (permission-protected),
       uses ``Get-AppxPackage`` to resolve the current install location.
    3. For all other paths, the parent directory is globbed for siblings that match
       the executable name, and the most recently modified candidate is returned.

    Returns the original path unchanged if it already exists or no candidate is found.
    """
    expanded = Path(os.path.expandvars(path))
    if expanded.exists():
        return str(expanded)

    if _is_bare_executable_name(path):
        resolved_on_path = _resolve_executable_on_path(path)
        if resolved_on_path is not None:
            return resolved_on_path

    # Strategy 1: WindowsApps MSIX packages -- use Get-AppxPackage
    windows_apps_prefix = Path(r"C:\Program Files\WindowsApps")
    try:
        if expanded.is_relative_to(windows_apps_prefix):
            resolved = _resolve_appx_path(expanded)
            if resolved is not None:
                return resolved
    except (ValueError, TypeError):
        pass

    # Strategy 2: glob for versioned directories in user-accessible locations
    exe_name = expanded.name
    search_root = expanded.parent
    depth = 0
    while not search_root.exists() and search_root != search_root.parent:
        search_root = search_root.parent
        depth += 1

    if not search_root.exists() or depth == 0:
        return path  # Nothing useful to glob -- return original for a clear error later

    # Build a glob pattern: one '*' per missing directory level, then the exe name
    glob_pattern = "/".join(["*"] * depth + [exe_name])
    try:
        candidates = sorted(search_root.glob(glob_pattern), key=lambda p: p.stat().st_mtime, reverse=True)
    except PermissionError:
        return path
    if candidates:
        return str(candidates[0])

    return path  # No match -- return original so the caller gets a clear FileNotFoundError


def _is_bare_executable_name(path: str) -> bool:
    candidate = Path(os.path.expandvars(path)).expanduser()
    return len(candidate.parts) == 1 and candidate.drive == ""


def _resolve_executable_on_path(path: str) -> str | None:
    if os.name != "nt":
        return None

    try:
        result = subprocess.run(
            ["where.exe", path],
            capture_output=True,
            text=True,
            timeout=5,
            check=False,
        )
    except (subprocess.TimeoutExpired, FileNotFoundError, OSError):
        return None

    if result.returncode != 0:
        return None

    for line in result.stdout.splitlines():
        candidate = line.strip()
        if candidate and Path(candidate).exists():
            return candidate

    return None


def _resolve_appx_path(expanded: Path) -> str | None:
    """Resolve a WindowsApps path using Get-AppxPackage.

    Given a path like ``C:\\Program Files\\WindowsApps\\MSTeams_<version>_x64__<hash>\\ms-teams.exe``,
    extracts the package family name prefix (e.g. ``MSTeams``) and queries PowerShell
    for the current install location.
    """
    windows_apps_prefix = Path(r"C:\Program Files\WindowsApps")
    try:
        relative = expanded.relative_to(windows_apps_prefix)
    except ValueError:
        return None

    parts = relative.parts
    if len(parts) < 2:  # noqa: PLR2004
        return None

    # The versioned directory name is the first part, e.g. "MSTeams_26032.208.4399.5_x64__8wekyb3d8bbwe"
    versioned_dir = parts[0]
    exe_subpath = Path(*parts[1:])

    # Extract the package name prefix (everything before the first underscore)
    package_prefix = versioned_dir.split("_")[0] if "_" in versioned_dir else versioned_dir

    try:
        result = subprocess.run(
            [
                "powershell",
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                f"(Get-AppxPackage *{package_prefix}*).InstallLocation",
            ],
            capture_output=True,
            text=True,
            timeout=10,
        )
        install_location = result.stdout.strip()
        if install_location:
            resolved = Path(install_location) / exe_subpath
            if resolved.exists():
                return str(resolved)
    except (subprocess.TimeoutExpired, FileNotFoundError, OSError):
        pass

    return None


def _powershell_encoded_command(command: str) -> str:
    encoded_bytes = command.encode("utf-16le")
    return base64.b64encode(encoded_bytes).decode("ascii")


def _detached_creation_flags() -> int:
    detached = getattr(subprocess, "DETACHED_PROCESS", 0)
    new_group = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    return detached | new_group


def _console_creation_flags() -> int:
    new_group = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    new_console = getattr(subprocess, "CREATE_NEW_CONSOLE", 0)
    return new_group | new_console


def _validate_launch_path_exists(path_value: str, *, entry_name: str, field_name: str) -> None:
    expanded = Path(os.path.expandvars(path_value)).expanduser()
    if expanded.exists():
        return
    raise ValueError(f"Launch entry `{entry_name}` resolved {field_name} does not exist: {path_value}")


def _extract_local_path_arg(arg: str) -> str | None:
    cleaned = arg.strip().strip('"')
    if not cleaned:
        return None
    lowered = cleaned.lower()
    if lowered.startswith(("http://", "https://", "--", "-")):
        return None
    if len(cleaned) >= 3 and cleaned[1] == ":" and cleaned[2] in {"\\", "/"}:
        return cleaned
    if cleaned.startswith(("./", "../", "/", "~/")):
        return cleaned
    return None
