from __future__ import annotations

import time
from collections.abc import Callable
from typing import TYPE_CHECKING
from collections.abc import Callable

from desktop_manager.commands.workspace_commands import WorkspaceCommands
from desktop_manager.models import DesktopPlan, LaunchEntry, RestoreRunLogger, WorkspacePlan
from desktop_manager.queries.workspace_queries import WorkspaceQueries
from desktop_manager.restore_models import PlannedDesktopExecution, PlannedEntryExecution, RestoreExecutionPlan
from desktop_manager.restore_planner import resolve_target_desktop_index

if TYPE_CHECKING:
    from desktop_manager.restore import RestoreFailureFallbacks


_MAX_DESKTOP_RESTORE_ATTEMPTS = 3


def restore_workspace_with_options(
    plan: WorkspacePlan,
    *,
    dry_run: bool = False,
    close_existing: bool = False,
    diff_existing: bool = False,
    logger: RestoreRunLogger | None = None,
    target_desktop: str | None = None,
    queries: WorkspaceQueries | None = None,
    commands: WorkspaceCommands | None = None,
) -> list[str]:
    from desktop_manager.restore import RestoreFailureFallbacks

    if not plan.desktops:
        return ["No desktops configured."]

    resolved_queries = queries or WorkspaceQueries()
    resolved_commands = commands or WorkspaceCommands()

    if logger is not None:
        desktop_label = target_desktop or "all"
        logger.log(
            f"Starting restore dry_run={dry_run} close_existing={close_existing} diff_existing={diff_existing} "
            f"desktops={desktop_label} workspace={plan.workspace}"
        )

    preserved_hwnds: set[int] = set()
    if diff_existing or close_existing:
        preserved_hwnds = resolved_queries.current_window_handles_to_preserve()
    if logger is not None and preserved_hwnds:
        logger.log(f"Preserving {len(preserved_hwnds)} invoking window(s) from reuse/close handling")

    try:
        target_desktop_index = resolve_target_desktop_index(plan, target_desktop)
    except ValueError as err:
        return [str(err)]

    planned_desktops = [
        PlannedDesktopExecution(
            desktop=desktop,
            desktop_index=desktop_index,
            close_existing=close_existing,
        )
        for desktop_index, desktop in enumerate(plan.desktops, start=1)
        if target_desktop_index is None or desktop_index == target_desktop_index
    ]

    execution_plan = RestoreExecutionPlan(
        desktops=planned_desktops,
        target_desktop=target_desktop,
        target_desktop_index=target_desktop_index,
    )

    for desktop_step in execution_plan.desktops:
        _refresh_desktop_execution_plan(
            plan,
            desktop_step,
            diff_existing=diff_existing,
            logger=logger if not dry_run else None,
            queries=resolved_queries,
            preserved_hwnds=preserved_hwnds,
        )

    actions = execution_plan.render_actions()
    if dry_run:
        return actions

    # Kick off CLI self-updates in parallel up front so their combined runtime
    # overlaps the rest of the restore instead of blocking each terminal launch.
    from desktop_manager.restore import start_terminal_command_upgrades_for_plan

    start_terminal_command_upgrades_for_plan(plan)
    if logger is not None:
        logger.log("Started terminal command upgrades in the background")

    fallback_state = RestoreFailureFallbacks()
    pending_second_pass_entries: dict[int, list[LaunchEntry]] = {}

    resolved_commands.ensure_windows()
    if logger is not None:
        logger.log("Ensured Windows environment is available")

    starting_desktop_index = resolved_queries.get_current_desktop_number()
    if logger is not None:
        logger.log(f"Captured starting desktop: {starting_desktop_index or '?'}")

    resolved_commands.ensure_desktop_count(len(plan.desktops), plan.switch_delay_ms / 1000)
    if logger is not None:
        logger.log(f"Ensured desktop count is at least {len(plan.desktops)}")

    if execution_plan.target_desktop_index is not None:
        resolved_commands.ensure_current_desktop_number(
            execution_plan.target_desktop_index,
            settle_seconds=plan.switch_delay_ms / 1000,
        )
        if logger is not None:
            logger.log(f"Navigated directly to desktop {execution_plan.target_desktop_index}")
    else:
        resolved_commands.switch_leftmost(len(plan.desktops) + 2)
        if logger is not None:
            logger.log("Switched to the leftmost desktop")
        time.sleep(plan.switch_delay_ms / 1000)
        resolved_commands.ensure_current_desktop_number(1, settle_seconds=plan.switch_delay_ms / 1000)
        if logger is not None:
            logger.log("Confirmed desktop 1 is active before restore")

    previous_desktop_index: int | None = None
    for desktop_step in execution_plan.desktops:
        _activate_desktop(
            plan,
            desktop_step,
            previous_desktop_index=previous_desktop_index,
            target_desktop_index=execution_plan.target_desktop_index,
            logger=logger,
            commands=resolved_commands,
        )
        current_desktop = resolved_queries.current_desktop_status(desktop_name=desktop_step.desktop.name)
        if logger is not None:
            logger.log(
                f"Captured desktop {desktop_step.desktop_index} status before restore: "
                f"{len(current_desktop.captured_windows)} visible window(s)"
            )
        desktop_pending = _execute_desktop_with_retries(
            plan,
            desktop_step,
            preserved_hwnds=preserved_hwnds,
            logger=logger,
            queries=resolved_queries,
            commands=resolved_commands,
            fallback_state=fallback_state,
        )
        if desktop_pending:
            pending_second_pass_entries[desktop_step.desktop_index] = desktop_pending
        previous_desktop_index = desktop_step.desktop_index

    if fallback_state.has_missing_paths():
        actions.extend(resolved_commands.open_missing_path_fallbacks(fallback_state, logger=logger))

    if pending_second_pass_entries:
        if execution_plan.target_desktop_index is not None:
            resolved_commands.ensure_current_desktop_number(
                execution_plan.target_desktop_index,
                settle_seconds=plan.switch_delay_ms / 1000,
            )
            if logger is not None:
                logger.log(f"Navigated to desktop {execution_plan.target_desktop_index} for second-pass placement")
        else:
            resolved_commands.switch_leftmost(len(plan.desktops) + 2)
            if logger is not None:
                logger.log("Returned to the leftmost desktop")
        if logger is not None:
            logger.log(
                "Second pass needed for "
                f"{sum(len(entries) for entries in pending_second_pass_entries.values())} entry(s)"
            )
        time.sleep(plan.switch_delay_ms / 1000)
        actions.extend(
            resolved_commands.apply_second_pass_placements(
                plan,
                logger=logger,
                entries_by_desktop=pending_second_pass_entries,
            )
        )
    elif logger is not None:
        logger.log("First pass fully successful; skipped second-pass placement")

    if starting_desktop_index is not None:
        returned = resolved_commands.ensure_current_desktop_number(
            starting_desktop_index,
            settle_seconds=plan.switch_delay_ms / 1000,
        )
        actions.append(f"Return to starting desktop {starting_desktop_index}")
        if logger is not None:
            logger.log(
                f"Returned to starting desktop {starting_desktop_index} "
                f"({'confirmed' if returned else 'best-effort only'})"
            )

    if logger is not None:
        logger.log("Restore finished successfully")

    return actions


def _refresh_desktop_execution_plan(
    plan: WorkspacePlan,
    desktop_step: PlannedDesktopExecution,
    *,
    diff_existing: bool,
    logger: RestoreRunLogger | None,
    queries: WorkspaceQueries,
    preserved_hwnds: set[int],
) -> None:
    from desktop_manager.restore import claim_reusable_window, describe_launch
    from desktop_manager.visualization import competing_sibling_titles

    substitutions = plan.substitutions()
    desktop_step.entry_steps = []
    desktop_step.orphan_windows = []

    if not diff_existing or desktop_step.close_existing:
        desktop_step.entry_steps = [
            PlannedEntryExecution(
                desktop=desktop_step.desktop,
                desktop_index=desktop_step.desktop_index,
                entry=entry,
                description=describe_launch(entry, substitutions),
                action_kind="launch",
            )
            for entry in desktop_step.desktop.launch
            if not entry.disabled
        ]
        return

    # Exclude the invoking window(s) — the foreground/console window of the
    # process driving the restore, which is the live Claude Code session that
    # launched it.  Without this, that session's WindowsTerminal window matches
    # a terminal entry on process name + location and gets claimed as a
    # workspace-terminal slot: it is then moved/repositioned (and closed in the
    # close path), terminating the running session.  Keeping it out of the
    # reusable inventory retains it in place.
    reusable_windows = queries.inventory_reusable_windows(excluded_hwnds=preserved_hwnds)
    desktop_windows = [
        window
        for window in reusable_windows
        if window.desktop_number == desktop_step.desktop_index or window.desktop_number is None
    ]
    if logger is not None:
        logger.log(
            f"Desktop {desktop_step.desktop_index} reusable inventory refresh collected "
            f"{len(desktop_windows)} candidate window(s)"
        )

    remaining_windows = list(desktop_windows)
    for entry in desktop_step.desktop.launch:
        if entry.disabled:
            continue
        description = describe_launch(entry, substitutions)
        reusable_window, remaining_windows = claim_reusable_window(
            entry,
            remaining_windows,
            substitutions,
            target_desktop_number=desktop_step.desktop_index,
            competing_titles=competing_sibling_titles(desktop_step.desktop.launch, entry),
        )
        desktop_step.entry_steps.append(
            PlannedEntryExecution(
                desktop=desktop_step.desktop,
                desktop_index=desktop_step.desktop_index,
                entry=entry,
                description=description,
                action_kind="reuse" if reusable_window is not None else "launch",
                reusable_window=reusable_window,
            )
        )

    desktop_step.orphan_windows = sorted(
        remaining_windows,
        key=lambda window: ((window.process_name or "").lower(), window.title.lower(), window.hwnd),
    )
    if logger is not None and desktop_step.orphan_windows:
        logger.log(
            f"Desktop {desktop_step.desktop_index} orphan open windows: "
            + ", ".join(window.title for window in desktop_step.orphan_windows)
        )


def _activate_desktop(
    plan: WorkspacePlan,
    desktop_step: PlannedDesktopExecution,
    *,
    previous_desktop_index: int | None,
    target_desktop_index: int | None,
    logger: RestoreRunLogger | None,
    commands: WorkspaceCommands,
) -> None:
    if (
        target_desktop_index is None
        and previous_desktop_index is not None
        and desktop_step.desktop_index > previous_desktop_index
    ):
        commands.move_right(desktop_step.desktop_index - previous_desktop_index)
        if logger is not None:
            logger.log(f"Moved to desktop {desktop_step.desktop_index}")
        time.sleep(plan.switch_delay_ms / 1000)
    confirmed = commands.ensure_current_desktop_number(
        desktop_step.desktop_index,
        settle_seconds=plan.switch_delay_ms / 1000,
    )
    if logger is not None:
        activation_status = "confirmed" if confirmed else "best-effort only"
        logger.log(f"Desktop {desktop_step.desktop_index} activation {activation_status} before restore")
    renamed = commands.rename_desktop(desktop_step.desktop_index, desktop_step.desktop.name)
    if logger is not None and not renamed:
        logger.log(
            f"Desktop {desktop_step.desktop_index} could not be renamed to '{desktop_step.desktop.name}'"
        )


def _execute_desktop_step(
    plan: WorkspacePlan,
    desktop_step: PlannedDesktopExecution,
    *,
    preserved_hwnds: set[int],
    logger: RestoreRunLogger | None,
    queries: WorkspaceQueries,
    commands: WorkspaceCommands,
    fallback_state: RestoreFailureFallbacks,
) -> list[LaunchEntry]:
    pending_second_pass_entries: list[LaunchEntry] = []
    substitutions = plan.substitutions()

    if logger is not None:
        logger.log(f"Processing desktop {desktop_step.desktop_index}: {desktop_step.desktop.name}")

    if desktop_step.close_existing:
        closed_count = commands.close_current_desktop_windows(preserved_hwnds=preserved_hwnds)
        if logger is not None:
            logger.log(f"Requested close for {closed_count} existing window(s) on {desktop_step.desktop.name}")
        time.sleep(0.5)

    for entry_step in desktop_step.entry_steps:
        confirmed = commands.ensure_current_desktop_number(entry_step.desktop_index, settle_seconds=0.1)
        if logger is not None:
            anchor_status = "confirmed" if confirmed else "best-effort only"
            logger.log(
                f"Desktop {entry_step.desktop_index} pre-entry check for {entry_step.entry.name}: {anchor_status}"
            )
        if entry_step.action_kind == "reuse" and entry_step.reusable_window is not None:
            pending_second_pass_entries.extend(
                _execute_reuse_step(
                    entry_step,
                    logger=logger,
                    commands=commands,
                    plan=plan,
                )
            )
            continue
        pending_second_pass_entries.extend(
            _execute_launch_step(
                entry_step,
                substitutions=substitutions,
                logger=logger,
                commands=commands,
                queries=queries,
                plan=plan,
                fallback_state=fallback_state,
            )
        )

    if logger is not None:
        if pending_second_pass_entries:
            logger.log(
                f"Desktop {desktop_step.desktop_index} first pass incomplete; "
                f"{len(pending_second_pass_entries)} entry(s) queued for second pass"
            )
        else:
            logger.log(f"Desktop {desktop_step.desktop_index} first pass fully successful")

    return pending_second_pass_entries


def _execute_reuse_step(
    entry_step: PlannedEntryExecution,
    *,
    logger: RestoreRunLogger | None,
    commands: WorkspaceCommands,
    plan: WorkspacePlan,
) -> list[LaunchEntry]:
    from desktop_manager.restore import is_window_target_confirmed

    reusable_window = entry_step.reusable_window
    if reusable_window is None:
        return []
    pending_second_pass_entries: list[LaunchEntry] = []
    if logger is not None:
        logger.log(
            f"Reusing window {reusable_window.hwnd} for {entry_step.entry.name} "
            f"pid={reusable_window.pid or '?'} title={reusable_window.title!r} "
            f"process={reusable_window.process_name!r} "
            f"desktop={reusable_window.desktop_number}"
        )
    try:
        moved_to_desktop, moved_to_placement = commands.move_existing_window_to_entry(
            reusable_window,
            entry_step.desktop_index,
            entry_step.entry,
        )
        if logger is not None and moved_to_desktop:
            logger.log(
                f"Moved reused window {reusable_window.hwnd} for {entry_step.entry.name} "
                f"from desktop {reusable_window.desktop_number or '?'} to {entry_step.desktop_index}"
            )
        if logger is not None and moved_to_placement and entry_step.entry.placement is not None:
            logger.log(
                f"Repositioned reused window {reusable_window.hwnd} for {entry_step.entry.name} "
                f"to {entry_step.entry.placement.to_dict()}"
            )
        if entry_step.entry.placement is not None and entry_step.entry.type != "terminal":
            if is_window_target_confirmed(reusable_window.hwnd, entry_step.desktop_index, entry_step.entry):
                if logger is not None:
                    logger.log(f"First-pass placement verified for {entry_step.entry.name}")
            else:
                pending_second_pass_entries.append(entry_step.entry)
                if logger is not None:
                    logger.log(f"Deferred second-pass placement for {entry_step.entry.name}")
    except Exception as err:
        if logger is not None:
            logger.log(f"FAILED reuse {entry_step.entry.name}: {err}; falling back to relaunch")
        # Best-effort fallback to launch through the normal launch path.
        launch_step = PlannedEntryExecution(
            desktop=entry_step.desktop,
            desktop_index=entry_step.desktop_index,
            entry=entry_step.entry,
            description=entry_step.description,
            action_kind="launch",
        )
        pending_second_pass_entries.extend([])
        return _execute_launch_step(
            launch_step,
            substitutions=plan.substitutions(),
            logger=logger,
            commands=commands,
            queries=WorkspaceQueries(),
            plan=plan,
            fallback_state=None,
            preserve_launch_signature=True,
        )
    return pending_second_pass_entries


def _execute_launch_step(
    entry_step: PlannedEntryExecution,
    *,
    substitutions: dict[str, str],
    logger: RestoreRunLogger | None,
    commands: WorkspaceCommands,
    queries: WorkspaceQueries,
    plan: WorkspacePlan,
    fallback_state: RestoreFailureFallbacks | None,
    preserve_launch_signature: bool = False,
) -> list[LaunchEntry]:
    from desktop_manager.restore import entry_window_wait_timeout_seconds, is_entry_target_confirmed

    pending_second_pass_entries: list[LaunchEntry] = []
    entry = entry_step.entry

    if logger is not None:
        logger.log(entry_step.description)

    existing_process_handles: set[int] = set()
    launch_token: str | None = _new_terminal_restore_token(entry) if _should_force_terminal_relaunch(entry) else None
    if entry.window_process_name:
        existing_process_handles = queries.collect_windows_matching_process(entry.window_process_name)
        if logger is not None and existing_process_handles:
            logger.log(f"Snapshot existing process windows for {entry.name}: {sorted(existing_process_handles)}")

    try:
        if preserve_launch_signature and launch_token is None:
            commands.launch_entry(entry, substitutions)
        else:
            commands.launch_entry(entry, substitutions, restore_token=launch_token)
        if logger is not None and launch_token is not None:
            logger.log(f"Launched {entry.name} with restore token {launch_token}")
    except Exception as err:
        if logger is not None:
            logger.log(f"FAILED {entry.name}: {err}")
        if fallback_state is not None and _is_missing_path_error(err):
            fallback_state.record_missing_path(entry_step.desktop_index, entry, str(err))
        return pending_second_pass_entries

    try:
        ready_hwnd = _wait_for_launched_entry_ready(
            entry,
            desktop_index=entry_step.desktop_index,
            logger=logger,
            excluded_hwnds=existing_process_handles,
            queries=queries,
        )
    except Exception as err:
        if logger is not None:
            logger.log(f"FAILED readiness {entry.name}: {err}")
        return pending_second_pass_entries

    if entry.placement is None:
        return pending_second_pass_entries

    try:
        placement_started_at = time.monotonic()
        _applied, moved_to_desktop = commands.apply_window_placement(
            entry,
            hwnd=ready_hwnd,
            target_desktop_number=entry_step.desktop_index,
            excluded_hwnds=existing_process_handles,
            diagnostic_callback=_diagnostic_callback(logger),
            timeout_seconds=entry_window_wait_timeout_seconds(entry),
        )
        if logger is not None and moved_to_desktop:
            logger.log(
                f"Moved launched window for {entry.name} onto desktop {entry_step.desktop_index} before placement"
            )
        if logger is not None:
            logger.log(
                f"Applied placement {entry.placement.to_dict()} to {entry.name} "
                f"after {time.monotonic() - placement_started_at:.2f}s"
            )
        _ensure_desktop_anchor(
            entry_step.desktop_index,
            entry_name=entry.name,
            reason="post-entry status",
            logger=logger,
            queries=queries,
            commands=commands,
            settle_seconds=min(plan.switch_delay_ms / 1000, 0.2),
        )
        _log_post_entry_desktop_state(entry, entry_step.desktop, logger=logger, plan=plan, queries=queries)
        if entry.type != "terminal":
            if is_entry_target_confirmed(entry, entry_step.desktop_index, timeout_seconds=0.35):
                if logger is not None:
                    logger.log(f"First-pass placement verified for {entry.name}")
            else:
                pending_second_pass_entries.append(entry)
                if logger is not None:
                    logger.log(f"Deferred second-pass placement for {entry.name}")
    except Exception as err:
        if logger is not None:
            logger.log(f"FAILED placement {entry.name}: {err}")

    return pending_second_pass_entries


def _execute_desktop_with_retries(
    plan: WorkspacePlan,
    desktop_step: PlannedDesktopExecution,
    *,
    preserved_hwnds: set[int],
    logger: RestoreRunLogger | None,
    queries: WorkspaceQueries,
    commands: WorkspaceCommands,
    fallback_state: RestoreFailureFallbacks,
) -> list[LaunchEntry]:
    pending_second_pass_entries: list[LaunchEntry] = []
    desktop_complete = False

    for attempt_index in range(1, _MAX_DESKTOP_RESTORE_ATTEMPTS + 1):
        if attempt_index > 1:
            desktop_step.close_existing = False
            _refresh_desktop_execution_plan(
                plan,
                desktop_step,
                diff_existing=True,
                logger=logger,
                queries=queries,
                preserved_hwnds=preserved_hwnds,
            )
            if logger is not None:
                logger.log(
                    f"Retrying desktop {desktop_step.desktop_index}: "
                    f"attempt {attempt_index} of {_MAX_DESKTOP_RESTORE_ATTEMPTS}"
                )

        pending_second_pass_entries = _execute_desktop_step(
            plan,
            desktop_step,
            preserved_hwnds=preserved_hwnds,
            logger=logger,
            queries=queries,
            commands=commands,
            fallback_state=fallback_state,
        )
        desktop_complete, completion_diff = _verify_desktop_completion(
            plan,
            desktop_step,
            logger=logger,
            queries=queries,
            commands=commands,
        )
        if desktop_complete:
            if logger is not None:
                logger.log(f"Desktop {desktop_step.desktop_index} completion check passed on attempt {attempt_index}")
            _raise_planned_windows_on_desktop(desktop_step, commands=commands, logger=logger)
            return []

        if logger is not None:
            logger.log(f"Desktop {desktop_step.desktop_index} completion check failed on attempt {attempt_index}")
            for line in completion_diff.splitlines()[1:]:
                logger.log(f"VERIFY {line}")

    if logger is not None:
        logger.log(
            f"Desktop {desktop_step.desktop_index} incomplete after "
            f"{_MAX_DESKTOP_RESTORE_ATTEMPTS} attempt(s); continuing"
        )
    _raise_planned_windows_on_desktop(desktop_step, commands=commands, logger=logger)
    return pending_second_pass_entries


def _raise_planned_windows_on_desktop(
    desktop_step: PlannedDesktopExecution,
    *,
    commands: WorkspaceCommands,
    logger: RestoreRunLogger | None,
) -> None:
    """Re-raise the desktop's planned windows so they sit above any orphan windows.

    Placement happens early; auto-started apps and auth popups can grab the
    foreground afterwards and cover the tiled layout. This runs as the final action
    on the desktop, lifting every window whose process belongs to a planned entry.
    """
    process_names = {
        entry.window_process_name
        for entry in desktop_step.desktop.launch
        if not entry.disabled and entry.window_process_name
    }
    if not process_names:
        return
    raised = commands.raise_windows_for_processes(process_names)
    if logger is not None:
        logger.log(f"Desktop {desktop_step.desktop_index} raised {raised} planned window(s) above orphan windows")


def _verify_desktop_completion(
    plan: WorkspacePlan,
    desktop_step: PlannedDesktopExecution,
    *,
    logger: RestoreRunLogger | None,
    queries: WorkspaceQueries,
    commands: WorkspaceCommands,
) -> tuple[bool, str]:
    from desktop_manager.visualization import render_workspace_diff

    _ensure_desktop_anchor(
        desktop_step.desktop_index,
        entry_name=desktop_step.desktop.name,
        reason="desktop completion check",
        logger=logger,
        queries=queries,
        commands=commands,
        settle_seconds=min(plan.switch_delay_ms / 1000, 0.2),
    )
    actual_desktop = queries.current_desktop_status(desktop_name=desktop_step.desktop.name)
    scoped_plan = WorkspacePlan(
        version=plan.version,
        workspace=plan.workspace,
        personal_workspace=plan.personal_workspace,
        switch_delay_ms=plan.switch_delay_ms,
        desktops=[desktop_step.desktop],
        notes=plan.notes,
        aliases=plan.aliases,
    )
    diff = render_workspace_diff(scoped_plan, WorkspacePlan(desktops=[actual_desktop]))
    # Only planned entries that are absent (`missing:`) or in the wrong place
    # (`misplaced:`) are fixable by another attempt. `extra:`/`borrowed:` denote
    # orphan or foreign windows (Docker Desktop, stray browser tabs, an
    # already-open Slack) that a retry can never resolve, so they must not force
    # the desktop to burn all its attempts.
    is_complete = all(token not in diff for token in ("missing:", "misplaced:"))
    return is_complete, diff


def _ensure_desktop_anchor(
    desktop_index: int,
    *,
    entry_name: str,
    reason: str,
    logger: RestoreRunLogger | None,
    queries: WorkspaceQueries,
    commands: WorkspaceCommands,
    settle_seconds: float,
) -> None:
    current_desktop = queries.get_current_desktop_number()
    if current_desktop == desktop_index:
        return

    confirmed = commands.ensure_current_desktop_number(desktop_index, settle_seconds=settle_seconds)
    if logger is None or current_desktop is None:
        return

    anchor_status = "confirmed" if confirmed else "best-effort only"
    logger.log(
        f"Desktop drift detected before {reason} for {entry_name}: "
        f"on desktop {current_desktop}, expected {desktop_index}; re-anchored ({anchor_status})"
    )


def _should_force_terminal_relaunch(entry: LaunchEntry) -> bool:
    return entry.type == "terminal" and entry.shell == "wt-pwsh"


def _new_terminal_restore_token(entry: LaunchEntry) -> str:
    import re
    import uuid

    normalized_name = re.sub(r"[^a-z0-9]+", "-", entry.name.casefold()).strip("-") or "terminal"
    return f"{normalized_name}-{uuid.uuid4().hex[:8]}"


def _is_missing_path_error(err: Exception) -> bool:
    message = str(err)
    return "resolved path does not exist" in message and "Launch entry `" in message


def _wait_for_launched_entry_ready(
    entry: LaunchEntry,
    *,
    desktop_index: int,
    logger: RestoreRunLogger | None,
    excluded_hwnds: set[int] | None = None,
    queries: WorkspaceQueries,
) -> int | None:
    from desktop_manager.restore import entry_title_takeover_timeout_seconds

    started_at = time.monotonic()
    if _should_force_terminal_relaunch(entry):
        if logger is not None:
            logger.log(
                f"Waiting for launch readiness for {entry.name} on desktop {desktop_index} "
                f"excluded_hwnds={sorted(excluded_hwnds or set())}"
            )
        hwnd, _moved_to_desktop = queries.wait_for_window_for_entry(
            entry,
            timeout_seconds=10.0,
            target_desktop_number=desktop_index,
            excluded_hwnds=excluded_hwnds,
            allow_process_fallback_for_terminals=True,
            diagnostic_callback=_diagnostic_callback(logger),
        )
        if hwnd is None:
            raise RuntimeError(f"Could not detect launched window for {entry.name}")
        if logger is not None:
            logger.log(f"Detected launched window {hwnd} for {entry.name} after {time.monotonic() - started_at:.2f}s")
        if entry.window_title:
            changed_title = queries.wait_for_window_title_change(
                hwnd,
                entry.window_title,
                timeout_seconds=entry_title_takeover_timeout_seconds(entry),
                diagnostic_callback=_diagnostic_callback(logger),
            )
            if changed_title is None:
                raise RuntimeError(f"Timed out waiting for UI title takeover for {entry.name}")
            if logger is not None:
                logger.log(f"Confirmed UI title takeover for {entry.name}: {changed_title!r}")
        return hwnd
    delay_seconds = max(entry.delay_ms, 0) / 1000
    if delay_seconds > 0:
        time.sleep(delay_seconds)
    return None


def _log_post_entry_desktop_state(
    entry: LaunchEntry,
    desktop: DesktopPlan,
    *,
    logger: RestoreRunLogger | None,
    plan: WorkspacePlan | None,
    queries: WorkspaceQueries,
) -> None:
    if logger is None:
        return
    actual_desktop = queries.current_desktop_status(desktop_name=desktop.name)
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


def _diagnostic_callback(logger: RestoreRunLogger | None) -> Callable[[str], None] | None:
    if logger is None:
        return None

    def _callback(message: str) -> None:
        logger.log(message)

    return _callback
