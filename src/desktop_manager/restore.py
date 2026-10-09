# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import base64
import contextlib
import contextvars
import json
import os
import re
import shlex
import subprocess
import sys
import tempfile
import threading
import time
import types
import uuid
from collections.abc import Callable, Generator, Mapping
from dataclasses import dataclass, field
from pathlib import Path
from typing import Protocol

from desktop_manager.models import (
    DesktopPlan,
    LaunchEntry,
    LiveWindow,
    PlacementSpec,
    RestoreRunLogger,
    WindowSnapshot,
    WorkspacePlan,
)
from desktop_manager.placement import (
    normalized_placement_rect,
    placement_rect_for,
    rect_similarity,
)
from desktop_manager.plan import (
    LOG_DIR_ENV,
    build_launch_entries_for_desktop,
    substitute_placeholders,
    workspace_logs_dir,
)
from shared_utilities import tracing


@dataclass(frozen=True, slots=True)
class TerminalCommandInitializer:
    command_names: tuple[str, ...]
    lock_path: Path
    resolve_update_command: Callable[[], list[str] | None]


_TERMINAL_COMMAND_INIT_RESULTS: dict[str, bool] = {}
_TERMINAL_COMMAND_INIT_THREADS: dict[str, threading.Thread] = {}
_TERMINAL_COMMAND_INIT_STATE_LOCK = threading.Lock()
# Upper bound on how long a terminal launch will wait for its background upgrade
# to finish. Slightly above the upgrade subprocess timeout (120s) so a normal
# completion always wins the race; if the upgrade overruns this, the terminal
# launches against the current version rather than stalling logon.
_TERMINAL_COMMAND_UPGRADE_WAIT_SECONDS = 180.0
_OPENCODE_INIT_LOCK_PATH = Path(tempfile.gettempdir()) / "desktop-manager-opencode-init.lock"
_CLAUDE_INIT_LOCK_PATH = Path(tempfile.gettempdir()) / "desktop-manager-claude-init.lock"
_COPILOT_INIT_LOCK_PATH = Path(tempfile.gettempdir()) / "desktop-manager-copilot-init.lock"
_APPX_MIN_PATH_PARTS = 2


def _logger_callback(logger: RestoreRunLogger | None) -> Callable[[str], None] | None:
    if logger is None:
        return None

    def _callback(message: str) -> None:
        logger.log(message)

    return _callback


@dataclass(frozen=True, slots=True)
class MissingPathGroup:
    """Launch entries on one desktop that failed with the same missing-path error."""

    desktop_index: int
    entries: list[LaunchEntry]


@dataclass(frozen=True, slots=True)
class FirstPassResult:
    actions: list[str]
    reusable_windows: list[LiveWindow]
    pending_second_pass_entries: list[LaunchEntry]


@dataclass(frozen=True, slots=True)
class EntryLocation:
    """A launch entry together with the desktop (and its 1-based index) it lives on."""

    desktop_index: int
    desktop: DesktopPlan
    entry: LaunchEntry


@dataclass(frozen=True, slots=True)
class MissingPathFallback:
    entry: LaunchEntry
    note_path: Path


@dataclass(frozen=True, slots=True)
class ReuseClaim:
    """The live window claimed for an entry (if any) and the windows still unclaimed."""

    window: LiveWindow | None
    remaining: list[LiveWindow]


@dataclass(frozen=True, slots=True)
class WindowMove:
    moved_to_desktop: bool
    moved_to_placement: bool


@dataclass(slots=True)
class RestoreFailureFallbacks:
    missing_path_entries: dict[str, MissingPathGroup] = field(default_factory=dict)

    def record_missing_path(self, desktop_index: int, entry: LaunchEntry, message: str) -> None:
        normalized_message = normalize_missing_path_error_message(message)
        group = self.missing_path_entries.setdefault(normalized_message, MissingPathGroup(desktop_index, []))
        if group.desktop_index != desktop_index:
            return
        if any(existing.name == entry.name for existing in group.entries):
            return
        group.entries.append(entry)

    def has_missing_paths(self) -> bool:
        return bool(self.missing_path_entries)


def capture_workspace_plan(desktop_count: int | None = None, workspace: Path | None = None) -> WorkspacePlan:
    from desktop_manager.win32 import ensure_windows
    from desktop_manager.win32.desktops import get_virtual_desktop_count

    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = _captured_desktop_plans_from_inventory(resolved_count, workspace)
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
    from desktop_manager.win32 import ensure_windows
    from desktop_manager.win32.desktops import get_virtual_desktop_count

    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = _desktop_statuses_from_inventory(range(1, resolved_count + 1))
    return WorkspacePlan(desktops=desktops)


def current_workspace_status_for_desktop_indexes(desktop_indexes: list[int]) -> WorkspacePlan:
    from desktop_manager.win32 import ensure_windows

    ensure_windows()
    if not desktop_indexes:
        return WorkspacePlan(desktops=[])

    unique_indexes = sorted(set(desktop_indexes))
    if any(desktop_number < 1 for desktop_number in unique_indexes):
        raise ValueError("Desktop indexes must be at least 1.")

    captured_by_index = {
        desktop_number: desktop
        for desktop_number, desktop in zip(
            unique_indexes, _desktop_statuses_from_inventory(unique_indexes), strict=True
        )
    }
    return WorkspacePlan(desktops=[captured_by_index[index] for index in desktop_indexes])


def _desktop_statuses_from_inventory(desktop_indexes: list[int] | range) -> list[DesktopPlan]:
    windows_by_desktop = _inventory_windows_by_desktop()
    return [
        DesktopPlan(
            name=f"Desktop {desktop_number}",
            captured_windows=windows_by_desktop.get(desktop_number, []),
        )
        for desktop_number in desktop_indexes
    ]


def _captured_desktop_plans_from_inventory(desktop_count: int, workspace: Path | None) -> list[DesktopPlan]:
    windows_by_desktop = _inventory_windows_by_desktop()
    desktops: list[DesktopPlan] = []
    for desktop_number in range(1, desktop_count + 1):
        windows = windows_by_desktop.get(desktop_number, [])
        desktops.append(
            DesktopPlan(
                name=f"Desktop {desktop_number}",
                launch=build_launch_entries_for_desktop(windows, desktop_number, workspace),
                captured_windows=windows,
            )
        )
    return desktops


def _inventory_windows_by_desktop() -> dict[int, list[WindowSnapshot]]:
    from desktop_manager.win32.inventory import inventory_reusable_windows

    windows_by_desktop: dict[int, list[WindowSnapshot]] = {}
    for window in inventory_reusable_windows():
        if window.desktop_number is None or window.desktop_number < 1:
            continue
        windows_by_desktop.setdefault(window.desktop_number, []).append(
            WindowSnapshot(
                title=window.title,
                pid=window.pid,
                process_name=window.process_name,
                exe_path=window.exe_path,
                class_name=window.class_name,
                screen_number=window.screen_number,
                inferred_placement=window.inferred_placement,
                bounds=window.bounds,
            )
        )

    for windows in windows_by_desktop.values():
        windows.sort(key=lambda snapshot: ((snapshot.process_name or "").lower(), snapshot.title.lower()))
    return windows_by_desktop


def collect_desktop_plans(
    desktop_count: int,
    build_desktop: Callable[[int], DesktopPlan],
    *,
    settle_seconds: float = 0.35,
) -> list[DesktopPlan]:
    from desktop_manager.win32 import ensure_windows
    from desktop_manager.win32.desktops import (
        ensure_current_desktop_number,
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
    from desktop_manager.win32.inventory import list_current_desktop_windows

    windows = list_current_desktop_windows()
    return DesktopPlan(
        name=desktop_name or f"Desktop {desktop_number}",
        launch=build_launch_entries_for_desktop(windows, desktop_number, workspace),
        captured_windows=windows,
    )


def current_desktop_status(*, desktop_name: str | None = None) -> DesktopPlan:
    from desktop_manager.win32.inventory import list_current_desktop_windows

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
    from desktop_manager.commands.workspace_commands import RestoreCompatibilityCommands
    from desktop_manager.handlers.restore_handler import restore_workspace_with_options as run_restore_handler

    return run_restore_handler(
        plan,
        dry_run=dry_run,
        close_existing=close_existing,
        diff_existing=diff_existing,
        logger=logger,
        target_desktop=target_desktop,
        commands=RestoreCompatibilityCommands(),
    )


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
    plan: WorkspacePlan | None = None,
    current_desktop: DesktopPlan | None = None,
    fallback_state: RestoreFailureFallbacks | None = None,
) -> FirstPassResult:
    from desktop_manager.win32.desktops import ensure_current_desktop_number
    from desktop_manager.win32.entry_windows import apply_window_placement
    from desktop_manager.win32.inventory import close_current_desktop_windows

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
        if entry.disabled:
            continue
        if logger is not None and not dry_run:
            confirmed = ensure_current_desktop_number(desktop_index, settle_seconds=0.1)
            entry_status = "confirmed" if confirmed else "best-effort only"
            logger.log(f"Desktop {desktop_index} pre-entry check for {entry.name}: {entry_status}")
        action = describe_launch(entry, substitutions)
        reusable_window = None
        if diff_existing and not close_existing:
            from desktop_manager.visualization import competing_sibling_titles

            claim = claim_reusable_window(
                entry,
                reusable_windows,
                substitutions,
                target_desktop_number=desktop_index,
                competing_titles=competing_sibling_titles(desktop.launch, entry),
            )
            reusable_window, reusable_windows = claim.window, claim.remaining

        if reusable_window is not None:
            reuse_note = f"reuse window `{entry.name}`"
            if reusable_window.desktop_number is not None:
                reuse_note += f" from desktop {reusable_window.desktop_number}"
            actions.append(f"  - {reuse_note}")
            if logger is not None:
                logger.log(
                    f"Reusing window {reusable_window.hwnd} for {entry.name} "
                    f"pid={reusable_window.pid or '?'} title={reusable_window.title!r} "
                    f"process={reusable_window.process_name!r} "
                    f"desktop={reusable_window.desktop_number}"
                )
            if not dry_run:
                try:
                    move = move_existing_window_to_entry(reusable_window, desktop_index, entry)
                    if logger is not None and move.moved_to_desktop:
                        logger.log(
                            f"Moved reused window {reusable_window.hwnd} for {entry.name} "
                            f"from desktop {reusable_window.desktop_number or '?'} to {desktop_index}"
                        )
                    if logger is not None and move.moved_to_placement and entry.placement is not None:
                        logger.log(
                            f"Repositioned reused window {reusable_window.hwnd} for {entry.name} "
                            f"to {entry.placement.to_dict()}"
                        )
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
            existing_process_handles: set[int] = set()
            launch_token: str | None = (
                _new_terminal_restore_token(entry) if _should_force_terminal_relaunch(entry) else None
            )
            if entry.window_process_name:
                from desktop_manager.win32.inventory import collect_windows_matching_process

                existing_process_handles = set(
                    collect_windows_matching_process(entry.window_process_name.casefold(), current_desktop_only=False)
                )
                if logger is not None and existing_process_handles:
                    logger.log(
                        f"Snapshot existing process windows for {entry.name}: {sorted(existing_process_handles)}"
                    )
            try:
                launch_entry(entry, substitutions, restore_token=launch_token)
                if logger is not None and launch_token is not None:
                    logger.log(f"Launched {entry.name} with restore token {launch_token}")
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED {entry.name}: {err}")
                actions.append(f"  - FAILED {entry.name}: {err}")
                if fallback_state is not None and _is_missing_path_error(err):
                    fallback_state.record_missing_path(desktop_index, entry, str(err))
                continue
            try:
                ready_hwnd = _wait_for_launched_entry_ready(
                    entry,
                    desktop_index=desktop_index,
                    logger=logger,
                    excluded_hwnds=existing_process_handles,
                )
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED readiness {entry.name}: {err}")
                actions.append(f"  - FAILED readiness {entry.name}: {err}")
                continue
            if entry.placement:
                try:
                    placement_started_at = time.monotonic()
                    moved_to_desktop = apply_window_placement(
                        entry,
                        entry_window_wait_timeout_seconds(entry),
                        hwnd=ready_hwnd,
                        target_desktop_number=desktop_index,
                        excluded_hwnds=existing_process_handles,
                        diagnostic_callback=_logger_callback(logger),
                    ).moved_to_target_desktop
                    if logger is not None and moved_to_desktop:
                        logger.log(
                            f"Moved launched window for {entry.name} onto desktop {desktop_index} before placement"
                        )
                    if logger is not None:
                        logger.log(
                            f"Applied placement {entry.placement.to_dict()} to {entry.name} "
                            f"after {time.monotonic() - placement_started_at:.2f}s"
                        )
                    _log_post_entry_desktop_state(entry, desktop, logger=logger, plan=plan)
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

    return FirstPassResult(actions, reusable_windows, pending_second_pass_entries)


def find_launch_entry(plan: WorkspacePlan, desktop_name: str, entry_name: str) -> EntryLocation:
    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop.name != desktop_name:
            continue
        for entry in desktop.launch:
            if entry.name == entry_name:
                return EntryLocation(desktop_index, desktop, entry)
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
    from desktop_manager.win32.desktops import ensure_current_desktop_number
    from desktop_manager.win32.entry_windows import apply_window_placement

    location = find_launch_entry(plan, desktop_name, entry_name)
    desktop_index, desktop, entry = location.desktop_index, location.desktop, location.entry
    actions = [f"Desktop {desktop_index}: {desktop.name}", f"  - {describe_launch(entry, plan.substitutions())}"]

    if logger is not None:
        logger.log(f"Single-entry launch dry_run={dry_run} desktop={desktop.name} entry={entry.name}")

    if dry_run:
        return actions

    ensure_current_desktop_number(desktop_index, settle_seconds=plan.switch_delay_ms / 1000)
    launch_token: str | None = _new_terminal_restore_token(entry) if _should_force_terminal_relaunch(entry) else None
    launch_entry(entry, plan.substitutions(), restore_token=launch_token)
    if logger is not None:
        logger.log(f"Launched single entry: {entry.name}")
        if launch_token is not None:
            logger.log(f"Launched {entry.name} with restore token {launch_token}")
    ready_hwnd = _wait_for_launched_entry_ready(entry, desktop_index=desktop_index, logger=logger)
    if entry.placement:
        placement_started_at = time.monotonic()
        moved_to_desktop = apply_window_placement(
            entry,
            hwnd=ready_hwnd,
            target_desktop_number=desktop_index,
            diagnostic_callback=_logger_callback(logger),
        ).moved_to_target_desktop
        if logger is not None and moved_to_desktop:
            logger.log(f"Moved launched window for {entry.name} onto desktop {desktop_index} before placement")
        if logger is not None:
            logger.log(
                f"Applied placement {entry.placement.to_dict()} to {entry.name} "
                f"after {time.monotonic() - placement_started_at:.2f}s"
            )
        _log_post_entry_desktop_state(entry, desktop, logger=logger, plan=plan)
    return actions


def find_launch_entries_by_name(
    plan: WorkspacePlan, name: str, *, target_desktop: str | None = None
) -> list[EntryLocation]:
    """Return every entry whose name matches (case-insensitive), with its desktop."""
    target = name.casefold()
    matches: list[EntryLocation] = []
    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if target_desktop is not None and desktop.name != target_desktop:
            continue
        for entry in desktop.launch:
            if entry.name.casefold() == target:
                matches.append(EntryLocation(desktop_index, desktop, entry))
    return matches


def restart_app_entries(
    plan: WorkspacePlan,
    name: str,
    *,
    target_desktop: str | None = None,
    graceful: bool = False,
    dry_run: bool = False,
    logger: RestoreRunLogger | None = None,
    close_wait_seconds: float = 2.0,
    exit_timeout_seconds: float = 5.0,
) -> list[str]:
    """Forcefully close every window of an app type, then re-open it in its planned placement.

    The app is identified by launch-entry name (e.g. ``Fork``). Every matching entry is
    re-launched and placed via the normal launch path so it lands in the right shape.
    """
    from desktop_manager.win32.geometry import request_close_window
    from desktop_manager.win32.inventory import (
        collect_windows_matching_process,
        process_ids_for_process_name,
        terminate_process_id,
        wait_for_process_exit,
    )

    matches = find_launch_entries_by_name(plan, name, target_desktop=target_desktop)
    if not matches:
        scope = f" on desktop `{target_desktop}`" if target_desktop is not None else ""
        raise ValueError(f"No launch entries named `{name}`{scope} found in the plan.")

    method = "graceful, then force-kill" if graceful else "force-kill"
    entry_labels = ", ".join(f"{match.desktop.name}/{match.entry.name}" for match in matches)
    actions: list[str] = [f"Restart app `{name}` ({len(matches)} entry(s): {entry_labels})"]
    if logger is not None:
        logger.log(f"Restart app {name} graceful={graceful} dry_run={dry_run} matches={entry_labels}")

    process_names: list[str] = []
    seen_processes: set[str] = set()
    for match in matches:
        process_name = match.entry.window_process_name
        if process_name and process_name.casefold() not in seen_processes:
            seen_processes.add(process_name.casefold())
            process_names.append(process_name)

    if not process_names:
        actions.append("  - WARNING: no window_process_name configured for these entries; cannot identify windows")

    if dry_run:
        for process_name in process_names:
            pids = process_ids_for_process_name(process_name.casefold(), current_desktop_only=False)
            actions.append(f"  - would close all `{process_name}` windows ({method}); {len(pids)} process(es) running")
        for match in matches:
            desktop, entry = match.desktop, match.entry
            if entry.disabled:
                actions.append(f"  - would skip disabled entry `{entry.name}` on {desktop.name}")
            else:
                actions.append(f"  - would relaunch `{entry.name}` on {desktop.name}")
        return actions

    pids_to_kill: set[int] = set()
    for process_name in process_names:
        pids_to_kill |= process_ids_for_process_name(process_name.casefold(), current_desktop_only=False)

    if graceful and process_names:
        handles: list[int] = []
        for process_name in process_names:
            handles += collect_windows_matching_process(process_name.casefold(), current_desktop_only=False)
        for hwnd in handles:
            request_close_window(hwnd)
        actions.append(f"  - requested polite close for {len(handles)} window(s)")
        if logger is not None:
            logger.log(f"Requested WM_CLOSE for {len(handles)} window(s) of {name}")
        time.sleep(close_wait_seconds)
        survivors: set[int] = set()
        for process_name in process_names:
            survivors |= process_ids_for_process_name(process_name.casefold(), current_desktop_only=False)
        pids_to_kill = survivors

    killed = 0
    for pid in pids_to_kill:
        if terminate_process_id(pid):
            killed += 1
    for pid in pids_to_kill:
        wait_for_process_exit(pid, timeout_seconds=exit_timeout_seconds)
    actions.append(f"  - closed {killed} process(es) ({method})")
    if logger is not None:
        logger.log(f"Force-killed {killed} process(es) for {name}; pids={sorted(pids_to_kill)}")
    if killed:
        time.sleep(0.5)

    for match in matches:
        desktop, entry = match.desktop, match.entry
        if entry.disabled:
            actions.append(f"  - skip disabled entry `{entry.name}` on {desktop.name}")
            continue
        relaunch_actions = launch_single_entry(plan, desktop.name, entry.name, dry_run=False, logger=logger)
        actions.extend(f"  {line}" for line in relaunch_actions)

    return actions


def _log_post_entry_desktop_state(
    entry: LaunchEntry,
    desktop: DesktopPlan,
    *,
    logger: RestoreRunLogger | None,
    plan: WorkspacePlan | None,
) -> None:
    if logger is None:
        return

    actual_desktop = current_desktop_status(desktop_name=desktop.name)
    logger.log(f"Post-entry status for {entry.name}: {len(actual_desktop.captured_windows)} visible window(s)")
    if plan is None:
        return

    from desktop_manager.visualization import render_workspace_diff

    scoped_plan = WorkspacePlan(
        version=plan.version,
        workspace=plan.workspace,
        personal_workspace=plan.personal_workspace,
        switch_delay_ms=plan.switch_delay_ms,
        desktops=[desktop],
        notes=plan.notes,
        aliases=plan.aliases,
    )
    diff = render_workspace_diff(scoped_plan, WorkspacePlan(desktops=[actual_desktop]))
    for line in diff.splitlines()[1:]:
        logger.log(f"STATE {line}")


def _launch_settle_delay_seconds(entry: LaunchEntry) -> float:
    delay_seconds = max(entry.delay_ms, 0) / 1000
    return delay_seconds


_DEFAULT_WINDOW_WAIT_TIMEOUT_SECONDS = 10.0
_DEFAULT_TITLE_TAKEOVER_TIMEOUT_SECONDS = 15.0
_DEFAULT_WINDOW_WAIT_GRACE_SECONDS = 40.0


def entry_window_wait_timeout_seconds(entry: LaunchEntry) -> float:
    if entry.window_wait_timeout_ms is not None and entry.window_wait_timeout_ms > 0:
        return entry.window_wait_timeout_ms / 1000
    return _DEFAULT_WINDOW_WAIT_TIMEOUT_SECONDS


def entry_window_wait_grace_seconds(entry: LaunchEntry) -> float:
    """Extra window-wait time granted while the entry's process is already running.

    The base timeout is sized for a warm machine. At logon the launched process
    typically exists within a second but can take far longer to paint its first
    window -- Fork took over 20s on 2026-08-05 -- and the process-name poll has no
    way to distinguish "still starting" from "failed to start". Timing out then
    makes the retry pass launch a *second* instance, which is how one Fork entry
    ended up spawning four processes while its planned slot stayed empty.

    Terminals are excluded: they are matched by restore token and title takeover,
    where a missing window means the launch really did fail.
    """
    if entry.type == "terminal":
        return 0.0
    return _DEFAULT_WINDOW_WAIT_GRACE_SECONDS


def entry_title_takeover_timeout_seconds(entry: LaunchEntry) -> float:
    """Ceiling for waiting on a terminal's UI to repaint its window title.

    The wait returns the instant the title changes, so this only bounds the
    case where the takeover never happens. Honors ``window_wait_timeout_ms`` so
    a slow tool (OpenCode's banner can take ~10s) can be given more headroom and
    a fast one can fail sooner, defaulting to the historical 15s.
    """
    if entry.window_wait_timeout_ms is not None and entry.window_wait_timeout_ms > 0:
        return entry.window_wait_timeout_ms / 1000
    return _DEFAULT_TITLE_TAKEOVER_TIMEOUT_SECONDS


def _should_poll_for_launch_readiness(entry: LaunchEntry) -> bool:
    return entry.type == "terminal" and entry.shell == "wt-pwsh"


def _should_force_terminal_relaunch(entry: LaunchEntry) -> bool:
    return _should_poll_for_launch_readiness(entry)


def _new_terminal_restore_token(entry: LaunchEntry) -> str:
    normalized_name = re.sub(r"[^a-z0-9]+", "-", entry.name.casefold()).strip("-") or "terminal"
    return f"{normalized_name}-{uuid.uuid4().hex[:8]}"


def _wait_for_launched_entry_ready(
    entry: LaunchEntry,
    *,
    desktop_index: int,
    logger: RestoreRunLogger | None,
    excluded_hwnds: set[int] | None = None,
) -> int | None:
    from desktop_manager.win32.entry_windows import wait_for_window_for_entry, wait_for_window_title_change

    if _should_poll_for_launch_readiness(entry):
        started_at = time.monotonic()
        if logger is not None:
            logger.log(
                f"Waiting for launch readiness for {entry.name} on desktop {desktop_index} "
                f"excluded_hwnds={sorted(excluded_hwnds or set())}"
            )
        hwnd = wait_for_window_for_entry(
            entry,
            timeout_seconds=10.0,
            current_desktop_only=False,
            target_desktop_number=desktop_index,
            move_to_target_desktop=False,
            excluded_hwnds=excluded_hwnds,
            allow_process_fallback_for_terminals=True,
            diagnostic_callback=_logger_callback(logger),
        ).hwnd
        if hwnd is None:
            raise RuntimeError(f"Could not detect launched window for {entry.name}")
        if logger is not None:
            logger.log(f"Detected launched window {hwnd} for {entry.name} after {time.monotonic() - started_at:.2f}s")
        if entry.window_title:
            changed_title = wait_for_window_title_change(
                hwnd,
                entry.window_title,
                timeout_seconds=entry_title_takeover_timeout_seconds(entry),
                diagnostic_callback=_logger_callback(logger),
            )
            if changed_title is None:
                raise RuntimeError(f"Timed out waiting for UI title takeover for {entry.name}")
            if logger is not None:
                logger.log(f"Confirmed UI title takeover for {entry.name}: {changed_title!r}")
        return hwnd

    delay_seconds = _launch_settle_delay_seconds(entry)
    if delay_seconds > 0:
        time.sleep(delay_seconds)
    return None


def _is_missing_path_error(err: Exception) -> bool:
    message = str(err)
    return "resolved path does not exist" in message and "Launch entry `" in message


_MISSING_PATH_ERROR_PATTERN = re.compile(
    r"^Launch entry `(?P<entry>.+?)` resolved (?P<field>path|cwd|arg) does not exist: (?P<value>.+)$"
)


def normalize_missing_path_error_message(message: str) -> str:
    match = _MISSING_PATH_ERROR_PATTERN.match(message)
    if match is None:
        return message
    field_name = match.group("field")
    path_value = match.group("value")
    return f"Launch target resolved {field_name} does not exist: {path_value}"


def _sanitize_notepad_stem(value: str) -> str:
    return "".join(ch if ch.isalnum() or ch in {"-", "_"} else "-" for ch in value).strip("-") or "workspace-error"


def _build_missing_path_note(error_message: str, entries: list[LaunchEntry]) -> str:
    lines = [
        "Workspace restore fallback",
        "",
        error_message,
        "",
        "Affected windows:",
    ]
    lines.extend(f"- {entry.name}" for entry in entries)
    return "\n".join(lines) + "\n"


def create_missing_path_fallback_entry(error_message: str, entries: list[LaunchEntry]) -> MissingPathFallback:
    primary_entry = entries[0]
    note_dir = Path(tempfile.gettempdir()) / "workspace-manager"
    note_dir.mkdir(parents=True, exist_ok=True)
    note_path = note_dir / f"{_sanitize_notepad_stem(primary_entry.name)}-missing-app.txt"
    note_path.write_text(_build_missing_path_note(error_message, entries), encoding="utf-8")
    fallback_entry = LaunchEntry(
        name=f"Restore Error - {primary_entry.name}",
        type="app",
        path="notepad.exe",
        args=[str(note_path)],
        delay_ms=300,
        placement=primary_entry.placement,
        window_title=note_path.name,
        window_process_name="notepad.exe",
        summary=f"Fallback for missing app: {primary_entry.name}",
    )
    return MissingPathFallback(fallback_entry, note_path)


def _notepad_path() -> str:
    return str(Path(os.environ.get("SYSTEMROOT") or r"C:\Windows") / "System32" / "notepad.exe")


def open_monitor_shortfall_note(required: int, live: int) -> Path:
    """Write and open a Notepad note explaining a skipped restore, then return its path.

    Mirrors the missing-app fallback convention (a visible Notepad note instead of a
    crash) so a cold-boot monitor shortfall degrades gracefully rather than raising.
    """
    note_dir = Path(tempfile.gettempdir()) / "workspace-manager"
    note_dir.mkdir(parents=True, exist_ok=True)
    note_path = note_dir / "workspace-restore-skipped.txt"
    body = "\n".join(
        [
            "Workspace restore skipped",
            "",
            f"Plan needs {required} screens; only {live} detected.",
            "",
            "Reconnect displays (or wait for them to wake) and re-run:",
            "  desktop-manager workspace restore",
        ]
    )
    note_path.write_text(body + "\n", encoding="utf-8")
    with contextlib.suppress(OSError):
        subprocess.Popen([_notepad_path(), str(note_path)], creationflags=_detached_creation_flags())
    return note_path


def open_missing_path_fallbacks(
    fallback_state: RestoreFailureFallbacks,
    *,
    logger: RestoreRunLogger | None,
) -> list[str]:
    from desktop_manager.win32.desktops import ensure_current_desktop_number
    from desktop_manager.win32.entry_windows import apply_window_placement

    actions: list[str] = []
    for error_message, group in fallback_state.missing_path_entries.items():
        desktop_index, entries = group.desktop_index, group.entries
        fallback = create_missing_path_fallback_entry(error_message, entries)
        fallback_entry, note_path = fallback.entry, fallback.note_path
        actions.append(f"Fallback note `{fallback_entry.name}` -> {note_path}")
        if logger is not None:
            entry_label = "entry" if len(entries) == 1 else "entries"
            logger.log(f"Opening fallback note for {len(entries)} missing-path {entry_label}: {note_path}")
        try:
            ensure_current_desktop_number(desktop_index, settle_seconds=0.1)
            launch_entry(fallback_entry, {})
            time.sleep(max(fallback_entry.delay_ms, 0) / 1000)
            if fallback_entry.placement is not None:
                apply_window_placement(fallback_entry, target_desktop_number=desktop_index)
                if logger is not None:
                    logger.log(f"Applied placement {fallback_entry.placement.to_dict()} to {fallback_entry.name}")
        except Exception as err:
            actions.append(f"Fallback FAILED `{fallback_entry.name}`: {err}")
            if logger is not None:
                logger.log(f"Fallback FAILED {fallback_entry.name}: {err}")
    return actions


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
                    logger.log(f"FAILED second-pass placement {entry.name}: {err}")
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


STARTUP_TASK_NAME = "Workspace Restore"


def _xml_escape(value: str) -> str:
    return value.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace('"', "&quot;")


def render_startup_task_xml(
    repo_root: Path,
    runner_script_path: Path,
    *,
    user_id: str,
    delay: str = "PT5S",
    execution_time_limit: str = "PT45M",
    priority: int = 4,
) -> str:
    """Render Task Scheduler XML for a logon-triggered workspace restore.

    A logon-triggered scheduled task is used instead of a Startup-folder script
    because Windows silently skips Startup-folder items on fast-startup boots,
    lock/unlock, and RDP reconnects. A logon trigger fires reliably across those
    cases and adds a settle delay plus restart-on-failure. The task simply runs
    the generated ``workspace-startup-runner.cmd`` as the interactive user.

    ``delay`` is deliberately short. It used to be PT30S to let the shell settle,
    but a blind wait pays the full cost on every boot regardless of how quickly the
    machine is ready — on 2026-08-09 the trigger delay was the single largest slice
    of the 82s between boot and the first window being touched. The runner now polls
    ``GetShellWindow`` for the real precondition (Explorer up, so the virtual-desktop
    COM APIs work), so the trigger only needs enough delay to avoid racing the very
    start of session setup.

    ``execution_time_limit`` caps how long Task Scheduler lets the run take
    before hard-terminating it (seen as result 0xC000013A). A cold-logon
    restore that opens every window plus wait-for-success polling can take
    ~7+ min, and the 2026-08-05 run took 16m21s end to end, so the default is
    PT45M to leave headroom for a slow boot.

    ``priority`` is the Task Scheduler priority class. The scheduler default of 7
    maps to BELOW_NORMAL_PRIORITY_CLASS plus *low* memory and I/O priority, which
    during the post-logon I/O storm starved this task badly: on 2026-08-05 and
    2026-07-27 `uv run` took ~9 minutes to reach its first log line, against
    ~1.2s warm. 4 is NORMAL_PRIORITY_CLASS with normal I/O.
    """
    escaped_runner = _xml_escape(str(runner_script_path))
    escaped_repo = _xml_escape(str(repo_root))
    escaped_user = _xml_escape(user_id)
    return (
        '<?xml version="1.0" encoding="UTF-16"?>\n'
        '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">\n'
        "  <RegistrationInfo>\n"
        "    <Description>Restore the desktop workspace layout at logon.</Description>\n"
        f"    <URI>\\{STARTUP_TASK_NAME}</URI>\n"
        "  </RegistrationInfo>\n"
        "  <Triggers>\n"
        "    <LogonTrigger>\n"
        "      <Enabled>true</Enabled>\n"
        f"      <UserId>{escaped_user}</UserId>\n"
        f"      <Delay>{delay}</Delay>\n"
        "    </LogonTrigger>\n"
        "  </Triggers>\n"
        "  <Principals>\n"
        '    <Principal id="Author">\n'
        f"      <UserId>{escaped_user}</UserId>\n"
        "      <LogonType>InteractiveToken</LogonType>\n"
        "      <RunLevel>LeastPrivilege</RunLevel>\n"
        "    </Principal>\n"
        "  </Principals>\n"
        "  <Settings>\n"
        "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n"
        "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n"
        "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n"
        "    <AllowHardTerminate>true</AllowHardTerminate>\n"
        "    <StartWhenAvailable>true</StartWhenAvailable>\n"
        "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n"
        "    <AllowStartOnDemand>true</AllowStartOnDemand>\n"
        "    <Enabled>true</Enabled>\n"
        "    <Hidden>false</Hidden>\n"
        "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n"
        "    <WakeToRun>false</WakeToRun>\n"
        f"    <ExecutionTimeLimit>{execution_time_limit}</ExecutionTimeLimit>\n"
        f"    <Priority>{priority}</Priority>\n"
        "    <RestartOnFailure>\n"
        "      <Interval>PT1M</Interval>\n"
        "      <Count>3</Count>\n"
        "    </RestartOnFailure>\n"
        "  </Settings>\n"
        '  <Actions Context="Author">\n'
        "    <Exec>\n"
        "      <Command>cmd.exe</Command>\n"
        f'      <Arguments>/c "{escaped_runner}"</Arguments>\n'
        f"      <WorkingDirectory>{escaped_repo}</WorkingDirectory>\n"
        "    </Exec>\n"
        "  </Actions>\n"
        "</Task>\n"
    )


_SHELL_READY_PROBE_TIMEOUT_SECONDS = 120

# Polls GetShellWindow until Explorer owns a shell window. Written as a plain string
# (not an f-string) so the PowerShell braces need no escaping.
_SHELL_READY_PROBE = (
    "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "
    '"$sig=\'[DllImport(\\"user32.dll\\")] public static extern IntPtr GetShellWindow();\'; '
    "$u=Add-Type -MemberDefinition $sig -Name ShellProbe -Namespace Win32 -PassThru; "
    "$deadline=(Get-Date).AddSeconds(TIMEOUT); "
    "while ((Get-Date) -lt $deadline) "
    '{ if ($u::GetShellWindow() -ne [IntPtr]::Zero) { exit 0 }; Start-Sleep -Milliseconds 250 }; exit 1"'
)


def render_startup_runner_script(
    repo_root: Path,
    config_path: Path,
    *,
    close_existing: bool = False,
    strict: bool = False,
    relaunch: bool = False,
    log_dir: Path | None = None,
) -> str:
    """Render the cmd shim the logon task runs.

    Two things here exist to cut dead time out of the logon path:

    * A shell-readiness probe instead of a blind trigger delay. The restore needs
      Explorer up before the virtual-desktop COM APIs work; polling for that starts
      the run as soon as the machine is actually ready rather than at a fixed offset.
      If the probe times out the run proceeds anyway — a late restore beats none.
    * The venv entry point is called directly. ``uv run`` re-resolves the environment
      on every launch, which is pure overhead on the cold-disk logon path. ``uv run``
      stays as a fallback for a repo checkout with no ``.venv`` yet.

    The restore inherits ``LOG_DIR`` as its log directory, so a runner can keep logs
    away from the plan (an installed copy is replaced wholesale on update).
    """
    log_dir = log_dir or workspace_logs_dir(config_path)
    bootstrap_log = log_dir / "startup-bootstrap.log"
    close_arg = " --close" if close_existing else ""
    strict_arg = " --strict" if strict else ""
    relaunch_arg = " --relaunch" if relaunch else ""
    restore_args = f'workspace restore --config "{config_path}"{close_arg}{strict_arg}{relaunch_arg}'
    dm_exe = repo_root / ".venv" / "Scripts" / "desktop-manager.exe"
    uv_command = f"uv run --no-sync desktop-manager {restore_args}"
    probe = _SHELL_READY_PROBE.replace("TIMEOUT", str(_SHELL_READY_PROBE_TIMEOUT_SECONDS))
    return (
        f'@echo off\nsetlocal\nset "LOG_DIR={log_dir}"\n'
        f'set "{LOG_DIR_ENV}=%LOG_DIR%"\n'
        f'set "DM_EXE={dm_exe}"\n'
        'if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"\n'
        f'cd /d "{repo_root}"\n'
        f'echo [%date% %time%] Startup restore runner begin >> "{bootstrap_log}"\n'
        f"{probe}\n"
        "if errorlevel 1 (\n"
        f"  echo [%date% %time%] Shell readiness probe timed out after "
        f'{_SHELL_READY_PROBE_TIMEOUT_SECONDS}s; continuing anyway >> "{bootstrap_log}"\n'
        ") else (\n"
        f'  echo [%date% %time%] Explorer shell ready >> "{bootstrap_log}"\n'
        ")\n"
        'if exist "%DM_EXE%" (\n'
        f'  echo [%date% %time%] Startup restore invoking: "%DM_EXE%" {restore_args} >> "{bootstrap_log}"\n'
        f'  "%DM_EXE%" {restore_args} >> "{bootstrap_log}" 2>&1\n'
        ") else (\n"
        f'  echo [%date% %time%] %DM_EXE% missing; falling back to uv run >> "{bootstrap_log}"\n'
        f'  echo [%date% %time%] Startup restore invoking: {uv_command} >> "{bootstrap_log}"\n'
        f'  {uv_command} >> "{bootstrap_log}" 2>&1\n'
        ")\n"
        f'echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "{bootstrap_log}"\n'
        "endlocal\n"
    )


class ProcessHandle(Protocol):
    """The one thing cleanup needs from a launched process: whether it is still alive."""

    def poll(self) -> int | None: ...


@dataclass(frozen=True)
class LaunchedProcess:
    """A process ``launch_entry`` started, kept so cleanup can verify before killing."""

    pid: int
    image_name: str
    handle: ProcessHandle | None = None


# Never terminated by cleanup, whatever the PID bookkeeping says. Warp hands a new
# window to its already-running instance and the launcher exits, so a Warp PID we hold
# is exactly the case where the recorded PID and the surviving process have come apart
# — and killing the wrong one takes down the user's terminal and any Claude session in
# it. Windows Terminal behaves the same way.
PROTECTED_IMAGE_NAMES = frozenset({"warp.exe", "windowsterminal.exe", "wt.exe"})

# The cleanup helpers below only work on Windows. Reading the platform through a module
# constant is what lets a test exercise their guard logic elsewhere: monkeypatching
# ``os.name`` itself makes pathlib try to build ``WindowsPath`` objects and takes the
# whole run down with it.
IS_WINDOWS: bool = os.name == "nt"

_LAUNCH_TRACKERS: list[list[LaunchedProcess]] = []


def _record_launched_process(launched: LaunchedProcess) -> int:
    """Record a launch against every active tracker so cleanup mode can reap it."""
    for tracker in _LAUNCH_TRACKERS:
        tracker.append(launched)
    return launched.pid


def process_image_name(pid: int) -> str | None:
    """Return the current image name for ``pid``, or None if it is not running."""
    if not IS_WINDOWS:  # pragma: no cover - restore only runs on Windows
        return None
    result = tracing.run(
        ["tasklist", "/FI", f"PID eq {pid}", "/NH", "/FO", "CSV"],
        capture_output=True,
        text=True,
        check=False,
    )
    first_field = result.stdout.strip().split(",")[0].strip('"')
    return first_field or None if first_field.casefold().endswith(".exe") else None


def terminate_launched_process(launched: LaunchedProcess) -> bool:
    """Kill a process this run started, but only once it is provably still that process.

    Three guards, because ``taskkill /T /F`` on a stale PID is unrecoverable:

    * If we hold the handle and it has already exited, do nothing. A finished launcher's
      PID can be recycled by Windows onto something else entirely — including the user's
      terminal — and killing by number alone would hit whatever inherited it.
    * The image name must still match what we launched, which catches recycling even
      when no handle is available.
    * Protected images are never killed. See :data:`PROTECTED_IMAGE_NAMES`. What those
      launches leak is reaped by :func:`close_idle_terminal_shells` instead, which works
      on the shell inside each window rather than on the shared host process.

    ``/T`` is used because most entries start via a launcher that spawns the real window
    and exits, so the tree is the only way to reach what opened.
    """
    if not IS_WINDOWS:  # pragma: no cover - restore only runs on Windows
        return False
    if launched.handle is not None and launched.handle.poll() is not None:
        return False
    current_image = process_image_name(launched.pid)
    if current_image is None:
        return False
    if current_image.casefold() in PROTECTED_IMAGE_NAMES:
        return False
    if current_image.casefold() != launched.image_name.casefold():
        return False
    result = tracing.run(
        ["taskkill", "/PID", str(launched.pid), "/T", "/F"],
        capture_output=True,
        text=True,
        check=False,
    )
    return result.returncode == 0


def close_idle_terminal_shells(*, created_after: float, images: frozenset[str] | None = None) -> list[int]:
    """Close windows a single-instance terminal host leaked, by killing their shells.

    ``terminate_launched_process`` cannot help here: every window of a Warp or Windows
    Terminal instance belongs to one shared process, so there is no per-window PID to
    kill and killing the host would take down the session that started the restore.

    Each window does own its own shell process though, and a shell with no child process
    has nothing running in it. Reaping only childless shells started after
    ``created_after`` closes exactly the windows that appeared unattended on this run and
    leaves any window with work in flight — an active session included — untouched.

    Returns the PIDs actually terminated.
    """
    if not IS_WINDOWS:  # pragma: no cover - restore only runs on Windows
        return []
    from desktop_manager.processes import idle_shell_pids_under, is_idle_shell_under

    closed: list[int] = []
    for image in sorted(images if images is not None else PROTECTED_IMAGE_NAMES):
        for pid in idle_shell_pids_under(image, created_after=created_after):
            if not is_idle_shell_under(pid, image):
                continue
            result = tracing.run(
                ["taskkill", "/PID", str(pid), "/F"],
                capture_output=True,
                text=True,
                check=False,
            )
            if result.returncode == 0:
                closed.append(pid)
    return closed


@contextlib.contextmanager
def track_launched_processes(
    *, terminate: bool = True, close_leaked_terminal_windows: bool = False
) -> Generator[list[LaunchedProcess]]:
    """Cleanup mode: collect what ``launch_entry`` started and reap it on exit.

    Tests that exercise a real (non-dry-run) restore would otherwise leave a trail of
    terminals and editors behind on the developer's desktop. Wrapping the run yields the
    live launch list and, by default, terminates each process tree on the way out
    subject to the guards in :func:`terminate_launched_process`.

    A launcher that handed its window to an existing instance cannot be reaped by PID.
    Set ``close_leaked_terminal_windows`` to also close idle shells that appeared under a
    single-instance terminal host while the block was open — see
    :func:`close_idle_terminal_shells`. It is off by default because it acts on windows
    this run did not record, so it should be an explicit choice.
    """
    tracker: list[LaunchedProcess] = []
    started_at = time.time()
    _LAUNCH_TRACKERS.append(tracker)
    try:
        yield tracker
    finally:
        _LAUNCH_TRACKERS.remove(tracker)
        if terminate:
            for launched in reversed(tracker):
                with contextlib.suppress(Exception):
                    terminate_launched_process(launched)
        if close_leaked_terminal_windows:
            with contextlib.suppress(Exception):
                close_idle_terminal_shells(created_after=started_at)


# Variables a Claude Code session sets on every child process. When a restore runs
# from inside a session (an agent re-running today's restore), launched windows
# inherit them: on 2026-10-01 all four Workspace Terminals opened Claude with
# NO_COLOR=1 (monochrome) and CLAUDE_CODE_CHILD_SESSION=1 (transcripts off).
_AGENT_SESSION_ENV_NAMES = frozenset({"NO_COLOR", "CLAUDECODE", "CLAUDE_PID"})
_AGENT_SESSION_ENV_PREFIXES = ("CLAUDE_CODE_",)


def clean_launch_environment(environ: Mapping[str, str] | None = None) -> dict[str, str]:
    """Return ``environ`` (default ``os.environ``) without inherited agent-session variables.

    Launched windows should start as if from the logon task, whatever process ran the restore.
    """
    source = os.environ if environ is None else environ
    return {
        name: value
        for name, value in source.items()
        if name.upper() not in _AGENT_SESSION_ENV_NAMES and not name.upper().startswith(_AGENT_SESSION_ENV_PREFIXES)
    }


def launch_entry(entry: LaunchEntry, substitutions: dict[str, str], *, restore_token: str | None = None) -> int | None:
    """Start a launch entry and return the PID of the process that was spawned.

    The PID is propagated so callers (and ``track_launched_processes``) can close what
    a restore opened. It is the PID of the *launcher*, which for several entry types
    is not the process that ends up owning the window — see
    ``terminate_launched_process``.
    """
    with tracing.span(
        "restore.launch_entry",
        scope="desktop_manager.restore",
        **{"entry.name": entry.name, "entry.type": entry.type, "entry.restore_token": restore_token or ""},
    ) as launch_span:
        pid = _launch_entry(entry, substitutions, restore_token=restore_token)
        launch_span.set(**{"process.pid": pid or 0})
        return pid


def _launch_entry(entry: LaunchEntry, substitutions: dict[str, str], *, restore_token: str | None) -> int | None:
    if entry.type == "terminal":
        _ensure_terminal_command_initialized(entry)
        command = build_terminal_command(entry, substitutions, restore_token=restore_token)
        process = subprocess.Popen(command, creationflags=_console_creation_flags(), env=clean_launch_environment())
        return _record_launched_process(
            LaunchedProcess(pid=process.pid, image_name=Path(command[0]).name, handle=process)
        )

    if entry.type == "app":
        path = substitute_placeholders(entry.path, substitutions)
        if not path:
            raise ValueError(f"Launch entry `{entry.name}` is missing a path.")
        expanded_path = resolve_versioned_path(path)
        _validate_launch_path_exists(expanded_path, entry_name=entry.name, field_name="path")
        resolved_args = [
            os.path.expandvars(arg)
            for arg in (substitute_placeholders(item, substitutions) for item in entry.args)
            if arg
        ]
        resolved_args = [
            str(Path(arg).expanduser()) if _extract_local_path_arg(arg) is not None else arg for arg in resolved_args
        ]
        for arg in resolved_args:
            local_path_arg = _extract_local_path_arg(arg)
            if local_path_arg is not None:
                _validate_launch_path_exists(local_path_arg, entry_name=entry.name, field_name="arg")
        # Optional working directory for app launches. Some apps (e.g. Warp on
        # Windows, which ignores warp:// launch configs) open their new window in
        # the launching process's cwd, so setting this is the only way to open
        # them in a specific directory.
        app_cwd = substitute_placeholders(entry.cwd, substitutions) if entry.cwd else None
        if app_cwd:
            _validate_launch_path_exists(app_cwd, entry_name=entry.name, field_name="cwd")
        process = subprocess.Popen(
            [expanded_path, *resolved_args],
            cwd=app_cwd or None,
            env=clean_launch_environment(),
            creationflags=_detached_creation_flags(),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        return _record_launched_process(
            LaunchedProcess(pid=process.pid, image_name=Path(expanded_path).name, handle=process)
        )

    command = substitute_placeholders(entry.command, substitutions)
    if not command:
        raise ValueError(f"Launch entry `{entry.name}` is missing a command.")
    cwd = substitute_placeholders(entry.cwd, substitutions)
    if cwd:
        _validate_launch_path_exists(cwd, entry_name=entry.name, field_name="cwd")
    # Pass the whole thing as one string, not ["cmd.exe", "/c", command]. The list
    # form runs it through list2cmdline, which backslash-escapes the command's own
    # double quotes, so cmd.exe received
    #     \"C:\Program Files\Microsoft VS Code\Code.exe\"
    # and answered "is not recognized as an internal or external command". Because
    # stdout/stderr are discarded and cmd.exe still exits, the failure was silent:
    # the `VS Code Workspace` entry never opened a window and every restore reported
    # it missing. A string command line reaches CreateProcess verbatim.
    process = subprocess.Popen(
        f"cmd.exe /c {command}",
        cwd=cwd,
        env=clean_launch_environment(),
        creationflags=_detached_creation_flags(),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )
    return _record_launched_process(LaunchedProcess(pid=process.pid, image_name="cmd.exe", handle=process))


def build_terminal_command(
    entry: LaunchEntry,
    substitutions: dict[str, str],
    *,
    restore_token: str | None = None,
) -> list[str]:
    cwd = substitute_placeholders(entry.cwd, substitutions)
    command = substitute_placeholders(entry.command, substitutions)
    if not cwd or not command:
        raise ValueError(f"Terminal entry `{entry.name}` must define both cwd and command.")
    _validate_launch_path_exists(cwd, entry_name=entry.name, field_name="cwd")

    if entry.shell == "wt-pwsh" and _terminal_command_initializer_for_entry(entry) is not None:
        command = _powershell_self_updating_launch(command, _terminal_command_name(command) or command)

    if restore_token is not None:
        command = (
            f"$env:OPENCODE_RESTORE_TOKEN = {_powershell_single_quote(restore_token)}; "
            f"$env:OPENCODE_RESTORE_ENTRY = {_powershell_single_quote(entry.name)}; "
            f"{command}"
        )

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


_SELF_UPDATE_LAUNCH_ATTEMPTS = 6
_SELF_UPDATE_READY_WAIT_SECONDS = 90
_SELF_UPDATE_FAST_FAILURE_SECONDS = 20
_SELF_UPDATE_RETRY_DELAY_SECONDS = 5


def _powershell_self_updating_launch(command: str, command_name: str) -> str:
    """Wrap a self-updating CLI launch in a wait-and-retry loop.

    Tools like Claude Code update themselves in the background: an already-running
    session reinstalls the npm package, which deletes and rewrites the ``.exe`` the
    shim points at. A terminal launched during that window gets "command not found"
    (or the shim's "cannot find the path") and drops to a bare prompt. The check
    has to run inside the terminal, at launch time, because the swap can start
    after desktop-manager has already handed the command to Windows Terminal.

    Readiness is naive: the command resolves, and if it resolves to an npm shim,
    the ``.exe`` the shim invokes exists. A launch that fails within
    ``_SELF_UPDATE_FAST_FAILURE_SECONDS`` is treated as a mid-update failure and
    retried; a longer-lived session ending (the user quitting) is not.
    """
    return (
        f"$dmName = {_powershell_single_quote(command_name)}; "
        "function Test-DmReady { "
        "$c = Get-Command $dmName -CommandType Application,ExternalScript -ErrorAction SilentlyContinue "
        "| Select-Object -First 1; "
        "if (-not $c) { return $false }; "
        "if ($c.Source -match '\\.(cmd|ps1)$') { "
        "$m = [regex]::Match((Get-Content -Raw -LiteralPath $c.Source), "
        "'(?:%dp0%|\\$basedir)[\\\\/]([^\"]+?\\.exe)'); "
        "if ($m.Success) { return Test-Path -LiteralPath (Join-Path (Split-Path $c.Source) $m.Groups[1].Value) } }; "
        "return $true }; "
        f"for ($dmAttempt = 1; $dmAttempt -le {_SELF_UPDATE_LAUNCH_ATTEMPTS}; $dmAttempt++) {{ "
        f"$dmDeadline = (Get-Date).AddSeconds({_SELF_UPDATE_READY_WAIT_SECONDS}); "
        "$dmWaited = $false; "
        "while (-not (Test-DmReady) -and (Get-Date) -lt $dmDeadline) { "
        "if (-not $dmWaited) { Write-Host \"desktop-manager: '$dmName' is missing (likely mid-update); waiting...\" "
        "-ForegroundColor Yellow; $dmWaited = $true }; "
        "Start-Sleep -Seconds 2 }; "
        "$dmStarted = Get-Date; $global:LASTEXITCODE = 0; "
        f"& {{ {command} }}; "
        "$dmOk = $? -and ($LASTEXITCODE -eq 0); "
        f"if ($dmOk -or ((Get-Date) - $dmStarted).TotalSeconds -ge {_SELF_UPDATE_FAST_FAILURE_SECONDS}) {{ break }}; "
        f"if ($dmAttempt -lt {_SELF_UPDATE_LAUNCH_ATTEMPTS}) {{ "
        f"Write-Host \"desktop-manager: '$dmName' failed to start (attempt $dmAttempt/{_SELF_UPDATE_LAUNCH_ATTEMPTS}); "
        f'retrying in {_SELF_UPDATE_RETRY_DELAY_SECONDS}s - Ctrl+C to stop" -ForegroundColor Yellow; '
        f"Start-Sleep -Seconds {_SELF_UPDATE_RETRY_DELAY_SECONDS} }} }}"
    )


def find_windows_terminal_executable() -> str:
    candidate_paths = [
        Path.home() / "AppData" / "Local" / "Microsoft" / "WindowsApps" / "wt.exe",
        Path(r"C:\Users\ryan.kelly\AppData\Local\Microsoft\WindowsApps\wt.exe"),
    ]
    for candidate in candidate_paths:
        if candidate.exists():
            return str(candidate)
    return "wt.exe"


def start_terminal_command_upgrades_for_plan(plan: WorkspacePlan) -> None:
    """Kick off CLI self-updates for the plan's terminals in the background.

    Each tool's ``upgrade``/``update`` command is slow (``winget upgrade`` for
    Claude Code alone can take ~40s) and previously ran synchronously right
    before the matching terminal launched, serialising ~50s onto the logon
    critical path. Starting them all in parallel up front means that by the time
    each terminal is launched its upgrade is usually already finished, so the
    pre-launch wait is cheap or free. The launch path still waits (see
    :func:`_ensure_terminal_command_initialized`) so a terminal never starts
    against a half-updated binary.
    """
    seen: set[str] = set()
    for desktop in plan.desktops:
        for entry in desktop.launch:
            if entry.disabled:
                continue
            initializer = _terminal_command_initializer_for_entry(entry)
            if initializer is None:
                continue
            command_name = initializer.command_names[0]
            if command_name in seen:
                continue
            seen.add(command_name)
            _start_terminal_command_initializer(initializer)


def _start_terminal_command_initializer(initializer: TerminalCommandInitializer) -> None:
    command_name = initializer.command_names[0]
    with _TERMINAL_COMMAND_INIT_STATE_LOCK:
        if command_name in _TERMINAL_COMMAND_INIT_RESULTS:
            return
        if command_name in _TERMINAL_COMMAND_INIT_THREADS:
            return
        thread = threading.Thread(
            target=contextvars.copy_context().run,
            args=(_ensure_terminal_command_initializer, initializer),
            name=f"terminal-upgrade-{command_name}",
            daemon=True,
        )
        _TERMINAL_COMMAND_INIT_THREADS[command_name] = thread
        thread.start()


def _ensure_terminal_command_initialized(entry: LaunchEntry) -> None:
    initializer = _terminal_command_initializer_for_entry(entry)
    if initializer is None:
        return
    command_name = initializer.command_names[0]

    # If the upgrade was kicked off in the background up front, wait for it now --
    # right before we launch the tool -- rather than launching a half-updated
    # binary. The wait is bounded so a hung upgrade cannot stall logon forever.
    with _TERMINAL_COMMAND_INIT_STATE_LOCK:
        upgrade_thread = _TERMINAL_COMMAND_INIT_THREADS.get(command_name)
    if upgrade_thread is not None:
        upgrade_thread.join(timeout=_TERMINAL_COMMAND_UPGRADE_WAIT_SECONDS)
        return

    _ensure_terminal_command_initializer(initializer)


def _terminal_command_initializer_for_entry(entry: LaunchEntry) -> TerminalCommandInitializer | None:
    if entry.type != "terminal":
        return None
    command_name = _terminal_command_name(entry.command)
    if command_name is None:
        return None
    for initializer in _terminal_command_initializers():
        if command_name in initializer.command_names:
            return initializer
    return None


def _terminal_command_initializers() -> tuple[TerminalCommandInitializer, ...]:
    return (
        TerminalCommandInitializer(
            command_names=("opencode",),
            lock_path=_OPENCODE_INIT_LOCK_PATH,
            resolve_update_command=_resolve_opencode_update_command,
        ),
        TerminalCommandInitializer(
            command_names=("claude", "claude.exe"),
            lock_path=_CLAUDE_INIT_LOCK_PATH,
            resolve_update_command=_resolve_claude_update_command,
        ),
        TerminalCommandInitializer(
            command_names=("copilot", "copilot.exe"),
            lock_path=_COPILOT_INIT_LOCK_PATH,
            resolve_update_command=lambda: _resolve_path_update_command("copilot", "update"),
        ),
    )


def _terminal_command_name(command: str | None) -> str | None:
    if command is None:
        return None
    stripped = command.strip()
    if not stripped:
        return None
    try:
        parts = shlex.split(stripped, posix=False)
    except ValueError:
        parts = stripped.split(maxsplit=1)
    if not parts:
        return None
    return Path(parts[0].strip("\"'")).name.casefold()


def _ensure_terminal_command_initializer(initializer: TerminalCommandInitializer) -> None:
    command_name = initializer.command_names[0]

    if _TERMINAL_COMMAND_INIT_RESULTS.get(command_name, False):
        return

    lock_handle = None
    try:
        initializer.lock_path.parent.mkdir(parents=True, exist_ok=True)
        lock_handle = initializer.lock_path.open("a+b")
        if lock_handle.tell() == 0:
            lock_handle.write(b"0")
            lock_handle.flush()
        lock_handle.seek(0)

        msvcrt = _try_import_msvcrt()
        if msvcrt is None:
            _TERMINAL_COMMAND_INIT_RESULTS[command_name] = _run_terminal_command_initializer(initializer)
            return

        while True:
            try:
                msvcrt.locking(lock_handle.fileno(), msvcrt.LK_LOCK, 1)
                break
            except OSError:
                if _TERMINAL_COMMAND_INIT_RESULTS.get(command_name, False):
                    return
                time.sleep(0.1)

        if _TERMINAL_COMMAND_INIT_RESULTS.get(command_name, False):
            return

        _TERMINAL_COMMAND_INIT_RESULTS[command_name] = _run_terminal_command_initializer(initializer)
    finally:
        if lock_handle is not None:
            try:
                msvcrt = _try_import_msvcrt()
                if msvcrt is not None:
                    lock_handle.seek(0)
                    msvcrt.locking(lock_handle.fileno(), msvcrt.LK_UNLCK, 1)
            except OSError:
                pass
            lock_handle.close()


def _try_import_msvcrt() -> types.ModuleType | None:
    try:
        import msvcrt

        return msvcrt
    except ImportError:
        return None


def _run_terminal_command_initializer(initializer: TerminalCommandInitializer) -> bool:
    update_command = initializer.resolve_update_command()
    if update_command is None:
        return False

    try:
        result = tracing.run(
            update_command,
            check=False,
            capture_output=True,
            text=True,
            timeout=120,
            env=_terminal_command_init_environment(),
        )
    except (OSError, subprocess.SubprocessError):
        return False
    return result.returncode == 0


def _resolve_opencode_update_command() -> list[str] | None:
    baseline_binary = _resolve_opencode_baseline_binary()
    if baseline_binary is None:
        executable = _resolve_executable_on_path("opencode.cmd") or _resolve_executable_on_path("opencode")
        if executable is None:
            return None
        return [executable, "upgrade"]
    return [baseline_binary, "upgrade"]


def _resolve_opencode_baseline_binary() -> str | None:
    opencode_cmd = _resolve_executable_on_path("opencode.cmd")
    if opencode_cmd is None:
        opencode_cmd = _resolve_executable_on_path("opencode")
    if opencode_cmd is None:
        return None

    install_dir = Path(opencode_cmd).resolve().parent
    baseline_binary = (
        install_dir
        / "node_modules"
        / "opencode-ai"
        / "node_modules"
        / "opencode-windows-x64-baseline"
        / "bin"
        / "opencode.exe"
    )
    if baseline_binary.exists():
        return str(baseline_binary)
    return None


def _resolve_claude_update_command() -> list[str] | None:
    """Run Claude Code's own updater, mirroring how OpenCode upgrades itself.

    Claude Code is installed from npm (the winget manifest tracks the stable
    channel and lags the updater). Updating up front, before any terminal starts,
    means the sessions' built-in auto-updater has nothing left to do, so it does
    not reinstall the package underneath terminals that are still launching.
    ``where.exe claude`` lists the extensionless npm shell shim first, which
    Windows cannot execute, so resolve the real binary behind ``claude.cmd``.
    """
    claude_cmd = _resolve_executable_on_path("claude.cmd")
    if claude_cmd is not None:
        npm_binary = (
            Path(claude_cmd).resolve().parent / "node_modules" / "@anthropic-ai" / "claude-code" / "bin" / "claude.exe"
        )
        if npm_binary.exists():
            return [str(npm_binary), "update"]
    return _resolve_path_update_command("claude.exe", "update")


def _resolve_path_update_command(command_name: str, update_subcommand: str) -> list[str] | None:
    executable = _resolve_executable_on_path(command_name)
    if executable is None and not command_name.endswith(".exe"):
        executable = _resolve_executable_on_path(f"{command_name}.exe")
    if executable is None:
        return None
    return [executable, update_subcommand]


def _terminal_command_init_environment() -> dict[str, str]:
    return dict(os.environ)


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
    if sys.platform != "win32":
        return None

    try:
        result = tracing.run(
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


def _appx_cache_path() -> Path:
    appdata = os.environ.get("APPDATA")
    base = Path(appdata) if appdata else Path.home() / ".config"
    return base / "workspace-manager" / "appx-resolve-cache.json"


def _read_appx_cache(package_prefix: str) -> str | None:
    """Return a previously resolved, still-existing install path for ``package_prefix``."""
    try:
        cache = json.loads(_appx_cache_path().read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    cached = cache.get(package_prefix) if isinstance(cache, dict) else None
    if isinstance(cached, str) and Path(cached).exists():
        return cached
    return None


def _write_appx_cache(package_prefix: str, resolved: str) -> None:
    """Persist a resolved install path so cold-logon restores skip the slow query."""
    cache_path = _appx_cache_path()
    try:
        existing = json.loads(cache_path.read_text(encoding="utf-8"))
        if not isinstance(existing, dict):
            existing = {}
    except (OSError, ValueError):
        existing = {}
    if existing.get(package_prefix) == resolved:
        return
    existing[package_prefix] = resolved
    try:
        cache_path.parent.mkdir(parents=True, exist_ok=True)
        cache_path.write_text(json.dumps(existing, indent=2), encoding="utf-8")
    except OSError:
        pass


def _resolve_appx_path(expanded: Path) -> str | None:
    """Resolve a WindowsApps path by package-name prefix, independent of version.

    The version segment of a WindowsApps directory (e.g. the ``8.12.28.25`` in
    ``Agilebits.1Password_8.12.28.25_x64__amwd9z03whsfe``) changes on every
    auto-update, so the pinned path in a plan goes stale continually. Rather than
    tracking the version, this extracts the stable package-name prefix (e.g.
    ``Agilebits.1Password``) and resolves the *current* install location by prefix.

    ``WindowsApps`` is ACL-protected against directory listing, so a filesystem
    glob for the prefix returns nothing; ``Get-AppxPackage`` is the only reliable
    prefix lookup. That is a PowerShell subprocess and is slow at cold logon, so a
    successful result is cached to disk and reused on subsequent runs -- the query
    only re-runs once the cached path stops existing (i.e. after the next update).
    """
    windows_apps_prefix = Path(r"C:\Program Files\WindowsApps")
    try:
        relative = expanded.relative_to(windows_apps_prefix)
    except ValueError:
        return None

    parts = relative.parts
    if len(parts) < _APPX_MIN_PATH_PARTS:
        return None

    # The versioned directory name is the first part, e.g. "MSTeams_26032.208.4399.5_x64__8wekyb3d8bbwe"
    versioned_dir = parts[0]
    exe_subpath = Path(*parts[1:])

    # Extract the package name prefix (everything before the first underscore)
    package_prefix = versioned_dir.split("_")[0] if "_" in versioned_dir else versioned_dir

    cached = _read_appx_cache(package_prefix)
    if cached is not None:
        return cached

    try:
        result = tracing.run(
            [
                "powershell",
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                f"(Get-AppxPackage *{package_prefix}*).InstallLocation",
            ],
            capture_output=True,
            text=True,
            # Cold-logon restore: `powershell` startup + Get-AppxPackage enumeration
            # regularly exceeds 10s, which timed out and fell back to the stale literal
            # path (dumping a "Restore Error" note). 30s tolerates the cold-start cost so
            # version drift degrades to a slower resolve rather than a hard failure.
            timeout=30,
        )
        install_location = result.stdout.strip()
        if install_location:
            resolved = Path(install_location) / exe_subpath
            if resolved.exists():
                _write_appx_cache(package_prefix, str(resolved))
                return str(resolved)
    except (subprocess.TimeoutExpired, FileNotFoundError, OSError):
        pass

    return None


def _powershell_encoded_command(command: str) -> str:
    encoded_bytes = command.encode("utf-16le")
    return base64.b64encode(encoded_bytes).decode("ascii")


def _powershell_single_quote(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def _detached_creation_flags() -> int:
    if sys.platform != "win32":
        return 0
    return subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP


def _console_creation_flags() -> int:
    if sys.platform != "win32":
        return 0
    return subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.CREATE_NEW_CONSOLE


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
    if cleaned.startswith(("./", "../", "/", "~/", "~\\")):
        return cleaned
    return None
